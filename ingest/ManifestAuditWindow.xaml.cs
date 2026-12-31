using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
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
    public partial class ManifestAuditWindow : Window
    {
        private sealed class AuditDisplayRow : INotifyPropertyChanged
        {
            private string _stateCode = "pending";
            private string _stateLabel = "待检";
            private string _detailText = "排队中";
            private string _rowToolTip = "";
            private ManifestAuditItemState _state = ManifestAuditItemState.Pending;
            private string _actualSha256 = "";
            private long _actualSizeBytes = -1;

            public event PropertyChangedEventHandler PropertyChanged;

            private void OnPropertyChanged(string propName)
            {
                PropertyChangedEventHandler handler = PropertyChanged;
                if (handler != null)
                    handler(this, new PropertyChangedEventArgs(propName));
            }

            public int Index { get; set; }
            public string RelativePath { get; set; }
            public string FullPath { get; set; }
            public long ExpectedSizeBytes { get; set; }
            public string ExpectedSha256 { get; set; }

            public long ActualSizeBytes
            {
                get { return _actualSizeBytes; }
                set { _actualSizeBytes = value; }
            }

            public string ActualSha256
            {
                get { return _actualSha256; }
                set { _actualSha256 = value ?? ""; }
            }

            public string SizeText
            {
                get
                {
                    long sz = _actualSizeBytes >= 0 ? _actualSizeBytes : ExpectedSizeBytes;
                    return sz >= 0 ? FormatUtilities.FormatBytes(sz) : "-";
                }
            }

            public ManifestAuditItemState State
            {
                get { return _state; }
                set
                {
                    if (_state != value)
                    {
                        _state = value;
                        OnPropertyChanged("State");
                        OnPropertyChanged("SizeText");
                    }
                }
            }

            public string StateCode
            {
                get { return _stateCode; }
                set
                {
                    if (!string.Equals(_stateCode, value, StringComparison.Ordinal))
                    {
                        _stateCode = value;
                        OnPropertyChanged("StateCode");
                    }
                }
            }

            public string StateLabel
            {
                get { return _stateLabel; }
                set
                {
                    if (!string.Equals(_stateLabel, value, StringComparison.Ordinal))
                    {
                        _stateLabel = value;
                        OnPropertyChanged("StateLabel");
                    }
                }
            }

            public string DetailText
            {
                get { return _detailText; }
                set
                {
                    if (!string.Equals(_detailText, value, StringComparison.Ordinal))
                    {
                        _detailText = value;
                        OnPropertyChanged("DetailText");
                    }
                }
            }

            public string RowToolTip
            {
                get { return _rowToolTip; }
                set
                {
                    if (!string.Equals(_rowToolTip, value, StringComparison.Ordinal))
                    {
                        _rowToolTip = value;
                        OnPropertyChanged("RowToolTip");
                    }
                }
            }

            public bool IsAnomaly
            {
                get
                {
                    return _state == ManifestAuditItemState.Missing
                        || _state == ManifestAuditItemState.SizeMismatch
                        || _state == ManifestAuditItemState.HashMismatch
                        || _state == ManifestAuditItemState.ReadError
                        || _state == ManifestAuditItemState.InvalidPath;
                }
            }

            public void ApplyResult(ManifestAuditItemResult r)
            {
                if (r == null) return;
                if (!string.IsNullOrEmpty(r.FullPath))
                    FullPath = r.FullPath;
                _actualSizeBytes = r.ActualSizeBytes;
                _actualSha256 = r.ActualSha256 ?? "";
                State = r.State;

                switch (r.State)
                {
                    case ManifestAuditItemState.Passed:
                        StateCode = "passed";
                        StateLabel = "✓ 通过";
                        DetailText = !string.IsNullOrEmpty(r.DetailMessage)
                            ? r.DetailMessage
                            : ManifestAuditor.FormatShortHash(r.ActualSha256);
                        break;
                    case ManifestAuditItemState.Missing:
                        StateCode = "missing";
                        StateLabel = "⚠ 缺失";
                        DetailText = r.DetailMessage ?? "磁盘上未找到此文件";
                        break;
                    case ManifestAuditItemState.SizeMismatch:
                        StateCode = "corrupt";
                        StateLabel = "✕ 大小异常";
                        DetailText = r.DetailMessage ?? "文件大小与清单不符";
                        break;
                    case ManifestAuditItemState.HashMismatch:
                        StateCode = "corrupt";
                        StateLabel = "✕ 哈希损坏";
                        DetailText = r.DetailMessage ?? "SHA-256 不一致";
                        break;
                    case ManifestAuditItemState.ReadError:
                        StateCode = "corrupt";
                        StateLabel = "✕ 读取失败";
                        DetailText = r.DetailMessage ?? "磁盘 I/O 读取错误";
                        break;
                    case ManifestAuditItemState.InvalidPath:
                        StateCode = "corrupt";
                        StateLabel = "✕ 路径非法";
                        DetailText = r.DetailMessage ?? "清单路径越界";
                        break;
                    case ManifestAuditItemState.Checking:
                        StateCode = "checking";
                        StateLabel = "校验中";
                        DetailText = "正在计算 SHA-256...";
                        break;
                    default:
                        StateCode = "pending";
                        StateLabel = "待检";
                        DetailText = r.DetailMessage ?? "未校验";
                        break;
                }

                string tip = "相对路径：" + (RelativePath ?? "");
                if (!string.IsNullOrEmpty(FullPath))
                    tip += "\n完整路径：" + FullPath;
                if (ExpectedSizeBytes >= 0)
                    tip += string.Format("\n清单大小：{0} ({1:N0} B)", FormatUtilities.FormatBytes(ExpectedSizeBytes), ExpectedSizeBytes);
                if (_actualSizeBytes >= 0 && _actualSizeBytes != ExpectedSizeBytes)
                    tip += string.Format("\n实测大小：{0} ({1:N0} B)", FormatUtilities.FormatBytes(_actualSizeBytes), _actualSizeBytes);
                if (!string.IsNullOrEmpty(ExpectedSha256))
                    tip += "\n预期 SHA-256：" + ExpectedSha256;
                if (!string.IsNullOrEmpty(_actualSha256))
                    tip += "\n实测 SHA-256：" + _actualSha256;
                if (!string.IsNullOrEmpty(r.DetailMessage) && r.State != ManifestAuditItemState.Passed)
                    tip += "\n诊断说明：" + r.DetailMessage;
                tip += "\n提示：双击定位文件 · 右键可复制路径或哈希值";
                RowToolTip = tip;
            }
        }

        private bool _darkTheme;
        private readonly string _projectTitle;
        private readonly string _auditRootDir;
        private readonly string _recordedReportPath;
        private readonly bool _isSecondaryDisk;
        private readonly Action<string> _logCallback;
        private readonly bool _isSmokeInstance;

        private string _resolvedManifestPath = "";
        private ManifestParseResult _parsedManifest;
        private ManifestAuditResult _lastAuditResult;
        private List<AuditDisplayRow> _allRows = new List<AuditDisplayRow>();
        private string _activeFilter = "all";
        private CancellationTokenSource _auditCts;
        private AuditPauseController _pauseController;
        private DispatcherTimer _feedbackTimer;
        private bool _isRunning = false;
        private bool _isPaused = false;
        private bool _isClosed = false;
        private int _auditGeneration = 0;
        private int _lastCompletedFiles = 0;
        private int _lastTotalFiles = 0;
        private int _lastAnomalyCount = 0;
        private DateTime _lastLiveFilterRebindUtc = DateTime.MinValue;

        public ManifestAuditWindow(
            bool darkTheme,
            string projectTitle,
            string auditRootDir,
            string recordedReportPath,
            bool isSecondaryDisk,
            Action<string> logCallback)
            : this(darkTheme, projectTitle, auditRootDir, recordedReportPath, isSecondaryDisk, logCallback, false)
        {
        }

        private ManifestAuditWindow(
            bool darkTheme,
            string projectTitle,
            string auditRootDir,
            string recordedReportPath,
            bool isSecondaryDisk,
            Action<string> logCallback,
            bool isSmokeInstance)
        {
            InitializeComponent();
            _darkTheme = darkTheme;
            _projectTitle = string.IsNullOrWhiteSpace(projectTitle) ? "归档项目" : projectTitle.Trim();
            _auditRootDir = (auditRootDir ?? "").Trim();
            _recordedReportPath = (recordedReportPath ?? "").Trim();
            _isSecondaryDisk = isSecondaryDisk;
            _logCallback = logCallback;
            _isSmokeInstance = isSmokeInstance;

            HeaderTitleText.Text = _projectTitle;
            HeaderTitleText.ToolTip = _projectTitle + " · 事后 SHA-256 清单复核";
            DiskRoleBadge.Visibility = _isSecondaryDisk ? Visibility.Visible : Visibility.Collapsed;
            AuditTargetPathText.Text = _auditRootDir;
            AuditTargetPathText.ToolTip = _auditRootDir;

            SourceInitialized += delegate
            {
                if (!_isSmokeInstance && WindowStartupLocation != WindowStartupLocation.Manual)
                    Win11Backdrop.ApplyInitialOrSavedWindowBounds(this, null, Owner);
                Win11Backdrop.ApplyWin11Theme(this, _darkTheme);
                UpdateWindowChromeForState();
            };
            Loaded += ManifestAuditWindow_Loaded;
            Closing += ManifestAuditWindow_Closing;
            Closed += ManifestAuditWindow_Closed;
        }

        public void RefreshTheme(bool darkTheme)
        {
            if (_isClosed) return;
            _darkTheme = darkTheme;
            try { Win11Backdrop.ApplyWin11Theme(this, _darkTheme); } catch { }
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

        private void ManifestAuditWindow_StateChanged(object sender, EventArgs e)
        {
            UpdateWindowChromeForState();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(delegate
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

        internal static ManifestAuditWindow CreateForSmoke(bool darkTheme)
        {
            ManifestAuditWindow win = new ManifestAuditWindow(
                darkTheme,
                "2026-11-22_海边人像",
                @"E:\ColdBackup\2026-11-22_海边人像",
                @"E:\ColdBackup\2026-11-22_海边人像\Pudding_校验清单_20261122_183000.mhl",
                false,
                null,
                true);
            win.PopulateSmokeSample();
            return win;
        }

        private void PopulateSmokeSample()
        {
            _resolvedManifestPath = _recordedReportPath;
            StrategyBadgeText.Text = "ASC MHL · 机械盘物理直读";
            StrategyBadgeBorder.ToolTip = "依据清单：Pudding_校验清单_20261122_183000.mhl\n读盘策略：物理直读 · 机械硬盘 (HDD) (1 线程)";

            ManifestAuditResult sample = new ManifestAuditResult
            {
                AuditRootDir = _auditRootDir,
                ManifestPath = _resolvedManifestPath,
                ManifestFormat = ManifestFormat.Mhl,
                StorageMedia = StorageMediaKind.Hdd,
                WorkerCount = 1,
                UsedDirectPhysicalRead = true,
                TotalFiles = 5,
                CompletedFiles = 5,
                PassedCount = 3,
                MissingCount = 1,
                HashMismatchCount = 1,
                TotalBytes = 1320L * 1024L * 1024L,
                ProcessedBytes = 1320L * 1024L * 1024L,
                ElapsedSeconds = 6.2,
                StartedAtLocal = DateTime.Now.AddSeconds(-6),
                FinishedAtLocal = DateTime.Now
            };
            sample.Items.Add(new ManifestAuditItemResult
            {
                Index = 0, RelativePath = @"NEF\ZZ8_1001.NEF", FullPath = Path.Combine(_auditRootDir, @"NEF\ZZ8_1001.NEF"),
                ExpectedSizeBytes = 56100234, ActualSizeBytes = 56100234,
                ExpectedSha256 = "a3f92c10e84d9123456789abcdef0123456789abcdef0123456789ab90f12e4c",
                ActualSha256 = "a3f92c10e84d9123456789abcdef0123456789abcdef0123456789ab90f12e4c",
                State = ManifestAuditItemState.Passed,
                DetailMessage = "a3f92c10e8…90f12e4c"
            });
            sample.Items.Add(new ManifestAuditItemResult
            {
                Index = 1, RelativePath = @"NEF\ZZ8_1002.NEF", FullPath = Path.Combine(_auditRootDir, @"NEF\ZZ8_1002.NEF"),
                ExpectedSizeBytes = 54820110, ActualSizeBytes = 54820110,
                ExpectedSha256 = "b7c41a0291ef88112233445566778899aabbccddeeff00112233445566778899",
                ActualSha256 = "ff0099887766554433221100ffeeddccbbaa99887766554433221100deadbeef",
                State = ManifestAuditItemState.HashMismatch,
                DetailMessage = "SHA-256 不一致（疑似静默坏块或文件内容已变）"
            });
            sample.Items.Add(new ManifestAuditItemResult
            {
                Index = 2, RelativePath = @"NEV\ZZ8_1003.NEV", FullPath = Path.Combine(_auditRootDir, @"NEV\ZZ8_1003.NEV"),
                ExpectedSizeBytes = 1142000000, ActualSizeBytes = -1,
                ExpectedSha256 = "c1d2e3f4a5b60718293a4b5c6d7e8f90112233445566778899aabbccddeeff00",
                State = ManifestAuditItemState.Missing,
                DetailMessage = "磁盘上未找到此归档文件（可能已被误删或移动）"
            });
            sample.Items.Add(new ManifestAuditItemResult
            {
                Index = 3, RelativePath = @"JPG\ZZ8_1001.JPG", FullPath = Path.Combine(_auditRootDir, @"JPG\ZZ8_1001.JPG"),
                ExpectedSizeBytes = 14820412, ActualSizeBytes = 14820412,
                ExpectedSha256 = "d4e5f6a7b8c9d0e1f2a3b4c5d6e7f809102132435465768798a9bacbdcedfe01",
                ActualSha256 = "d4e5f6a7b8c9d0e1f2a3b4c5d6e7f809102132435465768798a9bacbdcedfe01",
                State = ManifestAuditItemState.Passed,
                DetailMessage = "d4e5f6a7b8…dcedfe01"
            });
            sample.Items.Add(new ManifestAuditItemResult
            {
                Index = 4, RelativePath = @"NEF\ZZ8_1004.NEF", FullPath = Path.Combine(_auditRootDir, @"NEF\ZZ8_1004.NEF"),
                ExpectedSizeBytes = 52259244, ActualSizeBytes = 52259244,
                ExpectedSha256 = "e9f8a7b6c5d4e3f2a1b0c9d8e7f6a5b4c3d2e1f0a9b8c7d6e5f4a3b2c1d0e9f8",
                ActualSha256 = "e9f8a7b6c5d4e3f2a1b0c9d8e7f6a5b4c3d2e1f0a9b8c7d6e5f4a3b2c1d0e9f8",
                State = ManifestAuditItemState.Passed,
                DetailMessage = "e9f8a7b6c5…c1d0e9f8"
            });

            _lastAuditResult = sample;
            _allRows.Clear();
            for (int i = 0; i < sample.Items.Count; i++)
            {
                ManifestAuditItemResult it = sample.Items[i];
                AuditDisplayRow row = new AuditDisplayRow
                {
                    Index = it.Index,
                    RelativePath = it.RelativePath,
                    FullPath = it.FullPath,
                    ExpectedSizeBytes = it.ExpectedSizeBytes,
                    ExpectedSha256 = it.ExpectedSha256
                };
                row.ApplyResult(it);
                _allRows.Add(row);
            }
            ApplyFinalVerdictVisuals(sample);
            ApplyFilterAndBind();
        }

        private void ManifestAuditWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_isSmokeInstance)
                StartAuditAsync();
        }

        private void ManifestAuditWindow_Closing(object sender, CancelEventArgs e)
        {
            CancelRunningAudit();
        }

        private void ManifestAuditWindow_Closed(object sender, EventArgs e)
        {
            _isClosed = true;
            CancelRunningAudit();
            if (_feedbackTimer != null)
            {
                _feedbackTimer.Stop();
                _feedbackTimer = null;
            }
        }

        private void ManifestAuditWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (SearchBox != null && SearchBox.IsKeyboardFocusWithin && !string.IsNullOrEmpty(SearchBox.Text))
                {
                    SearchBox.Text = "";
                    e.Handled = true;
                    return;
                }
                Close();
                e.Handled = true;
            }
        }

        private void CancelRunningAudit()
        {
            CancellationTokenSource cts = _auditCts;
            _auditCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
            AuditPauseController pc = _pauseController;
            _pauseController = null;
            if (pc != null)
            {
                try { pc.Dispose(); } catch { }
            }
        }

        private static string FormatCompactStrategyLabel(ManifestFormat format, StorageMediaKind media, bool directRead)
        {
            string fmt;
            switch (format)
            {
                case ManifestFormat.Mhl: fmt = "ASC MHL"; break;
                case ManifestFormat.Txt: fmt = "TXT 清单"; break;
                case ManifestFormat.Csv: fmt = "CSV 清单"; break;
                default: fmt = "清单"; break;
            }
            string med;
            switch (media)
            {
                case StorageMediaKind.Ssd: med = directRead ? "SSD 物理直读" : "SSD 缓冲读"; break;
                case StorageMediaKind.Hdd: med = directRead ? "机械盘顺序直读" : "机械盘顺序读"; break;
                case StorageMediaKind.Network: med = "网络盘缓冲读"; break;
                default: med = directRead ? "物理直读" : "顺序读取"; break;
            }
            return fmt + " · " + med;
        }

        private async void StartAuditAsync()
        {
            if (_isClosed) return;
            CancelRunningAudit();
            _auditGeneration++;
            int myGen = _auditGeneration;
            CancellationTokenSource cts = new CancellationTokenSource();
            AuditPauseController pauseCtrl = new AuditPauseController();
            _auditCts = cts;
            _pauseController = pauseCtrl;
            CancellationToken token = cts.Token;

            _isRunning = true;
            _isPaused = false;
            _lastCompletedFiles = 0;
            _lastTotalFiles = 0;
            _lastAnomalyCount = 0;
            _lastAuditResult = null;
            _allRows.Clear();
            AuditListBox.ItemsSource = null;

            PauseResumeBtn.Visibility = Visibility.Visible;
            PauseResumeBtn.IsEnabled = false;
            ApplyPauseButtonVisual(false);
            AbortAuditBtn.Visibility = Visibility.Visible;
            AbortAuditBtn.IsEnabled = true;
            RestartAuditBtn.Visibility = Visibility.Collapsed;
            ExportReportBtn.IsEnabled = false;

            AuditProgressBar.Value = 0;
            AuditProgressBar.SetResourceReference(ProgressBar.ForegroundProperty, "AccentBrush");
            VerdictStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
            VerdictHeadlineText.Text = "正在解析校验清单...";
            SpeedEtaText.Text = "";
            CurrentFileText.Text = "";
            StatSummaryText.Text = "准备中";
            StatCorruptPill.Visibility = Visibility.Collapsed;
            StatMissingPill.Visibility = Visibility.Collapsed;
            EmptyListPanel.Visibility = Visibility.Collapsed;

            string resolvedPath = "";
            ManifestParseResult parsed = null;
            StorageMediaKind mediaKind = StorageMediaKind.Unknown;
            string prepError = "";

            try
            {
                await Task.Run(delegate
                {
                    if (!Directory.Exists(_auditRootDir))
                    {
                        prepError = "归档目标目录不存在或所属磁盘未连接：\n" + _auditRootDir;
                        return;
                    }
                    resolvedPath = ManifestAuditor.ResolveBestManifestPath(_auditRootDir, _recordedReportPath);
                    if (string.IsNullOrEmpty(resolvedPath))
                    {
                        prepError = "在归档目录中未找到可用的校验清单（.mhl / .txt / .csv）：\n" + _auditRootDir;
                        return;
                    }
                    parsed = ManifestAuditor.ParseManifest(resolvedPath, _auditRootDir, _isSecondaryDisk);
                    try { mediaKind = DriveService.QueryStorageMediaKind(_auditRootDir); } catch { }
                }, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                prepError = "解析校验清单失败：" + ex.Message;
            }

            if (_isClosed || myGen != _auditGeneration) return;

            _resolvedManifestPath = resolvedPath ?? "";
            _parsedManifest = parsed;
            OpenManifestBtn.IsEnabled = !string.IsNullOrEmpty(_resolvedManifestPath) && File.Exists(_resolvedManifestPath);
            OpenFolderBtn.IsEnabled = !string.IsNullOrEmpty(_auditRootDir) && Directory.Exists(_auditRootDir);

            if (!string.IsNullOrEmpty(prepError) || parsed == null || parsed.Entries == null || parsed.Entries.Count == 0)
            {
                _isRunning = false;
                _isPaused = false;
                PauseResumeBtn.Visibility = Visibility.Collapsed;
                AbortAuditBtn.Visibility = Visibility.Collapsed;
                RestartAuditBtn.Visibility = Visibility.Visible;
                VerdictStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WarnFgBrush");
                VerdictHeadlineText.Text = "无法开始复核";
                StrategyBadgeText.Text = "未找到清单";
                StrategyBadgeBorder.ToolTip = _resolvedManifestPath;
                EmptyListTitleText.Text = !string.IsNullOrEmpty(prepError)
                    ? "未找到可复核的校验清单"
                    : (!string.IsNullOrEmpty(parsed != null ? parsed.ParseWarning : null)
                        ? parsed.ParseWarning
                        : "清单中不包含有效的 SHA-256 校验条目");
                EmptyListSubText.Text = !string.IsNullOrEmpty(prepError) ? prepError : _resolvedManifestPath;
                EmptyListPanel.Visibility = Visibility.Visible;
                return;
            }

            int plannedWorkers = (mediaKind == StorageMediaKind.Ssd && parsed.Entries.Count >= 4) ? 2 : 1;
            StrategyBadgeText.Text = FormatCompactStrategyLabel(parsed.Format, mediaKind, mediaKind != StorageMediaKind.Network);
            StrategyBadgeBorder.ToolTip = string.Format("依据清单：{0}\n介质策略：{1} · {2} 线程",
                Path.GetFileName(_resolvedManifestPath),
                DriveService.FormatStorageMediaKind(mediaKind),
                plannedWorkers);

            long totalBytes = 0;
            _allRows = new List<AuditDisplayRow>(parsed.Entries.Count);
            for (int i = 0; i < parsed.Entries.Count; i++)
            {
                ManifestExpectedEntry e = parsed.Entries[i];
                if (e.ExpectedSizeBytes > 0) totalBytes += e.ExpectedSizeBytes;
                AuditDisplayRow row = new AuditDisplayRow
                {
                    Index = i,
                    RelativePath = e.RelativePath ?? "",
                    ExpectedSizeBytes = e.ExpectedSizeBytes,
                    ExpectedSha256 = e.ExpectedSha256 ?? ""
                };
                row.RowToolTip = "相对路径：" + row.RelativePath + "\n预期 SHA-256：" + row.ExpectedSha256;
                _allRows.Add(row);
            }

            _lastTotalFiles = _allRows.Count;
            PauseResumeBtn.IsEnabled = true;
            StatSummaryText.Text = string.Format("通过 0 / {0}  ·  0 B / {1}", _allRows.Count, FormatUtilities.FormatBytes(totalBytes));
            VerdictHeadlineText.Text = string.Format("正在执行 SHA-256 体检 (0 / {0})", _allRows.Count);
            ApplyFilterAndBind();

            ManifestAuditResult auditResult = null;
            try
            {
                auditResult = await Task.Run(delegate
                {
                    return ManifestAuditor.ExecuteAudit(_auditRootDir, parsed, token, pauseCtrl, delegate(ManifestAuditProgress prog)
                    {
                        if (_isClosed || myGen != _auditGeneration) return;
                        try
                        {
                            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                            {
                                // Critical race guard: ignore late queued progress ticks after pause or completion
                                if (_isClosed || !_isRunning || _isPaused || myGen != _auditGeneration) return;
                                UpdateLiveProgressUi(prog);
                            }));
                        }
                        catch { }
                    });
                }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (_isClosed || myGen != _auditGeneration) return;
                _isRunning = false;
                _isPaused = false;
                PauseResumeBtn.Visibility = Visibility.Collapsed;
                AbortAuditBtn.Visibility = Visibility.Collapsed;
                RestartAuditBtn.Visibility = Visibility.Visible;
                VerdictStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "ErrorFgBrush");
                VerdictHeadlineText.Text = "复核过程异常中止：" + ex.Message;
                return;
            }

            if (_isClosed || myGen != _auditGeneration) return;

            _isRunning = false;
            _isPaused = false;
            _lastAuditResult = auditResult;

            if (auditResult != null && auditResult.Items != null)
            {
                for (int i = 0; i < auditResult.Items.Count && i < _allRows.Count; i++)
                    _allRows[i].ApplyResult(auditResult.Items[i]);
            }

            ApplyFinalVerdictVisuals(auditResult);

            if (auditResult != null && auditResult.AnomalyCount > 0 && FilterAnomalyRadio != null)
            {
                _activeFilter = "anomaly";
                if (FilterAnomalyRadio.IsChecked != true)
                    FilterAnomalyRadio.IsChecked = true;
                else
                    ApplyFilterAndBind();
            }
            else
            {
                ApplyFilterAndBind();
            }

            if (_logCallback != null && auditResult != null)
            {
                string logSummary = auditResult.WasCancelled
                    ? string.Format("[清单复核] 已中止「{0}」（已完成 {1}/{2}，异常 {3}）", _projectTitle, auditResult.CompletedFiles, auditResult.TotalFiles, auditResult.AnomalyCount)
                    : (auditResult.AllPassed
                        ? string.Format("[清单复核] 「{0}」体检全部通过：{1}/{2} 文件完好无损（{3}，{4:0.1}s）",
                            _projectTitle, auditResult.PassedCount, auditResult.TotalFiles, FormatUtilities.FormatBytes(auditResult.ProcessedBytes), auditResult.ElapsedSeconds)
                        : string.Format("[清单复核] 「{0}」检出 {1} 项异常（通过 {2} · 损坏 {3} · 大小异常 {4} · 缺失 {5} · 读错 {6}）",
                            _projectTitle, auditResult.AnomalyCount, auditResult.PassedCount, auditResult.HashMismatchCount,
                            auditResult.SizeMismatchCount, auditResult.MissingCount, auditResult.ReadErrorCount));
                try { _logCallback(logSummary); } catch { }
            }
        }

        private void ApplyPauseButtonVisual(bool paused)
        {
            if (PauseResumeBtn == null) return;
            PauseResumeBtn.Content = paused ? "继续复核" : "暂停";
            PauseResumeBtn.Style = TryFindResource(paused ? "FluentAccentButtonStyle" : "FluentButtonStyle") as Style;
            PauseResumeBtn.Padding = paused ? new Thickness(14, 6, 14, 6) : new Thickness(13, 5, 13, 5);
        }

        private void UpdateLiveProgressUi(ManifestAuditProgress p)
        {
            if (p == null) return;
            if (p.LatestCompletedItem != null)
            {
                int idx = p.LatestCompletedItem.Index;
                if (idx >= 0 && idx < _allRows.Count)
                    _allRows[idx].ApplyResult(p.LatestCompletedItem);
            }

            _lastCompletedFiles = p.CompletedFiles;
            _lastTotalFiles = p.TotalFiles;
            _lastAnomalyCount = p.AnomalyCount;

            double pct = p.TotalBytes > 0
                ? Math.Min(100.0, (p.ProcessedBytes * 100.0) / p.TotalBytes)
                : (p.TotalFiles > 0 ? Math.Min(100.0, (p.CompletedFiles * 100.0) / p.TotalFiles) : 0.0);
            AuditProgressBar.Value = pct;

            int corruptOrErr = p.HashMismatchCount + p.SizeMismatchCount + p.ReadErrorCount + p.InvalidPathCount;
            StatSummaryText.Text = string.Format("通过 {0} / {1}  ·  {2} / {3}",
                p.PassedCount, p.TotalFiles,
                FormatUtilities.FormatBytes(p.ProcessedBytes),
                FormatUtilities.FormatBytes(p.TotalBytes));
            UpdateAnomalyPills(corruptOrErr, p.MissingCount);

            VerdictHeadlineText.Text = p.AnomalyCount > 0
                ? string.Format("正在执行 SHA-256 体检 ({0} / {1} · 异常 {2})", p.CompletedFiles, p.TotalFiles, p.AnomalyCount)
                : string.Format("正在执行 SHA-256 体检 ({0} / {1})", p.CompletedFiles, p.TotalFiles);

            if (p.AnomalyCount > 0)
            {
                AuditProgressBar.SetResourceReference(ProgressBar.ForegroundProperty, "ErrorFgBrush");
                VerdictStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "ErrorFgBrush");
            }

            string speedStr = p.SpeedBytesPerSec > 1024.0
                ? (FormatUtilities.FormatBytes((long)p.SpeedBytesPerSec) + "/s")
                : "";
            string etaStr = p.EtaSeconds >= 1.0 ? ("剩余 " + FormatDuration(p.EtaSeconds)) : "";
            if (!string.IsNullOrEmpty(speedStr) && !string.IsNullOrEmpty(etaStr))
                SpeedEtaText.Text = speedStr + " · " + etaStr;
            else
                SpeedEtaText.Text = !string.IsNullOrEmpty(speedStr) ? speedStr : etaStr;

            CurrentFileText.Text = p.CurrentFileRelPath ?? "";
            UpdateFilterCounts(p.AnomalyCount, p.PassedCount);

            // Live refresh when user is already viewing a filtered tab ("仅看异常" or "通过") during audit
            if (p.LatestCompletedItem != null)
            {
                if (_activeFilter == "anomaly" && p.LatestCompletedItem.IsAnomaly)
                {
                    _lastLiveFilterRebindUtc = DateTime.UtcNow;
                    ApplyFilterAndBind();
                }
                else if (_activeFilter == "passed" && p.LatestCompletedItem.State == ManifestAuditItemState.Passed)
                {
                    DateTime nowUtc = DateTime.UtcNow;
                    if ((nowUtc - _lastLiveFilterRebindUtc).TotalMilliseconds >= 250.0 || p.CompletedFiles >= p.TotalFiles)
                    {
                        _lastLiveFilterRebindUtc = nowUtc;
                        ApplyFilterAndBind();
                    }
                }
            }
        }

        private void UpdateAnomalyPills(int corruptOrErr, int missing)
        {
            if (StatCorruptPill != null && StatCorruptText != null)
            {
                StatCorruptPill.Visibility = corruptOrErr > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (corruptOrErr > 0)
                    StatCorruptText.Text = string.Format("损坏/读错 {0}", corruptOrErr);
            }
            if (StatMissingPill != null && StatMissingText != null)
            {
                StatMissingPill.Visibility = missing > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (missing > 0)
                    StatMissingText.Text = string.Format("缺失 {0}", missing);
            }
        }

        private void ApplyFinalVerdictVisuals(ManifestAuditResult r)
        {
            PauseResumeBtn.Visibility = Visibility.Collapsed;
            AbortAuditBtn.Visibility = Visibility.Collapsed;
            RestartAuditBtn.Visibility = Visibility.Visible;
            ExportReportBtn.IsEnabled = (r != null && r.Items != null && r.Items.Count > 0);
            CurrentFileText.Text = "";

            if (r == null) return;

            int corruptOrErr = r.HashMismatchCount + r.SizeMismatchCount + r.ReadErrorCount + r.InvalidPathCount;
            StatSummaryText.Text = string.Format("通过 {0} / {1}  ·  {2} / {3}",
                r.PassedCount, r.TotalFiles,
                FormatUtilities.FormatBytes(r.ProcessedBytes),
                FormatUtilities.FormatBytes(r.TotalBytes));
            UpdateAnomalyPills(corruptOrErr, r.MissingCount);

            StrategyBadgeText.Text = FormatCompactStrategyLabel(r.ManifestFormat, r.StorageMedia, r.UsedDirectPhysicalRead);
            StrategyBadgeBorder.ToolTip = string.Format("依据清单：{0}\n介质策略：{1} · {2} · {3} 线程",
                Path.GetFileName(r.ManifestPath ?? ""),
                DriveService.FormatStorageMediaKind(r.StorageMedia),
                r.UsedDirectPhysicalRead ? "物理直读" : "顺序缓冲读",
                r.WorkerCount);

            if (r.WasCancelled)
            {
                AuditProgressBar.Value = r.TotalFiles > 0 ? Math.Min(100.0, (r.CompletedFiles * 100.0) / r.TotalFiles) : 0.0;
                AuditProgressBar.SetResourceReference(ProgressBar.ForegroundProperty, "WarnFgBrush");
                VerdictStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WarnFgBrush");
                VerdictHeadlineText.Text = r.AnomalyCount > 0
                    ? string.Format("已中止复核 ({0} / {1} · 异常 {2})", r.CompletedFiles, r.TotalFiles, r.AnomalyCount)
                    : string.Format("已中止复核 ({0} / {1})", r.CompletedFiles, r.TotalFiles);
            }
            else if (r.AllPassed)
            {
                AuditProgressBar.Value = 100.0;
                AuditProgressBar.SetResourceReference(ProgressBar.ForegroundProperty, "SuccessFgBrush");
                VerdictStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SuccessFgBrush");
                VerdictHeadlineText.Text = string.Format("全部通过 · {0} 个归档文件 SHA-256 完好无损", r.PassedCount);
            }
            else
            {
                AuditProgressBar.Value = 100.0;
                AuditProgressBar.SetResourceReference(ProgressBar.ForegroundProperty, "ErrorFgBrush");
                VerdictStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "ErrorFgBrush");
                VerdictHeadlineText.Text = string.Format("检出 {0} 项异常（损坏/读错 {1} · 缺失 {2}）",
                    r.AnomalyCount, corruptOrErr, r.MissingCount);
            }

            string avgSpeed = r.AverageSpeedBytesPerSec > 1024.0
                ? string.Format("平均 {0}/s · ", FormatUtilities.FormatBytes((long)r.AverageSpeedBytesPerSec))
                : "";
            SpeedEtaText.Text = string.Format("{0}耗时 {1:0.1}s", avgSpeed, r.ElapsedSeconds);

            UpdateFilterCounts(r.AnomalyCount, r.PassedCount);
        }

        private void UpdateFilterCounts(int anomalies, int passed)
        {
            if (FilterAnomalyRadio != null)
                FilterAnomalyRadio.Content = anomalies > 0 ? string.Format("异常 ({0})", anomalies) : "仅看异常";
            if (FilterPassedRadio != null)
                FilterPassedRadio.Content = passed > 0 ? string.Format("通过 ({0})", passed) : "通过";
        }

        private void ApplyFilterAndBind()
        {
            if (AuditListBox == null) return;
            string q = SearchBox != null ? (SearchBox.Text ?? "").Trim() : "";
            if (SearchPlaceholderText != null)
                SearchPlaceholderText.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
            if (SearchClearBtn != null)
                SearchClearBtn.Visibility = string.IsNullOrEmpty(q) ? Visibility.Collapsed : Visibility.Visible;

            List<AuditDisplayRow> filtered = new List<AuditDisplayRow>();
            for (int i = 0; i < _allRows.Count; i++)
            {
                AuditDisplayRow row = _allRows[i];
                if (_activeFilter == "anomaly" && !row.IsAnomaly) continue;
                if (_activeFilter == "passed" && row.State != ManifestAuditItemState.Passed) continue;

                if (!string.IsNullOrEmpty(q))
                {
                    bool hit = (row.RelativePath ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                        || (row.DetailText ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                        || (row.StateLabel ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!hit) continue;
                }
                filtered.Add(row);
            }

            AuditListBox.ItemsSource = filtered;
            if (_allRows.Count > 0 && filtered.Count == 0)
            {
                if (_isRunning)
                {
                    EmptyListTitleText.Text = _activeFilter == "anomaly"
                        ? "复核进行中，暂未检出异常文件..."
                        : "复核进行中，当前筛选条件下暂无匹配文件...";
                }
                else if (_lastAuditResult != null && _lastAuditResult.WasCancelled)
                {
                    EmptyListTitleText.Text = _activeFilter == "anomaly"
                        ? "已中止复核，已完成部分暂未检出异常文件"
                        : "当前筛选条件下无匹配文件";
                }
                else
                {
                    EmptyListTitleText.Text = _activeFilter == "anomaly"
                        ? "未发现任何损坏或缺失文件"
                        : "当前筛选条件下无匹配文件";
                }
                EmptyListSubText.Text = "";
                EmptyListPanel.Visibility = Visibility.Visible;
            }
            else if (_allRows.Count > 0)
            {
                EmptyListPanel.Visibility = Visibility.Collapsed;
            }
        }

        private static string FormatDuration(double seconds)
        {
            if (seconds < 0) seconds = 0;
            TimeSpan ts = TimeSpan.FromSeconds(Math.Ceiling(seconds));
            if (ts.TotalHours >= 1.0)
                return string.Format("{0:00}:{1:00}:{2:00}", (int)ts.TotalHours, ts.Minutes, ts.Seconds);
            return string.Format("{0:00}:{1:00}", ts.Minutes, ts.Seconds);
        }

        private void ShowFeedback(string text, bool isWarning)
        {
            if (AuditFeedbackBanner == null || AuditFeedbackText == null) return;
            AuditFeedbackText.Text = text ?? "";
            AuditFeedbackBanner.SetResourceReference(Border.BackgroundProperty, isWarning ? "WarnBgBrush" : "SuccessBgBrush");
            AuditFeedbackBanner.SetResourceReference(Border.BorderBrushProperty, isWarning ? "WarnFgBrush" : "SuccessFgBrush");
            AuditFeedbackText.SetResourceReference(TextBlock.ForegroundProperty, isWarning ? "WarnFgBrush" : "SuccessFgBrush");
            AuditFeedbackBanner.Visibility = Visibility.Visible;

            if (_feedbackTimer == null)
            {
                _feedbackTimer = new DispatcherTimer();
                _feedbackTimer.Interval = TimeSpan.FromSeconds(3.5);
                _feedbackTimer.Tick += delegate
                {
                    if (_feedbackTimer != null) _feedbackTimer.Stop();
                    if (AuditFeedbackBanner != null) AuditFeedbackBanner.Visibility = Visibility.Collapsed;
                };
            }
            _feedbackTimer.Stop();
            _feedbackTimer.Start();
        }

        private void PauseResumeBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!_isRunning || _pauseController == null) return;
            if (!_isPaused)
            {
                _isPaused = true;
                _pauseController.Pause();
                ApplyPauseButtonVisual(true);
                VerdictStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WarnFgBrush");
                AuditProgressBar.SetResourceReference(ProgressBar.ForegroundProperty, "WarnFgBrush");
                VerdictHeadlineText.Text = string.Format("已暂停复核 ({0} / {1})", _lastCompletedFiles, _lastTotalFiles);
                SpeedEtaText.Text = string.Format("已暂停 · 耗时 {0:0.1}s", _pauseController.ActiveElapsedSeconds);
                CurrentFileText.Text = "";
            }
            else
            {
                _isPaused = false;
                _pauseController.Resume();
                ApplyPauseButtonVisual(false);
                string activeBrush = _lastAnomalyCount > 0 ? "ErrorFgBrush" : "AccentBrush";
                VerdictStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, activeBrush);
                AuditProgressBar.SetResourceReference(ProgressBar.ForegroundProperty, activeBrush);
                VerdictHeadlineText.Text = _lastAnomalyCount > 0
                    ? string.Format("正在执行 SHA-256 体检 ({0} / {1} · 异常 {2})", _lastCompletedFiles, _lastTotalFiles, _lastAnomalyCount)
                    : string.Format("正在执行 SHA-256 体检 ({0} / {1})", _lastCompletedFiles, _lastTotalFiles);
                SpeedEtaText.Text = "继续校验中...";
            }
        }

        private void FilterRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (FilterAnomalyRadio != null && FilterAnomalyRadio.IsChecked == true) _activeFilter = "anomaly";
            else if (FilterPassedRadio != null && FilterPassedRadio.IsChecked == true) _activeFilter = "passed";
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

        private AuditDisplayRow GetContextRow(object sender)
        {
            MenuItem mi = sender as MenuItem;
            ContextMenu cm = mi != null ? mi.Parent as ContextMenu : null;
            FrameworkElement target = cm != null ? cm.PlacementTarget as FrameworkElement : null;
            AuditDisplayRow row = target != null ? target.Tag as AuditDisplayRow : null;
            if (row == null && AuditListBox != null)
                row = AuditListBox.SelectedItem as AuditDisplayRow;
            return row;
        }

        private void AuditRowContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            ContextMenu cm = sender as ContextMenu;
            if (cm == null) return;
            FrameworkElement target = cm.PlacementTarget as FrameworkElement;
            AuditDisplayRow row = target != null ? target.Tag as AuditDisplayRow : null;
            bool exists = row != null && !string.IsNullOrEmpty(row.FullPath) && File.Exists(row.FullPath);
            foreach (object obj in cm.Items)
            {
                MenuItem mi = obj as MenuItem;
                if (mi == null) continue;
                string tag = mi.Tag as string;
                if (tag == "reveal") mi.IsEnabled = exists;
                else if (tag == "copy_path") mi.IsEnabled = row != null && (!string.IsNullOrEmpty(row.FullPath) || !string.IsNullOrEmpty(row.RelativePath));
                else if (tag == "copy_expected") mi.IsEnabled = row != null && !string.IsNullOrEmpty(row.ExpectedSha256);
                else if (tag == "copy_actual") mi.IsEnabled = row != null && !string.IsNullOrEmpty(row.ActualSha256);
            }
        }

        private void CtxRevealFile_Click(object sender, RoutedEventArgs e)
        {
            AuditDisplayRow row = GetContextRow(sender);
            if (row == null || string.IsNullOrEmpty(row.FullPath)) return;
            string msg;
            DriveService.RevealInExplorer(row.FullPath, out msg);
        }

        private void CtxCopyFilePath_Click(object sender, RoutedEventArgs e)
        {
            AuditDisplayRow row = GetContextRow(sender);
            if (row == null) return;
            string text = !string.IsNullOrEmpty(row.FullPath) ? row.FullPath : row.RelativePath;
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                Clipboard.SetDataObject(text, true);
                ShowFeedback("已复制文件路径", false);
            }
            catch { }
        }

        private void CtxCopyExpectedHash_Click(object sender, RoutedEventArgs e)
        {
            AuditDisplayRow row = GetContextRow(sender);
            if (row == null || string.IsNullOrEmpty(row.ExpectedSha256)) return;
            try
            {
                Clipboard.SetDataObject(row.ExpectedSha256, true);
                ShowFeedback("已复制预期 SHA-256", false);
            }
            catch { }
        }

        private void CtxCopyActualHash_Click(object sender, RoutedEventArgs e)
        {
            AuditDisplayRow row = GetContextRow(sender);
            if (row == null || string.IsNullOrEmpty(row.ActualSha256)) return;
            try
            {
                Clipboard.SetDataObject(row.ActualSha256, true);
                ShowFeedback("已复制实测 SHA-256", false);
            }
            catch { }
        }

        private void AuditListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            AuditDisplayRow row = AuditListBox != null ? AuditListBox.SelectedItem as AuditDisplayRow : null;
            if (row == null || string.IsNullOrEmpty(row.FullPath) || !File.Exists(row.FullPath)) return;
            string msg;
            DriveService.RevealInExplorer(row.FullPath, out msg);
        }

        private void OpenManifestBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_resolvedManifestPath) || !File.Exists(_resolvedManifestPath)) return;
            try
            {
                string ext = Path.GetExtension(_resolvedManifestPath) ?? "";
                if (string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".mhl", StringComparison.OrdinalIgnoreCase))
                {
                    string notepadExe = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                    Process.Start(new ProcessStartInfo { FileName = notepadExe, Arguments = "\"" + _resolvedManifestPath + "\"", UseShellExecute = false });
                }
                else
                {
                    Process.Start(new ProcessStartInfo { FileName = _resolvedManifestPath, UseShellExecute = true });
                }
            }
            catch (Exception ex)
            {
                ShowFeedback("无法打开清单文件：" + ex.Message, true);
            }
        }

        private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_auditRootDir) || !Directory.Exists(_auditRootDir)) return;
            try
            {
                string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                string normDir = Path.GetFullPath(_auditRootDir);
                string argDir = normDir.Length > 3 ? normDir.TrimEnd('\\', '/') : normDir;
                Process.Start(explorerExe, "\"" + argDir + "\"");
            }
            catch (Exception ex)
            {
                ShowFeedback("无法打开目录：" + ex.Message, true);
            }
        }

        private void ExportReportBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_lastAuditResult == null || _isRunning) return;
            try
            {
                string saved = ManifestAuditor.WriteAuditReport(_lastAuditResult, null);
                ShowFeedback("已导出：" + Path.GetFileName(saved), false);
                if (_logCallback != null)
                    _logCallback("[清单复核] 已导出体检报告：" + saved);
            }
            catch (Exception ex)
            {
                ShowFeedback("导出失败：" + ex.Message, true);
            }
        }

        private void AbortAuditBtn_Click(object sender, RoutedEventArgs e)
        {
            AbortAuditBtn.IsEnabled = false;
            PauseResumeBtn.IsEnabled = false;
            VerdictHeadlineText.Text = "正在安全中止复核...";
            CancelRunningAudit();
        }

        private void RestartAuditBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isRunning) return;
            if (FilterAllRadio != null) FilterAllRadio.IsChecked = true;
            StartAuditAsync();
        }

        private void DismissFeedbackBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_feedbackTimer != null) _feedbackTimer.Stop();
            if (AuditFeedbackBanner != null) AuditFeedbackBanner.Visibility = Visibility.Collapsed;
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
