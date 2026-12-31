using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PuddingIngest.Core;

namespace PuddingIngest
{
    public partial class HistoryWindow : Window
    {
        private sealed class HistoryDisplayRow : INotifyPropertyChanged
        {
            private bool _targetDirExists;
            private string _targetDirActionToolTip;
            private bool _secondaryDirExists;
            private string _secondaryDirActionToolTip;
            private string _secondaryStatusNote;
            private bool _reportFileExists;
            private string _reportActionToolTip;
            private bool _showTranscodeButton;
            private bool _canLaunchTranscode;
            private string _transcodeActionToolTip;
            private List<string> _transcodeInputPaths;
            private int _detectedVideoRawCount;
            private int _pixelShiftCount;
            private bool _canLaunchNxStudio;
            private string _nxStudioLaunchTarget;
            private string _nxStudioActionToolTip;
            private string _archiveStatusCode;
            private string _archiveStatusLabel;
            private string _archiveStatusToolTip;
            private bool _isStaleOnOnlineDisk;

            public event PropertyChangedEventHandler PropertyChanged;

            private void OnPropertyChanged(string propName)
            {
                PropertyChangedEventHandler handler = PropertyChanged;
                if (handler != null)
                    handler(this, new PropertyChangedEventArgs(propName));
            }

            public CardArchiveRecord Record { get; set; }
            public string ProjectTitle { get; set; }
            public string TimeText { get; set; }
            public string StatusCode { get; set; }
            public string StatusLabel { get; set; }
            public string StatusDotToolTip { get; set; }
            public bool IsCutMode { get; set; }
            public string ModeLabel { get; set; }
            public bool HasSecondary { get; set; }
            public bool IsRetryBatch { get; set; }
            public string StatsSummary { get; set; }
            public string SizeAndDurationText { get; set; }
            public string AvgSpeedText { get; set; }
            public bool HasAvgSpeed { get { return !string.IsNullOrEmpty(AvgSpeedText); } }
            public string SpeedToolTip { get; set; }
            public string MetaPrefixText { get; set; }
            public string SourceDir { get; set; }
            public bool HasSourceDir { get; set; }
            public string TargetProjectDir { get; set; }
            public string TargetSecondaryDir { get; set; }
            public string TargetPathCopyToolTip { get; set; }
            public string SecondaryPathCopyToolTip { get; set; }
            public string SourcePathCopyToolTip { get; set; }
            public string ReportPath { get; set; }
            public bool HasReportPath { get; set; }
            public long TotalBytes { get; set; }

            public bool TargetDirExists
            {
                get { return _targetDirExists; }
                set
                {
                    if (_targetDirExists != value)
                    {
                        _targetDirExists = value;
                        OnPropertyChanged("TargetDirExists");
                    }
                }
            }

            public string TargetDirActionToolTip
            {
                get { return _targetDirActionToolTip; }
                set
                {
                    if (!string.Equals(_targetDirActionToolTip, value, StringComparison.Ordinal))
                    {
                        _targetDirActionToolTip = value;
                        OnPropertyChanged("TargetDirActionToolTip");
                    }
                }
            }

            public bool SecondaryDirExists
            {
                get { return _secondaryDirExists; }
                set
                {
                    if (_secondaryDirExists != value)
                    {
                        _secondaryDirExists = value;
                        OnPropertyChanged("SecondaryDirExists");
                    }
                }
            }

            public string SecondaryDirActionToolTip
            {
                get { return _secondaryDirActionToolTip; }
                set
                {
                    if (!string.Equals(_secondaryDirActionToolTip, value, StringComparison.Ordinal))
                    {
                        _secondaryDirActionToolTip = value;
                        OnPropertyChanged("SecondaryDirActionToolTip");
                    }
                }
            }

            public string SecondaryStatusNote
            {
                get { return _secondaryStatusNote; }
                set
                {
                    if (!string.Equals(_secondaryStatusNote, value, StringComparison.Ordinal))
                    {
                        _secondaryStatusNote = value;
                        OnPropertyChanged("SecondaryStatusNote");
                    }
                }
            }

            public bool ReportFileExists
            {
                get { return _reportFileExists; }
                set
                {
                    if (_reportFileExists != value)
                    {
                        _reportFileExists = value;
                        OnPropertyChanged("ReportFileExists");
                    }
                }
            }

            public string ReportActionToolTip
            {
                get { return _reportActionToolTip; }
                set
                {
                    if (!string.Equals(_reportActionToolTip, value, StringComparison.Ordinal))
                    {
                        _reportActionToolTip = value;
                        OnPropertyChanged("ReportActionToolTip");
                    }
                }
            }

            public bool ShowTranscodeButton
            {
                get { return _showTranscodeButton; }
                set
                {
                    if (_showTranscodeButton != value)
                    {
                        _showTranscodeButton = value;
                        OnPropertyChanged("ShowTranscodeButton");
                    }
                }
            }

            public bool CanLaunchTranscode
            {
                get { return _canLaunchTranscode; }
                set
                {
                    if (_canLaunchTranscode != value)
                    {
                        _canLaunchTranscode = value;
                        OnPropertyChanged("CanLaunchTranscode");
                    }
                }
            }

            public string TranscodeActionToolTip
            {
                get { return _transcodeActionToolTip; }
                set
                {
                    if (!string.Equals(_transcodeActionToolTip, value, StringComparison.Ordinal))
                    {
                        _transcodeActionToolTip = value;
                        OnPropertyChanged("TranscodeActionToolTip");
                    }
                }
            }

            public string ArchiveStatusCode
            {
                get { return _archiveStatusCode; }
                set
                {
                    if (!string.Equals(_archiveStatusCode, value, StringComparison.Ordinal))
                    {
                        _archiveStatusCode = value;
                        OnPropertyChanged("ArchiveStatusCode");
                    }
                }
            }

            public string ArchiveStatusLabel
            {
                get { return _archiveStatusLabel; }
                set
                {
                    if (!string.Equals(_archiveStatusLabel, value, StringComparison.Ordinal))
                    {
                        _archiveStatusLabel = value;
                        OnPropertyChanged("ArchiveStatusLabel");
                    }
                }
            }

            public string ArchiveStatusToolTip
            {
                get { return _archiveStatusToolTip; }
                set
                {
                    if (!string.Equals(_archiveStatusToolTip, value, StringComparison.Ordinal))
                    {
                        _archiveStatusToolTip = value;
                        OnPropertyChanged("ArchiveStatusToolTip");
                    }
                }
            }

            public bool IsStaleOnOnlineDisk
            {
                get { return _isStaleOnOnlineDisk; }
                set
                {
                    if (_isStaleOnOnlineDisk != value)
                    {
                        _isStaleOnOnlineDisk = value;
                        OnPropertyChanged("IsStaleOnOnlineDisk");
                    }
                }
            }

            public List<string> TranscodeInputPaths
            {
                get { return _transcodeInputPaths; }
                set { _transcodeInputPaths = value; }
            }

            public int DetectedVideoRawCount
            {
                get { return _detectedVideoRawCount; }
                set { _detectedVideoRawCount = value; }
            }

            public int PixelShiftCount
            {
                get { return _pixelShiftCount; }
                set
                {
                    if (_pixelShiftCount != value)
                    {
                        _pixelShiftCount = value;
                        OnPropertyChanged("PixelShiftCount");
                        OnPropertyChanged("HasPixelShift");
                        OnPropertyChanged("PixelShiftCountText");
                        OnPropertyChanged("PixelShiftBadgeToolTip");
                    }
                }
            }

            public bool HasPixelShift
            {
                get { return _pixelShiftCount > 0; }
            }

            public string PixelShiftCountText
            {
                get { return _pixelShiftCount > 0 ? _pixelShiftCount.ToString(CultureInfo.InvariantCulture) : ""; }
            }

            public string PixelShiftBadgeToolTip
            {
                get
                {
                    return _pixelShiftCount > 0
                        ? string.Format("包含 {0} 张像素变化拍摄照片（可在 Nikon NX Studio 中合并）", _pixelShiftCount)
                        : "";
                }
            }

            public bool CanLaunchNxStudio
            {
                get { return _canLaunchNxStudio; }
                set
                {
                    if (_canLaunchNxStudio != value)
                    {
                        _canLaunchNxStudio = value;
                        OnPropertyChanged("CanLaunchNxStudio");
                    }
                }
            }

            public string NxStudioLaunchTarget
            {
                get { return _nxStudioLaunchTarget; }
                set { _nxStudioLaunchTarget = value ?? ""; }
            }

            public string NxStudioActionToolTip
            {
                get { return _nxStudioActionToolTip; }
                set
                {
                    if (!string.Equals(_nxStudioActionToolTip, value, StringComparison.Ordinal))
                    {
                        _nxStudioActionToolTip = value;
                        OnPropertyChanged("NxStudioActionToolTip");
                    }
                }
            }

            public void ApplyProbeResult(
                HistoryRecordProbeResult probe,
                bool hasTranscoderLinkage,
                string customTranscodeOutDir,
                bool hasNxStudioLinkage)
            {
                if (probe == null) return;
                string targetDir = TargetProjectDir ?? "";
                string secDir = TargetSecondaryDir ?? "";
                string reportPath = ReportPath ?? "";
                int recordedRawCount = Record != null ? Record.VideoRawCount : 0;

                TargetDirExists = probe.TargetDirExists;
                TargetDirActionToolTip = probe.TargetDirExists
                    ? ("打开目标目录：" + targetDir)
                    : "目标目录已不存在或所属磁盘未连接";

                if (probe.TargetAvailability == ArchiveTargetAvailability.TargetDiskOffline)
                {
                    string root = HistoryPathProbeSession.ExtractVolumeOrShareRoot(targetDir);
                    ArchiveStatusCode = "offline";
                    ArchiveStatusLabel = "磁盘未连接";
                    ArchiveStatusToolTip = string.IsNullOrEmpty(root)
                        ? ("所属磁盘当前未连接，接入硬盘后即可访问：" + targetDir)
                        : string.Format("所属磁盘（{0}）当前未连接，接入硬盘后即可打开目录", root);
                    IsStaleOnOnlineDisk = false;
                }
                else if (probe.TargetAvailability == ArchiveTargetAvailability.DeletedOrEmpty)
                {
                    if (probe.TargetDirExists)
                    {
                        ArchiveStatusCode = "emptied";
                        ArchiveStatusLabel = "归档文件已不在";
                        ArchiveStatusToolTip = "目标目录仍在，但其中的归档素材已被移除或清空：\n" + targetDir;
                    }
                    else
                    {
                        ArchiveStatusCode = "removed";
                        ArchiveStatusLabel = "归档目录已移除";
                        ArchiveStatusToolTip = "归档目录已从磁盘删除或重命名：\n" + targetDir;
                    }
                    IsStaleOnOnlineDisk = true;
                }
                else
                {
                    ArchiveStatusCode = "";
                    ArchiveStatusLabel = "";
                    ArchiveStatusToolTip = "";
                    IsStaleOnOnlineDisk = false;
                }

                SecondaryDirExists = probe.SecondaryDirExists;
                SecondaryDirActionToolTip = probe.SecondaryDirExists
                    ? ("打开副盘目录：" + secDir)
                    : "副盘目录已不存在或所属磁盘未连接";
                if (HasSecondary)
                {
                    if (probe.SecondaryDirExists)
                        SecondaryStatusNote = "";
                    else if (!probe.SecondaryRootReachable)
                        SecondaryStatusNote = "（磁盘未连接）";
                    else
                        SecondaryStatusNote = "（目录已移除）";
                }
                else
                {
                    SecondaryStatusNote = "";
                }

                ReportFileExists = probe.ReportFileExists;
                ReportActionToolTip = probe.ReportFileExists
                    ? ("查看校验清单：" + reportPath)
                    : "校验清单文件已不存在或磁盘未连接";

                if (hasTranscoderLinkage)
                {
                    if (probe.TargetDirExists && probe.OnDiskVideoRawCount > 0)
                    {
                        DetectedVideoRawCount = probe.OnDiskVideoRawCount;
                        TranscodeInputPaths = probe.TranscodeInputPaths ?? new List<string>();
                        ShowTranscodeButton = true;
                        CanLaunchTranscode = true;
                        string outDir = TranscoderBridge.ResolveDefaultProResOutputDir(targetDir, customTranscodeOutDir);
                        TranscodeActionToolTip = string.Format(
                            "将目录中的 {0} 个视频 RAW (.NEV/.R3D) 推送至 NX Transcode 转码\n输出至：{1}",
                            probe.OnDiskVideoRawCount, outDir);
                    }
                    else
                    {
                        DetectedVideoRawCount = recordedRawCount;
                        TranscodeInputPaths = new List<string>();
                        ShowTranscodeButton = false;
                        CanLaunchTranscode = false;
                        TranscodeActionToolTip = "";
                    }
                }

                if (probe.OnDiskPixelShiftCount > 0)
                    PixelShiftCount = Math.Max(PixelShiftCount, probe.OnDiskPixelShiftCount);

                NxStudioLaunchTarget = probe.PixelShiftLaunchTarget ?? "";
                if (hasNxStudioLinkage && probe.TargetDirExists && !string.IsNullOrEmpty(NxStudioLaunchTarget))
                {
                    CanLaunchNxStudio = true;
                    NxStudioActionToolTip = string.Format(
                        "在 Nikon NX Studio 中打开像素变化拍摄素材（{0} 张）\n定位：{1}",
                        Math.Max(1, PixelShiftCount), NxStudioLaunchTarget);
                }
                else
                {
                    CanLaunchNxStudio = false;
                    NxStudioActionToolTip = HasPixelShift
                        ? "像素变化素材目录已不存在或所属磁盘未连接"
                        : "";
                }
            }
        }

        private bool _darkTheme;
        private readonly string _historyFilePath;
        private readonly bool _hasTranscoderLinkage;
        private readonly string _transcoderExePath;
        private readonly string _customTranscodeOutDir;
        private readonly bool _autoStartTranscode;
        private string _nxStudioExePath;
        private readonly Action<string> _logCallback;
        private readonly Action<string, string> _useTargetDirCallback;
        private readonly WindowBoundsState _initialBounds;
        private readonly Action<WindowBoundsState> _saveBoundsCallback;
        private ManifestAuditWindow _openAuditWindow;
        private List<CardArchiveRecord> _rawRecords = new List<CardArchiveRecord>();
        private List<HistoryDisplayRow> _allRows = new List<HistoryDisplayRow>();
        private long _grandTotalBytes = 0;
        private string _activeFilter = "all";
        private bool _isHeatmapExpanded = false;
        private int? _selectedHeatmapYear = null;
        private DateTime? _selectedDateFilter = null;
        private readonly Dictionary<DateTime, Border> _heatmapCellBorders = new Dictionary<DateTime, Border>();
        private readonly Dictionary<DateTime, int> _heatmapCellLevels = new Dictionary<DateTime, int>();

        private CancellationTokenSource _probeCts;
        private DispatcherTimer _probeHintTimer;
        private DispatcherTimer _bannerAutoHideTimer;
        private int _probeGeneration = 0;
        private int _probeTotalCount = 0;
        private int _probeCompletedCount = 0;
        private bool _isProbeCompleted = true;
        private bool _isClosed = false;

        public bool IsProbeCompleted
        {
            get { return _isProbeCompleted; }
        }

        public HistoryWindow(bool darkTheme)
            : this(darkTheme, null, false, "", "", false, null, null)
        {
        }

        public HistoryWindow(bool darkTheme, string customHistoryFilePath)
            : this(darkTheme, customHistoryFilePath, false, "", "", false, null, null)
        {
        }

        public HistoryWindow(
            bool darkTheme,
            string customHistoryFilePath,
            bool hasTranscoderLinkage,
            string transcoderExePath,
            string customTranscodeOutDir,
            bool autoStartTranscode,
            Action<string> logCallback)
            : this(darkTheme, customHistoryFilePath, hasTranscoderLinkage, transcoderExePath, customTranscodeOutDir, autoStartTranscode, logCallback, null)
        {
        }

        public HistoryWindow(
            bool darkTheme,
            string customHistoryFilePath,
            bool hasTranscoderLinkage,
            string transcoderExePath,
            string customTranscodeOutDir,
            bool autoStartTranscode,
            Action<string> logCallback,
            Action<string, string> useTargetDirCallback)
            : this(darkTheme, customHistoryFilePath, hasTranscoderLinkage, transcoderExePath, customTranscodeOutDir, autoStartTranscode, logCallback, useTargetDirCallback, null, null)
        {
        }

        public HistoryWindow(
            bool darkTheme,
            string customHistoryFilePath,
            bool hasTranscoderLinkage,
            string transcoderExePath,
            string customTranscodeOutDir,
            bool autoStartTranscode,
            Action<string> logCallback,
            Action<string, string> useTargetDirCallback,
            WindowBoundsState savedBounds,
            Action<WindowBoundsState> saveBoundsCallback)
            : this(darkTheme, customHistoryFilePath, hasTranscoderLinkage, transcoderExePath, customTranscodeOutDir, autoStartTranscode, logCallback, useTargetDirCallback, savedBounds, saveBoundsCallback, "")
        {
        }

        public HistoryWindow(
            bool darkTheme,
            string customHistoryFilePath,
            bool hasTranscoderLinkage,
            string transcoderExePath,
            string customTranscodeOutDir,
            bool autoStartTranscode,
            Action<string> logCallback,
            Action<string, string> useTargetDirCallback,
            WindowBoundsState savedBounds,
            Action<WindowBoundsState> saveBoundsCallback,
            string nxStudioExePath)
        {
            InitializeComponent();
            _darkTheme = darkTheme;
            _historyFilePath = string.IsNullOrWhiteSpace(customHistoryFilePath)
                ? IngestHistoryStore.GetHistoryFilePath()
                : customHistoryFilePath;
            _hasTranscoderLinkage = hasTranscoderLinkage;
            _transcoderExePath = transcoderExePath ?? "";
            _customTranscodeOutDir = customTranscodeOutDir ?? "";
            _autoStartTranscode = autoStartTranscode;
            _nxStudioExePath = nxStudioExePath ?? "";
            _logCallback = logCallback;
            _useTargetDirCallback = useTargetDirCallback;
            _initialBounds = savedBounds != null ? savedBounds.Clone() : null;
            _saveBoundsCallback = saveBoundsCallback;

            if (_initialBounds != null)
                Win11Backdrop.ApplySavedWindowBounds(this, _initialBounds);

            SourceInitialized += delegate
            {
                if (_initialBounds == null && WindowStartupLocation != WindowStartupLocation.Manual)
                    Win11Backdrop.ApplyInitialOrSavedWindowBounds(this, null, Owner);
                Win11Backdrop.ApplyWin11Theme(this, _darkTheme);
                UpdateWindowChromeForState();
            };
            Closing += HistoryWindow_Closing;
            Closed += HistoryWindow_Closed;

            LoadHistory();
        }

        private void HistoryWindow_Closing(object sender, CancelEventArgs e)
        {
            if (_saveBoundsCallback != null)
            {
                WindowBoundsState captured = Win11Backdrop.CaptureWindowBounds(this, _initialBounds);
                if (captured != null)
                {
                    try { _saveBoundsCallback(captured); } catch { }
                }
            }
        }

        public void RefreshTheme(bool darkTheme)
        {
            if (_isClosed) return;
            _darkTheme = darkTheme;
            try
            {
                Win11Backdrop.ApplyWin11Theme(this, _darkTheme);
            }
            catch { }
            if (_openAuditWindow != null)
                _openAuditWindow.RefreshTheme(_darkTheme);
            if (_isHeatmapExpanded)
                RenderHeatmap();
        }

        public void RefreshAccentVisuals()
        {
            if (_isClosed) return;
            if (_isHeatmapExpanded)
                RenderHeatmap();
        }

        private void MinimizeCaptionBtn_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void MaximizeCaptionBtn_Click(object sender, RoutedEventArgs e)
        {
            WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
            UpdateWindowChromeForState();
        }

        private void CloseCaptionBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void HistoryWindow_StateChanged(object sender, EventArgs e)
        {
            UpdateWindowChromeForState();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
            {
                if (!_isClosed)
                {
                    UpdateWindowChromeForState();
                    try { Win11Backdrop.ApplyWin11Theme(this, _darkTheme); } catch { }
                }
            }));
        }

        private void UpdateWindowChromeForState()
        {
            Win11Backdrop.SyncCustomChromeWindowState(this, RootGrid, WindowChromeHost, MaximizeCaptionBtn, MaximizeCaptionGlyph);
        }

        public void RefreshHistory()
        {
            if (_isClosed) return;
            LoadHistory();
        }

        public void RefreshNxStudioExePath(string nxStudioExePath)
        {
            if (_isClosed) return;
            _nxStudioExePath = nxStudioExePath ?? "";
            bool hasNxStudio = !string.IsNullOrEmpty(NxStudioBridge.ResolveConfiguredExePath(_nxStudioExePath));
            for (int i = 0; i < _allRows.Count; i++)
            {
                HistoryDisplayRow row = _allRows[i];
                if (row == null) continue;
                bool canLaunch = hasNxStudio && row.TargetDirExists && !string.IsNullOrEmpty(row.NxStudioLaunchTarget);
                row.CanLaunchNxStudio = canLaunch;
                if (canLaunch)
                {
                    row.NxStudioActionToolTip = string.Format(
                        "在 Nikon NX Studio 中打开像素变化拍摄素材（{0} 张）\n定位：{1}",
                        Math.Max(1, row.PixelShiftCount), row.NxStudioLaunchTarget);
                }
            }
        }

        private void HistoryWindow_Closed(object sender, EventArgs e)
        {
            _isClosed = true;
            if (_openAuditWindow != null)
            {
                ManifestAuditWindow aw = _openAuditWindow;
                _openAuditWindow = null;
                try { aw.Close(); } catch { }
            }
            if (_bannerAutoHideTimer != null) _bannerAutoHideTimer.Stop();
            CancelPendingProbes();
        }

        private void HistoryWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (SearchBox != null && SearchBox.IsKeyboardFocusWithin && !string.IsNullOrEmpty(SearchBox.Text))
                {
                    SearchBox.Text = "";
                    e.Handled = true;
                    return;
                }
                if (_selectedDateFilter.HasValue)
                {
                    _selectedDateFilter = null;
                    UpdateSelectedDateChip();
                    UpdateHeatmapSelectionVisuals();
                    ApplyFilterAndBind();
                    e.Handled = true;
                    return;
                }
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (SearchBox != null)
                {
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                    e.Handled = true;
                }
            }
        }

        private void CancelPendingProbes()
        {
            if (_probeHintTimer != null)
            {
                _probeHintTimer.Stop();
            }
            if (_probeCts != null)
            {
                try { _probeCts.Cancel(); } catch { }
                try { _probeCts.Dispose(); } catch { }
                _probeCts = null;
            }
            if (ProbeStatusText != null)
            {
                ProbeStatusText.Visibility = Visibility.Collapsed;
                ProbeStatusText.Text = "";
            }
        }

        internal void WaitForProbeForSmoke(int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(200, timeoutMs));
            while (!_isProbeCompleted && !_isClosed && DateTime.UtcNow < deadline)
            {
                DispatcherFrame frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new DispatcherOperationCallback(delegate(object arg)
                    {
                        ((DispatcherFrame)arg).Continue = false;
                        return null;
                    }),
                    frame);
                Dispatcher.PushFrame(frame);
                Thread.Sleep(15);
            }
        }

        private static string ExtractProjectTitle(string targetDir)
        {
            if (string.IsNullOrWhiteSpace(targetDir)) return "未命名归档";
            string trimmed = targetDir.Trim().TrimEnd('\\', '/');
            if (trimmed.Length == 0) return targetDir.Trim();
            if (trimmed.Length == 2 && trimmed[1] == ':')
                return trimmed + "\\";
            try
            {
                string leaf = Path.GetFileName(trimmed);
                if (!string.IsNullOrEmpty(leaf))
                    return leaf;
            }
            catch { }
            return trimmed;
        }

        internal void SetHeatmapExpandedForSmoke(bool expanded, DateTime? selectedDate)
        {
            _isHeatmapExpanded = expanded;
            _selectedDateFilter = selectedDate.HasValue ? (DateTime?)selectedDate.Value.Date : null;
            if (HeatmapPanelBorder != null)
                HeatmapPanelBorder.Visibility = _isHeatmapExpanded ? Visibility.Visible : Visibility.Collapsed;
            if (TotalBytesBadge != null)
                TotalBytesBadge.Tag = _isHeatmapExpanded ? "active" : null;
            if (_isHeatmapExpanded)
                RenderHeatmap();
            UpdateSelectedDateChip();
            ApplyFilterAndBind();
        }

        private void LoadHistory()
        {
            CancelPendingProbes();
            _probeGeneration++;
            int generation = _probeGeneration;

            List<CardArchiveRecord> records = IngestHistoryStore.LoadAllRecordsFromFile(_historyFilePath);
            _rawRecords = records ?? new List<CardArchiveRecord>();
            _allRows = new List<HistoryDisplayRow>(_rawRecords.Count);

            long grandBytes = 0;
            foreach (CardArchiveRecord rec in _rawRecords)
            {
                if (rec == null) continue;
                long recBytes = Math.Max(0, rec.TotalBytes);
                grandBytes += recBytes;
                _allRows.Add(BuildInitialDisplayRow(rec));
            }
            _grandTotalBytes = grandBytes;

            ClearAllBtn.IsEnabled = _allRows.Count > 0;
            if (CleanInvalidBtn != null)
                CleanInvalidBtn.Visibility = Visibility.Collapsed;

            if (_isHeatmapExpanded)
                RenderHeatmap();

            ApplyFilterAndBind();
            StartAsyncProbeForRows(new List<HistoryDisplayRow>(_allRows), generation);
        }

        private HistoryDisplayRow BuildInitialDisplayRow(CardArchiveRecord rec)
        {
            string statusCode = rec.ResultStatusCode;
            string statusLabel = "已完成";
            if (statusCode == "aborted") statusLabel = "已中止";
            else if (statusCode == "error") statusLabel = "含异常";

            string modeLabel = rec.IsCutMode ? "安全剪切" : "安全复制";
            string statusDotTip = statusLabel + " · " + modeLabel;

            List<string> statParts = new List<string>();
            bool hasDetailedCounts = rec.SuccessCount > 0 || rec.SkippedCount > 0 || rec.ProtectedKeptCount > 0
                || rec.ErrorCount > 0 || rec.SecondaryErrorCount > 0 || rec.WasAborted;
            if (hasDetailedCounts)
            {
                statParts.Add(string.Format("写入 {0}", rec.SuccessCount));
                if (rec.SkippedCount > 0)
                    statParts.Add(string.Format("跳过 {0}", rec.SkippedCount));
                if (rec.ProtectedKeptCount > 0)
                    statParts.Add(string.Format("保留加锁 {0}", rec.ProtectedKeptCount));
                int totalErr = rec.ErrorCount + rec.SecondaryErrorCount;
                if (totalErr > 0)
                    statParts.Add(string.Format("异常 {0}", totalErr));
            }
            else
            {
                statParts.Add(string.Format("共 {0} 个素材", rec.FileCount));
            }

            string sizePart = FormatUtilities.FormatBytes(rec.TotalBytes);
            string durPart = rec.ElapsedSeconds > 0.05
                ? (" · " + FormatCompactDuration(rec.ElapsedSeconds))
                : "";
            string avgSpeedText = FormatUtilities.FormatHistoryAverageSpeed(rec.TotalBytes, rec.ElapsedSeconds);
            string speedTip = string.IsNullOrEmpty(avgSpeedText)
                ? modeLabel
                : string.Format("传输平均速率 {0} · {1}", avgSpeedText, modeLabel);

            string targetDir = rec.TargetProjectDir ?? "";
            string secDir = rec.TargetSecondaryDir ?? "";
            string sourceDir = rec.SourceDir ?? "";
            string reportPath = rec.ReportPath ?? "";

            DateTime localDt = rec.ArchivedAtLocal;
            string timeText = localDt > DateTime.MinValue
                ? localDt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                : "未知时间";

            string metaPrefix = timeText;
            if (!string.IsNullOrWhiteSpace(sourceDir))
                metaPrefix = metaPrefix + " · 源卡 ";

            return new HistoryDisplayRow
            {
                Record = rec,
                ProjectTitle = ExtractProjectTitle(targetDir),
                TimeText = timeText,
                StatusCode = statusCode,
                StatusLabel = statusLabel,
                StatusDotToolTip = statusDotTip,
                IsCutMode = rec.IsCutMode,
                ModeLabel = modeLabel,
                HasSecondary = rec.HasSecondary,
                IsRetryBatch = rec.IsRetryBatch,
                StatsSummary = string.Join(" · ", statParts.ToArray()),
                SizeAndDurationText = sizePart + durPart,
                AvgSpeedText = avgSpeedText,
                SpeedToolTip = speedTip,
                MetaPrefixText = metaPrefix,
                SourceDir = sourceDir,
                HasSourceDir = !string.IsNullOrWhiteSpace(sourceDir),
                TargetProjectDir = targetDir,
                TargetSecondaryDir = secDir,
                TargetPathCopyToolTip = !string.IsNullOrWhiteSpace(targetDir) ? ("点击复制路径\n" + targetDir) : "",
                SecondaryPathCopyToolTip = !string.IsNullOrWhiteSpace(secDir) ? ("点击复制副盘路径\n" + secDir) : "",
                SourcePathCopyToolTip = !string.IsNullOrWhiteSpace(sourceDir) ? ("点击复制源卡路径\n" + sourceDir) : "",
                SecondaryStatusNote = "",
                TargetDirExists = false,
                TargetDirActionToolTip = !string.IsNullOrWhiteSpace(targetDir) ? "正在后台检测目标目录状态..." : "未记录目标目录",
                SecondaryDirExists = false,
                SecondaryDirActionToolTip = !string.IsNullOrWhiteSpace(secDir) ? "正在后台检测副盘目录状态..." : "未记录副盘目录",
                ReportPath = reportPath,
                HasReportPath = !string.IsNullOrWhiteSpace(reportPath),
                ReportFileExists = false,
                ReportActionToolTip = !string.IsNullOrWhiteSpace(reportPath) ? "正在后台检测校验清单状态..." : "未记录校验清单",
                ShowTranscodeButton = false,
                CanLaunchTranscode = false,
                TranscodeActionToolTip = "",
                ArchiveStatusCode = "",
                ArchiveStatusLabel = "",
                ArchiveStatusToolTip = "",
                IsStaleOnOnlineDisk = false,
                TranscodeInputPaths = new List<string>(),
                DetectedVideoRawCount = rec.VideoRawCount,
                PixelShiftCount = Math.Max(0, rec.PixelShiftCount),
                CanLaunchNxStudio = false,
                NxStudioLaunchTarget = "",
                NxStudioActionToolTip = "",
                TotalBytes = Math.Max(0, rec.TotalBytes)
            };
        }

        private void StartAsyncProbeForRows(List<HistoryDisplayRow> rows, int generation)
        {
            if (rows == null || rows.Count == 0)
            {
                _isProbeCompleted = true;
                UpdateCleanInvalidButtonState();
                return;
            }

            _isProbeCompleted = false;
            _probeTotalCount = rows.Count;
            _probeCompletedCount = 0;

            CancellationTokenSource cts = new CancellationTokenSource();
            _probeCts = cts;
            CancellationToken token = cts.Token;

            // Delay showing subtle "probing..." header hint by 180 ms so fast local SSDs never flash
            if (_probeHintTimer == null)
            {
                _probeHintTimer = new DispatcherTimer();
                _probeHintTimer.Interval = TimeSpan.FromMilliseconds(180);
                _probeHintTimer.Tick += delegate
                {
                    if (_probeHintTimer != null) _probeHintTimer.Stop();
                    if (!_isClosed && !_isProbeCompleted && ProbeStatusText != null)
                    {
                        ProbeStatusText.Text = string.Format("检测目录 ({0}/{1})...", _probeCompletedCount, _probeTotalCount);
                        ProbeStatusText.Visibility = Visibility.Visible;
                    }
                };
            }
            _probeHintTimer.Stop();
            _probeHintTimer.Start();

            bool probeTranscoder = _hasTranscoderLinkage;
            bool hasNxStudioLinkage = !string.IsNullOrEmpty(NxStudioBridge.ResolveConfiguredExePath(_nxStudioExePath));
            string customOutDir = _customTranscodeOutDir;

            Task.Run(delegate
            {
                HistoryPathProbeSession session = new HistoryPathProbeSession();
                ParallelOptions po = new ParallelOptions();
                po.MaxDegreeOfParallelism = Math.Min(4, Math.Max(2, Environment.ProcessorCount));
                po.CancellationToken = token;

                try
                {
                    Parallel.ForEach(rows, po, delegate(HistoryDisplayRow row)
                    {
                        if (token.IsCancellationRequested || _isClosed) return;
                        HistoryRecordProbeResult probe = session.ProbeRecord(row.Record, probeTranscoder, true, token);
                        if (token.IsCancellationRequested || _isClosed) return;

                        int done = Interlocked.Increment(ref _probeCompletedCount);
                        try
                        {
                            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                            {
                                if (_isClosed || generation != _probeGeneration) return;
                                row.ApplyProbeResult(probe, probeTranscoder, customOutDir, hasNxStudioLinkage);
                                if (ProbeStatusText != null && ProbeStatusText.Visibility == Visibility.Visible)
                                {
                                    ProbeStatusText.Text = string.Format("检测目录 ({0}/{1})...", done, _probeTotalCount);
                                }
                            }));
                        }
                        catch { }
                    });
                }
                catch (OperationCanceledException) { }
                catch { }
                finally
                {
                    try
                    {
                        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                        {
                            if (_isClosed || generation != _probeGeneration) return;
                            if (_probeHintTimer != null) _probeHintTimer.Stop();
                            _isProbeCompleted = true;
                            if (ProbeStatusText != null)
                            {
                                ProbeStatusText.Visibility = Visibility.Collapsed;
                                ProbeStatusText.Text = "";
                            }
                            UpdateCleanInvalidButtonState();
                        }));
                    }
                    catch { }
                }
            });
        }

        private void UpdateCleanInvalidButtonState()
        {
            if (CleanInvalidBtn == null) return;
            if (!_isProbeCompleted)
            {
                CleanInvalidBtn.Visibility = Visibility.Collapsed;
                return;
            }
            int staleCount = 0;
            for (int i = 0; i < _allRows.Count; i++)
            {
                if (_allRows[i].IsStaleOnOnlineDisk)
                    staleCount++;
            }
            if (staleCount > 0)
            {
                CleanInvalidBtn.Content = string.Format("清理失效 ({0})", staleCount);
                CleanInvalidBtn.ToolTip = string.Format(
                    "清理 {0} 条已失效记录\n仅清理当前已连接磁盘上目录或归档文件已移除的记录，不会影响未连接的外置硬盘记录。",
                    staleCount);
                CleanInvalidBtn.Visibility = Visibility.Visible;
            }
            else
            {
                CleanInvalidBtn.Visibility = Visibility.Collapsed;
            }
        }

        private static string FormatCompactDuration(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
                return "--";
            if (seconds < 60.0) return string.Format(CultureInfo.InvariantCulture, "{0:0.0}s", seconds);
            int total = (int)Math.Round(seconds);
            if (total < 3600) return string.Format("{0}m{1:00}s", total / 60, total % 60);
            return string.Format("{0}h{1:00}m", total / 3600, (total % 3600) / 60);
        }

        private void ApplyFilterAndBind()
        {
            if (HistoryListBox == null) return;
            string q = SearchBox != null ? SearchBox.Text.Trim() : "";
            if (SearchPlaceholderText != null)
                SearchPlaceholderText.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
            if (SearchClearBtn != null)
                SearchClearBtn.Visibility = string.IsNullOrEmpty(q) ? Visibility.Collapsed : Visibility.Visible;

            bool isFiltered = !string.Equals(_activeFilter, "all", StringComparison.Ordinal)
                || !string.IsNullOrEmpty(q)
                || _selectedDateFilter.HasValue;
            List<HistoryDisplayRow> filtered = new List<HistoryDisplayRow>();
            long filteredBytes = 0;
            foreach (HistoryDisplayRow row in _allRows)
            {
                if (_activeFilter == "copy" && row.IsCutMode) continue;
                if (_activeFilter == "cut" && !row.IsCutMode) continue;
                if (_activeFilter == "issue" && row.StatusCode == "success") continue;

                if (_selectedDateFilter.HasValue)
                {
                    if (row.Record == null || row.Record.ArchivedAtLocal <= DateTime.MinValue ||
                        row.Record.ArchivedAtLocal.Date != _selectedDateFilter.Value.Date)
                        continue;
                }

                if (!string.IsNullOrEmpty(q))
                {
                    bool hit = (row.ProjectTitle != null && row.ProjectTitle.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (row.TargetProjectDir != null && row.TargetProjectDir.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (row.TargetSecondaryDir != null && row.TargetSecondaryDir.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (row.SourceDir != null && row.SourceDir.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (row.TimeText != null && row.TimeText.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (row.StatusLabel != null && row.StatusLabel.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (row.ModeLabel != null && row.ModeLabel.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (row.ArchiveStatusLabel != null && row.ArchiveStatusLabel.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (!hit) continue;
                }
                filtered.Add(row);
                filteredBytes += row.TotalBytes;
            }

            string heatmapToggleHint = _isHeatmapExpanded
                ? "点击收起导卡足迹热力图"
                : "点击展开导卡足迹热力图";
            if (isFiltered)
            {
                TotalCountBadgeText.Text = string.Format("显示 {0} / {1} 条", filtered.Count, _allRows.Count);
                TotalBytesBadgeText.Text = "筛选 " + FormatUtilities.FormatBytes(filteredBytes);
                if (TotalCountBadge != null)
                    TotalCountBadge.ToolTip = string.Format("当前筛选匹配 {0} 条（本地全部共 {1} 条记录）", filtered.Count, _allRows.Count);
                if (TotalBytesBadge != null)
                    TotalBytesBadge.ToolTip = string.Format("当前筛选容量 {0}（全部累计 {1}）\n{2}",
                        FormatUtilities.FormatBytes(filteredBytes), FormatUtilities.FormatBytes(_grandTotalBytes), heatmapToggleHint);
            }
            else
            {
                TotalCountBadgeText.Text = string.Format("共 {0} 条记录", _allRows.Count);
                TotalBytesBadgeText.Text = "累计 " + FormatUtilities.FormatBytes(_grandTotalBytes);
                if (TotalCountBadge != null) TotalCountBadge.ToolTip = null;
                if (TotalBytesBadge != null) TotalBytesBadge.ToolTip = heatmapToggleHint;
            }

            HistoryListBox.ItemsSource = filtered;
            bool isEmpty = filtered.Count == 0;
            if (EmptyStateBorder != null)
                EmptyStateBorder.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            if (isEmpty && EmptyStateTitleText != null && EmptyStateDescText != null)
            {
                if (_allRows.Count == 0)
                {
                    EmptyStateTitleText.Text = "暂无传输历史记录";
                    EmptyStateDescText.Text = "完成安全复制或安全剪切归档后，系统会自动在此留档批次摘要与校验清单入口。";
                }
                else
                {
                    EmptyStateTitleText.Text = "没有匹配的传输记录";
                    EmptyStateDescText.Text = "可切换上方筛选条件或清空搜索关键词查看全部历史记录。";
                }
            }
        }

        private void ShowFeedbackBanner(string message, bool autoHide, bool isError = false)
        {
            if (HistoryActionBannerText == null || HistoryActionBanner == null) return;
            HistoryActionBanner.SetResourceReference(Border.BackgroundProperty, isError ? "DangerBgBrush" : "SuccessBgBrush");
            HistoryActionBanner.SetResourceReference(Border.BorderBrushProperty, isError ? "DangerFgBrush" : "SuccessFgBrush");
            if (HistoryActionBannerIcon != null)
            {
                HistoryActionBannerIcon.Text = isError ? "\uE7BA" : "\uE73E";
                HistoryActionBannerIcon.SetResourceReference(TextBlock.ForegroundProperty, isError ? "DangerFgBrush" : "SuccessFgBrush");
            }
            HistoryActionBannerText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "DangerFgBrush" : "SuccessFgBrush");
            HistoryActionBannerText.Text = message;
            HistoryActionBanner.Visibility = Visibility.Visible;

            if (_bannerAutoHideTimer != null)
                _bannerAutoHideTimer.Stop();

            if (autoHide)
            {
                if (_bannerAutoHideTimer == null)
                {
                    _bannerAutoHideTimer = new DispatcherTimer();
                    _bannerAutoHideTimer.Interval = TimeSpan.FromSeconds(3.0);
                    _bannerAutoHideTimer.Tick += delegate
                    {
                        if (_bannerAutoHideTimer != null) _bannerAutoHideTimer.Stop();
                        if (!_isClosed && HistoryActionBanner != null)
                            HistoryActionBanner.Visibility = Visibility.Collapsed;
                    };
                }
                _bannerAutoHideTimer.Start();
            }
        }

        private void CopyPathToClipboard(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                Clipboard.SetDataObject(path, true);
                ShowFeedbackBanner("已复制路径：" + path, true);
            }
            catch { }
        }

        private void CardMenuBtn_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn == null) return;
            ContextMenu cm = TryFindResource("HistoryCardContextMenu") as ContextMenu;
            if (cm == null) return;
            cm.PlacementTarget = btn;
            cm.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            cm.VerticalOffset = -8;
            cm.IsOpen = true;
            e.Handled = true;
        }

        private static HistoryDisplayRow GetContextRow(object sender)
        {
            MenuItem mi = sender as MenuItem;
            ContextMenu cm = mi != null ? mi.Parent as ContextMenu : (sender as ContextMenu);
            if (cm == null) return null;
            FrameworkElement fe = cm.PlacementTarget as FrameworkElement;
            return fe != null ? fe.Tag as HistoryDisplayRow : null;
        }

        private void CardContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            ContextMenu cm = sender as ContextMenu;
            HistoryDisplayRow row = GetContextRow(cm);
            if (cm == null || row == null) return;

            bool hasSecondarySection = row.HasSecondary || row.ReportFileExists || row.HasSourceDir;
            bool hasNxStudioConfigured = !string.IsNullOrEmpty(NxStudioBridge.ResolveConfiguredExePath(_nxStudioExePath));
            foreach (object item in cm.Items)
            {
                FrameworkElement fe = item as FrameworkElement;
                if (fe == null) continue;
                string tag = fe.Tag as string;
                if (string.IsNullOrEmpty(tag)) continue;

                if (tag == "open_target")
                    fe.IsEnabled = row.TargetDirExists;
                else if (tag == "open_nx_studio")
                {
                    fe.Visibility = (hasNxStudioConfigured && row.HasPixelShift) ? Visibility.Visible : Visibility.Collapsed;
                    fe.IsEnabled = row.CanLaunchNxStudio;
                }
                else if (tag == "use_target")
                {
                    fe.Visibility = _useTargetDirCallback != null ? Visibility.Visible : Visibility.Collapsed;
                    fe.IsEnabled = row.TargetDirExists && _useTargetDirCallback != null;
                }
                else if (tag == "audit_primary")
                {
                    MenuItem miAudit = fe as MenuItem;
                    if (miAudit != null)
                        miAudit.Header = row.HasSecondary ? "复核主盘校验清单（SHA-256 体检）" : "复核校验清单（SHA-256 体检）";
                    fe.IsEnabled = row.TargetDirExists;
                }
                else if (tag == "copy_target")
                    fe.IsEnabled = !string.IsNullOrWhiteSpace(row.TargetProjectDir);
                else if (tag == "sec_sep")
                    fe.Visibility = hasSecondarySection ? Visibility.Visible : Visibility.Collapsed;
                else if (tag == "open_secondary")
                {
                    fe.Visibility = row.HasSecondary ? Visibility.Visible : Visibility.Collapsed;
                    fe.IsEnabled = row.SecondaryDirExists;
                }
                else if (tag == "audit_secondary")
                {
                    fe.Visibility = row.HasSecondary ? Visibility.Visible : Visibility.Collapsed;
                    fe.IsEnabled = row.SecondaryDirExists;
                }
                else if (tag == "copy_secondary")
                    fe.Visibility = row.HasSecondary ? Visibility.Visible : Visibility.Collapsed;
                else if (tag == "open_report")
                {
                    fe.Visibility = row.HasReportPath ? Visibility.Visible : Visibility.Collapsed;
                    fe.IsEnabled = row.ReportFileExists;
                }
                else if (tag == "copy_source")
                    fe.Visibility = row.HasSourceDir ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private async void CtxOpenTarget_Click(object sender, RoutedEventArgs e)
        {
            HistoryDisplayRow row = GetContextRow(sender);
            if (row != null) await OpenFolderInExplorerAsync(row.TargetProjectDir);
        }

        private async void CtxOpenNxStudio_Click(object sender, RoutedEventArgs e)
        {
            HistoryDisplayRow row = GetContextRow(sender);
            if (row != null) await OpenPixelShiftInNxStudioForRowAsync(row);
        }

        private async void OpenInNxStudioBtn_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            HistoryDisplayRow row = btn != null ? btn.Tag as HistoryDisplayRow : null;
            if (row != null) await OpenPixelShiftInNxStudioForRowAsync(row);
        }

        private async Task OpenPixelShiftInNxStudioForRowAsync(HistoryDisplayRow row)
        {
            if (row == null) return;
            string exePath = NxStudioBridge.ResolveConfiguredExePath(_nxStudioExePath);
            if (string.IsNullOrEmpty(exePath))
                return;

            string targetDir = row.TargetProjectDir ?? "";
            string recPsDir = row.Record != null ? (row.Record.PixelShiftTargetDir ?? "") : "";
            string recSample = row.Record != null ? (row.Record.PixelShiftSampleFile ?? "") : "";
            int recCount = row.Record != null ? row.Record.PixelShiftCount : row.PixelShiftCount;

            string resolvedTarget = await Task.Run(delegate
            {
                int liveCnt;
                string liveTarget;
                if (NxStudioBridge.FindProjectPixelShiftTarget(targetDir, recPsDir, recSample, recCount, out liveCnt, out liveTarget))
                    return liveTarget;
                return "";
            });
            if (_isClosed) return;

            if (string.IsNullOrEmpty(resolvedTarget))
            {
                MessageBox.Show(this,
                    "未找到可用的像素变化拍摄素材（目录可能已移除或外置磁盘未连接）：\n" + targetDir,
                    "无法在 NX Studio 中打开", MessageBoxButton.OK, MessageBoxImage.Information);
                LoadHistory();
                return;
            }

            string err;
            if (NxStudioBridge.LaunchInNxStudio(_nxStudioExePath, resolvedTarget, false, out err))
            {
                string msg = "已在 Nikon NX Studio 中打开像素变化素材：" + Path.GetFileName(resolvedTarget);
                ShowFeedbackBanner(msg, true);
                if (_logCallback != null)
                    _logCallback("[NX Studio] " + msg + " (" + resolvedTarget + ")");
            }
            else
            {
                MessageBox.Show(this, err, "无法启动 Nikon NX Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void CtxUseAsTarget_Click(object sender, RoutedEventArgs e)
        {
            HistoryDisplayRow row = GetContextRow(sender);
            if (row == null || _useTargetDirCallback == null || !row.TargetDirExists) return;
            _useTargetDirCallback(row.TargetProjectDir, row.SecondaryDirExists ? row.TargetSecondaryDir : "");
            Close();
        }

        private void CtxAuditPrimary_Click(object sender, RoutedEventArgs e)
        {
            HistoryDisplayRow row = GetContextRow(sender);
            if (row == null || !row.TargetDirExists) return;
            OpenManifestAuditWindow(row.ProjectTitle, row.TargetProjectDir, row.ReportPath, false);
        }

        private void CtxAuditSecondary_Click(object sender, RoutedEventArgs e)
        {
            HistoryDisplayRow row = GetContextRow(sender);
            if (row == null || !row.SecondaryDirExists) return;
            string secReport = row.Record != null ? (row.Record.SecondaryReportPath ?? "") : "";
            OpenManifestAuditWindow(row.ProjectTitle, row.TargetSecondaryDir, secReport, true);
        }

        private void OpenManifestAuditWindow(string projectTitle, string targetDir, string recordedReportPath, bool isSecondaryDisk)
        {
            if (_isClosed || string.IsNullOrWhiteSpace(targetDir)) return;
            if (_openAuditWindow != null)
            {
                ManifestAuditWindow prev = _openAuditWindow;
                _openAuditWindow = null;
                try { prev.Close(); } catch { }
            }

            ManifestAuditWindow win = new ManifestAuditWindow(
                _darkTheme,
                projectTitle,
                targetDir,
                recordedReportPath,
                isSecondaryDisk,
                _logCallback);
            win.Owner = this;
            _openAuditWindow = win;
            win.Closed += delegate
            {
                if (_openAuditWindow == win)
                    _openAuditWindow = null;
            };
            win.Show();
        }

        private void CtxCopyTarget_Click(object sender, RoutedEventArgs e)
        {
            HistoryDisplayRow row = GetContextRow(sender);
            if (row != null) CopyPathToClipboard(row.TargetProjectDir);
        }

        private async void CtxOpenSecondary_Click(object sender, RoutedEventArgs e)
        {
            HistoryDisplayRow row = GetContextRow(sender);
            if (row != null) await OpenFolderInExplorerAsync(row.TargetSecondaryDir);
        }

        private void CtxCopySecondary_Click(object sender, RoutedEventArgs e)
        {
            HistoryDisplayRow row = GetContextRow(sender);
            if (row != null) CopyPathToClipboard(row.TargetSecondaryDir);
        }

        private async void CtxOpenReport_Click(object sender, RoutedEventArgs e)
        {
            HistoryDisplayRow row = GetContextRow(sender);
            if (row != null) await OpenReportForRowAsync(row);
        }

        private void CtxCopySource_Click(object sender, RoutedEventArgs e)
        {
            HistoryDisplayRow row = GetContextRow(sender);
            if (row != null) CopyPathToClipboard(row.SourceDir);
        }

        private void CtxDelete_Click(object sender, RoutedEventArgs e)
        {
            HistoryDisplayRow row = GetContextRow(sender);
            DeleteSingleRow(row);
        }

        private void ToggleHeatmapBtn_Click(object sender, RoutedEventArgs e)
        {
            SetHeatmapExpanded(!_isHeatmapExpanded);
        }

        private void CloseHeatmapBtn_Click(object sender, RoutedEventArgs e)
        {
            SetHeatmapExpanded(false);
        }

        private void ClearSelectedDateBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!_selectedDateFilter.HasValue) return;
            _selectedDateFilter = null;
            UpdateSelectedDateChip();
            UpdateHeatmapSelectionVisuals();
            ApplyFilterAndBind();
        }

        private void SetHeatmapExpanded(bool expanded)
        {
            _isHeatmapExpanded = expanded;
            if (!_isHeatmapExpanded && _selectedDateFilter.HasValue)
            {
                _selectedDateFilter = null;
                UpdateSelectedDateChip();
            }
            if (HeatmapPanelBorder != null)
                HeatmapPanelBorder.Visibility = _isHeatmapExpanded ? Visibility.Visible : Visibility.Collapsed;
            if (TotalBytesBadge != null)
                TotalBytesBadge.Tag = _isHeatmapExpanded ? "active" : null;

            if (_isHeatmapExpanded)
                RenderHeatmap();

            ApplyFilterAndBind();
        }

        private void UpdateSelectedDateChip()
        {
            if (SelectedDateChipBtn == null || SelectedDateChipText == null) return;
            if (_selectedDateFilter.HasValue)
            {
                SelectedDateChipText.Text = "已筛 " + _selectedDateFilter.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                SelectedDateChipBtn.Visibility = Visibility.Visible;
            }
            else
            {
                SelectedDateChipBtn.Visibility = Visibility.Collapsed;
            }
        }

        private static Color BlendRgb(Color a, Color b, double t)
        {
            if (t < 0.0) t = 0.0;
            if (t > 1.0) t = 1.0;
            byte r = (byte)Math.Round(a.R + (b.R - a.R) * t);
            byte g = (byte)Math.Round(a.G + (b.G - a.G) * t);
            byte bl = (byte)Math.Round(a.B + (b.B - a.B) * t);
            return Color.FromRgb(r, g, bl);
        }

        private Brush[] BuildHeatmapLevelBrushes()
        {
            Color accent = _darkTheme ? Color.FromRgb(232, 168, 68) : Color.FromRgb(0, 103, 192);
            object accentObj = TryFindResource("AccentBrush");
            SolidColorBrush accentSolid = accentObj as SolidColorBrush;
            if (accentSolid != null)
            {
                accent = Color.FromRgb(accentSolid.Color.R, accentSolid.Color.G, accentSolid.Color.B);
            }
            else
            {
                LinearGradientBrush accentGrad = accentObj as LinearGradientBrush;
                if (accentGrad != null && accentGrad.GradientStops != null && accentGrad.GradientStops.Count > 0)
                {
                    Color midCol = accentGrad.GradientStops[accentGrad.GradientStops.Count / 2].Color;
                    accent = Color.FromRgb(midCol.R, midCol.G, midCol.B);
                }
            }
            Color cardBase = _darkTheme
                ? Color.FromRgb(43, 45, 48)
                : Color.FromRgb(255, 255, 255);
            Color emptyColor = _darkTheme
                ? Color.FromRgb(34, 37, 42)
                : Color.FromRgb(235, 238, 242);

            double[] stops = _darkTheme
                ? new double[] { 0.28, 0.50, 0.75, 1.00 }
                : new double[] { 0.22, 0.45, 0.72, 1.00 };

            Brush[] brushes = new Brush[5];
            brushes[0] = new SolidColorBrush(emptyColor);
            for (int lv = 1; lv <= 4; lv++)
            {
                SolidColorBrush br = new SolidColorBrush(BlendRgb(cardBase, accent, stops[lv - 1]));
                br.Freeze();
                brushes[lv] = br;
            }
            brushes[0].Freeze();
            return brushes;
        }

        private Brush GetEmptyCellBorderBrush()
        {
            SolidColorBrush b = new SolidColorBrush(_darkTheme
                ? Color.FromArgb(24, 255, 255, 255)
                : Color.FromArgb(18, 0, 0, 0));
            b.Freeze();
            return b;
        }

        private static string FormatChineseDayOfWeek(DayOfWeek dow)
        {
            switch (dow)
            {
                case DayOfWeek.Monday: return "周一";
                case DayOfWeek.Tuesday: return "周二";
                case DayOfWeek.Wednesday: return "周三";
                case DayOfWeek.Thursday: return "周四";
                case DayOfWeek.Friday: return "周五";
                case DayOfWeek.Saturday: return "周六";
                default: return "周日";
            }
        }

        private void RebuildHeatmapYearSwitcher()
        {
            if (HeatmapYearPanel == null) return;
            HeatmapYearPanel.Children.Clear();

            List<int> years = HistoryHeatmapBuilder.GetAvailableYears(_rawRecords);
            bool showSwitcher = years.Count >= 2 || (years.Count == 1 && years[0] != DateTime.Now.Year);
            if (!showSwitcher)
            {
                _selectedHeatmapYear = null;
                return;
            }

            if (_selectedHeatmapYear.HasValue && !years.Contains(_selectedHeatmapYear.Value))
                _selectedHeatmapYear = null;

            AddYearPillButton("近12月", null);
            int maxYears = Math.Min(4, years.Count);
            for (int i = 0; i < maxYears; i++)
            {
                int yr = years[i];
                AddYearPillButton(yr.ToString(CultureInfo.InvariantCulture), yr);
            }
        }

        private void AddYearPillButton(string label, int? yearValue)
        {
            bool active = (_selectedHeatmapYear == yearValue);
            Button btn = new Button();
            btn.Content = label;
            btn.Padding = new Thickness(7, 2, 7, 2);
            btn.Margin = new Thickness(0, 0, 3, 0);
            btn.FontSize = 10.5;
            btn.Cursor = Cursors.Hand;
            btn.Focusable = false;
            btn.BorderThickness = new Thickness(1);
            btn.Foreground = active
                ? (TryFindResource("InfoFgBrush") as Brush ?? Brushes.White)
                : (TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gray);
            btn.Background = active
                ? (TryFindResource("InfoBgBrush") as Brush ?? Brushes.Transparent)
                : Brushes.Transparent;
            btn.BorderBrush = active
                ? (TryFindResource("AccentSoftBorderBrush") as Brush ?? Brushes.Transparent)
                : (TryFindResource("BorderHairlineBrush") as Brush ?? Brushes.Transparent);

            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            btn.Template = tpl;

            btn.Click += delegate
            {
                if (_selectedHeatmapYear == yearValue) return;
                _selectedHeatmapYear = yearValue;
                if (_selectedDateFilter.HasValue)
                {
                    _selectedDateFilter = null;
                    UpdateSelectedDateChip();
                    ApplyFilterAndBind();
                }
                RenderHeatmap();
            };
            HeatmapYearPanel.Children.Add(btn);
        }

        private void RenderHeatmap()
        {
            if (HeatmapCanvas == null) return;
            RebuildHeatmapYearSwitcher();

            HistoryHeatmapSummary summary = HistoryHeatmapBuilder.Build(_rawRecords, _selectedHeatmapYear, DateTime.Now);
            Brush[] levelBrushes = BuildHeatmapLevelBrushes();
            Brush emptyStroke = GetEmptyCellBorderBrush();
            Brush mutedText = TryFindResource("TextMutedBrush") as Brush ?? Brushes.Gray;
            Brush primaryText = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.White;

            if (HeatmapSummaryText != null)
            {
                string rangeLabel = _selectedHeatmapYear.HasValue
                    ? (_selectedHeatmapYear.Value.ToString(CultureInfo.InvariantCulture) + " 年")
                    : "近 12 个月";
                if (summary.ActiveDayCount == 0)
                {
                    HeatmapSummaryText.Text = rangeLabel + "暂无归档足迹";
                }
                else if (summary.PeakDate.HasValue && summary.PeakDayBytes > 0)
                {
                    HeatmapSummaryText.Text = string.Format(
                        "{0}活跃 {1} 天 · {2} 次归档 · 单日峰值 {3}（{4}）",
                        rangeLabel,
                        summary.ActiveDayCount,
                        summary.TotalBatchCount,
                        FormatUtilities.FormatBytes(summary.PeakDayBytes),
                        summary.PeakDate.Value.ToString("M月d日", CultureInfo.InvariantCulture));
                }
                else
                {
                    HeatmapSummaryText.Text = string.Format(
                        "{0}活跃 {1} 天 · {2} 次归档",
                        rangeLabel,
                        summary.ActiveDayCount,
                        summary.TotalBatchCount);
                }
            }

            if (HeatmapLegendSwatches != null)
            {
                HeatmapLegendSwatches.Children.Clear();
                for (int lv = 0; lv <= 4; lv++)
                {
                    Border sw = new Border();
                    sw.Width = 10;
                    sw.Height = 10;
                    sw.CornerRadius = new CornerRadius(2);
                    sw.Margin = new Thickness(1.5, 0, 1.5, 0);
                    sw.Background = levelBrushes[lv];
                    if (lv == 0)
                    {
                        sw.BorderBrush = emptyStroke;
                        sw.BorderThickness = new Thickness(0.6);
                    }
                    HeatmapLegendSwatches.Children.Add(sw);
                }
            }

            HeatmapCanvas.Children.Clear();
            _heatmapCellBorders.Clear();
            _heatmapCellLevels.Clear();

            const double cellSize = 11.5;
            const double cellGap = 3.0;
            const double step = cellSize + cellGap;
            const double leftAxis = 20.0;
            const double topAxis = 16.0;

            HeatmapCanvas.Width = leftAxis + summary.WeekColumns * step;
            HeatmapCanvas.Height = topAxis + 7 * step;

            string[] weekdayLabels = new string[] { "一", "", "三", "", "五", "", "日" };
            for (int r = 0; r < 7; r++)
            {
                if (string.IsNullOrEmpty(weekdayLabels[r])) continue;
                TextBlock lbl = new TextBlock();
                lbl.Text = weekdayLabels[r];
                lbl.FontSize = 9.5;
                lbl.Foreground = mutedText;
                Canvas.SetLeft(lbl, 0);
                Canvas.SetTop(lbl, topAxis + r * step - 1.0);
                HeatmapCanvas.Children.Add(lbl);
            }

            for (int m = 0; m < summary.MonthLabels.Count; m++)
            {
                KeyValuePair<int, string> ml = summary.MonthLabels[m];
                TextBlock mLbl = new TextBlock();
                mLbl.Text = ml.Value;
                mLbl.FontSize = 9.5;
                mLbl.Foreground = mutedText;
                Canvas.SetLeft(mLbl, leftAxis + ml.Key * step);
                Canvas.SetTop(mLbl, 0);
                HeatmapCanvas.Children.Add(mLbl);
            }

            for (int i = 0; i < summary.Cells.Count; i++)
            {
                HistoryHeatmapDayCell cell = summary.Cells[i];
                if (!cell.IsInRange) continue;

                Border box = new Border();
                box.Width = cellSize;
                box.Height = cellSize;
                box.CornerRadius = new CornerRadius(2.5);
                box.Background = levelBrushes[Math.Max(0, Math.Min(4, cell.Level))];
                box.SnapsToDevicePixels = true;

                bool isSelected = _selectedDateFilter.HasValue && _selectedDateFilter.Value.Date == cell.Date;
                ApplyCellBorderVisual(box, cell.Level, isSelected, false, emptyStroke, primaryText);

                string dowZh = FormatChineseDayOfWeek(cell.Date.DayOfWeek);
                string tip;
                if (cell.BatchCount > 0)
                {
                    tip = string.Format(
                        "{0}（{1}）\n{2} 次归档 · {3} · {4} 个文件\n点击筛选当天记录",
                        cell.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        dowZh,
                        cell.BatchCount,
                        FormatUtilities.FormatBytes(cell.TotalBytes),
                        cell.FileCount);
                    box.Cursor = Cursors.Hand;
                }
                else
                {
                    tip = string.Format(
                        "{0}（{1}）\n当日无归档记录",
                        cell.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        dowZh);
                }
                box.ToolTip = tip;
                ToolTipService.SetInitialShowDelay(box, 120);
                ToolTipService.SetShowDuration(box, 10000);

                DateTime capturedDate = cell.Date;
                int capturedLevel = cell.Level;
                int capturedBatches = cell.BatchCount;

                box.MouseEnter += delegate
                {
                    bool sel = _selectedDateFilter.HasValue && _selectedDateFilter.Value.Date == capturedDate;
                    ApplyCellBorderVisual(box, capturedLevel, sel, true, emptyStroke, primaryText);
                };
                box.MouseLeave += delegate
                {
                    bool sel = _selectedDateFilter.HasValue && _selectedDateFilter.Value.Date == capturedDate;
                    ApplyCellBorderVisual(box, capturedLevel, sel, false, emptyStroke, primaryText);
                };
                if (capturedBatches > 0)
                {
                    box.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs ev)
                    {
                        if (_selectedDateFilter.HasValue && _selectedDateFilter.Value.Date == capturedDate)
                            _selectedDateFilter = null;
                        else
                            _selectedDateFilter = capturedDate;
                        UpdateSelectedDateChip();
                        UpdateHeatmapSelectionVisuals();
                        ApplyFilterAndBind();
                        ev.Handled = true;
                    };
                }

                Canvas.SetLeft(box, leftAxis + cell.Column * step);
                Canvas.SetTop(box, topAxis + cell.Row * step);
                HeatmapCanvas.Children.Add(box);
                _heatmapCellBorders[cell.Date] = box;
                _heatmapCellLevels[cell.Date] = cell.Level;
            }
        }

        private static void ApplyCellBorderVisual(
            Border box,
            int level,
            bool isSelected,
            bool isHovered,
            Brush emptyStroke,
            Brush primaryStroke)
        {
            if (isSelected)
            {
                box.BorderBrush = primaryStroke;
                box.BorderThickness = new Thickness(1.8);
            }
            else if (isHovered)
            {
                box.BorderBrush = primaryStroke;
                box.BorderThickness = new Thickness(1.1);
            }
            else if (level == 0)
            {
                box.BorderBrush = emptyStroke;
                box.BorderThickness = new Thickness(0.6);
            }
            else
            {
                box.BorderBrush = Brushes.Transparent;
                box.BorderThickness = new Thickness(0);
            }
        }

        private void UpdateHeatmapSelectionVisuals()
        {
            if (_heatmapCellBorders.Count == 0) return;
            Brush emptyStroke = GetEmptyCellBorderBrush();
            Brush primaryText = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.White;
            foreach (KeyValuePair<DateTime, Border> kv in _heatmapCellBorders)
            {
                int lv;
                _heatmapCellLevels.TryGetValue(kv.Key, out lv);
                bool sel = _selectedDateFilter.HasValue && _selectedDateFilter.Value.Date == kv.Key;
                ApplyCellBorderVisual(kv.Value, lv, sel, kv.Value.IsMouseOver, emptyStroke, primaryText);
            }
        }

        private void FilterRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (FilterCopyRadio != null && FilterCopyRadio.IsChecked == true) _activeFilter = "copy";
            else if (FilterCutRadio != null && FilterCutRadio.IsChecked == true) _activeFilter = "cut";
            else if (FilterIssueRadio != null && FilterIssueRadio.IsChecked == true) _activeFilter = "issue";
            else _activeFilter = "all";
            ApplyFilterAndBind();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyFilterAndBind();
        }

        private void SearchClearBtn_Click(object sender, RoutedEventArgs e)
        {
            if (SearchBox != null)
            {
                SearchBox.Text = "";
                SearchBox.Focus();
            }
        }

        private void RefreshBtn_Click(object sender, RoutedEventArgs e)
        {
            LoadHistory();
        }

        private void CleanInvalidBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!_isProbeCompleted) return;
            List<CardArchiveRecord> staleRecords = new List<CardArchiveRecord>();
            for (int i = 0; i < _allRows.Count; i++)
            {
                if (_allRows[i].IsStaleOnOnlineDisk && _allRows[i].Record != null)
                    staleRecords.Add(_allRows[i].Record);
            }
            if (staleRecords.Count == 0)
            {
                UpdateCleanInvalidButtonState();
                return;
            }

            MessageBoxResult r = MessageBox.Show(
                this,
                string.Format(
                    "确定清理这 {0} 条已失效的历史记录吗？\n\n仅清理当前已连接磁盘上「目录已移除」或「归档文件已不在」的记录；未连接的外置硬盘记录会被完整保留。",
                    staleRecords.Count),
                "确认清理失效记录",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;

            int removed = IngestHistoryStore.DeleteRecordsFromFile(_historyFilePath, staleRecords);
            LoadHistory();
            if (removed > 0)
                ShowFeedbackBanner(string.Format("已清理 {0} 条失效历史记录。", removed), true);
            else
                ShowFeedbackBanner("清理失效历史记录失败：历史文件可能被占用或无写入权限。", false, true);
        }

        private async void SendToTranscoderBtn_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            HistoryDisplayRow row = btn != null ? btn.Tag as HistoryDisplayRow : null;
            if (row == null) return;

            string targetDir = row.TargetProjectDir ?? "";
            if (btn != null) btn.IsEnabled = false;
            int liveRawCount = 0;
            List<string> liveSources = null;
            try
            {
                liveSources = await Task.Run(delegate
                {
                    int cnt;
                    List<string> srcs = TranscoderBridge.FindProjectVideoRawSources(targetDir, out cnt);
                    liveRawCount = cnt;
                    return srcs;
                });
            }
            catch
            {
                liveSources = new List<string>();
            }
            if (_isClosed) return;

            if (liveSources == null || liveSources.Count == 0)
            {
                MessageBox.Show(this,
                    "目标目录中未找到可用的 .NEV / .R3D 视频 RAW 文件（目录可能已移除或磁盘未连接）：\n" + targetDir,
                    "无法发送至 NX Transcode", MessageBoxButton.OK, MessageBoxImage.Information);
                LoadHistory();
                return;
            }
            if (btn != null) btn.IsEnabled = row.CanLaunchTranscode;

            string proResOut = TranscoderBridge.ResolveDefaultProResOutputDir(targetDir, _customTranscodeOutDir);
            string err;
            if (TranscoderBridge.SendToTranscoder(_transcoderExePath, liveSources, proResOut, _autoStartTranscode, out err))
            {
                string msg = string.Format("已将 {0} 个视频 RAW 推送至 NX Transcode（输出目录：{1}）", liveRawCount, proResOut);
                ShowFeedbackBanner(msg, false);
                if (_logCallback != null)
                    _logCallback("[转码联动] " + msg);
            }
            else
            {
                MessageBox.Show(this, err, "发送至 NX Transcode 失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void DismissActionBannerBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_bannerAutoHideTimer != null) _bannerAutoHideTimer.Stop();
            if (HistoryActionBanner != null)
                HistoryActionBanner.Visibility = Visibility.Collapsed;
        }

        private async void OpenTargetBtn_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            HistoryDisplayRow row = btn != null ? btn.Tag as HistoryDisplayRow : null;
            if (row == null) return;
            await OpenFolderInExplorerAsync(row.TargetProjectDir);
        }

        private async void OpenSecondaryBtn_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            HistoryDisplayRow row = btn != null ? btn.Tag as HistoryDisplayRow : null;
            if (row == null) return;
            await OpenFolderInExplorerAsync(row.TargetSecondaryDir);
        }

        private async Task OpenFolderInExplorerAsync(string dir)
        {
            bool exists = false;
            if (!string.IsNullOrWhiteSpace(dir))
            {
                exists = await Task.Run(delegate
                {
                    try { return Directory.Exists(dir); } catch { return false; }
                });
            }
            if (_isClosed) return;

            if (!exists)
            {
                MessageBox.Show(this, "目标目录已不存在或所属磁盘未连接：\n" + (dir ?? ""), "无法打开目录", MessageBoxButton.OK, MessageBoxImage.Information);
                LoadHistory();
                return;
            }
            try
            {
                string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                string normDir = Path.GetFullPath(dir);
                string argDir = normDir.Length > 3 ? normDir.TrimEnd('\\', '/') : normDir;
                Process.Start(explorerExe, "\"" + argDir + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法打开资源管理器：" + ex.Message, "打开失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void OpenReportBtn_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            HistoryDisplayRow row = btn != null ? btn.Tag as HistoryDisplayRow : null;
            if (row == null) return;
            await OpenReportForRowAsync(row);
        }

        private async Task OpenReportForRowAsync(HistoryDisplayRow row)
        {
            if (row == null) return;
            string reportPath = row.ReportPath ?? "";
            bool exists = false;
            if (!string.IsNullOrWhiteSpace(reportPath))
            {
                exists = await Task.Run(delegate
                {
                    try { return File.Exists(reportPath); } catch { return false; }
                });
            }
            if (_isClosed) return;

            if (!exists)
            {
                MessageBox.Show(this, "校验清单文件已不存在或所属磁盘未连接：\n" + reportPath, "无法打开校验清单", MessageBoxButton.OK, MessageBoxImage.Information);
                LoadHistory();
                return;
            }
            if (!IsSafeReportFileToOpen(reportPath, row.Record))
            {
                MessageBox.Show(this, "出于安全校验限制，仅允许打开归档目标目录内的 .txt / .csv / .mhl 本地校验清单文件。", "已拦截不安全路径", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                string fullReport = Path.GetFullPath(reportPath);
                string ext = Path.GetExtension(fullReport) ?? "";
                if (string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase))
                {
                    string notepadExe = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                    Process.Start(new ProcessStartInfo { FileName = notepadExe, Arguments = "\"" + fullReport + "\"", UseShellExecute = false });
                }
                else
                {
                    Process.Start(new ProcessStartInfo { FileName = fullReport, UseShellExecute = true });
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法打开校验清单：" + ex.Message, "打开失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static bool IsSafeReportFileToOpen(string reportPath, CardArchiveRecord rec)
        {
            if (string.IsNullOrWhiteSpace(reportPath) || rec == null) return false;
            try
            {
                string trimmed = reportPath.Trim();
                string fullReport = Path.GetFullPath(trimmed);
                if ((File.GetAttributes(fullReport) & FileAttributes.ReparsePoint) != 0)
                    return false;

                string ext = Path.GetExtension(fullReport) ?? "";
                bool validExt = string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".mhl", StringComparison.OrdinalIgnoreCase);
                if (!validExt) return false;

                bool isUncReport = fullReport.StartsWith("\\\\", StringComparison.Ordinal);
                string[] allowedRoots = new string[] { rec.TargetProjectDir, rec.TargetSecondaryDir };
                for (int i = 0; i < allowedRoots.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(allowedRoots[i])) continue;
                    string root = Path.GetFullPath(allowedRoots[i].Trim());
                    if (isUncReport && !root.StartsWith("\\\\", StringComparison.Ordinal))
                        continue;
                    if (!root.EndsWith("\\", StringComparison.Ordinal)) root = root + "\\";
                    if (fullReport.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false;
        }

        private void DeleteSingleRow(HistoryDisplayRow row)
        {
            if (row == null || row.Record == null) return;

            bool deleted = IngestHistoryStore.DeleteRecordFromFile(
                _historyFilePath,
                row.Record.RecordId,
                row.Record.ArchivedAtUtcTicks,
                row.Record.CardFingerprint);
            LoadHistory();
            if (!deleted)
                ShowFeedbackBanner("删除历史记录失败：历史文件可能被占用或无写入权限。", false, true);
        }

        private void DeleteRecordBtn_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            HistoryDisplayRow row = btn != null ? btn.Tag as HistoryDisplayRow : null;
            DeleteSingleRow(row);
        }

        private void ClearAllBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_allRows.Count == 0) return;
            MessageBoxResult r = MessageBox.Show(
                this,
                string.Format("确定清空全部 {0} 条传输历史记录吗？\n\n注意：清空后不会影响硬盘上已归档的任何素材与校验清单，但会同步重置“已归档存储卡自动识别”历史指纹。", _allRows.Count),
                "确认清空传输历史",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) return;

            int cleared = IngestHistoryStore.ClearAllRecordsInFile(_historyFilePath);
            LoadHistory();
            if (cleared > 0)
                ShowFeedbackBanner(string.Format("已清空 {0} 条传输历史记录。", cleared), true);
            else
                ShowFeedbackBanner("清空历史记录失败：历史文件可能被占用或无写入权限。", false, true);
        }
    }
}
