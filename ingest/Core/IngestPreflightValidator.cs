using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PuddingIngest.Core
{
    public enum PathOverlapKind
    {
        None = 0,
        Equal = 1,
        TargetInsideSource = 2,
        SourceInsideTarget = 3
    }

    public enum DiskSpacePreflightSeverity
    {
        None = 0,
        Warning = 1,
        Blocking = 2
    }

    public sealed class DiskSpacePreflightIssue
    {
        public string DiskLabel { get; set; }
        public string VolumeRoot { get; set; }
        public DiskSpacePreflightSeverity Severity { get; set; }
        public DiskSpaceStatus SpaceStatus { get; set; }
        public long FreeBytes { get; set; }
        public long SelectedBytes { get; set; }
        public long OverwritePeakExtraBytes { get; set; }
        public long FixedReserveBytes { get; set; }
        public long PeakRequiredBytes { get; set; }
        public long ShortageBytes { get; set; }
        public long RemainingAfterPeakBytes { get; set; }
        public long LargestItemBytes { get; set; }
        public bool SharesVolumeWithPeer { get; set; }
        public bool TargetDirectoryExists { get; set; }
        public bool CanMaybeFitViaIncrementalSkip { get; set; }

        public DiskSpacePreflightIssue()
        {
            DiskLabel = "";
            VolumeRoot = "";
        }

        public bool IsBlocking { get { return Severity == DiskSpacePreflightSeverity.Blocking; } }
        public bool IsWarning { get { return Severity == DiskSpacePreflightSeverity.Warning; } }
    }

    public sealed class OversizedFileEntry
    {
        public MediaItem Item { get; set; }
        public string FileName { get; set; }
        public long SizeBytes { get; set; }
        public bool IsVoiceMemo { get; set; }
    }

    public sealed class FileSystemLimitIssue
    {
        public string DiskLabel { get; set; }
        public string VolumeRoot { get; set; }
        public string FileSystemName { get; set; }
        public long MaxFileBytes { get; set; }
        public List<OversizedFileEntry> OversizedEntries { get; set; }
        public long LargestFileBytes { get; set; }
        public string LargestFileName { get; set; }

        public FileSystemLimitIssue()
        {
            DiskLabel = "";
            VolumeRoot = "";
            FileSystemName = "";
            OversizedEntries = new List<OversizedFileEntry>();
            LargestFileName = "";
        }

        public int OversizedItemCount
        {
            get
            {
                HashSet<MediaItem> unique = new HashSet<MediaItem>();
                foreach (OversizedFileEntry e in OversizedEntries)
                {
                    if (e != null && e.Item != null)
                        unique.Add(e.Item);
                }
                return unique.Count > 0 ? unique.Count : OversizedEntries.Count;
            }
        }
    }

    public sealed class TargetWriteProbeResult
    {
        public bool CanWrite { get; set; }
        public string DiskLabel { get; set; }
        public string TargetDir { get; set; }
        public string ProbedDir { get; set; }
        public string ErrorSummary { get; set; }
        public string SystemError { get; set; }

        public TargetWriteProbeResult()
        {
            DiskLabel = "";
            TargetDir = "";
            ProbedDir = "";
            ErrorSummary = "";
            SystemError = "";
        }

        public string BuildShortMessage()
        {
            string label = string.IsNullOrEmpty(DiskLabel) ? "目标盘" : DiskLabel;
            if (!string.IsNullOrEmpty(ErrorSummary))
                return string.Format("{0}不可写入：{1}", label, ErrorSummary);
            return string.Format("{0}不可写入", label);
        }

        public string BuildDetailedBlockingDialogMessage()
        {
            string label = string.IsNullOrEmpty(DiskLabel) ? "目标盘" : DiskLabel;
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat("{0}当前无法写入，已拦截本次归档，未改动任何源文件：", label).AppendLine();
            sb.AppendLine();
            if (!string.IsNullOrEmpty(TargetDir))
                sb.AppendFormat("· 目标目录：{0}", TargetDir).AppendLine();
            if (!string.IsNullOrEmpty(ProbedDir) && !string.Equals(ProbedDir, TargetDir, StringComparison.OrdinalIgnoreCase))
                sb.AppendFormat("· 实际校验目录：{0}", ProbedDir).AppendLine();
            if (!string.IsNullOrEmpty(ErrorSummary))
                sb.AppendFormat("· 拦截原因：{0}", ErrorSummary).AppendLine();
            if (!string.IsNullOrEmpty(SystemError))
                sb.AppendFormat("· 系统返回：{0}", SystemError).AppendLine();
            sb.AppendLine();
            sb.Append("建议操作：请检查该文件夹的当前用户写入权限、磁盘是否处于只读/写保护状态，或更换其他可写目录后重试。");
            return sb.ToString();
        }
    }

    public sealed class PreflightCheckReport
    {
        public PathOverlapKind PrimarySourceOverlap { get; set; }
        public PathOverlapKind SecondarySourceOverlap { get; set; }
        public PathOverlapKind PrimarySecondaryOverlap { get; set; }
        public bool PrimarySecondarySamePhysicalDisk { get; set; }
        public bool PrimarySecondarySameVolume { get; set; }
        public FileSystemLimitIssue PrimaryFsIssue { get; set; }
        public FileSystemLimitIssue SecondaryFsIssue { get; set; }
        public DiskSpacePreflightIssue PrimarySpaceIssue { get; set; }
        public DiskSpacePreflightIssue SecondarySpaceIssue { get; set; }

        public bool HasPathOverlap
        {
            get
            {
                return PrimarySourceOverlap != PathOverlapKind.None
                    || SecondarySourceOverlap != PathOverlapKind.None
                    || PrimarySecondaryOverlap != PathOverlapKind.None;
            }
        }

        public bool HasFileSystemLimitIssue
        {
            get { return PrimaryFsIssue != null || SecondaryFsIssue != null; }
        }

        public bool HasBlockingSpaceError
        {
            get
            {
                return (PrimarySpaceIssue != null && PrimarySpaceIssue.IsBlocking)
                    || (SecondarySpaceIssue != null && SecondarySpaceIssue.IsBlocking);
            }
        }

        public bool HasSpaceWarning
        {
            get
            {
                return (PrimarySpaceIssue != null && PrimarySpaceIssue.IsWarning)
                    || (SecondarySpaceIssue != null && SecondarySpaceIssue.IsWarning);
            }
        }

        public bool HasBlockingError
        {
            get { return HasPathOverlap || HasFileSystemLimitIssue || HasBlockingSpaceError; }
        }

        public bool IsSecondaryPrimaryFocus
        {
            get
            {
                if (SecondarySourceOverlap != PathOverlapKind.None || PrimarySecondaryOverlap != PathOverlapKind.None)
                    return true;
                if (PrimarySourceOverlap != PathOverlapKind.None || PrimaryFsIssue != null)
                    return false;
                if (SecondaryFsIssue != null)
                    return true;
                if (PrimarySpaceIssue != null && PrimarySpaceIssue.IsBlocking)
                    return false;
                if (SecondarySpaceIssue != null && SecondarySpaceIssue.IsBlocking)
                    return true;
                if (PrimarySpaceIssue != null && PrimarySpaceIssue.IsWarning)
                    return false;
                if (SecondarySpaceIssue != null && SecondarySpaceIssue.IsWarning)
                    return true;
                return false;
            }
        }

        public List<MediaItem> GetUniqueOversizedItems()
        {
            List<MediaItem> list = new List<MediaItem>();
            HashSet<MediaItem> seen = new HashSet<MediaItem>();
            AppendUniqueItems(PrimaryFsIssue, seen, list);
            AppendUniqueItems(SecondaryFsIssue, seen, list);
            return list;
        }

        private static void AppendUniqueItems(FileSystemLimitIssue issue, HashSet<MediaItem> seen, List<MediaItem> dest)
        {
            if (issue == null || issue.OversizedEntries == null) return;
            foreach (OversizedFileEntry e in issue.OversizedEntries)
            {
                if (e != null && e.Item != null && seen.Add(e.Item))
                    dest.Add(e.Item);
            }
        }

        public string BuildShortStartHint()
        {
            if (PrimarySourceOverlap == PathOverlapKind.Equal)
                return "目标目录不能与源目录相同";
            if (PrimarySourceOverlap == PathOverlapKind.TargetInsideSource)
                return "目标目录不能在源目录内部";
            if (PrimarySourceOverlap == PathOverlapKind.SourceInsideTarget)
                return "源目录不能在目标目录内部";

            if (SecondarySourceOverlap == PathOverlapKind.Equal)
                return "副盘目录不能与源目录相同";
            if (SecondarySourceOverlap == PathOverlapKind.TargetInsideSource)
                return "副盘目录不能在源目录内部";
            if (SecondarySourceOverlap == PathOverlapKind.SourceInsideTarget)
                return "源目录不能在副盘目录内部";

            if (PrimarySecondaryOverlap == PathOverlapKind.Equal)
                return "副盘目录不能与主盘相同";
            if (PrimarySecondaryOverlap != PathOverlapKind.None)
                return "主盘与副盘目录不能互相嵌套";

            if (PrimaryFsIssue != null)
            {
                return string.Format("目标盘 {0} 不支持超 {1} 文件",
                    PrimaryFsIssue.FileSystemName,
                    IngestPreflightValidator.FormatLimitLabel(PrimaryFsIssue.MaxFileBytes));
            }
            if (SecondaryFsIssue != null)
            {
                return string.Format("副盘 {0} 不支持超 {1} 文件",
                    SecondaryFsIssue.FileSystemName,
                    IngestPreflightValidator.FormatLimitLabel(SecondaryFsIssue.MaxFileBytes));
            }
            if (PrimarySpaceIssue != null && PrimarySpaceIssue.IsBlocking)
            {
                return string.Format("目标盘空间严重不足（缺 {0}）",
                    FormatUtilities.FormatBytes(PrimarySpaceIssue.ShortageBytes));
            }
            if (SecondarySpaceIssue != null && SecondarySpaceIssue.IsBlocking)
            {
                return string.Format("副盘空间严重不足（缺 {0}）",
                    FormatUtilities.FormatBytes(SecondarySpaceIssue.ShortageBytes));
            }
            return "";
        }

        private static string FormatSpaceInlineWarning(DiskSpacePreflightIssue sp)
        {
            if (sp == null || sp.Severity == DiskSpacePreflightSeverity.None) return "";
            string extraNote = "";
            if (sp.SharesVolumeWithPeer && sp.OverwritePeakExtraBytes > 0)
                extraNote = "（同卷双份+覆盖临时峰值与余量）";
            else if (sp.SharesVolumeWithPeer)
                extraNote = "（主副盘同卷双份峰值与余量）";
            else if (sp.OverwritePeakExtraBytes > 0)
                extraNote = "（含校验覆盖临时副本峰值与余量）";

            if (sp.IsBlocking)
            {
                return string.Format("⛔ {0}（{1}）空间不足：可用 {2}，预计峰值需 {3}{4}，缺少 {5}，无法完成写入。",
                    sp.DiskLabel,
                    sp.VolumeRoot,
                    FormatUtilities.FormatBytes(sp.FreeBytes),
                    FormatUtilities.FormatBytes(sp.PeakRequiredBytes),
                    extraNote,
                    FormatUtilities.FormatBytes(sp.ShortageBytes));
            }
            if (sp.SpaceStatus == DiskSpaceStatus.Insufficient && sp.CanMaybeFitViaIncrementalSkip)
            {
                return string.Format("⚠ {0}（{1}）剩余 {2} 小于峰值需求 {3}{4}（差 {5}）；若目标已有部分一致文件可增量跳过，开始前将二次确认。",
                    sp.DiskLabel,
                    sp.VolumeRoot,
                    FormatUtilities.FormatBytes(sp.FreeBytes),
                    FormatUtilities.FormatBytes(sp.PeakRequiredBytes),
                    extraNote,
                    FormatUtilities.FormatBytes(sp.ShortageBytes));
            }
            return string.Format("⚠ {0}（{1}）写后仅剩约 {2}（低于 5 GB 安全阈值，峰值需求 {3}{4}）。",
                sp.DiskLabel,
                sp.VolumeRoot,
                FormatUtilities.FormatBytes(Math.Max(0L, sp.RemainingAfterPeakBytes)),
                FormatUtilities.FormatBytes(sp.PeakRequiredBytes),
                extraNote);
        }

        public string BuildPrimaryInlineWarning()
        {
            if (PrimarySourceOverlap == PathOverlapKind.Equal)
                return "⛔ 归档目标目录与源目录完全相同，存在自覆盖与安全剪切误删风险，请更换其他路径。";
            if (PrimarySourceOverlap == PathOverlapKind.TargetInsideSource)
                return "⛔ 归档目标目录位于源目录内部，拷贝或重扫会导致目录嵌套冲突，请选择源目录之外的路径。";
            if (PrimarySourceOverlap == PathOverlapKind.SourceInsideTarget)
                return "⛔ 当前源目录位于归档目标目录内部，可能覆盖或误删原始素材，请更换其他目标路径。";

            if (PrimaryFsIssue != null)
            {
                return string.Format("⛔ 目标盘（{0}）为 {1} 格式，单文件上限 {2}；已选 {3} 个超限文件（如 {4}，{5}）无法写入，建议改用 exFAT / NTFS 磁盘。",
                    PrimaryFsIssue.VolumeRoot,
                    PrimaryFsIssue.FileSystemName,
                    IngestPreflightValidator.FormatLimitLabel(PrimaryFsIssue.MaxFileBytes),
                    PrimaryFsIssue.OversizedItemCount,
                    PrimaryFsIssue.LargestFileName,
                    FormatUtilities.FormatBytes(PrimaryFsIssue.LargestFileBytes));
            }
            if (PrimarySpaceIssue != null && PrimarySpaceIssue.Severity != DiskSpacePreflightSeverity.None)
                return FormatSpaceInlineWarning(PrimarySpaceIssue);
            return "";
        }

        public string BuildSecondaryInlineWarning()
        {
            if (PrimarySecondaryOverlap == PathOverlapKind.Equal)
                return "⛔ 副盘镜像目录不能与主盘目录相同，请选择其他盘符或路径。";
            if (PrimarySecondaryOverlap != PathOverlapKind.None)
                return "⛔ 副盘镜像目录不能与主盘目录互相嵌套，请选择独立的目标路径。";

            if (SecondarySourceOverlap == PathOverlapKind.Equal)
                return "⛔ 副盘镜像目录与源目录完全相同，请更换其他路径。";
            if (SecondarySourceOverlap == PathOverlapKind.TargetInsideSource)
                return "⛔ 副盘镜像目录位于源目录内部，请选择源目录之外的路径。";
            if (SecondarySourceOverlap == PathOverlapKind.SourceInsideTarget)
                return "⛔ 源目录位于副盘镜像目录内部，请更换副盘目标路径。";

            if (SecondaryFsIssue != null)
            {
                return string.Format("⛔ 副盘（{0}）为 {1} 格式，单文件上限 {2}；已选 {3} 个超限文件（如 {4}，{5}）无法写入，建议改用 exFAT / NTFS 磁盘。",
                    SecondaryFsIssue.VolumeRoot,
                    SecondaryFsIssue.FileSystemName,
                    IngestPreflightValidator.FormatLimitLabel(SecondaryFsIssue.MaxFileBytes),
                    SecondaryFsIssue.OversizedItemCount,
                    SecondaryFsIssue.LargestFileName,
                    FormatUtilities.FormatBytes(SecondaryFsIssue.LargestFileBytes));
            }
            if (SecondarySpaceIssue != null && SecondarySpaceIssue.IsBlocking)
                return FormatSpaceInlineWarning(SecondarySpaceIssue);
            if (PrimarySecondarySamePhysicalDisk)
                return "⚠ 主盘与副盘位于同一物理磁盘，仅具备同盘多副本保护，不具备抗单盘硬件故障的物理冗余。";
            if (SecondarySpaceIssue != null && SecondarySpaceIssue.IsWarning)
                return FormatSpaceInlineWarning(SecondarySpaceIssue);
            return "";
        }

        public string BuildDetailedBlockingDialogMessage()
        {
            StringBuilder sb = new StringBuilder();
            if (HasPathOverlap)
            {
                string pWarn = BuildPrimaryInlineWarning();
                if (!string.IsNullOrEmpty(pWarn))
                    sb.AppendLine(pWarn.Replace("⛔ ", ""));
                string sWarn = BuildSecondaryInlineWarning();
                if (!string.IsNullOrEmpty(sWarn))
                    sb.AppendLine(sWarn.Replace("⛔ ", ""));
            }

            AppendFsIssueDetail(sb, PrimaryFsIssue);
            AppendFsIssueDetail(sb, SecondaryFsIssue);
            AppendSpaceBlockingDetail(sb, PrimarySpaceIssue);
            if (SecondarySpaceIssue != null && SecondarySpaceIssue.IsBlocking &&
                !(PrimarySpaceIssue != null && PrimarySpaceIssue.IsBlocking && PrimarySecondarySameVolume))
            {
                AppendSpaceBlockingDetail(sb, SecondarySpaceIssue);
            }
            return sb.ToString().Trim();
        }

        public string BuildSpaceConfirmationMessage()
        {
            StringBuilder sb = new StringBuilder();
            AppendSpaceWarningDetail(sb, PrimarySpaceIssue);
            if (SecondarySpaceIssue != null && SecondarySpaceIssue.IsWarning &&
                !(PrimarySpaceIssue != null && PrimarySpaceIssue.IsWarning && PrimarySecondarySameVolume))
            {
                AppendSpaceWarningDetail(sb, SecondarySpaceIssue);
            }
            if (sb.Length == 0) return "";
            sb.AppendLine();
            sb.Append("是否仍继续开始归档？");
            return sb.ToString().Trim();
        }

        private static void AppendSpaceBlockingDetail(StringBuilder sb, DiskSpacePreflightIssue sp)
        {
            if (sp == null || !sp.IsBlocking) return;
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendFormat("{0}（{1}）剩余空间严重不足，已拦截本次归档：\n", sp.DiskLabel, sp.VolumeRoot);
            sb.AppendFormat("  • 当前可用空间：{0}\n", FormatUtilities.FormatBytes(sp.FreeBytes));
            sb.AppendFormat("  • 预计峰值需求：{0}（选中素材 {1}", FormatUtilities.FormatBytes(sp.PeakRequiredBytes), FormatUtilities.FormatBytes(sp.SelectedBytes));
            if (sp.SharesVolumeWithPeer) sb.Append(" × 2 同卷双盘");
            if (sp.OverwritePeakExtraBytes > 0) sb.Append(" + 覆盖临时峰值 " + FormatUtilities.FormatBytes(sp.OverwritePeakExtraBytes));
            if (sp.FixedReserveBytes > 0) sb.Append(" + 安全余量 " + FormatUtilities.FormatBytes(sp.FixedReserveBytes));
            sb.AppendLine("）");
            sb.AppendFormat("  • 空间缺口：{0}\n", FormatUtilities.FormatBytes(sp.ShortageBytes));
            sb.AppendLine("请清理目标磁盘空间、取消勾选部分文件，或更换其他可用容量充足的目标目录。");
        }

        private static void AppendSpaceWarningDetail(StringBuilder sb, DiskSpacePreflightIssue sp)
        {
            if (sp == null || !sp.IsWarning) return;
            if (sb.Length > 0) sb.AppendLine();
            if (sp.SpaceStatus == DiskSpaceStatus.Insufficient && sp.CanMaybeFitViaIncrementalSkip)
            {
                sb.AppendFormat("{0}（{1}）当前可用 {2}，小于预计峰值需求 {3}（缺少 {4}）。\n",
                    sp.DiskLabel, sp.VolumeRoot,
                    FormatUtilities.FormatBytes(sp.FreeBytes),
                    FormatUtilities.FormatBytes(sp.PeakRequiredBytes),
                    FormatUtilities.FormatBytes(sp.ShortageBytes));
                sb.AppendLine("目标目录已存在，若其中包含大量相同文件可增量跳过，否则中途可能因磁盘满而中断。");
            }
            else
            {
                sb.AppendFormat("{0}（{1}）当前可用 {2}，预计峰值需求 {3}，写后仅剩约 {4}（低于 5 GB 安全阈值）。\n",
                    sp.DiskLabel, sp.VolumeRoot,
                    FormatUtilities.FormatBytes(sp.FreeBytes),
                    FormatUtilities.FormatBytes(sp.PeakRequiredBytes),
                    FormatUtilities.FormatBytes(Math.Max(0L, sp.RemainingAfterPeakBytes)));
            }
        }

        private static void AppendFsIssueDetail(StringBuilder sb, FileSystemLimitIssue issue)
        {
            if (issue == null) return;
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendFormat("{0}（{1}）文件系统为 {2}，单文件最大仅支持 {3}。\n本次选中的以下 {4} 个文件超过上限，拷贝会在上限处失败：\n",
                issue.DiskLabel,
                issue.VolumeRoot,
                issue.FileSystemName,
                IngestPreflightValidator.FormatLimitLabel(issue.MaxFileBytes),
                issue.OversizedEntries.Count);

            int shown = Math.Min(5, issue.OversizedEntries.Count);
            for (int i = 0; i < shown; i++)
            {
                OversizedFileEntry e = issue.OversizedEntries[i];
                sb.AppendFormat("  • {0}（{1}）\n", e.FileName, FormatUtilities.FormatBytes(e.SizeBytes));
            }
            if (issue.OversizedEntries.Count > shown)
                sb.AppendFormat("  … 其余 {0} 个超限文件\n", issue.OversizedEntries.Count - shown);
            sb.AppendLine("建议将目标盘更换或格式化为 exFAT / NTFS，或先取消勾选上述超大文件。");
        }
    }

    public static class IngestPreflightValidator
    {
        public const long Fat32MaxFileBytes = 4294967295L; // 4 GiB - 1 (0xFFFFFFFF)
        public const long Fat16MaxFileBytes = 2147483647L; // 2 GiB - 1 (0x7FFFFFFF)
        public const long FixedSpaceReserveFloorBytes = 64L * 1024 * 1024; // 64 MB manifest + FS metadata reserve
        public const long PerFileSpaceSlackBytes = 64L * 1024; // 64 KB cluster rounding & manifest line headroom
        public const long MaxOverwriteTransientPeakBytes = 512L * 1024 * 1024; // Cap single-file transient overwrite extra at 512 MB

        internal static bool AreOnSameVolumeRoot(string pathA, string pathB)
        {
            if (string.IsNullOrWhiteSpace(pathA) || string.IsNullOrWhiteSpace(pathB)) return false;
            try
            {
                string guidA = DriveService.GetVolumeGuidRootForPath(pathA);
                string guidB = DriveService.GetVolumeGuidRootForPath(pathB);
                if (!string.IsNullOrEmpty(guidA) && !string.IsNullOrEmpty(guidB))
                {
                    return string.Equals(guidA.TrimEnd('\\'), guidB.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                }
                string rootA = DriveService.GetVolumeDisplayRoot(pathA);
                string rootB = DriveService.GetVolumeDisplayRoot(pathB);
                if (string.IsNullOrEmpty(rootA) || string.IsNullOrEmpty(rootB)) return false;
                return string.Equals(rootA.TrimEnd('\\'), rootB.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static DiskSpacePreflightIssue EvaluateTargetDiskSpace(
            IList<MediaItem> selectedItems,
            string targetDir,
            string diskLabel,
            DuplicateFilePolicy duplicatePolicy,
            bool sharesVolumeWithPeer,
            long? freeBytesOverride,
            bool? targetDirExistsOverride)
        {
            if (selectedItems == null || selectedItems.Count == 0 || string.IsNullOrWhiteSpace(targetDir))
                return null;

            long freeBytes = freeBytesOverride.HasValue
                ? freeBytesOverride.Value
                : DriveService.GetDiskFreeBytes(targetDir);
            if (freeBytes < 0)
                return null;

            long selectedBytes = 0;
            long largestItemBytes = 0;
            long knownNewBytes = 0;
            bool hasAnyVerifyInfo = false;
            int validCount = 0;
            for (int i = 0; i < selectedItems.Count; i++)
            {
                MediaItem it = selectedItems[i];
                if (it == null) continue;
                validCount++;
                long sz = it.EffectiveTotalBytes;
                if (sz < 0) sz = 0;
                selectedBytes += sz;
                if (sz > largestItemBytes) largestItemBytes = sz;
                if (it.HasTargetVerifyState)
                {
                    hasAnyVerifyInfo = true;
                    if (it.TargetVerifyState == TargetVerifyState.Missing || it.TargetVerifyState == TargetVerifyState.Conflict)
                        knownNewBytes += sz;
                }
            }
            if (selectedBytes <= 0)
                return null;

            bool targetExists = targetDirExistsOverride.HasValue
                ? targetDirExistsOverride.Value
                : Directory.Exists(targetDir);

            long singleDiskReserve = Math.Max(FixedSpaceReserveFloorBytes, (long)validCount * PerFileSpaceSlackBytes);
            long fixedReserve = sharesVolumeWithPeer ? (singleDiskReserve * 2L) : singleDiskReserve;

            // In OverwriteVerified mode, old targets coexist briefly with verified .puddingpart temp files
            // before atomic replacement; reserve transient peak headroom (up to 512 MB) so tight disks are caught upfront.
            long overwriteExtra = (duplicatePolicy == DuplicateFilePolicy.OverwriteVerified && targetExists)
                ? Math.Min(largestItemBytes, MaxOverwriteTransientPeakBytes)
                : 0L;

            long baseNeed = sharesVolumeWithPeer ? (selectedBytes * 2L) : selectedBytes;
            long peakRequired = baseNeed + overwriteExtra + fixedReserve;

            DiskSpaceAssessment assess = DriveService.EvaluateDiskSpace(
                freeBytes,
                peakRequired,
                DriveService.GetVolumeDisplayRoot(targetDir));

            DiskSpacePreflightIssue issue = new DiskSpacePreflightIssue
            {
                DiskLabel = string.IsNullOrEmpty(diskLabel) ? "目标盘" : diskLabel,
                VolumeRoot = assess.VolumeLabel,
                SpaceStatus = assess.Status,
                FreeBytes = freeBytes,
                SelectedBytes = selectedBytes,
                OverwritePeakExtraBytes = overwriteExtra,
                FixedReserveBytes = fixedReserve,
                PeakRequiredBytes = peakRequired,
                ShortageBytes = assess.ShortageBytes,
                RemainingAfterPeakBytes = assess.RemainingAfterBytes,
                LargestItemBytes = largestItemBytes,
                SharesVolumeWithPeer = sharesVolumeWithPeer,
                TargetDirectoryExists = targetExists
            };

            if (assess.Status == DiskSpaceStatus.Insufficient)
            {
                // Incremental skip can only rescue an insufficient-space batch when:
                // 1) Duplicate policy allows skipping identical existing files,
                // 2) Target directory already exists (so pre-existing files may be skipped),
                // 3) Free space can at least hold the single largest file + reserve,
                // 4) If target verification already ran, even the confirmed-New subset fits.
                bool knownNewAlreadyOverflows = hasAnyVerifyInfo && (knownNewBytes + fixedReserve > freeBytes);
                bool canSkipRescue = (duplicatePolicy == DuplicateFilePolicy.SkipIdenticalRenameConflict)
                    && targetExists
                    && !sharesVolumeWithPeer
                    && !knownNewAlreadyOverflows
                    && (freeBytes >= largestItemBytes + singleDiskReserve);
                issue.CanMaybeFitViaIncrementalSkip = canSkipRescue;
                issue.Severity = canSkipRescue
                    ? DiskSpacePreflightSeverity.Warning
                    : DiskSpacePreflightSeverity.Blocking;
                return issue;
            }

            if (assess.Status == DiskSpaceStatus.LowHeadroom)
            {
                issue.Severity = DiskSpacePreflightSeverity.Warning;
                return issue;
            }

            issue.Severity = DiskSpacePreflightSeverity.None;
            return null;
        }

        public static string NormalizeDirForComparison(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string canonical = DriveService.ResolveCanonicalPathForComparison(path);
                if (string.IsNullOrWhiteSpace(canonical)) return "";
                string trimmed = canonical.Trim().Replace('/', '\\');
                // ResolveCanonicalPathForComparison returns Win32 VOLUME_NAME_GUID paths (\\?\Volume{...}\...).
                // Normalize them directly without passing \\?\ through Path.GetFullPath (which throws under legacy path quirks).
                if (trimmed.StartsWith("\\\\?\\Volume{", StringComparison.OrdinalIgnoreCase))
                {
                    int braceEnd = trimmed.IndexOf('}');
                    if (braceEnd > 0)
                    {
                        string volRoot = trimmed.Substring(0, braceEnd + 1) + "\\";
                        if (trimmed.Length <= volRoot.Length)
                            return volRoot;
                        return trimmed.TrimEnd('\\');
                    }
                }
                string full = Path.GetFullPath(trimmed);
                string root = Path.GetPathRoot(full) ?? "";
                if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                {
                    if (!full.EndsWith("\\", StringComparison.Ordinal))
                        full = full + "\\";
                    return full;
                }
                return full.TrimEnd('\\');
            }
            catch
            {
                return path.Trim().Replace('/', '\\').TrimEnd('\\');
            }
        }

        public static PathOverlapKind CheckPathOverlap(string sourceDir, string targetDir)
        {
            if (string.IsNullOrWhiteSpace(sourceDir) || string.IsNullOrWhiteSpace(targetDir))
                return PathOverlapKind.None;

            string normSrc = NormalizeDirForComparison(sourceDir);
            string normDst = NormalizeDirForComparison(targetDir);
            if (string.IsNullOrEmpty(normSrc) || string.IsNullOrEmpty(normDst))
                return PathOverlapKind.None;

            if (string.Equals(normSrc, normDst, StringComparison.OrdinalIgnoreCase))
                return PathOverlapKind.Equal;

            string srcPrefix = normSrc.EndsWith("\\", StringComparison.Ordinal) ? normSrc : (normSrc + "\\");
            if (normDst.StartsWith(srcPrefix, StringComparison.OrdinalIgnoreCase))
                return PathOverlapKind.TargetInsideSource;

            string dstPrefix = normDst.EndsWith("\\", StringComparison.Ordinal) ? normDst : (normDst + "\\");
            if (normSrc.StartsWith(dstPrefix, StringComparison.OrdinalIgnoreCase))
                return PathOverlapKind.SourceInsideTarget;

            return PathOverlapKind.None;
        }

        public static long GetFileSystemMaxFileBytes(string fileSystemName)
        {
            if (string.IsNullOrWhiteSpace(fileSystemName)) return -1L;
            string fs = fileSystemName.Trim().ToUpperInvariant();
            if (fs == "FAT32") return Fat32MaxFileBytes;
            if (fs == "FAT" || fs == "FAT16" || fs == "FAT12") return Fat16MaxFileBytes;
            return -1L;
        }

        public static string FormatLimitLabel(long maxBytes)
        {
            if (maxBytes == Fat32MaxFileBytes) return "4 GB";
            if (maxBytes == Fat16MaxFileBytes) return "2 GB";
            return FormatUtilities.FormatBytes(maxBytes);
        }

        public static FileSystemLimitIssue CheckFileSystemLimits(
            IList<MediaItem> selectedItems,
            string targetDir,
            string diskLabel,
            string overrideFileSystemName)
        {
            if (selectedItems == null || selectedItems.Count == 0 || string.IsNullOrWhiteSpace(targetDir))
                return null;

            string fsName = !string.IsNullOrWhiteSpace(overrideFileSystemName)
                ? overrideFileSystemName.Trim()
                : DriveService.GetVolumeFileSystemName(targetDir);

            long maxBytes = GetFileSystemMaxFileBytes(fsName);
            if (maxBytes <= 0) return null;

            FileSystemLimitIssue issue = null;
            foreach (MediaItem it in selectedItems)
            {
                if (it == null) continue;
                if (it.SizeBytes > maxBytes)
                {
                    if (issue == null)
                    {
                        issue = CreateIssue(diskLabel, targetDir, fsName, maxBytes);
                    }
                    issue.OversizedEntries.Add(new OversizedFileEntry
                    {
                        Item = it,
                        FileName = it.FileName ?? Path.GetFileName(it.SourcePath) ?? "",
                        SizeBytes = it.SizeBytes,
                        IsVoiceMemo = false
                    });
                    if (it.SizeBytes > issue.LargestFileBytes)
                    {
                        issue.LargestFileBytes = it.SizeBytes;
                        issue.LargestFileName = it.FileName ?? Path.GetFileName(it.SourcePath) ?? "";
                    }
                }
                if (it.HasVoiceMemo && it.PairedVoiceSizeBytes > maxBytes)
                {
                    if (issue == null)
                    {
                        issue = CreateIssue(diskLabel, targetDir, fsName, maxBytes);
                    }
                    string wavName = it.PairedVoiceFileName;
                    issue.OversizedEntries.Add(new OversizedFileEntry
                    {
                        Item = it,
                        FileName = wavName,
                        SizeBytes = it.PairedVoiceSizeBytes,
                        IsVoiceMemo = true
                    });
                    if (it.PairedVoiceSizeBytes > issue.LargestFileBytes)
                    {
                        issue.LargestFileBytes = it.PairedVoiceSizeBytes;
                        issue.LargestFileName = wavName;
                    }
                }
            }
            return issue;
        }

        private static FileSystemLimitIssue CreateIssue(string diskLabel, string targetDir, string fsName, long maxBytes)
        {
            return new FileSystemLimitIssue
            {
                DiskLabel = string.IsNullOrEmpty(diskLabel) ? "目标盘" : diskLabel,
                VolumeRoot = DriveService.GetVolumeDisplayRoot(targetDir),
                FileSystemName = fsName.ToUpperInvariant(),
                MaxFileBytes = maxBytes
            };
        }

        public static PreflightCheckReport Evaluate(
            string sourceDir,
            string primaryDir,
            string secondaryDir,
            bool secondaryEnabled,
            IList<MediaItem> selectedItems,
            string primaryFsOverride,
            string secondaryFsOverride)
        {
            List<string> sources = new List<string>();
            if (!string.IsNullOrWhiteSpace(sourceDir)) sources.Add(sourceDir);
            return EvaluateMultiple(sources, primaryDir, secondaryDir, secondaryEnabled, selectedItems, primaryFsOverride, secondaryFsOverride);
        }

        public static PreflightCheckReport EvaluateMultiple(
            IList<string> sourceDirs,
            string primaryDir,
            string secondaryDir,
            bool secondaryEnabled,
            IList<MediaItem> selectedItems,
            string primaryFsOverride,
            string secondaryFsOverride)
        {
            return EvaluateMultiple(
                sourceDirs,
                primaryDir,
                secondaryDir,
                secondaryEnabled,
                selectedItems,
                primaryFsOverride,
                secondaryFsOverride,
                DuplicateFilePolicy.SkipIdenticalRenameConflict,
                null,
                null,
                null,
                null);
        }

        public static PreflightCheckReport EvaluateMultiple(
            IList<string> sourceDirs,
            string primaryDir,
            string secondaryDir,
            bool secondaryEnabled,
            IList<MediaItem> selectedItems,
            string primaryFsOverride,
            string secondaryFsOverride,
            DuplicateFilePolicy duplicatePolicy,
            long? primaryFreeBytesOverride,
            long? secondaryFreeBytesOverride,
            bool? primaryTargetExistsOverride,
            bool? secondaryTargetExistsOverride)
        {
            PreflightCheckReport report = new PreflightCheckReport();
            bool hasPrimary = !string.IsNullOrWhiteSpace(primaryDir);
            bool hasSecondary = secondaryEnabled && !string.IsNullOrWhiteSpace(secondaryDir);

            if (hasPrimary)
            {
                if (sourceDirs != null)
                {
                    foreach (string s in sourceDirs)
                    {
                        PathOverlapKind ov = CheckPathOverlap(s, primaryDir);
                        if (ov != PathOverlapKind.None)
                        {
                            report.PrimarySourceOverlap = ov;
                            break;
                        }
                    }
                }
                report.PrimaryFsIssue = CheckFileSystemLimits(selectedItems, primaryDir, "目标盘", primaryFsOverride);
            }
            if (hasSecondary)
            {
                if (sourceDirs != null)
                {
                    foreach (string s in sourceDirs)
                    {
                        PathOverlapKind ov = CheckPathOverlap(s, secondaryDir);
                        if (ov != PathOverlapKind.None)
                        {
                            report.SecondarySourceOverlap = ov;
                            break;
                        }
                    }
                }
                if (hasPrimary)
                {
                    report.PrimarySecondaryOverlap = CheckPathOverlap(primaryDir, secondaryDir);
                    if (report.PrimarySecondaryOverlap == PathOverlapKind.None)
                    {
                        string priDisk = DriveService.GetPhysicalDeviceGroupKey(primaryDir);
                        string secDisk = DriveService.GetPhysicalDeviceGroupKey(secondaryDir);
                        if (!string.IsNullOrEmpty(priDisk) &&
                            priDisk.StartsWith("DISK:", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(priDisk, secDisk, StringComparison.OrdinalIgnoreCase))
                        {
                            report.PrimarySecondarySamePhysicalDisk = true;
                        }
                        if (AreOnSameVolumeRoot(primaryDir, secondaryDir))
                        {
                            report.PrimarySecondarySameVolume = true;
                        }
                    }
                }
                report.SecondaryFsIssue = CheckFileSystemLimits(selectedItems, secondaryDir, "副盘", secondaryFsOverride);
            }

            if (hasPrimary && report.PrimarySourceOverlap == PathOverlapKind.None)
            {
                report.PrimarySpaceIssue = EvaluateTargetDiskSpace(
                    selectedItems,
                    primaryDir,
                    "目标盘",
                    duplicatePolicy,
                    report.PrimarySecondarySameVolume,
                    primaryFreeBytesOverride,
                    primaryTargetExistsOverride);
            }
            if (hasSecondary && report.SecondarySourceOverlap == PathOverlapKind.None && report.PrimarySecondaryOverlap == PathOverlapKind.None)
            {
                report.SecondarySpaceIssue = EvaluateTargetDiskSpace(
                    selectedItems,
                    secondaryDir,
                    "副盘",
                    duplicatePolicy,
                    report.PrimarySecondarySameVolume,
                    secondaryFreeBytesOverride,
                    secondaryTargetExistsOverride);
            }

            return report;
        }

        private static string ClassifyTargetWriteException(Exception ex)
        {
            if (ex is UnauthorizedAccessException)
                return "当前用户没有写入权限或目录受写保护（拒绝访问）";
            if (ex is IOException)
            {
                int win32 = ex.HResult & 0xFFFF;
                if (win32 == 19)
                    return "目标磁盘处于只读 / 写保护状态";
                if (win32 == 5)
                    return "当前用户没有写入权限或目录受写保护（拒绝访问）";
                if (win32 == 112 || win32 == 39)
                    return "目标磁盘空间已满，无法写入";
                if (win32 == 21 || win32 == 53 || win32 == 67 || win32 == 1167)
                    return "目标磁盘或网络共享当前不可用";
                return "目标目录无法写入（磁盘 I/O 错误）";
            }
            return "目标目录无法创建或写入";
        }

        /// <summary>
        /// Performs a lightweight, clean writeability probe (temp subdir + zero-byte DeleteOnClose probe file)
        /// against targetDir or its deepest existing ancestor directory before starting an ingest batch.
        /// Never leaves behind the real target folder or temporary probe files.
        /// </summary>
        public static TargetWriteProbeResult ProbeTargetDirectoryWritable(string targetDir, string diskLabel)
        {
            TargetWriteProbeResult res = new TargetWriteProbeResult
            {
                CanWrite = false,
                DiskLabel = string.IsNullOrWhiteSpace(diskLabel) ? "目标盘" : diskLabel.Trim(),
                TargetDir = (targetDir ?? "").Trim()
            };

            if (string.IsNullOrWhiteSpace(targetDir))
            {
                res.ErrorSummary = "未指定归档目标目录";
                return res;
            }

            string fullTarget;
            try
            {
                string trimmed = targetDir.Trim();
                if (trimmed.Length == 2 && trimmed[1] == ':' && char.IsLetter(trimmed[0]))
                    trimmed = trimmed + "\\";
                fullTarget = Path.GetFullPath(trimmed);
            }
            catch (Exception ex)
            {
                res.ErrorSummary = "目标目录路径格式无效";
                res.SystemError = ex.Message ?? "";
                return res;
            }
            res.TargetDir = fullTarget;

            if (File.Exists(fullTarget) && !Directory.Exists(fullTarget))
            {
                res.ErrorSummary = "目标路径已被同名文件占用，无法作为归档目录";
                return res;
            }

            string existingDir = null;
            string cur = fullTarget;
            while (!string.IsNullOrEmpty(cur))
            {
                if (Directory.Exists(cur))
                {
                    existingDir = cur;
                    break;
                }
                if (File.Exists(cur))
                {
                    res.ProbedDir = cur;
                    res.ErrorSummary = "目标路径的上级路径已被同名文件占用，无法创建归档目录";
                    return res;
                }
                string parent = null;
                try { parent = Path.GetDirectoryName(cur); } catch { parent = null; }
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, cur, StringComparison.OrdinalIgnoreCase))
                    break;
                cur = parent;
            }

            if (string.IsNullOrEmpty(existingDir) || !Directory.Exists(existingDir))
            {
                res.ErrorSummary = "目标路径所属磁盘或根目录不可访问（磁盘未连接、网络路径断开或路径无效）";
                return res;
            }

            res.ProbedDir = existingDir;
            string token = Guid.NewGuid().ToString("N").Substring(0, 12);
            string probeSub = Path.Combine(existingDir, ".pudding_write_probe_" + token);
            string probeFile = Path.Combine(probeSub, "probe.tmp");
            bool createdSub = false;
            try
            {
                Directory.CreateDirectory(probeSub);
                createdSub = true;
                using (FileStream fs = new FileStream(
                    probeFile,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    4096,
                    FileOptions.DeleteOnClose))
                {
                    fs.Flush();
                }
                res.CanWrite = true;
                return res;
            }
            catch (Exception ex)
            {
                res.CanWrite = false;
                res.ErrorSummary = ClassifyTargetWriteException(ex);
                res.SystemError = ex.Message ?? "";
                return res;
            }
            finally
            {
                try
                {
                    if (File.Exists(probeFile))
                        File.Delete(probeFile);
                }
                catch { }
                if (createdSub)
                {
                    try
                    {
                        if (Directory.Exists(probeSub))
                            Directory.Delete(probeSub, true);
                    }
                    catch { }
                }
            }
        }
    }
}
