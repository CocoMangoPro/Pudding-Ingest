using System;
using System.Collections.Generic;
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
    public partial class RenamerWindow : Window
    {
        private bool _darkTheme;
        private readonly string _currentSourceDir;
        private readonly string _currentTargetDir;
        private readonly NevR3dRenamer _renamer;
        private readonly Action<List<string>, List<string>> _saveDirsCallback;
        private readonly WindowBoundsState _initialBounds;
        private readonly Action<WindowBoundsState> _saveBoundsCallback;
        private List<string> _recentDirs;
        private List<string> _favoriteDirs;
        private List<RenameItem> _items = new List<RenameItem>();

        private DispatcherTimer _pathDebounceTimer;
        private DispatcherTimer _bannerAutoHideTimer;
        private DateTime _quickPopupClosedUtc = DateTime.MinValue;
        private int _scanGeneration = 0;
        private int _thumbGeneration = 0;
        private bool _isScanning = false;
        private bool _isDebouncePending = false;
        private bool _isClosed = false;
        private bool _hasScannedOnce = false;
        private bool _suppressTextDebounce = false;
        private int _oppositeExtCount = 0;
        private string _scannedInputPath = "";
        private bool _scannedToR3d = true;
        private bool _scannedRecursive = true;

        private readonly SemaphoreSlim _fastThumbGate = new SemaphoreSlim(3, 3);
        private readonly object _shellQueueLock = new object();
        private readonly Queue<KeyValuePair<RenameItem, int>> _shellThumbQueue = new Queue<KeyValuePair<RenameItem, int>>();
        private readonly AutoResetEvent _shellQueueSignal = new AutoResetEvent(false);
        private Thread _shellThumbThread;
        private int _inflightThumbs = 0;

        public RenamerWindow(bool darkTheme, string currentSourceDir, string currentTargetDir)
            : this(darkTheme, currentSourceDir, currentTargetDir, null, null, null, null)
        {
        }

        public RenamerWindow(
            bool darkTheme,
            string currentSourceDir,
            string currentTargetDir,
            IList<string> recentDirs,
            IList<string> favoriteDirs,
            Action<List<string>, List<string>> saveDirsCallback)
            : this(darkTheme, currentSourceDir, currentTargetDir, recentDirs, favoriteDirs, saveDirsCallback, null, null, null)
        {
        }

        public RenamerWindow(
            bool darkTheme,
            string currentSourceDir,
            string currentTargetDir,
            IList<string> recentDirs,
            IList<string> favoriteDirs,
            Action<List<string>, List<string>> saveDirsCallback,
            WindowBoundsState savedBounds,
            Action<WindowBoundsState> saveBoundsCallback)
            : this(darkTheme, currentSourceDir, currentTargetDir, recentDirs, favoriteDirs, saveDirsCallback, null, savedBounds, saveBoundsCallback)
        {
        }

        internal RenamerWindow(
            bool darkTheme,
            string currentSourceDir,
            string currentTargetDir,
            IList<string> recentDirs,
            IList<string> favoriteDirs,
            Action<List<string>, List<string>> saveDirsCallback,
            string customHistoryFile)
            : this(darkTheme, currentSourceDir, currentTargetDir, recentDirs, favoriteDirs, saveDirsCallback, customHistoryFile, null, null)
        {
        }

        internal RenamerWindow(
            bool darkTheme,
            string currentSourceDir,
            string currentTargetDir,
            IList<string> recentDirs,
            IList<string> favoriteDirs,
            Action<List<string>, List<string>> saveDirsCallback,
            string customHistoryFile,
            WindowBoundsState savedBounds,
            Action<WindowBoundsState> saveBoundsCallback)
        {
            InitializeComponent();
            _darkTheme = darkTheme;
            _currentSourceDir = (currentSourceDir ?? "").Trim();
            _currentTargetDir = (currentTargetDir ?? "").Trim();
            _recentDirs = IngestSettings.SanitizeRecentDirectories(recentDirs, IngestSettings.MaxRecentRenamerDirs);
            _favoriteDirs = IngestSettings.SanitizeRecentDirectories(favoriteDirs, IngestSettings.MaxFavoriteTargetDirs);
            _saveDirsCallback = saveDirsCallback;
            _initialBounds = savedBounds != null ? savedBounds.Clone() : null;
            _saveBoundsCallback = saveBoundsCallback;
            _renamer = new NevR3dRenamer(customHistoryFile);

            if (_initialBounds != null)
                Win11Backdrop.ApplySavedWindowBounds(this, _initialBounds);

            SourceInitialized += delegate
            {
                if (_initialBounds == null && WindowStartupLocation != WindowStartupLocation.Manual)
                    Win11Backdrop.ApplyInitialOrSavedWindowBounds(this, null, Owner);
                Win11Backdrop.ApplyWin11Theme(this, _darkTheme);
                UpdateWindowChromeForState();
            };
            Loaded += RenamerWindow_Loaded;
            Closing += RenamerWindow_Closing;
            Closed += RenamerWindow_Closed;
            PreviewKeyDown += RenamerWindow_PreviewKeyDown;

            // Always open with a completely blank path box so stale folders are never renamed by accident.
            _suppressTextDebounce = true;
            try
            {
                PathInputBox.Text = "";
            }
            finally
            {
                _suppressTextDebounce = false;
            }

            RefreshUndoState();
        }

        private void RenamerWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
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

        public string CurrentInputPath
        {
            get { return PathInputBox != null ? PathInputBox.Text.Trim() : ""; }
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

        private void RenamerWindow_StateChanged(object sender, EventArgs e)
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

        internal void SetPathForSmoke(string path)
        {
            SetPathAndScan(path ?? "");
        }

        internal void WaitForScanAndThumbsForSmoke(int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(300, timeoutMs));
            int idlePasses = 0;
            while (!_isClosed && DateTime.UtcNow < deadline)
            {
                UpdateLayout();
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

                bool busy = _isScanning || Volatile.Read(ref _inflightThumbs) > 0;
                if (!busy)
                {
                    idlePasses++;
                    if (idlePasses >= 3) break;
                }
                else
                {
                    idlePasses = 0;
                }
                Thread.Sleep(25);
            }
        }

        private void RenamerWindow_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateFluidColumns();
            UpdateTableAndStats();
        }

        private void RenamerWindow_Closed(object sender, EventArgs e)
        {
            _isClosed = true;
            _scanGeneration++;
            Interlocked.Increment(ref _thumbGeneration);
            if (_pathDebounceTimer != null) _pathDebounceTimer.Stop();
            if (_bannerAutoHideTimer != null) _bannerAutoHideTimer.Stop();
            try { _shellQueueSignal.Set(); } catch { }
        }

        private void RenamerWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (QuickPathPopup != null && QuickPathPopup.IsOpen)
                {
                    QuickPathPopup.IsOpen = false;
                    e.Handled = true;
                    return;
                }
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.F5)
            {
                TriggerScanAsync(false);
                e.Handled = true;
            }
        }

        private void PathInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (_pathDebounceTimer != null) _pathDebounceTimer.Stop();
                TriggerScanAsync(false);
                e.Handled = true;
            }
            else if ((e.Key == Key.Down && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt) || e.Key == Key.F4)
            {
                ToggleQuickPathPopup();
                e.Handled = true;
            }
        }

        private void PersistDirLists()
        {
            if (_saveDirsCallback != null)
            {
                try
                {
                    _saveDirsCallback(new List<string>(_recentDirs), new List<string>(_favoriteDirs));
                }
                catch { }
            }
        }

        private void RecordRecentDirectory(string dirPath)
        {
            string norm = IngestSettings.NormalizeRecentDirectoryPath(dirPath);
            if (string.IsNullOrEmpty(norm)) return;
            _recentDirs = IngestSettings.RecordRecentDirectory(_recentDirs, norm, IngestSettings.MaxRecentRenamerDirs);
            PersistDirLists();
        }

        private void ToggleFavoriteDirectory(string dirPath)
        {
            string norm = IngestSettings.NormalizeRecentDirectoryPath(dirPath);
            if (string.IsNullOrEmpty(norm)) return;

            bool wasFav = IngestSettings.IsDirectoryInList(_favoriteDirs, norm);
            bool isNowFav;
            List<string> updated = IngestSettings.ToggleFavoriteDirectory(
                _favoriteDirs, norm, IngestSettings.MaxFavoriteTargetDirs, out isNowFav);
            if (!wasFav && !isNowFav && updated.Count >= IngestSettings.MaxFavoriteTargetDirs)
            {
                ShowFeedbackBanner(
                    string.Format("收藏地址已达上限（{0} 个），请先取消部分旧收藏。", IngestSettings.MaxFavoriteTargetDirs),
                    "warn",
                    true);
                return;
            }

            _favoriteDirs = updated;
            PersistDirLists();
        }

        private void RefreshUndoState()
        {
            if (UndoBtn == null) return;
            string ts, sampleDir;
            int opCount;
            if (_renamer.PeekLastBatchSummary(out ts, out sampleDir, out opCount))
            {
                UndoBtn.Visibility = Visibility.Visible;
                UndoBtn.IsEnabled = true;
                UndoBtn.ToolTip = string.Format(
                    "撤销上一批重命名\n时间：{0}\n涉及：{1} 个文件\n目录：{2}",
                    ts, opCount, sampleDir);
            }
            else
            {
                UndoBtn.Visibility = Visibility.Collapsed;
                UndoBtn.IsEnabled = false;
                UndoBtn.ToolTip = null;
            }
        }

        private void QuickPathBtn_Click(object sender, RoutedEventArgs e)
        {
            if ((DateTime.UtcNow - _quickPopupClosedUtc).TotalMilliseconds < 180)
                return;
            ToggleQuickPathPopup();
        }

        private void ToggleQuickPathPopup()
        {
            if (QuickPathPopup == null) return;
            if (QuickPathPopup.IsOpen)
            {
                QuickPathPopup.IsOpen = false;
                return;
            }
            PopulateQuickPathPopup();
            if (PathSplitBorder != null)
            {
                PathSplitBorder.Tag = "open";
                if (QuickPathPopup.Child is FrameworkElement)
                {
                    double w = PathSplitBorder.ActualWidth;
                    if (w > 260)
                        ((FrameworkElement)QuickPathPopup.Child).Width = Math.Min(580, w);
                }
            }
            QuickPathPopup.IsOpen = true;
        }

        private void QuickPathPopup_Closed(object sender, EventArgs e)
        {
            _quickPopupClosedUtc = DateTime.UtcNow;
            if (PathSplitBorder != null)
                PathSplitBorder.Tag = null;
        }

        private static bool IsLocalDriveRootMounted(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return false;
            try
            {
                if (dirPath.StartsWith("\\\\", StringComparison.Ordinal)) return true;
                string root = Path.GetPathRoot(dirPath);
                return !string.IsNullOrEmpty(root) && Directory.Exists(root);
            }
            catch
            {
                return false;
            }
        }

        private void PopulateQuickPathPopup()
        {
            if (QuickPathPopupPanel == null) return;
            QuickPathPopupPanel.Children.Clear();

            string rawCurrent = PathInputBox != null ? PathInputBox.Text.Trim() : "";
            string activeNorm = "";
            if (!string.IsNullOrEmpty(rawCurrent) && rawCurrent.IndexOf('|') < 0 && rawCurrent.IndexOf('\n') < 0)
            {
                activeNorm = IngestSettings.NormalizeRecentDirectoryPath(rawCurrent);
            }

            List<string> favDirs = IngestSettings.SanitizeRecentDirectories(_favoriteDirs, IngestSettings.MaxFavoriteTargetDirs);
            List<string> recentDirs = IngestSettings.SanitizeRecentDirectories(_recentDirs, IngestSettings.MaxRecentRenamerDirs);
            List<string> unpinnedRecent = new List<string>();
            for (int i = 0; i < recentDirs.Count; i++)
            {
                if (!IngestSettings.IsDirectoryInList(favDirs, recentDirs[i]))
                    unpinnedRecent.Add(recentDirs[i]);
            }

            // Optional session quick-fill entries (not already in Favorites or Recent)
            List<KeyValuePair<string, string>> quickShortcuts = new List<KeyValuePair<string, string>>();
            HashSet<string> shownSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < favDirs.Count; i++) shownSet.Add(favDirs[i]);
            for (int i = 0; i < unpinnedRecent.Count; i++) shownSet.Add(unpinnedRecent[i]);

            Action<string, string> addShortcut = delegate(string label, string dir)
            {
                string norm = IngestSettings.NormalizeRecentDirectoryPath(dir);
                if (string.IsNullOrEmpty(norm)) return;
                if (shownSet.Add(norm))
                    quickShortcuts.Add(new KeyValuePair<string, string>(label, norm));
            };
            addShortcut("当前归档目标", _currentTargetDir);
            addShortcut("当前素材源", _currentSourceDir);

            Style menuBtnStyle = TryFindResource("FluentMenuItemButtonStyle") as Style;
            FontFamily iconFont = TryFindResource("IconFont") as FontFamily ?? FontFamily;
            FontFamily appFont = TryFindResource("AppFont") as FontFamily ?? FontFamily;

            bool canQuickPinCurrent = !string.IsNullOrEmpty(activeNorm) && !IngestSettings.IsDirectoryInList(favDirs, activeNorm);
            bool hasAnySection = favDirs.Count > 0 || unpinnedRecent.Count > 0 || quickShortcuts.Count > 0;

            if (canQuickPinCurrent)
            {
                string pinDir = activeNorm;
                Grid pinGrid = new Grid();
                pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                TextBlock starTb = new TextBlock
                {
                    FontFamily = iconFont,
                    Text = "\uE734",
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                starTb.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                Grid.SetColumn(starTb, 0);
                pinGrid.Children.Add(starTb);

                TextBlock pinTitleTb = new TextBlock
                {
                    Text = "收藏当前目录",
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                pinTitleTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                pinTitleTb.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                Grid.SetColumn(pinTitleTb, 1);
                pinGrid.Children.Add(pinTitleTb);

                TextBlock pinPathTb = new TextBlock
                {
                    Text = pinDir,
                    FontFamily = appFont,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                pinPathTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                pinPathTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                Grid.SetColumn(pinPathTb, 2);
                pinGrid.Children.Add(pinPathTb);

                Button pinBtn = new Button
                {
                    Style = menuBtnStyle,
                    Focusable = false,
                    Padding = new Thickness(8, 6, 8, 6),
                    MinHeight = 30,
                    Margin = new Thickness(0, 0, 0, 2),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = pinGrid,
                    ToolTip = "将当前目录固定到「收藏地址」：\n" + pinDir
                };
                pinBtn.Click += delegate(object s, RoutedEventArgs args)
                {
                    args.Handled = true;
                    ToggleFavoriteDirectory(pinDir);
                    PopulateQuickPathPopup();
                };
                QuickPathPopupPanel.Children.Add(pinBtn);

                if (hasAnySection)
                {
                    Separator topSep = new Separator { Margin = new Thickness(4, 3, 4, 5) };
                    topSep.SetResourceReference(Separator.BackgroundProperty, "BorderHairlineBrush");
                    QuickPathPopupPanel.Children.Add(topSep);
                }
            }

            if (favDirs.Count > 0)
            {
                Grid favHeaderGrid = new Grid { Margin = new Thickness(8, 2, 6, 5) };
                favHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                favHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock favHeader = new TextBlock
                {
                    Text = "收藏地址",
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                favHeader.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                favHeader.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                Grid.SetColumn(favHeader, 0);
                favHeaderGrid.Children.Add(favHeader);

                TextBlock favCountTb = new TextBlock
                {
                    Text = string.Format("{0}/{1}", favDirs.Count, IngestSettings.MaxFavoriteTargetDirs),
                    FontFamily = appFont,
                    VerticalAlignment = VerticalAlignment.Center
                };
                favCountTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                favCountTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                Grid.SetColumn(favCountTb, 1);
                favHeaderGrid.Children.Add(favCountTb);

                QuickPathPopupPanel.Children.Add(favHeaderGrid);

                for (int i = 0; i < favDirs.Count; i++)
                {
                    QuickPathPopupPanel.Children.Add(
                        BuildDropdownDirectoryRow(favDirs[i], null, true, activeNorm, menuBtnStyle, iconFont, appFont));
                }
            }

            if (unpinnedRecent.Count > 0)
            {
                if (favDirs.Count > 0)
                {
                    Separator midSep = new Separator { Margin = new Thickness(4, 5, 4, 5) };
                    midSep.SetResourceReference(Separator.BackgroundProperty, "BorderHairlineBrush");
                    QuickPathPopupPanel.Children.Add(midSep);
                }

                Grid recentHeaderGrid = new Grid { Margin = new Thickness(8, 2, 4, 5) };
                recentHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                recentHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock recentHeader = new TextBlock
                {
                    Text = "历史记录",
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                recentHeader.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                recentHeader.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                Grid.SetColumn(recentHeader, 0);
                recentHeaderGrid.Children.Add(recentHeader);

                TextBlock clearLinkTb = new TextBlock { Text = "清空历史" };
                clearLinkTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                clearLinkTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

                Button clearBtn = new Button
                {
                    Style = menuBtnStyle,
                    Focusable = false,
                    Padding = new Thickness(6, 2, 6, 2),
                    MinHeight = 20,
                    VerticalAlignment = VerticalAlignment.Center,
                    Content = clearLinkTb,
                    ToolTip = "清空历史记录（保留所有收藏地址）"
                };
                clearBtn.Click += delegate(object s, RoutedEventArgs args)
                {
                    args.Handled = true;
                    _recentDirs = new List<string>();
                    PersistDirLists();
                    PopulateQuickPathPopup();
                };
                Grid.SetColumn(clearBtn, 1);
                recentHeaderGrid.Children.Add(clearBtn);

                QuickPathPopupPanel.Children.Add(recentHeaderGrid);

                for (int i = 0; i < unpinnedRecent.Count; i++)
                {
                    QuickPathPopupPanel.Children.Add(
                        BuildDropdownDirectoryRow(unpinnedRecent[i], null, false, activeNorm, menuBtnStyle, iconFont, appFont));
                }
            }

            if (quickShortcuts.Count > 0)
            {
                if (favDirs.Count > 0 || unpinnedRecent.Count > 0)
                {
                    Separator botSep = new Separator { Margin = new Thickness(4, 5, 4, 5) };
                    botSep.SetResourceReference(Separator.BackgroundProperty, "BorderHairlineBrush");
                    QuickPathPopupPanel.Children.Add(botSep);
                }

                TextBlock quickHeader = new TextBlock
                {
                    Text = "快捷填入",
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(8, 2, 6, 5)
                };
                quickHeader.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                quickHeader.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                QuickPathPopupPanel.Children.Add(quickHeader);

                for (int i = 0; i < quickShortcuts.Count; i++)
                {
                    QuickPathPopupPanel.Children.Add(
                        BuildDropdownDirectoryRow(quickShortcuts[i].Value, quickShortcuts[i].Key, false, activeNorm, menuBtnStyle, iconFont, appFont));
                }
            }

            if (!hasAnySection)
            {
                TextBlock emptyTb = new TextBlock
                {
                    Text = canQuickPinCurrent
                        ? "暂无收藏或历史记录。可点击上方按钮收藏当前目录，或浏览/拖入目录后自动记入历史。"
                        : "暂无收藏或历史记录。输入路径、浏览或拖入文件夹后将自动记录到历史列表。",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(8, canQuickPinCurrent ? 6 : 8, 8, 6)
                };
                emptyTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                QuickPathPopupPanel.Children.Add(emptyTb);
            }
        }

        private UIElement BuildDropdownDirectoryRow(
            string rawDir,
            string badgeLabel,
            bool isFavorite,
            string activeNorm,
            Style menuBtnStyle,
            FontFamily iconFont,
            FontFamily textFont)
        {
            string capturedDir = rawDir;
            bool isCurrent = !string.IsNullOrEmpty(activeNorm) &&
                string.Equals(capturedDir, activeNorm, StringComparison.OrdinalIgnoreCase);
            bool mounted = IsLocalDriveRootMounted(capturedDir);

            string leafTitle = capturedDir;
            try
            {
                string root = Path.GetPathRoot(capturedDir) ?? "";
                if (!string.Equals(capturedDir, root, StringComparison.OrdinalIgnoreCase))
                {
                    string leaf = Path.GetFileName(capturedDir.TrimEnd('\\', '/'));
                    if (!string.IsNullOrEmpty(leaf))
                        leafTitle = leaf;
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(badgeLabel))
                leafTitle = badgeLabel + " · " + leafTitle;

            Grid outerRow = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            outerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock iconTb = new TextBlock
            {
                FontFamily = iconFont,
                Text = isCurrent ? "\uE73E" : "\uE8B7",
                FontSize = 12,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            iconTb.SetResourceReference(
                TextBlock.ForegroundProperty,
                (isFavorite || isCurrent) ? "AccentBrush" : "TextSecondaryBrush");
            Grid.SetColumn(iconTb, 0);
            rowGrid.Children.Add(iconTb);

            StackPanel textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            TextBlock titleTb = new TextBlock
            {
                Text = leafTitle,
                FontWeight = isCurrent ? FontWeights.Bold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            titleTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeLabel");
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, mounted ? "TextPrimaryBrush" : "TextMutedBrush");
            textStack.Children.Add(titleTb);

            TextBlock pathTb = new TextBlock
            {
                Text = mounted ? capturedDir : (capturedDir + "（磁盘未连接）"),
                FontFamily = textFont,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0)
            };
            pathTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
            pathTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            textStack.Children.Add(pathTb);

            Grid.SetColumn(textStack, 1);
            rowGrid.Children.Add(textStack);

            Button pickBtn = new Button
            {
                Style = menuBtnStyle,
                Focusable = false,
                Padding = new Thickness(8, 5, 6, 5),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = rowGrid,
                ToolTip = capturedDir
            };
            pickBtn.Click += delegate
            {
                if (QuickPathPopup != null) QuickPathPopup.IsOpen = false;
                SetPathAndScan(capturedDir);
            };
            Grid.SetColumn(pickBtn, 0);
            outerRow.Children.Add(pickBtn);

            TextBlock starGlyph = new TextBlock
            {
                FontFamily = iconFont,
                Text = isFavorite ? "\uE735" : "\uE734",
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            starGlyph.SetResourceReference(TextBlock.ForegroundProperty, isFavorite ? "AccentBrush" : "TextMutedBrush");

            Button starBtn = new Button
            {
                Style = menuBtnStyle,
                Focusable = false,
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                Margin = new Thickness(2, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Content = starGlyph,
                ToolTip = isFavorite ? "取消收藏" : "添加到收藏地址"
            };
            starBtn.Click += delegate(object s, RoutedEventArgs args)
            {
                args.Handled = true;
                ToggleFavoriteDirectory(capturedDir);
                PopulateQuickPathPopup();
            };
            Grid.SetColumn(starBtn, 1);
            outerRow.Children.Add(starBtn);

            return outerRow;
        }

        private void SetPathAndScan(string path)
        {
            if (_pathDebounceTimer != null) _pathDebounceTimer.Stop();
            _isDebouncePending = false;
            _suppressTextDebounce = true;
            try
            {
                PathInputBox.Text = path ?? "";
                PathInputBox.CaretIndex = PathInputBox.Text.Length;
            }
            finally
            {
                _suppressTextDebounce = false;
            }
            TriggerScanAsync(false);
        }

        private void BrowseBtn_Click(object sender, RoutedEventArgs e)
        {
            string picked = Win11Backdrop.PickFolder(this, "选择需要批量重命名 .NEV / .R3D 的文件夹", PathInputBox.Text.Trim());
            if (!string.IsNullOrEmpty(picked))
            {
                SetPathAndScan(picked);
            }
        }

        private void ScanBtn_Click(object sender, RoutedEventArgs e)
        {
            TriggerScanAsync(false);
        }

        private void FlipDirectionHintBtn_Click(object sender, RoutedEventArgs e)
        {
            if (NevToR3dRadio.IsChecked == true)
                R3dToNevRadio.IsChecked = true;
            else
                NevToR3dRadio.IsChecked = true;
        }

        private void ResetThumbPipeline()
        {
            Interlocked.Increment(ref _thumbGeneration);
            lock (_shellQueueLock)
            {
                _shellThumbQueue.Clear();
            }
        }

        private bool IsCurrentPreviewFresh()
        {
            if (_isScanning || _isDebouncePending || !_hasScannedOnce)
                return false;
            string curPath = PathInputBox != null ? PathInputBox.Text.Trim() : "";
            bool curToR3d = NevToR3dRadio != null && NevToR3dRadio.IsChecked == true;
            bool curRecursive = RecursiveCheck != null && RecursiveCheck.IsChecked == true;
            return !string.IsNullOrEmpty(curPath)
                && string.Equals(curPath, _scannedInputPath, StringComparison.Ordinal)
                && curToR3d == _scannedToR3d
                && curRecursive == _scannedRecursive;
        }

        private void TriggerScanAsync(bool silentIfMissing)
        {
            if (_isClosed) return;
            if (_pathDebounceTimer != null) _pathDebounceTimer.Stop();
            _isDebouncePending = false;

            string raw = PathInputBox != null ? PathInputBox.Text.Trim() : "";
            if (string.IsNullOrEmpty(raw))
            {
                _scanGeneration++;
                ResetThumbPipeline();
                _isScanning = false;
                _hasScannedOnce = false;
                _oppositeExtCount = 0;
                _scannedInputPath = "";
                _items = new List<RenameItem>();
                UpdateTableAndStats();
                if (!silentIfMissing)
                    ShowFeedbackBanner("请先选择或拖入包含 .NEV / .R3D 文件的目录。", "warn", true);
                return;
            }

            List<string> cleanedPaths = NevR3dRenamer.CleanTargetPaths(new string[] { raw });
            bool anyExists = false;
            string singleExistingDir = null;
            for (int i = 0; i < cleanedPaths.Count; i++)
            {
                try
                {
                    if (Directory.Exists(cleanedPaths[i]))
                    {
                        anyExists = true;
                        if (cleanedPaths.Count == 1)
                            singleExistingDir = cleanedPaths[i];
                    }
                    else if (File.Exists(cleanedPaths[i]))
                    {
                        anyExists = true;
                    }
                }
                catch { }
            }

            if (!anyExists)
            {
                _scanGeneration++;
                ResetThumbPipeline();
                _isScanning = false;
                _hasScannedOnce = true;
                _oppositeExtCount = 0;
                _scannedInputPath = "";
                _items = new List<RenameItem>();
                UpdateTableAndStats();
                if (!silentIfMissing)
                    ShowFeedbackBanner("指定目录不存在或磁盘未连接：" + raw, "warn", true);
                return;
            }

            if (!string.IsNullOrEmpty(singleExistingDir))
                RecordRecentDirectory(singleExistingDir);

            bool toR3d = NevToR3dRadio != null && NevToR3dRadio.IsChecked == true;
            string srcExt = toR3d ? ".NEV" : ".R3D";
            string dstExt = toR3d ? ".R3D" : ".NEV";
            bool recursive = RecursiveCheck != null && RecursiveCheck.IsChecked == true;

            int myGen = ++_scanGeneration;
            ResetThumbPipeline();
            _isScanning = true;
            _scannedInputPath = "";
            _oppositeExtCount = 0;
            _items = new List<RenameItem>();
            UpdateTableAndStats();

            Task.Run(delegate
            {
                List<RenameItem> scanned = null;
                int oppCount = 0;
                try
                {
                    scanned = _renamer.Scan(new string[] { raw }, srcExt, dstExt, recursive);
                    if (scanned == null) scanned = new List<RenameItem>();
                    if (scanned.Count == 0)
                    {
                        List<RenameItem> oppItems = _renamer.Scan(new string[] { raw }, dstExt, srcExt, recursive);
                        oppCount = oppItems != null ? oppItems.Count : 0;
                    }
                }
                catch
                {
                    scanned = new List<RenameItem>();
                    oppCount = 0;
                }

                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_isClosed || myGen != _scanGeneration) return;
                        _isScanning = false;
                        _hasScannedOnce = true;
                        _items = scanned;
                        _oppositeExtCount = oppCount;
                        _scannedInputPath = raw;
                        _scannedToR3d = toR3d;
                        _scannedRecursive = recursive;
                        UpdateTableAndStats();
                    }));
                }
                catch { }
            });
        }

        private void ThumbCell_Loaded(object sender, RoutedEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            if (fe != null)
                RequestThumbnailForItem(fe.DataContext as RenameItem);
        }

        private void ThumbCell_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            RequestThumbnailForItem(e.NewValue as RenameItem);
        }

        private void ThumbCell_ToolTipOpening(object sender, ToolTipEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            RenameItem item = fe != null ? fe.Tag as RenameItem : null;
            if (item == null || !item.HasThumbnail || item.ThumbnailImage == null)
            {
                e.Handled = true;
                return;
            }

            StackPanel panel = new StackPanel { MaxWidth = 260 };
            Border imgFrame = new Border
            {
                CornerRadius = new CornerRadius(5),
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            imgFrame.SetResourceReference(Border.BackgroundProperty, "ThumbMatteBgBrush");
            Image img = new Image
            {
                Source = item.ThumbnailImage,
                MaxWidth = 244,
                MaxHeight = 152,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            imgFrame.Child = img;
            panel.Children.Add(imgFrame);

            TextBlock caption = new TextBlock
            {
                Text = string.Format("{0}  →  {1}  ({2})", item.SrcName, item.DstName, item.FormattedSize),
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            caption.SetResourceReference(TextBlock.FontFamilyProperty, "AppFont");
            caption.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
            caption.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            panel.Children.Add(caption);

            fe.ToolTip = panel;
        }

        private static string ResolveLiveThumbnailPath(RenameItem item)
        {
            if (item == null) return "";
            try
            {
                if (!string.IsNullOrEmpty(item.SrcPath) && File.Exists(item.SrcPath))
                    return item.SrcPath;
                if (!string.IsNullOrEmpty(item.DstPath) && File.Exists(item.DstPath))
                    return item.DstPath;
            }
            catch { }
            return "";
        }

        private void RequestThumbnailForItem(RenameItem item)
        {
            if (_isClosed || item == null || item.HasThumbnail || item.ThumbnailAttempted)
                return;
            item.ThumbnailAttempted = true;

            int myGen = Volatile.Read(ref _thumbGeneration);
            Interlocked.Increment(ref _inflightThumbs);

            Task.Run(delegate
            {
                bool handedToShell = false;
                bool acquired = false;
                try
                {
                    _fastThumbGate.Wait();
                    acquired = true;
                    if (_isClosed || myGen != Volatile.Read(ref _thumbGeneration))
                        return;

                    string path = ResolveLiveThumbnailPath(item);
                    if (string.IsNullOrEmpty(path)) return;

                    MediaItem proxy = new MediaItem
                    {
                        SourcePath = path,
                        FileName = Path.GetFileName(path),
                        Category = MediaCategories.NEV
                    };

                    bool needsShell;
                    ThumbnailResult res = IngestThumbnailService.ExtractFastThumbnail(
                        proxy, 240, ThumbnailQualityTier.Medium, out needsShell);
                    if (_isClosed || myGen != Volatile.Read(ref _thumbGeneration))
                        return;

                    if (res != null && res.Success && res.Bitmap != null)
                    {
                        ApplyThumbnailToItem(item, res.Bitmap, myGen);
                    }
                    else if (needsShell)
                    {
                        handedToShell = true;
                        EnqueueShellThumbnail(item, myGen);
                    }
                }
                catch { }
                finally
                {
                    if (acquired)
                    {
                        try { _fastThumbGate.Release(); } catch { }
                    }
                    if (!handedToShell)
                        Interlocked.Decrement(ref _inflightThumbs);
                }
            });
        }

        private void EnqueueShellThumbnail(RenameItem item, int generation)
        {
            lock (_shellQueueLock)
            {
                if (_isClosed || generation != Volatile.Read(ref _thumbGeneration))
                {
                    Interlocked.Decrement(ref _inflightThumbs);
                    return;
                }
                _shellThumbQueue.Enqueue(new KeyValuePair<RenameItem, int>(item, generation));
                if (_shellThumbThread == null)
                {
                    _shellThumbThread = new Thread(ShellThumbWorkerLoop);
                    _shellThumbThread.IsBackground = true;
                    _shellThumbThread.Name = "RenamerShellThumbSta";
                    _shellThumbThread.SetApartmentState(ApartmentState.STA);
                    _shellThumbThread.Start();
                }
                _shellQueueSignal.Set();
            }
        }

        private void ShellThumbWorkerLoop()
        {
            while (!_isClosed)
            {
                KeyValuePair<RenameItem, int> job;
                bool hasJob = false;
                lock (_shellQueueLock)
                {
                    if (_shellThumbQueue.Count > 0)
                    {
                        job = _shellThumbQueue.Dequeue();
                        hasJob = true;
                    }
                    else
                    {
                        job = new KeyValuePair<RenameItem, int>(null, 0);
                    }
                }

                if (!hasJob)
                {
                    _shellQueueSignal.WaitOne(500);
                    continue;
                }

                try
                {
                    if (!_isClosed && job.Key != null && job.Value == Volatile.Read(ref _thumbGeneration))
                    {
                        string path = ResolveLiveThumbnailPath(job.Key);
                        if (!string.IsNullOrEmpty(path))
                        {
                            MediaItem proxy = new MediaItem
                            {
                                SourcePath = path,
                                FileName = Path.GetFileName(path),
                                Category = MediaCategories.R3D
                            };
                            ThumbnailResult res = IngestThumbnailService.ExtractShellThumbnailSta(
                                proxy, 240, ThumbnailQualityTier.Medium);
                            if (res != null && res.Success && res.Bitmap != null)
                                ApplyThumbnailToItem(job.Key, res.Bitmap, job.Value);
                        }
                    }
                }
                catch { }
                finally
                {
                    Interlocked.Decrement(ref _inflightThumbs);
                }
            }
        }

        private void ApplyThumbnailToItem(RenameItem item, System.Windows.Media.Imaging.BitmapSource bmp, int generation)
        {
            if (_isClosed || item == null || bmp == null) return;
            try
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    if (_isClosed || generation != Volatile.Read(ref _thumbGeneration)) return;
                    item.ThumbnailImage = bmp;
                }));
            }
            catch { }
        }

        private void UpdateTableAndStats()
        {
            if (ItemsListView == null) return;
            ItemsListView.ItemsSource = null;
            ItemsListView.ItemsSource = _items;

            int ready = 0;
            int conflict = 0;
            int success = 0;
            long totalSize = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                RenameItem it = _items[i];
                if (it == null) continue;
                totalSize += it.SizeBytes;
                if (it.Status == "READY") ready++;
                else if (it.Status == "CONFLICT") conflict++;
                else if (it.Status == "SUCCESS") success++;
            }

            bool isEmpty = _items.Count == 0;
            if (StatIdleBadge != null && StatIdleText != null)
            {
                StatIdleBadge.Visibility = (_isScanning || isEmpty) ? Visibility.Visible : Visibility.Collapsed;
                if (_isScanning)
                    StatIdleText.Text = "正在扫描...";
                else if (isEmpty)
                    StatIdleText.Text = _hasScannedOnce ? "0 项匹配" : "等待扫描";
            }

            if (StatReadyBadge != null && StatReadyText != null)
            {
                if (!isEmpty && !_isScanning && (ready > 0 || success > 0))
                {
                    StatReadyBadge.Visibility = Visibility.Visible;
                    StatReadyText.Text = ready > 0
                        ? string.Format("{0} 项就绪", ready)
                        : string.Format("已完成 {0} 项", success);
                }
                else
                {
                    StatReadyBadge.Visibility = Visibility.Collapsed;
                }
            }

            if (StatConflictBadge != null && StatConflictText != null)
            {
                StatConflictBadge.Visibility = (!_isScanning && conflict > 0) ? Visibility.Visible : Visibility.Collapsed;
                if (conflict > 0)
                    StatConflictText.Text = string.Format("{0} 项冲突", conflict);
            }

            if (StatSizeBadge != null && StatSizeText != null)
            {
                StatSizeBadge.Visibility = (!_isScanning && !isEmpty) ? Visibility.Visible : Visibility.Collapsed;
                if (!isEmpty)
                    StatSizeText.Text = FormatUtilities.FormatBytes(totalSize);
            }

            if (ExecuteBtn != null)
            {
                bool canExecute = IsCurrentPreviewFresh() && ready > 0;
                ExecuteBtn.IsEnabled = canExecute;
                ExecuteBtn.Content = _isScanning
                    ? "正在扫描..."
                    : (canExecute
                        ? string.Format("执行重命名 ({0})", ready)
                        : "执行重命名");
            }

            if (EmptyStateBorder != null)
            {
                EmptyStateBorder.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
                if (isEmpty)
                {
                    bool toR3d = NevToR3dRadio != null && NevToR3dRadio.IsChecked == true;
                    string srcExt = toR3d ? ".NEV" : ".R3D";
                    string dstExt = toR3d ? ".R3D" : ".NEV";

                    if (_isScanning)
                    {
                        EmptyStateIcon.Text = "\uE721";
                        EmptyStateTitleText.Text = "正在扫描目录...";
                        EmptyStateDescText.Text = "扫描完成后将刷新可重命名预览列表。";
                        FlipDirectionHintBtn.Visibility = Visibility.Collapsed;
                    }
                    else if (!_hasScannedOnce || string.IsNullOrWhiteSpace(PathInputBox.Text))
                    {
                        EmptyStateIcon.Text = "\uE8B7";
                        EmptyStateTitleText.Text = "拖入含 .NEV / .R3D 的文件夹即可预览";
                        EmptyStateDescText.Text = "也可点击上方「浏览」或地址栏下拉箭头从收藏地址与历史记录中选择目录。";
                        FlipDirectionHintBtn.Visibility = Visibility.Collapsed;
                    }
                    else if (_oppositeExtCount > 0)
                    {
                        EmptyStateIcon.Text = "\uE8AB";
                        EmptyStateTitleText.Text = string.Format("未找到 {0} 文件（检测到 {1} 个 {2} 文件）", srcExt, _oppositeExtCount, dstExt);
                        EmptyStateDescText.Text = "可直接切换转换方向查看预览列表。";
                        FlipDirectionHintBtn.Content = string.Format("切换为 {0} → {1}", dstExt, srcExt);
                        FlipDirectionHintBtn.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        EmptyStateIcon.Text = "\uE721";
                        EmptyStateTitleText.Text = string.Format("当前目录未找到 {0} 文件", srcExt);
                        EmptyStateDescText.Text = "可切换上方转换方向、勾选「包含子文件夹」或拖入其他目录。";
                        FlipDirectionHintBtn.Visibility = Visibility.Collapsed;
                    }
                }
            }
        }

        private void PathInputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressTextDebounce || !IsLoaded) return;

            if (string.IsNullOrWhiteSpace(PathInputBox.Text))
            {
                if (_pathDebounceTimer != null) _pathDebounceTimer.Stop();
                _isDebouncePending = false;
                TriggerScanAsync(true);
                return;
            }

            // Immediately block ExecuteBtn during the 300ms input debounce window so stale _items can never be executed
            _isDebouncePending = true;
            if (ExecuteBtn != null)
            {
                ExecuteBtn.IsEnabled = false;
                ExecuteBtn.Content = "执行重命名";
            }

            if (_pathDebounceTimer == null)
            {
                _pathDebounceTimer = new DispatcherTimer();
                _pathDebounceTimer.Interval = TimeSpan.FromMilliseconds(300);
                _pathDebounceTimer.Tick += delegate
                {
                    if (_pathDebounceTimer != null) _pathDebounceTimer.Stop();
                    _isDebouncePending = false;
                    if (!_isClosed) TriggerScanAsync(true);
                };
            }
            _pathDebounceTimer.Stop();
            _pathDebounceTimer.Start();
        }

        private void ScanOption_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            if (!string.IsNullOrWhiteSpace(PathInputBox.Text))
                TriggerScanAsync(true);
        }

        private void ExecuteBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!IsCurrentPreviewFresh() || _items == null || _items.Count == 0) return;

            int snapGen = _scanGeneration;
            string snapDirText = _scannedInputPath;
            bool snapToR3d = _scannedToR3d;
            List<RenameItem> snapItems = new List<RenameItem>(_items);

            int readyCount = 0;
            for (int i = 0; i < snapItems.Count; i++)
            {
                if (snapItems[i] != null && snapItems[i].Status == "READY") readyCount++;
            }
            if (readyCount == 0) return;

            string directionLabel = snapToR3d ? ".NEV → .R3D" : ".R3D → .NEV";
            MessageBoxResult confirm = MessageBox.Show(this,
                string.Format("确认将以下目录中的 {0} 个文件执行 {1} 重命名吗？\n\n目标路径：{2}\n\n注：若该目录包含已生成的校验清单，修改后缀后原有校验清单中的文件名将不再直接对应。",
                    readyCount, directionLabel, snapDirText),
                "确认批量重命名", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            if (_isClosed || snapGen != _scanGeneration || !IsCurrentPreviewFresh()) return;

            int success, skipped, failed;
            _renamer.ExecuteRename(snapItems, false, out success, out skipped, out failed);
            UpdateTableAndStats();
            RefreshUndoState();

            string tone = failed > 0 ? "warn" : "success";
            ShowFeedbackBanner(
                string.Format("重命名完成：成功 {0} 项{1}{2}",
                    success,
                    skipped > 0 ? string.Format(" · 跳过/冲突 {0} 项", skipped) : "",
                    failed > 0 ? string.Format(" · 失败 {0} 项", failed) : ""),
                tone,
                false);
        }

        private void UndoBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isScanning) return;
            string ts, sampleDir;
            int opCount;
            if (!_renamer.PeekLastBatchSummary(out ts, out sampleDir, out opCount))
            {
                ShowFeedbackBanner("没有可撤销的重命名历史记录。", "info", true);
                RefreshUndoState();
                return;
            }
            MessageBoxResult confirm = MessageBox.Show(this,
                string.Format("确认撤销上一批次的批量重命名操作吗？\n\n操作时间：{0}\n涉及文件：{1} 个\n目录位置：{2}",
                    ts, opCount, sampleDir),
                "确认撤销重命名", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            int failed;
            string msg;
            _renamer.UndoLastBatch(out failed, out msg);
            RefreshUndoState();
            ShowFeedbackBanner(msg, failed > 0 ? "warn" : "success", false);

            if (!string.IsNullOrWhiteSpace(PathInputBox.Text))
                TriggerScanAsync(true);
        }

        private void ShowFeedbackBanner(string message, string tone, bool autoHide)
        {
            if (FeedbackBanner == null || FeedbackBannerText == null || FeedbackBannerIcon == null) return;

            if (tone == "warn")
            {
                FeedbackBanner.SetResourceReference(Border.BackgroundProperty, "WarnBgBrush");
                FeedbackBanner.SetResourceReference(Border.BorderBrushProperty, "WarnFgBrush");
                FeedbackBannerText.SetResourceReference(TextBlock.ForegroundProperty, "WarnFgBrush");
                FeedbackBannerIcon.SetResourceReference(TextBlock.ForegroundProperty, "WarnFgBrush");
                FeedbackBannerIcon.Text = "\uE7BA";
            }
            else if (tone == "info")
            {
                FeedbackBanner.SetResourceReference(Border.BackgroundProperty, "InfoBgBrush");
                FeedbackBanner.SetResourceReference(Border.BorderBrushProperty, "AccentSoftBorderBrush");
                FeedbackBannerText.SetResourceReference(TextBlock.ForegroundProperty, "InfoFgBrush");
                FeedbackBannerIcon.SetResourceReference(TextBlock.ForegroundProperty, "InfoFgBrush");
                FeedbackBannerIcon.Text = "\uE946";
            }
            else
            {
                FeedbackBanner.SetResourceReference(Border.BackgroundProperty, "SuccessBgBrush");
                FeedbackBanner.SetResourceReference(Border.BorderBrushProperty, "SuccessFgBrush");
                FeedbackBannerText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFgBrush");
                FeedbackBannerIcon.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFgBrush");
                FeedbackBannerIcon.Text = "\uE73E";
            }

            FeedbackBannerText.Text = message;
            FeedbackBanner.Visibility = Visibility.Visible;

            if (_bannerAutoHideTimer != null)
                _bannerAutoHideTimer.Stop();

            if (autoHide)
            {
                if (_bannerAutoHideTimer == null)
                {
                    _bannerAutoHideTimer = new DispatcherTimer();
                    _bannerAutoHideTimer.Interval = TimeSpan.FromSeconds(3.2);
                    _bannerAutoHideTimer.Tick += delegate
                    {
                        if (_bannerAutoHideTimer != null) _bannerAutoHideTimer.Stop();
                        if (!_isClosed && FeedbackBanner != null)
                            FeedbackBanner.Visibility = Visibility.Collapsed;
                    };
                }
                _bannerAutoHideTimer.Start();
            }
        }

        private void DismissBannerBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_bannerAutoHideTimer != null) _bannerAutoHideTimer.Stop();
            if (FeedbackBanner != null) FeedbackBanner.Visibility = Visibility.Collapsed;
        }

        private void ItemsListView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged)
                UpdateFluidColumns();
        }

        private void UpdateFluidColumns()
        {
            if (ItemsListView == null || ColThumb == null || ColSrcName == null || ColDstName == null ||
                ColRelDir == null || ColSize == null || ColStatus == null)
                return;
            double usable = ItemsListView.ActualWidth - 26.0;
            if (usable < 420.0) return;

            double thumbW = 72.0;
            double rest = Math.Max(340.0, usable - thumbW);
            double colSizeW = Math.Max(72.0, Math.Round(rest * 0.11));
            double colSrcW = Math.Max(125.0, Math.Round(rest * 0.23));
            double colDstW = Math.Max(125.0, Math.Round(rest * 0.23));
            double colRelW = Math.Max(80.0, Math.Round(rest * 0.15));
            double colStatusW = Math.Max(155.0, rest - colSizeW - colSrcW - colDstW - colRelW);

            ColThumb.Width = thumbW;
            ColSrcName.Width = colSrcW;
            ColDstName.Width = colDstW;
            ColRelDir.Width = colRelW;
            ColSize.Width = colSizeW;
            ColStatus.Width = colStatusW;
        }

        private RenameItem GetSelectedOrContextItem(object sender)
        {
            MenuItem mi = sender as MenuItem;
            if (mi != null)
            {
                ContextMenu cm = mi.Parent as ContextMenu;
                ListViewItem lvi = cm != null ? cm.PlacementTarget as ListViewItem : null;
                if (lvi != null && lvi.DataContext is RenameItem)
                    return (RenameItem)lvi.DataContext;
            }
            return ItemsListView != null ? ItemsListView.SelectedItem as RenameItem : null;
        }

        private void ItemsListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            RenameItem sel = ItemsListView != null ? ItemsListView.SelectedItem as RenameItem : null;
            RevealRenameItem(sel);
        }

        private void CtxReveal_Click(object sender, RoutedEventArgs e)
        {
            RevealRenameItem(GetSelectedOrContextItem(sender));
        }

        private void CtxCopySrc_Click(object sender, RoutedEventArgs e)
        {
            RenameItem item = GetSelectedOrContextItem(sender);
            if (item == null || string.IsNullOrWhiteSpace(item.SrcPath)) return;
            try
            {
                Clipboard.SetDataObject(item.SrcPath, true);
                ShowFeedbackBanner("已复制源路径：" + item.SrcPath, "info", true);
            }
            catch { }
        }

        private void CtxCopyDst_Click(object sender, RoutedEventArgs e)
        {
            RenameItem item = GetSelectedOrContextItem(sender);
            if (item == null || string.IsNullOrWhiteSpace(item.DstPath)) return;
            try
            {
                Clipboard.SetDataObject(item.DstPath, true);
                ShowFeedbackBanner("已复制目标路径：" + item.DstPath, "info", true);
            }
            catch { }
        }

        private void RevealRenameItem(RenameItem sel)
        {
            if (sel == null) return;
            string target = File.Exists(sel.DstPath) ? sel.DstPath : sel.SrcPath;
            string msg;
            DriveService.RevealInExplorer(target, out msg);
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effects = DragDropEffects.Copy;
            else
                e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null && paths.Length > 0)
            {
                SetPathAndScan(string.Join(" | ", paths));
            }
        }
    }
}
