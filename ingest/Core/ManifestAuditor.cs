using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace PuddingIngest.Core
{
    public enum ManifestFormat
    {
        Unknown = 0,
        Mhl = 1,
        Txt = 2,
        Csv = 3
    }

    public enum ManifestAuditItemState
    {
        Pending = 0,
        Checking = 1,
        Passed = 2,
        Missing = 3,
        SizeMismatch = 4,
        HashMismatch = 5,
        ReadError = 6,
        InvalidPath = 7
    }

    public sealed class ManifestExpectedEntry
    {
        public string RelativePath { get; set; }
        public long ExpectedSizeBytes { get; set; }
        public string ExpectedSha256 { get; set; }
    }

    public sealed class ManifestParseResult
    {
        public string ManifestPath { get; set; }
        public ManifestFormat Format { get; set; }
        public bool IsSecondaryManifest { get; set; }
        public List<ManifestExpectedEntry> Entries { get; set; }
        public int SkippedNonVerifiedRows { get; set; }
        public string ParseWarning { get; set; }

        public ManifestParseResult()
        {
            Entries = new List<ManifestExpectedEntry>();
        }

        public string FormatLabel
        {
            get
            {
                switch (Format)
                {
                    case ManifestFormat.Mhl: return "ASC MHL";
                    case ManifestFormat.Txt: return "TXT 校验清单";
                    case ManifestFormat.Csv: return "CSV 清单";
                    default: return "未知格式";
                }
            }
        }
    }

    public sealed class ManifestAuditItemResult
    {
        public int Index { get; set; }
        public string RelativePath { get; set; }
        public string FullPath { get; set; }
        public long ExpectedSizeBytes { get; set; }
        public long ActualSizeBytes { get; set; }
        public string ExpectedSha256 { get; set; }
        public string ActualSha256 { get; set; }
        public ManifestAuditItemState State { get; set; }
        public string DetailMessage { get; set; }
        public bool UsedDirectPhysicalRead { get; set; }

        public bool IsAnomaly
        {
            get
            {
                return State == ManifestAuditItemState.Missing
                    || State == ManifestAuditItemState.SizeMismatch
                    || State == ManifestAuditItemState.HashMismatch
                    || State == ManifestAuditItemState.ReadError
                    || State == ManifestAuditItemState.InvalidPath;
            }
        }
    }

    public sealed class ManifestAuditProgress
    {
        public int TotalFiles { get; set; }
        public int CompletedFiles { get; set; }
        public int PassedCount { get; set; }
        public int MissingCount { get; set; }
        public int SizeMismatchCount { get; set; }
        public int HashMismatchCount { get; set; }
        public int ReadErrorCount { get; set; }
        public int InvalidPathCount { get; set; }
        public long TotalBytes { get; set; }
        public long ProcessedBytes { get; set; }
        public double SpeedBytesPerSec { get; set; }
        public double EtaSeconds { get; set; }
        public double ElapsedSeconds { get; set; }
        public string CurrentFileRelPath { get; set; }
        public ManifestAuditItemResult LatestCompletedItem { get; set; }

        public int AnomalyCount
        {
            get { return MissingCount + SizeMismatchCount + HashMismatchCount + ReadErrorCount + InvalidPathCount; }
        }
    }

    public sealed class ManifestAuditResult
    {
        public string AuditRootDir { get; set; }
        public string ManifestPath { get; set; }
        public ManifestFormat ManifestFormat { get; set; }
        public StorageMediaKind StorageMedia { get; set; }
        public int WorkerCount { get; set; }
        public bool UsedDirectPhysicalRead { get; set; }
        public bool WasCancelled { get; set; }
        public int TotalFiles { get; set; }
        public int CompletedFiles { get; set; }
        public int PassedCount { get; set; }
        public int MissingCount { get; set; }
        public int SizeMismatchCount { get; set; }
        public int HashMismatchCount { get; set; }
        public int ReadErrorCount { get; set; }
        public int InvalidPathCount { get; set; }
        public long TotalBytes { get; set; }
        public long ProcessedBytes { get; set; }
        public double ElapsedSeconds { get; set; }
        public DateTime StartedAtLocal { get; set; }
        public DateTime FinishedAtLocal { get; set; }
        public List<ManifestAuditItemResult> Items { get; set; }

        public ManifestAuditResult()
        {
            Items = new List<ManifestAuditItemResult>();
        }

        public int AnomalyCount
        {
            get { return MissingCount + SizeMismatchCount + HashMismatchCount + ReadErrorCount + InvalidPathCount; }
        }

        public bool AllPassed
        {
            get { return !WasCancelled && TotalFiles > 0 && CompletedFiles == TotalFiles && PassedCount == TotalFiles && AnomalyCount == 0; }
        }

        public double AverageSpeedBytesPerSec
        {
            get { return ElapsedSeconds > 0.05 ? (ProcessedBytes / ElapsedSeconds) : 0.0; }
        }
    }

    public sealed class AuditPauseController : IDisposable
    {
        private readonly ManualResetEventSlim _gate = new ManualResetEventSlim(true);
        private readonly Stopwatch _activeSw = new Stopwatch();
        private readonly object _lock = new object();
        private bool _isPaused = false;
        private bool _disposed = false;

        public bool IsPaused
        {
            get { lock (_lock) { return _isPaused; } }
        }

        public double ActiveElapsedSeconds
        {
            get { lock (_lock) { return _activeSw.Elapsed.TotalSeconds; } }
        }

        public void StartTiming()
        {
            lock (_lock)
            {
                if (!_disposed && !_isPaused && !_activeSw.IsRunning)
                    _activeSw.Start();
            }
        }

        public void StopTiming()
        {
            lock (_lock)
            {
                if (_activeSw.IsRunning)
                    _activeSw.Stop();
            }
        }

        public void Pause()
        {
            lock (_lock)
            {
                if (_disposed || _isPaused) return;
                _isPaused = true;
                if (_activeSw.IsRunning) _activeSw.Stop();
                _gate.Reset();
            }
        }

        public void Resume()
        {
            lock (_lock)
            {
                if (_disposed || !_isPaused) return;
                _isPaused = false;
                if (!_activeSw.IsRunning) _activeSw.Start();
                _gate.Set();
            }
        }

        public void WaitIfPaused(CancellationToken cancelToken)
        {
            if (_disposed) return;
            if (!_gate.IsSet)
                _gate.Wait(cancelToken);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_activeSw.IsRunning) _activeSw.Stop();
                try { _gate.Set(); } catch { }
                try { _gate.Dispose(); } catch { }
            }
        }
    }

    /// <summary>
    /// Post-archive manifest discovery, safe multi-format parsing (ASC MHL / TXT / CSV),
    /// path-traversal enforcement, and physical direct-read SHA-256 health auditing.
    /// </summary>
    public static class ManifestAuditor
    {
        private static readonly string[] SupportedExtensions = new string[] { ".mhl", ".txt", ".csv" };

        public static bool IsValidSha256Hex(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 64)
                return false;
            for (int i = 0; i < 64; i++)
            {
                char c = value[i];
                bool ok = (c >= '0' && c <= '9')
                    || (c >= 'a' && c <= 'f')
                    || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        public static ManifestFormat DetectFormat(string manifestPath)
        {
            if (string.IsNullOrWhiteSpace(manifestPath))
                return ManifestFormat.Unknown;
            string ext = "";
            try { ext = Path.GetExtension(manifestPath) ?? ""; } catch { }
            if (string.Equals(ext, ".mhl", StringComparison.OrdinalIgnoreCase)) return ManifestFormat.Mhl;
            if (string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase)) return ManifestFormat.Txt;
            if (string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase)) return ManifestFormat.Csv;
            return ManifestFormat.Unknown;
        }

        /// <summary>
        /// Safely resolves a manifest relative path strictly inside auditRootDir, rejecting rooted paths,
        /// drive letters, Win32 device prefixes, and ".." directory traversal escapes.
        /// </summary>
        public static bool TryResolveSafeFilePath(string auditRootDir, string relativePath, out string fullPath)
        {
            fullPath = "";
            if (string.IsNullOrWhiteSpace(auditRootDir) || string.IsNullOrWhiteSpace(relativePath))
                return false;

            string rel = relativePath.Trim().Replace('/', '\\');
            if (rel.StartsWith("\\", StringComparison.Ordinal)
                || rel.StartsWith("\\\\", StringComparison.Ordinal)
                || rel.IndexOf(':') >= 0
                || rel.IndexOf('\0') >= 0)
            {
                return false;
            }

            try
            {
                string normRoot = IngestSourceEntry.NormalizeSourceKey(auditRootDir);
                if (string.IsNullOrEmpty(normRoot)) return false;
                if (Path.IsPathRooted(rel)) return false;

                string rootPrefix = normRoot.EndsWith("\\", StringComparison.Ordinal) ? normRoot : (normRoot + "\\");
                string combined = Path.GetFullPath(Path.Combine(rootPrefix, rel));
                if (!combined.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (string.Equals(combined.TrimEnd('\\'), normRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return false;

                fullPath = combined;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsReadableMhl(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return false;
                if (new FileInfo(path).Length <= 32)
                    return false;
                ManifestParseResult probe = new ManifestParseResult
                {
                    ManifestPath = path,
                    Format = ManifestFormat.Mhl
                };
                ParseMhl(path, probe);
                return probe.Entries.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Resolves the best manifest file for an archive directory:
        /// 1) If recordedReportPath exists inside targetDir, prefers its sibling .mhl (if valid), then recordedReportPath itself, then sibling .csv.
        /// 2) Otherwise discovers the latest Pudding / NXIngest manifest (.mhl -> .txt -> .csv) in targetDir root.
        /// </summary>
        public static string ResolveBestManifestPath(string targetDir, string recordedReportPath)
        {
            if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
                return "";

            string normRoot = IngestSourceEntry.NormalizeSourceKey(targetDir);
            string rootPrefix = normRoot.EndsWith("\\", StringComparison.Ordinal) ? normRoot : (normRoot + "\\");

            if (!string.IsNullOrWhiteSpace(recordedReportPath))
            {
                try
                {
                    string fullRec = Path.GetFullPath(recordedReportPath.Trim());
                    bool insideRoot = fullRec.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase);
                    if (insideRoot)
                    {
                        string baseNoExt = Path.Combine(
                            Path.GetDirectoryName(fullRec) ?? normRoot,
                            Path.GetFileNameWithoutExtension(fullRec) ?? "");

                        // Prefer structured ASC MHL sibling when present and parseable
                        string mhlSibling = baseNoExt + ".mhl";
                        if (IsReadableMhl(mhlSibling))
                            return mhlSibling;

                        if (File.Exists(fullRec))
                        {
                            if (!string.Equals(Path.GetExtension(fullRec), ".mhl", StringComparison.OrdinalIgnoreCase) || IsReadableMhl(fullRec))
                                return fullRec;
                        }

                        string txtSibling = baseNoExt + ".txt";
                        if (File.Exists(txtSibling))
                            return txtSibling;

                        string csvSibling = baseNoExt + ".csv";
                        if (File.Exists(csvSibling))
                            return csvSibling;
                    }
                }
                catch { }
            }

            // Fallback: discover newest manifest inside targetDir root (preferring parseable .mhl, then .txt, then .csv)
            try
            {
                string[] files = Directory.GetFiles(normRoot, "*", SearchOption.TopDirectoryOnly);
                for (int tier = 0; tier < SupportedExtensions.Length; tier++)
                {
                    string wantExt = SupportedExtensions[tier];
                    bool isMhlTier = string.Equals(wantExt, ".mhl", StringComparison.OrdinalIgnoreCase);
                    List<KeyValuePair<DateTime, string>> tierMatches = new List<KeyValuePair<DateTime, string>>();
                    for (int i = 0; i < files.Length; i++)
                    {
                        string f = files[i];
                        string ext = Path.GetExtension(f) ?? "";
                        if (!string.Equals(ext, wantExt, StringComparison.OrdinalIgnoreCase))
                            continue;
                        string name = Path.GetFileName(f) ?? "";
                        bool isManifestName = isMhlTier
                            || name.StartsWith("Pudding_校验清单", StringComparison.OrdinalIgnoreCase)
                            || name.StartsWith("NXIngest_校验清单", StringComparison.OrdinalIgnoreCase)
                            || name.StartsWith("Pudding_Manifest", StringComparison.OrdinalIgnoreCase)
                            || name.StartsWith("NXIngest_Manifest", StringComparison.OrdinalIgnoreCase);
                        if (!isManifestName)
                            continue;
                        DateTime wt = DateTime.MinValue;
                        try { wt = File.GetLastWriteTimeUtc(f); } catch { }
                        tierMatches.Add(new KeyValuePair<DateTime, string>(wt, f));
                    }
                    if (tierMatches.Count > 0)
                    {
                        tierMatches.Sort(delegate(KeyValuePair<DateTime, string> a, KeyValuePair<DateTime, string> b)
                        {
                            return b.Key.CompareTo(a.Key);
                        });
                        for (int m = 0; m < tierMatches.Count; m++)
                        {
                            string cand = tierMatches[m].Value;
                            if (!isMhlTier || IsReadableMhl(cand))
                                return cand;
                        }
                    }
                }
            }
            catch { }

            return "";
        }

        /// <summary>
        /// Parses an ASC MHL (.mhl), Pudding/NXIngest text (.txt), or CSV (.csv) manifest into expected file entries.
        /// </summary>
        public static ManifestParseResult ParseManifest(string manifestPath, string auditRootDir, bool isSecondaryDisk)
        {
            ManifestParseResult res = new ManifestParseResult
            {
                ManifestPath = manifestPath ?? "",
                Format = DetectFormat(manifestPath),
                IsSecondaryManifest = isSecondaryDisk
            };

            if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
            {
                res.ParseWarning = "未找到校验清单文件。";
                return res;
            }

            if (res.Format == ManifestFormat.Mhl)
            {
                ParseMhl(manifestPath, res);
            }
            else if (res.Format == ManifestFormat.Txt)
            {
                ParseTxt(manifestPath, isSecondaryDisk, res);
            }
            else if (res.Format == ManifestFormat.Csv)
            {
                ParseCsv(manifestPath, auditRootDir, isSecondaryDisk, res);
            }
            else
            {
                res.ParseWarning = "不支持的清单格式（仅支持 .mhl / .txt / .csv）。";
            }

            return res;
        }

        private static void ParseMhl(string manifestPath, ManifestParseResult res)
        {
            XmlReaderSettings settings = new XmlReaderSettings();
            settings.DtdProcessing = DtdProcessing.Prohibit;
            settings.XmlResolver = null;
            settings.IgnoreComments = true;
            settings.IgnoreWhitespace = true;
            settings.MaxCharactersFromEntities = 0;
            settings.MaxCharactersInDocument = 64L * 1024L * 1024L;

            Dictionary<string, int> relToIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            using (FileStream fs = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (XmlReader reader = XmlReader.Create(fs, settings))
            {
                bool insideHash = false;
                string activeLeafTag = null;
                StringBuilder leafText = new StringBuilder();
                string curFile = null;
                long curSize = -1;
                string curSha256 = null;

                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        string local = reader.LocalName ?? "";
                        if (string.Equals(local, "hash", StringComparison.OrdinalIgnoreCase))
                        {
                            insideHash = true;
                            activeLeafTag = null;
                            leafText.Length = 0;
                            curFile = null;
                            curSize = -1;
                            curSha256 = null;
                        }
                        else if (insideHash && !reader.IsEmptyElement)
                        {
                            if (string.Equals(local, "file", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(local, "size", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(local, "sha256", StringComparison.OrdinalIgnoreCase))
                            {
                                activeLeafTag = local;
                                leafText.Length = 0;
                            }
                        }
                    }
                    else if (reader.NodeType == XmlNodeType.Text || reader.NodeType == XmlNodeType.CDATA)
                    {
                        if (insideHash && activeLeafTag != null)
                            leafText.Append(reader.Value);
                    }
                    else if (reader.NodeType == XmlNodeType.EndElement)
                    {
                        string local = reader.LocalName ?? "";
                        if (insideHash && activeLeafTag != null && string.Equals(local, activeLeafTag, StringComparison.OrdinalIgnoreCase))
                        {
                            string val = leafText.ToString();
                            if (string.Equals(activeLeafTag, "file", StringComparison.OrdinalIgnoreCase))
                            {
                                curFile = val;
                            }
                            else if (string.Equals(activeLeafTag, "size", StringComparison.OrdinalIgnoreCase))
                            {
                                long parsedSz;
                                if (long.TryParse((val ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedSz) && parsedSz >= 0)
                                    curSize = parsedSz;
                            }
                            else if (string.Equals(activeLeafTag, "sha256", StringComparison.OrdinalIgnoreCase))
                            {
                                curSha256 = (val ?? "").Trim();
                            }
                            activeLeafTag = null;
                            leafText.Length = 0;
                        }
                        else if (insideHash && string.Equals(local, "hash", StringComparison.OrdinalIgnoreCase))
                        {
                            insideHash = false;
                            activeLeafTag = null;
                            leafText.Length = 0;
                            AddParsedEntry(res, relToIdx, curFile, curSize, curSha256);
                        }
                    }
                }
            }
        }

        private static void ParseTxt(string manifestPath, bool isSecondaryDisk, ManifestParseResult res)
        {
            string[] lines = File.ReadAllLines(manifestPath, Encoding.UTF8);
            bool hasSecondaryColumn = false;
            bool inTable = false;
            bool manifestDeclaresSecondary = isSecondaryDisk;
            Dictionary<string, int> relToIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i] ?? "";
                string trimmed = line.Trim();
                if (!inTable)
                {
                    if (trimmed.IndexOf("副盘镜像备份 (SECONDARY)", StringComparison.OrdinalIgnoreCase) >= 0)
                        manifestDeclaresSecondary = true;
                    if (trimmed.StartsWith("SHA-256", StringComparison.OrdinalIgnoreCase)
                        && trimmed.IndexOf("副盘状态", StringComparison.Ordinal) >= 0)
                    {
                        hasSecondaryColumn = true;
                    }
                    else if (trimmed.StartsWith("----", StringComparison.Ordinal))
                    {
                        inTable = true;
                    }
                    continue;
                }

                if (trimmed.Length == 0 || trimmed.StartsWith("====", StringComparison.Ordinal))
                    continue;

                int expectedCols = hasSecondaryColumn ? 5 : 4;
                string[] parts = SplitPipeDelimited(line, expectedCols);
                if (parts == null || parts.Length < expectedCols)
                    continue;

                string sha = (parts[0] ?? "").Trim();
                string statusCol = (parts[1] ?? "").Trim();
                string secStatusCol = hasSecondaryColumn ? (parts[2] ?? "").Trim() : "";
                string sizeStr = (parts[hasSecondaryColumn ? 3 : 2] ?? "").Trim();
                string relPath = (parts[hasSecondaryColumn ? 4 : 3] ?? "").Trim();

                if (!IsValidSha256Hex(sha))
                {
                    res.SkippedNonVerifiedRows++;
                    continue;
                }

                if (IsExcludedAuditStatus(statusCol, false))
                {
                    res.SkippedNonVerifiedRows++;
                    continue;
                }
                if (manifestDeclaresSecondary && hasSecondaryColumn && IsExcludedAuditStatus(secStatusCol, true))
                {
                    res.SkippedNonVerifiedRows++;
                    continue;
                }

                long sz = -1;
                string cleanSize = sizeStr.Replace(",", "").Replace(" ", "");
                long parsedSz;
                if (long.TryParse(cleanSize, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedSz) && parsedSz >= 0)
                    sz = parsedSz;

                AddParsedEntry(res, relToIdx, relPath, sz, sha);
            }
            res.IsSecondaryManifest = manifestDeclaresSecondary;
        }

        private static string[] SplitPipeDelimited(string line, int maxParts)
        {
            List<string> parts = new List<string>(maxParts);
            int start = 0;
            for (int k = 0; k < maxParts - 1; k++)
            {
                int sep = line.IndexOf(" | ", start, StringComparison.Ordinal);
                if (sep < 0)
                    return null;
                parts.Add(line.Substring(start, sep - start));
                start = sep + 3;
            }
            parts.Add(line.Substring(start));
            return parts.ToArray();
        }

        private static void ParseCsv(string manifestPath, string auditRootDir, bool isSecondaryDisk, ManifestParseResult res)
        {
            string[] lines = File.ReadAllLines(manifestPath, Encoding.UTF8);
            if (lines.Length <= 1) return;

            List<string> header = ParseCsvLine(lines[0]);
            int idxRel = FindHeaderIndex(header, "RelativePath");
            int idxSize = FindHeaderIndex(header, "SizeBytes");
            int idxSha = FindHeaderIndex(header, "SHA256");
            int idxPriStatus = FindHeaderIndex(header, "PrimaryStatus");
            int idxSecStatus = FindHeaderIndex(header, "SecondaryStatus");
            int idxSecPath = FindHeaderIndex(header, "SecondaryPath");

            if (idxRel < 0 || idxSha < 0)
            {
                res.ParseWarning = "CSV 清单表头缺少 RelativePath 或 SHA256 列。";
                return;
            }

            string normSecRoot = isSecondaryDisk && !string.IsNullOrWhiteSpace(auditRootDir)
                ? IngestSourceEntry.NormalizeSourceKey(auditRootDir)
                : "";
            string secRootPrefix = !string.IsNullOrEmpty(normSecRoot)
                ? (normSecRoot.EndsWith("\\", StringComparison.Ordinal) ? normSecRoot : (normSecRoot + "\\"))
                : "";

            Dictionary<string, int> relToIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                List<string> cols = ParseCsvLine(lines[i]);
                if (cols.Count <= idxRel || cols.Count <= idxSha) continue;

                string sha = StripCsvFormulaNeutralizer(cols[idxSha]).Trim();
                if (!IsValidSha256Hex(sha))
                {
                    res.SkippedNonVerifiedRows++;
                    continue;
                }

                string priSt = (idxPriStatus >= 0 && idxPriStatus < cols.Count) ? StripCsvFormulaNeutralizer(cols[idxPriStatus]).Trim() : "";
                string secSt = (idxSecStatus >= 0 && idxSecStatus < cols.Count) ? StripCsvFormulaNeutralizer(cols[idxSecStatus]).Trim() : "";
                if (IsExcludedAuditStatus(priSt, false) || (isSecondaryDisk && IsExcludedAuditStatus(secSt, true)))
                {
                    res.SkippedNonVerifiedRows++;
                    continue;
                }

                string rel = StripCsvFormulaNeutralizer(cols[idxRel]).Trim();
                if (isSecondaryDisk && idxSecPath >= 0 && idxSecPath < cols.Count && !string.IsNullOrEmpty(secRootPrefix))
                {
                    string secFull = StripCsvFormulaNeutralizer(cols[idxSecPath]).Trim();
                    if (secFull.StartsWith(secRootPrefix, StringComparison.OrdinalIgnoreCase))
                        rel = secFull.Substring(secRootPrefix.Length);
                }

                long sz = -1;
                if (idxSize >= 0 && idxSize < cols.Count)
                {
                    long parsedSz;
                    if (long.TryParse(cols[idxSize].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedSz) && parsedSz >= 0)
                        sz = parsedSz;
                }

                AddParsedEntry(res, relToIdx, rel, sz, sha);
            }
        }

        private static bool IsExcludedAuditStatus(string status, bool isSecondaryColumn)
        {
            if (string.IsNullOrWhiteSpace(status)) return false;
            string s = status.Trim().ToUpperInvariant();
            if (s == "ERROR" || s == "ABORTED" || s == "FAILED" || s == "SECONDARY_ERROR" || s == "CIRCUIT_ABORTED")
                return true;
            if (isSecondaryColumn && (s == "PRIMARY_ONLY" || s == "-" || s == "NONE"))
                return true;
            return false;
        }

        private static string StripCsvFormulaNeutralizer(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.Length >= 2 && value[0] == '\'')
            {
                char second = value[1];
                if (second == '=' || second == '+' || second == '-' || second == '@' || second == '\t' || second == '\r')
                    return value.Substring(1);
            }
            return value;
        }

        private static int FindHeaderIndex(List<string> headers, string name)
        {
            for (int i = 0; i < headers.Count; i++)
            {
                string h = (headers[i] ?? "").Trim().TrimStart('\uFEFF');
                if (string.Equals(h, name, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private static List<string> ParseCsvLine(string line)
        {
            List<string> fields = new List<string>();
            if (line == null) return fields;
            StringBuilder sb = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                        {
                            sb.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                else
                {
                    if (c == '"')
                    {
                        inQuotes = true;
                    }
                    else if (c == ',')
                    {
                        fields.Add(sb.ToString());
                        sb.Length = 0;
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
            }
            fields.Add(sb.ToString());
            return fields;
        }

        private static void AddParsedEntry(
            ManifestParseResult res,
            Dictionary<string, int> relToIdx,
            string rawRelPath,
            long sizeBytes,
            string sha256)
        {
            if (string.IsNullOrWhiteSpace(rawRelPath) || !IsValidSha256Hex(sha256))
            {
                res.SkippedNonVerifiedRows++;
                return;
            }
            string cleanRel = rawRelPath.Trim().Replace('/', '\\');
            string normSha = sha256.Trim().ToLowerInvariant();
            ManifestExpectedEntry entry = new ManifestExpectedEntry
            {
                RelativePath = cleanRel,
                ExpectedSizeBytes = sizeBytes,
                ExpectedSha256 = normSha
            };

            int existingIdx;
            if (relToIdx.TryGetValue(cleanRel, out existingIdx))
            {
                res.Entries[existingIdx] = entry;
            }
            else
            {
                relToIdx[cleanRel] = res.Entries.Count;
                res.Entries.Add(entry);
            }
        }

        /// <summary>
        /// Executes a true physical SHA-256 audit against all entries in the parsed manifest.
        /// Automatically uses 1 sequential worker on HDD/USB/Network (zero head thrashing)
        /// and 2 workers on internal SSD/NVMe, bypassing Windows page cache when supported.
        /// </summary>
        public static ManifestAuditResult ExecuteAudit(
            string auditRootDir,
            ManifestParseResult parsed,
            CancellationToken cancelToken,
            Action<ManifestAuditProgress> progressCallback)
        {
            return ExecuteAudit(auditRootDir, parsed, cancelToken, null, progressCallback);
        }

        public static ManifestAuditResult ExecuteAudit(
            string auditRootDir,
            ManifestParseResult parsed,
            CancellationToken cancelToken,
            AuditPauseController pauseController,
            Action<ManifestAuditProgress> progressCallback)
        {
            ManifestAuditResult result = new ManifestAuditResult
            {
                AuditRootDir = auditRootDir ?? "",
                ManifestPath = parsed != null ? (parsed.ManifestPath ?? "") : "",
                ManifestFormat = parsed != null ? parsed.Format : ManifestFormat.Unknown,
                StartedAtLocal = DateTime.Now
            };

            if (parsed == null || parsed.Entries == null || parsed.Entries.Count == 0)
            {
                result.FinishedAtLocal = DateTime.Now;
                return result;
            }

            List<ManifestExpectedEntry> entries = parsed.Entries;
            result.TotalFiles = entries.Count;
            long totalBytes = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].ExpectedSizeBytes > 0)
                    totalBytes += entries[i].ExpectedSizeBytes;
            }
            result.TotalBytes = totalBytes;

            StorageMediaKind mediaKind = StorageMediaKind.Unknown;
            try { mediaKind = DriveService.QueryStorageMediaKind(auditRootDir); } catch { }
            result.StorageMedia = mediaKind;

            bool allowDirectNoBuffering = mediaKind != StorageMediaKind.Network;
            int workerCount = (mediaKind == StorageMediaKind.Ssd && entries.Count >= 4) ? 2 : 1;
            result.WorkerCount = workerCount;

            ManifestAuditItemResult[] itemResults = new ManifestAuditItemResult[entries.Count];
            Stopwatch wallSw = Stopwatch.StartNew();
            if (pauseController != null)
                pauseController.StartTiming();
            SlidingWindowSpeedMeter speedMeter = new SlidingWindowSpeedMeter(2.0, 0.15);
            object progressLock = new object();
            long lastEmitMs = -1000;

            int nextIdx = -1;
            int completedFiles = 0;
            int passedCount = 0;
            int missingCount = 0;
            int sizeMismatchCount = 0;
            int hashMismatchCount = 0;
            int readErrorCount = 0;
            int invalidPathCount = 0;
            long processedBytes = 0;
            int anyDirectReadFlag = 0;
            string activeFileRel = "";

            Func<double> getActiveSec = delegate
            {
                return pauseController != null ? pauseController.ActiveElapsedSeconds : wallSw.Elapsed.TotalSeconds;
            };

            Action<ManifestAuditItemResult, bool> emitProgress = delegate(ManifestAuditItemResult finishedItem, bool force)
            {
                if (progressCallback == null) return;
                if (!force && pauseController != null && pauseController.IsPaused) return;
                ManifestAuditProgress snap = null;
                lock (progressLock)
                {
                    long nowMs = wallSw.ElapsedMilliseconds;
                    if (!force && (nowMs - lastEmitMs) < 75)
                        return;
                    lastEmitMs = nowMs;
                    double nowSec = getActiveSec();
                    double speed = speedMeter.GetBytesPerSecond(nowSec);
                    long remBytes = Math.Max(0L, totalBytes - processedBytes);
                    double eta = (speed > 1024.0 && remBytes > 0) ? (remBytes / speed) : 0.0;

                    snap = new ManifestAuditProgress
                    {
                        TotalFiles = entries.Count,
                        CompletedFiles = completedFiles,
                        PassedCount = passedCount,
                        MissingCount = missingCount,
                        SizeMismatchCount = sizeMismatchCount,
                        HashMismatchCount = hashMismatchCount,
                        ReadErrorCount = readErrorCount,
                        InvalidPathCount = invalidPathCount,
                        TotalBytes = totalBytes,
                        ProcessedBytes = processedBytes,
                        SpeedBytesPerSec = speed,
                        EtaSeconds = eta,
                        ElapsedSeconds = nowSec,
                        CurrentFileRelPath = activeFileRel,
                        LatestCompletedItem = finishedItem
                    };
                }
                if (snap != null)
                {
                    try { progressCallback(snap); } catch { }
                }
            };

            using (AlignedNativeBufferPool nativePool = allowDirectNoBuffering ? new AlignedNativeBufferPool(AlignedNativeBufferPool.DefaultBufferSize, workerCount * 2) : null)
            {
                CopyBufferPool managedPool = new CopyBufferPool(4 * 1024 * 1024, workerCount * 2);

                Action workerLoop = delegate
                {
                    while (!cancelToken.IsCancellationRequested)
                    {
                        if (pauseController != null)
                            pauseController.WaitIfPaused(cancelToken);

                        int i = Interlocked.Increment(ref nextIdx);
                        if (i >= entries.Count)
                            break;

                        ManifestExpectedEntry exp = entries[i];
                        ManifestAuditItemResult item = new ManifestAuditItemResult
                        {
                            Index = i,
                            RelativePath = exp.RelativePath ?? "",
                            ExpectedSizeBytes = exp.ExpectedSizeBytes,
                            ActualSizeBytes = -1,
                            ExpectedSha256 = exp.ExpectedSha256 ?? "",
                            ActualSha256 = "",
                            State = ManifestAuditItemState.Checking
                        };

                        lock (progressLock)
                        {
                            activeFileRel = item.RelativePath;
                        }
                        emitProgress(null, false);

                        string resolvedFull;
                        if (!TryResolveSafeFilePath(auditRootDir, exp.RelativePath, out resolvedFull))
                        {
                            item.State = ManifestAuditItemState.InvalidPath;
                            item.DetailMessage = "清单路径越界或格式非法，已安全拦截";
                            itemResults[i] = item;
                            lock (progressLock)
                            {
                                completedFiles++;
                                invalidPathCount++;
                                if (exp.ExpectedSizeBytes > 0) processedBytes += exp.ExpectedSizeBytes;
                            }
                            emitProgress(item, true);
                            continue;
                        }

                        item.FullPath = resolvedFull;
                        if (!File.Exists(resolvedFull))
                        {
                            item.State = ManifestAuditItemState.Missing;
                            item.DetailMessage = "磁盘上未找到此归档文件（可能已被误删或移动）";
                            itemResults[i] = item;
                            lock (progressLock)
                            {
                                completedFiles++;
                                missingCount++;
                                if (exp.ExpectedSizeBytes > 0) processedBytes += exp.ExpectedSizeBytes;
                            }
                            emitProgress(item, true);
                            continue;
                        }

                        long actualSize = -1;
                        try
                        {
                            actualSize = new FileInfo(resolvedFull).Length;
                            item.ActualSizeBytes = actualSize;
                        }
                        catch (Exception exInfo)
                        {
                            item.State = ManifestAuditItemState.ReadError;
                            item.DetailMessage = "无法读取文件信息：" + exInfo.Message;
                            itemResults[i] = item;
                            lock (progressLock)
                            {
                                completedFiles++;
                                readErrorCount++;
                                if (exp.ExpectedSizeBytes > 0) processedBytes += exp.ExpectedSizeBytes;
                            }
                            emitProgress(item, true);
                            continue;
                        }

                        if (exp.ExpectedSizeBytes >= 0 && actualSize != exp.ExpectedSizeBytes)
                        {
                            item.State = ManifestAuditItemState.SizeMismatch;
                            item.DetailMessage = string.Format("文件大小异常（预期 {0:N0} B，实测 {1:N0} B）", exp.ExpectedSizeBytes, actualSize);
                            itemResults[i] = item;
                            lock (progressLock)
                            {
                                completedFiles++;
                                sizeMismatchCount++;
                                if (exp.ExpectedSizeBytes > 0) processedBytes += exp.ExpectedSizeBytes;
                            }
                            emitProgress(item, true);
                            continue;
                        }

                        long fileReported = 0;
                        Action<long> onFileProgress = delegate(long curFileBytes)
                        {
                            long delta = curFileBytes - fileReported;
                            if (delta > 0)
                            {
                                fileReported = curFileBytes;
                                lock (progressLock)
                                {
                                    processedBytes += delta;
                                    speedMeter.Record(getActiveSec(), delta);
                                }
                                emitProgress(null, false);
                            }
                            if (pauseController != null)
                                pauseController.WaitIfPaused(cancelToken);
                        };

                        try
                        {
                            string computedHash = null;
                            bool usedDirect = false;
                            if (allowDirectNoBuffering)
                            {
                                usedDirect = FastSha256Engine.TryComputeSha256NoBufferingZeroCopy(
                                    resolvedFull,
                                    cancelToken,
                                    onFileProgress,
                                    nativePool,
                                    out computedHash);
                            }

                            if (!usedDirect || string.IsNullOrEmpty(computedHash))
                            {
                                // Reset per-file delta counter if direct read returned false before finishing
                                if (fileReported > 0)
                                {
                                    lock (progressLock)
                                    {
                                        processedBytes = Math.Max(0L, processedBytes - fileReported);
                                    }
                                    fileReported = 0;
                                }
                                bool allowDoubleBuf = (mediaKind == StorageMediaKind.Ssd);
                                int chunkBytes = (mediaKind == StorageMediaKind.Ssd) ? (4 * 1024 * 1024) : (2 * 1024 * 1024);
                                computedHash = FastSha256Engine.ComputeSha256Buffered(
                                    resolvedFull,
                                    cancelToken,
                                    onFileProgress,
                                    managedPool,
                                    chunkBytes,
                                    allowDoubleBuf);
                                usedDirect = false;
                            }
                            else
                            {
                                Interlocked.Exchange(ref anyDirectReadFlag, 1);
                            }

                            item.UsedDirectPhysicalRead = usedDirect;
                            item.ActualSha256 = (computedHash ?? "").ToLowerInvariant();

                            // Reconcile any un-reported tail bytes for progress accuracy
                            long targetBytesForFile = exp.ExpectedSizeBytes > 0 ? exp.ExpectedSizeBytes : Math.Max(0L, actualSize);
                            if (targetBytesForFile > fileReported)
                            {
                                long rem = targetBytesForFile - fileReported;
                                fileReported = targetBytesForFile;
                                lock (progressLock)
                                {
                                    processedBytes += rem;
                                    speedMeter.Record(getActiveSec(), rem);
                                }
                            }

                            if (string.Equals(item.ActualSha256, exp.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                            {
                                item.State = ManifestAuditItemState.Passed;
                                item.DetailMessage = FormatShortHash(item.ActualSha256);
                                itemResults[i] = item;
                                lock (progressLock)
                                {
                                    completedFiles++;
                                    passedCount++;
                                }
                            }
                            else
                            {
                                item.State = ManifestAuditItemState.HashMismatch;
                                item.DetailMessage = string.Format("SHA-256 不一致（疑似静默坏块或文件内容已变）· 实测 {0}", FormatShortHash(item.ActualSha256));
                                itemResults[i] = item;
                                lock (progressLock)
                                {
                                    completedFiles++;
                                    hashMismatchCount++;
                                }
                            }
                            emitProgress(item, true);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception exIo)
                        {
                            long targetBytesForFile = exp.ExpectedSizeBytes > 0 ? exp.ExpectedSizeBytes : Math.Max(0L, actualSize);
                            long rem = Math.Max(0L, targetBytesForFile - fileReported);
                            item.State = ManifestAuditItemState.ReadError;
                            item.DetailMessage = "磁盘读取失败（可能存在物理坏道或权限问题）：" + exIo.Message;
                            itemResults[i] = item;
                            lock (progressLock)
                            {
                                completedFiles++;
                                readErrorCount++;
                                processedBytes += rem;
                            }
                            emitProgress(item, true);
                        }
                    }
                };

                try
                {
                    if (workerCount <= 1)
                    {
                        workerLoop();
                    }
                    else
                    {
                        Task[] tasks = new Task[workerCount];
                        for (int w = 0; w < workerCount; w++)
                            tasks[w] = Task.Run(workerLoop);
                        Task.WaitAll(tasks);
                    }
                }
                catch (OperationCanceledException)
                {
                    result.WasCancelled = true;
                }
                catch (AggregateException agg)
                {
                    bool allCancel = true;
                    foreach (Exception inner in agg.Flatten().InnerExceptions)
                    {
                        if (!(inner is OperationCanceledException))
                        {
                            allCancel = false;
                            break;
                        }
                    }
                    if (allCancel || cancelToken.IsCancellationRequested)
                        result.WasCancelled = true;
                    else
                        throw;
                }
            }

            if (cancelToken.IsCancellationRequested)
                result.WasCancelled = true;

            if (pauseController != null)
                pauseController.StopTiming();
            wallSw.Stop();
            result.ElapsedSeconds = getActiveSec();
            result.FinishedAtLocal = DateTime.Now;
            result.CompletedFiles = completedFiles;
            result.PassedCount = passedCount;
            result.MissingCount = missingCount;
            result.SizeMismatchCount = sizeMismatchCount;
            result.HashMismatchCount = hashMismatchCount;
            result.ReadErrorCount = readErrorCount;
            result.InvalidPathCount = invalidPathCount;
            result.ProcessedBytes = processedBytes;
            result.UsedDirectPhysicalRead = (anyDirectReadFlag != 0);

            for (int i = 0; i < entries.Count; i++)
            {
                if (itemResults[i] != null)
                {
                    result.Items.Add(itemResults[i]);
                }
                else
                {
                    result.Items.Add(new ManifestAuditItemResult
                    {
                        Index = i,
                        RelativePath = entries[i].RelativePath ?? "",
                        ExpectedSizeBytes = entries[i].ExpectedSizeBytes,
                        ActualSizeBytes = -1,
                        ExpectedSha256 = entries[i].ExpectedSha256 ?? "",
                        State = ManifestAuditItemState.Pending,
                        DetailMessage = "未校验（已中止）"
                    });
                }
            }

            emitProgress(null, true);
            return result;
        }

        public static string FormatShortHash(string hex)
        {
            if (string.IsNullOrEmpty(hex) || hex.Length < 20) return hex ?? "";
            return hex.Substring(0, 10) + "…" + hex.Substring(hex.Length - 8);
        }

        /// <summary>
        /// Writes a timestamped UTF-8 health-check report summarizing verdict, anomalies, and full per-file results.
        /// </summary>
        public static string WriteAuditReport(ManifestAuditResult result, string outputPath)
        {
            if (result == null) throw new ArgumentNullException("result");
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                outputPath = Path.Combine(result.AuditRootDir, "Pudding_体检报告_" + stamp + ".txt");
            }

            List<string> lines = new List<string>();
            lines.Add("================================================================================");
            lines.Add("Pudding Ingest 事后归档完整性体检报告 (SHA-256)");
            lines.Add("体检时间: " + result.FinishedAtLocal.ToString("yyyy-MM-dd HH:mm:ss"));
            lines.Add("归档目录: " + result.AuditRootDir);
            lines.Add("依据清单: " + result.ManifestPath);
            lines.Add("介质策略: " + DriveService.FormatStorageMediaKind(result.StorageMedia)
                + (result.UsedDirectPhysicalRead ? " · 物理介质直读 (绕过系统缓存)" : " · 顺序缓冲读取")
                + string.Format(" · {0} 线程", result.WorkerCount));
            string verdict = result.WasCancelled
                ? string.Format("已中止（已完成 {0} / {1}，已发现异常 {2}）", result.CompletedFiles, result.TotalFiles, result.AnomalyCount)
                : (result.AllPassed
                    ? string.Format("全部通过（{0} / {1} 文件 SHA-256 100% 完好无损）", result.PassedCount, result.TotalFiles)
                    : string.Format("检出异常！通过 {0} | 哈希损坏 {1} | 大小异常 {2} | 缺失 {3} | 读错 {4}",
                        result.PassedCount, result.HashMismatchCount, result.SizeMismatchCount, result.MissingCount, result.ReadErrorCount));
            lines.Add("体检结论: " + verdict);
            lines.Add(string.Format("校验数据: {0} / {1} | 总耗时: {2:0.1} 秒 | 平均速率: {3}/s",
                FormatUtilities.FormatBytes(result.ProcessedBytes),
                FormatUtilities.FormatBytes(result.TotalBytes),
                result.ElapsedSeconds,
                FormatUtilities.FormatBytes((long)Math.Max(0.0, result.AverageSpeedBytesPerSec))));
            lines.Add("================================================================================");

            if (result.AnomalyCount > 0)
            {
                lines.Add("");
                lines.Add("[异常明细]");
                for (int i = 0; i < result.Items.Count; i++)
                {
                    ManifestAuditItemResult it = result.Items[i];
                    if (!it.IsAnomaly) continue;
                    lines.Add(string.Format("  [{0}] {1} | {2}", FormatAuditStateTag(it.State), it.RelativePath, it.DetailMessage));
                    if (!string.IsNullOrEmpty(it.ExpectedSha256))
                        lines.Add("      预期 SHA-256: " + it.ExpectedSha256);
                    if (!string.IsNullOrEmpty(it.ActualSha256))
                        lines.Add("      实测 SHA-256: " + it.ActualSha256);
                }
            }

            lines.Add("");
            lines.Add("[完整校验清单]");
            lines.Add("状态         | 大小 (Bytes)   | 实测 SHA-256                                                     | 相对路径");
            lines.Add("--------------------------------------------------------------------------------");
            for (int i = 0; i < result.Items.Count; i++)
            {
                ManifestAuditItemResult it = result.Items[i];
                string tag = FormatAuditStateTag(it.State).PadRight(12);
                string sz = (it.ActualSizeBytes >= 0 ? it.ActualSizeBytes : it.ExpectedSizeBytes).ToString("N0").PadLeft(14);
                string sha = (!string.IsNullOrEmpty(it.ActualSha256) ? it.ActualSha256 : it.ExpectedSha256 ?? "").PadRight(64);
                lines.Add(string.Format("{0} | {1} | {2} | {3}", tag, sz, sha, it.RelativePath));
            }
            lines.Add("================================================================================");

            File.WriteAllLines(outputPath, lines.ToArray(), Encoding.UTF8);
            return outputPath;
        }

        public static string FormatAuditStateTag(ManifestAuditItemState state)
        {
            switch (state)
            {
                case ManifestAuditItemState.Passed: return "PASS";
                case ManifestAuditItemState.Missing: return "MISSING";
                case ManifestAuditItemState.SizeMismatch: return "SIZE_BAD";
                case ManifestAuditItemState.HashMismatch: return "CORRUPTED";
                case ManifestAuditItemState.ReadError: return "READ_ERR";
                case ManifestAuditItemState.InvalidPath: return "INVALID_PATH";
                case ManifestAuditItemState.Checking: return "CHECKING";
                default: return "PENDING";
            }
        }
    }
}
