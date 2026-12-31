using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PuddingIngest.Core
{
    public enum TargetVerifyMode
    {
        Quick = 0,
        DeepSha256 = 1
    }

    public sealed class TargetVerifyProgress
    {
        public int Processed { get; set; }
        public int Total { get; set; }
        public int MissingCount { get; set; }
        public int MatchedCount { get; set; }
        public int ConflictCount { get; set; }
        public string CurrentFileName { get; set; }
        public TargetVerifyMode Mode { get; set; }
        public long BytesProcessed { get; set; }
        public long TotalBytes { get; set; }
        public long IoBytesRead { get; set; }
        public double SpeedBytesPerSec { get; set; }
        public double OverallPercent { get; set; }
        public double EstimatedRemainingSeconds { get; set; }
        public long CurrentFileBytes { get; set; }
        public double CurrentFilePercent { get; set; }
    }

    public sealed class TargetVerifyItemResult
    {
        public MediaItem Item { get; set; }
        public TargetVerifyState State { get; set; }
        public string MatchedTargetPath { get; set; }
        public string Reason { get; set; }
        public bool IsDeepSha256 { get; set; }
    }

    public sealed class TargetVerifySummary
    {
        public string TargetDir { get; set; }
        public TargetVerifyMode Mode { get; set; }
        public int TotalCount { get; set; }
        public int MissingCount { get; set; }
        public int MatchedCount { get; set; }
        public int ConflictCount { get; set; }
        public double ElapsedSeconds { get; set; }
        public bool WasCancelled { get; set; }
        public int ScanErrorCount { get; set; }
        public int RecoveredBackupFilesCount { get; set; }
        public long TotalBytes { get; set; }
        public long TotalIoBytesRead { get; set; }
        public double AverageSpeedBytesPerSec { get; set; }
        public List<TargetVerifyItemResult> Items { get; set; }

        public TargetVerifySummary()
        {
            TargetDir = "";
            Items = new List<TargetVerifyItemResult>();
        }
    }

    public sealed class TargetVerifyScopeResolution
    {
        public List<MediaItem> Items { get; set; }
        public int TotalVisibleCount { get; set; }
        public int SelectedVisibleCount { get; set; }
        public bool IsSelectedSubset { get; set; }
        public bool FallbackFromZeroSelection { get; set; }
        public bool WasForcedAllVisible { get; set; }

        public TargetVerifyScopeResolution()
        {
            Items = new List<MediaItem>();
        }
    }

    public sealed class TargetVerifySelectionResult
    {
        public int SelectedCount { get; set; }
        public int UncheckedCount { get; set; }
        public int PreservedUnselectedCount { get; set; }
    }

    public static class TargetDirectoryVerifier
    {
        public const int QuickSampleBytes = 64 * 1024; // 64 KB head + 64 KB tail

        /// <summary>
        /// Resolves which visible source items should participate in target directory verification.
        /// Defaults to selected items when a strict non-empty subset is checked; falls back to all
        /// visible items when nothing is checked or when the user explicitly requests full-card scope.
        /// </summary>
        public static TargetVerifyScopeResolution ResolveVerifyScope(
            IList<MediaItem> allItems,
            bool hideOtherCategoryCard,
            bool forceAllVisible)
        {
            TargetVerifyScopeResolution res = new TargetVerifyScopeResolution();
            if (allItems == null || allItems.Count == 0)
                return res;

            List<MediaItem> allVisible = new List<MediaItem>(allItems.Count);
            List<MediaItem> selectedVisible = new List<MediaItem>();
            for (int i = 0; i < allItems.Count; i++)
            {
                MediaItem it = allItems[i];
                if (it == null || MediaScanner.IsHiddenOtherMedia(it, hideOtherCategoryCard))
                    continue;
                allVisible.Add(it);
                if (it.IsSelected)
                    selectedVisible.Add(it);
            }

            res.TotalVisibleCount = allVisible.Count;
            res.SelectedVisibleCount = selectedVisible.Count;

            if (allVisible.Count == 0)
                return res;

            if (forceAllVisible)
            {
                res.Items = allVisible;
                res.IsSelectedSubset = false;
                res.WasForcedAllVisible = (selectedVisible.Count > 0 && selectedVisible.Count < allVisible.Count);
                return res;
            }

            if (selectedVisible.Count == 0)
            {
                res.Items = allVisible;
                res.IsSelectedSubset = false;
                res.FallbackFromZeroSelection = true;
                return res;
            }

            if (selectedVisible.Count < allVisible.Count)
            {
                res.Items = selectedVisible;
                res.IsSelectedSubset = true;
                return res;
            }

            res.Items = allVisible;
            res.IsSelectedSubset = false;
            return res;
        }

        /// <summary>
        /// Selects only items matching the requested verification state (Missing or Conflict) while
        /// never re-selecting unverified items (TargetVerifyState.None). When restrictToCurrentlySelected
        /// is true (e.g. from the duplicate-archive dialog for the current selection), previously
        /// unchecked items remain unchecked even if they hold verification state from an earlier full-card scan.
        /// </summary>
        public static TargetVerifySelectionResult ApplyVerifyStateSelection(
            IList<MediaItem> allItems,
            bool hideOtherCategoryCard,
            TargetVerifyState requiredState,
            bool restrictToCurrentlySelected)
        {
            TargetVerifySelectionResult res = new TargetVerifySelectionResult();
            if (allItems == null || allItems.Count == 0)
                return res;

            for (int i = 0; i < allItems.Count; i++)
            {
                MediaItem it = allItems[i];
                if (it == null) continue;
                if (MediaScanner.IsHiddenOtherMedia(it, hideOtherCategoryCard))
                {
                    it.IsSelected = false;
                    continue;
                }

                bool wasSelected = it.IsSelected;
                bool eligible = !restrictToCurrentlySelected || wasSelected;
                if (eligible && it.TargetVerifyState == requiredState)
                {
                    it.IsSelected = true;
                    res.SelectedCount++;
                }
                else
                {
                    if (wasSelected) res.UncheckedCount++;
                    else res.PreservedUnselectedCount++;
                    it.IsSelected = false;
                }
            }
            return res;
        }

        /// <summary>
        /// Ultra-fast fallback duplicate guard for non-empty target directories that lack valid
        /// history records (e.g. previously aborted batches, cleared history, or externally copied files).
        /// Inspects ONLY target directory filenames and sizes (zero source-card I/O) and skips cleanly
        /// when the selection has already been verified against this target directory.
        /// </summary>
        public static DuplicateArchivePromptInfo EvaluateQuickOnDiskOverlapGuard(
            IList<MediaItem> selectedItems,
            string targetProjectDir,
            bool isRetryBatch,
            string verifiedTargetDir,
            DuplicateFilePolicy duplicatePolicy)
        {
            return EvaluateQuickOnDiskOverlapGuard(
                selectedItems, targetProjectDir, isRetryBatch, verifiedTargetDir, duplicatePolicy, null);
        }

        public static DuplicateArchivePromptInfo EvaluateQuickOnDiskOverlapGuard(
            IList<MediaItem> selectedItems,
            string targetProjectDir,
            bool isRetryBatch,
            string verifiedTargetDir,
            DuplicateFilePolicy duplicatePolicy,
            IngestRules rules)
        {
            DuplicateArchivePromptInfo noPrompt = new DuplicateArchivePromptInfo { ShouldPrompt = false };
            if (isRetryBatch || selectedItems == null || selectedItems.Count == 0 || string.IsNullOrWhiteSpace(targetProjectDir))
                return noPrompt;
            if (duplicatePolicy == DuplicateFilePolicy.OverwriteVerified || duplicatePolicy == DuplicateFilePolicy.AlwaysRename)
                return noPrompt;

            string normTarget = IngestHistoryStore.NormalizeDirPathForCompare(targetProjectDir);
            if (string.IsNullOrEmpty(normTarget))
                return noPrompt;

            string fullTarget;
            try
            {
                fullTarget = Path.GetFullPath(targetProjectDir.Trim());
                if (!Directory.Exists(fullTarget))
                    return noPrompt;
            }
            catch
            {
                return noPrompt;
            }

            List<MediaItem> validSelected = new List<MediaItem>(selectedItems.Count);
            long totalSelectedBytes = 0;
            int verifiedCount = 0;
            bool hasFreshVerifyForTarget = !string.IsNullOrWhiteSpace(verifiedTargetDir) &&
                string.Equals(IngestHistoryStore.NormalizeDirPathForCompare(verifiedTargetDir), normTarget, StringComparison.OrdinalIgnoreCase);

            for (int i = 0; i < selectedItems.Count; i++)
            {
                MediaItem it = selectedItems[i];
                if (it == null) continue;
                validSelected.Add(it);
                long eff = it.EffectiveTotalBytes;
                if (eff > 0) totalSelectedBytes += eff;
                if (hasFreshVerifyForTarget && it.HasTargetVerifyState)
                    verifiedCount++;
            }
            if (validSelected.Count == 0)
                return noPrompt;

            // Never override a freshly verified selection (prevents re-prompting after "仅选未拷")
            if (hasFreshVerifyForTarget && verifiedCount > 0 && verifiedCount * 100 >= validSelected.Count * 80)
                return noPrompt;

            // Index target filenames -> candidate files (metadata enumeration first;
            // when a filename+size candidate matches a real source file on disk, verify its 64KB head+tail
            // quick sample fingerprint so same-name same-size DIFFERENT-content files are never flagged as duplicates).
            // When targeting a volume/share root (e.g. E:\), never crawl unrelated top-level folders
            // (Visual Studio, SteamLibrary, Games, etc.) — inspect only root top-level + batch destination folders.
            Dictionary<string, List<QuickOverlapCandidate>> candidatesByName = new Dictionary<string, List<QuickOverlapCandidate>>(StringComparer.OrdinalIgnoreCase);
            bool isVolumeRoot = FolderNaming.IsVolumeOrShareRoot(fullTarget);
            int maxDirs = isVolumeRoot ? 512 : 4096;
            int maxFiles = isVolumeRoot ? 15000 : 50000;
            const long MaxGuardElapsedMs = 650;
            Stopwatch guardSw = Stopwatch.StartNew();
            int visitedDirs = 0;
            int visitedFiles = 0;
            HashSet<string> visitedDirSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Stack<string> pending = new Stack<string>();

            Action<string> scanSingleDir = delegate(string dirToScan)
            {
                try
                {
                    DirectoryInfo di = new DirectoryInfo(dirToScan);
                    foreach (FileInfo fi in di.EnumerateFiles())
                    {
                        if (visitedFiles >= maxFiles || guardSw.ElapsedMilliseconds >= MaxGuardElapsedMs) break;
                        string name = fi.Name;
                        if (string.IsNullOrEmpty(name) || SafeCopier.IsTempArtifactFileName(name))
                            continue;
                        if (name.StartsWith("Pudding_校验清单", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("Pudding_体检报告", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("Pudding_Manifest", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("NXIngest_校验清单", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("NXIngest_Manifest", StringComparison.OrdinalIgnoreCase))
                            continue;

                        long len = -1;
                        try { len = fi.Length; } catch { continue; }
                        if (len < 0) continue;

                        visitedFiles++;
                        List<QuickOverlapCandidate> cands;
                        if (!candidatesByName.TryGetValue(name, out cands))
                        {
                            cands = new List<QuickOverlapCandidate>(2);
                            candidatesByName[name] = cands;
                        }
                        cands.Add(new QuickOverlapCandidate { FullPath = fi.FullName, SizeBytes = len });
                    }
                }
                catch { }
            };

            if (isVolumeRoot)
            {
                scanSingleDir(fullTarget);
                List<string> scopedDirs = SafeCopier.CollectScopedTargetDirectories(fullTarget, validSelected, rules);
                for (int i = 0; i < scopedDirs.Count; i++)
                {
                    string sd = scopedDirs[i];
                    if (string.IsNullOrWhiteSpace(sd)) continue;
                    try
                    {
                        string fullSd = Path.GetFullPath(sd.Trim());
                        if (!string.Equals(fullSd.TrimEnd('\\', '/'), fullTarget.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                            && Directory.Exists(fullSd)
                            && visitedDirSet.Add(fullSd))
                        {
                            pending.Push(fullSd);
                        }
                    }
                    catch { }
                }
            }
            else
            {
                if (visitedDirSet.Add(fullTarget))
                    pending.Push(fullTarget);
            }

            while (pending.Count > 0 && visitedDirs < maxDirs && visitedFiles < maxFiles && guardSw.ElapsedMilliseconds < MaxGuardElapsedMs)
            {
                string cur = pending.Pop();
                visitedDirs++;
                scanSingleDir(cur);
                if (visitedFiles >= maxFiles || guardSw.ElapsedMilliseconds >= MaxGuardElapsedMs)
                    break;

                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(cur))
                    {
                        if (guardSw.ElapsedMilliseconds >= MaxGuardElapsedMs) break;
                        if (SafeCopier.IsSkippableSystemDirectoryName(sub)) continue;
                        try
                        {
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                                continue;
                            if (visitedDirSet.Add(sub))
                                pending.Push(sub);
                        }
                        catch { continue; }
                    }
                }
                catch { }
            }

            if (candidatesByName.Count == 0)
                return noPrompt;

            int matchedCount = 0;
            long matchedBytes = 0;
            bool verifiedAnyFingerprint = false;
            for (int i = 0; i < validSelected.Count; i++)
            {
                MediaItem it = validSelected[i];
                if (string.IsNullOrEmpty(it.FileName)) continue;
                List<QuickOverlapCandidate> cands;
                if (!candidatesByName.TryGetValue(it.FileName, out cands)) continue;

                List<QuickOverlapCandidate> sameSizeCands = null;
                for (int j = 0; j < cands.Count; j++)
                {
                    if (cands[j].SizeBytes == it.SizeBytes)
                    {
                        if (sameSizeCands == null) sameSizeCands = new List<QuickOverlapCandidate>(2);
                        sameSizeCands.Add(cands[j]);
                    }
                }
                if (sameSizeCands == null || sameSizeCands.Count == 0) continue;

                bool itemMatched = false;
                bool hasSourceOnDisk = !string.IsNullOrWhiteSpace(it.SourcePath) && File.Exists(it.SourcePath);
                if (hasSourceOnDisk && guardSw.ElapsedMilliseconds < MaxGuardElapsedMs)
                {
                    string srcFp = null;
                    try { srcFp = ComputeQuickSampleFingerprint(it.SourcePath, CancellationToken.None); } catch { srcFp = null; }
                    if (!string.IsNullOrEmpty(srcFp))
                    {
                        verifiedAnyFingerprint = true;
                        for (int j = 0; j < sameSizeCands.Count; j++)
                        {
                            QuickOverlapCandidate c = sameSizeCands[j];
                            if (!c.FingerprintComputed)
                            {
                                c.FingerprintComputed = true;
                                try { c.QuickFingerprint = ComputeQuickSampleFingerprint(c.FullPath, CancellationToken.None); } catch { c.QuickFingerprint = null; }
                            }
                            if (!string.IsNullOrEmpty(c.QuickFingerprint) &&
                                string.Equals(srcFp, c.QuickFingerprint, StringComparison.Ordinal))
                            {
                                itemMatched = true;
                                break;
                            }
                        }
                    }
                    else
                    {
                        itemMatched = true;
                    }
                }
                else
                {
                    itemMatched = true;
                }

                if (itemMatched)
                {
                    matchedCount++;
                    long eff = it.EffectiveTotalBytes;
                    if (eff > 0) matchedBytes += eff;
                }
            }

            if (!IngestHistoryStore.IsSignificantDuplicateOverlap(matchedCount, validSelected.Count, matchedBytes, totalSelectedBytes))
                return noPrompt;

            return new DuplicateArchivePromptInfo
            {
                ShouldPrompt = true,
                ArchivedAtUtc = DateTime.MinValue,
                ArchivedTargetDir = targetProjectDir,
                ArchivedSecondaryDir = "",
                MatchedSelectedCount = matchedCount,
                TotalSelectedCount = validSelected.Count,
                MatchedSelectedBytes = matchedBytes,
                TotalSelectedBytes = totalSelectedBytes,
                IsExactFullMatch = (matchedCount == validSelected.Count),
                NeedsSecondaryBackfill = false,
                IsOnDiskPreMatch = true,
                RelativeTimeText = verifiedAnyFingerprint ? "目标目录已检测到同名一致文件" : "目标目录已检测到同名等大文件"
            };
        }

        private sealed class QuickOverlapCandidate
        {
            public string FullPath;
            public long SizeBytes;
            public bool FingerprintComputed;
            public string QuickFingerprint;
        }

        private sealed class IndexedTargetFile
        {
            public string FullPath;
            public string RelPath;
            public string DirKey;
            public string FileName;
            public long SizeBytes;
        }

        public static string ComputeQuickSampleFingerprint(string filePath, CancellationToken cancelToken)
        {
            return ComputeQuickSampleFingerprint(filePath, cancelToken, null);
        }

        public static string ComputeQuickSampleFingerprint(string filePath, CancellationToken cancelToken, Action<long> onDeltaBytesRead)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return null;

            using (SHA256 sha = SafeCopier.CreateFastSha256())
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.SequentialScan))
            {
                long len = fs.Length;
                byte[] header = Encoding.ASCII.GetBytes("Q64:" + len.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":");
                sha.TransformBlock(header, 0, header.Length, null, 0);

                if (len <= QuickSampleBytes * 2L)
                {
                    byte[] buf = new byte[(int)Math.Max(1, len)];
                    int read;
                    while ((read = fs.Read(buf, 0, buf.Length)) > 0)
                    {
                        cancelToken.ThrowIfCancellationRequested();
                        sha.TransformBlock(buf, 0, read, null, 0);
                        if (onDeltaBytesRead != null) onDeltaBytesRead(read);
                    }
                }
                else
                {
                    byte[] headBuf = new byte[QuickSampleBytes];
                    int headRead = ReadExactUpTo(fs, headBuf, QuickSampleBytes, cancelToken);
                    if (headRead > 0)
                    {
                        sha.TransformBlock(headBuf, 0, headRead, null, 0);
                        if (onDeltaBytesRead != null) onDeltaBytesRead(headRead);
                    }

                    fs.Seek(-QuickSampleBytes, SeekOrigin.End);
                    byte[] tailBuf = new byte[QuickSampleBytes];
                    int tailRead = ReadExactUpTo(fs, tailBuf, QuickSampleBytes, cancelToken);
                    if (tailRead > 0)
                    {
                        sha.TransformBlock(tailBuf, 0, tailRead, null, 0);
                        if (onDeltaBytesRead != null) onDeltaBytesRead(tailRead);
                    }
                }

                sha.TransformFinalBlock(new byte[0], 0, 0);
                StringBuilder hex = new StringBuilder(sha.Hash.Length * 2);
                for (int i = 0; i < sha.Hash.Length; i++)
                    hex.Append(sha.Hash[i].ToString("x2"));
                return hex.ToString();
            }
        }

        public static string FormatLiveTelemetryText(TargetVerifyProgress progress)
        {
            if (progress == null) return "";
            List<string> parts = new List<string>(3);

            double pct = progress.OverallPercent;
            if (!double.IsNaN(pct) && !double.IsInfinity(pct))
            {
                if (pct < 0.0) pct = 0.0;
                if (pct > 100.0) pct = 100.0;
                parts.Add(string.Format("{0:0.0}%", pct));
            }

            if (progress.SpeedBytesPerSec >= 1024.0)
            {
                parts.Add(FormatUtilities.FormatBytes((long)progress.SpeedBytesPerSec) + "/s");
            }

            if (progress.Mode == TargetVerifyMode.DeepSha256 && progress.EstimatedRemainingSeconds >= 1.0 && progress.OverallPercent < 99.9)
            {
                int totalSec = (int)Math.Ceiling(progress.EstimatedRemainingSeconds);
                if (totalSec >= 3600)
                {
                    int hrs = totalSec / 3600;
                    int mins = (totalSec % 3600) / 60;
                    parts.Add(string.Format("剩 {0}h{1:D2}m", hrs, mins));
                }
                else
                {
                    int mins = totalSec / 60;
                    int secs = totalSec % 60;
                    parts.Add(string.Format("剩 {0}:{1:D2}", mins, secs));
                }
            }

            return string.Join(" · ", parts.ToArray());
        }

        private static int ReadExactUpTo(FileStream fs, byte[] buf, int count, CancellationToken cancelToken)
        {
            int total = 0;
            while (total < count)
            {
                cancelToken.ThrowIfCancellationRequested();
                int r = fs.Read(buf, total, count - total);
                if (r <= 0) break;
                total += r;
            }
            return total;
        }

        private static bool IsIgnoredTargetArtifact(string filePath)
        {
            string name = Path.GetFileName(filePath);
            if (string.IsNullOrEmpty(name)) return true;
            if (SafeCopier.IsTempArtifactFileName(name))
                return true;
            if (name.StartsWith("Pudding_校验清单", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Pudding_体检报告", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Pudding_Manifest", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("NXIngest_校验清单", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("NXIngest_Manifest", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(name, "Thumbs.db", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, ".DS_Store", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private static string NormalizeRelPathKey(string fullPath, string normRoot)
        {
            string full = Path.GetFullPath(fullPath);
            string rootWithSep = normRoot.EndsWith("\\", StringComparison.Ordinal) ? normRoot : (normRoot + "\\");
            if (full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                return full.Substring(rootWithSep.Length).Replace('/', '\\');
            return Path.GetFileName(full) ?? "";
        }

        private static string NormalizeDirKey(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return "";
            return Path.GetFullPath(dirPath).TrimEnd('\\', '/');
        }

        private static bool IsNumberedSuffixMatch(string fileName, string expectedStem, string expectedExt)
        {
            if (string.IsNullOrEmpty(fileName)) return false;
            string ext = Path.GetExtension(fileName) ?? "";
            if (!string.Equals(ext, expectedExt, StringComparison.OrdinalIgnoreCase))
                return false;
            string stem = Path.GetFileNameWithoutExtension(fileName) ?? "";
            if (string.Equals(stem, expectedStem, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!stem.StartsWith(expectedStem + "_", StringComparison.OrdinalIgnoreCase))
                return false;
            string tail = stem.Substring(expectedStem.Length + 1);
            if (tail.Length == 0) return false;
            for (int i = 0; i < tail.Length; i++)
            {
                if (tail[i] < '0' || tail[i] > '9') return false;
            }
            return true;
        }

        public sealed class DirectoryProbeResult
        {
            public bool DirectoryExists { get; set; }
            public int FileCount { get; set; }
            public bool Capped { get; set; }
            public int UnreadableSubdirCount { get; set; }
        }

        /// <summary>
        /// Safely counts existing non-.nxpart files in dirPath using an iterative stack traversal.
        /// Unlike Directory.EnumerateFiles(..., SearchOption.AllDirectories), inaccessible system folders
        /// (such as System Volume Information at a drive root) are skipped cleanly instead of aborting the count.
        /// </summary>
        public static DirectoryProbeResult ProbeExistingFiles(string dirPath, int maxCount, Func<bool> shouldCancel)
        {
            DirectoryProbeResult res = new DirectoryProbeResult();
            if (string.IsNullOrWhiteSpace(dirPath))
                return res;
            int cap = maxCount > 0 ? maxCount : 1000;

            string normRoot;
            try
            {
                normRoot = Path.GetFullPath(dirPath.Trim());
                if (!Directory.Exists(normRoot))
                    return res;
            }
            catch
            {
                return res;
            }

            res.DirectoryExists = true;
            Stopwatch probeSw = Stopwatch.StartNew();
            const long MaxProbeMs = 600;
            Stack<string> pending = new Stack<string>();
            pending.Push(normRoot);
            while (pending.Count > 0)
            {
                if (shouldCancel != null && shouldCancel())
                    return res;
                if (probeSw.ElapsedMilliseconds >= MaxProbeMs)
                {
                    res.Capped = true;
                    return res;
                }

                string curDir = pending.Pop();
                try
                {
                    foreach (string file in Directory.EnumerateFiles(curDir))
                    {
                        if (shouldCancel != null && shouldCancel())
                            return res;
                        if (SafeCopier.IsTempArtifactFileName(file))
                            continue;
                        res.FileCount++;
                        if (res.FileCount >= cap || probeSw.ElapsedMilliseconds >= MaxProbeMs)
                        {
                            res.Capped = true;
                            return res;
                        }
                    }
                }
                catch
                {
                    res.UnreadableSubdirCount++;
                }

                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(curDir))
                    {
                        if (shouldCancel != null && shouldCancel())
                            return res;
                        if (SafeCopier.IsSkippableSystemDirectoryName(sub))
                            continue;
                        try
                        {
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                                continue;
                        }
                        catch { continue; }
                        pending.Push(sub);
                    }
                }
                catch
                {
                    res.UnreadableSubdirCount++;
                }
            }
            return res;
        }

        public static TargetVerifySummary Verify(
            IList<MediaItem> items,
            string targetMainDir,
            IngestRules rules,
            TargetVerifyMode mode,
            CancellationToken cancelToken,
            Action<TargetVerifyProgress> onProgress)
        {
            Stopwatch sw = Stopwatch.StartNew();
            TargetVerifySummary summary = new TargetVerifySummary
            {
                TargetDir = targetMainDir ?? "",
                Mode = mode
            };

            if (items == null || items.Count == 0)
            {
                summary.ElapsedSeconds = sw.Elapsed.TotalSeconds;
                return summary;
            }

            summary.TotalCount = items.Count;
            IngestRules effRules = rules ?? new IngestRules();
            bool isDeep = (mode == TargetVerifyMode.DeepSha256);

            bool targetExists = false;
            string normTargetMain = "";
            if (!string.IsNullOrWhiteSpace(targetMainDir))
            {
                try
                {
                    normTargetMain = Path.GetFullPath(targetMainDir.Trim());
                    targetExists = Directory.Exists(normTargetMain);
                }
                catch
                {
                    targetExists = false;
                }
            }

            if (!targetExists)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    MediaItem it = items[i];
                    if (it == null) continue;
                    summary.MissingCount++;
                    summary.Items.Add(new TargetVerifyItemResult
                    {
                        Item = it,
                        State = TargetVerifyState.Missing,
                        MatchedTargetPath = "",
                        Reason = "目标目录尚未创建（全部待拷）",
                        IsDeepSha256 = isDeep
                    });
                }
                summary.ElapsedSeconds = sw.Elapsed.TotalSeconds;
                return summary;
            }

            bool isVolumeRootTarget = FolderNaming.IsVolumeOrShareRoot(normTargetMain);
            List<string> scopedVerifyDirs = isVolumeRootTarget
                ? SafeCopier.CollectScopedTargetDirectories(normTargetMain, items, effRules)
                : null;

            // Recover any orphaned .puddingbak/.nxbak from an interrupted overwrite before indexing
            try
            {
                int recBaks;
                int clnParts;
                int clnStaleBaks;
                SafeCopier.RecoverAndCleanupOrphanedTempFiles(
                    normTargetMain, scopedVerifyDirs, cancelToken,
                    out recBaks, out clnParts, out clnStaleBaks);
                summary.RecoveredBackupFilesCount = recBaks;
            }
            catch { }

            // Single iterative walk over target directory to index existing files cleanly.
            // On a volume/share root (e.g. E:\), only index root top-level + batch destination folders
            // so we never crawl unrelated system/app trees (Visual Studio, SteamLibrary, etc.).
            Dictionary<string, IndexedTargetFile> byRelPath =
                new Dictionary<string, IndexedTargetFile>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<IndexedTargetFile>> byDir =
                new Dictionary<string, List<IndexedTargetFile>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<IndexedTargetFile>> byFileName =
                new Dictionary<string, List<IndexedTargetFile>>(StringComparer.OrdinalIgnoreCase);

            Action<string> indexDirFiles = delegate(string dirToIdx)
            {
                string dirKey = NormalizeDirKey(dirToIdx);
                try
                {
                    foreach (string f in Directory.EnumerateFiles(dirToIdx))
                    {
                        if (cancelToken.IsCancellationRequested) return;
                        if (IsIgnoredTargetArtifact(f)) continue;
                        long sz = -1;
                        try { sz = new FileInfo(f).Length; } catch { continue; }
                        string rel = NormalizeRelPathKey(f, normTargetMain);
                        string fname = Path.GetFileName(f) ?? "";
                        IndexedTargetFile entry = new IndexedTargetFile
                        {
                            FullPath = f,
                            RelPath = rel,
                            DirKey = dirKey,
                            FileName = fname,
                            SizeBytes = sz
                        };
                        byRelPath[rel] = entry;

                        List<IndexedTargetFile> dirBucket;
                        if (!byDir.TryGetValue(dirKey, out dirBucket))
                        {
                            dirBucket = new List<IndexedTargetFile>();
                            byDir[dirKey] = dirBucket;
                        }
                        dirBucket.Add(entry);

                        List<IndexedTargetFile> nameBucket;
                        if (!byFileName.TryGetValue(fname, out nameBucket))
                        {
                            nameBucket = new List<IndexedTargetFile>();
                            byFileName[fname] = nameBucket;
                        }
                        nameBucket.Add(entry);
                    }
                }
                catch
                {
                    summary.ScanErrorCount++;
                }
            };

            HashSet<string> visitedVerifyDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Stack<string> pendingDirs = new Stack<string>();
            if (isVolumeRootTarget)
            {
                indexDirFiles(normTargetMain);
                if (cancelToken.IsCancellationRequested)
                {
                    summary.WasCancelled = true;
                    summary.ElapsedSeconds = sw.Elapsed.TotalSeconds;
                    return summary;
                }
                if (scopedVerifyDirs != null)
                {
                    for (int sdIdx = 0; sdIdx < scopedVerifyDirs.Count; sdIdx++)
                    {
                        string sd = scopedVerifyDirs[sdIdx];
                        if (string.IsNullOrWhiteSpace(sd)) continue;
                        try
                        {
                            string fullSd = Path.GetFullPath(sd.Trim());
                            if (!string.Equals(fullSd.TrimEnd('\\', '/'), normTargetMain.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                                && Directory.Exists(fullSd)
                                && visitedVerifyDirs.Add(fullSd))
                            {
                                pendingDirs.Push(fullSd);
                            }
                        }
                        catch { }
                    }
                }
            }
            else
            {
                if (visitedVerifyDirs.Add(normTargetMain))
                    pendingDirs.Push(normTargetMain);
            }

            while (pendingDirs.Count > 0)
            {
                if (cancelToken.IsCancellationRequested)
                {
                    summary.WasCancelled = true;
                    summary.ElapsedSeconds = sw.Elapsed.TotalSeconds;
                    return summary;
                }
                string curDir = pendingDirs.Pop();
                indexDirFiles(curDir);
                if (cancelToken.IsCancellationRequested)
                {
                    summary.WasCancelled = true;
                    summary.ElapsedSeconds = sw.Elapsed.TotalSeconds;
                    return summary;
                }

                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(curDir))
                    {
                        if (SafeCopier.IsSkippableSystemDirectoryName(sub))
                            continue;
                        try
                        {
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                                continue;
                            if (visitedVerifyDirs.Add(sub))
                                pendingDirs.Push(sub);
                        }
                        catch { }
                    }
                }
                catch
                {
                    summary.ScanErrorCount++;
                }
            }

            Dictionary<string, string> targetFingerprintCache =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            object cacheLock = new object();
            object progressLock = new object();
            Dictionary<string, bool> usbSourceByRoot = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            bool anyUsbSource = false;
            if (isDeep)
            {
                for (int u = 0; u < items.Count; u++)
                {
                    MediaItem ui = items[u];
                    if (ui == null || string.IsNullOrWhiteSpace(ui.SourcePath)) continue;
                    string uRoot = "";
                    try { uRoot = Path.GetPathRoot(Path.GetFullPath(ui.SourcePath.Trim())) ?? ""; }
                    catch { uRoot = ""; }
                    if (string.IsNullOrEmpty(uRoot) || usbSourceByRoot.ContainsKey(uRoot)) continue;
                    bool isUsb = DriveService.IsUsbOrRemovableStoragePath(ui.SourcePath);
                    usbSourceByRoot[uRoot] = isUsb;
                    if (isUsb) anyUsbSource = true;
                }
            }
            StorageMediaKind targetMedia = isDeep ? DriveService.QueryStorageMediaKind(normTargetMain) : StorageMediaKind.Unknown;
            int verifyWorkers = isDeep ? DecideDeepVerifyWorkers(targetMedia, anyUsbSource, items.Count, Environment.ProcessorCount) : 1;
            CopyBufferPool bufferPool = isDeep ? new CopyBufferPool(8 * 1024 * 1024, verifyWorkers * 3) : null;
            Stopwatch progressSw = Stopwatch.StartNew();
            SlidingWindowSpeedMeter speedMeter = new SlidingWindowSpeedMeter(1.5, 0.12);

            long[] itemSizes = new long[items.Count];
            long totalSourceBytes = 0;
            for (int si = 0; si < items.Count; si++)
            {
                MediaItem itm = items[si];
                if (itm == null) continue;
                long s = itm.SizeBytes;
                if (s <= 0 && !string.IsNullOrEmpty(itm.SourcePath))
                {
                    try { s = new FileInfo(itm.SourcePath).Length; } catch { s = 0; }
                }
                if (s < 0) s = 0;
                itemSizes[si] = s;
                totalSourceBytes += s;
            }
            summary.TotalBytes = totalSourceBytes;

            TargetVerifyItemResult[] orderedResults = new TargetVerifyItemResult[items.Count];
            int processedCount = 0;
            int missingCount = 0;
            int matchedCount = 0;
            int conflictCount = 0;
            int wasCancelledFlag = 0;
            long completedSourceBytes = 0;
            long activeSourceBytes = 0;
            long totalIoBytesRead = 0;

            Func<int, string, long, double, TargetVerifyProgress> buildProgressSnapshot = delegate(int doneCount, string fileName, long curFileBytes, double curFilePct)
            {
                double nowSec = sw.Elapsed.TotalSeconds;
                long effBytes = completedSourceBytes + activeSourceBytes;
                if (totalSourceBytes > 0 && effBytes > totalSourceBytes) effBytes = totalSourceBytes;
                if (effBytes < 0) effBytes = 0;

                double pct = totalSourceBytes > 0
                    ? Math.Min(100.0, 100.0 * effBytes / totalSourceBytes)
                    : (items.Count > 0 ? Math.Min(100.0, 100.0 * doneCount / items.Count) : 0.0);
                double speed = speedMeter.GetBytesPerSecond(nowSec);
                double eta = 0.0;
                if (isDeep && speed > 1024.0 && totalSourceBytes > effBytes)
                {
                    long remSrc = totalSourceBytes - effBytes;
                    double ioFactor = effBytes > 0
                        ? Math.Max(1.0, Math.Min(2.5, (double)totalIoBytesRead / effBytes))
                        : 2.0;
                    eta = (remSrc * ioFactor) / speed;
                }

                return new TargetVerifyProgress
                {
                    Processed = doneCount,
                    Total = items.Count,
                    MissingCount = Thread.VolatileRead(ref missingCount),
                    MatchedCount = Thread.VolatileRead(ref matchedCount),
                    ConflictCount = Thread.VolatileRead(ref conflictCount),
                    CurrentFileName = fileName ?? "",
                    Mode = mode,
                    BytesProcessed = effBytes,
                    TotalBytes = totalSourceBytes,
                    IoBytesRead = totalIoBytesRead,
                    SpeedBytesPerSec = speed,
                    OverallPercent = pct,
                    EstimatedRemainingSeconds = eta,
                    CurrentFileBytes = curFileBytes,
                    CurrentFilePercent = curFilePct
                };
            };

            Action<int> processItem = delegate(int i)
            {
                if (cancelToken.IsCancellationRequested)
                {
                    Interlocked.Exchange(ref wasCancelledFlag, 1);
                    return;
                }

                MediaItem item = items[i];
                if (item == null) return;

                long srcSize = itemSizes[i];
                string activeFileName = item.FileName ?? "";
                long myActiveCredit = 0;
                long mySrcRead = 0;
                long myTgtRead = 0;
                long myExpectedPasses = 1;

                Action<long, bool> recordChunk = delegate(long deltaIo, bool isTargetPass)
                {
                    if (deltaIo <= 0) return;
                    TargetVerifyProgress snapToEmit = null;
                    lock (progressLock)
                    {
                        double nowSec = sw.Elapsed.TotalSeconds;
                        totalIoBytesRead += deltaIo;
                        speedMeter.Record(nowSec, deltaIo);

                        if (isTargetPass) myTgtRead += deltaIo;
                        else mySrcRead += deltaIo;

                        double filePct = 0.0;
                        if (srcSize > 0)
                        {
                            long denom = Math.Max(1L, myExpectedPasses) * srcSize;
                            long numer = Math.Min(denom, mySrcRead + myTgtRead);
                            long targetCredit = (long)((double)srcSize * numer / denom);
                            if (targetCredit > srcSize) targetCredit = srcSize;
                            long creditDelta = targetCredit - myActiveCredit;
                            if (creditDelta > 0)
                            {
                                activeSourceBytes += creditDelta;
                                myActiveCredit = targetCredit;
                            }
                            filePct = Math.Min(100.0, 100.0 * numer / denom);
                        }

                        if (onProgress != null && progressSw.ElapsedMilliseconds >= 100)
                        {
                            progressSw.Restart();
                            snapToEmit = buildProgressSnapshot(Thread.VolatileRead(ref processedCount), activeFileName, srcSize, filePct);
                        }
                    }
                    if (snapToEmit != null)
                        onProgress(snapToEmit);
                };

                Action<long> onSrcChunk = delegate(long d) { recordChunk(d, false); };
                Action<long> onTgtChunk = delegate(long d) { recordChunk(d, true); };

                string expectedRel = item.GetTargetRelativePath(effRules).Replace('/', '\\');
                string expectedFull = Path.Combine(normTargetMain, expectedRel);
                string expectedDirKey = NormalizeDirKey(Path.GetDirectoryName(expectedFull));
                string expectedStem = Path.GetFileNameWithoutExtension(expectedFull) ?? "";
                string expectedExt = Path.GetExtension(expectedFull) ?? "";
                string expectedFileName = Path.GetFileName(expectedFull) ?? (item.FileName ?? "");

                IndexedTargetFile exactSlotFile = null;
                byRelPath.TryGetValue(expectedRel, out exactSlotFile);

                // Collect candidates in expected folder (exact name + _1/_2 suffixes) with matching size
                List<IndexedTargetFile> sameDirSameSize = new List<IndexedTargetFile>();
                List<IndexedTargetFile> dirFiles;
                if (byDir.TryGetValue(expectedDirKey, out dirFiles))
                {
                    for (int k = 0; k < dirFiles.Count; k++)
                    {
                        IndexedTargetFile df = dirFiles[k];
                        if (df.SizeBytes == srcSize && IsNumberedSuffixMatch(df.FileName, expectedStem, expectedExt))
                        {
                            // Check exact slot first
                            if (string.Equals(df.RelPath, expectedRel, StringComparison.OrdinalIgnoreCase))
                                sameDirSameSize.Insert(0, df);
                            else
                                sameDirSameSize.Add(df);
                        }
                    }
                }

                // Collect cross-subdirectory fallback candidates with exact same filename and size
                List<IndexedTargetFile> crossDirSameSize = new List<IndexedTargetFile>();
                List<IndexedTargetFile> nameFiles;
                if (byFileName.TryGetValue(expectedFileName, out nameFiles))
                {
                    for (int k = 0; k < nameFiles.Count; k++)
                    {
                        IndexedTargetFile nf = nameFiles[k];
                        if (nf.SizeBytes == srcSize && !string.Equals(nf.DirKey, expectedDirKey, StringComparison.OrdinalIgnoreCase))
                            crossDirSameSize.Add(nf);
                    }
                }

                string srcFp = null;
                IndexedTargetFile matchedFile = null;
                bool matchedInOtherSubdir = false;
                bool srcIsUsb = IsSourceRootMarkedUsb(item.SourcePath, usbSourceByRoot);

                if (sameDirSameSize.Count > 0 || crossDirSameSize.Count > 0)
                {
                    // Cross-disk parallel pair hash: overlap source card read & target disk read for primary candidate
                    IndexedTargetFile firstCand = sameDirSameSize.Count > 0 ? sameDirSameSize[0] : crossDirSameSize[0];
                    bool firstAlreadyCached;
                    lock (cacheLock) { firstAlreadyCached = targetFingerprintCache.ContainsKey(firstCand.FullPath); }
                    if (!firstAlreadyCached)
                    {
                        lock (progressLock) { myExpectedPasses = 2; }
                    }
                    if (isDeep && !firstAlreadyCached && srcSize >= 2 * 1024 * 1024 &&
                        SafeCopier.AreDifferentPhysicalDisks(item.SourcePath, firstCand.FullPath))
                    {
                        using (CancellationTokenSource pairCts = CancellationTokenSource.CreateLinkedTokenSource(cancelToken))
                        {
                            CancellationToken pairToken = pairCts.Token;
                            Task<string> targetTask = Task.Run(delegate
                            {
                                return ComputeFingerprint(firstCand.FullPath, true, bufferPool, pairToken, false, onTgtChunk);
                            });
                            try
                            {
                                srcFp = ComputeFingerprint(item.SourcePath, true, bufferPool, pairToken, srcIsUsb, onSrcChunk);
                            }
                            catch
                            {
                                pairCts.Cancel();
                                try { targetTask.Wait(); } catch { }
                                throw;
                            }
                            string firstCandFp = targetTask.GetAwaiter().GetResult();
                            lock (cacheLock) { targetFingerprintCache[firstCand.FullPath] = firstCandFp ?? ""; }
                        }
                    }
                    else
                    {
                        srcFp = ComputeFingerprint(item.SourcePath, isDeep, bufferPool, cancelToken, srcIsUsb, onSrcChunk);
                    }
                }

                if (!string.IsNullOrEmpty(srcFp))
                {
                    for (int k = 0; k < sameDirSameSize.Count; k++)
                    {
                        IndexedTargetFile cand = sameDirSameSize[k];
                        string candFp = GetCachedTargetFingerprint(cand.FullPath, isDeep, targetFingerprintCache, cacheLock, bufferPool, cancelToken, onTgtChunk);
                        if (!string.IsNullOrEmpty(candFp) && string.Equals(srcFp, candFp, StringComparison.OrdinalIgnoreCase))
                        {
                            matchedFile = cand;
                            break;
                        }
                    }

                    if (matchedFile == null)
                    {
                        for (int k = 0; k < crossDirSameSize.Count; k++)
                        {
                            IndexedTargetFile cand = crossDirSameSize[k];
                            string candFp = GetCachedTargetFingerprint(cand.FullPath, isDeep, targetFingerprintCache, cacheLock, bufferPool, cancelToken, onTgtChunk);
                            if (!string.IsNullOrEmpty(candFp) && string.Equals(srcFp, candFp, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedFile = cand;
                                matchedInOtherSubdir = true;
                                break;
                            }
                        }
                    }
                }

                TargetVerifyItemResult resItem;
                if (matchedFile != null)
                {
                    bool voiceOk = true;
                    string voiceFailureReason = "";
                    if (item.HasVoiceMemo && !string.IsNullOrEmpty(item.PairedVoicePath) && File.Exists(item.PairedVoicePath))
                    {
                        string wavExt = Path.GetExtension(item.PairedVoicePath) ?? ".WAV";
                        string wavStem = Path.GetFileNameWithoutExtension(item.PairedVoicePath) ?? "";
                        long wavSize = -1;
                        try { wavSize = new FileInfo(item.PairedVoicePath).Length; } catch { wavSize = -1; }
                        string matchedDirKey = matchedFile.DirKey;
                        IndexedTargetFile matchedWav = null;
                        List<IndexedTargetFile> mDirFiles;
                        if (wavSize >= 0 && byDir.TryGetValue(matchedDirKey, out mDirFiles))
                        {
                            string wavFp = null;
                            for (int wk = 0; wk < mDirFiles.Count; wk++)
                            {
                                IndexedTargetFile wf = mDirFiles[wk];
                                if (wf.SizeBytes == wavSize && IsNumberedSuffixMatch(wf.FileName, wavStem, wavExt))
                                {
                                    if (wavFp == null) wavFp = ComputeFingerprint(item.PairedVoicePath, isDeep, bufferPool, cancelToken, srcIsUsb, onSrcChunk);
                                    string candWavFp = GetCachedTargetFingerprint(wf.FullPath, isDeep, targetFingerprintCache, cacheLock, bufferPool, cancelToken, onTgtChunk);
                                    if (!string.IsNullOrEmpty(wavFp) && string.Equals(wavFp, candWavFp, StringComparison.OrdinalIgnoreCase))
                                    {
                                        matchedWav = wf;
                                        break;
                                    }
                                }
                            }
                        }
                        if (matchedWav == null)
                        {
                            voiceOk = false;
                            voiceFailureReason = "主文件一致，但配对语音备忘录缺失或不一致";
                        }
                    }

                    if (!voiceOk)
                    {
                        Interlocked.Increment(ref conflictCount);
                        resItem = new TargetVerifyItemResult
                        {
                            Item = item,
                            State = TargetVerifyState.Conflict,
                            MatchedTargetPath = matchedFile.FullPath,
                            Reason = voiceFailureReason,
                            IsDeepSha256 = isDeep
                        };
                    }
                    else
                    {
                        Interlocked.Increment(ref matchedCount);
                        string modeDesc = isDeep ? "深度 SHA-256 一致" : "快速核对一致（体积+头尾指纹）";
                        string locDesc = matchedInOtherSubdir
                            ? string.Format("{0} · 位于 {1}", modeDesc, matchedFile.RelPath)
                            : string.Format("{0} · {1}", modeDesc, matchedFile.RelPath);
                        resItem = new TargetVerifyItemResult
                        {
                            Item = item,
                            State = TargetVerifyState.Matched,
                            MatchedTargetPath = matchedFile.FullPath,
                            Reason = locDesc,
                            IsDeepSha256 = isDeep
                        };
                    }
                }
                else if (exactSlotFile != null)
                {
                    Interlocked.Increment(ref conflictCount);
                    string conflictReason;
                    if (exactSlotFile.SizeBytes != srcSize)
                    {
                        conflictReason = string.Format("同名冲突：目标体积不同（源 {0} vs 目标 {1}）",
                            FormatUtilities.FormatBytes(srcSize),
                            FormatUtilities.FormatBytes(exactSlotFile.SizeBytes));
                    }
                    else
                    {
                        conflictReason = isDeep
                            ? "同名冲突：同体积但 SHA-256 不一致（疑似撞号或目标损坏）"
                            : "同名冲突：同体积但头尾指纹不一致（疑似撞号或目标损坏）";
                    }
                    resItem = new TargetVerifyItemResult
                    {
                        Item = item,
                        State = TargetVerifyState.Conflict,
                        MatchedTargetPath = exactSlotFile.FullPath,
                        Reason = conflictReason,
                        IsDeepSha256 = isDeep
                    };
                }
                else
                {
                    Interlocked.Increment(ref missingCount);
                    resItem = new TargetVerifyItemResult
                    {
                        Item = item,
                        State = TargetVerifyState.Missing,
                        MatchedTargetPath = "",
                        Reason = "目标目录中未找到此文件",
                        IsDeepSha256 = isDeep
                    };
                }

                orderedResults[i] = resItem;
                int doneNow = Interlocked.Increment(ref processedCount);

                TargetVerifyProgress doneSnapshot = null;
                lock (progressLock)
                {
                    if (myActiveCredit > 0)
                    {
                        activeSourceBytes -= myActiveCredit;
                        if (activeSourceBytes < 0) activeSourceBytes = 0;
                        myActiveCredit = 0;
                    }
                    completedSourceBytes += srcSize;

                    if (onProgress != null && (progressSw.ElapsedMilliseconds >= 75 || doneNow >= items.Count))
                    {
                        progressSw.Restart();
                        doneSnapshot = buildProgressSnapshot(doneNow, activeFileName, srcSize, 100.0);
                    }
                }
                if (doneSnapshot != null)
                    onProgress(doneSnapshot);
            };

            try
            {
                if (verifyWorkers <= 1)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (cancelToken.IsCancellationRequested)
                        {
                            Interlocked.Exchange(ref wasCancelledFlag, 1);
                            break;
                        }
                        processItem(i);
                    }
                }
                else
                {
                    int nextIdx = -1;
                    Task[] workerTasks = new Task[verifyWorkers];
                    for (int w = 0; w < verifyWorkers; w++)
                    {
                        workerTasks[w] = Task.Run(delegate
                        {
                            while (true)
                            {
                                if (cancelToken.IsCancellationRequested)
                                {
                                    Interlocked.Exchange(ref wasCancelledFlag, 1);
                                    break;
                                }
                                int idx = Interlocked.Increment(ref nextIdx);
                                if (idx >= items.Count) break;
                                try
                                {
                                    processItem(idx);
                                }
                                catch (OperationCanceledException)
                                {
                                    Interlocked.Exchange(ref wasCancelledFlag, 1);
                                    break;
                                }
                            }
                        });
                    }
                    try { Task.WaitAll(workerTasks); }
                    catch (AggregateException agEx)
                    {
                        AggregateException flat = agEx.Flatten();
                        Exception nonCancel = null;
                        for (int ei = 0; ei < flat.InnerExceptions.Count; ei++)
                        {
                            if (flat.InnerExceptions[ei] is OperationCanceledException)
                                Interlocked.Exchange(ref wasCancelledFlag, 1);
                            else if (nonCancel == null)
                                nonCancel = flat.InnerExceptions[ei];
                        }
                        if (cancelToken.IsCancellationRequested)
                            Interlocked.Exchange(ref wasCancelledFlag, 1);
                        if (nonCancel != null)
                            throw nonCancel;
                    }
                }

                summary.MissingCount = missingCount;
                summary.MatchedCount = matchedCount;
                summary.ConflictCount = conflictCount;
                summary.WasCancelled = (wasCancelledFlag != 0) || cancelToken.IsCancellationRequested;
                for (int i = 0; i < orderedResults.Length; i++)
                {
                    if (orderedResults[i] != null)
                        summary.Items.Add(orderedResults[i]);
                }
            }
            catch (OperationCanceledException)
            {
                summary.WasCancelled = true;
            }
            finally
            {
                if (bufferPool != null) bufferPool.Dispose();
                summary.ElapsedSeconds = sw.Elapsed.TotalSeconds;
                long finalIo;
                lock (progressLock) { finalIo = totalIoBytesRead; }
                summary.TotalIoBytesRead = finalIo;
                summary.AverageSpeedBytesPerSec = (summary.ElapsedSeconds > 0.01 && finalIo > 0)
                    ? (finalIo / summary.ElapsedSeconds)
                    : 0.0;
            }

            return summary;
        }

        public static int DecideDeepVerifyWorkers(StorageMediaKind targetMedia, bool isUsbOrRemovableSource, int itemCount, int processorCount)
        {
            // Never read two different files simultaneously from the same USB/removable card reader
            if (isUsbOrRemovableSource)
                return 1;
            if (targetMedia == StorageMediaKind.Ssd && itemCount >= 4 && processorCount >= 4)
                return 2;
            return 1;
        }

        private static bool IsSourceRootMarkedUsb(string sourcePath, Dictionary<string, bool> usbByRoot)
        {
            if (usbByRoot == null || usbByRoot.Count == 0 || string.IsNullOrWhiteSpace(sourcePath))
                return false;
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(sourcePath.Trim())) ?? "";
                bool isUsb;
                return !string.IsNullOrEmpty(root) && usbByRoot.TryGetValue(root, out isUsb) && isUsb;
            }
            catch
            {
                return false;
            }
        }

        private static string ComputeFingerprint(
            string path,
            bool isDeep,
            CopyBufferPool bufferPool,
            CancellationToken cancelToken,
            bool isUsbSource = false,
            Action<long> onDeltaBytesRead = null)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                if (isDeep)
                {
                    long prevHashed = 0;
                    Action<long> onCumHashed = onDeltaBytesRead == null
                        ? (Action<long>)null
                        : delegate(long cumHashed)
                        {
                            long delta = cumHashed - prevHashed;
                            if (delta > 0)
                            {
                                prevHashed = cumHashed;
                                onDeltaBytesRead(delta);
                            }
                        };
                    return isUsbSource
                        ? SafeCopier.ComputeSha256(path, cancelToken, onCumHashed, bufferPool, SafeCopier.UsbSafeReadChunkBytes, false)
                        : SafeCopier.ComputeSha256(path, cancelToken, onCumHashed, bufferPool);
                }
                return ComputeQuickSampleFingerprint(path, cancelToken, onDeltaBytesRead);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        private static string GetCachedTargetFingerprint(
            string targetPath,
            bool isDeep,
            Dictionary<string, string> cache,
            object cacheLock,
            CopyBufferPool bufferPool,
            CancellationToken cancelToken,
            Action<long> onDeltaBytesRead = null)
        {
            string cached;
            lock (cacheLock)
            {
                if (cache.TryGetValue(targetPath, out cached))
                    return cached;
            }
            string fp = ComputeFingerprint(targetPath, isDeep, bufferPool, cancelToken, false, onDeltaBytesRead);
            lock (cacheLock)
            {
                cache[targetPath] = fp ?? "";
            }
            return fp;
        }
    }
}
