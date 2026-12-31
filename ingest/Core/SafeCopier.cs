using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace PuddingIngest.Core
{
    public sealed class SourceCardProgress
    {
        public string SourceKey { get; set; }
        public string SourceLabel { get; set; }
        public int DoneFiles { get; set; }
        public int TotalFiles { get; set; }
        public long DoneBytes { get; set; }
        public long TotalBytes { get; set; }
        public double SpeedBytesPerSec { get; set; }
        public string CurrentFileName { get; set; }
        public string State { get; set; } // queued, running, done, error

        public double Percent
        {
            get
            {
                if (TotalBytes > 0)
                    return Math.Min(100.0, Math.Max(0.0, 100.0 * DoneBytes / TotalBytes));
                if (TotalFiles > 0)
                    return Math.Min(100.0, Math.Max(0.0, 100.0 * DoneFiles / TotalFiles));
                return 100.0;
            }
        }
    }

    public class CopyProgressSnapshot
    {
        public string State { get; set; } // idle, running, completed, aborted, error
        public string CurrentPhase { get; set; } // dedup, copy, verify
        public int CurrentIndex { get; set; }
        public int TotalFiles { get; set; }
        public long BytesCopied { get; set; }
        public long TotalBytes { get; set; }
        public string CurrentFileName { get; set; }
        public double CurrentFilePercent { get; set; }
        public double SpeedBytesPerSec { get; set; }
        public double CopySpeedBytesPerSec { get; set; }
        public double VerifySpeedBytesPerSec { get; set; }
        public double EtaSeconds { get; set; }
        public int SuccessCount { get; set; }
        public int SkippedCount { get; set; }
        public int ProtectedKeptCount { get; set; }
        public int ErrorCount { get; set; }
        public int ActiveWorkerCount { get; set; }
        public int PlannedWorkerCount { get; set; }
        public bool IsMultiCardConcurrent { get; set; }
        public string ScheduleSummary { get; set; }
        public List<SourceCardProgress> SourceProgressList { get; set; }
        public string ReportPath { get; set; }
        public string StatusMessage { get; set; }
    }

    public class ManifestEntry
    {
        public string RelPath { get; set; }
        public string TargetFullPath { get; set; }
        public string SecondaryFullPath { get; set; }
        public string Sha256 { get; set; }
        public long SizeBytes { get; set; }
        public string Status { get; set; }
        public string SecondaryStatus { get; set; }
    }

    public sealed class SourceDeviceIOException : IOException
    {
        public string SourcePath { get; private set; }
        public int Win32ErrorCode { get; private set; }

        public SourceDeviceIOException(string sourcePath, int win32ErrorCode, string message, Exception innerException)
            : base(message, innerException)
        {
            SourcePath = sourcePath ?? "";
            Win32ErrorCode = win32ErrorCode;
            if (innerException != null)
                HResult = innerException.HResult;
            else if (win32ErrorCode > 0)
                HResult = unchecked((int)(0x80070000u | ((uint)win32ErrorCode & 0xFFFFu)));
        }
    }

    public class CopyExecutionResult
    {
        public bool Succeeded { get; set; }
        public bool WasAborted { get; set; }
        public bool CircuitBreakerTripped { get; set; }
        public string CircuitBreakerReason { get; set; }
        public int CircuitBreakerAbortedCount { get; set; }
        public int SourceReadChunkBytesUsed { get; set; }
        public int PlannedTotalCount { get; set; }
        public int SuccessCount { get; set; }
        public int SkippedCount { get; set; }
        public int ProtectedKeptCount { get; set; }
        public int ErrorCount { get; set; }
        public int SecondaryErrorCount { get; set; }
        public long BytesProcessed { get; set; }
        public double ElapsedSeconds { get; set; }
        public string ReportPath { get; set; }
        public string SecondaryReportPath { get; set; }
        public string CsvReportPath { get; set; }
        public string MhlReportPath { get; set; }
        public bool ManifestWriteFailed { get; set; }
        public string ManifestWriteError { get; set; }
        public bool SecondaryManifestWriteFailed { get; set; }
        public string SecondaryManifestWriteError { get; set; }
        public int RecoveredBackupFilesCount { get; set; }
        public int DedupQuickRejectedCount { get; set; }
        public int DedupSourceHashReusedCount { get; set; }
        public string ErrorMessage { get; set; }
        public string HashProviderName { get; set; }
        public int BufferPoolAllocations { get; set; }
        public int BufferPoolReuses { get; set; }
        public int NativeBufferPoolAllocations { get; set; }
        public int NativeBufferPoolReuses { get; set; }
        public bool UsedZeroCopyNativeVerify { get; set; }
        public bool UsedDecoupledPipeline { get; set; }
        public int DecoupledVerifyWorkers { get; set; }
        public bool UsedFastNoReadback { get; set; }
        public bool UsedNasSafeBatching { get; set; }
        public bool SkippedTargetPreallocation { get; set; }
        public bool UsedPrimaryWriteThrough { get; set; }
        public bool UsedSecondaryWriteThrough { get; set; }
        public int WriteAggregationChunkBytes { get; set; }
        public int UsedConcurrentWorkers { get; set; }
        public string ScheduleSummary { get; set; }
        public List<ManifestEntry> Entries { get; set; }
        public List<string> CopiedVideoRawPaths { get; set; }
        public List<string> CopiedPixelShiftPaths { get; set; }
        public List<MediaItem> FailedItems { get; set; }

        public CopyExecutionResult()
        {
            Entries = new List<ManifestEntry>();
            CopiedVideoRawPaths = new List<string>();
            CopiedPixelShiftPaths = new List<string>();
            FailedItems = new List<MediaItem>();
        }
    }

    public sealed class SlidingWindowSpeedMeter
    {
        private struct Sample
        {
            public double TimeSec;
            public long DeltaBytes;
        }

        private readonly double _windowSec;
        private readonly double _minSpanSec;
        private readonly Queue<Sample> _samples = new Queue<Sample>();
        private long _windowBytes;
        private double _baselineTimeSec = -1.0;

        public SlidingWindowSpeedMeter(double windowSeconds, double minSpanSeconds)
        {
            _windowSec = windowSeconds > 0.2 ? windowSeconds : 1.5;
            _minSpanSec = minSpanSeconds > 0.02 ? minSpanSeconds : 0.12;
        }

        public void StartSegment(double nowSec)
        {
            if (_baselineTimeSec < 0.0 || _samples.Count == 0)
                _baselineTimeSec = nowSec;
        }

        public void Record(double nowSec, long deltaBytes)
        {
            if (_baselineTimeSec < 0.0)
                _baselineTimeSec = nowSec;
            if (deltaBytes > 0)
            {
                _samples.Enqueue(new Sample { TimeSec = nowSec, DeltaBytes = deltaBytes });
                _windowBytes += deltaBytes;
            }
            Prune(nowSec);
        }

        private void Prune(double nowSec)
        {
            double cutoff = nowSec - _windowSec;
            while (_samples.Count > 0 && _samples.Peek().TimeSec < cutoff)
            {
                Sample old = _samples.Dequeue();
                _windowBytes -= old.DeltaBytes;
                _baselineTimeSec = old.TimeSec;
            }
            if (_windowBytes < 0) _windowBytes = 0;
        }

        public double GetBytesPerSecond(double nowSec)
        {
            Prune(nowSec);
            if (_windowBytes <= 0 || _baselineTimeSec < 0.0)
                return 0.0;
            double span = nowSec - _baselineTimeSec;
            if (span < _minSpanSec)
                span = _minSpanSec;
            return _windowBytes / span;
        }
    }

    public sealed class CopyBufferPool : IDisposable
    {
        private readonly object _lock = new object();
        private readonly Stack<byte[]> _pool = new Stack<byte[]>();
        private readonly int _bufferSize;
        private readonly int _maxRetained;
        private int _totalAllocated;
        private int _rentCount;
        private int _reuseCount;

        public CopyBufferPool(int bufferSize, int maxRetained)
        {
            _bufferSize = bufferSize > 0 ? bufferSize : (8 * 1024 * 1024);
            _maxRetained = maxRetained > 0 ? maxRetained : 3;
        }

        public int BufferSize { get { return _bufferSize; } }
        public int TotalAllocated { get { lock (_lock) { return _totalAllocated; } } }
        public int RentCount { get { lock (_lock) { return _rentCount; } } }
        public int ReuseCount { get { lock (_lock) { return _reuseCount; } } }

        public byte[] Rent()
        {
            lock (_lock)
            {
                _rentCount++;
                if (_pool.Count > 0)
                {
                    _reuseCount++;
                    return _pool.Pop();
                }
                _totalAllocated++;
            }
            return new byte[_bufferSize];
        }

        public void Return(byte[] buffer)
        {
            if (buffer == null || buffer.Length != _bufferSize)
                return;
            lock (_lock)
            {
                if (_pool.Count < _maxRetained)
                    _pool.Push(buffer);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _pool.Clear();
            }
        }
    }

    public sealed class SafeCopier
    {
        public const int DefaultReadChunkBytes = 8 * 1024 * 1024; // 8 MB streaming chunk for local/NVMe/Thunderbolt sources
        public const int UsbSafeReadChunkBytes = 2 * 1024 * 1024; // 2 MB chunk (4 x 512 KB UASP cmds) to prevent USB reader SCSI timeouts
        public const int SourceHardwareErrorConsecutiveTripThreshold = 3;
        public const int SourceHardwareErrorTotalTripThreshold = 5;
        public const int TransientSourceRetryDelayMs = 400;

        private const int BufferSize = DefaultReadChunkBytes; // 8 MB pooled streaming buffer (also USB aggregated write target)
        private const int FileStreamInternalBufferSize = 64 * 1024; // Below 85 KB LOH threshold; >=64 KB chunks bypass directly to Win32 I/O
        private const int SmallFileParallelThresholdBytes = 4 * 1024 * 1024; // Files <= 4 MB skip Task.Run dispatch on single-target copy
        private const long PreallocateMinBytes = 1024 * 1024; // Pre-allocate >= 1 MB temp files to reduce NTFS/exFAT fragmentation
        private const long ParallelDedupMinBytes = 2 * 1024 * 1024; // Cross-disk parallel SHA-256 dedup threshold
        public const int DecoupledMaxQueuedJobs = 2; // Bounded ≤ 2 queued jobs ahead of Stage 2 worker
        public const long DecoupledTightMaxQueuedBytes = 2L * 1024L * 1024L * 1024L; // 2 GB ceiling when target free space <= 15 GB
        public const long DecoupledPlentifulFreeThresholdBytes = 50L * 1024L * 1024L * 1024L; // > 50 GB free relaxes byte cap for large NEV/R3D clips
        public const int FastSlowDiskBatchMaxFiles = 16;
        public const long FastSlowDiskBatchMaxBytes = 512L * 1024L * 1024L; // 512 MB batch flush checkpoint on slow disks in Fast mode
        public const int NasSafeBatchMaxFiles = 16;
        public const long NasSafeBatchMaxBytes = 256L * 1024L * 1024L; // 256 MB batch flush+verify checkpoint on NAS/SMB in Safe mode
        public const int NasParallelFlushConcurrency = 4; // Coalesce up to 4 concurrent SMB2 FLUSH ops into 1 NAS RAID/ZFS commit
        public const long NasRuntimeSpaceCheckMinBytes = 64L * 1024L * 1024L; // Avoid per-photo SMB QueryFSInfo RPCs on small files
        public const string TempPartSuffix = ".puddingpart";

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileTime(
            SafeFileHandle hFile,
            ref long lpCreationTime,
            IntPtr lpLastAccessTime,
            ref long lpLastWriteTime);

        internal static bool TrySetHandleTimestampsUtc(FileStream fs, DateTime creationTimeUtc, DateTime lastWriteTimeUtc)
        {
            if (fs == null) return false;
            try
            {
                SafeFileHandle handle = fs.SafeFileHandle;
                if (handle == null || handle.IsInvalid || handle.IsClosed)
                    return false;
                long ct = creationTimeUtc.ToFileTimeUtc();
                long wt = lastWriteTimeUtc.ToFileTimeUtc();
                return SetFileTime(handle, ref ct, IntPtr.Zero, ref wt);
            }
            catch
            {
                return false;
            }
        }

        public static bool ShouldPreallocateTargetFile(StorageMediaKind targetMedia, long fileLengthBytes)
        {
            // Samba / Linux NAS shares frequently turn SMB SetEndOfFile into synchronous zero-fill stalls on large clips.
            if (targetMedia == StorageMediaKind.Network)
                return false;
            return fileLengthBytes >= PreallocateMinBytes;
        }

        public static bool DecideUseNasSafeBatching(
            string verifyMode,
            StorageMediaKind primaryMedia,
            bool hasSecondary,
            StorageMediaKind secondaryMedia,
            int itemCount)
        {
            if (itemCount < 1)
                return false;
            string norm = IngestSettings.NormalizeWriteVerifyMode(verifyMode);
            if (string.Equals(norm, "buffered", StringComparison.OrdinalIgnoreCase))
                return false;
            return primaryMedia == StorageMediaKind.Network || (hasSecondary && secondaryMedia == StorageMediaKind.Network);
        }
        public const string LegacyTempPartSuffix = ".nxpart";
        public const string TempBackupSuffix = ".puddingbak";
        public const string LegacyTempBackupSuffix = ".nxbak";

        public static bool IsTempArtifactFileName(string fileNameOrPath)
        {
            if (string.IsNullOrWhiteSpace(fileNameOrPath)) return false;
            return fileNameOrPath.EndsWith(TempPartSuffix, StringComparison.OrdinalIgnoreCase) ||
                   fileNameOrPath.EndsWith(TempBackupSuffix, StringComparison.OrdinalIgnoreCase) ||
                   fileNameOrPath.EndsWith(LegacyTempPartSuffix, StringComparison.OrdinalIgnoreCase) ||
                   fileNameOrPath.EndsWith(LegacyTempBackupSuffix, StringComparison.OrdinalIgnoreCase);
        }

        // Internal deterministic test hooks (always null / default in production)
        internal Func<string, Exception> DiagnosticSourceFaultInjector { get; set; }
        internal Func<string, bool> DiagnosticSourceOfflineCheck { get; set; }
        internal Func<string, bool> DiagnosticUsbSourceDetector { get; set; }
        internal Func<string, StorageMediaKind> DiagnosticTargetMediaOverride { get; set; }
        internal long DiagnosticTargetFreeBytesOverride { get; set; }
        internal long DiagnosticPreWriteFreeBytesOverride { get; set; }
        internal Func<string, bool> DiagnosticManifestWriteHook { get; set; }
        internal int DiagnosticRetryDelayMs { get; set; }

        public SafeCopier()
        {
            DiagnosticRetryDelayMs = -1;
            DiagnosticTargetFreeBytesOverride = long.MinValue;
            DiagnosticPreWriteFreeBytesOverride = long.MinValue;
        }

        public static int DecideSourceReadChunkBytes(bool isUsbOrRemovableSource)
        {
            return isUsbOrRemovableSource ? UsbSafeReadChunkBytes : DefaultReadChunkBytes;
        }

        public static bool IsDeviceHardwareOrDisconnectWin32Error(int win32ErrorCode)
        {
            switch (win32ErrorCode)
            {
                case 20:   // ERROR_BAD_UNIT
                case 21:   // ERROR_NOT_READY
                case 23:   // ERROR_CRC
                case 27:   // ERROR_SECTOR_NOT_FOUND
                case 30:   // ERROR_READ_FAULT
                case 31:   // ERROR_GEN_FAILURE
                case 34:   // ERROR_WRONG_DISK
                case 55:   // ERROR_DEV_NOT_EXIST
                case 483:  // ERROR_DEVICE_HARDWARE_ERROR (0x01E3)
                case 1005: // ERROR_UNRECOGNIZED_VOLUME
                case 1112: // ERROR_NO_MEDIA_IN_DRIVE
                case 1117: // ERROR_IO_DEVICE (0x045D)
                case 1167: // ERROR_DEVICE_NOT_CONNECTED (0x048F)
                    return true;
                default:
                    return false;
            }
        }

        public static bool TryExtractDeviceHardwareWin32Error(Exception ex, out int win32ErrorCode)
        {
            win32ErrorCode = 0;
            if (ex == null) return false;

            Queue<Exception> pending = new Queue<Exception>();
            pending.Enqueue(ex);
            int guard = 0;
            while (pending.Count > 0 && guard++ < 16)
            {
                Exception cur = pending.Dequeue();
                if (cur == null) continue;

                SourceDeviceIOException sde = cur as SourceDeviceIOException;
                if (sde != null)
                {
                    win32ErrorCode = sde.Win32ErrorCode;
                    return true;
                }

                if (cur is DriveNotFoundException)
                {
                    win32ErrorCode = 1167;
                    return true;
                }

                System.ComponentModel.Win32Exception w32 = cur as System.ComponentModel.Win32Exception;
                if (w32 != null && IsDeviceHardwareOrDisconnectWin32Error(w32.NativeErrorCode))
                {
                    win32ErrorCode = w32.NativeErrorCode;
                    return true;
                }

                int hr = cur.HResult;
                if ((hr & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000))
                {
                    int code = hr & 0xFFFF;
                    if (IsDeviceHardwareOrDisconnectWin32Error(code))
                    {
                        win32ErrorCode = code;
                        return true;
                    }
                }

                AggregateException agg = cur as AggregateException;
                if (agg != null && agg.InnerExceptions != null)
                {
                    for (int i = 0; i < agg.InnerExceptions.Count; i++)
                        pending.Enqueue(agg.InnerExceptions[i]);
                }
                else if (cur.InnerException != null)
                {
                    pending.Enqueue(cur.InnerException);
                }
            }
            return false;
        }

        public static bool IsSourceRootOffline(string sourcePath)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
                return false;
            try
            {
                string full = Path.GetFullPath(sourcePath.Trim());
                string root = Path.GetPathRoot(full);
                if (string.IsNullOrWhiteSpace(root))
                    return false;
                if (root.StartsWith("\\\\", StringComparison.Ordinal) && !root.StartsWith("\\\\?\\Volume{", StringComparison.OrdinalIgnoreCase))
                    return !Directory.Exists(root);
                if (root.Length >= 2 && root[1] == ':')
                {
                    if (!Directory.Exists(root))
                        return true;
                    DriveInfo di = new DriveInfo(root);
                    return !di.IsReady;
                }
                return !Directory.Exists(root);
            }
            catch (DriveNotFoundException)
            {
                return true;
            }
            catch (IOException)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool ShouldTripSourceCircuitBreaker(int consecutiveHardwareErrors, int totalHardwareErrors, bool sourceRootOffline)
        {
            if (sourceRootOffline && totalHardwareErrors >= 1)
                return true;
            if (consecutiveHardwareErrors >= SourceHardwareErrorConsecutiveTripThreshold)
                return true;
            if (totalHardwareErrors >= SourceHardwareErrorTotalTripThreshold)
                return true;
            return false;
        }

        public static string FormatDeviceWin32ErrorHint(int win32ErrorCode)
        {
            switch (win32ErrorCode)
            {
                case 483: return "Win32=0x01E3 设备硬件致命错误";
                case 1117: return "Win32=0x045D I/O 设备错误";
                case 1167: return "Win32=0x048F 设备已断开/未连接";
                case 21: return "Win32=0x0015 设备未就绪";
                case 55: return "Win32=0x0037 设备不再可用";
                case 31: return "Win32=0x001F 设备故障";
                case 23: return "Win32=0x0017 数据 CRC 校验错误";
                case 27: return "Win32=0x001B 找不到扇区";
                case 30: return "Win32=0x001E 设备读取失败";
                case 1005: return "Win32=0x03ED 卷无法识别";
                case 1112: return "Win32=0x0458 驱动器无介质";
                default:
                    return win32ErrorCode > 0
                        ? string.Format("Win32=0x{0:X4} 硬件读取异常", win32ErrorCode)
                        : "源卡硬件读取异常";
            }
        }

        public static double ComputeEffectiveAverageSpeedBytesPerSec(CopyExecutionResult result, long plannedTotalBytes)
        {
            if (result == null || result.ElapsedSeconds <= 0.05)
                return 0.0;
            bool hasErrorsOrInterrupted = result.WasAborted
                || result.CircuitBreakerTripped
                || result.ErrorCount > 0
                || result.SecondaryErrorCount > 0;
            long effectiveBytes;
            if (hasErrorsOrInterrupted)
            {
                effectiveBytes = result.BytesProcessed > 0 ? result.BytesProcessed : 0;
            }
            else
            {
                effectiveBytes = result.BytesProcessed > 0
                    ? result.BytesProcessed
                    : (plannedTotalBytes > 0 ? plannedTotalBytes : 0);
            }
            return effectiveBytes > 0 ? (effectiveBytes / result.ElapsedSeconds) : 0.0;
        }

        private static Exception WrapIfSourceDeviceHardwareError(string srcPath, Exception ex, Func<string, bool> offlineCheck)
        {
            if (ex == null || ex is OperationCanceledException || ex is SourceDeviceIOException)
                return ex;
            int win32Code;
            if (TryExtractDeviceHardwareWin32Error(ex, out win32Code))
                return new SourceDeviceIOException(srcPath, win32Code, ex.Message, ex);
            bool offline = offlineCheck != null ? offlineCheck(srcPath) : IsSourceRootOffline(srcPath);
            if (offline && (ex is IOException || ex is UnauthorizedAccessException))
                return new SourceDeviceIOException(srcPath, 1167, ex.Message, ex);
            return ex;
        }

        private static bool CheckSourceOffline(string sourcePath, Func<string, bool> offlineCheck)
        {
            return offlineCheck != null ? offlineCheck(sourcePath) : IsSourceRootOffline(sourcePath);
        }

        private sealed class SourceCircuitBreakerState
        {
            public int ConsecutiveHardwareErrors;
            public int TotalHardwareErrors;
            public bool Tripped;
            public string TripReason = "";
            public int LastWin32ErrorCode;
            public string SourceRootDisplay = "";

            public void RecordHealthyItem()
            {
                ConsecutiveHardwareErrors = 0;
            }

            public bool RecordSourceHardwareError(string sourcePath, int win32Code, bool sourceRootOffline, int remainingItemCount)
            {
                ConsecutiveHardwareErrors++;
                TotalHardwareErrors++;
                LastWin32ErrorCode = win32Code;
                if (string.IsNullOrEmpty(SourceRootDisplay))
                    SourceRootDisplay = DriveService.GetVolumeDisplayRoot(sourcePath);

                if (ShouldTripSourceCircuitBreaker(ConsecutiveHardwareErrors, TotalHardwareErrors, sourceRootOffline))
                {
                    Tripped = true;
                    string rootText = !string.IsNullOrEmpty(SourceRootDisplay) ? SourceRootDisplay : "源卡";
                    string errHint = FormatDeviceWin32ErrorHint(win32Code);
                    string cause = sourceRootOffline
                        ? string.Format("检测到源卡设备 {0} 已离线或断开连接（{1}）", rootText, errHint)
                        : string.Format("检测到源卡设备 {0} 连续/多次出现硬件读取错误（{1}，累计 {2} 次）", rootText, errHint, TotalHardwareErrors);
                    TripReason = remainingItemCount > 0
                        ? string.Format("{0}，已自动熔断并停止后续 {1} 项读取以保护存储卡与读卡器。请重新插拔读卡器、检查数据线/接口或静置降温后点击「仅重试失败项」。", cause, remainingItemCount)
                        : string.Format("{0}，已触发源卡保护熔断。请重新插拔读卡器、检查数据线/接口或静置降温后重试失败项。", cause);
                    return true;
                }
                return false;
            }
        }

        private sealed class DedupSourceCache
        {
            public string QuickFingerprint;
            public string FullSha256;
            public int QuickRejectedCount;
            public int SourceHashReusedCount;
        }

        private sealed class SourceIoRuntimeOptions
        {
            public Dictionary<string, bool> UsbByRoot = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            public Func<string, Exception> FaultInjector;
            public Func<string, bool> OfflineCheck;
            public int RetryDelayMs = TransientSourceRetryDelayMs;
            public long PreWriteFreeBytesOverride = long.MinValue;
            public StorageMediaKind PrimaryTargetMedia = StorageMediaKind.Unknown;
            public StorageMediaKind SecondaryTargetMedia = StorageMediaKind.Unknown;

            public bool IsUsbSource(string sourcePath)
            {
                if (string.IsNullOrWhiteSpace(sourcePath))
                    return false;
                string root = "";
                try { root = Path.GetPathRoot(Path.GetFullPath(sourcePath.Trim())) ?? ""; }
                catch { root = ""; }
                if (string.IsNullOrEmpty(root))
                    return false;
                bool isUsb;
                if (UsbByRoot.TryGetValue(root, out isUsb))
                    return isUsb;
                return false;
            }

            public int GetSourceReadChunkBytes(string sourcePath)
            {
                return DecideSourceReadChunkBytes(IsUsbSource(sourcePath));
            }

            public bool AllowSourceDedupDoubleBuffer(string sourcePath)
            {
                return !IsUsbSource(sourcePath);
            }
        }

        private SourceIoRuntimeOptions BuildSourceIoRuntimeOptions(IList<MediaItem> selectedItems, out bool anyUsbSource)
        {
            SourceIoRuntimeOptions opts = new SourceIoRuntimeOptions();
            opts.FaultInjector = DiagnosticSourceFaultInjector;
            opts.OfflineCheck = DiagnosticSourceOfflineCheck;
            opts.RetryDelayMs = DiagnosticRetryDelayMs >= 0 ? DiagnosticRetryDelayMs : TransientSourceRetryDelayMs;
            opts.PreWriteFreeBytesOverride = DiagnosticPreWriteFreeBytesOverride;
            anyUsbSource = false;

            if (selectedItems == null)
                return opts;

            for (int i = 0; i < selectedItems.Count; i++)
            {
                MediaItem it = selectedItems[i];
                if (it == null || string.IsNullOrWhiteSpace(it.SourcePath)) continue;
                string root = "";
                try { root = Path.GetPathRoot(Path.GetFullPath(it.SourcePath.Trim())) ?? ""; }
                catch { root = ""; }
                if (string.IsNullOrEmpty(root) || opts.UsbByRoot.ContainsKey(root))
                    continue;

                bool isUsb = DiagnosticUsbSourceDetector != null
                    ? DiagnosticUsbSourceDetector(it.SourcePath)
                    : DriveService.IsUsbOrRemovableStoragePath(it.SourcePath);
                opts.UsbByRoot[root] = isUsb;
                if (isUsb) anyUsbSource = true;
            }
            return opts;
        }

        private static bool WaitForTransientRetry(CancellationToken cancelToken, int delayMs)
        {
            if (cancelToken.IsCancellationRequested)
                return false;
            if (delayMs <= 0)
                return true;
            try
            {
                return !cancelToken.WaitHandle.WaitOne(delayMs);
            }
            catch
            {
                return !cancelToken.IsCancellationRequested;
            }
        }

        public static bool DecideUseChunkWriteThrough(string verifyMode, StorageMediaKind targetMedia)
        {
            string norm = IngestSettings.NormalizeWriteVerifyMode(verifyMode);
            if (string.Equals(norm, "buffered", StringComparison.OrdinalIgnoreCase))
                return false;
            // NAS / SMB shares degrade severely under per-chunk WriteThrough; fall back to end-of-file Flush(true) + physical read-back SHA-256
            if (targetMedia == StorageMediaKind.Network)
                return false;
            return true;
        }

        public static void DecideDecoupledBackpressureLimits(
            long effectiveTargetFreeBytes,
            out int maxQueuedJobs,
            out long maxQueuedBytes)
        {
            maxQueuedJobs = DecoupledMaxQueuedJobs;
            if (effectiveTargetFreeBytes > DecoupledPlentifulFreeThresholdBytes)
            {
                // Plentiful free space (> 50 GB): allow large single clips (e.g. 19 GB .NEV) without stalling Stage 1,
                // while keeping uncommitted queue bounded by maxQueuedJobs <= 2 and <= half of free space.
                maxQueuedBytes = Math.Max(DecoupledTightMaxQueuedBytes, effectiveTargetFreeBytes / 2);
            }
            else if (effectiveTargetFreeBytes > 15L * 1024L * 1024L * 1024L)
            {
                maxQueuedBytes = Math.Min(8L * 1024L * 1024L * 1024L, effectiveTargetFreeBytes / 4);
                if (maxQueuedBytes < DecoupledTightMaxQueuedBytes)
                    maxQueuedBytes = DecoupledTightMaxQueuedBytes;
            }
            else
            {
                maxQueuedBytes = DecoupledTightMaxQueuedBytes;
            }
        }

        /// <summary>
        /// Reads from src into buffer up to targetFillBytes while capping every individual Stream.Read call
        /// to maxSingleReadBytes. For USB/removable card readers (2 MB cap) paired with an 8 MB pooled buffer,
        /// this gently reads 4 x 2 MB bursts from the USB bridge and emits a single 8 MB WriteThrough transaction to the target disk.
        /// </summary>
        public static int ReadAggregatedChunk(
            Stream src,
            byte[] buffer,
            int targetFillBytes,
            int maxSingleReadBytes,
            CancellationToken cancelToken,
            Action<int> onReadStep)
        {
            if (src == null || buffer == null || buffer.Length == 0)
                return 0;
            int fillGoal = targetFillBytes > 0 ? Math.Min(buffer.Length, targetFillBytes) : buffer.Length;
            int stepCap = maxSingleReadBytes > 0 ? Math.Min(fillGoal, maxSingleReadBytes) : fillGoal;
            if (stepCap < 4096) stepCap = Math.Min(fillGoal, 4096);

            int totalRead = 0;
            while (totalRead < fillGoal)
            {
                cancelToken.ThrowIfCancellationRequested();
                int req = Math.Min(stepCap, fillGoal - totalRead);
                int n = src.Read(buffer, totalRead, req);
                if (n <= 0)
                    break;
                totalRead += n;
                if (onReadStep != null)
                    onReadStep(n);
            }
            return totalRead;
        }

        private sealed class DeferredWriteHandles : IDisposable
        {
            public FileStream PrimaryStream;
            public FileStream SecondaryStream;
            public DateTime SourceCreationTimeUtc;
            public DateTime SourceLastWriteTimeUtc;
            public bool HasSourceTimestamps;

            public void Dispose()
            {
                if (PrimaryStream != null) { try { PrimaryStream.Dispose(); } catch { } PrimaryStream = null; }
                if (SecondaryStream != null) { try { SecondaryStream.Dispose(); } catch { } SecondaryStream = null; }
            }
        }

        private static string FormatManifestStatus(
            bool isFastMode,
            bool sourceDeleteFailed,
            bool identicalFound,
            bool willOverwritePrimary,
            bool isCut,
            bool secOk,
            bool voiceOk,
            bool keepLockedSource)
        {
            if (sourceDeleteFailed)
                return isFastMode ? "COPIED_FAST_SOURCE_DELETE_FAILED" : "COPIED_SOURCE_DELETE_FAILED";
            if (identicalFound)
                return (isCut && keepLockedSource) ? "SKIPPED_LOCKED_KEPT" : "SKIPPED_IDENTICAL";
            if (isFastMode)
            {
                if (willOverwritePrimary)
                    return (isCut && secOk && voiceOk)
                        ? (keepLockedSource ? "OVERWRITTEN_FAST_LOCKED_KEPT" : "MOVED_OVERWRITTEN_FAST_NO_READBACK")
                        : "OVERWRITTEN_FAST_NO_READBACK";
                return (isCut && secOk && voiceOk)
                    ? (keepLockedSource ? "COPIED_FAST_LOCKED_KEPT" : "MOVED_FAST_NO_READBACK")
                    : "COPIED_FAST_NO_READBACK";
            }
            if (willOverwritePrimary)
                return (isCut && secOk && voiceOk)
                    ? (keepLockedSource ? "OVERWRITTEN_LOCKED_KEPT" : "MOVED_OVERWRITTEN")
                    : "OVERWRITTEN";
            return (isCut && secOk && voiceOk)
                ? (keepLockedSource ? "COPIED_LOCKED_KEPT" : "MOVED_VERIFIED")
                : "COPIED_VERIFIED";
        }

        private static string FormatSecondaryManifestStatus(
            bool hasSecondary,
            bool secOk,
            bool secIdenticalFound,
            bool willOverwriteSecondary,
            bool isFastMode)
        {
            if (!hasSecondary) return "";
            if (!secOk) return "SECONDARY_ERROR";
            if (secIdenticalFound) return "SECONDARY_SKIPPED";
            if (isFastMode)
                return willOverwriteSecondary ? "SECONDARY_OVERWRITTEN_FAST_NO_READBACK" : "SECONDARY_FAST_NO_READBACK";
            return willOverwriteSecondary ? "SECONDARY_OVERWRITTEN" : "SECONDARY_VERIFIED";
        }

        private static string FormatItemStatusBadge(
            bool isFastMode,
            bool hasSecondary,
            bool secOk,
            string secondaryErr,
            bool voiceOk,
            bool sourceDeleteFailed,
            bool voiceDeleteFailed,
            bool identicalFound,
            bool willOverwritePrimary,
            bool isCut,
            bool keepLockedSource)
        {
            if (!secOk)
                return "主盘完成·副盘异常: " + secondaryErr;
            if (!voiceOk)
                return "主盘完成·配对语音异常";
            if (sourceDeleteFailed)
                return isFastMode ? "已高速落盘(删源失败)" : "已校验写入(删源失败)";
            if (voiceDeleteFailed)
                return isFastMode ? "已高速落盘(删语音失败)" : "已校验写入(删语音失败)";
            if (identicalFound && hasSecondary)
                return isCut
                    ? (keepLockedSource ? "主跳过·副已补备(保留加锁)" : "主跳过·副已补备(移源)")
                    : "主跳过·副已补备";
            if (isFastMode)
            {
                if (willOverwritePrimary)
                    return isCut
                        ? (keepLockedSource ? "已高速覆写(保留加锁原件)" : (hasSecondary ? "已双盘高速剪切覆写" : "已高速剪切覆写"))
                        : (hasSecondary ? "已双盘高速覆写" : "已高速覆盖");
                if (isCut)
                    return keepLockedSource
                        ? (hasSecondary ? "已双盘高速落盘(保留加锁)" : "已高速落盘(保留加锁)")
                        : (hasSecondary ? "已双盘高速剪切" : "已高速剪切");
                return hasSecondary ? "已双盘高速镜像" : "已高速复制";
            }
            if (willOverwritePrimary)
                return isCut
                    ? (keepLockedSource ? "已校验覆写(保留加锁原件)" : (hasSecondary ? "已双盘剪切覆写" : "已剪切覆写"))
                    : (hasSecondary ? "已双盘校验覆写" : "已校验覆盖");
            if (isCut)
                return keepLockedSource
                    ? (hasSecondary ? "已双盘校验(保留加锁原件)" : "已校验(保留加锁原件)")
                    : (hasSecondary ? "已双盘剪切并校验" : "已剪切并校验");
            return hasSecondary ? "已双盘镜像并校验" : "已复制并校验";
        }

        private static void SafeSetItemStatusBadge(MediaItem item, string badge)
        {
            if (item == null) return;
            try { item.StatusBadge = badge; } catch { }
        }

        private static void SafeSetItemCopyError(MediaItem item, bool hasError)
        {
            if (item == null) return;
            try { item.HasCopyError = hasError; } catch { }
        }

        private static void SafeSetItemProtected(MediaItem item, bool isProtected)
        {
            if (item == null) return;
            try { item.IsProtected = isProtected; } catch { }
        }

        private static void FlushAndCommitFastDestinations(
            DeferredWriteHandles handles,
            string primaryDst,
            bool commitPrimary,
            string secondaryDst,
            bool commitSecondary,
            CancellationToken cancelToken,
            out string secondaryError)
        {
            secondaryError = null;
            string primaryTemp = commitPrimary ? (primaryDst + TempPartSuffix) : "";
            string secondaryTemp = (commitSecondary && !string.IsNullOrEmpty(secondaryDst)) ? (secondaryDst + TempPartSuffix) : "";
            bool priCommitted = false;
            bool secCommitted = false;

            FileStream priFs = handles != null ? handles.PrimaryStream : null;
            FileStream secFs = handles != null ? handles.SecondaryStream : null;
            if (handles != null)
            {
                handles.PrimaryStream = null;
                handles.SecondaryStream = null;
            }

            try
            {
                cancelToken.ThrowIfCancellationRequested();

                bool hasTimestamps = handles != null && handles.HasSourceTimestamps;
                DateTime srcCreatedUtc = hasTimestamps ? handles.SourceCreationTimeUtc : DateTime.MinValue;
                DateTime srcModifiedUtc = hasTimestamps ? handles.SourceLastWriteTimeUtc : DateTime.MinValue;
                bool priTimeSetOnHandle = false;
                bool secTimeSetOnHandle = false;

                // Flush primary and secondary handles in parallel so both disks commit dirty pages concurrently
                Task<string> secFlushTask = null;
                if (secFs != null)
                {
                    FileStream secToFlush = secFs;
                    secFs = null;
                    secFlushTask = Task.Run(delegate
                    {
                        try
                        {
                            secToFlush.Flush(true);
                            if (hasTimestamps)
                                secTimeSetOnHandle = TrySetHandleTimestampsUtc(secToFlush, srcCreatedUtc, srcModifiedUtc);
                            secToFlush.Dispose();
                            return (string)null;
                        }
                        catch (Exception exSecFlush)
                        {
                            try { secToFlush.Dispose(); } catch { }
                            return "刷新副盘失败: " + exSecFlush.Message;
                        }
                    });
                }

                Exception priFlushEx = null;
                if (priFs != null)
                {
                    try
                    {
                        priFs.Flush(true);
                        if (hasTimestamps)
                            priTimeSetOnHandle = TrySetHandleTimestampsUtc(priFs, srcCreatedUtc, srcModifiedUtc);
                        priFs.Dispose();
                    }
                    catch (Exception exPriFlush)
                    {
                        try { priFs.Dispose(); } catch { }
                        priFlushEx = exPriFlush;
                    }
                    priFs = null;
                }

                if (secFlushTask != null)
                {
                    string secFlushErr = secFlushTask.GetAwaiter().GetResult();
                    if (secFlushErr != null)
                    {
                        secondaryError = secFlushErr;
                        TryDeletePartial(secondaryTemp);
                    }
                }

                if (priFlushEx != null)
                    throw priFlushEx;

                cancelToken.ThrowIfCancellationRequested();

                if (hasTimestamps && (!priTimeSetOnHandle || !secTimeSetOnHandle))
                {
                    try
                    {
                        if (commitPrimary && !priTimeSetOnHandle && File.Exists(primaryTemp))
                        {
                            File.SetCreationTimeUtc(primaryTemp, srcCreatedUtc);
                            File.SetLastWriteTimeUtc(primaryTemp, srcModifiedUtc);
                        }
                        if (commitSecondary && !secTimeSetOnHandle && secondaryError == null && File.Exists(secondaryTemp))
                        {
                            File.SetCreationTimeUtc(secondaryTemp, srcCreatedUtc);
                            File.SetLastWriteTimeUtc(secondaryTemp, srcModifiedUtc);
                        }
                    }
                    catch { }
                }

                if (commitPrimary)
                {
                    CommitTempFile(primaryTemp, primaryDst);
                    priCommitted = true;
                }
                if (commitSecondary && secondaryError == null && !string.IsNullOrEmpty(secondaryTemp))
                {
                    try
                    {
                        CommitTempFile(secondaryTemp, secondaryDst);
                        secCommitted = true;
                    }
                    catch (Exception exSecCommit)
                    {
                        TryDeletePartial(secondaryTemp);
                        secondaryError = "提交副盘文件失败: " + exSecCommit.Message;
                    }
                }
            }
            catch
            {
                if (priFs != null) { try { priFs.Dispose(); } catch { } }
                if (secFs != null) { try { secFs.Dispose(); } catch { } }
                if (commitPrimary && !priCommitted) TryDeletePartial(primaryTemp);
                if (commitSecondary && !secCommitted) TryDeletePartial(secondaryTemp);
                throw;
            }
        }

        public static int DecideDecoupledVerifyWorkers(
            string verifyMode,
            StorageMediaKind primaryMedia,
            bool hasSecondary,
            StorageMediaKind secondaryMedia,
            int itemCount,
            int processorCount)
        {
            if (itemCount < 2)
                return 0;
            // Never overlap writes and verify/flush on HDD, SD, Unknown, or Network/NAS (prevents seek thrashing)
            if (primaryMedia == StorageMediaKind.Hdd || primaryMedia == StorageMediaKind.Network)
                return 0;
            if (hasSecondary && (secondaryMedia == StorageMediaKind.Hdd || secondaryMedia == StorageMediaKind.Network))
                return 0;
            // Confirmed SSD/NVMe (single or dual SSD): open 1 lightweight background verify/flush worker
            // (avoids 2-worker read-vs-write contention on single-SSD laptops while saturating card readers)
            if (primaryMedia == StorageMediaKind.Ssd && (!hasSecondary || secondaryMedia == StorageMediaKind.Ssd))
                return 1;
            return 0;
        }

        public static bool AreDifferentPhysicalDisks(string pathA, string pathB)
        {
            if (string.IsNullOrWhiteSpace(pathA) || string.IsNullOrWhiteSpace(pathB))
                return false;
            try
            {
                string keyA = DriveService.GetPhysicalDeviceGroupKey(pathA);
                string keyB = DriveService.GetPhysicalDeviceGroupKey(pathB);
                if (string.IsNullOrEmpty(keyA) || string.IsNullOrEmpty(keyB))
                    return false;
                return !string.Equals(keyA, keyB, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static SHA256 CreateFastSha256()
        {
            try
            {
                return new SHA256Cng();
            }
            catch
            {
                return SHA256.Create();
            }
        }

        public CopyExecutionResult Execute(
            IList<MediaItem> selectedItems,
            string targetMainDir,
            string mode,
            IngestRules rules,
            CancellationToken cancelToken,
            Action<CopyProgressSnapshot> progressCallback,
            Action<string> logCallback)
        {
            return Execute(selectedItems, targetMainDir, null, mode, "strict", true, rules, cancelToken, progressCallback, logCallback);
        }

        public CopyExecutionResult Execute(
            IList<MediaItem> selectedItems,
            string targetMainDir,
            string secondaryMainDir,
            string mode,
            string verifyMode,
            bool exportMhlCsv,
            IngestRules rules,
            CancellationToken cancelToken,
            Action<CopyProgressSnapshot> progressCallback,
            Action<string> logCallback)
        {
            return Execute(selectedItems, targetMainDir, secondaryMainDir, mode, verifyMode, exportMhlCsv, rules, cancelToken, progressCallback, logCallback, null);
        }

        public CopyExecutionResult Execute(
            IList<MediaItem> selectedItems,
            string targetMainDir,
            string secondaryMainDir,
            string mode,
            string verifyMode,
            bool exportMhlCsv,
            IngestRules rules,
            CancellationToken cancelToken,
            Action<CopyProgressSnapshot> progressCallback,
            Action<string> logCallback,
            Func<MediaItem, string> physicalGroupResolver)
        {
            CopyExecutionResult res = new CopyExecutionResult();
            res.UsedConcurrentWorkers = 1;
            res.ScheduleSummary = "单物理源顺序读取";
            if (selectedItems == null || selectedItems.Count == 0)
            {
                res.Succeeded = false;
                res.ErrorMessage = "没有勾选任何待归档的文件。";
                return res;
            }
            res.PlannedTotalCount = selectedItems.Count;
            if (string.IsNullOrWhiteSpace(targetMainDir))
            {
                res.Succeeded = false;
                res.ErrorMessage = "未指定归档目标目录。";
                return res;
            }

            bool isCut = string.Equals(mode, "cut", StringComparison.OrdinalIgnoreCase);
            string normVerifyMode = IngestSettings.NormalizeWriteVerifyMode(verifyMode);
            bool isFastMode = string.Equals(normVerifyMode, "buffered", StringComparison.OrdinalIgnoreCase);
            bool bypassOsCacheOnVerify = !isFastMode;
            IngestRules effRules = rules ?? new IngestRules();
            bool keepProtectedOnCut = effRules.KeepProtectedOnCut;
            string normTargetMain = Path.GetFullPath(targetMainDir);
            string normSecondaryMain = null;
            if (!string.IsNullOrWhiteSpace(secondaryMainDir))
            {
                normSecondaryMain = Path.GetFullPath(secondaryMainDir.Trim());
                if (IngestPreflightValidator.CheckPathOverlap(normTargetMain, normSecondaryMain) != PathOverlapKind.None)
                {
                    Log(logCallback, "[双盘警告] 副盘目标路径与主盘重合或嵌套，已忽略副盘写入以防冲突。");
                    normSecondaryMain = null;
                }
            }
            bool hasSecondary = !string.IsNullOrEmpty(normSecondaryMain);

            // Compute total required bytes including paired voice memos
            long totalBytes = 0;
            foreach (MediaItem it in selectedItems)
            {
                totalBytes += Math.Max(0, it.SizeBytes);
                if (it.HasVoiceMemo && File.Exists(it.PairedVoicePath))
                {
                    try { totalBytes += new FileInfo(it.PairedVoicePath).Length; } catch { }
                }
            }

            // Query target storage media types once for media-aware multi-card, WriteThrough & decoupled pipeline scheduling
            StorageMediaKind priMedia = DiagnosticTargetMediaOverride != null
                ? DiagnosticTargetMediaOverride(normTargetMain)
                : DriveService.QueryStorageMediaKind(normTargetMain);
            StorageMediaKind secMedia = hasSecondary
                ? (DiagnosticTargetMediaOverride != null
                    ? DiagnosticTargetMediaOverride(normSecondaryMain)
                    : DriveService.QueryStorageMediaKind(normSecondaryMain))
                : StorageMediaKind.Unknown;

            bool usePriWriteThrough = DecideUseChunkWriteThrough(normVerifyMode, priMedia);
            bool useSecWriteThrough = hasSecondary && DecideUseChunkWriteThrough(normVerifyMode, secMedia);

            // Partition items into physical source queues & decide sequential vs concurrent scheduling
            int distinctLogicalSourceCount;
            List<SourceQueueGroup> sourceGroups = BuildSourceQueueGroups(selectedItems, physicalGroupResolver, out distinctLogicalSourceCount);
            string scheduleSummary = "单物理源顺序读取";
            int plannedWorkers = 1;
            int decoupledVerifyWorkers = 0;
            if (sourceGroups.Count >= 2)
            {
                plannedWorkers = DriveService.DecideMultiCardConcurrency(
                    effRules.MultiCardIoMode,
                    sourceGroups.Count,
                    priMedia,
                    hasSecondary,
                    secMedia,
                    out scheduleSummary);
                Log(logCallback, string.Format("[多卡调度] 检测到 {0} 个独立物理源 · {1}", sourceGroups.Count, scheduleSummary));
            }
            else if (distinctLogicalSourceCount >= 2)
            {
                scheduleSummary = string.Format("同物理盘自动串行（{0} 个源目录位于同一物理磁盘，已按顺序排队防争抢）", distinctLogicalSourceCount);
                Log(logCallback, "[多卡调度] " + scheduleSummary);
            }

            bool useNasSafeBatch = false;
            if (plannedWorkers <= 1)
            {
                decoupledVerifyWorkers = DecideDecoupledVerifyWorkers(
                    normVerifyMode,
                    priMedia,
                    hasSecondary,
                    secMedia,
                    selectedItems.Count,
                    Environment.ProcessorCount);
                useNasSafeBatch = (decoupledVerifyWorkers == 0) && DecideUseNasSafeBatching(
                    normVerifyMode,
                    priMedia,
                    hasSecondary,
                    secMedia,
                    selectedItems.Count);
                if (decoupledVerifyWorkers >= 1)
                {
                    scheduleSummary = isFastMode
                        ? string.Format("高速异步流水线（读卡 ‖ {0} 路后台强制刷盘 · SSD/NVMe）", decoupledVerifyWorkers)
                        : string.Format("安全异步流水线（8MB 聚合直写 ‖ {0} 路零拷贝物理直读校验 · SSD/NVMe）", decoupledVerifyWorkers);
                    Log(logCallback, "[架构调度] " + scheduleSummary);
                }
                else if (isFastMode)
                {
                    scheduleSummary = (priMedia == StorageMediaKind.Hdd || (hasSecondary && secMedia == StorageMediaKind.Hdd))
                        ? "高速批量落盘模式（机械硬盘顺序写入 + 批量强制刷盘）"
                        : ((priMedia == StorageMediaKind.Network || (hasSecondary && secMedia == StorageMediaKind.Network))
                            ? "高速批量落盘模式（NAS/网络共享跳过预分配 + 批量强制刷盘）"
                            : "高速批量落盘模式（顺序写入 + 批量强制刷盘）");
                    Log(logCallback, "[架构调度] " + scheduleSummary);
                }
                else if (useNasSafeBatch)
                {
                    scheduleSummary = "安全顺序模式（NAS/网络共享优化：跳过预分配 + 批量并行刷盘 + 流水线物理直读校验）";
                    Log(logCallback, "[架构调度] " + scheduleSummary);
                }
                else if (priMedia == StorageMediaKind.Hdd || (hasSecondary && secMedia == StorageMediaKind.Hdd))
                {
                    scheduleSummary = "安全顺序模式（检测到机械硬盘，已自动禁用读写重叠：逐块直写 + 物理直读校验）";
                    Log(logCallback, "[架构调度] " + scheduleSummary);
                }
                else
                {
                    scheduleSummary = "安全顺序模式（逐块直写 + 物理直读校验）";
                    Log(logCallback, "[架构调度] " + scheduleSummary);
                }
            }
            if (!isFastMode && (priMedia == StorageMediaKind.Network || (hasSecondary && secMedia == StorageMediaKind.Network)))
            {
                Log(logCallback, "[NAS/网络共享优化] 检测到网络共享目标，已自动关闭逐块 WriteThrough、跳过服务端预分配，并启用批量并行刷盘 + 流水线物理直读 SHA-256 校验。");
            }
            bool anyUsbSource;
            SourceIoRuntimeOptions sourceIoOpts = BuildSourceIoRuntimeOptions(selectedItems, out anyUsbSource);
            sourceIoOpts.PrimaryTargetMedia = priMedia;
            sourceIoOpts.SecondaryTargetMedia = secMedia;
            res.SourceReadChunkBytesUsed = DecideSourceReadChunkBytes(anyUsbSource);
            if (anyUsbSource)
            {
                Log(logCallback, usePriWriteThrough
                    ? "[USB读卡器保护] 检测到可移动/USB 源设备，已自动启用 2 MB 温和读块 + 8 MB 聚合直写（减少 4 倍 FUA 刷盘开销）与源卡硬件掉线熔断保护。"
                    : "[USB读卡器保护] 检测到可移动/USB 源设备，已自动启用 2 MB 温和读块与源卡硬件掉线熔断保护。");
            }

            res.UsedFastNoReadback = isFastMode;
            res.UsedNasSafeBatching = useNasSafeBatch;
            res.SkippedTargetPreallocation = (priMedia == StorageMediaKind.Network) || (hasSecondary && secMedia == StorageMediaKind.Network);
            res.UsedPrimaryWriteThrough = usePriWriteThrough;
            res.UsedSecondaryWriteThrough = useSecWriteThrough;
            res.WriteAggregationChunkBytes = BufferSize;
            res.UsedConcurrentWorkers = plannedWorkers;
            res.UsedDecoupledPipeline = (decoupledVerifyWorkers >= 1);
            res.DecoupledVerifyWorkers = decoupledVerifyWorkers;
            res.UsedZeroCopyNativeVerify = bypassOsCacheOnVerify && NativeCngSha256.IsAvailable;
            res.ScheduleSummary = scheduleSummary;

            long freeBytes = DiagnosticTargetFreeBytesOverride != long.MinValue
                ? DiagnosticTargetFreeBytesOverride
                : DriveService.GetDiskFreeBytes(normTargetMain);
            if (freeBytes >= 0 && totalBytes > freeBytes)
            {
                Log(logCallback, string.Format("[空间警告] 主盘可用空间 {0}，选中文件总计 {1}（增量跳过项除外）。",
                    FormatUtilities.FormatBytes(freeBytes), FormatUtilities.FormatBytes(totalBytes)));
            }
            long secFreeBytes = -1;
            if (hasSecondary)
            {
                secFreeBytes = DiagnosticTargetFreeBytesOverride != long.MinValue
                    ? DiagnosticTargetFreeBytesOverride
                    : DriveService.GetDiskFreeBytes(normSecondaryMain);
                if (secFreeBytes >= 0 && totalBytes > secFreeBytes)
                {
                    Log(logCallback, string.Format("[空间警告] 副盘可用空间 {0}，选中文件总计 {1}（增量跳过项除外）。",
                        FormatUtilities.FormatBytes(secFreeBytes), FormatUtilities.FormatBytes(totalBytes)));
                }
            }
            long effectiveFreeBytes = freeBytes;
            if (hasSecondary && secFreeBytes >= 0)
            {
                effectiveFreeBytes = effectiveFreeBytes >= 0
                    ? Math.Min(effectiveFreeBytes, secFreeBytes)
                    : secFreeBytes;
            }
            int decoupledMaxJobs;
            long decoupledMaxBytes;
            DecideDecoupledBackpressureLimits(effectiveFreeBytes, out decoupledMaxJobs, out decoupledMaxBytes);

            bool primaryDirPreExisted = Directory.Exists(normTargetMain);
            try
            {
                Directory.CreateDirectory(normTargetMain);
            }
            catch (Exception ex)
            {
                res.Succeeded = false;
                res.ErrorCount = selectedItems.Count;
                res.ErrorMessage = "无法创建归档目标目录: " + ex.Message;
                for (int i = 0; i < selectedItems.Count; i++)
                {
                    MediaItem failedIt = selectedItems[i];
                    if (failedIt == null) continue;
                    SafeSetItemCopyError(failedIt, true);
                    SafeSetItemStatusBadge(failedIt, "目标目录不可写");
                    res.FailedItems.Add(failedIt);
                }
                Log(logCallback, "[错误] " + res.ErrorMessage);
                return res;
            }
            if (hasSecondary)
            {
                try
                {
                    Directory.CreateDirectory(normSecondaryMain);
                }
                catch (Exception ex)
                {
                    if (!primaryDirPreExisted)
                    {
                        try
                        {
                            if (Directory.Exists(normTargetMain) && Directory.GetFileSystemEntries(normTargetMain).Length == 0)
                                Directory.Delete(normTargetMain, false);
                        }
                        catch { }
                    }
                    res.Succeeded = false;
                    res.SecondaryErrorCount = selectedItems.Count;
                    res.ErrorMessage = "无法创建副盘镜像目录: " + ex.Message;
                    for (int i = 0; i < selectedItems.Count; i++)
                    {
                        MediaItem failedIt = selectedItems[i];
                        if (failedIt == null) continue;
                        SafeSetItemCopyError(failedIt, true);
                        SafeSetItemStatusBadge(failedIt, "副盘目录不可写");
                        res.FailedItems.Add(failedIt);
                    }
                    Log(logCallback, "[副盘错误] " + res.ErrorMessage);
                    return res;
                }
            }

            List<string> scopedMainDirs = FolderNaming.IsVolumeOrShareRoot(normTargetMain)
                ? CollectScopedTargetDirectories(normTargetMain, selectedItems, effRules)
                : null;
            int recoveredMainBaks;
            int cleanedMainParts;
            int cleanedMainStaleBaks;
            RecoverAndCleanupOrphanedTempFiles(
                normTargetMain,
                scopedMainDirs,
                cancelToken,
                out recoveredMainBaks,
                out cleanedMainParts,
                out cleanedMainStaleBaks);
            res.RecoveredBackupFilesCount += recoveredMainBaks;
            if (recoveredMainBaks > 0)
                Log(logCallback, string.Format("[灾难恢复] 已从主目录遗留备份恢复 {0} 个中断覆盖前的原文件 (*{1})。", recoveredMainBaks, TempBackupSuffix));
            if (cleanedMainParts > 0)
                Log(logCallback, string.Format("[清理] 已清理主目录遗留的 {0} 个未完成临时文件 (*{1})。", cleanedMainParts, TempPartSuffix));
            if (cleanedMainStaleBaks > 0)
                Log(logCallback, string.Format("[清理] 已清理主目录遗留的 {0} 个已完成覆盖备份 (*{1})。", cleanedMainStaleBaks, TempBackupSuffix));
            if (hasSecondary)
            {
                List<string> scopedSecDirs = FolderNaming.IsVolumeOrShareRoot(normSecondaryMain)
                    ? CollectScopedTargetDirectories(normSecondaryMain, selectedItems, effRules)
                    : null;
                int recoveredSecBaks;
                int cleanedSecParts;
                int cleanedSecStaleBaks;
                RecoverAndCleanupOrphanedTempFiles(
                    normSecondaryMain,
                    scopedSecDirs,
                    cancelToken,
                    out recoveredSecBaks,
                    out cleanedSecParts,
                    out cleanedSecStaleBaks);
                res.RecoveredBackupFilesCount += recoveredSecBaks;
                if (recoveredSecBaks > 0)
                    Log(logCallback, string.Format("[灾难恢复] 已从副盘遗留备份恢复 {0} 个中断覆盖前的原文件 (*{1})。", recoveredSecBaks, TempBackupSuffix));
                if (cleanedSecParts > 0)
                    Log(logCallback, string.Format("[清理] 已清理副盘遗留的 {0} 个未完成临时文件 (*{1})。", cleanedSecParts, TempPartSuffix));
                if (cleanedSecStaleBaks > 0)
                    Log(logCallback, string.Format("[清理] 已清理副盘遗留的 {0} 个已完成覆盖备份 (*{1})。", cleanedSecStaleBaks, TempBackupSuffix));
            }

            DateTime batchStartTime = DateTime.Now;
            Stopwatch totalSw = Stopwatch.StartNew();
            Stopwatch copyActiveSw = new Stopwatch();
            Stopwatch verifyActiveSw = new Stopwatch();
            Stopwatch dedupActiveSw = new Stopwatch();
            SlidingWindowSpeedMeter copyRateMeter = new SlidingWindowSpeedMeter(1.5, 0.12);
            SlidingWindowSpeedMeter verifyRateMeter = new SlidingWindowSpeedMeter(1.5, 0.12);
            SlidingWindowSpeedMeter dedupRateMeter = new SlidingWindowSpeedMeter(1.5, 0.12);
            long copiedSoFar = 0;
            DateTime lastUiReport = DateTime.MinValue;
            int totalCount = selectedItems.Count;
            HashSet<MediaItem> failedSet = new HashSet<MediaItem>();

            using (SHA256 probeSha = CreateFastSha256())
            {
                res.HashProviderName = probeSha.GetType().Name;
            }

            int poolMaxRetained = plannedWorkers <= 1 ? 3 : Math.Min(8, plannedWorkers * 2 + 1);
            CopyBufferPool bufferPool = new CopyBufferPool(BufferSize, poolMaxRetained);
            int nativePoolMax = Math.Max(6, Math.Max(plannedWorkers, Math.Max(1, decoupledVerifyWorkers)) * (hasSecondary ? 6 : 3));
            AlignedNativeBufferPool nativePool = new AlignedNativeBufferPool(AlignedNativeBufferPool.DefaultBufferSize, nativePoolMax);
            try
            {
            if (plannedWorkers >= 2 && sourceGroups.Count >= 2)
            {
                copiedSoFar = ExecuteConcurrentSourceGroups(
                    sourceGroups,
                    plannedWorkers,
                    scheduleSummary,
                    totalCount,
                    totalBytes,
                    normTargetMain,
                    normSecondaryMain,
                    hasSecondary,
                    isCut,
                    keepProtectedOnCut,
                    usePriWriteThrough,
                    useSecWriteThrough,
                    isFastMode,
                    bypassOsCacheOnVerify,
                    effRules,
                    totalSw,
                    bufferPool,
                    nativePool,
                    sourceIoOpts,
                    res,
                    failedSet,
                    cancelToken,
                    progressCallback,
                    logCallback);
            }
            else if (decoupledVerifyWorkers >= 1)
            {
                copiedSoFar = ExecuteSingleSourceDecoupledPipeline(
                    selectedItems,
                    decoupledVerifyWorkers,
                    decoupledMaxJobs,
                    decoupledMaxBytes,
                    scheduleSummary,
                    totalCount,
                    totalBytes,
                    normTargetMain,
                    normSecondaryMain,
                    hasSecondary,
                    isCut,
                    keepProtectedOnCut,
                    usePriWriteThrough,
                    useSecWriteThrough,
                    isFastMode,
                    bypassOsCacheOnVerify,
                    effRules,
                    totalSw,
                    bufferPool,
                    nativePool,
                    sourceIoOpts,
                    res,
                    failedSet,
                    cancelToken,
                    progressCallback,
                    logCallback);
            }
            else
            {
            HashSet<string> singleBatchWrittenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool useSeqDeferredBatch = isFastMode || useNasSafeBatch;
            HashSet<string> seqInFlightReservedPaths = useSeqDeferredBatch ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
            object seqPathLock = useSeqDeferredBatch ? new object() : null;
            List<PendingSlowFastJob> pendingFastBatch = isFastMode ? new List<PendingSlowFastJob>(FastSlowDiskBatchMaxFiles) : null;
            long pendingFastBatchBytes = 0;
            List<PendingSlowFastJob> pendingNasBatch = useNasSafeBatch ? new List<PendingSlowFastJob>(NasSafeBatchMaxFiles) : null;
            long pendingNasBatchBytes = 0;
            SourceCircuitBreakerState seqBreaker = new SourceCircuitBreakerState();
            int seqLastRetriedIdx = -1;
            bool seqLoopCompletedNormally = false;
            try
            {
            for (int i = 0; i < totalCount; i++)
            {
                if (cancelToken.IsCancellationRequested)
                {
                    res.WasAborted = true;
                    break;
                }

                MediaItem item = selectedItems[i];
                SafeSetItemCopyError(item, false);

                string relPath = (item != null && !string.IsNullOrEmpty(item.FileName)) ? item.FileName : "";
                string dstPath = "";
                bool identicalFound = false;
                bool willOverwritePrimary = false;
                string matchedHash = null;
                string suffixUsed = "";
                string finalDst = "";
                string finalRel = relPath;
                string finalSecDst = "";
                bool secIdenticalFound = true;
                bool willOverwriteSecondary = false;
                bool mayHavePrimaryPart = false;
                bool mayHaveSecondaryPart = false;
                string seqPrimaryReservedKey = null;
                string seqSecondaryReservedKey = null;
                DeferredWriteHandles currentDeferredHandles = null;

                try
                {
                    cancelToken.ThrowIfCancellationRequested();

                    relPath = item.GetTargetRelativePath(effRules);
                    dstPath = Path.Combine(normTargetMain, relPath);
                    finalDst = dstPath;
                    finalRel = relPath;
                    EnsurePathInsideRoot(normTargetMain, dstPath);
                    string dstDir = Path.GetDirectoryName(dstPath);
                    if (!string.IsNullOrEmpty(dstDir))
                        Directory.CreateDirectory(dstDir);

                    DateTime lastDedupReport = DateTime.MinValue;
                    long lastDedupBytes = 0;
                    Action<long, long> onDedupProgress = delegate(long dedupDone, long dedupTotal)
                    {
                        if (!dedupActiveSw.IsRunning)
                        {
                            dedupActiveSw.Start();
                            dedupRateMeter.StartSegment(dedupActiveSw.Elapsed.TotalSeconds);
                        }
                        if (dedupDone < lastDedupBytes) lastDedupBytes = 0;
                        long delta = dedupDone - lastDedupBytes;
                        lastDedupBytes = dedupDone;
                        double dedupNow = dedupActiveSw.Elapsed.TotalSeconds;
                        if (delta > 0) dedupRateMeter.Record(dedupNow, delta);

                        DateTime now = DateTime.UtcNow;
                        if ((now - lastDedupReport).TotalMilliseconds < 60 && dedupDone < dedupTotal)
                            return;
                        lastDedupReport = now;
                        double dpct = dedupTotal > 0 ? Math.Min(100.0, 100.0 * dedupDone / dedupTotal) : 100.0;
                        double dSpeed = dedupRateMeter.GetBytesPerSecond(dedupNow);
                        ReportProgress(progressCallback, new CopyProgressSnapshot
                        {
                            State = "running",
                            CurrentPhase = "dedup",
                            CurrentIndex = i + 1,
                            TotalFiles = totalCount,
                            BytesCopied = copiedSoFar + (long)Math.Round(pendingFastBatchBytes * 0.9) + (long)Math.Round(pendingNasBatchBytes * 0.5),
                            TotalBytes = totalBytes,
                            CurrentFileName = item.FileName,
                            CurrentFilePercent = dpct,
                            SpeedBytesPerSec = dSpeed,
                            CopySpeedBytesPerSec = copyRateMeter.GetBytesPerSecond(copyActiveSw.Elapsed.TotalSeconds),
                            VerifySpeedBytesPerSec = verifyRateMeter.GetBytesPerSecond(verifyActiveSw.Elapsed.TotalSeconds),
                            EtaSeconds = -1,
                            SuccessCount = res.SuccessCount,
                            SkippedCount = res.SkippedCount,
                            ErrorCount = res.ErrorCount,
                            StatusMessage = string.Format("正在比对增量哈希 ({0}/{1}): {2}", i + 1, totalCount, item.FileName)
                        });
                    };

                    if (AreSameFilePath(item.SourcePath, dstPath))
                        throw new IOException("源文件路径与归档目标路径完全相同，已中止写入以防覆盖或误删原件。");

                    DedupSourceCache dedupCache = new DedupSourceCache();
                    try
                    {
                        finalDst = ResolveTargetPathAndCheckIdentical(
                            item.SourcePath, dstPath, out identicalFound, out matchedHash, out suffixUsed,
                            cancelToken, onDedupProgress, bufferPool, seqInFlightReservedPaths, seqPathLock, out seqPrimaryReservedKey,
                            effRules.DuplicatePolicy, singleBatchWrittenPaths, out willOverwritePrimary, sourceIoOpts, dedupCache);
                    }
                    finally
                    {
                        if (dedupActiveSw.IsRunning) dedupActiveSw.Stop();
                    }

                    EnsurePathInsideRoot(normTargetMain, finalDst);
                    if (AreSameFilePath(item.SourcePath, finalDst))
                        throw new IOException("源文件路径与归档目标路径完全相同，已中止写入以防覆盖或误删原件。");

                    finalRel = MakeRelativePath(normTargetMain, finalDst);
                    if (willOverwritePrimary)
                    {
                        Log(logCallback, string.Format("[校验覆写] 目标已有同名文件，将先校验后原子替换：{0}", finalRel));
                    }
                    else if (!string.IsNullOrEmpty(suffixUsed))
                    {
                        Log(logCallback, string.Format("[防覆盖自动重命名] {0} -> {1}", relPath, finalRel));
                    }

                    string preSecondaryErr = null;
                    if (hasSecondary)
                    {
                        string secCand = Path.Combine(normSecondaryMain, finalRel);
                        EnsurePathInsideRoot(normSecondaryMain, secCand);
                        if (AreSameFilePath(item.SourcePath, secCand))
                        {
                            preSecondaryErr = "副盘目标文件路径与源文件完全相同，已拦截写入以防覆盖原件。";
                            secIdenticalFound = false;
                        }
                        else
                        {
                            string secDir = Path.GetDirectoryName(secCand);
                            if (!string.IsNullOrEmpty(secDir))
                            {
                                try { Directory.CreateDirectory(secDir); } catch { }
                            }
                            string secHash;
                            string secSuffix;
                            try
                            {
                                finalSecDst = ResolveTargetPathAndCheckIdentical(
                                    item.SourcePath, secCand, out secIdenticalFound, out secHash, out secSuffix,
                                    cancelToken, onDedupProgress, bufferPool, seqInFlightReservedPaths, seqPathLock, out seqSecondaryReservedKey,
                                    effRules.DuplicatePolicy, singleBatchWrittenPaths, out willOverwriteSecondary, sourceIoOpts, dedupCache);
                            }
                            finally
                            {
                                if (dedupActiveSw.IsRunning) dedupActiveSw.Stop();
                            }
                            if (AreSameFilePath(item.SourcePath, finalSecDst) || !IsPathInsideRoot(normSecondaryMain, finalSecDst))
                            {
                                preSecondaryErr = "副盘目标文件路径与源文件相同或越界，已拦截写入以防覆盖原件。";
                                secIdenticalFound = false;
                            }
                            else if (willOverwriteSecondary)
                            {
                                Log(logCallback, string.Format("[副盘校验覆写] {0}", MakeRelativePath(normSecondaryMain, finalSecDst)));
                            }
                            else if (!string.IsNullOrEmpty(secSuffix))
                            {
                                Log(logCallback, string.Format("[副盘防覆盖重命名] {0} -> {1}", finalRel, MakeRelativePath(normSecondaryMain, finalSecDst)));
                            }
                        }
                    }

                    res.DedupQuickRejectedCount += dedupCache.QuickRejectedCount;
                    res.DedupSourceHashReusedCount += dedupCache.SourceHashReusedCount;

                    string secondaryErr = preSecondaryErr;
                    string finalHash;
                    bool secOk = string.IsNullOrEmpty(preSecondaryErr);
                    bool keepLockedSource = isCut && keepProtectedOnCut && IsItemProtected(item);

                    if (identicalFound && (!hasSecondary || (secOk && secIdenticalFound)))
                    {
                        ReleaseReservedPath(seqInFlightReservedPaths, seqPathLock, ref seqPrimaryReservedKey);
                        ReleaseReservedPath(seqInFlightReservedPaths, seqPathLock, ref seqSecondaryReservedKey);
                        bool hasVoice = item.HasVoiceMemo && File.Exists(item.PairedVoicePath) && !cancelToken.IsCancellationRequested;
                        bool keepVoiceSource = isCut && keepProtectedOnCut && (keepLockedSource || IsPathReadOnly(item.PairedVoicePath));
                        bool voiceOk = true;
                        bool voiceDeleteDeferred = false;
                        ManifestEntry wavEntry = null;
                        if (hasVoice)
                        {
                            voiceOk = ProcessPairedVoiceMemo(
                                item.PairedVoicePath,
                                finalDst,
                                normTargetMain,
                                hasSecondary ? normSecondaryMain : null,
                                suffixUsed,
                                isCut,
                                keepVoiceSource,
                                usePriWriteThrough,
                                useSecWriteThrough,
                                isFastMode,
                                bypassOsCacheOnVerify,
                                bufferPool,
                                nativePool,
                                res,
                                ref copiedSoFar,
                                cancelToken,
                                logCallback,
                                seqInFlightReservedPaths,
                                seqPathLock,
                                null,
                                null,
                                effRules.DuplicatePolicy,
                                singleBatchWrittenPaths,
                                true,
                                out voiceDeleteDeferred,
                                out wavEntry,
                                sourceIoOpts);
                            if (!voiceOk)
                            {
                                SafeSetItemCopyError(item, true);
                                if (failedSet.Add(item))
                                    res.FailedItems.Add(item);
                            }
                        }

                        bool sourceDeleteFailed = false;
                        bool voiceDeleteFailed = false;
                        if (isCut && voiceOk && !cancelToken.IsCancellationRequested)
                        {
                            if (keepLockedSource)
                                res.ProtectedKeptCount++;
                            else
                            {
                                try
                                {
                                    DeleteSourceWithRetry(item.SourcePath);
                                }
                                catch (Exception exDel)
                                {
                                    sourceDeleteFailed = true;
                                    res.ErrorCount++;
                                    SafeSetItemCopyError(item, true);
                                    if (failedSet.Add(item))
                                        res.FailedItems.Add(item);
                                    Log(logCallback, string.Format("[安全剪切提示] 目标已校验一致，但移除源卡文件失败 ({0}): {1}", item.FileName, exDel.Message));
                                }
                            }
                            if (voiceDeleteDeferred && !keepVoiceSource)
                            {
                                if (sourceDeleteFailed)
                                {
                                    if (wavEntry != null && (wavEntry.Status == "WAV_MOVED" || wavEntry.Status == "WAV_MOVED_FAST_NO_READBACK"))
                                        wavEntry.Status = isFastMode ? "WAV_COPIED_FAST_NO_READBACK" : "WAV_COPIED";
                                }
                                else
                                {
                                    try { DeleteSourceWithRetry(item.PairedVoicePath); }
                                    catch (Exception exVDel)
                                    {
                                        voiceDeleteFailed = true;
                                        res.ErrorCount++;
                                        SafeSetItemCopyError(item, true);
                                        if (failedSet.Add(item))
                                            res.FailedItems.Add(item);
                                        if (wavEntry != null)
                                            wavEntry.Status = "WAV_SOURCE_DELETE_FAILED";
                                        Log(logCallback, string.Format("[安全剪切提示] 移除配对语音失败 ({0}): {1}", Path.GetFileName(item.PairedVoicePath), exVDel.Message));
                                    }
                                }
                            }
                        }

                        copiedSoFar += item.SizeBytes;
                        res.SkippedCount++;
                        SafeSetItemStatusBadge(item, sourceDeleteFailed
                            ? "已校验跳过(移除源卡失败)"
                            : (voiceDeleteFailed
                                ? "已校验跳过(移除配对语音失败)"
                                : (!voiceOk
                                    ? "已跳过·配对语音异常"
                                    : (isCut
                                        ? (keepLockedSource ? "已校验跳过(保留加锁原件)" : "已校验跳过(移除源卡)")
                                        : "已跳过(校验一致)"))));
                        res.Entries.Add(new ManifestEntry
                        {
                            RelPath = finalRel,
                            TargetFullPath = finalDst,
                            SecondaryFullPath = finalSecDst,
                            Sha256 = matchedHash,
                            SizeBytes = item.SizeBytes,
                            Status = sourceDeleteFailed ? "SKIPPED_SOURCE_DELETE_FAILED" : ((isCut && keepLockedSource) ? "SKIPPED_LOCKED_KEPT" : "SKIPPED_IDENTICAL"),
                            SecondaryStatus = hasSecondary ? "SECONDARY_SKIPPED" : ""
                        });
                        if (wavEntry != null)
                            res.Entries.Add(wavEntry);
                        TrackCopiedVideoRaw(item, finalDst, res.CopiedVideoRawPaths);
                        TrackCopiedPixelShift(item, finalDst, res.CopiedPixelShiftPaths);
                        seqBreaker.RecordHealthyItem();
                    }
                    else if (isFastMode && !(!identicalFound && willOverwritePrimary) && !(hasSecondary && secOk && !secIdenticalFound && willOverwriteSecondary))
                    {
                        // Fast mode on HDD/SD/non-SSD (or single-file fast):
                        // Write continuously without per-file Flush(true) stalls; batch Flush(true) + atomic commit every 16 files / 512 MB and at job tail.
                        bool needPrimaryWrite = !identicalFound;
                        bool needSecondaryWrite = hasSecondary && secOk && !secIdenticalFound;
                        mayHavePrimaryPart = needPrimaryWrite;
                        mayHaveSecondaryPart = needSecondaryWrite;

                        string copySecondaryErr;
                        long actualCopiedBytes;
                        long lastFileCopyBytes = 0;
                        finalHash = WriteDestinationsAndComputeSourceHash(
                            item.SourcePath,
                            finalDst,
                            needPrimaryWrite,
                            finalSecDst,
                            needSecondaryWrite,
                            usePriWriteThrough,
                            useSecWriteThrough,
                            true,
                            copyActiveSw,
                            copyRateMeter,
                            bufferPool,
                            cancelToken,
                            delegate(long fileBytesDone, double speedBps)
                            {
                                long delta = fileBytesDone - lastFileCopyBytes;
                                double copyNow = copyActiveSw.Elapsed.TotalSeconds;
                                if (delta > 0)
                                {
                                    lastFileCopyBytes = fileBytesDone;
                                    copyRateMeter.Record(copyNow, delta);
                                }

                                DateTime now = DateTime.UtcNow;
                                if ((now - lastUiReport).TotalMilliseconds >= 60 || fileBytesDone == item.SizeBytes)
                                {
                                    lastUiReport = now;
                                    double fraction = item.SizeBytes > 0 ? Math.Min(1.0, (double)fileBytesDone / item.SizeBytes) : 1.0;
                                    long overallDone = copiedSoFar + (long)Math.Round((pendingFastBatchBytes + fileBytesDone) * 0.9);
                                    if (totalBytes > 0 && overallDone > totalBytes) overallDone = totalBytes;

                                    double curCopyBps = copyRateMeter.GetBytesPerSecond(copyNow);
                                    if (curCopyBps <= 1.0) curCopyBps = speedBps;
                                    long remBytes = Math.Max(0L, totalBytes - copiedSoFar - pendingFastBatchBytes - fileBytesDone);
                                    double eta = curCopyBps > 1024.0 ? (remBytes / curCopyBps) : -1.0;

                                    ReportProgress(progressCallback, new CopyProgressSnapshot
                                    {
                                        State = "running",
                                        CurrentPhase = "copy",
                                        CurrentIndex = i + 1,
                                        TotalFiles = totalCount,
                                        BytesCopied = overallDone,
                                        TotalBytes = totalBytes,
                                        CurrentFileName = item.FileName,
                                        CurrentFilePercent = 90.0 * fraction,
                                        SpeedBytesPerSec = curCopyBps,
                                        CopySpeedBytesPerSec = curCopyBps,
                                        VerifySpeedBytesPerSec = 0,
                                        EtaSeconds = eta,
                                        SuccessCount = res.SuccessCount,
                                        SkippedCount = res.SkippedCount,
                                        ErrorCount = res.ErrorCount,
                                        ScheduleSummary = scheduleSummary,
                                        StatusMessage = string.Format(hasSecondary ? "正在双盘高速镜像写入 ({0}/{1}): {2}" : "正在高速写入归档 ({0}/{1}): {2}",
                                            i + 1, totalCount, item.FileName)
                                    });
                                }
                            },
                            out copySecondaryErr,
                            out actualCopiedBytes,
                            out currentDeferredHandles,
                            sourceIoOpts);

                        long verifiedSizeBytes = (needPrimaryWrite && actualCopiedBytes >= 0) ? actualCopiedBytes : item.SizeBytes;
                        if (string.IsNullOrEmpty(secondaryErr) && !string.IsNullOrEmpty(copySecondaryErr))
                            secondaryErr = copySecondaryErr;
                        if (string.IsNullOrEmpty(finalHash))
                            finalHash = matchedHash ?? "";

                        PendingSlowFastJob pendingJob = new PendingSlowFastJob
                        {
                            Item = item,
                            FinalDst = finalDst,
                            FinalRel = finalRel,
                            FinalSecDst = finalSecDst,
                            SuffixUsed = suffixUsed,
                            FinalHash = finalHash,
                            SecondaryErr = secondaryErr,
                            NeedPrimaryWrite = needPrimaryWrite,
                            NeedSecondaryWrite = needSecondaryWrite && string.IsNullOrEmpty(secondaryErr),
                            IdenticalFound = identicalFound,
                            SecIdenticalFound = secIdenticalFound,
                            WillOverwritePrimary = willOverwritePrimary,
                            WillOverwriteSecondary = willOverwriteSecondary,
                            KeepLockedSource = keepLockedSource,
                            VerifiedSizeBytes = verifiedSizeBytes,
                            PrimaryReservedKey = seqPrimaryReservedKey,
                            SecondaryReservedKey = seqSecondaryReservedKey,
                            DeferredHandles = currentDeferredHandles
                        };
                        currentDeferredHandles = null;
                        seqPrimaryReservedKey = null;
                        seqSecondaryReservedKey = null;
                        mayHavePrimaryPart = false;
                        mayHaveSecondaryPart = false;

                        pendingFastBatch.Add(pendingJob);
                        pendingFastBatchBytes += Math.Max(0L, verifiedSizeBytes);
                        seqBreaker.RecordHealthyItem();

                        if (pendingFastBatch.Count >= FastSlowDiskBatchMaxFiles || pendingFastBatchBytes >= FastSlowDiskBatchMaxBytes)
                        {
                            FlushSlowFastBatch(
                                pendingFastBatch,
                                ref pendingFastBatchBytes,
                                false,
                                normTargetMain,
                                normSecondaryMain,
                                hasSecondary,
                                isCut,
                                keepProtectedOnCut,
                                usePriWriteThrough,
                                useSecWriteThrough,
                                effRules,
                                bufferPool,
                                nativePool,
                                sourceIoOpts,
                                seqInFlightReservedPaths,
                                seqPathLock,
                                singleBatchWrittenPaths,
                                res,
                                failedSet,
                                ref copiedSoFar,
                                totalBytes,
                                i + 1,
                                totalCount,
                                scheduleSummary,
                                cancelToken,
                                progressCallback,
                                logCallback);
                            if (res.WasAborted)
                                break;
                        }
                    }
                    else if (useNasSafeBatch)
                    {
                        // NAS / SMB Safe Mode batching:
                        // Stream up to 16 files / 256 MB continuously to .puddingpart without per-file Flush(true) stalls
                        // or Samba SetLength zero-fill, then coalesce parallel Flush(true) + sequential depth-2 physical SHA-256 read-back & commit.
                        bool needPrimaryWrite = !identicalFound;
                        bool needSecondaryWrite = hasSecondary && secOk && !secIdenticalFound;
                        mayHavePrimaryPart = needPrimaryWrite;
                        mayHaveSecondaryPart = needSecondaryWrite;

                        string copySecondaryErr;
                        long actualCopiedBytes;
                        long lastFileCopyBytes = 0;
                        finalHash = WriteDestinationsAndComputeSourceHash(
                            item.SourcePath,
                            finalDst,
                            needPrimaryWrite,
                            finalSecDst,
                            needSecondaryWrite,
                            usePriWriteThrough,
                            useSecWriteThrough,
                            true,
                            copyActiveSw,
                            copyRateMeter,
                            bufferPool,
                            cancelToken,
                            delegate(long fileBytesDone, double speedBps)
                            {
                                long delta = fileBytesDone - lastFileCopyBytes;
                                double copyNow = copyActiveSw.Elapsed.TotalSeconds;
                                if (delta > 0)
                                {
                                    lastFileCopyBytes = fileBytesDone;
                                    copyRateMeter.Record(copyNow, delta);
                                }

                                DateTime now = DateTime.UtcNow;
                                if ((now - lastUiReport).TotalMilliseconds >= 60 || fileBytesDone == item.SizeBytes)
                                {
                                    lastUiReport = now;
                                    double fraction = item.SizeBytes > 0 ? Math.Min(1.0, (double)fileBytesDone / item.SizeBytes) : 1.0;
                                    long overallDone = copiedSoFar + (long)Math.Round((pendingNasBatchBytes + fileBytesDone) * 0.5);
                                    if (totalBytes > 0 && overallDone > totalBytes) overallDone = totalBytes;

                                    double curCopyBps = copyRateMeter.GetBytesPerSecond(copyNow);
                                    if (curCopyBps <= 1.0) curCopyBps = speedBps;
                                    double curVerifyBps = verifyRateMeter.GetBytesPerSecond(verifyActiveSw.Elapsed.TotalSeconds);
                                    long remCopy = Math.Max(0L, totalBytes - copiedSoFar - pendingNasBatchBytes - fileBytesDone);
                                    long remVerify = Math.Max(0L, totalBytes - copiedSoFar);
                                    double estVerifyBps = curVerifyBps > 1024.0 ? curVerifyBps : curCopyBps;
                                    double eta = curCopyBps > 1024.0
                                        ? ((remCopy / curCopyBps) + (estVerifyBps > 1024.0 ? (remVerify / estVerifyBps) : 0.0))
                                        : -1.0;

                                    ReportProgress(progressCallback, new CopyProgressSnapshot
                                    {
                                        State = "running",
                                        CurrentPhase = "copy",
                                        CurrentIndex = i + 1,
                                        TotalFiles = totalCount,
                                        BytesCopied = overallDone,
                                        TotalBytes = totalBytes,
                                        CurrentFileName = item.FileName,
                                        CurrentFilePercent = 50.0 * fraction,
                                        SpeedBytesPerSec = curCopyBps,
                                        CopySpeedBytesPerSec = curCopyBps,
                                        VerifySpeedBytesPerSec = curVerifyBps,
                                        EtaSeconds = eta,
                                        SuccessCount = res.SuccessCount,
                                        SkippedCount = res.SkippedCount,
                                        ErrorCount = res.ErrorCount,
                                        ScheduleSummary = scheduleSummary,
                                        StatusMessage = string.Format(hasSecondary ? "正在双盘写入归档 ({0}/{1}): {2}" : "正在批量写入 NAS ({0}/{1}): {2}",
                                            i + 1, totalCount, item.FileName)
                                    });
                                }
                            },
                            out copySecondaryErr,
                            out actualCopiedBytes,
                            out currentDeferredHandles,
                            sourceIoOpts);

                        long verifiedSizeBytes = (needPrimaryWrite && actualCopiedBytes >= 0) ? actualCopiedBytes : item.SizeBytes;
                        if (string.IsNullOrEmpty(secondaryErr) && !string.IsNullOrEmpty(copySecondaryErr))
                            secondaryErr = copySecondaryErr;
                        if (string.IsNullOrEmpty(finalHash))
                            finalHash = matchedHash ?? "";

                        PendingSlowFastJob pendingJob = new PendingSlowFastJob
                        {
                            Item = item,
                            FinalDst = finalDst,
                            FinalRel = finalRel,
                            FinalSecDst = finalSecDst,
                            SuffixUsed = suffixUsed,
                            FinalHash = finalHash,
                            SecondaryErr = secondaryErr,
                            NeedPrimaryWrite = needPrimaryWrite,
                            NeedSecondaryWrite = needSecondaryWrite && string.IsNullOrEmpty(secondaryErr),
                            IdenticalFound = identicalFound,
                            SecIdenticalFound = secIdenticalFound,
                            WillOverwritePrimary = willOverwritePrimary,
                            WillOverwriteSecondary = willOverwriteSecondary,
                            KeepLockedSource = keepLockedSource,
                            VerifiedSizeBytes = verifiedSizeBytes,
                            PrimaryReservedKey = seqPrimaryReservedKey,
                            SecondaryReservedKey = seqSecondaryReservedKey,
                            DeferredHandles = currentDeferredHandles
                        };
                        currentDeferredHandles = null;
                        seqPrimaryReservedKey = null;
                        seqSecondaryReservedKey = null;
                        mayHavePrimaryPart = false;
                        mayHaveSecondaryPart = false;

                        pendingNasBatch.Add(pendingJob);
                        pendingNasBatchBytes += Math.Max(0L, verifiedSizeBytes);
                        seqBreaker.RecordHealthyItem();

                        if (pendingNasBatch.Count >= NasSafeBatchMaxFiles || pendingNasBatchBytes >= NasSafeBatchMaxBytes)
                        {
                            FlushVerifyAndCommitNasSafeBatch(
                                pendingNasBatch,
                                ref pendingNasBatchBytes,
                                false,
                                normTargetMain,
                                normSecondaryMain,
                                hasSecondary,
                                isCut,
                                keepProtectedOnCut,
                                usePriWriteThrough,
                                useSecWriteThrough,
                                bypassOsCacheOnVerify,
                                effRules,
                                copyActiveSw,
                                verifyActiveSw,
                                copyRateMeter,
                                verifyRateMeter,
                                bufferPool,
                                nativePool,
                                sourceIoOpts,
                                seqInFlightReservedPaths,
                                seqPathLock,
                                singleBatchWrittenPaths,
                                res,
                                failedSet,
                                ref copiedSoFar,
                                totalBytes,
                                i + 1,
                                totalCount,
                                scheduleSummary,
                                cancelToken,
                                progressCallback,
                                logCallback);
                            if (res.WasAborted)
                                break;
                        }
                    }
                    else
                    {
                        mayHavePrimaryPart = !identicalFound;
                        mayHaveSecondaryPart = hasSecondary && secOk && !secIdenticalFound;

                        string copySecondaryErr;
                        long actualCopiedBytes;
                        long lastFileCopyBytes = 0;
                        long lastFileVerifyBytes = 0;
                        finalHash = CopyAndVerifyDestinations(
                            item.SourcePath,
                            finalDst,
                            !identicalFound,
                            finalSecDst,
                            hasSecondary && secOk && !secIdenticalFound,
                            usePriWriteThrough,
                            useSecWriteThrough,
                            false,
                            bypassOsCacheOnVerify,
                            copyActiveSw,
                            verifyActiveSw,
                            copyRateMeter,
                            verifyRateMeter,
                            bufferPool,
                            nativePool,
                            cancelToken,
                            delegate(long fileBytesDone, double speedBps)
                            {
                                long delta = fileBytesDone - lastFileCopyBytes;
                                double copyNow = copyActiveSw.Elapsed.TotalSeconds;
                                if (delta > 0)
                                {
                                    lastFileCopyBytes = fileBytesDone;
                                    copyRateMeter.Record(copyNow, delta);
                                }

                                DateTime now = DateTime.UtcNow;
                                if ((now - lastUiReport).TotalMilliseconds >= 60 || fileBytesDone == item.SizeBytes)
                                {
                                    lastUiReport = now;
                                    double fraction = item.SizeBytes > 0 ? Math.Min(1.0, (double)fileBytesDone / item.SizeBytes) : 1.0;
                                    long weightedDone = (long)Math.Round(item.SizeBytes * 0.5 * fraction);
                                    long overallDone = copiedSoFar + weightedDone;

                                    double curCopyBps = copyRateMeter.GetBytesPerSecond(copyNow);
                                    if (curCopyBps <= 1.0) curCopyBps = speedBps;
                                    double curVerifyBps = verifyRateMeter.GetBytesPerSecond(verifyActiveSw.Elapsed.TotalSeconds);

                                    long remCopy = Math.Max(0L, totalBytes - copiedSoFar - fileBytesDone);
                                    long remVerify = Math.Max(0L, totalBytes - copiedSoFar);
                                    double estVerifyBps = curVerifyBps > 1024.0 ? curVerifyBps : (curCopyBps * 1.5);
                                    double eta = curCopyBps > 1024.0
                                        ? ((remCopy / curCopyBps) + (estVerifyBps > 1024.0 ? (remVerify / estVerifyBps) : 0.0))
                                        : -1.0;
                                    double fpct = 50.0 * fraction;

                                    ReportProgress(progressCallback, new CopyProgressSnapshot
                                    {
                                        State = "running",
                                        CurrentPhase = "copy",
                                        CurrentIndex = i + 1,
                                        TotalFiles = totalCount,
                                        BytesCopied = overallDone,
                                        TotalBytes = totalBytes,
                                        CurrentFileName = item.FileName,
                                        CurrentFilePercent = fpct,
                                        SpeedBytesPerSec = curCopyBps,
                                        CopySpeedBytesPerSec = curCopyBps,
                                        VerifySpeedBytesPerSec = curVerifyBps,
                                        EtaSeconds = eta,
                                        SuccessCount = res.SuccessCount,
                                        SkippedCount = res.SkippedCount,
                                        ErrorCount = res.ErrorCount,
                                        StatusMessage = string.Format(hasSecondary ? "正在双盘镜像写入 ({0}/{1}): {2}" : "正在写入归档 ({0}/{1}): {2}",
                                            i + 1, totalCount, item.FileName)
                                    });
                                }
                            },
                            delegate(long verifyBytesDone, double verifySpeedBps)
                            {
                                long delta = verifyBytesDone - lastFileVerifyBytes;
                                double verifyNow = verifyActiveSw.Elapsed.TotalSeconds;
                                if (delta > 0)
                                {
                                    lastFileVerifyBytes = verifyBytesDone;
                                    verifyRateMeter.Record(verifyNow, delta);
                                }

                                DateTime now = DateTime.UtcNow;
                                if ((now - lastUiReport).TotalMilliseconds >= 60 || verifyBytesDone == item.SizeBytes)
                                {
                                    lastUiReport = now;
                                    double fraction = item.SizeBytes > 0 ? Math.Min(1.0, (double)verifyBytesDone / item.SizeBytes) : 1.0;
                                    long weightedDone = (long)Math.Round(item.SizeBytes * (0.5 + 0.5 * fraction));
                                    long overallDone = copiedSoFar + weightedDone;

                                    double curVerifyBps = verifyRateMeter.GetBytesPerSecond(verifyNow);
                                    if (curVerifyBps <= 1.0) curVerifyBps = verifySpeedBps;
                                    double curCopyBps = copyRateMeter.GetBytesPerSecond(copyActiveSw.Elapsed.TotalSeconds);

                                    long remCopy = Math.Max(0L, totalBytes - copiedSoFar - item.SizeBytes);
                                    long remVerify = Math.Max(0L, totalBytes - copiedSoFar - verifyBytesDone);
                                    double estCopyBps = curCopyBps > 1024.0 ? curCopyBps : curVerifyBps;
                                    double eta = curVerifyBps > 1024.0
                                        ? ((estCopyBps > 1024.0 ? (remCopy / estCopyBps) : 0.0) + (remVerify / curVerifyBps))
                                        : -1.0;
                                    double fpct = 50.0 + 50.0 * fraction;

                                    ReportProgress(progressCallback, new CopyProgressSnapshot
                                    {
                                        State = "running",
                                        CurrentPhase = "verify",
                                        CurrentIndex = i + 1,
                                        TotalFiles = totalCount,
                                        BytesCopied = overallDone,
                                        TotalBytes = totalBytes,
                                        CurrentFileName = item.FileName,
                                        CurrentFilePercent = fpct,
                                        SpeedBytesPerSec = curVerifyBps,
                                        CopySpeedBytesPerSec = curCopyBps,
                                        VerifySpeedBytesPerSec = curVerifyBps,
                                        EtaSeconds = eta,
                                        SuccessCount = res.SuccessCount,
                                        SkippedCount = res.SkippedCount,
                                        ErrorCount = res.ErrorCount,
                                        StatusMessage = string.Format(hasSecondary ? "正在双盘并行校验 SHA-256 ({0}/{1}): {2}" : "正在回读校验 SHA-256 ({0}/{1}): {2}",
                                            i + 1, totalCount, item.FileName)
                                    });
                                }
                            },
                            out copySecondaryErr,
                            out actualCopiedBytes,
                            sourceIoOpts);

                        long verifiedSizeBytes = (!identicalFound && actualCopiedBytes >= 0) ? actualCopiedBytes : item.SizeBytes;
                        if (string.IsNullOrEmpty(secondaryErr) && !string.IsNullOrEmpty(copySecondaryErr))
                            secondaryErr = copySecondaryErr;

                        if (string.IsNullOrEmpty(finalHash))
                            finalHash = matchedHash ?? "";

                        if (hasSecondary && !string.IsNullOrEmpty(secondaryErr))
                        {
                            secOk = false;
                            res.SecondaryErrorCount++;
                            SafeSetItemCopyError(item, true);
                            if (failedSet.Add(item))
                                res.FailedItems.Add(item);
                            Log(logCallback, string.Format("[副盘失败] {0}: {1}", item.FileName, secondaryErr));
                            if (isCut)
                                Log(logCallback, "[安全剪切保护] 因副盘备份失败，已保留原卡文件: " + item.FileName);
                        }

                        // Release target reservations now that main/secondary files are committed
                        ReleaseReservedPath(seqInFlightReservedPaths, seqPathLock, ref seqPrimaryReservedKey);
                        ReleaseReservedPath(seqInFlightReservedPaths, seqPathLock, ref seqSecondaryReservedKey);

                        // Process paired voice memo (.WAV) BEFORE deleting main source so Safe-Cut never leaves an orphaned WAV or deletes prematurely
                        bool voiceOk = true;
                        bool voiceDeleteDeferred = false;
                        ManifestEntry wavEntry = null;
                        bool keepVoiceSource = isCut && keepProtectedOnCut && (keepLockedSource || IsPathReadOnly(item.PairedVoicePath));
                        if (item.HasVoiceMemo && File.Exists(item.PairedVoicePath) && !cancelToken.IsCancellationRequested)
                        {
                            voiceOk = ProcessPairedVoiceMemo(
                                item.PairedVoicePath,
                                finalDst,
                                normTargetMain,
                                hasSecondary ? normSecondaryMain : null,
                                suffixUsed,
                                isCut && secOk,
                                keepVoiceSource,
                                usePriWriteThrough,
                                useSecWriteThrough,
                                false,
                                bypassOsCacheOnVerify,
                                bufferPool,
                                nativePool,
                                res,
                                ref copiedSoFar,
                                cancelToken,
                                logCallback,
                                seqInFlightReservedPaths,
                                seqPathLock,
                                null,
                                null,
                                effRules.DuplicatePolicy,
                                singleBatchWrittenPaths,
                                true,
                                out voiceDeleteDeferred,
                                out wavEntry,
                                sourceIoOpts);
                            if (!voiceOk)
                            {
                                SafeSetItemCopyError(item, true);
                                if (failedSet.Add(item))
                                    res.FailedItems.Add(item);
                            }
                        }

                        bool sourceDeleteFailed = false;
                        bool voiceDeleteFailed = false;
                        if (isCut && secOk && voiceOk && !cancelToken.IsCancellationRequested)
                        {
                            if (keepLockedSource)
                                res.ProtectedKeptCount++;
                            else
                            {
                                try
                                {
                                    DeleteSourceWithRetry(item.SourcePath);
                                }
                                catch (Exception exDel)
                                {
                                    sourceDeleteFailed = true;
                                    res.ErrorCount++;
                                    SafeSetItemCopyError(item, true);
                                    if (failedSet.Add(item))
                                        res.FailedItems.Add(item);
                                    Log(logCallback, string.Format("[安全剪切提示] 目标已校验写入，但删除源文件失败 ({0}): {1}", item.FileName, exDel.Message));
                                }
                            }
                            if (voiceDeleteDeferred && !keepVoiceSource)
                            {
                                if (sourceDeleteFailed)
                                {
                                    if (wavEntry != null && wavEntry.Status == "WAV_MOVED")
                                        wavEntry.Status = "WAV_COPIED";
                                }
                                else
                                {
                                    try { DeleteSourceWithRetry(item.PairedVoicePath); }
                                    catch (Exception exVDel)
                                    {
                                        voiceDeleteFailed = true;
                                        res.ErrorCount++;
                                        SafeSetItemCopyError(item, true);
                                        if (failedSet.Add(item))
                                            res.FailedItems.Add(item);
                                        if (wavEntry != null)
                                            wavEntry.Status = "WAV_SOURCE_DELETE_FAILED";
                                        Log(logCallback, string.Format("[安全剪切提示] 移除配对语音失败 ({0}): {1}", Path.GetFileName(item.PairedVoicePath), exVDel.Message));
                                    }
                                }
                            }
                        }

                        copiedSoFar += verifiedSizeBytes;
                        if (identicalFound)
                            res.SkippedCount++;
                        else
                            res.SuccessCount++;

                        SafeSetItemStatusBadge(item, FormatItemStatusBadge(
                            false,
                            hasSecondary,
                            secOk,
                            secondaryErr,
                            voiceOk,
                            sourceDeleteFailed,
                            voiceDeleteFailed,
                            identicalFound,
                            willOverwritePrimary,
                            isCut,
                            keepLockedSource));

                        res.Entries.Add(new ManifestEntry
                        {
                            RelPath = finalRel,
                            TargetFullPath = finalDst,
                            SecondaryFullPath = finalSecDst,
                            Sha256 = finalHash,
                            SizeBytes = verifiedSizeBytes,
                            Status = FormatManifestStatus(false, sourceDeleteFailed, identicalFound, willOverwritePrimary, isCut, secOk, voiceOk, keepLockedSource),
                            SecondaryStatus = FormatSecondaryManifestStatus(hasSecondary, secOk, secIdenticalFound, willOverwriteSecondary, false)
                        });
                        if (wavEntry != null)
                            res.Entries.Add(wavEntry);
                        TrackCopiedVideoRaw(item, finalDst, res.CopiedVideoRawPaths);
                        TrackCopiedPixelShift(item, finalDst, res.CopiedPixelShiftPaths);
                        seqBreaker.RecordHealthyItem();
                    }
                }
                catch (OperationCanceledException)
                {
                    if (currentDeferredHandles != null) { currentDeferredHandles.Dispose(); currentDeferredHandles = null; }
                    if (mayHavePrimaryPart) TryDeletePartial(finalDst + TempPartSuffix);
                    if (mayHaveSecondaryPart) TryDeletePartial(finalSecDst + TempPartSuffix);
                    ReleaseReservedPath(seqInFlightReservedPaths, seqPathLock, ref seqPrimaryReservedKey);
                    ReleaseReservedPath(seqInFlightReservedPaths, seqPathLock, ref seqSecondaryReservedKey);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, seqPathLock, finalDst, willOverwritePrimary);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, seqPathLock, finalSecDst, willOverwriteSecondary);
                    res.WasAborted = true;
                    break;
                }
                catch (Exception ex)
                {
                    if (currentDeferredHandles != null) { currentDeferredHandles.Dispose(); currentDeferredHandles = null; }
                    if (mayHavePrimaryPart) TryDeletePartial(finalDst + TempPartSuffix);
                    if (mayHaveSecondaryPart) TryDeletePartial(finalSecDst + TempPartSuffix);
                    ReleaseReservedPath(seqInFlightReservedPaths, seqPathLock, ref seqPrimaryReservedKey);
                    ReleaseReservedPath(seqInFlightReservedPaths, seqPathLock, ref seqSecondaryReservedKey);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, seqPathLock, finalDst, willOverwritePrimary);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, seqPathLock, finalSecDst, willOverwriteSecondary);

                    SourceDeviceIOException sde = ex as SourceDeviceIOException;
                    bool srcOffline = sde != null && CheckSourceOffline(item.SourcePath, sourceIoOpts.OfflineCheck);
                    if (sde != null && seqLastRetriedIdx != i && !cancelToken.IsCancellationRequested && !srcOffline)
                    {
                        seqLastRetriedIdx = i;
                        Log(logCallback, string.Format("[源卡重试] 读取 {0} 遇到设备异常 ({1})，等待 {2}ms 后重试一次...",
                            item.FileName, FormatDeviceWin32ErrorHint(sde.Win32ErrorCode), sourceIoOpts.RetryDelayMs));
                        if (WaitForTransientRetry(cancelToken, sourceIoOpts.RetryDelayMs))
                        {
                            if (!CheckSourceOffline(item.SourcePath, sourceIoOpts.OfflineCheck))
                            {
                                i--;
                                continue;
                            }
                            srcOffline = true;
                        }
                        else if (cancelToken.IsCancellationRequested)
                        {
                            res.WasAborted = true;
                            break;
                        }
                    }

                    if (pendingFastBatch != null && pendingFastBatch.Count > 0)
                    {
                        FlushSlowFastBatch(
                            pendingFastBatch,
                            ref pendingFastBatchBytes,
                            cancelToken.IsCancellationRequested || res.WasAborted,
                            normTargetMain,
                            normSecondaryMain,
                            hasSecondary,
                            isCut,
                            keepProtectedOnCut,
                            usePriWriteThrough,
                            useSecWriteThrough,
                            effRules,
                            bufferPool,
                            nativePool,
                            sourceIoOpts,
                            seqInFlightReservedPaths,
                            seqPathLock,
                            singleBatchWrittenPaths,
                            res,
                            failedSet,
                            ref copiedSoFar,
                            totalBytes,
                            i + 1,
                            totalCount,
                            scheduleSummary,
                            cancelToken,
                            progressCallback,
                            logCallback);
                    }
                    if (pendingNasBatch != null && pendingNasBatch.Count > 0)
                    {
                        FlushVerifyAndCommitNasSafeBatch(
                            pendingNasBatch,
                            ref pendingNasBatchBytes,
                            cancelToken.IsCancellationRequested || res.WasAborted,
                            normTargetMain,
                            normSecondaryMain,
                            hasSecondary,
                            isCut,
                            keepProtectedOnCut,
                            usePriWriteThrough,
                            useSecWriteThrough,
                            bypassOsCacheOnVerify,
                            effRules,
                            copyActiveSw,
                            verifyActiveSw,
                            copyRateMeter,
                            verifyRateMeter,
                            bufferPool,
                            nativePool,
                            sourceIoOpts,
                            seqInFlightReservedPaths,
                            seqPathLock,
                            singleBatchWrittenPaths,
                            res,
                            failedSet,
                            ref copiedSoFar,
                            totalBytes,
                            i + 1,
                            totalCount,
                            scheduleSummary,
                            cancelToken,
                            progressCallback,
                            logCallback);
                    }

                    res.ErrorCount++;
                    SafeSetItemCopyError(item, true);
                    if (failedSet.Add(item))
                        res.FailedItems.Add(item);
                    SafeSetItemStatusBadge(item, "失败: " + ex.Message);
                    Log(logCallback, string.Format("[错误] {0}: {1}", item.FileName, ex.Message));
                    res.Entries.Add(new ManifestEntry
                    {
                        RelPath = finalRel,
                        TargetFullPath = finalDst,
                        SecondaryFullPath = finalSecDst,
                        Sha256 = "ERROR",
                        SizeBytes = item.SizeBytes,
                        Status = "ERROR",
                        SecondaryStatus = hasSecondary ? "ABORTED_ON_PRIMARY_ERR" : ""
                    });

                    if (sde != null)
                    {
                        int remaining = Math.Max(0, totalCount - 1 - i);
                        if (seqBreaker.RecordSourceHardwareError(item.SourcePath, sde.Win32ErrorCode, srcOffline, remaining))
                        {
                            res.CircuitBreakerTripped = true;
                            res.CircuitBreakerReason = seqBreaker.TripReason;
                            Log(logCallback, "[源卡熔断] " + seqBreaker.TripReason);
                            for (int rem = i + 1; rem < totalCount; rem++)
                            {
                                MediaItem remItem = selectedItems[rem];
                                ManifestEntry abEntry = CreateCircuitBreakerAbortedEntry(remItem, normTargetMain, normSecondaryMain, hasSecondary, effRules);
                                res.ErrorCount++;
                                res.CircuitBreakerAbortedCount++;
                                if (failedSet.Add(remItem))
                                    res.FailedItems.Add(remItem);
                                res.Entries.Add(abEntry);
                            }
                            break;
                        }
                    }
                }
            }
            seqLoopCompletedNormally = true;
            }
            finally
            {
                bool abortPendingSeqBatches = cancelToken.IsCancellationRequested || res.WasAborted || !seqLoopCompletedNormally;
                if (pendingFastBatch != null && pendingFastBatch.Count > 0)
                {
                    FlushSlowFastBatch(
                        pendingFastBatch,
                        ref pendingFastBatchBytes,
                        abortPendingSeqBatches,
                        normTargetMain,
                        normSecondaryMain,
                        hasSecondary,
                        isCut,
                        keepProtectedOnCut,
                        usePriWriteThrough,
                        useSecWriteThrough,
                        effRules,
                        bufferPool,
                        nativePool,
                        sourceIoOpts,
                        seqInFlightReservedPaths,
                        seqPathLock,
                        singleBatchWrittenPaths,
                        res,
                        failedSet,
                        ref copiedSoFar,
                        totalBytes,
                        totalCount,
                        totalCount,
                        scheduleSummary,
                        cancelToken,
                        progressCallback,
                        logCallback);
                }
                if (pendingNasBatch != null && pendingNasBatch.Count > 0)
                {
                    FlushVerifyAndCommitNasSafeBatch(
                        pendingNasBatch,
                        ref pendingNasBatchBytes,
                        abortPendingSeqBatches,
                        normTargetMain,
                        normSecondaryMain,
                        hasSecondary,
                        isCut,
                        keepProtectedOnCut,
                        usePriWriteThrough,
                        useSecWriteThrough,
                        bypassOsCacheOnVerify,
                        effRules,
                        copyActiveSw,
                        verifyActiveSw,
                        copyRateMeter,
                        verifyRateMeter,
                        bufferPool,
                        nativePool,
                        sourceIoOpts,
                        seqInFlightReservedPaths,
                        seqPathLock,
                        singleBatchWrittenPaths,
                        res,
                        failedSet,
                        ref copiedSoFar,
                        totalBytes,
                        totalCount,
                        totalCount,
                        scheduleSummary,
                        cancelToken,
                        progressCallback,
                        logCallback);
                }
            }
            }
            }
            finally
            {
                res.BufferPoolAllocations = bufferPool.TotalAllocated;
                res.BufferPoolReuses = bufferPool.ReuseCount;
                res.NativeBufferPoolAllocations = nativePool.TotalAllocated;
                res.NativeBufferPoolReuses = nativePool.ReuseCount;
                bufferPool.Dispose();
                nativePool.Dispose();
            }

            totalSw.Stop();
            res.BytesProcessed = copiedSoFar;
            res.ElapsedSeconds = totalSw.Elapsed.TotalSeconds;
            res.Succeeded = !res.WasAborted && res.ErrorCount == 0 && res.SecondaryErrorCount == 0;

            if (isCut && res.ProtectedKeptCount > 0)
            {
                Log(logCallback, string.Format("[安全剪切保护] 已按设置保留 {0} 个机内加锁（ReadOnly）源卡原件。", res.ProtectedKeptCount));
            }

            bool skipEmptyAbortedManifest = res.WasAborted
                && res.Entries.Count == 0
                && res.SuccessCount == 0
                && res.SkippedCount == 0
                && res.ErrorCount == 0
                && res.SecondaryErrorCount == 0;

            if (skipEmptyAbortedManifest)
            {
                Log(logCallback, "[清单] 任务在写入任何文件前已手动中止，未生成空校验清单。");
            }
            else
            {
                try
                {
                    WriteBatchManifestReports(
                        normTargetMain,
                        normSecondaryMain,
                        mode,
                        keepProtectedOnCut,
                        verifyMode,
                        exportMhlCsv,
                        batchStartTime,
                        res,
                        logCallback,
                        DiagnosticManifestWriteHook);
                }
                catch (Exception ex)
                {
                    res.ManifestWriteFailed = true;
                    if (string.IsNullOrEmpty(res.ManifestWriteError))
                        res.ManifestWriteError = ex.Message ?? "写入主盘校验清单失败";
                    Log(logCallback, "[清单警告] 主盘校验清单原子写入失败: " + res.ManifestWriteError);
                }
            }

            ReportProgress(progressCallback, new CopyProgressSnapshot
            {
                State = res.WasAborted ? "aborted" : ((res.ErrorCount + res.SecondaryErrorCount) > 0 ? "error" : "completed"),
                CurrentIndex = totalCount,
                TotalFiles = totalCount,
                BytesCopied = copiedSoFar,
                TotalBytes = totalBytes,
                CurrentFileName = "",
                CurrentFilePercent = 100.0,
                SpeedBytesPerSec = res.ElapsedSeconds > 0 ? copiedSoFar / res.ElapsedSeconds : 0,
                EtaSeconds = 0,
                SuccessCount = res.SuccessCount,
                SkippedCount = res.SkippedCount,
                ProtectedKeptCount = res.ProtectedKeptCount,
                ErrorCount = res.ErrorCount,
                ActiveWorkerCount = plannedWorkers,
                PlannedWorkerCount = plannedWorkers,
                IsMultiCardConcurrent = plannedWorkers >= 2,
                ScheduleSummary = scheduleSummary,
                ReportPath = res.ReportPath,
                StatusMessage = res.WasAborted
                    ? "已手动中止归档任务，已写入的完整文件已保留。"
                    : (res.CircuitBreakerTripped && !string.IsNullOrEmpty(res.CircuitBreakerReason)
                        ? res.CircuitBreakerReason
                        : (isFastMode
                            ? (hasSecondary
                                ? string.Format("双盘高速归档完成：新写入 {0}，跳过一致 {1}，主异常 {2}，副异常 {3}。",
                                    res.SuccessCount, res.SkippedCount, res.ErrorCount, res.SecondaryErrorCount)
                                : string.Format("高速归档完成：新写入 {0}，跳过一致 {1}，错误 {2}。",
                                    res.SuccessCount, res.SkippedCount, res.ErrorCount))
                            : (hasSecondary
                                ? string.Format("双盘归档完成：新写入 {0}，跳过一致 {1}，主异常 {2}，副异常 {3}。",
                                    res.SuccessCount, res.SkippedCount, res.ErrorCount, res.SecondaryErrorCount)
                                : string.Format("归档完成：新写入 {0}，跳过一致 {1}，错误 {2}。",
                                    res.SuccessCount, res.SkippedCount, res.ErrorCount))))
            });

            return res;
        }

        private sealed class PendingSlowFastJob
        {
            public MediaItem Item;
            public string FinalDst;
            public string FinalRel;
            public string FinalSecDst;
            public string SuffixUsed;
            public string FinalHash;
            public string SecondaryErr;
            public bool NeedPrimaryWrite;
            public bool NeedSecondaryWrite;
            public bool IdenticalFound;
            public bool SecIdenticalFound;
            public bool WillOverwritePrimary;
            public bool WillOverwriteSecondary;
            public bool KeepLockedSource;
            public long VerifiedSizeBytes;
            public string PrimaryReservedKey;
            public string SecondaryReservedKey;
            public DeferredWriteHandles DeferredHandles;
            public Exception FlushPrimaryError;
        }

        private static void FlushVerifyAndCommitNasSafeBatch(
            List<PendingSlowFastJob> batch,
            ref long batchBytes,
            bool aborted,
            string normTargetMain,
            string normSecondaryMain,
            bool hasSecondary,
            bool isCut,
            bool keepProtectedOnCut,
            bool usePriWriteThrough,
            bool useSecWriteThrough,
            bool bypassOsCacheOnVerify,
            IngestRules effRules,
            Stopwatch copyActiveSw,
            Stopwatch verifyActiveSw,
            SlidingWindowSpeedMeter copyRateMeter,
            SlidingWindowSpeedMeter verifyRateMeter,
            CopyBufferPool bufferPool,
            AlignedNativeBufferPool nativePool,
            SourceIoRuntimeOptions sourceIoOpts,
            HashSet<string> inFlightReservedPaths,
            object pathLock,
            HashSet<string> singleBatchWrittenPaths,
            CopyExecutionResult res,
            HashSet<MediaItem> failedSet,
            ref long copiedSoFar,
            long totalBytes,
            int currentIndex,
            int totalCount,
            string scheduleSummary,
            CancellationToken cancelToken,
            Action<CopyProgressSnapshot> progressCallback,
            Action<string> logCallback)
        {
            if (batch == null || batch.Count == 0)
            {
                batchBytes = 0;
                return;
            }

            bool abortRemaining = aborted || cancelToken.IsCancellationRequested;
            int batchTotal = batch.Count;
            long batchTotalBytes = batchBytes;
            long batchBaseCopied = copiedSoFar;
            long verifiedBatchBytesDone = 0;
            DateTime lastNasUiReport = DateTime.MinValue;

            // Phase 2: Coalesced parallel Flush(true) + in-handle SetFileTime + Dispose across up to 4 handles simultaneously,
            // allowing NAS RAID/ZFS/ext4 to commit all files in the batch together instead of stalling on per-file fsync barriers.
            if (!abortRemaining)
            {
                long flushDisplayBytes = batchBaseCopied + (long)Math.Round(batchTotalBytes * 0.5);
                if (totalBytes > 0 && flushDisplayBytes > totalBytes) flushDisplayBytes = totalBytes;
                ReportProgress(progressCallback, new CopyProgressSnapshot
                {
                    State = "running",
                    CurrentPhase = "copy",
                    CurrentIndex = Math.Min(totalCount, Math.Max(1, currentIndex)),
                    TotalFiles = totalCount,
                    BytesCopied = flushDisplayBytes,
                    TotalBytes = totalBytes,
                    CurrentFileName = batch[batchTotal - 1].Item.FileName,
                    CurrentFilePercent = 50.0,
                    SpeedBytesPerSec = copyRateMeter != null ? copyRateMeter.GetBytesPerSecond(copyActiveSw != null ? copyActiveSw.Elapsed.TotalSeconds : 0.0) : 0.0,
                    CopySpeedBytesPerSec = copyRateMeter != null ? copyRateMeter.GetBytesPerSecond(copyActiveSw != null ? copyActiveSw.Elapsed.TotalSeconds : 0.0) : 0.0,
                    VerifySpeedBytesPerSec = verifyRateMeter != null ? verifyRateMeter.GetBytesPerSecond(verifyActiveSw != null ? verifyActiveSw.Elapsed.TotalSeconds : 0.0) : 0.0,
                    EtaSeconds = -1,
                    SuccessCount = res.SuccessCount,
                    SkippedCount = res.SkippedCount,
                    ErrorCount = res.ErrorCount,
                    ScheduleSummary = scheduleSummary,
                    StatusMessage = string.Format("正在批量刷盘确认 NAS 写入 ({0} 项)...", batchTotal)
                });

                int maxConc = Math.Min(NasParallelFlushConcurrency, batchTotal);
                using (SemaphoreSlim flushGate = new SemaphoreSlim(maxConc, maxConc))
                {
                    Task[] flushTasks = new Task[batchTotal];
                    for (int fIdx = 0; fIdx < batchTotal; fIdx++)
                    {
                        PendingSlowFastJob jobToFlush = batch[fIdx];
                        flushTasks[fIdx] = Task.Run(delegate
                        {
                            flushGate.Wait();
                            try
                            {
                                DeferredWriteHandles dh = jobToFlush.DeferredHandles;
                                jobToFlush.DeferredHandles = null;
                                if (dh == null)
                                    return;

                                FileStream priFs = dh.PrimaryStream;
                                FileStream secFs = dh.SecondaryStream;
                                dh.PrimaryStream = null;
                                dh.SecondaryStream = null;
                                bool hasTs = dh.HasSourceTimestamps;
                                DateTime ctUtc = dh.SourceCreationTimeUtc;
                                DateTime wtUtc = dh.SourceLastWriteTimeUtc;
                                string priTemp = jobToFlush.NeedPrimaryWrite ? (jobToFlush.FinalDst + TempPartSuffix) : "";
                                string secTemp = (jobToFlush.NeedSecondaryWrite && !string.IsNullOrEmpty(jobToFlush.FinalSecDst))
                                    ? (jobToFlush.FinalSecDst + TempPartSuffix)
                                    : "";

                                if (cancelToken.IsCancellationRequested)
                                {
                                    if (priFs != null) { try { priFs.Dispose(); } catch { } }
                                    if (secFs != null) { try { secFs.Dispose(); } catch { } }
                                    return;
                                }

                                bool priTsSet = false;
                                if (priFs != null)
                                {
                                    try
                                    {
                                        priFs.Flush(true);
                                        if (hasTs)
                                            priTsSet = TrySetHandleTimestampsUtc(priFs, ctUtc, wtUtc);
                                        priFs.Dispose();
                                    }
                                    catch (Exception exPriFlush)
                                    {
                                        try { priFs.Dispose(); } catch { }
                                        jobToFlush.FlushPrimaryError = exPriFlush;
                                    }
                                }

                                bool secTsSet = false;
                                if (secFs != null)
                                {
                                    try
                                    {
                                        secFs.Flush(true);
                                        if (hasTs)
                                            secTsSet = TrySetHandleTimestampsUtc(secFs, ctUtc, wtUtc);
                                        secFs.Dispose();
                                    }
                                    catch (Exception exSecFlush)
                                    {
                                        try { secFs.Dispose(); } catch { }
                                        if (string.IsNullOrEmpty(jobToFlush.SecondaryErr))
                                            jobToFlush.SecondaryErr = "刷新副盘失败: " + exSecFlush.Message;
                                        jobToFlush.NeedSecondaryWrite = false;
                                        TryDeletePartial(secTemp);
                                    }
                                }

                                if (hasTs)
                                {
                                    try
                                    {
                                        if (jobToFlush.FlushPrimaryError == null && jobToFlush.NeedPrimaryWrite && !priTsSet && File.Exists(priTemp))
                                        {
                                            File.SetCreationTimeUtc(priTemp, ctUtc);
                                            File.SetLastWriteTimeUtc(priTemp, wtUtc);
                                        }
                                        if (jobToFlush.NeedSecondaryWrite && string.IsNullOrEmpty(jobToFlush.SecondaryErr) && !secTsSet && File.Exists(secTemp))
                                        {
                                            File.SetCreationTimeUtc(secTemp, ctUtc);
                                            File.SetLastWriteTimeUtc(secTemp, wtUtc);
                                        }
                                    }
                                    catch { }
                                }
                            }
                            finally
                            {
                                flushGate.Release();
                            }
                        });
                    }
                    Task.WaitAll(flushTasks);
                }
            }

            if (cancelToken.IsCancellationRequested)
            {
                res.WasAborted = true;
                abortRemaining = true;
            }

            // Phase 3: Sequential single-stream physical SHA-256 read-back (depth-2 overlapped) + atomic commit + paired WAV + Safe-Cut
            for (int b = 0; b < batch.Count; b++)
            {
                PendingSlowFastJob job = batch[b];
                string priKey = job.PrimaryReservedKey;
                string secKey = job.SecondaryReservedKey;
                job.PrimaryReservedKey = null;
                job.SecondaryReservedKey = null;

                if (abortRemaining || cancelToken.IsCancellationRequested)
                {
                    if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                    if (job.NeedPrimaryWrite) TryDeletePartial(job.FinalDst + TempPartSuffix);
                    if (job.NeedSecondaryWrite) TryDeletePartial(job.FinalSecDst + TempPartSuffix);
                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref priKey);
                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secKey);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalDst, job.WillOverwritePrimary);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalSecDst, job.WillOverwriteSecondary);
                    continue;
                }

                try
                {
                    if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                    if (job.FlushPrimaryError != null)
                        throw job.FlushPrimaryError;

                    bool verifyPri = job.NeedPrimaryWrite;
                    bool verifySec = job.NeedSecondaryWrite && string.IsNullOrEmpty(job.SecondaryErr);
                    long lastFileVerifyBytes = 0;
                    int jobDisplayIdx = Math.Max(1, Math.Min(totalCount, currentIndex - batchTotal + b + 1));

                    string verifySecErr = null;
                    if (verifyPri || verifySec)
                    {
                        VerifyAndCommitDestinations(
                            job.FinalDst,
                            verifyPri,
                            job.FinalSecDst,
                            verifySec,
                            job.FinalHash,
                            job.VerifiedSizeBytes,
                            bypassOsCacheOnVerify,
                            verifyActiveSw,
                            verifyRateMeter,
                            bufferPool,
                            nativePool,
                            cancelToken,
                            delegate(long verifyBytesDone, double verifySpeedBps)
                            {
                                long delta = verifyBytesDone - lastFileVerifyBytes;
                                double verifyNow = verifyActiveSw != null ? verifyActiveSw.Elapsed.TotalSeconds : 0.0;
                                if (delta > 0)
                                {
                                    lastFileVerifyBytes = verifyBytesDone;
                                    if (verifyRateMeter != null) verifyRateMeter.Record(verifyNow, delta);
                                }

                                DateTime now = DateTime.UtcNow;
                                if ((now - lastNasUiReport).TotalMilliseconds >= 60 || verifyBytesDone >= job.VerifiedSizeBytes)
                                {
                                    lastNasUiReport = now;
                                    double fraction = job.VerifiedSizeBytes > 0 ? Math.Min(1.0, (double)verifyBytesDone / job.VerifiedSizeBytes) : 1.0;
                                    long overallDone = batchBaseCopied + (long)Math.Round((batchTotalBytes + verifiedBatchBytesDone + verifyBytesDone) * 0.5);
                                    if (totalBytes > 0 && overallDone > totalBytes) overallDone = totalBytes;

                                    double curVerifyBps = verifyRateMeter != null ? verifyRateMeter.GetBytesPerSecond(verifyNow) : verifySpeedBps;
                                    if (curVerifyBps <= 1.0) curVerifyBps = verifySpeedBps;
                                    double curCopyBps = copyRateMeter != null ? copyRateMeter.GetBytesPerSecond(copyActiveSw != null ? copyActiveSw.Elapsed.TotalSeconds : 0.0) : 0.0;

                                    long remCopy = Math.Max(0L, totalBytes - batchBaseCopied - batchTotalBytes);
                                    long remVerify = Math.Max(0L, totalBytes - batchBaseCopied - verifiedBatchBytesDone - verifyBytesDone);
                                    double estCopyBps = curCopyBps > 1024.0 ? curCopyBps : curVerifyBps;
                                    double eta = curVerifyBps > 1024.0
                                        ? ((estCopyBps > 1024.0 ? (remCopy / estCopyBps) : 0.0) + (remVerify / curVerifyBps))
                                        : -1.0;

                                    ReportProgress(progressCallback, new CopyProgressSnapshot
                                    {
                                        State = "running",
                                        CurrentPhase = "verify",
                                        CurrentIndex = jobDisplayIdx,
                                        TotalFiles = totalCount,
                                        BytesCopied = overallDone,
                                        TotalBytes = totalBytes,
                                        CurrentFileName = job.Item.FileName,
                                        CurrentFilePercent = 50.0 + 50.0 * fraction,
                                        SpeedBytesPerSec = curVerifyBps,
                                        CopySpeedBytesPerSec = curCopyBps,
                                        VerifySpeedBytesPerSec = curVerifyBps,
                                        EtaSeconds = eta,
                                        SuccessCount = res.SuccessCount,
                                        SkippedCount = res.SkippedCount,
                                        ErrorCount = res.ErrorCount,
                                        ScheduleSummary = scheduleSummary,
                                        StatusMessage = string.Format(hasSecondary ? "正在双盘并行校验 SHA-256 ({0}/{1}): {2}" : "正在回读校验 NAS SHA-256 ({0}/{1}): {2}",
                                            jobDisplayIdx, totalCount, job.Item.FileName)
                                    });
                                }
                            },
                            out verifySecErr);
                    }

                    string secondaryErr = job.SecondaryErr;
                    if (string.IsNullOrEmpty(secondaryErr) && !string.IsNullOrEmpty(verifySecErr))
                        secondaryErr = verifySecErr;

                    bool secOk = !hasSecondary || string.IsNullOrEmpty(secondaryErr);
                    if (hasSecondary && !secOk)
                    {
                        res.SecondaryErrorCount++;
                        SafeSetItemCopyError(job.Item, true);
                        if (failedSet.Add(job.Item))
                            res.FailedItems.Add(job.Item);
                        Log(logCallback, string.Format("[副盘失败] {0}: {1}", job.Item.FileName, secondaryErr));
                        if (isCut)
                            Log(logCallback, "[安全剪切保护] 因副盘备份失败，已保留原卡文件: " + job.Item.FileName);
                    }

                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref priKey);
                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secKey);

                    bool voiceOk = true;
                    bool voiceDeleteDeferred = false;
                    ManifestEntry wavEntry = null;
                    bool keepVoiceSource = isCut && keepProtectedOnCut && (job.KeepLockedSource || IsPathReadOnly(job.Item.PairedVoicePath));
                    if (job.Item.HasVoiceMemo && File.Exists(job.Item.PairedVoicePath) && !cancelToken.IsCancellationRequested)
                    {
                        voiceOk = ProcessPairedVoiceMemo(
                            job.Item.PairedVoicePath,
                            job.FinalDst,
                            normTargetMain,
                            hasSecondary ? normSecondaryMain : null,
                            job.SuffixUsed,
                            isCut && secOk,
                            keepVoiceSource,
                            usePriWriteThrough,
                            useSecWriteThrough,
                            false,
                            bypassOsCacheOnVerify,
                            bufferPool,
                            nativePool,
                            res,
                            ref copiedSoFar,
                            cancelToken,
                            logCallback,
                            inFlightReservedPaths,
                            pathLock,
                            null,
                            null,
                            effRules.DuplicatePolicy,
                            singleBatchWrittenPaths,
                            true,
                            out voiceDeleteDeferred,
                            out wavEntry,
                            sourceIoOpts);
                        if (!voiceOk)
                        {
                            SafeSetItemCopyError(job.Item, true);
                            if (failedSet.Add(job.Item))
                                res.FailedItems.Add(job.Item);
                        }
                    }

                    bool sourceDeleteFailed = false;
                    bool voiceDeleteFailed = false;
                    if (isCut && secOk && voiceOk && !cancelToken.IsCancellationRequested)
                    {
                        if (job.KeepLockedSource)
                            res.ProtectedKeptCount++;
                        else
                        {
                            try
                            {
                                DeleteSourceWithRetry(job.Item.SourcePath);
                            }
                            catch (Exception exDel)
                            {
                                sourceDeleteFailed = true;
                                res.ErrorCount++;
                                SafeSetItemCopyError(job.Item, true);
                                if (failedSet.Add(job.Item))
                                    res.FailedItems.Add(job.Item);
                                Log(logCallback, string.Format("[安全剪切提示] 目标已校验写入，但删除源文件失败 ({0}): {1}", job.Item.FileName, exDel.Message));
                            }
                        }
                        if (voiceDeleteDeferred && !keepVoiceSource)
                        {
                            if (sourceDeleteFailed)
                            {
                                if (wavEntry != null && wavEntry.Status == "WAV_MOVED")
                                    wavEntry.Status = "WAV_COPIED";
                            }
                            else
                            {
                                try { DeleteSourceWithRetry(job.Item.PairedVoicePath); }
                                catch (Exception exVDel)
                                {
                                    voiceDeleteFailed = true;
                                    res.ErrorCount++;
                                    SafeSetItemCopyError(job.Item, true);
                                    if (failedSet.Add(job.Item))
                                        res.FailedItems.Add(job.Item);
                                    if (wavEntry != null)
                                        wavEntry.Status = "WAV_SOURCE_DELETE_FAILED";
                                    Log(logCallback, string.Format("[安全剪切提示] 移除配对语音失败 ({0}): {1}", Path.GetFileName(job.Item.PairedVoicePath), exVDel.Message));
                                }
                            }
                        }
                    }

                    verifiedBatchBytesDone += Math.Max(0L, job.VerifiedSizeBytes);
                    copiedSoFar += job.VerifiedSizeBytes;
                    if (job.IdenticalFound)
                        res.SkippedCount++;
                    else
                        res.SuccessCount++;

                    SafeSetItemStatusBadge(job.Item, FormatItemStatusBadge(
                        false,
                        hasSecondary,
                        secOk,
                        secondaryErr,
                        voiceOk,
                        sourceDeleteFailed,
                        voiceDeleteFailed,
                        job.IdenticalFound,
                        job.WillOverwritePrimary,
                        isCut,
                        job.KeepLockedSource));

                    res.Entries.Add(new ManifestEntry
                    {
                        RelPath = job.FinalRel,
                        TargetFullPath = job.FinalDst,
                        SecondaryFullPath = job.FinalSecDst,
                        Sha256 = job.FinalHash,
                        SizeBytes = job.VerifiedSizeBytes,
                        Status = FormatManifestStatus(false, sourceDeleteFailed, job.IdenticalFound, job.WillOverwritePrimary, isCut, secOk, voiceOk, job.KeepLockedSource),
                        SecondaryStatus = FormatSecondaryManifestStatus(hasSecondary, secOk, job.SecIdenticalFound, job.WillOverwriteSecondary, false)
                    });
                    if (wavEntry != null)
                        res.Entries.Add(wavEntry);
                    TrackCopiedVideoRaw(job.Item, job.FinalDst, res.CopiedVideoRawPaths);
                    TrackCopiedPixelShift(job.Item, job.FinalDst, res.CopiedPixelShiftPaths);
                }
                catch (OperationCanceledException)
                {
                    if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                    if (job.NeedPrimaryWrite) TryDeletePartial(job.FinalDst + TempPartSuffix);
                    if (job.NeedSecondaryWrite) TryDeletePartial(job.FinalSecDst + TempPartSuffix);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalDst, job.WillOverwritePrimary);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalSecDst, job.WillOverwriteSecondary);
                    res.WasAborted = true;
                    abortRemaining = true;
                }
                catch (Exception exNasVerify)
                {
                    if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                    if (job.NeedPrimaryWrite) TryDeletePartial(job.FinalDst + TempPartSuffix);
                    if (job.NeedSecondaryWrite) TryDeletePartial(job.FinalSecDst + TempPartSuffix);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalDst, job.WillOverwritePrimary);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalSecDst, job.WillOverwriteSecondary);
                    verifiedBatchBytesDone += Math.Max(0L, job.VerifiedSizeBytes);
                    res.ErrorCount++;
                    SafeSetItemCopyError(job.Item, true);
                    if (failedSet.Add(job.Item))
                        res.FailedItems.Add(job.Item);
                    SafeSetItemStatusBadge(job.Item, "失败: " + exNasVerify.Message);
                    Log(logCallback, string.Format("[错误] {0}: {1}", job.Item.FileName, exNasVerify.Message));
                    res.Entries.Add(new ManifestEntry
                    {
                        RelPath = job.FinalRel,
                        TargetFullPath = job.FinalDst,
                        SecondaryFullPath = job.FinalSecDst,
                        Sha256 = "ERROR",
                        SizeBytes = job.Item.SizeBytes,
                        Status = "ERROR",
                        SecondaryStatus = hasSecondary ? "ABORTED_ON_PRIMARY_ERR" : ""
                    });
                }
                finally
                {
                    if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref priKey);
                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secKey);
                }
            }

            batch.Clear();
            batchBytes = 0;
        }

        private static void FlushSlowFastBatch(
            List<PendingSlowFastJob> batch,
            ref long batchBytes,
            bool aborted,
            string normTargetMain,
            string normSecondaryMain,
            bool hasSecondary,
            bool isCut,
            bool keepProtectedOnCut,
            bool usePriWriteThrough,
            bool useSecWriteThrough,
            IngestRules effRules,
            CopyBufferPool bufferPool,
            AlignedNativeBufferPool nativePool,
            SourceIoRuntimeOptions sourceIoOpts,
            HashSet<string> inFlightReservedPaths,
            object pathLock,
            HashSet<string> singleBatchWrittenPaths,
            CopyExecutionResult res,
            HashSet<MediaItem> failedSet,
            ref long copiedSoFar,
            long totalBytes,
            int currentIndex,
            int totalCount,
            string scheduleSummary,
            CancellationToken cancelToken,
            Action<CopyProgressSnapshot> progressCallback,
            Action<string> logCallback)
        {
            if (batch == null || batch.Count == 0)
            {
                batchBytes = 0;
                return;
            }

            bool abortRemaining = aborted || cancelToken.IsCancellationRequested;
            int batchTotal = batch.Count;
            long remainingPendingBytes = batchBytes;

            for (int b = 0; b < batch.Count; b++)
            {
                PendingSlowFastJob job = batch[b];
                string priKey = job.PrimaryReservedKey;
                string secKey = job.SecondaryReservedKey;
                job.PrimaryReservedKey = null;
                job.SecondaryReservedKey = null;

                if (abortRemaining || cancelToken.IsCancellationRequested)
                {
                    if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                    if (job.NeedPrimaryWrite) TryDeletePartial(job.FinalDst + TempPartSuffix);
                    if (job.NeedSecondaryWrite) TryDeletePartial(job.FinalSecDst + TempPartSuffix);
                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref priKey);
                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secKey);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalDst, job.WillOverwritePrimary);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalSecDst, job.WillOverwriteSecondary);
                    continue;
                }

                try
                {
                    long displayBytes = copiedSoFar + (long)Math.Round(remainingPendingBytes * 0.9);
                    if (totalBytes > 0 && displayBytes > totalBytes) displayBytes = totalBytes;
                    ReportProgress(progressCallback, new CopyProgressSnapshot
                    {
                        State = "running",
                        CurrentPhase = "copy",
                        CurrentIndex = Math.Min(totalCount, Math.Max(1, currentIndex)),
                        TotalFiles = totalCount,
                        BytesCopied = displayBytes,
                        TotalBytes = totalBytes,
                        CurrentFileName = job.Item.FileName,
                        CurrentFilePercent = 95.0,
                        SpeedBytesPerSec = 0,
                        CopySpeedBytesPerSec = 0,
                        VerifySpeedBytesPerSec = 0,
                        EtaSeconds = -1,
                        SuccessCount = res.SuccessCount,
                        SkippedCount = res.SkippedCount,
                        ErrorCount = res.ErrorCount,
                        ScheduleSummary = scheduleSummary,
                        StatusMessage = string.Format("正在批量强制刷盘落盘 ({0}/{1}): {2}", b + 1, batchTotal, job.Item.FileName)
                    });

                    string flushSecErr;
                    FlushAndCommitFastDestinations(
                        job.DeferredHandles,
                        job.FinalDst,
                        job.NeedPrimaryWrite,
                        job.FinalSecDst,
                        job.NeedSecondaryWrite,
                        cancelToken,
                        out flushSecErr);
                    if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }

                    string secondaryErr = job.SecondaryErr;
                    if (string.IsNullOrEmpty(secondaryErr) && !string.IsNullOrEmpty(flushSecErr))
                        secondaryErr = flushSecErr;

                    bool secOk = !hasSecondary || string.IsNullOrEmpty(secondaryErr);
                    if (hasSecondary && !secOk)
                    {
                        res.SecondaryErrorCount++;
                        SafeSetItemCopyError(job.Item, true);
                        if (failedSet.Add(job.Item))
                            res.FailedItems.Add(job.Item);
                        Log(logCallback, string.Format("[副盘失败] {0}: {1}", job.Item.FileName, secondaryErr));
                        if (isCut)
                            Log(logCallback, "[安全剪切保护] 因副盘备份失败，已保留原卡文件: " + job.Item.FileName);
                    }

                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref priKey);
                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secKey);

                    bool voiceOk = true;
                    bool voiceDeleteDeferred = false;
                    ManifestEntry wavEntry = null;
                    bool keepVoiceSource = isCut && keepProtectedOnCut && (job.KeepLockedSource || IsPathReadOnly(job.Item.PairedVoicePath));
                    if (job.Item.HasVoiceMemo && File.Exists(job.Item.PairedVoicePath) && !cancelToken.IsCancellationRequested)
                    {
                        voiceOk = ProcessPairedVoiceMemo(
                            job.Item.PairedVoicePath,
                            job.FinalDst,
                            normTargetMain,
                            hasSecondary ? normSecondaryMain : null,
                            job.SuffixUsed,
                            isCut && secOk,
                            keepVoiceSource,
                            usePriWriteThrough,
                            useSecWriteThrough,
                            true,
                            false,
                            bufferPool,
                            nativePool,
                            res,
                            ref copiedSoFar,
                            cancelToken,
                            logCallback,
                            inFlightReservedPaths,
                            pathLock,
                            null,
                            null,
                            effRules.DuplicatePolicy,
                            singleBatchWrittenPaths,
                            true,
                            out voiceDeleteDeferred,
                            out wavEntry,
                            sourceIoOpts);
                        if (!voiceOk)
                        {
                            SafeSetItemCopyError(job.Item, true);
                            if (failedSet.Add(job.Item))
                                res.FailedItems.Add(job.Item);
                        }
                    }

                    bool sourceDeleteFailed = false;
                    bool voiceDeleteFailed = false;
                    if (isCut && secOk && voiceOk && !cancelToken.IsCancellationRequested)
                    {
                        if (job.KeepLockedSource)
                            res.ProtectedKeptCount++;
                        else
                        {
                            try
                            {
                                DeleteSourceWithRetry(job.Item.SourcePath);
                            }
                            catch (Exception exDel)
                            {
                                sourceDeleteFailed = true;
                                res.ErrorCount++;
                                SafeSetItemCopyError(job.Item, true);
                                if (failedSet.Add(job.Item))
                                    res.FailedItems.Add(job.Item);
                                Log(logCallback, string.Format("[安全剪切提示] 目标已高速落盘，但删除源文件失败 ({0}): {1}", job.Item.FileName, exDel.Message));
                            }
                        }
                        if (voiceDeleteDeferred && !keepVoiceSource)
                        {
                            if (sourceDeleteFailed)
                            {
                                if (wavEntry != null && (wavEntry.Status == "WAV_MOVED" || wavEntry.Status == "WAV_MOVED_FAST_NO_READBACK"))
                                    wavEntry.Status = "WAV_COPIED_FAST_NO_READBACK";
                            }
                            else
                            {
                                try { DeleteSourceWithRetry(job.Item.PairedVoicePath); }
                                catch (Exception exVDel)
                                {
                                    voiceDeleteFailed = true;
                                    res.ErrorCount++;
                                    SafeSetItemCopyError(job.Item, true);
                                    if (failedSet.Add(job.Item))
                                        res.FailedItems.Add(job.Item);
                                    if (wavEntry != null)
                                        wavEntry.Status = "WAV_SOURCE_DELETE_FAILED";
                                    Log(logCallback, string.Format("[安全剪切提示] 移除配对语音失败 ({0}): {1}", Path.GetFileName(job.Item.PairedVoicePath), exVDel.Message));
                                }
                            }
                        }
                    }

                    copiedSoFar += job.VerifiedSizeBytes;
                    remainingPendingBytes = Math.Max(0L, remainingPendingBytes - Math.Max(0L, job.VerifiedSizeBytes));
                    if (job.IdenticalFound)
                        res.SkippedCount++;
                    else
                        res.SuccessCount++;

                    SafeSetItemStatusBadge(job.Item, FormatItemStatusBadge(
                        true,
                        hasSecondary,
                        secOk,
                        secondaryErr,
                        voiceOk,
                        sourceDeleteFailed,
                        voiceDeleteFailed,
                        job.IdenticalFound,
                        job.WillOverwritePrimary,
                        isCut,
                        job.KeepLockedSource));

                    res.Entries.Add(new ManifestEntry
                    {
                        RelPath = job.FinalRel,
                        TargetFullPath = job.FinalDst,
                        SecondaryFullPath = job.FinalSecDst,
                        Sha256 = job.FinalHash,
                        SizeBytes = job.VerifiedSizeBytes,
                        Status = FormatManifestStatus(true, sourceDeleteFailed, job.IdenticalFound, job.WillOverwritePrimary, isCut, secOk, voiceOk, job.KeepLockedSource),
                        SecondaryStatus = FormatSecondaryManifestStatus(hasSecondary, secOk, job.SecIdenticalFound, job.WillOverwriteSecondary, true)
                    });
                    if (wavEntry != null)
                        res.Entries.Add(wavEntry);
                    TrackCopiedVideoRaw(job.Item, job.FinalDst, res.CopiedVideoRawPaths);
                    TrackCopiedPixelShift(job.Item, job.FinalDst, res.CopiedPixelShiftPaths);
                }
                catch (OperationCanceledException)
                {
                    if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                    if (job.NeedPrimaryWrite) TryDeletePartial(job.FinalDst + TempPartSuffix);
                    if (job.NeedSecondaryWrite) TryDeletePartial(job.FinalSecDst + TempPartSuffix);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalDst, job.WillOverwritePrimary);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalSecDst, job.WillOverwriteSecondary);
                    res.WasAborted = true;
                    abortRemaining = true;
                }
                catch (Exception exFlush)
                {
                    if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                    if (job.NeedPrimaryWrite) TryDeletePartial(job.FinalDst + TempPartSuffix);
                    if (job.NeedSecondaryWrite) TryDeletePartial(job.FinalSecDst + TempPartSuffix);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalDst, job.WillOverwritePrimary);
                    RollbackBatchWrittenPath(singleBatchWrittenPaths, pathLock, job.FinalSecDst, job.WillOverwriteSecondary);
                    res.ErrorCount++;
                    SafeSetItemCopyError(job.Item, true);
                    if (failedSet.Add(job.Item))
                        res.FailedItems.Add(job.Item);
                    SafeSetItemStatusBadge(job.Item, "失败: " + exFlush.Message);
                    Log(logCallback, string.Format("[错误] {0}: {1}", job.Item.FileName, exFlush.Message));
                    res.Entries.Add(new ManifestEntry
                    {
                        RelPath = job.FinalRel,
                        TargetFullPath = job.FinalDst,
                        SecondaryFullPath = job.FinalSecDst,
                        Sha256 = "ERROR",
                        SizeBytes = job.Item.SizeBytes,
                        Status = "ERROR",
                        SecondaryStatus = hasSecondary ? "ABORTED_ON_PRIMARY_ERR" : ""
                    });
                }
                finally
                {
                    if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref priKey);
                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secKey);
                }
            }

            batch.Clear();
            batchBytes = 0;
        }

        private sealed class IndexedMediaItem
        {
            public int OrderIndex;
            public MediaItem Item;
            public long EffectiveBytes;
        }

        private sealed class IndexedManifestEntry
        {
            public int OrderIndex;
            public int SubOrder;
            public ManifestEntry Entry;
        }

        private sealed class SourceQueueGroup
        {
            public string GroupKey;
            public string DisplayLabel;
            public List<IndexedMediaItem> Items = new List<IndexedMediaItem>();
            public long TotalBytes;
            public int DoneFiles;
            public int ErrorCount;
            public long CompletedBytes;
            public long InFlightWeightedBytes;
            public string CurrentFileName = "";
            public string State = "queued"; // queued, running, done, error
            public SlidingWindowSpeedMeter SpeedMeter = new SlidingWindowSpeedMeter(1.5, 0.12);
            public double LastKnownSpeedBps;
        }

        private static string DeriveShortSourceLabel(MediaItem item)
        {
            if (item != null && !string.IsNullOrWhiteSpace(item.SourceLabel))
                return item.SourceLabel.Trim();
            string srcRoot = item != null ? item.SourceRoot : null;
            if (string.IsNullOrWhiteSpace(srcRoot) && item != null && !string.IsNullOrWhiteSpace(item.SourcePath))
            {
                try { srcRoot = Path.GetDirectoryName(item.SourcePath); } catch { srcRoot = ""; }
            }
            if (string.IsNullOrWhiteSpace(srcRoot))
                return "存储卡";
            try
            {
                string trimmed = srcRoot.Trim().TrimEnd('\\', '/');
                if (trimmed.Length == 2 && trimmed[1] == ':')
                    return trimmed.ToUpperInvariant();
                string leaf = Path.GetFileName(trimmed);
                if (!string.IsNullOrEmpty(leaf))
                    return leaf;
                return trimmed;
            }
            catch
            {
                return "存储卡";
            }
        }

        private static List<SourceQueueGroup> BuildSourceQueueGroups(
            IList<MediaItem> selectedItems,
            Func<MediaItem, string> physicalGroupResolver,
            out int distinctLogicalSourceCount)
        {
            List<SourceQueueGroup> groups = new List<SourceQueueGroup>();
            Dictionary<string, SourceQueueGroup> byKey = new Dictionary<string, SourceQueueGroup>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, HashSet<string>> logicalLabelsByGroup = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> logicalRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < selectedItems.Count; i++)
            {
                MediaItem it = selectedItems[i];
                string logicalRoot = !string.IsNullOrWhiteSpace(it.SourceRoot)
                    ? IngestSourceEntry.NormalizeSourceKey(it.SourceRoot)
                    : "";
                if (!string.IsNullOrEmpty(logicalRoot))
                    logicalRoots.Add(logicalRoot);

                string gKey;
                if (physicalGroupResolver != null)
                {
                    gKey = physicalGroupResolver(it);
                    if (string.IsNullOrWhiteSpace(gKey))
                        gKey = "DEFAULT";
                }
                else
                {
                    string probePath = !string.IsNullOrWhiteSpace(it.SourceRoot)
                        ? it.SourceRoot
                        : it.SourcePath;
                    gKey = DriveService.GetPhysicalDeviceGroupKey(probePath);
                }

                string shortLabel = DeriveShortSourceLabel(it);
                SourceQueueGroup grp;
                if (!byKey.TryGetValue(gKey, out grp))
                {
                    grp = new SourceQueueGroup
                    {
                        GroupKey = gKey,
                        DisplayLabel = shortLabel
                    };
                    byKey[gKey] = grp;
                    groups.Add(grp);
                    logicalLabelsByGroup[gKey] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
                logicalLabelsByGroup[gKey].Add(shortLabel);

                long effBytes = Math.Max(0, it.SizeBytes);
                if (it.HasVoiceMemo && File.Exists(it.PairedVoicePath))
                {
                    try { effBytes += new FileInfo(it.PairedVoicePath).Length; } catch { }
                }

                grp.Items.Add(new IndexedMediaItem
                {
                    OrderIndex = i,
                    Item = it,
                    EffectiveBytes = effBytes
                });
                grp.TotalBytes += effBytes;
            }

            foreach (SourceQueueGroup grp in groups)
            {
                HashSet<string> lbls;
                if (logicalLabelsByGroup.TryGetValue(grp.GroupKey, out lbls) && lbls.Count > 1)
                {
                    grp.DisplayLabel = string.Format("{0} (+{1}源)", grp.DisplayLabel, lbls.Count - 1);
                }
            }

            distinctLogicalSourceCount = logicalRoots.Count;
            return groups;
        }

        private static ManifestEntry CreateCircuitBreakerAbortedEntry(
            MediaItem remItem,
            string normTargetMain,
            string normSecondaryMain,
            bool hasSecondary,
            IngestRules effRules)
        {
            string remRel = remItem.GetTargetRelativePath(effRules);
            string remDst = Path.Combine(normTargetMain, remRel);
            string remSec = hasSecondary ? Path.Combine(normSecondaryMain, remRel) : "";
            SafeSetItemCopyError(remItem, true);
            SafeSetItemStatusBadge(remItem, "已熔断: 源卡硬件异常/离线");
            return new ManifestEntry
            {
                RelPath = remRel,
                TargetFullPath = remDst,
                SecondaryFullPath = remSec,
                Sha256 = "ABORTED",
                SizeBytes = remItem.SizeBytes,
                Status = "ABORTED_SOURCE_OFFLINE",
                SecondaryStatus = hasSecondary ? "ABORTED_ON_SOURCE_OFFLINE" : ""
            };
        }

        private sealed class DecoupledVerifyJob
        {
            public int OrderIndex;
            public MediaItem Item;
            public string FinalDst;
            public string FinalRel;
            public string FinalSecDst;
            public string SuffixUsed;
            public string SrcHash;
            public string PreSecondaryErr;
            public bool NeedPrimaryWrite;
            public bool NeedSecondaryWrite;
            public bool IdenticalFound;
            public bool SecIdenticalFound;
            public bool WillOverwritePrimary;
            public bool WillOverwriteSecondary;
            public bool EffectiveFastMode;
            public bool KeepLockedSource;
            public long VerifiedSizeBytes;
            public long JobBytes;
            public string PrimaryReservedKey;
            public string SecondaryReservedKey;
            public DeferredWriteHandles DeferredHandles;
        }

        private static long ExecuteSingleSourceDecoupledPipeline(
            IList<MediaItem> selectedItems,
            int verifyWorkers,
            int maxQueuedJobs,
            long maxQueuedBytes,
            string scheduleSummary,
            int totalCount,
            long totalBytes,
            string normTargetMain,
            string normSecondaryMain,
            bool hasSecondary,
            bool isCut,
            bool keepProtectedOnCut,
            bool usePriWriteThrough,
            bool useSecWriteThrough,
            bool isFastMode,
            bool bypassOsCacheOnVerify,
            IngestRules effRules,
            Stopwatch totalSw,
            CopyBufferPool bufferPool,
            AlignedNativeBufferPool nativePool,
            SourceIoRuntimeOptions sourceIoOpts,
            CopyExecutionResult res,
            HashSet<MediaItem> failedSet,
            CancellationToken cancelToken,
            Action<CopyProgressSnapshot> progressCallback,
            Action<string> logCallback)
        {
            if (maxQueuedJobs < 1) maxQueuedJobs = DecoupledMaxQueuedJobs;
            if (maxQueuedBytes < 64L * 1024L * 1024L) maxQueuedBytes = DecoupledTightMaxQueuedBytes;
            double writeWeight = isFastMode ? 0.9 : 0.7;
            double stage2Weight = isFastMode ? 0.1 : 0.3;

            object pathLock = new object();
            HashSet<string> inFlightReservedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> batchWrittenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            object resLock = new object();
            object progressLock = new object();
            object queueLock = new object();

            Queue<DecoupledVerifyJob> verifyQueue = new Queue<DecoupledVerifyJob>();
            long queuedBytes = 0;
            bool producerFinished = false;
            bool stage2Faulted = false;
            int activeVerifiers = 0;

            List<IndexedManifestEntry> indexedEntries = new List<IndexedManifestEntry>();
            SlidingWindowSpeedMeter copyRateMeter = new SlidingWindowSpeedMeter(1.5, 0.12);
            SlidingWindowSpeedMeter verifyRateMeter = new SlidingWindowSpeedMeter(1.5, 0.12);
            SlidingWindowSpeedMeter combinedWeightedMeter = new SlidingWindowSpeedMeter(1.5, 0.12);
            SlidingWindowSpeedMeter dedupRateMeter = new SlidingWindowSpeedMeter(1.5, 0.12);

            DateTime lastUiReport = DateTime.MinValue;
            long totalWrittenBytes = 0;
            long totalVerifiedBytes = 0;
            long totalCommittedBytes = 0;
            int finishedItems = 0;
            int producerIndex = 0;
            string currentCopyFile = "";
            string currentVerifyFile = "";
            double currentCopyPct = 0.0;

            Action<bool, string> emitPipelineProgress = delegate(bool force, string phaseHint)
            {
                CopyProgressSnapshot snap = null;
                lock (progressLock)
                {
                    DateTime now = DateTime.UtcNow;
                    if (!force && (now - lastUiReport).TotalMilliseconds < 65)
                        return;
                    lastUiReport = now;

                    double nowSec = totalSw.Elapsed.TotalSeconds;
                    long weighted = (long)Math.Round(totalWrittenBytes * writeWeight + totalVerifiedBytes * stage2Weight);
                    if (totalBytes > 0 && weighted > totalBytes) weighted = totalBytes;
                    if (weighted < totalCommittedBytes) weighted = totalCommittedBytes;

                    double copyBps = copyRateMeter.GetBytesPerSecond(nowSec);
                    double verifyBps = isFastMode ? 0.0 : verifyRateMeter.GetBytesPerSecond(nowSec);
                    double overallBps = (phaseHint == "dedup")
                        ? dedupRateMeter.GetBytesPerSecond(nowSec)
                        : combinedWeightedMeter.GetBytesPerSecond(nowSec);
                    if (overallBps <= 1.0)
                        overallBps = copyBps > 1.0 ? copyBps : verifyBps;

                    long remBytes = Math.Max(0L, totalBytes - weighted);
                    double eta = overallBps > 1024.0 ? (remBytes / overallBps) : -1.0;

                    int pendingQueueCount;
                    lock (queueLock) { pendingQueueCount = verifyQueue.Count + activeVerifiers; }

                    int snapSucc, snapSkip, snapErr, snapDone;
                    lock (resLock)
                    {
                        snapSucc = res.SuccessCount;
                        snapSkip = res.SkippedCount;
                        snapErr = res.ErrorCount;
                        snapDone = finishedItems;
                    }

                    bool producerDoneNow = producerFinished;
                    string displayFile = (!producerDoneNow && !string.IsNullOrEmpty(currentCopyFile))
                        ? currentCopyFile
                        : (!string.IsNullOrEmpty(currentVerifyFile) ? currentVerifyFile : currentCopyFile);
                    string phase = phaseHint ?? (producerDoneNow ? (isFastMode ? "copy" : "verify") : "copy");
                    string msg;
                    if (phase == "dedup")
                    {
                        msg = string.Format("正在并行比对增量哈希 ({0}/{1}): {2}", Math.Min(totalCount, producerIndex + 1), totalCount, displayFile);
                    }
                    else if (producerDoneNow && pendingQueueCount > 0)
                    {
                        msg = isFastMode
                            ? string.Format("写入已完成，正在完成最后 {0} 项落盘强制刷盘 ({1}/{2}): {3}",
                                pendingQueueCount, snapDone, totalCount, displayFile)
                            : string.Format("写入已完成，正在完成最后 {0} 项物理直读校验 ({1}/{2}): {3}",
                                pendingQueueCount, snapDone, totalCount, displayFile);
                    }
                    else if (pendingQueueCount > 0)
                    {
                        if (isFastMode)
                        {
                            msg = string.Format(hasSecondary
                                ? "双盘高速流水线 ({0}/{1} · 后台落盘 {2} 项): {3}"
                                : "高速落盘流水线 ({0}/{1} · 后台落盘 {2} 项): {3}",
                                Math.Min(totalCount, producerIndex + 1), totalCount, pendingQueueCount, displayFile);
                        }
                        else
                        {
                            msg = string.Format(hasSecondary
                                ? "双盘安全流水线 ({0}/{1} · 后台校验 {2} 项): {3}"
                                : "安全异步流水线 ({0}/{1} · 后台校验 {2} 项): {3}",
                                Math.Min(totalCount, producerIndex + 1), totalCount, pendingQueueCount, displayFile);
                        }
                    }
                    else
                    {
                        msg = isFastMode
                            ? string.Format(hasSecondary ? "正在双盘高速镜像写入 ({0}/{1}): {2}" : "正在高速写入归档 ({0}/{1}): {2}",
                                Math.Min(totalCount, producerIndex + 1), totalCount, displayFile)
                            : string.Format(hasSecondary ? "正在双盘镜像写入 ({0}/{1}): {2}" : "正在写入归档 ({0}/{1}): {2}",
                                Math.Min(totalCount, producerIndex + 1), totalCount, displayFile);
                    }

                    snap = new CopyProgressSnapshot
                    {
                        State = "running",
                        CurrentPhase = phase,
                        CurrentIndex = Math.Min(totalCount, Math.Max(1, producerDoneNow ? snapDone : (producerIndex + 1))),
                        TotalFiles = totalCount,
                        BytesCopied = weighted,
                        TotalBytes = totalBytes,
                        CurrentFileName = displayFile,
                        CurrentFilePercent = producerDoneNow ? (totalCount > 0 ? (100.0 * snapDone / totalCount) : 100.0) : currentCopyPct,
                        SpeedBytesPerSec = overallBps,
                        CopySpeedBytesPerSec = copyBps,
                        VerifySpeedBytesPerSec = verifyBps,
                        EtaSeconds = eta,
                        SuccessCount = snapSucc,
                        SkippedCount = snapSkip,
                        ErrorCount = snapErr,
                        ActiveWorkerCount = 1,
                        PlannedWorkerCount = 1,
                        IsMultiCardConcurrent = false,
                        ScheduleSummary = scheduleSummary,
                        StatusMessage = msg
                    };
                }
                if (snap != null)
                    ReportProgress(progressCallback, snap);
            };

            // Launch Stage 2 background verification / flush & atomic commit workers
            Task[] verifyTasks = new Task[verifyWorkers];
            for (int w = 0; w < verifyWorkers; w++)
            {
                verifyTasks[w] = Task.Run(delegate
                {
                    try
                    {
                    while (true)
                    {
                        DecoupledVerifyJob job = null;
                        lock (queueLock)
                        {
                            while (verifyQueue.Count == 0 && !producerFinished && !stage2Faulted)
                                Monitor.Wait(queueLock, 100);
                            if (verifyQueue.Count == 0 && (producerFinished || stage2Faulted))
                                break;
                            job = verifyQueue.Dequeue();
                            activeVerifiers++;
                        }

                        string priKey = job.PrimaryReservedKey;
                        string secKey = job.SecondaryReservedKey;
                        long lastJobVerifyBytes = 0;
                        try
                        {
                            if (cancelToken.IsCancellationRequested)
                            {
                                if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                                if (job.NeedPrimaryWrite) TryDeletePartial(job.FinalDst + TempPartSuffix);
                                if (job.NeedSecondaryWrite) TryDeletePartial(job.FinalSecDst + TempPartSuffix);
                                lock (resLock) { res.WasAborted = true; }
                                continue;
                            }

                            lock (progressLock) { currentVerifyFile = job.Item.FileName; }

                            string secondaryErr = job.PreSecondaryErr;
                            string verifySecErr;
                            if (job.EffectiveFastMode)
                            {
                                FlushAndCommitFastDestinations(
                                    job.DeferredHandles,
                                    job.FinalDst,
                                    job.NeedPrimaryWrite,
                                    job.FinalSecDst,
                                    job.NeedSecondaryWrite,
                                    cancelToken,
                                    out verifySecErr);
                                if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                            }
                            else
                            {
                                VerifyAndCommitDestinations(
                                    job.FinalDst,
                                    job.NeedPrimaryWrite,
                                    job.FinalSecDst,
                                    job.NeedSecondaryWrite,
                                    job.SrcHash,
                                    job.VerifiedSizeBytes,
                                    bypassOsCacheOnVerify,
                                    null,
                                    null,
                                    bufferPool,
                                    nativePool,
                                    cancelToken,
                                    delegate(long vDone, double vSpd)
                                    {
                                        long delta = vDone - lastJobVerifyBytes;
                                        if (delta > 0)
                                        {
                                            lastJobVerifyBytes = vDone;
                                            double nowSec = totalSw.Elapsed.TotalSeconds;
                                            long wDelta = (long)Math.Round(delta * stage2Weight);
                                            lock (progressLock)
                                            {
                                                totalVerifiedBytes += delta;
                                                verifyRateMeter.Record(nowSec, delta);
                                                if (wDelta > 0) combinedWeightedMeter.Record(nowSec, wDelta);
                                            }
                                            emitPipelineProgress(false, "verify");
                                        }
                                    },
                                    out verifySecErr);
                            }

                            if (string.IsNullOrEmpty(secondaryErr) && !string.IsNullOrEmpty(verifySecErr))
                                secondaryErr = verifySecErr;

                            long remVerifyDelta = Math.Max(0L, job.VerifiedSizeBytes - lastJobVerifyBytes);
                            if (remVerifyDelta > 0)
                            {
                                double nowSec = totalSw.Elapsed.TotalSeconds;
                                long wDelta = (long)Math.Round(remVerifyDelta * stage2Weight);
                                lock (progressLock)
                                {
                                    totalVerifiedBytes += remVerifyDelta;
                                    if (wDelta > 0) combinedWeightedMeter.Record(nowSec, wDelta);
                                }
                            }

                            bool secOk = !hasSecondary || string.IsNullOrEmpty(secondaryErr);
                            if (hasSecondary && !secOk)
                            {
                                SafeSetItemCopyError(job.Item, true);
                                lock (resLock)
                                {
                                    res.SecondaryErrorCount++;
                                    if (failedSet.Add(job.Item))
                                        res.FailedItems.Add(job.Item);
                                }
                                Log(logCallback, string.Format("[副盘失败] {0}: {1}", job.Item.FileName, secondaryErr));
                                if (isCut)
                                    Log(logCallback, "[安全剪切保护] 因副盘备份失败，已保留原卡文件: " + job.Item.FileName);
                            }

                            // Release target reservations now that main/secondary files are committed
                            ReleaseReservedPath(inFlightReservedPaths, pathLock, ref priKey);
                            ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secKey);

                            // Process paired voice memo (.WAV) BEFORE deleting main source
                            bool voiceOk = true;
                            bool voiceDeleteDeferred = false;
                            ManifestEntry wavEntry = null;
                            bool keepVoiceSource = isCut && keepProtectedOnCut && (job.KeepLockedSource || IsPathReadOnly(job.Item.PairedVoicePath));
                            if (job.Item.HasVoiceMemo && File.Exists(job.Item.PairedVoicePath) && !cancelToken.IsCancellationRequested)
                            {
                                long wavAdded = 0;
                                voiceOk = ProcessPairedVoiceMemo(
                                    job.Item.PairedVoicePath,
                                    job.FinalDst,
                                    normTargetMain,
                                    hasSecondary ? normSecondaryMain : null,
                                    job.SuffixUsed,
                                    isCut && secOk,
                                    keepVoiceSource,
                                    usePriWriteThrough,
                                    useSecWriteThrough,
                                    job.EffectiveFastMode,
                                    bypassOsCacheOnVerify,
                                    bufferPool,
                                    nativePool,
                                    res,
                                    ref wavAdded,
                                    cancelToken,
                                    logCallback,
                                    inFlightReservedPaths,
                                    pathLock,
                                    resLock,
                                    null,
                                    effRules.DuplicatePolicy,
                                    batchWrittenPaths,
                                    true,
                                    out voiceDeleteDeferred,
                                    out wavEntry,
                                    sourceIoOpts);
                                if (wavAdded > 0)
                                {
                                    lock (progressLock)
                                    {
                                        totalWrittenBytes += wavAdded;
                                        totalVerifiedBytes += wavAdded;
                                        totalCommittedBytes += wavAdded;
                                    }
                                }
                                if (!voiceOk)
                                {
                                    SafeSetItemCopyError(job.Item, true);
                                    lock (resLock)
                                    {
                                        if (failedSet.Add(job.Item))
                                            res.FailedItems.Add(job.Item);
                                    }
                                }
                            }

                            bool sourceDeleteFailed = false;
                            bool voiceDeleteFailed = false;
                            if (isCut && secOk && voiceOk && !cancelToken.IsCancellationRequested)
                            {
                                if (job.KeepLockedSource)
                                {
                                    lock (resLock) { res.ProtectedKeptCount++; }
                                }
                                else
                                {
                                    try
                                    {
                                        DeleteSourceWithRetry(job.Item.SourcePath);
                                    }
                                    catch (Exception exDel)
                                    {
                                        sourceDeleteFailed = true;
                                        SafeSetItemCopyError(job.Item, true);
                                        lock (resLock)
                                        {
                                            res.ErrorCount++;
                                            if (failedSet.Add(job.Item))
                                                res.FailedItems.Add(job.Item);
                                        }
                                        Log(logCallback, string.Format(
                                            job.EffectiveFastMode ? "[安全剪切提示] 目标已高速落盘，但删除源文件失败 ({0}): {1}" : "[安全剪切提示] 目标已校验写入，但删除源文件失败 ({0}): {1}",
                                            job.Item.FileName, exDel.Message));
                                    }
                                }
                                if (voiceDeleteDeferred && !keepVoiceSource)
                                {
                                    if (sourceDeleteFailed)
                                    {
                                        if (wavEntry != null && (wavEntry.Status == "WAV_MOVED" || wavEntry.Status == "WAV_MOVED_FAST_NO_READBACK"))
                                            wavEntry.Status = job.EffectiveFastMode ? "WAV_COPIED_FAST_NO_READBACK" : "WAV_COPIED";
                                    }
                                    else
                                    {
                                        try { DeleteSourceWithRetry(job.Item.PairedVoicePath); }
                                        catch (Exception exVDel)
                                        {
                                            voiceDeleteFailed = true;
                                            SafeSetItemCopyError(job.Item, true);
                                            lock (resLock)
                                            {
                                                res.ErrorCount++;
                                                if (failedSet.Add(job.Item))
                                                    res.FailedItems.Add(job.Item);
                                            }
                                            if (wavEntry != null)
                                                wavEntry.Status = "WAV_SOURCE_DELETE_FAILED";
                                            Log(logCallback, string.Format("[安全剪切提示] 移除配对语音失败 ({0}): {1}", Path.GetFileName(job.Item.PairedVoicePath), exVDel.Message));
                                        }
                                    }
                                }
                            }

                            // Commit accounting & manifest entries BEFORE updating UI-bound StatusBadge so
                            // already-committed/cut files are always accurately reflected even if a UI subscriber fails.
                            lock (progressLock) { totalCommittedBytes += job.VerifiedSizeBytes; }
                            lock (resLock)
                            {
                                finishedItems++;
                                if (job.IdenticalFound)
                                    res.SkippedCount++;
                                else
                                    res.SuccessCount++;

                                indexedEntries.Add(new IndexedManifestEntry
                                {
                                    OrderIndex = job.OrderIndex,
                                    SubOrder = 0,
                                    Entry = new ManifestEntry
                                    {
                                        RelPath = job.FinalRel,
                                        TargetFullPath = job.FinalDst,
                                        SecondaryFullPath = job.FinalSecDst,
                                        Sha256 = job.SrcHash,
                                        SizeBytes = job.VerifiedSizeBytes,
                                        Status = FormatManifestStatus(job.EffectiveFastMode, sourceDeleteFailed, job.IdenticalFound, job.WillOverwritePrimary, isCut, secOk, voiceOk, job.KeepLockedSource),
                                        SecondaryStatus = FormatSecondaryManifestStatus(hasSecondary, secOk, job.SecIdenticalFound, job.WillOverwriteSecondary, job.EffectiveFastMode)
                                    }
                                });
                                if (wavEntry != null)
                                {
                                    indexedEntries.Add(new IndexedManifestEntry
                                    {
                                        OrderIndex = job.OrderIndex,
                                        SubOrder = 1,
                                        Entry = wavEntry
                                    });
                                }
                                TrackCopiedVideoRaw(job.Item, job.FinalDst, res.CopiedVideoRawPaths);
                                TrackCopiedPixelShift(job.Item, job.FinalDst, res.CopiedPixelShiftPaths);
                            }

                            SafeSetItemStatusBadge(job.Item, FormatItemStatusBadge(
                                job.EffectiveFastMode,
                                hasSecondary,
                                secOk,
                                secondaryErr,
                                voiceOk,
                                sourceDeleteFailed,
                                voiceDeleteFailed,
                                job.IdenticalFound,
                                job.WillOverwritePrimary,
                                isCut,
                                job.KeepLockedSource));

                            emitPipelineProgress(false, job.EffectiveFastMode ? "copy" : "verify");
                        }
                        catch (OperationCanceledException)
                        {
                            if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                            if (job.NeedPrimaryWrite) TryDeletePartial(job.FinalDst + TempPartSuffix);
                            if (job.NeedSecondaryWrite) TryDeletePartial(job.FinalSecDst + TempPartSuffix);
                            RollbackBatchWrittenPath(batchWrittenPaths, pathLock, job.FinalDst, job.WillOverwritePrimary);
                            RollbackBatchWrittenPath(batchWrittenPaths, pathLock, job.FinalSecDst, job.WillOverwriteSecondary);
                            lock (resLock) { res.WasAborted = true; }
                        }
                        catch (Exception exVerify)
                        {
                            if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                            if (job.NeedPrimaryWrite) TryDeletePartial(job.FinalDst + TempPartSuffix);
                            if (job.NeedSecondaryWrite) TryDeletePartial(job.FinalSecDst + TempPartSuffix);
                            RollbackBatchWrittenPath(batchWrittenPaths, pathLock, job.FinalDst, job.WillOverwritePrimary);
                            RollbackBatchWrittenPath(batchWrittenPaths, pathLock, job.FinalSecDst, job.WillOverwriteSecondary);
                            SafeSetItemCopyError(job.Item, true);
                            SafeSetItemStatusBadge(job.Item, "失败: " + exVerify.Message);
                            Log(logCallback, string.Format("[错误] {0}: {1}", job.Item.FileName, exVerify.Message));
                            lock (resLock)
                            {
                                finishedItems++;
                                res.ErrorCount++;
                                if (failedSet.Add(job.Item))
                                    res.FailedItems.Add(job.Item);
                                indexedEntries.Add(new IndexedManifestEntry
                                {
                                    OrderIndex = job.OrderIndex,
                                    SubOrder = 0,
                                    Entry = new ManifestEntry
                                    {
                                        RelPath = job.FinalRel,
                                        TargetFullPath = job.FinalDst,
                                        SecondaryFullPath = job.FinalSecDst,
                                        Sha256 = "ERROR",
                                        SizeBytes = job.Item.SizeBytes,
                                        Status = "ERROR",
                                        SecondaryStatus = hasSecondary ? "ABORTED_ON_PRIMARY_ERR" : ""
                                    }
                                });
                            }
                        }
                        finally
                        {
                            if (job.DeferredHandles != null) { job.DeferredHandles.Dispose(); job.DeferredHandles = null; }
                            ReleaseReservedPath(inFlightReservedPaths, pathLock, ref priKey);
                            ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secKey);
                            lock (queueLock)
                            {
                                activeVerifiers--;
                                queuedBytes -= job.JobBytes;
                                if (queuedBytes < 0) queuedBytes = 0;
                                Monitor.PulseAll(queueLock);
                            }
                        }
                    }
                    }
                    catch (Exception exWorkerFatal)
                    {
                        Log(logCallback, "[流水线致命异常] 后台落盘/校验工作线程意外中止: " + exWorkerFatal.Message);
                        lock (resLock)
                        {
                            res.ErrorCount++;
                            res.WasAborted = true;
                        }
                        lock (queueLock)
                        {
                            stage2Faulted = true;
                            Monitor.PulseAll(queueLock);
                        }
                    }
                });
            }

            // Stage 1 (Producer): continuously read source card & write .nxpart + compute srcHash
            SourceCircuitBreakerState pipeBreaker = new SourceCircuitBreakerState();
            int pipeLastRetriedIdx = -1;
            try
            {
                for (int i = 0; i < totalCount; i++)
                {
                    if (cancelToken.IsCancellationRequested)
                    {
                        lock (resLock) { res.WasAborted = true; }
                        break;
                    }

                    MediaItem item = selectedItems[i];
                    SafeSetItemCopyError(item, false);
                    lock (progressLock)
                    {
                        producerIndex = i;
                        currentCopyFile = item.FileName;
                        currentCopyPct = 0.0;
                    }

                    string relPath = (item != null && !string.IsNullOrEmpty(item.FileName)) ? item.FileName : "";
                    string dstPath = "";
                    bool identicalFound = false;
                    bool willOverwritePrimary = false;
                    string matchedHash = null;
                    string suffixUsed = "";
                    string finalDst = "";
                    string finalRel = relPath;
                    string finalSecDst = "";
                    bool secIdenticalFound = true;
                    bool willOverwriteSecondary = false;
                    string primaryReservedKey = null;
                    string secondaryReservedKey = null;
                    bool mayHavePrimaryPart = false;
                    bool mayHaveSecondaryPart = false;
                    long itemReportedWriteBytes = 0;
                    DeferredWriteHandles currentDeferredHandles = null;

                    try
                    {
                        cancelToken.ThrowIfCancellationRequested();

                        relPath = item.GetTargetRelativePath(effRules);
                        dstPath = Path.Combine(normTargetMain, relPath);
                        finalDst = dstPath;
                        finalRel = relPath;
                        EnsurePathInsideRoot(normTargetMain, dstPath);
                        string dstDir = Path.GetDirectoryName(dstPath);
                        if (!string.IsNullOrEmpty(dstDir))
                            Directory.CreateDirectory(dstDir);

                        long lastDedupBytes = 0;
                        Action<long, long> onDedupProgress = delegate(long dedupDone, long dedupTotal)
                        {
                            if (dedupDone < lastDedupBytes) lastDedupBytes = 0;
                            long delta = dedupDone - lastDedupBytes;
                            lastDedupBytes = dedupDone;
                            if (delta > 0)
                            {
                                double nowSec = totalSw.Elapsed.TotalSeconds;
                                lock (progressLock) { dedupRateMeter.Record(nowSec, delta); }
                            }
                            emitPipelineProgress(false, "dedup");
                        };

                        if (AreSameFilePath(item.SourcePath, dstPath))
                            throw new IOException("源文件路径与归档目标路径完全相同，已中止写入以防覆盖或误删原件。");

                        DedupSourceCache dedupCache = new DedupSourceCache();
                        finalDst = ResolveTargetPathAndCheckIdentical(
                            item.SourcePath, dstPath, out identicalFound, out matchedHash, out suffixUsed,
                            cancelToken, onDedupProgress, bufferPool, inFlightReservedPaths, pathLock, out primaryReservedKey,
                            effRules.DuplicatePolicy, batchWrittenPaths, out willOverwritePrimary, sourceIoOpts, dedupCache);

                        EnsurePathInsideRoot(normTargetMain, finalDst);
                        if (AreSameFilePath(item.SourcePath, finalDst))
                            throw new IOException("源文件路径与归档目标路径完全相同，已中止写入以防覆盖或误删原件。");

                        finalRel = MakeRelativePath(normTargetMain, finalDst);
                        if (willOverwritePrimary)
                            Log(logCallback, string.Format("[校验覆写] 目标已有同名文件，将先校验后原子替换：{0}", finalRel));
                        else if (!string.IsNullOrEmpty(suffixUsed))
                            Log(logCallback, string.Format("[防覆盖自动重命名] {0} -> {1}", relPath, finalRel));

                        string preSecondaryErr = null;
                        if (hasSecondary)
                        {
                            string secCand = Path.Combine(normSecondaryMain, finalRel);
                            EnsurePathInsideRoot(normSecondaryMain, secCand);
                            if (AreSameFilePath(item.SourcePath, secCand))
                            {
                                preSecondaryErr = "副盘目标文件路径与源文件完全相同，已拦截写入以防覆盖原件。";
                                secIdenticalFound = false;
                            }
                            else
                            {
                                string secDir = Path.GetDirectoryName(secCand);
                                if (!string.IsNullOrEmpty(secDir))
                                {
                                    try { Directory.CreateDirectory(secDir); } catch { }
                                }
                                string secHash;
                                string secSuffix;
                                finalSecDst = ResolveTargetPathAndCheckIdentical(
                                    item.SourcePath, secCand, out secIdenticalFound, out secHash, out secSuffix,
                                    cancelToken, onDedupProgress, bufferPool, inFlightReservedPaths, pathLock, out secondaryReservedKey,
                                    effRules.DuplicatePolicy, batchWrittenPaths, out willOverwriteSecondary, sourceIoOpts, dedupCache);

                                if (AreSameFilePath(item.SourcePath, finalSecDst) || !IsPathInsideRoot(normSecondaryMain, finalSecDst))
                                {
                                    preSecondaryErr = "副盘目标文件路径与源文件相同或越界，已拦截写入以防覆盖原件。";
                                    secIdenticalFound = false;
                                }
                                else if (willOverwriteSecondary)
                                {
                                    Log(logCallback, string.Format("[副盘校验覆写] {0}", MakeRelativePath(normSecondaryMain, finalSecDst)));
                                }
                                else if (!string.IsNullOrEmpty(secSuffix))
                                {
                                    Log(logCallback, string.Format("[副盘防覆盖重命名] {0} -> {1}", finalRel, MakeRelativePath(normSecondaryMain, finalSecDst)));
                                }
                            }
                        }

                        if (dedupCache.QuickRejectedCount > 0 || dedupCache.SourceHashReusedCount > 0)
                        {
                            lock (resLock)
                            {
                                res.DedupQuickRejectedCount += dedupCache.QuickRejectedCount;
                                res.DedupSourceHashReusedCount += dedupCache.SourceHashReusedCount;
                            }
                        }

                        bool secOk = !hasSecondary || string.IsNullOrEmpty(preSecondaryErr);
                        bool needPrimaryWrite = !identicalFound;
                        bool needSecondaryWrite = hasSecondary && secOk && !secIdenticalFound;
                        bool keepLockedSource = isCut && keepProtectedOnCut && IsItemProtected(item);

                        if (!needPrimaryWrite && !needSecondaryWrite)
                        {
                            ReleaseReservedPath(inFlightReservedPaths, pathLock, ref primaryReservedKey);
                            ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secondaryReservedKey);

                            bool voiceOk = true;
                            bool voiceDeleteDeferred = false;
                            ManifestEntry wavEntry = null;
                            bool keepVoiceSource = isCut && keepProtectedOnCut && (keepLockedSource || IsPathReadOnly(item.PairedVoicePath));
                            if (secOk && item.HasVoiceMemo && File.Exists(item.PairedVoicePath) && !cancelToken.IsCancellationRequested)
                            {
                                long wavAdded = 0;
                                voiceOk = ProcessPairedVoiceMemo(
                                    item.PairedVoicePath,
                                    finalDst,
                                    normTargetMain,
                                    hasSecondary ? normSecondaryMain : null,
                                    suffixUsed,
                                    isCut,
                                    keepVoiceSource,
                                    usePriWriteThrough,
                                    useSecWriteThrough,
                                    isFastMode,
                                    bypassOsCacheOnVerify,
                                    bufferPool,
                                    nativePool,
                                    res,
                                    ref wavAdded,
                                    cancelToken,
                                    logCallback,
                                    inFlightReservedPaths,
                                    pathLock,
                                    resLock,
                                    null,
                                    effRules.DuplicatePolicy,
                                    batchWrittenPaths,
                                    true,
                                    out voiceDeleteDeferred,
                                    out wavEntry,
                                    sourceIoOpts);
                                if (wavAdded > 0)
                                {
                                    lock (progressLock)
                                    {
                                        totalWrittenBytes += wavAdded;
                                        totalVerifiedBytes += wavAdded;
                                        totalCommittedBytes += wavAdded;
                                    }
                                }
                            }

                            bool sourceDeleteFailed = false;
                            bool voiceDeleteFailed = false;
                            if (!secOk)
                            {
                                SafeSetItemCopyError(item, true);
                                SafeSetItemStatusBadge(item, "主盘跳过·副盘异常: " + preSecondaryErr);
                                lock (resLock)
                                {
                                    res.SecondaryErrorCount++;
                                    if (failedSet.Add(item))
                                        res.FailedItems.Add(item);
                                }
                                Log(logCallback, string.Format("[副盘失败] {0}: {1}", item.FileName, preSecondaryErr));
                            }
                            else if (!voiceOk)
                            {
                                SafeSetItemCopyError(item, true);
                                SafeSetItemStatusBadge(item, "已跳过·配对语音异常");
                                lock (resLock)
                                {
                                    if (failedSet.Add(item))
                                        res.FailedItems.Add(item);
                                }
                            }
                            else
                            {
                                if (isCut && !cancelToken.IsCancellationRequested)
                                {
                                    if (keepLockedSource)
                                    {
                                        lock (resLock) { res.ProtectedKeptCount++; }
                                    }
                                    else
                                    {
                                        try { DeleteSourceWithRetry(item.SourcePath); }
                                        catch (Exception exDel)
                                        {
                                            sourceDeleteFailed = true;
                                            SafeSetItemCopyError(item, true);
                                            lock (resLock)
                                            {
                                                res.ErrorCount++;
                                                if (failedSet.Add(item))
                                                    res.FailedItems.Add(item);
                                            }
                                            Log(logCallback, string.Format("[安全剪切提示] 目标已校验一致，但移除源卡文件失败 ({0}): {1}", item.FileName, exDel.Message));
                                        }
                                    }
                                    if (voiceDeleteDeferred && !keepVoiceSource)
                                    {
                                        if (sourceDeleteFailed)
                                        {
                                            if (wavEntry != null && (wavEntry.Status == "WAV_MOVED" || wavEntry.Status == "WAV_MOVED_FAST_NO_READBACK"))
                                                wavEntry.Status = isFastMode ? "WAV_COPIED_FAST_NO_READBACK" : "WAV_COPIED";
                                        }
                                        else
                                        {
                                            try { DeleteSourceWithRetry(item.PairedVoicePath); }
                                            catch (Exception exVDel)
                                            {
                                                voiceDeleteFailed = true;
                                                SafeSetItemCopyError(item, true);
                                                lock (resLock)
                                                {
                                                    res.ErrorCount++;
                                                    if (failedSet.Add(item))
                                                        res.FailedItems.Add(item);
                                                }
                                                if (wavEntry != null)
                                                    wavEntry.Status = "WAV_SOURCE_DELETE_FAILED";
                                                Log(logCallback, string.Format("[安全剪切提示] 移除配对语音失败 ({0}): {1}", Path.GetFileName(item.PairedVoicePath), exVDel.Message));
                                            }
                                        }
                                    }
                                }
                                SafeSetItemStatusBadge(item, sourceDeleteFailed
                                    ? "已校验跳过(移除源卡失败)"
                                    : (voiceDeleteFailed
                                        ? "已校验跳过(移除配对语音失败)"
                                        : (isCut
                                            ? (keepLockedSource ? "已校验跳过(保留加锁原件)" : "已校验跳过(移除源卡)")
                                            : "已跳过(校验一致)")));
                            }

                            lock (progressLock)
                            {
                                totalWrittenBytes += item.SizeBytes;
                                totalVerifiedBytes += item.SizeBytes;
                                totalCommittedBytes += item.SizeBytes;
                            }
                            lock (resLock)
                            {
                                finishedItems++;
                                res.SkippedCount++;
                                indexedEntries.Add(new IndexedManifestEntry
                                {
                                    OrderIndex = i,
                                    SubOrder = 0,
                                    Entry = new ManifestEntry
                                    {
                                        RelPath = finalRel,
                                        TargetFullPath = finalDst,
                                        SecondaryFullPath = finalSecDst,
                                        Sha256 = matchedHash ?? "",
                                        SizeBytes = item.SizeBytes,
                                        Status = sourceDeleteFailed ? "SKIPPED_SOURCE_DELETE_FAILED" : ((isCut && keepLockedSource) ? "SKIPPED_LOCKED_KEPT" : "SKIPPED_IDENTICAL"),
                                        SecondaryStatus = !hasSecondary ? "" : (secOk ? "SECONDARY_SKIPPED" : "SECONDARY_ERROR")
                                    }
                                });
                                if (wavEntry != null)
                                {
                                    indexedEntries.Add(new IndexedManifestEntry
                                    {
                                        OrderIndex = i,
                                        SubOrder = 1,
                                        Entry = wavEntry
                                    });
                                }
                                TrackCopiedVideoRaw(item, finalDst, res.CopiedVideoRawPaths);
                                TrackCopiedPixelShift(item, finalDst, res.CopiedPixelShiftPaths);
                            }
                            pipeBreaker.RecordHealthyItem();
                            emitPipelineProgress(false, "copy");
                            continue;
                        }

                        // Dynamic backpressure gate BEFORE allocating/writing next .nxpart when Stage 2 queue is full
                        long estJobBytes = Math.Max(0L, item.SizeBytes);
                        bool abortedByStage2Fault = false;
                        lock (queueLock)
                        {
                            while (!cancelToken.IsCancellationRequested &&
                                   !stage2Faulted &&
                                   ((verifyQueue.Count + activeVerifiers) >= maxQueuedJobs ||
                                    ((verifyQueue.Count + activeVerifiers) > 0 && queuedBytes + estJobBytes > maxQueuedBytes)))
                            {
                                Monitor.Wait(queueLock, 100);
                            }
                            abortedByStage2Fault = stage2Faulted;
                        }
                        if (abortedByStage2Fault)
                        {
                            ReleaseReservedPath(inFlightReservedPaths, pathLock, ref primaryReservedKey);
                            ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secondaryReservedKey);
                            lock (resLock) { res.WasAborted = true; }
                            break;
                        }
                        cancelToken.ThrowIfCancellationRequested();

                        mayHavePrimaryPart = needPrimaryWrite;
                        mayHaveSecondaryPart = needSecondaryWrite;

                        bool preSecValidForWrite = needSecondaryWrite && string.IsNullOrEmpty(preSecondaryErr);
                        bool forceStrictForOverwrite = (needPrimaryWrite && willOverwritePrimary) || (preSecValidForWrite && willOverwriteSecondary);
                        bool jobEffectiveFastMode = isFastMode && !forceStrictForOverwrite;

                        long lastFileCopied = 0;
                        string writeSecErr;
                        long actualCopiedBytes;
                        string srcHash = WriteDestinationsAndComputeSourceHash(
                            item.SourcePath,
                            finalDst,
                            needPrimaryWrite,
                            finalSecDst,
                            needSecondaryWrite,
                            usePriWriteThrough,
                            useSecWriteThrough,
                            jobEffectiveFastMode,
                            null,
                            null,
                            bufferPool,
                            cancelToken,
                            delegate(long fileDone, double spdBps)
                            {
                                long delta = fileDone - lastFileCopied;
                                if (delta > 0)
                                {
                                    lastFileCopied = fileDone;
                                    itemReportedWriteBytes += delta;
                                    double nowSec = totalSw.Elapsed.TotalSeconds;
                                    long wDelta = (long)Math.Round(delta * writeWeight);
                                    double fpct = item.SizeBytes > 0 ? Math.Min(100.0, 100.0 * fileDone / item.SizeBytes) : 100.0;
                                    lock (progressLock)
                                    {
                                        totalWrittenBytes += delta;
                                        currentCopyPct = fpct;
                                        copyRateMeter.Record(nowSec, delta);
                                        if (wDelta > 0) combinedWeightedMeter.Record(nowSec, wDelta);
                                    }
                                    emitPipelineProgress(false, "copy");
                                }
                            },
                            out writeSecErr,
                            out actualCopiedBytes,
                            out currentDeferredHandles,
                            sourceIoOpts);

                        long verifiedSizeBytes = (needPrimaryWrite && actualCopiedBytes >= 0) ? actualCopiedBytes : item.SizeBytes;
                        long remWriteDelta = Math.Max(0L, verifiedSizeBytes - lastFileCopied);
                        if (remWriteDelta > 0)
                        {
                            itemReportedWriteBytes += remWriteDelta;
                            double nowSec = totalSw.Elapsed.TotalSeconds;
                            long wDelta = (long)Math.Round(remWriteDelta * writeWeight);
                            lock (progressLock)
                            {
                                totalWrittenBytes += remWriteDelta;
                                if (wDelta > 0) combinedWeightedMeter.Record(nowSec, wDelta);
                            }
                        }

                        if (string.IsNullOrEmpty(srcHash))
                            srcHash = matchedHash ?? "";
                        string combinedSecErr = !string.IsNullOrEmpty(preSecondaryErr) ? preSecondaryErr : writeSecErr;
                        bool effectiveNeedSecVerify = needSecondaryWrite && string.IsNullOrEmpty(combinedSecErr);

                        DecoupledVerifyJob job = new DecoupledVerifyJob
                        {
                            OrderIndex = i,
                            Item = item,
                            FinalDst = finalDst,
                            FinalRel = finalRel,
                            FinalSecDst = finalSecDst,
                            SuffixUsed = suffixUsed,
                            SrcHash = srcHash,
                            PreSecondaryErr = combinedSecErr,
                            NeedPrimaryWrite = needPrimaryWrite,
                            NeedSecondaryWrite = effectiveNeedSecVerify,
                            IdenticalFound = identicalFound,
                            SecIdenticalFound = secIdenticalFound,
                            WillOverwritePrimary = willOverwritePrimary,
                            WillOverwriteSecondary = willOverwriteSecondary,
                            EffectiveFastMode = jobEffectiveFastMode,
                            KeepLockedSource = keepLockedSource,
                            VerifiedSizeBytes = verifiedSizeBytes,
                            JobBytes = Math.Max(0L, verifiedSizeBytes),
                            PrimaryReservedKey = primaryReservedKey,
                            SecondaryReservedKey = secondaryReservedKey,
                            DeferredHandles = currentDeferredHandles
                        };

                        // Ownership of handles, reserved keys & .nxpart files transfers cleanly to Stage 2
                        currentDeferredHandles = null;
                        primaryReservedKey = null;
                        secondaryReservedKey = null;
                        mayHavePrimaryPart = false;
                        mayHaveSecondaryPart = false;

                        lock (queueLock)
                        {
                            verifyQueue.Enqueue(job);
                            queuedBytes += job.JobBytes;
                            Monitor.PulseAll(queueLock);
                        }
                        pipeBreaker.RecordHealthyItem();
                        emitPipelineProgress(false, "copy");
                    }
                    catch (OperationCanceledException)
                    {
                        if (currentDeferredHandles != null) { currentDeferredHandles.Dispose(); currentDeferredHandles = null; }
                        if (itemReportedWriteBytes > 0)
                        {
                            lock (progressLock)
                            {
                                totalWrittenBytes = Math.Max(totalCommittedBytes, totalWrittenBytes - itemReportedWriteBytes);
                            }
                        }
                        if (mayHavePrimaryPart) TryDeletePartial(finalDst + TempPartSuffix);
                        if (mayHaveSecondaryPart) TryDeletePartial(finalSecDst + TempPartSuffix);
                        ReleaseReservedPath(inFlightReservedPaths, pathLock, ref primaryReservedKey);
                        ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secondaryReservedKey);
                        RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalDst, willOverwritePrimary);
                        RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalSecDst, willOverwriteSecondary);
                        lock (resLock) { res.WasAborted = true; }
                        break;
                    }
                    catch (Exception exCopy)
                    {
                        if (currentDeferredHandles != null) { currentDeferredHandles.Dispose(); currentDeferredHandles = null; }
                        if (itemReportedWriteBytes > 0)
                        {
                            lock (progressLock)
                            {
                                totalWrittenBytes = Math.Max(totalCommittedBytes, totalWrittenBytes - itemReportedWriteBytes);
                            }
                        }
                        if (mayHavePrimaryPart) TryDeletePartial(finalDst + TempPartSuffix);
                        if (mayHaveSecondaryPart) TryDeletePartial(finalSecDst + TempPartSuffix);
                        ReleaseReservedPath(inFlightReservedPaths, pathLock, ref primaryReservedKey);
                        ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secondaryReservedKey);
                        RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalDst, willOverwritePrimary);
                        RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalSecDst, willOverwriteSecondary);

                        SourceDeviceIOException sde = exCopy as SourceDeviceIOException;
                        bool srcOffline = sde != null && CheckSourceOffline(item.SourcePath, sourceIoOpts.OfflineCheck);
                        if (sde != null && pipeLastRetriedIdx != i && !cancelToken.IsCancellationRequested && !srcOffline)
                        {
                            pipeLastRetriedIdx = i;
                            Log(logCallback, string.Format("[源卡重试] 读取 {0} 遇到设备异常 ({1})，等待 {2}ms 后重试一次...",
                                item.FileName, FormatDeviceWin32ErrorHint(sde.Win32ErrorCode), sourceIoOpts.RetryDelayMs));
                            if (WaitForTransientRetry(cancelToken, sourceIoOpts.RetryDelayMs))
                            {
                                if (!CheckSourceOffline(item.SourcePath, sourceIoOpts.OfflineCheck))
                                {
                                    i--;
                                    continue;
                                }
                                srcOffline = true;
                            }
                            else if (cancelToken.IsCancellationRequested)
                            {
                                lock (resLock) { res.WasAborted = true; }
                                break;
                            }
                        }

                        SafeSetItemCopyError(item, true);
                        SafeSetItemStatusBadge(item, "失败: " + exCopy.Message);
                        Log(logCallback, string.Format("[错误] {0}: {1}", item.FileName, exCopy.Message));
                        lock (resLock)
                        {
                            finishedItems++;
                            res.ErrorCount++;
                            if (failedSet.Add(item))
                                res.FailedItems.Add(item);
                            indexedEntries.Add(new IndexedManifestEntry
                            {
                                OrderIndex = i,
                                SubOrder = 0,
                                Entry = new ManifestEntry
                                {
                                    RelPath = finalRel,
                                    TargetFullPath = finalDst,
                                    SecondaryFullPath = finalSecDst,
                                    Sha256 = "ERROR",
                                    SizeBytes = item.SizeBytes,
                                    Status = "ERROR",
                                    SecondaryStatus = hasSecondary ? "ABORTED_ON_PRIMARY_ERR" : ""
                                }
                            });
                        }

                        if (sde != null)
                        {
                            int remaining = Math.Max(0, totalCount - 1 - i);
                            if (pipeBreaker.RecordSourceHardwareError(item.SourcePath, sde.Win32ErrorCode, srcOffline, remaining))
                            {
                                Log(logCallback, "[源卡熔断] " + pipeBreaker.TripReason);
                                lock (resLock)
                                {
                                    res.CircuitBreakerTripped = true;
                                    res.CircuitBreakerReason = pipeBreaker.TripReason;
                                    for (int rem = i + 1; rem < totalCount; rem++)
                                    {
                                        MediaItem remItem = selectedItems[rem];
                                        ManifestEntry abEntry = CreateCircuitBreakerAbortedEntry(remItem, normTargetMain, normSecondaryMain, hasSecondary, effRules);
                                        finishedItems++;
                                        res.ErrorCount++;
                                        res.CircuitBreakerAbortedCount++;
                                        if (failedSet.Add(remItem))
                                            res.FailedItems.Add(remItem);
                                        indexedEntries.Add(new IndexedManifestEntry
                                        {
                                            OrderIndex = rem,
                                            SubOrder = 0,
                                            Entry = abEntry
                                        });
                                    }
                                }
                                emitPipelineProgress(true, "copy");
                                break;
                            }
                        }
                    }
                }
            }
            finally
            {
                lock (queueLock)
                {
                    producerFinished = true;
                    Monitor.PulseAll(queueLock);
                }
            }

            try { Task.WaitAll(verifyTasks); }
            catch (AggregateException aggEx)
            {
                Exception inner = aggEx.Flatten().InnerException ?? aggEx;
                Log(logCallback, "[流水线异常] 后台工作线程退出异常: " + inner.Message);
                lock (resLock)
                {
                    if (res.ErrorCount == 0) res.ErrorCount++;
                    res.WasAborted = true;
                }
            }
            finally
            {
                // Guaranteed cleanup drain: if any queued jobs were left behind by a faulted Stage 2 worker,
                // close their deferred file handles, remove orphaned .puddingpart files, and record them in FailedItems/Entries
                // so "Retry Failed Items" never silently drops queued items.
                List<DecoupledVerifyJob> leftovers = null;
                lock (queueLock)
                {
                    if (verifyQueue.Count > 0)
                    {
                        leftovers = new List<DecoupledVerifyJob>(verifyQueue.Count);
                        while (verifyQueue.Count > 0)
                        {
                            DecoupledVerifyJob lj = verifyQueue.Dequeue();
                            if (lj != null) leftovers.Add(lj);
                        }
                    }
                    queuedBytes = 0;
                }
                if (leftovers != null)
                {
                    for (int li = 0; li < leftovers.Count; li++)
                    {
                        DecoupledVerifyJob leftover = leftovers[li];
                        if (leftover.DeferredHandles != null)
                        {
                            leftover.DeferredHandles.Dispose();
                            leftover.DeferredHandles = null;
                        }
                        if (leftover.NeedPrimaryWrite) TryDeletePartial(leftover.FinalDst + TempPartSuffix);
                        if (leftover.NeedSecondaryWrite) TryDeletePartial(leftover.FinalSecDst + TempPartSuffix);
                        string pKey = leftover.PrimaryReservedKey;
                        string sKey = leftover.SecondaryReservedKey;
                        ReleaseReservedPath(inFlightReservedPaths, pathLock, ref pKey);
                        ReleaseReservedPath(inFlightReservedPaths, pathLock, ref sKey);
                        RollbackBatchWrittenPath(batchWrittenPaths, pathLock, leftover.FinalDst, leftover.WillOverwritePrimary);
                        RollbackBatchWrittenPath(batchWrittenPaths, pathLock, leftover.FinalSecDst, leftover.WillOverwriteSecondary);

                        if (leftover.Item != null)
                        {
                            bool byCancel = cancelToken.IsCancellationRequested;
                            SafeSetItemCopyError(leftover.Item, true);
                            SafeSetItemStatusBadge(leftover.Item, byCancel ? "已中止: 未完成落盘校验" : "失败: 后台校验线程意外中止");
                            lock (resLock)
                            {
                                finishedItems++;
                                res.ErrorCount++;
                                if (failedSet.Add(leftover.Item))
                                    res.FailedItems.Add(leftover.Item);
                                indexedEntries.Add(new IndexedManifestEntry
                                {
                                    OrderIndex = leftover.OrderIndex,
                                    SubOrder = 0,
                                    Entry = new ManifestEntry
                                    {
                                        RelPath = leftover.FinalRel ?? "",
                                        TargetFullPath = leftover.FinalDst ?? "",
                                        SecondaryFullPath = leftover.FinalSecDst ?? "",
                                        Sha256 = "ABORTED",
                                        SizeBytes = leftover.Item.SizeBytes,
                                        Status = "ABORTED",
                                        SecondaryStatus = hasSecondary ? "ABORTED" : ""
                                    }
                                });
                            }
                        }
                    }
                }
            }

            indexedEntries.Sort(delegate(IndexedManifestEntry a, IndexedManifestEntry b)
            {
                int c = a.OrderIndex.CompareTo(b.OrderIndex);
                return c != 0 ? c : a.SubOrder.CompareTo(b.SubOrder);
            });
            foreach (IndexedManifestEntry ie in indexedEntries)
                res.Entries.Add(ie.Entry);

            return totalCommittedBytes;
        }

        private static long ExecuteConcurrentSourceGroups(
            List<SourceQueueGroup> groups,
            int workerCount,
            string scheduleSummary,
            int totalCount,
            long totalBytes,
            string normTargetMain,
            string normSecondaryMain,
            bool hasSecondary,
            bool isCut,
            bool keepProtectedOnCut,
            bool usePriWriteThrough,
            bool useSecWriteThrough,
            bool isFastMode,
            bool bypassOsCacheOnVerify,
            IngestRules effRules,
            Stopwatch totalSw,
            CopyBufferPool bufferPool,
            AlignedNativeBufferPool nativePool,
            SourceIoRuntimeOptions sourceIoOpts,
            CopyExecutionResult res,
            HashSet<MediaItem> failedSet,
            CancellationToken cancelToken,
            Action<CopyProgressSnapshot> progressCallback,
            Action<string> logCallback)
        {
            object pathLock = new object();
            HashSet<string> inFlightReservedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> batchWrittenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            object resLock = new object();
            object progressLock = new object();

            List<IndexedManifestEntry> indexedEntries = new List<IndexedManifestEntry>();
            SlidingWindowSpeedMeter combinedWeightedMeter = new SlidingWindowSpeedMeter(1.5, 0.12);
            SlidingWindowSpeedMeter combinedCopyMeter = new SlidingWindowSpeedMeter(1.5, 0.12);
            SlidingWindowSpeedMeter combinedVerifyMeter = new SlidingWindowSpeedMeter(1.5, 0.12);
            DateTime lastUiReport = DateTime.MinValue;
            long totalCompletedBytes = 0;
            int totalFinishedItems = 0;
            int nextGroupIndex = -1;

            Action<bool, string> emitMergedProgress = delegate(bool force, string activePhaseHint)
            {
                CopyProgressSnapshot snap = null;
                lock (progressLock)
                {
                    DateTime now = DateTime.UtcNow;
                    if (!force && (now - lastUiReport).TotalMilliseconds < 65)
                        return;
                    lastUiReport = now;

                    double nowSec = totalSw.Elapsed.TotalSeconds;
                    long overallDone = 0;
                    int activeWorkers = 0;
                    double sumActiveSpeedBps = 0.0;
                    string firstActiveFile = "";
                    double firstActivePct = 0.0;
                    List<SourceCardProgress> cardSnapshots = new List<SourceCardProgress>(groups.Count);

                    for (int g = 0; g < groups.Count; g++)
                    {
                        SourceQueueGroup grp = groups[g];
                        long gDone = grp.CompletedBytes + grp.InFlightWeightedBytes;
                        if (gDone > grp.TotalBytes && grp.TotalBytes > 0)
                            gDone = grp.TotalBytes;
                        overallDone += gDone;

                        double gSpd = 0.0;
                        if (string.Equals(grp.State, "running", StringComparison.Ordinal))
                        {
                            activeWorkers++;
                            gSpd = grp.SpeedMeter.GetBytesPerSecond(nowSec);
                            if (gSpd <= 1.0 && grp.LastKnownSpeedBps > 1.0)
                                gSpd = grp.LastKnownSpeedBps;
                            sumActiveSpeedBps += gSpd;
                            if (string.IsNullOrEmpty(firstActiveFile) && !string.IsNullOrEmpty(grp.CurrentFileName))
                            {
                                firstActiveFile = grp.CurrentFileName;
                                firstActivePct = grp.TotalBytes > 0 ? Math.Min(100.0, 100.0 * gDone / grp.TotalBytes) : 100.0;
                            }
                        }

                        cardSnapshots.Add(new SourceCardProgress
                        {
                            SourceKey = grp.GroupKey,
                            SourceLabel = grp.DisplayLabel,
                            DoneFiles = grp.DoneFiles,
                            TotalFiles = grp.Items.Count,
                            DoneBytes = gDone,
                            TotalBytes = grp.TotalBytes,
                            SpeedBytesPerSec = gSpd,
                            CurrentFileName = grp.CurrentFileName ?? "",
                            State = grp.State
                        });
                    }

                    if (overallDone > totalBytes && totalBytes > 0)
                        overallDone = totalBytes;

                    double copyBps = combinedCopyMeter.GetBytesPerSecond(nowSec);
                    double verifyBps = combinedVerifyMeter.GetBytesPerSecond(nowSec);
                    double weightedBps = combinedWeightedMeter.GetBytesPerSecond(nowSec);
                    double displayBps = sumActiveSpeedBps > 1.0
                        ? sumActiveSpeedBps
                        : (copyBps > 1.0 ? copyBps : verifyBps);
                    long remBytes = Math.Max(0L, totalBytes - overallDone);
                    double eta = weightedBps > 1024.0
                        ? (remBytes / weightedBps)
                        : (displayBps > 1024.0 ? (remBytes / displayBps) : -1.0);

                    int curDoneFiles;
                    int sucCnt;
                    int skpCnt;
                    int prtCnt;
                    int errCnt;
                    lock (resLock)
                    {
                        curDoneFiles = Math.Min(totalCount, totalFinishedItems + Math.Max(0, activeWorkers));
                        sucCnt = res.SuccessCount;
                        skpCnt = res.SkippedCount;
                        prtCnt = res.ProtectedKeptCount;
                        errCnt = res.ErrorCount;
                    }

                    snap = new CopyProgressSnapshot
                    {
                        State = "running",
                        CurrentPhase = string.IsNullOrEmpty(activePhaseHint) ? "copy" : activePhaseHint,
                        CurrentIndex = curDoneFiles,
                        TotalFiles = totalCount,
                        BytesCopied = overallDone,
                        TotalBytes = totalBytes,
                        CurrentFileName = firstActiveFile,
                        CurrentFilePercent = firstActivePct,
                        SpeedBytesPerSec = displayBps,
                        CopySpeedBytesPerSec = copyBps > 1.0 ? copyBps : displayBps,
                        VerifySpeedBytesPerSec = verifyBps,
                        EtaSeconds = eta,
                        SuccessCount = sucCnt,
                        SkippedCount = skpCnt,
                        ProtectedKeptCount = prtCnt,
                        ErrorCount = errCnt,
                        ActiveWorkerCount = activeWorkers > 0 ? activeWorkers : workerCount,
                        PlannedWorkerCount = workerCount,
                        IsMultiCardConcurrent = true,
                        ScheduleSummary = scheduleSummary,
                        SourceProgressList = cardSnapshots,
                        StatusMessage = string.Format("多卡并发归档 ({0}路) · {1}/{2}",
                            activeWorkers > 0 ? activeWorkers : workerCount, curDoneFiles, totalCount)
                    };
                }

                if (snap != null)
                    ReportProgress(progressCallback, snap);
            };

            Task[] workers = new Task[workerCount];
            for (int w = 0; w < workerCount; w++)
            {
                workers[w] = Task.Run(delegate
                {
                    while (true)
                    {
                        if (cancelToken.IsCancellationRequested)
                        {
                            lock (resLock) { res.WasAborted = true; }
                            break;
                        }

                        int gIdx = Interlocked.Increment(ref nextGroupIndex);
                        if (gIdx >= groups.Count)
                            break;

                        SourceQueueGroup grp = groups[gIdx];
                        SourceCircuitBreakerState grpBreaker = new SourceCircuitBreakerState();
                        int grpLastRetriedIdx = -1;
                        try
                        {
                        lock (progressLock)
                        {
                            grp.State = "running";
                            grp.SpeedMeter.StartSegment(totalSw.Elapsed.TotalSeconds);
                        }
                        emitMergedProgress(true, "copy");

                        for (int k = 0; k < grp.Items.Count; k++)
                        {
                            if (cancelToken.IsCancellationRequested)
                            {
                                lock (resLock) { res.WasAborted = true; }
                                break;
                            }

                            IndexedMediaItem indexed = grp.Items[k];
                            MediaItem item = indexed.Item;
                            SafeSetItemCopyError(item, false);

                            lock (progressLock)
                            {
                                grp.CurrentFileName = item.FileName ?? "";
                                grp.InFlightWeightedBytes = 0;
                            }

                            string relPath = (item != null && !string.IsNullOrEmpty(item.FileName)) ? item.FileName : "";
                            string dstPath = "";
                            string dstDir = "";
                            bool identicalFound = false;
                            string matchedHash = null;
                            string suffixUsed = "";
                            string finalDst = "";
                            string finalRel = relPath;
                            string finalSecDst = "";
                            bool secIdenticalFound = true;
                            bool willOverwritePrimary = false;
                            bool willOverwriteSecondary = false;
                            bool mayHavePrimaryPart = false;
                            bool mayHaveSecondaryPart = false;
                            string primaryReservedKey = null;
                            string secondaryReservedKey = null;

                            try
                            {
                                relPath = item.GetTargetRelativePath(effRules);
                                dstPath = Path.Combine(normTargetMain, relPath);
                                finalDst = dstPath;
                                finalRel = relPath;
                                EnsurePathInsideRoot(normTargetMain, dstPath);
                                dstDir = Path.GetDirectoryName(dstPath);

                                if (AreSameFilePath(item.SourcePath, dstPath))
                                    throw new IOException("源文件路径与归档目标路径完全相同，已中止写入以防覆盖或误删原件。");

                                if (!string.IsNullOrEmpty(dstDir))
                                    Directory.CreateDirectory(dstDir);
                                bool keepLockedSource = isCut && keepProtectedOnCut && IsItemProtected(item);
                                if (keepLockedSource)
                                    SafeSetItemProtected(item, true);

                                long lastDedupHashed = 0;
                                DedupSourceCache dedupCache = new DedupSourceCache();
                                finalDst = ResolveTargetPathAndCheckIdentical(
                                    item.SourcePath,
                                    dstPath,
                                    out identicalFound,
                                    out matchedHash,
                                    out suffixUsed,
                                    cancelToken,
                                    delegate(long hashed, long estTotal)
                                    {
                                        long d = hashed - lastDedupHashed;
                                        if (d > 0)
                                        {
                                            lastDedupHashed = hashed;
                                            double nowSec = totalSw.Elapsed.TotalSeconds;
                                            lock (progressLock)
                                            {
                                                grp.SpeedMeter.Record(nowSec, d);
                                                double frac = estTotal > 0 ? Math.Min(1.0, (double)hashed / estTotal) : 1.0;
                                                grp.InFlightWeightedBytes = (long)Math.Round(item.SizeBytes * frac);
                                            }
                                            emitMergedProgress(false, "dedup");
                                        }
                                    },
                                    bufferPool,
                                    inFlightReservedPaths,
                                    pathLock,
                                    out primaryReservedKey,
                                    effRules.DuplicatePolicy,
                                    batchWrittenPaths,
                                    out willOverwritePrimary,
                                    sourceIoOpts,
                                    dedupCache);

                                EnsurePathInsideRoot(normTargetMain, finalDst);
                                if (AreSameFilePath(item.SourcePath, finalDst))
                                    throw new IOException("目标文件与源文件指向同一物理文件，已拦截防覆盖损坏与误删原件。");

                                finalRel = MakeRelativePath(normTargetMain, finalDst);
                                if (willOverwritePrimary)
                                    Log(logCallback, string.Format("[校验覆写] [{0}] {1}", grp.DisplayLabel, finalRel));

                                string secondaryErr = null;
                                if (hasSecondary)
                                {
                                    try
                                    {
                                        string secCandidate = Path.Combine(normSecondaryMain, finalRel);
                                        EnsurePathInsideRoot(normSecondaryMain, secCandidate);
                                        if (AreSameFilePath(item.SourcePath, secCandidate))
                                        {
                                            secondaryErr = "副盘目标路径与源文件相同，已拦截写入。";
                                            secIdenticalFound = false;
                                        }
                                        else
                                        {
                                            string secDir = Path.GetDirectoryName(secCandidate);
                                            if (!string.IsNullOrEmpty(secDir))
                                                Directory.CreateDirectory(secDir);
                                            string secMatchedHash;
                                            string secSuffix;
                                            finalSecDst = ResolveTargetPathAndCheckIdentical(
                                                item.SourcePath,
                                                secCandidate,
                                                out secIdenticalFound,
                                                out secMatchedHash,
                                                out secSuffix,
                                                cancelToken,
                                                null,
                                                bufferPool,
                                                inFlightReservedPaths,
                                                pathLock,
                                                out secondaryReservedKey,
                                                effRules.DuplicatePolicy,
                                                batchWrittenPaths,
                                                out willOverwriteSecondary,
                                                sourceIoOpts,
                                                dedupCache);
                                            if (AreSameFilePath(item.SourcePath, finalSecDst) || !IsPathInsideRoot(normSecondaryMain, finalSecDst))
                                            {
                                                secondaryErr = "副盘目标路径与源文件相同或越界，已拦截写入。";
                                                secIdenticalFound = false;
                                            }
                                            if (string.IsNullOrEmpty(matchedHash) && !string.IsNullOrEmpty(secMatchedHash))
                                                matchedHash = secMatchedHash;
                                        }
                                    }
                                    catch (OperationCanceledException)
                                    {
                                        throw;
                                    }
                                    catch (SourceDeviceIOException)
                                    {
                                        throw;
                                    }
                                    catch (Exception exSecPrep)
                                    {
                                        secondaryErr = "副盘准备失败: " + exSecPrep.Message;
                                        secIdenticalFound = false;
                                    }
                                }

                                if (dedupCache.QuickRejectedCount > 0 || dedupCache.SourceHashReusedCount > 0)
                                {
                                    lock (resLock)
                                    {
                                        res.DedupQuickRejectedCount += dedupCache.QuickRejectedCount;
                                        res.DedupSourceHashReusedCount += dedupCache.SourceHashReusedCount;
                                    }
                                }

                                bool needPrimaryWrite = !identicalFound;
                                bool needSecondaryWrite = hasSecondary && string.IsNullOrEmpty(secondaryErr) && !secIdenticalFound;

                                if (!needPrimaryWrite && !needSecondaryWrite)
                                {
                                    bool secOk = !hasSecondary || string.IsNullOrEmpty(secondaryErr);
                                    bool voiceSecOk = true;
                                    bool voiceDeleteDeferred = false;
                                    ManifestEntry wavEntry = null;
                                    bool keepVoiceSource = isCut && keepProtectedOnCut && (keepLockedSource || IsPathReadOnly(item.PairedVoicePath));
                                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref primaryReservedKey);
                                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secondaryReservedKey);

                                    if (secOk && item.HasVoiceMemo && File.Exists(item.PairedVoicePath) && !cancelToken.IsCancellationRequested)
                                    {
                                        long wavAddedBytes = 0;
                                        voiceSecOk = ProcessPairedVoiceMemo(
                                            item.PairedVoicePath,
                                            finalDst,
                                            normTargetMain,
                                            hasSecondary ? normSecondaryMain : null,
                                            suffixUsed,
                                            isCut,
                                            keepVoiceSource,
                                            usePriWriteThrough,
                                            useSecWriteThrough,
                                            isFastMode,
                                            bypassOsCacheOnVerify,
                                            bufferPool,
                                            nativePool,
                                            res,
                                            ref wavAddedBytes,
                                            cancelToken,
                                            logCallback,
                                            inFlightReservedPaths,
                                            pathLock,
                                            resLock,
                                            null,
                                            effRules.DuplicatePolicy,
                                            batchWrittenPaths,
                                            true,
                                            out voiceDeleteDeferred,
                                            out wavEntry,
                                            sourceIoOpts);
                                        if (wavAddedBytes > 0)
                                        {
                                            lock (progressLock) { grp.CompletedBytes += wavAddedBytes; }
                                            lock (resLock) { totalCompletedBytes += wavAddedBytes; }
                                        }
                                    }

                                    bool sourceDeleteFailed = false;
                                    bool voiceDeleteFailed = false;
                                    if (!secOk)
                                    {
                                        SafeSetItemCopyError(item, true);
                                        SafeSetItemStatusBadge(item, "主盘跳过·副盘异常: " + secondaryErr);
                                        lock (resLock)
                                        {
                                            res.SecondaryErrorCount++;
                                            if (failedSet.Add(item))
                                                res.FailedItems.Add(item);
                                        }
                                        Log(logCallback, string.Format("[副盘失败] [{0}] {1}: {2}", grp.DisplayLabel, item.FileName, secondaryErr));
                                        if (isCut)
                                            Log(logCallback, "[安全剪切保护] 因副盘备份失败，已保留原卡文件: " + item.FileName);
                                    }
                                    else if (!voiceSecOk)
                                    {
                                        SafeSetItemCopyError(item, true);
                                        SafeSetItemStatusBadge(item, "主跳过·配对语音异常");
                                        lock (resLock)
                                        {
                                            if (failedSet.Add(item))
                                                res.FailedItems.Add(item);
                                        }
                                    }
                                    else
                                    {
                                        if (isCut && !cancelToken.IsCancellationRequested)
                                        {
                                            if (keepLockedSource)
                                            {
                                                lock (resLock) { res.ProtectedKeptCount++; }
                                            }
                                            else
                                            {
                                                try
                                                {
                                                    DeleteSourceWithRetry(item.SourcePath);
                                                }
                                                catch (Exception exDel)
                                                {
                                                    sourceDeleteFailed = true;
                                                    SafeSetItemCopyError(item, true);
                                                    lock (resLock)
                                                    {
                                                        res.ErrorCount++;
                                                        if (failedSet.Add(item))
                                                            res.FailedItems.Add(item);
                                                    }
                                                    Log(logCallback, string.Format("[安全剪切提示] [{0}] 目标已校验一致，但移除源卡文件失败 ({1}): {2}", grp.DisplayLabel, item.FileName, exDel.Message));
                                                }
                                            }
                                            if (voiceDeleteDeferred && !keepVoiceSource)
                                            {
                                                if (sourceDeleteFailed)
                                                {
                                                    if (wavEntry != null && (wavEntry.Status == "WAV_MOVED" || wavEntry.Status == "WAV_MOVED_FAST_NO_READBACK"))
                                                        wavEntry.Status = isFastMode ? "WAV_COPIED_FAST_NO_READBACK" : "WAV_COPIED";
                                                }
                                                else
                                                {
                                                    try { DeleteSourceWithRetry(item.PairedVoicePath); }
                                                    catch (Exception exVDel)
                                                    {
                                                        voiceDeleteFailed = true;
                                                        SafeSetItemCopyError(item, true);
                                                        lock (resLock)
                                                        {
                                                            res.ErrorCount++;
                                                            if (failedSet.Add(item))
                                                                res.FailedItems.Add(item);
                                                        }
                                                        if (wavEntry != null)
                                                            wavEntry.Status = "WAV_SOURCE_DELETE_FAILED";
                                                        Log(logCallback, string.Format("[安全剪切提示] [{0}] 移除配对语音失败: {1}", grp.DisplayLabel, exVDel.Message));
                                                    }
                                                }
                                            }
                                        }
                                        SafeSetItemStatusBadge(item, sourceDeleteFailed
                                            ? "已校验跳过(移除源卡失败)"
                                            : (voiceDeleteFailed
                                                ? "已校验跳过(移除配对语音失败)"
                                                : (isCut
                                                    ? (keepLockedSource ? "已跳过(保留加锁原件)" : "已跳过(移除源)")
                                                    : "已存在(跳过)")));
                                    }

                                    lock (progressLock)
                                    {
                                        grp.CompletedBytes += item.SizeBytes;
                                        grp.InFlightWeightedBytes = 0;
                                        grp.DoneFiles++;
                                    }
                                    lock (resLock)
                                    {
                                        totalCompletedBytes += item.SizeBytes;
                                        totalFinishedItems++;
                                        res.SkippedCount++;
                                        indexedEntries.Add(new IndexedManifestEntry
                                        {
                                            OrderIndex = indexed.OrderIndex,
                                            SubOrder = 0,
                                            Entry = new ManifestEntry
                                            {
                                                RelPath = finalRel,
                                                TargetFullPath = finalDst,
                                                SecondaryFullPath = finalSecDst,
                                                Sha256 = matchedHash ?? "",
                                                SizeBytes = item.SizeBytes,
                                                Status = sourceDeleteFailed ? "SKIPPED_SOURCE_DELETE_FAILED" : ((isCut && keepLockedSource) ? "SKIPPED_LOCKED_KEPT" : "SKIPPED_IDENTICAL"),
                                                SecondaryStatus = !hasSecondary ? "" : (secOk ? "SECONDARY_SKIPPED" : "SECONDARY_ERROR")
                                            }
                                        });
                                        if (wavEntry != null)
                                        {
                                            indexedEntries.Add(new IndexedManifestEntry
                                            {
                                                OrderIndex = indexed.OrderIndex,
                                                SubOrder = 1,
                                                Entry = wavEntry
                                            });
                                        }
                                        TrackCopiedVideoRaw(item, finalDst, res.CopiedVideoRawPaths);
                                        TrackCopiedPixelShift(item, finalDst, res.CopiedPixelShiftPaths);
                                    }
                                }
                                else
                                {
                                    if (needPrimaryWrite && AreSameFilePath(item.SourcePath, finalDst))
                                        throw new IOException("目标文件与源文件指向同一路径，已拦截防覆盖损坏。");
                                    if (needSecondaryWrite && AreSameFilePath(item.SourcePath, finalSecDst))
                                    {
                                        secondaryErr = "副盘目标路径与源文件相同，已拦截写入。";
                                        needSecondaryWrite = false;
                                    }

                                    mayHavePrimaryPart = needPrimaryWrite;
                                    mayHaveSecondaryPart = needSecondaryWrite;

                                    bool secOk = !hasSecondary || string.IsNullOrEmpty(secondaryErr);
                                    string copySecondaryErr = null;
                                    long actualCopiedBytes;
                                    long lastFileCopiedBytes = 0;
                                    long lastFileVerifyBytes = 0;
                                    long lastWeightedForItem = 0;

                                    bool forceStrictForOverwrite = (needPrimaryWrite && willOverwritePrimary) || (needSecondaryWrite && willOverwriteSecondary);
                                    bool itemEffectiveFastMode = isFastMode && !forceStrictForOverwrite;
                                    double copyWeight = itemEffectiveFastMode ? 1.0 : 0.5;
                                    string finalHash = CopyAndVerifyDestinations(
                                        item.SourcePath,
                                        finalDst,
                                        needPrimaryWrite,
                                        finalSecDst,
                                        needSecondaryWrite,
                                        usePriWriteThrough,
                                        useSecWriteThrough,
                                        itemEffectiveFastMode,
                                        bypassOsCacheOnVerify,
                                        null,
                                        null,
                                        null,
                                        null,
                                        bufferPool,
                                        nativePool,
                                        cancelToken,
                                        delegate(long fileBytesDone, double speedBps)
                                        {
                                            long delta = fileBytesDone - lastFileCopiedBytes;
                                            double nowSec = totalSw.Elapsed.TotalSeconds;
                                            if (delta > 0)
                                            {
                                                lastFileCopiedBytes = fileBytesDone;
                                                double fraction = item.SizeBytes > 0 ? Math.Min(1.0, (double)fileBytesDone / item.SizeBytes) : 1.0;
                                                long weightedDone = (long)Math.Round(item.SizeBytes * copyWeight * fraction);
                                                long wDelta = Math.Max(0L, weightedDone - lastWeightedForItem);
                                                lastWeightedForItem = weightedDone;
                                                lock (progressLock)
                                                {
                                                    grp.SpeedMeter.Record(nowSec, delta);
                                                    grp.LastKnownSpeedBps = speedBps;
                                                    grp.InFlightWeightedBytes = weightedDone;
                                                    combinedCopyMeter.Record(nowSec, delta);
                                                    if (wDelta > 0) combinedWeightedMeter.Record(nowSec, wDelta);
                                                }
                                            }
                                            emitMergedProgress(false, "copy");
                                        },
                                        delegate(long verifyBytesDone, double verifySpeedBps)
                                        {
                                            long delta = verifyBytesDone - lastFileVerifyBytes;
                                            double nowSec = totalSw.Elapsed.TotalSeconds;
                                            if (delta > 0)
                                            {
                                                lastFileVerifyBytes = verifyBytesDone;
                                                double fraction = item.SizeBytes > 0 ? Math.Min(1.0, (double)verifyBytesDone / item.SizeBytes) : 1.0;
                                                long weightedDone = (long)Math.Round(item.SizeBytes * (0.5 + 0.5 * fraction));
                                                long wDelta = Math.Max(0L, weightedDone - lastWeightedForItem);
                                                lastWeightedForItem = weightedDone;
                                                lock (progressLock)
                                                {
                                                    grp.SpeedMeter.Record(nowSec, delta);
                                                    grp.LastKnownSpeedBps = verifySpeedBps;
                                                    grp.InFlightWeightedBytes = weightedDone;
                                                    combinedVerifyMeter.Record(nowSec, delta);
                                                    if (wDelta > 0) combinedWeightedMeter.Record(nowSec, wDelta);
                                                }
                                            }
                                            emitMergedProgress(false, "verify");
                                        },
                                        out copySecondaryErr,
                                        out actualCopiedBytes,
                                        sourceIoOpts);

                                    long verifiedSizeBytes = (needPrimaryWrite && actualCopiedBytes >= 0) ? actualCopiedBytes : item.SizeBytes;
                                    if (string.IsNullOrEmpty(secondaryErr) && !string.IsNullOrEmpty(copySecondaryErr))
                                        secondaryErr = copySecondaryErr;

                                    if (string.IsNullOrEmpty(finalHash))
                                        finalHash = matchedHash ?? "";

                                    if (hasSecondary && !string.IsNullOrEmpty(secondaryErr))
                                    {
                                        secOk = false;
                                        SafeSetItemCopyError(item, true);
                                        lock (resLock)
                                        {
                                            res.SecondaryErrorCount++;
                                            if (failedSet.Add(item))
                                                res.FailedItems.Add(item);
                                        }
                                        Log(logCallback, string.Format("[副盘失败] [{0}] {1}: {2}", grp.DisplayLabel, item.FileName, secondaryErr));
                                        if (isCut)
                                            Log(logCallback, "[安全剪切保护] 因副盘备份失败，已保留原卡文件: " + item.FileName);
                                    }

                                    // Release primary/secondary reservations before paired WAV (file is already committed)
                                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref primaryReservedKey);
                                    ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secondaryReservedKey);

                                    // Process paired voice memo (.WAV) BEFORE deleting main source
                                    bool voiceOk = true;
                                    bool voiceDeleteDeferred = false;
                                    ManifestEntry wavEntry = null;
                                    bool keepVoiceSource = isCut && keepProtectedOnCut && (keepLockedSource || IsPathReadOnly(item.PairedVoicePath));
                                    if (item.HasVoiceMemo && File.Exists(item.PairedVoicePath) && !cancelToken.IsCancellationRequested)
                                    {
                                        long wavAddedBytes = 0;
                                        voiceOk = ProcessPairedVoiceMemo(
                                            item.PairedVoicePath,
                                            finalDst,
                                            normTargetMain,
                                            hasSecondary ? normSecondaryMain : null,
                                            suffixUsed,
                                            isCut && secOk,
                                            keepVoiceSource,
                                            usePriWriteThrough,
                                            useSecWriteThrough,
                                            itemEffectiveFastMode,
                                            bypassOsCacheOnVerify,
                                            bufferPool,
                                            nativePool,
                                            res,
                                            ref wavAddedBytes,
                                            cancelToken,
                                            logCallback,
                                            inFlightReservedPaths,
                                            pathLock,
                                            resLock,
                                            null,
                                            effRules.DuplicatePolicy,
                                            batchWrittenPaths,
                                            true,
                                            out voiceDeleteDeferred,
                                            out wavEntry,
                                            sourceIoOpts);
                                        if (wavAddedBytes > 0)
                                        {
                                            lock (progressLock)
                                            {
                                                grp.CompletedBytes += wavAddedBytes;
                                            }
                                            lock (resLock)
                                            {
                                                totalCompletedBytes += wavAddedBytes;
                                            }
                                        }
                                        if (!voiceOk)
                                        {
                                            SafeSetItemCopyError(item, true);
                                            lock (resLock)
                                            {
                                                if (failedSet.Add(item))
                                                    res.FailedItems.Add(item);
                                            }
                                        }
                                    }

                                    bool sourceDeleteFailed = false;
                                    bool voiceDeleteFailed = false;
                                    if (isCut && secOk && voiceOk && !cancelToken.IsCancellationRequested)
                                    {
                                        if (keepLockedSource)
                                        {
                                            lock (resLock) { res.ProtectedKeptCount++; }
                                        }
                                        else
                                        {
                                            try
                                            {
                                                DeleteSourceWithRetry(item.SourcePath);
                                            }
                                            catch (Exception exDel)
                                            {
                                                sourceDeleteFailed = true;
                                                SafeSetItemCopyError(item, true);
                                                lock (resLock)
                                                {
                                                    res.ErrorCount++;
                                                    if (failedSet.Add(item))
                                                        res.FailedItems.Add(item);
                                                }
                                                Log(logCallback, string.Format(
                                                    itemEffectiveFastMode ? "[安全剪切提示] [{0}] 目标已高速落盘，但删除源文件失败 ({1}): {2}" : "[安全剪切提示] [{0}] 目标已校验写入，但删除源文件失败 ({1}): {2}",
                                                    grp.DisplayLabel, item.FileName, exDel.Message));
                                            }
                                        }
                                        if (voiceDeleteDeferred && !keepVoiceSource)
                                        {
                                            if (sourceDeleteFailed)
                                            {
                                                if (wavEntry != null && (wavEntry.Status == "WAV_MOVED" || wavEntry.Status == "WAV_MOVED_FAST_NO_READBACK"))
                                                    wavEntry.Status = itemEffectiveFastMode ? "WAV_COPIED_FAST_NO_READBACK" : "WAV_COPIED";
                                            }
                                            else
                                            {
                                                try { DeleteSourceWithRetry(item.PairedVoicePath); }
                                                catch (Exception exVDel)
                                                {
                                                    voiceDeleteFailed = true;
                                                    SafeSetItemCopyError(item, true);
                                                    lock (resLock)
                                                    {
                                                        res.ErrorCount++;
                                                        if (failedSet.Add(item))
                                                            res.FailedItems.Add(item);
                                                    }
                                                    if (wavEntry != null)
                                                        wavEntry.Status = "WAV_SOURCE_DELETE_FAILED";
                                                    Log(logCallback, string.Format("[安全剪切提示] [{0}] 移除配对语音失败: {1}", grp.DisplayLabel, exVDel.Message));
                                                }
                                            }
                                        }
                                    }

                                    SafeSetItemStatusBadge(item, FormatItemStatusBadge(
                                        itemEffectiveFastMode,
                                        hasSecondary,
                                        secOk,
                                        secondaryErr,
                                        voiceOk,
                                        sourceDeleteFailed,
                                        voiceDeleteFailed,
                                        identicalFound,
                                        willOverwritePrimary,
                                        isCut,
                                        keepLockedSource));

                                    lock (progressLock)
                                    {
                                        long remW = Math.Max(0L, verifiedSizeBytes - lastWeightedForItem);
                                        if (remW > 0) combinedWeightedMeter.Record(totalSw.Elapsed.TotalSeconds, remW);
                                        grp.CompletedBytes += verifiedSizeBytes;
                                        grp.InFlightWeightedBytes = 0;
                                        grp.DoneFiles++;
                                    }
                                    lock (resLock)
                                    {
                                        totalCompletedBytes += verifiedSizeBytes;
                                        totalFinishedItems++;
                                        if (identicalFound)
                                            res.SkippedCount++;
                                        else
                                            res.SuccessCount++;

                                        indexedEntries.Add(new IndexedManifestEntry
                                        {
                                            OrderIndex = indexed.OrderIndex,
                                            SubOrder = 0,
                                            Entry = new ManifestEntry
                                            {
                                                RelPath = finalRel,
                                                TargetFullPath = finalDst,
                                                SecondaryFullPath = finalSecDst,
                                                Sha256 = finalHash,
                                                SizeBytes = verifiedSizeBytes,
                                                Status = FormatManifestStatus(itemEffectiveFastMode, sourceDeleteFailed, identicalFound, willOverwritePrimary, isCut, secOk, voiceOk, keepLockedSource),
                                                SecondaryStatus = FormatSecondaryManifestStatus(hasSecondary, secOk, secIdenticalFound, willOverwriteSecondary, itemEffectiveFastMode)
                                            }
                                        });
                                        if (wavEntry != null)
                                        {
                                            indexedEntries.Add(new IndexedManifestEntry
                                            {
                                                OrderIndex = indexed.OrderIndex,
                                                SubOrder = 1,
                                                Entry = wavEntry
                                            });
                                        }
                                        TrackCopiedVideoRaw(item, finalDst, res.CopiedVideoRawPaths);
                                        TrackCopiedPixelShift(item, finalDst, res.CopiedPixelShiftPaths);
                                    }
                                }

                                grpBreaker.RecordHealthyItem();
                                emitMergedProgress(false, "copy");
                            }
                            catch (OperationCanceledException)
                            {
                                if (mayHavePrimaryPart) TryDeletePartial(finalDst + TempPartSuffix);
                                if (mayHaveSecondaryPart) TryDeletePartial(finalSecDst + TempPartSuffix);
                                RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalDst, willOverwritePrimary);
                                RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalSecDst, willOverwriteSecondary);
                                lock (resLock) { res.WasAborted = true; }
                                break;
                            }
                            catch (Exception ex)
                            {
                                if (mayHavePrimaryPart) TryDeletePartial(finalDst + TempPartSuffix);
                                if (mayHaveSecondaryPart) TryDeletePartial(finalSecDst + TempPartSuffix);
                                RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalDst, willOverwritePrimary);
                                RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalSecDst, willOverwriteSecondary);

                                SourceDeviceIOException sde = ex as SourceDeviceIOException;
                                bool srcOffline = sde != null && CheckSourceOffline(item.SourcePath, sourceIoOpts.OfflineCheck);
                                if (sde != null && grpLastRetriedIdx != k && !cancelToken.IsCancellationRequested && !srcOffline)
                                {
                                    grpLastRetriedIdx = k;
                                    Log(logCallback, string.Format("[源卡重试] [{0}] 读取 {1} 遇到设备异常 ({2})，等待 {3}ms 后重试一次...",
                                        grp.DisplayLabel, item.FileName, FormatDeviceWin32ErrorHint(sde.Win32ErrorCode), sourceIoOpts.RetryDelayMs));
                                    if (WaitForTransientRetry(cancelToken, sourceIoOpts.RetryDelayMs))
                                    {
                                        if (!CheckSourceOffline(item.SourcePath, sourceIoOpts.OfflineCheck))
                                        {
                                            k--;
                                            continue;
                                        }
                                        srcOffline = true;
                                    }
                                    else if (cancelToken.IsCancellationRequested)
                                    {
                                        lock (resLock) { res.WasAborted = true; }
                                        break;
                                    }
                                }

                                SafeSetItemCopyError(item, true);
                                SafeSetItemStatusBadge(item, "失败: " + ex.Message);
                                Log(logCallback, string.Format("[错误] [{0}] {1}: {2}", grp.DisplayLabel, item.FileName, ex.Message));
                                lock (progressLock)
                                {
                                    grp.InFlightWeightedBytes = 0;
                                    grp.DoneFiles++;
                                    grp.ErrorCount++;
                                }
                                lock (resLock)
                                {
                                    res.ErrorCount++;
                                    totalFinishedItems++;
                                    if (failedSet.Add(item))
                                        res.FailedItems.Add(item);
                                    indexedEntries.Add(new IndexedManifestEntry
                                    {
                                        OrderIndex = indexed.OrderIndex,
                                        SubOrder = 0,
                                        Entry = new ManifestEntry
                                        {
                                            RelPath = finalRel,
                                            TargetFullPath = finalDst,
                                            SecondaryFullPath = finalSecDst,
                                            Sha256 = "ERROR",
                                            SizeBytes = item.SizeBytes,
                                            Status = "ERROR",
                                            SecondaryStatus = hasSecondary ? "ABORTED_ON_PRIMARY_ERR" : ""
                                        }
                                    });
                                }

                                if (sde != null)
                                {
                                    int remaining = Math.Max(0, grp.Items.Count - 1 - k);
                                    if (grpBreaker.RecordSourceHardwareError(item.SourcePath, sde.Win32ErrorCode, srcOffline, remaining))
                                    {
                                        string taggedReason = string.Format("[{0}] {1}", grp.DisplayLabel, grpBreaker.TripReason);
                                        Log(logCallback, "[源卡熔断] " + taggedReason);
                                        lock (progressLock)
                                        {
                                            grp.DoneFiles += remaining;
                                            grp.ErrorCount += remaining;
                                        }
                                        lock (resLock)
                                        {
                                            res.CircuitBreakerTripped = true;
                                            res.CircuitBreakerReason = string.IsNullOrEmpty(res.CircuitBreakerReason)
                                                ? taggedReason
                                                : (res.CircuitBreakerReason + "\n" + taggedReason);
                                            for (int rem = k + 1; rem < grp.Items.Count; rem++)
                                            {
                                                IndexedMediaItem remIndexed = grp.Items[rem];
                                                ManifestEntry abEntry = CreateCircuitBreakerAbortedEntry(remIndexed.Item, normTargetMain, normSecondaryMain, hasSecondary, effRules);
                                                res.ErrorCount++;
                                                res.CircuitBreakerAbortedCount++;
                                                totalFinishedItems++;
                                                if (failedSet.Add(remIndexed.Item))
                                                    res.FailedItems.Add(remIndexed.Item);
                                                indexedEntries.Add(new IndexedManifestEntry
                                                {
                                                    OrderIndex = remIndexed.OrderIndex,
                                                    SubOrder = 0,
                                                    Entry = abEntry
                                                });
                                            }
                                        }
                                        emitMergedProgress(true, "copy");
                                        break;
                                    }
                                }
                                emitMergedProgress(true, "copy");
                            }
                            finally
                            {
                                ReleaseReservedPath(inFlightReservedPaths, pathLock, ref primaryReservedKey);
                                ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secondaryReservedKey);
                            }
                        }

                        lock (progressLock)
                        {
                            grp.InFlightWeightedBytes = 0;
                            grp.CurrentFileName = "";
                            grp.State = grp.ErrorCount > 0 ? "error" : "done";
                        }
                        emitMergedProgress(true, "copy");
                        }
                        catch (Exception exGrpFatal)
                        {
                            Log(logCallback, string.Format("[并发工作线程异常] [{0}] {1}", grp.DisplayLabel, exGrpFatal.Message));
                            lock (progressLock)
                            {
                                grp.InFlightWeightedBytes = 0;
                                grp.CurrentFileName = "";
                                grp.State = "error";
                                grp.ErrorCount++;
                            }
                            lock (resLock)
                            {
                                res.ErrorCount++;
                            }
                            emitMergedProgress(true, "copy");
                        }
                    }
                });
            }

            try
            {
                Task.WaitAll(workers);
            }
            catch (AggregateException aggEx)
            {
                Exception inner = aggEx.Flatten().InnerException ?? aggEx;
                Log(logCallback, "[多卡并发异常] 工作线程退出异常: " + inner.Message);
                lock (resLock)
                {
                    if (res.ErrorCount == 0) res.ErrorCount++;
                    res.WasAborted = true;
                }
            }

            indexedEntries.Sort(delegate(IndexedManifestEntry a, IndexedManifestEntry b)
            {
                int cmp = a.OrderIndex.CompareTo(b.OrderIndex);
                if (cmp != 0) return cmp;
                return a.SubOrder.CompareTo(b.SubOrder);
            });
            for (int eIdx = 0; eIdx < indexedEntries.Count; eIdx++)
                res.Entries.Add(indexedEntries[eIdx].Entry);

            return totalCompletedBytes;
        }

        private static string NormalizeReservationKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { return Path.GetFullPath(path.Trim()); }
            catch { return path.Trim(); }
        }

        private static void ReleaseReservedPath(HashSet<string> inFlightReservedPaths, object pathLock, ref string reservedKey)
        {
            if (inFlightReservedPaths == null || pathLock == null || string.IsNullOrEmpty(reservedKey))
                return;
            lock (pathLock)
            {
                inFlightReservedPaths.Remove(reservedKey);
            }
            reservedKey = null;
        }

        private static void RollbackBatchWrittenPath(
            HashSet<string> batchWrittenPaths,
            object pathLock,
            string candidatePath,
            bool existedBefore)
        {
            if (batchWrittenPaths == null || string.IsNullOrWhiteSpace(candidatePath) || existedBefore)
                return;
            try
            {
                if (File.Exists(candidatePath))
                    return;
                string norm = NormalizeReservationKey(candidatePath);
                if (string.IsNullOrEmpty(norm))
                    return;
                if (pathLock != null)
                {
                    lock (pathLock) { batchWrittenPaths.Remove(norm); }
                }
                else
                {
                    batchWrittenPaths.Remove(norm);
                }
            }
            catch { }
        }

        private static bool ProcessPairedVoiceMemo(
            string srcWav,
            string mainDstPath,
            string normTargetMain,
            string normSecondaryMain,
            string inheritedSuffix,
            bool isCut,
            bool keepVoiceSource,
            bool useChunkWriteThrough,
            bool bypassOsCacheOnVerify,
            CopyBufferPool bufferPool,
            AlignedNativeBufferPool nativePool,
            CopyExecutionResult res,
            ref long copiedSoFar,
            CancellationToken cancelToken,
            Action<string> logCallback)
        {
            return ProcessPairedVoiceMemo(
                srcWav, mainDstPath, normTargetMain, normSecondaryMain, inheritedSuffix,
                isCut, keepVoiceSource, useChunkWriteThrough, bypassOsCacheOnVerify, bufferPool, nativePool, res, ref copiedSoFar,
                cancelToken, logCallback, null, null, null, null);
        }

        private static bool ProcessPairedVoiceMemo(
            string srcWav,
            string mainDstPath,
            string normTargetMain,
            string normSecondaryMain,
            string inheritedSuffix,
            bool isCut,
            bool keepVoiceSource,
            bool useChunkWriteThrough,
            bool bypassOsCacheOnVerify,
            CopyBufferPool bufferPool,
            AlignedNativeBufferPool nativePool,
            CopyExecutionResult res,
            ref long copiedSoFar,
            CancellationToken cancelToken,
            Action<string> logCallback,
            HashSet<string> inFlightReservedPaths,
            object pathLock,
            object resLock,
            Action<ManifestEntry> customAddEntry)
        {
            bool dummyDeferred;
            ManifestEntry dummyEntry;
            return ProcessPairedVoiceMemo(
                srcWav, mainDstPath, normTargetMain, normSecondaryMain, inheritedSuffix,
                isCut, keepVoiceSource, useChunkWriteThrough, useChunkWriteThrough, !bypassOsCacheOnVerify, bypassOsCacheOnVerify, bufferPool, nativePool, res, ref copiedSoFar,
                cancelToken, logCallback, inFlightReservedPaths, pathLock, resLock, customAddEntry,
                DuplicateFilePolicy.SkipIdenticalRenameConflict, null, false, out dummyDeferred, out dummyEntry);
        }

        private static bool ProcessPairedVoiceMemo(
            string srcWav,
            string mainDstPath,
            string normTargetMain,
            string normSecondaryMain,
            string inheritedSuffix,
            bool isCut,
            bool keepVoiceSource,
            bool usePriWriteThrough,
            bool useSecWriteThrough,
            bool isFastMode,
            bool bypassOsCacheOnVerify,
            CopyBufferPool bufferPool,
            AlignedNativeBufferPool nativePool,
            CopyExecutionResult res,
            ref long copiedSoFar,
            CancellationToken cancelToken,
            Action<string> logCallback,
            HashSet<string> inFlightReservedPaths,
            object pathLock,
            object resLock,
            Action<ManifestEntry> customAddEntry,
            DuplicateFilePolicy duplicatePolicy,
            HashSet<string> batchWrittenPaths,
            bool deferSourceDelete,
            out bool sourceDeleteDeferred,
            out ManifestEntry emittedEntry,
            SourceIoRuntimeOptions sourceIoOpts = null)
        {
            sourceDeleteDeferred = false;
            emittedEntry = null;
            string dstDir = Path.GetDirectoryName(mainDstPath) ?? normTargetMain;
            string wavBaseName = Path.GetFileNameWithoutExtension(srcWav);
            string wavExt = Path.GetExtension(srcWav);

            string targetWavName = !string.IsNullOrEmpty(inheritedSuffix)
                ? (wavBaseName + inheritedSuffix + wavExt)
                : (wavBaseName + wavExt);
            string candWavDst = Path.Combine(dstDir, targetWavName);
            string priWavReservedKey = null;
            string secWavReservedKey = null;
            string finalWavDst = "";
            string finalSecWavDst = "";
            bool wavOverwrite = false;
            bool secWavOverwrite = false;
            try
            {
                long wavSize = new FileInfo(srcWav).Length;
                EnsurePathInsideRoot(normTargetMain, candWavDst);
                if (AreSameFilePath(srcWav, candWavDst))
                    throw new IOException("配对语音目标路径与源文件路径相同，已拦截写入以防覆盖或误删。");

                bool wavIdentical;
                string wavHash;
                string wavExtraSuffix;
                DedupSourceCache wavDedupCache = new DedupSourceCache();
                finalWavDst = ResolveTargetPathAndCheckIdentical(
                    srcWav, candWavDst, out wavIdentical, out wavHash, out wavExtraSuffix,
                    cancelToken, null, bufferPool, inFlightReservedPaths, pathLock, out priWavReservedKey,
                    duplicatePolicy, batchWrittenPaths, out wavOverwrite, sourceIoOpts, wavDedupCache);

                EnsurePathInsideRoot(normTargetMain, finalWavDst);
                if (AreSameFilePath(srcWav, finalWavDst))
                    throw new IOException("配对语音目标路径与源文件路径相同，已拦截写入以防覆盖或误删。");

                string relWav = MakeRelativePath(normTargetMain, finalWavDst);
                bool hasSecondary = !string.IsNullOrEmpty(normSecondaryMain);
                bool secWavIdentical = true;
                string preSecWavErr = null;

                if (hasSecondary)
                {
                    string secCand = Path.Combine(normSecondaryMain, relWav);
                    EnsurePathInsideRoot(normSecondaryMain, secCand);
                    if (AreSameFilePath(srcWav, secCand))
                    {
                        preSecWavErr = "配对语音副盘目标路径与源文件相同，已拦截写入。";
                        secWavIdentical = false;
                    }
                    else
                    {
                        string secDir = Path.GetDirectoryName(secCand);
                        if (!string.IsNullOrEmpty(secDir))
                        {
                            try { Directory.CreateDirectory(secDir); } catch { }
                        }
                        string secHash;
                        string secSfx;
                        finalSecWavDst = ResolveTargetPathAndCheckIdentical(
                            srcWav, secCand, out secWavIdentical, out secHash, out secSfx,
                            cancelToken, null, bufferPool, inFlightReservedPaths, pathLock, out secWavReservedKey,
                            duplicatePolicy, batchWrittenPaths, out secWavOverwrite, sourceIoOpts, wavDedupCache);
                        if (AreSameFilePath(srcWav, finalSecWavDst) || !IsPathInsideRoot(normSecondaryMain, finalSecWavDst))
                        {
                            preSecWavErr = "配对语音副盘目标路径与源文件相同或越界，已拦截写入。";
                            secWavIdentical = false;
                        }
                    }
                }

                if (wavDedupCache.QuickRejectedCount > 0 || wavDedupCache.SourceHashReusedCount > 0)
                {
                    if (resLock != null)
                    {
                        lock (resLock)
                        {
                            res.DedupQuickRejectedCount += wavDedupCache.QuickRejectedCount;
                            res.DedupSourceHashReusedCount += wavDedupCache.SourceHashReusedCount;
                        }
                    }
                    else
                    {
                        res.DedupQuickRejectedCount += wavDedupCache.QuickRejectedCount;
                        res.DedupSourceHashReusedCount += wavDedupCache.SourceHashReusedCount;
                    }
                }

                bool secPreOk = string.IsNullOrEmpty(preSecWavErr);
                if (wavIdentical && (!hasSecondary || (secPreOk && secWavIdentical)))
                {
                    if (isCut && !keepVoiceSource)
                    {
                        if (deferSourceDelete) sourceDeleteDeferred = true;
                        else DeleteSourceWithRetry(srcWav);
                    }
                    copiedSoFar += wavSize;
                    ManifestEntry skipEntry = new ManifestEntry
                    {
                        RelPath = relWav,
                        TargetFullPath = finalWavDst,
                        SecondaryFullPath = finalSecWavDst,
                        Sha256 = wavHash,
                        SizeBytes = wavSize,
                        Status = (isCut && keepVoiceSource) ? "WAV_SKIPPED_LOCKED" : "WAV_SKIPPED",
                        SecondaryStatus = hasSecondary ? "SECONDARY_SKIPPED" : ""
                    };
                    emittedEntry = skipEntry;
                    if (!deferSourceDelete)
                    {
                        if (customAddEntry != null)
                            customAddEntry(skipEntry);
                        else if (resLock != null)
                            lock (resLock) { res.Entries.Add(skipEntry); }
                        else
                            res.Entries.Add(skipEntry);
                    }
                    return true;
                }
                else
                {
                    bool effectiveFastWav = isFastMode
                        && !(!wavIdentical && wavOverwrite)
                        && !(hasSecondary && secPreOk && !secWavIdentical && secWavOverwrite);
                    string secErr = preSecWavErr;
                    long actualWavCopied;
                    string copySecErr;
                    string computedHash = CopyAndVerifyDestinations(
                        srcWav,
                        finalWavDst,
                        !wavIdentical,
                        finalSecWavDst,
                        hasSecondary && secPreOk && !secWavIdentical,
                        usePriWriteThrough,
                        useSecWriteThrough,
                        effectiveFastWav,
                        bypassOsCacheOnVerify,
                        null,
                        null,
                        null,
                        null,
                        bufferPool,
                        nativePool,
                        cancelToken,
                        null,
                        null,
                        out copySecErr,
                        out actualWavCopied,
                        sourceIoOpts);

                    if (string.IsNullOrEmpty(secErr) && !string.IsNullOrEmpty(copySecErr))
                        secErr = copySecErr;
                    if (string.IsNullOrEmpty(computedHash))
                        computedHash = wavHash ?? "";

                    bool secOk = !hasSecondary || string.IsNullOrEmpty(secErr);
                    if (!secOk)
                    {
                        RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalSecWavDst, secWavOverwrite);
                        if (resLock != null)
                            lock (resLock) { res.SecondaryErrorCount++; }
                        else
                            res.SecondaryErrorCount++;
                        Log(logCallback, string.Format("[语音副盘失败] {0}: {1}", Path.GetFileName(srcWav), secErr));
                    }

                    if (isCut && secOk && !keepVoiceSource)
                    {
                        if (deferSourceDelete) sourceDeleteDeferred = true;
                        else DeleteSourceWithRetry(srcWav);
                    }

                    long verifiedWavSize = (!wavIdentical && actualWavCopied >= 0) ? actualWavCopied : wavSize;
                    copiedSoFar += verifiedWavSize;
                    ManifestEntry copyEntry = new ManifestEntry
                    {
                        RelPath = relWav,
                        TargetFullPath = finalWavDst,
                        SecondaryFullPath = finalSecWavDst,
                        Sha256 = computedHash,
                        SizeBytes = verifiedWavSize,
                        Status = wavIdentical
                            ? ((isCut && keepVoiceSource) ? "WAV_SKIPPED_LOCKED" : "WAV_SKIPPED")
                            : (effectiveFastWav
                                ? (isCut && secOk ? (keepVoiceSource ? "WAV_FAST_LOCKED_KEPT" : "WAV_MOVED_FAST_NO_READBACK") : "WAV_COPIED_FAST_NO_READBACK")
                                : (isCut && secOk ? (keepVoiceSource ? "WAV_LOCKED_KEPT" : "WAV_MOVED") : "WAV_COPIED")),
                        SecondaryStatus = !hasSecondary ? "" : (!secOk ? "SECONDARY_ERROR" : (secWavIdentical ? "SECONDARY_SKIPPED" : (effectiveFastWav ? "SECONDARY_FAST_NO_READBACK" : "SECONDARY_VERIFIED")))
                    };
                    emittedEntry = copyEntry;
                    if (!deferSourceDelete)
                    {
                        if (customAddEntry != null)
                            customAddEntry(copyEntry);
                        else if (resLock != null)
                            lock (resLock) { res.Entries.Add(copyEntry); }
                        else
                            res.Entries.Add(copyEntry);
                    }
                    return secOk;
                }
            }
            catch (OperationCanceledException)
            {
                RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalWavDst, wavOverwrite);
                RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalSecWavDst, secWavOverwrite);
                throw;
            }
            catch (Exception exWav)
            {
                RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalWavDst, wavOverwrite);
                RollbackBatchWrittenPath(batchWrittenPaths, pathLock, finalSecWavDst, secWavOverwrite);
                if (resLock != null)
                    lock (resLock) { res.ErrorCount++; }
                else
                    res.ErrorCount++;
                Log(logCallback, string.Format("[配对语音失败] {0}: {1}", Path.GetFileName(srcWav), exWav.Message));
                ManifestEntry errEntry = new ManifestEntry
                {
                    RelPath = MakeRelativePath(normTargetMain, candWavDst),
                    TargetFullPath = candWavDst,
                    SecondaryFullPath = "",
                    Sha256 = "ERROR",
                    SizeBytes = 0,
                    Status = "WAV_ERROR",
                    SecondaryStatus = ""
                };
                emittedEntry = errEntry;
                if (!deferSourceDelete)
                {
                    if (customAddEntry != null)
                        customAddEntry(errEntry);
                    else if (resLock != null)
                        lock (resLock) { res.Entries.Add(errEntry); }
                    else
                        res.Entries.Add(errEntry);
                }
                return false;
            }
            finally
            {
                ReleaseReservedPath(inFlightReservedPaths, pathLock, ref priWavReservedKey);
                ReleaseReservedPath(inFlightReservedPaths, pathLock, ref secWavReservedKey);
            }
        }

        private static string ResolveTargetPathAndCheckIdentical(
            string srcPath,
            string desiredDstPath,
            out bool identicalFound,
            out string matchedHash,
            out string suffixUsed)
        {
            return ResolveTargetPathAndCheckIdentical(
                srcPath, desiredDstPath, out identicalFound, out matchedHash, out suffixUsed,
                CancellationToken.None, null, null);
        }

        private static string ResolveTargetPathAndCheckIdentical(
            string srcPath,
            string desiredDstPath,
            out bool identicalFound,
            out string matchedHash,
            out string suffixUsed,
            CancellationToken cancelToken,
            Action<long, long> onDedupProgress,
            CopyBufferPool bufferPool)
        {
            string unusedKey;
            return ResolveTargetPathAndCheckIdentical(
                srcPath, desiredDstPath, out identicalFound, out matchedHash, out suffixUsed,
                cancelToken, onDedupProgress, bufferPool, null, null, out unusedKey);
        }

        private static string ResolveTargetPathAndCheckIdentical(
            string srcPath,
            string desiredDstPath,
            out bool identicalFound,
            out string matchedHash,
            out string suffixUsed,
            CancellationToken cancelToken,
            Action<long, long> onDedupProgress,
            CopyBufferPool bufferPool,
            HashSet<string> inFlightReservedPaths,
            object pathLock,
            out string reservedPathKey)
        {
            bool dummyOverwrite;
            return ResolveTargetPathAndCheckIdentical(
                srcPath, desiredDstPath, out identicalFound, out matchedHash, out suffixUsed,
                cancelToken, onDedupProgress, bufferPool, inFlightReservedPaths, pathLock, out reservedPathKey,
                DuplicateFilePolicy.SkipIdenticalRenameConflict, null, out dummyOverwrite);
        }

        private static string ResolveTargetPathAndCheckIdentical(
            string srcPath,
            string desiredDstPath,
            out bool identicalFound,
            out string matchedHash,
            out string suffixUsed,
            CancellationToken cancelToken,
            Action<long, long> onDedupProgress,
            CopyBufferPool bufferPool,
            HashSet<string> inFlightReservedPaths,
            object pathLock,
            out string reservedPathKey,
            DuplicateFilePolicy duplicatePolicy,
            HashSet<string> batchWrittenPaths,
            out bool willOverwriteExisting,
            SourceIoRuntimeOptions sourceIoOpts = null,
            DedupSourceCache sourceCache = null)
        {
            cancelToken.ThrowIfCancellationRequested();
            identicalFound = false;
            matchedHash = null;
            suffixUsed = "";
            reservedPathKey = null;
            willOverwriteExisting = false;

            Func<string, bool> offlineCheck = sourceIoOpts != null ? sourceIoOpts.OfflineCheck : null;
            int srcReadChunkBytes = sourceIoOpts != null ? sourceIoOpts.GetSourceReadChunkBytes(srcPath) : DefaultReadChunkBytes;
            bool allowSrcDedupDoubleBuf = sourceIoOpts != null ? sourceIoOpts.AllowSourceDedupDoubleBuffer(srcPath) : true;

            long srcSize;
            try
            {
                srcSize = new FileInfo(srcPath).Length;
            }
            catch (Exception exInfo)
            {
                throw WrapIfSourceDeviceHardwareError(srcPath, exInfo, offlineCheck);
            }
            string srcHash = (sourceCache != null && !string.IsNullOrEmpty(sourceCache.FullSha256))
                ? sourceCache.FullSha256
                : null;
            bool hadCachedSrcHashAtEntry = (srcHash != null);
            bool countedSrcHashReuse = false;
            string srcQuickFp = (sourceCache != null && !string.IsNullOrEmpty(sourceCache.QuickFingerprint))
                ? sourceCache.QuickFingerprint
                : null;

            string dir = Path.GetDirectoryName(desiredDstPath) ?? "";
            string stem = Path.GetFileNameWithoutExtension(desiredDstPath);
            string ext = Path.GetExtension(desiredDstPath);

            bool useReservation = (inFlightReservedPaths != null && pathLock != null);
            bool isOverwritePolicy = (duplicatePolicy == DuplicateFilePolicy.OverwriteVerified);
            bool isAlwaysRenamePolicy = (duplicatePolicy == DuplicateFilePolicy.AlwaysRename);

            for (int n = 0; n < 10000; n++)
            {
                cancelToken.ThrowIfCancellationRequested();
                string sfx = (n == 0) ? "" : ("_" + n);
                string candidate = (n == 0) ? desiredDstPath : Path.Combine(dir, stem + sfx + ext);
                string normCand = NormalizeReservationKey(candidate);

                if (isOverwritePolicy)
                {
                    if (useReservation)
                    {
                        bool takenBySameBatch = false;
                        bool existedBefore = false;
                        lock (pathLock)
                        {
                            if (inFlightReservedPaths.Contains(normCand) ||
                                (batchWrittenPaths != null && batchWrittenPaths.Contains(normCand)))
                            {
                                takenBySameBatch = true;
                            }
                            else
                            {
                                existedBefore = File.Exists(candidate);
                                inFlightReservedPaths.Add(normCand);
                                if (batchWrittenPaths != null) batchWrittenPaths.Add(normCand);
                                reservedPathKey = normCand;
                                suffixUsed = sfx;
                                willOverwriteExisting = existedBefore;
                                return candidate;
                            }
                        }
                        if (takenBySameBatch) continue;
                    }
                    else
                    {
                        if (batchWrittenPaths != null && batchWrittenPaths.Contains(normCand))
                            continue;
                        willOverwriteExisting = File.Exists(candidate);
                        if (batchWrittenPaths != null) batchWrittenPaths.Add(normCand);
                        suffixUsed = sfx;
                        return candidate;
                    }
                }

                if (useReservation)
                {
                    bool inFlight = false;
                    bool existsOnDisk = false;
                    lock (pathLock)
                    {
                        if (inFlightReservedPaths.Contains(normCand))
                        {
                            inFlight = true;
                        }
                        else if (!File.Exists(candidate))
                        {
                            inFlightReservedPaths.Add(normCand);
                            if (batchWrittenPaths != null) batchWrittenPaths.Add(normCand);
                            reservedPathKey = normCand;
                            suffixUsed = sfx;
                            return candidate;
                        }
                        else
                        {
                            existsOnDisk = true;
                        }
                    }
                    if (inFlight || !existsOnDisk)
                        continue;
                }
                else
                {
                    if (!File.Exists(candidate))
                    {
                        if (batchWrittenPaths != null) batchWrittenPaths.Add(normCand);
                        suffixUsed = sfx;
                        return candidate;
                    }
                }

                if (isAlwaysRenamePolicy)
                    continue;

                long candSize = -1;
                try
                {
                    candSize = new FileInfo(candidate).Length;
                }
                catch
                {
                    continue;
                }

                if (candSize == srcSize)
                {
                    // Stage 1 fast-reject pre-screen: for files > 128 KB, compare 64 KB head + 64 KB tail
                    // fingerprint first so non-matching same-size files reject immediately without full reads.
                    // Safety invariant: matching quick fingerprints NEVER skip directly — full SHA-256 always runs next.
                    if (srcSize > TargetDirectoryVerifier.QuickSampleBytes * 2L)
                    {
                        if (srcQuickFp == null)
                        {
                            try
                            {
                                if (sourceIoOpts != null && sourceIoOpts.FaultInjector != null)
                                {
                                    Exception injFp = sourceIoOpts.FaultInjector(srcPath);
                                    if (injFp != null) throw injFp;
                                }
                                srcQuickFp = TargetDirectoryVerifier.ComputeQuickSampleFingerprint(srcPath, cancelToken);
                                if (sourceCache != null && !string.IsNullOrEmpty(srcQuickFp))
                                    sourceCache.QuickFingerprint = srcQuickFp;
                            }
                            catch (Exception exSrcFp)
                            {
                                Exception wrappedFp = WrapIfSourceDeviceHardwareError(srcPath, exSrcFp, offlineCheck);
                                if (!object.ReferenceEquals(wrappedFp, exSrcFp))
                                    throw wrappedFp;
                                throw;
                            }
                        }

                        string candQuickFp = null;
                        try
                        {
                            candQuickFp = TargetDirectoryVerifier.ComputeQuickSampleFingerprint(candidate, cancelToken);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch
                        {
                            candQuickFp = null;
                        }

                        if (!string.IsNullOrEmpty(srcQuickFp) && !string.IsNullOrEmpty(candQuickFp) &&
                            !string.Equals(srcQuickFp, candQuickFp, StringComparison.OrdinalIgnoreCase))
                        {
                            if (sourceCache != null)
                                sourceCache.QuickRejectedCount++;
                            continue;
                        }
                    }

                    if (hadCachedSrcHashAtEntry && !countedSrcHashReuse)
                    {
                        countedSrcHashReuse = true;
                        if (sourceCache != null)
                            sourceCache.SourceHashReusedCount++;
                    }

                    string candHash = null;
                    if (srcHash == null && srcSize >= ParallelDedupMinBytes && AreDifferentPhysicalDisks(srcPath, candidate))
                    {
                        // Cross-disk parallel dedup: hash source card & target disk concurrently
                        long srcProg = 0;
                        long candProg = 0;
                        long combinedTotal = srcSize * 2;
                        Action reportPair = delegate
                        {
                            if (onDedupProgress != null)
                                onDedupProgress(Interlocked.Read(ref srcProg) + Interlocked.Read(ref candProg), combinedTotal);
                        };
                        using (CancellationTokenSource pairCts = CancellationTokenSource.CreateLinkedTokenSource(cancelToken))
                        {
                            CancellationToken pairToken = pairCts.Token;
                            Task<string> candTask = Task.Run(delegate
                            {
                                try
                                {
                                    return ComputeSha256(candidate, pairToken, delegate(long hashed)
                                    {
                                        Interlocked.Exchange(ref candProg, hashed);
                                        reportPair();
                                    }, bufferPool);
                                }
                                catch (OperationCanceledException)
                                {
                                    throw;
                                }
                                catch
                                {
                                    return (string)null;
                                }
                            });
                            try
                            {
                                if (sourceIoOpts != null && sourceIoOpts.FaultInjector != null)
                                {
                                    Exception inj = sourceIoOpts.FaultInjector(srcPath);
                                    if (inj != null) throw inj;
                                }
                                srcHash = ComputeSha256(srcPath, pairToken, delegate(long hashed)
                                {
                                    Interlocked.Exchange(ref srcProg, hashed);
                                    reportPair();
                                }, bufferPool, srcReadChunkBytes, allowSrcDedupDoubleBuf);
                                if (sourceCache != null && !string.IsNullOrEmpty(srcHash))
                                    sourceCache.FullSha256 = srcHash;
                            }
                            catch (Exception exSrcHash)
                            {
                                pairCts.Cancel();
                                try { candTask.Wait(); } catch { }
                                Exception wrapped = WrapIfSourceDeviceHardwareError(srcPath, exSrcHash, offlineCheck);
                                if (!object.ReferenceEquals(wrapped, exSrcHash))
                                    throw wrapped;
                                throw;
                            }
                            candHash = candTask.GetAwaiter().GetResult();
                        }
                    }
                    else
                    {
                        long candOffset = 0;
                        long candTotal = srcSize;
                        if (srcHash == null)
                        {
                            candOffset = srcSize;
                            candTotal = srcSize * 2;
                            try
                            {
                                if (sourceIoOpts != null && sourceIoOpts.FaultInjector != null)
                                {
                                    Exception inj = sourceIoOpts.FaultInjector(srcPath);
                                    if (inj != null) throw inj;
                                }
                                srcHash = ComputeSha256(srcPath, cancelToken, delegate(long hashed)
                                {
                                    if (onDedupProgress != null) onDedupProgress(hashed, candTotal);
                                }, bufferPool, srcReadChunkBytes, allowSrcDedupDoubleBuf);
                                if (sourceCache != null && !string.IsNullOrEmpty(srcHash))
                                    sourceCache.FullSha256 = srcHash;
                            }
                            catch (Exception exSrcSeq)
                            {
                                Exception wrapped = WrapIfSourceDeviceHardwareError(srcPath, exSrcSeq, offlineCheck);
                                if (!object.ReferenceEquals(wrapped, exSrcSeq))
                                    throw wrapped;
                                throw;
                            }
                        }
                        try
                        {
                            candHash = ComputeSha256(candidate, cancelToken, delegate(long hashed)
                            {
                                if (onDedupProgress != null) onDedupProgress(candOffset + hashed, candTotal);
                            }, bufferPool);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch
                        {
                            candHash = null;
                        }
                    }
                    if (candHash != null && string.Equals(srcHash, candHash, StringComparison.OrdinalIgnoreCase))
                    {
                        identicalFound = true;
                        matchedHash = candHash;
                        suffixUsed = sfx;
                        return candidate;
                    }
                }
            }

            for (int attempt = 0; attempt < 16; attempt++)
            {
                suffixUsed = "_" + DateTime.UtcNow.Ticks + "_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                string fallback = Path.Combine(dir, stem + suffixUsed + ext);
                if (useReservation)
                {
                    string normFb = NormalizeReservationKey(fallback);
                    lock (pathLock)
                    {
                        if (!inFlightReservedPaths.Contains(normFb) && !File.Exists(fallback))
                        {
                            inFlightReservedPaths.Add(normFb);
                            if (batchWrittenPaths != null) batchWrittenPaths.Add(normFb);
                            reservedPathKey = normFb;
                            return fallback;
                        }
                    }
                }
                else
                {
                    if (batchWrittenPaths != null) batchWrittenPaths.Add(NormalizeReservationKey(fallback));
                    return fallback;
                }
            }

            suffixUsed = "_" + DateTime.UtcNow.Ticks;
            return Path.Combine(dir, stem + suffixUsed + ext);
        }

        private static string CopyAndVerifyDestinations(
            string srcPath,
            string primaryDst,
            bool needPrimaryWrite,
            string secondaryDst,
            bool needSecondaryWrite,
            bool usePriWriteThrough,
            bool useSecWriteThrough,
            bool isFastMode,
            bool bypassOsCacheOnVerify,
            Stopwatch copyActiveSw,
            Stopwatch verifyActiveSw,
            SlidingWindowSpeedMeter copyRateMeter,
            SlidingWindowSpeedMeter verifyRateMeter,
            CopyBufferPool bufferPool,
            AlignedNativeBufferPool nativePool,
            CancellationToken cancelToken,
            Action<long, double> onChunkCopied,
            Action<long, double> onVerifyProgress,
            out string secondaryError,
            out long actualCopiedBytes,
            SourceIoRuntimeOptions sourceIoOpts = null)
        {
            secondaryError = null;
            actualCopiedBytes = -1;
            if (!needPrimaryWrite && !needSecondaryWrite)
                return null;

            DeferredWriteHandles deferredHandles;
            string srcHash = WriteDestinationsAndComputeSourceHash(
                srcPath,
                primaryDst,
                needPrimaryWrite,
                secondaryDst,
                needSecondaryWrite,
                usePriWriteThrough,
                useSecWriteThrough,
                isFastMode,
                copyActiveSw,
                copyRateMeter,
                bufferPool,
                cancelToken,
                onChunkCopied,
                out secondaryError,
                out actualCopiedBytes,
                out deferredHandles,
                sourceIoOpts);

            bool commitPrimary = needPrimaryWrite;
            bool commitSecondary = needSecondaryWrite && secondaryError == null;
            if (isFastMode)
            {
                try
                {
                    if (commitPrimary || commitSecondary)
                    {
                        string fastSecErr;
                        FlushAndCommitFastDestinations(
                            deferredHandles,
                            primaryDst,
                            commitPrimary,
                            secondaryDst,
                            commitSecondary,
                            cancelToken,
                            out fastSecErr);
                        if (string.IsNullOrEmpty(secondaryError) && !string.IsNullOrEmpty(fastSecErr))
                            secondaryError = fastSecErr;
                    }
                }
                finally
                {
                    if (deferredHandles != null) deferredHandles.Dispose();
                }
            }
            else if (commitPrimary || commitSecondary)
            {
                string verifySecErr;
                VerifyAndCommitDestinations(
                    primaryDst,
                    commitPrimary,
                    secondaryDst,
                    commitSecondary,
                    srcHash,
                    actualCopiedBytes >= 0 ? actualCopiedBytes : 0,
                    bypassOsCacheOnVerify,
                    verifyActiveSw,
                    verifyRateMeter,
                    bufferPool,
                    nativePool,
                    cancelToken,
                    onVerifyProgress,
                    out verifySecErr);
                if (string.IsNullOrEmpty(secondaryError) && !string.IsNullOrEmpty(verifySecErr))
                    secondaryError = verifySecErr;
            }

            return srcHash;
        }

        private static string WriteDestinationsAndComputeSourceHash(
            string srcPath,
            string primaryDst,
            bool needPrimaryWrite,
            string secondaryDst,
            bool needSecondaryWrite,
            bool usePriWriteThrough,
            bool useSecWriteThrough,
            bool deferFlushAndCommit,
            Stopwatch copyActiveSw,
            SlidingWindowSpeedMeter copyRateMeter,
            CopyBufferPool bufferPool,
            CancellationToken cancelToken,
            Action<long, double> onChunkCopied,
            out string secondaryError,
            out long actualCopiedBytes,
            out DeferredWriteHandles deferredHandles,
            SourceIoRuntimeOptions sourceIoOpts = null)
        {
            secondaryError = null;
            actualCopiedBytes = -1;
            deferredHandles = null;
            if (!needPrimaryWrite && !needSecondaryWrite)
                return null;

            Func<string, bool> offlineCheck = sourceIoOpts != null ? sourceIoOpts.OfflineCheck : null;
            int srcMaxReadChunk = sourceIoOpts != null ? sourceIoOpts.GetSourceReadChunkBytes(srcPath) : DefaultReadChunkBytes;
            if (srcMaxReadChunk < 4096) srcMaxReadChunk = DefaultReadChunkBytes;

            FileOptions priDstOpts = usePriWriteThrough ? FileOptions.WriteThrough : FileOptions.None;
            FileOptions secDstOpts = useSecWriteThrough ? FileOptions.WriteThrough : FileOptions.None;
            string srcHash;
            long copiedTotalBytes = 0;
            Stopwatch sw = Stopwatch.StartNew();

            string primaryTemp = needPrimaryWrite ? (primaryDst + TempPartSuffix) : "";
            string secondaryTemp = (needSecondaryWrite && !string.IsNullOrEmpty(secondaryDst)) ? (secondaryDst + TempPartSuffix) : "";

            FileStream dst1 = null;
            FileStream dst2 = null;
            byte[] curBuf = null;
            byte[] nextBuf = null;
            if (copyActiveSw != null)
            {
                copyActiveSw.Start();
                if (copyRateMeter != null) copyRateMeter.StartSegment(copyActiveSw.Elapsed.TotalSeconds);
            }
            try
            {
                if (sourceIoOpts != null && sourceIoOpts.FaultInjector != null)
                {
                    Exception inj = sourceIoOpts.FaultInjector(srcPath);
                    if (inj != null)
                        throw WrapIfSourceDeviceHardwareError(srcPath, inj, offlineCheck);
                }

                FileStream srcStream;
                try
                {
                    srcStream = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileStreamInternalBufferSize, FileOptions.SequentialScan);
                }
                catch (Exception exSrcOpen)
                {
                    Exception wrapped = WrapIfSourceDeviceHardwareError(srcPath, exSrcOpen, offlineCheck);
                    if (!object.ReferenceEquals(wrapped, exSrcOpen))
                        throw wrapped;
                    throw;
                }

                using (SHA256 sha = CreateFastSha256())
                using (FileStream src = srcStream)
                {
                    long srcLen = 0;
                    try { srcLen = src.Length; } catch { }
                    long preWriteFreeOverride = sourceIoOpts != null ? sourceIoOpts.PreWriteFreeBytesOverride : long.MinValue;
                    StorageMediaKind priTargetMedia = sourceIoOpts != null ? sourceIoOpts.PrimaryTargetMedia : StorageMediaKind.Unknown;
                    StorageMediaKind secTargetMedia = sourceIoOpts != null ? sourceIoOpts.SecondaryTargetMedia : StorageMediaKind.Unknown;
                    bool checkPriRuntimeFreeSpace = (preWriteFreeOverride != long.MinValue)
                        || (priTargetMedia == StorageMediaKind.Network ? (srcLen >= NasRuntimeSpaceCheckMinBytes) : (srcLen >= PreallocateMinBytes));
                    bool checkSecRuntimeFreeSpace = (preWriteFreeOverride != long.MinValue)
                        || (secTargetMedia == StorageMediaKind.Network ? (srcLen >= NasRuntimeSpaceCheckMinBytes) : (srcLen >= PreallocateMinBytes));

                    if (needPrimaryWrite)
                    {
                        if (checkPriRuntimeFreeSpace && srcLen > 0)
                        {
                            long priFree = preWriteFreeOverride != long.MinValue
                                ? preWriteFreeOverride
                                : DriveService.GetDiskFreeBytes(Path.GetDirectoryName(primaryTemp));
                            if (priFree >= 0 && priFree < srcLen)
                            {
                                throw new IOException(string.Format(
                                    "目标主盘可用空间不足（当前可用 {0}，本文件需要 {1}），已中止写入以防产生残缺文件。",
                                    FormatUtilities.FormatBytes(priFree), FormatUtilities.FormatBytes(srcLen)));
                            }
                        }
                        dst1 = new FileStream(primaryTemp, FileMode.Create, FileAccess.Write, FileShare.None, FileStreamInternalBufferSize, priDstOpts);
                        if (ShouldPreallocateTargetFile(priTargetMedia, srcLen))
                        {
                            try { dst1.SetLength(srcLen); } catch { }
                        }
                    }

                    if (needSecondaryWrite && !string.IsNullOrEmpty(secondaryTemp))
                    {
                        bool secHasSpace = true;
                        if (checkSecRuntimeFreeSpace && srcLen > 0)
                        {
                            long secFree = preWriteFreeOverride != long.MinValue
                                ? preWriteFreeOverride
                                : DriveService.GetDiskFreeBytes(Path.GetDirectoryName(secondaryTemp));
                            if (secFree >= 0 && secFree < srcLen)
                            {
                                secondaryError = string.Format(
                                    "副盘可用空间不足（当前可用 {0}，本文件需要 {1}），已跳过写入该副盘文件。",
                                    FormatUtilities.FormatBytes(secFree), FormatUtilities.FormatBytes(srcLen));
                                secHasSpace = false;
                            }
                        }
                        if (secHasSpace)
                        {
                            try
                            {
                                dst2 = new FileStream(secondaryTemp, FileMode.Create, FileAccess.Write, FileShare.None, FileStreamInternalBufferSize, secDstOpts);
                                if (ShouldPreallocateTargetFile(secTargetMedia, srcLen))
                                {
                                    try { dst2.SetLength(srcLen); } catch { }
                                }
                            }
                            catch (Exception exSecOpen)
                            {
                                secondaryError = "创建副盘临时文件失败: " + exSecOpen.Message;
                            }
                        }
                    }

                    long done = 0;
                    bool useParallelPipeline = (dst2 != null && secondaryError == null) || srcLen > SmallFileParallelThresholdBytes;

                    if (!useParallelPipeline)
                    {
                        curBuf = bufferPool != null ? bufferPool.Rent() : new byte[BufferSize];
                        while (true)
                        {
                            int read;
                            try
                            {
                                // Gentle 2 MB reads on USB/removable sources aggregated into up to 8 MB WriteThrough writes
                                read = ReadAggregatedChunk(src, curBuf, curBuf.Length, srcMaxReadChunk, cancelToken, null);
                            }
                            catch (Exception exSrcRead)
                            {
                                Exception wrapped = WrapIfSourceDeviceHardwareError(srcPath, exSrcRead, offlineCheck);
                                if (!object.ReferenceEquals(wrapped, exSrcRead))
                                    throw wrapped;
                                throw;
                            }
                            if (read <= 0) break;
                            cancelToken.ThrowIfCancellationRequested();
                            sha.TransformBlock(curBuf, 0, read, null, 0);
                            if (dst1 != null)
                                dst1.Write(curBuf, 0, read);
                            done += read;
                            if (onChunkCopied != null)
                            {
                                double spd = sw.Elapsed.TotalSeconds > 0.05 ? done / sw.Elapsed.TotalSeconds : 0;
                                onChunkCopied(done, spd);
                            }
                        }
                    }
                    else
                    {
                        // Double-buffered concurrent pipeline with 8 MB pooled buffers:
                        // For USB/removable sources, each 8 MB buffer is filled via gentle 2 MB read bursts,
                        // then flushed as ONE 8 MB WriteThrough transaction (4x fewer FUA transactions) while overlapping next chunk read + SHA-256.
                        curBuf = bufferPool != null ? bufferPool.Rent() : new byte[BufferSize];
                        int curLen;
                        try
                        {
                            curLen = ReadAggregatedChunk(src, curBuf, curBuf.Length, srcMaxReadChunk, cancelToken, null);
                        }
                        catch (Exception exInitRead)
                        {
                            Exception wrapped = WrapIfSourceDeviceHardwareError(srcPath, exInitRead, offlineCheck);
                            if (!object.ReferenceEquals(wrapped, exInitRead))
                                throw wrapped;
                            throw;
                        }

                        while (curLen > 0)
                        {
                            cancelToken.ThrowIfCancellationRequested();

                            byte[] activeBuf = curBuf;
                            int activeLen = curLen;

                            Task priWriteTask = null;
                            if (dst1 != null)
                            {
                                FileStream priStream = dst1;
                                priWriteTask = Task.Run(delegate
                                {
                                    priStream.Write(activeBuf, 0, activeLen);
                                });
                            }

                            Task<string> secWriteTask = null;
                            if (dst2 != null && secondaryError == null)
                            {
                                FileStream secStream = dst2;
                                secWriteTask = Task.Run(delegate
                                {
                                    try
                                    {
                                        secStream.Write(activeBuf, 0, activeLen);
                                        return (string)null;
                                    }
                                    catch (Exception exSecWrite)
                                    {
                                        return "写入副盘失败: " + exSecWrite.Message;
                                    }
                                });
                            }

                            Task shaTask = Task.Run(delegate
                            {
                                sha.TransformBlock(activeBuf, 0, activeLen, null, 0);
                            });

                            int nextLen = 0;
                            Exception readEx = null;
                            if (nextBuf == null)
                                nextBuf = bufferPool != null ? bufferPool.Rent() : new byte[BufferSize];
                            try
                            {
                                nextLen = ReadAggregatedChunk(src, nextBuf, nextBuf.Length, srcMaxReadChunk, cancelToken, null);
                            }
                            catch (Exception exRead)
                            {
                                readEx = WrapIfSourceDeviceHardwareError(srcPath, exRead, offlineCheck);
                            }

                            // Barrier: join all tasks touching activeBuf before any error propagation or buffer swap
                            Exception priEx = null;
                            if (priWriteTask != null)
                            {
                                try { priWriteTask.GetAwaiter().GetResult(); }
                                catch (Exception exPri) { priEx = exPri; }
                            }

                            Exception shaEx = null;
                            try { shaTask.GetAwaiter().GetResult(); }
                            catch (Exception exSha) { shaEx = exSha; }

                            if (secWriteTask != null)
                            {
                                string secErrMsg = secWriteTask.GetAwaiter().GetResult();
                                if (secErrMsg != null)
                                {
                                    secondaryError = secErrMsg;
                                    try { dst2.Dispose(); } catch { }
                                    dst2 = null;
                                    TryDeletePartial(secondaryTemp);
                                }
                            }

                            if (priEx != null) throw priEx;
                            if (shaEx != null) throw shaEx;
                            if (readEx != null) throw readEx;

                            done += activeLen;
                            if (onChunkCopied != null)
                            {
                                double spd = sw.Elapsed.TotalSeconds > 0.05 ? done / sw.Elapsed.TotalSeconds : 0;
                                onChunkCopied(done, spd);
                            }

                            if (nextLen > 0)
                            {
                                byte[] swap = curBuf;
                                curBuf = nextBuf;
                                nextBuf = swap;
                            }
                            curLen = nextLen;
                        }
                    }

                    copiedTotalBytes = done;
                    long finalSrcLen = 0;
                    try { finalSrcLen = src.Length; } catch { finalSrcLen = srcLen; }
                    if (finalSrcLen >= 0 && copiedTotalBytes != finalSrcLen)
                        throw new IOException(string.Format("源文件读取长度不完整（预期 {0} 字节，实际读取 {1} 字节），已中止提交。", finalSrcLen, copiedTotalBytes));
                    actualCopiedBytes = copiedTotalBytes;
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    srcHash = BytesToHex(sha.Hash);
                }

                if (deferFlushAndCommit)
                {
                    DeferredWriteHandles h = new DeferredWriteHandles();
                    h.PrimaryStream = dst1;
                    h.SecondaryStream = dst2;
                    dst1 = null;
                    dst2 = null;
                    try
                    {
                        FileInfo sfiDefer = new FileInfo(srcPath);
                        h.SourceCreationTimeUtc = sfiDefer.CreationTimeUtc;
                        h.SourceLastWriteTimeUtc = sfiDefer.LastWriteTimeUtc;
                        h.HasSourceTimestamps = true;
                    }
                    catch { }
                    deferredHandles = h;
                    return srcHash;
                }

                bool hasSrcTimestamps = false;
                DateTime srcCreatedUtc = DateTime.MinValue;
                DateTime srcModifiedUtc = DateTime.MinValue;
                try
                {
                    FileInfo sfiTs = new FileInfo(srcPath);
                    srcCreatedUtc = sfiTs.CreationTimeUtc;
                    srcModifiedUtc = sfiTs.LastWriteTimeUtc;
                    hasSrcTimestamps = true;
                }
                catch { }

                bool priTsSetOnHandle = false;
                bool secTsSetOnHandle = false;

                // Parallel flush + in-handle SetFileTime + close for primary and secondary destinations
                Task<string> secFlushTask = null;
                if (dst2 != null)
                {
                    FileStream secToFlush = dst2;
                    dst2 = null;
                    secFlushTask = Task.Run(delegate
                    {
                        try
                        {
                            secToFlush.Flush(true);
                            if (hasSrcTimestamps)
                                secTsSetOnHandle = TrySetHandleTimestampsUtc(secToFlush, srcCreatedUtc, srcModifiedUtc);
                            secToFlush.Dispose();
                            return (string)null;
                        }
                        catch (Exception exSecFlush)
                        {
                            try { secToFlush.Dispose(); } catch { }
                            return "刷新副盘失败: " + exSecFlush.Message;
                        }
                    });
                }

                Exception priFlushEx = null;
                if (dst1 != null)
                {
                    try
                    {
                        dst1.Flush(true);
                        if (hasSrcTimestamps)
                            priTsSetOnHandle = TrySetHandleTimestampsUtc(dst1, srcCreatedUtc, srcModifiedUtc);
                        dst1.Dispose();
                    }
                    catch (Exception exPriFlush)
                    {
                        try { dst1.Dispose(); } catch { }
                        priFlushEx = exPriFlush;
                    }
                    dst1 = null;
                }

                if (secFlushTask != null)
                {
                    string secFlushErr = secFlushTask.GetAwaiter().GetResult();
                    if (secFlushErr != null)
                    {
                        secondaryError = secFlushErr;
                        TryDeletePartial(secondaryTemp);
                    }
                }

                if (priFlushEx != null)
                    throw priFlushEx;

                if (hasSrcTimestamps && (!priTsSetOnHandle || !secTsSetOnHandle))
                {
                    try
                    {
                        if (needPrimaryWrite && !priTsSetOnHandle && File.Exists(primaryTemp))
                        {
                            File.SetCreationTimeUtc(primaryTemp, srcCreatedUtc);
                            File.SetLastWriteTimeUtc(primaryTemp, srcModifiedUtc);
                        }
                        if (needSecondaryWrite && !secTsSetOnHandle && secondaryError == null && File.Exists(secondaryTemp))
                        {
                            File.SetCreationTimeUtc(secondaryTemp, srcCreatedUtc);
                            File.SetLastWriteTimeUtc(secondaryTemp, srcModifiedUtc);
                        }
                    }
                    catch { }
                }
            }
            catch
            {
                if (dst1 != null) { try { dst1.Dispose(); } catch { } }
                if (dst2 != null) { try { dst2.Dispose(); } catch { } }
                if (needPrimaryWrite) TryDeletePartial(primaryTemp);
                if (needSecondaryWrite) TryDeletePartial(secondaryTemp);
                throw;
            }
            finally
            {
                if (bufferPool != null)
                {
                    if (curBuf != null) { bufferPool.Return(curBuf); curBuf = null; }
                    if (nextBuf != null) { bufferPool.Return(nextBuf); nextBuf = null; }
                }
                if (copyActiveSw != null && copyActiveSw.IsRunning)
                    copyActiveSw.Stop();
            }

            return srcHash;
        }

        private static void VerifyAndCommitDestinations(
            string primaryDst,
            bool verifyPrimary,
            string secondaryDst,
            bool verifySecondary,
            string srcHash,
            long expectedBytes,
            bool bypassOsCacheOnVerify,
            Stopwatch verifyActiveSw,
            SlidingWindowSpeedMeter verifyRateMeter,
            CopyBufferPool bufferPool,
            AlignedNativeBufferPool nativePool,
            CancellationToken cancelToken,
            Action<long, double> onVerifyProgress,
            out string secondaryError)
        {
            secondaryError = null;
            if (!verifyPrimary && !verifySecondary)
                return;

            string primaryTemp = verifyPrimary ? (primaryDst + TempPartSuffix) : "";
            string secondaryTemp = (verifySecondary && !string.IsNullOrEmpty(secondaryDst)) ? (secondaryDst + TempPartSuffix) : "";
            bool primaryCommitted = false;
            bool secCommitted = false;

            Stopwatch verifySw = Stopwatch.StartNew();
            long priHashed = 0;
            long secHashed = 0;
            object verifySync = new object();
            long maxReportedVerify = -1;
            DateTime lastVerifyReport = DateTime.MinValue;
            int verifyTargetsCount = (verifyPrimary ? 1 : 0) + (verifySecondary ? 1 : 0);

            Action reportVerify = delegate
            {
                if (onVerifyProgress == null) return;
                long p = Interlocked.Read(ref priHashed);
                long s = Interlocked.Read(ref secHashed);
                long combined = verifyTargetsCount == 2 ? ((p + s) / 2) : (verifyPrimary ? p : s);
                lock (verifySync)
                {
                    DateTime now = DateTime.UtcNow;
                    if (combined <= maxReportedVerify && !(combined == 0 && maxReportedVerify < 0))
                        return;
                    if ((now - lastVerifyReport).TotalMilliseconds < 60 && combined < expectedBytes)
                        return;
                    maxReportedVerify = combined;
                    lastVerifyReport = now;
                }
                double vSpd = verifySw.Elapsed.TotalSeconds > 0.05 ? combined / verifySw.Elapsed.TotalSeconds : 0;
                onVerifyProgress(combined, vSpd);
            };

            CancellationTokenSource secVerifyCts = null;
            Task<string> secTask = null;
            if (verifyActiveSw != null)
            {
                verifyActiveSw.Start();
                if (verifyRateMeter != null) verifyRateMeter.StartSegment(verifyActiveSw.Elapsed.TotalSeconds);
            }
            try
            {
                if (verifyPrimary && verifySecondary)
                {
                    secVerifyCts = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);
                    secTask = Task.Run(delegate
                    {
                        return ComputeSha256(secondaryTemp, secVerifyCts.Token, delegate(long b)
                        {
                            Interlocked.Exchange(ref secHashed, b);
                            reportVerify();
                        }, bufferPool, nativePool, bypassOsCacheOnVerify);
                    });
                }

                if (verifyPrimary)
                {
                    try
                    {
                        string dstHash = ComputeSha256(primaryTemp, cancelToken, delegate(long b)
                        {
                            Interlocked.Exchange(ref priHashed, b);
                            reportVerify();
                        }, bufferPool, nativePool, bypassOsCacheOnVerify);
                        if (!string.Equals(srcHash, dstHash, StringComparison.OrdinalIgnoreCase))
                        {
                            TryDeletePartial(primaryTemp);
                            throw new IOException(string.Format(
                                "主盘 SHA-256 校验不一致（源 {0} != 目标 {1}），已保留原文件并放弃写入。",
                                srcHash.Substring(0, 12), dstHash.Substring(0, 12)));
                        }
                        CommitTempFile(primaryTemp, primaryDst);
                        primaryCommitted = true;
                    }
                    catch
                    {
                        if (secVerifyCts != null) secVerifyCts.Cancel();
                        if (secTask != null) { try { secTask.Wait(); } catch { } }
                        if (!primaryCommitted) TryDeletePartial(primaryTemp);
                        if (verifySecondary && !secCommitted) TryDeletePartial(secondaryTemp);
                        throw;
                    }
                }

                if (verifySecondary)
                {
                    try
                    {
                        string secDstHash = secTask != null
                            ? secTask.GetAwaiter().GetResult()
                            : ComputeSha256(secondaryTemp, cancelToken, delegate(long b)
                            {
                                Interlocked.Exchange(ref secHashed, b);
                                reportVerify();
                            }, bufferPool, nativePool, bypassOsCacheOnVerify);
                        if (!string.Equals(srcHash, secDstHash, StringComparison.OrdinalIgnoreCase))
                        {
                            TryDeletePartial(secondaryTemp);
                            secondaryError = string.Format("副盘 SHA-256 校验不一致（源 {0} != 副盘 {1}）",
                                srcHash.Substring(0, 12), secDstHash.Substring(0, 12));
                        }
                        else
                        {
                            CommitTempFile(secondaryTemp, secondaryDst);
                            secCommitted = true;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        if (!secCommitted) TryDeletePartial(secondaryTemp);
                        throw;
                    }
                    catch (Exception exSecHash)
                    {
                        if (!secCommitted) TryDeletePartial(secondaryTemp);
                        secondaryError = "副盘回读校验失败: " + exSecHash.Message;
                    }
                }
            }
            finally
            {
                if (verifyActiveSw != null && verifyActiveSw.IsRunning)
                    verifyActiveSw.Stop();
                if (secVerifyCts != null) secVerifyCts.Dispose();
            }
        }

        public static string ComputeSha256(string filePath, CancellationToken cancelToken)
        {
            return ComputeSha256(filePath, cancelToken, null, null, null, false);
        }

        public static string ComputeSha256(string filePath, CancellationToken cancelToken, Action<long> onBytesHashed)
        {
            return ComputeSha256(filePath, cancelToken, onBytesHashed, null, null, false);
        }

        public static string ComputeSha256(string filePath, CancellationToken cancelToken, Action<long> onBytesHashed, CopyBufferPool bufferPool)
        {
            return ComputeSha256(filePath, cancelToken, onBytesHashed, bufferPool, null, false);
        }

        public static string ComputeSha256(string filePath, CancellationToken cancelToken, Action<long> onBytesHashed, CopyBufferPool bufferPool, bool bypassOsCache)
        {
            return ComputeSha256(filePath, cancelToken, onBytesHashed, bufferPool, null, bypassOsCache);
        }

        public static string ComputeSha256(string filePath, CancellationToken cancelToken, Action<long> onBytesHashed, CopyBufferPool bufferPool, AlignedNativeBufferPool nativePool, bool bypassOsCache)
        {
            if (bypassOsCache)
            {
                string unbufferedHash;
                if (FastSha256Engine.TryComputeSha256NoBufferingZeroCopy(filePath, cancelToken, onBytesHashed, nativePool, out unbufferedHash))
                    return unbufferedHash;
            }
            return FastSha256Engine.ComputeSha256Buffered(filePath, cancelToken, onBytesHashed, bufferPool);
        }

        public static string ComputeSha256(string filePath, CancellationToken cancelToken, Action<long> onBytesHashed, CopyBufferPool bufferPool, int maxReadChunkBytes, bool allowDoubleBuffer)
        {
            return FastSha256Engine.ComputeSha256Buffered(filePath, cancelToken, onBytesHashed, bufferPool, maxReadChunkBytes, allowDoubleBuffer);
        }

        private static string BytesToHex(byte[] hash)
        {
            StringBuilder sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        public static bool IsPathReadOnly(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            try
            {
                if (!File.Exists(filePath)) return false;
                return (File.GetAttributes(filePath) & FileAttributes.ReadOnly) != 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsItemProtected(MediaItem item)
        {
            if (item == null) return false;
            if (item.IsProtected) return true;
            return IsPathReadOnly(item.SourcePath);
        }

        private static bool IsPathInsideRoot(string rootDir, string candidatePath)
        {
            if (string.IsNullOrWhiteSpace(rootDir) || string.IsNullOrWhiteSpace(candidatePath))
                return false;
            try
            {
                string normRoot = Path.GetFullPath(rootDir.Trim());
                if (!normRoot.EndsWith("\\", StringComparison.Ordinal))
                    normRoot = normRoot + "\\";
                string normCand = Path.GetFullPath(candidatePath.Trim());
                return normCand.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static void EnsurePathInsideRoot(string rootDir, string candidatePath)
        {
            if (!IsPathInsideRoot(rootDir, candidatePath))
                throw new IOException("目标路径越界或包含非法路径段，已拦截写入: " + (candidatePath ?? ""));
        }

        private static bool AreSameFilePath(string pathA, string pathB)
        {
            return DriveService.AreSamePhysicalFile(pathA, pathB);
        }

        private static void DeleteSourceWithRetry(string srcPath)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (!File.Exists(srcPath)) return;
                    FileAttributes attr = File.GetAttributes(srcPath);
                    if ((attr & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(srcPath, attr & ~FileAttributes.ReadOnly);
                    File.Delete(srcPath);
                    return;
                }
                catch
                {
                    if (attempt == 2) throw;
                    Thread.Sleep(150);
                }
            }
        }

        private static void CommitTempFile(string tempPath, string finalPath)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (File.Exists(finalPath))
                    {
                        FileAttributes attr = File.GetAttributes(finalPath);
                        if ((attr & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(finalPath, attr & ~FileAttributes.ReadOnly);
                        try
                        {
                            File.Replace(tempPath, finalPath, null, true);
                            return;
                        }
                        catch
                        {
                            string backupPath = finalPath + TempBackupSuffix;
                            bool movedToBak = false;
                            try
                            {
                                if (File.Exists(backupPath))
                                {
                                    FileAttributes bakAttr = File.GetAttributes(backupPath);
                                    if ((bakAttr & FileAttributes.ReadOnly) != 0)
                                        File.SetAttributes(backupPath, bakAttr & ~FileAttributes.ReadOnly);
                                    File.Delete(backupPath);
                                }
                                File.Move(finalPath, backupPath);
                                movedToBak = true;
                                File.Move(tempPath, finalPath);
                                try { if (File.Exists(backupPath)) File.Delete(backupPath); } catch { }
                                return;
                            }
                            catch
                            {
                                if (movedToBak && !File.Exists(finalPath) && File.Exists(backupPath))
                                {
                                    try { File.Move(backupPath, finalPath); } catch { }
                                }
                                throw;
                            }
                        }
                    }
                    File.Move(tempPath, finalPath);
                    return;
                }
                catch
                {
                    if (attempt == 2) throw;
                    Thread.Sleep(100);
                }
            }
        }

        internal static bool IsSkippableSystemDirectoryName(string dirPathOrName)
        {
            if (string.IsNullOrWhiteSpace(dirPathOrName)) return false;
            string name = Path.GetFileName(dirPathOrName.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(name)) return false;
            return string.Equals(name, "$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "System Volume Information", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "WindowsApps", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "WpSystem", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "Recovery", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "Config.Msi", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "MSOCache", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "PerfLogs", StringComparison.OrdinalIgnoreCase);
        }

        internal static List<string> CollectScopedTargetDirectories(
            string targetMainDir,
            IList<MediaItem> selectedItems,
            IngestRules rules)
        {
            List<string> dirs = new List<string>();
            if (string.IsNullOrWhiteSpace(targetMainDir)) return dirs;

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string normRoot;
            try { normRoot = Path.GetFullPath(targetMainDir.Trim()); }
            catch { return dirs; }

            if (selectedItems != null && rules != null)
            {
                for (int i = 0; i < selectedItems.Count; i++)
                {
                    MediaItem it = selectedItems[i];
                    if (it == null) continue;
                    try
                    {
                        string rel = it.GetTargetRelativePath(rules);
                        if (string.IsNullOrEmpty(rel)) continue;
                        string full = Path.Combine(normRoot, rel);
                        string dir = Path.GetDirectoryName(full);
                        if (!string.IsNullOrEmpty(dir) && IsPathInsideRoot(normRoot, dir) && seen.Add(dir))
                            dirs.Add(dir);
                    }
                    catch { }
                }
            }

            // Always include existing top-level Pudding media category roots so cleanup/probe never misses sibling outputs
            for (int c = 0; c < MediaCategories.All.Length; c++)
            {
                try
                {
                    string catDir = Path.Combine(normRoot, MediaCategories.All[c]);
                    if (Directory.Exists(catDir) && seen.Add(catDir))
                        dirs.Add(catDir);
                }
                catch { }
            }

            return dirs;
        }

        public static int RecoverAndCleanupOrphanedTempFiles(
            string rootDir,
            out int recoveredBackups,
            out int cleanedParts,
            out int cleanedStaleBackups)
        {
            return RecoverAndCleanupOrphanedTempFiles(
                rootDir, null, CancellationToken.None,
                out recoveredBackups, out cleanedParts, out cleanedStaleBackups);
        }

        public static int RecoverAndCleanupOrphanedTempFiles(
            string rootDir,
            IList<string> scopedTargetDirs,
            CancellationToken cancelToken,
            out int recoveredBackups,
            out int cleanedParts,
            out int cleanedStaleBackups)
        {
            recoveredBackups = 0;
            cleanedParts = 0;
            cleanedStaleBackups = 0;
            if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir)) return 0;

            const int MaxDirsToInspect = 8192;
            bool isVolumeRoot = FolderNaming.IsVolumeOrShareRoot(rootDir);
            string normRoot = rootDir;
            try { normRoot = Path.GetFullPath(rootDir.Trim()); } catch { }

            try
            {
                Stack<string> pending = new Stack<string>();
                HashSet<string> visitedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (isVolumeRoot)
                {
                    // Never recursively crawl an entire drive root (e.g. E:\ containing Visual Studio / SteamLibrary).
                    // Inspect the root top-level directory non-recursively, plus only the concrete batch destination
                    // directories (or existing Pudding media category directories) recursively.
                    CleanOrphanedArtifactsInSingleDirectory(
                        normRoot, cancelToken,
                        ref recoveredBackups, ref cleanedParts, ref cleanedStaleBackups);

                    IList<string> seeds = (scopedTargetDirs != null && scopedTargetDirs.Count > 0)
                        ? scopedTargetDirs
                        : CollectScopedTargetDirectories(normRoot, null, null);
                    for (int i = 0; i < seeds.Count; i++)
                    {
                        string seed = seeds[i];
                        if (string.IsNullOrWhiteSpace(seed)) continue;
                        try
                        {
                            string fullSeed = Path.GetFullPath(seed.Trim());
                            if (!string.Equals(fullSeed.TrimEnd('\\', '/'), normRoot.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                                && Directory.Exists(fullSeed)
                                && visitedSet.Add(fullSeed))
                            {
                                pending.Push(fullSeed);
                            }
                        }
                        catch { }
                    }
                }
                else
                {
                    if (visitedSet.Add(normRoot))
                        pending.Push(normRoot);
                }

                int visitedDirs = 0;
                while (pending.Count > 0 && visitedDirs < MaxDirsToInspect)
                {
                    if (cancelToken.IsCancellationRequested) break;
                    string cur = pending.Pop();
                    visitedDirs++;

                    CleanOrphanedArtifactsInSingleDirectory(
                        cur, cancelToken,
                        ref recoveredBackups, ref cleanedParts, ref cleanedStaleBackups);

                    if (cancelToken.IsCancellationRequested) break;
                    try
                    {
                        foreach (string sub in Directory.EnumerateDirectories(cur))
                        {
                            if (cancelToken.IsCancellationRequested) break;
                            if (IsSkippableSystemDirectoryName(sub)) continue;
                            try
                            {
                                if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                                    continue;
                                if (visitedSet.Add(sub))
                                    pending.Push(sub);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return recoveredBackups + cleanedParts + cleanedStaleBackups;
        }

        private static void CleanOrphanedArtifactsInSingleDirectory(
            string dir,
            CancellationToken cancelToken,
            ref int recoveredBackups,
            ref int cleanedParts,
            ref int cleanedStaleBackups)
        {
            if (string.IsNullOrEmpty(dir) || cancelToken.IsCancellationRequested) return;
            List<string> baks = null;
            List<string> parts = null;
            try
            {
                // Single directory enumeration pass instead of 3 separate wildcard scans
                foreach (string f in Directory.EnumerateFiles(dir))
                {
                    if (cancelToken.IsCancellationRequested) return;
                    if (f.EndsWith(TempBackupSuffix, StringComparison.OrdinalIgnoreCase)
                        || f.EndsWith(LegacyTempBackupSuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        if (baks == null) baks = new List<string>();
                        baks.Add(f);
                    }
                    else if (f.EndsWith(TempPartSuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        if (parts == null) parts = new List<string>();
                        parts.Add(f);
                    }
                }
            }
            catch
            {
                return;
            }

            // Step 1: Recover orphaned .puddingbak / .nxbak before cleaning .puddingpart
            if (baks != null)
            {
                for (int i = 0; i < baks.Count; i++)
                {
                    if (cancelToken.IsCancellationRequested) return;
                    string bakPath = baks[i];
                    string bakSuffix = bakPath.EndsWith(TempBackupSuffix, StringComparison.OrdinalIgnoreCase)
                        ? TempBackupSuffix
                        : LegacyTempBackupSuffix;
                    try
                    {
                        // Skip any active backup currently locked by another process/instance.
                        using (FileStream probe = new FileStream(bakPath, FileMode.Open, FileAccess.Read, FileShare.None))
                        {
                        }
                        if (bakPath.Length <= bakSuffix.Length) continue;
                        string origPath = bakPath.Substring(0, bakPath.Length - bakSuffix.Length);
                        if (!File.Exists(origPath))
                        {
                            File.Move(bakPath, origPath);
                            recoveredBackups++;
                        }
                        else
                        {
                            FileAttributes attr = File.GetAttributes(bakPath);
                            if ((attr & FileAttributes.ReadOnly) != 0)
                                File.SetAttributes(bakPath, attr & ~FileAttributes.ReadOnly);
                            File.Delete(bakPath);
                            cleanedStaleBackups++;
                        }
                    }
                    catch { }
                }
            }

            // Step 2: Clean unlocked orphaned .puddingpart files left by interrupted copies.
            if (parts != null)
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    if (cancelToken.IsCancellationRequested) return;
                    string f = parts[i];
                    try
                    {
                        // Open with FileAccess.Read + FileShare.None so ReadOnly orphaned temp files
                        // do not fail probe with UnauthorizedAccessException before attribute clearing.
                        using (FileStream probe = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
                        {
                        }
                        FileAttributes attr = File.GetAttributes(f);
                        if ((attr & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(f, attr & ~FileAttributes.ReadOnly);
                        File.Delete(f);
                        cleanedParts++;
                    }
                    catch { }
                }
            }
        }

        private static void TryDeletePartial(string dstPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(dstPath) && File.Exists(dstPath))
                    File.Delete(dstPath);
            }
            catch { }
        }

        private static void TrackCopiedVideoRaw(MediaItem item, string dstPath, List<string> outPaths)
        {
            if (item == null || string.IsNullOrEmpty(dstPath)) return;
            if ((item.Category == MediaCategories.NEV || item.Category == MediaCategories.R3D) &&
                string.Equals(item.Subcategory, "RAW", StringComparison.OrdinalIgnoreCase))
            {
                outPaths.Add(dstPath);
            }
        }

        private static void TrackCopiedPixelShift(MediaItem item, string dstPath, List<string> outPaths)
        {
            if (item == null || string.IsNullOrEmpty(dstPath) || outPaths == null) return;
            if (item.IsPixelShift)
                outPaths.Add(dstPath);
        }

        private static string GetUniqueReportBasePath(string dir, string basePrefix)
        {
            string candidate = Path.Combine(dir, basePrefix);
            if (!File.Exists(candidate + ".txt") && !File.Exists(candidate + ".csv") && !File.Exists(candidate + ".mhl"))
                return candidate;
            for (int n = 1; n < 1000; n++)
            {
                string numbered = Path.Combine(dir, basePrefix + "_" + n);
                if (!File.Exists(numbered + ".txt") && !File.Exists(numbered + ".csv") && !File.Exists(numbered + ".mhl"))
                    return numbered;
            }
            return Path.Combine(dir, basePrefix + "_" + DateTime.UtcNow.Ticks);
        }

        private static void WriteTextAtomicOrThrow(string path, string content, Encoding encoding, Func<string, bool> diagnosticWriteHook = null)
        {
            if (diagnosticWriteHook != null && !diagnosticWriteHook(path))
                throw new IOException("清单文件写入失败（目标不可写或模拟故障）：" + Path.GetFileName(path));

            Encoding enc = encoding ?? new UTF8Encoding(false);
            byte[] preamble = enc.GetPreamble() ?? new byte[0];
            byte[] body = enc.GetBytes(content ?? "");
            byte[] payload;
            if (preamble.Length > 0)
            {
                payload = new byte[preamble.Length + body.Length];
                Buffer.BlockCopy(preamble, 0, payload, 0, preamble.Length);
                Buffer.BlockCopy(body, 0, payload, preamble.Length, body.Length);
            }
            else
            {
                payload = body;
            }
            if (!AtomicFileStore.WriteBytesAtomic(path, payload))
                throw new IOException("无法原子写入清单文件（目标盘可能空间不足、无权限或文件被占用）：" + Path.GetFileName(path));
        }

        private static void WriteBatchManifestReports(
            string targetMainDir,
            string secondaryMainDir,
            string mode,
            bool keepProtectedOnCut,
            string verifyMode,
            bool exportMhlCsv,
            DateTime batchStartTime,
            CopyExecutionResult res,
            Action<string> logCallback,
            Func<string, bool> diagnosticWriteHook)
        {
            string stamp = batchStartTime.ToString("yyyyMMdd_HHmmss");
            string basePrefix = "Pudding_校验清单_" + stamp;
            string basePath = GetUniqueReportBasePath(targetMainDir, basePrefix);

            string priTxtPath;
            string priCsvPath;
            string priMhlPath;
            string priErr;
            WriteSingleDirectoryReports(
                basePath, targetMainDir, secondaryMainDir, mode, keepProtectedOnCut, verifyMode, exportMhlCsv,
                batchStartTime, res, false, diagnosticWriteHook,
                out priTxtPath, out priCsvPath, out priMhlPath, out priErr);
            res.ReportPath = priTxtPath;
            res.CsvReportPath = priCsvPath;
            res.MhlReportPath = priMhlPath;
            if (!string.IsNullOrEmpty(priErr))
            {
                res.ManifestWriteFailed = true;
                res.ManifestWriteError = priErr;
                Log(logCallback, "[清单警告] 主盘校验清单部分或全部原子写入失败: " + priErr);
            }

            if (!string.IsNullOrEmpty(secondaryMainDir) && Directory.Exists(secondaryMainDir))
            {
                try
                {
                    string secBase = GetUniqueReportBasePath(secondaryMainDir, Path.GetFileName(basePath));
                    string secTxtPath;
                    string dummyCsv;
                    string dummyMhl;
                    string secErr;
                    WriteSingleDirectoryReports(
                        secBase, secondaryMainDir, targetMainDir, mode, keepProtectedOnCut, verifyMode, exportMhlCsv,
                        batchStartTime, res, true, diagnosticWriteHook,
                        out secTxtPath, out dummyCsv, out dummyMhl, out secErr);
                    res.SecondaryReportPath = secTxtPath;
                    if (!string.IsNullOrEmpty(secErr))
                    {
                        res.SecondaryManifestWriteFailed = true;
                        res.SecondaryManifestWriteError = secErr;
                        Log(logCallback, "[清单警告] 副盘校验清单部分或全部原子写入失败: " + secErr);
                    }
                }
                catch (Exception secEx)
                {
                    res.SecondaryManifestWriteFailed = true;
                    res.SecondaryManifestWriteError = secEx.Message ?? "写入副盘校验清单失败";
                    Log(logCallback, "[清单警告] 副盘校验清单原子写入失败: " + res.SecondaryManifestWriteError);
                }
            }
        }

        private static void WriteSingleDirectoryReports(
            string basePathNoExt,
            string thisRootDir,
            string peerRootDir,
            string mode,
            bool keepProtectedOnCut,
            string verifyMode,
            bool exportMhlCsv,
            DateTime batchStartTime,
            CopyExecutionResult res,
            bool isSecondaryView,
            Func<string, bool> diagnosticWriteHook,
            out string txtPathOut,
            out string csvPathOut,
            out string mhlPathOut,
            out string combinedErrors)
        {
            txtPathOut = "";
            csvPathOut = "";
            mhlPathOut = "";
            combinedErrors = "";
            List<string> failures = new List<string>();

            string txtPath = basePathNoExt + ".txt";
            bool isCut = string.Equals(mode, "cut", StringComparison.OrdinalIgnoreCase);
            string normVerifyMode = IngestSettings.NormalizeWriteVerifyMode(verifyMode);
            bool isFastMode = string.Equals(normVerifyMode, "buffered", StringComparison.OrdinalIgnoreCase);
            bool hasSecondary = !string.IsNullOrEmpty(peerRootDir);

            try
            {
                List<string> lines = new List<string>();
                lines.Add("================================================================================");
                string baseTitle = isFastMode
                    ? "Pudding Ingest 高速归档清单（跳过写后回读校验 · 保留写入源 SHA-256）"
                    : "Pudding Ingest 安全归档 & SHA-256 完整性校验清单";
                lines.Add(res.WasAborted ? (baseTitle + "（已手动中止）") : baseTitle);
                lines.Add("生成时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                int plannedTotal = res.PlannedTotalCount > 0 ? res.PlannedTotalCount : (res.SuccessCount + res.SkippedCount + res.ErrorCount);
                int processedTotal = res.SuccessCount + res.SkippedCount + res.ErrorCount;
                int abortedRemaining = res.WasAborted ? Math.Max(0, plannedTotal - processedTotal) : 0;
                if (res.WasAborted)
                {
                    lines.Add(string.Format("任务状态: 已由用户手动中止（计划 {0} 项 · 已处理 {1} 项 · 未完成 {2} 项）",
                        plannedTotal, processedTotal, abortedRemaining));
                }
                lines.Add("本盘角色: " + (isSecondaryView ? "副盘镜像备份 (SECONDARY)" : "主归档盘 (PRIMARY)") + " | " + thisRootDir);
                if (hasSecondary)
                    lines.Add("关联盘位: " + peerRootDir);
                lines.Add("归档模式: " + (isCut
                    ? (keepProtectedOnCut
                        ? (isFastMode ? "FAST CUT (高速刷盘后移除源卡 · 未回读 · 保留机内加锁原件)" : "SAFE CUT (校验后移除源卡 · 保留机内加锁原件)")
                        : (isFastMode ? "FAST CUT (高速刷盘后移除源卡 · 未回读)" : "SAFE CUT (校验后移除源卡)"))
                    : (isFastMode ? "FAST COPY (高速刷盘并保留源卡 · 未回读)" : "SAFE COPY (校验并保留源卡)")));
                bool usedWriteThroughForThisDisk = isSecondaryView ? res.UsedSecondaryWriteThrough : res.UsedPrimaryWriteThrough;
                lines.Add("写校验策略: " + (isFastMode
                    ? "FAST（高速模式 · 批量强制刷盘落盘 · 跳过写后回读 · 未生成 ASC MHL）"
                    : (usedWriteThroughForThisDisk
                        ? "STRICT（安全模式 · 逐块直写 Write-Through + 零拷贝物理直读 SHA-256 校验）"
                        : "STRICT（安全模式 · 网络盘文件尾强制刷盘 + 批量并行刷盘与物理直读 SHA-256 校验）")));
                lines.Add("统计结果: 成功写入 " + res.SuccessCount + " | 增量跳过 " + res.SkippedCount
                    + (res.ProtectedKeptCount > 0 ? (" | 保留加锁原件 " + res.ProtectedKeptCount) : "")
                    + " | 异常 " + res.ErrorCount
                    + (res.CircuitBreakerAbortedCount > 0 ? ("（含源卡熔断未读 " + res.CircuitBreakerAbortedCount + "）") : "")
                    + (res.SecondaryErrorCount > 0 ? (" | 副盘异常 " + res.SecondaryErrorCount) : "")
                    + (res.WasAborted ? (" | 已中止未完成 " + abortedRemaining) : ""));
                if (res.CircuitBreakerTripped && !string.IsNullOrEmpty(res.CircuitBreakerReason))
                    lines.Add("源卡熔断告警: " + res.CircuitBreakerReason);
                lines.Add("累计数据: " + FormatUtilities.FormatBytes(res.BytesProcessed) + string.Format(" | 总耗时: {0:0.0} 秒", res.ElapsedSeconds));
                lines.Add("================================================================================");
                if (hasSecondary)
                    lines.Add("SHA-256                                                          | 主盘状态           | 副盘状态           | 大小 (Bytes)   | 相对路径");
                else
                    lines.Add("SHA-256                                                          | 状态               | 大小 (Bytes)   | 相对路径");
                lines.Add("--------------------------------------------------------------------------------");

                foreach (ManifestEntry e in res.Entries)
                {
                    string entryRel = (isSecondaryView && !string.IsNullOrEmpty(e.SecondaryFullPath))
                        ? MakeRelativePath(thisRootDir, e.SecondaryFullPath)
                        : (e.RelPath ?? "");
                    string sha = (e.Sha256 ?? "").PadRight(64);
                    string st = (e.Status ?? "").PadRight(18);
                    string sz = e.SizeBytes.ToString("N0").PadLeft(14);
                    if (hasSecondary)
                    {
                        string sst = (e.SecondaryStatus ?? "").PadRight(18);
                        lines.Add(string.Format("{0} | {1} | {2} | {3} | {4}", sha, st, sst, sz, entryRel));
                    }
                    else
                    {
                        lines.Add(string.Format("{0} | {1} | {2} | {3}", sha, st, sz, entryRel));
                    }
                }
                lines.Add("================================================================================");
                lines.Add("");
                WriteTextAtomicOrThrow(txtPath, string.Join(Environment.NewLine, lines.ToArray()) + Environment.NewLine, new UTF8Encoding(false), diagnosticWriteHook);
                txtPathOut = txtPath;
            }
            catch (Exception exTxt)
            {
                failures.Add("TXT 清单失败：" + (exTxt.Message ?? "写入失败"));
            }

            if (exportMhlCsv)
            {
                string csvPath = basePathNoExt + ".csv";
                try
                {
                    List<string> csv = new List<string>();
                    csv.Add("RelativePath,SizeBytes,SHA256,PrimaryStatus,SecondaryStatus,PrimaryPath,SecondaryPath");
                    foreach (ManifestEntry e in res.Entries)
                    {
                        csv.Add(string.Format("{0},{1},{2},{3},{4},{5},{6}",
                            EscapeCsv(e.RelPath),
                            e.SizeBytes,
                            EscapeCsv(e.Sha256),
                            EscapeCsv(e.Status),
                            EscapeCsv(e.SecondaryStatus),
                            EscapeCsv(e.TargetFullPath),
                            EscapeCsv(e.SecondaryFullPath)));
                    }
                    WriteTextAtomicOrThrow(csvPath, string.Join(Environment.NewLine, csv.ToArray()) + Environment.NewLine, new UTF8Encoding(true), diagnosticWriteHook);
                    csvPathOut = csvPath;
                }
                catch (Exception exCsv)
                {
                    failures.Add("CSV 清单失败：" + (exCsv.Message ?? "写入失败"));
                }

                // Fast mode skips post-write read-back verification, so honestly skip ASC MHL generation
                if (!isFastMode)
                {
                    string mhlPath = basePathNoExt + ".mhl";
                    try
                    {
                        StringBuilder mhl = new StringBuilder();
                        mhl.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
                        mhl.AppendLine("<hashlist version=\"1.1\">");
                        mhl.AppendLine("  <creatorinfo>");
                        mhl.AppendLine("    <name>Pudding Ingest</name>");
                        mhl.AppendLine("    <version>2.0</version>");
                        mhl.AppendLine("    <startdate>" + batchStartTime.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ") + "</startdate>");
                        mhl.AppendLine("    <finishdate>" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") + "</finishdate>");
                        if (res.WasAborted)
                            mhl.AppendLine("    <comment>ABORTED BY USER (partial hashlist)</comment>");
                        mhl.AppendLine("  </creatorinfo>");
                        foreach (ManifestEntry e in res.Entries)
                        {
                            if (string.IsNullOrEmpty(e.Sha256) || e.Sha256.Length != 64 ||
                                string.Equals(e.Sha256, "ERROR", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(e.Sha256, "ABORTED", StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (isSecondaryView && string.Equals(e.SecondaryStatus, "SECONDARY_ERROR", StringComparison.OrdinalIgnoreCase))
                                continue;
                            string rawRel = (isSecondaryView && !string.IsNullOrEmpty(e.SecondaryFullPath))
                                ? MakeRelativePath(thisRootDir, e.SecondaryFullPath)
                                : (e.RelPath ?? "");
                            string relMhl = rawRel.Replace('\\', '/');
                            mhl.AppendLine("  <hash>");
                            mhl.AppendLine("    <file>" + EscapeXml(relMhl) + "</file>");
                            mhl.AppendLine("    <size>" + e.SizeBytes + "</size>");
                            mhl.AppendLine("    <sha256>" + EscapeXml(e.Sha256.ToLowerInvariant()) + "</sha256>");
                            mhl.AppendLine("    <hashdate>" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") + "</hashdate>");
                            mhl.AppendLine("  </hash>");
                        }
                        mhl.AppendLine("</hashlist>");
                        WriteTextAtomicOrThrow(mhlPath, mhl.ToString(), new UTF8Encoding(false), diagnosticWriteHook);
                        mhlPathOut = mhlPath;
                    }
                    catch (Exception exMhl)
                    {
                        failures.Add("MHL 清单失败：" + (exMhl.Message ?? "写入失败"));
                    }
                }
            }

            if (failures.Count > 0)
                combinedErrors = string.Join("；", failures.ToArray());
        }

        private static string EscapeCsv(string val)
        {
            string s = val ?? "";
            if (s.Length > 0)
            {
                char first = s[0];
                if (first == '=' || first == '+' || first == '-' || first == '@' || first == '\t' || first == '\r')
                    s = "'" + s;
            }
            if (s.IndexOfAny(new char[] { ',', '"', '\r', '\n' }) >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        private static string EscapeXml(string val)
        {
            return System.Security.SecurityElement.Escape(val ?? "") ?? "";
        }

        private static string MakeRelativePath(string rootDir, string fullPath)
        {
            string r = rootDir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (fullPath.StartsWith(r, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(r.Length);
            return fullPath;
        }

        private static void ReportProgress(Action<CopyProgressSnapshot> cb, CopyProgressSnapshot snap)
        {
            if (cb != null) cb(snap);
        }

        private static void Log(Action<string> cb, string msg)
        {
            if (cb != null) cb(msg);
        }
    }
}
