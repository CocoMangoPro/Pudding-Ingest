using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PuddingIngest.Core
{
    public sealed class DriveHardwareClassification
    {
        public bool IsEjectable { get; set; }
        public bool IsExternalReader { get; set; }
        public string DriveTypeText { get; set; }
    }

    public static class DriveService
    {
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint FILE_SHARE_DELETE = 0x00000004;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        private const uint VOLUME_NAME_GUID = 0x00000001;
        private const uint FSCTL_LOCK_VOLUME = 0x00090018;
        private const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
        private const uint IOCTL_STORAGE_GET_HOTPLUG_INFO = 0x002D0C14;
        private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        private const uint IOCTL_STORAGE_MEDIA_REMOVAL = 0x002D4804;
        private const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808;

        public const int BusType1394 = 4;
        public const int BusTypeUsb = 7;
        public const int BusTypeSd = 12;
        public const int BusTypeMmc = 13;
        public const int BusTypeNvme = 17;

        public const int MaxMultiCardWorkers = 3;
        private const int StorageDeviceProperty = 0;
        private const int StorageDeviceSeekPenaltyProperty = 7;
        private const int StorageDeviceTrimProperty = 8;

        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
        private const uint CM_DRP_CAPABILITIES = 0x00000010;
        private const uint CM_DEVCAP_REMOVABLE = 0x00000004;
        private const uint CR_SUCCESS = 0x00000000;
        private const uint CR_REMOVE_VETOED = 0x00000017;
        private static readonly Guid GUID_DEVINTERFACE_DISK = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b");

        [StructLayout(LayoutKind.Sequential)]
        private struct STORAGE_PROPERTY_QUERY
        {
            public int PropertyId;
            public int QueryType;
            public uint AdditionalParameters;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct STORAGE_DEVICE_NUMBER
        {
            public uint DeviceType;
            public uint DeviceNumber;
            public int PartitionNumber;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct STORAGE_HOTPLUG_INFO
        {
            public uint Size;
            public byte MediaRemovable;
            public byte MediaHotplug;
            public byte DeviceHotplug;
            public byte WriteCacheEnableOverride;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public uint cbSize;
            public Guid InterfaceClassGuid;
            public uint Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(
            ref Guid classGuid,
            IntPtr enumerator,
            IntPtr hwndParent,
            uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiEnumDeviceInterfaces(
            IntPtr deviceInfoSet,
            IntPtr deviceInfoData,
            ref Guid interfaceClassGuid,
            uint memberIndex,
            ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(
            IntPtr deviceInfoSet,
            ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
            IntPtr deviceInterfaceDetailData,
            uint deviceInterfaceDetailDataSize,
            out uint requiredSize,
            ref SP_DEVINFO_DATA deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_DevNode_Registry_Property(
            uint dnDevInst,
            uint ulProperty,
            out uint pulRegDataType,
            IntPtr buffer,
            ref uint pulLength,
            uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Request_Device_Eject(
            uint dnDevInst,
            out int pVetoType,
            StringBuilder pszVetoName,
            int ulNameLength,
            uint ulFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetDiskFreeSpaceEx(
            string lpDirectoryName,
            out ulong lpFreeBytesAvailable,
            out ulong lpTotalNumberOfBytes,
            out ulong lpTotalNumberOfFreeBytes);

        [StructLayout(LayoutKind.Sequential)]
        private struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetVolumeInformation(
            string lpRootPathName,
            StringBuilder lpVolumeNameBuffer,
            int nVolumeNameSize,
            out uint lpVolumeSerialNumber,
            IntPtr lpMaximumComponentLength,
            IntPtr lpFileSystemFlags,
            StringBuilder lpFileSystemNameBuffer,
            int nFileSystemNameSize);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetVolumeInformation(
            string lpRootPathName,
            StringBuilder lpVolumeNameBuffer,
            int nVolumeNameSize,
            IntPtr lpVolumeSerialNumber,
            IntPtr lpMaximumComponentLength,
            IntPtr lpFileSystemFlags,
            StringBuilder lpFileSystemNameBuffer,
            int nFileSystemNameSize);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetVolumePathNameW(
            string lpszFileName,
            StringBuilder lpszVolumePathName,
            int cchBufferLength);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetVolumeNameForVolumeMountPointW(
            string lpszVolumeMountPoint,
            StringBuilder lpszVolumeName,
            int cchBufferLength);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            SafeFileHandle hFile,
            StringBuilder lpszFilePath,
            uint cchFilePath,
            uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(
            SafeFileHandle hFile,
            out BY_HANDLE_FILE_INFORMATION lpFileInformation);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            uint nInBufferSize,
            IntPtr lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        public static long GetDiskFreeBytes(string targetPath)
        {
            if (string.IsNullOrEmpty(targetPath)) return -1;
            try
            {
                string checkPath = Path.GetFullPath(targetPath);
                while (!string.IsNullOrEmpty(checkPath) && !Directory.Exists(checkPath))
                {
                    string parent = Path.GetDirectoryName(checkPath);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, checkPath, StringComparison.OrdinalIgnoreCase))
                        break;
                    checkPath = parent;
                }
                if (string.IsNullOrEmpty(checkPath) || !Directory.Exists(checkPath))
                    checkPath = Path.GetPathRoot(Path.GetFullPath(targetPath));

                if (!string.IsNullOrEmpty(checkPath))
                {
                    ulong freeAvail, totalBytes, totalFree;
                    if (GetDiskFreeSpaceEx(checkPath, out freeAvail, out totalBytes, out totalFree))
                        return (long)Math.Min((ulong)long.MaxValue, freeAvail);

                    DriveInfo di = new DriveInfo(Path.GetPathRoot(checkPath));
                    if (di.IsReady) return di.AvailableFreeSpace;
                }
            }
            catch { }
            return -1;
        }

        public static string GetSystemDriveRoot()
        {
            try
            {
                string sysDir = Environment.SystemDirectory;
                if (!string.IsNullOrEmpty(sysDir))
                {
                    string root = Path.GetPathRoot(sysDir);
                    if (!string.IsNullOrEmpty(root))
                        return root.TrimEnd('\\', '/').ToUpperInvariant() + "\\";
                }
            }
            catch { }
            return "C:\\";
        }

        public static bool IsSystemDrive(string drivePath)
        {
            if (string.IsNullOrWhiteSpace(drivePath)) return false;
            try
            {
                string root = Path.GetPathRoot(drivePath.Trim());
                if (string.IsNullOrEmpty(root)) return false;
                string norm = root.TrimEnd('\\', '/').ToUpperInvariant() + "\\";
                return string.Equals(norm, GetSystemDriveRoot(), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static DriveHardwareClassification ClassifyDriveHardware(
            DriveType driveType,
            bool isSystemDrive,
            int busType,
            bool mediaRemovable,
            bool deviceHotplug,
            bool devNodeRemovable,
            bool hasNikonMedia)
        {
            DriveHardwareClassification cls = new DriveHardwareClassification();
            if (isSystemDrive)
            {
                cls.IsEjectable = false;
                cls.IsExternalReader = false;
                cls.DriveTypeText = "本地磁盘";
                return cls;
            }

            if (driveType == DriveType.Removable)
            {
                cls.IsEjectable = true;
                cls.IsExternalReader = false;
                cls.DriveTypeText = "存储卡/移动盘";
                return cls;
            }

            if (driveType == DriveType.Network)
            {
                cls.IsEjectable = false;
                cls.IsExternalReader = false;
                cls.DriveTypeText = "网络盘";
                return cls;
            }

            if (driveType == DriveType.Fixed)
            {
                bool isExternalBus = (busType == BusTypeUsb || busType == BusTypeSd || busType == BusTypeMmc || busType == BusType1394);
                bool isExternalRemovable = isExternalBus || mediaRemovable || deviceHotplug || devNodeRemovable;
                if (isExternalRemovable)
                {
                    cls.IsEjectable = true;
                    cls.IsExternalReader = true;
                    if (busType == BusTypeNvme)
                        cls.DriveTypeText = "雷电/NVMe 读卡器";
                    else if (isExternalBus || mediaRemovable)
                        cls.DriveTypeText = "外置读卡器/移动盘";
                    else
                        cls.DriveTypeText = "外置可移除磁盘";
                    return cls;
                }
            }

            cls.IsEjectable = false;
            cls.IsExternalReader = false;
            cls.DriveTypeText = "本地磁盘";
            return cls;
        }

        private static bool QueryVolumeHardwareHints(
            char driveLetter,
            out int busType,
            out bool mediaRemovable,
            out bool deviceHotplug,
            out bool devNodeRemovable,
            out int physicalDiskNumber)
        {
            busType = 0;
            mediaRemovable = false;
            deviceHotplug = false;
            devNodeRemovable = false;
            physicalDiskNumber = -1;

            string volumeDev = string.Format("\\\\.\\{0}:", char.ToUpperInvariant(driveLetter));
            try
            {
                // dwDesiredAccess = 0 queries storage metadata cleanly without elevation or locking the volume
                using (SafeFileHandle hVol = CreateFile(
                    volumeDev,
                    0,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero))
                {
                    if (hVol.IsInvalid)
                        return false;

                    uint bytesReturned = 0;

                    // 1. STORAGE_DEVICE_DESCRIPTOR (BusType & RemovableMedia)
                    STORAGE_PROPERTY_QUERY query = new STORAGE_PROPERTY_QUERY { PropertyId = 0, QueryType = 0, AdditionalParameters = 0 };
                    int qSize = Marshal.SizeOf(typeof(STORAGE_PROPERTY_QUERY));
                    IntPtr qBuf = Marshal.AllocHGlobal(qSize);
                    IntPtr outBuf = Marshal.AllocHGlobal(1024);
                    try
                    {
                        Marshal.StructureToPtr(query, qBuf, false);
                        if (DeviceIoControl(hVol, IOCTL_STORAGE_QUERY_PROPERTY, qBuf, (uint)qSize, outBuf, 1024, out bytesReturned, IntPtr.Zero) &&
                            bytesReturned >= 32)
                        {
                            mediaRemovable = Marshal.ReadByte(outBuf, 10) != 0;
                            busType = Marshal.ReadInt32(outBuf, 28);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(qBuf);
                        Marshal.FreeHGlobal(outBuf);
                    }

                    // 2. STORAGE_HOTPLUG_INFO (DeviceHotplug / MediaRemovable)
                    int hpSize = Marshal.SizeOf(typeof(STORAGE_HOTPLUG_INFO));
                    IntPtr hpBuf = Marshal.AllocHGlobal(hpSize);
                    try
                    {
                        if (DeviceIoControl(hVol, IOCTL_STORAGE_GET_HOTPLUG_INFO, IntPtr.Zero, 0, hpBuf, (uint)hpSize, out bytesReturned, IntPtr.Zero) &&
                            bytesReturned >= 7)
                        {
                            if (Marshal.ReadByte(hpBuf, 4) != 0) mediaRemovable = true;
                            if (Marshal.ReadByte(hpBuf, 6) != 0) deviceHotplug = true;
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(hpBuf);
                    }

                    // 3. STORAGE_DEVICE_NUMBER -> Physical disk index for PnP DevNode capability lookup
                    int numSize = Marshal.SizeOf(typeof(STORAGE_DEVICE_NUMBER));
                    IntPtr numBuf = Marshal.AllocHGlobal(numSize);
                    try
                    {
                        if (DeviceIoControl(hVol, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0, numBuf, (uint)numSize, out bytesReturned, IntPtr.Zero) &&
                            bytesReturned >= 8)
                        {
                            physicalDiskNumber = (int)Marshal.ReadInt32(numBuf, 4);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(numBuf);
                    }
                }

                // 4. Only walk SetupAPI / CfgMgr32 if not already confirmed via USB/SD/hotplug
                if (!mediaRemovable && !deviceHotplug && busType != BusTypeUsb && busType != BusTypeSd && busType != BusTypeMmc && physicalDiskNumber >= 0)
                {
                    uint removableInst;
                    if (TryFindRemovableDevInstForDiskNumber(physicalDiskNumber, out removableInst))
                        devNodeRemovable = true;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsDevInstRemovable(uint devInst)
        {
            uint regType = 0;
            uint len = 4;
            IntPtr buf = Marshal.AllocHGlobal(4);
            try
            {
                uint cr = CM_Get_DevNode_Registry_Property(devInst, CM_DRP_CAPABILITIES, out regType, buf, ref len, 0);
                if (cr == CR_SUCCESS && len >= 4)
                {
                    uint caps = (uint)Marshal.ReadInt32(buf, 0);
                    return (caps & CM_DEVCAP_REMOVABLE) != 0;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
            return false;
        }

        private static bool TryFindRemovableDevInstForDiskNumber(int targetDiskNumber, out uint removableDevInst)
        {
            removableDevInst = 0;
            if (targetDiskNumber < 0) return false;

            Guid diskGuid = GUID_DEVINTERFACE_DISK;
            IntPtr hDevInfo = SetupDiGetClassDevs(ref diskGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
                return false;

            try
            {
                uint index = 0;
                while (index < 256)
                {
                    SP_DEVICE_INTERFACE_DATA ifData = new SP_DEVICE_INTERFACE_DATA();
                    ifData.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref diskGuid, index, ref ifData))
                        break;
                    index++;

                    uint reqSize = 0;
                    SP_DEVINFO_DATA devInfo = new SP_DEVINFO_DATA();
                    devInfo.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    SetupDiGetDeviceInterfaceDetail(hDevInfo, ref ifData, IntPtr.Zero, 0, out reqSize, ref devInfo);
                    if (reqSize == 0 || reqSize > 16384) continue;

                    IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                    try
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                        devInfo.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                        if (!SetupDiGetDeviceInterfaceDetail(hDevInfo, ref ifData, detailBuf, reqSize, out reqSize, ref devInfo))
                            continue;

                        string devPath = Marshal.PtrToStringUni(new IntPtr(detailBuf.ToInt64() + 4));
                        if (string.IsNullOrEmpty(devPath)) continue;

                        int diskNum = QueryDeviceNumberFromPath(devPath);
                        if (diskNum != targetDiskNumber) continue;

                        // Matched physical disk: check self and up to 2 ancestors for CM_DEVCAP_REMOVABLE
                        // Only climb to an ancestor if no other physical disk shares that ancestor (prevents ejecting multi-slot readers/hubs/docks).
                        uint curInst = devInfo.DevInst;
                        for (int depth = 0; depth < 3 && curInst != 0; depth++)
                        {
                            if (IsDevInstRemovable(curInst))
                            {
                                if (depth == 0 || !DoesDevInstHaveOtherPhysicalDisk(hDevInfo, curInst, targetDiskNumber))
                                {
                                    removableDevInst = curInst;
                                    return true;
                                }
                            }
                            uint parentInst;
                            if (CM_Get_Parent(out parentInst, curInst, 0) != CR_SUCCESS)
                                break;
                            curInst = parentInst;
                        }
                        return false;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detailBuf);
                    }
                }
            }
            catch { }
            finally
            {
                SetupDiDestroyDeviceInfoList(hDevInfo);
            }
            return false;
        }

        private static int QueryDeviceNumberFromPath(string devicePath)
        {
            try
            {
                using (SafeFileHandle hDev = CreateFile(
                    devicePath,
                    0,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero))
                {
                    if (hDev.IsInvalid) return -1;
                    int sz = Marshal.SizeOf(typeof(STORAGE_DEVICE_NUMBER));
                    IntPtr buf = Marshal.AllocHGlobal(sz);
                    try
                    {
                        uint ret = 0;
                        if (DeviceIoControl(hDev, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0, buf, (uint)sz, out ret, IntPtr.Zero) && ret >= 8)
                            return Marshal.ReadInt32(buf, 4);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buf);
                    }
                }
            }
            catch { }
            return -1;
        }

        private static bool TryRequestHardwareDeviceEject(int physicalDiskNumber, out string vetoReason)
        {
            vetoReason = "";
            uint removableDevInst;
            if (!TryFindRemovableDevInstForDiskNumber(physicalDiskNumber, out removableDevInst))
                return false;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                int vetoType = 0;
                StringBuilder vetoName = new StringBuilder(260);
                uint cr = CM_Request_Device_Eject(removableDevInst, out vetoType, vetoName, vetoName.Capacity, 0);
                if (cr == CR_SUCCESS && vetoType == 0)
                    return true;
                if (cr == CR_REMOVE_VETOED)
                {
                    vetoReason = vetoName.ToString().Trim();
                    Thread.Sleep(250);
                }
                else
                {
                    break;
                }
            }
            return false;
        }

        public static bool IsPathOnEjectableDrive(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 2 || path[1] != ':')
                return false;
            if (IsSystemDrive(path))
                return false;
            try
            {
                string root = Path.GetPathRoot(path);
                if (string.IsNullOrEmpty(root)) return false;
                DriveInfo di = new DriveInfo(root);
                if (di.DriveType == DriveType.Removable) return true;
                if (di.DriveType != DriveType.Fixed) return false;

                int busType;
                bool mediaRem, devHotplug, nodeRem;
                int diskNum;
                if (QueryVolumeHardwareHints(root[0], out busType, out mediaRem, out devHotplug, out nodeRem, out diskNum))
                {
                    DriveHardwareClassification cls = ClassifyDriveHardware(
                        di.DriveType, false, busType, mediaRem, devHotplug, nodeRem, false);
                    return cls.IsEjectable;
                }
            }
            catch { }
            return false;
        }

        public static bool ClassifyIsUsbOrRemovableStorage(DriveType driveType, int busType, bool mediaRemovable)
        {
            if (driveType == DriveType.Removable)
                return true;
            if (driveType != DriveType.Fixed)
                return false;
            // USB / SD / MMC / 1394 bridges (especially USB 3.x UASP card readers) benefit from gentler 2 MB read bursts;
            // native PCIe / Thunderbolt NVMe drives (BusTypeNvme) handle full 8 MB reads cleanly.
            if (busType == BusTypeUsb || busType == BusTypeSd || busType == BusTypeMmc || busType == BusType1394)
                return true;
            return mediaRemovable && busType != BusTypeNvme;
        }

        /// <summary>
        /// Lightweight (<0.1ms) check whether a path resides on a removable card or USB/SD/MMC external bridge.
        /// Queries only DriveInfo + StorageDeviceProperty (never enumerates SetupAPI) so it is safe on hot paths.
        /// </summary>
        public static bool IsUsbOrRemovableStoragePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            string root;
            try
            {
                string full = Path.GetFullPath(path.Trim());
                root = Path.GetPathRoot(full) ?? "";
            }
            catch
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(root))
                return false;
            if (root.StartsWith("\\\\", StringComparison.Ordinal) && !root.StartsWith("\\\\?\\Volume{", StringComparison.OrdinalIgnoreCase))
                return false;

            try
            {
                DriveInfo di = new DriveInfo(root);
                if (di.DriveType == DriveType.Removable)
                    return true;
                if (di.DriveType != DriveType.Fixed)
                    return false;
            }
            catch
            {
                return false;
            }

            if (root.Length < 2 || root[1] != ':')
                return false;

            string volumeDev = string.Format("\\\\.\\{0}:", char.ToUpperInvariant(root[0]));
            try
            {
                using (SafeFileHandle hVol = CreateFile(
                    volumeDev,
                    0,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero))
                {
                    if (hVol.IsInvalid)
                        return false;

                    uint bytesReturned = 0;
                    STORAGE_PROPERTY_QUERY query = new STORAGE_PROPERTY_QUERY
                    {
                        PropertyId = StorageDeviceProperty,
                        QueryType = 0,
                        AdditionalParameters = 0
                    };
                    int qSize = Marshal.SizeOf(typeof(STORAGE_PROPERTY_QUERY));
                    IntPtr qBuf = Marshal.AllocHGlobal(qSize);
                    IntPtr outBuf = Marshal.AllocHGlobal(1024);
                    try
                    {
                        Marshal.StructureToPtr(query, qBuf, false);
                        if (DeviceIoControl(hVol, IOCTL_STORAGE_QUERY_PROPERTY, qBuf, (uint)qSize, outBuf, 1024, out bytesReturned, IntPtr.Zero) &&
                            bytesReturned >= 32)
                        {
                            bool mediaRemovable = Marshal.ReadByte(outBuf, 10) != 0;
                            int busType = Marshal.ReadInt32(outBuf, 28);
                            return ClassifyIsUsbOrRemovableStorage(DriveType.Fixed, busType, mediaRemovable);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(qBuf);
                        Marshal.FreeHGlobal(outBuf);
                    }
                }
            }
            catch { }

            return false;
        }

        public static List<DriveSourceInfo> GetAvailableDrives()
        {
            List<DriveSourceInfo> list = new List<DriveSourceInfo>();
            try
            {
                DriveInfo[] all = DriveInfo.GetDrives();
                foreach (DriveInfo di in all)
                {
                    try
                    {
                        if (di.DriveType == DriveType.CDRom || di.DriveType == DriveType.NoRootDirectory)
                            continue;
                        bool isNetwork = (di.DriveType == DriveType.Network);
                        if (!di.IsReady) continue;

                        string root = di.RootDirectory.FullName;
                        string rawVol = "";
                        try { rawVol = di.VolumeLabel; } catch { rawVol = ""; }
                        string vol = string.IsNullOrWhiteSpace(rawVol)
                            ? (isNetwork ? "网络驱动器" : "本地磁盘")
                            : rawVol.Trim();
                        bool isRemovable = di.DriveType == DriveType.Removable;
                        bool isSys = !isNetwork && IsSystemDrive(root);
                        // Never probe DCIM folders or volume serials on mapped network drives every 3s:
                        // avoids waking idle NAS disks, false camera-card prompts, and unstable SMB serials.
                        bool hasNikonMedia = !isNetwork && HasCameraMediaFolder(root);
                        long totalBytes = 0;
                        long freeBytes = 0;
                        bool hasSpaceInfo = false;
                        try
                        {
                            totalBytes = di.TotalSize;
                            freeBytes = di.AvailableFreeSpace;
                            hasSpaceInfo = totalBytes > 0 || freeBytes > 0;
                        }
                        catch
                        {
                            totalBytes = 0;
                            freeBytes = 0;
                            hasSpaceInfo = false;
                        }

                        int busType = 0;
                        bool mediaRem = false;
                        bool devHotplug = false;
                        bool nodeRem = false;
                        int diskNum = -1;
                        if (di.DriveType == DriveType.Fixed && !isSys && root.Length >= 2 && root[1] == ':')
                        {
                            QueryVolumeHardwareHints(root[0], out busType, out mediaRem, out devHotplug, out nodeRem, out diskNum);
                        }

                        DriveHardwareClassification hw = ClassifyDriveHardware(
                            di.DriveType, isSys, busType, mediaRem, devHotplug, nodeRem, hasNikonMedia);

                        string typeTag = hw.DriveTypeText;
                        string nikonBadge = hasNikonMedia ? " [NIKON/DCIM]" : "";
                        string letter = root.TrimEnd('\\');
                        string label = hasSpaceInfo
                            ? string.Format("{0} {1}{2} ({3}, 可用 {4})",
                                letter, vol, nikonBadge, typeTag, FormatUtilities.FormatBytes(freeBytes))
                            : string.Format("{0} {1}{2} ({3})",
                                letter, vol, nikonBadge, typeTag);

                        DriveSourceInfo info = new DriveSourceInfo();
                        info.Path = root;
                        info.VolumeName = vol;
                        info.DriveTypeText = typeTag;
                        info.TotalBytes = totalBytes;
                        info.FreeBytes = freeBytes;
                        info.IsRemovable = isRemovable;
                        info.IsEjectable = hw.IsEjectable;
                        info.IsExternalReader = hw.IsExternalReader;
                        info.IsNetworkDrive = isNetwork;
                        info.HasNikonMedia = hasNikonMedia;
                        info.VolumeSerialNumber = isNetwork ? 0u : GetVolumeSerialNumber(root);
                        info.DisplayLabel = label;
                        list.Add(info);
                    }
                    catch { }
                }

                list.Sort(delegate(DriveSourceInfo a, DriveSourceInfo b)
                {
                    int c1 = (b.CanSafeEject ? 1 : 0).CompareTo(a.CanSafeEject ? 1 : 0);
                    if (c1 != 0) return c1;
                    int c2 = (b.HasNikonMedia ? 1 : 0).CompareTo(a.HasNikonMedia ? 1 : 0);
                    if (c2 != 0) return c2;
                    return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
                });
            }
            catch { }
            return list;
        }

        private static bool HasCameraMediaFolder(string driveRoot)
        {
            try
            {
                string dcim = Path.Combine(driveRoot, "DCIM");
                if (Directory.Exists(dcim))
                {
                    foreach (string sub in Directory.GetDirectories(dcim))
                    {
                        string name = Path.GetFileName(sub) ?? "";
                        if (name.IndexOf("NIKON", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("NCZ", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("NC_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("Z8", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("Z9", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static bool IsUncPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string t = path.Trim();
            return t.StartsWith("\\\\", StringComparison.Ordinal) || t.StartsWith("//", StringComparison.Ordinal);
        }

        private static string TryExtractDriveLetterRootKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string t = path.Trim();
            if (IsUncPath(t)) return "";
            if (t.Length >= 2 && char.IsLetter(t[0]) && t[1] == ':')
                return char.ToUpperInvariant(t[0]) + ":";
            return "";
        }

        private static DriveType? TryGetLocalDriveType(string rootWithSlash)
        {
            if (string.IsNullOrWhiteSpace(rootWithSlash)) return null;
            try
            {
                DriveInfo di = new DriveInfo(rootWithSlash);
                return di.DriveType;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Returns true if the path points to a UNC share or a mapped network drive (DriveType.Network).
        /// Uses local mount-table DriveType lookup only (never sends SMB/network I/O).
        /// </summary>
        public static bool IsNetworkOrUncPath(string path, Func<string, DriveType?> driveTypeProbe)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (IsUncPath(path)) return true;
            string dk = TryExtractDriveLetterRootKey(path);
            if (string.IsNullOrEmpty(dk)) return false;
            string rootWithSlash = dk + "\\";
            DriveType? dt = driveTypeProbe != null ? driveTypeProbe(rootWithSlash) : TryGetLocalDriveType(rootWithSlash);
            return dt.HasValue && dt.Value == DriveType.Network;
        }

        public static bool IsNetworkOrUncPath(string path)
        {
            return IsNetworkOrUncPath(path, null);
        }

        /// <summary>
        /// Evaluates which active source paths represent genuinely unplugged or hot-swapped physical cards.
        /// UNC shares and mapped network drives (DriveType.Network) are NEVER auto-cleared by background
        /// drive polling, and non-network drive letters missing from latestDrives are double-checked with
        /// Directory.Exists so transient metadata errors or virtual mounts never wipe imported items.
        /// </summary>
        public static List<string> EvaluateDisconnectedActiveSources(
            IList<string> activeSourcePaths,
            IList<DriveSourceInfo> latestDrives,
            HashSet<string> changedSerialRoots,
            out bool anySerialSwapped,
            Func<string, DriveType?> driveTypeProbe,
            Func<string, bool> directoryExistsProbe)
        {
            anySerialSwapped = false;
            List<string> disconnected = new List<string>();
            if (activeSourcePaths == null || activeSourcePaths.Count == 0)
                return disconnected;

            HashSet<string> mountedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> knownNetworkRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (latestDrives != null)
            {
                foreach (DriveSourceInfo d in latestDrives)
                {
                    if (d == null || string.IsNullOrWhiteSpace(d.Path)) continue;
                    string dk = TryExtractDriveLetterRootKey(d.Path);
                    if (string.IsNullOrEmpty(dk)) continue;
                    mountedRoots.Add(dk);
                    if (d.IsNetworkDrive)
                        knownNetworkRoots.Add(dk);
                }
            }

            Func<string, bool> existsFn = directoryExistsProbe ?? (Func<string, bool>)delegate(string p)
            {
                try { return Directory.Exists(p); } catch { return false; }
            };
            HashSet<string> addedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string sp in activeSourcePaths)
            {
                if (string.IsNullOrWhiteSpace(sp)) continue;

                // 1. UNC network shares (\\server\share\...) are never in DriveInfo.GetDrives() and
                //    must never be treated as hot-unplugged physical cards.
                if (IsUncPath(sp)) continue;

                string dk = TryExtractDriveLetterRootKey(sp);
                // 2. Mapped network drives (Z:\...) are never hot-swappable physical cards; skip even
                //    if GetAvailableDrives omitted them (e.g. reconnect-on-demand or SMB metadata hiccup).
                if (!string.IsNullOrEmpty(dk))
                {
                    if (knownNetworkRoots.Contains(dk) || IsNetworkOrUncPath(sp, driveTypeProbe))
                        continue;

                    // 3. Same local/removable drive letter with changed VolumeSerialNumber => physical card swap.
                    if (changedSerialRoots != null && changedSerialRoots.Contains(dk))
                    {
                        anySerialSwapped = true;
                        string nkSwap = IngestSourceEntry.NormalizeSourceKey(sp);
                        if (addedKeys.Add(nkSwap))
                            disconnected.Add(sp);
                        continue;
                    }

                    // 4. Local/removable drive letter disappeared from mountedRoots => confirm directory is truly gone.
                    if (!mountedRoots.Contains(dk))
                    {
                        bool stillExists = false;
                        try { stillExists = existsFn(sp); } catch { stillExists = false; }
                        if (!stillExists)
                        {
                            string nkGone = IngestSourceEntry.NormalizeSourceKey(sp);
                            if (addedKeys.Add(nkGone))
                                disconnected.Add(sp);
                        }
                    }
                }
                else
                {
                    bool stillExists = false;
                    try { stillExists = existsFn(sp); } catch { stillExists = false; }
                    if (!stillExists)
                    {
                        string nkGone = IngestSourceEntry.NormalizeSourceKey(sp);
                        if (addedKeys.Add(nkGone))
                            disconnected.Add(sp);
                    }
                }
            }

            return disconnected;
        }

        public static List<DriveSourceInfo> DetectNewlyInsertedRemovableDrives(
            IList<DriveSourceInfo> previousDrives,
            IList<DriveSourceInfo> currentDrives)
        {
            List<DriveSourceInfo> inserted = new List<DriveSourceInfo>();
            if (currentDrives == null || currentDrives.Count == 0)
                return inserted;

            Dictionary<string, uint> prevSerials = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            if (previousDrives != null)
            {
                foreach (DriveSourceInfo d in previousDrives)
                {
                    if (d != null && !string.IsNullOrEmpty(d.Path))
                        prevSerials[d.Path.TrimEnd('\\', '/')] = d.VolumeSerialNumber;
                }
            }

            foreach (DriveSourceInfo d in currentDrives)
            {
                if (d == null || string.IsNullOrEmpty(d.Path)) continue;
                string norm = d.Path.TrimEnd('\\', '/');
                uint prevSerial;
                if (prevSerials.TryGetValue(norm, out prevSerial))
                {
                    // Same drive letter reused within poll window: only treat as newly inserted
                    // if both serials are known and differ (fast card swap on same reader/letter).
                    bool serialSwapped = prevSerial != 0 &&
                        d.VolumeSerialNumber != 0 &&
                        prevSerial != d.VolumeSerialNumber;
                    if (!serialSwapped)
                        continue;
                }
                // Trigger for removable cards, Thunderbolt/USB4 external readers, or drives carrying DCIM/NIKON
                if (d.CanSafeEject || d.HasNikonMedia)
                    inserted.Add(d);
            }

            inserted.Sort(delegate(DriveSourceInfo a, DriveSourceInfo b)
            {
                int c1 = (b.HasNikonMedia ? 1 : 0).CompareTo(a.HasNikonMedia ? 1 : 0);
                if (c1 != 0) return c1;
                int c2 = (b.CanSafeEject ? 1 : 0).CompareTo(a.CanSafeEject ? 1 : 0);
                if (c2 != 0) return c2;
                return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
            });
            return inserted;
        }

        /// <summary>
        /// Selects removable/camera drives already connected at application startup so the UI
        /// can display a non-intrusive prompt without automatically scanning disks on launch.
        /// </summary>
        public static List<DriveSourceInfo> SelectStartupPromptDrives(IList<DriveSourceInfo> currentDrives)
        {
            return DetectNewlyInsertedRemovableDrives(null, currentDrives);
        }

        /// <summary>
        /// Merges newly hot-plugged removable drives into the pending prompt list without losing
        /// simultaneous or consecutive multi-card insertions, pruning disconnected/active/dismissed roots.
        /// </summary>
        public static List<DriveSourceInfo> MergePendingHotPlugDrives(
            IList<DriveSourceInfo> existingPending,
            IList<DriveSourceInfo> newlyInserted,
            IList<DriveSourceInfo> currentDrives,
            IList<string> activeSourcePaths,
            HashSet<string> dismissedRoots,
            out int newlyAddedCount)
        {
            newlyAddedCount = 0;
            Dictionary<string, DriveSourceInfo> currentByRoot = new Dictionary<string, DriveSourceInfo>(StringComparer.OrdinalIgnoreCase);
            if (currentDrives != null)
            {
                foreach (DriveSourceInfo d in currentDrives)
                {
                    if (d != null && !string.IsNullOrEmpty(d.Path))
                        currentByRoot[d.Path.TrimEnd('\\', '/')] = d;
                }
            }

            if (dismissedRoots != null && dismissedRoots.Count > 0)
            {
                List<string> goneDismissed = new List<string>();
                foreach (string dr in dismissedRoots)
                {
                    if (!currentByRoot.ContainsKey(dr))
                        goneDismissed.Add(dr);
                }
                foreach (string dr in goneDismissed)
                    dismissedRoots.Remove(dr);
            }

            HashSet<string> activeRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (activeSourcePaths != null)
            {
                foreach (string sp in activeSourcePaths)
                {
                    if (string.IsNullOrWhiteSpace(sp)) continue;
                    try
                    {
                        string r = (Path.GetPathRoot(sp.Trim()) ?? "").TrimEnd('\\', '/');
                        if (!string.IsNullOrEmpty(r)) activeRoots.Add(r);
                    }
                    catch { }
                }
            }

            List<DriveSourceInfo> merged = new List<DriveSourceInfo>();
            HashSet<string> seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (existingPending != null)
            {
                foreach (DriveSourceInfo old in existingPending)
                {
                    if (old == null || string.IsNullOrEmpty(old.Path)) continue;
                    string rk = old.Path.TrimEnd('\\', '/');
                    DriveSourceInfo fresh;
                    if (!currentByRoot.TryGetValue(rk, out fresh)) continue;
                    if (activeRoots.Contains(rk)) continue;
                    if (dismissedRoots != null && dismissedRoots.Contains(rk)) continue;
                    if (seenRoots.Add(rk))
                        merged.Add(fresh);
                }
            }

            if (newlyInserted != null)
            {
                foreach (DriveSourceInfo cand in newlyInserted)
                {
                    if (cand == null || string.IsNullOrEmpty(cand.Path)) continue;
                    string rk = cand.Path.TrimEnd('\\', '/');
                    if (activeRoots.Contains(rk)) continue;
                    if (dismissedRoots != null && dismissedRoots.Contains(rk)) continue;
                    if (seenRoots.Add(rk))
                    {
                        DriveSourceInfo fresh;
                        merged.Add(currentByRoot.TryGetValue(rk, out fresh) ? fresh : cand);
                        newlyAddedCount++;
                    }
                }
            }

            return merged;
        }

        public static List<DriveSourceInfo> GetRemovableDrivesForEject(IList<DriveSourceInfo> drives)
        {
            List<DriveSourceInfo> list = new List<DriveSourceInfo>();
            if (drives == null || drives.Count == 0)
                return list;

            foreach (DriveSourceInfo d in drives)
            {
                if (d != null && d.CanSafeEject && !string.IsNullOrWhiteSpace(d.Path) && !IsSystemDrive(d.Path))
                    list.Add(d);
            }

            list.Sort(delegate(DriveSourceInfo a, DriveSourceInfo b)
            {
                int c1 = (b.HasNikonMedia ? 1 : 0).CompareTo(a.HasNikonMedia ? 1 : 0);
                if (c1 != 0) return c1;
                int c2 = (b.IsRemovable ? 1 : 0).CompareTo(a.IsRemovable ? 1 : 0);
                if (c2 != 0) return c2;
                return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        public static bool EjectRemovableDrive(string drivePath, out string message)
        {
            return EjectRemovableDrive(drivePath, null, out message);
        }

        public static bool EjectRemovableDrive(string drivePath, IEnumerable<string> protectedPaths, out string message)
        {
            message = "";
            if (string.IsNullOrEmpty(drivePath) || drivePath.Length < 2 || drivePath[1] != ':')
            {
                message = "无效的盘符路径，仅支持可移动存储卡或外置读卡器安全弹出。";
                return false;
            }
            char letter = char.ToUpperInvariant(drivePath[0]);
            if (letter < 'A' || letter > 'Z')
            {
                message = "无效的盘符路径，仅支持可移动存储卡或外置读卡器安全弹出。";
                return false;
            }
            if (IsSystemDrive(drivePath))
            {
                message = "出于系统安全保护，不允许弹出系统盘。";
                return false;
            }

            string rootDir = string.Format("{0}:\\", letter);
            bool isTraditionalRemovable = false;
            try
            {
                DriveInfo di = new DriveInfo(rootDir);
                isTraditionalRemovable = di.DriveType == DriveType.Removable;
            }
            catch { }

            int busType;
            bool mediaRem, devHotplug, nodeRem;
            int physicalDiskNumber;
            QueryVolumeHardwareHints(letter, out busType, out mediaRem, out devHotplug, out nodeRem, out physicalDiskNumber);

            if (!isTraditionalRemovable)
            {
                DriveHardwareClassification cls = ClassifyDriveHardware(
                    DriveType.Fixed, false, busType, mediaRem, devHotplug, nodeRem, false);
                if (!cls.IsEjectable)
                {
                    message = string.Format("{0}: 为内置本地固定磁盘，已拦截弹出操作。", letter);
                    return false;
                }
            }

            // Guard BEFORE locking/dismounting/ejecting: refuse if another partition on the same
            // physical disk is the system drive or holds any protected path (e.g. target/secondary).
            string sharedConflict;
            if (physicalDiskNumber >= 0 && HasProtectedVolumeOnPhysicalDisk(physicalDiskNumber, letter, protectedPaths, out sharedConflict))
            {
                message = string.Format("出于安全保护，同一物理磁盘还挂载了 {0}，已拦截安全弹出 {1}:。", sharedConflict, letter);
                return false;
            }

            string volumeDev = string.Format("\\\\.\\{0}:", letter);
            bool volumeLockedAndDismounted = false;

            // Step 1: Volume lock + dismount (+ media eject for traditional removable readers)
            try
            {
                using (SafeFileHandle hVol = CreateFile(
                    volumeDev,
                    GENERIC_READ | GENERIC_WRITE,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero))
                {
                    if (!hVol.IsInvalid)
                    {
                        uint bytesReturned = 0;
                        bool locked = false;
                        for (int attempt = 0; attempt < 5; attempt++)
                        {
                            if (DeviceIoControl(hVol, FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out bytesReturned, IntPtr.Zero))
                            {
                                locked = true;
                                break;
                            }
                            Thread.Sleep(160);
                        }

                        if (locked)
                        {
                            bool dismounted = DeviceIoControl(hVol, FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out bytesReturned, IntPtr.Zero);
                            volumeLockedAndDismounted = dismounted;

                            if (isTraditionalRemovable)
                            {
                                IntPtr preventBuf = Marshal.AllocHGlobal(1);
                                try
                                {
                                    Marshal.WriteByte(preventBuf, 0, 0);
                                    DeviceIoControl(hVol, IOCTL_STORAGE_MEDIA_REMOVAL, preventBuf, 1, IntPtr.Zero, 0, out bytesReturned, IntPtr.Zero);
                                }
                                finally
                                {
                                    Marshal.FreeHGlobal(preventBuf);
                                }

                                if (DeviceIoControl(hVol, IOCTL_STORAGE_EJECT_MEDIA, IntPtr.Zero, 0, IntPtr.Zero, 0, out bytesReturned, IntPtr.Zero))
                                {
                                    message = string.Format("已安全弹出存储卡 {0}:，可放心拔出读卡器。", letter);
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            // Step 2: Hardware-level PnP safe removal via CM_Request_Device_Eject (handles Thunderbolt / USB4 NVMe readers & USB enclosures)
            // Note: hVol is now strictly closed so our own handle never self-vetoes PnP eject.
            string vetoReason = "";
            if (physicalDiskNumber >= 0 && TryRequestHardwareDeviceEject(physicalDiskNumber, out vetoReason))
            {
                Thread.Sleep(350);
                message = isTraditionalRemovable
                    ? string.Format("已安全弹出存储卡 {0}:，可放心拔出读卡器。", letter)
                    : string.Format("已通过硬件安全移除外置读卡器 / 移动盘 {0}:，可放心拔出。", letter);
                return true;
            }

            // Step 3: Fallback via Windows Shell.Application Eject verb (for removable volumes)
            if (isTraditionalRemovable)
            {
                try
                {
                    string psScript = string.Format(
                        "(New-Object -ComObject Shell.Application).Namespace(17).ParseName('{0}:').InvokeVerb('Eject')",
                        letter);
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                    psi.Arguments = "-NoProfile -WindowStyle Hidden -Command \"" + psScript + "\"";
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    using (Process p = Process.Start(psi))
                    {
                        if (p != null) p.WaitForExit(4000);
                    }

                    Thread.Sleep(450);
                    if (!Directory.Exists(rootDir))
                    {
                        message = string.Format("已安全弹出存储卡 {0}:。", letter);
                        return true;
                    }
                }
                catch { }
            }

            if (volumeLockedAndDismounted && !Directory.Exists(rootDir))
            {
                message = string.Format("已安全卸载 {0}: 卷，可放心拔出读卡器。", letter);
                return true;
            }

            message = !string.IsNullOrEmpty(vetoReason)
                ? string.Format("无法安全移除 {0}:（被系统或程序占用：{1}），请关闭占用窗口后再试。", letter, vetoReason)
                : string.Format("无法锁定 {0}: 卷（可能有其他程序或资源管理器正在占用），请先关闭占用窗口后再试。", letter);
            return false;
        }

        public static bool RevealInExplorer(string path, out string message)
        {
            message = "";
            if (string.IsNullOrEmpty(path))
            {
                message = "路径为空。";
                return false;
            }

            try
            {
                string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                string norm = Path.GetFullPath(path);
                if (File.Exists(norm))
                {
                    Process.Start(explorerExe, string.Format("/select,\"{0}\"", norm));
                    message = "已在资源管理器中定位文件：" + norm;
                    return true;
                }
                if (Directory.Exists(norm))
                {
                    string argDir = norm.Length > 3 ? norm.TrimEnd('\\', '/') : norm;
                    Process.Start(explorerExe, string.Format("\"{0}\"", argDir));
                    message = "已打开目录：" + norm;
                    return true;
                }

                string curr = Path.GetDirectoryName(norm);
                while (!string.IsNullOrEmpty(curr) && !Directory.Exists(curr))
                {
                    string next = Path.GetDirectoryName(curr);
                    if (string.IsNullOrEmpty(next) || string.Equals(next, curr, StringComparison.OrdinalIgnoreCase))
                        break;
                    curr = next;
                }
                if (!string.IsNullOrEmpty(curr) && Directory.Exists(curr))
                {
                    string argCurr = curr.Length > 3 ? curr.TrimEnd('\\', '/') : curr;
                    Process.Start(explorerExe, string.Format("\"{0}\"", argCurr));
                    message = "目标尚未创建，已打开最近存在的上级目录：" + curr;
                    return true;
                }
            }
            catch (Exception ex)
            {
                message = "无法打开资源管理器：" + ex.Message;
                return false;
            }

            message = "目标路径不存在：" + path;
            return false;
        }

        public static string GetVolumeDisplayRoot(string targetPath)
        {
            if (string.IsNullOrWhiteSpace(targetPath)) return "";
            try
            {
                string full = Path.GetFullPath(targetPath.Trim());
                string root = Path.GetPathRoot(full);
                if (!string.IsNullOrEmpty(root))
                {
                    if (root.Length == 3 && root[1] == ':' && root[2] == '\\')
                        return root.Substring(0, 2).ToUpperInvariant() + "\\";
                    return root;
                }
            }
            catch { }
            return targetPath.Trim();
        }

        public static uint GetVolumeSerialNumber(string rootPath)
        {
            if (string.IsNullOrWhiteSpace(rootPath)) return 0;
            try
            {
                string norm = rootPath.Trim();
                if (!norm.EndsWith("\\", StringComparison.Ordinal))
                    norm = norm + "\\";
                uint serial = 0;
                if (GetVolumeInformation(norm, null, 0, out serial, IntPtr.Zero, IntPtr.Zero, null, 0))
                    return serial;
            }
            catch { }
            return 0;
        }

        public static string GetVolumeGuidRootForPath(string targetPath)
        {
            if (string.IsNullOrWhiteSpace(targetPath)) return "";
            try
            {
                string full = Path.GetFullPath(targetPath.Trim());
                string probe = full;
                while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe) && !File.Exists(probe))
                {
                    string parent = Path.GetDirectoryName(probe);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, probe, StringComparison.OrdinalIgnoreCase))
                        break;
                    probe = parent;
                }
                if (!string.IsNullOrEmpty(probe) && (Directory.Exists(probe) || File.Exists(probe)))
                {
                    StringBuilder mountBuf = new StringBuilder(512);
                    if (GetVolumePathNameW(probe, mountBuf, mountBuf.Capacity))
                    {
                        string mountPoint = mountBuf.ToString().TrimEnd('\0');
                        if (!string.IsNullOrEmpty(mountPoint))
                        {
                            if (!mountPoint.EndsWith("\\", StringComparison.Ordinal))
                                mountPoint = mountPoint + "\\";
                            StringBuilder guidBuf = new StringBuilder(128);
                            if (GetVolumeNameForVolumeMountPointW(mountPoint, guidBuf, guidBuf.Capacity))
                            {
                                string guidRoot = guidBuf.ToString().TrimEnd('\0');
                                if (!string.IsNullOrEmpty(guidRoot))
                                    return guidRoot;
                            }
                            return mountPoint;
                        }
                    }
                }
                string root = Path.GetPathRoot(full) ?? "";
                if (!string.IsNullOrEmpty(root) && !root.EndsWith("\\", StringComparison.Ordinal))
                    root = root + "\\";
                return root;
            }
            catch
            {
                return "";
            }
        }

        public static string ResolveCanonicalPathForComparison(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string trimmed = path.Trim().Replace('/', '\\');
            string full;
            try
            {
                if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
                    trimmed = trimmed + "\\";
                full = Path.GetFullPath(trimmed);
            }
            catch
            {
                return trimmed;
            }

            try
            {
                string existing = full;
                Stack<string> tailSegments = new Stack<string>();
                while (!string.IsNullOrEmpty(existing) && !Directory.Exists(existing) && !File.Exists(existing))
                {
                    string leaf = Path.GetFileName(existing);
                    string parent = Path.GetDirectoryName(existing);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, existing, StringComparison.OrdinalIgnoreCase))
                        break;
                    if (!string.IsNullOrEmpty(leaf))
                        tailSegments.Push(leaf);
                    existing = parent;
                }

                if (!string.IsNullOrEmpty(existing) && (Directory.Exists(existing) || File.Exists(existing)))
                {
                    using (SafeFileHandle h = CreateFile(
                        existing,
                        0,
                        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        FILE_FLAG_BACKUP_SEMANTICS,
                        IntPtr.Zero))
                    {
                        if (!h.IsInvalid)
                        {
                            StringBuilder sb = new StringBuilder(1024);
                            uint res = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, VOLUME_NAME_GUID);
                            if (res > 0 && res < sb.Capacity)
                            {
                                string resolved = sb.ToString();
                                while (tailSegments.Count > 0)
                                    resolved = Path.Combine(resolved, tailSegments.Pop());
                                return resolved;
                            }
                        }
                    }
                }
            }
            catch { }
            return full;
        }

        public static bool AreSamePhysicalFile(string pathA, string pathB)
        {
            if (string.IsNullOrWhiteSpace(pathA) || string.IsNullOrWhiteSpace(pathB))
                return false;

            try
            {
                string fa = Path.GetFullPath(pathA.Trim());
                string fb = Path.GetFullPath(pathB.Trim());
                if (string.Equals(fa, fb, StringComparison.OrdinalIgnoreCase))
                    return true;

                string ca = ResolveCanonicalPathForComparison(fa);
                string cb = ResolveCanonicalPathForComparison(fb);
                if (!string.IsNullOrEmpty(ca) && !string.IsNullOrEmpty(cb) &&
                    string.Equals(ca.TrimEnd('\\', '/'), cb.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (File.Exists(fa) && File.Exists(fb))
                {
                    using (SafeFileHandle ha = CreateFile(fa, 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                    using (SafeFileHandle hb = CreateFile(fb, 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                    {
                        if (!ha.IsInvalid && !hb.IsInvalid)
                        {
                            BY_HANDLE_FILE_INFORMATION ia;
                            BY_HANDLE_FILE_INFORMATION ib;
                            if (GetFileInformationByHandle(ha, out ia) && GetFileInformationByHandle(hb, out ib))
                            {
                                return ia.VolumeSerialNumber == ib.VolumeSerialNumber
                                    && ia.FileIndexHigh == ib.FileIndexHigh
                                    && ia.FileIndexLow == ib.FileIndexLow;
                            }
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool DoesDevInstHaveOtherPhysicalDisk(IntPtr hDevInfo, uint ancestorDevInst, int targetDiskNumber)
        {
            try
            {
                Guid diskGuid = GUID_DEVINTERFACE_DISK;
                uint index = 0;
                while (index < 256)
                {
                    SP_DEVICE_INTERFACE_DATA ifData = new SP_DEVICE_INTERFACE_DATA();
                    ifData.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref diskGuid, index, ref ifData))
                        break;
                    index++;

                    uint reqSize = 0;
                    SP_DEVINFO_DATA devInfo = new SP_DEVINFO_DATA();
                    devInfo.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    SetupDiGetDeviceInterfaceDetail(hDevInfo, ref ifData, IntPtr.Zero, 0, out reqSize, ref devInfo);
                    if (reqSize == 0 || reqSize > 16384) continue;

                    IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                    try
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                        devInfo.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                        if (!SetupDiGetDeviceInterfaceDetail(hDevInfo, ref ifData, detailBuf, reqSize, out reqSize, ref devInfo))
                            continue;

                        string devPath = Marshal.PtrToStringUni(new IntPtr(detailBuf.ToInt64() + 4));
                        if (string.IsNullOrEmpty(devPath)) continue;
                        int diskNum = QueryDeviceNumberFromPath(devPath);
                        if (diskNum < 0 || diskNum == targetDiskNumber) continue;

                        uint cur = devInfo.DevInst;
                        for (int d = 0; d < 6 && cur != 0; d++)
                        {
                            if (cur == ancestorDevInst)
                                return true;
                            uint parent;
                            if (CM_Get_Parent(out parent, cur, 0) != CR_SUCCESS) break;
                            cur = parent;
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detailBuf);
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool HasProtectedVolumeOnPhysicalDisk(int physicalDiskNumber, char ejectingLetter, IEnumerable<string> protectedPaths, out string conflictDesc)
        {
            conflictDesc = "";
            if (physicalDiskNumber < 0) return false;
            try
            {
                string sysRoot = "";
                try { sysRoot = (Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)) ?? "").TrimEnd('\\', '/'); } catch { }

                List<string> protRoots = new List<string>();
                if (protectedPaths != null)
                {
                    foreach (string p in protectedPaths)
                    {
                        if (string.IsNullOrWhiteSpace(p)) continue;
                        try
                        {
                            string r = (Path.GetPathRoot(Path.GetFullPath(p.Trim())) ?? "").TrimEnd('\\', '/');
                            if (!string.IsNullOrEmpty(r)) protRoots.Add(r);
                        }
                        catch { }
                    }
                }

                DriveInfo[] drives = DriveInfo.GetDrives();
                foreach (DriveInfo di in drives)
                {
                    try
                    {
                        string name = di.Name ?? "";
                        if (name.Length < 2 || name[1] != ':') continue;
                        char l = char.ToUpperInvariant(name[0]);
                        if (l == ejectingLetter) continue;
                        int busType;
                        bool mediaRem, devHotplug, nodeRem;
                        int diskNum;
                        if (!QueryVolumeHardwareHints(l, out busType, out mediaRem, out devHotplug, out nodeRem, out diskNum))
                            continue;
                        if (diskNum != physicalDiskNumber) continue;

                        string driveKey = l + ":";
                        if (!string.IsNullOrEmpty(sysRoot) && string.Equals(driveKey, sysRoot, StringComparison.OrdinalIgnoreCase))
                        {
                            conflictDesc = "系统盘 (" + driveKey + ")";
                            return true;
                        }
                        foreach (string pr in protRoots)
                        {
                            if (string.Equals(driveKey, pr, StringComparison.OrdinalIgnoreCase))
                            {
                                conflictDesc = "当前活动目录/目标盘 (" + driveKey + ")";
                                return true;
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return false;
        }

        public static string GetVolumeFileSystemName(string targetPath)
        {
            if (string.IsNullOrWhiteSpace(targetPath)) return "";
            try
            {
                string volRoot = GetVolumeGuidRootForPath(targetPath);
                if (string.IsNullOrEmpty(volRoot))
                {
                    string full = Path.GetFullPath(targetPath.Trim());
                    volRoot = Path.GetPathRoot(full);
                }
                if (string.IsNullOrEmpty(volRoot)) return "";
                string normRoot = volRoot.EndsWith("\\", StringComparison.Ordinal) ? volRoot : (volRoot + "\\");

                StringBuilder fsBuf = new StringBuilder(64);
                if (GetVolumeInformation(normRoot, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, fsBuf, fsBuf.Capacity))
                {
                    string fs = fsBuf.ToString().Trim();
                    if (!string.IsNullOrEmpty(fs))
                        return fs;
                }

                if (normRoot.Length == 3 && normRoot[1] == ':')
                {
                    DriveInfo di = new DriveInfo(normRoot);
                    if (di.IsReady && !string.IsNullOrWhiteSpace(di.DriveFormat))
                        return di.DriveFormat.Trim();
                }
            }
            catch { }
            return "";
        }

        public static DiskSpaceAssessment EvaluateDiskSpace(long freeBytes, long requiredBytes, string volumeLabel)
        {
            return EvaluateDiskSpace(
                freeBytes,
                requiredBytes,
                volumeLabel,
                DiskSpaceAssessment.DefaultPostWriteReserveBytes,
                DiskSpaceAssessment.DefaultIdleLowDiskBytes);
        }

        public static DiskSpaceAssessment EvaluateDiskSpace(
            long freeBytes,
            long requiredBytes,
            string volumeLabel,
            long postWriteReserveBytes,
            long idleLowDiskBytes)
        {
            long req = requiredBytes < 0 ? 0 : requiredBytes;
            DiskSpaceAssessment result = new DiskSpaceAssessment();
            result.VolumeLabel = volumeLabel ?? "";
            result.FreeBytes = freeBytes;
            result.RequiredBytes = req;

            if (freeBytes < 0)
            {
                result.Status = DiskSpaceStatus.Unknown;
                result.RemainingAfterBytes = -1;
                result.ShortageBytes = 0;
                return result;
            }

            if (req > 0 && req > freeBytes)
            {
                result.Status = DiskSpaceStatus.Insufficient;
                result.RemainingAfterBytes = freeBytes - req;
                result.ShortageBytes = req - freeBytes;
                return result;
            }

            long remaining = freeBytes - req;
            result.RemainingAfterBytes = remaining;
            result.ShortageBytes = 0;

            if ((req > 0 && remaining < postWriteReserveBytes) || (req == 0 && freeBytes < idleLowDiskBytes))
            {
                result.Status = DiskSpaceStatus.LowHeadroom;
                return result;
            }

            result.Status = DiskSpaceStatus.Ok;
            return result;
        }

        public static string FormatStorageMediaKind(StorageMediaKind kind)
        {
            switch (kind)
            {
                case StorageMediaKind.Ssd: return "SSD/NVMe";
                case StorageMediaKind.Hdd: return "机械硬盘 (HDD)";
                case StorageMediaKind.Network: return "网络盘/NAS";
                default: return "未知介质";
            }
        }

        public static StorageMediaKind ClassifyQuickRootMediaKind(string root, DriveType? driveType, string resolvedVolumeRoot)
        {
            if (!string.IsNullOrWhiteSpace(root) &&
                root.StartsWith("\\\\", StringComparison.Ordinal) &&
                !root.StartsWith("\\\\?\\Volume{", StringComparison.OrdinalIgnoreCase))
            {
                return StorageMediaKind.Network;
            }
            if (driveType.HasValue)
            {
                if (driveType.Value == DriveType.Network)
                    return StorageMediaKind.Network;
                if (driveType.Value == DriveType.Ram)
                    return StorageMediaKind.Ssd;
                if (driveType.Value == DriveType.CDRom)
                    return StorageMediaKind.Hdd;
            }
            if (!string.IsNullOrWhiteSpace(resolvedVolumeRoot) &&
                resolvedVolumeRoot.StartsWith("\\\\", StringComparison.Ordinal) &&
                !resolvedVolumeRoot.StartsWith("\\\\?\\Volume{", StringComparison.OrdinalIgnoreCase))
            {
                return StorageMediaKind.Network;
            }
            return StorageMediaKind.Unknown;
        }

        public static StorageMediaKind QueryStorageMediaKind(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return StorageMediaKind.Unknown;

            string root;
            try
            {
                string full = Path.GetFullPath(path.Trim());
                root = Path.GetPathRoot(full) ?? "";
            }
            catch
            {
                return StorageMediaKind.Unknown;
            }

            if (string.IsNullOrWhiteSpace(root))
                return StorageMediaKind.Unknown;

            // Check UNC & mapped DriveType BEFORE touching GetVolumeGuidRootForPath to avoid redundant SMB metadata RPCs
            DriveType? rootDriveType = null;
            if (!root.StartsWith("\\\\", StringComparison.Ordinal))
            {
                try
                {
                    DriveInfo di = new DriveInfo(root);
                    rootDriveType = di.DriveType;
                }
                catch { }
            }

            StorageMediaKind quickKind = ClassifyQuickRootMediaKind(root, rootDriveType, null);
            if (quickKind != StorageMediaKind.Unknown)
                return quickKind;

            string guidRoot = GetVolumeGuidRootForPath(path);
            StorageMediaKind mountedKind = ClassifyQuickRootMediaKind(root, null, guidRoot);
            if (mountedKind != StorageMediaKind.Unknown)
                return mountedKind;

            string volumeDev = "";
            if (!string.IsNullOrEmpty(guidRoot) && guidRoot.StartsWith("\\\\?\\Volume{", StringComparison.OrdinalIgnoreCase))
            {
                volumeDev = guidRoot.TrimEnd('\\');
            }
            else if (root.Length >= 2 && root[1] == ':')
            {
                char letter = char.ToUpperInvariant(root[0]);
                volumeDev = string.Format("\\\\.\\{0}:", letter);
            }
            if (string.IsNullOrEmpty(volumeDev))
                return StorageMediaKind.Unknown;

            try
            {
                using (SafeFileHandle hVol = CreateFile(
                    volumeDev,
                    0,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero))
                {
                    if (hVol.IsInvalid)
                        return StorageMediaKind.Unknown;

                    uint bytesReturned = 0;
                    int qSize = Marshal.SizeOf(typeof(STORAGE_PROPERTY_QUERY));
                    IntPtr qBuf = Marshal.AllocHGlobal(qSize);
                    IntPtr smallOut = Marshal.AllocHGlobal(64);
                    try
                    {
                        // 1. StorageDeviceSeekPenaltyProperty (PropertyId = 7)
                        // DEVICE_SEEK_PENALTY_DESCRIPTOR: Version(4), Size(4), IncursSeekPenalty(1)
                        STORAGE_PROPERTY_QUERY seekQuery = new STORAGE_PROPERTY_QUERY
                        {
                            PropertyId = StorageDeviceSeekPenaltyProperty,
                            QueryType = 0,
                            AdditionalParameters = 0
                        };
                        Marshal.StructureToPtr(seekQuery, qBuf, false);
                        if (DeviceIoControl(hVol, IOCTL_STORAGE_QUERY_PROPERTY, qBuf, (uint)qSize, smallOut, 64, out bytesReturned, IntPtr.Zero) &&
                            bytesReturned >= 9)
                        {
                            bool incursSeekPenalty = Marshal.ReadByte(smallOut, 8) != 0;
                            return incursSeekPenalty ? StorageMediaKind.Hdd : StorageMediaKind.Ssd;
                        }

                        // 2. Fallback: StorageDeviceTrimProperty (PropertyId = 8)
                        // DEVICE_TRIM_DESCRIPTOR: Version(4), Size(4), TrimEnabled(1)
                        STORAGE_PROPERTY_QUERY trimQuery = new STORAGE_PROPERTY_QUERY
                        {
                            PropertyId = StorageDeviceTrimProperty,
                            QueryType = 0,
                            AdditionalParameters = 0
                        };
                        Marshal.StructureToPtr(trimQuery, qBuf, false);
                        if (DeviceIoControl(hVol, IOCTL_STORAGE_QUERY_PROPERTY, qBuf, (uint)qSize, smallOut, 64, out bytesReturned, IntPtr.Zero) &&
                            bytesReturned >= 9 && Marshal.ReadByte(smallOut, 8) != 0)
                        {
                            return StorageMediaKind.Ssd;
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(qBuf);
                        Marshal.FreeHGlobal(smallOut);
                    }

                    // 3. Fallback: STORAGE_DEVICE_DESCRIPTOR bus type (NVMe / SD / MMC -> solid-state)
                    IntPtr qDevBuf = Marshal.AllocHGlobal(qSize);
                    IntPtr devOutBuf = Marshal.AllocHGlobal(1024);
                    try
                    {
                        STORAGE_PROPERTY_QUERY devQuery = new STORAGE_PROPERTY_QUERY
                        {
                            PropertyId = StorageDeviceProperty,
                            QueryType = 0,
                            AdditionalParameters = 0
                        };
                        Marshal.StructureToPtr(devQuery, qDevBuf, false);
                        if (DeviceIoControl(hVol, IOCTL_STORAGE_QUERY_PROPERTY, qDevBuf, (uint)qSize, devOutBuf, 1024, out bytesReturned, IntPtr.Zero) &&
                            bytesReturned >= 32)
                        {
                            int busType = Marshal.ReadInt32(devOutBuf, 28);
                            if (busType == BusTypeNvme || busType == BusTypeSd || busType == BusTypeMmc)
                                return StorageMediaKind.Ssd;
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(qDevBuf);
                        Marshal.FreeHGlobal(devOutBuf);
                    }
                }
            }
            catch { }

            return StorageMediaKind.Unknown;
        }

        public static string GetPhysicalDeviceGroupKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return "SRC:DEFAULT";

            string full;
            string root;
            try
            {
                full = Path.GetFullPath(path.Trim());
                root = Path.GetPathRoot(full) ?? "";
            }
            catch
            {
                return "SRC:" + path.Trim().ToUpperInvariant();
            }

            if (string.IsNullOrWhiteSpace(root))
                return "SRC:" + full.ToUpperInvariant();

            if (root.StartsWith("\\\\", StringComparison.Ordinal) && !root.StartsWith("\\\\?\\Volume{", StringComparison.OrdinalIgnoreCase))
                return "UNC:" + root.TrimEnd('\\').ToUpperInvariant();

            string guidRoot = GetVolumeGuidRootForPath(path);
            string volumeDev = "";
            if (!string.IsNullOrEmpty(guidRoot) && guidRoot.StartsWith("\\\\?\\Volume{", StringComparison.OrdinalIgnoreCase))
                volumeDev = guidRoot.TrimEnd('\\');
            else if (root.Length >= 2 && root[1] == ':')
                volumeDev = string.Format("\\\\.\\{0}:", char.ToUpperInvariant(root[0]));

            if (!string.IsNullOrEmpty(volumeDev))
            {
                try
                {
                    using (SafeFileHandle hVol = CreateFile(
                        volumeDev,
                        0,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        0,
                        IntPtr.Zero))
                    {
                        if (!hVol.IsInvalid)
                        {
                            uint bytesReturned = 0;
                            int numSize = Marshal.SizeOf(typeof(STORAGE_DEVICE_NUMBER));
                            IntPtr numBuf = Marshal.AllocHGlobal(numSize);
                            try
                            {
                                if (DeviceIoControl(hVol, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0, numBuf, (uint)numSize, out bytesReturned, IntPtr.Zero) &&
                                    bytesReturned >= 8)
                                {
                                    uint devType = (uint)Marshal.ReadInt32(numBuf, 0);
                                    uint devNum = (uint)Marshal.ReadInt32(numBuf, 4);
                                    return string.Format("DISK:{0}:{1}", devType, devNum);
                                }
                            }
                            finally
                            {
                                Marshal.FreeHGlobal(numBuf);
                            }
                        }
                    }
                }
                catch { }

                return !string.IsNullOrEmpty(guidRoot) ? ("VOL:" + guidRoot.ToUpperInvariant()) : ("VOL:" + root.ToUpperInvariant());
            }

            return "VOL:" + root.ToUpperInvariant();
        }

        public static int DecideMultiCardConcurrency(
            string ioMode,
            int distinctPhysicalSourceCount,
            StorageMediaKind primaryMedia,
            bool hasSecondary,
            StorageMediaKind secondaryMedia,
            out string summary)
        {
            string normMode = IngestSettings.NormalizeMultiCardIoMode(ioMode);
            if (distinctPhysicalSourceCount <= 1)
            {
                summary = "单物理源顺序读取";
                return 1;
            }

            int cappedWorkers = Math.Min(MaxMultiCardWorkers, distinctPhysicalSourceCount);

            if (string.Equals(normMode, "sequential", StringComparison.Ordinal))
            {
                summary = string.Format("顺序排队模式（已由设置指定顺序读取 {0} 个物理源）", distinctPhysicalSourceCount);
                return 1;
            }

            if (string.Equals(normMode, "parallel", StringComparison.Ordinal))
            {
                summary = string.Format("强制并发模式（{0} 路并发读取 {1} 个独立物理源）", cappedWorkers, distinctPhysicalSourceCount);
                return cappedWorkers;
            }

            // Auto mode: target-aware scheduling
            if (primaryMedia == StorageMediaKind.Hdd || primaryMedia == StorageMediaKind.Network)
            {
                summary = string.Format("自动降级顺序（主目标为 {0}，防磁头争抢与视频碎片）", FormatStorageMediaKind(primaryMedia));
                return 1;
            }

            if (hasSecondary && (secondaryMedia == StorageMediaKind.Hdd || secondaryMedia == StorageMediaKind.Network))
            {
                summary = string.Format("自动降级顺序（副盘目标为 {0}，防磁头争抢与视频碎片）", FormatStorageMediaKind(secondaryMedia));
                return 1;
            }

            if (primaryMedia == StorageMediaKind.Ssd && (!hasSecondary || secondaryMedia == StorageMediaKind.Ssd))
            {
                summary = hasSecondary
                    ? string.Format("自动并发（主/副目标均为 SSD/NVMe，{0} 路并发读取 {1} 张源卡）", cappedWorkers, distinctPhysicalSourceCount)
                    : string.Format("自动并发（目标盘为 SSD/NVMe，{0} 路并发读取 {1} 张源卡）", cappedWorkers, distinctPhysicalSourceCount);
                return cappedWorkers;
            }

            summary = "自动顺序（未确认目标盘为 SSD/NVMe，保守顺序读取防争抢；若确认为固态硬盘可在设置中切至「并发」）";
            return 1;
        }
    }

    public enum StorageMediaKind
    {
        Unknown = 0,
        Ssd = 1,
        Hdd = 2,
        Network = 3
    }

    public enum DiskSpaceStatus
    {
        Unknown = 0,
        Ok = 1,
        LowHeadroom = 2,
        Insufficient = 3
    }

    public sealed class DiskSpaceAssessment
    {
        public const long DefaultPostWriteReserveBytes = 5L * 1024L * 1024L * 1024L;
        public const long DefaultIdleLowDiskBytes = 10L * 1024L * 1024L * 1024L;

        public string VolumeLabel { get; set; }
        public long FreeBytes { get; set; }
        public long RequiredBytes { get; set; }
        public long RemainingAfterBytes { get; set; }
        public long ShortageBytes { get; set; }
        public DiskSpaceStatus Status { get; set; }
    }
}
