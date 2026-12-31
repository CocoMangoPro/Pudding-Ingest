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
    /// <summary>
    /// 4 KB sector-aligned unmanaged buffer carrying its own fixed OVERLAPPED block and manual-reset Win32 event,
    /// enabling zero-copy FILE_FLAG_NO_BUFFERING | FILE_FLAG_OVERLAPPED direct reads directly into CNG BCryptHashData.
    /// </summary>
    public sealed class AlignedNativeBuffer : IDisposable
    {
        public const int SectorAlignBytes = 4096;

        private IntPtr _rawPtr;
        private IntPtr _alignedPtr;
        private IntPtr _overlappedPtr;
        private IntPtr _eventHandle;
        private readonly int _capacity;
        private int _disposed;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateEventW(
            IntPtr lpEventAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool bManualReset,
            [MarshalAs(UnmanagedType.Bool)] bool bInitialState,
            string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ResetEvent(IntPtr hEvent);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        public AlignedNativeBuffer(int capacity)
        {
            int alignedCap = ((capacity + SectorAlignBytes - 1) / SectorAlignBytes) * SectorAlignBytes;
            if (alignedCap < SectorAlignBytes) alignedCap = SectorAlignBytes;
            _capacity = alignedCap;
            _rawPtr = Marshal.AllocHGlobal(_capacity + SectorAlignBytes);
            long rawAddr = _rawPtr.ToInt64();
            long alignedAddr = (rawAddr + (SectorAlignBytes - 1)) & ~((long)(SectorAlignBytes - 1));
            _alignedPtr = new IntPtr(alignedAddr);

            int ovSize = Marshal.SizeOf(typeof(NativeOverlapped));
            _overlappedPtr = Marshal.AllocHGlobal(ovSize);
            for (int i = 0; i < ovSize; i++)
                Marshal.WriteByte(_overlappedPtr, i, 0);

            _eventHandle = CreateEventW(IntPtr.Zero, true, false, null);
            if (_eventHandle == IntPtr.Zero)
            {
                Dispose();
                throw new IOException("无法创建异步校验事件句柄 (Win32=" + Marshal.GetLastWin32Error() + ")");
            }
        }

        ~AlignedNativeBuffer()
        {
            DisposeInternal();
        }

        public IntPtr AlignedPtr { get { return _alignedPtr; } }
        public IntPtr OverlappedPtr { get { return _overlappedPtr; } }
        public IntPtr EventHandle { get { return _eventHandle; } }
        public int Capacity { get { return _capacity; } }

        public void PrepareOverlapped(long fileOffset)
        {
            if (_disposed != 0) throw new ObjectDisposedException("AlignedNativeBuffer");
            ResetEvent(_eventHandle);
            NativeOverlapped ov = new NativeOverlapped();
            ov.OffsetLow = (int)(fileOffset & 0xFFFFFFFFL);
            ov.OffsetHigh = (int)((ulong)fileOffset >> 32);
            ov.EventHandle = _eventHandle;
            Marshal.StructureToPtr(ov, _overlappedPtr, false);
        }

        public void Dispose()
        {
            DisposeInternal();
            GC.SuppressFinalize(this);
        }

        private void DisposeInternal()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            if (_eventHandle != IntPtr.Zero)
            {
                try { CloseHandle(_eventHandle); } catch { }
                _eventHandle = IntPtr.Zero;
            }
            if (_overlappedPtr != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(_overlappedPtr); } catch { }
                _overlappedPtr = IntPtr.Zero;
            }
            if (_rawPtr != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(_rawPtr); } catch { }
                _rawPtr = IntPtr.Zero;
                _alignedPtr = IntPtr.Zero;
            }
        }
    }

    public sealed class AlignedNativeBufferPool : IDisposable
    {
        public const int DefaultBufferSize = 4 * 1024 * 1024; // 4 MB sector-aligned direct I/O chunk

        private readonly object _lock = new object();
        private readonly Stack<AlignedNativeBuffer> _pool = new Stack<AlignedNativeBuffer>();
        private readonly int _bufferSize;
        private readonly int _maxRetained;
        private int _totalAllocated;
        private int _rentCount;
        private int _reuseCount;
        private bool _disposed;

        public AlignedNativeBufferPool(int bufferSize, int maxRetained)
        {
            _bufferSize = bufferSize >= AlignedNativeBuffer.SectorAlignBytes ? bufferSize : DefaultBufferSize;
            _maxRetained = maxRetained > 0 ? maxRetained : 4;
        }

        public int BufferSize { get { return _bufferSize; } }
        public int TotalAllocated { get { lock (_lock) { return _totalAllocated; } } }
        public int RentCount { get { lock (_lock) { return _rentCount; } } }
        public int ReuseCount { get { lock (_lock) { return _reuseCount; } } }

        public AlignedNativeBuffer Rent()
        {
            lock (_lock)
            {
                if (_disposed)
                    throw new ObjectDisposedException("AlignedNativeBufferPool");
                _rentCount++;
                if (_pool.Count > 0)
                {
                    _reuseCount++;
                    return _pool.Pop();
                }
                _totalAllocated++;
            }
            return new AlignedNativeBuffer(_bufferSize);
        }

        public void Return(AlignedNativeBuffer buffer)
        {
            if (buffer == null) return;
            bool shouldDispose = false;
            lock (_lock)
            {
                if (_disposed || buffer.Capacity != _bufferSize || _pool.Count >= _maxRetained)
                    shouldDispose = true;
                else
                    _pool.Push(buffer);
            }
            if (shouldDispose)
                buffer.Dispose();
        }

        public void Dispose()
        {
            List<AlignedNativeBuffer> toFree = null;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_pool.Count > 0)
                {
                    toFree = new List<AlignedNativeBuffer>(_pool);
                    _pool.Clear();
                }
            }
            if (toFree != null)
            {
                for (int i = 0; i < toFree.Count; i++)
                {
                    try { toFree[i].Dispose(); } catch { }
                }
            }
        }
    }

    /// <summary>
    /// Direct Windows CNG (bcrypt.dll) SHA-256 hasher that accepts native IntPtr buffers with zero Marshal.Copy overhead.
    /// Uses hardware SHA-NI / AVX2 acceleration built into Windows 10/11 CNG.
    /// </summary>
    public sealed class NativeCngSha256 : IDisposable
    {
        private const string BCRYPT_SHA256_ALGORITHM = "SHA256";
        private const string BCRYPT_OBJECT_LENGTH = "ObjectLength";
        private const string BCRYPT_HASH_LENGTH = "HashDigestLength";

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptOpenAlgorithmProvider(
            out IntPtr phAlgorithm,
            string pszAlgId,
            string pszImplementation,
            uint dwFlags);

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptGetProperty(
            IntPtr hObject,
            string pszProperty,
            byte[] pbOutput,
            uint cbOutput,
            out uint pcbResult,
            uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptCreateHash(
            IntPtr hAlgorithm,
            out IntPtr phHash,
            IntPtr pbHashObject,
            uint cbHashObject,
            IntPtr pbSecret,
            uint cbSecret,
            uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptHashData(
            IntPtr hHash,
            IntPtr pbInput,
            uint cbInput,
            uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptFinishHash(
            IntPtr hHash,
            byte[] pbOutput,
            uint cbOutput,
            uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptDestroyHash(IntPtr hHash);

        private static readonly object InitLock = new object();
        private static bool _initialized;
        private static IntPtr _algHandle;
        private static int _objectLength;
        private static int _hashLength;

        private IntPtr _hashObject;
        private IntPtr _hHash;
        private int _disposed;

        public static bool IsAvailable
        {
            get
            {
                EnsureInitialized();
                return _algHandle != IntPtr.Zero && _objectLength > 0 && _hashLength == 32;
            }
        }

        private static void EnsureInitialized()
        {
            if (_initialized) return;
            lock (InitLock)
            {
                if (_initialized) return;
                try
                {
                    IntPtr hAlg;
                    int st = BCryptOpenAlgorithmProvider(out hAlg, BCRYPT_SHA256_ALGORITHM, null, 0);
                    if (st == 0 && hAlg != IntPtr.Zero)
                    {
                        byte[] lenBuf = new byte[4];
                        uint cbRes;
                        int stObj = BCryptGetProperty(hAlg, BCRYPT_OBJECT_LENGTH, lenBuf, 4, out cbRes, 0);
                        int objLen = (stObj == 0 && cbRes == 4) ? BitConverter.ToInt32(lenBuf, 0) : 0;

                        int stHash = BCryptGetProperty(hAlg, BCRYPT_HASH_LENGTH, lenBuf, 4, out cbRes, 0);
                        int hashLen = (stHash == 0 && cbRes == 4) ? BitConverter.ToInt32(lenBuf, 0) : 0;

                        if (objLen > 0 && hashLen == 32)
                        {
                            _algHandle = hAlg;
                            _objectLength = objLen;
                            _hashLength = hashLen;
                        }
                    }
                }
                catch
                {
                    _algHandle = IntPtr.Zero;
                    _objectLength = 0;
                    _hashLength = 0;
                }
                _initialized = true;
            }
        }

        public NativeCngSha256()
        {
            if (!IsAvailable)
                throw new PlatformNotSupportedException("Windows CNG bcrypt.dll SHA256 provider unavailable.");

            _hashObject = Marshal.AllocHGlobal(_objectLength);
            int st = BCryptCreateHash(_algHandle, out _hHash, _hashObject, (uint)_objectLength, IntPtr.Zero, 0, 0);
            if (st != 0 || _hHash == IntPtr.Zero)
            {
                DisposeInternal();
                throw new InvalidOperationException("BCryptCreateHash 失败 (NTSTATUS=0x" + st.ToString("X8") + ")");
            }
        }

        ~NativeCngSha256()
        {
            DisposeInternal();
        }

        public void AppendNative(IntPtr ptr, int length)
        {
            if (length <= 0) return;
            if (_disposed != 0) throw new ObjectDisposedException("NativeCngSha256");
            int st = BCryptHashData(_hHash, ptr, (uint)length, 0);
            if (st != 0)
                throw new InvalidOperationException("BCryptHashData 失败 (NTSTATUS=0x" + st.ToString("X8") + ")");
        }

        public void AppendManaged(byte[] data, int offset, int length)
        {
            if (data == null || length <= 0) return;
            if (offset < 0 || offset + length > data.Length)
                throw new ArgumentOutOfRangeException("length");
            GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                IntPtr ptr = Marshal.UnsafeAddrOfPinnedArrayElement(data, offset);
                AppendNative(ptr, length);
            }
            finally
            {
                pin.Free();
            }
        }

        public string FinishHex()
        {
            if (_disposed != 0) throw new ObjectDisposedException("NativeCngSha256");
            byte[] digest = new byte[32];
            int st = BCryptFinishHash(_hHash, digest, 32, 0);
            if (st != 0)
                throw new InvalidOperationException("BCryptFinishHash 失败 (NTSTATUS=0x" + st.ToString("X8") + ")");
            return BytesToHex(digest);
        }

        public static string BytesToHex(byte[] hash)
        {
            StringBuilder sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        public void Dispose()
        {
            DisposeInternal();
            GC.SuppressFinalize(this);
        }

        private void DisposeInternal()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            if (_hHash != IntPtr.Zero)
            {
                try { BCryptDestroyHash(_hHash); } catch { }
                _hHash = IntPtr.Zero;
            }
            if (_hashObject != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(_hashObject); } catch { }
                _hashObject = IntPtr.Zero;
            }
        }
    }

    public static class FastSha256Engine
    {
        private const uint GENERIC_READ_FLAG = 0x80000000;
        private const uint FILE_SHARE_READ_FLAG = 0x00000001;
        private const uint OPEN_EXISTING_FLAG = 3;
        private const uint FILE_FLAG_NO_BUFFERING_FLAG = 0x20000000;
        private const uint FILE_FLAG_SEQUENTIAL_SCAN_FLAG = 0x08000000;
        private const uint FILE_FLAG_OVERLAPPED_FLAG = 0x40000000;
        private const uint WAIT_OBJECT_0 = 0x00000000;
        private const int ERROR_INVALID_FUNCTION = 1;
        private const int ERROR_HANDLE_EOF = 38;
        private const int ERROR_NOT_SUPPORTED = 50;
        private const int ERROR_INVALID_PARAMETER = 87;
        private const int ERROR_IO_PENDING = 997;

        private const int BufferedParallelThresholdBytes = 4 * 1024 * 1024;
        private const int DefaultBufferedChunkBytes = 8 * 1024 * 1024;
        private const int FileStreamInternalBufferBytes = 64 * 1024;

        private const string EmptySha256Hex = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadFile(
            SafeFileHandle hFile,
            IntPtr lpBuffer,
            uint nNumberOfBytesToRead,
            out uint lpNumberOfBytesRead,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetOverlappedResult(
            SafeFileHandle hFile,
            IntPtr lpOverlapped,
            out uint lpNumberOfBytesTransferred,
            [MarshalAs(UnmanagedType.Bool)] bool bWait);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CancelIoEx(
            SafeFileHandle hFile,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(
            IntPtr hHandle,
            uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileSizeEx(
            SafeFileHandle hFile,
            out long lpFileSize);

        private static bool StartAsyncRead(
            SafeFileHandle hFile,
            AlignedNativeBuffer buf,
            long fileOffset,
            int chunkLen,
            out uint syncBytes,
            out bool isPending,
            out int win32Err)
        {
            syncBytes = 0;
            isPending = false;
            win32Err = 0;

            buf.PrepareOverlapped(fileOffset);
            uint br = 0;
            if (ReadFile(hFile, buf.AlignedPtr, (uint)chunkLen, out br, buf.OverlappedPtr))
            {
                syncBytes = br;
                return true;
            }

            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_IO_PENDING)
            {
                isPending = true;
                return true;
            }
            if (err == ERROR_HANDLE_EOF)
            {
                syncBytes = 0;
                return true;
            }
            win32Err = err;
            return false;
        }

        private static bool WaitAsyncRead(
            SafeFileHandle hFile,
            AlignedNativeBuffer buf,
            CancellationToken cancelToken,
            out uint bytesRead,
            out int win32Err)
        {
            bytesRead = 0;
            win32Err = 0;

            while (true)
            {
                uint waitRes = WaitForSingleObject(buf.EventHandle, 50);
                if (waitRes == WAIT_OBJECT_0)
                    break;
                if (cancelToken.IsCancellationRequested)
                {
                    try
                    {
                        CancelIoEx(hFile, buf.OverlappedPtr);
                        uint drained;
                        GetOverlappedResult(hFile, buf.OverlappedPtr, out drained, true);
                    }
                    catch { }
                    cancelToken.ThrowIfCancellationRequested();
                }
            }

            if (GetOverlappedResult(hFile, buf.OverlappedPtr, out bytesRead, true))
                return true;

            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_HANDLE_EOF)
            {
                bytesRead = 0;
                return true;
            }
            win32Err = err;
            return false;
        }

        private static bool IsUnsupportedNoBufferingError(int win32Err)
        {
            return win32Err == ERROR_INVALID_FUNCTION
                || win32Err == ERROR_NOT_SUPPORTED
                || win32Err == ERROR_INVALID_PARAMETER;
        }

        private static void CancelAndDrainOverlappedBuffer(SafeFileHandle hFile, AlignedNativeBuffer buf)
        {
            if (buf == null || hFile == null || hFile.IsInvalid)
                return;
            try
            {
                CancelIoEx(hFile, buf.OverlappedPtr);
                uint drained;
                GetOverlappedResult(hFile, buf.OverlappedPtr, out drained, true);
            }
            catch { }
        }

        /// <summary>
        /// Zero-copy, depth-2 overlapped direct physical read SHA-256.
        /// Bypasses Windows page cache (FILE_FLAG_NO_BUFFERING) and feeds 4 KB-aligned native buffers directly
        /// into bcrypt.dll BCryptHashData while keeping up to TWO consecutive 4 MB chunks (8 MB) DMA/SMB-read
        /// in flight concurrently via FILE_FLAG_OVERLAPPED. Automatically drops to depth-1 on short reads.
        /// </summary>
        public static bool TryComputeSha256NoBufferingZeroCopy(
            string filePath,
            CancellationToken cancelToken,
            Action<long> onBytesHashed,
            AlignedNativeBufferPool nativePool,
            out string hashHex)
        {
            hashHex = null;
            if (!NativeCngSha256.IsAvailable)
                return false;

            SafeFileHandle hFile = null;
            try
            {
                hFile = CreateFileW(
                    filePath,
                    GENERIC_READ_FLAG,
                    FILE_SHARE_READ_FLAG,
                    IntPtr.Zero,
                    OPEN_EXISTING_FLAG,
                    FILE_FLAG_NO_BUFFERING_FLAG | FILE_FLAG_SEQUENTIAL_SCAN_FLAG | FILE_FLAG_OVERLAPPED_FLAG,
                    IntPtr.Zero);
                if (hFile == null || hFile.IsInvalid)
                    return false;

                long fileSize;
                if (!GetFileSizeEx(hFile, out fileSize) || fileSize < 0)
                    return false;

                if (fileSize == 0)
                {
                    if (onBytesHashed != null) onBytesHashed(0);
                    hashHex = EmptySha256Hex;
                    return true;
                }

                AlignedNativeBuffer curBuf = null;
                AlignedNativeBuffer nextBuf = null;
                AlignedNativeBuffer lookBuf = null;
                bool initPending = false;
                bool nextPending = false;
                bool lookPending = false;
                try
                {
                    curBuf = nativePool != null ? nativePool.Rent() : new AlignedNativeBuffer(AlignedNativeBufferPool.DefaultBufferSize);
                    int readChunk = curBuf.Capacity;

                    using (NativeCngSha256 sha = new NativeCngSha256())
                    {
                        cancelToken.ThrowIfCancellationRequested();

                        // Initial probe read at offset 0 (confirms NO_BUFFERING support & actual chunk behavior)
                        uint curBytes;
                        int errInit;
                        if (!StartAsyncRead(hFile, curBuf, 0, readChunk, out curBytes, out initPending, out errInit))
                        {
                            if (IsUnsupportedNoBufferingError(errInit))
                                return false;
                            throw new IOException(string.Format("物理介质直读校验失败 (Win32={0})", errInit));
                        }
                        if (initPending)
                        {
                            if (!WaitAsyncRead(hFile, curBuf, cancelToken, out curBytes, out errInit))
                            {
                                initPending = false;
                                if (IsUnsupportedNoBufferingError(errInit))
                                    return false;
                                throw new IOException(string.Format("物理介质异步直读失败 (Win32={0})", errInit));
                            }
                            initPending = false;
                        }

                        // Single-chunk fast path (<= 4 MB): zero extra buffer rents
                        if (fileSize <= readChunk)
                        {
                            int take = (int)Math.Min((long)curBytes, fileSize);
                            if (take != fileSize)
                                throw new IOException(string.Format("物理介质直读长度不完整（预期 {0} 字节，实读 {1} 字节）。", fileSize, take));
                            sha.AppendNative(curBuf.AlignedPtr, take);
                            if (onBytesHashed != null) onBytesHashed(fileSize);
                            hashHex = sha.FinishHex();
                            return true;
                        }

                        // Multi-chunk overlapped pipeline: hash curBuf on CPU while up to 2 sequential reads (nextBuf + lookBuf) stay in flight
                        long curOffset = 0;
                        long nextOffset = 0;
                        uint nextSyncBytes = 0;
                        bool nextHasRead = false;

                        long lookOffset = 0;
                        uint lookSyncBytes = 0;
                        bool lookHasRead = false;

                        // Only pre-issue lookahead when the driver/SMB server returned a full readChunk on probe
                        bool allowDepth2 = (curBytes == (uint)readChunk);
                        long totalHashed = 0;
                        long lastReportedBytes = -1;
                        Stopwatch reportSw = onBytesHashed != null ? Stopwatch.StartNew() : null;

                        while (curBytes > 0)
                        {
                            cancelToken.ThrowIfCancellationRequested();

                            int takeCur = (int)Math.Min((long)curBytes, fileSize - totalHashed);
                            long expectedAfterCur = curOffset + (long)curBytes;

                            // Short-read safety guard: if a non-EOF read returned fewer bytes than predicted,
                            // cancel speculative lookahead reads and fall back cleanly to exact depth-1 offsets.
                            if (nextHasRead && nextOffset != expectedAfterCur)
                            {
                                if (nextPending)
                                {
                                    CancelAndDrainOverlappedBuffer(hFile, nextBuf);
                                    nextPending = false;
                                }
                                if (lookPending)
                                {
                                    CancelAndDrainOverlappedBuffer(hFile, lookBuf);
                                    lookPending = false;
                                }
                                nextHasRead = false;
                                lookHasRead = false;
                                allowDepth2 = false;
                            }

                            if (totalHashed + takeCur < fileSize)
                            {
                                if (!nextHasRead &&
                                    expectedAfterCur < fileSize &&
                                    (expectedAfterCur % AlignedNativeBuffer.SectorAlignBytes) == 0)
                                {
                                    if (nextBuf == null)
                                        nextBuf = nativePool != null ? nativePool.Rent() : new AlignedNativeBuffer(readChunk);
                                    int errNext;
                                    if (!StartAsyncRead(hFile, nextBuf, expectedAfterCur, readChunk, out nextSyncBytes, out nextPending, out errNext))
                                        throw new IOException(string.Format("物理介质直读校验失败 (Win32={0})", errNext));
                                    nextOffset = expectedAfterCur;
                                    nextHasRead = true;
                                }

                                if (nextHasRead && !lookHasRead && allowDepth2)
                                {
                                    long candLookOffset = nextOffset + (long)readChunk;
                                    if (candLookOffset < fileSize &&
                                        (candLookOffset % AlignedNativeBuffer.SectorAlignBytes) == 0)
                                    {
                                        if (lookBuf == null)
                                            lookBuf = nativePool != null ? nativePool.Rent() : new AlignedNativeBuffer(readChunk);
                                        int errLook;
                                        if (!StartAsyncRead(hFile, lookBuf, candLookOffset, readChunk, out lookSyncBytes, out lookPending, out errLook))
                                            throw new IOException(string.Format("物理介质直读校验失败 (Win32={0})", errLook));
                                        lookOffset = candLookOffset;
                                        lookHasRead = true;
                                    }
                                }
                            }

                            if (takeCur > 0)
                            {
                                sha.AppendNative(curBuf.AlignedPtr, takeCur);
                                totalHashed += takeCur;
                                if (onBytesHashed != null && (lastReportedBytes < 0 || reportSw.ElapsedMilliseconds >= 50))
                                {
                                    reportSw.Restart();
                                    lastReportedBytes = totalHashed;
                                    onBytesHashed(totalHashed);
                                }
                            }

                            if (totalHashed >= fileSize)
                                break;

                            if (!nextHasRead)
                                break;

                            uint completedNextBytes = nextSyncBytes;
                            if (nextPending)
                            {
                                int errWait;
                                if (!WaitAsyncRead(hFile, nextBuf, cancelToken, out completedNextBytes, out errWait))
                                {
                                    nextPending = false;
                                    throw new IOException(string.Format("物理介质异步直读失败 (Win32={0})", errWait));
                                }
                                nextPending = false;
                            }

                            // Rotate: curBuf becomes spare, nextBuf becomes curBuf, lookBuf promotes to nextBuf
                            AlignedNativeBuffer freeBuf = curBuf;
                            curBuf = nextBuf;
                            curOffset = nextOffset;
                            curBytes = completedNextBytes;

                            if (lookHasRead)
                            {
                                nextBuf = lookBuf;
                                nextOffset = lookOffset;
                                nextSyncBytes = lookSyncBytes;
                                nextPending = lookPending;
                                nextHasRead = true;

                                lookBuf = freeBuf;
                                lookHasRead = false;
                                lookPending = false;
                                lookSyncBytes = 0;
                                lookOffset = 0;
                            }
                            else
                            {
                                nextBuf = freeBuf;
                                nextHasRead = false;
                                nextPending = false;
                                nextSyncBytes = 0;
                                nextOffset = 0;
                            }
                        }

                        cancelToken.ThrowIfCancellationRequested();
                        if (totalHashed != fileSize)
                            throw new IOException(string.Format("物理介质直读长度不完整（预期 {0} 字节，实读 {1} 字节）。", fileSize, totalHashed));
                        if (onBytesHashed != null && totalHashed != lastReportedBytes)
                            onBytesHashed(totalHashed);
                        hashHex = sha.FinishHex();
                        return true;
                    }
                }
                finally
                {
                    // CRITICAL: always cancel & drain ALL in-flight kernel DMA/SMB reads before returning buffers to pool
                    if (initPending)
                    {
                        CancelAndDrainOverlappedBuffer(hFile, curBuf);
                        initPending = false;
                    }
                    if (nextPending)
                    {
                        CancelAndDrainOverlappedBuffer(hFile, nextBuf);
                        nextPending = false;
                    }
                    if (lookPending)
                    {
                        CancelAndDrainOverlappedBuffer(hFile, lookBuf);
                        lookPending = false;
                    }
                    if (curBuf != null)
                    {
                        if (nativePool != null) nativePool.Return(curBuf);
                        else curBuf.Dispose();
                    }
                    if (nextBuf != null)
                    {
                        if (nativePool != null) nativePool.Return(nextBuf);
                        else nextBuf.Dispose();
                    }
                    if (lookBuf != null)
                    {
                        if (nativePool != null) nativePool.Return(lookBuf);
                        else lookBuf.Dispose();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (IOException)
            {
                throw;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (hFile != null)
                {
                    try { hFile.Dispose(); } catch { }
                }
            }
        }

        /// <summary>
        /// Double-buffered OS-cached FileStream SHA-256 (used in buffered mode, dedup, or fallback when NO_BUFFERING is unsupported).
        /// Files <= 4 MB use zero-Task synchronous path; larger files overlap next-chunk FileStream.Read with SHA-256 TransformBlock.
        /// </summary>
        public static string ComputeSha256Buffered(
            string filePath,
            CancellationToken cancelToken,
            Action<long> onBytesHashed,
            CopyBufferPool bufferPool)
        {
            return ComputeSha256Buffered(filePath, cancelToken, onBytesHashed, bufferPool, DefaultBufferedChunkBytes, true);
        }

        /// <summary>
        /// OS-cached FileStream SHA-256 with configurable max Win32 read chunk size and optional double-buffering.
        /// For USB/UASP card readers, capping maxReadChunkBytes to 2 MB and disabling aggressive double-buffered dedup
        /// cuts peak UASP SCSI queue bursts by 4x while preserving pooled buffer reuse.
        /// </summary>
        public static string ComputeSha256Buffered(
            string filePath,
            CancellationToken cancelToken,
            Action<long> onBytesHashed,
            CopyBufferPool bufferPool,
            int maxReadChunkBytes,
            bool allowDoubleBuffer)
        {
            byte[] curBuf = bufferPool != null ? bufferPool.Rent() : new byte[DefaultBufferedChunkBytes];
            byte[] nextBuf = null;
            int effectiveChunk = curBuf.Length;
            if (maxReadChunkBytes > 0 && maxReadChunkBytes < effectiveChunk)
                effectiveChunk = maxReadChunkBytes;
            if (effectiveChunk < 4096)
                effectiveChunk = Math.Min(curBuf.Length, 4096);

            long totalHashed = 0;
            long lastReportedBytes = -1;
            Stopwatch reportSw = onBytesHashed != null ? Stopwatch.StartNew() : null;

            try
            {
                using (SHA256 sha = SafeCopier.CreateFastSha256())
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, FileStreamInternalBufferBytes, FileOptions.SequentialScan))
                {
                    long expectedLen = -1;
                    try { expectedLen = fs.Length; } catch { }

                    if (!allowDoubleBuffer || (expectedLen >= 0 && expectedLen <= BufferedParallelThresholdBytes))
                    {
                        int read;
                        while ((read = fs.Read(curBuf, 0, effectiveChunk)) > 0)
                        {
                            cancelToken.ThrowIfCancellationRequested();
                            sha.TransformBlock(curBuf, 0, read, null, 0);
                            totalHashed += read;
                            if (onBytesHashed != null && (lastReportedBytes < 0 || reportSw.ElapsedMilliseconds >= 50))
                            {
                                reportSw.Restart();
                                lastReportedBytes = totalHashed;
                                onBytesHashed(totalHashed);
                            }
                        }
                    }
                    else
                    {
                        int curLen = fs.Read(curBuf, 0, effectiveChunk);
                        while (curLen > 0)
                        {
                            cancelToken.ThrowIfCancellationRequested();
                            byte[] activeBuf = curBuf;
                            int activeLen = curLen;

                            Task shaTask = Task.Run(delegate
                            {
                                sha.TransformBlock(activeBuf, 0, activeLen, null, 0);
                            });

                            int nextLen = 0;
                            Exception readEx = null;
                            if (nextBuf == null)
                                nextBuf = bufferPool != null ? bufferPool.Rent() : new byte[DefaultBufferedChunkBytes];
                            int nextReadLimit = Math.Min(nextBuf.Length, effectiveChunk);
                            try
                            {
                                nextLen = fs.Read(nextBuf, 0, nextReadLimit);
                            }
                            catch (Exception exR)
                            {
                                readEx = exR;
                            }

                            Exception shaEx = null;
                            try { shaTask.GetAwaiter().GetResult(); }
                            catch (Exception exS) { shaEx = exS; }

                            if (shaEx != null) throw shaEx;
                            if (readEx != null) throw readEx;

                            totalHashed += activeLen;
                            if (onBytesHashed != null && (lastReportedBytes < 0 || reportSw.ElapsedMilliseconds >= 50))
                            {
                                reportSw.Restart();
                                lastReportedBytes = totalHashed;
                                onBytesHashed(totalHashed);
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

                    cancelToken.ThrowIfCancellationRequested();
                    if (expectedLen >= 0 && totalHashed != expectedLen)
                        throw new IOException(string.Format("回读校验长度不完整（预期 {0} 字节，实读 {1} 字节）。", expectedLen, totalHashed));
                    if (onBytesHashed != null && totalHashed != lastReportedBytes)
                        onBytesHashed(totalHashed);
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    return NativeCngSha256.BytesToHex(sha.Hash);
                }
            }
            finally
            {
                if (bufferPool != null)
                {
                    if (curBuf != null) bufferPool.Return(curBuf);
                    if (nextBuf != null) bufferPool.Return(nextBuf);
                }
            }
        }
    }
}
