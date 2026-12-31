using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PuddingIngest.Core
{
    public class NonNikonDetectionSummary
    {
        public int TotalCount { get; set; }
        public int OtherBrandRawCount { get; set; }
        public int NonNikonMediaCount { get; set; }
        public Dictionary<string, int> OtherBrandRawExtCounts { get; set; }
        public List<string> DetectedBrands { get; set; }

        public bool HasNonNikonFootage
        {
            get { return TotalCount > 0; }
        }

        public NonNikonDetectionSummary()
        {
            OtherBrandRawExtCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            DetectedBrands = new List<string>();
        }

        public string FormatRawExtSummary()
        {
            if (OtherBrandRawExtCounts == null || OtherBrandRawExtCounts.Count == 0)
                return "";
            List<KeyValuePair<string, int>> pairs = new List<KeyValuePair<string, int>>(OtherBrandRawExtCounts);
            pairs.Sort(delegate(KeyValuePair<string, int> a, KeyValuePair<string, int> b)
            {
                int c = b.Value.CompareTo(a.Value);
                return c != 0 ? c : string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
            });
            List<string> parts = new List<string>();
            int limit = Math.Min(4, pairs.Count);
            for (int i = 0; i < limit; i++)
                parts.Add(string.Format("{0}×{1}", pairs[i].Key, pairs[i].Value));
            if (pairs.Count > limit)
                parts.Add(string.Format("等 {0} 类", pairs.Count));
            return string.Join("、", parts.ToArray());
        }

        public string FormatBrandSummary()
        {
            if (DetectedBrands == null || DetectedBrands.Count == 0)
                return "";
            int limit = Math.Min(4, DetectedBrands.Count);
            List<string> parts = new List<string>();
            for (int i = 0; i < limit; i++)
                parts.Add(DetectedBrands[i]);
            string joined = string.Join(" / ", parts.ToArray());
            if (DetectedBrands.Count > limit)
                joined = joined + " 等";
            return joined;
        }
    }

    public sealed class CameraModelSummary
    {
        public string Model { get; set; }
        public int Count { get; set; }
    }

    public class ScanResult
    {
        public List<MediaItem> Items { get; set; }
        public Dictionary<string, CategoryStats> Stats { get; set; }
        public DateTime? EarliestShootDate { get; set; }
        public NonNikonDetectionSummary NonNikonSummary { get; set; }
        public List<string> ScanErrors { get; set; }
        public int SkippedReparseCount { get; set; }

        public ScanResult()
        {
            Items = new List<MediaItem>();
            Stats = new Dictionary<string, CategoryStats>(StringComparer.Ordinal);
            NonNikonSummary = new NonNikonDetectionSummary();
            ScanErrors = new List<string>();
        }
    }

    public class MultiScanResult
    {
        public ScanResult Merged { get; set; }
        public List<IngestSourceEntry> Sources { get; set; }
        public Dictionary<string, List<MediaItem>> PerSourceItems { get; set; }

        public MultiScanResult()
        {
            Merged = new ScanResult();
            Sources = new List<IngestSourceEntry>();
            PerSourceItems = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static class MediaScanner
    {
        private static readonly HashSet<string> NefExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".nef", ".nefx" };
        private static readonly HashSet<string> JpgExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg" };
        private static readonly HashSet<string> HifExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".hif", ".heif", ".heic" };
        private static readonly HashSet<string> MovExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mov", ".mp4", ".m4v" };
        private static readonly HashSet<string> SidecarExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".xmp", ".xml", ".srt", ".cube", ".np3", ".ncp", ".ale", ".cdl", ".thm"
        };
        private static readonly Dictionary<string, string> OtherBrandRawExtBrands = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { ".arw", "Sony" },
            { ".srf", "Sony" },
            { ".sr2", "Sony" },
            { ".cr3", "Canon" },
            { ".cr2", "Canon" },
            { ".crw", "Canon" },
            { ".crm", "Canon" },
            { ".raf", "Fujifilm" },
            { ".dng", "" },
            { ".orf", "OM/Olympus" },
            { ".rw2", "Panasonic" },
            { ".pef", "Pentax" },
            { ".3fr", "Hasselblad" },
            { ".fff", "Hasselblad" },
            { ".iiq", "Phase One" },
            { ".braw", "Blackmagic" },
            { ".ari", "ARRI" },
            { ".x3f", "Sigma" }
        };
        private static readonly Regex StemPrefixRegex = new Regex(@"^([A-Za-z0-9_]+?)_?\d+$", RegexOptions.Compiled);

        private static readonly string[] VoicePriorityOrder = new string[]
        {
            MediaCategories.NEF,
            MediaCategories.JPG,
            MediaCategories.HIF,
            MediaCategories.NEV,
            MediaCategories.R3D,
            MediaCategories.ProRes,
            MediaCategories.H265,
            MediaCategories.H264
        };

        public static ScanResult Scan(string rootDir, IngestRules rules, CancellationToken cancelToken)
        {
            return Scan(rootDir, rules, cancelToken, null);
        }

        public static ScanResult Scan(
            string rootDir,
            IngestRules rules,
            CancellationToken cancelToken,
            Action<int, int, string> progressCallback)
        {
            ScanResult result = new ScanResult();
            foreach (string cat in MediaCategories.All)
                result.Stats[cat] = new CategoryStats(cat);

            if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir))
                return result;

            string normRoot = Path.GetFullPath(rootDir);
            List<string> allFiles = new List<string>();
            int skippedReparse = 0;
            CollectFiles(normRoot, true, allFiles, result.ScanErrors, ref skippedReparse, cancelToken, progressCallback);
            result.SkippedReparseCount = skippedReparse;
            if (cancelToken.IsCancellationRequested)
                return result;

            if (progressCallback != null)
                progressCallback(0, allFiles.Count, "parse");

            // Directory-aware RAW index to prevent cross-folder stem collisions (e.g. 100NCZ_8 vs 101NCZ_8)
            HashSet<string> nefDirStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> nevDirStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> r3dDirStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> r3dParentDirStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string f in allFiles)
            {
                string ext = Path.GetExtension(f);
                string stem = Path.GetFileNameWithoutExtension(f);
                string dir = NormalizeDirPath(f);
                string dirStemKey = MakeDirStemKey(dir, stem);
                if (NefExts.Contains(ext))
                {
                    nefDirStems.Add(dirStemKey);
                }
                else if (string.Equals(ext, ".nev", StringComparison.OrdinalIgnoreCase))
                {
                    nevDirStems.Add(dirStemKey);
                }
                else if (string.Equals(ext, ".r3d", StringComparison.OrdinalIgnoreCase))
                {
                    r3dDirStems.Add(dirStemKey);
                    string rdcFolder = Path.GetFileName(dir);
                    if (!string.IsNullOrEmpty(rdcFolder) && rdcFolder.EndsWith(".RDC", StringComparison.OrdinalIgnoreCase))
                    {
                        string rdcParent = NormalizeDirPath(dir);
                        if (!string.IsNullOrEmpty(rdcParent))
                            r3dParentDirStems.Add(MakeDirStemKey(rdcParent, stem));
                    }
                }
            }

            int totalFiles = allFiles.Count;
            MediaItem[] parsedItems = new MediaItem[totalFiles];
            string[] wavCandidates = new string[totalFiles];
            int parsedCount = 0;

            if (totalFiles > 0)
            {
                ParallelOptions po = new ParallelOptions();
                po.MaxDegreeOfParallelism = Math.Min(4, Math.Max(2, Environment.ProcessorCount));
                object errSync = new object();
                Parallel.For(0, totalFiles, po, delegate(int idx)
                {
                    if (cancelToken.IsCancellationRequested) return;
                    string filePath = allFiles[idx];
                    FileInfo fi;
                    try
                    {
                        fi = new FileInfo(filePath);
                        if (!fi.Exists)
                        {
                            lock (errSync)
                            {
                                if (result.ScanErrors.Count < 200)
                                    result.ScanErrors.Add("文件不可访问或已消失: " + filePath);
                            }
                            return;
                        }
                    }
                    catch (Exception exFi)
                    {
                        lock (errSync)
                        {
                            if (result.ScanErrors.Count < 200)
                                result.ScanErrors.Add("读取文件信息失败 (" + filePath + "): " + exFi.Message);
                        }
                        return;
                    }

                    string ext = fi.Extension;
                    if (string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase))
                    {
                        wavCandidates[idx] = filePath;
                    }
                    else
                    {
                        parsedItems[idx] = BuildMediaItemForFile(filePath, fi, nefDirStems, nevDirStems, r3dDirStems, r3dParentDirStems);
                    }

                    if (progressCallback != null)
                    {
                        int curDone = Interlocked.Increment(ref parsedCount);
                        if (curDone == 1 || curDone == totalFiles || (curDone % 20) == 0)
                            progressCallback(curDone, totalFiles, "parse");
                    }
                });
            }

            Dictionary<string, MediaItem> nefByDirStem = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<MediaItem>> nefByStem = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
            List<MediaItem> jpgItems = new List<MediaItem>();
            List<string> wavPaths = new List<string>();

            for (int idx = 0; idx < totalFiles; idx++)
            {
                if (cancelToken.IsCancellationRequested) break;
                if (!string.IsNullOrEmpty(wavCandidates[idx]))
                {
                    wavPaths.Add(wavCandidates[idx]);
                    continue;
                }
                MediaItem item = parsedItems[idx];
                if (item == null) continue;

                if (item.Category == MediaCategories.NEF)
                {
                    string stem = Path.GetFileNameWithoutExtension(item.FileName);
                    string dirStem = MakeDirStemKey(NormalizeDirPath(item.SourcePath), stem);
                    nefByDirStem[dirStem] = item;
                    List<MediaItem> bucket;
                    if (!nefByStem.TryGetValue(stem, out bucket))
                    {
                        bucket = new List<MediaItem>();
                        nefByStem[stem] = bucket;
                    }
                    bucket.Add(item);
                }
                else if (item.Category == MediaCategories.JPG || item.Category == MediaCategories.HIF)
                {
                    jpgItems.Add(item);
                }

                result.Items.Add(item);
            }

            // Assign sequence groups for PixelShift & FocusShift NEFs (isolated by directory & camera model)
            AssignSequenceGroups(result.Items);

            // Sync paired JPGs with their parent RAW's shooting time, sequence group, and EXIF/rating/lock info
            foreach (MediaItem jpg in jpgItems)
            {
                string jpgStem = Path.GetFileNameWithoutExtension(jpg.FileName);
                string jpgDirStem = MakeDirStemKey(NormalizeDirPath(jpg.SourcePath), jpgStem);
                MediaItem parentNef = null;

                if (!nefByDirStem.TryGetValue(jpgDirStem, out parentNef))
                {
                    // Cross-directory fallback (e.g. dual-slot NEF+JPG cards merged under one root):
                    // require tight timestamp match (<= 2.5s) and compatible camera model to prevent false cross-pairing.
                    List<MediaItem> candidates;
                    if (nefByStem.TryGetValue(jpgStem, out candidates))
                    {
                        double bestGap = double.MaxValue;
                        foreach (MediaItem cand in candidates)
                        {
                            if (!string.IsNullOrEmpty(jpg.CameraModel) && !string.IsNullOrEmpty(cand.CameraModel) &&
                                !string.Equals(jpg.CameraModel, cand.CameraModel, StringComparison.OrdinalIgnoreCase))
                                continue;
                            double gap = Math.Abs((jpg.ShootTime - cand.ShootTime).TotalSeconds);
                            if (gap <= 2.5 && gap < bestGap)
                            {
                                bestGap = gap;
                                parentNef = cand;
                            }
                        }
                    }
                }

                if (parentNef != null)
                {
                    jpg.Subcategory = "Paired";
                    jpg.PairedRawName = jpgStem;
                    string groupKey = parentNef.SourcePath ?? "";
                    if (!string.IsNullOrEmpty(groupKey))
                    {
                        parentNef.PairedMediaGroupKey = groupKey;
                        jpg.PairedMediaGroupKey = groupKey;
                    }
                    jpg.RawSubcategory = parentNef.Subcategory;
                    jpg.GroupId = parentNef.GroupId;
                    jpg.ShootTime = parentNef.ShootTime;
                    if (parentNef.StarRating > jpg.StarRating) jpg.StarRating = parentNef.StarRating;
                    else if (jpg.StarRating > 0 && parentNef.StarRating == 0) parentNef.StarRating = jpg.StarRating;
                    if (parentNef.IsProtected) jpg.IsProtected = true;
                    else if (jpg.IsProtected) parentNef.IsProtected = true;
                    if (string.IsNullOrEmpty(jpg.CameraMake)) jpg.CameraMake = parentNef.CameraMake;
                    if (string.IsNullOrEmpty(jpg.CameraModel)) jpg.CameraModel = parentNef.CameraModel;
                    jpg.IsNonNikon = false;
                    jpg.NonNikonBrand = "";
                    if (string.IsNullOrEmpty(jpg.LensModel)) jpg.LensModel = parentNef.LensModel;
                    if (string.IsNullOrEmpty(jpg.FocalLengthText)) jpg.FocalLengthText = parentNef.FocalLengthText;
                    if (string.IsNullOrEmpty(jpg.ApertureText)) jpg.ApertureText = parentNef.ApertureText;
                    if (string.IsNullOrEmpty(jpg.ShutterSpeedText)) jpg.ShutterSpeedText = parentNef.ShutterSpeedText;
                    if (string.IsNullOrEmpty(jpg.IsoText)) jpg.IsoText = parentNef.IsoText;
                    if (jpg.MediaWidth <= 0 && parentNef.MediaWidth > 0)
                    {
                        jpg.MediaWidth = parentNef.MediaWidth;
                        jpg.MediaHeight = parentNef.MediaHeight;
                    }
                    else if (parentNef.MediaWidth <= 0 && jpg.MediaWidth > 0)
                    {
                        parentNef.MediaWidth = jpg.MediaWidth;
                        parentNef.MediaHeight = jpg.MediaHeight;
                    }
                    if (!jpg.PortraitOrientationHint && parentNef.PortraitOrientationHint)
                        jpg.PortraitOrientationHint = true;
                    else if (!parentNef.PortraitOrientationHint && jpg.PortraitOrientationHint)
                        parentNef.PortraitOrientationHint = true;
                }
            }

            // Link video Proxy MP4s with their exact parent NEV / R3D RAW item (same dir, Proxy child dir, or cross-folder fallback)
            LinkVideoProxiesToRaws(result.Items);

            // Bind .WAV voice memos to matching stem media items (consumed once in priority order)
            BindVoiceMemos(result.Items, wavPaths);

            // Refresh path previews & compute stats
            IngestRules effRules = rules ?? new IngestRules();
            DateTime? earliest = null;
            foreach (MediaItem it in result.Items)
            {
                it.RefreshRelativePathPreview(effRules);
                if (it.Category != MediaCategories.Other && (!earliest.HasValue || it.ShootTime < earliest.Value))
                    earliest = it.ShootTime;
            }
            RebuildCategoryStats(result.Items, result.Stats);

            if (!earliest.HasValue && result.Items.Count > 0)
            {
                foreach (MediaItem it in result.Items)
                {
                    if (!earliest.HasValue || it.ShootTime < earliest.Value)
                        earliest = it.ShootTime;
                }
            }

            result.EarliestShootDate = earliest;
            result.NonNikonSummary = BuildNonNikonSummary(result.Items);
            return result;
        }

        private sealed class CrossDirProxyEdge
        {
            public MediaItem Raw;
            public MediaItem Proxy;
            public bool ExactStem;
            public bool InTimeWindow;
            public bool HasProxyHint;
            public int CommonDirDepth;
            public double TimeGapSeconds;
            public double DurationDiffSeconds;
        }

        private static readonly HashSet<string> ProxyFolderExactNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Proxy", "Proxies", "PRX", "SUB", "MP4_Proxy", "VideoProxy", "代理", "代理文件", "代理视频"
        };

        private static readonly string[] ProxyStemSuffixes = new string[]
        {
            "_Proxy", "-Proxy", " Proxy", "_PRX", "-PRX"
        };

        internal static bool HasProxyFolderNameHint(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath)) return false;
            string cur = dirPath.TrimEnd('\\', '/');
            for (int depth = 0; depth < 2 && !string.IsNullOrEmpty(cur); depth++)
            {
                string leaf = "";
                try { leaf = Path.GetFileName(cur) ?? ""; } catch { }
                if (!string.IsNullOrEmpty(leaf))
                {
                    if (ProxyFolderExactNames.Contains(leaf))
                        return true;
                    if (leaf.EndsWith("_Proxy", StringComparison.OrdinalIgnoreCase) ||
                        leaf.EndsWith("-Proxy", StringComparison.OrdinalIgnoreCase) ||
                        leaf.EndsWith(" Proxy", StringComparison.OrdinalIgnoreCase) ||
                        leaf.StartsWith("Proxy_", StringComparison.OrdinalIgnoreCase) ||
                        leaf.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) ||
                        leaf.StartsWith("Proxy ", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                cur = NormalizeDirPath(cur);
            }
            return false;
        }

        internal static bool TryStripProxyFilenameSuffix(string stem, out string baseStem)
        {
            baseStem = "";
            if (string.IsNullOrEmpty(stem)) return false;
            for (int i = 0; i < ProxyStemSuffixes.Length; i++)
            {
                string suf = ProxyStemSuffixes[i];
                if (stem.Length > suf.Length + 1 &&
                    stem.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                {
                    string candidate = stem.Substring(0, stem.Length - suf.Length).TrimEnd('_', '-', ' ');
                    if (candidate.Length >= 2)
                    {
                        baseStem = candidate;
                        return true;
                    }
                }
            }
            return false;
        }

        private static int ComputeCommonDirectoryDepth(string dirA, string dirB)
        {
            if (string.IsNullOrEmpty(dirA) || string.IsNullOrEmpty(dirB)) return 0;
            string[] segA = dirA.TrimEnd('\\', '/').Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            string[] segB = dirB.TrimEnd('\\', '/').Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            int limit = Math.Min(segA.Length, segB.Length);
            int common = 0;
            for (int i = 0; i < limit; i++)
            {
                if (string.Equals(segA[i], segB[i], StringComparison.OrdinalIgnoreCase))
                    common++;
                else
                    break;
            }
            return common;
        }

        private static bool IsVideoRawItem(MediaItem item)
        {
            return item != null
                && (item.Category == MediaCategories.NEV || item.Category == MediaCategories.R3D)
                && string.Equals(item.Subcategory, "RAW", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsVideoProxyCandidateMp4(MediaItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.FileName)) return false;
            string ext = Path.GetExtension(item.FileName);
            if (!string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase))
                return false;
            if ((item.Category == MediaCategories.NEV || item.Category == MediaCategories.R3D) &&
                string.Equals(item.Subcategory, "Proxy", StringComparison.OrdinalIgnoreCase))
                return true;
            if (item.Category == MediaCategories.H264 || item.Category == MediaCategories.H265)
                return true;
            if (item.Category == MediaCategories.Other &&
                string.Equals(item.Subcategory, "Video", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private static bool ApplyVideoProxyLink(MediaItem parentRaw, MediaItem proxy)
        {
            if (parentRaw == null || proxy == null) return false;

            bool promotedCategory = (proxy.Category != parentRaw.Category)
                || !string.Equals(proxy.Subcategory, "Proxy", StringComparison.OrdinalIgnoreCase);

            proxy.Category = parentRaw.Category;
            proxy.Subcategory = "Proxy";
            proxy.PairedRawName = Path.GetFileNameWithoutExtension(parentRaw.FileName ?? "");
            if (string.IsNullOrEmpty(proxy.VideoCodec) ||
                !proxy.VideoCodec.StartsWith("MP4 Proxy", StringComparison.OrdinalIgnoreCase))
            {
                proxy.VideoCodec = FormatVideoCodecLabel("MP4 Proxy", proxy.VideoWidth, proxy.VideoHeight, proxy.VideoFps);
            }
            if (proxy.Category == MediaCategories.R3D && string.IsNullOrEmpty(proxy.PreserveRelDir))
                proxy.PreserveRelDir = ExtractRdcRelativeDir(proxy.SourcePath);

            if (!string.IsNullOrEmpty(parentRaw.SourcePath))
            {
                parentRaw.PairedMediaGroupKey = parentRaw.SourcePath;
                proxy.PairedMediaGroupKey = parentRaw.SourcePath;
            }
            if (!string.IsNullOrEmpty(proxy.SourcePath))
                parentRaw.PairedProxyPath = proxy.SourcePath;

            if (parentRaw.ShootTime > DateTime.MinValue)
                proxy.ShootTime = parentRaw.ShootTime;
            if (string.IsNullOrEmpty(proxy.CameraMake))
                proxy.CameraMake = parentRaw.CameraMake;
            if (string.IsNullOrEmpty(proxy.CameraModel))
                proxy.CameraModel = parentRaw.CameraModel;
            if (!parentRaw.IsNonNikon)
            {
                proxy.IsNonNikon = false;
                proxy.NonNikonBrand = "";
            }
            if (proxy.DurationSeconds <= 0 && parentRaw.DurationSeconds > 0)
                proxy.DurationSeconds = parentRaw.DurationSeconds;
            if (proxy.RotationDegrees == 0 && parentRaw.RotationDegrees != 0)
                proxy.RotationDegrees = parentRaw.RotationDegrees;
            if (proxy.VideoFps <= 0 && parentRaw.VideoFps > 0)
                proxy.VideoFps = parentRaw.VideoFps;
            if (!proxy.PortraitOrientationHint && parentRaw.IsPortrait)
                proxy.PortraitOrientationHint = true;

            return promotedCategory;
        }

        /// <summary>
        /// Links video Proxy .MP4 files with their exact 1-to-1 parent NEV/R3D RAW items across:
        /// Tier 1: exact same directory,
        /// Tier 2: direct Proxy subfolder (or sibling Proxy of .RDC folder),
        /// Tier 3: cross-directory / cross-source fallback for unclaimed RAWs with strict metadata guards.
        /// Returns the number of MP4 items newly promoted from standalone H264/H265/Other to RAW Proxy.
        /// </summary>
        internal static int LinkVideoProxiesToRaws(IList<MediaItem> items)
        {
            if (items == null || items.Count == 0) return 0;

            Dictionary<string, MediaItem> rawByDirStem = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, MediaItem> r3dByParentDirStem = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<MediaItem>> rawsByStem = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> claimedRawPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> pairedProxyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<MediaItem> mp4Candidates = new List<MediaItem>();

            for (int i = 0; i < items.Count; i++)
            {
                MediaItem it = items[i];
                if (it == null) continue;

                if (IsVideoRawItem(it))
                {
                    string stem = Path.GetFileNameWithoutExtension(it.FileName ?? "");
                    string dir = NormalizeDirPath(it.SourcePath);
                    if (!string.IsNullOrEmpty(stem))
                    {
                        rawByDirStem[MakeDirStemKey(dir, stem)] = it;
                        if (it.Category == MediaCategories.R3D)
                        {
                            string rdcName = Path.GetFileName(dir);
                            if (!string.IsNullOrEmpty(rdcName) && rdcName.EndsWith(".RDC", StringComparison.OrdinalIgnoreCase))
                            {
                                string rdcParent = NormalizeDirPath(dir);
                                if (!string.IsNullOrEmpty(rdcParent))
                                    r3dByParentDirStem[MakeDirStemKey(rdcParent, stem)] = it;
                            }
                        }

                        List<MediaItem> bucket;
                        if (!rawsByStem.TryGetValue(stem, out bucket))
                        {
                            bucket = new List<MediaItem>();
                            rawsByStem[stem] = bucket;
                        }
                        bucket.Add(it);
                    }
                    if (!string.IsNullOrEmpty(it.PairedProxyPath) && !string.IsNullOrEmpty(it.SourcePath))
                    {
                        claimedRawPaths.Add(it.SourcePath);
                        pairedProxyPaths.Add(it.PairedProxyPath);
                    }
                }
                else if (IsVideoProxyCandidateMp4(it))
                {
                    mp4Candidates.Add(it);
                }
            }

            if (rawsByStem.Count == 0 || mp4Candidates.Count == 0)
                return 0;

            int promotedCount = 0;

            // Tier 1: Exact same directory
            for (int i = 0; i < mp4Candidates.Count; i++)
            {
                MediaItem mp4 = mp4Candidates[i];
                string mp4Path = mp4.SourcePath ?? "";
                if (pairedProxyPaths.Contains(mp4Path)) continue;

                string stem = Path.GetFileNameWithoutExtension(mp4.FileName ?? "");
                string dir = NormalizeDirPath(mp4Path);
                MediaItem parentRaw;
                if (rawByDirStem.TryGetValue(MakeDirStemKey(dir, stem), out parentRaw) &&
                    parentRaw != null && !string.IsNullOrEmpty(parentRaw.SourcePath) &&
                    !claimedRawPaths.Contains(parentRaw.SourcePath))
                {
                    if (ApplyVideoProxyLink(parentRaw, mp4))
                        promotedCount++;
                    claimedRawPaths.Add(parentRaw.SourcePath);
                    pairedProxyPaths.Add(mp4Path);
                }
            }

            // Tier 2: Direct "Proxy" child folder of RAW dir, or sibling "Proxy" of .RDC folder
            for (int i = 0; i < mp4Candidates.Count; i++)
            {
                MediaItem mp4 = mp4Candidates[i];
                string mp4Path = mp4.SourcePath ?? "";
                if (pairedProxyPaths.Contains(mp4Path)) continue;

                string stem = Path.GetFileNameWithoutExtension(mp4.FileName ?? "");
                string dir = NormalizeDirPath(mp4Path);
                if (!string.Equals(Path.GetFileName(dir), "Proxy", StringComparison.OrdinalIgnoreCase))
                    continue;

                string parentDir = NormalizeDirPath(dir);
                if (string.IsNullOrEmpty(parentDir)) continue;
                string parentKey = MakeDirStemKey(parentDir, stem);

                MediaItem parentRaw = null;
                if (!rawByDirStem.TryGetValue(parentKey, out parentRaw))
                    r3dByParentDirStem.TryGetValue(parentKey, out parentRaw);

                if (parentRaw != null && !string.IsNullOrEmpty(parentRaw.SourcePath) &&
                    !claimedRawPaths.Contains(parentRaw.SourcePath))
                {
                    if (ApplyVideoProxyLink(parentRaw, mp4))
                        promotedCount++;
                    claimedRawPaths.Add(parentRaw.SourcePath);
                    pairedProxyPaths.Add(mp4Path);
                }
            }

            // Tier 3: Cross-directory / cross-source fallback for remaining UNCLAIMED RAWs
            List<CrossDirProxyEdge> crossEdges = new List<CrossDirProxyEdge>();
            for (int i = 0; i < mp4Candidates.Count; i++)
            {
                MediaItem mp4 = mp4Candidates[i];
                string mp4Path = mp4.SourcePath ?? "";
                if (pairedProxyPaths.Contains(mp4Path)) continue;

                string mp4Stem = Path.GetFileNameWithoutExtension(mp4.FileName ?? "");
                if (string.IsNullOrEmpty(mp4Stem)) continue;

                string mp4Dir = NormalizeDirPath(mp4Path);
                bool folderHint = HasProxyFolderNameHint(mp4Dir);

                List<MediaItem> exactList = null;
                rawsByStem.TryGetValue(mp4Stem, out exactList);
                AddCompatibleCrossDirEdges(exactList, mp4, mp4Dir, true, folderHint, claimedRawPaths, crossEdges);

                string strippedStem;
                if (TryStripProxyFilenameSuffix(mp4Stem, out strippedStem))
                {
                    List<MediaItem> suffixList = null;
                    if (rawsByStem.TryGetValue(strippedStem, out suffixList))
                        AddCompatibleCrossDirEdges(suffixList, mp4, mp4Dir, false, true, claimedRawPaths, crossEdges);
                }
            }

            if (crossEdges.Count > 0)
            {
                crossEdges.Sort(delegate(CrossDirProxyEdge a, CrossDirProxyEdge b)
                {
                    // 1. Exact stem match beats _Proxy suffix match
                    if (a.ExactStem != b.ExactStem) return a.ExactStem ? -1 : 1;
                    // 2. Recording-time-window match beats non-window match
                    if (a.InTimeWindow != b.InTimeWindow) return a.InTimeWindow ? -1 : 1;
                    // 3. When timestamps clearly differentiate two shoots (> 30s apart), prefer closer timestamp
                    if (Math.Abs(a.TimeGapSeconds - b.TimeGapSeconds) > 30.0)
                        return a.TimeGapSeconds.CompareTo(b.TimeGapSeconds);
                    // 4. Otherwise prefer closer directory ancestry (e.g. Day1\Proxy -> Day1\RAW over Day2\RAW)
                    if (a.CommonDirDepth != b.CommonDirDepth)
                        return b.CommonDirDepth.CompareTo(a.CommonDirDepth);
                    // 5. Tighter timestamp gap
                    int tc = a.TimeGapSeconds.CompareTo(b.TimeGapSeconds);
                    if (tc != 0) return tc;
                    // 6. Tighter duration match
                    int dc = a.DurationDiffSeconds.CompareTo(b.DurationDiffSeconds);
                    if (dc != 0) return dc;
                    // 7. Explicit proxy folder/suffix hint
                    if (a.HasProxyHint != b.HasProxyHint) return a.HasProxyHint ? -1 : 1;
                    return string.Compare(a.Proxy.SourcePath ?? "", b.Proxy.SourcePath ?? "", StringComparison.OrdinalIgnoreCase);
                });

                for (int i = 0; i < crossEdges.Count; i++)
                {
                    CrossDirProxyEdge edge = crossEdges[i];
                    string rawPath = edge.Raw.SourcePath ?? "";
                    string proxyPath = edge.Proxy.SourcePath ?? "";
                    if (string.IsNullOrEmpty(rawPath) || string.IsNullOrEmpty(proxyPath)) continue;
                    if (claimedRawPaths.Contains(rawPath) || pairedProxyPaths.Contains(proxyPath)) continue;

                    if (ApplyVideoProxyLink(edge.Raw, edge.Proxy))
                        promotedCount++;
                    claimedRawPaths.Add(rawPath);
                    pairedProxyPaths.Add(proxyPath);
                }
            }

            return promotedCount;
        }

        private static void AddCompatibleCrossDirEdges(
            List<MediaItem> rawCandidates,
            MediaItem mp4,
            string mp4Dir,
            bool exactStem,
            bool hasProxyHint,
            HashSet<string> claimedRawPaths,
            List<CrossDirProxyEdge> outEdges)
        {
            if (rawCandidates == null || rawCandidates.Count == 0) return;

            int mp4LongEdge = Math.Max(mp4.VideoWidth, mp4.VideoHeight);
            for (int i = 0; i < rawCandidates.Count; i++)
            {
                MediaItem raw = rawCandidates[i];
                if (raw == null || string.IsNullOrEmpty(raw.SourcePath)) continue;
                if (claimedRawPaths.Contains(raw.SourcePath)) continue;

                // Guard 1: Different non-empty camera models must never pair
                if (!string.IsNullOrEmpty(raw.CameraModel) && !string.IsNullOrEmpty(mp4.CameraModel) &&
                    !string.Equals(raw.CameraModel.Trim(), mp4.CameraModel.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                // Guard 2: Duration contradiction (both valid durations differ beyond tolerance)
                bool bothHaveDuration = raw.DurationSeconds > 0.05 && mp4.DurationSeconds > 0.05;
                double maxDur = Math.Max(raw.DurationSeconds, mp4.DurationSeconds);
                double durDiff = bothHaveDuration ? Math.Abs(raw.DurationSeconds - mp4.DurationSeconds) : 0.0;
                if (bothHaveDuration)
                {
                    double hardDurTol = Math.Max(1.5, maxDur * 0.03);
                    if (durDiff > hardDurTol)
                        continue;
                }

                // Guard 3: Real >= 1 MB RAW cannot have a proxy larger than the RAW itself
                if (raw.SizeBytes >= 1024L * 1024L && mp4.SizeBytes > (long)(raw.SizeBytes * 1.15))
                    continue;

                // Guard 4: Proxy resolution cannot exceed RAW resolution
                int rawLongEdge = Math.Max(raw.VideoWidth, raw.VideoHeight);
                if (rawLongEdge > 0 && mp4LongEdge > 0 && mp4LongEdge > (int)(rawLongEdge * 1.1))
                    continue;

                // Positive corroboration: recording window OR tight duration+FPS match OR explicit Proxy folder/suffix hint
                double timeGap = (raw.ShootTime > DateTime.MinValue && mp4.ShootTime > DateTime.MinValue)
                    ? Math.Abs((mp4.ShootTime - raw.ShootTime).TotalSeconds)
                    : double.MaxValue;
                double timeWindow = Math.Max(15.0, maxDur + 15.0);
                bool inTimeWindow = timeGap <= timeWindow;

                bool fpsCompatible = raw.VideoFps < 1.0 || mp4.VideoFps < 1.0 ||
                    Math.Abs(raw.VideoFps - mp4.VideoFps) <= 0.25;
                bool strongDurationMatch = raw.DurationSeconds > 0.5 && mp4.DurationSeconds > 0.5 &&
                    durDiff <= Math.Max(1.0, maxDur * 0.02) && fpsCompatible;

                if (!inTimeWindow && !strongDurationMatch && !hasProxyHint)
                    continue;

                CrossDirProxyEdge edge = new CrossDirProxyEdge();
                edge.Raw = raw;
                edge.Proxy = mp4;
                edge.ExactStem = exactStem;
                edge.InTimeWindow = inTimeWindow;
                edge.HasProxyHint = hasProxyHint;
                edge.CommonDirDepth = ComputeCommonDirectoryDepth(NormalizeDirPath(raw.SourcePath), mp4Dir);
                edge.TimeGapSeconds = timeGap;
                edge.DurationDiffSeconds = durDiff;
                outEdges.Add(edge);
            }
        }

        private static void RebuildCategoryStats(IList<MediaItem> items, Dictionary<string, CategoryStats> stats)
        {
            if (stats == null) return;
            foreach (string cat in MediaCategories.All)
                stats[cat] = new CategoryStats(cat);
            if (items == null) return;

            for (int i = 0; i < items.Count; i++)
            {
                MediaItem it = items[i];
                if (it == null) continue;
                string catKey = string.IsNullOrEmpty(it.Category) ? MediaCategories.Other : it.Category;
                CategoryStats cs;
                if (!stats.TryGetValue(catKey, out cs))
                {
                    cs = new CategoryStats(catKey);
                    stats[catKey] = cs;
                }

                long effBytes = it.EffectiveTotalBytes;
                cs.Count++;
                cs.TotalBytes += effBytes;
                if (it.IsSelected)
                {
                    cs.SelectedCount++;
                    cs.SelectedBytes += effBytes;
                }

                if (catKey == MediaCategories.NEF)
                {
                    string subKey = string.IsNullOrEmpty(it.Subcategory) ? "Standard" : it.Subcategory;
                    IncrementSub(cs, subKey);
                }
                else if (catKey == MediaCategories.JPG || catKey == MediaCategories.HIF)
                {
                    string subKey = string.IsNullOrEmpty(it.Subcategory) ? "Solo" : it.Subcategory;
                    IncrementSub(cs, subKey);
                    if (string.Equals(subKey, "Paired", StringComparison.OrdinalIgnoreCase)) cs.PairedBytes += it.SizeBytes;
                    else cs.SoloBytes += it.SizeBytes;
                }
                else if (catKey == MediaCategories.NEV || catKey == MediaCategories.R3D)
                {
                    string subKey = string.IsNullOrEmpty(it.Subcategory) ? "RAW" : it.Subcategory;
                    IncrementSub(cs, subKey);
                    if (string.Equals(subKey, "RAW", StringComparison.OrdinalIgnoreCase)) cs.RawBytes += it.SizeBytes;
                    else if (string.Equals(subKey, "Proxy", StringComparison.OrdinalIgnoreCase)) cs.ProxyBytes += it.SizeBytes;
                }
            }
        }

        public static bool IsOtherBrandRawExtension(string ext)
        {
            return !string.IsNullOrEmpty(ext) && OtherBrandRawExtBrands.ContainsKey(ext);
        }

        public static bool IsExplicitNonNikonCamera(string make, string model, out string friendlyBrand)
        {
            friendlyBrand = "";
            string cleanMake = (make ?? "").Trim();
            string cleanModel = (model ?? "").Trim();

            if (!string.IsNullOrEmpty(cleanMake))
            {
                if (cleanMake.IndexOf("NIKON", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    string.Equals(cleanMake, "RED", StringComparison.OrdinalIgnoreCase) ||
                    cleanMake.IndexOf("RED DIGITAL", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return false;
                }
                friendlyBrand = NormalizeCameraBrandName(cleanMake);
                return true;
            }

            if (!string.IsNullOrEmpty(cleanModel))
            {
                if (cleanModel.IndexOf("NIKON", StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;
                string upper = cleanModel.ToUpperInvariant();
                if (upper.StartsWith("ILCE-", StringComparison.Ordinal) ||
                    upper.StartsWith("ILCA-", StringComparison.Ordinal) ||
                    upper.StartsWith("ILME-", StringComparison.Ordinal) ||
                    upper.StartsWith("DSC-RX", StringComparison.Ordinal) ||
                    upper.StartsWith("ZV-", StringComparison.Ordinal) ||
                    upper.StartsWith("SONY ", StringComparison.Ordinal))
                {
                    friendlyBrand = "Sony";
                    return true;
                }
                if (upper.StartsWith("CANON", StringComparison.Ordinal) ||
                    upper.StartsWith("EOS ", StringComparison.Ordinal) ||
                    upper.StartsWith("POWERSHOT", StringComparison.Ordinal))
                {
                    friendlyBrand = "Canon";
                    return true;
                }
                if (upper.StartsWith("FUJIFILM", StringComparison.Ordinal) ||
                    upper.StartsWith("X-T", StringComparison.Ordinal) ||
                    upper.StartsWith("X-H", StringComparison.Ordinal) ||
                    upper.StartsWith("X-PRO", StringComparison.Ordinal) ||
                    upper.StartsWith("X-S", StringComparison.Ordinal) ||
                    upper.StartsWith("X-E", StringComparison.Ordinal) ||
                    upper.StartsWith("X100", StringComparison.Ordinal) ||
                    upper.StartsWith("GFX", StringComparison.Ordinal))
                {
                    friendlyBrand = "Fujifilm";
                    return true;
                }
                if (upper.StartsWith("IPHONE", StringComparison.Ordinal) ||
                    upper.StartsWith("IPAD", StringComparison.Ordinal))
                {
                    friendlyBrand = "Apple";
                    return true;
                }
                if (upper.StartsWith("LUMIX", StringComparison.Ordinal) ||
                    upper.StartsWith("DC-S", StringComparison.Ordinal) ||
                    upper.StartsWith("DC-G", StringComparison.Ordinal) ||
                    upper.StartsWith("DMC-", StringComparison.Ordinal))
                {
                    friendlyBrand = "Panasonic";
                    return true;
                }
                if (upper.StartsWith("OM-1", StringComparison.Ordinal) ||
                    upper.StartsWith("OM-5", StringComparison.Ordinal) ||
                    upper.StartsWith("E-M", StringComparison.Ordinal))
                {
                    friendlyBrand = "OM/Olympus";
                    return true;
                }
                if (upper.StartsWith("LEICA ", StringComparison.Ordinal))
                {
                    friendlyBrand = "Leica";
                    return true;
                }
                if (upper.StartsWith("HASSELBLAD", StringComparison.Ordinal) ||
                    upper.StartsWith("X2D", StringComparison.Ordinal) ||
                    upper.StartsWith("X1D", StringComparison.Ordinal))
                {
                    friendlyBrand = "Hasselblad";
                    return true;
                }
                if (upper.StartsWith("DJI ", StringComparison.Ordinal) ||
                    upper.StartsWith("OSMO", StringComparison.Ordinal))
                {
                    friendlyBrand = "DJI";
                    return true;
                }
                if (upper.StartsWith("GOPRO", StringComparison.Ordinal) ||
                    upper.StartsWith("HERO", StringComparison.Ordinal))
                {
                    friendlyBrand = "GoPro";
                    return true;
                }
            }

            return false;
        }

        private static string NormalizeCameraBrandName(string rawMake)
        {
            string u = (rawMake ?? "").Trim().ToUpperInvariant();
            if (u.Contains("SONY")) return "Sony";
            if (u.Contains("CANON")) return "Canon";
            if (u.Contains("FUJI")) return "Fujifilm";
            if (u.Contains("APPLE")) return "Apple";
            if (u.Contains("PANASONIC")) return "Panasonic";
            if (u.Contains("OLYMPUS") || u.Contains("OM DIGITAL") || u.Contains("OM SYSTEM")) return "OM/Olympus";
            if (u.Contains("LEICA")) return "Leica";
            if (u.Contains("HASSELBLAD")) return "Hasselblad";
            if (u.Contains("RICOH")) return "Ricoh";
            if (u.Contains("PENTAX")) return "Pentax";
            if (u.Contains("SIGMA")) return "Sigma";
            if (u.Contains("DJI")) return "DJI";
            if (u.Contains("GOPRO")) return "GoPro";
            if (u.Contains("INSTA360") || u.Contains("ARASHI")) return "Insta360";
            if (u.Contains("PHASE ONE")) return "Phase One";
            if (u.Contains("BLACKMAGIC")) return "Blackmagic";
            if (u.Contains("ARRI")) return "ARRI";
            if (u.Contains("XIAOMI")) return "Xiaomi";
            if (u.Contains("HUAWEI")) return "Huawei";
            if (u.Contains("SAMSUNG")) return "Samsung";
            if (u.Contains("OPPO")) return "OPPO";
            if (u.Contains("VIVO")) return "vivo";
            if (u.Contains("GOOGLE")) return "Google";
            string trimmed = (rawMake ?? "").Trim();
            return trimmed.Length > 20 ? trimmed.Substring(0, 20) : trimmed;
        }

        private static NonNikonDetectionSummary BuildNonNikonSummary(List<MediaItem> items)
        {
            NonNikonDetectionSummary summary = new NonNikonDetectionSummary();
            if (items == null || items.Count == 0) return summary;

            HashSet<string> brandSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (MediaItem it in items)
            {
                if (it == null || !it.IsNonNikon) continue;
                summary.TotalCount++;

                string ext = Path.GetExtension(it.FileName ?? "");
                if (it.Category == MediaCategories.Other && IsOtherBrandRawExtension(ext))
                {
                    summary.OtherBrandRawCount++;
                    string normExt = ext.ToUpperInvariant();
                    int cnt;
                    summary.OtherBrandRawExtCounts.TryGetValue(normExt, out cnt);
                    summary.OtherBrandRawExtCounts[normExt] = cnt + 1;
                }
                else
                {
                    summary.NonNikonMediaCount++;
                }

                if (!string.IsNullOrWhiteSpace(it.NonNikonBrand) && brandSet.Add(it.NonNikonBrand))
                    summary.DetectedBrands.Add(it.NonNikonBrand);
            }
            return summary;
        }

        private static string NormalizeDirPath(string fileOrDirPath)
        {
            if (string.IsNullOrEmpty(fileOrDirPath)) return "";
            try
            {
                string d = Path.GetDirectoryName(fileOrDirPath);
                if (string.IsNullOrEmpty(d)) return "";
                return d.TrimEnd('\\', '/');
            }
            catch
            {
                return "";
            }
        }

        private static string MakeDirStemKey(string dirPath, string stem)
        {
            return (dirPath ?? "") + "|" + (stem ?? "");
        }

        private static void ApplyMovMetadataToItem(MediaItem item, MovInspectionResult meta, bool overwriteCameraMake)
        {
            if (item == null || meta == null) return;
            if (meta.CreationTime.HasValue)
                item.ShootTime = meta.CreationTime.Value;
            if (meta.DurationSeconds > 0)
                item.DurationSeconds = meta.DurationSeconds;
            item.VideoWidth = meta.Width;
            item.VideoHeight = meta.Height;
            item.MediaWidth = meta.Width;
            item.MediaHeight = meta.Height;
            item.RotationDegrees = meta.RotationDegrees;
            item.VideoFps = meta.Fps;
            if (overwriteCameraMake)
                item.CameraMake = meta.CameraMake ?? "";
            else if (string.IsNullOrEmpty(item.CameraMake) && !string.IsNullOrEmpty(meta.CameraMake))
                item.CameraMake = meta.CameraMake;
            if (string.IsNullOrEmpty(item.CameraModel) && !string.IsNullOrEmpty(meta.CameraModel))
                item.CameraModel = meta.CameraModel;
            if (string.IsNullOrEmpty(item.LensModel) && !string.IsNullOrEmpty(meta.LensModel))
                item.LensModel = meta.LensModel;
            if (string.IsNullOrEmpty(item.FocalLengthText) && !string.IsNullOrEmpty(meta.FocalLengthText))
                item.FocalLengthText = meta.FocalLengthText;
            if (string.IsNullOrEmpty(item.ApertureText) && !string.IsNullOrEmpty(meta.ApertureText))
                item.ApertureText = meta.ApertureText;
            if (string.IsNullOrEmpty(item.ShutterSpeedText) && !string.IsNullOrEmpty(meta.ShutterSpeedText))
                item.ShutterSpeedText = meta.ShutterSpeedText;
            if (string.IsNullOrEmpty(item.IsoText) && !string.IsNullOrEmpty(meta.IsoText))
                item.IsoText = meta.IsoText;
            if (string.IsNullOrEmpty(item.ImageAreaLabel) && !string.IsNullOrEmpty(meta.ImageAreaLabel))
                item.ImageAreaLabel = meta.ImageAreaLabel;
            if (string.IsNullOrEmpty(item.ColorProfileLabel) && !string.IsNullOrEmpty(meta.ColorProfileLabel))
                item.ColorProfileLabel = meta.ColorProfileLabel;
            if (item.VideoBitDepth <= 0 && meta.VideoBitDepth > 0)
                item.VideoBitDepth = meta.VideoBitDepth;
        }

        private static MediaItem BuildMediaItemForFile(
            string filePath,
            FileInfo fi,
            HashSet<string> nefDirStems,
            HashSet<string> nevDirStems,
            HashSet<string> r3dDirStems,
            HashSet<string> r3dParentDirStems)
        {
            string name = fi.Name;
            string ext = fi.Extension;
            string stem = Path.GetFileNameWithoutExtension(name);
            string fileDir = NormalizeDirPath(filePath);
            string dirStemKey = MakeDirStemKey(fileDir, stem);
            string proxyParentKey = "";
            if (string.Equals(Path.GetFileName(fileDir), "Proxy", StringComparison.OrdinalIgnoreCase))
            {
                string parentOfProxy = NormalizeDirPath(fileDir);
                if (!string.IsNullOrEmpty(parentOfProxy))
                    proxyParentKey = MakeDirStemKey(parentOfProxy, stem);
            }
            DateTime mtime = fi.LastWriteTime;
            double unixTs = ToUnixSeconds(mtime);

            MediaItem item = new MediaItem();
            item.SourcePath = filePath;
            item.FileName = name;
            item.SizeBytes = fi.Length;
            item.ModifiedTime = mtime;
            item.ModifiedUnixSeconds = unixTs;
            item.ShootTime = mtime;
            item.IsProtected = (fi.Attributes & FileAttributes.ReadOnly) != 0;

            if (NefExts.Contains(ext))
            {
                NefInspectionResult meta = MediaMetadataParser.InspectNefShootingMode(filePath);
                if (meta.ShootDateTime.HasValue)
                    item.ShootTime = meta.ShootDateTime.Value;
                item.HasSubSecTime = meta.HasSubSecTime;
                item.SeqGroupKey = meta.SeqGroupKey ?? "";
                item.CameraMake = meta.CameraMake ?? "";
                item.CameraModel = meta.CameraModel ?? "";
                item.LensModel = meta.LensModel ?? "";
                item.FocalLengthText = meta.FocalLengthText ?? "";
                item.ApertureText = meta.ApertureText ?? "";
                item.ShutterSpeedText = meta.ShutterSpeedText ?? "";
                item.IsoText = meta.IsoText ?? "";
                item.StarRating = meta.StarRating;
                item.MediaWidth = meta.DisplayWidth;
                item.MediaHeight = meta.DisplayHeight;
                item.PortraitOrientationHint = meta.IsPortraitHint;
                item.ImageAreaLabel = meta.ImageAreaLabel ?? "";
                item.Category = MediaCategories.NEF;
                if (meta.IsPixelShift) item.Subcategory = "PixelShift";
                else if (meta.IsFocusShift) item.Subcategory = "FocusShift";
                else item.Subcategory = "Standard";
            }
            else if (string.Equals(ext, ".nev", StringComparison.OrdinalIgnoreCase))
            {
                item.Category = MediaCategories.NEV;
                item.Subcategory = "RAW";
                MovInspectionResult nevMeta = MediaMetadataParser.InspectMovMetadata(filePath, mtime);
                ApplyMovMetadataToItem(item, nevMeta, true);
                item.VideoCodec = FormatVideoCodecLabel("N-RAW", nevMeta.Width, nevMeta.Height, nevMeta.Fps);
            }
            else if (string.Equals(ext, ".r3d", StringComparison.OrdinalIgnoreCase))
            {
                item.Category = MediaCategories.R3D;
                item.Subcategory = "RAW";
                MovInspectionResult r3dMeta = MediaMetadataParser.InspectR3dMetadata(filePath, mtime);
                ApplyMovMetadataToItem(item, r3dMeta, true);
                string baseLabel = r3dMeta.IsQuickTimeWrapped ? "R3D (N-RAW)" : "REDCODE RAW";
                item.VideoCodec = FormatVideoCodecLabel(baseLabel, r3dMeta.Width, r3dMeta.Height, r3dMeta.Fps);
                item.PreserveRelDir = ExtractRdcRelativeDir(filePath);
            }
            else if (MovExts.Contains(ext))
            {
                bool isNevProxy = string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase) &&
                    (nevDirStems.Contains(dirStemKey) || (!string.IsNullOrEmpty(proxyParentKey) && nevDirStems.Contains(proxyParentKey)));
                bool isR3dProxy = !isNevProxy && string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase) &&
                    (r3dDirStems.Contains(dirStemKey) || (!string.IsNullOrEmpty(proxyParentKey) &&
                        (r3dDirStems.Contains(proxyParentKey) || r3dParentDirStems.Contains(proxyParentKey))));

                if (isNevProxy || isR3dProxy)
                {
                    item.Category = isNevProxy ? MediaCategories.NEV : MediaCategories.R3D;
                    item.Subcategory = "Proxy";
                    MovInspectionResult proxyMeta = MediaMetadataParser.InspectMovMetadata(filePath, mtime);
                    ApplyMovMetadataToItem(item, proxyMeta, false);
                    item.VideoCodec = FormatVideoCodecLabel("MP4 Proxy", proxyMeta.Width, proxyMeta.Height, proxyMeta.Fps);
                    if (isR3dProxy)
                        item.PreserveRelDir = ExtractRdcRelativeDir(filePath);
                }
                else
                {
                    MovInspectionResult movMeta = MediaMetadataParser.InspectMovMetadata(filePath, mtime);
                    ApplyMovMetadataToItem(item, movMeta, true);
                    string movNonNikonBrand;
                    if (IsExplicitNonNikonCamera(movMeta.CameraMake, movMeta.CameraModel, out movNonNikonBrand))
                    {
                        item.IsNonNikon = true;
                        item.NonNikonBrand = movNonNikonBrand;
                    }
                    List<string> codecs = movMeta.VideoCodecs;
                    bool hasProRes = false;
                    bool hasH265 = false;
                    bool hasH264 = false;
                    foreach (string c in codecs)
                    {
                        if (MediaMetadataParser.IsProResCodec(c)) hasProRes = true;
                        if (MediaMetadataParser.IsH265Codec(c)) hasH265 = true;
                        if (MediaMetadataParser.IsH264Codec(c)) hasH264 = true;
                    }
                    if (hasProRes)
                    {
                        item.Category = MediaCategories.ProRes;
                        item.Subcategory = "Video";
                        item.VideoCodec = FormatVideoCodecLabel(codecs.Count > 0 ? string.Join("/", codecs.ToArray()) : "ProRes", movMeta.Width, movMeta.Height, movMeta.Fps);
                    }
                    else if (hasH265)
                    {
                        item.Category = MediaCategories.H265;
                        item.Subcategory = "Video";
                        item.VideoCodec = FormatVideoCodecLabel(codecs.Count > 0 ? string.Join("/", codecs.ToArray()) : "H.265", movMeta.Width, movMeta.Height, movMeta.Fps);
                    }
                    else if (hasH264)
                    {
                        item.Category = MediaCategories.H264;
                        item.Subcategory = "Video";
                        item.VideoCodec = FormatVideoCodecLabel(codecs.Count > 0 ? string.Join("/", codecs.ToArray()) : "H.264", movMeta.Width, movMeta.Height, movMeta.Fps);
                    }
                    else
                    {
                        item.Category = MediaCategories.Other;
                        item.Subcategory = "Video";
                        item.VideoCodec = FormatVideoCodecLabel(codecs.Count > 0 ? string.Join("/", codecs.ToArray()) : "MP4/MOV", movMeta.Width, movMeta.Height, movMeta.Fps);
                    }
                }
            }
            else if (JpgExts.Contains(ext) || HifExts.Contains(ext))
            {
                item.Category = HifExts.Contains(ext) ? MediaCategories.HIF : MediaCategories.JPG;
                NefInspectionResult jMeta = MediaMetadataParser.InspectJpgOrHifMetadata(filePath);
                if (jMeta.ShootDateTime.HasValue)
                    item.ShootTime = jMeta.ShootDateTime.Value;
                item.HasSubSecTime = jMeta.HasSubSecTime;
                item.CameraMake = jMeta.CameraMake ?? "";
                item.CameraModel = jMeta.CameraModel ?? "";
                item.LensModel = jMeta.LensModel ?? "";
                item.FocalLengthText = jMeta.FocalLengthText ?? "";
                item.ApertureText = jMeta.ApertureText ?? "";
                item.ShutterSpeedText = jMeta.ShutterSpeedText ?? "";
                item.IsoText = jMeta.IsoText ?? "";
                item.StarRating = jMeta.StarRating;
                item.MediaWidth = jMeta.DisplayWidth;
                item.MediaHeight = jMeta.DisplayHeight;
                item.PortraitOrientationHint = jMeta.IsPortraitHint;
                item.ImageAreaLabel = jMeta.ImageAreaLabel ?? "";
                if (nefDirStems.Contains(dirStemKey))
                {
                    item.Subcategory = "Paired";
                    item.PairedRawName = stem;
                }
                else
                {
                    item.Subcategory = "Solo";
                    string jpgNonNikonBrand;
                    if (IsExplicitNonNikonCamera(item.CameraMake, item.CameraModel, out jpgNonNikonBrand))
                    {
                        item.IsNonNikon = true;
                        item.NonNikonBrand = jpgNonNikonBrand;
                    }
                }
            }
            else if (string.Equals(ext, ".rmd", StringComparison.OrdinalIgnoreCase) &&
                     !string.IsNullOrEmpty(ExtractRdcRelativeDir(filePath)))
            {
                item.Category = MediaCategories.R3D;
                item.Subcategory = "Sidecar";
                item.PreserveRelDir = ExtractRdcRelativeDir(filePath);
                item.IsSelected = true;
            }
            else if (SidecarExts.Contains(ext))
            {
                item.Category = MediaCategories.Other;
                item.Subcategory = "Sidecar";
                item.IsSelected = true;
            }
            else
            {
                item.Category = MediaCategories.Other;
                item.Subcategory = string.IsNullOrEmpty(ext) ? "File" : ext.TrimStart('.').ToUpperInvariant();
                item.IsSelected = false;

                string extBrand;
                if (!string.IsNullOrEmpty(ext) && OtherBrandRawExtBrands.TryGetValue(ext, out extBrand))
                {
                    if (string.Equals(ext, ".dng", StringComparison.OrdinalIgnoreCase))
                    {
                        string dngMake;
                        string dngModel;
                        MediaMetadataParser.TryReadTiffMakeModel(filePath, out dngMake, out dngModel);
                        item.CameraMake = dngMake ?? "";
                        item.CameraModel = dngModel ?? "";
                        bool isNikonDng = !string.IsNullOrEmpty(dngMake) &&
                            dngMake.IndexOf("NIKON", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!isNikonDng)
                        {
                            item.IsNonNikon = true;
                            string parsedBrand;
                            if (IsExplicitNonNikonCamera(dngMake, dngModel, out parsedBrand))
                                item.NonNikonBrand = parsedBrand;
                        }
                    }
                    else
                    {
                        item.IsNonNikon = true;
                        item.NonNikonBrand = extBrand;
                    }
                }
            }
            return item;
        }

        private static void CollectFiles(
            string dir,
            bool isRoot,
            List<string> outFiles,
            List<string> scanErrors,
            ref int skippedReparseCount,
            CancellationToken cancelToken,
            Action<int, int, string> progressCallback)
        {
            if (!isRoot)
            {
                try
                {
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    {
                        skippedReparseCount++;
                        return;
                    }
                }
                catch { }
            }

            try
            {
                foreach (string f in Directory.GetFiles(dir))
                {
                    if (cancelToken.IsCancellationRequested) return;
                    string name = Path.GetFileName(f);
                    if (string.IsNullOrEmpty(name) || name.StartsWith(".")
                        || SafeCopier.IsTempArtifactFileName(name)) continue;
                    try
                    {
                        if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0)
                        {
                            skippedReparseCount++;
                            continue;
                        }
                    }
                    catch { }
                    outFiles.Add(f);
                    if (progressCallback != null && (outFiles.Count == 1 || (outFiles.Count % 50) == 0))
                        progressCallback(outFiles.Count, 0, "discover");
                }
            }
            catch (Exception exFiles)
            {
                if (scanErrors != null && scanErrors.Count < 200)
                    scanErrors.Add("枚举文件失败 (" + dir + "): " + exFiles.Message);
            }

            string[] subDirs = null;
            try
            {
                subDirs = Directory.GetDirectories(dir);
            }
            catch (Exception exDirs)
            {
                if (scanErrors != null && scanErrors.Count < 200)
                    scanErrors.Add("枚举子目录失败 (" + dir + "): " + exDirs.Message);
            }

            if (subDirs != null)
            {
                foreach (string d in subDirs)
                {
                    if (cancelToken.IsCancellationRequested) return;
                    string dName = Path.GetFileName(d);
                    if (string.IsNullOrEmpty(dName) || dName.StartsWith(".")) continue;
                    if (string.Equals(dName, "$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(dName, "System Volume Information", StringComparison.OrdinalIgnoreCase))
                        continue;
                    CollectFiles(d, false, outFiles, scanErrors, ref skippedReparseCount, cancelToken, progressCallback);
                }
            }
        }

        private static string ExtractRdcRelativeDir(string filePath)
        {
            try
            {
                string parent = Path.GetDirectoryName(filePath);
                if (string.IsNullOrEmpty(parent)) return "";
                string folderName = Path.GetFileName(parent);
                if (!string.IsNullOrEmpty(folderName) && folderName.EndsWith(".RDC", StringComparison.OrdinalIgnoreCase))
                    return folderName;
            }
            catch { }
            return "";
        }

        private static void AssignSequenceGroups(List<MediaItem> items)
        {
            AssignClusterGroups(items, "PixelShift", 15.0);
            AssignClusterGroups(items, "FocusShift", 15.0);
        }

        private static void AssignClusterGroups(List<MediaItem> items, string targetSub, double maxGapSeconds)
        {
            Dictionary<string, List<MediaItem>> partitions = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
            foreach (MediaItem it in items)
            {
                if (it.Category == MediaCategories.NEF && it.Subcategory == targetSub)
                {
                    string partKey = NormalizeDirPath(it.SourcePath) + "|" + (it.CameraModel ?? "").Trim();
                    List<MediaItem> bucket;
                    if (!partitions.TryGetValue(partKey, out bucket))
                    {
                        bucket = new List<MediaItem>();
                        partitions[partKey] = bucket;
                    }
                    bucket.Add(it);
                }
            }
            if (partitions.Count == 0) return;

            List<string> orderedKeys = new List<string>(partitions.Keys);
            orderedKeys.Sort(StringComparer.OrdinalIgnoreCase);
            HashSet<string> usedGroupNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string key in orderedKeys)
            {
                List<MediaItem> subset = partitions[key];
                if (subset.Count < 2) continue;

                subset.Sort(delegate(MediaItem a, MediaItem b)
                {
                    int c = a.ShootTime.CompareTo(b.ShootTime);
                    if (c != 0) return c;
                    return string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
                });

                List<List<MediaItem>> clusters = new List<List<MediaItem>>();
                List<MediaItem> current = new List<MediaItem> { subset[0] };

                for (int i = 1; i < subset.Count; i++)
                {
                    MediaItem prev = subset[i - 1];
                    MediaItem curr = subset[i];
                    double gap = Math.Abs((curr.ShootTime - prev.ShootTime).TotalSeconds);

                    bool sameSeqKey = !string.IsNullOrEmpty(prev.SeqGroupKey) &&
                                      !string.IsNullOrEmpty(curr.SeqGroupKey) &&
                                      string.Equals(prev.SeqGroupKey, curr.SeqGroupKey, StringComparison.OrdinalIgnoreCase);
                    bool diffSeqKey = !string.IsNullOrEmpty(prev.SeqGroupKey) &&
                                      !string.IsNullOrEmpty(curr.SeqGroupKey) &&
                                      !string.Equals(prev.SeqGroupKey, curr.SeqGroupKey, StringComparison.OrdinalIgnoreCase);

                    bool sameGroup = !diffSeqKey && (sameSeqKey ? gap <= 25.0 : gap <= maxGapSeconds);
                    if (sameGroup)
                    {
                        current.Add(curr);
                    }
                    else
                    {
                        clusters.Add(current);
                        current = new List<MediaItem> { curr };
                    }
                }
                clusters.Add(current);

                foreach (List<MediaItem> cluster in clusters)
                {
                    if (cluster.Count < 2) continue;
                    string firstStem = Path.GetFileNameWithoutExtension(cluster[0].FileName);
                    string baseGroupName = string.Format("{0}_{1}P", firstStem, cluster.Count);
                    string groupName = baseGroupName;
                    int suffixIdx = 2;
                    while (!usedGroupNames.Add(groupName))
                    {
                        groupName = string.Format("{0}_{1}", baseGroupName, suffixIdx);
                        suffixIdx++;
                    }
                    foreach (MediaItem m in cluster)
                    {
                        m.GroupId = groupName;
                    }
                }
            }
        }

        private static void BindVoiceMemos(List<MediaItem> items, List<string> wavPaths)
        {
            if (wavPaths.Count == 0) return;

            Dictionary<string, List<MediaItem>> byStem = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
            foreach (MediaItem it in items)
            {
                string stem = Path.GetFileNameWithoutExtension(it.FileName);
                List<MediaItem> bucket;
                if (!byStem.TryGetValue(stem, out bucket))
                {
                    bucket = new List<MediaItem>();
                    byStem[stem] = bucket;
                }
                bucket.Add(it);
            }

            foreach (string wav in wavPaths)
            {
                string wavStem = Path.GetFileNameWithoutExtension(wav);
                string wavDir = NormalizeDirPath(wav);
                DateTime wavMtime = DateTime.MinValue;
                try
                {
                    FileInfo wfiInit = new FileInfo(wav);
                    if (wfiInit.Exists) wavMtime = wfiInit.LastWriteTime;
                }
                catch { }
                MediaItem matched = null;

                List<MediaItem> candidates;
                if (byStem.TryGetValue(wavStem, out candidates))
                {
                    for (int p = 0; p < VoicePriorityOrder.Length; p++)
                    {
                        string prioCat = VoicePriorityOrder[p];
                        // Prefer exact same directory first (skip Proxy clips so WAV binds to primary RAW)
                        foreach (MediaItem cand in candidates)
                        {
                            if (cand.Category == prioCat && !cand.IsProxyClip && string.IsNullOrEmpty(cand.PairedVoicePath) &&
                                string.Equals(NormalizeDirPath(cand.SourcePath), wavDir, StringComparison.OrdinalIgnoreCase))
                            {
                                matched = cand;
                                break;
                            }
                        }
                        if (matched != null) break;

                        // Cross-directory fallback only within a 2-minute shooting window to avoid cross-folder hijack
                        if (wavMtime > DateTime.MinValue)
                        {
                            double bestGap = double.MaxValue;
                            foreach (MediaItem cand in candidates)
                            {
                                if (cand.Category == prioCat && !cand.IsProxyClip && string.IsNullOrEmpty(cand.PairedVoicePath))
                                {
                                    double gap = Math.Abs((wavMtime - cand.ShootTime).TotalSeconds);
                                    if (gap <= 120.0 && gap < bestGap)
                                    {
                                        bestGap = gap;
                                        matched = cand;
                                    }
                                }
                            }
                            if (matched != null) break;
                        }
                    }
                }

                if (matched != null)
                {
                    matched.PairedVoicePath = wav;
                    try
                    {
                        FileInfo wfi = new FileInfo(wav);
                        matched.PairedVoiceSizeBytes = wfi.Exists ? wfi.Length : 0;
                    }
                    catch { matched.PairedVoiceSizeBytes = 0; }
                }
                else
                {
                    FileInfo fi = new FileInfo(wav);
                    MediaItem standaloneWav = new MediaItem();
                    standaloneWav.SourcePath = wav;
                    standaloneWav.FileName = fi.Name;
                    standaloneWav.SizeBytes = fi.Exists ? fi.Length : 0;
                    standaloneWav.ModifiedTime = fi.Exists ? fi.LastWriteTime : DateTime.Now;
                    standaloneWav.ModifiedUnixSeconds = ToUnixSeconds(standaloneWav.ModifiedTime);
                    standaloneWav.ShootTime = standaloneWav.ModifiedTime;
                    standaloneWav.Category = MediaCategories.Other;
                    standaloneWav.Subcategory = "WAV";
                    items.Add(standaloneWav);
                }
            }
        }

        public static Dictionary<string, List<MediaItem>> BuildPairedGroupIndex(IList<MediaItem> allItems)
        {
            Dictionary<string, List<MediaItem>> index = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
            if (allItems == null) return index;
            foreach (MediaItem it in allItems)
            {
                if (it == null || string.IsNullOrEmpty(it.PairedMediaGroupKey)) continue;
                List<MediaItem> group;
                if (!index.TryGetValue(it.PairedMediaGroupKey, out group))
                {
                    group = new List<MediaItem>(2);
                    index[it.PairedMediaGroupKey] = group;
                }
                group.Add(it);
            }
            return index;
        }

        public static int ApplySelectionWithPairing(
            IList<MediaItem> allItems,
            Dictionary<string, List<MediaItem>> pairedIndex,
            MediaItem target,
            bool isSelected,
            bool syncPaired)
        {
            if (target == null) return 0;
            target.IsSelected = isSelected;
            if (!syncPaired || string.IsNullOrEmpty(target.PairedMediaGroupKey))
                return 0;

            int syncedCount = 0;
            List<MediaItem> group = null;
            if (pairedIndex != null && pairedIndex.TryGetValue(target.PairedMediaGroupKey, out group))
            {
                foreach (MediaItem sib in group)
                {
                    if (sib != null && !ReferenceEquals(sib, target))
                    {
                        if (sib.IsSelected != isSelected)
                        {
                            sib.IsSelected = isSelected;
                            syncedCount++;
                        }
                    }
                }
                return syncedCount;
            }

            if (allItems != null)
            {
                foreach (MediaItem sib in allItems)
                {
                    if (sib != null && !ReferenceEquals(sib, target) &&
                        string.Equals(sib.PairedMediaGroupKey, target.PairedMediaGroupKey, StringComparison.OrdinalIgnoreCase))
                    {
                        if (sib.IsSelected != isSelected)
                        {
                            sib.IsSelected = isSelected;
                            syncedCount++;
                        }
                    }
                }
            }
            return syncedCount;
        }

        public static bool ResolveShiftRangeSelection(
            IList<MediaItem> orderedItems,
            MediaItem selectionAnchorItem,
            bool selectionAnchorTargetState,
            MediaItem focusedItem,
            MediaItem clickedItem,
            out int rangeStart,
            out int rangeEnd,
            out bool desiredSelected)
        {
            rangeStart = -1;
            rangeEnd = -1;
            desiredSelected = false;
            if (orderedItems == null || orderedItems.Count == 0 || clickedItem == null)
                return false;

            int idxClicked = orderedItems.IndexOf(clickedItem);
            if (idxClicked < 0)
                return false;

            int idxAnchor = selectionAnchorItem != null ? orderedItems.IndexOf(selectionAnchorItem) : -1;
            if (idxAnchor >= 0)
            {
                rangeStart = Math.Min(idxAnchor, idxClicked);
                rangeEnd = Math.Max(idxAnchor, idxClicked);
                desiredSelected = selectionAnchorTargetState;
                return true;
            }

            int idxFocused = focusedItem != null ? orderedItems.IndexOf(focusedItem) : -1;
            if (idxFocused >= 0)
            {
                rangeStart = Math.Min(idxFocused, idxClicked);
                rangeEnd = Math.Max(idxFocused, idxClicked);
                // Without an explicit prior uncheck anchor, Shift+Click range always selects (checks)
                // the range rather than inverting an already-checked target card to unchecked.
                desiredSelected = true;
                return true;
            }

            return false;
        }

        public static string FormatVideoCodecLabel(string baseCodec, int width, int height, double fps)
        {
            string head = string.IsNullOrEmpty(baseCodec) ? "Video" : baseCodec;
            List<string> specs = new List<string>();
            if (width > 0 && height > 0)
            {
                specs.Add(string.Format("{0}×{1}", width, height));
                if (height > width)
                    specs.Add("竖屏");
            }
            if (fps >= 1.0 && fps <= 480.0)
            {
                double nearestInt = Math.Round(fps);
                string fpsStr = Math.Abs(fps - nearestInt) < 0.02
                    ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0} fps", nearestInt)
                    : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.##} fps", fps);
                specs.Add(fpsStr);
            }
            return specs.Count > 0
                ? string.Format("{0} ({1})", head, string.Join(" · ", specs.ToArray()))
                : head;
        }

        public static int CountDistinctCameraModels(IList<MediaItem> items, bool excludeHiddenOther)
        {
            return CountDistinctCameraModels(items, false, excludeHiddenOther);
        }

        public static int CountDistinctCameraModels(IList<MediaItem> items, bool onlySelected, bool excludeHiddenOther)
        {
            int unknownCount;
            List<CameraModelSummary> cams = CollectCameraModelSummaries(items, onlySelected, excludeHiddenOther, out unknownCount);
            return cams.Count;
        }

        public static MultiScanResult ScanMultiple(
            IList<IngestSourceEntry> sources,
            IngestRules rules,
            CancellationToken cancelToken,
            Action<int, int, string> progressCallback)
        {
            MultiScanResult multi = new MultiScanResult();
            foreach (string cat in MediaCategories.All)
                multi.Merged.Stats[cat] = new CategoryStats(cat);

            if (sources == null || sources.Count == 0)
                return multi;

            List<IngestSourceEntry> existingSources = new List<IngestSourceEntry>();
            List<string> existingRoots = new List<string>();
            foreach (IngestSourceEntry src in sources)
            {
                if (src != null && !string.IsNullOrWhiteSpace(src.RootPath) && Directory.Exists(src.RootPath))
                {
                    existingSources.Add(src);
                    existingRoots.Add(src.RootPath);
                }
            }
            if (existingSources.Count == 0)
                return multi;

            // Defense-in-depth: collapse any nested parent/child source roots before spawning scans
            List<string> droppedNested;
            List<string> keptRoots = IngestSourceEntry.CollapseNestedPaths(existingRoots, out droppedNested);
            HashSet<string> keptRootSet = new HashSet<string>(keptRoots, StringComparer.OrdinalIgnoreCase);
            HashSet<string> addedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<IngestSourceEntry> validSources = new List<IngestSourceEntry>();
            foreach (IngestSourceEntry src in existingSources)
            {
                string nk = IngestSourceEntry.NormalizeSourceKey(src.RootPath);
                if (keptRootSet.Contains(nk) && addedRoots.Add(nk))
                    validSources.Add(src);
            }
            if (validSources.Count == 0)
                return multi;

            IngestRules baseRules = rules ?? new IngestRules();
            int n = validSources.Count;
            ScanResult[] perResults = new ScanResult[n];
            int[] discCounts = new int[n];
            int[] parseDone = new int[n];
            int[] parseTotals = new int[n];
            object progSync = new object();

            Action<int, int, int, string> reportProgress = delegate(int slot, int c, int t, string stage)
            {
                if (progressCallback == null) return;
                int sumDisc = 0;
                int sumDone = 0;
                int sumTot = 0;
                bool anyParsing = false;
                lock (progSync)
                {
                    if (stage == "discover")
                    {
                        discCounts[slot] = c;
                    }
                    else
                    {
                        parseDone[slot] = c;
                        parseTotals[slot] = t;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        sumDisc += discCounts[k];
                        sumDone += parseDone[k];
                        sumTot += parseTotals[k];
                        if (parseTotals[k] > 0) anyParsing = true;
                    }
                }
                if (anyParsing)
                    progressCallback(sumDone, Math.Max(sumTot, sumDisc), "parse");
                else
                    progressCallback(sumDisc, 0, "discover");
            };

            if (n == 1)
            {
                perResults[0] = Scan(validSources[0].RootPath, baseRules, cancelToken, delegate(int c, int t, string st)
                {
                    reportProgress(0, c, t, st);
                });
            }
            else
            {
                Task[] tasks = new Task[n];
                for (int i = 0; i < n; i++)
                {
                    int idx = i;
                    IngestSourceEntry srcEntry = validSources[idx];
                    tasks[idx] = Task.Run(delegate
                    {
                        perResults[idx] = Scan(srcEntry.RootPath, baseRules, cancelToken, delegate(int c, int t, string st)
                        {
                            reportProgress(idx, c, t, st);
                        });
                    });
                }
                try { Task.WaitAll(tasks); }
                catch (AggregateException)
                {
                    if (cancelToken.IsCancellationRequested) return multi;
                    throw;
                }
            }

            if (cancelToken.IsCancellationRequested)
                return multi;

            HashSet<string> mergedBrands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> seenItemPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool skippedAnyDuplicateItem = false;
            for (int i = 0; i < n; i++)
            {
                IngestSourceEntry src = validSources[i];
                ScanResult sr = perResults[i] ?? new ScanResult();
                if (sr.ScanErrors != null && sr.ScanErrors.Count > 0)
                {
                    foreach (string se in sr.ScanErrors)
                    {
                        if (multi.Merged.ScanErrors.Count < 200)
                            multi.Merged.ScanErrors.Add(se);
                    }
                }
                multi.Merged.SkippedReparseCount += sr.SkippedReparseCount;
                List<MediaItem> rawSrcItems = sr.Items ?? new List<MediaItem>();
                List<MediaItem> uniqueSrcItems = new List<MediaItem>(rawSrcItems.Count);
                foreach (MediaItem it in rawSrcItems)
                {
                    if (it == null) continue;
                    string itemKey = IngestSourceEntry.NormalizeSourceKey(it.SourcePath);
                    if (!string.IsNullOrEmpty(itemKey) && !seenItemPaths.Add(itemKey))
                    {
                        skippedAnyDuplicateItem = true;
                        continue;
                    }
                    it.SourceRoot = src.RootPath;
                    it.SourceLabel = src.DisplayLabel;
                    it.SourceFolderName = src.CardFolderName;
                    uniqueSrcItems.Add(it);
                    multi.Merged.Items.Add(it);
                }
                src.ItemCount = uniqueSrcItems.Count;
                multi.Sources.Add(src);
                multi.PerSourceItems[src.RootPath] = uniqueSrcItems;

                if (sr.EarliestShootDate.HasValue)
                {
                    if (!multi.Merged.EarliestShootDate.HasValue || sr.EarliestShootDate.Value < multi.Merged.EarliestShootDate.Value)
                        multi.Merged.EarliestShootDate = sr.EarliestShootDate;
                }

                if (sr.Stats != null)
                {
                    foreach (KeyValuePair<string, CategoryStats> kv in sr.Stats)
                    {
                        CategoryStats dst;
                        if (!multi.Merged.Stats.TryGetValue(kv.Key, out dst))
                        {
                            dst = new CategoryStats(kv.Key);
                            multi.Merged.Stats[kv.Key] = dst;
                        }
                        CategoryStats srcCs = kv.Value;
                        if (srcCs == null) continue;
                        dst.Count += srcCs.Count;
                        dst.TotalBytes += srcCs.TotalBytes;
                        dst.SelectedCount += srcCs.SelectedCount;
                        dst.SelectedBytes += srcCs.SelectedBytes;
                        dst.RawBytes += srcCs.RawBytes;
                        dst.ProxyBytes += srcCs.ProxyBytes;
                        dst.PairedBytes += srcCs.PairedBytes;
                        dst.SoloBytes += srcCs.SoloBytes;
                        if (srcCs.SubCounts != null)
                        {
                            foreach (KeyValuePair<string, int> skv in srcCs.SubCounts)
                            {
                                int prev;
                                dst.SubCounts.TryGetValue(skv.Key, out prev);
                                dst.SubCounts[skv.Key] = prev + skv.Value;
                            }
                        }
                    }
                }

                if (sr.NonNikonSummary != null && sr.NonNikonSummary.HasNonNikonFootage)
                {
                    multi.Merged.NonNikonSummary.TotalCount += sr.NonNikonSummary.TotalCount;
                    multi.Merged.NonNikonSummary.OtherBrandRawCount += sr.NonNikonSummary.OtherBrandRawCount;
                    multi.Merged.NonNikonSummary.NonNikonMediaCount += sr.NonNikonSummary.NonNikonMediaCount;
                    if (sr.NonNikonSummary.OtherBrandRawExtCounts != null)
                    {
                        foreach (KeyValuePair<string, int> ekv in sr.NonNikonSummary.OtherBrandRawExtCounts)
                        {
                            int prev;
                            multi.Merged.NonNikonSummary.OtherBrandRawExtCounts.TryGetValue(ekv.Key, out prev);
                            multi.Merged.NonNikonSummary.OtherBrandRawExtCounts[ekv.Key] = prev + ekv.Value;
                        }
                    }
                    if (sr.NonNikonSummary.DetectedBrands != null)
                    {
                        foreach (string b in sr.NonNikonSummary.DetectedBrands)
                        {
                            if (!string.IsNullOrWhiteSpace(b) && mergedBrands.Add(b))
                                multi.Merged.NonNikonSummary.DetectedBrands.Add(b);
                        }
                    }
                }
            }

            int crossSourcePromoted = (validSources.Count >= 2)
                ? LinkVideoProxiesToRaws(multi.Merged.Items)
                : 0;

            if (skippedAnyDuplicateItem || crossSourcePromoted > 0)
            {
                RebuildCategoryStats(multi.Merged.Items, multi.Merged.Stats);
                multi.Merged.NonNikonSummary = BuildNonNikonSummary(multi.Merged.Items);
            }

            // Refresh preview paths with accurate ActiveSourceCount & ActiveDistinctCameraCount
            IngestRules effective = new IngestRules
            {
                GroupPixelShift = baseRules.GroupPixelShift,
                GroupFocusShift = baseRules.GroupFocusShift,
                SeparateNevProxy = baseRules.SeparateNevProxy,
                SeparateR3dProxy = baseRules.SeparateR3dProxy,
                MergeRawJpg = baseRules.MergeRawJpg,
                KeepProtectedOnCut = baseRules.KeepProtectedOnCut,
                SplitByShootDate = baseRules.SplitByShootDate,
                DateFormatStyle = baseRules.DateFormatStyle,
                MultiSourceSplitMode = baseRules.MultiSourceSplitMode,
                ActiveSourceCount = validSources.Count,
                ActiveDistinctCameraCount = CountDistinctCameraModels(multi.Merged.Items, false)
            };
            foreach (MediaItem it in multi.Merged.Items)
            {
                if (it != null) it.RefreshRelativePathPreview(effective);
            }

            return multi;
        }

        public static bool IsEssentialOtherMedia(MediaItem it)
        {
            if (it == null || !string.Equals(it.Category, MediaCategories.Other, StringComparison.Ordinal))
                return false;
            return string.Equals(it.Subcategory, "Video", StringComparison.OrdinalIgnoreCase)
                || string.Equals(it.Subcategory, "Audio", StringComparison.OrdinalIgnoreCase)
                || string.Equals(it.Subcategory, "Sidecar", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsHiddenOtherMedia(MediaItem it, bool hideOtherCategoryCard)
        {
            return hideOtherCategoryCard
                && it != null
                && string.Equals(it.Category, MediaCategories.Other, StringComparison.Ordinal);
        }

        public static List<CameraModelSummary> CollectCameraModelSummaries(
            IList<MediaItem> items,
            bool excludeHiddenOther,
            out int unknownCount)
        {
            return CollectCameraModelSummaries(items, false, excludeHiddenOther, out unknownCount);
        }

        public static List<CameraModelSummary> CollectCameraModelSummaries(
            IList<MediaItem> items,
            bool onlySelected,
            bool excludeHiddenOther,
            out int unknownCount)
        {
            unknownCount = 0;
            List<CameraModelSummary> result = new List<CameraModelSummary>();
            if (items == null || items.Count == 0) return result;

            Dictionary<string, CameraModelSummary> map = new Dictionary<string, CameraModelSummary>(StringComparer.OrdinalIgnoreCase);
            foreach (MediaItem it in items)
            {
                if (it == null) continue;
                if (onlySelected && !it.IsSelected) continue;
                if (IsHiddenOtherMedia(it, excludeHiddenOther))
                    continue;
                string model = (it.CameraModel ?? "").Trim();
                if (string.IsNullOrEmpty(model))
                {
                    unknownCount++;
                    continue;
                }
                CameraModelSummary entry;
                if (!map.TryGetValue(model, out entry))
                {
                    entry = new CameraModelSummary { Model = model, Count = 0 };
                    map[model] = entry;
                }
                entry.Count++;
            }

            foreach (CameraModelSummary entry in map.Values)
                result.Add(entry);

            result.Sort(delegate(CameraModelSummary a, CameraModelSummary b)
            {
                int c = b.Count.CompareTo(a.Count);
                return c != 0 ? c : string.Compare(a.Model, b.Model, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        public static List<DateTime> CollectDistinctShootDates(
            IList<MediaItem> items,
            bool onlySelected,
            bool excludeHiddenOther)
        {
            HashSet<DateTime> set = new HashSet<DateTime>();
            if (items != null)
            {
                foreach (MediaItem it in items)
                {
                    if (it == null) continue;
                    if (onlySelected && !it.IsSelected) continue;
                    if (IsHiddenOtherMedia(it, excludeHiddenOther))
                        continue;
                    DateTime dt = it.ShootTime > DateTime.MinValue
                        ? it.ShootTime.Date
                        : (it.ModifiedTime > DateTime.MinValue ? it.ModifiedTime.Date : DateTime.Today);
                    set.Add(dt);
                }
            }
            List<DateTime> list = new List<DateTime>(set);
            list.Sort();
            return list;
        }

        private static void IncrementSub(CategoryStats cs, string key)
        {
            int cur;
            if (cs.SubCounts.TryGetValue(key, out cur)) cs.SubCounts[key] = cur + 1;
            else cs.SubCounts[key] = 1;
        }

        private static double ToUnixSeconds(DateTime dt)
        {
            DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (dt.ToUniversalTime() - epoch).TotalSeconds;
        }
    }
}
