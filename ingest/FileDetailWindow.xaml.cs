using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using PuddingIngest.Core;

namespace PuddingIngest
{
    public partial class FileDetailWindow : Window
    {
        private bool _darkTheme;
        private readonly string _projectMainDir;
        private readonly IngestRules _rules;
        private readonly List<MediaItem> _playlist;
        private readonly Action _selectionChangedCallback;
        private readonly Action<MediaItem, bool> _selectionApplyHandler;
        private readonly WindowBoundsState _initialBounds;
        private readonly Action<WindowBoundsState> _saveBoundsCallback;
        private readonly IngestSettings _settings;
        private readonly Action _saveSettingsCallback;
        private string _nxStudioExePath = "";
        private System.Windows.Threading.DispatcherTimer _copyFeedbackTimer;
        private System.Windows.Threading.DispatcherTimer _videoProgressTimer;

        // Inline Video Player state
        private bool _isVideoActive = false;
        private bool _isVideoReady = false;
        private bool _isVideoPlaying = false;
        private bool _isUsingPairedProxy = false;
        private bool _isScrubbingVideo = false;
        private bool _isUpdatingSeekSlider = false;
        private bool _videoMuted = false;
        private bool _videoLoop = false;
        private int _videoSpeedIndex = 1; // 0:0.5x, 1:1x, 2:1.5x, 3:2x
        private static readonly double[] VideoSpeedSteps = new double[] { 0.5, 1.0, 1.5, 2.0 };
        private double _videoDurationSec = 0.0;
        private int _videoLoadGeneration = 0;

        // GPU 3D LUT Restoration state
        private bool _showLutPanel = false;
        private bool _userToggledLutPanel = false;
        private bool _isSyncingLutUi = false;
        private string _lutSelectionId = LutPresetIds.Auto;
        private string _lastNonOffLutId = LutPresetIds.Auto;
        private double _lutStrength = 1.0;
        private List<string> _customLutPaths = new List<string>();
        private bool _lutSplitCompare = false;
        private double _lutSplitPos = 0.5;
        private bool _isDraggingLutSplit = false;
        private bool _lutBypassHeld = false;
        private bool _lutShortcutBypassed = false;
        private Lut3DEffect _lutEffect;
        private Lut3DData _cachedLutDataRef;
        private System.Windows.Media.ImageBrush _cachedLutAtlasBrush;

        private readonly object _highResLock = new object();
        private readonly Dictionary<string, ThumbnailResult> _highResCache = new Dictionary<string, ThumbnailResult>(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<string> _highResOrder = new LinkedList<string>();
        private readonly Dictionary<string, Task<ThumbnailResult>> _inflightHighRes = new Dictionary<string, Task<ThumbnailResult>>(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim _preloadGate = new SemaphoreSlim(2, 2);
        private const int MaxHighResCacheEntries = 7;

        private MediaItem _item;
        private int _currentIndex = 0;
        private string _sourcePath = "";
        private string _fullTargetPath = "";
        private int _loadGeneration = 0;
        private bool _isSyncingCheck = false;
        private bool _isClosed = false;

        private double _zoom = 1.0;
        private bool _isOneToOneMode = false;
        private static bool _sessionShowHistogram = true;
        private bool _showHistogram = _sessionShowHistogram;
        private bool _isPanning = false;
        private Point _panStartMouse;
        private double _panStartX = 0.0;
        private double _panStartY = 0.0;

        public MediaItem CurrentItem
        {
            get { return _item; }
        }

        public void RefreshTheme(bool darkTheme)
        {
            if (_isClosed) return;
            _darkTheme = darkTheme;
            try { Win11Backdrop.ApplyWin11Theme(this, _darkTheme); } catch { }
        }

        public void RefreshNxStudioExePath(string nxStudioExePath)
        {
            if (_isClosed) return;
            _nxStudioExePath = nxStudioExePath ?? "";
            UpdateNxStudioButtonVisibility();
        }

        private void UpdateNxStudioButtonVisibility()
        {
            if (OpenNxStudioBtn == null) return;
            bool show = _item != null
                && _item.IsPixelShift
                && !string.IsNullOrEmpty(NxStudioBridge.ResolveConfiguredExePath(_nxStudioExePath));
            OpenNxStudioBtn.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        public FileDetailWindow(bool darkTheme, MediaItem item, string projectMainDir, IngestRules rules)
            : this(darkTheme, item, null, projectMainDir, rules, null, null)
        {
        }

        public FileDetailWindow(
            bool darkTheme,
            MediaItem item,
            IList<MediaItem> playlist,
            string projectMainDir,
            IngestRules rules,
            Action selectionChangedCallback)
            : this(darkTheme, item, playlist, projectMainDir, rules, selectionChangedCallback, null)
        {
        }

        public FileDetailWindow(
            bool darkTheme,
            MediaItem item,
            IList<MediaItem> playlist,
            string projectMainDir,
            IngestRules rules,
            Action selectionChangedCallback,
            Action<MediaItem, bool> selectionApplyHandler)
            : this(darkTheme, item, playlist, projectMainDir, rules, selectionChangedCallback, selectionApplyHandler, null, null)
        {
        }

        public FileDetailWindow(
            bool darkTheme,
            MediaItem item,
            IList<MediaItem> playlist,
            string projectMainDir,
            IngestRules rules,
            Action selectionChangedCallback,
            Action<MediaItem, bool> selectionApplyHandler,
            WindowBoundsState savedBounds,
            Action<WindowBoundsState> saveBoundsCallback)
            : this(darkTheme, item, playlist, projectMainDir, rules, selectionChangedCallback, selectionApplyHandler, savedBounds, saveBoundsCallback, "")
        {
        }

        public FileDetailWindow(
            bool darkTheme,
            MediaItem item,
            IList<MediaItem> playlist,
            string projectMainDir,
            IngestRules rules,
            Action selectionChangedCallback,
            Action<MediaItem, bool> selectionApplyHandler,
            WindowBoundsState savedBounds,
            Action<WindowBoundsState> saveBoundsCallback,
            string nxStudioExePath)
            : this(darkTheme, item, playlist, projectMainDir, rules, selectionChangedCallback, selectionApplyHandler, savedBounds, saveBoundsCallback, nxStudioExePath, null, null)
        {
        }

        public FileDetailWindow(
            bool darkTheme,
            MediaItem item,
            IList<MediaItem> playlist,
            string projectMainDir,
            IngestRules rules,
            Action selectionChangedCallback,
            Action<MediaItem, bool> selectionApplyHandler,
            WindowBoundsState savedBounds,
            Action<WindowBoundsState> saveBoundsCallback,
            string nxStudioExePath,
            IngestSettings settings,
            Action saveSettingsCallback)
        {
            InitializeComponent();
            _darkTheme = darkTheme;
            _projectMainDir = projectMainDir;
            _rules = rules ?? new IngestRules();
            _selectionChangedCallback = selectionChangedCallback;
            _selectionApplyHandler = selectionApplyHandler;
            _initialBounds = savedBounds != null ? savedBounds.Clone() : null;
            _saveBoundsCallback = saveBoundsCallback;
            _settings = settings;
            _saveSettingsCallback = saveSettingsCallback;
            _nxStudioExePath = nxStudioExePath ?? "";
            if (_settings != null)
            {
                _lutSelectionId = IngestSettings.NormalizeVideoLutSelection(_settings.VideoLutSelection);
                _lutStrength = IngestSettings.NormalizeVideoLutStrength(_settings.VideoLutStrength);
                _customLutPaths = IngestSettings.SanitizeCustomLutPaths(_settings.CustomLutPaths, IngestSettings.MaxCustomLutPaths);
            }
            if (!string.Equals(_lutSelectionId, LutPresetIds.Off, StringComparison.OrdinalIgnoreCase))
                _lastNonOffLutId = _lutSelectionId;
            _playlist = new List<MediaItem>();

            if (playlist != null && playlist.Count > 0)
            {
                foreach (MediaItem pi in playlist)
                {
                    if (pi != null) _playlist.Add(pi);
                }
            }
            if (item != null && !_playlist.Contains(item))
                _playlist.Insert(0, item);

            _currentIndex = item != null ? Math.Max(0, _playlist.IndexOf(item)) : 0;

            if (_initialBounds != null)
                Win11Backdrop.ApplySavedWindowBounds(this, _initialBounds);

            SourceInitialized += delegate
            {
                if (_initialBounds == null && WindowStartupLocation != WindowStartupLocation.Manual)
                    Win11Backdrop.ApplyInitialOrSavedWindowBounds(this, null, Owner);
                Win11Backdrop.ApplyWin11Theme(this, _darkTheme);
                UpdateWindowChromeForState();
            };
            Loaded += FileDetailWindow_Loaded;
            Closing += FileDetailWindow_Closing;
            Closed += FileDetailWindow_Closed;
            PreviewKeyDown += FileDetailWindow_PreviewKeyDown;
        }

        public void ReleaseActiveMediaHandle()
        {
            if (_isClosed) return;
            try
            {
                if (Dispatcher != null && !Dispatcher.CheckAccess())
                {
                    Dispatcher.Invoke(new Action(StopAndUnloadInlineVideo));
                    return;
                }
                StopAndUnloadInlineVideo();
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

        private void FileDetailWindow_StateChanged(object sender, EventArgs e)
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

        private void FileDetailWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            StopAndUnloadInlineVideo();
            PersistLutSettings();
            if (_saveBoundsCallback != null)
            {
                WindowBoundsState captured = Win11Backdrop.CaptureWindowBounds(this, _initialBounds);
                if (captured != null)
                {
                    try { _saveBoundsCallback(captured); } catch { }
                }
            }
        }

        private void FileDetailWindow_Closed(object sender, EventArgs e)
        {
            _isClosed = true;
            StopAndUnloadInlineVideo();
            if (_copyFeedbackTimer != null)
            {
                _copyFeedbackTimer.Stop();
                _copyFeedbackTimer = null;
            }
            if (_videoProgressTimer != null)
            {
                _videoProgressTimer.Stop();
                _videoProgressTimer = null;
            }
            if (PreviewMediaLayer != null)
                PreviewMediaLayer.Effect = null;
            lock (_highResLock)
            {
                _highResCache.Clear();
                _highResOrder.Clear();
                _inflightHighRes.Clear();
            }
        }

        private void FileDetailWindow_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateDetailLayout();
            RebuildLutComboItems();
            SyncLutControlsFromState();
            UpdateHistogramUiState();
            LoadCurrentItem();
        }

        private void FileDetailWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateDetailLayout();
            if (_zoom > 1.02)
                ClampPan();
        }

        private void DetailContentGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateDetailLayout();
        }

        private void PreviewHostGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (PreviewHostGrid == null) return;
            double pw = PreviewHostGrid.ActualWidth;
            double ph = PreviewHostGrid.ActualHeight;
            if (pw > 2.0 && ph > 2.0)
            {
                System.Windows.Media.RectangleGeometry clip = new System.Windows.Media.RectangleGeometry(
                    new Rect(0, 0, pw, ph), 7.0, 7.0);
                clip.Freeze();
                PreviewHostGrid.Clip = clip;
            }
            UpdateLutSplitOverlayLayout();
        }

        private void UpdateDetailLayout()
        {
            if (DetailContentGrid == null || PreviewCard == null || MetadataCard == null || DetailHeaderCard == null) return;
            double w = ActualWidth > 50 ? ActualWidth : Width;
            double h = ActualHeight > 50 ? ActualHeight : Height;
            bool sideBySide = !double.IsNaN(w) && w >= 1040.0;

            if (sideBySide)
            {
                // Wide / maximized layout: photo canvas takes full window height on the left,
                // dynamically sized to match a standard 3:2 photo aspect ratio without side black bars.
                double availW = DetailContentGrid.ActualWidth > 50.0 ? DetailContentGrid.ActualWidth : Math.Max(400.0, w - 44.0);
                double availH = DetailContentGrid.ActualHeight > 50.0 ? DetailContentGrid.ActualHeight : Math.Max(240.0, h - 66.0);
                double nextMetaW = FileDetailMetadataSummary.ComputeSideBySideInspectorWidth(availW, availH);

                RowTop.Height = GridLength.Auto;
                RowMiddle.Height = new GridLength(1, GridUnitType.Star);
                RowMiddle.MinHeight = 140.0;
                RowBottom.Height = new GridLength(0);
                ColPreview.Width = new GridLength(1, GridUnitType.Star);
                if (!ColMeta.Width.IsAbsolute || Math.Abs(ColMeta.Width.Value - nextMetaW) > 0.5)
                    ColMeta.Width = new GridLength(nextMetaW);

                System.Windows.Controls.Grid.SetRow(PreviewCard, 0);
                System.Windows.Controls.Grid.SetRowSpan(PreviewCard, 2);
                System.Windows.Controls.Grid.SetColumn(PreviewCard, 0);
                PreviewCard.Margin = new Thickness(0, 0, 12, 0);

                System.Windows.Controls.Grid.SetRow(DetailHeaderCard, 0);
                System.Windows.Controls.Grid.SetRowSpan(DetailHeaderCard, 1);
                System.Windows.Controls.Grid.SetColumn(DetailHeaderCard, 1);
                DetailHeaderCard.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "CardBgBrush");
                DetailHeaderCard.BorderThickness = new Thickness(1);
                DetailHeaderCard.Padding = new Thickness(13, 11, 13, 11);
                DetailHeaderCard.Margin = new Thickness(0, 0, 0, 10);

                if (HeaderColActions != null) HeaderColActions.Width = new GridLength(0);
                if (HeaderTitleHost != null)
                {
                    System.Windows.Controls.Grid.SetRow(HeaderTitleHost, 0);
                    System.Windows.Controls.Grid.SetColumn(HeaderTitleHost, 0);
                    System.Windows.Controls.Grid.SetColumnSpan(HeaderTitleHost, 2);
                    HeaderTitleHost.Margin = new Thickness(0);
                }
                if (HeaderActionsHost != null)
                {
                    System.Windows.Controls.Grid.SetRow(HeaderActionsHost, 1);
                    System.Windows.Controls.Grid.SetColumn(HeaderActionsHost, 0);
                    System.Windows.Controls.Grid.SetColumnSpan(HeaderActionsHost, 2);
                    HeaderActionsHost.Margin = new Thickness(0, 9, 0, 0);
                }
                if (HeaderNavPillBorder != null) HeaderNavPillBorder.Margin = new Thickness(0, 0, 8, 0);

                System.Windows.Controls.Grid.SetRow(MetadataCard, 1);
                System.Windows.Controls.Grid.SetRowSpan(MetadataCard, 1);
                System.Windows.Controls.Grid.SetColumn(MetadataCard, 1);
                MetadataCard.Margin = new Thickness(0);
                MetadataCard.MaxHeight = double.PositiveInfinity;
                if (HistogramViewbox != null) HistogramViewbox.Height = 88.0;
            }
            else
            {
                // Compact stacked layout: top bar -> preview -> metadata below.
                RowTop.Height = GridLength.Auto;
                RowMiddle.Height = new GridLength(1, GridUnitType.Star);
                RowMiddle.MinHeight = 220.0;
                RowBottom.Height = GridLength.Auto;
                ColPreview.Width = new GridLength(1, GridUnitType.Star);
                ColMeta.Width = new GridLength(0);

                System.Windows.Controls.Grid.SetRow(DetailHeaderCard, 0);
                System.Windows.Controls.Grid.SetRowSpan(DetailHeaderCard, 1);
                System.Windows.Controls.Grid.SetColumn(DetailHeaderCard, 0);
                DetailHeaderCard.Background = System.Windows.Media.Brushes.Transparent;
                DetailHeaderCard.BorderThickness = new Thickness(0);
                DetailHeaderCard.Padding = new Thickness(0);
                DetailHeaderCard.Margin = new Thickness(0, 0, 0, 10);

                if (HeaderColActions != null) HeaderColActions.Width = GridLength.Auto;
                if (HeaderTitleHost != null)
                {
                    System.Windows.Controls.Grid.SetRow(HeaderTitleHost, 0);
                    System.Windows.Controls.Grid.SetColumn(HeaderTitleHost, 0);
                    System.Windows.Controls.Grid.SetColumnSpan(HeaderTitleHost, 1);
                    HeaderTitleHost.Margin = new Thickness(0, 0, 12, 0);
                }
                if (HeaderActionsHost != null)
                {
                    System.Windows.Controls.Grid.SetRow(HeaderActionsHost, 0);
                    System.Windows.Controls.Grid.SetColumn(HeaderActionsHost, 1);
                    System.Windows.Controls.Grid.SetColumnSpan(HeaderActionsHost, 1);
                    HeaderActionsHost.Margin = new Thickness(0);
                }
                if (HeaderNavPillBorder != null) HeaderNavPillBorder.Margin = new Thickness(0, 0, 12, 0);

                System.Windows.Controls.Grid.SetRow(PreviewCard, 1);
                System.Windows.Controls.Grid.SetRowSpan(PreviewCard, 1);
                System.Windows.Controls.Grid.SetColumn(PreviewCard, 0);
                PreviewCard.Margin = new Thickness(0, 0, 0, 10);

                System.Windows.Controls.Grid.SetRow(MetadataCard, 2);
                System.Windows.Controls.Grid.SetRowSpan(MetadataCard, 1);
                System.Windows.Controls.Grid.SetColumn(MetadataCard, 0);
                MetadataCard.Margin = new Thickness(0);
                MetadataCard.MaxHeight = Math.Max(180.0, Math.Min(360.0, Math.Round(h * 0.44)));
                if (HistogramViewbox != null) HistogramViewbox.Height = 56.0;
            }
        }

        private void FileDetailWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (LutPresetCombo != null && LutPresetCombo.IsDropDownOpen)
            {
                if (e.Key == Key.Escape)
                {
                    LutPresetCombo.IsDropDownOpen = false;
                    e.Handled = true;
                }
                return;
            }
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
                return;
            }
            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.None && _isVideoReady)
            {
                ToggleVideoPlayPause();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.J && Keyboard.Modifiers == ModifierKeys.None && _isVideoReady)
            {
                SeekVideoByDelta(-5.0);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.None && _isVideoReady)
            {
                SeekVideoByDelta(5.0);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.None && _isVideoActive)
            {
                ToggleVideoMute();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.None)
            {
                ToggleLutByShortcut();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.None)
            {
                ToggleLutSplitCompare();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Left)
            {
                NavigateByOffset(-1);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Right)
            {
                NavigateByOffset(1);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Home)
            {
                if (_playlist.Count > 0 && _currentIndex != 0)
                {
                    _currentIndex = 0;
                    LoadCurrentItem();
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.End)
            {
                if (_playlist.Count > 0 && _currentIndex != _playlist.Count - 1)
                {
                    _currentIndex = _playlist.Count - 1;
                    LoadCurrentItem();
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Space)
            {
                if (_item != null)
                    ApplySelectionForCurrent(!_item.IsSelected);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (_item != null)
                {
                    ApplySelectionForCurrent(true);
                    NavigateByOffset(1);
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.X && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (_item != null)
                {
                    ApplySelectionForCurrent(false);
                    NavigateByOffset(1);
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.OemPlus || e.Key == Key.Add)
            {
                SetZoom(_zoom * 1.25);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.OemMinus || e.Key == Key.Subtract)
            {
                SetZoom(_zoom / 1.25);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.D0 || e.Key == Key.NumPad0)
            {
                ResetZoom();
                e.Handled = true;
                return;
            }
            if ((e.Key == Key.D1 || e.Key == Key.NumPad1) && Keyboard.Modifiers == ModifierKeys.None)
            {
                ToggleOneToOneZoom();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.H && Keyboard.Modifiers == ModifierKeys.None)
            {
                ToggleHistogramOverlay();
                e.Handled = true;
            }
        }

        private void NavigateByOffset(int delta)
        {
            if (_playlist.Count <= 1) return;
            int next = _currentIndex + delta;
            if (next < 0 || next >= _playlist.Count) return;
            _currentIndex = next;
            LoadCurrentItem();
        }

        private void ApplySelectionForCurrent(bool targetSelected)
        {
            if (_item == null) return;
            if (_selectionApplyHandler != null)
            {
                _selectionApplyHandler(_item, targetSelected);
            }
            else
            {
                _item.IsSelected = targetSelected;
                if (_selectionChangedCallback != null) _selectionChangedCallback();
            }
            SyncSelectCheckBox();
        }

        private ThumbnailResult TryGetCachedHighRes(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            lock (_highResLock)
            {
                ThumbnailResult hit;
                if (_highResCache.TryGetValue(path, out hit))
                {
                    _highResOrder.Remove(path);
                    _highResOrder.AddLast(path);
                    return hit;
                }
            }
            return null;
        }

        private void PutCachedHighRes(string path, ThumbnailResult res)
        {
            if (string.IsNullOrEmpty(path) || res == null || !res.Success || res.Bitmap == null || _isClosed)
                return;
            lock (_highResLock)
            {
                if (_isClosed) return;
                _highResCache[path] = res;
                _highResOrder.Remove(path);
                _highResOrder.AddLast(path);
                while (_highResOrder.Count > MaxHighResCacheEntries)
                {
                    string oldest = _highResOrder.First.Value;
                    _highResOrder.RemoveFirst();
                    if (!string.Equals(oldest, path, StringComparison.OrdinalIgnoreCase))
                        _highResCache.Remove(oldest);
                }
            }
        }

        private Task<ThumbnailResult> GetOrStartHighResTask(MediaItem target, bool isPreload)
        {
            if (target == null || string.IsNullOrEmpty(target.SourcePath))
                return Task.FromResult<ThumbnailResult>(null);

            string key = target.SourcePath;
            ThumbnailResult cached = TryGetCachedHighRes(key);
            if (cached != null)
                return Task.FromResult(cached);

            lock (_highResLock)
            {
                Task<ThumbnailResult> existing;
                if (_inflightHighRes.TryGetValue(key, out existing))
                    return existing;

                Task<ThumbnailResult> task = Task.Run(delegate
                {
                    if (_isClosed) return (ThumbnailResult)null;
                    bool enteredGate = false;
                    try
                    {
                        if (isPreload)
                        {
                            _preloadGate.Wait();
                            enteredGate = true;
                            if (_isClosed) return (ThumbnailResult)null;
                        }
                        ThumbnailResult extracted = IngestThumbnailService.ExtractHighResPreview(target);
                        if (extracted != null && extracted.Success && extracted.Bitmap != null)
                            PutCachedHighRes(key, extracted);
                        return extracted;
                    }
                    catch
                    {
                        return (ThumbnailResult)null;
                    }
                    finally
                    {
                        if (enteredGate)
                        {
                            try { _preloadGate.Release(); } catch { }
                        }
                        lock (_highResLock)
                        {
                            _inflightHighRes.Remove(key);
                        }
                    }
                });
                _inflightHighRes[key] = task;
                return task;
            }
        }

        private void PreloadAdjacentItems(int centerIndex)
        {
            if (_isClosed || _playlist.Count <= 1) return;
            int[] offsets = new int[] { 1, -1, 2 };
            for (int k = 0; k < offsets.Length; k++)
            {
                int idx = centerIndex + offsets[k];
                if (idx >= 0 && idx < _playlist.Count)
                {
                    MediaItem neighbor = _playlist[idx];
                    if (neighbor != null && !string.IsNullOrEmpty(neighbor.SourcePath) &&
                        TryGetCachedHighRes(neighbor.SourcePath) == null)
                    {
                        GetOrStartHighResTask(neighbor, true);
                    }
                }
            }
        }

        private void SyncSelectCheckBox()
        {
            if (DetailSelectCheck == null || _item == null) return;
            _isSyncingCheck = true;
            DetailSelectCheck.IsChecked = _item.IsSelected;
            _isSyncingCheck = false;
        }

        private async void LoadCurrentItem()
        {
            if (_playlist.Count == 0 || _currentIndex < 0 || _currentIndex >= _playlist.Count)
                return;

            _loadGeneration++;
            int gen = _loadGeneration;
            MediaItem item = _playlist[_currentIndex];
            _item = item;
            _lutShortcutBypassed = false;
            _lutBypassHeld = false;
            StopAndUnloadInlineVideo();
            ResetZoom();

            _sourcePath = item.SourcePath ?? "";
            string rel = item.GetTargetRelativePath(_rules);
            _fullTargetPath = !string.IsNullOrWhiteSpace(_projectMainDir) ? Path.Combine(_projectMainDir, rel) : rel;

            TitleFileNameText.Text = item.FileName;
            TitleFileNameText.ToolTip = item.FileName;
            string flagText = item.RatingLockBadge;
            SubtitleBadgeText.Text = string.IsNullOrEmpty(flagText)
                ? item.BadgeSummary
                : string.Format("{0} · {1}", item.BadgeSummary, flagText);

            UpdateNavigationVisuals();
            SyncSelectCheckBox();

            FileDetailMetadataSummary meta = FileDetailMetadataSummary.Build(item, _sourcePath, _fullTargetPath);
            CategoryValText.Text = meta.CategoryText;

            CameraLensValText.Text = meta.CameraLensText;
            if (CameraLensRow != null)
                CameraLensRow.Visibility = meta.ShowCameraLens ? Visibility.Visible : Visibility.Collapsed;

            if (ExposureRatingLabelText != null)
                ExposureRatingLabelText.Text = meta.ExposureRatingLabel;
            ExposureRatingValText.Text = meta.ExposureRatingText;
            if (ExposureRatingRow != null)
                ExposureRatingRow.Visibility = meta.ShowExposureRating ? Visibility.Visible : Visibility.Collapsed;

            if (CodecLabelText != null)
                CodecLabelText.Text = meta.CodecDurationLabel;
            CodecValText.Text = meta.CodecDurationText;
            if (CodecRow != null)
                CodecRow.Visibility = meta.ShowCodecDuration ? Visibility.Visible : Visibility.Collapsed;

            if (PlayExternalBtn != null)
                PlayExternalBtn.Visibility = meta.IsPlayableVideo ? Visibility.Visible : Visibility.Collapsed;
            UpdateNxStudioButtonVisibility();

            TimeValText.Text = meta.ShootTimeText;
            SizeValText.Text = meta.FileSizeText;

            if (GroupLabelText != null)
                GroupLabelText.Text = meta.GroupLabel;
            GroupValText.Text = meta.GroupText;
            if (GroupRow != null)
                GroupRow.Visibility = meta.ShowGroup ? Visibility.Visible : Visibility.Collapsed;

            VoiceValText.Text = meta.VoiceMemoText;
            if (VoiceRow != null)
                VoiceRow.Visibility = meta.ShowVoiceMemo ? Visibility.Visible : Visibility.Collapsed;

            PairedRawValText.Text = meta.PairedRawText;
            if (PairedRawRow != null)
                PairedRawRow.Visibility = meta.ShowPairedRaw ? Visibility.Visible : Visibility.Collapsed;

            if (PathsSectionDivider != null)
                PathsSectionDivider.Visibility = (meta.ShowSourcePath || meta.ShowTargetPath) ? Visibility.Visible : Visibility.Collapsed;

            SourcePathValText.Text = meta.SourcePathText;
            if (SourcePathRow != null)
                SourcePathRow.Visibility = meta.ShowSourcePath ? Visibility.Visible : Visibility.Collapsed;

            TargetPathValText.Text = meta.TargetPathText;
            if (TargetPathRow != null)
                TargetPathRow.Visibility = meta.ShowTargetPath ? Visibility.Visible : Visibility.Collapsed;

            // Auto-reveal LUT panel on Log/HLG videos unless user manually collapsed/toggled it this session
            if (!_userToggledLutPanel)
            {
                bool isLogVideo = item != null && item.IsVideoCategory && Lut3DService.ResolveAutoPresetId(item) != LutPresetIds.Off;
                _showLutPanel = isLogVideo;
            }
            ApplyActiveLutVisual();
            StartInlineVideoIfPlayable(item, gen);

            ThumbnailResult instantHit = TryGetCachedHighRes(_sourcePath);
            if (instantHit != null && instantHit.Success && instantHit.Bitmap != null)
            {
                DetailPreviewImage.Source = instantHit.Bitmap;
                PreviewPlaceholderPanel.Visibility = Visibility.Collapsed;
                PreviewSourceBadgeText.Text = FileDetailMetadataSummary.FormatPreviewSourceLabel(instantHit.SourceLabel, "高清预览");
                ScheduleHistogramUpdate(instantHit.Bitmap, gen);
                PreloadAdjacentItems(_currentIndex);
                return;
            }

            DetailPreviewImage.Source = item.ThumbnailImage;
            if (item.ThumbnailImage != null)
            {
                PreviewPlaceholderPanel.Visibility = Visibility.Collapsed;
                PreviewSourceBadgeText.Text = FileDetailMetadataSummary.FormatPreviewSourceLabel(item.ThumbnailSourceLabel, "正在升级高清...");
                ScheduleHistogramUpdate(item.ThumbnailImage, gen);
            }
            else
            {
                PreviewPlaceholderPanel.Visibility = Visibility.Visible;
                PreviewPlaceholderText.Text = "正在提取高清预览...";
                PreviewSourceBadgeText.Text = "预览加载中";
                ClearHistogramVisual();
            }

            try
            {
                ThumbnailResult res = await GetOrStartHighResTask(item, false);
                if (_isClosed || gen != _loadGeneration) return;

                if (res != null && res.Success && res.Bitmap != null)
                {
                    DetailPreviewImage.Source = res.Bitmap;
                    PreviewPlaceholderPanel.Visibility = Visibility.Collapsed;
                    PreviewSourceBadgeText.Text = FileDetailMetadataSummary.FormatPreviewSourceLabel(res.SourceLabel, "高清预览");
                    ScheduleHistogramUpdate(res.Bitmap, gen);
                }
                else if (DetailPreviewImage.Source == null)
                {
                    PreviewPlaceholderPanel.Visibility = Visibility.Visible;
                    PreviewPlaceholderText.Text = item.Category == MediaCategories.R3D
                        ? "当前 R3D 未配对代理且未检测到系统解码器"
                        : "当前文件未包含内嵌预览图或系统缩略图";
                    PreviewSourceBadgeText.Text = "无预览图";
                    ClearHistogramVisual();
                }
                PreloadAdjacentItems(_currentIndex);
            }
            catch
            {
                if (_isClosed || gen != _loadGeneration) return;
                if (DetailPreviewImage.Source == null)
                {
                    PreviewPlaceholderPanel.Visibility = Visibility.Visible;
                    PreviewPlaceholderText.Text = "预览提取未完成";
                    PreviewSourceBadgeText.Text = "无预览图";
                    ClearHistogramVisual();
                }
            }
        }

        private void ResetZoom()
        {
            _zoom = 1.0;
            _isOneToOneMode = false;
            _isPanning = false;
            if (PreviewScaleTransform != null)
            {
                PreviewScaleTransform.ScaleX = 1.0;
                PreviewScaleTransform.ScaleY = 1.0;
            }
            if (PreviewTranslateTransform != null)
            {
                PreviewTranslateTransform.X = 0.0;
                PreviewTranslateTransform.Y = 0.0;
            }
            if (PreviewHostGrid != null)
            {
                PreviewHostGrid.ReleaseMouseCapture();
                PreviewHostGrid.Cursor = Cursors.Arrow;
            }
            UpdateZoomControlVisuals();
        }

        private double ComputeOneToOneScale()
        {
            double imgW = 0.0;
            double imgH = 0.0;
            if (_isVideoReady && DetailVideoElement != null && DetailVideoElement.Visibility == Visibility.Visible
                && DetailVideoElement.NaturalVideoWidth > 0 && DetailVideoElement.NaturalVideoHeight > 0)
            {
                bool rot90 = VideoRotateTransform != null && (((int)Math.Round(VideoRotateTransform.Angle) % 180) != 0);
                imgW = rot90 ? DetailVideoElement.NaturalVideoHeight : DetailVideoElement.NaturalVideoWidth;
                imgH = rot90 ? DetailVideoElement.NaturalVideoWidth : DetailVideoElement.NaturalVideoHeight;
            }
            else
            {
                System.Windows.Media.Imaging.BitmapSource bmp = DetailPreviewImage != null
                    ? DetailPreviewImage.Source as System.Windows.Media.Imaging.BitmapSource
                    : null;
                if (bmp != null)
                {
                    imgW = bmp.PixelWidth;
                    imgH = bmp.PixelHeight;
                }
            }
            if (imgW <= 0 || imgH <= 0 || PreviewHostGrid == null) return 2.5;

            double hostW = PreviewHostGrid.ActualWidth;
            double hostH = PreviewHostGrid.ActualHeight;
            if (hostW <= 1.0 || hostH <= 1.0) return 2.5;

            double dpiScale = 1.0;
            try
            {
                PresentationSource src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null && src.CompositionTarget.TransformToDevice.M11 > 0.1)
                    dpiScale = src.CompositionTarget.TransformToDevice.M11;
            }
            catch { }

            double hostPxW = hostW * dpiScale;
            double hostPxH = hostH * dpiScale;
            double fitScale = Math.Min(hostPxW / imgW, hostPxH / imgH);
            if (fitScale <= 0.001) return 2.5;

            double nativeZoom = 1.0 / fitScale;
            // If preview bitmap already fits <= viewport (e.g. small thumbnail), zoom to 2.0x for focus inspection
            if (nativeZoom < 1.15)
                nativeZoom = 2.0;
            return Math.Max(1.0, Math.Min(8.0, nativeZoom));
        }

        private void ToggleOneToOneZoom()
        {
            bool hasMedia = _isVideoReady || (DetailPreviewImage != null && DetailPreviewImage.Source != null);
            if (!hasMedia) return;
            if (_isOneToOneMode || _zoom > 1.05)
            {
                ResetZoom();
                return;
            }
            double target = ComputeOneToOneScale();
            SetZoomInternal(target, true);
        }

        private void SetZoom(double newZoom)
        {
            SetZoomInternal(newZoom, false);
        }

        private void SetZoomInternal(double newZoom, bool oneToOne)
        {
            double clamped = Math.Max(1.0, Math.Min(8.0, newZoom));
            if (clamped <= 1.02)
            {
                ResetZoom();
                return;
            }
            _zoom = clamped;
            _isOneToOneMode = oneToOne;
            if (PreviewScaleTransform != null)
            {
                PreviewScaleTransform.ScaleX = _zoom;
                PreviewScaleTransform.ScaleY = _zoom;
            }
            ClampPan();
            if (PreviewHostGrid != null)
                PreviewHostGrid.Cursor = Cursors.SizeAll;
            UpdateZoomControlVisuals();
        }

        private void UpdateZoomControlVisuals()
        {
            if (ZoomResetBtn != null)
                ZoomResetBtn.Content = _zoom <= 1.02 ? "适应" : string.Format("{0:0}%", _zoom * 100.0);
            if (ZoomOneToOneBtn != null)
            {
                if (_isOneToOneMode)
                {
                    ZoomOneToOneBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "AccentBrush");
                    ZoomOneToOneBtn.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "InfoBgBrush");
                    ZoomOneToOneBtn.FontWeight = FontWeights.SemiBold;
                }
                else
                {
                    ZoomOneToOneBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextPrimaryBrush");
                    ZoomOneToOneBtn.Background = System.Windows.Media.Brushes.Transparent;
                    ZoomOneToOneBtn.FontWeight = FontWeights.Normal;
                }
            }
            UpdateNavigationVisuals();
        }

        private void UpdateNavigationVisuals()
        {
            bool multi = _playlist != null && _playlist.Count > 1;
            bool canPrev = multi && _currentIndex > 0;
            bool canNext = multi && _currentIndex < _playlist.Count - 1;
            bool zoomedIn = _zoom > 1.02;

            if (DetailNavIndexText != null)
            {
                int total = _playlist != null ? _playlist.Count : 0;
                DetailNavIndexText.Text = total > 0
                    ? string.Format("{0} / {1}", _currentIndex + 1, total)
                    : "0 / 0";
            }
            if (BtnPrevItem != null)
            {
                BtnPrevItem.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
                BtnPrevItem.IsEnabled = canPrev;
            }
            if (BtnNextItem != null)
            {
                BtnNextItem.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
                BtnNextItem.IsEnabled = canNext;
            }
            if (CanvasPrevBtn != null)
                CanvasPrevBtn.Visibility = (canPrev && !zoomedIn) ? Visibility.Visible : Visibility.Collapsed;
            if (CanvasNextBtn != null)
                CanvasNextBtn.Visibility = (canNext && !zoomedIn) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CopyPathWithFeedback(string path, string toastLabel)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                Clipboard.SetDataObject(path, true);
                if (CopyFeedbackText != null)
                    CopyFeedbackText.Text = string.IsNullOrEmpty(toastLabel) ? "已复制" : toastLabel;
                if (CopyFeedbackPill != null)
                    CopyFeedbackPill.Visibility = Visibility.Visible;

                if (_copyFeedbackTimer == null)
                {
                    _copyFeedbackTimer = new System.Windows.Threading.DispatcherTimer();
                    _copyFeedbackTimer.Interval = TimeSpan.FromMilliseconds(1600);
                    _copyFeedbackTimer.Tick += delegate
                    {
                        if (_copyFeedbackTimer != null) _copyFeedbackTimer.Stop();
                        if (CopyFeedbackPill != null) CopyFeedbackPill.Visibility = Visibility.Collapsed;
                    };
                }
                _copyFeedbackTimer.Stop();
                _copyFeedbackTimer.Start();
            }
            catch { }
        }

        private void SourcePath_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            CopyPathWithFeedback(_sourcePath, "已复制来源路径");
            e.Handled = true;
        }

        private void TargetPath_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            CopyPathWithFeedback(_fullTargetPath, "已复制归档路径");
            e.Handled = true;
        }

        private void ToggleHistogramOverlay()
        {
            _showHistogram = !_showHistogram;
            _sessionShowHistogram = _showHistogram;
            UpdateHistogramUiState();
            if (_showHistogram && DetailPreviewImage != null)
            {
                System.Windows.Media.Imaging.BitmapSource bmp = DetailPreviewImage.Source as System.Windows.Media.Imaging.BitmapSource;
                if (bmp != null)
                    ScheduleHistogramUpdate(bmp, _loadGeneration);
            }
        }

        private void UpdateHistogramUiState()
        {
            if (HistogramOverlayBorder != null)
                HistogramOverlayBorder.Visibility = _showHistogram ? Visibility.Visible : Visibility.Collapsed;
            if (HistogramToggleBtn != null)
            {
                if (_showHistogram)
                {
                    HistogramToggleBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "AccentBrush");
                    HistogramToggleBtn.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "InfoBgBrush");
                    HistogramToggleBtn.FontWeight = FontWeights.SemiBold;
                }
                else
                {
                    HistogramToggleBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextSecondaryBrush");
                    HistogramToggleBtn.Background = System.Windows.Media.Brushes.Transparent;
                    HistogramToggleBtn.FontWeight = FontWeights.Normal;
                }
            }
        }

        private void ClearHistogramVisual()
        {
            if (HistRedPoly != null) HistRedPoly.Points = new System.Windows.Media.PointCollection();
            if (HistGreenPoly != null) HistGreenPoly.Points = new System.Windows.Media.PointCollection();
            if (HistBluePoly != null) HistBluePoly.Points = new System.Windows.Media.PointCollection();
            if (HistLumaLine != null) HistLumaLine.Points = new System.Windows.Media.PointCollection();
            if (HistogramClipText != null) HistogramClipText.Text = "";
        }

        private void ScheduleHistogramUpdate(System.Windows.Media.Imaging.BitmapSource bmp, int gen)
        {
            if (!_showHistogram || bmp == null || _isClosed) return;
            System.Windows.Media.Imaging.BitmapSource frozen = bmp.IsFrozen ? bmp : null;
            if (frozen == null)
            {
                try
                {
                    if (bmp.CanFreeze) { bmp.Freeze(); frozen = bmp; }
                }
                catch { }
            }
            if (frozen == null) return;

            Task.Run(delegate
            {
                ImageHistogramData data = IngestThumbnailService.ComputeRgbHistogram(frozen);
                if (data == null || _isClosed) return;
                try
                {
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(delegate
                    {
                        if (_isClosed || gen != _loadGeneration || !_showHistogram) return;
                        RenderHistogramVisual(data);
                    }));
                }
                catch { }
            });
        }

        private void RenderHistogramVisual(ImageHistogramData data)
        {
            if (data == null || HistogramCanvas == null) return;
            double cw = HistogramCanvas.Width > 1.0 ? HistogramCanvas.Width : 320.0;
            double ch = HistogramCanvas.Height > 1.0 ? HistogramCanvas.Height : 88.0;
            double peak = Math.Max(1.0, (double)data.PeakCount);

            if (HistRedPoly != null) HistRedPoly.Points = BuildHistogramPolygonPoints(data.Red, peak, cw, ch);
            if (HistGreenPoly != null) HistGreenPoly.Points = BuildHistogramPolygonPoints(data.Green, peak, cw, ch);
            if (HistBluePoly != null) HistBluePoly.Points = BuildHistogramPolygonPoints(data.Blue, peak, cw, ch);
            if (HistLumaLine != null) HistLumaLine.Points = BuildHistogramPolylinePoints(data.Luma, peak, cw, ch);
            if (HistogramClipText != null)
            {
                HistogramClipText.Text = string.Format("暗 {0:0.0}% · 亮 {1:0.0}%",
                    data.ShadowClipPercent, data.HighlightClipPercent);
            }
        }

        private static System.Windows.Media.PointCollection BuildHistogramPolygonPoints(int[] bins, double peak, double cw, double ch)
        {
            System.Windows.Media.PointCollection pts = new System.Windows.Media.PointCollection(258);
            pts.Add(new Point(0, ch));
            if (bins != null && bins.Length == 256)
            {
                for (int i = 0; i < 256; i++)
                {
                    double x = (i / 255.0) * cw;
                    double norm = Math.Min(1.0, bins[i] / peak);
                    double y = ch - norm * (ch - 2.0);
                    pts.Add(new Point(x, y));
                }
            }
            pts.Add(new Point(cw, ch));
            pts.Freeze();
            return pts;
        }

        private static System.Windows.Media.PointCollection BuildHistogramPolylinePoints(int[] bins, double peak, double cw, double ch)
        {
            System.Windows.Media.PointCollection pts = new System.Windows.Media.PointCollection(256);
            if (bins != null && bins.Length == 256)
            {
                for (int i = 0; i < 256; i++)
                {
                    double x = (i / 255.0) * cw;
                    double norm = Math.Min(1.0, bins[i] / peak);
                    double y = ch - norm * (ch - 2.0);
                    pts.Add(new Point(x, y));
                }
            }
            pts.Freeze();
            return pts;
        }

        internal void EnableHistogramForSmoke()
        {
            _showHistogram = true;
            UpdateHistogramUiState();
            System.Windows.Media.Imaging.BitmapSource bmp = DetailPreviewImage != null
                ? DetailPreviewImage.Source as System.Windows.Media.Imaging.BitmapSource
                : null;
            if (bmp != null)
            {
                ImageHistogramData data = IngestThumbnailService.ComputeRgbHistogram(bmp);
                if (data != null) RenderHistogramVisual(data);
            }
        }

        private void ClampPan()
        {
            if (PreviewTranslateTransform == null || PreviewHostGrid == null) return;
            double hostW = PreviewHostGrid.ActualWidth;
            double hostH = PreviewHostGrid.ActualHeight;
            double maxPanX = Math.Max(0.0, hostW * (_zoom - 1.0) * 0.5 + 16.0);
            double maxPanY = Math.Max(0.0, hostH * (_zoom - 1.0) * 0.5 + 16.0);

            double mediaW = 0.0;
            double mediaH = 0.0;
            if (_isVideoReady && DetailVideoElement != null && DetailVideoElement.Visibility == Visibility.Visible
                && DetailVideoElement.NaturalVideoWidth > 0 && DetailVideoElement.NaturalVideoHeight > 0)
            {
                bool rot90 = VideoRotateTransform != null && (((int)Math.Round(VideoRotateTransform.Angle) % 180) != 0);
                mediaW = rot90 ? DetailVideoElement.NaturalVideoHeight : DetailVideoElement.NaturalVideoWidth;
                mediaH = rot90 ? DetailVideoElement.NaturalVideoWidth : DetailVideoElement.NaturalVideoHeight;
            }
            else
            {
                System.Windows.Media.Imaging.BitmapSource bmp = DetailPreviewImage != null
                    ? DetailPreviewImage.Source as System.Windows.Media.Imaging.BitmapSource
                    : null;
                if (bmp != null)
                {
                    mediaW = bmp.PixelWidth;
                    mediaH = bmp.PixelHeight;
                }
            }
            if (mediaW > 0 && mediaH > 0 && hostW > 1.0 && hostH > 1.0)
            {
                double fitScale = Math.Min(hostW / mediaW, hostH / mediaH);
                double renderedW = mediaW * fitScale;
                double renderedH = mediaH * fitScale;
                maxPanX = Math.Max(0.0, (renderedW * _zoom - hostW) * 0.5);
                maxPanY = Math.Max(0.0, (renderedH * _zoom - hostH) * 0.5);
            }

            PreviewTranslateTransform.X = Math.Max(-maxPanX, Math.Min(maxPanX, PreviewTranslateTransform.X));
            PreviewTranslateTransform.Y = Math.Max(-maxPanY, Math.Min(maxPanY, PreviewTranslateTransform.Y));
        }

        private void PreviewHostGrid_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            bool hasMedia = _isVideoReady || (DetailPreviewImage != null && DetailPreviewImage.Source != null);
            if (!hasMedia || e.Delta == 0) return;
            double factor = Math.Pow(1.16, e.Delta / 120.0);
            SetZoom(_zoom * factor);
            e.Handled = true;
        }

        private bool IsNearLutSplitDivider(Point pt)
        {
            if (!_lutSplitCompare || _lutEffect == null || PreviewHostGrid == null || PreviewHostGrid.ActualWidth <= 20.0)
                return false;
            double divX = _lutSplitPos * PreviewHostGrid.ActualWidth;
            return Math.Abs(pt.X - divX) <= 16.0;
        }

        private void PreviewHostGrid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            bool hasMedia = _isVideoReady || (DetailPreviewImage != null && DetailPreviewImage.Source != null);
            if (!hasMedia || PreviewHostGrid == null) return;

            Point pt = e.GetPosition(PreviewHostGrid);
            if (IsNearLutSplitDivider(pt))
            {
                _isDraggingLutSplit = true;
                PreviewHostGrid.Cursor = Cursors.SizeWE;
                PreviewHostGrid.CaptureMouse();
                e.Handled = true;
                return;
            }
            if (e.ClickCount >= 2)
            {
                ToggleOneToOneZoom();
                e.Handled = true;
                return;
            }
            if (_zoom > 1.02 && PreviewTranslateTransform != null)
            {
                _isPanning = true;
                _panStartMouse = pt;
                _panStartX = PreviewTranslateTransform.X;
                _panStartY = PreviewTranslateTransform.Y;
                PreviewHostGrid.CaptureMouse();
                e.Handled = true;
                return;
            }
            if (_isVideoReady)
            {
                ToggleVideoPlayPause();
                e.Handled = true;
            }
        }

        private void PreviewHostGrid_MouseMove(object sender, MouseEventArgs e)
        {
            if (PreviewHostGrid == null) return;
            Point cur = e.GetPosition(PreviewHostGrid);
            if (_isDraggingLutSplit)
            {
                double hostW = PreviewHostGrid.ActualWidth;
                if (hostW > 20.0)
                {
                    _lutSplitPos = Math.Max(0.05, Math.Min(0.95, cur.X / hostW));
                    if (_lutEffect != null) _lutEffect.SplitPos = _lutSplitPos;
                    UpdateLutSplitOverlayLayout();
                }
                return;
            }
            if (_isPanning && PreviewTranslateTransform != null)
            {
                PreviewTranslateTransform.X = _panStartX + (cur.X - _panStartMouse.X);
                PreviewTranslateTransform.Y = _panStartY + (cur.Y - _panStartMouse.Y);
                ClampPan();
                return;
            }
            if (IsNearLutSplitDivider(cur))
                PreviewHostGrid.Cursor = Cursors.SizeWE;
            else if (_zoom > 1.02)
                PreviewHostGrid.Cursor = Cursors.SizeAll;
            else
                PreviewHostGrid.Cursor = _isVideoReady ? Cursors.Hand : Cursors.Arrow;
        }

        private void PreviewHostGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDraggingLutSplit && PreviewHostGrid != null)
            {
                _isDraggingLutSplit = false;
                PreviewHostGrid.ReleaseMouseCapture();
                e.Handled = true;
                return;
            }
            if (!_isPanning || PreviewHostGrid == null) return;
            _isPanning = false;
            PreviewHostGrid.ReleaseMouseCapture();
            e.Handled = true;
        }

        private void ZoomOutBtn_Click(object sender, RoutedEventArgs e)
        {
            SetZoom(_zoom / 1.25);
        }

        private void ZoomInBtn_Click(object sender, RoutedEventArgs e)
        {
            SetZoom(_zoom * 1.25);
        }

        private void ZoomResetBtn_Click(object sender, RoutedEventArgs e)
        {
            ResetZoom();
        }

        private void ZoomOneToOneBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleOneToOneZoom();
        }

        private void HistogramToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleHistogramOverlay();
        }

        private void DetailSelectCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_isSyncingCheck || _item == null) return;
            ApplySelectionForCurrent(DetailSelectCheck.IsChecked == true);
        }

        private void BtnPrevItem_Click(object sender, RoutedEventArgs e)
        {
            NavigateByOffset(-1);
        }

        private void BtnNextItem_Click(object sender, RoutedEventArgs e)
        {
            NavigateByOffset(1);
        }

        private void RevealSourceBtn_Click(object sender, RoutedEventArgs e)
        {
            string msg;
            DriveService.RevealInExplorer(_sourcePath, out msg);
        }

        private void RevealTargetBtn_Click(object sender, RoutedEventArgs e)
        {
            string msg;
            DriveService.RevealInExplorer(_fullTargetPath, out msg);
        }

        private void OpenNxStudioBtn_Click(object sender, RoutedEventArgs e)
        {
            string target = (!string.IsNullOrWhiteSpace(_fullTargetPath) && File.Exists(_fullTargetPath))
                ? _fullTargetPath
                : _sourcePath;
            string err;
            if (!NxStudioBridge.LaunchInNxStudio(_nxStudioExePath, target, false, out err))
            {
                MessageBox.Show(this, err, "无法在 NX Studio 中打开", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void PlayExternalBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_sourcePath) || !File.Exists(_sourcePath)) return;
            if (_isVideoPlaying)
                PauseInlineVideo();
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = _sourcePath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法调用默认播放器打开此文件：" + ex.Message, "打开提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ==================== Inline Video Playback ====================

        private void StartInlineVideoIfPlayable(MediaItem item, int loadGen)
        {
            bool usingProxy;
            string playPath = FileDetailMetadataSummary.ResolveInlinePlayableVideoPath(item, _sourcePath, out usingProxy);
            if (string.IsNullOrEmpty(playPath) || DetailVideoElement == null)
            {
                if (VideoPlayerBar != null) VideoPlayerBar.Visibility = Visibility.Collapsed;
                return;
            }

            _videoLoadGeneration = loadGen;
            _isVideoActive = true;
            _isVideoReady = false;
            _isVideoPlaying = false;
            _isUsingPairedProxy = usingProxy;
            _videoDurationSec = item != null && item.DurationSeconds > 0 ? item.DurationSeconds : 0.0;

            if (VideoPlayerBar != null) VideoPlayerBar.Visibility = Visibility.Visible;
            if (VideoTransportRow != null) VideoTransportRow.Visibility = Visibility.Visible;
            if (VideoFallbackStatusText != null)
            {
                VideoFallbackStatusText.Text = "";
                VideoFallbackStatusText.Visibility = Visibility.Collapsed;
            }
            if (VideoProxyBadge != null)
                VideoProxyBadge.Visibility = usingProxy ? Visibility.Visible : Visibility.Collapsed;
            if (VideoRotateTransform != null)
                VideoRotateTransform.Angle = 0.0;

            UpdateVideoTimeDisplay(0.0, _videoDurationSec);
            UpdateVideoTransportIcons();

            try
            {
                DetailVideoElement.Visibility = Visibility.Collapsed;
                DetailVideoElement.IsMuted = _videoMuted;
                DetailVideoElement.Volume = 0.85;
                DetailVideoElement.SpeedRatio = VideoSpeedSteps[_videoSpeedIndex];
                DetailVideoElement.Source = new Uri(playPath, UriKind.Absolute);
                DetailVideoElement.Play();
                _isVideoPlaying = true;
                UpdateVideoTransportIcons();
            }
            catch
            {
                ShowInlineVideoCodecFallback("内置播放器无法打开此视频，请点击右上角「外部播放」");
            }
        }

        private void StopAndUnloadInlineVideo()
        {
            _isVideoActive = false;
            _isVideoReady = false;
            _isVideoPlaying = false;
            _isUsingPairedProxy = false;
            _isScrubbingVideo = false;
            _videoDurationSec = 0.0;

            if (_videoProgressTimer != null)
                _videoProgressTimer.Stop();

            if (DetailVideoElement != null)
            {
                try { DetailVideoElement.Stop(); } catch { }
                try { DetailVideoElement.Close(); } catch { }
                try { DetailVideoElement.Source = null; } catch { }
                DetailVideoElement.Visibility = Visibility.Collapsed;
            }
            if (VideoRotateTransform != null)
                VideoRotateTransform.Angle = 0.0;
            if (VideoPlayerBar != null)
                VideoPlayerBar.Visibility = Visibility.Collapsed;
        }

        private void ShowInlineVideoCodecFallback(string message)
        {
            _isVideoReady = false;
            _isVideoPlaying = false;
            if (_videoProgressTimer != null) _videoProgressTimer.Stop();
            if (DetailVideoElement != null)
            {
                try { DetailVideoElement.Stop(); } catch { }
                try { DetailVideoElement.Close(); } catch { }
                try { DetailVideoElement.Source = null; } catch { }
                DetailVideoElement.Visibility = Visibility.Collapsed;
            }
            if (VideoTransportRow != null) VideoTransportRow.Visibility = Visibility.Collapsed;
            if (VideoFallbackStatusText != null)
            {
                VideoFallbackStatusText.Text = message ?? "内置播放器不支持此编码，请点击右上角「外部播放」";
                VideoFallbackStatusText.Visibility = Visibility.Visible;
            }
            if (VideoPlayerBar != null) VideoPlayerBar.Visibility = Visibility.Visible;
        }

        private void DetailVideoElement_MediaOpened(object sender, RoutedEventArgs e)
        {
            if (_isClosed || !_isVideoActive || _videoLoadGeneration != _loadGeneration || DetailVideoElement == null)
                return;

            _isVideoReady = true;
            if (DetailVideoElement.NaturalDuration.HasTimeSpan)
                _videoDurationSec = Math.Max(0.1, DetailVideoElement.NaturalDuration.TimeSpan.TotalSeconds);

            // Portrait rotation guard: only rotate if file metadata indicates 90/270 and MediaElement decoded landscape frame
            if (VideoRotateTransform != null)
            {
                double angle = 0.0;
                if (_item != null && (_item.RotationDegrees == 90 || _item.RotationDegrees == 270)
                    && DetailVideoElement.NaturalVideoWidth > DetailVideoElement.NaturalVideoHeight)
                {
                    angle = _item.RotationDegrees;
                }
                VideoRotateTransform.Angle = angle;
            }

            DetailVideoElement.Visibility = Visibility.Visible;
            DetailVideoElement.SpeedRatio = VideoSpeedSteps[_videoSpeedIndex];
            DetailVideoElement.IsMuted = _videoMuted;
            if (PreviewPlaceholderPanel != null)
                PreviewPlaceholderPanel.Visibility = Visibility.Collapsed;
            if (PreviewSourceBadgeText != null)
                PreviewSourceBadgeText.Text = _isUsingPairedProxy ? "内置播放 (配对代理)" : "内置视频播放";

            if (VideoSeekSlider != null)
            {
                _isUpdatingSeekSlider = true;
                VideoSeekSlider.Minimum = 0.0;
                VideoSeekSlider.Maximum = Math.Max(0.1, _videoDurationSec);
                VideoSeekSlider.Value = 0.0;
                _isUpdatingSeekSlider = false;
            }
            UpdateVideoTimeDisplay(0.0, _videoDurationSec);
            EnsureVideoProgressTimerRunning();
            UpdateVideoTransportIcons();
            UpdateLutSplitOverlayLayout();
        }

        private void DetailVideoElement_MediaEnded(object sender, RoutedEventArgs e)
        {
            if (_isClosed || !_isVideoActive || DetailVideoElement == null) return;
            if (_videoLoop)
            {
                try
                {
                    DetailVideoElement.Position = TimeSpan.Zero;
                    DetailVideoElement.Play();
                    _isVideoPlaying = true;
                }
                catch { }
            }
            else
            {
                _isVideoPlaying = false;
                try { DetailVideoElement.Pause(); } catch { }
                UpdateVideoTimeDisplay(_videoDurationSec, _videoDurationSec);
                if (VideoSeekSlider != null)
                {
                    _isUpdatingSeekSlider = true;
                    VideoSeekSlider.Value = VideoSeekSlider.Maximum;
                    _isUpdatingSeekSlider = false;
                }
            }
            UpdateVideoTransportIcons();
        }

        private void DetailVideoElement_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            if (_isClosed || !_isVideoActive || _videoLoadGeneration != _loadGeneration) return;
            ShowInlineVideoCodecFallback("当前系统缺少此视频编码解码器，请点击右上角「外部播放」");
        }

        private void EnsureVideoProgressTimerRunning()
        {
            if (_videoProgressTimer == null)
            {
                _videoProgressTimer = new System.Windows.Threading.DispatcherTimer();
                _videoProgressTimer.Interval = TimeSpan.FromMilliseconds(100);
                _videoProgressTimer.Tick += VideoProgressTimer_Tick;
            }
            if (!_videoProgressTimer.IsEnabled)
                _videoProgressTimer.Start();
        }

        private void VideoProgressTimer_Tick(object sender, EventArgs e)
        {
            if (_isClosed || !_isVideoReady || _isScrubbingVideo || DetailVideoElement == null) return;
            double cur = 0.0;
            try { cur = DetailVideoElement.Position.TotalSeconds; } catch { }
            if (double.IsNaN(cur) || cur < 0.0) cur = 0.0;
            if (_videoDurationSec > 0.0 && cur > _videoDurationSec) cur = _videoDurationSec;

            if (VideoSeekSlider != null)
            {
                _isUpdatingSeekSlider = true;
                VideoSeekSlider.Value = Math.Min(VideoSeekSlider.Maximum, cur);
                _isUpdatingSeekSlider = false;
            }
            UpdateVideoTimeDisplay(cur, _videoDurationSec);
        }

        private void ToggleVideoPlayPause()
        {
            if (!_isVideoReady || DetailVideoElement == null) return;
            if (_isVideoPlaying)
            {
                PauseInlineVideo();
            }
            else
            {
                try
                {
                    if (_videoDurationSec > 0.2 && DetailVideoElement.Position.TotalSeconds >= _videoDurationSec - 0.15)
                        DetailVideoElement.Position = TimeSpan.Zero;
                    DetailVideoElement.Play();
                    _isVideoPlaying = true;
                    EnsureVideoProgressTimerRunning();
                }
                catch { }
                UpdateVideoTransportIcons();
            }
        }

        private void PauseInlineVideo()
        {
            if (DetailVideoElement == null) return;
            try { DetailVideoElement.Pause(); } catch { }
            _isVideoPlaying = false;
            UpdateVideoTransportIcons();
        }

        private void SeekVideoByDelta(double deltaSeconds)
        {
            if (!_isVideoReady || DetailVideoElement == null) return;
            try
            {
                double cur = DetailVideoElement.Position.TotalSeconds;
                double max = _videoDurationSec > 0.0 ? _videoDurationSec : (VideoSeekSlider != null ? VideoSeekSlider.Maximum : 0.0);
                double next = Math.Max(0.0, Math.Min(max, cur + deltaSeconds));
                DetailVideoElement.Position = TimeSpan.FromSeconds(next);
                if (VideoSeekSlider != null)
                {
                    _isUpdatingSeekSlider = true;
                    VideoSeekSlider.Value = next;
                    _isUpdatingSeekSlider = false;
                }
                UpdateVideoTimeDisplay(next, max);
            }
            catch { }
        }

        private void ToggleVideoMute()
        {
            _videoMuted = !_videoMuted;
            if (DetailVideoElement != null)
                DetailVideoElement.IsMuted = _videoMuted;
            UpdateVideoTransportIcons();
        }

        private void UpdateVideoTransportIcons()
        {
            if (VideoPlayPauseIcon != null)
                VideoPlayPauseIcon.Text = _isVideoPlaying ? "\uE769" : "\uE768";
            if (VideoMuteIcon != null)
                VideoMuteIcon.Text = _videoMuted ? "\uE74F" : "\uE767";
            if (VideoSpeedText != null)
            {
                double spd = VideoSpeedSteps[_videoSpeedIndex];
                VideoSpeedText.Text = Math.Abs(spd - Math.Round(spd)) < 0.01
                    ? string.Format("{0:0}×", spd)
                    : string.Format("{0:0.#}×", spd);
            }
            if (VideoLoopIcon != null)
            {
                VideoLoopIcon.Foreground = _videoLoop
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xE6, 0x00))
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x94, 0xA3, 0xB8));
            }
        }

        private void UpdateVideoTimeDisplay(double curSec, double totalSec)
        {
            if (VideoTimeText == null) return;
            VideoTimeText.Text = string.Format("{0} / {1}", FormatVideoTimeCode(curSec), FormatVideoTimeCode(totalSec));
        }

        private static string FormatVideoTimeCode(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0.0) seconds = 0.0;
            int total = (int)Math.Floor(seconds);
            if (total < 3600)
                return string.Format("{0}:{1:00}", total / 60, total % 60);
            return string.Format("{0}:{1:00}:{2:00}", total / 3600, (total % 3600) / 60, total % 60);
        }

        private void VideoPlayPauseBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleVideoPlayPause();
        }

        private void VideoSpeedBtn_Click(object sender, RoutedEventArgs e)
        {
            _videoSpeedIndex = (_videoSpeedIndex + 1) % VideoSpeedSteps.Length;
            if (DetailVideoElement != null && _isVideoReady)
            {
                try { DetailVideoElement.SpeedRatio = VideoSpeedSteps[_videoSpeedIndex]; } catch { }
            }
            UpdateVideoTransportIcons();
        }

        private void VideoLoopBtn_Click(object sender, RoutedEventArgs e)
        {
            _videoLoop = !_videoLoop;
            UpdateVideoTransportIcons();
        }

        private void VideoMuteBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleVideoMute();
        }

        private void VideoSeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isScrubbingVideo = true;
        }

        private void VideoSeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isScrubbingVideo && _isVideoReady && DetailVideoElement != null && VideoSeekSlider != null)
            {
                try { DetailVideoElement.Position = TimeSpan.FromSeconds(VideoSeekSlider.Value); } catch { }
            }
            _isScrubbingVideo = false;
        }

        private void VideoSeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isUpdatingSeekSlider || !_isVideoReady || DetailVideoElement == null) return;
            if (_isScrubbingVideo || Mouse.LeftButton == MouseButtonState.Pressed)
            {
                try { DetailVideoElement.Position = TimeSpan.FromSeconds(e.NewValue); } catch { }
                UpdateVideoTimeDisplay(e.NewValue, _videoDurationSec);
            }
        }

        private void VideoPlayerBar_SwallowMouse(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        private void VideoPlayerBar_SwallowWheel(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true;
        }

        // ==================== GPU 3D LUT Color Restoration ====================

        private void PersistLutSettings()
        {
            if (_settings == null) return;
            _settings.VideoLutSelection = IngestSettings.NormalizeVideoLutSelection(_lutSelectionId);
            _settings.VideoLutStrength = IngestSettings.NormalizeVideoLutStrength(_lutStrength);
            _settings.CustomLutPaths = IngestSettings.SanitizeCustomLutPaths(_customLutPaths, IngestSettings.MaxCustomLutPaths);
            if (_saveSettingsCallback != null)
            {
                try { _saveSettingsCallback(); } catch { }
            }
        }

        private void RebuildLutComboItems()
        {
            if (LutPresetCombo == null) return;
            _isSyncingLutUi = true;
            try
            {
                List<LutChoiceItem> choices = Lut3DService.BuildChoiceList(_customLutPaths);
                LutPresetCombo.ItemsSource = choices;
                LutChoiceItem matched = null;
                for (int i = 0; i < choices.Count; i++)
                {
                    if (string.Equals(choices[i].Id, _lutSelectionId, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = choices[i];
                        break;
                    }
                }
                if (matched == null)
                {
                    _lutSelectionId = LutPresetIds.Auto;
                    matched = choices.Count > 1 ? choices[1] : choices[0];
                }
                LutPresetCombo.SelectedItem = matched;
            }
            finally
            {
                _isSyncingLutUi = false;
            }
        }

        private void SyncLutControlsFromState()
        {
            _isSyncingLutUi = true;
            try
            {
                if (LutStrengthSlider != null)
                    LutStrengthSlider.Value = Math.Round(_lutStrength * 100.0);
                if (LutStrengthValText != null)
                    LutStrengthValText.Text = string.Format("{0:0}%", Math.Round(_lutStrength * 100.0));
            }
            finally
            {
                _isSyncingLutUi = false;
            }
        }

        private void ApplyActiveLutVisual()
        {
            if (LutPanelBorder != null)
                LutPanelBorder.Visibility = _showLutPanel ? Visibility.Visible : Visibility.Collapsed;

            bool isCustomSelected = !string.IsNullOrEmpty(_lutSelectionId)
                && _lutSelectionId.StartsWith(LutPresetIds.FilePrefix, StringComparison.OrdinalIgnoreCase);
            if (RemoveCustomLutBtn != null)
                RemoveCustomLutBtn.Visibility = isCustomSelected ? Visibility.Visible : Visibility.Collapsed;

            string effectiveId = _lutShortcutBypassed
                ? LutPresetIds.Off
                : Lut3DService.ResolveEffectiveLutId(_lutSelectionId, _item);
            bool hasEffectiveLut = !string.IsNullOrEmpty(effectiveId)
                && !string.Equals(effectiveId, LutPresetIds.Off, StringComparison.OrdinalIgnoreCase);

            if (LutErrorText != null)
            {
                LutErrorText.Text = "";
                LutErrorText.Visibility = Visibility.Collapsed;
            }

            bool appliedEffect = false;
            if (hasEffectiveLut && !_lutBypassHeld)
            {
                string lutErr;
                Lut3DData data = Lut3DService.GetLut(effectiveId, out lutErr);
                if (data != null)
                {
                    try
                    {
                        if (!object.ReferenceEquals(_cachedLutDataRef, data) || _cachedLutAtlasBrush == null)
                        {
                            _cachedLutAtlasBrush = Lut3DEffect.CreateAtlasBrush(data);
                            _cachedLutDataRef = data;
                        }
                        if (_cachedLutAtlasBrush != null)
                        {
                            if (_lutEffect == null)
                                _lutEffect = new Lut3DEffect();
                            _lutEffect.LutTexture = _cachedLutAtlasBrush;
                            _lutEffect.Strength = _lutStrength;
                            _lutEffect.SplitPos = _lutSplitCompare ? _lutSplitPos : 0.0;
                            if (PreviewMediaLayer != null)
                                PreviewMediaLayer.Effect = _lutEffect;
                            appliedEffect = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (PreviewMediaLayer != null) PreviewMediaLayer.Effect = null;
                        if (LutErrorText != null)
                        {
                            LutErrorText.Text = "GPU LUT 着色器初始化失败：" + ex.Message;
                            LutErrorText.Visibility = Visibility.Visible;
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(lutErr))
                {
                    if (PreviewMediaLayer != null) PreviewMediaLayer.Effect = null;
                    if (LutErrorText != null)
                    {
                        LutErrorText.Text = lutErr;
                        LutErrorText.Visibility = Visibility.Visible;
                    }
                }
            }
            else
            {
                if (PreviewMediaLayer != null)
                    PreviewMediaLayer.Effect = null;
            }

            if (LutStrengthRow != null)
                LutStrengthRow.Visibility = hasEffectiveLut ? Visibility.Visible : Visibility.Collapsed;

            // Status pill inside LUT panel
            if (LutStatusPill != null && LutStatusPillText != null)
            {
                if (hasEffectiveLut)
                {
                    string shortName = Lut3DService.GetPresetShortLabel(effectiveId);
                    LutStatusPillText.Text = _lutBypassHeld
                        ? "临时看原片"
                        : (string.Equals(_lutSelectionId, LutPresetIds.Auto, StringComparison.OrdinalIgnoreCase) ? ("自动 · " + shortName) : shortName);
                    LutStatusPill.Visibility = Visibility.Visible;
                }
                else if (_item != null && _item.IsVideoCategory && Lut3DService.ResolveAutoPresetId(_item) != LutPresetIds.Off)
                {
                    LutStatusPillText.Text = _lutShortcutBypassed
                        ? ("已临时关闭 · " + _item.ColorProfileLabel)
                        : ("检测到 " + _item.ColorProfileLabel);
                    LutStatusPill.Visibility = Visibility.Visible;
                }
                else
                {
                    LutStatusPill.Visibility = Visibility.Collapsed;
                }
            }

            // Bottom toolbar LUT button highlight
            if (LutToggleBtn != null)
            {
                bool activeVisual = appliedEffect || _showLutPanel;
                if (appliedEffect)
                {
                    LutToggleBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "AccentBrush");
                    LutToggleBtn.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "InfoBgBrush");
                    LutToggleBtn.FontWeight = FontWeights.SemiBold;
                }
                else if (activeVisual)
                {
                    LutToggleBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextPrimaryBrush");
                    LutToggleBtn.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "CardHoverBrush");
                    LutToggleBtn.FontWeight = FontWeights.SemiBold;
                }
                else
                {
                    LutToggleBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextSecondaryBrush");
                    LutToggleBtn.Background = System.Windows.Media.Brushes.Transparent;
                    LutToggleBtn.FontWeight = FontWeights.Normal;
                }
            }

            // Split compare button state & canvas overlay
            if (LutCompareBtn != null)
            {
                LutCompareBtn.IsEnabled = hasEffectiveLut;
                if (_lutSplitCompare && hasEffectiveLut)
                {
                    LutCompareBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "AccentBrush");
                    LutCompareBtn.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "InfoBgBrush");
                    LutCompareBtn.FontWeight = FontWeights.SemiBold;
                }
                else
                {
                    LutCompareBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextSecondaryBrush");
                    LutCompareBtn.Background = System.Windows.Media.Brushes.Transparent;
                    LutCompareBtn.FontWeight = FontWeights.Normal;
                }
            }

            if (LutSplitRightTagText != null && hasEffectiveLut)
                LutSplitRightTagText.Text = Lut3DService.GetPresetShortLabel(effectiveId);

            if (LutSplitOverlayCanvas != null)
                LutSplitOverlayCanvas.Visibility = (appliedEffect && _lutSplitCompare) ? Visibility.Visible : Visibility.Collapsed;
            UpdateHistogramAdaptiveHeight();
            UpdateLutSplitOverlayLayout();
        }

        private void UpdateHistogramAdaptiveHeight()
        {
            if (HistogramViewbox == null) return;
            double w = ActualWidth > 50 ? ActualWidth : Width;
            bool sideBySide = !double.IsNaN(w) && w >= 1040.0;
            if (!sideBySide)
                HistogramViewbox.Height = 56.0;
            else
                HistogramViewbox.Height = _showLutPanel ? 68.0 : 88.0;
        }

        private void UpdateLutSplitOverlayLayout()
        {
            if (LutSplitOverlayCanvas == null || LutSplitOverlayCanvas.Visibility != Visibility.Visible || PreviewHostGrid == null)
                return;
            double pw = PreviewHostGrid.ActualWidth;
            double ph = PreviewHostGrid.ActualHeight;
            if (pw <= 10.0 || ph <= 10.0) return;

            double divX = Math.Round(pw * _lutSplitPos);
            double lineBottomPad = (VideoPlayerBar != null && VideoPlayerBar.Visibility == Visibility.Visible) ? 54.0 : 0.0;
            double lineH = Math.Max(40.0, ph - lineBottomPad);
            if (LutSplitDividerLine != null)
            {
                LutSplitDividerLine.Height = lineH;
                System.Windows.Controls.Canvas.SetLeft(LutSplitDividerLine, divX - 0.75);
                System.Windows.Controls.Canvas.SetTop(LutSplitDividerLine, 0.0);
            }
            if (LutSplitHandlePill != null)
            {
                System.Windows.Controls.Canvas.SetLeft(LutSplitHandlePill, divX - 11.0);
                System.Windows.Controls.Canvas.SetTop(LutSplitHandlePill, Math.Max(34.0, (lineH - 22.0) * 0.5));
            }
            if (LutSplitLeftTag != null)
            {
                double leftTagW = LutSplitLeftTag.ActualWidth > 1.0 ? LutSplitLeftTag.ActualWidth : 38.0;
                System.Windows.Controls.Canvas.SetLeft(LutSplitLeftTag, Math.Max(8.0, divX - leftTagW - 8.0));
                System.Windows.Controls.Canvas.SetTop(LutSplitLeftTag, 10.0);
            }
            if (LutSplitRightTag != null)
            {
                double rightTagW = LutSplitRightTag.ActualWidth > 1.0 ? LutSplitRightTag.ActualWidth : 52.0;
                System.Windows.Controls.Canvas.SetLeft(LutSplitRightTag, Math.Min(Math.Max(8.0, pw - rightTagW - 8.0), divX + 8.0));
                System.Windows.Controls.Canvas.SetTop(LutSplitRightTag, 10.0);
            }
        }

        private void LutToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            _userToggledLutPanel = true;
            _showLutPanel = !_showLutPanel;
            ApplyActiveLutVisual();
        }

        private void ToggleLutByShortcut()
        {
            string eff = Lut3DService.ResolveEffectiveLutId(_lutSelectionId, _item);
            if (!_lutShortcutBypassed && !string.Equals(eff, LutPresetIds.Off, StringComparison.OrdinalIgnoreCase))
            {
                _lutShortcutBypassed = true;
                ApplyActiveLutVisual();
                return;
            }
            if (_lutShortcutBypassed)
            {
                _lutShortcutBypassed = false;
                ApplyActiveLutVisual();
                return;
            }
            // Currently Off or Auto yielded Off on a non-Log item -> open LUT panel and re-enable last preset if Off
            _userToggledLutPanel = true;
            _showLutPanel = true;
            if (string.Equals(_lutSelectionId, LutPresetIds.Off, StringComparison.OrdinalIgnoreCase))
            {
                _lutSelectionId = !string.IsNullOrEmpty(_lastNonOffLutId) ? _lastNonOffLutId : LutPresetIds.Auto;
                RebuildLutComboItems();
                PersistLutSettings();
            }
            ApplyActiveLutVisual();
        }

        private void ToggleLutSplitCompare()
        {
            string eff = _lutShortcutBypassed ? LutPresetIds.Off : Lut3DService.ResolveEffectiveLutId(_lutSelectionId, _item);
            if (string.Equals(eff, LutPresetIds.Off, StringComparison.OrdinalIgnoreCase))
                return;
            _lutSplitCompare = !_lutSplitCompare;
            ApplyActiveLutVisual();
        }

        private void LutCompareBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleLutSplitCompare();
        }

        private void LutPresetCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_isSyncingLutUi || LutPresetCombo == null) return;
            LutChoiceItem sel = LutPresetCombo.SelectedItem as LutChoiceItem;
            if (sel == null) return;
            _lutSelectionId = sel.Id ?? LutPresetIds.Off;
            if (!string.Equals(_lutSelectionId, LutPresetIds.Off, StringComparison.OrdinalIgnoreCase))
                _lastNonOffLutId = _lutSelectionId;
            _lutShortcutBypassed = false;
            PersistLutSettings();
            ApplyActiveLutVisual();
            if (!LutPresetCombo.IsDropDownOpen)
                Keyboard.ClearFocus();
        }

        private void LutPresetCombo_DropDownClosed(object sender, EventArgs e)
        {
            Keyboard.ClearFocus();
        }

        private void LutStrengthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isSyncingLutUi) return;
            _lutStrength = Math.Max(0.0, Math.Min(1.0, e.NewValue / 100.0));
            if (LutStrengthValText != null)
                LutStrengthValText.Text = string.Format("{0:0}%", Math.Round(_lutStrength * 100.0));
            if (_lutEffect != null && !_lutBypassHeld)
                _lutEffect.Strength = _lutStrength;
        }

        private void LutStrengthSlider_CommitPersist(object sender, MouseButtonEventArgs e)
        {
            PersistLutSettings();
        }

        private void LutHoldBypassBtn_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _lutBypassHeld = true;
            ApplyActiveLutVisual();
        }

        private void LutHoldBypassBtn_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_lutBypassHeld)
            {
                _lutBypassHeld = false;
                ApplyActiveLutVisual();
            }
        }

        private void LutHoldBypassBtn_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_lutBypassHeld)
            {
                _lutBypassHeld = false;
                ApplyActiveLutVisual();
            }
        }

        private void ImportLutBtn_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = "导入自定义 3D / 1D .cube LUT 文件";
            dlg.Filter = "CUBE LUT 文件 (*.cube)|*.cube|所有文件 (*.*)|*.*";
            dlg.CheckFileExists = true;
            if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FileName))
                return;

            string err;
            Lut3DData test = Lut3DService.LoadCubeFile(dlg.FileName, out err);
            if (test == null)
            {
                if (LutErrorText != null)
                {
                    LutErrorText.Text = string.IsNullOrEmpty(err) ? "无法解析此 .cube 文件" : err;
                    LutErrorText.Visibility = Visibility.Visible;
                }
                return;
            }

            _customLutPaths = IngestSettings.RecordCustomLutPath(_customLutPaths, dlg.FileName, IngestSettings.MaxCustomLutPaths);
            _lutSelectionId = LutPresetIds.FilePrefix + dlg.FileName;
            _lastNonOffLutId = _lutSelectionId;
            _lutShortcutBypassed = false;
            _userToggledLutPanel = true;
            _showLutPanel = true;
            RebuildLutComboItems();
            PersistLutSettings();
            ApplyActiveLutVisual();
        }

        private void RemoveCustomLutBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lutSelectionId) || !_lutSelectionId.StartsWith(LutPresetIds.FilePrefix, StringComparison.OrdinalIgnoreCase))
                return;
            string removePath = _lutSelectionId.Substring(LutPresetIds.FilePrefix.Length).Trim();
            List<string> next = new List<string>();
            for (int i = 0; i < _customLutPaths.Count; i++)
            {
                if (!string.Equals(_customLutPaths[i], removePath, StringComparison.OrdinalIgnoreCase))
                    next.Add(_customLutPaths[i]);
            }
            _customLutPaths = next;
            _lutSelectionId = LutPresetIds.Auto;
            _lastNonOffLutId = LutPresetIds.Auto;
            RebuildLutComboItems();
            PersistLutSettings();
            ApplyActiveLutVisual();
        }
    }
}
