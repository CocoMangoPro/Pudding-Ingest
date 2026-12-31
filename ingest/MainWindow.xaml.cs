using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using PuddingIngest.Core;
using IOPath = System.IO.Path;

namespace PuddingIngest
{
    public partial class MainWindow : Window
    {
        private IngestSettings _settings;
        private List<DriveSourceInfo> _drives = new List<DriveSourceInfo>();
        private string _driveSignature = "";
        private string _activeSourceDir = "";
        private List<IngestSourceEntry> _activeSources = new List<IngestSourceEntry>();
        private Dictionary<string, List<MediaItem>> _perSourceItems = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
        private string _activeSourceFilter = "";
        private string _activeScopeDimension = "source";
        private bool _userChoseScopeDimension = false;
        private DateTime _sourcePickerPopupClosedUtc = DateTime.MinValue;
        private List<string> _pendingSourcePickerPaths = new List<string>();
        private bool _sourcePickerDirty = false;
        private bool _isSyncingSourcePathBox = false;
        private bool _sourcePathBoxUserEdited = false;
        private string _lastSyncedSourcePathDisplayText = "";
        private bool _isStartupCardPrompt = false;
        private string _activeProjectMainDir = "";
        private string _activeSecondaryMainDir = "";
        private string _lastReportPath = "";

        private List<MediaItem> _allItems = new List<MediaItem>();
        private List<MediaItem> _filteredItems = new List<MediaItem>();
        private Dictionary<string, List<MediaItem>> _pairedGroupIndex = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
        private MediaItem _focusedInspectorItem;
        private MediaItem _selectionAnchorItem;
        private bool _selectionAnchorTargetState = true;
        private int _inspectorDataVersion = 0;
        private int _largeGridBoundVersion = -1;
        private int _smallGridBoundVersion = -1;
        private int _listViewBoundVersion = -1;
        private int _allItemsVersion = 0;
        private List<MediaItem> _sortedAllItems = new List<MediaItem>();
        private int _sortedAllItemsVersion = -1;
        private string _sortedAllItemsMode = "";
        private string _lastSubFilterGroupKey = null;
        private System.Windows.Threading.DispatcherTimer _searchDebounceTimer;
        private bool _hasDriveBaseline = false;
        private int _isRefreshingDrivesFlag = 0;
        private List<DriveSourceInfo> _pendingPromptedDrives = new List<DriveSourceInfo>();
        private readonly HashSet<string> _dismissedNewDrivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, CategoryStats> _stats = new Dictionary<string, CategoryStats>(StringComparer.Ordinal);
        private Dictionary<string, Border> _categoryCardBorders = new Dictionary<string, Border>(StringComparer.Ordinal);
        private string _activeCategory = MediaCategories.NEF;
        private readonly SubFilterState _subFilterState = new SubFilterState();
        private string _activeCameraFilter = "";
        private string _activeOrientationFilter = "";
        private List<CameraModelSummary> _detectedCameras = new List<CameraModelSummary>();
        private List<string> _lastCopiedVideoRawPaths = new List<string>();
        private List<string> _lastCopiedPixelShiftPaths = new List<string>();
        private List<MediaItem> _lastFailedItems = new List<MediaItem>();
        private string _lastIngestProjectDir = "";
        private string _lastIngestSecondaryDir = "";
        private string _lastIngestMode = "copy";
        private List<MediaItem> _historyNewItems = new List<MediaItem>();
        private DateTime? _lastScanEarliestDate;
        private NonNikonDetectionSummary _lastNonNikonSummary;
        private bool _nonNikonBannerDismissed = false;
        private PreflightCheckReport _latestPreflightReport = new PreflightCheckReport();
        private string _smokePrimaryFsOverride = null;
        private int _logLineCount = 0;
        private const int MaxLogLines = 1500;
        private const int TrimLogLinesTo = 1100;

        private bool _isLoadingUi = true;
        private bool _userEditedDate = false;
        private bool _isScanning = false;
        private bool _isSilentRescan = false;
        private bool _scanSpinnerActive = false;
        private bool _scanIndeterminateActive = false;
        private bool _isCopying = false;
        private bool _isStartingIngest = false;
        private bool _pendingCloseAfterCopy = false;
        private int _lastScanErrorCount = 0;
        private readonly Dictionary<string, uint> _driveSerialByRoot =
            new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        private bool _isSmokeMode = false;
        private bool _isExplicitExit = false;
        private bool _isClosingApp = false;
        private bool _isUninstallCleanupExit = false;
        private HistoryWindow _openHistoryWindow;
        private RenamerWindow _openRenamerWindow;
        private FileDetailWindow _openDetailWindow;
        private UninstallAssistantWindow _openUninstallWindow;
        private Window _activeConfirmWindow;
        private bool _trayBalloonShown = false;
        private DateTime _appearancePopupClosedUtc = DateTime.MinValue;
        private DateTime _settingsPopupClosedUtc = DateTime.MinValue;
        private DateTime _toolboxPopupClosedUtc = DateTime.MinValue;
        private DateTime _inspectorFilterPopupClosedUtc = DateTime.MinValue;
        private DateTime _inspectorSortPopupClosedUtc = DateTime.MinValue;
        private string _activeSortMode = "name_asc";
        private DateTime _ejectPickerClosedUtc = DateTime.MinValue;
        private DateTime _recentDirsPopupClosedUtc = DateTime.MinValue;
        private DateTime _dateStylePopupClosedUtc = DateTime.MinValue;
        private bool _recentPopupIsSecondary = false;
        private DateTime _lastTrayUpdateUtc = DateTime.MinValue;
        private System.Windows.Threading.DispatcherTimer _toastTimer;
        private readonly DropOverlayStateController _dropOverlayState = new DropOverlayStateController();
        private System.Windows.Threading.DispatcherTimer _dragOverlayWatchdog;
        private bool _isEjecting = false;
        private readonly Dictionary<string, CardEjectStatusInfo> _sessionCardArchiveStatuses =
            new Dictionary<string, CardEjectStatusInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CardHistoryMatch> _loadedCardHistoryMatches =
            new Dictionary<string, CardHistoryMatch>(StringComparer.OrdinalIgnoreCase);

        private readonly object _progressSnapLock = new object();
        private CopyProgressSnapshot _pendingProgressSnap;
        private System.Windows.Threading.DispatcherTimer _progressUiTimer;
        private double _smoothedSpeedBps = 0.0;
        private double _smoothedEtaSec = -1.0;
        private string _lastDisplayedRatePhase = "";
        private DateTime _lastRateDisplayUtc = DateTime.MinValue;
        private string _lastRawPhase = "";
        private string _lastPhaseFileName = "";
        private DateTime _phaseEnteredUtc = DateTime.MinValue;
        private bool _isActiveDualDiskCopy = false;
        private bool _hasCompletedIngestOnCurrentSource = false;
        private SessionArchiveSnapshot _lastSessionArchiveSnapshot;
        private DateTime _lastActivatedRefreshUtc = DateTime.MinValue;
        private int _isLiveRefreshingTargetFlag = 0;
        private string _lastLiveTargetDir = "";
        private long _lastLiveTargetFreeBytes = long.MinValue;
        private string _lastLiveSecondaryDir = "";
        private long _lastLiveSecondaryFreeBytes = long.MinValue;
        private int _lastLiveExistingCount = -1;
        private bool _lastLiveExistingCapped = false;
        private TargetWriteProbeResult _livePrimaryWriteProbe;
        private TargetWriteProbeResult _liveSecondaryWriteProbe;
        private string _livePrimaryWriteProbeKey = "";
        private string _liveSecondaryWriteProbeKey = "";
        private int _targetWriteProbeGen = 0;
        private System.Windows.Threading.DispatcherTimer _targetWriteProbeDebounceTimer;

        private CancellationTokenSource _scanCts;
        private CancellationTokenSource _copyCts;
        private CancellationTokenSource _verifyTargetCts;
        private CancellationTokenSource _ipcCts;
        private CancellationTokenSource _thumbCts;
        private bool _isVerifyingTarget = false;
        private TargetVerifySummary _lastTargetVerifySummary;
        private string _lastVerifiedTargetDir = "";
        private bool _lastVerifyWasCustomDir = false;
        private bool _lastVerifyWasForcedAllVisible = false;
        private bool _verifySelectionNeedsRefresh = false;
        private string _activeVerifyStateFilter = "all";
        private DuplicateFilePolicy _activeDuplicatePolicy = DuplicateFilePolicy.SkipIdenticalRenameConflict;
        private readonly object _thumbLock = new object();
        private readonly ThumbnailLaneScheduler _fastLaneScheduler = new ThumbnailLaneScheduler(72, false);
        private readonly ThumbnailLaneScheduler _shellLaneScheduler = new ThumbnailLaneScheduler(48, true);
        private readonly ThumbnailQualityTier _hardwareThumbBaseline = IngestThumbnailService.DetectCurrentMachineBaselineQualityTier();
        private bool _hasShownManualHighSlowToast = false;
        private int _thumbGeneration = 0;
        private System.Windows.Threading.DispatcherTimer _thumbViewportRefreshTimer;
        private volatile bool _isInteractiveResizing = false;
        private long _resizeCooldownUntilTicks = 0;
        private System.Windows.Threading.DispatcherTimer _resizeSettleTimer;
        private double _pendingListAvailWidth = -1.0;
        private System.Windows.Threading.DispatcherTimer _driveTimer;

        private const int WM_SETTINGCHANGE = 0x001A;
        private const int WM_ENTERSIZEMOVE = 0x0231;
        private const int WM_EXITSIZEMOVE = 0x0232;
        private const int WM_DEVICECHANGE = 0x0219;
        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;

        private System.Windows.Forms.NotifyIcon _trayIcon;
        private System.Drawing.Icon _generatedTrayIcon;
        private bool _usingBrandTrayIcon = false;
        private System.Windows.Forms.ToolStripMenuItem _trayStatusItem;

        public MainWindow()
        {
            InitializeComponent();
            InitializeInspectorPanels();
            _settings = SettingsStore.Load();
            _isSmokeMode = IsSmokeRenderInvocation(Environment.GetCommandLineArgs());
            if (!_isSmokeMode)
                Win11Backdrop.ApplyInitialOrSavedWindowBounds(this, _settings != null ? _settings.MainWindowBounds : null, null);

            foreach (string cat in MediaCategories.All)
                _stats[cat] = new CategoryStats(cat);

            SourceInitialized += delegate
            {
                if (!string.Equals(_settings.ThemeBackgroundId, "custom", StringComparison.OrdinalIgnoreCase))
                    _settings.DarkTheme = IngestSettings.ResolveEffectiveDarkTheme(_settings.ThemeMode, Win11Backdrop.IsSystemDarkTheme());
                ResolvedSurfacePalette surf = ThemeCatalog.ResolveSurfacePalette(
                    _settings.DarkTheme, _settings.ThemeBackgroundId, _settings.CustomBackgroundHex);
                Color? winFallback = null;
                try { winFallback = (Color)ColorConverter.ConvertFromString(surf.WindowBgHex); } catch { }
                Win11Backdrop.ApplyWin11Theme(this, surf.EffectiveDark, surf.BackdropKind, winFallback);

                System.Windows.Interop.HwndSource hwndSrc =
                    System.Windows.Interop.HwndSource.FromVisual(this) as System.Windows.Interop.HwndSource;
                if (hwndSrc != null)
                    hwndSrc.AddHook(WndProcHook);
            };
            Loaded += MainWindow_Loaded;
            Activated += MainWindow_Activated;
            Deactivated += delegate { HideDropOverlay(); };
            PreviewMouseMove += delegate { if (_dropOverlayState.IsVisible) HideDropOverlay(); };
            PreviewMouseDown += delegate { if (_dropOverlayState.IsVisible) HideDropOverlay(); };
            PreviewMouseLeftButtonDown += MainWindow_PreviewMouseLeftButtonDown;
            PreviewMouseUp += delegate { if (_dropOverlayState.IsVisible) HideDropOverlay(); };
            PreviewKeyDown += MainWindow_PreviewKeyDown;
            AttachMainPopupEscapeHandlers();
        }

        private static bool IsSmokeRenderInvocation(string[] cmdArgs)
        {
            return App.IsSmokeRenderInvocation(cmdArgs, 1);
        }

        private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_ENTERSIZEMOVE)
            {
                _isInteractiveResizing = true;
            }
            else if (msg == WM_EXITSIZEMOVE)
            {
                _isInteractiveResizing = false;
                ScheduleResizeSettle();
            }
            else if (msg == WM_SETTINGCHANGE && !_isSmokeMode && !_isClosingApp)
            {
                bool isThemeChange = (lParam == IntPtr.Zero);
                if (!isThemeChange)
                {
                    try
                    {
                        string area = System.Runtime.InteropServices.Marshal.PtrToStringUni(lParam);
                        if (string.Equals(area, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase))
                            isThemeChange = true;
                    }
                    catch { }
                }
                if (isThemeChange)
                    ScheduleSystemThemeSync();
            }
            else if (msg == WM_DEVICECHANGE)
            {
                long evt = wParam.ToInt64();
                if ((evt == DBT_DEVICEARRIVAL || evt == DBT_DEVICEREMOVECOMPLETE) &&
                    !_isCopying && !_isStartingIngest && !_isSmokeMode && !_isClosingApp)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        RefreshDrivesListAsync(false);
                        RefreshTargetPreviewLiveAsync(true);
                    }));
                }
            }
            return IntPtr.Zero;
        }

        private bool IsResizePaused()
        {
            return _isInteractiveResizing || (DateTime.UtcNow.Ticks < Interlocked.Read(ref _resizeCooldownUntilTicks));
        }

        private void BeginResizeCooldown(int milliseconds)
        {
            long targetTicks = DateTime.UtcNow.AddMilliseconds(milliseconds).Ticks;
            Interlocked.Exchange(ref _resizeCooldownUntilTicks, targetTicks);
            ScheduleResizeSettle();
        }

        private void ScheduleResizeSettle()
        {
            if (_isClosingApp) return;
            if (_resizeSettleTimer == null)
            {
                _resizeSettleTimer = new System.Windows.Threading.DispatcherTimer();
                _resizeSettleTimer.Interval = TimeSpan.FromMilliseconds(130);
                _resizeSettleTimer.Tick += ResizeSettleTimer_Tick;
            }
            _resizeSettleTimer.Stop();
            _resizeSettleTimer.Start();
        }

        private void ResizeSettleTimer_Tick(object sender, EventArgs e)
        {
            if (_resizeSettleTimer != null)
                _resizeSettleTimer.Stop();
            if (_isClosingApp || _isInteractiveResizing) return;

            Interlocked.Exchange(ref _resizeCooldownUntilTicks, 0);

            if (!IsGridViewActive())
            {
                double availW = _pendingListAvailWidth;
                if (InspectorListView != null && InspectorListView.IsVisible && InspectorListView.ActualWidth > 100.0)
                    availW = InspectorListView.ActualWidth;
                if (availW > 100.0)
                    ApplyListColumnWidthsImmediate(availW, false);
            }

            RefreshVisibleThumbnailsAfterResize();
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            SubscribeDisplaySettingsEvents();
            string[] cmdArgs = Environment.GetCommandLineArgs();
            string smokeRenderOut = null;
            string smokeAppearanceOut = null;
            string smokePopupOut = null;
            bool smokeLight = false;
            bool smokeDark = false;
            bool smokeThemeSystem = false;
            string smokeAccent = null;
            string smokeCustomAccent = null;
            string smokeBg = null;
            string smokeCustomBg = null;
            double? smokeScale = null;
            double? smokeWidth = null;
            double? smokeHeight = null;
            string smokeViewMode = null;
            string smokeCategory = null;
            bool smokeLog = false;
            bool smokeScrollLeft = false;
            int smokeFocusIdx = -1;
            int smokeUncheckIdx = -1;
            int smokePureHoverIdx = -1;
            string smokeTargetDir = null;
            string smokeFsOverride = null;
            string smokeCutDialogOut = null;
            string smokeDupDialogOut = null;
            string smokeToolboxOut = null;
            string smokeHistoryOut = null;
            string smokeHistoryHeatmapOut = null;
            string smokeAuditOut = null;
            string smokeUninstallOut = null;
            string smokeRenamerOut = null;
            string smokeEjectPickerOut = null;
            string smokeDetailOut = null;
            string smokeRecentOut = null;
            string smokeFilterOut = null;
            bool smokeCompletionEject = false;
            bool smokeRunning = false;
            bool smokeVerifyLive = false;
            bool smokeSplitDate = false;
            bool smokeDropOverlay = false;
            string initialScanDir = null;

            for (int i = 1; i < cmdArgs.Length; i++)
            {
                if (string.Equals(cmdArgs[i], "--smoke-render", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                    smokeRenderOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-appearance-out" && i + 1 < cmdArgs.Length)
                    smokeAppearanceOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-popup-out" && i + 1 < cmdArgs.Length)
                    smokePopupOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-light")
                    smokeLight = true;
                else if (cmdArgs[i] == "--smoke-dark")
                    smokeDark = true;
                else if (cmdArgs[i] == "--smoke-theme-system")
                    smokeThemeSystem = true;
                else if (cmdArgs[i] == "--smoke-accent" && i + 1 < cmdArgs.Length)
                    smokeAccent = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-custom-accent" && i + 1 < cmdArgs.Length)
                    smokeCustomAccent = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-bg" && i + 1 < cmdArgs.Length)
                    smokeBg = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-custom-bg" && i + 1 < cmdArgs.Length)
                    smokeCustomBg = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-scale" && i + 1 < cmdArgs.Length)
                {
                    double sc;
                    if (double.TryParse(cmdArgs[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out sc))
                        smokeScale = sc;
                }
                else if (cmdArgs[i] == "--smoke-width" && i + 1 < cmdArgs.Length)
                {
                    double sw;
                    if (double.TryParse(cmdArgs[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out sw))
                        smokeWidth = sw;
                }
                else if (cmdArgs[i] == "--smoke-height" && i + 1 < cmdArgs.Length)
                {
                    double sh;
                    if (double.TryParse(cmdArgs[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out sh))
                        smokeHeight = sh;
                }
                else if (cmdArgs[i] == "--smoke-view" && i + 1 < cmdArgs.Length)
                    smokeViewMode = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-aspect" && i + 1 < cmdArgs.Length)
                    _settings.ThumbnailAspectRatio = IngestSettings.NormalizeThumbnailAspectRatio(cmdArgs[++i]);
                else if (cmdArgs[i] == "--smoke-fit" && i + 1 < cmdArgs.Length)
                    _settings.ThumbnailFitMode = IngestSettings.NormalizeThumbnailFitMode(cmdArgs[++i]);
                else if (cmdArgs[i] == "--smoke-pure-image")
                    _settings.PureImageGridMode = true;
                else if (cmdArgs[i] == "--smoke-pure-hover-idx" && i + 1 < cmdArgs.Length)
                {
                    int phi;
                    if (int.TryParse(cmdArgs[++i], out phi)) smokePureHoverIdx = phi;
                }
                else if (cmdArgs[i] == "--smoke-category" && i + 1 < cmdArgs.Length)
                    smokeCategory = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-log")
                    smokeLog = true;
                else if (cmdArgs[i] == "--smoke-scroll-left")
                    smokeScrollLeft = true;
                else if (cmdArgs[i] == "--smoke-focus-idx" && i + 1 < cmdArgs.Length)
                {
                    int fi;
                    if (int.TryParse(cmdArgs[++i], out fi)) smokeFocusIdx = fi;
                }
                else if (cmdArgs[i] == "--smoke-uncheck-idx" && i + 1 < cmdArgs.Length)
                {
                    int ui;
                    if (int.TryParse(cmdArgs[++i], out ui)) smokeUncheckIdx = ui;
                }
                else if (cmdArgs[i] == "--smoke-target" && i + 1 < cmdArgs.Length)
                    smokeTargetDir = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-fs" && i + 1 < cmdArgs.Length)
                    smokeFsOverride = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-cut-dialog" && i + 1 < cmdArgs.Length)
                    smokeCutDialogOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-dup-dialog" && i + 1 < cmdArgs.Length)
                    smokeDupDialogOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-toolbox-out" && i + 1 < cmdArgs.Length)
                    smokeToolboxOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-history-out" && i + 1 < cmdArgs.Length)
                    smokeHistoryOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-history-heatmap-out" && i + 1 < cmdArgs.Length)
                    smokeHistoryHeatmapOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-audit-out" && i + 1 < cmdArgs.Length)
                    smokeAuditOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-uninstall-out" && i + 1 < cmdArgs.Length)
                    smokeUninstallOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-renamer-out" && i + 1 < cmdArgs.Length)
                    smokeRenamerOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-eject-picker-out" && i + 1 < cmdArgs.Length)
                    smokeEjectPickerOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-detail-out" && i + 1 < cmdArgs.Length)
                    smokeDetailOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-recent-out" && i + 1 < cmdArgs.Length)
                    smokeRecentOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-filter-out" && i + 1 < cmdArgs.Length)
                    smokeFilterOut = cmdArgs[++i];
                else if (cmdArgs[i] == "--smoke-completion-eject")
                    smokeCompletionEject = true;
                else if (cmdArgs[i] == "--smoke-running")
                    smokeRunning = true;
                else if (cmdArgs[i] == "--smoke-verify-live")
                    smokeVerifyLive = true;
                else if (cmdArgs[i] == "--smoke-split-date")
                    smokeSplitDate = true;
                else if (cmdArgs[i] == "--smoke-drop-overlay")
                    smokeDropOverlay = true;
                else if (Directory.Exists(cmdArgs[i]))
                {
                    initialScanDir = cmdArgs[i];
                }
            }

            _isSmokeMode = !string.IsNullOrEmpty(smokeRenderOut);
            if (_isSmokeMode)
            {
                if (smokeThemeSystem)
                {
                    _settings.ThemeMode = "system";
                    _settings.DarkTheme = Win11Backdrop.IsSystemDarkTheme();
                }
                else if (smokeLight)
                {
                    _settings.ThemeMode = "light";
                    _settings.DarkTheme = false;
                }
                else if (smokeDark)
                {
                    _settings.ThemeMode = "dark";
                    _settings.DarkTheme = true;
                }
                if (!string.IsNullOrEmpty(smokeAccent))
                    _settings.ThemeAccentId = IngestSettings.NormalizeThemeAccentId(smokeAccent);
                if (!string.IsNullOrEmpty(smokeCustomAccent))
                {
                    _settings.CustomAccentHex = IngestSettings.NormalizeCustomAccentHex(smokeCustomAccent);
                    _settings.ThemeAccentId = "custom";
                }
                if (!string.IsNullOrEmpty(smokeBg))
                    _settings.ThemeBackgroundId = IngestSettings.NormalizeThemeBackgroundId(smokeBg);
                if (!string.IsNullOrEmpty(smokeCustomBg))
                {
                    _settings.CustomBackgroundHex = IngestSettings.NormalizeCustomBackgroundHex(smokeCustomBg);
                    _settings.ThemeBackgroundId = "custom";
                    _settings.DarkTheme = ThemeCatalog.IsColorDark(_settings.CustomBackgroundHex);
                    _settings.ThemeMode = _settings.DarkTheme ? "dark" : "light";
                }
                if (smokeScale.HasValue)
                    _settings.UiFontScale = IngestSettings.NormalizeFontScale(smokeScale.Value);
                if (!string.IsNullOrEmpty(smokeViewMode))
                    _settings.InspectorViewMode = IngestSettings.NormalizeViewMode(smokeViewMode);
                if (string.Equals(smokeCategory, "all", StringComparison.OrdinalIgnoreCase))
                    _activeCategory = MediaCategories.AllScope;
                _settings.ShowLogPanel = smokeLog;

                if (smokeWidth.HasValue && smokeWidth.Value >= MinWidth)
                    Width = smokeWidth.Value;
                if (smokeHeight.HasValue && smokeHeight.Value >= MinHeight)
                    Height = smokeHeight.Value;
                if (!string.IsNullOrEmpty(smokeTargetDir))
                    _settings.TargetRootDir = smokeTargetDir;
                if (!string.IsNullOrEmpty(smokeFsOverride))
                    _smokePrimaryFsOverride = smokeFsOverride;
                if (smokeSplitDate)
                    _settings.SplitByShootDate = true;
                if (!string.IsNullOrEmpty(smokeRecentOut) || smokeCompletionEject)
                {
                    _settings.FavoriteTargetRootDirs = new List<string>
                    {
                        @"D:\Footage",
                        @"\\192.168.1.20\NAS_Footage\RAW"
                    };
                    _settings.RecentTargetRootDirs = new List<string>
                    {
                        string.IsNullOrEmpty(_settings.TargetRootDir) ? @"D:\Footage\2026_Commercial" : _settings.TargetRootDir,
                        @"E:\Client_Backup\Nikon_Z8",
                        @"F:\RAID_Archive\Studio",
                        @"\\192.168.1.20\NAS_Footage\RAW"
                    };
                    if (string.IsNullOrEmpty(_settings.TargetRootDir))
                        _settings.TargetRootDir = _settings.RecentTargetRootDirs[0];
                }
            }

            UpdateWindowChromeForState();
            UpdateResponsiveLayout();
            BuildAppearanceSwatches();
            LoadSettingsIntoUi();
            ApplyAppearance();
            RefreshTranscoderLocatorStatus();
            RefreshHistoryButtonTooltip();
            RefreshDrivesList(true);

            if (!_isSmokeMode)
            {
                InitializeTrayIcon();
                StartIpcServer();
                _driveTimer = new System.Windows.Threading.DispatcherTimer();
                _driveTimer.Interval = TimeSpan.FromSeconds(3);
                _driveTimer.Tick += delegate
                {
                    if (!_isCopying && !_isStartingIngest && (IsVisible || (_settings != null && _settings.PromptOnNewCardInserted)))
                        RefreshDrivesListAsync(false);
                    if (IsVisible && !_isCopying && !_isScanning && !_isVerifyingTarget && !_isStartingIngest && !_isClosingApp)
                        RefreshTargetPreviewLiveAsync(false);
                };
                _driveTimer.Start();
            }

            if (!string.IsNullOrEmpty(initialScanDir))
            {
                SetActiveSourceAndScan(initialScanDir);
            }
            else if (!_isSmokeMode && _drives.Count > 0)
            {
                // Do not auto-scan connected cards on startup; only display a non-intrusive prompt.
                ShowStartupDetectedCardsPrompt(_drives);
            }

            UpdateTargetPreviews();
            RebuildCategoryCards();
            RebuildSubFilterPills();
            UpdateSelectionSummaries();
            UpdateSourceBarDisplay();
            UpdateRescanButtonState();
            UpdateInspectorFilterButtonVisual();
            UpdateInspectorEmptyState();
            UpdateStartIngestAvailability();
            UpdateResponsiveLayout();

            if (_isSmokeMode)
            {
                if (!string.IsNullOrEmpty(smokeAppearanceOut) && AppearancePopup != null)
                {
                    SyncAppearancePopupState();
                    UpdateAppearancePopupOffset();
                    AppearancePopup.IsOpen = true;
                }
                else if (!string.IsNullOrEmpty(smokePopupOut) && SettingsPopup != null)
                {
                    SyncSettingsPopupState();
                    UpdateSettingsPopupOffset();
                    SettingsPopup.IsOpen = true;
                    RefreshThumbCacheStatsAsync();
                }
                else if (!string.IsNullOrEmpty(smokeToolboxOut) && ToolboxPopup != null)
                {
                    RefreshToolboxPopupState();
                    UpdateToolboxPopupOffset();
                    ToolboxPopup.IsOpen = true;
                }
                if (smokeDropOverlay && DropOverlayBorder != null)
                    DropOverlayBorder.Visibility = Visibility.Visible;

                Task.Delay(1400).ContinueWith(delegate
                {
                    Dispatcher.Invoke(new Action(delegate
                    {
                        try
                        {
                            if (smokeUncheckIdx >= 0 && _filteredItems != null && smokeUncheckIdx < _filteredItems.Count)
                            {
                                _filteredItems[smokeUncheckIdx].IsSelected = false;
                                RecomputeStatsFromItems();
                            }
                            if (smokeFocusIdx >= 0 && _filteredItems != null && smokeFocusIdx < _filteredItems.Count)
                            {
                                SetFocusedInspectorItem(_filteredItems[smokeFocusIdx], false);
                            }
                            VirtualizingTilePanel activePanelForSmoke = GetActiveTilePanel();
                            if (smokePureHoverIdx >= 0 && activePanelForSmoke != null && _filteredItems != null && smokePureHoverIdx < _filteredItems.Count)
                            {
                                ThumbTileCard card = activePanelForSmoke.GetRealizedContainerAt(smokePureHoverIdx) as ThumbTileCard;
                                if (card != null) card.SetSmokeHover(true);
                            }
                            if (smokeScrollLeft && LeftScrollViewer != null)
                                LeftScrollViewer.ScrollToEnd();
                            if (smokeCompletionEject)
                            {
                                StyleCompletionBanner(false);
                                if (CompletionBannerText != null)
                                    CompletionBannerText.Text = "归档校验完成：写入 48 · 跳过 0 · 异常 0 · 耗时 18.4s · 均速 1.15 GB/s";
                                if (OverallProgressBar != null)
                                    OverallProgressBar.Value = 100.0;
                                if (ProgressHeadlineText != null)
                                    ProgressHeadlineText.Text = "校验全部通过";
                                if (ProgressSpeedText != null)
                                {
                                    ProgressSpeedText.Text = "1.15 GB/s";
                                    ProgressSpeedText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                                }
                                if (ProgressEtaText != null)
                                    ProgressEtaText.Text = "用时 18s";
                                if (ProgressPercentText != null)
                                {
                                    ProgressPercentText.Text = "100%";
                                    ProgressPercentText.Visibility = Visibility.Visible;
                                    ProgressPercentText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                                }
                                if (ProgressMetricsPanel != null)
                                    ProgressMetricsPanel.Visibility = Visibility.Collapsed;
                                if (CurrentFileInlinePanel != null)
                                    CurrentFileInlinePanel.Visibility = Visibility.Collapsed;
                                if (CurrentFileProgressText != null)
                                    CurrentFileProgressText.Text = "全部文件 SHA-256 校验通过";
                                if (ProgressStatsRatioText != null)
                                    ProgressStatsRatioText.Text = "";
                                _lastProgressVolumeSummary = "";
                                UpdateProgressStripToolTip();
                                if (StartIngestBtn != null && StartIngestBtnLabel != null)
                                {
                                    StartIngestBtn.IsEnabled = true;
                                    StartIngestBtn.Style = TryFindResource("FluentSuccessButtonStyle") as Style;
                                    if (StartIngestBtnIcon != null) StartIngestBtnIcon.Text = "\uE73E";
                                    StartIngestBtnLabel.Text = "归档完成";
                                }
                                if (BannerEjectSourceLabel != null)
                                    BannerEjectSourceLabel.Text = "弹出源卡 (E:)";
                                if (BannerEjectSourceBtn != null)
                                {
                                    BannerEjectSourceBtn.Visibility = Visibility.Visible;
                                    BannerEjectSourceBtn.IsEnabled = true;
                                }
                                if (BannerTranscodeLabel != null)
                                    BannerTranscodeLabel.Text = "ProRes 转码 (4)";
                                if (BannerTranscodeBtn != null)
                                    BannerTranscodeBtn.Visibility = Visibility.Visible;
                                if (CompletionActionBanner != null)
                                    CompletionActionBanner.Visibility = Visibility.Visible;
                            }
                            if (smokeRunning)
                            {
                                SetRunningState(true);
                                if (CompletionActionBanner != null)
                                    CompletionActionBanner.Visibility = Visibility.Collapsed;
                                if (StatusDot != null)
                                    StatusDot.Fill = TryFindResource("AccentBrush") as Brush ?? Brushes.Gold;
                                if (OverallProgressBar != null)
                                    OverallProgressBar.Value = 64.2;
                                if (ProgressHeadlineText != null)
                                    ProgressHeadlineText.Text = "归档校验中";
                                if (ProgressSpeedText != null)
                                {
                                    ProgressSpeedText.Text = "486.5 MB/s";
                                    ProgressSpeedText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                                }
                                if (ProgressEtaText != null)
                                    ProgressEtaText.Text = "剩余 12s";
                                if (ProgressStatsRatioText != null)
                                    ProgressStatsRatioText.Text = "12/48";
                                if (ProgressMetricsPanel != null)
                                    ProgressMetricsPanel.Visibility = Visibility.Visible;
                                if (CurrentFileProgressText != null)
                                    CurrentFileProgressText.Text = "ZZR_4124.NEF";
                                if (CurrentFileInlinePanel != null)
                                    CurrentFileInlinePanel.Visibility = Visibility.Visible;
                                if (ProgressPercentText != null)
                                {
                                    ProgressPercentText.Text = "64.2%";
                                    ProgressPercentText.Visibility = Visibility.Visible;
                                    ProgressPercentText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                                }
                                _lastProgressVolumeSummary = "13.58 GB / 21.16 GB";
                                UpdateFooterMetricsSeparators();
                                UpdateProgressStripToolTip();
                                if (StartIngestBtn != null)
                                    StartIngestBtn.IsEnabled = false;
                            }
                            if (smokeVerifyLive && TargetVerifyBanner != null)
                            {
                                TargetVerifyBanner.SetResourceReference(Border.BackgroundProperty, "InfoBgBrush");
                                TargetVerifyBanner.SetResourceReference(Border.BorderBrushProperty, "AccentSoftBorderBrush");
                                TargetVerifyBanner.Visibility = Visibility.Visible;
                                if (TargetVerifySummaryText != null)
                                    TargetVerifySummaryText.Text = "正在深度 SHA-256 校验（361/482）· 已拷 361 · 未拷 0";
                                if (TargetVerifyLiveStatsText != null && TargetVerifyLiveStatsBadge != null)
                                {
                                    TargetVerifyLiveStatsText.Text = "74.9% · 486.5 MB/s · 剩 0:18";
                                    TargetVerifyLiveStatsBadge.Visibility = Visibility.Visible;
                                }
                                if (TargetVerifyCurrentFileText != null)
                                {
                                    TargetVerifyCurrentFileText.Text = "DSC_4032.NEV";
                                    TargetVerifyCurrentFileText.Visibility = Visibility.Visible;
                                }
                                if (TargetVerifyProgressBar != null)
                                {
                                    TargetVerifyProgressBar.Value = 74.9;
                                    TargetVerifyProgressBar.Visibility = Visibility.Visible;
                                }
                                if (VerifyCancelBtn != null) VerifyCancelBtn.Visibility = Visibility.Visible;
                                if (TargetVerifyFilterPanel != null) TargetVerifyFilterPanel.Visibility = Visibility.Collapsed;
                            }
                            UpdateLayout();
                            int rw = (int)Math.Max(1, RootGrid.ActualWidth);
                            int rh = (int)Math.Max(1, RootGrid.ActualHeight);
                            System.Windows.Media.Imaging.RenderTargetBitmap rtb =
                                new System.Windows.Media.Imaging.RenderTargetBitmap(
                                    rw, rh, 96, 96, PixelFormats.Pbgra32);
                            DrawingVisual backdropVis = new DrawingVisual();
                            ResolvedSurfacePalette surf = ThemeCatalog.ResolveSurfacePalette(
                                _settings.DarkTheme, _settings.ThemeBackgroundId, _settings.CustomBackgroundHex);
                            using (DrawingContext dc = backdropVis.RenderOpen())
                            {
                                if (surf.IsLiquidGlass)
                                {
                                    LinearGradientBrush glassStudioBg = new LinearGradientBrush();
                                    glassStudioBg.StartPoint = new Point(0, 0);
                                    glassStudioBg.EndPoint = new Point(1, 1);
                                    if (surf.EffectiveDark)
                                    {
                                        glassStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(18, 34, 58), 0.0));
                                        glassStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(28, 42, 68), 0.45));
                                        glassStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(38, 28, 56), 0.78));
                                        glassStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(18, 44, 62), 1.0));
                                    }
                                    else
                                    {
                                        glassStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(198, 224, 248), 0.0));
                                        glassStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(224, 236, 252), 0.45));
                                        glassStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(234, 226, 248), 0.78));
                                        glassStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(204, 232, 246), 1.0));
                                    }
                                    dc.DrawRectangle(glassStudioBg, null, new Rect(0, 0, rw, rh));
                                }
                                else if (surf.IsFrostedPudding)
                                {
                                    LinearGradientBrush puddingStudioBg = new LinearGradientBrush();
                                    puddingStudioBg.StartPoint = new Point(0, 0);
                                    puddingStudioBg.EndPoint = new Point(1, 1);
                                    if (surf.EffectiveDark)
                                    {
                                        puddingStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(64, 34, 16), 0.0));
                                        puddingStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(42, 22, 12), 0.48));
                                        puddingStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(74, 42, 18), 1.0));
                                    }
                                    else
                                    {
                                        puddingStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(252, 232, 184), 0.0));
                                        puddingStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(255, 246, 214), 0.50));
                                        puddingStudioBg.GradientStops.Add(new GradientStop(Color.FromRgb(246, 222, 174), 1.0));
                                    }
                                    dc.DrawRectangle(puddingStudioBg, null, new Rect(0, 0, rw, rh));
                                }
                                else
                                {
                                    Color bgFallback = surf.EffectiveDark
                                        ? Color.FromRgb(24, 24, 27)
                                        : Color.FromRgb(243, 244, 246);
                                    dc.DrawRectangle(new SolidColorBrush(bgFallback), null, new Rect(0, 0, rw, rh));
                                }
                            }
                            rtb.Render(backdropVis);
                            rtb.Render(RootGrid);
                            System.Windows.Media.Imaging.PngBitmapEncoder png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                            using (FileStream fs = File.Create(smokeRenderOut)) png.Save(fs);

                            if (!string.IsNullOrEmpty(smokeAppearanceOut) && AppearancePopup != null)
                            {
                                FrameworkElement appChild = AppearancePopup.Child as FrameworkElement;
                                if (appChild != null)
                                {
                                    appChild.UpdateLayout();
                                    int aw = (int)Math.Max(1, Math.Ceiling(appChild.ActualWidth));
                                    int ah = (int)Math.Max(1, Math.Ceiling(appChild.ActualHeight));
                                    System.Windows.Media.Imaging.RenderTargetBitmap artb =
                                        new System.Windows.Media.Imaging.RenderTargetBitmap(
                                            aw, ah, 96, 96, PixelFormats.Pbgra32);
                                    artb.Render(appChild);
                                    System.Windows.Media.Imaging.PngBitmapEncoder apng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                    apng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(artb));
                                    using (FileStream afs = File.Create(smokeAppearanceOut)) apng.Save(afs);
                                }
                            }

                            if (!string.IsNullOrEmpty(smokePopupOut) && SettingsPopup != null)
                            {
                                FrameworkElement popupChild = SettingsPopup.Child as FrameworkElement;
                                if (popupChild != null)
                                {
                                    popupChild.UpdateLayout();
                                    int pw = (int)Math.Max(1, Math.Ceiling(popupChild.ActualWidth));
                                    int ph = (int)Math.Max(1, Math.Ceiling(popupChild.ActualHeight));
                                    System.Windows.Media.Imaging.RenderTargetBitmap prtb =
                                        new System.Windows.Media.Imaging.RenderTargetBitmap(
                                            pw, ph, 96, 96, PixelFormats.Pbgra32);
                                    prtb.Render(popupChild);
                                    System.Windows.Media.Imaging.PngBitmapEncoder ppng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                    ppng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(prtb));
                                    using (FileStream pfs = File.Create(smokePopupOut)) ppng.Save(pfs);
                                }
                            }

                            if (!string.IsNullOrEmpty(smokeDupDialogOut))
                            {
                                DuplicateArchivePromptInfo demoDup = new DuplicateArchivePromptInfo
                                {
                                    ShouldPrompt = true,
                                    ArchivedAtUtc = DateTime.UtcNow.AddSeconds(-18),
                                    ArchivedTargetDir = @"D:\20261211 测试（可删除）",
                                    MatchedSelectedCount = 211,
                                    TotalSelectedCount = 211,
                                    IsExactFullMatch = true,
                                    NeedsSecondaryBackfill = false,
                                    RelativeTimeText = IngestHistoryStore.FormatRelativeArchiveTime(DateTime.UtcNow.AddSeconds(-18), DateTime.UtcNow)
                                };
                                DuplicateArchiveConfirmWindow dupDlg = new DuplicateArchiveConfirmWindow(
                                    _settings.DarkTheme,
                                    demoDup,
                                    "38.59 GB",
                                    @"H:\ (NIKON ZR)",
                                    @"D:\20261211 测试（可删除）",
                                    "",
                                    false);
                                dupDlg.ShowInTaskbar = false;
                                dupDlg.WindowStartupLocation = WindowStartupLocation.Manual;
                                dupDlg.Left = -32000;
                                dupDlg.Top = -32000;
                                dupDlg.Show();
                                dupDlg.UpdateLayout();
                                FrameworkElement dupRoot = dupDlg.Content as FrameworkElement;
                                if (dupRoot != null)
                                {
                                    int dw = (int)Math.Max(1, Math.Ceiling(dupDlg.ActualWidth));
                                    int dh = (int)Math.Max(1, Math.Ceiling(dupDlg.ActualHeight));
                                    System.Windows.Media.Imaging.RenderTargetBitmap drtb =
                                        new System.Windows.Media.Imaging.RenderTargetBitmap(dw, dh, 96, 96, PixelFormats.Pbgra32);
                                    DrawingVisual dBack = new DrawingVisual();
                                    using (DrawingContext dc = dBack.RenderOpen())
                                    {
                                        Color bgFallback = surf.EffectiveDark
                                            ? Color.FromRgb(24, 26, 31)
                                            : Color.FromRgb(243, 244, 246);
                                        dc.DrawRectangle(new SolidColorBrush(bgFallback), null, new Rect(0, 0, dw, dh));
                                    }
                                    drtb.Render(dBack);
                                    drtb.Render(dupDlg);
                                    System.Windows.Media.Imaging.PngBitmapEncoder dpng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                    dpng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(drtb));
                                    using (FileStream dfs = File.Create(smokeDupDialogOut)) dpng.Save(dfs);
                                }
                                dupDlg.Close();
                            }

                            if (!string.IsNullOrEmpty(smokeCutDialogOut))
                            {
                                int lockedCnt = 0;
                                foreach (MediaItem it in _allItems)
                                {
                                    if (it != null && it.IsSelected && SafeCopier.IsItemProtected(it))
                                        lockedCnt++;
                                }
                                if (lockedCnt == 0) lockedCnt = 2;
                                SafeCutConfirmWindow cutDlg = new SafeCutConfirmWindow(
                                    _settings.DarkTheme,
                                    Math.Max(5, _allItems.Count),
                                    "1.82 GB",
                                    string.IsNullOrEmpty(_activeSourceDir) ? @"E:\DCIM\100NCZ_8" : _activeSourceDir,
                                    string.IsNullOrEmpty(_activeProjectMainDir) ? @"D:\Footage\2026-11-23_Shoot" : _activeProjectMainDir,
                                    lockedCnt,
                                    _settings.KeepProtectedOnCut);
                                cutDlg.ShowInTaskbar = false;
                                cutDlg.WindowStartupLocation = WindowStartupLocation.Manual;
                                cutDlg.Left = -32000;
                                cutDlg.Top = -32000;
                                cutDlg.Show();
                                cutDlg.UpdateLayout();
                                FrameworkElement dlgRoot = cutDlg.Content as FrameworkElement;
                                if (dlgRoot != null)
                                {
                                    int cw = (int)Math.Max(1, Math.Ceiling(cutDlg.ActualWidth));
                                    int ch = (int)Math.Max(1, Math.Ceiling(cutDlg.ActualHeight));
                                    System.Windows.Media.Imaging.RenderTargetBitmap crtb =
                                        new System.Windows.Media.Imaging.RenderTargetBitmap(cw, ch, 96, 96, PixelFormats.Pbgra32);
                                    DrawingVisual dlgBackdrop = new DrawingVisual();
                                    using (DrawingContext dc = dlgBackdrop.RenderOpen())
                                    {
                                        Color bgFallback = surf.EffectiveDark
                                            ? Color.FromRgb(24, 26, 31)
                                            : Color.FromRgb(243, 244, 246);
                                        dc.DrawRectangle(new SolidColorBrush(bgFallback), null, new Rect(0, 0, cw, ch));
                                    }
                                    crtb.Render(dlgBackdrop);
                                    crtb.Render(cutDlg);
                                    System.Windows.Media.Imaging.PngBitmapEncoder cpng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                    cpng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(crtb));
                                    using (FileStream cfs = File.Create(smokeCutDialogOut)) cpng.Save(cfs);
                                }
                                cutDlg.Close();
                            }

                            if (!string.IsNullOrEmpty(smokeRecentOut) && RecentDirsPopup != null)
                            {
                                ShowRecentDirsPopup(false);
                                FrameworkElement rcChild = RecentDirsPopup.Child as FrameworkElement;
                                if (rcChild != null)
                                {
                                    rcChild.UpdateLayout();
                                    int rcw = (int)Math.Max(1, Math.Ceiling(rcChild.ActualWidth));
                                    int rch = (int)Math.Max(1, Math.Ceiling(rcChild.ActualHeight));
                                    System.Windows.Media.Imaging.RenderTargetBitmap rcrtb =
                                        new System.Windows.Media.Imaging.RenderTargetBitmap(rcw, rch, 96, 96, PixelFormats.Pbgra32);
                                    rcrtb.Render(rcChild);
                                    System.Windows.Media.Imaging.PngBitmapEncoder rcpng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                    rcpng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rcrtb));
                                    using (FileStream rcfs = File.Create(smokeRecentOut)) rcpng.Save(rcfs);
                                }
                                RecentDirsPopup.IsOpen = false;
                            }

                            if (!string.IsNullOrEmpty(smokeFilterOut) && InspectorFilterPopup != null)
                            {
                                UpdateInspectorFilterPopupOffset();
                                InspectorFilterPopup.IsOpen = true;
                                FrameworkElement flChild = InspectorFilterPopup.Child as FrameworkElement;
                                if (flChild != null)
                                {
                                    flChild.UpdateLayout();
                                    int flw = (int)Math.Max(1, Math.Ceiling(flChild.ActualWidth));
                                    int flh = (int)Math.Max(1, Math.Ceiling(flChild.ActualHeight));
                                    System.Windows.Media.Imaging.RenderTargetBitmap flrtb =
                                        new System.Windows.Media.Imaging.RenderTargetBitmap(flw, flh, 96, 96, PixelFormats.Pbgra32);
                                    flrtb.Render(flChild);
                                    System.Windows.Media.Imaging.PngBitmapEncoder flpng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                    flpng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(flrtb));
                                    using (FileStream flfs = File.Create(smokeFilterOut)) flpng.Save(flfs);
                                }
                                InspectorFilterPopup.IsOpen = false;
                            }

                            if (!string.IsNullOrEmpty(smokeToolboxOut) && ToolboxPopup != null)
                            {
                                FrameworkElement tbChild = ToolboxPopup.Child as FrameworkElement;
                                if (tbChild != null)
                                {
                                    tbChild.UpdateLayout();
                                    int tw = (int)Math.Max(1, Math.Ceiling(tbChild.ActualWidth));
                                    int th = (int)Math.Max(1, Math.Ceiling(tbChild.ActualHeight));
                                    System.Windows.Media.Imaging.RenderTargetBitmap trtb =
                                        new System.Windows.Media.Imaging.RenderTargetBitmap(tw, th, 96, 96, PixelFormats.Pbgra32);
                                    trtb.Render(tbChild);
                                    System.Windows.Media.Imaging.PngBitmapEncoder tpng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                    tpng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(trtb));
                                    using (FileStream tfs = File.Create(smokeToolboxOut)) tpng.Save(tfs);
                                }
                            }

                            if (!string.IsNullOrEmpty(smokeEjectPickerOut) && EjectCardPickerPopup != null)
                            {
                                List<DriveSourceInfo> mockRemovable = new List<DriveSourceInfo>
                                {
                                    new DriveSourceInfo
                                    {
                                        Path = @"E:\",
                                        VolumeName = "NIKON Z8",
                                        IsRemovable = true,
                                        HasNikonMedia = true,
                                        FreeBytes = 148L * 1024L * 1024L * 1024L,
                                        DisplayLabel = "E: NIKON Z8 [NIKON/DCIM] (存储卡/移动盘, 可用 148.0 GB)"
                                    },
                                    new DriveSourceInfo
                                    {
                                        Path = @"F:\",
                                        VolumeName = "CFEXPRESS_B",
                                        IsRemovable = true,
                                        HasNikonMedia = false,
                                        FreeBytes = 312L * 1024L * 1024L * 1024L,
                                        DisplayLabel = "F: CFEXPRESS_B (存储卡/移动盘, 可用 312.0 GB)"
                                    }
                                };
                                _drives = mockRemovable;
                                _sessionCardArchiveStatuses["E:"] = new CardEjectStatusInfo
                                {
                                    State = CardEjectArchiveState.Archived,
                                    BadgeText = "已拷完",
                                    DetailText = "本次已归档 210 项",
                                    IsCurrentlyLoaded = true
                                };
                                UpdateEjectButtonState();
                                UpdateLayout();

                                ShowEjectCardPickerPopup(mockRemovable);
                                FrameworkElement epChild = EjectCardPickerPopup.Child as FrameworkElement;
                                if (epChild != null)
                                {
                                    epChild.UpdateLayout();
                                    int ew = (int)Math.Max(1, Math.Ceiling(epChild.ActualWidth));
                                    int eh = (int)Math.Max(1, Math.Ceiling(epChild.ActualHeight));
                                    System.Windows.Media.Imaging.RenderTargetBitmap ertb =
                                        new System.Windows.Media.Imaging.RenderTargetBitmap(ew, eh, 96, 96, PixelFormats.Pbgra32);
                                    ertb.Render(epChild);
                                    System.Windows.Media.Imaging.PngBitmapEncoder epng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                    epng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(ertb));
                                    using (FileStream efs = File.Create(smokeEjectPickerOut)) epng.Save(efs);
                                }
                            }

                            if (!string.IsNullOrEmpty(smokeDetailOut))
                            {
                                MediaItem targetItem = (_filteredItems != null && _filteredItems.Count > 0)
                                    ? _filteredItems[0]
                                    : (_allItems != null && _allItems.Count > 0 ? _allItems[0] : null);
                                if (targetItem == null)
                                {
                                    // Synthesize a clean 3:2 sample gradient bitmap + R3D metadata item for detail smoke render
                                    int gw = 600, gh = 400;
                                    byte[] px = new byte[gw * gh * 4];
                                    for (int y = 0; y < gh; y++)
                                    {
                                        for (int x = 0; x < gw; x++)
                                        {
                                            int o = (y * gw + x) * 4;
                                            px[o] = (byte)(255 - (x * 220 / gw));
                                            px[o + 1] = (byte)(40 + (y * 190 / gh));
                                            px[o + 2] = (byte)(30 + (x * 225 / gw));
                                            px[o + 3] = 255;
                                        }
                                    }
                                    System.Windows.Media.Imaging.BitmapSource grad =
                                        System.Windows.Media.Imaging.BitmapSource.Create(gw, gh, 96, 96, PixelFormats.Bgra32, null, px, gw * 4);
                                    grad.Freeze();
                                    targetItem = new MediaItem
                                    {
                                        FileName = "DSC_5570.R3D",
                                        SourcePath = @"E:\DCIM\112NIKON\DSC_5570.R3D",
                                        Category = MediaCategories.R3D,
                                        Subcategory = "RAW",
                                        SizeBytes = 5725244928L,
                                        ShootTime = new DateTime(2026, 11, 16, 14, 53, 28),
                                        CameraModel = "NIKON ZR",
                                        VideoCodec = "R3D (N-RAW) (6048×3402 · 59.94 fps)",
                                        DurationSeconds = 12.3,
                                        ThumbnailImage = grad,
                                        ThumbnailSourceLabel = "机内 1080p 预览 (NCVW)",
                                        IsSelected = true
                                    };
                                }
                                else if (targetItem.ThumbnailImage == null)
                                {
                                    int gw = 640, gh = 400;
                                    byte[] px = new byte[gw * gh * 4];
                                    for (int y = 0; y < gh; y++)
                                    {
                                        for (int x = 0; x < gw; x++)
                                        {
                                            int o = (y * gw + x) * 4;
                                            px[o] = (byte)(255 - (x * 210 / gw));
                                            px[o + 1] = (byte)(50 + (y * 175 / gh));
                                            px[o + 2] = (byte)(40 + (x * 210 / gw));
                                            px[o + 3] = 255;
                                        }
                                    }
                                    System.Windows.Media.Imaging.BitmapSource grad =
                                        System.Windows.Media.Imaging.BitmapSource.Create(gw, gh, 96, 96, PixelFormats.Bgra32, null, px, gw * 4);
                                    grad.Freeze();
                                    targetItem.ThumbnailImage = grad;
                                    targetItem.ThumbnailSourceLabel = "NEF 高清嵌图";
                                }

                                FileDetailWindow detWin = new FileDetailWindow(
                                    _settings.DarkTheme, targetItem,
                                    new List<MediaItem> { targetItem },
                                    string.IsNullOrEmpty(_activeProjectMainDir) ? @"D:\Footage\2026-11-26_Shoot" : _activeProjectMainDir,
                                    BuildEffectiveIngestRules(), null, null);
                                if (smokeWidth.HasValue && smokeWidth.Value >= detWin.MinWidth)
                                    detWin.Width = smokeWidth.Value;
                                if (smokeHeight.HasValue && smokeHeight.Value >= detWin.MinHeight)
                                    detWin.Height = smokeHeight.Value;
                                detWin.ShowInTaskbar = false;
                                detWin.WindowStartupLocation = WindowStartupLocation.Manual;
                                detWin.Left = -32000;
                                detWin.Top = -32000;
                                detWin.Show();
                                detWin.UpdateLayout();
                                detWin.EnableHistogramForSmoke();
                                detWin.UpdateLayout();
                                int dw = (int)Math.Max(1, Math.Ceiling(detWin.ActualWidth));
                                int dh = (int)Math.Max(1, Math.Ceiling(detWin.ActualHeight));
                                System.Windows.Media.Imaging.RenderTargetBitmap drtb =
                                    new System.Windows.Media.Imaging.RenderTargetBitmap(dw, dh, 96, 96, PixelFormats.Pbgra32);
                                DrawingVisual dBackdrop = new DrawingVisual();
                                using (DrawingContext dc = dBackdrop.RenderOpen())
                                {
                                    Color bgFallback = surf.EffectiveDark
                                        ? Color.FromRgb(24, 26, 31)
                                        : Color.FromRgb(243, 244, 246);
                                    dc.DrawRectangle(new SolidColorBrush(bgFallback), null, new Rect(0, 0, dw, dh));
                                }
                                drtb.Render(dBackdrop);
                                drtb.Render(detWin);
                                System.Windows.Media.Imaging.PngBitmapEncoder dpng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                dpng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(drtb));
                                using (FileStream dfs = File.Create(smokeDetailOut)) dpng.Save(dfs);
                                detWin.Close();
                            }

                            if (!string.IsNullOrEmpty(smokeHistoryOut) || !string.IsNullOrEmpty(smokeHistoryHeatmapOut))
                            {
                                string tmpHistPath = IOPath.Combine(IOPath.GetTempPath(), "Pudding_SmokeHist_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json");
                                try
                                {
                                    List<MediaItem> fakeItems = new List<MediaItem>
                                    {
                                        new MediaItem { Category = MediaCategories.NEF, FileName = "DSC_0001.NEF", SizeBytes = 52428800, ModifiedUnixSeconds = 1795500000 }
                                    };
                                    DateTime smokeNowUtc = DateTime.UtcNow;
                                    // Seed a realistic scatter of older shoots across recent months so heatmap tiers L1-L4 all show up cleanly
                                    int[] scatterDaysAgo = new int[] { 165, 151, 148, 128, 120, 119, 102, 95, 84, 71, 63, 55, 48, 41, 34, 28, 22, 16, 11, 6, 3 };
                                    long[] scatterGb = new long[] { 8, 24, 65, 14, 110, 42, 19, 280, 35, 9, 155, 22, 85, 420, 18, 64, 130, 11, 48, 210, 32 };
                                    for (int si = 0; si < scatterDaysAgo.Length; si++)
                                    {
                                        DateTime dt = smokeNowUtc.AddDays(-scatterDaysAgo[si]);
                                        IngestHistoryStore.RecordBatchArchiveToFile(tmpHistPath, fakeItems,
                                            @"Z:\Archive\" + dt.ToLocalTime().ToString("yyyy-MM-dd") + "_拍摄素材", "", "copy",
                                            new TransferHistoryMetadata
                                            {
                                                SourceDir = @"F:\DCIM\100NCZ_8",
                                                SuccessCount = (int)(scatterGb[si] * 2),
                                                BytesProcessed = scatterGb[si] * 1024L * 1024L * 1024L,
                                                ElapsedSeconds = Math.Max(5.0, scatterGb[si] * 2.4),
                                                ArchivedAtUtcTicksOverride = dt.Ticks
                                            });
                                    }
                                    IngestHistoryStore.RecordBatchArchiveToFile(tmpHistPath, fakeItems, @"Z:\Archive\2026-11-22_海边人像", "", "copy",
                                        new TransferHistoryMetadata
                                        {
                                            SourceDir = @"F:\DCIM\100NCZ_8",
                                            SuccessCount = 42,
                                            SkippedCount = 0,
                                            BytesProcessed = 3400L * 1024L * 1024L,
                                            ElapsedSeconds = 12.1,
                                            WasAborted = false,
                                            ArchivedAtUtcTicksOverride = smokeNowUtc.AddDays(-5).Ticks
                                        });
                                    string tmpEmptyDir = IOPath.Combine(IOPath.GetTempPath(), "2026-11-23_航展空目录");
                                    Directory.CreateDirectory(tmpEmptyDir);
                                    IngestHistoryStore.RecordBatchArchiveToFile(tmpHistPath, fakeItems, tmpEmptyDir, "", "copy",
                                        new TransferHistoryMetadata
                                        {
                                            SourceDir = @"F:\DCIM\100NCZ_8",
                                            SuccessCount = 24,
                                            SkippedCount = 0,
                                            BytesProcessed = 1920L * 1024L * 1024L,
                                            ElapsedSeconds = 7.5,
                                            WasAborted = false,
                                            ArchivedAtUtcTicksOverride = smokeNowUtc.AddDays(-4).Ticks
                                        });
                                    IngestHistoryStore.RecordBatchArchiveToFile(tmpHistPath, fakeItems, @"D:\Footage\2026-11-23_川西格聂", "", "copy",
                                        new TransferHistoryMetadata
                                        {
                                            SourceDir = @"F:\DCIM\100NCZ_8",
                                            SuccessCount = 12,
                                            SkippedCount = 0,
                                            ErrorCount = 1,
                                            BytesProcessed = 620L * 1024L * 1024L,
                                            ElapsedSeconds = 11.8,
                                            WasAborted = false,
                                            ReportPath = @"D:\Footage\2026-11-23_川西格聂\Pudding_校验清单.txt",
                                            ArchivedAtUtcTicksOverride = smokeNowUtc.AddDays(-2).Ticks
                                        });
                                    IngestHistoryStore.RecordBatchArchiveToFile(tmpHistPath, fakeItems, @"D:\Footage\2026-11-24_城市夜景", "", "cut",
                                        new TransferHistoryMetadata
                                        {
                                            SourceDir = @"F:\DCIM\101NCZ_8",
                                            SuccessCount = 18,
                                            SkippedCount = 0,
                                            ProtectedKeptCount = 3,
                                            BytesProcessed = 1480L * 1024L * 1024L,
                                            ElapsedSeconds = 9.4,
                                            WasAborted = true,
                                            ArchivedAtUtcTicksOverride = smokeNowUtc.AddDays(-1).Ticks
                                        });
                                    string tmpProjDir = IOPath.Combine(IOPath.GetTempPath(), "2026-11-25_商业TVC");
                                    Directory.CreateDirectory(IOPath.Combine(tmpProjDir, "NEV"));
                                    File.WriteAllBytes(IOPath.Combine(tmpProjDir, "NEV", "CLIP_001.NEV"), new byte[] { 0, 0, 0, 8 });
                                    string tmpReportPath = IOPath.Combine(tmpProjDir, "Pudding_校验清单_20261125_171000.txt");
                                    File.WriteAllText(tmpReportPath, "Pudding smoke report");
                                    IngestHistoryStore.RecordBatchArchiveToFile(tmpHistPath, fakeItems, tmpProjDir, @"E:\Backup\2026-11-25_商业TVC", "cut",
                                        new TransferHistoryMetadata
                                        {
                                            SourceDir = @"G:\DCIM\102NCZ_8",
                                            SuccessCount = 86,
                                            SkippedCount = 4,
                                            ProtectedKeptCount = 5,
                                            VideoRawCount = 6,
                                            BytesProcessed = 18L * 1024L * 1024L * 1024L,
                                            ElapsedSeconds = 42.6,
                                            WasAborted = false,
                                            ReportPath = tmpReportPath,
                                            ArchivedAtUtcTicksOverride = smokeNowUtc.Ticks
                                        });

                                    HistoryWindow histWin = new HistoryWindow(_settings.DarkTheme, tmpHistPath, true, _settings.TranscoderExePath, _settings.CustomTranscodeOutDir, false, null);
                                    try
                                    {
                                        histWin.ShowInTaskbar = false;
                                        histWin.WindowStartupLocation = WindowStartupLocation.Manual;
                                        histWin.Left = -32000;
                                        histWin.Top = -32000;
                                        histWin.Show();
                                        histWin.WaitForProbeForSmoke(3000);
                                        histWin.UpdateLayout();
                                        Action<string> captureHist = delegate(string outPngPath)
                                        {
                                            FrameworkElement hRoot = histWin.Content as FrameworkElement;
                                            if (hRoot == null) return;
                                            int hw = (int)Math.Max(1, Math.Ceiling(histWin.ActualWidth));
                                            int hh = (int)Math.Max(1, Math.Ceiling(histWin.ActualHeight));
                                            System.Windows.Media.Imaging.RenderTargetBitmap hrtb =
                                                new System.Windows.Media.Imaging.RenderTargetBitmap(hw, hh, 96, 96, PixelFormats.Pbgra32);
                                            DrawingVisual hBackdrop = new DrawingVisual();
                                            using (DrawingContext dc = hBackdrop.RenderOpen())
                                            {
                                                Color bgFallback = surf.EffectiveDark
                                                    ? Color.FromRgb(24, 26, 31)
                                                    : Color.FromRgb(243, 244, 246);
                                                dc.DrawRectangle(new SolidColorBrush(bgFallback), null, new Rect(0, 0, hw, hh));
                                            }
                                            hrtb.Render(hBackdrop);
                                            hrtb.Render(histWin);
                                            System.Windows.Media.Imaging.PngBitmapEncoder hpng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                            hpng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(hrtb));
                                            using (FileStream hfs = File.Create(outPngPath)) hpng.Save(hfs);
                                        };
                                        if (!string.IsNullOrEmpty(smokeHistoryOut))
                                            captureHist(smokeHistoryOut);
                                        if (!string.IsNullOrEmpty(smokeHistoryHeatmapOut))
                                        {
                                            histWin.SetHeatmapExpandedForSmoke(true, smokeNowUtc.ToLocalTime().Date);
                                            histWin.UpdateLayout();
                                            captureHist(smokeHistoryHeatmapOut);
                                        }
                                        histWin.Close();
                                    }
                                    finally
                                    {
                                        try { if (Directory.Exists(tmpProjDir)) Directory.Delete(tmpProjDir, true); } catch { }
                                        try { if (Directory.Exists(tmpEmptyDir)) Directory.Delete(tmpEmptyDir, true); } catch { }
                                    }
                                }
                                finally
                                {
                                    try { if (File.Exists(tmpHistPath)) File.Delete(tmpHistPath); } catch { }
                                }
                            }

                            if (!string.IsNullOrEmpty(smokeRenamerOut))
                            {
                                string tmpRenDir = IOPath.Combine(IOPath.GetTempPath(), "20261213 珠海航展_NEV_" + Guid.NewGuid().ToString("N").Substring(0, 6));
                                string tmpRenHist = IOPath.Combine(IOPath.GetTempPath(), "Pudding_SmokeRenHist_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".json");
                                try
                                {
                                    string subDir = IOPath.Combine(tmpRenDir, "NEV");
                                    Directory.CreateDirectory(subDir);

                                    // Build two synthetic Nikon QuickTime NEV clips with real embedded NCDT/NCM1 JPEG previews
                                    Func<byte, byte, byte, byte[]> makeSmokeNevWithThumb = delegate(byte r, byte g, byte b)
                                    {
                                        byte[] jpgBytes;
                                        using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(160, 90))
                                        {
                                            using (System.Drawing.Graphics gr = System.Drawing.Graphics.FromImage(bmp))
                                            {
                                                gr.Clear(System.Drawing.Color.FromArgb(r, g, b));
                                                using (System.Drawing.SolidBrush br = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(240, 240, 245)))
                                                    gr.FillEllipse(br, 52, 18, 56, 54);
                                            }
                                            using (MemoryStream ms = new MemoryStream())
                                            {
                                                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Jpeg);
                                                jpgBytes = ms.ToArray();
                                            }
                                        }
                                        Func<string, byte[], byte[]> wrapQtBox = delegate(string fourcc, byte[] payload)
                                        {
                                            int total = 8 + payload.Length;
                                            byte[] box = new byte[total];
                                            box[0] = (byte)((total >> 24) & 0xFF);
                                            box[1] = (byte)((total >> 16) & 0xFF);
                                            box[2] = (byte)((total >> 8) & 0xFF);
                                            box[3] = (byte)(total & 0xFF);
                                            box[4] = (byte)fourcc[0];
                                            box[5] = (byte)fourcc[1];
                                            box[6] = (byte)fourcc[2];
                                            box[7] = (byte)fourcc[3];
                                            Buffer.BlockCopy(payload, 0, box, 8, payload.Length);
                                            return box;
                                        };
                                        byte[] ftypBox = wrapQtBox("ftyp", new byte[] { (byte)'q', (byte)'t', (byte)' ', (byte)' ', 0, 0, 0, 0 });
                                        byte[] ncm1Box = wrapQtBox("NCM1", jpgBytes);
                                        byte[] ncdtBox = wrapQtBox("NCDT", ncm1Box);
                                        byte[] udtaBox = wrapQtBox("udta", ncdtBox);
                                        byte[] moovBox = wrapQtBox("moov", udtaBox);
                                        using (MemoryStream qt = new MemoryStream())
                                        {
                                            qt.Write(ftypBox, 0, ftypBox.Length);
                                            qt.Write(moovBox, 0, moovBox.Length);
                                            return qt.ToArray();
                                        }
                                    };

                                    File.WriteAllBytes(IOPath.Combine(subDir, "DSC_8001.NEV"), makeSmokeNevWithThumb(28, 92, 168));
                                    File.WriteAllBytes(IOPath.Combine(subDir, "DSC_8002.NEV"), makeSmokeNevWithThumb(196, 118, 32));
                                    File.WriteAllBytes(IOPath.Combine(subDir, "DSC_8003.NEV"), new byte[64 * 1024]);
                                    File.WriteAllBytes(IOPath.Combine(subDir, "DSC_8003.R3D"), new byte[32 * 1024]); // intentional conflict

                                    List<string> smokeRecent = new List<string> { @"D:\Footage\20261213 珠海航展\NEV" };
                                    List<string> smokeFav = new List<string> { @"D:\Footage\常用转码目录" };
                                    RenamerWindow renWin = new RenamerWindow(_settings.DarkTheme, @"F:\DCIM\100NCZ_8", tmpRenDir, smokeRecent, smokeFav, null, tmpRenHist);
                                    renWin.ShowInTaskbar = false;
                                    renWin.WindowStartupLocation = WindowStartupLocation.Manual;
                                    renWin.Left = -32000;
                                    renWin.Top = -32000;
                                    renWin.Show();
                                    // Verify fresh launch starts completely blank before applying smoke path
                                    if (!string.IsNullOrEmpty(renWin.CurrentInputPath))
                                        throw new InvalidOperationException("RenamerWindow must open with blank path");
                                    renWin.SetPathForSmoke(tmpRenDir);
                                    renWin.WaitForScanAndThumbsForSmoke(3000);
                                    renWin.UpdateLayout();
                                    FrameworkElement rRoot = renWin.Content as FrameworkElement;
                                    if (rRoot != null)
                                    {
                                        int renW = (int)Math.Max(1, Math.Ceiling(renWin.ActualWidth));
                                        int renH = (int)Math.Max(1, Math.Ceiling(renWin.ActualHeight));
                                        System.Windows.Media.Imaging.RenderTargetBitmap rrtb =
                                            new System.Windows.Media.Imaging.RenderTargetBitmap(renW, renH, 96, 96, PixelFormats.Pbgra32);
                                        DrawingVisual rBackdrop = new DrawingVisual();
                                        using (DrawingContext dc = rBackdrop.RenderOpen())
                                        {
                                            Color bgFallback = surf.EffectiveDark
                                                ? Color.FromRgb(24, 26, 31)
                                                : Color.FromRgb(243, 244, 246);
                                            dc.DrawRectangle(new SolidColorBrush(bgFallback), null, new Rect(0, 0, renW, renH));
                                        }
                                        rrtb.Render(rBackdrop);
                                        rrtb.Render(renWin);
                                        System.Windows.Media.Imaging.PngBitmapEncoder rpng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                        rpng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rrtb));
                                        using (FileStream rfs = File.Create(smokeRenamerOut)) rpng.Save(rfs);
                                    }
                                    renWin.Close();
                                }
                                finally
                                {
                                    try { if (Directory.Exists(tmpRenDir)) Directory.Delete(tmpRenDir, true); } catch { }
                                    try { if (File.Exists(tmpRenHist)) File.Delete(tmpRenHist); } catch { }
                                }
                            }

                            if (!string.IsNullOrEmpty(smokeAuditOut))
                            {
                                ManifestAuditWindow auditWin = ManifestAuditWindow.CreateForSmoke(_settings.DarkTheme);
                                auditWin.ShowInTaskbar = false;
                                auditWin.WindowStartupLocation = WindowStartupLocation.Manual;
                                auditWin.Left = -32000;
                                auditWin.Top = -32000;
                                auditWin.Show();
                                auditWin.UpdateLayout();
                                int aw = (int)Math.Max(1, Math.Ceiling(auditWin.ActualWidth));
                                int ah = (int)Math.Max(1, Math.Ceiling(auditWin.ActualHeight));
                                System.Windows.Media.Imaging.RenderTargetBitmap artb =
                                    new System.Windows.Media.Imaging.RenderTargetBitmap(aw, ah, 96, 96, PixelFormats.Pbgra32);
                                DrawingVisual aBackdrop = new DrawingVisual();
                                using (DrawingContext dc = aBackdrop.RenderOpen())
                                {
                                    Color bgFallback = surf.EffectiveDark
                                        ? Color.FromRgb(24, 26, 31)
                                        : Color.FromRgb(243, 244, 246);
                                    dc.DrawRectangle(new SolidColorBrush(bgFallback), null, new Rect(0, 0, aw, ah));
                                }
                                artb.Render(aBackdrop);
                                artb.Render(auditWin);
                                System.Windows.Media.Imaging.PngBitmapEncoder apng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                apng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(artb));
                                using (FileStream afs = File.Create(smokeAuditOut)) apng.Save(afs);
                                auditWin.Close();
                            }

                            if (!string.IsNullOrEmpty(smokeUninstallOut))
                            {
                                string selfExe = "";
                                try { selfExe = Process.GetCurrentProcess().MainModule.FileName; } catch { }
                                UninstallAssistantWindow uWin = new UninstallAssistantWindow(_settings.DarkTheme, selfExe, null, null);
                                uWin.ShowInTaskbar = false;
                                uWin.WindowStartupLocation = WindowStartupLocation.Manual;
                                uWin.Left = -32000;
                                uWin.Top = -32000;
                                uWin.Show();
                                uWin.RefreshSyncForSmoke();
                                uWin.UpdateLayout();
                                int uw = (int)Math.Max(1, Math.Ceiling(uWin.ActualWidth));
                                int uh = (int)Math.Max(1, Math.Ceiling(uWin.ActualHeight));
                                System.Windows.Media.Imaging.RenderTargetBitmap urtb =
                                    new System.Windows.Media.Imaging.RenderTargetBitmap(uw, uh, 96, 96, PixelFormats.Pbgra32);
                                DrawingVisual uBackdrop = new DrawingVisual();
                                using (DrawingContext dc = uBackdrop.RenderOpen())
                                {
                                    Color bgFallback = surf.EffectiveDark
                                        ? Color.FromRgb(24, 26, 31)
                                        : Color.FromRgb(243, 244, 246);
                                    dc.DrawRectangle(new SolidColorBrush(bgFallback), null, new Rect(0, 0, uw, uh));
                                }
                                urtb.Render(uBackdrop);
                                urtb.Render(uWin);
                                System.Windows.Media.Imaging.PngBitmapEncoder upng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                upng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(urtb));
                                using (FileStream ufs = File.Create(smokeUninstallOut)) upng.Save(ufs);
                                uWin.Close();
                            }
                        }
                        finally
                        {
                            _isExplicitExit = true;
                            Close();
                        }
                    }));
                });
            }
        }

    }
}
