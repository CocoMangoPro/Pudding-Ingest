using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PuddingIngest.Core
{
    public enum ThumbnailQualityTier
    {
        Low = 0,
        Medium = 1,
        High = 2
    }

    public class ThumbnailResult
    {
        public bool Success { get; set; }
        public BitmapSource Bitmap { get; set; }
        public byte[] JpegBytes { get; set; }
        public string SourceLabel { get; set; }
    }

    internal enum EmbeddedPreviewFormat
    {
        Jpeg = 0,
        HevcAnnexB = 1
    }

    public enum HeifHdrTransferKind
    {
        None = 0,
        Pq = 16,
        Hlg = 18
    }

    internal struct JpegCandidate
    {
        public long Offset;
        public long Length;
        public int Width;
        public int Height;
        public int BitDepth;
        public bool IsHlg;
        public EmbeddedPreviewFormat Format;
        public string SourceTag;
    }

    /// <summary>
    /// Per-source LIFO + cross-source round-robin thumbnail work queue.
    /// Ensures newest scrolled-into-view items decode first while preventing a slow card
    /// from starving fast cards in multi-card sessions.
    /// </summary>
    public sealed class ThumbnailFairQueue
    {
        private readonly int _maxCapacity;
        private readonly Dictionary<string, LinkedList<MediaItem>> _buckets =
            new Dictionary<string, LinkedList<MediaItem>>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _sourceOrder = new List<string>();
        private int _rrCursor = 0;
        private int _totalCount = 0;

        public ThumbnailFairQueue(int maxCapacity)
        {
            _maxCapacity = maxCapacity > 16 ? maxCapacity : 128;
        }

        public int Count { get { return _totalCount; } }
        public int SourceBucketCount { get { return _sourceOrder.Count; } }

        public static int ComputeTargetFastWorkerCount(int activeSourceCount)
        {
            if (activeSourceCount <= 1) return 3;
            int scaled = activeSourceCount * 2;
            return scaled > 6 ? 6 : scaled;
        }

        private static string ResolveBucketKey(MediaItem item)
        {
            if (item == null) return "__DEFAULT__";
            if (!string.IsNullOrWhiteSpace(item.SourceRoot))
                return IngestSourceEntry.NormalizeSourceKey(item.SourceRoot);
            if (!string.IsNullOrWhiteSpace(item.SourcePath))
            {
                try
                {
                    string root = Path.GetPathRoot(item.SourcePath);
                    if (!string.IsNullOrEmpty(root))
                        return root.ToUpperInvariant();
                }
                catch { }
            }
            return "__DEFAULT__";
        }

        public void Enqueue(MediaItem item)
        {
            if (item == null) return;
            string key = ResolveBucketKey(item);
            LinkedList<MediaItem> bucket;
            if (!_buckets.TryGetValue(key, out bucket))
            {
                bucket = new LinkedList<MediaItem>();
                _buckets[key] = bucket;
                _sourceOrder.Add(key);
            }
            bucket.AddLast(item);
            _totalCount++;

            while (_totalCount > _maxCapacity)
            {
                // Evict oldest entry from the largest bucket so no single card gets wiped out
                string largestKey = null;
                int largestCount = 0;
                for (int i = 0; i < _sourceOrder.Count; i++)
                {
                    string k = _sourceOrder[i];
                    LinkedList<MediaItem> b;
                    if (_buckets.TryGetValue(k, out b) && b.Count > largestCount)
                    {
                        largestCount = b.Count;
                        largestKey = k;
                    }
                }
                if (largestKey == null || largestCount == 0) break;
                LinkedList<MediaItem> victim = _buckets[largestKey];
                MediaItem dropped = victim.First.Value;
                victim.RemoveFirst();
                _totalCount--;
                if (dropped != null && dropped.ThumbnailImage == null)
                    dropped.ThumbnailAttempted = false;
                if (victim.Count == 0)
                {
                    _buckets.Remove(largestKey);
                    _sourceOrder.Remove(largestKey);
                    if (_sourceOrder.Count > 0)
                        _rrCursor = _rrCursor % _sourceOrder.Count;
                    else
                        _rrCursor = 0;
                }
            }
        }

        public bool TryDequeueNext(out MediaItem item)
        {
            item = null;
            if (_totalCount <= 0 || _sourceOrder.Count == 0)
                return false;

            int tries = _sourceOrder.Count;
            while (tries-- > 0 && _sourceOrder.Count > 0)
            {
                if (_rrCursor >= _sourceOrder.Count) _rrCursor = 0;
                string key = _sourceOrder[_rrCursor];
                LinkedList<MediaItem> bucket;
                if (_buckets.TryGetValue(key, out bucket) && bucket.Count > 0)
                {
                    // LIFO within each source bucket: newest visible item first
                    item = bucket.Last.Value;
                    bucket.RemoveLast();
                    _totalCount--;
                    if (bucket.Count == 0)
                    {
                        _buckets.Remove(key);
                        _sourceOrder.RemoveAt(_rrCursor);
                        if (_sourceOrder.Count > 0)
                            _rrCursor = _rrCursor % _sourceOrder.Count;
                        else
                            _rrCursor = 0;
                    }
                    else
                    {
                        _rrCursor = (_rrCursor + 1) % _sourceOrder.Count;
                    }
                    return true;
                }
                _buckets.Remove(key);
                _sourceOrder.RemoveAt(_rrCursor);
            }
            return false;
        }

        public void Clear()
        {
            _buckets.Clear();
            _sourceOrder.Clear();
            _rrCursor = 0;
            _totalCount = 0;
        }
    }

    /// <summary>
    /// Per-source dedicated thumbnail lane scheduler with adaptive slow-card throttling.
    /// Each source card gets isolated worker slots so a slow legacy CF card / USB 2.0 reader
    /// can NEVER starve fast CFexpress cards, and slow cards automatically throttle to 1 serial
    /// worker to avoid reader-level seek thrashing.
    /// </summary>
    public sealed class ThumbnailLaneScheduler
    {
        public const double SlowCardThresholdMs = 180.0;
        public const double AutoMediumThresholdMs = 260.0;
        public const double AutoLowThresholdMs = 650.0;
        public const double ManualHighSlowHintMs = 450.0;

        private sealed class SourceLane
        {
            public readonly LinkedList<MediaItem> Queue = new LinkedList<MediaItem>();
            public int ActiveWorkers;
            public double EwmaMs = -1.0;
            public int SampleCount;
            public ThumbnailQualityTier LastLoggedAutoTier = ThumbnailQualityTier.High;
            public bool HasLoggedAutoDowngrade;
            public bool IsSlowCard
            {
                get { return SampleCount >= 1 && EwmaMs >= SlowCardThresholdMs; }
            }
        }

        private readonly int _maxPerLane;
        private readonly bool _isShellLane;
        private readonly Dictionary<string, SourceLane> _lanes =
            new Dictionary<string, SourceLane>(StringComparer.OrdinalIgnoreCase);

        public ThumbnailLaneScheduler(int maxPerLane, bool isShellLane)
        {
            _maxPerLane = maxPerLane > 8 ? maxPerLane : 64;
            _isShellLane = isShellLane;
        }

        public static string ResolveLaneKey(MediaItem item)
        {
            if (item == null) return "__DEFAULT__";
            if (!string.IsNullOrWhiteSpace(item.SourceRoot))
                return IngestSourceEntry.NormalizeSourceKey(item.SourceRoot);
            if (!string.IsNullOrWhiteSpace(item.SourcePath))
            {
                try
                {
                    string root = Path.GetPathRoot(item.SourcePath);
                    if (!string.IsNullOrEmpty(root))
                        return root.ToUpperInvariant();
                }
                catch { }
            }
            return "__DEFAULT__";
        }

        public int LaneCount { get { return _lanes.Count; } }

        public int GetLaneQueueCount(string laneKey)
        {
            SourceLane lane;
            return !string.IsNullOrEmpty(laneKey) && _lanes.TryGetValue(laneKey, out lane) ? lane.Queue.Count : 0;
        }

        public int GetLaneActiveWorkers(string laneKey)
        {
            SourceLane lane;
            return !string.IsNullOrEmpty(laneKey) && _lanes.TryGetValue(laneKey, out lane) ? lane.ActiveWorkers : 0;
        }

        public bool IsLaneMarkedSlow(string laneKey)
        {
            SourceLane lane;
            return !string.IsNullOrEmpty(laneKey) && _lanes.TryGetValue(laneKey, out lane) && lane.IsSlowCard;
        }

        public double GetLaneEwmaMs(string laneKey)
        {
            SourceLane lane;
            return !string.IsNullOrEmpty(laneKey) && _lanes.TryGetValue(laneKey, out lane) ? lane.EwmaMs : -1.0;
        }

        public int GetLaneSampleCount(string laneKey)
        {
            SourceLane lane;
            return !string.IsNullOrEmpty(laneKey) && _lanes.TryGetValue(laneKey, out lane) ? lane.SampleCount : 0;
        }

        /// <summary>
        /// Resolves the effective quality tier for a specific source lane.
        /// Manual High/Medium/Low is always strictly honored; Auto starts from the machine's
        /// hardware baseline and adaptively downgrades ONLY slow lanes without touching fast cards.
        /// </summary>
        public ThumbnailQualityTier ResolveEffectiveQualityTier(
            string laneKey,
            string configuredMode,
            ThumbnailQualityTier hardwareBaseline,
            out bool newlyDowngraded)
        {
            newlyDowngraded = false;
            string norm = IngestSettings.NormalizeThumbnailQualityMode(configuredMode);
            if (string.Equals(norm, "high", StringComparison.Ordinal)) return ThumbnailQualityTier.High;
            if (string.Equals(norm, "medium", StringComparison.Ordinal)) return ThumbnailQualityTier.Medium;
            if (string.Equals(norm, "low", StringComparison.Ordinal)) return ThumbnailQualityTier.Low;

            // Auto mode: start from hardware baseline, adapt strictly per-lane
            ThumbnailQualityTier effective = hardwareBaseline;
            SourceLane lane;
            if (!string.IsNullOrEmpty(laneKey) && _lanes.TryGetValue(laneKey, out lane) && lane.SampleCount >= 1)
            {
                if (lane.EwmaMs >= AutoLowThresholdMs && (lane.SampleCount >= 2 || lane.EwmaMs >= 900.0))
                {
                    effective = ThumbnailQualityTier.Low;
                }
                else if (lane.EwmaMs >= AutoMediumThresholdMs && lane.SampleCount >= 2 && effective > ThumbnailQualityTier.Medium)
                {
                    effective = ThumbnailQualityTier.Medium;
                }

                if (effective < hardwareBaseline)
                {
                    if (!lane.HasLoggedAutoDowngrade || effective < lane.LastLoggedAutoTier)
                    {
                        lane.HasLoggedAutoDowngrade = true;
                        lane.LastLoggedAutoTier = effective;
                        newlyDowngraded = true;
                    }
                }
            }
            return effective;
        }

        public bool ShouldSuggestLowerQualityForManualHigh(string laneKey)
        {
            SourceLane lane;
            return !string.IsNullOrEmpty(laneKey)
                && _lanes.TryGetValue(laneKey, out lane)
                && lane.SampleCount >= 4
                && lane.EwmaMs >= ManualHighSlowHintMs;
        }

        public int GetAllowedWorkers(string laneKey, int activeSourceCount, bool ecoMode)
        {
            if (_isShellLane)
                return 1; // Strictly 1 STA Shell thread per source card (isolated across cards)
            if (ecoMode)
                return 1;
            SourceLane lane;
            if (!string.IsNullOrEmpty(laneKey) && _lanes.TryGetValue(laneKey, out lane) && lane.IsSlowCard)
                return 1; // Adaptive slow-card throttle: serialize old CF / slow USB reader
            return activeSourceCount <= 1 ? 3 : 2;
        }

        /// <summary>
        /// Enqueues an item into its source-specific lane and returns how many new workers
        /// should be spawned specifically for that lane.
        /// </summary>
        public int Enqueue(MediaItem item, int activeSourceCount, bool ecoMode, out string laneKey)
        {
            laneKey = ResolveLaneKey(item);
            if (item == null) return 0;

            SourceLane lane;
            if (!_lanes.TryGetValue(laneKey, out lane))
            {
                lane = new SourceLane();
                _lanes[laneKey] = lane;
            }

            lane.Queue.AddLast(item);
            while (lane.Queue.Count > _maxPerLane)
            {
                MediaItem dropped = lane.Queue.First.Value;
                lane.Queue.RemoveFirst();
                if (dropped != null && dropped.ThumbnailImage == null)
                    dropped.ThumbnailAttempted = false;
            }

            int allowed = GetAllowedWorkers(laneKey, activeSourceCount, ecoMode);
            int toSpawn = 0;
            while (lane.ActiveWorkers < allowed && lane.ActiveWorkers < lane.Queue.Count)
            {
                lane.ActiveWorkers++;
                toSpawn++;
            }
            return toSpawn;
        }

        public bool TryDequeueForLane(string laneKey, out MediaItem item)
        {
            item = null;
            SourceLane lane;
            if (string.IsNullOrEmpty(laneKey) || !_lanes.TryGetValue(laneKey, out lane) || lane.Queue.Count == 0)
                return false;

            // LIFO within the lane so newest scrolled-into-view items decode first
            item = lane.Queue.Last.Value;
            lane.Queue.RemoveLast();
            return true;
        }

        public void RecordLatencyMs(string laneKey, double elapsedMs)
        {
            if (string.IsNullOrEmpty(laneKey) || double.IsNaN(elapsedMs) || elapsedMs < 0.0)
                return;
            SourceLane lane;
            if (!_lanes.TryGetValue(laneKey, out lane))
                return;

            if (lane.SampleCount == 0 || lane.EwmaMs < 0.0)
                lane.EwmaMs = elapsedMs;
            else
                lane.EwmaMs = lane.EwmaMs * 0.65 + elapsedMs * 0.35;
            lane.SampleCount++;
        }

        /// <summary>
        /// Called in a lane worker's finally block; decrements active count and returns
        /// how many replacement workers (0 or 1) should spawn if queued items remain.
        /// </summary>
        public int OnWorkerExit(string laneKey, int activeSourceCount, bool ecoMode)
        {
            SourceLane lane;
            if (string.IsNullOrEmpty(laneKey) || !_lanes.TryGetValue(laneKey, out lane))
                return 0;

            if (lane.ActiveWorkers > 0)
                lane.ActiveWorkers--;

            int allowed = GetAllowedWorkers(laneKey, activeSourceCount, ecoMode);
            if (lane.Queue.Count > 0 && lane.ActiveWorkers < allowed)
            {
                lane.ActiveWorkers++;
                return 1;
            }
            return 0;
        }

        public void Clear()
        {
            _lanes.Clear();
        }
    }

    public static class IngestThumbnailService
    {
        private static readonly object CachePruneLock = new object();
        private const string DiskThumbVariant = "thumb_hi_v5";
        private const string DiskThumbMediumVariant = "thumb_md_v5";
        private const string DiskThumbLowVariant = "thumb_lo_v5";
        private const int MaxDiskCacheFiles = 2000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        public static long GetTotalPhysicalMemoryBytes()
        {
            try
            {
                MEMORYSTATUSEX st = new MEMORYSTATUSEX();
                st.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (GlobalMemoryStatusEx(ref st))
                    return (long)Math.Min((ulong)long.MaxValue, st.ullTotalPhys);
            }
            catch { }
            return -1;
        }

        public static ThumbnailQualityTier DetectHardwareBaselineQualityTier(int logicalCpuCount, long totalPhysicalMemoryBytes)
        {
            bool lowCpu = logicalCpuCount > 0 && logicalCpuCount <= 4;
            bool lowRam = totalPhysicalMemoryBytes > 0 && totalPhysicalMemoryBytes <= (8L * 1024L * 1024L * 1024L);
            return (lowCpu || lowRam) ? ThumbnailQualityTier.Medium : ThumbnailQualityTier.High;
        }

        public static ThumbnailQualityTier DetectCurrentMachineBaselineQualityTier()
        {
            return DetectHardwareBaselineQualityTier(Environment.ProcessorCount, GetTotalPhysicalMemoryBytes());
        }

        public static int GetDecodeEdgeForTier(ThumbnailQualityTier tier)
        {
            if (tier == ThumbnailQualityTier.Low) return 128;
            if (tier == ThumbnailQualityTier.Medium) return 200;
            return 420;
        }

        public static ThumbnailQualityTier ParseQualityTier(string mode)
        {
            string norm = IngestSettings.NormalizeThumbnailQualityMode(mode);
            if (string.Equals(norm, "low", StringComparison.Ordinal)) return ThumbnailQualityTier.Low;
            if (string.Equals(norm, "medium", StringComparison.Ordinal)) return ThumbnailQualityTier.Medium;
            return ThumbnailQualityTier.High;
        }
        private const int TrimDiskCacheTarget = 1500;
        private const int PruneWriteBatchThreshold = 50;
        private const double PruneMinIntervalSeconds = 30.0;
        private static int _writesSinceLastPrune = 0;
        private static DateTime _lastPruneUtc = DateTime.MinValue;

        private static readonly HashSet<string> DirectImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff"
        };

        private static readonly HashSet<string> WicExtendedImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".hif", ".heif", ".heic"
        };

        private static readonly HashSet<string> NefExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".nef", ".nefx"
        };

        private static readonly HashSet<string> QtVideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".nev", ".mov", ".mp4", ".m4v", ".r3d"
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int cx;
            public int cy;
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        public static bool CanUseFastLane(MediaItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.SourcePath)) return false;
            string ext = Path.GetExtension(item.SourcePath) ?? "";
            if (NefExts.Contains(ext) || DirectImageExts.Contains(ext) || WicExtendedImageExts.Contains(ext))
                return true;
            if (string.Equals(ext, ".nev", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(ext, ".mov", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ext, ".m4v", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ext, ".r3d", StringComparison.OrdinalIgnoreCase))
            {
                // Always check fast disk cache or QuickTime NCDT header first; shell extraction falls back to STA lane.
                return true;
            }
            return false;
        }

        public static string GetThumbCacheDirectory()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string baseDir = !string.IsNullOrEmpty(local)
                ? Path.Combine(local, "Pudding", "ThumbCache")
                : Path.Combine(Path.GetTempPath(), "Pudding", "ThumbCache");
            try
            {
                if (!Directory.Exists(baseDir))
                    Directory.CreateDirectory(baseDir);
            }
            catch { }
            return baseDir;
        }

        private static string ComputeFnv128Hex(string text)
        {
            byte[] data = Encoding.UTF8.GetBytes(text ?? "");
            ulong h1 = 14695981039346656037UL;
            ulong h2 = 1099511628211UL ^ 0x9E3779B97F4A7C15UL;
            for (int i = 0; i < data.Length; i++)
            {
                h1 ^= data[i];
                h1 *= 1099511628211UL;
                h2 ^= (ulong)(data[i] + (i & 0xFF));
                h2 *= 1099511628211UL;
            }
            return h1.ToString("x16", CultureInfo.InvariantCulture) + h2.ToString("x16", CultureInfo.InvariantCulture);
        }

        public static string GetCacheFilePath(string sourcePath, string variant)
        {
            if (string.IsNullOrEmpty(sourcePath)) return null;
            try
            {
                FileInfo fi = new FileInfo(sourcePath);
                long size = fi.Exists ? fi.Length : 0;
                long ticks = fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0;
                string rawKey = string.Format("{0}|{1}|{2}|{3}",
                    sourcePath.ToLowerInvariant(), size, ticks, variant ?? "thumb_v1");
                return Path.Combine(GetThumbCacheDirectory(), ComputeFnv128Hex(rawKey) + ".jpg");
            }
            catch
            {
                return null;
            }
        }

        public static byte[] TryLoadCachedBytes(string sourcePath, string variant)
        {
            string cachePath = GetCacheFilePath(sourcePath, variant);
            if (string.IsNullOrEmpty(cachePath) || !File.Exists(cachePath)) return null;
            try
            {
                byte[] data = File.ReadAllBytes(cachePath);
                if (data.Length >= 16 && data[0] == 0xFF && data[1] == 0xD8)
                    return data;
            }
            catch { }
            return null;
        }

        public static void SaveCachedBytes(string sourcePath, string variant, byte[] jpegBytes)
        {
            if (jpegBytes == null || jpegBytes.Length < 16) return;
            string cachePath = GetCacheFilePath(sourcePath, variant);
            if (string.IsNullOrEmpty(cachePath)) return;
            try
            {
                File.WriteAllBytes(cachePath, jpegBytes);
                int writes = Interlocked.Increment(ref _writesSinceLastPrune);
                if (writes >= PruneWriteBatchThreshold)
                    PruneCacheIfNeeded(false);
            }
            catch { }
        }

        public static void GetCacheStats(out int fileCount, out long totalBytes)
        {
            GetCacheStatsForDirectory(GetThumbCacheDirectory(), out fileCount, out totalBytes);
        }

        public static void GetCacheStatsForDirectory(string dir, out int fileCount, out long totalBytes)
        {
            fileCount = 0;
            totalBytes = 0;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            lock (CachePruneLock)
            {
                try
                {
                    DirectoryInfo di = new DirectoryInfo(dir);
                    FileInfo[] files = di.GetFiles("*.jpg");
                    fileCount = files.Length;
                    for (int i = 0; i < files.Length; i++)
                    {
                        try { totalBytes += files[i].Length; } catch { }
                    }
                }
                catch { }
            }
        }

        public static int ClearDiskCache(out long freedBytes)
        {
            return ClearDiskCacheDirectory(GetThumbCacheDirectory(), out freedBytes);
        }

        public static int ClearDiskCacheDirectory(string dir, out long freedBytes)
        {
            freedBytes = 0;
            int deleted = 0;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
            lock (CachePruneLock)
            {
                try
                {
                    DirectoryInfo di = new DirectoryInfo(dir);
                    FileInfo[] files = di.GetFiles("*.jpg");
                    for (int i = 0; i < files.Length; i++)
                    {
                        try
                        {
                            long len = files[i].Length;
                            files[i].Delete();
                            deleted++;
                            freedBytes += len;
                        }
                        catch { }
                    }
                    Interlocked.Exchange(ref _writesSinceLastPrune, 0);
                    _lastPruneUtc = DateTime.UtcNow;
                }
                catch { }
            }
            return deleted;
        }

        public static int PruneCacheDirectory(string dir, int maxFiles, int targetFiles)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
            int deleted = 0;
            lock (CachePruneLock)
            {
                try
                {
                    DirectoryInfo di = new DirectoryInfo(dir);
                    FileInfo[] files = di.GetFiles("*.jpg");
                    if (files.Length <= maxFiles) return 0;

                    Array.Sort(files, delegate(FileInfo a, FileInfo b)
                    {
                        return a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc);
                    });
                    int toDelete = files.Length - Math.Max(0, targetFiles);
                    for (int i = 0; i < toDelete && i < files.Length; i++)
                    {
                        try
                        {
                            files[i].Delete();
                            deleted++;
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return deleted;
        }

        private static void PruneCacheIfNeeded(bool force)
        {
            lock (CachePruneLock)
            {
                DateTime now = DateTime.UtcNow;
                int pending = Volatile.Read(ref _writesSinceLastPrune);
                if (!force && pending < PruneWriteBatchThreshold * 4 &&
                    _lastPruneUtc != DateTime.MinValue &&
                    (now - _lastPruneUtc).TotalSeconds < PruneMinIntervalSeconds)
                {
                    return;
                }
                Interlocked.Exchange(ref _writesSinceLastPrune, 0);
                _lastPruneUtc = now;
            }
            PruneCacheDirectory(GetThumbCacheDirectory(), MaxDiskCacheFiles, TrimDiskCacheTarget);
        }

        /// <summary>
        /// Fast lane extraction without blocking on COM/Shell handlers.
        /// If NeedsShellFallback is signaled (out param), caller dispatches to STA Shell lane.
        /// </summary>
        public static ThumbnailResult ExtractFastThumbnail(MediaItem item, int maxDecodeWidth, out bool needsShellFallback)
        {
            return ExtractFastThumbnail(item, maxDecodeWidth, ThumbnailQualityTier.High, out needsShellFallback);
        }

        public static ThumbnailResult ExtractFastThumbnail(MediaItem item, int maxDecodeWidth, bool ecoMode, out bool needsShellFallback)
        {
            return ExtractFastThumbnail(item, maxDecodeWidth, ecoMode ? ThumbnailQualityTier.Medium : ThumbnailQualityTier.High, out needsShellFallback);
        }

        public static ThumbnailResult ExtractFastThumbnail(MediaItem item, int maxDecodeWidth, ThumbnailQualityTier qualityTier, out bool needsShellFallback)
        {
            needsShellFallback = false;
            ThumbnailResult res = new ThumbnailResult();
            if (item == null || string.IsNullOrEmpty(item.SourcePath) || !File.Exists(item.SourcePath))
                return res;

            string path = item.SourcePath;
            string ext = Path.GetExtension(path) ?? "";
            int defaultEdge = qualityTier == ThumbnailQualityTier.Low ? 128 : (qualityTier == ThumbnailQualityTier.Medium ? 200 : 420);
            int width = maxDecodeWidth > 0 ? maxDecodeWidth : defaultEdge;
            string cacheVariant = qualityTier == ThumbnailQualityTier.Low
                ? DiskThumbLowVariant
                : (qualityTier == ThumbnailQualityTier.Medium ? DiskThumbMediumVariant : DiskThumbVariant);
            int cacheJpegQuality = qualityTier == ThumbnailQualityTier.Low ? 62 : (qualityTier == ThumbnailQualityTier.Medium ? 75 : 90);
            string tierSuffix = qualityTier == ThumbnailQualityTier.Low
                ? " (低画质)"
                : (qualityTier == ThumbnailQualityTier.Medium ? " (中画质)" : "");

            // 1. Check disk cache first (downward reuse: Low/Medium can reuse higher-tier cache in memory without touching card!)
            byte[] cached = TryLoadCachedBytes(path, cacheVariant);
            if (cached == null && qualityTier == ThumbnailQualityTier.Low)
                cached = TryLoadCachedBytes(path, DiskThumbMediumVariant);
            if (cached == null && qualityTier != ThumbnailQualityTier.High)
                cached = TryLoadCachedBytes(path, DiskThumbVariant);
            if (cached != null)
            {
                BitmapSource bmp = DecodeFrozenBitmap(cached, width, 1);
                if (bmp != null)
                {
                    res.Success = true;
                    res.Bitmap = bmp;
                    res.JpegBytes = cached;
                    res.SourceLabel = "本地缓存" + tierSuffix;
                    return res;
                }
            }

            // 2. Nikon NEF / NEFX embedded preview (SDR JPEG or HDR/HLG 10-bit HEVC Annex-B)
            if (NefExts.Contains(ext))
            {
                int orient;
                string tag;
                EmbeddedPreviewFormat fmt;
                int embW, embH, embBitDepth;
                bool embIsHlg;
                byte[] emb = TryExtractNefEmbeddedPreview(
                    path, false, qualityTier,
                    out orient, out tag, out fmt, out embW, out embH, out embBitDepth, out embIsHlg);
                if (emb != null)
                {
                    BitmapSource bmp = null;
                    byte[] normalized = null;
                    if (fmt == EmbeddedPreviewFormat.HevcAnnexB)
                    {
                        bmp = DecodeHevcAnnexBPreview(emb, embW, embH, embBitDepth, embIsHlg, width, orient);
                        if (bmp != null)
                            normalized = EncodeBitmapToJpegBytes(bmp, cacheJpegQuality);
                    }
                    else
                    {
                        bmp = DecodeAndNormalizeThumbnail(emb, width, orient, cacheJpegQuality, true, out normalized);
                    }

                    if (bmp != null)
                    {
                        SaveCachedBytes(path, cacheVariant, normalized ?? emb);
                        res.Success = true;
                        res.Bitmap = bmp;
                        res.JpegBytes = normalized ?? emb;
                        string prefix = fmt == EmbeddedPreviewFormat.HevcAnnexB
                            ? "NEF HDR 嵌图 ("
                            : (qualityTier == ThumbnailQualityTier.High ? "NEF 机内嵌图 (" : "NEF 轻量嵌图 (");
                        res.SourceLabel = prefix + tag + ")" + tierSuffix;
                        return res;
                    }
                }
                needsShellFallback = true;
                return res;
            }

            // 3. Direct standard image (JPG/PNG/BMP/TIF)
            if (DirectImageExts.Contains(ext))
            {
                // In Medium / Low mode, try tiny EXIF IFD1 thumbnail from the first 64 KB first to avoid reading huge JPGs off slow cards
                if (qualityTier != ThumbnailQualityTier.High &&
                    (string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase)))
                {
                    int exifOrient;
                    int minExifBytes = qualityTier == ThumbnailQualityTier.Low ? 1024 : 4096;
                    byte[] exifThumb = TryExtractJpegExifThumbnail(path, minExifBytes, out exifOrient);
                    if (exifThumb != null)
                    {
                        byte[] normalizedExif;
                        BitmapSource bmpExif = DecodeAndNormalizeThumbnail(exifThumb, width, exifOrient, cacheJpegQuality, out normalizedExif);
                        if (bmpExif != null)
                        {
                            SaveCachedBytes(path, cacheVariant, normalizedExif ?? exifThumb);
                            res.Success = true;
                            res.Bitmap = bmpExif;
                            res.JpegBytes = normalizedExif ?? exifThumb;
                            res.SourceLabel = "JPG 轻量嵌图 (EXIF)" + tierSuffix;
                            return res;
                        }
                    }
                }

                byte[] normalized;
                BitmapSource bmp = TryDecodeWicFile(path, width, 0, cacheJpegQuality, out normalized);
                if (bmp != null)
                {
                    if (normalized != null) SaveCachedBytes(path, cacheVariant, normalized);
                    res.Success = true;
                    res.Bitmap = bmp;
                    res.JpegBytes = normalized;
                    res.SourceLabel = "图像直解" + tierSuffix;
                    return res;
                }
                return res;
            }

            // 4. QuickTime / Nikon N-RAW (.NEV, .MOV, .MP4, or .R3D renamed from NEV)
            if (QtVideoExts.Contains(ext))
            {
                if (IsQuickTimeMagic(path))
                {
                    string qtTag;
                    byte[] qtEmb = TryExtractQuickTimePreviewJpeg(path, false, out qtTag);
                    if (qtEmb != null)
                    {
                        int qtRot = item.RotationDegrees != 0
                            ? item.RotationDegrees
                            : MediaMetadataParser.ReadQuickTimeVideoRotation(path);
                        int qtOrient = ResolveQuickTimePreviewOrientation(qtEmb, qtRot);
                        byte[] normalized;
                        BitmapSource bmp = DecodeAndNormalizeThumbnail(qtEmb, width, qtOrient, cacheJpegQuality, out normalized);
                        if (bmp != null)
                        {
                            SaveCachedBytes(path, cacheVariant, normalized ?? qtEmb);
                            res.Success = true;
                            res.Bitmap = bmp;
                            res.JpegBytes = normalized ?? qtEmb;
                            res.SourceLabel = "机内预览 (" + qtTag + ")" + tierSuffix;
                            return res;
                        }
                    }
                }

                // Check matching Proxy MP4 if this is a main RAW video file (supports cross-folder / cross-card paired proxy)
                string proxyMp4 = (!string.IsNullOrEmpty(item.PairedProxyPath) && File.Exists(item.PairedProxyPath))
                    ? item.PairedProxyPath
                    : FindMatchingProxyMp4(path);
                if (!string.IsNullOrEmpty(proxyMp4))
                {
                    string pTag;
                    byte[] pEmb = TryExtractQuickTimePreviewJpeg(proxyMp4, false, out pTag);
                    if (pEmb != null)
                    {
                        int pRot = item.RotationDegrees != 0
                            ? item.RotationDegrees
                            : MediaMetadataParser.ReadQuickTimeVideoRotation(proxyMp4);
                        int pOrient = ResolveQuickTimePreviewOrientation(pEmb, pRot);
                        byte[] normalized;
                        BitmapSource bmp = DecodeAndNormalizeThumbnail(pEmb, width, pOrient, cacheJpegQuality, out normalized);
                        if (bmp != null)
                        {
                            SaveCachedBytes(path, cacheVariant, normalized ?? pEmb);
                            res.Success = true;
                            res.Bitmap = bmp;
                            res.JpegBytes = normalized ?? pEmb;
                            res.SourceLabel = "代理预览 (" + pTag + ")" + tierSuffix;
                            return res;
                        }
                    }
                }

                needsShellFallback = true;
                return res;
            }

            // 5. HIF/HEIC (Try WIC first with automatic HLG/PQ HDR->SDR tone mapping, then Shell fallback)
            if (WicExtendedImageExts.Contains(ext))
            {
                byte[] normalized;
                bool wasHdrToneMapped;
                BitmapSource bmp = TryDecodeWicFile(path, width, 0, cacheJpegQuality, out normalized, out wasHdrToneMapped);
                if (bmp != null)
                {
                    if (normalized != null) SaveCachedBytes(path, cacheVariant, normalized);
                    res.Success = true;
                    res.Bitmap = bmp;
                    res.JpegBytes = normalized;
                    res.SourceLabel = (wasHdrToneMapped ? "HEIF HDR 直解" : "HEIF 直解") + tierSuffix;
                    return res;
                }
                needsShellFallback = true;
                return res;
            }

            return res;
        }

        /// <summary>
        /// Must be called from an STA thread (used for Windows Media Foundation / HEIF / RED Shell thumbnail handlers).
        /// </summary>
        public static ThumbnailResult ExtractShellThumbnailSta(MediaItem item, int targetLongEdge)
        {
            return ExtractShellThumbnailSta(item, targetLongEdge, ThumbnailQualityTier.High);
        }

        public static ThumbnailResult ExtractShellThumbnailSta(MediaItem item, int targetLongEdge, bool ecoMode)
        {
            return ExtractShellThumbnailSta(item, targetLongEdge, ecoMode ? ThumbnailQualityTier.Medium : ThumbnailQualityTier.High);
        }

        public static ThumbnailResult ExtractShellThumbnailSta(MediaItem item, int targetLongEdge, ThumbnailQualityTier qualityTier)
        {
            ThumbnailResult res = new ThumbnailResult();
            if (item == null || string.IsNullOrEmpty(item.SourcePath) || !File.Exists(item.SourcePath))
                return res;

            string path = item.SourcePath;
            int defaultEdge = qualityTier == ThumbnailQualityTier.Low ? 128 : (qualityTier == ThumbnailQualityTier.Medium ? 200 : 420);
            int edge = targetLongEdge > 0 ? targetLongEdge : defaultEdge;
            string cacheVariant = qualityTier == ThumbnailQualityTier.Low
                ? DiskThumbLowVariant
                : (qualityTier == ThumbnailQualityTier.Medium ? DiskThumbMediumVariant : DiskThumbVariant);
            int cacheJpegQuality = qualityTier == ThumbnailQualityTier.Low ? 62 : (qualityTier == ThumbnailQualityTier.Medium ? 75 : 90);
            string tierSuffix = qualityTier == ThumbnailQualityTier.Low
                ? " (低画质)"
                : (qualityTier == ThumbnailQualityTier.Medium ? " (中画质)" : "");

            // Use a square bounding box so vertical/portrait videos & photos get the same pixel clarity as landscape
            BitmapSource bmp = TryGetShellBitmapSta(path, edge, edge);
            string label = "系统媒体帧" + tierSuffix;

            if (bmp == null && QtVideoExts.Contains(Path.GetExtension(path) ?? ""))
            {
                string proxyMp4 = (!string.IsNullOrEmpty(item.PairedProxyPath) && File.Exists(item.PairedProxyPath))
                    ? item.PairedProxyPath
                    : FindMatchingProxyMp4(path);
                if (!string.IsNullOrEmpty(proxyMp4))
                {
                    bmp = TryGetShellBitmapSta(proxyMp4, edge, edge);
                    if (bmp != null) label = "代理视频帧" + tierSuffix;
                }
            }

            if (bmp == null && NefExts.Contains(Path.GetExtension(path) ?? ""))
            {
                // Ultimate fallback for barebones systems lacking both HEVC & Raw Image Extensions:
                // decode tiny IFD0 JPEG with automatic letterbox black-bar cropping.
                int fbOrient;
                string fbTag;
                byte[] fbJpg = TryExtractNefEmbeddedJpeg(path, false, ThumbnailQualityTier.Low, out fbOrient, out fbTag);
                if (fbJpg != null)
                {
                    byte[] unusedNorm;
                    bmp = DecodeAndNormalizeThumbnail(fbJpg, edge, fbOrient, cacheJpegQuality, true, out unusedNorm);
                    if (bmp != null)
                        label = "NEF 基础嵌图 (" + fbTag + ")" + tierSuffix;
                }
            }

            if (bmp != null)
            {
                byte[] jpegBytes = EncodeBitmapToJpegBytes(bmp, cacheJpegQuality);
                if (jpegBytes != null)
                    SaveCachedBytes(path, cacheVariant, jpegBytes);

                res.Success = true;
                res.Bitmap = bmp;
                res.JpegBytes = jpegBytes;
                res.SourceLabel = label;
            }
            return res;
        }

        public static ThumbnailResult ExtractHighResPreview(MediaItem item)
        {
            ThumbnailResult res = new ThumbnailResult();
            if (item == null || string.IsNullOrEmpty(item.SourcePath) || !File.Exists(item.SourcePath))
                return res;

            string path = item.SourcePath;
            string ext = Path.GetExtension(path) ?? "";
            const int HighResLongEdge = 1600;

            if (NefExts.Contains(ext))
            {
                int orient;
                string tag;
                EmbeddedPreviewFormat fmt;
                int embW, embH, embBitDepth;
                bool embIsHlg;
                byte[] emb = TryExtractNefEmbeddedPreview(
                    path, true, ThumbnailQualityTier.High,
                    out orient, out tag, out fmt, out embW, out embH, out embBitDepth, out embIsHlg);
                if (emb != null)
                {
                    BitmapSource bmp = null;
                    if (fmt == EmbeddedPreviewFormat.HevcAnnexB)
                    {
                        bmp = DecodeHevcAnnexBPreview(emb, embW, embH, embBitDepth, embIsHlg, HighResLongEdge, orient);
                    }
                    else
                    {
                        bmp = DecodeFrozenBitmap(emb, HighResLongEdge, orient, true);
                    }
                    if (bmp != null)
                    {
                        res.Success = true;
                        res.Bitmap = bmp;
                        res.JpegBytes = fmt == EmbeddedPreviewFormat.Jpeg ? emb : null;
                        res.SourceLabel = (fmt == EmbeddedPreviewFormat.HevcAnnexB ? "NEF HDR 高清嵌图 (" : "NEF 高清嵌图 (") + tag + ")";
                        return res;
                    }
                }
            }
            else if (DirectImageExts.Contains(ext) || WicExtendedImageExts.Contains(ext))
            {
                byte[] unused;
                bool wasHdrToneMapped;
                BitmapSource bmp = TryDecodeWicFile(path, HighResLongEdge, 0, 90, out unused, out wasHdrToneMapped);
                if (bmp != null)
                {
                    res.Success = true;
                    res.Bitmap = bmp;
                    res.SourceLabel = wasHdrToneMapped ? "原图 HDR 高清解码" : "原图高清解码";
                    return res;
                }
            }
            else if (QtVideoExts.Contains(ext))
            {
                if (IsQuickTimeMagic(path))
                {
                    string qtTag;
                    byte[] emb = TryExtractQuickTimePreviewJpeg(path, true, out qtTag);
                    if (emb != null)
                    {
                        int qtRot = item.RotationDegrees != 0
                            ? item.RotationDegrees
                            : MediaMetadataParser.ReadQuickTimeVideoRotation(path);
                        int qtOrient = ResolveQuickTimePreviewOrientation(emb, qtRot);
                        BitmapSource bmp = DecodeFrozenBitmap(emb, HighResLongEdge, qtOrient);
                        if (bmp != null)
                        {
                            res.Success = true;
                            res.Bitmap = bmp;
                            res.JpegBytes = emb;
                            res.SourceLabel = string.Equals(qtTag, "NCVW", StringComparison.OrdinalIgnoreCase)
                                ? "机内 1080p 预览 (NCVW)"
                                : "机内预览 (" + qtTag + ")";
                            return res;
                        }
                    }
                }

                string proxyMp4 = (!string.IsNullOrEmpty(item.PairedProxyPath) && File.Exists(item.PairedProxyPath))
                    ? item.PairedProxyPath
                    : FindMatchingProxyMp4(path);
                if (!string.IsNullOrEmpty(proxyMp4))
                {
                    string pTag;
                    byte[] emb = TryExtractQuickTimePreviewJpeg(proxyMp4, true, out pTag);
                    if (emb != null)
                    {
                        int pRot = item.RotationDegrees != 0
                            ? item.RotationDegrees
                            : MediaMetadataParser.ReadQuickTimeVideoRotation(proxyMp4);
                        int pOrient = ResolveQuickTimePreviewOrientation(emb, pRot);
                        BitmapSource bmp = DecodeFrozenBitmap(emb, HighResLongEdge, pOrient);
                        if (bmp != null)
                        {
                            res.Success = true;
                            res.Bitmap = bmp;
                            res.JpegBytes = emb;
                            res.SourceLabel = "代理片高清嵌图 (" + pTag + ")";
                            return res;
                        }
                    }
                }

            }

            // Ensure Windows Shell COM extraction executes in STA even when called from Task.Run.
            // Use square 1080x1080 box so portrait videos preserve full vertical detail.
            BitmapSource shellBmp = RunShellBitmapOnStaThread(path, 1080, 1080);
            if (shellBmp != null)
            {
                res.Success = true;
                res.Bitmap = shellBmp;
                res.SourceLabel = "系统高清媒体帧";
                return res;
            }

            if (NefExts.Contains(ext))
            {
                int fbOrient;
                string fbTag;
                byte[] fbJpg = TryExtractNefEmbeddedJpeg(path, true, ThumbnailQualityTier.High, out fbOrient, out fbTag);
                if (fbJpg != null)
                {
                    BitmapSource fbBmp = DecodeFrozenBitmap(fbJpg, HighResLongEdge, fbOrient, true);
                    if (fbBmp != null)
                    {
                        res.Success = true;
                        res.Bitmap = fbBmp;
                        res.JpegBytes = fbJpg;
                        res.SourceLabel = "NEF 基础嵌图 (" + fbTag + ")";
                        return res;
                    }
                }
            }

            if (QtVideoExts.Contains(ext))
            {
                string proxyPath = (!string.IsNullOrEmpty(item.PairedProxyPath) && File.Exists(item.PairedProxyPath))
                    ? item.PairedProxyPath
                    : FindMatchingProxyMp4(path);
                if (!string.IsNullOrEmpty(proxyPath))
                {
                    BitmapSource proxyBmp = RunShellBitmapOnStaThread(proxyPath, 1080, 1080);
                    if (proxyBmp != null)
                    {
                        res.Success = true;
                        res.Bitmap = proxyBmp;
                        res.SourceLabel = "代理视频高清帧";
                        return res;
                    }
                }
            }

            byte[] cached = TryLoadCachedBytes(path, DiskThumbVariant);
            if (cached != null)
            {
                BitmapSource bmp = DecodeFrozenBitmap(cached, 0, 1);
                if (bmp != null)
                {
                    res.Success = true;
                    res.Bitmap = bmp;
                    res.SourceLabel = "缓存缩略图";
                }
            }
            return res;
        }

        public static int ResolveQuickTimePreviewOrientation(byte[] jpegBytes, int tkhdRotationDegrees)
        {
            int rawW = 0;
            int rawH = 0;
            int embeddedExifOrient = 1;
            if (jpegBytes != null && jpegBytes.Length >= 16)
            {
                try
                {
                    using (MemoryStream ms = new MemoryStream(jpegBytes, false))
                    {
                        BitmapDecoder dec = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                        if (dec.Frames != null && dec.Frames.Count > 0)
                        {
                            BitmapFrame f = dec.Frames[0];
                            rawW = f.PixelWidth;
                            rawH = f.PixelHeight;
                            embeddedExifOrient = ReadOrientationFromFrame(f);
                        }
                    }
                }
                catch { }
            }

            // If embedded JPEG itself carries a non-default EXIF orientation tag, honor it without double-rotating.
            if (embeddedExifOrient >= 2 && embeddedExifOrient <= 8)
                return embeddedExifOrient;

            int normRot = ((tkhdRotationDegrees % 360) + 360) % 360;
            if (normRot == 90 || normRot == 270)
            {
                // Guard against double-rotation if the camera already baked portrait pixels into NCVW/NCM1.
                if (rawW > 0 && rawH > 0 && rawH > rawW)
                    return 1;
                return MediaMetadataParser.RotationDegreesToExifOrientation(normRot);
            }
            if (normRot == 180)
                return 3;

            return 1;
        }

        public static BitmapSource DecodeFrozenBitmap(byte[] imageBytes, int maxLongEdge, int exifOrientation)
        {
            return DecodeFrozenBitmap(imageBytes, maxLongEdge, exifOrientation, false);
        }

        public static BitmapSource DecodeFrozenBitmap(byte[] imageBytes, int maxLongEdge, int exifOrientation, bool cropLetterboxBars)
        {
            if (imageBytes == null || imageBytes.Length < 16) return null;
            try
            {
                using (MemoryStream ms = new MemoryStream(imageBytes, false))
                {
                    int targetDecodeWidth = 0;
                    int targetDecodeHeight = 0;
                    if (maxLongEdge > 0)
                    {
                        BitmapDecoder dec = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                        if (dec.Frames != null && dec.Frames.Count > 0)
                        {
                            int pw = dec.Frames[0].PixelWidth;
                            int ph = dec.Frames[0].PixelHeight;
                            if (ph > pw)
                            {
                                if (ph > maxLongEdge) targetDecodeHeight = maxLongEdge;
                            }
                            else
                            {
                                if (pw > maxLongEdge) targetDecodeWidth = maxLongEdge;
                            }
                        }
                        ms.Position = 0;
                    }

                    BitmapImage bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    if (targetDecodeWidth > 0)
                        bi.DecodePixelWidth = targetDecodeWidth;
                    else if (targetDecodeHeight > 0)
                        bi.DecodePixelHeight = targetDecodeHeight;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                    BitmapSource src = cropLetterboxBars ? CropLetterboxBlackBars(bi) : (BitmapSource)bi;
                    return ApplyOrientationTransform(src, exifOrientation);
                }
            }
            catch
            {
                return null;
            }
        }

        private static BitmapSource DecodeAndNormalizeThumbnail(byte[] rawBytes, int targetLongEdge, int exifOrientation, int jpegQuality, out byte[] normalizedJpeg)
        {
            return DecodeAndNormalizeThumbnail(rawBytes, targetLongEdge, exifOrientation, jpegQuality, false, out normalizedJpeg);
        }

        private static BitmapSource DecodeAndNormalizeThumbnail(byte[] rawBytes, int targetLongEdge, int exifOrientation, int jpegQuality, bool cropLetterboxBars, out byte[] normalizedJpeg)
        {
            normalizedJpeg = null;
            BitmapSource bmp = DecodeFrozenBitmap(rawBytes, targetLongEdge, exifOrientation, cropLetterboxBars);
            if (bmp != null)
                normalizedJpeg = EncodeBitmapToJpegBytes(bmp, jpegQuality > 40 ? jpegQuality : 85);
            return bmp;
        }

        // ============================================================
        // Nikon HDR/HLG NEF & Camera HLG/PQ HIF/HEIF -> BT.2100 Tone Map to sRGB
        // ============================================================
        private static readonly float[] HlgInvOetfTable = BuildHlgInvOetfTable();
        private static readonly float[] PqInvEotfTable = BuildPqInvEotfTable();
        private static readonly byte[] LinearToSrgbTable = BuildLinearToSrgbTable();

        private static float[] BuildHlgInvOetfTable()
        {
            float[] tbl = new float[256];
            const double a = 0.17883277;
            const double b = 1.0 - 4.0 * a;
            double c = 0.5 - a * Math.Log(4.0 * a);
            for (int i = 0; i < 256; i++)
            {
                double v = i / 255.0;
                double e = (v <= 0.5)
                    ? ((v * v) / 3.0)
                    : ((Math.Exp((v - c) / a) + b) / 12.0);
                tbl[i] = (float)e;
            }
            return tbl;
        }

        private static float[] BuildPqInvEotfTable()
        {
            // SMPTE ST 2084 PQ inverse EOTF (normalized to 1.0 == 10,000 nits)
            float[] tbl = new float[256];
            const double m1 = 2610.0 / 16384.0;
            const double m2 = 2523.0 / 4096.0 * 128.0;
            const double c1 = 3424.0 / 4096.0;
            const double c2 = 2413.0 / 4096.0 * 32.0;
            const double c3 = 2392.0 / 4096.0 * 32.0;
            for (int i = 0; i < 256; i++)
            {
                double v = i / 255.0;
                double vp = Math.Pow(v, 1.0 / m2);
                double num = Math.Max(0.0, vp - c1);
                double den = c2 - c3 * vp;
                double lin = den > 1e-9 ? Math.Pow(num / den, 1.0 / m1) : 1.0;
                tbl[i] = (float)lin;
            }
            return tbl;
        }

        private static byte[] BuildLinearToSrgbTable()
        {
            byte[] tbl = new byte[4097];
            for (int i = 0; i <= 4096; i++)
            {
                double x = i / 4096.0;
                double s = (x <= 0.0031308)
                    ? (12.92 * x)
                    : (1.055 * Math.Pow(x, 1.0 / 2.4) - 0.055);
                int v = (int)Math.Round(s * 255.0);
                if (v < 0) v = 0;
                else if (v > 255) v = 255;
                tbl[i] = (byte)v;
            }
            return tbl;
        }

        private static byte ToneMapLinearChannelToSrgb(float x, float knee)
        {
            if (x <= 0.0f) return 0;
            // Preserve linear SDR contrast up to knee and smoothly compress HDR specular highlights into [knee..1.0]
            if (x > knee)
            {
                float head = 1.0f - knee;
                float over = x - knee;
                x = knee + (head * over) / (over + head);
            }
            int idx = (int)(x * 4096.0f + 0.5f);
            if (idx < 0) idx = 0;
            else if (idx > 4096) idx = 4096;
            return LinearToSrgbTable[idx];
        }

        public static BitmapSource ApplyHlgToSrgbToneMap(BitmapSource src)
        {
            // Legacy/NEF HEVC default (limited-range decode path): gain=4.72, BT.2020->BT.709 primaries
            return ApplyHlgToSrgbToneMap(src, 4.72f, true, 0.75f);
        }

        public static BitmapSource ApplyHlgToSrgbToneMap(BitmapSource src, float linearGain, bool convertBt2020Primaries, float highlightKnee)
        {
            return ApplyHdrLutToSrgbToneMap(src, HlgInvOetfTable, linearGain, convertBt2020Primaries, highlightKnee);
        }

        public static BitmapSource ApplyPqToSrgbToneMap(BitmapSource src, bool convertBt2020Primaries)
        {
            // 203 nits SDR diffuse white reference on 10,000-nit PQ scale (~49.26x), gentle 42x exposure with smooth 0.72 knee
            return ApplyHdrLutToSrgbToneMap(src, PqInvEotfTable, 42.0f, convertBt2020Primaries, 0.72f);
        }

        private static BitmapSource ApplyHdrLutToSrgbToneMap(
            BitmapSource src,
            float[] invTransferTable,
            float linearGain,
            bool convertBt2020Primaries,
            float highlightKnee)
        {
            if (src == null || src.PixelWidth <= 0 || src.PixelHeight <= 0 || invTransferTable == null || invTransferTable.Length < 256)
                return src;
            try
            {
                BitmapSource bgra = src.Format == PixelFormats.Bgra32
                    ? src
                    : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                int w = bgra.PixelWidth;
                int h = bgra.PixelHeight;
                int stride = w * 4;
                byte[] px = new byte[stride * h];
                bgra.CopyPixels(px, stride, 0);

                float gain = linearGain > 0.01f ? linearGain : 4.72f;
                float knee = (highlightKnee > 0.3f && highlightKnee < 0.95f) ? highlightKnee : 0.75f;
                for (int i = 0; i < px.Length; i += 4)
                {
                    float eb = invTransferTable[px[i]] * gain;
                    float eg = invTransferTable[px[i + 1]] * gain;
                    float er = invTransferTable[px[i + 2]] * gain;

                    float sr, sg, sb;
                    if (convertBt2020Primaries)
                    {
                        // BT.2020 -> BT.709/sRGB linear primary matrix
                        sr =  1.6605f * er - 0.5876f * eg - 0.0728f * eb;
                        sg = -0.1246f * er + 1.1329f * eg - 0.0083f * eb;
                        sb = -0.0182f * er - 0.1006f * eg + 1.1187f * eb;
                    }
                    else
                    {
                        sr = er;
                        sg = eg;
                        sb = eb;
                    }

                    px[i]     = ToneMapLinearChannelToSrgb(sb, knee);
                    px[i + 1] = ToneMapLinearChannelToSrgb(sg, knee);
                    px[i + 2] = ToneMapLinearChannelToSrgb(sr, knee);
                    px[i + 3] = 255;
                }

                BitmapSource mapped = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
                mapped.Freeze();
                return mapped;
            }
            catch
            {
                return src;
            }
        }

        /// <summary>
        /// Walks an ISO-BMFF HEIF/HIF container strictly along top-level meta -> iprp -> ipco -> colr(nclx)
        /// (never scanning mdat payload) and patches HDR transfer characteristics (HLG=18 / PQ=16) + primaries
        /// in-memory to BT.709 (1/1) while preserving matrix_coefficients (e.g. BT.2020=9) and full_range_flag.
        /// This prevents Windows WIC's HEIF codec from hard-clipping HDR highlights to pure white, allowing
        /// Pudding's own BT.2100 linear tone mapper to produce camera-matched SDR previews without touching disk files.
        /// </summary>
        public static bool TryPatchHeifHdrNclxInMemory(
            byte[] fileBytes,
            out byte[] patchedBytes,
            out HeifHdrTransferKind detectedTransfer,
            out int detectedPrimaries,
            out int detectedMatrix)
        {
            patchedBytes = null;
            detectedTransfer = HeifHdrTransferKind.None;
            detectedPrimaries = 0;
            detectedMatrix = 0;

            if (fileBytes == null || fileBytes.Length < 32)
                return false;
            if (!IsIsoBmffFtypMagic(fileBytes, 0, fileBytes.Length))
                return false;

            List<int> colrOffsets = new List<int>();
            HeifHdrTransferKind foundTransfer = HeifHdrTransferKind.None;
            int foundPrimaries = 0;
            int foundMatrix = 0;

            CollectHdrColrOffsetsInMeta(fileBytes, fileBytes.Length, colrOffsets, ref foundTransfer, ref foundPrimaries, ref foundMatrix);
            if (colrOffsets.Count == 0 || foundTransfer == HeifHdrTransferKind.None)
                return false;

            byte[] clone = new byte[fileBytes.Length];
            Buffer.BlockCopy(fileBytes, 0, clone, 0, fileBytes.Length);
            for (int i = 0; i < colrOffsets.Count; i++)
            {
                int payloadOff = colrOffsets[i]; // points at 'n','c','l','x'
                if (payloadOff + 10 <= clone.Length)
                {
                    // Set colour_primaries = 1 (BT.709), transfer_characteristics = 1 (BT.709);
                    // intentionally preserve matrix_coefficients (payloadOff+8..9) and full_range_flag (payloadOff+10)
                    clone[payloadOff + 4] = 0;
                    clone[payloadOff + 5] = 1;
                    clone[payloadOff + 6] = 0;
                    clone[payloadOff + 7] = 1;
                }
            }

            patchedBytes = clone;
            detectedTransfer = foundTransfer;
            detectedPrimaries = foundPrimaries;
            detectedMatrix = foundMatrix;
            return true;
        }

        private static bool IsIsoBmffFtypMagic(byte[] buf, int off, int len)
        {
            if (buf == null || off + 12 > len) return false;
            return buf[off + 4] == (byte)'f' && buf[off + 5] == (byte)'t'
                && buf[off + 6] == (byte)'y' && buf[off + 7] == (byte)'p';
        }

        private static bool MatchFourCc(byte[] buf, int off, byte a, byte b, byte c, byte d)
        {
            return off + 4 <= buf.Length
                && buf[off] == a && buf[off + 1] == b
                && buf[off + 2] == c && buf[off + 3] == d;
        }

        private static bool TryReadIsoBoxHeader(byte[] buf, int pos, int containerEnd, out int headerLen, out int boxEnd)
        {
            headerLen = 0;
            boxEnd = pos;
            if (pos + 8 > containerEnd) return false;

            uint sz32 = ((uint)buf[pos] << 24) | ((uint)buf[pos + 1] << 16) | ((uint)buf[pos + 2] << 8) | buf[pos + 3];
            long sz;
            if (sz32 == 1u)
            {
                if (pos + 16 > containerEnd) return false;
                ulong hi = ((uint)buf[pos + 8] << 24) | ((uint)buf[pos + 9] << 16) | ((uint)buf[pos + 10] << 8) | buf[pos + 11];
                ulong lo = ((uint)buf[pos + 12] << 24) | ((uint)buf[pos + 13] << 16) | ((uint)buf[pos + 14] << 8) | buf[pos + 15];
                ulong sz64 = (hi << 32) | lo;
                if (sz64 < 16ul || sz64 > (ulong)(containerEnd - pos)) return false;
                headerLen = 16;
                sz = (long)sz64;
            }
            else if (sz32 == 0u)
            {
                headerLen = 8;
                sz = containerEnd - pos;
            }
            else
            {
                if (sz32 < 8u || sz32 > (uint)(containerEnd - pos)) return false;
                headerLen = 8;
                sz = sz32;
            }

            boxEnd = pos + (int)sz;
            return boxEnd > pos && boxEnd <= containerEnd;
        }

        private static void CollectHdrColrOffsetsInMeta(
            byte[] buf,
            int bufLen,
            List<int> colrNclxOffsets,
            ref HeifHdrTransferKind foundTransfer,
            ref int foundPrimaries,
            ref int foundMatrix)
        {
            int pos = 0;
            while (pos + 8 <= bufLen)
            {
                int hdrLen, boxEnd;
                if (!TryReadIsoBoxHeader(buf, pos, bufLen, out hdrLen, out boxEnd))
                    break;

                if (MatchFourCc(buf, pos + 4, (byte)'m', (byte)'e', (byte)'t', (byte)'a'))
                {
                    // 'meta' is a FullBox (4-byte version+flags after header)
                    int metaBodyStart = pos + hdrLen + 4;
                    if (metaBodyStart < boxEnd)
                        ScanMetaForIprp(buf, metaBodyStart, boxEnd, colrNclxOffsets, ref foundTransfer, ref foundPrimaries, ref foundMatrix);
                    break;
                }
                pos = boxEnd;
            }
        }

        private static void ScanMetaForIprp(
            byte[] buf,
            int start,
            int end,
            List<int> colrNclxOffsets,
            ref HeifHdrTransferKind foundTransfer,
            ref int foundPrimaries,
            ref int foundMatrix)
        {
            int pos = start;
            while (pos + 8 <= end)
            {
                int hdrLen, boxEnd;
                if (!TryReadIsoBoxHeader(buf, pos, end, out hdrLen, out boxEnd))
                    break;

                if (MatchFourCc(buf, pos + 4, (byte)'i', (byte)'p', (byte)'r', (byte)'p'))
                {
                    ScanIprpForIpco(buf, pos + hdrLen, boxEnd, colrNclxOffsets, ref foundTransfer, ref foundPrimaries, ref foundMatrix);
                }
                pos = boxEnd;
            }
        }

        private static void ScanIprpForIpco(
            byte[] buf,
            int start,
            int end,
            List<int> colrNclxOffsets,
            ref HeifHdrTransferKind foundTransfer,
            ref int foundPrimaries,
            ref int foundMatrix)
        {
            int pos = start;
            while (pos + 8 <= end)
            {
                int hdrLen, boxEnd;
                if (!TryReadIsoBoxHeader(buf, pos, end, out hdrLen, out boxEnd))
                    break;

                if (MatchFourCc(buf, pos + 4, (byte)'i', (byte)'p', (byte)'c', (byte)'o'))
                {
                    ScanIpcoForHdrColr(buf, pos + hdrLen, boxEnd, colrNclxOffsets, ref foundTransfer, ref foundPrimaries, ref foundMatrix);
                }
                pos = boxEnd;
            }
        }

        private static void ScanIpcoForHdrColr(
            byte[] buf,
            int start,
            int end,
            List<int> colrNclxOffsets,
            ref HeifHdrTransferKind foundTransfer,
            ref int foundPrimaries,
            ref int foundMatrix)
        {
            int pos = start;
            while (pos + 8 <= end)
            {
                int hdrLen, boxEnd;
                if (!TryReadIsoBoxHeader(buf, pos, end, out hdrLen, out boxEnd))
                    break;

                if (MatchFourCc(buf, pos + 4, (byte)'c', (byte)'o', (byte)'l', (byte)'r'))
                {
                    int payload = pos + hdrLen;
                    if (payload + 10 <= boxEnd && MatchFourCc(buf, payload, (byte)'n', (byte)'c', (byte)'l', (byte)'x'))
                    {
                        int primaries = ((int)buf[payload + 4] << 8) | buf[payload + 5];
                        int transfer = ((int)buf[payload + 6] << 8) | buf[payload + 7];
                        int matrix = ((int)buf[payload + 8] << 8) | buf[payload + 9];
                        if (transfer == 18 || transfer == 16)
                        {
                            colrNclxOffsets.Add(payload);
                            if (foundTransfer == HeifHdrTransferKind.None)
                            {
                                foundTransfer = (transfer == 18) ? HeifHdrTransferKind.Hlg : HeifHdrTransferKind.Pq;
                                foundPrimaries = primaries;
                                foundMatrix = matrix;
                            }
                        }
                    }
                }
                pos = boxEnd;
            }
        }

        private static bool StreamHeaderHasHdrHeifNclx(Stream fs)
        {
            if (fs == null || !fs.CanSeek || fs.Length < 32) return false;
            long origPos = fs.Position;
            try
            {
                fs.Position = 0;
                byte[] hdr = new byte[16];
                if (ReadStreamExact(fs, hdr, 12) < 12 || !IsIsoBmffFtypMagic(hdr, 0, 12))
                    return false;

                long fileLen = fs.Length;
                long pos = 0;
                int boxSteps = 0;
                while (pos + 8 <= fileLen && boxSteps++ < 64)
                {
                    fs.Position = pos;
                    int gotHdr = ReadStreamExact(fs, hdr, 8);
                    if (gotHdr < 8) break;

                    uint sz32 = ((uint)hdr[0] << 24) | ((uint)hdr[1] << 16) | ((uint)hdr[2] << 8) | hdr[3];
                    int hdrLen = 8;
                    long boxSize;
                    if (sz32 == 1u)
                    {
                        if (pos + 16 > fileLen || ReadStreamExact(fs, hdr, 8) < 8) break;
                        ulong hi = ((uint)hdr[0] << 24) | ((uint)hdr[1] << 16) | ((uint)hdr[2] << 8) | hdr[3];
                        ulong lo = ((uint)hdr[4] << 24) | ((uint)hdr[5] << 16) | ((uint)hdr[6] << 8) | hdr[7];
                        ulong sz64 = (hi << 32) | lo;
                        if (sz64 < 16ul || sz64 > (ulong)(fileLen - pos)) break;
                        hdrLen = 16;
                        boxSize = (long)sz64;
                    }
                    else if (sz32 == 0u)
                    {
                        boxSize = fileLen - pos;
                    }
                    else
                    {
                        if (sz32 < 8u || sz32 > (ulong)(fileLen - pos)) break;
                        boxSize = sz32;
                    }

                    // Check top-level 'meta' box (can appear at start or after mdat)
                    fs.Position = pos + 4;
                    byte[] fcc = new byte[4];
                    if (ReadStreamExact(fs, fcc, 4) == 4
                        && fcc[0] == (byte)'m' && fcc[1] == (byte)'e'
                        && fcc[2] == (byte)'t' && fcc[3] == (byte)'a')
                    {
                        if (boxSize <= hdrLen + 4 || boxSize > 8L * 1024L * 1024L)
                            return false;
                        fs.Position = pos + hdrLen + 4;
                        int bodyLen = (int)(boxSize - hdrLen - 4);
                        byte[] metaBody = new byte[bodyLen];
                        int got = ReadStreamExact(fs, metaBody, bodyLen);
                        if (got < bodyLen) return false;

                        List<int> offs = new List<int>();
                        HeifHdrTransferKind kind = HeifHdrTransferKind.None;
                        int prim = 0, mat = 0;
                        ScanMetaForIprp(metaBody, 0, got, offs, ref kind, ref prim, ref mat);
                        return offs.Count > 0 && kind != HeifHdrTransferKind.None;
                    }

                    pos += boxSize;
                }
                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                try { fs.Position = origPos; } catch { }
            }
        }

        private static int ReadStreamExact(Stream s, byte[] buf, int count)
        {
            int total = 0;
            while (total < count)
            {
                int r = s.Read(buf, total, count - total);
                if (r <= 0) break;
                total += r;
            }
            return total;
        }

        /// <summary>
        /// Strips symmetric pure-black 4:3 letterbox padding bars (e.g. Nikon 160x120 IFD0 thumbnail -> 160x106 3:2)
        /// while leaving normal photos and genuine dark/night scenes untouched.
        /// </summary>
        public static BitmapSource CropLetterboxBlackBars(BitmapSource src)
        {
            if (src == null) return null;
            int w = src.PixelWidth;
            int h = src.PixelHeight;
            if (w < 64 || h < 48 || w > 360 || h > 270) return src;
            double ratio = (double)w / (double)h;
            if (Math.Abs(ratio - (4.0 / 3.0)) > 0.03) return src;

            try
            {
                BitmapSource bgra = src.Format == PixelFormats.Bgra32
                    ? src
                    : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                int stride = w * 4;
                byte[] px = new byte[stride * h];
                bgra.CopyPixels(px, stride, 0);

                int maxScan = Math.Min(h / 5, 24);
                int topBlack = 0;
                for (int y = 0; y < maxScan; y++)
                {
                    if (IsPureBlackRow(px, y * stride, w)) topBlack++;
                    else break;
                }
                int bottomBlack = 0;
                for (int y = h - 1; y >= h - maxScan; y--)
                {
                    if (IsPureBlackRow(px, y * stride, w)) bottomBlack++;
                    else break;
                }

                // Require symmetric black bars (within 2 px tolerance) and meaningful bar height (>= 4 px)
                int crop = Math.Min(topBlack, bottomBlack);
                if (crop < 4 || Math.Abs(topBlack - bottomBlack) > 2)
                    return src;

                int newH = h - topBlack - bottomBlack;
                if (newH < h / 2) return src;

                // Confirm adjacent interior rows actually contain non-black image pixels (not an all-black frame)
                if (IsPureBlackRow(px, topBlack * stride, w) && IsPureBlackRow(px, (h - bottomBlack - 1) * stride, w))
                    return src;

                CroppedBitmap cropped = new CroppedBitmap(src, new Int32Rect(0, topBlack, w, newH));
                cropped.Freeze();
                return cropped;
            }
            catch
            {
                return src;
            }
        }

        private static bool IsPureBlackRow(byte[] bgraPixels, int rowOff, int width)
        {
            long sum = 0;
            int maxCh = 0;
            for (int x = 0; x < width; x++)
            {
                int o = rowOff + x * 4;
                int b = bgraPixels[o];
                int g = bgraPixels[o + 1];
                int r = bgraPixels[o + 2];
                sum += r + g + b;
                if (r > maxCh) maxCh = r;
                if (g > maxCh) maxCh = g;
                if (b > maxCh) maxCh = b;
            }
            double avg = (double)sum / (3.0 * width);
            return maxCh <= 14 && avg <= 2.5;
        }

        private static BitmapSource DecodeHevcAnnexBPreview(
            byte[] annexB,
            int width,
            int height,
            int bitDepth,
            bool isHlg,
            int maxLongEdge,
            int exifOrientation)
        {
            byte[] heic = WrapHevcAnnexBToHeic(annexB, width, height, bitDepth);
            if (heic == null) return null;

            BitmapSource raw = DecodeFrozenBitmap(heic, maxLongEdge, 1, false);
            if (raw == null) return null;

            BitmapSource toned = isHlg ? ApplyHlgToSrgbToneMap(raw) : raw;
            return ApplyOrientationTransform(toned, exifOrientation);
        }

        /// <summary>
        /// Wraps a raw Annex-B HEVC intra frame (VPS + SPS + PPS + IDR, as stored in Nikon HLG/HDR NEF SubIFDs)
        /// into a minimal standards-compliant in-memory HEIF (ISO/IEC 23008-12) container for Windows WIC decoding.
        /// </summary>
        public static byte[] WrapHevcAnnexBToHeic(byte[] annexB, int width, int height, int bitDepth)
        {
            if (annexB == null || annexB.Length < 32 || width <= 0 || height <= 0 || width > 16384 || height > 16384)
                return null;

            List<byte[]> vps = new List<byte[]>();
            List<byte[]> sps = new List<byte[]>();
            List<byte[]> pps = new List<byte[]>();
            List<byte[]> imgNalus = new List<byte[]>();

            List<int> scPos = new List<int>();
            List<int> scLen = new List<int>();
            int n = annexB.Length;
            for (int i = 0; i < n - 3; i++)
            {
                if (annexB[i] == 0 && annexB[i + 1] == 0)
                {
                    if (annexB[i + 2] == 1)
                    {
                        scPos.Add(i);
                        scLen.Add(3);
                        i += 2;
                    }
                    else if (i + 3 < n && annexB[i + 2] == 0 && annexB[i + 3] == 1)
                    {
                        scPos.Add(i);
                        scLen.Add(4);
                        i += 3;
                    }
                }
            }
            if (scPos.Count < 3 || scPos.Count > 128) return null;

            for (int k = 0; k < scPos.Count; k++)
            {
                int start = scPos[k] + scLen[k];
                int end = (k + 1 < scPos.Count) ? scPos[k + 1] : n;
                if (end - start < 2) continue;
                byte[] nalu = new byte[end - start];
                Buffer.BlockCopy(annexB, start, nalu, 0, nalu.Length);
                int nalType = (nalu[0] >> 1) & 0x3F;
                if (nalType == 32) vps.Add(nalu);
                else if (nalType == 33) sps.Add(nalu);
                else if (nalType == 34) pps.Add(nalu);
                else imgNalus.Add(nalu);
            }

            if (sps.Count == 0 || pps.Count == 0 || imgNalus.Count == 0)
                return null;

            // Remove HEVC emulation prevention bytes (00 00 03 -> 00 00) from SPS RBSP to read 12-byte profile_tier_level
            byte[] spsRbsp = RemoveHevcEmulationPrevention(sps[0], 2);
            if (spsRbsp == null || spsRbsp.Length < 13) return null;

            int bd = (bitDepth >= 8 && bitDepth <= 12) ? bitDepth : 10;
            byte bdMinus8 = (byte)((bd - 8) & 0x07);

            // Build hvcC (HEVCDecoderConfigurationRecord)
            byte[] hvccPayload;
            using (MemoryStream hms = new MemoryStream())
            {
                hms.WriteByte(1); // configurationVersion
                hms.Write(spsRbsp, 1, 12); // profile_tier_level (12 bytes)
                hms.WriteByte(0xF0);
                hms.WriteByte(0x00); // min_spatial_segmentation_idc = 0
                hms.WriteByte(0xFC); // parallelismType = 0
                hms.WriteByte(0xFD); // chromaFormat = 1 (4:2:0)
                hms.WriteByte((byte)(0xF8 | bdMinus8)); // bitDepthLumaMinus8
                hms.WriteByte((byte)(0xF8 | bdMinus8)); // bitDepthChromaMinus8
                hms.WriteByte(0x00);
                hms.WriteByte(0x00); // avgFrameRate = 0
                hms.WriteByte(0x0F); // constantFrameRate=0, numTemporalLayers=1, temporalIdNested=1, lengthSizeMinusOne=3 (4 bytes)

                int numArrays = (vps.Count > 0 ? 1 : 0) + 2;
                hms.WriteByte((byte)numArrays);
                if (vps.Count > 0) WriteHvccNaluArray(hms, 32, vps);
                WriteHvccNaluArray(hms, 33, sps);
                WriteHvccNaluArray(hms, 34, pps);
                hvccPayload = hms.ToArray();
            }

            // Build mdat payload (4-byte big-endian length-prefixed picture NALUs)
            byte[] mdatPayload;
            using (MemoryStream mms = new MemoryStream())
            {
                for (int i = 0; i < imgNalus.Count; i++)
                {
                    byte[] nu = imgNalus[i];
                    WriteBe32(mms, (uint)nu.Length);
                    mms.Write(nu, 0, nu.Length);
                }
                mdatPayload = mms.ToArray();
            }

            // ftyp: major=mif1, compatible=mif1 + heic
            byte[] ftypPayload = new byte[16];
            WriteAscii4(ftypPayload, 0, "mif1");
            WriteAscii4(ftypPayload, 8, "mif1");
            WriteAscii4(ftypPayload, 12, "heic");
            byte[] ftypBox = MakeIsoBox("ftyp", ftypPayload);

            // hdlr: handler_type='pict'
            byte[] hdlrPayload = new byte[21];
            WriteAscii4(hdlrPayload, 4, "pict");
            byte[] hdlrBox = MakeIsoFullBox("hdlr", 0, 0, hdlrPayload);

            // pitm: primary item_ID = 1
            byte[] pitmBox = MakeIsoFullBox("pitm", 0, 0, new byte[] { 0, 1 });

            // iinf -> infe (version 2, item_ID=1, item_type='hvc1')
            byte[] infePayload = new byte[9];
            infePayload[1] = 1;
            WriteAscii4(infePayload, 4, "hvc1");
            byte[] infeBox = MakeIsoFullBox("infe", 2, 0, infePayload);
            byte[] iinfPayload = new byte[2 + infeBox.Length];
            iinfPayload[1] = 1;
            Buffer.BlockCopy(infeBox, 0, iinfPayload, 2, infeBox.Length);
            byte[] iinfBox = MakeIsoFullBox("iinf", 0, 0, iinfPayload);

            // iprp -> ipco (1: ispe, 2: hvcC, 3: pixi) + ipma
            byte[] ispePayload = new byte[8];
            WriteBe32(ispePayload, 0, (uint)width);
            WriteBe32(ispePayload, 4, (uint)height);
            byte[] ispeBox = MakeIsoFullBox("ispe", 0, 0, ispePayload);
            byte[] hvccBox = MakeIsoBox("hvcC", hvccPayload);
            byte[] pixiBox = MakeIsoFullBox("pixi", 0, 0, new byte[] { 3, (byte)bd, (byte)bd, (byte)bd });
            byte[] ipcoBox = MakeIsoBox("ipco", ConcatBytes(ispeBox, hvccBox, pixiBox));

            // ipma: 1 entry -> item_ID=1, 3 associations: 1 (ispe), 0x82 (hvcC essential), 3 (pixi)
            byte[] ipmaPayload = new byte[] { 0, 0, 0, 1, 0, 1, 3, 1, 0x82, 3 };
            byte[] ipmaBox = MakeIsoFullBox("ipma", 0, 0, ipmaPayload);
            byte[] iprpBox = MakeIsoBox("iprp", ConcatBytes(ipcoBox, ipmaBox));

            // Compute exact mdat data offset using a same-length dummy iloc box
            byte[] metaPrefix = ConcatBytes(hdlrBox, pitmBox, iinfBox, iprpBox);
            byte[] dummyIloc = MakeHeicIlocBox(0, (uint)mdatPayload.Length);
            int metaTotalSize = 12 + metaPrefix.Length + dummyIloc.Length;
            uint mdatDataOffset = (uint)(ftypBox.Length + metaTotalSize + 8);
            byte[] realIloc = MakeHeicIlocBox(mdatDataOffset, (uint)mdatPayload.Length);

            byte[] metaBox = MakeIsoFullBox("meta", 0, 0, ConcatBytes(metaPrefix, realIloc));
            byte[] mdatBox = MakeIsoBox("mdat", mdatPayload);
            return ConcatBytes(ftypBox, metaBox, mdatBox);
        }

        private static byte[] RemoveHevcEmulationPrevention(byte[] nalu, int startOffset)
        {
            if (nalu == null || startOffset >= nalu.Length) return null;
            using (MemoryStream ms = new MemoryStream(nalu.Length - startOffset))
            {
                for (int i = startOffset; i < nalu.Length; i++)
                {
                    if (i + 2 < nalu.Length && nalu[i] == 0 && nalu[i + 1] == 0 && nalu[i + 2] == 3)
                    {
                        ms.WriteByte(0);
                        ms.WriteByte(0);
                        i += 2;
                    }
                    else
                    {
                        ms.WriteByte(nalu[i]);
                    }
                }
                return ms.ToArray();
            }
        }

        private static void WriteHvccNaluArray(MemoryStream ms, int nalType, List<byte[]> list)
        {
            ms.WriteByte((byte)(0x80 | (nalType & 0x3F))); // array_completeness=1
            WriteBe16(ms, (ushort)list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                byte[] n = list[i];
                WriteBe16(ms, (ushort)n.Length);
                ms.Write(n, 0, n.Length);
            }
        }

        private static byte[] MakeHeicIlocBox(uint dataOffset, uint dataLength)
        {
            byte[] pl = new byte[18];
            pl[0] = 0x44; // offset_size=4, length_size=4
            pl[1] = 0x00; // base_offset_size=0, reserved=0
            pl[3] = 1;    // item_count = 1
            pl[5] = 1;    // item_ID = 1
            pl[7] = 0;    // data_reference_index = 0
            pl[9] = 1;    // extent_count = 1
            WriteBe32(pl, 10, dataOffset);
            WriteBe32(pl, 14, dataLength);
            return MakeIsoFullBox("iloc", 0, 0, pl);
        }

        private static byte[] MakeIsoBox(string fourcc, byte[] payload)
        {
            int pLen = payload != null ? payload.Length : 0;
            byte[] buf = new byte[8 + pLen];
            WriteBe32(buf, 0, (uint)buf.Length);
            WriteAscii4(buf, 4, fourcc);
            if (pLen > 0) Buffer.BlockCopy(payload, 0, buf, 8, pLen);
            return buf;
        }

        private static byte[] MakeIsoFullBox(string fourcc, byte version, uint flags, byte[] payload)
        {
            int pLen = payload != null ? payload.Length : 0;
            byte[] full = new byte[4 + pLen];
            full[0] = version;
            full[1] = (byte)((flags >> 16) & 0xFF);
            full[2] = (byte)((flags >> 8) & 0xFF);
            full[3] = (byte)(flags & 0xFF);
            if (pLen > 0) Buffer.BlockCopy(payload, 0, full, 4, pLen);
            return MakeIsoBox(fourcc, full);
        }

        private static byte[] ConcatBytes(params byte[][] parts)
        {
            int total = 0;
            for (int i = 0; i < parts.Length; i++)
                if (parts[i] != null) total += parts[i].Length;
            byte[] res = new byte[total];
            int pos = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] != null && parts[i].Length > 0)
                {
                    Buffer.BlockCopy(parts[i], 0, res, pos, parts[i].Length);
                    pos += parts[i].Length;
                }
            }
            return res;
        }

        private static void WriteAscii4(byte[] buf, int off, string fourcc)
        {
            buf[off]     = (byte)fourcc[0];
            buf[off + 1] = (byte)fourcc[1];
            buf[off + 2] = (byte)fourcc[2];
            buf[off + 3] = (byte)fourcc[3];
        }

        private static void WriteBe16(MemoryStream ms, ushort v)
        {
            ms.WriteByte((byte)((v >> 8) & 0xFF));
            ms.WriteByte((byte)(v & 0xFF));
        }

        private static void WriteBe32(MemoryStream ms, uint v)
        {
            ms.WriteByte((byte)((v >> 24) & 0xFF));
            ms.WriteByte((byte)((v >> 16) & 0xFF));
            ms.WriteByte((byte)((v >> 8) & 0xFF));
            ms.WriteByte((byte)(v & 0xFF));
        }

        private static void WriteBe32(byte[] buf, int off, uint v)
        {
            buf[off]     = (byte)((v >> 24) & 0xFF);
            buf[off + 1] = (byte)((v >> 16) & 0xFF);
            buf[off + 2] = (byte)((v >> 8) & 0xFF);
            buf[off + 3] = (byte)(v & 0xFF);
        }

        private static BitmapSource TryDecodeWicFile(string path, int maxLongEdge, int explicitOrientation, out byte[] normalizedJpeg)
        {
            bool unusedHdr;
            return TryDecodeWicFile(path, maxLongEdge, explicitOrientation, 85, out normalizedJpeg, out unusedHdr);
        }

        private static BitmapSource TryDecodeWicFile(string path, int maxLongEdge, int explicitOrientation, int jpegQuality, out byte[] normalizedJpeg)
        {
            bool unusedHdr;
            return TryDecodeWicFile(path, maxLongEdge, explicitOrientation, jpegQuality, out normalizedJpeg, out unusedHdr);
        }

        private static BitmapSource TryDecodeWicFile(
            string path,
            int maxLongEdge,
            int explicitOrientation,
            int jpegQuality,
            out byte[] normalizedJpeg,
            out bool wasHdrToneMapped)
        {
            normalizedJpeg = null;
            wasHdrToneMapped = false;
            try
            {
                string ext = Path.GetExtension(path) ?? "";
                bool isHeifExt = WicExtendedImageExts.Contains(ext);

                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    Stream decodeStream = fs;
                    MemoryStream patchedMs = null;
                    HeifHdrTransferKind hdrKind = HeifHdrTransferKind.None;
                    int hdrPrimaries = 0;

                    try
                    {
                        // Guard against Windows WIC HEIF codec hard-clipping 10-bit HLG/PQ camera HIFs to blown-out white
                        if (isHeifExt && fs.Length >= 32 && fs.Length <= 64L * 1024L * 1024L && StreamHeaderHasHdrHeifNclx(fs))
                        {
                            fs.Position = 0;
                            byte[] rawAll = new byte[(int)fs.Length];
                            int got = 0;
                            while (got < rawAll.Length)
                            {
                                int r = fs.Read(rawAll, got, rawAll.Length - got);
                                if (r <= 0) break;
                                got += r;
                            }
                            if (got == rawAll.Length)
                            {
                                byte[] patched;
                                int hdrMatrix;
                                if (TryPatchHeifHdrNclxInMemory(rawAll, out patched, out hdrKind, out hdrPrimaries, out hdrMatrix) && patched != null)
                                {
                                    patchedMs = new MemoryStream(patched, false);
                                    decodeStream = patchedMs;
                                }
                            }
                        }

                        decodeStream.Position = 0;
                        BitmapDecoder dec = BitmapDecoder.Create(decodeStream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                        if (dec.Frames == null || dec.Frames.Count == 0) return null;
                        BitmapFrame frame = dec.Frames[0];

                        int orient = explicitOrientation > 0 ? explicitOrientation : ReadOrientationFromFrame(frame);

                        // Constrain by long edge so portrait & landscape photos decode to equal crispness
                        decodeStream.Position = 0;
                        BitmapImage bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                        if (maxLongEdge > 0)
                        {
                            if (frame.PixelHeight > frame.PixelWidth)
                            {
                                if (frame.PixelHeight > maxLongEdge)
                                    bi.DecodePixelHeight = maxLongEdge;
                            }
                            else
                            {
                                if (frame.PixelWidth > maxLongEdge)
                                    bi.DecodePixelWidth = maxLongEdge;
                            }
                        }
                        bi.StreamSource = decodeStream;
                        bi.EndInit();
                        bi.Freeze();

                        BitmapSource decoded = bi;
                        if (hdrKind == HeifHdrTransferKind.Hlg)
                        {
                            // Full-range camera HLG (Nikon/Sony HIF): 6.4x linear exposure + 0.72 knee matches SDR JPG without sky clipping
                            decoded = ApplyHlgToSrgbToneMap(bi, 6.4f, hdrPrimaries == 9, 0.72f);
                            wasHdrToneMapped = true;
                        }
                        else if (hdrKind == HeifHdrTransferKind.Pq)
                        {
                            decoded = ApplyPqToSrgbToneMap(bi, hdrPrimaries == 9);
                            wasHdrToneMapped = true;
                        }

                        BitmapSource oriented = ApplyOrientationTransform(decoded, orient);
                        if (maxLongEdge > 0 && maxLongEdge <= 512)
                            normalizedJpeg = EncodeBitmapToJpegBytes(oriented, jpegQuality > 40 ? jpegQuality : 85);
                        return oriented;
                    }
                    finally
                    {
                        if (patchedMs != null) patchedMs.Dispose();
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        private static int ReadOrientationFromFrame(BitmapFrame frame)
        {
            try
            {
                BitmapMetadata meta = frame != null ? frame.Metadata as BitmapMetadata : null;
                if (meta != null && meta.ContainsQuery("System.Photo.Orientation"))
                {
                    object val = meta.GetQuery("System.Photo.Orientation");
                    if (val != null)
                        return Convert.ToInt32(val, CultureInfo.InvariantCulture);
                }
            }
            catch { }
            return 1;
        }

        private static BitmapSource ApplyOrientationTransform(BitmapSource src, int exifOrientation)
        {
            if (src == null) return null;
            double angle = 0;
            bool flipX = false;
            switch (exifOrientation)
            {
                case 2: flipX = true; break;
                case 3: angle = 180; break;
                case 4: flipX = true; angle = 180; break;
                case 5: flipX = true; angle = 90; break;
                case 6: angle = 90; break;
                case 7: flipX = true; angle = 270; break;
                case 8: angle = 270; break;
                default: return src;
            }

            try
            {
                TransformGroup tg = new TransformGroup();
                if (flipX) tg.Children.Add(new ScaleTransform(-1, 1));
                if (Math.Abs(angle) > 0.1) tg.Children.Add(new RotateTransform(angle));
                TransformedBitmap tb = new TransformedBitmap(src, tg);
                tb.Freeze();
                return tb;
            }
            catch
            {
                return src;
            }
        }

        private static byte[] EncodeBitmapToJpegBytes(BitmapSource bmp, int quality)
        {
            if (bmp == null) return null;
            try
            {
                JpegBitmapEncoder enc = new JpegBitmapEncoder();
                enc.QualityLevel = quality;
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using (MemoryStream ms = new MemoryStream())
                {
                    enc.Save(ms);
                    return ms.ToArray();
                }
            }
            catch
            {
                return null;
            }
        }

        private static readonly SemaphoreSlim ShellStaConcurrency = new SemaphoreSlim(2, 2);

        private static BitmapSource RunShellBitmapOnStaThread(string path, int width, int height)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return TryGetShellBitmapSta(path, width, height);

            if (!ShellStaConcurrency.Wait(4000))
                return null;

            BitmapSource result = null;
            Thread t = new Thread(delegate()
            {
                try
                {
                    result = TryGetShellBitmapSta(path, width, height);
                }
                finally
                {
                    try { ShellStaConcurrency.Release(); } catch { }
                }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(4000);
            return result;
        }

        private static BitmapSource TryGetShellBitmapSta(string path, int width, int height)
        {
            IShellItemImageFactory factory = null;
            IntPtr hBitmap = IntPtr.Zero;
            try
            {
                Guid iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
                int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
                if (hr != 0 || factory == null) return null;

                SIZE sz = new SIZE();
                sz.cx = width;
                sz.cy = height;

                // SIIGBF_RESIZETOFIT (0x00) | SIIGBF_THUMBNAILONLY (0x08) -> bounded-size media thumbnail, never giant 4K HBITMAP
                const int flags = 0x08;
                hr = factory.GetImage(sz, flags, out hBitmap);
                if (hr != 0 || hBitmap == IntPtr.Zero)
                {
                    // Fallback with SIIGBF_BIGGERSIZEOK for handlers that refuse resize-to-fit
                    hr = factory.GetImage(sz, 0x01 | 0x08, out hBitmap);
                }
                if (hr != 0 || hBitmap == IntPtr.Zero) return null;

                BitmapSource bmp = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                if (bmp != null)
                {
                    int maxReqEdge = Math.Max(width, height);
                    int bmpLongEdge = Math.Max(bmp.PixelWidth, bmp.PixelHeight);
                    if (maxReqEdge > 0 && bmpLongEdge > maxReqEdge * 1.25)
                    {
                        double scale = (double)maxReqEdge / bmpLongEdge;
                        TransformedBitmap scaled = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));
                        scaled.Freeze();
                        bmp = scaled;
                    }
                    else
                    {
                        bmp.Freeze();
                    }
                }
                return bmp;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (hBitmap != IntPtr.Zero)
                {
                    try { DeleteObject(hBitmap); } catch { }
                }
                if (factory != null)
                {
                    try { Marshal.FinalReleaseComObject(factory); } catch { }
                }
            }
        }

        // ============================================================
        // Fast EXIF IFD1 Thumbnail Extractor for JPG Eco Mode (First 64 KB only)
        // ============================================================
        public static byte[] TryExtractJpegExifThumbnail(string filePath, out int orientation)
        {
            return TryExtractJpegExifThumbnail(filePath, 4096, out orientation);
        }

        public static byte[] TryExtractJpegExifThumbnail(string filePath, int minThumbBytes, out int orientation)
        {
            orientation = 1;
            int minBytes = minThumbBytes > 512 ? minThumbBytes : 1024;
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    int headLen = (int)Math.Min(fs.Length, 64L * 1024L);
                    if (headLen < 32) return null;
                    byte[] buf = ReadExactlyAt(fs, 0, headLen);
                    if (buf.Length < 32 || buf[0] != 0xFF || buf[1] != 0xD8) return null;

                    int pos = 2;
                    while (pos + 4 < buf.Length)
                    {
                        if (buf[pos] != 0xFF) break;
                        byte marker = buf[pos + 1];
                        if (marker == 0xDA || marker == 0xD9) break; // SOS / EOI
                        int segLen = (buf[pos + 2] << 8) | buf[pos + 3];
                        if (segLen < 2) break;
                        int segDataStart = pos + 4;
                        int segEnd = pos + 2 + segLen;

                        if (marker == 0xE1 && segDataStart + 14 < buf.Length &&
                            buf[segDataStart] == (byte)'E' && buf[segDataStart + 1] == (byte)'x' &&
                            buf[segDataStart + 2] == (byte)'i' && buf[segDataStart + 3] == (byte)'f' &&
                            buf[segDataStart + 4] == 0 && buf[segDataStart + 5] == 0)
                        {
                            int tiffBase = segDataStart + 6;
                            bool le;
                            if (buf[tiffBase] == (byte)'I' && buf[tiffBase + 1] == (byte)'I') le = true;
                            else if (buf[tiffBase] == (byte)'M' && buf[tiffBase + 1] == (byte)'M') le = false;
                            else return null;

                            if (ReadU16(buf, tiffBase + 2, le) != 42) return null;
                            uint ifd0Rel = ReadU32(buf, tiffBase + 4, le);
                            uint ifd1Rel;
                            Dictionary<ushort, TiffEntry> ifd0 = ParseIfd(buf, le, tiffBase + (long)ifd0Rel, tiffBase, out ifd1Rel);
                            TiffEntry tOrient;
                            if (ifd0.TryGetValue(0x0112, out tOrient) && tOrient.RawBytes.Length >= 2)
                                orientation = ReadU16(tOrient.RawBytes, 0, le);

                            if (ifd1Rel > 0)
                            {
                                uint unusedNext;
                                Dictionary<ushort, TiffEntry> ifd1 = ParseIfd(buf, le, tiffBase + (long)ifd1Rel, tiffBase, out unusedNext);
                                TiffEntry tOff, tLen;
                                if (ifd1.TryGetValue(0x0201, out tOff) && ifd1.TryGetValue(0x0202, out tLen))
                                {
                                    long thumbOff = tiffBase + (long)tOff.ValueOrOffset;
                                    long thumbLen = (long)tLen.ValueOrOffset;
                                    if (thumbOff > 0 && thumbLen >= minBytes && thumbLen <= 128 * 1024 && thumbOff + thumbLen <= buf.Length)
                                    {
                                        if (buf[thumbOff] == 0xFF && buf[thumbOff + 1] == 0xD8 && buf[thumbOff + 2] == 0xFF)
                                        {
                                            byte[] thumb = new byte[(int)thumbLen];
                                            Buffer.BlockCopy(buf, (int)thumbOff, thumb, 0, (int)thumbLen);
                                            return thumb;
                                        }
                                    }
                                }
                            }
                            return null;
                        }

                        if (segEnd <= pos) break;
                        pos = segEnd;
                    }
                }
            }
            catch { }
            return null;
        }

        // ============================================================
        // Nikon NEF TIFF SubIFD / IFD1 / MakerNote Embedded JPEG Finder
        // ============================================================
        public static byte[] TryExtractNefEmbeddedJpeg(string filePath, bool highRes, out int orientation, out string matchedTag)
        {
            return TryExtractNefEmbeddedJpeg(filePath, highRes, ThumbnailQualityTier.High, out orientation, out matchedTag);
        }

        public static byte[] TryExtractNefEmbeddedJpeg(string filePath, bool highRes, bool preferCompact, out int orientation, out string matchedTag)
        {
            return TryExtractNefEmbeddedJpeg(filePath, highRes, preferCompact ? ThumbnailQualityTier.Medium : ThumbnailQualityTier.High, out orientation, out matchedTag);
        }

        public static byte[] TryExtractNefEmbeddedJpeg(string filePath, bool highRes, ThumbnailQualityTier qualityTier, out int orientation, out string matchedTag)
        {
            EmbeddedPreviewFormat fmt;
            int w, h, bd;
            bool isHlg;
            return TryExtractNefEmbeddedPreview(filePath, highRes, qualityTier, true, out orientation, out matchedTag, out fmt, out w, out h, out bd, out isHlg);
        }

        internal static byte[] TryExtractNefEmbeddedPreview(
            string filePath,
            bool highRes,
            ThumbnailQualityTier qualityTier,
            out int orientation,
            out string matchedTag,
            out EmbeddedPreviewFormat format,
            out int previewWidth,
            out int previewHeight,
            out int bitDepth,
            out bool isHlg)
        {
            return TryExtractNefEmbeddedPreview(
                filePath, highRes, qualityTier, false,
                out orientation, out matchedTag, out format, out previewWidth, out previewHeight, out bitDepth, out isHlg);
        }

        private static byte[] TryExtractNefEmbeddedPreview(
            string filePath,
            bool highRes,
            ThumbnailQualityTier qualityTier,
            bool jpegOnly,
            out int orientation,
            out string matchedTag,
            out EmbeddedPreviewFormat format,
            out int previewWidth,
            out int previewHeight,
            out int bitDepth,
            out bool isHlg)
        {
            orientation = 1;
            matchedTag = "";
            format = EmbeddedPreviewFormat.Jpeg;
            previewWidth = 0;
            previewHeight = 0;
            bitDepth = 8;
            isHlg = false;
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;

            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long fileLen = fs.Length;
                    if (fileLen < 64) return null;

                    // Start with 128 KB sequential header read (4x lighter than 512 KB on slow CF cards)
                    // and expand lazily only if an IFD / MakerNote offset sits past 128 KB.
                    int headLen = (int)Math.Min(fileLen, 128L * 1024L);
                    byte[] buf = ReadExactlyAt(fs, 0, headLen);
                    if (buf.Length < 12) return null;

                    bool le;
                    if (buf[0] == (byte)'I' && buf[1] == (byte)'I') le = true;
                    else if (buf[0] == (byte)'M' && buf[1] == (byte)'M') le = false;
                    else return null;

                    if (ReadU16(buf, 2, le) != 42) return null;
                    uint ifd0Off = ReadU32(buf, 4, le);
                    if (ifd0Off + 4096L > buf.Length && fileLen > buf.Length)
                    {
                        headLen = (int)Math.Min(fileLen, Math.Min(ifd0Off + 256L * 1024L, 2L * 1024L * 1024L));
                        buf = ReadExactlyAt(fs, 0, headLen);
                    }

                    List<JpegCandidate> candidates = new List<JpegCandidate>();
                    uint nextIfdOff = 0;
                    Dictionary<ushort, TiffEntry> ifd0 = ParseIfd(buf, le, (long)ifd0Off, 0, out nextIfdOff);

                    TiffEntry tOrient;
                    if (ifd0.TryGetValue(0x0112, out tOrient) && tOrient.RawBytes.Length >= 2)
                        orientation = ReadU16(tOrient.RawBytes, 0, le);

                    // Expand buffer once if IFD1, SubIFD, or ExifIFD extends past initial 128 KB window
                    long neededBuf = buf.Length;
                    if (nextIfdOff > 0 && nextIfdOff + 2048L > neededBuf)
                        neededBuf = Math.Max(neededBuf, (long)nextIfdOff + 4096L);
                    TiffEntry tExifCheck;
                    if (ifd0.TryGetValue(0x8769, out tExifCheck) && tExifCheck.ValueOrOffset + 65536L > neededBuf)
                        neededBuf = Math.Max(neededBuf, (long)tExifCheck.ValueOrOffset + 65536L);
                    TiffEntry tSubCheck;
                    if (ifd0.TryGetValue(0x014A, out tSubCheck))
                    {
                        List<uint> probeSubs = ReadU32Array(tSubCheck, le);
                        for (int s = 0; s < probeSubs.Count && s < 16; s++)
                        {
                            if (probeSubs[s] + 2048L > neededBuf && probeSubs[s] < 1024L * 1024L)
                                neededBuf = Math.Max(neededBuf, (long)probeSubs[s] + 4096L);
                        }
                    }
                    if (neededBuf > buf.Length && fileLen > buf.Length)
                    {
                        int expandedLen = (int)Math.Min(fileLen, Math.Min(neededBuf, 512L * 1024L));
                        if (expandedLen > buf.Length)
                            buf = ReadExactlyAt(fs, 0, expandedLen);
                    }

                    // EXIF IFD -> MakerNote -> PreviewIFD (0x0011) & HLG ColorSpace tag (0x001E == 4)
                    bool fileIsHlg = false;
                    TiffEntry tExif;
                    if (ifd0.TryGetValue(0x8769, out tExif))
                    {
                        uint exifNext;
                        Dictionary<ushort, TiffEntry> exifIfd = ParseIfd(buf, le, (long)tExif.ValueOrOffset, 0, out exifNext);
                        CollectNikonMakerNotePreview(fs, buf, le, exifIfd, candidates, out fileIsHlg);
                    }

                    CollectJpegFromIfd(fs, buf, le, ifd0, 0, "IFD0", !jpegOnly, fileIsHlg, candidates);

                    if (nextIfdOff > 0)
                    {
                        uint unusedNext;
                        Dictionary<ushort, TiffEntry> ifd1 = ParseIfd(buf, le, (long)nextIfdOff, 0, out unusedNext);
                        CollectJpegFromIfd(fs, buf, le, ifd1, 0, "IFD1", !jpegOnly, fileIsHlg, candidates);
                    }

                    // SubIFDs (0x014A)
                    TiffEntry tSub;
                    if (ifd0.TryGetValue(0x014A, out tSub))
                    {
                        List<uint> subOffsets = ReadU32Array(tSub, le);
                        for (int s = 0; s < subOffsets.Count && s < 16; s++)
                        {
                            uint subNext;
                            Dictionary<ushort, TiffEntry> subIfd = ParseIfd(buf, le, (long)subOffsets[s], 0, out subNext);
                            CollectJpegFromIfd(fs, buf, le, subIfd, 0, "SubIFD" + s, !jpegOnly, fileIsHlg, candidates);
                        }
                    }

                    // Pick optimal candidate
                    JpegCandidate? chosen = PickBestCandidate(candidates, highRes, qualityTier, jpegOnly);
                    if (chosen.HasValue)
                    {
                        byte[] payload;
                        if (chosen.Value.Offset >= 0 && chosen.Value.Offset + chosen.Value.Length <= buf.Length)
                        {
                            // Already inside header buffer -> zero extra seek/read on slow cards!
                            payload = new byte[(int)chosen.Value.Length];
                            Buffer.BlockCopy(buf, (int)chosen.Value.Offset, payload, 0, (int)chosen.Value.Length);
                        }
                        else
                        {
                            payload = ReadExactlyAt(fs, chosen.Value.Offset, (int)chosen.Value.Length);
                        }

                        if (chosen.Value.Format == EmbeddedPreviewFormat.HevcAnnexB)
                        {
                            if (IsHevcAnnexBStart(payload, 0, payload.Length))
                            {
                                matchedTag = chosen.Value.SourceTag;
                                format = EmbeddedPreviewFormat.HevcAnnexB;
                                previewWidth = chosen.Value.Width;
                                previewHeight = chosen.Value.Height;
                                bitDepth = chosen.Value.BitDepth > 0 ? chosen.Value.BitDepth : 10;
                                isHlg = chosen.Value.IsHlg;
                                return payload;
                            }
                        }
                        else if (payload.Length >= 4 && payload[0] == 0xFF && payload[1] == 0xD8)
                        {
                            matchedTag = chosen.Value.SourceTag;
                            format = EmbeddedPreviewFormat.Jpeg;
                            previewWidth = chosen.Value.Width;
                            previewHeight = chosen.Value.Height;
                            bitDepth = 8;
                            isHlg = false;
                            return payload;
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private static JpegCandidate? PickBestCandidate(List<JpegCandidate> list, bool highRes, ThumbnailQualityTier qualityTier, bool jpegOnly)
        {
            if (list == null || list.Count == 0) return null;

            List<JpegCandidate> jpegs = new List<JpegCandidate>();
            List<JpegCandidate> hevcs = new List<JpegCandidate>();
            bool hasLargeJpeg = false;
            for (int i = 0; i < list.Count; i++)
            {
                JpegCandidate c = list[i];
                if (c.Format == EmbeddedPreviewFormat.HevcAnnexB)
                {
                    if (!jpegOnly) hevcs.Add(c);
                }
                else
                {
                    jpegs.Add(c);
                    if (c.Length >= 24 * 1024) hasLargeJpeg = true;
                }
            }

            // Nikon HLG/HDR NEF: only tiny 160x120 letterboxed IFD0 JPEG exists alongside full HEVC previews in SubIFD[0]/SubIFD[2].
            // Prefer HEVC previews over tiny letterboxed IFD0 JPEG at all quality tiers.
            if (!jpegOnly && hevcs.Count > 0 && !hasLargeJpeg)
            {
                JpegCandidate? bestHevc = null;
                if (highRes || qualityTier == ThumbnailQualityTier.High)
                {
                    for (int i = 0; i < hevcs.Count; i++)
                    {
                        JpegCandidate c = hevcs[i];
                        if (!bestHevc.HasValue || c.Width > bestHevc.Value.Width || (c.Width == bestHevc.Value.Width && c.Length > bestHevc.Value.Length))
                            bestHevc = c;
                    }
                }
                else
                {
                    // Medium/Low tier: pick compact 320x212 HEVC (SubIFD[0], ~12 KB, ~40ms decode, zero black bars!)
                    for (int i = 0; i < hevcs.Count; i++)
                    {
                        JpegCandidate c = hevcs[i];
                        if (!bestHevc.HasValue || c.Length < bestHevc.Value.Length)
                            bestHevc = c;
                    }
                }
                if (bestHevc.HasValue) return bestHevc;
            }

            if (jpegs.Count == 0)
            {
                if (hevcs.Count == 0) return null;
                JpegCandidate bestAny = hevcs[0];
                for (int i = 1; i < hevcs.Count; i++)
                    if (hevcs[i].Length > bestAny.Length) bestAny = hevcs[i];
                return bestAny;
            }

            JpegCandidate? best = null;
            if (highRes)
            {
                for (int i = 0; i < jpegs.Count; i++)
                {
                    if (!best.HasValue || jpegs[i].Length > best.Value.Length)
                        best = jpegs[i];
                }
                return best;
            }

            if (qualityTier == ThumbnailQualityTier.Low)
            {
                // Low tier (ultra-lightweight for legacy hardware): pick smallest valid embedded JPEG (e.g. 160x120 IFD1 inside header buffer!)
                for (int i = 0; i < jpegs.Count; i++)
                {
                    JpegCandidate c = jpegs[i];
                    if (c.Length >= 1024 && c.Length <= 220 * 1024)
                    {
                        if (!best.HasValue || c.Length < best.Value.Length)
                            best = c;
                    }
                }
                if (best.HasValue) return best;
            }
            else if (qualityTier == ThumbnailQualityTier.Medium)
            {
                // Medium tier: prefer compact preview JPEG (8 KB .. 450 KB) to minimize card I/O and CPU decode load
                for (int i = 0; i < jpegs.Count; i++)
                {
                    JpegCandidate c = jpegs[i];
                    if (c.Length >= 8 * 1024 && c.Length <= 450 * 1024)
                    {
                        if (!best.HasValue || c.Length < best.Value.Length)
                            best = c;
                    }
                }
                if (best.HasValue) return best;
            }
            else
            {
                // High tier (420px crisp): prefer sharp medium/large preview (60 KB .. 3.5 MB)
                for (int i = 0; i < jpegs.Count; i++)
                {
                    JpegCandidate c = jpegs[i];
                    if (c.Length >= 60 * 1024 && c.Length <= 3500 * 1024)
                    {
                        if (!best.HasValue || c.Length < best.Value.Length)
                            best = c;
                    }
                }
                if (best.HasValue) return best;
            }

            // Standard fallback: medium preview (30 KB .. 2.5 MB)
            for (int i = 0; i < jpegs.Count; i++)
            {
                JpegCandidate c = jpegs[i];
                if (c.Length >= 30 * 1024 && c.Length <= 2500 * 1024)
                {
                    if (!best.HasValue || c.Length < best.Value.Length)
                        best = c;
                }
            }
            if (best.HasValue) return best;

            // Otherwise pick the largest small thumbnail (or smallest huge preview)
            long maxSmall = -1;
            for (int i = 0; i < jpegs.Count; i++)
            {
                if (jpegs[i].Length <= 2500 * 1024 && jpegs[i].Length > maxSmall)
                {
                    maxSmall = jpegs[i].Length;
                    best = jpegs[i];
                }
            }
            if (best.HasValue) return best;

            for (int i = 0; i < jpegs.Count; i++)
            {
                if (!best.HasValue || jpegs[i].Length < best.Value.Length)
                    best = jpegs[i];
            }
            return best;
        }

        private static void CollectNikonMakerNotePreview(
            FileStream fs,
            byte[] buf,
            bool fileLE,
            Dictionary<ushort, TiffEntry> exifIfd,
            List<JpegCandidate> candidates,
            out bool isHlgColorSpace)
        {
            isHlgColorSpace = false;
            TiffEntry t927C;
            if (!exifIfd.TryGetValue(0x927C, out t927C) || t927C.ValueOrOffset > int.MaxValue) return;
            int mnOff = (int)t927C.ValueOrOffset;
            if (mnOff < 0 || mnOff + 18 > buf.Length) return;
            if (buf[mnOff] != (byte)'N' || buf[mnOff + 1] != (byte)'i' ||
                buf[mnOff + 2] != (byte)'k' || buf[mnOff + 3] != (byte)'o' ||
                buf[mnOff + 4] != (byte)'n' || buf[mnOff + 5] != 0)
                return;

            int tiffBase = mnOff + 10;
            bool mnLE = fileLE;
            if (buf[tiffBase] == (byte)'I' && buf[tiffBase + 1] == (byte)'I') mnLE = true;
            else if (buf[tiffBase] == (byte)'M' && buf[tiffBase + 1] == (byte)'M') mnLE = false;
            if (ReadU16(buf, tiffBase + 2, mnLE) != 42) return;

            uint mnIfdRel = ReadU32(buf, tiffBase + 4, mnLE);
            uint unusedNext;
            Dictionary<ushort, TiffEntry> mnTags = ParseIfd(buf, mnLE, tiffBase + (long)mnIfdRel, tiffBase, out unusedNext);

            // Nikon MakerNote tag 0x001E (ColorSpace): 1=sRGB, 2=Adobe RGB, 4=BT.2100 HLG
            TiffEntry tColorSpace;
            if (mnTags.TryGetValue(0x001E, out tColorSpace) && tColorSpace.RawBytes != null && tColorSpace.RawBytes.Length >= 2)
            {
                if (ReadU16(tColorSpace.RawBytes, 0, mnLE) == 4)
                    isHlgColorSpace = true;
            }

            TiffEntry tPrev;
            if (mnTags.TryGetValue(0x0011, out tPrev))
            {
                long prevOff = tiffBase + (long)tPrev.ValueOrOffset;
                Dictionary<ushort, TiffEntry> prevIfd = ParseIfd(buf, mnLE, prevOff, tiffBase, out unusedNext);
                int before = candidates.Count;
                CollectJpegFromIfd(fs, buf, mnLE, prevIfd, tiffBase, "MNPreview", false, isHlgColorSpace, candidates);
                if (candidates.Count == before)
                    CollectJpegFromIfd(fs, buf, mnLE, prevIfd, 0, "MNPreviewAbs", false, isHlgColorSpace, candidates);
            }
        }

        private static void CollectJpegFromIfd(
            FileStream fs,
            byte[] headerBuf,
            bool le,
            Dictionary<ushort, TiffEntry> ifd,
            long baseOffset,
            string tagName,
            bool allowHevc,
            bool fileIsHlg,
            List<JpegCandidate> candidates)
        {
            if (ifd == null || ifd.Count == 0) return;

            int ifdW = ReadIfdInt(ifd, 0x0100, le);
            int ifdH = ReadIfdInt(ifd, 0x0101, le);

            // Standard TIFF JPEGInterchangeFormat (0x0201) + Length (0x0202)
            TiffEntry tOff, tLen;
            if (ifd.TryGetValue(0x0201, out tOff) && ifd.TryGetValue(0x0202, out tLen))
            {
                long off = baseOffset + (long)tOff.ValueOrOffset;
                long len = (long)tLen.ValueOrOffset;
                TryAddCandidateIfValidJpeg(fs, headerBuf, off, len, ifdW, ifdH, tagName, candidates);
            }

            // StripOffsets (0x0111) + StripByteCounts (0x0117)
            TiffEntry tComp;
            if (ifd.TryGetValue(0x0103, out tComp))
            {
                TiffEntry tSO, tSC;
                if (ifd.TryGetValue(0x0111, out tSO) && ifd.TryGetValue(0x0117, out tSC) && tSO.Count == 1 && tSC.Count == 1)
                {
                    long off = baseOffset + (long)tSO.ValueOrOffset;
                    long len = (long)tSC.ValueOrOffset;
                    if (tComp.ValueOrOffset == 6 || tComp.ValueOrOffset == 7)
                    {
                        TryAddCandidateIfValidJpeg(fs, headerBuf, off, len, ifdW, ifdH, tagName + "_Strip", candidates);
                    }
                    else if (allowHevc && ifdW >= 160 && ifdH >= 100 && ifdW <= 8192 && ifdH <= 8192)
                    {
                        // Nikon HLG/HDR NEF stores 10-bit HEVC Annex-B previews in SubIFD[0] (320x212) and SubIFD[2] (1620x1080)
                        // with Compression=34713 (0x8799) and BitsPerSample=(10,10,10). Exclude full-sensor 14-bit RAW strips.
                        int bps = ReadIfdFirstBitDepth(ifd, le);
                        int subfileType = ReadIfdInt(ifd, 0x00FE, le);
                        if (subfileType != 0 && bps >= 8 && bps <= 12)
                        {
                            TryAddCandidateIfValidHevc(fs, headerBuf, off, len, ifdW, ifdH, bps, fileIsHlg || bps >= 10, tagName + "_HEVC", candidates);
                        }
                    }
                }
            }
        }

        private static int ReadIfdInt(Dictionary<ushort, TiffEntry> ifd, ushort tag, bool le)
        {
            TiffEntry te;
            if (!ifd.TryGetValue(tag, out te)) return 0;
            if (te.Type == 3 && te.RawBytes != null && te.RawBytes.Length >= 2)
                return ReadU16(te.RawBytes, 0, le);
            if (te.Type == 4)
                return te.ValueOrOffset <= int.MaxValue ? (int)te.ValueOrOffset : 0;
            return te.ValueOrOffset <= int.MaxValue ? (int)te.ValueOrOffset : 0;
        }

        private static int ReadIfdFirstBitDepth(Dictionary<ushort, TiffEntry> ifd, bool le)
        {
            TiffEntry te;
            if (!ifd.TryGetValue(0x0102, out te)) return 8;
            if (te.Type == 3 && te.RawBytes != null && te.RawBytes.Length >= 2)
                return ReadU16(te.RawBytes, 0, le);
            return te.ValueOrOffset <= 32 ? (int)te.ValueOrOffset : 8;
        }

        private static bool IsHevcAnnexBStart(byte[] buf, int off, int availableLen)
        {
            if (buf == null || off < 0 || availableLen < 6 || off + 6 > buf.Length) return false;
            if (buf[off] == 0 && buf[off + 1] == 0 && buf[off + 2] == 0 && buf[off + 3] == 1)
            {
                int nalType = (buf[off + 4] >> 1) & 0x3F;
                return nalType == 32 || nalType == 33; // VPS or SPS
            }
            if (buf[off] == 0 && buf[off + 1] == 0 && buf[off + 2] == 1)
            {
                int nalType = (buf[off + 3] >> 1) & 0x3F;
                return nalType == 32 || nalType == 33;
            }
            return false;
        }

        private static void TryAddCandidateIfValidHevc(
            FileStream fs,
            byte[] headerBuf,
            long off,
            long len,
            int width,
            int height,
            int bitDepth,
            bool isHlg,
            string tagName,
            List<JpegCandidate> candidates)
        {
            if (off <= 0 || len < 1024 || len > 16L * 1024L * 1024L) return;
            if (off + len > fs.Length) return;

            bool validMagic;
            if (headerBuf != null && off + 6 <= headerBuf.Length)
            {
                validMagic = IsHevcAnnexBStart(headerBuf, (int)off, 6);
            }
            else
            {
                byte[] magic = ReadExactlyAt(fs, off, 6);
                validMagic = IsHevcAnnexBStart(magic, 0, magic.Length);
            }

            if (validMagic)
            {
                JpegCandidate c = new JpegCandidate();
                c.Offset = off;
                c.Length = len;
                c.Width = width;
                c.Height = height;
                c.BitDepth = bitDepth;
                c.IsHlg = isHlg;
                c.Format = EmbeddedPreviewFormat.HevcAnnexB;
                c.SourceTag = tagName;
                candidates.Add(c);
            }
        }

        private static void TryAddCandidateIfValidJpeg(
            FileStream fs,
            byte[] headerBuf,
            long off,
            long len,
            int width,
            int height,
            string tagName,
            List<JpegCandidate> candidates)
        {
            if (off <= 0 || len < 1024 || len > 16L * 1024L * 1024L) return;
            if (off + len > fs.Length) return;

            bool validMagic = false;
            if (headerBuf != null && off + 3 <= headerBuf.Length)
            {
                validMagic = (headerBuf[off] == 0xFF && headerBuf[off + 1] == 0xD8 && headerBuf[off + 2] == 0xFF);
            }
            else
            {
                byte[] magic = ReadExactlyAt(fs, off, 3);
                validMagic = (magic.Length >= 3 && magic[0] == 0xFF && magic[1] == 0xD8 && magic[2] == 0xFF);
            }

            if (validMagic)
            {
                JpegCandidate c = new JpegCandidate();
                c.Offset = off;
                c.Length = len;
                c.Width = width;
                c.Height = height;
                c.BitDepth = 8;
                c.IsHlg = false;
                c.Format = EmbeddedPreviewFormat.Jpeg;
                c.SourceTag = tagName;
                candidates.Add(c);
            }
        }

        private struct TiffEntry
        {
            public ushort Type;
            public uint Count;
            public uint ValueOrOffset;
            public byte[] RawBytes;
        }

        private static Dictionary<ushort, TiffEntry> ParseIfd(byte[] buf, bool le, long ifdOff, long baseOff, out uint nextIfdOff)
        {
            nextIfdOff = 0;
            Dictionary<ushort, TiffEntry> tags = new Dictionary<ushort, TiffEntry>();
            if (buf == null || ifdOff <= 0 || ifdOff + 2 > buf.Length) return tags;

            int off = (int)ifdOff;
            ushort count = ReadU16(buf, off, le);
            if (count > 512) return tags;

            for (int i = 0; i < count; i++)
            {
                int ent = off + 2 + i * 12;
                if (ent + 12 > buf.Length) return tags;

                ushort tag = ReadU16(buf, ent, le);
                ushort ttype = ReadU16(buf, ent + 2, le);
                uint cnt = ReadU32(buf, ent + 4, le);
                uint valOff = ReadU32(buf, ent + 8, le);

                long bytesNeeded = (long)cnt * GetTiffTypeSize(ttype);
                byte[] raw;
                if (bytesNeeded <= 4)
                {
                    int take = (int)Math.Max(0, Math.Min(4, bytesNeeded));
                    raw = new byte[take];
                    if (take > 0) Buffer.BlockCopy(buf, ent + 8, raw, 0, take);
                }
                else
                {
                    long realOff = baseOff + valOff;
                    if (realOff >= 0 && bytesNeeded <= 64 * 1024 && realOff + bytesNeeded <= buf.Length)
                    {
                        raw = new byte[(int)bytesNeeded];
                        Buffer.BlockCopy(buf, (int)realOff, raw, 0, (int)bytesNeeded);
                    }
                    else
                    {
                        raw = new byte[0];
                    }
                }

                TiffEntry te = new TiffEntry();
                te.Type = ttype;
                te.Count = cnt;
                te.ValueOrOffset = valOff;
                te.RawBytes = raw;
                tags[tag] = te;
            }

            int nextPos = off + 2 + count * 12;
            if (nextPos + 4 <= buf.Length)
                nextIfdOff = ReadU32(buf, nextPos, le);
            return tags;
        }

        private static List<uint> ReadU32Array(TiffEntry entry, bool le)
        {
            List<uint> list = new List<uint>();
            if (entry.Count == 1)
            {
                list.Add(entry.ValueOrOffset);
                return list;
            }
            if (entry.RawBytes != null && entry.RawBytes.Length >= 4)
            {
                int items = entry.RawBytes.Length / 4;
                for (int i = 0; i < items; i++)
                    list.Add(ReadU32(entry.RawBytes, i * 4, le));
            }
            return list;
        }

        // ============================================================
        // QuickTime / N-RAW (.NEV / .MOV / .MP4) NCDT Box Preview
        // ============================================================
        private struct QtBox
        {
            public long Offset;
            public long Size;
            public int HeaderSize;
            public string Type;
        }

        public static bool IsQuickTimeMagic(string filePath)
        {
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] h = ReadExactlyAt(fs, 0, 12);
                    if (h.Length < 8) return false;
                    string fcc = Encoding.ASCII.GetString(h, 4, 4);
                    return fcc == "ftyp" || fcc == "moov" || fcc == "mdat" || fcc == "free" || fcc == "skip" || fcc == "wide";
                }
            }
            catch
            {
                return false;
            }
        }

        public static byte[] TryExtractQuickTimePreviewJpeg(string containerPath, bool highRes, out string matchedTag)
        {
            matchedTag = "";
            if (string.IsNullOrEmpty(containerPath) || !File.Exists(containerPath)) return null;

            try
            {
                using (FileStream fs = new FileStream(containerPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    QtBox moov, udta, ncdt;
                    if (!TryFindChildBox(fs, 0, fs.Length, "moov", out moov)) return null;
                    if (!TryFindChildBox(fs, moov.Offset + moov.HeaderSize, moov.Offset + moov.Size, "udta", out udta)) return null;
                    if (!TryFindChildBox(fs, udta.Offset + udta.HeaderSize, udta.Offset + udta.Size, "NCDT", out ncdt)) return null;

                    List<QtBox> chunks = ListBoxes(fs, ncdt.Offset + ncdt.HeaderSize, ncdt.Offset + ncdt.Size);
                    string[] order = highRes
                        ? new string[] { "NCVW", "NCM1", "NCTH" }
                        : new string[] { "NCM1", "NCTH", "NCVW" };

                    for (int i = 0; i < order.Length; i++)
                    {
                        string tag = order[i];
                        foreach (QtBox cb in chunks)
                        {
                            if (!string.Equals(cb.Type, tag, StringComparison.Ordinal)) continue;
                            long payloadLen = cb.Size - cb.HeaderSize;
                            if (payloadLen <= 16 || payloadLen > 16L * 1024L * 1024L) continue;

                            byte[] payload = ReadExactlyAt(fs, cb.Offset + cb.HeaderSize, (int)payloadLen);
                            if (payload.Length >= 4 && payload[0] == 0xFF && payload[1] == 0xD8)
                            {
                                matchedTag = tag;
                                return payload;
                            }
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private static string FindMatchingProxyMp4(string clipPath)
        {
            if (string.IsNullOrEmpty(clipPath)) return null;
            string ext = Path.GetExtension(clipPath) ?? "";
            if (string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase)) return null;

            try
            {
                string dir = Path.GetDirectoryName(clipPath);
                if (string.IsNullOrEmpty(dir)) return null;
                string parentDir = Path.GetDirectoryName(dir);
                string stem = Path.GetFileNameWithoutExtension(clipPath);

                List<string> candidates = new List<string>
                {
                    Path.Combine(dir, stem + ".MP4"),
                    Path.Combine(dir, stem + ".mp4"),
                    Path.Combine(Path.Combine(dir, "Proxy"), stem + ".MP4"),
                    Path.Combine(Path.Combine(dir, "Proxy"), stem + ".mp4")
                };
                if (!string.IsNullOrEmpty(parentDir))
                {
                    candidates.Add(Path.Combine(Path.Combine(parentDir, "Proxy"), stem + ".MP4"));
                    candidates.Add(Path.Combine(Path.Combine(parentDir, "Proxy"), stem + ".mp4"));
                }
                for (int i = 0; i < candidates.Count; i++)
                {
                    string c = candidates[i];
                    if (File.Exists(c) && new FileInfo(c).Length > 4096)
                        return c;
                }
            }
            catch { }
            return null;
        }

        private static List<QtBox> ListBoxes(FileStream fs, long start, long end)
        {
            List<QtBox> list = new List<QtBox>();
            long pos = start;
            byte[] hdr = new byte[16];
            while (pos + 8 <= end)
            {
                fs.Position = pos;
                if (fs.Read(hdr, 0, 8) < 8) break;
                uint size32 = ReadU32(hdr, 0, false);
                string type = Encoding.GetEncoding("latin1").GetString(hdr, 4, 4);

                long size = size32;
                int headerSize = 8;
                if (size32 == 1)
                {
                    if (pos + 16 > end) break;
                    if (fs.Read(hdr, 8, 8) < 8) break;
                    ulong hi = ReadU32(hdr, 8, false);
                    ulong lo = ReadU32(hdr, 12, false);
                    ulong extSize = (hi << 32) | lo;
                    size = extSize > (ulong)long.MaxValue ? long.MaxValue : (long)extSize;
                    headerSize = 16;
                }
                else if (size32 == 0)
                {
                    size = end - pos;
                }

                if (size < headerSize || size > end - pos) break;

                QtBox b = new QtBox();
                b.Offset = pos;
                b.Size = size;
                b.HeaderSize = headerSize;
                b.Type = type;
                list.Add(b);

                pos += size;
                if (list.Count > 2048) break;
            }
            return list;
        }

        private static bool TryFindChildBox(FileStream fs, long start, long end, string boxType, out QtBox found)
        {
            List<QtBox> boxes = ListBoxes(fs, start, end);
            for (int i = 0; i < boxes.Count; i++)
            {
                if (string.Equals(boxes[i].Type, boxType, StringComparison.Ordinal))
                {
                    found = boxes[i];
                    return true;
                }
            }
            found = new QtBox();
            return false;
        }

        private static int GetTiffTypeSize(ushort t)
        {
            switch (t)
            {
                case 1:
                case 2:
                case 6:
                case 7:
                    return 1;
                case 3:
                case 8:
                    return 2;
                case 4:
                case 9:
                case 11:
                    return 4;
                case 5:
                case 10:
                case 12:
                    return 8;
                default:
                    return 1;
            }
        }

        private static ushort ReadU16(byte[] buf, int off, bool littleEndian)
        {
            if (littleEndian)
                return (ushort)(buf[off] | (buf[off + 1] << 8));
            return (ushort)((buf[off] << 8) | buf[off + 1]);
        }

        private static uint ReadU32(byte[] buf, int off, bool littleEndian)
        {
            if (littleEndian)
                return (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));
            return (uint)((buf[off] << 24) | (buf[off + 1] << 16) | (buf[off + 2] << 8) | buf[off + 3]);
        }

        private static byte[] ReadExactlyAt(FileStream fs, long offset, int count)
        {
            if (offset < 0 || count <= 0) return new byte[0];
            fs.Position = offset;
            int toRead = (int)Math.Min(count, Math.Max(0, fs.Length - offset));
            byte[] buf = new byte[toRead];
            int total = 0;
            while (total < toRead)
            {
                int n = fs.Read(buf, total, toRead - total);
                if (n <= 0) break;
                total += n;
            }
            if (total != toRead) Array.Resize(ref buf, total);
            return buf;
        }

        public static ImageHistogramData ComputeRgbHistogram(BitmapSource source)
        {
            if (source == null || source.PixelWidth <= 0 || source.PixelHeight <= 0)
                return null;

            try
            {
                BitmapSource bgra = source.Format == PixelFormats.Bgra32
                    ? source
                    : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

                int w = bgra.PixelWidth;
                int h = bgra.PixelHeight;
                int stride = w * 4;
                byte[] pixels = new byte[stride * h];
                bgra.CopyPixels(pixels, stride, 0);

                // Adaptive step keeps histogram computation < 4 ms even on huge images while preserving accurate tone curves
                int totalPixels = w * h;
                int step = 1;
                if (totalPixels > 600000) step = 3;
                else if (totalPixels > 250000) step = 2;

                int[] rBins = new int[256];
                int[] gBins = new int[256];
                int[] bBins = new int[256];
                int[] lBins = new int[256];
                long sampled = 0;
                long shadowClip = 0;
                long highlightClip = 0;

                for (int y = 0; y < h; y += step)
                {
                    int rowOff = y * stride;
                    for (int x = 0; x < w; x += step)
                    {
                        int off = rowOff + x * 4;
                        byte b = pixels[off];
                        byte g = pixels[off + 1];
                        byte r = pixels[off + 2];
                        int luma = (int)((54 * r + 183 * g + 19 * b) >> 8);
                        if (luma < 0) luma = 0;
                        else if (luma > 255) luma = 255;

                        rBins[r]++;
                        gBins[g]++;
                        bBins[b]++;
                        lBins[luma]++;
                        sampled++;

                        if (r <= 2 && g <= 2 && b <= 2) shadowClip++;
                        else if (r >= 253 && g >= 253 && b >= 253) highlightClip++;
                    }
                }

                // Robust peak (ignore extreme 0/255 spike bars when computing visual Y-axis normalization so midtones stay legible)
                int interiorPeak = 0;
                int fullPeak = 0;
                for (int i = 0; i < 256; i++)
                {
                    int m = Math.Max(Math.Max(rBins[i], gBins[i]), Math.Max(bBins[i], lBins[i]));
                    if (m > fullPeak) fullPeak = m;
                    if (i >= 3 && i <= 252 && m > interiorPeak) interiorPeak = m;
                }
                int normPeak = interiorPeak > 0 ? Math.Max(interiorPeak, fullPeak / 4) : fullPeak;
                if (normPeak <= 0) normPeak = 1;

                return new ImageHistogramData
                {
                    Red = rBins,
                    Green = gBins,
                    Blue = bBins,
                    Luma = lBins,
                    PeakCount = normPeak,
                    SampledPixels = sampled,
                    ShadowClipPercent = sampled > 0 ? (100.0 * shadowClip / sampled) : 0.0,
                    HighlightClipPercent = sampled > 0 ? (100.0 * highlightClip / sampled) : 0.0
                };
            }
            catch
            {
                return null;
            }
        }
    }

    public sealed class ImageHistogramData
    {
        public int[] Red { get; set; }
        public int[] Green { get; set; }
        public int[] Blue { get; set; }
        public int[] Luma { get; set; }
        public int PeakCount { get; set; }
        public long SampledPixels { get; set; }
        public double ShadowClipPercent { get; set; }
        public double HighlightClipPercent { get; set; }
    }
}
