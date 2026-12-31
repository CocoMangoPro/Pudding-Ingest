using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace PuddingIngest.Core
{
    public enum WindowBackdropKind
    {
        None = 0,
        Mica = 2,
        Acrylic = 3,
        MicaAlt = 4
    }

    /// <summary>
    /// Windows 11 DWM Mica / Mica Alt / Desktop Acrylic backdrop, dark/light chrome sync, and native COM folder picker.
    /// </summary>
    public static class Win11Backdrop
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_PRE2004 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMWCP_ROUND = 2;
        private const int DWMSBT_DISABLE = 1;
        private const int DWMSBT_MAINWINDOW = 2;
        private const int DWMSBT_TRANSIENTWINDOW = 3;
        private const int DWMSBT_TABBEDWINDOW = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OSVERSIONINFOEXW
        {
            public int dwOSVersionInfoSize;
            public int dwMajorVersion;
            public int dwMinorVersion;
            public int dwBuildNumber;
            public int dwPlatformId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szCSDVersion;
            public ushort wServicePackMajor;
            public ushort wServicePackMinor;
            public ushort wSuiteMask;
            public byte wProductType;
            public byte wReserved;
        }

        [DllImport("ntdll.dll", CharSet = CharSet.Unicode)]
        private static extern int RtlGetVersion(ref OSVERSIONINFOEXW versionInfo);

        private const int GWL_STYLE = -16;
        private const int WS_SYSMENU = 0x00080000;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_FRAMECHANGED = 0x0020;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

        private static readonly int CachedMajorVersion;
        private static readonly int CachedBuildNumber;

        static Win11Backdrop()
        {
            int major = 0;
            int build = 0;
            try
            {
                OSVERSIONINFOEXW info = new OSVERSIONINFOEXW();
                info.dwOSVersionInfoSize = Marshal.SizeOf(typeof(OSVERSIONINFOEXW));
                if (RtlGetVersion(ref info) == 0 && info.dwMajorVersion > 0)
                {
                    major = info.dwMajorVersion;
                    build = info.dwBuildNumber;
                }
            }
            catch { }

            if (major <= 0)
            {
                try
                {
                    Version v = Environment.OSVersion.Version;
                    major = v.Major;
                    build = v.Build;
                }
                catch { }
            }

            CachedMajorVersion = major;
            CachedBuildNumber = build;
        }

        public static int WindowsMajorVersion { get { return CachedMajorVersion; } }
        public static int WindowsBuildNumber { get { return CachedBuildNumber; } }
        public static bool SupportsMica { get { return IsMicaSupportedBuild(CachedMajorVersion, CachedBuildNumber); } }
        public static bool SupportsMicaAlt { get { return SupportsMica; } }
        public static bool SupportsAcrylic { get { return SupportsMica; } }
        public static bool SupportsRoundedCorners { get { return CachedMajorVersion > 10 || (CachedMajorVersion == 10 && CachedBuildNumber >= 22000); } }

        public static bool ParseAppsUseLightThemeValue(object regValue)
        {
            // HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme:
            // 0 = Dark app theme, 1 = Light app theme. Missing/invalid values safely fall back to Dark.
            if (regValue == null) return true;
            try
            {
                int val = Convert.ToInt32(regValue, System.Globalization.CultureInfo.InvariantCulture);
                return val == 0;
            }
            catch
            {
                return true;
            }
        }

        public static bool IsSystemDarkTheme()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key == null) return true;
                    return ParseAppsUseLightThemeValue(key.GetValue("AppsUseLightTheme"));
                }
            }
            catch
            {
                return true;
            }
        }

        public static bool IsMicaSupportedBuild(int majorVersion, int buildNumber)
        {
            // DWMWA_SYSTEMBACKDROP_TYPE (Mica / Desktop Acrylic) is officially supported on Windows 11 22H2 (Build 22621) and later
            return majorVersion > 10 || (majorVersion == 10 && buildNumber >= 22621);
        }

        public static int ResolveBackdropDwmValue(WindowBackdropKind kind, bool supportsSystemBackdrop)
        {
            if (!supportsSystemBackdrop)
                return DWMSBT_DISABLE;
            if (kind == WindowBackdropKind.MicaAlt)
                return DWMSBT_TABBEDWINDOW;
            if (kind == WindowBackdropKind.Acrylic)
                return DWMSBT_TRANSIENTWINDOW;
            if (kind == WindowBackdropKind.Mica)
                return DWMSBT_MAINWINDOW;
            return DWMSBT_DISABLE;
        }

        public static int ResolveDarkModeDwmAttribute(int majorVersion, int buildNumber)
        {
            if (majorVersion > 10 || (majorVersion == 10 && buildNumber >= 19041))
                return DWMWA_USE_IMMERSIVE_DARK_MODE;
            if (majorVersion == 10 && buildNumber >= 18362)
                return DWMWA_USE_IMMERSIVE_DARK_MODE_PRE2004;
            return 0;
        }

        public static void ApplyWin11Theme(Window window, bool darkTheme)
        {
            WindowBackdropKind kind = WindowBackdropKind.None;
            bool kindFromRes = false;
            Color? fallbackBg = null;
            if (window != null)
            {
                object kindObj = window.TryFindResource("WindowBackdropKind");
                if (kindObj is WindowBackdropKind)
                {
                    kind = (WindowBackdropKind)kindObj;
                    kindFromRes = true;
                }
                object fbObj = window.TryFindResource("WindowFallbackColor");
                if (fbObj is Color)
                {
                    fallbackBg = (Color)fbObj;
                }
                if (!kindFromRes || !fallbackBg.HasValue)
                {
                    SolidColorBrush br = window.TryFindResource("WindowBgBrush") as SolidColorBrush;
                    if (br != null)
                    {
                        if (!kindFromRes && br.Color.A < 255)
                            kind = WindowBackdropKind.Mica;
                        if (!fallbackBg.HasValue)
                            fallbackBg = Color.FromRgb(br.Color.R, br.Color.G, br.Color.B);
                    }
                }
            }
            ApplyWin11Theme(window, darkTheme, kind, fallbackBg);
        }

        public static void ApplyWin11Theme(Window window, bool darkTheme, bool enableMica, Color? opaqueFallbackBg)
        {
            ApplyWin11Theme(window, darkTheme, enableMica ? WindowBackdropKind.Mica : WindowBackdropKind.None, opaqueFallbackBg);
        }

        public static void ApplyWin11Theme(Window window, bool darkTheme, WindowBackdropKind backdropKind, Color? opaqueFallbackBg)
        {
            if (window == null) return;
            try
            {
                WindowInteropHelper helper = new WindowInteropHelper(window);
                IntPtr hwnd = helper.Handle;
                if (hwnd == IntPtr.Zero) return;

                int darkAttr = ResolveDarkModeDwmAttribute(CachedMajorVersion, CachedBuildNumber);
                if (darkAttr != 0)
                {
                    int useDark = darkTheme ? 1 : 0;
                    DwmSetWindowAttribute(hwnd, darkAttr, ref useDark, Marshal.SizeOf(typeof(int)));
                }

                bool hasCustomChrome = (System.Windows.Shell.WindowChrome.GetWindowChrome(window) != null);
                if (hasCustomChrome)
                {
                    // Strip WS_SYSMENU so Win11 DWM never paints ghost native caption glyphs behind translucent Acrylic/Mica top bars,
                    // while keeping WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX for Aero Snap, rounded corners, and drop shadow.
                    long curStyle = GetWindowLongPtr64(hwnd, GWL_STYLE).ToInt64();
                    if ((curStyle & WS_SYSMENU) != 0)
                    {
                        SetWindowLongPtr64(hwnd, GWL_STYLE, new IntPtr(curStyle & ~((long)WS_SYSMENU)));
                        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                    }
                    if (SupportsRoundedCorners)
                    {
                        int roundPref = DWMWCP_ROUND;
                        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref roundPref, Marshal.SizeOf(typeof(int)));
                    }
                }

                int backdrop = ResolveBackdropDwmValue(backdropKind, SupportsMica);
                bool applyBackdrop = (backdrop != DWMSBT_DISABLE);
                HwndSource src = HwndSource.FromHwnd(hwnd);

                if (applyBackdrop)
                {
                    if (src != null && src.CompositionTarget != null)
                        src.CompositionTarget.BackgroundColor = Colors.Transparent;
                    window.Background = Brushes.Transparent;

                    MARGINS margins = new MARGINS
                    {
                        cxLeftWidth = -1,
                        cxRightWidth = -1,
                        cyTopHeight = -1,
                        cyBottomHeight = -1
                    };
                    DwmExtendFrameIntoClientArea(hwnd, ref margins);

                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, Marshal.SizeOf(typeof(int)));
                }
                else
                {
                    // Windows 10 (build < 22621) or opaque solid theme on Windows 11:
                    // For custom WindowChrome windows, keep a 1px bottom DWM frame inset (matching GlassFrameThickness="0,0,0,1")
                    // so Windows 11 preserves native rounded corners and drop shadow on solid themes too.
                    Color solidBg = opaqueFallbackBg.HasValue
                        ? Color.FromRgb(opaqueFallbackBg.Value.R, opaqueFallbackBg.Value.G, opaqueFallbackBg.Value.B)
                        : (darkTheme ? Color.FromRgb(27, 28, 30) : Color.FromRgb(243, 244, 246));

                    if (SupportsMica)
                    {
                        int backdropNone = DWMSBT_DISABLE;
                        DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropNone, Marshal.SizeOf(typeof(int)));
                    }

                    MARGINS solidMargins = new MARGINS
                    {
                        cxLeftWidth = 0,
                        cxRightWidth = 0,
                        cyTopHeight = 0,
                        cyBottomHeight = hasCustomChrome ? 1 : 0
                    };
                    DwmExtendFrameIntoClientArea(hwnd, ref solidMargins);

                    if (src != null && src.CompositionTarget != null)
                        src.CompositionTarget.BackgroundColor = solidBg;
                    SolidColorBrush solidBrush = new SolidColorBrush(solidBg);
                    solidBrush.Freeze();
                    window.Background = solidBrush;
                }
            }
            catch { }
        }

        /// <summary>
        /// Computes the exact DIP inset needed on RootGrid when a WindowChrome window is Maximized so the
        /// OS resize border overflow (-6.5..-8 DIP on Win10/11) never clips the custom caption bar or footer.
        /// </summary>
        public static Thickness GetMaximizedChromeBorderCompensationDip(Window window)
        {
            if (window == null || window.WindowState != WindowState.Maximized)
                return new Thickness(0.0);

            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    WIN32_RECT wr;
                    if (GetWindowRect(hwnd, out wr))
                    {
                        System.Drawing.Rectangle wa = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
                        ScreenWorkAreaRect host = GetHostMonitorWorkAreaDip(window);
                        double sx;
                        double sy;
                        GetWindowDpiScale(window, host.DpiScaleX, host.DpiScaleY, out sx, out sy);
                        if (sx <= 0.1) sx = 1.0;
                        if (sy <= 0.1) sy = 1.0;

                        double padL = Math.Max(0.0, Math.Min(16.0, (wa.Left - wr.Left) / sx));
                        double padT = Math.Max(0.0, Math.Min(16.0, (wa.Top - wr.Top) / sy));
                        double padR = Math.Max(0.0, Math.Min(16.0, (wr.Right - wa.Right) / sx));
                        double padB = Math.Max(0.0, Math.Min(16.0, (wr.Bottom - wa.Bottom) / sy));
                        if (padL > 0.5 || padT > 0.5 || padR > 0.5 || padB > 0.5)
                            return new Thickness(padL, padT, padR, padB);
                    }
                }
            }
            catch { }

            Thickness rb = SystemParameters.WindowResizeBorderThickness;
            double fbH = SystemParameters.FixedFrameHorizontalBorderHeight;
            double fbV = SystemParameters.FixedFrameVerticalBorderWidth;
            double defX = Math.Max(6.0, Math.Min(12.0, rb.Left + fbV));
            double defY = Math.Max(6.0, Math.Min(12.0, rb.Top + fbH));
            return new Thickness(defX, defY, defX, defY);
        }

        /// <summary>
        /// Synchronizes maximize/restore caption glyph, tooltip, maximized border inset compensation,
        /// and WindowChrome CaptionHeight for any custom-chrome window.
        /// </summary>
        public static void SyncCustomChromeWindowState(
            Window window,
            FrameworkElement rootContainer,
            System.Windows.Shell.WindowChrome chrome,
            System.Windows.Controls.Button maximizeBtn,
            System.Windows.Controls.TextBlock maximizeGlyph,
            double baseCaptionHeight = 32.0)
        {
            if (window == null) return;
            bool isMax = (window.WindowState == WindowState.Maximized);
            if (maximizeGlyph != null)
                maximizeGlyph.Text = isMax ? "\uE923" : "\uE922";
            if (maximizeBtn != null)
                maximizeBtn.ToolTip = isMax ? "还原" : "最大化";

            Thickness comp = isMax
                ? GetMaximizedChromeBorderCompensationDip(window)
                : new Thickness(0.0);
            if (rootContainer != null && !rootContainer.Margin.Equals(comp))
                rootContainer.Margin = comp;
            if (chrome != null)
            {
                double desiredCapH = baseCaptionHeight + comp.Top;
                if (Math.Abs(chrome.CaptionHeight - desiredCapH) > 0.25)
                    chrome.CaptionHeight = desiredCapH;
            }
        }

        public static string PickFolder(Window owner, string title, string initialDirectory)
        {
            List<string> results = PickFoldersCore(owner, title, initialDirectory, false);
            return (results != null && results.Count > 0) ? results[0] : null;
        }

        public static List<string> PickFolders(Window owner, string title, string initialDirectory)
        {
            return PickFoldersCore(owner, title, initialDirectory, true);
        }

        private static List<string> PickFoldersCore(Window owner, string title, string initialDirectory, bool allowMultiSelect)
        {
            List<string> paths = new List<string>();
            IFileOpenDialog dialog = null;
            IShellItem initialItem = null;
            IShellItem resultItem = null;
            IShellItemArray resultsArray = null;
            try
            {
                dialog = (IFileOpenDialog)new FileOpenDialogClass();
                uint opts;
                dialog.GetOptions(out opts);
                const uint FOS_PICKFOLDERS = 0x00000020;
                const uint FOS_FORCEFILESYSTEM = 0x00000040;
                const uint FOS_ALLOWMULTISELECT = 0x00000200;
                const uint FOS_PATHMUSTEXIST = 0x00000800;
                uint flags = opts | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST;
                if (allowMultiSelect)
                    flags |= FOS_ALLOWMULTISELECT;
                dialog.SetOptions(flags);

                if (!string.IsNullOrEmpty(title))
                    dialog.SetTitle(title);

                if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory))
                {
                    Guid shellItemGuid = typeof(IShellItem).GUID;
                    object obj;
                    if (SHCreateItemFromParsingName(initialDirectory, IntPtr.Zero, ref shellItemGuid, out obj) == 0 && obj != null)
                    {
                        initialItem = (IShellItem)obj;
                        dialog.SetFolder(initialItem);
                    }
                }

                IntPtr ownerHwnd = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
                int hr = dialog.Show(ownerHwnd);
                if (hr == 0)
                {
                    if (allowMultiSelect)
                    {
                        dialog.GetResults(out resultsArray);
                        if (resultsArray != null)
                        {
                            uint count;
                            resultsArray.GetCount(out count);
                            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            for (uint i = 0; i < count; i++)
                            {
                                IShellItem item = null;
                                try
                                {
                                    resultsArray.GetItemAt(i, out item);
                                    if (item != null)
                                    {
                                        string p;
                                        item.GetDisplayName(0x80058000, out p); // SIGDN_FILESYSPATH
                                        if (!string.IsNullOrWhiteSpace(p) && seen.Add(p))
                                            paths.Add(p);
                                    }
                                }
                                finally
                                {
                                    if (item != null) try { Marshal.ReleaseComObject(item); } catch { }
                                }
                            }
                        }
                    }
                    else
                    {
                        dialog.GetResult(out resultItem);
                        if (resultItem != null)
                        {
                            string selectedPath;
                            resultItem.GetDisplayName(0x80058000, out selectedPath); // SIGDN_FILESYSPATH
                            if (!string.IsNullOrWhiteSpace(selectedPath))
                                paths.Add(selectedPath);
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (resultsArray != null) try { Marshal.ReleaseComObject(resultsArray); } catch { }
                if (resultItem != null) try { Marshal.ReleaseComObject(resultItem); } catch { }
                if (initialItem != null) try { Marshal.ReleaseComObject(initialItem); } catch { }
                if (dialog != null) try { Marshal.ReleaseComObject(dialog); } catch { }
            }
            return paths;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);

        public const uint TBPF_NOPROGRESS = 0x0;
        public const uint TBPF_INDETERMINATE = 0x1;
        public const uint TBPF_NORMAL = 0x2;
        public const uint TBPF_ERROR = 0x4;
        public const uint TBPF_PAUSED = 0x8;

        private static ITaskbarList3 _taskbarList;
        private static bool _taskbarListInitTried;

        /// <summary>
        /// Updates the Windows 10/11 taskbar progress indicator on the given window via ITaskbarList3,
        /// failing silently in headless/sandbox sessions without Explorer taskbar support.
        /// </summary>
        public static bool SetTaskbarProgress(Window window, uint tbpFlags, double fraction)
        {
            if (window == null) return false;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return false;

                if (_taskbarList == null && !_taskbarListInitTried)
                {
                    _taskbarListInitTried = true;
                    try
                    {
                        ITaskbarList3 tbl = (ITaskbarList3)new TaskbarListClass();
                        if (tbl.HrInit() == 0)
                            _taskbarList = tbl;
                        else
                            Marshal.ReleaseComObject(tbl);
                    }
                    catch
                    {
                        _taskbarList = null;
                    }
                }

                if (_taskbarList == null) return false;

                double clamped = fraction;
                if (double.IsNaN(clamped) || double.IsInfinity(clamped) || clamped < 0.0) clamped = 0.0;
                if (clamped > 1.0) clamped = 1.0;

                if (tbpFlags == TBPF_NORMAL || tbpFlags == TBPF_PAUSED)
                    _taskbarList.SetProgressValue(hwnd, (ulong)Math.Round(clamped * 10000.0), 10000UL);
                _taskbarList.SetProgressState(hwnd, tbpFlags);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void ReleaseTaskbarProgress()
        {
            if (_taskbarList != null)
            {
                try { Marshal.ReleaseComObject(_taskbarList); } catch { }
                _taskbarList = null;
            }
        }

        [ComImport]
        [Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
        private class TaskbarListClass { }

        [ComImport]
        [Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList3
        {
            [PreserveSig] int HrInit();
            [PreserveSig] int AddTab(IntPtr hwnd);
            [PreserveSig] int DeleteTab(IntPtr hwnd);
            [PreserveSig] int ActivateTab(IntPtr hwnd);
            [PreserveSig] int SetActiveAlt(IntPtr hwnd);
            [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
            [PreserveSig] int SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);
            [PreserveSig] int SetProgressState(IntPtr hwnd, uint tbpFlags);
        }

        private const uint ES_CONTINUOUS = 0x80000000u;
        private const uint ES_SYSTEM_REQUIRED = 0x00000001u;

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern uint SetThreadExecutionState(uint esFlags);

        /// <summary>
        /// Prevents or restores automatic system sleep on the calling thread while long ingest jobs run.
        /// Keeps CPU/disks active while still allowing the display to turn off.
        /// </summary>
        public static bool SetSystemSleepPrevented(bool prevent)
        {
            try
            {
                uint flags = prevent ? (ES_CONTINUOUS | ES_SYSTEM_REQUIRED) : ES_CONTINUOUS;
                return SetThreadExecutionState(flags) != 0u;
            }
            catch
            {
                return false;
            }
        }

        private const uint MONITORINFOF_PRIMARY = 0x00000001u;
        private const int MDT_EFFECTIVE_DPI = 0;
        private const int LOGPIXELSX = 88;
        private const int LOGPIXELSY = 90;

        [StructLayout(LayoutKind.Sequential)]
        private struct WIN32_RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WIN32_POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public WIN32_RECT rcMonitor;
            public WIN32_RECT rcWork;
            public uint dwFlags;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref WIN32_RECT lprcMonitor, IntPtr dwData);

        private const uint MONITOR_DEFAULTTONEAREST = 2u;
        private const uint SWP_NOZORDER = 0x0004u;
        private const uint SWP_NOACTIVATE = 0x0010u;

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(WIN32_POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out WIN32_POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out WIN32_RECT lpRect);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private const int VK_LBUTTON = 0x01;
        private const int VK_RBUTTON = 0x02;
        private const int VK_ESCAPE = 0x1B;

        /// <summary>
        /// Checks live Win32 mouse/keyboard/window-rect state to determine whether a physical OLE drag
        /// can still legitimately be hovering over the given window. Returns false as soon as both mouse
        /// buttons are released, Escape is pressed, the window is hidden/minimized, or the cursor has
        /// left the window's screen bounds.
        /// </summary>
        public static bool IsActiveDragStillInsideWindow(Window window)
        {
            if (window == null || !window.IsVisible || window.WindowState == WindowState.Minimized)
                return false;
            try
            {
                bool anyMouseDown = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0
                    || (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0;
                if (!anyMouseDown)
                    return false;
                if ((GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0)
                    return false;

                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero)
                    return false;
                WIN32_POINT pt;
                WIN32_RECT rc;
                if (!GetCursorPos(out pt) || !GetWindowRect(hwnd, out rc))
                    return false;
                return pt.X >= rc.Left && pt.X <= rc.Right && pt.Y >= rc.Top && pt.Y <= rc.Bottom;
            }
            catch
            {
                return false;
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        private static void GetPrimaryMonitorDpiScale(IntPtr primaryMonitorHandle, out double scaleX, out double scaleY)
        {
            scaleX = 1.0;
            scaleY = 1.0;
            if (primaryMonitorHandle != IntPtr.Zero)
            {
                try
                {
                    uint dx;
                    uint dy;
                    if (GetDpiForMonitor(primaryMonitorHandle, MDT_EFFECTIVE_DPI, out dx, out dy) == 0 && dx >= 48 && dy >= 48)
                    {
                        scaleX = dx / 96.0;
                        scaleY = dy / 96.0;
                        return;
                    }
                }
                catch { }
            }

            IntPtr hdc = IntPtr.Zero;
            try
            {
                hdc = GetDC(IntPtr.Zero);
                if (hdc != IntPtr.Zero)
                {
                    int px = GetDeviceCaps(hdc, LOGPIXELSX);
                    int py = GetDeviceCaps(hdc, LOGPIXELSY);
                    if (px >= 48 && py >= 48)
                    {
                        scaleX = px / 96.0;
                        scaleY = py / 96.0;
                    }
                }
            }
            catch { }
            finally
            {
                if (hdc != IntPtr.Zero)
                {
                    try { ReleaseDC(IntPtr.Zero, hdc); } catch { }
                }
            }
        }

        private static void GetWindowDpiScale(Window window, double fallbackX, double fallbackY, out double scaleX, out double scaleY)
        {
            scaleX = fallbackX > 0.1 ? fallbackX : 1.0;
            scaleY = fallbackY > 0.1 ? fallbackY : 1.0;
            if (window == null) return;
            try
            {
                PresentationSource src = PresentationSource.FromVisual(window);
                if (src != null && src.CompositionTarget != null)
                {
                    Matrix m = src.CompositionTarget.TransformToDevice;
                    if (m.M11 > 0.1 && m.M22 > 0.1)
                    {
                        scaleX = m.M11;
                        scaleY = m.M22;
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Returns the visible working-area height (in DIPs) of the monitor currently hosting the given window.
        /// Safely handles secondary monitors with different resolutions/DPI and falls back to primary SystemParameters.WorkArea.
        /// </summary>
        public static double GetCurrentMonitorWorkAreaHeightDip(Window window)
        {
            double fallbackH = SystemParameters.WorkArea.Height > 120.0 ? SystemParameters.WorkArea.Height : 768.0;
            if (window == null)
                return fallbackH;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    if (hMon != IntPtr.Zero)
                    {
                        MONITORINFO mi = new MONITORINFO();
                        mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                        if (GetMonitorInfo(hMon, ref mi))
                        {
                            double scaleX;
                            double scaleY;
                            GetPrimaryMonitorDpiScale(hMon, out scaleX, out scaleY);
                            if (scaleY <= 0.1)
                                GetWindowDpiScale(window, 1.0, 1.0, out scaleX, out scaleY);
                            double workDipH = (mi.rcWork.Bottom - mi.rcWork.Top) / (scaleY > 0.1 ? scaleY : 1.0);
                            if (workDipH > 120.0)
                                return workDipH;
                        }
                    }
                }
            }
            catch { }
            return fallbackH;
        }

        private sealed class RawMonitorEntry
        {
            public IntPtr Handle;
            public WIN32_RECT WorkRect;
            public bool IsPrimary;
            public double ScaleX;
            public double ScaleY;
        }

        private static ScreenWorkAreaRect BuildScreenWorkAreaRect(WIN32_RECT rc, bool isPrimary, double monScaleX, double monScaleY)
        {
            double sx = monScaleX > 0.1 ? monScaleX : 1.0;
            double sy = monScaleY > 0.1 ? monScaleY : 1.0;
            double pixW = rc.Right - rc.Left;
            double pixH = rc.Bottom - rc.Top;
            return new ScreenWorkAreaRect(
                rc.Left / sx,
                rc.Top / sy,
                pixW / sx,
                pixH / sy,
                isPrimary,
                sx,
                sy,
                rc.Left,
                rc.Top,
                pixW,
                pixH);
        }

        /// <summary>
        /// Enumerates all currently online monitors' visible work areas using each monitor's own effective DPI scale
        /// alongside exact virtual-desktop physical pixel rects for mixed-DPI multi-monitor fidelity.
        /// Falls back to SystemParameters.WorkArea if Win32 monitor enumeration is unavailable.
        /// </summary>
        public static List<ScreenWorkAreaRect> GetOnlineMonitorWorkAreasDip(out double primaryScaleX, out double primaryScaleY)
        {
            List<RawMonitorEntry> rawMonitors = new List<RawMonitorEntry>();
            IntPtr primaryHandle = IntPtr.Zero;
            try
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr hMon, IntPtr hdcMon, ref WIN32_RECT rcMon, IntPtr data)
                {
                    MONITORINFO mi = new MONITORINFO();
                    mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                    if (GetMonitorInfo(hMon, ref mi))
                    {
                        bool isPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0u;
                        if (isPrimary && primaryHandle == IntPtr.Zero)
                            primaryHandle = hMon;
                        double msx;
                        double msy;
                        GetPrimaryMonitorDpiScale(hMon, out msx, out msy);
                        rawMonitors.Add(new RawMonitorEntry
                        {
                            Handle = hMon,
                            WorkRect = mi.rcWork,
                            IsPrimary = isPrimary,
                            ScaleX = msx,
                            ScaleY = msy
                        });
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            GetPrimaryMonitorDpiScale(primaryHandle, out primaryScaleX, out primaryScaleY);

            List<ScreenWorkAreaRect> result = new List<ScreenWorkAreaRect>();
            for (int i = 0; i < rawMonitors.Count; i++)
            {
                RawMonitorEntry m = rawMonitors[i];
                double sx = m.ScaleX > 0.1 ? m.ScaleX : primaryScaleX;
                double sy = m.ScaleY > 0.1 ? m.ScaleY : primaryScaleY;
                double w = (m.WorkRect.Right - m.WorkRect.Left) / sx;
                double h = (m.WorkRect.Bottom - m.WorkRect.Top) / sy;
                if (w > 50.0 && h > 50.0)
                    result.Add(BuildScreenWorkAreaRect(m.WorkRect, m.IsPrimary, sx, sy));
            }

            if (result.Count == 0)
            {
                try
                {
                    Rect wa = SystemParameters.WorkArea;
                    if (wa.Width > 50.0 && wa.Height > 50.0)
                        result.Add(new ScreenWorkAreaRect(wa.Left, wa.Top, wa.Width, wa.Height, true));
                }
                catch { }
            }
            return result;
        }

        /// <summary>
        /// Returns the exact visible work area (logical DIPs + physical pixels + monitor DPI) of the monitor
        /// hosting the given reference window, or the monitor under the cursor / primary monitor when no HWND exists yet.
        /// </summary>
        public static ScreenWorkAreaRect GetHostMonitorWorkAreaDip(Window referenceWindow)
        {
            try
            {
                IntPtr hMon = IntPtr.Zero;
                if (referenceWindow != null)
                {
                    IntPtr hwnd = new WindowInteropHelper(referenceWindow).Handle;
                    if (hwnd != IntPtr.Zero)
                        hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                }
                if (hMon == IntPtr.Zero)
                {
                    WIN32_POINT pt;
                    if (GetCursorPos(out pt))
                        hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
                }
                if (hMon != IntPtr.Zero)
                {
                    MONITORINFO mi = new MONITORINFO();
                    mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                    if (GetMonitorInfo(hMon, ref mi))
                    {
                        double sx;
                        double sy;
                        GetPrimaryMonitorDpiScale(hMon, out sx, out sy);
                        bool isPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0u;
                        ScreenWorkAreaRect rect = BuildScreenWorkAreaRect(mi.rcWork, isPrimary, sx, sy);
                        if (rect.Width > 100.0 && rect.Height > 100.0)
                            return rect;
                    }
                }
            }
            catch { }

            double psx;
            double psy;
            List<ScreenWorkAreaRect> screens = GetOnlineMonitorWorkAreasDip(out psx, out psy);
            for (int i = 0; i < screens.Count; i++)
            {
                if (screens[i].IsPrimary)
                    return screens[i];
            }
            if (screens.Count > 0)
                return screens[0];

            Rect fallbackWa = SystemParameters.WorkArea;
            return new ScreenWorkAreaRect(fallbackWa.Left, fallbackWa.Top, fallbackWa.Width, fallbackWa.Height, true);
        }

        private static void SoftenMinBoundsForWorkArea(Window window, double workWidthDip, double workHeightDip)
        {
            if (window == null) return;
            if (workWidthDip > 200.0 && !double.IsNaN(window.MinWidth) && window.MinWidth > workWidthDip - 8.0)
                window.MinWidth = Math.Max(320.0, Math.Floor(workWidthDip - 12.0));
            if (workHeightDip > 200.0 && !double.IsNaN(window.MinHeight) && window.MinHeight > workHeightDip - 8.0)
                window.MinHeight = Math.Max(240.0, Math.Floor(workHeightDip - 12.0));
        }

        private static void ApplyResolvedPlacement(Window window, ResolvedWindowBounds resolved)
        {
            if (window == null || resolved == null || !resolved.UseManualLocation)
                return;

            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Width = resolved.Width;
            window.Height = resolved.Height;
            window.Left = resolved.Left;
            window.Top = resolved.Top;

            Action applyOnHwnd = delegate
            {
                try
                {
                    IntPtr hwnd = new WindowInteropHelper(window).Handle;
                    if (hwnd != IntPtr.Zero && resolved.HasPixelPlacement
                        && resolved.PixelWidth > 100 && resolved.PixelHeight > 100)
                    {
                        SetWindowPos(hwnd, IntPtr.Zero,
                            resolved.PixelLeft, resolved.PixelTop,
                            resolved.PixelWidth, resolved.PixelHeight,
                            SWP_NOZORDER | SWP_NOACTIVATE);
                    }
                    if (resolved.Maximized)
                        window.WindowState = WindowState.Maximized;
                }
                catch { }
            };

            IntPtr existingHwnd = new WindowInteropHelper(window).Handle;
            if (existingHwnd != IntPtr.Zero)
            {
                applyOnHwnd();
            }
            else
            {
                EventHandler onSourceInit = null;
                onSourceInit = delegate
                {
                    window.SourceInitialized -= onSourceInit;
                    applyOnHwnd();
                };
                window.SourceInitialized += onSourceInit;
            }
        }

        /// <summary>
        /// Restores saved window bounds with mixed-DPI & multi-monitor safety clamping.
        /// For maximized windows, applies valid normal bounds first and transitions to Maximized on SourceInitialized
        /// so clicking Restore always returns to an on-screen normal rect.
        /// </summary>
        public static bool ApplySavedWindowBounds(Window window, WindowBoundsState saved)
        {
            if (window == null || saved == null) return false;
            try
            {
                double primaryScaleX;
                double primaryScaleY;
                List<ScreenWorkAreaRect> screens = GetOnlineMonitorWorkAreasDip(out primaryScaleX, out primaryScaleY);
                ResolvedWindowBounds resolved = WindowGeometryHelper.ResolveMixedDpiRestoredBounds(
                    saved, window.MinWidth, window.MinHeight, screens, primaryScaleX, primaryScaleY);
                if (!resolved.UseManualLocation)
                    return false;

                if (!double.IsNaN(window.MinWidth) && resolved.Width < window.MinWidth)
                    window.MinWidth = Math.Max(320.0, Math.Floor(resolved.Width));
                if (!double.IsNaN(window.MinHeight) && resolved.Height < window.MinHeight)
                    window.MinHeight = Math.Max(240.0, Math.Floor(resolved.Height));
                ApplyResolvedPlacement(window, resolved);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Unified entry point for both first-launch (saved == null) and returning-user window sizing.
        /// Guarantees every window fits cleanly inside its hosting monitor's work area across portrait laptops,
        /// 125%/150%/200% Windows scaling, and mixed-DPI multi-monitor setups.
        /// </summary>
        public static bool ApplyInitialOrSavedWindowBounds(Window window, WindowBoundsState saved, Window ownerWindow)
        {
            if (window == null) return false;
            if (saved != null && ApplySavedWindowBounds(window, saved))
                return true;

            try
            {
                ScreenWorkAreaRect host = GetHostMonitorWorkAreaDip(ownerWindow ?? window);
                SoftenMinBoundsForWorkArea(window, host.Width, host.Height);
                double prefW = (!double.IsNaN(window.Width) && window.Width > 100.0) ? window.Width : 960.0;
                double prefH = (!double.IsNaN(window.Height) && window.Height > 100.0) ? window.Height : 640.0;
                ResolvedWindowBounds resolved = WindowGeometryHelper.ResolveInitialBounds(
                    prefW, prefH, window.MinWidth, window.MinHeight, host, 0.94);
                if (!resolved.UseManualLocation)
                    return false;
                ApplyResolvedPlacement(window, resolved);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Clamps fixed SizeToContent="Height" confirmation / utility dialogs so they never clip off-screen
        /// on compact 1080p@150%/175% or narrow portrait screens, even with 125% in-app font scaling.
        /// </summary>
        public static void ClampDialogToOwnerMonitor(Window dialog, Window ownerWindow)
        {
            if (dialog == null) return;
            try
            {
                ScreenWorkAreaRect host = GetHostMonitorWorkAreaDip(ownerWindow ?? dialog);
                if (host.Width <= 100.0 || host.Height <= 100.0) return;

                double maxW = Math.Max(340.0, Math.Floor(host.Width * 0.94));
                double maxH = Math.Max(280.0, Math.Floor(host.Height * 0.92));

                if (!double.IsNaN(dialog.Width) && dialog.Width > maxW)
                    dialog.Width = maxW;
                if (!double.IsNaN(dialog.MinWidth) && dialog.MinWidth > maxW)
                    dialog.MinWidth = maxW;

                if (double.IsInfinity(dialog.MaxHeight) || double.IsNaN(dialog.MaxHeight) || dialog.MaxHeight > maxH)
                    dialog.MaxHeight = maxH;
                if (!double.IsNaN(dialog.MinHeight) && dialog.MinHeight > maxH)
                    dialog.MinHeight = maxH;

                dialog.Loaded += delegate
                {
                    try
                    {
                        EnsureWindowVisibleOnOnlineMonitor(dialog);
                    }
                    catch { }
                };
            }
            catch { }
        }

        /// <summary>
        /// Pulls a live visible normal window back inside its current hosting monitor work area
        /// after display rotation (landscape <-> portrait), Windows DPI scaling changes, or monitor hot-unplug.
        /// </summary>
        public static bool EnsureWindowVisibleOnOnlineMonitor(Window window)
        {
            if (window == null || !window.IsVisible) return false;
            if (window.WindowState == WindowState.Minimized || window.WindowState == WindowState.Maximized)
                return false;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return false;

                ScreenWorkAreaRect host = GetHostMonitorWorkAreaDip(window);
                if (host.Width <= 100.0 || host.Height <= 100.0) return false;

                WIN32_RECT wr;
                if (!GetWindowRect(hwnd, out wr)) return false;

                double sx = host.DpiScaleX > 0.1 ? host.DpiScaleX : 1.0;
                double sy = host.DpiScaleY > 0.1 ? host.DpiScaleY : 1.0;
                double curLeft = wr.Left / sx;
                double curTop = wr.Top / sy;
                double curW = (wr.Right - wr.Left) / sx;
                double curH = (wr.Bottom - wr.Top) / sy;

                SoftenMinBoundsForWorkArea(window, host.Width, host.Height);
                ResolvedWindowBounds clamped = WindowGeometryHelper.ClampLiveBounds(
                    curLeft, curTop, curW, curH, window.MinWidth, window.MinHeight, host);
                if (!clamped.WasClampedToWorkArea)
                    return false;

                if (host.HasPixelBounds)
                {
                    int pixW = Math.Min((int)Math.Floor(host.PixelWidth), Math.Max(100, (int)Math.Round(clamped.Width * sx)));
                    int pixH = Math.Min((int)Math.Floor(host.PixelHeight), Math.Max(100, (int)Math.Round(clamped.Height * sy)));
                    int pixL = (int)Math.Round(Math.Max(host.PixelLeft, Math.Min(clamped.Left * sx, host.PixelRight - pixW)));
                    int pixT = (int)Math.Round(Math.Max(host.PixelTop, Math.Min(clamped.Top * sy, host.PixelBottom - pixH)));
                    SetWindowPos(hwnd, IntPtr.Zero, pixL, pixT, pixW, pixH, SWP_NOZORDER | SWP_NOACTIVATE);
                }
                else
                {
                    if (window.ResizeMode != ResizeMode.NoResize)
                    {
                        window.Width = clamped.Width;
                        window.Height = clamped.Height;
                    }
                    window.Left = clamped.Left;
                    window.Top = clamped.Top;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Captures a window's normal bounds (via RestoreBounds) in its hosting monitor's own logical DIPs
        /// alongside the hosting monitor's DPI scale, ignoring WindowState.Minimized so minimized coordinates
        /// are never persisted and mixed-DPI secondary displays never distort saved dimensions.
        /// </summary>
        public static WindowBoundsState CaptureWindowBounds(Window window, WindowBoundsState previous)
        {
            if (window == null)
                return previous != null ? previous.Clone() : null;
            try
            {
                bool isMinimized = window.WindowState == WindowState.Minimized;
                bool isMaximized = window.WindowState == WindowState.Maximized;
                if (isMinimized)
                    return previous != null ? previous.Clone() : null;

                ScreenWorkAreaRect host = GetHostMonitorWorkAreaDip(window);
                double winScaleX;
                double winScaleY;
                GetWindowDpiScale(window, host.DpiScaleX, host.DpiScaleY, out winScaleX, out winScaleY);

                Rect rb = window.RestoreBounds;
                double rLeft = rb.IsEmpty ? double.NaN : rb.Left;
                double rTop = rb.IsEmpty ? double.NaN : rb.Top;
                double rWidth = rb.IsEmpty ? double.NaN : rb.Width;
                double rHeight = rb.IsEmpty ? double.NaN : rb.Height;

                double aWidth = window.ActualWidth > 10.0 ? window.ActualWidth : window.Width;
                double aHeight = window.ActualHeight > 10.0 ? window.ActualHeight : window.Height;
                double aLeft = window.Left;
                double aTop = window.Top;

                // When normal on a mixed-DPI monitor, prefer exact GetWindowRect / hostDpi so Left/Top
                // match the exact virtual-desktop physical pixels upon restore.
                if (!isMaximized)
                {
                    IntPtr hwnd = new WindowInteropHelper(window).Handle;
                    WIN32_RECT wr;
                    if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out wr) && (wr.Right - wr.Left) > 50 && (wr.Bottom - wr.Top) > 50)
                    {
                        aLeft = wr.Left / winScaleX;
                        aTop = wr.Top / winScaleY;
                        aWidth = (wr.Right - wr.Left) / winScaleX;
                        aHeight = (wr.Bottom - wr.Top) / winScaleY;
                        rLeft = aLeft;
                        rTop = aTop;
                        rWidth = aWidth;
                        rHeight = aHeight;
                    }
                }

                WindowBoundsState captured = WindowGeometryHelper.CaptureBounds(
                    false,
                    isMaximized,
                    rLeft, rTop, rWidth, rHeight,
                    aLeft, aTop, aWidth, aHeight,
                    previous);
                if (captured != null)
                {
                    captured.SavedDpiScaleX = Math.Round(winScaleX, 4);
                    captured.SavedDpiScaleY = Math.Round(winScaleY, 4);
                }
                return captured;
            }
            catch
            {
                return previous != null ? previous.Clone() : null;
            }
        }

        [ComImport]
        [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogClass { }

        [ComImport]
        [Guid("d57c7288-d4ad-4768-be02-9d969532d960")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise(IntPtr pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
            void AddPlace(IShellItem psi, int fdap);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr pFilter);
            void GetResults(out IShellItemArray ppenum);
            void GetSelectedItems(out IShellItemArray ppsai);
        }

        [ComImport]
        [Guid("b63ea76d-1f85-456f-a19c-48159efa858b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemArray
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppvOut);
            void GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
            void GetPropertyDescriptionList(IntPtr keyType, ref Guid riid, out IntPtr ppv);
            void GetAttributes(int dwAttribFlags, uint sfgaoMask, out uint psfgaoAttribs);
            void GetCount(out uint pdwNumItems);
            void GetItemAt(uint dwIndex, out IShellItem ppsi);
            void EnumItems(out IntPtr ppenumShellItems);
        }

        [ComImport]
        [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }
    }

    /// <summary>
    /// Generation-token state machine for the full-window file-drop overlay.
    /// Prevents child-to-child DragLeave/DragEnter flicker while guaranteeing dismissal on Esc cancel,
    /// caption-bar exit, fast pointer exit, drop, deactivation, or lost OLE DragLeave watchdog ticks.
    /// </summary>
    public sealed class DropOverlayStateController
    {
        private int _generation;
        private bool _isVisible;

        public bool IsVisible { get { return _isVisible; } }
        public int Generation { get { return _generation; } }

        public bool OnDragActive(bool allowDrop)
        {
            _generation++;
            _isVisible = allowDrop;
            return _isVisible;
        }

        public int BeginDeferredDragLeave()
        {
            return _generation;
        }

        public bool CompleteDeferredDragLeave(int leaveGeneration)
        {
            if (!_isVisible || _generation != leaveGeneration)
                return false;
            _generation++;
            _isVisible = false;
            return true;
        }

        public bool OnDropOrCancel()
        {
            bool wasVisible = _isVisible;
            _generation++;
            _isVisible = false;
            return wasVisible;
        }

        public bool ShouldWatchdogHide(bool anyMouseButtonDown, bool escapeKeyDown, bool cursorInsideWindow)
        {
            if (!_isVisible)
                return false;
            return !anyMouseButtonDown || escapeKeyDown || !cursorInsideWindow;
        }
    }
}
