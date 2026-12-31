using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace PuddingIngest.Core
{
    public static class MediaCategories
    {
        public const string NEF = "NEF";
        public const string JPG = "JPG";
        public const string HIF = "HIF";
        public const string NEV = "NEV";
        public const string R3D = "R3D";
        public const string ProRes = "ProRes";
        public const string H265 = "H265";
        public const string H264 = "H264";
        public const string Other = "Other";
        public const string AllScope = "__ALL__";

        public static readonly string[] All = new string[]
        {
            NEF, JPG, HIF, NEV, R3D, ProRes, H265, H264, Other
        };
    }

    public sealed class IngestSourceEntry
    {
        public string RootPath { get; set; }
        public string DisplayLabel { get; set; }
        public string CardFolderName { get; set; }
        public bool CanSafeEject { get; set; }
        public int ItemCount { get; set; }

        public static string NormalizeSourceKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string trimmed = path.Trim();
                // Guard Windows bare drive letter "E:" so Path.GetFullPath doesn't resolve to E:'s CWD
                if (trimmed.Length == 2 && trimmed[1] == ':' && char.IsLetter(trimmed[0]))
                    trimmed = trimmed + "\\";
                string full = Path.GetFullPath(trimmed);
                string root = Path.GetPathRoot(full) ?? "";
                if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                {
                    if (!full.EndsWith("\\", StringComparison.Ordinal))
                        full = full + "\\";
                    return full;
                }
                return full.TrimEnd('\\', '/');
            }
            catch
            {
                return path.Trim().TrimEnd('\\', '/');
            }
        }

        /// <summary>
        /// Returns true if candidatePath equals ancestorPath or is a nested subdirectory inside ancestorPath
        /// (using strict directory-boundary matching so "E:\DCIM" never matches sibling "E:\DCIM2").
        /// </summary>
        public static bool IsSameOrSubPath(string ancestorPath, string candidatePath)
        {
            string anc = NormalizeSourceKey(ancestorPath);
            string cand = NormalizeSourceKey(candidatePath);
            if (string.IsNullOrEmpty(anc) || string.IsNullOrEmpty(cand)) return false;
            if (string.Equals(anc, cand, StringComparison.OrdinalIgnoreCase)) return true;

            string ancWithSlash = anc.EndsWith("\\", StringComparison.Ordinal) ? anc : (anc + "\\");
            return cand.StartsWith(ancWithSlash, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns true when the text currently shown in the source path input box has diverged
        /// from the scanned active source(s) and must be committed / rescanned before ingesting.
        /// </summary>
        public static bool IsSourceInputDiverged(
            string currentText,
            string syncedDisplayText,
            IList<string> activeSourcePaths)
        {
            string raw = (currentText ?? "").Trim();
            string synced = (syncedDisplayText ?? "").Trim();
            if (string.Equals(raw, synced, StringComparison.Ordinal))
                return false;

            int activeCount = activeSourcePaths != null ? activeSourcePaths.Count : 0;
            if (activeCount == 0 && string.IsNullOrEmpty(raw))
                return false;

            if (activeCount == 1 && !string.IsNullOrEmpty(raw))
            {
                string clean = FolderNaming.NormalizeUserDirectoryInput(raw);
                if (FolderNaming.IsValidAbsoluteDirectoryInput(clean))
                {
                    string resolved = clean;
                    try
                    {
                        if (File.Exists(clean) && !Directory.Exists(clean))
                        {
                            string parent = Path.GetDirectoryName(clean);
                            if (!string.IsNullOrEmpty(parent))
                                resolved = parent;
                        }
                    }
                    catch { }

                    if (string.Equals(
                        NormalizeSourceKey(activeSourcePaths[0]),
                        NormalizeSourceKey(resolved),
                        StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Normalizes source folder paths, removes exact duplicates, and collapses any nested child folders
        /// covered by an ancestor folder in the same set (regardless of input order) to prevent duplicate files.
        /// </summary>
        public static List<string> CollapseNestedPaths(IList<string> rawPaths, out List<string> droppedNestedPaths)
        {
            droppedNestedPaths = new List<string>();
            List<string> result = new List<string>();
            if (rawPaths == null || rawPaths.Count == 0) return result;

            List<string> unique = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rawPaths.Count; i++)
            {
                string norm = NormalizeSourceKey(rawPaths[i]);
                if (!string.IsNullOrEmpty(norm) && seen.Add(norm))
                    unique.Add(norm);
            }
            if (unique.Count <= 1)
                return unique;

            // Sort shallowest (shortest) normalized paths first: every strict ancestor has Length < descendant.Length
            List<string> byLength = new List<string>(unique);
            byLength.Sort(delegate(string a, string b)
            {
                int cmp = a.Length.CompareTo(b.Length);
                return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a, b);
            });

            List<string> keptList = new List<string>();
            HashSet<string> keptSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < byLength.Count; i++)
            {
                string cand = byLength[i];
                bool covered = false;
                for (int j = 0; j < keptList.Count; j++)
                {
                    if (IsSameOrSubPath(keptList[j], cand))
                    {
                        covered = true;
                        break;
                    }
                }
                if (covered)
                {
                    droppedNestedPaths.Add(cand);
                }
                else
                {
                    keptList.Add(cand);
                    keptSet.Add(cand);
                }
            }

            // Preserve original relative appearance order for kept roots
            for (int i = 0; i < unique.Count; i++)
            {
                if (keptSet.Contains(unique[i]))
                    result.Add(unique[i]);
            }
            return result;
        }

        public static List<IngestSourceEntry> BuildEntries(IList<string> rawPaths, IList<DriveSourceInfo> knownDrives)
        {
            List<IngestSourceEntry> list = new List<IngestSourceEntry>();
            if (rawPaths == null || rawPaths.Count == 0) return list;

            List<string> droppedNested;
            List<string> collapsedPaths = CollapseNestedPaths(rawPaths, out droppedNested);
            if (collapsedPaths.Count == 0) return list;

            Dictionary<string, int> rawFolderNameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            List<string> rawNames = new List<string>();
            List<string> driveLetters = new List<string>();

            foreach (string norm in collapsedPaths)
            {

                DriveSourceInfo matchedDrive = null;
                if (knownDrives != null)
                {
                    string normNoSlash = norm.TrimEnd('\\', '/');
                    foreach (DriveSourceInfo d in knownDrives)
                    {
                        if (d != null && !string.IsNullOrEmpty(d.Path) &&
                            string.Equals(d.Path.TrimEnd('\\', '/'), normNoSlash, StringComparison.OrdinalIgnoreCase))
                        {
                            matchedDrive = d;
                            break;
                        }
                    }
                }

                string letter = "";
                bool isDriveRoot = false;
                try
                {
                    string root = Path.GetPathRoot(norm) ?? "";
                    if (!string.IsNullOrEmpty(root) && string.Equals(norm.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    {
                        isDriveRoot = true;
                        if (root.Length >= 2 && root[1] == ':')
                            letter = root.Substring(0, 1).ToUpperInvariant();
                    }
                }
                catch { }

                string label;
                string baseFolder;
                if (matchedDrive != null)
                {
                    string vol = string.IsNullOrWhiteSpace(matchedDrive.VolumeName) ? "存储卡" : matchedDrive.VolumeName.Trim();
                    string prefix = !string.IsNullOrEmpty(letter) ? (letter + ":") : norm.TrimEnd('\\', '/');
                    label = string.Format("{0} {1}", prefix, vol);
                    string cleanVol = FolderNaming.SanitizeFolderName(matchedDrive.VolumeName, "_");
                    baseFolder = !string.IsNullOrEmpty(cleanVol)
                        ? cleanVol
                        : (!string.IsNullOrEmpty(letter) ? ("Card_" + letter) : "Card");
                }
                else if (isDriveRoot)
                {
                    label = !string.IsNullOrEmpty(letter) ? (letter + ": 存储卡") : norm;
                    baseFolder = !string.IsNullOrEmpty(letter) ? ("Card_" + letter) : "Card";
                }
                else
                {
                    string leaf = "";
                    try { leaf = Path.GetFileName(norm.TrimEnd('\\', '/')) ?? ""; } catch { }
                    if (string.IsNullOrEmpty(leaf)) leaf = norm;
                    label = leaf;
                    string cleanLeaf = FolderNaming.SanitizeFolderName(leaf, "_");
                    baseFolder = !string.IsNullOrEmpty(cleanLeaf) ? cleanLeaf : "Folder";
                }

                int cnt;
                rawFolderNameCounts.TryGetValue(baseFolder, out cnt);
                rawFolderNameCounts[baseFolder] = cnt + 1;

                list.Add(new IngestSourceEntry
                {
                    RootPath = norm,
                    DisplayLabel = label,
                    CardFolderName = baseFolder,
                    CanSafeEject = matchedDrive != null && matchedDrive.CanSafeEject
                });
                rawNames.Add(baseFolder);
                driveLetters.Add(letter);
            }

            // Disambiguate colliding folder names (e.g. two cards both labeled "NIKON Z8")
            HashSet<string> usedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < list.Count; i++)
            {
                string baseName = rawNames[i];
                string candidate = baseName;
                int dupCount;
                rawFolderNameCounts.TryGetValue(baseName, out dupCount);
                if (dupCount > 1)
                {
                    if (!string.IsNullOrEmpty(driveLetters[i]))
                        candidate = driveLetters[i] + "_" + baseName;
                    else
                        candidate = baseName + "_" + (i + 1);
                }
                string finalName = candidate;
                int suffix = 2;
                while (!usedFolders.Add(finalName))
                {
                    finalName = candidate + "_" + suffix;
                    suffix++;
                }
                list[i].CardFolderName = finalName;
            }

            return list;
        }
    }

    public enum DuplicateFilePolicy
    {
        SkipIdenticalRenameConflict = 0,
        AlwaysRename = 1,
        OverwriteVerified = 2
    }

    public enum TargetVerifyState
    {
        None = 0,
        Missing = 1,
        Matched = 2,
        Conflict = 3
    }

    public class IngestRules
    {
        public bool GroupPixelShift { get; set; }
        public bool GroupFocusShift { get; set; }
        public bool SeparateNevProxy { get; set; }
        public bool SeparateR3dProxy { get; set; }
        public bool MergeRawJpg { get; set; }
        public bool KeepProtectedOnCut { get; set; }
        public bool SplitByShootDate { get; set; }
        public string DateFormatStyle { get; set; }
        public string MultiSourceSplitMode { get; set; } // "none", "camera", "card"
        public string MultiCardIoMode { get; set; } // "auto", "parallel", "sequential"
        public DuplicateFilePolicy DuplicatePolicy { get; set; }
        public int ActiveSourceCount { get; set; }
        public int ActiveDistinctCameraCount { get; set; }

        public bool ShouldSplitByCamera
        {
            get
            {
                return string.Equals(MultiSourceSplitMode, "camera", StringComparison.OrdinalIgnoreCase)
                    && ActiveDistinctCameraCount >= 2;
            }
        }

        public bool ShouldSplitByCard
        {
            get
            {
                return string.Equals(MultiSourceSplitMode, "card", StringComparison.OrdinalIgnoreCase)
                    && ActiveSourceCount >= 2;
            }
        }

        public IngestRules()
        {
            GroupPixelShift = false;
            GroupFocusShift = false;
            SeparateNevProxy = false;
            SeparateR3dProxy = false;
            MergeRawJpg = false;
            KeepProtectedOnCut = true;
            SplitByShootDate = false;
            DateFormatStyle = "dash_pad";
            MultiSourceSplitMode = "none";
            MultiCardIoMode = "auto";
            DuplicatePolicy = DuplicateFilePolicy.SkipIdenticalRenameConflict;
            ActiveSourceCount = 1;
            ActiveDistinctCameraCount = 1;
        }
    }

    public class MediaItem : INotifyPropertyChanged
    {
        /// <summary>
        /// Lightweight empty sentinel bound to collapsed pooled tile containers so old MediaItem/BitmapSource
        /// references are immediately released for GC without causing WPF ContentPresenter to tear down its DataTemplate.
        /// </summary>
        public static readonly MediaItem EmptyPoolSentinel = new MediaItem
        {
            FileName = "",
            ThumbnailAttempted = true
        };

        private bool _isSelected = true;
        private bool _isKeyboardFocused = false;
        private string _targetRelativePathPreview = "";
        private string _statusBadge = "";
        private bool _hasCopyError = false;
        private TargetVerifyState _targetVerifyState = TargetVerifyState.None;
        private string _targetVerifyDetail = "";
        private string _targetVerifyMatchedPath = "";
        private bool _isTargetVerifyDeep = false;
        private BitmapSource _thumbnailImage;
        private string _thumbnailSourceLabel = "";
        internal bool ThumbnailAttempted { get; set; }
        internal int ThumbnailRetryCount { get; set; }

        public string SourcePath { get; set; }
        public string SourceRoot { get; set; }
        public string SourceLabel { get; set; }
        public string SourceFolderName { get; set; }
        public string FileName { get; set; }
        public long SizeBytes { get; set; }
        public DateTime ModifiedTime { get; set; }
        public double ModifiedUnixSeconds { get; set; }
        public DateTime ShootTime { get; set; }
        public bool HasSubSecTime { get; set; }
        public string Category { get; set; }
        public string Subcategory { get; set; }
        public string GroupId { get; set; }
        public string SeqGroupKey { get; set; }
        public string VideoCodec { get; set; }
        public int VideoWidth { get; set; }
        public int VideoHeight { get; set; }
        public double VideoFps { get; set; }
        public double DurationSeconds { get; set; }
        public string ColorProfileLabel { get; set; }
        public int VideoBitDepth { get; set; }
        public int MediaWidth { get; set; }
        public int MediaHeight { get; set; }
        public int RotationDegrees { get; set; }
        public bool PortraitOrientationHint { get; set; }
        public string ImageAreaLabel { get; set; }
        public string PairedRawName { get; set; }
        public string PairedMediaGroupKey { get; set; }
        public string PairedProxyPath { get; set; }
        public string PairedVoicePath { get; set; }
        public long PairedVoiceSizeBytes { get; set; }
        public string RawSubcategory { get; set; }
        public string PreserveRelDir { get; set; }
        public string CameraMake { get; set; }
        public string CameraModel { get; set; }
        public bool IsNonNikon { get; set; }
        public string NonNikonBrand { get; set; }
        public string LensModel { get; set; }
        public string FocalLengthText { get; set; }
        public string ApertureText { get; set; }
        public string ShutterSpeedText { get; set; }
        public string IsoText { get; set; }
        public int StarRating { get; set; }
        public bool IsProtected { get; set; }

        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged("IsSelected");
                }
            }
        }

        public bool IsKeyboardFocused
        {
            get { return _isKeyboardFocused; }
            set
            {
                if (_isKeyboardFocused != value)
                {
                    _isKeyboardFocused = value;
                    OnPropertyChanged("IsKeyboardFocused");
                }
            }
        }

        public string TargetRelativePathPreview
        {
            get { return _targetRelativePathPreview; }
            set
            {
                if (_targetRelativePathPreview != value)
                {
                    _targetRelativePathPreview = value;
                    OnPropertyChanged("TargetRelativePathPreview");
                    OnPropertyChanged("TargetOrErrorPreview");
                    OnPropertyChanged("SourcePathColumnToolTip");
                }
            }
        }

        public string StatusBadge
        {
            get { return _statusBadge; }
            set
            {
                if (_statusBadge != value)
                {
                    _statusBadge = value;
                    OnPropertyChanged("StatusBadge");
                    OnPropertyChanged("TargetOrErrorPreview");
                    OnPropertyChanged("SourceOrErrorPreview");
                    OnPropertyChanged("SourcePathColumnToolTip");
                    OnPropertyChanged("ThumbnailToolTip");
                }
            }
        }

        public bool HasCopyError
        {
            get { return _hasCopyError; }
            set
            {
                if (_hasCopyError != value)
                {
                    _hasCopyError = value;
                    OnPropertyChanged("HasCopyError");
                    OnPropertyChanged("TargetOrErrorPreview");
                    OnPropertyChanged("SourceOrErrorPreview");
                    OnPropertyChanged("SourcePathColumnToolTip");
                    OnPropertyChanged("ThumbnailToolTip");
                }
            }
        }

        public TargetVerifyState TargetVerifyState
        {
            get { return _targetVerifyState; }
            set
            {
                if (_targetVerifyState != value)
                {
                    _targetVerifyState = value;
                    OnPropertyChanged("TargetVerifyState");
                    OnPropertyChanged("HasTargetVerifyState");
                    OnPropertyChanged("TargetVerifyBadgeText");
                    OnPropertyChanged("TargetVerifyStateKey");
                    OnPropertyChanged("TargetVerifyToolTip");
                    OnPropertyChanged("SourcePathColumnToolTip");
                    OnPropertyChanged("ThumbnailToolTip");
                }
            }
        }

        public string TargetVerifyDetail
        {
            get { return _targetVerifyDetail; }
            set
            {
                string norm = value ?? "";
                if (_targetVerifyDetail != norm)
                {
                    _targetVerifyDetail = norm;
                    OnPropertyChanged("TargetVerifyDetail");
                    OnPropertyChanged("TargetVerifyToolTip");
                    OnPropertyChanged("SourcePathColumnToolTip");
                    OnPropertyChanged("ThumbnailToolTip");
                }
            }
        }

        public string TargetVerifyMatchedPath
        {
            get { return _targetVerifyMatchedPath; }
            set
            {
                string norm = value ?? "";
                if (_targetVerifyMatchedPath != norm)
                {
                    _targetVerifyMatchedPath = norm;
                    OnPropertyChanged("TargetVerifyMatchedPath");
                }
            }
        }

        public bool IsTargetVerifyDeep
        {
            get { return _isTargetVerifyDeep; }
            set
            {
                if (_isTargetVerifyDeep != value)
                {
                    _isTargetVerifyDeep = value;
                    OnPropertyChanged("IsTargetVerifyDeep");
                    OnPropertyChanged("TargetVerifyBadgeText");
                }
            }
        }

        public bool HasTargetVerifyState
        {
            get { return _targetVerifyState != TargetVerifyState.None; }
        }

        public string TargetVerifyBadgeText
        {
            get
            {
                if (_targetVerifyState == TargetVerifyState.Missing) return "未拷";
                if (_targetVerifyState == TargetVerifyState.Matched) return _isTargetVerifyDeep ? "已校验" : "已拷";
                if (_targetVerifyState == TargetVerifyState.Conflict) return "冲突";
                return "";
            }
        }

        public string TargetVerifyStateKey
        {
            get
            {
                if (_targetVerifyState == TargetVerifyState.Missing) return "missing";
                if (_targetVerifyState == TargetVerifyState.Matched) return "matched";
                if (_targetVerifyState == TargetVerifyState.Conflict) return "conflict";
                return "";
            }
        }

        public string TargetVerifyToolTip
        {
            get
            {
                if (_targetVerifyState == TargetVerifyState.None)
                    return TargetOrErrorPreview;
                if (string.IsNullOrEmpty(_targetVerifyDetail))
                    return string.Format("[{0}] {1}", TargetVerifyBadgeText, TargetOrErrorPreview);
                return string.Format("{0}\n目标预览：{1}", _targetVerifyDetail, TargetOrErrorPreview);
            }
        }

        public void ClearTargetVerifyState()
        {
            TargetVerifyState = TargetVerifyState.None;
            TargetVerifyDetail = "";
            TargetVerifyMatchedPath = "";
            IsTargetVerifyDeep = false;
        }

        public string TargetOrErrorPreview
        {
            get
            {
                if (_hasCopyError && !string.IsNullOrEmpty(_statusBadge))
                    return _statusBadge;
                return _targetRelativePathPreview ?? "";
            }
        }

        public string SourceOrErrorPreview
        {
            get
            {
                if (_hasCopyError && !string.IsNullOrEmpty(_statusBadge))
                    return _statusBadge;
                return FormatUtilities.FormatCompactDirectoryPath(SourcePath, 34);
            }
        }

        public string SourcePathColumnToolTip
        {
            get
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                if (_hasCopyError && !string.IsNullOrEmpty(_statusBadge))
                {
                    sb.Append("状态：").Append(_statusBadge);
                    if (!string.IsNullOrEmpty(SourcePath))
                        sb.Append("\n源文件：").Append(SourcePath);
                }
                else
                {
                    sb.Append("源文件：").Append(SourcePath ?? "");
                }
                if (_targetVerifyState != TargetVerifyState.None)
                {
                    sb.Append("\n目标核对：").Append(!string.IsNullOrEmpty(_targetVerifyDetail) ? _targetVerifyDetail : TargetVerifyBadgeText);
                }
                if (!string.IsNullOrEmpty(_targetRelativePathPreview))
                {
                    sb.Append("\n归档预览：").Append(_targetRelativePathPreview);
                }
                return sb.ToString();
            }
        }

        public long EffectiveTotalBytes
        {
            get
            {
                long sz = SizeBytes > 0 ? SizeBytes : 0;
                if (HasVoiceMemo && PairedVoiceSizeBytes > 0)
                    sz += PairedVoiceSizeBytes;
                return sz;
            }
        }

        public string FormattedSize
        {
            get { return FormatUtilities.FormatBytes(SizeBytes); }
        }

        public string ShootTimeText
        {
            get { return ShootTime.ToString("yyyy-MM-dd HH:mm:ss"); }
        }

        public string ShootTimeShort
        {
            get { return ShootTime.ToString("MM-dd HH:mm"); }
        }

        public BitmapSource ThumbnailImage
        {
            get { return _thumbnailImage; }
            set
            {
                if (_thumbnailImage != value)
                {
                    _thumbnailImage = value;
                    OnPropertyChanged("ThumbnailImage");
                    OnPropertyChanged("HasThumbnail");
                    OnPropertyChanged("ThumbnailToolTip");
                }
            }
        }

        public bool HasThumbnail
        {
            get { return _thumbnailImage != null; }
        }

        public string ThumbnailSourceLabel
        {
            get { return _thumbnailSourceLabel; }
            set
            {
                if (_thumbnailSourceLabel != value)
                {
                    _thumbnailSourceLabel = value;
                    OnPropertyChanged("ThumbnailSourceLabel");
                    OnPropertyChanged("ThumbnailToolTip");
                }
            }
        }

        public bool IsProxyClip
        {
            get { return string.Equals(Subcategory, "Proxy", StringComparison.OrdinalIgnoreCase); }
        }

        public string DisplayCategoryTag
        {
            get
            {
                string ext = Path.GetExtension(FileName ?? "");
                if (!string.IsNullOrEmpty(ext))
                    return ext.TrimStart('.').ToUpperInvariant();
                return Category ?? "FILE";
            }
        }

        public string ThumbnailToolTip
        {
            get
            {
                string srcInfo = string.IsNullOrEmpty(_thumbnailSourceLabel)
                    ? "缩略图提取中 / 无内嵌预览"
                    : _thumbnailSourceLabel;
                string exifLine = ExifSummary;
                if (!string.IsNullOrEmpty(exifLine))
                    exifLine = "\n拍摄参数：" + exifLine;
                string flagLine = RatingLockBadge;
                if (!string.IsNullOrEmpty(flagLine))
                    flagLine = " · " + flagLine;
                string shootTimeLine = ShootTime > DateTime.MinValue ? ("\n拍摄时间：" + ShootTimeText) : "";
                string durLine = HasDuration ? ("\n视频时长：" + DurationText) : "";
                string orientRes = ResolutionSummary;
                string orientLine = !string.IsNullOrEmpty(orientRes)
                    ? ("\n画幅尺寸：" + orientRes)
                    : (IsPortrait ? "\n画幅方向：竖屏" : (IsLandscape ? "\n画幅方向：横屏" : ""));
                string statusLine = !string.IsNullOrEmpty(_statusBadge) ? ("\n归档状态：" + _statusBadge) : "";
                string verifyLine = _targetVerifyState != TargetVerifyState.None
                    ? ("\n目标核对：" + (!string.IsNullOrEmpty(_targetVerifyDetail) ? _targetVerifyDetail : TargetVerifyBadgeText))
                    : "";
                string sourceCardLine = !string.IsNullOrEmpty(SourceLabel) ? ("\n素材来源：" + SourceLabel) : "";
                return string.Format("{0} ({1}{2}){3}{4}{5}{6}{7}{8}{9}\n缩略图：{10}\n归档预览：{11}\n提示：单击聚焦 · 点左上角/Space 勾选 · Shift+点选区间 · 双击看大图",
                    FileName ?? "", FormattedSize, flagLine, shootTimeLine, durLine, orientLine, exifLine, sourceCardLine, statusLine, verifyLine, srcInfo, TargetRelativePathPreview ?? "");
            }
        }

        public string OrientationKind
        {
            get
            {
                if (MediaWidth > 0 && MediaHeight > 0)
                    return MediaHeight > MediaWidth ? "portrait" : "landscape";
                if (VideoWidth > 0 && VideoHeight > 0)
                    return VideoHeight > VideoWidth ? "portrait" : "landscape";
                if (PortraitOrientationHint)
                    return "portrait";
                return "";
            }
        }

        public bool IsPortrait
        {
            get { return string.Equals(OrientationKind, "portrait", StringComparison.Ordinal); }
        }

        public bool IsLandscape
        {
            get { return string.Equals(OrientationKind, "landscape", StringComparison.Ordinal); }
        }

        public string OrientationLabel
        {
            get
            {
                string kind = OrientationKind;
                if (kind == "portrait") return "竖屏";
                if (kind == "landscape") return "横屏";
                return "";
            }
        }

        private static int ComputeGcd(int a, int b)
        {
            a = Math.Abs(a);
            b = Math.Abs(b);
            while (b != 0)
            {
                int t = a % b;
                a = b;
                b = t;
            }
            return a;
        }

        public static string FormatAspectRatio(int width, int height)
        {
            if (width <= 0 || height <= 0) return "";
            if (width == height) return "1:1";

            bool portrait = height > width;
            double longEdge = portrait ? (double)height : (double)width;
            double shortEdge = portrait ? (double)width : (double)height;
            double ratio = longEdge / shortEdge;

            if (Math.Abs(ratio - 1.0) <= 0.025) return "1:1";
            if (Math.Abs(ratio - 1.25) <= 0.025) return portrait ? "4:5" : "5:4";
            if (Math.Abs(ratio - (4.0 / 3.0)) <= 0.025) return portrait ? "3:4" : "4:3";
            if (Math.Abs(ratio - 1.5) <= 0.025) return portrait ? "2:3" : "3:2";
            if (Math.Abs(ratio - 1.6) <= 0.025) return portrait ? "10:16" : "16:10";
            if (Math.Abs(ratio - (16.0 / 9.0)) <= 0.03) return portrait ? "9:16" : "16:9";
            if (Math.Abs(ratio - (17.0 / 9.0)) <= 0.025) return portrait ? "9:17" : "17:9";
            if (Math.Abs(ratio - 2.0) <= 0.03) return portrait ? "1:2" : "2:1";
            if (Math.Abs(ratio - (21.0 / 9.0)) <= 0.07 || Math.Abs(ratio - 2.39) <= 0.06) return portrait ? "9:21" : "21:9";
            if (Math.Abs(ratio - (65.0 / 24.0)) <= 0.06) return portrait ? "24:65" : "65:24";

            int g = ComputeGcd(width, height);
            if (g > 0)
            {
                int rw = width / g;
                int rh = height / g;
                if (rw <= 25 && rh <= 25)
                    return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}:{1}", rw, rh);
            }
            if (portrait)
                return string.Format(System.Globalization.CultureInfo.InvariantCulture, "1:{0:0.##}", ratio);
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.##}:1", ratio);
        }

        public string ResolutionSummary
        {
            get
            {
                int w = MediaWidth > 0 ? MediaWidth : VideoWidth;
                int h = MediaHeight > 0 ? MediaHeight : VideoHeight;
                List<string> parts = new List<string>();
                if (w > 0 && h > 0)
                {
                    parts.Add(string.Format("{0}×{1}", w, h));
                    string ratio = FormatAspectRatio(w, h);
                    if (!string.IsNullOrEmpty(ratio))
                        parts.Add(ratio);
                    if (h > w) parts.Add("竖屏");
                    else if (w > h) parts.Add("横屏");
                }
                else
                {
                    string ori = OrientationLabel;
                    if (!string.IsNullOrEmpty(ori))
                        parts.Add(ori);
                }
                if (!string.IsNullOrWhiteSpace(ImageAreaLabel))
                    parts.Add(ImageAreaLabel.Trim());
                return parts.Count > 0 ? string.Join(" · ", parts.ToArray()) : "";
            }
        }

        public void UpdateOrientationFromBitmap(int pixelWidth, int pixelHeight)
        {
            if (pixelWidth <= 0 || pixelHeight <= 0) return;
            if (MediaWidth <= 0 || MediaHeight <= 0)
            {
                if (VideoWidth <= 0 && VideoHeight <= 0)
                {
                    if (pixelHeight > pixelWidth)
                    {
                        PortraitOrientationHint = true;
                    }
                    else if (!PortraitOrientationHint)
                    {
                        MediaWidth = pixelWidth;
                        MediaHeight = pixelHeight;
                    }
                    OnPropertyChanged("OrientationKind");
                    OnPropertyChanged("IsPortrait");
                    OnPropertyChanged("IsLandscape");
                    OnPropertyChanged("OrientationLabel");
                    OnPropertyChanged("ResolutionSummary");
                    OnPropertyChanged("ThumbnailToolTip");
                }
            }
        }

        public bool IsStarOrProtected
        {
            get { return StarRating > 0 || IsProtected; }
        }

        public int FlagSortScore
        {
            get { return StarRating * 2 + (IsProtected ? 1 : 0); }
        }

        public bool HasFlagBadge
        {
            get { return StarRating > 0 || IsProtected; }
        }

        public bool HasDuration
        {
            get { return !double.IsNaN(DurationSeconds) && !double.IsInfinity(DurationSeconds) && DurationSeconds > 0.0; }
        }

        public string DurationText
        {
            get
            {
                if (!HasDuration) return "";
                int totalSec = (int)Math.Round(DurationSeconds);
                if (totalSec < 1) totalSec = 1;
                if (totalSec < 3600)
                    return string.Format("{0}:{1:00}", totalSec / 60, totalSec % 60);
                return string.Format("{0}:{1:00}:{2:00}", totalSec / 3600, (totalSec % 3600) / 60, totalSec % 60);
            }
        }

        public bool HasThumbCornerBadge
        {
            get { return HasFlagBadge || HasDuration; }
        }

        public bool IsVideoCategory
        {
            get
            {
                return string.Equals(Category, MediaCategories.NEV, StringComparison.Ordinal)
                    || string.Equals(Category, MediaCategories.R3D, StringComparison.Ordinal)
                    || string.Equals(Category, MediaCategories.ProRes, StringComparison.Ordinal)
                    || string.Equals(Category, MediaCategories.H265, StringComparison.Ordinal)
                    || string.Equals(Category, MediaCategories.H264, StringComparison.Ordinal);
            }
        }

        public static string FormatCompactVideoSpec(int width, int height, double fps)
        {
            string resTag = "";
            int longEdge = Math.Max(width, height);
            int shortEdge = Math.Min(width, height);
            if (longEdge >= 7600) resTag = "8K";
            else if (longEdge >= 5800) resTag = "6K";
            else if (longEdge >= 5000) resTag = "5.4K";
            else if (longEdge >= 3800) resTag = "4K";
            else if (longEdge >= 2500) resTag = "2.7K";
            else if (longEdge >= 1900) resTag = "1080p";
            else if (longEdge >= 1260) resTag = "720p";
            else if (shortEdge > 0) resTag = string.Format("{0}p", shortEdge);

            string fpsTag = "";
            if (!double.IsNaN(fps) && !double.IsInfinity(fps) && fps >= 1.0 && fps <= 480.0)
            {
                int roundedFps = (int)Math.Round(fps);
                if (roundedFps > 0)
                    fpsTag = string.Format("{0}p", roundedFps);
            }

            if (!string.IsNullOrEmpty(resTag) && !string.IsNullOrEmpty(fpsTag))
                return resTag + " " + fpsTag;
            return !string.IsNullOrEmpty(resTag) ? resTag : fpsTag;
        }

        public string VideoSpecShort
        {
            get
            {
                if (!IsVideoCategory) return "";
                int w = VideoWidth > 0 ? VideoWidth : MediaWidth;
                int h = VideoHeight > 0 ? VideoHeight : MediaHeight;
                return FormatCompactVideoSpec(w, h, VideoFps);
            }
        }

        public bool HasVideoSpecShort
        {
            get { return !string.IsNullOrEmpty(VideoSpecShort); }
        }

        public string PureImageHoverSummary
        {
            get
            {
                List<string> parts = new List<string>();
                if (HasFlagBadge)
                    parts.Add(RatingLockBadge);
                string tag = DisplayCategoryTag;
                string sp = SpecialShortTag;
                if (!string.IsNullOrEmpty(sp))
                    parts.Add(tag + " " + sp);
                else if (!string.IsNullOrEmpty(tag))
                    parts.Add(tag);
                string vs = VideoSpecShort;
                if (!string.IsNullOrEmpty(vs))
                    parts.Add(vs);
                if (HasDuration)
                    parts.Add(DurationText);
                if (!string.IsNullOrEmpty(FormattedSize))
                    parts.Add(FormattedSize);
                return string.Join(" · ", parts.ToArray());
            }
        }

        public string ThumbCornerBadge
        {
            get
            {
                string flag = RatingLockBadge;
                string dur = DurationText;
                if (!string.IsNullOrEmpty(flag) && !string.IsNullOrEmpty(dur))
                    return flag + " · " + dur;
                return !string.IsNullOrEmpty(flag) ? flag : dur;
            }
        }

        public string RatingLockBadge
        {
            get
            {
                if (StarRating > 0 && IsProtected) return string.Format("★{0} 锁定", StarRating);
                if (StarRating > 0) return string.Format("★{0}", StarRating);
                if (IsProtected) return "已锁定";
                return "";
            }
        }

        public bool HasExposureExif
        {
            get
            {
                return !string.IsNullOrEmpty(FocalLengthText)
                    || !string.IsNullOrEmpty(ApertureText)
                    || !string.IsNullOrEmpty(ShutterSpeedText)
                    || !string.IsNullOrEmpty(IsoText);
            }
        }

        public string MediaSpecSummary
        {
            get
            {
                if (HasExposureExif)
                    return ExifSummary;

                if (IsVideoCategory)
                {
                    List<string> vparts = new List<string>();
                    if (!string.IsNullOrEmpty(CameraModel)) vparts.Add(CameraModel);
                    if (HasDuration) vparts.Add(DurationText);
                    if (!string.IsNullOrEmpty(VideoCodec)) vparts.Add(VideoCodec);
                    else
                    {
                        string vs = VideoSpecShort;
                        if (!string.IsNullOrEmpty(vs)) vparts.Add(vs);
                    }
                    if (vparts.Count > 0) return string.Join(" · ", vparts.ToArray());
                }

                string exif = ExifSummary;
                if (!string.IsNullOrEmpty(exif)) return exif;
                List<string> parts = new List<string>();
                if (HasDuration) parts.Add(DurationText);
                if (!string.IsNullOrEmpty(VideoCodec)) parts.Add(VideoCodec);
                return parts.Count > 0 ? string.Join(" · ", parts.ToArray()) : "";
            }
        }

        public string MediaSpecToolTip
        {
            get
            {
                List<string> lines = new List<string>();
                List<string> gear = new List<string>();
                if (!string.IsNullOrWhiteSpace(CameraModel)) gear.Add(CameraModel.Trim());
                if (!string.IsNullOrWhiteSpace(LensModel)) gear.Add(LensModel.Trim());
                if (gear.Count > 0) lines.Add(string.Join(" · ", gear.ToArray()));

                List<string> exp = new List<string>();
                if (!string.IsNullOrWhiteSpace(FocalLengthText)) exp.Add(FocalLengthText.Trim());
                if (!string.IsNullOrWhiteSpace(ApertureText)) exp.Add(ApertureText.Trim());
                if (!string.IsNullOrWhiteSpace(ShutterSpeedText)) exp.Add(ShutterSpeedText.Trim());
                if (!string.IsNullOrWhiteSpace(IsoText)) exp.Add(IsoText.Trim());
                if (exp.Count > 0) lines.Add(string.Join(" · ", exp.ToArray()));

                if (IsVideoCategory)
                {
                    List<string> vid = new List<string>();
                    if (!string.IsNullOrWhiteSpace(VideoCodec)) vid.Add(VideoCodec.Trim());
                    if (!string.IsNullOrWhiteSpace(ColorProfileLabel)) vid.Add(ColorProfileLabel.Trim());
                    if (!string.IsNullOrWhiteSpace(ImageAreaLabel)) vid.Add(ImageAreaLabel.Trim());
                    if (HasDuration) vid.Add(DurationText);
                    if (vid.Count > 0) lines.Add(string.Join(" · ", vid.ToArray()));
                }
                else if (!string.IsNullOrWhiteSpace(ResolutionSummary))
                {
                    lines.Add(ResolutionSummary.Trim());
                }
                return lines.Count > 0 ? string.Join("\n", lines.ToArray()) : MediaSpecSummary;
            }
        }

        public string ExifSummary
        {
            get
            {
                List<string> parts = new List<string>();
                if (!string.IsNullOrEmpty(CameraModel)) parts.Add(CameraModel);
                if (!string.IsNullOrEmpty(FocalLengthText)) parts.Add(FocalLengthText);
                if (!string.IsNullOrEmpty(ApertureText)) parts.Add(ApertureText);
                if (!string.IsNullOrEmpty(ShutterSpeedText)) parts.Add(ShutterSpeedText);
                if (!string.IsNullOrEmpty(IsoText)) parts.Add(IsoText);
                return parts.Count > 0 ? string.Join(" · ", parts.ToArray()) : "";
            }
        }

        public bool HasVoiceMemo
        {
            get { return !string.IsNullOrEmpty(PairedVoicePath); }
        }

        public string PairedVoiceFileName
        {
            get { return HasVoiceMemo ? Path.GetFileName(PairedVoicePath) : ""; }
        }

        public bool IsPixelShift
        {
            get
            {
                return string.Equals(Category, MediaCategories.NEF, StringComparison.Ordinal)
                    && string.Equals(Subcategory, "PixelShift", StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool IsFocusShift
        {
            get
            {
                return string.Equals(Category, MediaCategories.NEF, StringComparison.Ordinal)
                    && string.Equals(Subcategory, "FocusShift", StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool HasSpecialNefBadge
        {
            get
            {
                return string.Equals(Category, MediaCategories.NEF, StringComparison.Ordinal)
                    && (string.Equals(Subcategory, "PixelShift", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(Subcategory, "FocusShift", StringComparison.OrdinalIgnoreCase));
            }
        }

        public string SpecialNefShortTag
        {
            get
            {
                if (!string.Equals(Category, MediaCategories.NEF, StringComparison.Ordinal))
                    return "";
                if (string.Equals(Subcategory, "PixelShift", StringComparison.OrdinalIgnoreCase)) return "像素";
                if (string.Equals(Subcategory, "FocusShift", StringComparison.OrdinalIgnoreCase)) return "对焦";
                return "";
            }
        }

        public bool HasSpecialTag
        {
            get { return HasSpecialNefBadge || IsProxyClip; }
        }

        public string SpecialBadgeToolTip
        {
            get
            {
                if (IsPixelShift) return "像素变化拍摄 · 可在 Nikon NX Studio 中合并";
                if (IsFocusShift) return "焦距变化拍摄（对焦包围）";
                if (IsProxyClip) return "机内代理视频 (Proxy)";
                return "";
            }
        }

        public bool HasNonPixelShiftSpecialTag
        {
            get { return HasSpecialTag && !IsPixelShift; }
        }

        public string SpecialShortTag
        {
            get
            {
                if (IsProxyClip) return "代理";
                return SpecialNefShortTag;
            }
        }

        public string SpecialNefFullLabel
        {
            get
            {
                if (!string.Equals(Category, MediaCategories.NEF, StringComparison.Ordinal))
                    return "";
                if (string.Equals(Subcategory, "PixelShift", StringComparison.OrdinalIgnoreCase)) return "像素变化";
                if (string.Equals(Subcategory, "FocusShift", StringComparison.OrdinalIgnoreCase)) return "对焦包围";
                return "";
            }
        }

        public string SubcategoryDisplayLabel
        {
            get
            {
                if (string.IsNullOrEmpty(Subcategory)) return "标准";
                if (string.Equals(Subcategory, "Standard", StringComparison.OrdinalIgnoreCase)) return "标准";
                if (string.Equals(Subcategory, "PixelShift", StringComparison.OrdinalIgnoreCase)) return "像素变化";
                if (string.Equals(Subcategory, "FocusShift", StringComparison.OrdinalIgnoreCase)) return "对焦包围";
                if (string.Equals(Subcategory, "Paired", StringComparison.OrdinalIgnoreCase)) return "与 RAW 配对";
                if (string.Equals(Subcategory, "Solo", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Subcategory, "Standalone", StringComparison.OrdinalIgnoreCase)) return "独立直出";
                if (string.Equals(Subcategory, "RAW", StringComparison.OrdinalIgnoreCase)) return "RAW 正片";
                if (string.Equals(Subcategory, "Proxy", StringComparison.OrdinalIgnoreCase)) return "机内代理";
                if (string.Equals(Subcategory, "Video", StringComparison.OrdinalIgnoreCase)) return "视频文件";
                if (string.Equals(Subcategory, "Sidecar", StringComparison.OrdinalIgnoreCase)) return "附属文件";
                if (string.Equals(Subcategory, "WAV", StringComparison.OrdinalIgnoreCase)) return "独立音频";
                if (string.Equals(Subcategory, "File", StringComparison.OrdinalIgnoreCase)) return "其他文件";
                return Subcategory;
            }
        }

        public string BadgeSummary
        {
            get
            {
                string b = DisplayCategoryTag;
                string specialNef = SpecialNefFullLabel;
                if (!string.IsNullOrEmpty(specialNef))
                    b = b + " · " + specialNef;
                else if (IsProxyClip)
                    b = b + " · 代理";
                if (HasVoiceMemo)
                    b = b + " +WAV";
                return b;
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public void OnPropertyChanged(string propName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(propName));
        }

        private static string ResolveNefTargetPath(string sub, string gid, string name, IngestRules rules)
        {
            if (sub == "PixelShift" && rules.GroupPixelShift)
            {
                return !string.IsNullOrEmpty(gid)
                    ? Path.Combine("NEF", Path.Combine("PixelShift", Path.Combine(gid, name)))
                    : Path.Combine("NEF", Path.Combine("PixelShift", name));
            }
            if (sub == "FocusShift" && rules.GroupFocusShift)
            {
                return !string.IsNullOrEmpty(gid)
                    ? Path.Combine("NEF", Path.Combine("FocusShift", Path.Combine(gid, name)))
                    : Path.Combine("NEF", Path.Combine("FocusShift", name));
            }
            return Path.Combine("NEF", name);
        }

        public string GetTargetRelativePath(IngestRules rules)
        {
            if (rules == null) rules = new IngestRules();
            string rel = GetBaseTargetRelativePath(rules);

            if (rules.ShouldSplitByCard)
            {
                string cardDir = FolderNaming.SanitizeFolderName(SourceFolderName, "_");
                if (string.IsNullOrEmpty(cardDir)) cardDir = "Card";
                rel = Path.Combine(cardDir, rel);
            }
            else if (rules.ShouldSplitByCamera)
            {
                string camDir = FolderNaming.SanitizeFolderName(CameraModel, "_");
                if (string.IsNullOrEmpty(camDir)) camDir = "未标注机型";
                rel = Path.Combine(camDir, rel);
            }

            if (!rules.SplitByShootDate)
                return rel;

            DateTime dt = ShootTime > DateTime.MinValue
                ? ShootTime
                : (ModifiedTime > DateTime.MinValue ? ModifiedTime : DateTime.Today);
            string dateFolder = FolderNaming.FormatDateStr(dt, string.IsNullOrEmpty(rules.DateFormatStyle) ? "dash_pad" : rules.DateFormatStyle);
            return Path.Combine(dateFolder, rel);
        }

        private string GetBaseTargetRelativePath(IngestRules rules)
        {
            string cat = FolderNaming.SanitizePathSegment(Category ?? MediaCategories.Other, MediaCategories.Other, 40);
            string sub = Subcategory ?? "";
            string rawName = FileName ?? Path.GetFileName(SourcePath) ?? "";
            string name = FolderNaming.SanitizePathSegment(rawName, "file", 180);
            string gid = string.IsNullOrEmpty(GroupId) ? "" : FolderNaming.SanitizeFolderName(GroupId, "_");
            string safePreserveDir = string.IsNullOrEmpty(PreserveRelDir) ? "" : FolderNaming.SanitizePathSegment(PreserveRelDir, "", 120);

            if (cat == MediaCategories.NEF)
            {
                return ResolveNefTargetPath(sub, gid, name, rules);
            }

            if (cat == MediaCategories.NEV)
            {
                if (sub == "Proxy")
                {
                    return rules.SeparateNevProxy
                        ? Path.Combine("NEV", Path.Combine("Proxy", name))
                        : Path.Combine("NEV", name);
                }
                return Path.Combine("NEV", name);
            }

            if (cat == MediaCategories.R3D)
            {
                if (sub == "Proxy")
                {
                    if (rules.SeparateR3dProxy)
                        return Path.Combine("R3D", Path.Combine("Proxy", name));
                    if (!string.IsNullOrEmpty(safePreserveDir))
                        return Path.Combine("R3D", Path.Combine(safePreserveDir, name));
                    return Path.Combine("R3D", name);
                }
                if (!string.IsNullOrEmpty(safePreserveDir))
                    return Path.Combine("R3D", Path.Combine(safePreserveDir, name));
                return Path.Combine("R3D", name);
            }

            if (cat == MediaCategories.ProRes)
                return Path.Combine("ProRes", name);

            if (cat == MediaCategories.H265)
                return Path.Combine("H265", name);

            if (cat == MediaCategories.H264)
                return Path.Combine("H264", name);

            if (cat == MediaCategories.JPG || cat == MediaCategories.HIF)
            {
                if (rules.MergeRawJpg && !string.IsNullOrEmpty(PairedRawName))
                {
                    string rawSub = string.IsNullOrEmpty(RawSubcategory) ? "Standard" : RawSubcategory;
                    return ResolveNefTargetPath(rawSub, gid, name, rules);
                }
                return Path.Combine(cat == MediaCategories.HIF ? "HIF" : "JPG", name);
            }

            return Path.Combine(cat, name);
        }

        public void RefreshRelativePathPreview(IngestRules rules)
        {
            TargetRelativePathPreview = GetTargetRelativePath(rules);
            OnPropertyChanged("ThumbnailToolTip");
        }
    }

    public class CategoryStats
    {
        public string Category { get; set; }
        public int Count { get; set; }
        public long TotalBytes { get; set; }
        public int SelectedCount { get; set; }
        public long SelectedBytes { get; set; }

        public Dictionary<string, int> SubCounts { get; set; }
        public long RawBytes { get; set; }
        public long ProxyBytes { get; set; }
        public long PairedBytes { get; set; }
        public long SoloBytes { get; set; }

        public CategoryStats(string category)
        {
            Category = category;
            SubCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public class DriveSourceInfo
    {
        public string Path { get; set; }
        public string DisplayLabel { get; set; }
        public string VolumeName { get; set; }
        public string DriveTypeText { get; set; }
        public long TotalBytes { get; set; }
        public long FreeBytes { get; set; }
        public bool IsRemovable { get; set; }
        public bool IsEjectable { get; set; }
        public bool IsExternalReader { get; set; }
        public bool IsNetworkDrive { get; set; }
        public bool HasNikonMedia { get; set; }
        public uint VolumeSerialNumber { get; set; }

        public bool CanSafeEject
        {
            get { return IsRemovable || IsEjectable; }
        }

        public override string ToString()
        {
            return DisplayLabel;
        }
    }

    [DataContract]
    public class IngestSettings
    {
        [DataMember] public bool DarkTheme { get; set; }
        [DataMember] public string ThemeMode { get; set; } // "system" (default), "dark", or "light"
        [DataMember] public string ThemeAccentId { get; set; }
        [DataMember] public string CustomAccentHex { get; set; }
        [DataMember] public string ThemeBackgroundId { get; set; }
        [DataMember] public string CustomBackgroundHex { get; set; }
        [DataMember] public double UiFontScale { get; set; }

        [DataMember] public string TargetRootDir { get; set; }
        [DataMember] public string DateFormatStyle { get; set; }
        [DataMember] public string LastLocationText { get; set; }
        [DataMember] public string Mode { get; set; } // "copy" or "cut"

        [DataMember] public bool GroupPixelShift { get; set; }
        [DataMember] public bool GroupFocusShift { get; set; }
        [DataMember] public bool SeparateNevProxy { get; set; }
        [DataMember] public bool SeparateR3dProxy { get; set; }
        [DataMember] public bool MergeRawJpg { get; set; }

        [DataMember] public bool AutoLaunchTranscoder { get; set; }
        [DataMember] public bool AutoStartTranscode { get; set; }
        [DataMember] public string TranscoderExePath { get; set; }
        [DataMember] public string CustomTranscodeOutDir { get; set; }
        [DataMember] public string RenamerLastPath { get; set; }
        [DataMember] public string NxStudioExePath { get; set; }

        [DataMember] public int SettingsVersion { get; set; }
        [DataMember] public bool PreventSystemSleep { get; set; }
        [DataMember] public int CloseBehavior { get; set; } // 0=Ask/Normal, 1=AlwaysTray, 2=TrayWhenRunning
        [DataMember] public string InspectorViewMode { get; set; } // "grid", "small", or "list"
        [DataMember] public bool ShowLogPanel { get; set; }
        [DataMember] public bool EnableSecondaryBackup { get; set; }
        [DataMember] public string SecondaryRootDir { get; set; }
        [DataMember] public string WriteVerifyMode { get; set; } // "strict" (安全模式) or "buffered" (高速模式)
        [DataMember] public bool ExportMhlCsv { get; set; }
        [DataMember] public bool HideEmptyCategoryCards { get; set; }
        [DataMember] public bool HideOtherCategoryCard { get; set; }
        [DataMember] public bool SyncPairedSelection { get; set; }
        public const int MaxRecentTargetDirs = 5;
        public const int MaxRecentRenamerDirs = 8;
        public const int MaxFavoriteTargetDirs = 12;
        public const int MaxCustomLutPaths = 12;

        [DataMember] public string VideoLutSelection { get; set; } // "off", "auto", "preset:nlog", "file:<path>"
        [DataMember] public double VideoLutStrength { get; set; } // 0.0..1.0
        [DataMember] public List<string> CustomLutPaths { get; set; }

        [DataMember] public bool PromptOnNewCardInserted { get; set; }
        [DataMember] public bool KeepProtectedOnCut { get; set; }
        [DataMember] public bool SkipSafeCutConfirm { get; set; }
        [DataMember] public bool SplitByShootDate { get; set; }
        [DataMember] public string MultiSourceSplitMode { get; set; } // "none", "camera" (default: auto-flat when same camera), "card"
        [DataMember] public string MultiCardIoMode { get; set; } // "auto", "parallel", "sequential"
        [DataMember] public bool PlayCompletionSound { get; set; }
        [DataMember] public string ThumbnailFitMode { get; set; } // "contain" (full uncropped) or "cover" (fill-crop)
        [DataMember] public string ThumbnailAspectRatio { get; set; } // "3:2" (photo native) or "16:9" (video widescreen)
        [DataMember] public string ThumbnailQualityMode { get; set; } // "auto" (default), "high" (420px), "medium" (200px), "low" (128px)
        [DataMember] public bool PureImageGridMode { get; set; } // hides card footer & corner badges; shows translucent hover overlay
        [DataMember] public List<string> RecentTargetRootDirs { get; set; }
        [DataMember] public List<string> RecentSecondaryRootDirs { get; set; }
        [DataMember] public string DirectTargetDir { get; set; }
        [DataMember] public string DirectSecondaryDir { get; set; }
        [DataMember] public List<string> RecentDirectTargetDirs { get; set; }
        [DataMember] public List<string> RecentDirectSecondaryDirs { get; set; }
        [DataMember] public List<string> FavoriteTargetRootDirs { get; set; }
        [DataMember] public List<string> FavoriteDirectTargetDirs { get; set; }
        [DataMember] public List<string> RecentRenamerDirs { get; set; }
        [DataMember] public List<string> FavoriteRenamerDirs { get; set; }
        [DataMember] public WindowBoundsState MainWindowBounds { get; set; }
        [DataMember] public WindowBoundsState HistoryWindowBounds { get; set; }
        [DataMember] public WindowBoundsState RenamerWindowBounds { get; set; }
        [DataMember] public WindowBoundsState DetailWindowBounds { get; set; }

        [System.Runtime.Serialization.OnDeserializing]
        private void OnDeserializingAppearanceDefaults(System.Runtime.Serialization.StreamingContext ctx)
        {
            DarkTheme = true;
            ThemeMode = null;
            ThemeAccentId = "blue";
            CustomAccentHex = "#FF0078D4";
            ThemeBackgroundId = "mica";
            CustomBackgroundHex = "#FF181A1F";
            PromptOnNewCardInserted = true;
            KeepProtectedOnCut = true;
            SkipSafeCutConfirm = false;
            SplitByShootDate = false;
            MultiSourceSplitMode = "camera";
            MultiCardIoMode = "auto";
            PlayCompletionSound = true;
            ThumbnailFitMode = "contain";
            ThumbnailAspectRatio = "3:2";
            ThumbnailQualityMode = "auto";
            PureImageGridMode = false;
            RecentTargetRootDirs = new List<string>();
            RecentSecondaryRootDirs = new List<string>();
            DirectTargetDir = "";
            DirectSecondaryDir = "";
            RecentDirectTargetDirs = new List<string>();
            RecentDirectSecondaryDirs = new List<string>();
            FavoriteTargetRootDirs = new List<string>();
            FavoriteDirectTargetDirs = new List<string>();
            RecentRenamerDirs = new List<string>();
            FavoriteRenamerDirs = new List<string>();
            NxStudioExePath = "";
            VideoLutSelection = LutPresetIds.Auto;
            VideoLutStrength = 1.0;
            CustomLutPaths = new List<string>();
            MainWindowBounds = null;
            HistoryWindowBounds = null;
            RenamerWindowBounds = null;
            DetailWindowBounds = null;
        }

        [System.Runtime.Serialization.OnDeserialized]
        private void OnDeserializedAppearanceNormalize(System.Runtime.Serialization.StreamingContext ctx)
        {
            if (string.IsNullOrWhiteSpace(ThemeMode))
                ThemeMode = DarkTheme ? "dark" : "light";
            else
                ThemeMode = NormalizeThemeMode(ThemeMode);
            ThemeAccentId = NormalizeThemeAccentId(ThemeAccentId);
            CustomAccentHex = NormalizeCustomAccentHex(CustomAccentHex);
            ThemeBackgroundId = NormalizeThemeBackgroundId(ThemeBackgroundId);
            CustomBackgroundHex = NormalizeCustomBackgroundHex(CustomBackgroundHex);
            ThumbnailFitMode = NormalizeThumbnailFitMode(ThumbnailFitMode);
            ThumbnailAspectRatio = NormalizeThumbnailAspectRatio(ThumbnailAspectRatio);
            ThumbnailQualityMode = NormalizeThumbnailQualityMode(ThumbnailQualityMode);
            MultiSourceSplitMode = NormalizeMultiSourceSplitMode(MultiSourceSplitMode);
            MultiCardIoMode = NormalizeMultiCardIoMode(MultiCardIoMode);
            RecentTargetRootDirs = SanitizeRecentDirectories(RecentTargetRootDirs, MaxRecentTargetDirs);
            RecentSecondaryRootDirs = SanitizeRecentDirectories(RecentSecondaryRootDirs, MaxRecentTargetDirs);
            DirectTargetDir = DirectTargetDir ?? "";
            DirectSecondaryDir = DirectSecondaryDir ?? "";
            RecentDirectTargetDirs = SanitizeRecentDirectories(RecentDirectTargetDirs, MaxRecentTargetDirs);
            RecentDirectSecondaryDirs = SanitizeRecentDirectories(RecentDirectSecondaryDirs, MaxRecentTargetDirs);
            FavoriteTargetRootDirs = SanitizeRecentDirectories(FavoriteTargetRootDirs, MaxFavoriteTargetDirs);
            FavoriteDirectTargetDirs = SanitizeRecentDirectories(FavoriteDirectTargetDirs, MaxFavoriteTargetDirs);
            RecentRenamerDirs = SanitizeRecentDirectories(RecentRenamerDirs, MaxRecentRenamerDirs);
            FavoriteRenamerDirs = SanitizeRecentDirectories(FavoriteRenamerDirs, MaxFavoriteTargetDirs);
            NxStudioExePath = NxStudioExePath ?? "";
            VideoLutSelection = NormalizeVideoLutSelection(VideoLutSelection);
            VideoLutStrength = NormalizeVideoLutStrength(VideoLutStrength);
            CustomLutPaths = SanitizeCustomLutPaths(CustomLutPaths, MaxCustomLutPaths);
        }

        public static IngestSettings CreateDefault()
        {
            IngestSettings s = new IngestSettings();
            s.SettingsVersion = 3;
            s.PreventSystemSleep = true;
            s.ThemeMode = "system";
            s.DarkTheme = Win11Backdrop.IsSystemDarkTheme();
            s.ThemeAccentId = "blue";
            s.CustomAccentHex = "#FF0078D4";
            s.ThemeBackgroundId = "mica";
            s.CustomBackgroundHex = "#FF181A1F";
            s.UiFontScale = 1.00;
            s.TargetRootDir = "";
            s.DateFormatStyle = "dash_pad";
            s.LastLocationText = "";
            s.Mode = "copy";
            s.GroupPixelShift = false;
            s.GroupFocusShift = false;
            s.SeparateNevProxy = false;
            s.SeparateR3dProxy = false;
            s.MergeRawJpg = false;
            s.AutoLaunchTranscoder = true;
            s.AutoStartTranscode = false;
            s.TranscoderExePath = "";
            s.CustomTranscodeOutDir = "";
            s.RenamerLastPath = "";
            s.NxStudioExePath = "";
            s.VideoLutSelection = LutPresetIds.Auto;
            s.VideoLutStrength = 1.0;
            s.CustomLutPaths = new List<string>();
            s.CloseBehavior = 2;
            s.InspectorViewMode = "grid";
            s.ShowLogPanel = false;
            s.EnableSecondaryBackup = false;
            s.SecondaryRootDir = "";
            s.WriteVerifyMode = "strict";
            s.ExportMhlCsv = false;
            s.HideEmptyCategoryCards = false;
            s.HideOtherCategoryCard = false;
            s.SyncPairedSelection = false;
            s.PromptOnNewCardInserted = true;
            s.KeepProtectedOnCut = true;
            s.SkipSafeCutConfirm = false;
            s.SplitByShootDate = false;
            s.MultiSourceSplitMode = "camera";
            s.MultiCardIoMode = "auto";
            s.PlayCompletionSound = true;
            s.ThumbnailFitMode = "contain";
            s.ThumbnailAspectRatio = "3:2";
            s.ThumbnailQualityMode = "auto";
            s.PureImageGridMode = false;
            s.RecentTargetRootDirs = new List<string>();
            s.RecentSecondaryRootDirs = new List<string>();
            s.DirectTargetDir = "";
            s.DirectSecondaryDir = "";
            s.RecentDirectTargetDirs = new List<string>();
            s.RecentDirectSecondaryDirs = new List<string>();
            s.FavoriteTargetRootDirs = new List<string>();
            s.FavoriteDirectTargetDirs = new List<string>();
            s.RecentRenamerDirs = new List<string>();
            s.FavoriteRenamerDirs = new List<string>();
            s.MainWindowBounds = null;
            s.HistoryWindowBounds = null;
            s.RenamerWindowBounds = null;
            s.DetailWindowBounds = null;
            return s;
        }

        /// <summary>
        /// Resets appearance-popup preferences (theme mode, accent, background, font scale,
        /// and grid-view visual options) back to factory defaults while preserving target
        /// directories, favorites, category-visibility filters, sorting rules, and general settings.
        /// </summary>
        public void ResetAppearanceToDefaults()
        {
            IngestSettings def = CreateDefault();
            ThemeMode = def.ThemeMode;
            DarkTheme = def.DarkTheme;
            ThemeAccentId = def.ThemeAccentId;
            CustomAccentHex = def.CustomAccentHex;
            ThemeBackgroundId = def.ThemeBackgroundId;
            CustomBackgroundHex = def.CustomBackgroundHex;
            UiFontScale = def.UiFontScale;
            ThumbnailFitMode = def.ThumbnailFitMode;
            ThumbnailAspectRatio = def.ThumbnailAspectRatio;
            PureImageGridMode = def.PureImageGridMode;
        }

        /// <summary>
        /// Creates a clean factory-default settings object for full settings reset.
        /// Transfer history (persisted separately in history.json) is not affected.
        /// </summary>
        public static IngestSettings ResetAllToDefaults()
        {
            return CreateDefault();
        }

        public static string NormalizeMultiSourceSplitMode(string mode)
        {
            if (string.Equals(mode, "none", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "merge", StringComparison.OrdinalIgnoreCase))
                return "none";
            if (string.Equals(mode, "card", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "source", StringComparison.OrdinalIgnoreCase))
                return "card";
            return "camera";
        }

        public static string NormalizeMultiCardIoMode(string mode)
        {
            if (string.Equals(mode, "parallel", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "concurrent", StringComparison.OrdinalIgnoreCase))
                return "parallel";
            if (string.Equals(mode, "sequential", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "serial", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "queue", StringComparison.OrdinalIgnoreCase))
                return "sequential";
            return "auto";
        }

        public static string NormalizeThumbnailFitMode(string mode)
        {
            return string.Equals(mode, "cover", StringComparison.OrdinalIgnoreCase) ? "cover" : "contain";
        }

        public static string NormalizeVideoLutSelection(string sel)
        {
            if (string.IsNullOrWhiteSpace(sel))
                return LutPresetIds.Auto;
            string s = sel.Trim();
            if (string.Equals(s, LutPresetIds.Off, StringComparison.OrdinalIgnoreCase)) return LutPresetIds.Off;
            if (string.Equals(s, LutPresetIds.Auto, StringComparison.OrdinalIgnoreCase)) return LutPresetIds.Auto;
            if (string.Equals(s, LutPresetIds.NikonNLog, StringComparison.OrdinalIgnoreCase)) return LutPresetIds.NikonNLog;
            if (string.Equals(s, LutPresetIds.RedLog3G10, StringComparison.OrdinalIgnoreCase)) return LutPresetIds.RedLog3G10;
            if (string.Equals(s, LutPresetIds.HlgBt2100, StringComparison.OrdinalIgnoreCase)) return LutPresetIds.HlgBt2100;
            if (string.Equals(s, LutPresetIds.SonySLog3, StringComparison.OrdinalIgnoreCase)) return LutPresetIds.SonySLog3;
            if (string.Equals(s, LutPresetIds.CanonCLog3, StringComparison.OrdinalIgnoreCase)) return LutPresetIds.CanonCLog3;
            if (s.StartsWith(LutPresetIds.FilePrefix, StringComparison.OrdinalIgnoreCase) && s.Length > LutPresetIds.FilePrefix.Length)
                return LutPresetIds.FilePrefix + s.Substring(LutPresetIds.FilePrefix.Length).Trim();
            return LutPresetIds.Auto;
        }

        public static double NormalizeVideoLutStrength(double val)
        {
            if (double.IsNaN(val) || double.IsInfinity(val)) return 1.0;
            if (val < 0.0) return 0.0;
            if (val > 1.0) return 1.0;
            return Math.Round(val, 3);
        }

        public static List<string> SanitizeCustomLutPaths(IList<string> raw, int maxCount)
        {
            List<string> res = new List<string>();
            if (raw == null || maxCount <= 0) return res;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < raw.Count && res.Count < maxCount; i++)
            {
                string p = (raw[i] ?? "").Trim();
                if (string.IsNullOrEmpty(p)) continue;
                if (seen.Add(p)) res.Add(p);
            }
            return res;
        }

        public static List<string> RecordCustomLutPath(IList<string> existing, string filePath, int maxCount)
        {
            List<string> list = new List<string>();
            string clean = (filePath ?? "").Trim();
            if (!string.IsNullOrEmpty(clean))
                list.Add(clean);
            if (existing != null)
            {
                for (int i = 0; i < existing.Count; i++)
                {
                    string p = (existing[i] ?? "").Trim();
                    if (string.IsNullOrEmpty(p)) continue;
                    if (!string.Equals(p, clean, StringComparison.OrdinalIgnoreCase))
                        list.Add(p);
                }
            }
            return SanitizeCustomLutPaths(list, maxCount);
        }

        public static string NormalizeThumbnailQualityMode(string mode)
        {
            if (string.Equals(mode, "low", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "ultra_low", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "lite", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "min", StringComparison.OrdinalIgnoreCase))
                return "low";
            if (string.Equals(mode, "medium", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "mid", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "eco", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "fast", StringComparison.OrdinalIgnoreCase))
                return "medium";
            if (string.Equals(mode, "high", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "standard", StringComparison.OrdinalIgnoreCase))
                return "high";
            return "auto";
        }

        public static int GetThumbnailDecodeEdge(string qualityMode)
        {
            string norm = NormalizeThumbnailQualityMode(qualityMode);
            if (string.Equals(norm, "low", StringComparison.Ordinal)) return 128;
            if (string.Equals(norm, "medium", StringComparison.Ordinal)) return 200;
            return 420;
        }

        public static string NormalizeThumbnailAspectRatio(string ratio)
        {
            if (string.Equals(ratio, "16:9", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ratio, "16_9", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ratio, "wide", StringComparison.OrdinalIgnoreCase))
                return "16:9";
            return "3:2";
        }

        public static double GetThumbnailAspectRatioValue(string ratio)
        {
            return string.Equals(NormalizeThumbnailAspectRatio(ratio), "16:9", StringComparison.OrdinalIgnoreCase)
                ? (16.0 / 9.0)
                : 1.5;
        }

        public static string NormalizeRecentDirectoryPath(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return "";
            string trimmed = dirPath.Trim();
            if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
                trimmed = trimmed + "\\";
            try
            {
                string full = Path.GetFullPath(trimmed);
                string root = Path.GetPathRoot(full) ?? "";
                if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                    return full;
                return full.TrimEnd('\\', '/');
            }
            catch
            {
                if (trimmed.Length == 3 && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/'))
                    return trimmed.Substring(0, 2) + "\\";
                return trimmed.TrimEnd('\\', '/');
            }
        }

        public static List<string> SanitizeRecentDirectories(IList<string> raw, int maxCount)
        {
            List<string> result = new List<string>();
            if (raw == null || raw.Count == 0 || maxCount <= 0) return result;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string item in raw)
            {
                string norm = NormalizeRecentDirectoryPath(item);
                if (string.IsNullOrEmpty(norm)) continue;
                if (seen.Add(norm))
                {
                    result.Add(norm);
                    if (result.Count >= maxCount) break;
                }
            }
            return result;
        }

        public static List<string> RecordRecentDirectory(IList<string> existing, string dirPath, int maxCount)
        {
            int cap = maxCount > 0 ? maxCount : MaxRecentTargetDirs;
            List<string> next = new List<string>();
            string norm = NormalizeRecentDirectoryPath(dirPath);
            if (!string.IsNullOrEmpty(norm))
                next.Add(norm);
            if (existing != null)
            {
                foreach (string item in existing)
                {
                    string n = NormalizeRecentDirectoryPath(item);
                    if (string.IsNullOrEmpty(n)) continue;
                    bool dup = false;
                    for (int i = 0; i < next.Count; i++)
                    {
                        if (string.Equals(next[i], n, StringComparison.OrdinalIgnoreCase))
                        {
                            dup = true;
                            break;
                        }
                    }
                    if (!dup)
                    {
                        next.Add(n);
                        if (next.Count >= cap) break;
                    }
                }
            }
            return next;
        }

        public static bool IsDirectoryInList(IList<string> existing, string dirPath)
        {
            if (existing == null || existing.Count == 0) return false;
            string norm = NormalizeRecentDirectoryPath(dirPath);
            if (string.IsNullOrEmpty(norm)) return false;
            for (int i = 0; i < existing.Count; i++)
            {
                string n = NormalizeRecentDirectoryPath(existing[i]);
                if (string.Equals(n, norm, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static List<string> ToggleFavoriteDirectory(IList<string> existing, string dirPath, int maxCount, out bool isNowFavorite)
        {
            int cap = maxCount > 0 ? maxCount : MaxFavoriteTargetDirs;
            List<string> clean = SanitizeRecentDirectories(existing, cap);
            string norm = NormalizeRecentDirectoryPath(dirPath);
            if (string.IsNullOrEmpty(norm))
            {
                isNowFavorite = false;
                return clean;
            }

            for (int i = 0; i < clean.Count; i++)
            {
                if (string.Equals(clean[i], norm, StringComparison.OrdinalIgnoreCase))
                {
                    clean.RemoveAt(i);
                    isNowFavorite = false;
                    return clean;
                }
            }

            if (clean.Count >= cap)
            {
                isNowFavorite = false;
                return clean;
            }

            clean.Add(norm);
            isNowFavorite = true;
            return clean;
        }

        public static string NormalizeWriteVerifyMode(string mode)
        {
            if (string.Equals(mode, "buffered", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "fast", StringComparison.OrdinalIgnoreCase))
                return "buffered";
            // Legacy "strict_writethrough" / "writethrough" / "strict" all map smoothly to "strict" (安全模式)
            return "strict";
        }

        public static string NormalizeViewMode(string mode)
        {
            if (string.Equals(mode, "list", StringComparison.OrdinalIgnoreCase)) return "list";
            if (string.Equals(mode, "small", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "compact", StringComparison.OrdinalIgnoreCase)) return "small";
            return "grid";
        }

        public IngestRules ToRules()
        {
            IngestRules r = new IngestRules();
            r.GroupPixelShift = GroupPixelShift;
            r.GroupFocusShift = GroupFocusShift;
            r.SeparateNevProxy = SeparateNevProxy;
            r.SeparateR3dProxy = SeparateR3dProxy;
            r.MergeRawJpg = MergeRawJpg;
            r.KeepProtectedOnCut = KeepProtectedOnCut;
            r.SplitByShootDate = SplitByShootDate;
            r.DateFormatStyle = string.IsNullOrEmpty(DateFormatStyle) ? "dash_pad" : DateFormatStyle;
            r.MultiSourceSplitMode = NormalizeMultiSourceSplitMode(MultiSourceSplitMode);
            r.MultiCardIoMode = NormalizeMultiCardIoMode(MultiCardIoMode);
            return r;
        }

        public static double NormalizeFontScale(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.80) return 1.0;
            if (value > 1.35) return 1.25;
            double best = ThemeCatalog.FontScaleSteps[0];
            double bestDist = Math.Abs(value - best);
            for (int i = 1; i < ThemeCatalog.FontScaleSteps.Length; i++)
            {
                double d = Math.Abs(value - ThemeCatalog.FontScaleSteps[i]);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = ThemeCatalog.FontScaleSteps[i];
                }
            }
            return best;
        }

        public static string NormalizeThemeMode(string mode)
        {
            if (string.Equals(mode, "dark", StringComparison.OrdinalIgnoreCase)) return "dark";
            if (string.Equals(mode, "light", StringComparison.OrdinalIgnoreCase)) return "light";
            return "system";
        }

        public static bool ResolveEffectiveDarkTheme(string themeMode, bool systemIsDark)
        {
            string norm = NormalizeThemeMode(themeMode);
            if (string.Equals(norm, "dark", StringComparison.Ordinal)) return true;
            if (string.Equals(norm, "light", StringComparison.Ordinal)) return false;
            return systemIsDark;
        }

        public static string NormalizeThemeAccentId(string id)
        {
            return ThemeCatalog.NormalizeAccentId(id);
        }

        public static string NormalizeCustomAccentHex(string hex)
        {
            return ThemeCatalog.NormalizeCustomAccentHex(hex, "#FF0078D4");
        }

        public static string NormalizeThemeBackgroundId(string id)
        {
            return ThemeCatalog.NormalizeBackgroundId(id);
        }

        public static string NormalizeCustomBackgroundHex(string hex)
        {
            return ThemeCatalog.NormalizeCustomBackgroundHex(hex, "#FF181A1F");
        }
    }

    public static class FormatUtilities
    {
        public static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] units = new string[] { "B", "KB", "MB", "GB", "TB", "PB" };
            double size = bytes;
            int idx = 0;
            while (size >= 1024.0 && idx < units.Length - 1)
            {
                size /= 1024.0;
                idx++;
            }
            if (idx == 0) return string.Format("{0} B", bytes);
            return string.Format("{0:0.##} {1}", size, units[idx]);
        }

        public static string FormatCompactBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] units = new string[] { "B", "KB", "MB", "GB", "TB", "PB" };
            double size = bytes;
            int idx = 0;
            while (size >= 1024.0 && idx < units.Length - 1)
            {
                size /= 1024.0;
                idx++;
            }
            if (idx == 0) return string.Format("{0} B", bytes);
            if (size >= 99.95 && idx < units.Length - 1 && Math.Round(size, 1) >= 1024.0)
            {
                size /= 1024.0;
                idx++;
            }
            if (size >= 100.0)
                return string.Format("{0:0.#} {1}", size, units[idx]);
            return string.Format("{0:0.##} {1}", size, units[idx]);
        }

        public static string FormatProgressPercent(double percent, bool isFinalState)
        {
            if (double.IsNaN(percent) || double.IsInfinity(percent) || percent <= 0.0)
                return "0%";
            if (percent >= 100.0)
                return isFinalState ? "100%" : "99.9%";
            if (!isFinalState && percent > 99.9)
                return "99.9%";
            if (isFinalState && percent >= 99.95)
                return "100%";
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.0}%", percent);
        }

        public static string FormatAverageSpeedLabel(double bytesPerSec)
        {
            if (double.IsNaN(bytesPerSec) || double.IsInfinity(bytesPerSec) || bytesPerSec <= 1.0)
                return "均速 --";
            double mbps = bytesPerSec / (1024.0 * 1024.0);
            if (mbps >= 1000.0)
                return string.Format(System.Globalization.CultureInfo.InvariantCulture, "均速 {0:0.00} GB/s", mbps / 1024.0);
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "均速 {0:0.0} MB/s", mbps);
        }

        public static string FormatHistoryAverageSpeed(long totalBytes, double elapsedSeconds)
        {
            if (totalBytes <= 0 || double.IsNaN(elapsedSeconds) || double.IsInfinity(elapsedSeconds) || elapsedSeconds <= 0.05)
                return "";
            double bps = totalBytes / elapsedSeconds;
            if (bps >= 1024.0 * 1024.0 * 1024.0)
                return string.Format(System.Globalization.CultureInfo.InvariantCulture, "均速 {0:0.00} GB/s", bps / (1024.0 * 1024.0 * 1024.0));
            if (bps >= 1024.0 * 1024.0)
                return string.Format(System.Globalization.CultureInfo.InvariantCulture, "均速 {0:0.0} MB/s", bps / (1024.0 * 1024.0));
            if (bps >= 1024.0)
                return string.Format(System.Globalization.CultureInfo.InvariantCulture, "均速 {0:0} KB/s", bps / 1024.0);
            return "";
        }

        public static string FormatCompactDirectoryPath(string fullFilePath, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(fullFilePath)) return "";
            string dir = "";
            try
            {
                dir = Path.GetDirectoryName(fullFilePath.Trim()) ?? "";
            }
            catch
            {
                dir = fullFilePath.Trim();
            }
            if (string.IsNullOrEmpty(dir))
                return fullFilePath.Trim();

            string root = "";
            try { root = Path.GetPathRoot(dir) ?? ""; } catch { }
            if (!string.IsNullOrEmpty(root) && string.Equals(dir, root, StringComparison.OrdinalIgnoreCase))
                return dir;

            dir = dir.TrimEnd('\\', '/');
            int limit = maxChars >= 16 ? maxChars : 34;
            if (dir.Length <= limit)
                return dir;

            string prefix = !string.IsNullOrEmpty(root) ? root.TrimEnd('\\', '/') : "";
            string rest = !string.IsNullOrEmpty(root) && dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? dir.Substring(root.Length)
                : dir;
            string[] segs = rest.Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length == 0)
                return dir;

            if (segs.Length >= 2)
            {
                string twoSeg = (string.IsNullOrEmpty(prefix) ? "..." : (prefix + "\\..."))
                    + "\\" + segs[segs.Length - 2] + "\\" + segs[segs.Length - 1];
                if (twoSeg.Length <= limit || segs.Length == 2)
                    return twoSeg;
            }

            string oneSeg = (string.IsNullOrEmpty(prefix) ? "..." : (prefix + "\\..."))
                + "\\" + segs[segs.Length - 1];
            return oneSeg;
        }

        private static readonly Regex NikonZSeriesRegex = new Regex(
            @"^Z\s*([0-9]+)(?:_([2-9]))?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NikonZNamedRegex = new Regex(
            @"^Z\s*(fc|f|r)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Dictionary<string, string> BrandDisplayMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "NIKON", "Nikon" },
            { "SONY", "Sony" },
            { "CANON", "Canon" },
            { "FUJIFILM", "Fujifilm" },
            { "PANASONIC", "Panasonic" },
            { "LEICA", "Leica" },
            { "HASSELBLAD", "Hasselblad" },
            { "OLYMPUS", "Olympus" },
            { "PENTAX", "Pentax" },
            { "SIGMA", "Sigma" },
            { "LUMIX", "Lumix" },
            { "RICOH", "Ricoh" },
            { "APPLE", "Apple" }
        };

        private static string ConvertGenerationDigitToRoman(string digit)
        {
            switch (digit)
            {
                case "2": return "II";
                case "3": return "III";
                case "4": return "IV";
                case "5": return "V";
                case "6": return "VI";
                case "7": return "VII";
                case "8": return "VIII";
                case "9": return "IX";
                default: return digit ?? "";
            }
        }

        /// <summary>
        /// Formats raw EXIF camera model strings for clean UI display:
        /// e.g. "NIKON Z6_3" -> "Nikon Z6III", "NIKON Z 7_2" -> "Nikon Z7II", "NIKON ZR" -> "Nikon ZR".
        /// Unlisted models fall back cleanly by normalizing brand casing and replacing underscores with spaces.
        /// </summary>
        public static string FormatCameraModelDisplay(string rawModel)
        {
            if (string.IsNullOrWhiteSpace(rawModel)) return "";
            string s = Regex.Replace(rawModel.Trim(), @"\s+", " ");

            // Strip "NIKON CORPORATION " verbose EXIF make prefix if present
            if (s.StartsWith("NIKON CORPORATION ", StringComparison.OrdinalIgnoreCase))
                s = "Nikon " + s.Substring("NIKON CORPORATION ".Length).Trim();

            string brand = null;
            string rest = s;
            int spIdx = s.IndexOf(' ');
            if (spIdx > 0)
            {
                string firstTok = s.Substring(0, spIdx);
                string mappedBrand;
                if (BrandDisplayMap.TryGetValue(firstTok, out mappedBrand))
                {
                    brand = mappedBrand;
                    rest = s.Substring(spIdx + 1).Trim();
                }
            }

            if (string.Equals(brand, "Nikon", StringComparison.Ordinal))
            {
                Match zm = NikonZSeriesRegex.Match(rest);
                if (zm.Success)
                {
                    string num = zm.Groups[1].Value;
                    string gen = zm.Groups[2].Success ? ConvertGenerationDigitToRoman(zm.Groups[2].Value) : "";
                    return "Nikon Z" + num + gen;
                }
                Match zn = NikonZNamedRegex.Match(rest);
                if (zn.Success)
                {
                    string suffix = zn.Groups[1].Value;
                    if (string.Equals(suffix, "r", StringComparison.OrdinalIgnoreCase))
                        return "Nikon ZR";
                    return "Nikon Z" + suffix.ToLowerInvariant();
                }
            }

            string cleanRest = Regex.Replace(rest.Replace('_', ' '), @"\s+", " ").Trim();
            if (!string.IsNullOrEmpty(brand))
                return string.IsNullOrEmpty(cleanRest) ? brand : (brand + " " + cleanRest);
            return cleanRest;
        }

        public static string FormatSeconds(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "--";
            int total = (int)Math.Round(seconds);
            if (total < 60) return string.Format("{0} 秒", total);
            int mins = total / 60;
            int secs = total % 60;
            if (mins < 60) return string.Format("{0} 分 {1} 秒", mins, secs);
            int hrs = mins / 60;
            mins = mins % 60;
            return string.Format("{0} 小时 {1} 分", hrs, mins);
        }
    }

    public sealed class ListColumnWidths
    {
        public double Select { get; set; }
        public double Thumb { get; set; }
        public double Name { get; set; }
        public double Tag { get; set; }
        public double Flag { get; set; }
        public double Exif { get; set; }
        public double Time { get; set; }
        public double Size { get; set; }
        public double Target { get; set; }
        public double Action { get; set; }

        public double TotalWidth
        {
            get { return Select + Thumb + Name + Tag + Flag + Exif + Time + Size + Target + Action; }
        }
    }

    public static class ListColumnLayoutHelper
    {
        public const double MinThumbColumnWidth = 76.0;

        /// <summary>
        /// Computes proportional fluid column widths for InspectorListView so fullscreen
        /// viewports (1080p/2K/4K) utilize 100% width with zero right-edge whitespace,
        /// while guaranteeing unclipped 60x40 thumbnails (Thumb >= 76) and non-truncated timestamps/sizes.
        /// </summary>
        public static ListColumnWidths Compute(double availableWidth)
        {
            return Compute(availableWidth, 1.0);
        }

        public static ListColumnWidths Compute(double availableWidth, double fontScale)
        {
            double avail = (double.IsNaN(availableWidth) || double.IsInfinity(availableWidth) || availableWidth < 480.0)
                ? 780.0
                : Math.Floor(availableWidth);
            double fs = (double.IsNaN(fontScale) || fontScale < 1.0) ? 1.0 : Math.Min(1.35, fontScale);

            bool ultraNarrow = avail < 680.0;
            bool wide = avail >= 1000.0;
            bool ultraWide = avail >= 1500.0;

            ListColumnWidths w = new ListColumnWidths();
            // Locked symmetric edge columns (Select / Thumb); locate action is embedded in Target column
            w.Select = 36.0;
            w.Thumb = MinThumbColumnWidth; // 76px = 60px thumb + exact 8px symmetric left/right padding
            w.Flag = Math.Round((wide ? 60.0 : 54.0) * fs);
            w.Time = Math.Round((ultraWide ? 98.0 : (wide ? 94.0 : 92.0)) * fs);
            w.Size = Math.Round((wide ? 78.0 : 72.0) * fs);
            w.Action = 0.0;

            double fixedSum = w.Select + w.Thumb + w.Flag + w.Time + w.Size;

            if (ultraNarrow)
            {
                w.Exif = 0.0;
                double minName = 104.0, minTag = 72.0, minTarget = 114.0;
                double minFlex = minName + minTag + minTarget;
                double extra = Math.Max(0.0, avail - fixedSum - minFlex);
                w.Name = Math.Floor(minName + extra * 0.36);
                w.Tag = Math.Floor(minTag + extra * 0.22);
                w.Target = Math.Max(minTarget, avail - fixedSum - w.Name - w.Tag);
                return w;
            }

            double baseName = 104.0;
            double baseTag = 78.0;
            double baseExif = 132.0;
            double baseTarget = 104.0;
            double baseFlexSum = baseName + baseTag + baseExif + baseTarget;
            double extraFlex = Math.Max(0.0, avail - fixedSum - baseFlexSum);

            double maxAddName = Math.Round(118.0 * fs);
            double maxAddTag = Math.Round(26.0 * fs);
            double addName = Math.Min(maxAddName, Math.Floor(extraFlex * 0.18));
            double addTag = Math.Min(maxAddTag, Math.Floor(extraFlex * 0.08));
            double remForExifAndTarget = Math.Max(0.0, extraFlex - addName - addTag);
            double addExif = Math.Floor(remForExifAndTarget * 0.55);
            double addTarget = Math.Max(0.0, remForExifAndTarget - addExif);

            w.Name = baseName + addName;
            w.Tag = baseTag + addTag;
            w.Exif = baseExif + addExif;
            w.Target = baseTarget + addTarget;
            return w;
        }
    }

    public sealed class SubFilterState
    {
        private readonly HashSet<string> _included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IsAll
        {
            get { return _included.Count == 0 && _excluded.Count == 0; }
        }

        public int IncludedCount
        {
            get { return _included.Count; }
        }

        public int ExcludedCount
        {
            get { return _excluded.Count; }
        }

        public void Reset()
        {
            _included.Clear();
            _excluded.Clear();
        }

        public void LeftClick(string key, bool additive)
        {
            if (string.IsNullOrEmpty(key) || string.Equals(key, "all", StringComparison.OrdinalIgnoreCase))
            {
                Reset();
                return;
            }

            if (additive)
            {
                _excluded.Clear();
                if (_included.Contains(key))
                    _included.Remove(key);
                else
                    _included.Add(key);
                return;
            }

            if (_excluded.Count == 0 && _included.Count == 1 && _included.Contains(key))
            {
                Reset();
                return;
            }

            _excluded.Clear();
            _included.Clear();
            _included.Add(key);
        }

        public bool RightClick(string key)
        {
            if (string.IsNullOrEmpty(key) || string.Equals(key, "all", StringComparison.OrdinalIgnoreCase))
                return false;

            _included.Clear();
            if (_excluded.Contains(key))
                _excluded.Remove(key);
            else
                _excluded.Add(key);
            return true;
        }

        public bool Matches(string subcategory)
        {
            string sub = subcategory ?? "";
            if (_included.Count > 0)
                return _included.Contains(sub);
            if (_excluded.Count > 0)
                return !_excluded.Contains(sub);
            return true;
        }

        public string GetPillState(string key)
        {
            if (string.Equals(key, "all", StringComparison.OrdinalIgnoreCase))
                return IsAll ? "included" : "normal";
            if (_included.Contains(key ?? ""))
                return "included";
            if (_excluded.Contains(key ?? ""))
                return "excluded";
            return "normal";
        }
    }

    /// <summary>
    /// Serializable window geometry snapshot (normal bounds + maximized flag).
    /// Legacy settings JSON without these properties deserializes to null and falls back to centered defaults.
    /// </summary>
    [DataContract]
    public class WindowBoundsState
    {
        [DataMember] public double Left { get; set; }
        [DataMember] public double Top { get; set; }
        [DataMember] public double Width { get; set; }
        [DataMember] public double Height { get; set; }
        [DataMember] public bool Maximized { get; set; }
        [DataMember] public double SavedDpiScaleX { get; set; }
        [DataMember] public double SavedDpiScaleY { get; set; }

        public WindowBoundsState Clone()
        {
            return new WindowBoundsState
            {
                Left = Left,
                Top = Top,
                Width = Width,
                Height = Height,
                Maximized = Maximized,
                SavedDpiScaleX = SavedDpiScaleX,
                SavedDpiScaleY = SavedDpiScaleY
            };
        }
    }

    /// <summary>
    /// Online monitor visible work area (in logical DIP coordinates, with optional per-monitor DPI & physical pixel bounds)
    /// for pure-math multi-monitor and mixed-DPI clamping.
    /// </summary>
    public struct ScreenWorkAreaRect
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool IsPrimary { get; set; }
        public double DpiScaleX { get; set; }
        public double DpiScaleY { get; set; }
        public bool HasPixelBounds { get; set; }
        public double PixelLeft { get; set; }
        public double PixelTop { get; set; }
        public double PixelWidth { get; set; }
        public double PixelHeight { get; set; }

        public double Right { get { return Left + Width; } }
        public double Bottom { get { return Top + Height; } }
        public double PixelRight { get { return PixelLeft + PixelWidth; } }
        public double PixelBottom { get { return PixelTop + PixelHeight; } }

        public ScreenWorkAreaRect(double left, double top, double width, double height, bool isPrimary)
            : this()
        {
            Left = left;
            Top = top;
            Width = width;
            Height = height;
            IsPrimary = isPrimary;
            DpiScaleX = 1.0;
            DpiScaleY = 1.0;
            HasPixelBounds = false;
        }

        public ScreenWorkAreaRect(
            double left, double top, double width, double height, bool isPrimary,
            double dpiScaleX, double dpiScaleY,
            double pixelLeft, double pixelTop, double pixelWidth, double pixelHeight)
            : this()
        {
            Left = left;
            Top = top;
            Width = width;
            Height = height;
            IsPrimary = isPrimary;
            DpiScaleX = dpiScaleX > 0.1 ? dpiScaleX : 1.0;
            DpiScaleY = dpiScaleY > 0.1 ? dpiScaleY : 1.0;
            HasPixelBounds = pixelWidth > 50.0 && pixelHeight > 50.0;
            PixelLeft = pixelLeft;
            PixelTop = pixelTop;
            PixelWidth = pixelWidth;
            PixelHeight = pixelHeight;
        }
    }

    public sealed class ResolvedWindowBounds
    {
        public bool UseManualLocation { get; set; }
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Maximized { get; set; }
        public bool WasRepositionedToPrimary { get; set; }
        public bool WasClampedToWorkArea { get; set; }
        public bool HasPixelPlacement { get; set; }
        public int PixelLeft { get; set; }
        public int PixelTop { get; set; }
        public int PixelWidth { get; set; }
        public int PixelHeight { get; set; }
        public double TargetDpiScaleX { get; set; }
        public double TargetDpiScaleY { get; set; }
    }

    /// <summary>
    /// Pure static helper for restoring and capturing window bounds safely across multi-monitor changes.
    /// </summary>
    public static class WindowGeometryHelper
    {
        private const double MinimizedSentinelCoord = -20000.0;

        public static bool IsValidRect(double left, double top, double width, double height)
        {
            if (double.IsNaN(left) || double.IsInfinity(left)) return false;
            if (double.IsNaN(top) || double.IsInfinity(top)) return false;
            if (double.IsNaN(width) || double.IsInfinity(width)) return false;
            if (double.IsNaN(height) || double.IsInfinity(height)) return false;
            if (width <= 10.0 || height <= 10.0) return false;
            if (left <= MinimizedSentinelCoord || top <= MinimizedSentinelCoord) return false;
            return true;
        }

        public static WindowBoundsState CaptureBounds(
            bool isMinimized,
            bool isMaximized,
            double restoreLeft,
            double restoreTop,
            double restoreWidth,
            double restoreHeight,
            double actualLeft,
            double actualTop,
            double actualWidth,
            double actualHeight,
            WindowBoundsState previous)
        {
            // Ignore Minimized state completely so closing from taskbar/minimized never persists minimized coordinates.
            if (isMinimized)
                return previous != null ? previous.Clone() : null;

            double l;
            double t;
            double w;
            double h;
            if (IsValidRect(restoreLeft, restoreTop, restoreWidth, restoreHeight))
            {
                l = restoreLeft;
                t = restoreTop;
                w = restoreWidth;
                h = restoreHeight;
            }
            else if (!isMaximized && IsValidRect(actualLeft, actualTop, actualWidth, actualHeight))
            {
                l = actualLeft;
                t = actualTop;
                w = actualWidth;
                h = actualHeight;
            }
            else if (previous != null && IsValidRect(previous.Left, previous.Top, previous.Width, previous.Height))
            {
                l = previous.Left;
                t = previous.Top;
                w = previous.Width;
                h = previous.Height;
            }
            else
            {
                return previous != null ? previous.Clone() : null;
            }

            return new WindowBoundsState
            {
                Left = Math.Round(l, 1),
                Top = Math.Round(t, 1),
                Width = Math.Round(w, 1),
                Height = Math.Round(h, 1),
                Maximized = isMaximized
            };
        }

        public static ResolvedWindowBounds ResolveRestoredBounds(
            WindowBoundsState saved,
            double minWidth,
            double minHeight,
            IList<ScreenWorkAreaRect> monitors)
        {
            ResolvedWindowBounds fallback = new ResolvedWindowBounds { UseManualLocation = false };
            if (saved == null || !IsValidRect(saved.Left, saved.Top, saved.Width, saved.Height))
                return fallback;
            if (monitors == null || monitors.Count == 0)
                return fallback;

            List<ScreenWorkAreaRect> validMonitors = new List<ScreenWorkAreaRect>();
            ScreenWorkAreaRect primary = new ScreenWorkAreaRect();
            bool hasPrimary = false;
            for (int i = 0; i < monitors.Count; i++)
            {
                ScreenWorkAreaRect m = monitors[i];
                if (double.IsNaN(m.Width) || double.IsInfinity(m.Width) || m.Width <= 50.0) continue;
                if (double.IsNaN(m.Height) || double.IsInfinity(m.Height) || m.Height <= 50.0) continue;
                validMonitors.Add(m);
                if (m.IsPrimary && !hasPrimary)
                {
                    primary = m;
                    hasPrimary = true;
                }
            }
            if (validMonitors.Count == 0)
                return fallback;
            if (!hasPrimary)
                primary = validMonitors[0];

            double effMinW = (!double.IsNaN(minWidth) && !double.IsInfinity(minWidth) && minWidth > 0.0) ? minWidth : 200.0;
            double effMinH = (!double.IsNaN(minHeight) && !double.IsInfinity(minHeight) && minHeight > 0.0) ? minHeight : 160.0;

            double w = Math.Max(effMinW, saved.Width);
            double h = Math.Max(effMinH, saved.Height);
            double savedRight = saved.Left + w;
            double savedBottom = saved.Top + h;

            int bestIdx = -1;
            double bestArea = 0.0;
            double bestInterW = 0.0;
            double bestInterH = 0.0;
            for (int i = 0; i < validMonitors.Count; i++)
            {
                ScreenWorkAreaRect m = validMonitors[i];
                double ix1 = Math.Max(saved.Left, m.Left);
                double iy1 = Math.Max(saved.Top, m.Top);
                double ix2 = Math.Min(savedRight, m.Right);
                double iy2 = Math.Min(savedBottom, m.Bottom);
                double iw = ix2 - ix1;
                double ih = iy2 - iy1;
                if (iw > 0.0 && ih > 0.0)
                {
                    double area = iw * ih;
                    if (area > bestArea)
                    {
                        bestArea = area;
                        bestInterW = iw;
                        bestInterH = ih;
                        bestIdx = i;
                    }
                }
            }

            double minVisibleW = Math.Min(120.0, w * 0.25);
            double minVisibleH = Math.Min(60.0, h * 0.25);
            bool landedOnOnlineMonitor = bestIdx >= 0 && bestInterW >= minVisibleW && bestInterH >= minVisibleH;

            if (!landedOnOnlineMonitor)
            {
                // Saved position lies outside all currently online monitors (e.g. secondary display unplugged):
                // fit within primary work area and re-center cleanly.
                double pw = Math.Min(w, primary.Width);
                double ph = Math.Min(h, primary.Height);
                if (primary.Width >= effMinW) pw = Math.Max(effMinW, pw);
                if (primary.Height >= effMinH) ph = Math.Max(effMinH, ph);
                double pLeft = primary.Left + Math.Floor((primary.Width - pw) * 0.5);
                double pTop = primary.Top + Math.Floor((primary.Height - ph) * 0.5);
                return new ResolvedWindowBounds
                {
                    UseManualLocation = true,
                    Left = pLeft,
                    Top = pTop,
                    Width = pw,
                    Height = ph,
                    Maximized = saved.Maximized,
                    WasRepositionedToPrimary = true
                };
            }

            ScreenWorkAreaRect target = validMonitors[bestIdx];
            double cw = Math.Min(w, target.Width);
            double ch = Math.Min(h, target.Height);
            if (target.Width >= effMinW) cw = Math.Max(effMinW, cw);
            if (target.Height >= effMinH) ch = Math.Max(effMinH, ch);

            double cLeft = Math.Max(target.Left, Math.Min(saved.Left, target.Right - cw));
            double cTop = Math.Max(target.Top, Math.Min(saved.Top, target.Bottom - ch));
            return new ResolvedWindowBounds
            {
                UseManualLocation = true,
                Left = cLeft,
                Top = cTop,
                Width = cw,
                Height = ch,
                Maximized = saved.Maximized,
                WasRepositionedToPrimary = false,
                WasClampedToWorkArea = (Math.Abs(cw - saved.Width) > 0.5 || Math.Abs(ch - saved.Height) > 0.5
                    || Math.Abs(cLeft - saved.Left) > 0.5 || Math.Abs(cTop - saved.Top) > 0.5)
            };
        }

        /// <summary>
        /// Computes safe first-launch / default bounds inside a target monitor's visible work area.
        /// Preserves preferred dimensions when they comfortably fit; shrinks proportionally and centers
        /// when the screen is narrower (e.g. portrait laptop) or shorter (e.g. 1080p @ 125%/150% or 1366x768).
        /// </summary>
        public static ResolvedWindowBounds ResolveInitialBounds(
            double preferredWidth,
            double preferredHeight,
            double minWidth,
            double minHeight,
            ScreenWorkAreaRect targetWorkArea,
            double maxFillRatio)
        {
            ResolvedWindowBounds fallback = new ResolvedWindowBounds { UseManualLocation = false };
            if (double.IsNaN(targetWorkArea.Width) || double.IsInfinity(targetWorkArea.Width) || targetWorkArea.Width <= 100.0)
                return fallback;
            if (double.IsNaN(targetWorkArea.Height) || double.IsInfinity(targetWorkArea.Height) || targetWorkArea.Height <= 100.0)
                return fallback;

            double ratio = (double.IsNaN(maxFillRatio) || double.IsInfinity(maxFillRatio) || maxFillRatio <= 0.5 || maxFillRatio > 1.0)
                ? 0.94
                : maxFillRatio;
            double prefW = (!double.IsNaN(preferredWidth) && !double.IsInfinity(preferredWidth) && preferredWidth > 100.0)
                ? preferredWidth : 1024.0;
            double prefH = (!double.IsNaN(preferredHeight) && !double.IsInfinity(preferredHeight) && preferredHeight > 100.0)
                ? preferredHeight : 680.0;
            double effMinW = (!double.IsNaN(minWidth) && !double.IsInfinity(minWidth) && minWidth > 0.0) ? minWidth : 320.0;
            double effMinH = (!double.IsNaN(minHeight) && !double.IsInfinity(minHeight) && minHeight > 0.0) ? minHeight : 240.0;

            double workW = targetWorkArea.Width;
            double workH = targetWorkArea.Height;

            double w = prefW;
            bool clamped = false;
            if (prefW > workW - 16.0)
            {
                double maxFitW = Math.Floor(workW * ratio);
                double floorW = Math.Min(effMinW, workW);
                w = Math.Min(workW, Math.Max(floorW, maxFitW));
                clamped = true;
            }
            else if (w < effMinW && workW >= effMinW)
            {
                w = effMinW;
            }

            double h = prefH;
            if (prefH > workH - 16.0)
            {
                double maxFitH = Math.Floor(workH * ratio);
                double floorH = Math.Min(effMinH, workH);
                h = Math.Min(workH, Math.Max(floorH, maxFitH));
                clamped = true;
            }
            else if (h < effMinH && workH >= effMinH)
            {
                h = effMinH;
            }

            double left = targetWorkArea.Left + Math.Floor(Math.Max(0.0, (workW - w) * 0.5));
            double top = targetWorkArea.Top + Math.Floor(Math.Max(0.0, (workH - h) * 0.5));

            double scaleX = targetWorkArea.DpiScaleX > 0.1 ? targetWorkArea.DpiScaleX : 1.0;
            double scaleY = targetWorkArea.DpiScaleY > 0.1 ? targetWorkArea.DpiScaleY : 1.0;
            ResolvedWindowBounds res = new ResolvedWindowBounds
            {
                UseManualLocation = true,
                Left = left,
                Top = top,
                Width = w,
                Height = h,
                Maximized = false,
                WasRepositionedToPrimary = false,
                WasClampedToWorkArea = clamped,
                TargetDpiScaleX = scaleX,
                TargetDpiScaleY = scaleY
            };

            if (targetWorkArea.HasPixelBounds)
            {
                int pixW = Math.Min((int)Math.Floor(targetWorkArea.PixelWidth), Math.Max(100, (int)Math.Round(w * scaleX)));
                int pixH = Math.Min((int)Math.Floor(targetWorkArea.PixelHeight), Math.Max(100, (int)Math.Round(h * scaleY)));
                int pixL = (int)Math.Round(targetWorkArea.PixelLeft + Math.Max(0.0, (targetWorkArea.PixelWidth - pixW) * 0.5));
                int pixT = (int)Math.Round(targetWorkArea.PixelTop + Math.Max(0.0, (targetWorkArea.PixelHeight - pixH) * 0.5));
                res.HasPixelPlacement = true;
                res.PixelLeft = pixL;
                res.PixelTop = pixT;
                res.PixelWidth = pixW;
                res.PixelHeight = pixH;
            }

            return res;
        }

        /// <summary>
        /// Mixed-DPI aware window restoration across heterogeneous multi-monitor setups (e.g. 200% 4K primary + 100% 1080p secondary).
        /// Uses physical virtual-desktop pixel hit-testing to avoid coordinate overlap and evaluates logical capacity using each
        /// monitor's own effective DPI scale. Falls back to ResolveRestoredBounds when pixel bounds are not provided.
        /// </summary>
        public static ResolvedWindowBounds ResolveMixedDpiRestoredBounds(
            WindowBoundsState saved,
            double minWidth,
            double minHeight,
            IList<ScreenWorkAreaRect> monitors,
            double primaryScaleX,
            double primaryScaleY)
        {
            if (saved == null || !IsValidRect(saved.Left, saved.Top, saved.Width, saved.Height) || monitors == null || monitors.Count == 0)
                return new ResolvedWindowBounds { UseManualLocation = false };

            bool allHavePixels = true;
            for (int i = 0; i < monitors.Count; i++)
            {
                if (!monitors[i].HasPixelBounds)
                {
                    allHavePixels = false;
                    break;
                }
            }
            if (!allHavePixels)
                return ResolveRestoredBounds(saved, minWidth, minHeight, monitors);

            double pScaleX = primaryScaleX > 0.1 ? primaryScaleX : 1.0;
            double pScaleY = primaryScaleY > 0.1 ? primaryScaleY : 1.0;
            double srcScaleX = saved.SavedDpiScaleX > 0.1 ? saved.SavedDpiScaleX : pScaleX;
            double srcScaleY = saved.SavedDpiScaleY > 0.1 ? saved.SavedDpiScaleY : pScaleY;

            double effMinW = (!double.IsNaN(minWidth) && !double.IsInfinity(minWidth) && minWidth > 0.0) ? minWidth : 200.0;
            double effMinH = (!double.IsNaN(minHeight) && !double.IsInfinity(minHeight) && minHeight > 0.0) ? minHeight : 160.0;

            double desiredDipW = Math.Max(effMinW, saved.Width);
            double desiredDipH = Math.Max(effMinH, saved.Height);
            double savedPixL = saved.Left * srcScaleX;
            double savedPixT = saved.Top * srcScaleY;
            double savedPixW = desiredDipW * srcScaleX;
            double savedPixH = desiredDipH * srcScaleY;
            double savedPixR = savedPixL + savedPixW;
            double savedPixB = savedPixT + savedPixH;

            ScreenWorkAreaRect primary = monitors[0];
            bool hasPrimary = false;
            int bestIdx = -1;
            double bestArea = 0.0;
            double bestInterW = 0.0;
            double bestInterH = 0.0;
            for (int i = 0; i < monitors.Count; i++)
            {
                ScreenWorkAreaRect m = monitors[i];
                if (m.IsPrimary && !hasPrimary)
                {
                    primary = m;
                    hasPrimary = true;
                }
                double ix1 = Math.Max(savedPixL, m.PixelLeft);
                double iy1 = Math.Max(savedPixT, m.PixelTop);
                double ix2 = Math.Min(savedPixR, m.PixelRight);
                double iy2 = Math.Min(savedPixB, m.PixelBottom);
                double iw = ix2 - ix1;
                double ih = iy2 - iy1;
                if (iw > 0.0 && ih > 0.0)
                {
                    double area = iw * ih;
                    if (area > bestArea)
                    {
                        bestArea = area;
                        bestInterW = iw;
                        bestInterH = ih;
                        bestIdx = i;
                    }
                }
            }

            double minVisiblePixW = Math.Min(120.0 * srcScaleX, savedPixW * 0.25);
            double minVisiblePixH = Math.Min(60.0 * srcScaleY, savedPixH * 0.25);
            bool landed = bestIdx >= 0 && bestInterW >= minVisiblePixW && bestInterH >= minVisiblePixH;

            ScreenWorkAreaRect target = landed ? monitors[bestIdx] : primary;
            double tScaleX = target.DpiScaleX > 0.1 ? target.DpiScaleX : 1.0;
            double tScaleY = target.DpiScaleY > 0.1 ? target.DpiScaleY : 1.0;
            double targetDipW = target.PixelWidth / tScaleX;
            double targetDipH = target.PixelHeight / tScaleY;

            double cw = Math.Min(desiredDipW, targetDipW);
            double ch = Math.Min(desiredDipH, targetDipH);
            if (targetDipW >= effMinW) cw = Math.Max(effMinW, cw);
            if (targetDipH >= effMinH) ch = Math.Max(effMinH, ch);

            int pixW = Math.Min((int)Math.Floor(target.PixelWidth), Math.Max(100, (int)Math.Round(cw * tScaleX)));
            int pixH = Math.Min((int)Math.Floor(target.PixelHeight), Math.Max(100, (int)Math.Round(ch * tScaleY)));

            double rawPixL;
            double rawPixT;
            if (!landed)
            {
                rawPixL = target.PixelLeft + Math.Max(0.0, (target.PixelWidth - pixW) * 0.5);
                rawPixT = target.PixelTop + Math.Max(0.0, (target.PixelHeight - pixH) * 0.5);
            }
            else
            {
                rawPixL = Math.Max(target.PixelLeft, Math.Min(savedPixL, target.PixelRight - pixW));
                rawPixT = Math.Max(target.PixelTop, Math.Min(savedPixT, target.PixelBottom - pixH));
            }

            int pixL = (int)Math.Round(rawPixL);
            int pixT = (int)Math.Round(rawPixT);
            double dipL = pixL / tScaleX;
            double dipT = pixT / tScaleY;

            return new ResolvedWindowBounds
            {
                UseManualLocation = true,
                Left = Math.Round(dipL, 1),
                Top = Math.Round(dipT, 1),
                Width = Math.Round(cw, 1),
                Height = Math.Round(ch, 1),
                Maximized = saved.Maximized,
                WasRepositionedToPrimary = !landed,
                WasClampedToWorkArea = (!landed || Math.Abs(cw - saved.Width) > 0.5 || Math.Abs(ch - saved.Height) > 0.5
                    || Math.Abs(pixL - savedPixL) > 1.5 || Math.Abs(pixT - savedPixT) > 1.5),
                HasPixelPlacement = true,
                PixelLeft = pixL,
                PixelTop = pixT,
                PixelWidth = pixW,
                PixelHeight = pixH,
                TargetDpiScaleX = tScaleX,
                TargetDpiScaleY = tScaleY
            };
        }

        /// <summary>
        /// Clamps a live window's current bounds inside its hosting monitor work area after display rotation,
        /// scaling changes, or monitor hot-unplug. Sets WasClampedToWorkArea=false when already completely visible.
        /// </summary>
        public static ResolvedWindowBounds ClampLiveBounds(
            double currentLeft,
            double currentTop,
            double currentWidth,
            double currentHeight,
            double minWidth,
            double minHeight,
            ScreenWorkAreaRect targetWorkArea)
        {
            ResolvedWindowBounds res = new ResolvedWindowBounds
            {
                UseManualLocation = false,
                Left = currentLeft,
                Top = currentTop,
                Width = currentWidth,
                Height = currentHeight,
                WasClampedToWorkArea = false
            };
            if (!IsValidRect(currentLeft, currentTop, currentWidth, currentHeight))
                return res;
            if (double.IsNaN(targetWorkArea.Width) || targetWorkArea.Width <= 100.0
                || double.IsNaN(targetWorkArea.Height) || targetWorkArea.Height <= 100.0)
                return res;

            bool fitsHoriz = currentLeft >= targetWorkArea.Left - 1.0 && (currentLeft + currentWidth) <= targetWorkArea.Right + 1.0;
            bool fitsVert = currentTop >= targetWorkArea.Top - 1.0 && (currentTop + currentHeight) <= targetWorkArea.Bottom + 1.0;
            if (fitsHoriz && fitsVert)
                return res;

            double effMinW = (!double.IsNaN(minWidth) && !double.IsInfinity(minWidth) && minWidth > 0.0) ? minWidth : 200.0;
            double effMinH = (!double.IsNaN(minHeight) && !double.IsInfinity(minHeight) && minHeight > 0.0) ? minHeight : 160.0;

            double cw = Math.Min(currentWidth, targetWorkArea.Width);
            double ch = Math.Min(currentHeight, targetWorkArea.Height);
            if (targetWorkArea.Width >= effMinW) cw = Math.Max(effMinW, cw);
            if (targetWorkArea.Height >= effMinH) ch = Math.Max(effMinH, ch);

            double cl = Math.Max(targetWorkArea.Left, Math.Min(currentLeft, targetWorkArea.Right - cw));
            double ct = Math.Max(targetWorkArea.Top, Math.Min(currentTop, targetWorkArea.Bottom - ch));

            res.UseManualLocation = true;
            res.Left = Math.Round(cl, 1);
            res.Top = Math.Round(ct, 1);
            res.Width = Math.Round(cw, 1);
            res.Height = Math.Round(ch, 1);
            res.WasClampedToWorkArea = true;
            return res;
        }
    }

    /// <summary>
    /// Pure metadata formatting & visibility descriptor for FileDetailWindow.
    /// Empty optional metadata rows are collapsed instead of displaying placeholder strings.
    /// </summary>
    public sealed class FileDetailMetadataSummary
    {
        public string CategoryText { get; set; }
        public string CameraLensText { get; set; }
        public bool ShowCameraLens { get; set; }
        public string ExposureRatingLabel { get; set; }
        public string ExposureRatingText { get; set; }
        public bool ShowExposureRating { get; set; }
        public string CodecDurationLabel { get; set; }
        public string CodecDurationText { get; set; }
        public bool ShowCodecDuration { get; set; }
        public string ShootTimeText { get; set; }
        public string FileSizeText { get; set; }
        public string GroupLabel { get; set; }
        public string GroupText { get; set; }
        public bool ShowGroup { get; set; }
        public string VoiceMemoText { get; set; }
        public bool ShowVoiceMemo { get; set; }
        public string PairedRawText { get; set; }
        public bool ShowPairedRaw { get; set; }
        public string SourcePathText { get; set; }
        public bool ShowSourcePath { get; set; }
        public string TargetPathText { get; set; }
        public bool ShowTargetPath { get; set; }
        public bool IsPlayableVideo { get; set; }

        public static FileDetailMetadataSummary Build(MediaItem item, string sourcePath, string targetPath)
        {
            FileDetailMetadataSummary s = new FileDetailMetadataSummary();
            s.ExposureRatingLabel = "拍摄参数";
            s.CodecDurationLabel = "视频规格";
            s.GroupLabel = "拍摄序列";
            if (item == null)
            {
                s.CategoryText = "";
                s.CameraLensText = "";
                s.ExposureRatingText = "";
                s.CodecDurationText = "";
                s.ShootTimeText = "";
                s.FileSizeText = "";
                s.GroupText = "";
                s.VoiceMemoText = "";
                s.PairedRawText = "";
                s.SourcePathText = sourcePath ?? "";
                s.ShowSourcePath = !string.IsNullOrWhiteSpace(s.SourcePathText);
                s.TargetPathText = targetPath ?? "";
                s.ShowTargetPath = !string.IsNullOrWhiteSpace(s.TargetPathText);
                return s;
            }

            string src = !string.IsNullOrEmpty(sourcePath) ? sourcePath : (item.SourcePath ?? "");
            string dst = targetPath ?? "";
            string flagText = item.RatingLockBadge ?? "";

            string catTag = item.DisplayCategoryTag ?? "";
            string subLabel = item.SubcategoryDisplayLabel ?? "";
            if (!string.IsNullOrEmpty(catTag) && !string.IsNullOrEmpty(subLabel)
                && !string.Equals(catTag, subLabel, StringComparison.OrdinalIgnoreCase))
                s.CategoryText = string.Format("{0} · {1}", catTag, subLabel);
            else
                s.CategoryText = !string.IsNullOrEmpty(catTag) ? catTag : subLabel;

            List<string> gear = new List<string>();
            if (!string.IsNullOrWhiteSpace(item.CameraModel)) gear.Add(item.CameraModel.Trim());
            if (!string.IsNullOrWhiteSpace(item.LensModel)) gear.Add(item.LensModel.Trim());
            s.CameraLensText = gear.Count > 0 ? string.Join(" · ", gear.ToArray()) : "";
            s.ShowCameraLens = !string.IsNullOrEmpty(s.CameraLensText);

            List<string> exp = new List<string>();
            if (!string.IsNullOrWhiteSpace(item.FocalLengthText)) exp.Add(item.FocalLengthText.Trim());
            if (!string.IsNullOrWhiteSpace(item.ApertureText)) exp.Add(item.ApertureText.Trim());
            if (!string.IsNullOrWhiteSpace(item.ShutterSpeedText)) exp.Add(item.ShutterSpeedText.Trim());
            if (!string.IsNullOrWhiteSpace(item.IsoText)) exp.Add(item.IsoText.Trim());
            bool hasExifExposure = exp.Count > 0;
            if (!string.IsNullOrWhiteSpace(flagText)) exp.Add(flagText.Trim());
            s.ExposureRatingLabel = hasExifExposure ? "拍摄参数" : "星标保护";
            s.ExposureRatingText = exp.Count > 0 ? string.Join(" · ", exp.ToArray()) : "";
            s.ShowExposureRating = !string.IsNullOrEmpty(s.ExposureRatingText);

            string codecPart = string.IsNullOrWhiteSpace(item.VideoCodec) ? "" : item.VideoCodec.Trim();
            string profilePart = string.IsNullOrWhiteSpace(item.ColorProfileLabel) ? "" : item.ColorProfileLabel.Trim();
            string durPart = item.HasDuration
                ? string.Format("时长 {0} ({1:0.0}s)", item.DurationText, item.DurationSeconds)
                : "";
            List<string> vidSpecParts = new List<string>();
            if (!string.IsNullOrEmpty(codecPart)) vidSpecParts.Add(codecPart);
            if (!string.IsNullOrEmpty(profilePart) && (string.IsNullOrEmpty(codecPart) || codecPart.IndexOf(profilePart, StringComparison.OrdinalIgnoreCase) < 0))
                vidSpecParts.Add(profilePart);
            if (!string.IsNullOrEmpty(durPart)) vidSpecParts.Add(durPart);

            if (vidSpecParts.Count > 0)
            {
                s.CodecDurationLabel = "视频规格";
                s.CodecDurationText = string.Join(" · ", vidSpecParts.ToArray());
            }
            else if (!string.IsNullOrWhiteSpace(item.ResolutionSummary))
            {
                s.CodecDurationLabel = "画幅尺寸";
                s.CodecDurationText = item.ResolutionSummary.Trim();
            }
            else
            {
                s.CodecDurationLabel = "画幅尺寸";
                s.CodecDurationText = "";
            }
            s.ShowCodecDuration = !string.IsNullOrEmpty(s.CodecDurationText);

            s.ShootTimeText = item.ShootTimeText ?? "";
            s.FileSizeText = item.SizeBytes >= 1024
                ? string.Format("{0} ({1:N0} 字节)", item.FormattedSize, item.SizeBytes)
                : string.Format("{0:N0} 字节", item.SizeBytes);

            if (!string.IsNullOrWhiteSpace(item.GroupId))
            {
                s.GroupLabel = "拍摄序列";
                s.GroupText = item.GroupId.Trim();
            }
            else if (!string.IsNullOrWhiteSpace(item.PreserveRelDir))
            {
                s.GroupLabel = "RDC 卷夹";
                s.GroupText = item.PreserveRelDir.Trim();
            }
            else
            {
                s.GroupLabel = "拍摄序列";
                s.GroupText = "";
            }
            s.ShowGroup = !string.IsNullOrEmpty(s.GroupText);

            s.VoiceMemoText = (item.HasVoiceMemo && !string.IsNullOrWhiteSpace(item.PairedVoicePath))
                ? item.PairedVoicePath.Trim()
                : "";
            s.ShowVoiceMemo = !string.IsNullOrEmpty(s.VoiceMemoText);

            s.PairedRawText = !string.IsNullOrWhiteSpace(item.PairedRawName) ? item.PairedRawName.Trim() : "";
            s.ShowPairedRaw = !string.IsNullOrEmpty(s.PairedRawText);

            s.SourcePathText = src;
            s.ShowSourcePath = !string.IsNullOrWhiteSpace(src);
            s.TargetPathText = dst;
            s.ShowTargetPath = !string.IsNullOrWhiteSpace(dst);

            string ext = "";
            try { ext = System.IO.Path.GetExtension(src) ?? ""; } catch { }
            s.IsPlayableVideo = string.Equals(item.Subcategory, "Video", StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Subcategory, "Proxy", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".mov", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".m4v", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".nev", StringComparison.OrdinalIgnoreCase);

            return s;
        }

        /// <summary>
        /// Resolves a local video file path that can be played inline by the built-in WPF MediaElement:
        /// direct .mp4/.mov/.m4v files, or the paired in-camera .mp4 proxy for .nev/.r3d RAW clips.
        /// </summary>
        public static string ResolveInlinePlayableVideoPath(MediaItem item, string sourcePath, out bool isUsingPairedProxy)
        {
            isUsingPairedProxy = false;
            if (item == null) return "";
            string src = !string.IsNullOrWhiteSpace(sourcePath) ? sourcePath : (item.SourcePath ?? "");
            string ext = "";
            try { ext = System.IO.Path.GetExtension(src) ?? ""; } catch { }

            if (string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".mov", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".m4v", StringComparison.OrdinalIgnoreCase))
            {
                return System.IO.File.Exists(src) ? src : "";
            }

            if ((string.Equals(ext, ".nev", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".r3d", StringComparison.OrdinalIgnoreCase))
                && !string.IsNullOrWhiteSpace(item.PairedProxyPath)
                && System.IO.File.Exists(item.PairedProxyPath))
            {
                isUsingPairedProxy = true;
                return item.PairedProxyPath;
            }

            return "";
        }

        /// <summary>
        /// Computes the right inspector column width in side-by-side mode so the left preview canvas
        /// matches a standard 3:2 photo aspect ratio without side black bars whenever window geometry allows.
        /// </summary>
        public static double ComputeSideBySideInspectorWidth(double availWidth, double availHeight)
        {
            const double minMetaW = 340.0;
            const double maxMetaWCap = 520.0;
            const double gapW = 12.0;
            const double borderPad = 2.0;

            if (double.IsNaN(availWidth) || double.IsInfinity(availWidth) || availWidth <= 0.0)
                return minMetaW;
            if (double.IsNaN(availHeight) || double.IsInfinity(availHeight) || availHeight <= 0.0)
                return minMetaW;

            double maxMetaW = Math.Min(maxMetaWCap, Math.Max(minMetaW, Math.Round(availWidth * 0.36)));
            double ideal32PreviewW = Math.Round(Math.Max(100.0, availHeight - borderPad) * 1.5) + borderPad;
            double idealMetaW = Math.Round(availWidth - gapW - ideal32PreviewW);
            return Math.Max(minMetaW, Math.Min(maxMetaW, idealMetaW));
        }

        /// <summary>
        /// Cleans technical parenthetical tags (e.g. "(SubIFD0)", "(NCVW)") and runtime suffixes (e.g. " · 瞬切")
        /// for calm user-facing preview source display in FileDetailWindow.
        /// </summary>
        public static string FormatPreviewSourceLabel(string rawLabel, string fallback)
        {
            string text = (rawLabel ?? "").Trim();
            if (string.IsNullOrEmpty(text))
                return fallback ?? "";

            int dotIdx = text.IndexOf(" · ", StringComparison.Ordinal);
            if (dotIdx > 0)
                text = text.Substring(0, dotIdx).Trim();

            while (text.Length > 0)
            {
                int openAsc = text.LastIndexOf('(');
                int closeAsc = text.LastIndexOf(')');
                if (openAsc > 0 && closeAsc > openAsc && closeAsc == text.Length - 1)
                {
                    text = text.Substring(0, openAsc).Trim();
                    continue;
                }
                int openFull = text.LastIndexOf('（');
                int closeFull = text.LastIndexOf('）');
                if (openFull > 0 && closeFull > openFull && closeFull == text.Length - 1)
                {
                    text = text.Substring(0, openFull).Trim();
                    continue;
                }
                break;
            }

            return string.IsNullOrEmpty(text) ? (fallback ?? "") : text;
        }
    }

    public static class ResponsiveLayoutHelper
    {
        public const double StackedBreakpointWidth = 900.0;
        public const double FluidLeftStartWidth = 900.0;
        public const double FluidLeftEndWidth = 1120.0;
        public const double MinSideBySideLeftWidth = 352.0;
        public const double MaxSideBySideLeftWidth = 408.0;
        public const double SideBySideSpacerWidth = 8.0;

        /// <summary>
        /// Smoothly ramps side-by-side left sidebar width from 352px (at 900px) to 408px (at 1120px+),
        /// guaranteeing that the right inspector column width is strictly non-decreasing as the window widens.
        /// </summary>
        public static double ComputeSideBySideLeftWidth(double windowWidth)
        {
            if (double.IsNaN(windowWidth) || double.IsInfinity(windowWidth) || windowWidth <= FluidLeftStartWidth)
                return MinSideBySideLeftWidth;
            if (windowWidth >= FluidLeftEndWidth)
                return MaxSideBySideLeftWidth;
            double t = (windowWidth - FluidLeftStartWidth) / (FluidLeftEndWidth - FluidLeftStartWidth);
            double raw = MinSideBySideLeftWidth + (MaxSideBySideLeftWidth - MinSideBySideLeftWidth) * t;
            return Math.Round(raw);
        }

        /// <summary>
        /// Computes a bounded MaxHeight for the inspector card in stacked narrow mode so that
        /// MainSplitScrollViewer never passes PositiveInfinity height to VirtualizingTilePanel / ListView.
        /// </summary>
        public static double ComputeStackedInspectorMaxHeight(double windowHeight)
        {
            if (double.IsNaN(windowHeight) || double.IsInfinity(windowHeight) || windowHeight <= 0.0)
                return 520.0;
            return Math.Max(260.0, Math.Round(windowHeight - 170.0));
        }

        /// <summary>
        /// Computes a safe vertical MaxHeight (in DIPs) for floating popups based on the hosting monitor's
        /// visible work-area height so popups never clip off-screen on compact laptops or smaller secondary displays.
        /// </summary>
        public static double ComputePopupMaxHeight(
            double monitorWorkAreaHeightDip,
            double chromeMarginDip,
            double minHeightDip,
            double maxHeightCapDip)
        {
            double workH = (!double.IsNaN(monitorWorkAreaHeightDip) && !double.IsInfinity(monitorWorkAreaHeightDip) && monitorWorkAreaHeightDip > 120.0)
                ? monitorWorkAreaHeightDip
                : 768.0;
            double available = workH - Math.Max(0.0, chromeMarginDip);
            double hardCeiling = Math.Max(180.0, workH - 32.0);
            double effectiveMin = Math.Min(Math.Max(180.0, minHeightDip), hardCeiling);
            double clamped = Math.Min(maxHeightCapDip, available);
            if (clamped < effectiveMin) clamped = effectiveMin;
            if (clamped > hardCeiling) clamped = hardCeiling;
            return Math.Round(clamped);
        }

        /// <summary>
        /// Computes a safe MinHeight for the left sidebar grid inside LeftScrollViewer in side-by-side mode,
        /// guaranteed strictly smaller than ViewportHeight so fractional DPI rounding never spawns a phantom scrollbar.
        /// </summary>
        public static double ComputeSafeScrollChildMinHeight(double viewportHeightDip)
        {
            if (double.IsNaN(viewportHeightDip) || double.IsInfinity(viewportHeightDip) || viewportHeightDip <= 16.0)
                return 0.0;
            return Math.Max(0.0, Math.Floor(viewportHeightDip) - 1.0);
        }
    }
}
