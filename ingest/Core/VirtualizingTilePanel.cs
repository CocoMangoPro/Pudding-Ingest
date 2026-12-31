using System;
using System.Collections;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PuddingIngest.Core
{
    /// <summary>
    /// Shared observable thumbnail stretch state so Grid/List templates need only a single ImageBrush
    /// (instead of two overlapping Borders) and switch between Contain/Cover with zero visual-tree churn.
    /// </summary>
    public sealed class ThumbnailDisplaySettings : System.ComponentModel.INotifyPropertyChanged
    {
        private Stretch _imageStretch = Stretch.Uniform;

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        public Stretch ImageStretch
        {
            get { return _imageStretch; }
            set
            {
                if (_imageStretch != value)
                {
                    _imageStretch = value;
                    System.ComponentModel.PropertyChangedEventHandler handler = PropertyChanged;
                    if (handler != null)
                        handler(this, new System.ComponentModel.PropertyChangedEventArgs("ImageStretch"));
                }
            }
        }
    }

    /// <summary>
    /// High-performance persistent-pool virtualizing tile panel with O(1) exact-pixel IScrollInfo.
    /// Keeps ContentPresenter card visual trees alive in an internal pool across category switches,
    /// search/filter updates, and view transitions (re-binding DataContext/Content in place with zero
    /// ItemContainerGenerator.Reset container teardown or XAML re-inflation).
    /// </summary>
    public class VirtualizingTilePanel : Panel, IScrollInfo
    {
        public static readonly DependencyProperty CompactModeProperty = DependencyProperty.Register(
            "CompactMode",
            typeof(bool),
            typeof(VirtualizingTilePanel),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure, OnLayoutMetricChanged));

        public static readonly DependencyProperty AspectRatioProperty = DependencyProperty.Register(
            "AspectRatio",
            typeof(double),
            typeof(VirtualizingTilePanel),
            new FrameworkPropertyMetadata(1.5, FrameworkPropertyMetadataOptions.AffectsMeasure, OnLayoutMetricChanged));

        public static readonly DependencyProperty PureImageModeProperty = DependencyProperty.Register(
            "PureImageMode",
            typeof(bool),
            typeof(VirtualizingTilePanel),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure, OnLayoutMetricChanged));

        public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
            "ItemTemplate",
            typeof(DataTemplate),
            typeof(VirtualizingTilePanel),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure, OnItemTemplateChanged));

        public bool CompactMode
        {
            get { return (bool)GetValue(CompactModeProperty); }
            set { SetValue(CompactModeProperty, value); }
        }

        public double AspectRatio
        {
            get { return (double)GetValue(AspectRatioProperty); }
            set { SetValue(AspectRatioProperty, value); }
        }

        public bool PureImageMode
        {
            get { return (bool)GetValue(PureImageModeProperty); }
            set { SetValue(PureImageModeProperty, value); }
        }

        public DataTemplate ItemTemplate
        {
            get { return (DataTemplate)GetValue(ItemTemplateProperty); }
            set { SetValue(ItemTemplateProperty, value); }
        }

        private static void OnLayoutMetricChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            VirtualizingTilePanel panel = d as VirtualizingTilePanel;
            if (panel != null)
            {
                if (e.Property == CompactModeProperty || e.Property == PureImageModeProperty)
                {
                    panel._measuredTileHeight = 0.0;
                    panel._measuredFooterHeight = 0.0;
                    if (e.Property == PureImageModeProperty)
                        panel.SyncPooledCardDisplayOptions();
                }
                panel.InvalidateTileMetrics();
            }
        }

        private static void OnItemTemplateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            VirtualizingTilePanel panel = d as VirtualizingTilePanel;
            if (panel == null) return;
            DataTemplate tpl = e.NewValue as DataTemplate;
            for (int i = 0; i < panel._pool.Count; i++)
            {
                ContentPresenter cp = panel._pool[i] as ContentPresenter;
                if (cp != null) cp.ContentTemplate = tpl;
            }
            panel._measuredTileHeight = 0.0;
            panel._measuredFooterHeight = 0.0;
            panel.InvalidateMeasure();
        }

        private IList _items;
        private Func<ThumbTileCard> _cardFactory;
        private Stretch _imageStretch = Stretch.Uniform;
        private bool _coverMode = false;
        private readonly List<FrameworkElement> _pool = new List<FrameworkElement>();
        private readonly List<int> _slotItemIndex = new List<int>();
        private readonly List<object> _slotBoundItem = new List<object>();
        private int _totalCreatedContainers = 0;

        private ScrollViewer _scrollOwner;
        private bool _canHorizontallyScroll = false;
        private bool _canVerticallyScroll = true;
        private Size _extent = new Size(0, 0);
        private Size _viewport = new Size(0, 0);
        private double _verticalOffset = 0.0;
        private double _horizontalOffset = 0.0;

        private int _lastCols = 0;
        private double _measuredTileHeight = 0.0;
        private double _measuredFooterHeight = 0.0;
        private double _lastComputedThumbH = 0.0;
        private double _lastTileHeight = 0.0;
        private double _lastConstraintW = 0.0;
        private double _lastConstraintH = 0.0;
        private bool _needsFooterRemeasure = false;
        private bool _pendingMetricsRefresh = false;

        public IList ItemsSource
        {
            get { return _items; }
            set { SetItemsSource(value, true); }
        }

        public Func<ThumbTileCard> CardFactory
        {
            get { return _cardFactory; }
            set { _cardFactory = value; }
        }

        public void SetDisplayOptions(Stretch imageStretch, bool coverMode)
        {
            if (_imageStretch == imageStretch && _coverMode == coverMode) return;
            _imageStretch = imageStretch;
            _coverMode = coverMode;
            SyncPooledCardDisplayOptions();
        }

        private void SyncPooledCardDisplayOptions()
        {
            bool pure = PureImageMode;
            for (int i = 0; i < _pool.Count; i++)
            {
                ThumbTileCard card = _pool[i] as ThumbTileCard;
                if (card != null)
                    card.ApplyDisplayOptions(pure, _imageStretch, _coverMode);
            }
        }

        public int CurrentColumns
        {
            get { return _lastCols > 0 ? _lastCols : 1; }
        }

        public double CurrentTileHeight
        {
            get
            {
                if (_measuredTileHeight > 1.0) return _measuredTileHeight;
                if (_lastTileHeight > 1.0) return _lastTileHeight;
                return GetFallbackTileHeight();
            }
        }

        public int PooledContainerCount
        {
            get { return _pool.Count; }
        }

        public int TotalCreatedContainerCount
        {
            get { return _totalCreatedContainers; }
        }

        public void SetItemsSource(IList items, bool resetScroll)
        {
            _items = items;
            if (resetScroll)
                _verticalOffset = 0.0;

            if (_items == null || _items.Count == 0)
            {
                HideAndReleaseAllPooledSlots();
                UpdateScrollMetrics(new Size(_viewport.Width, 0.0), _viewport, 0.0);
            }
            InvalidateMeasure();
        }

        /// <summary>
        /// Releases all MediaItem references held by pooled presenters (preventing memory leaks across
        /// card changes) while keeping the presenter visual trees intact for instant reuse on next bind.
        /// </summary>
        public void ReleaseItemReferences()
        {
            _items = null;
            _verticalOffset = 0.0;
            HideAndReleaseAllPooledSlots();
            UpdateScrollMetrics(new Size(_viewport.Width, 0.0), _viewport, 0.0);
        }

        public FrameworkElement GetRealizedContainerAt(int itemIndex)
        {
            if (itemIndex < 0) return null;
            for (int s = 0; s < _pool.Count; s++)
            {
                if (_slotItemIndex[s] == itemIndex)
                    return _pool[s];
            }
            return null;
        }

        public void ScrollIndexIntoView(int index)
        {
            BringIndexIntoView(index);
        }

        public void InvalidateTileMetrics()
        {
            // Keep existing measured height until a real child footer is re-measured so pure visual refreshes
            // (theme/accent/background switches) never compare against fallback estimates and drift _verticalOffset.
            _needsFooterRemeasure = true;
            _pendingMetricsRefresh = false;
            InvalidateMeasure();
        }

        public void MarkMetricsPending()
        {
            _pendingMetricsRefresh = true;
        }

        private void HideAndReleaseAllPooledSlots()
        {
            for (int s = 0; s < _pool.Count; s++)
            {
                FrameworkElement slot = _pool[s];
                ThumbTileCard card = slot as ThumbTileCard;
                if (card != null)
                {
                    card.ReleaseItem();
                    _slotBoundItem[s] = null;
                }
                else
                {
                    if (slot.Visibility != Visibility.Collapsed)
                        slot.Visibility = Visibility.Collapsed;
                    if (!ReferenceEquals(_slotBoundItem[s], MediaItem.EmptyPoolSentinel))
                    {
                        ContentPresenter cp = slot as ContentPresenter;
                        slot.DataContext = MediaItem.EmptyPoolSentinel;
                        if (cp != null) cp.Content = MediaItem.EmptyPoolSentinel;
                        _slotBoundItem[s] = MediaItem.EmptyPoolSentinel;
                    }
                }
                _slotItemIndex[s] = -1;
            }
        }

        public static int ComputeColumnsForWidth(double w, bool compact)
        {
            if (double.IsNaN(w) || double.IsInfinity(w) || w <= 0.0)
                w = 820.0;

            if (compact)
            {
                int cols = (int)Math.Floor((w - 6.0) / 120.0);
                int minCols = w >= 360.0 ? 3 : 2;
                if (cols < minCols) cols = minCols;
                if (cols > 14) cols = 14;
                return cols;
            }
            else
            {
                int cols = (int)Math.Floor((w - 6.0) / 188.0);
                int minCols = w >= 360.0 ? 2 : 1;
                if (cols < minCols) cols = minCols;
                if (cols > 10) cols = 10;
                return cols;
            }
        }

        public static double ComputeThumbHeightForTileWidth(double tileWidth, bool compact, double aspectRatio)
        {
            double ratio = (double.IsNaN(aspectRatio) || double.IsInfinity(aspectRatio) || aspectRatio < 0.5)
                ? 1.5
                : aspectRatio;
            // Exact horizontal card inset (outer spacing + focus margin + border inset):
            // Large: right 2.0 + inner 2.5*2 + thumb inset 0.8*2 = 8.6
            // Small: right 2.0 + inner 2.0*2 + thumb inset 0.7*2 = 7.4
            double chromeW = compact ? 7.4 : 8.6;
            double innerW = Math.Max(48.0, tileWidth - chromeW);
            double h = Math.Round(innerW / ratio);
            double minH = compact ? 52.0 : 84.0;
            double maxH = compact ? 150.0 : 240.0;
            if (h < minH) h = minH;
            if (h > maxH) h = maxH;
            return h;
        }

        public static double ComputePureImageTileHeight(double tileWidth, bool compact, double aspectRatio)
        {
            double thumbH = ComputeThumbHeightForTileWidth(tileWidth, compact, aspectRatio);
            double chromeV = compact ? 7.4 : 8.6;
            return Math.Ceiling(thumbH + chromeV);
        }

        private double GetVerticalChromeOverhead()
        {
            if (PureImageMode)
                return CompactMode ? 7.4 : 8.6;
            return CompactMode ? 6.7 : 7.8;
        }

        private double GetFallbackFooterHeight()
        {
            if (PureImageMode) return 0.0;
            return CompactMode ? 24.0 : 44.0;
        }

        private double GetFallbackTileHeight()
        {
            double thumbH = _lastComputedThumbH > 1.0 ? _lastComputedThumbH : (CompactMode ? 84.0 : 126.0);
            double footerH = PureImageMode ? 0.0 : (_measuredFooterHeight > 1.0 ? _measuredFooterHeight : GetFallbackFooterHeight());
            return Math.Ceiling(thumbH + footerH + GetVerticalChromeOverhead());
        }

        private static double FindCardFooterDesiredHeight(DependencyObject root)
        {
            if (root == null) return 0.0;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                FrameworkElement fe = child as FrameworkElement;
                if (fe != null && string.Equals(fe.Name, "CardFooterHost", StringComparison.Ordinal))
                    return fe.DesiredSize.Height;
                double nested = FindCardFooterDesiredHeight(child);
                if (nested > 0.0) return nested;
            }
            return 0.0;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (_pendingMetricsRefresh)
            {
                _pendingMetricsRefresh = false;
                _needsFooterRemeasure = true;
            }

            int itemCount = _items != null ? _items.Count : 0;
            double viewportW = double.IsInfinity(availableSize.Width) ? 820.0 : Math.Max(1.0, availableSize.Width);
            double viewportH = double.IsInfinity(availableSize.Height) ? 600.0 : Math.Max(1.0, availableSize.Height);

            if (itemCount == 0)
            {
                HideAndReleaseAllPooledSlots();
                _lastCols = 0;
                UpdateScrollMetrics(new Size(viewportW, 0.0), new Size(viewportW, viewportH), 0.0);
                return new Size(
                    double.IsInfinity(availableSize.Width) ? 0.0 : availableSize.Width,
                    double.IsInfinity(availableSize.Height) ? 0.0 : availableSize.Height);
            }

            int cols = ComputeColumnsForWidth(viewportW, CompactMode);
            double tileWidth = viewportW / cols;
            double targetThumbH = ComputeThumbHeightForTileWidth(tileWidth, CompactMode, AspectRatio);

            if (PureImageMode)
            {
                _lastComputedThumbH = targetThumbH;
                _measuredFooterHeight = 0.0;
                _measuredTileHeight = Math.Ceiling(targetThumbH + GetVerticalChromeOverhead());
            }
            else if (Math.Abs(targetThumbH - _lastComputedThumbH) >= 0.5)
            {
                _lastComputedThumbH = targetThumbH;
                _measuredTileHeight = _measuredFooterHeight > 1.0
                    ? Math.Ceiling(targetThumbH + _measuredFooterHeight + GetVerticalChromeOverhead())
                    : 0.0;
            }
            else if (_measuredTileHeight <= 1.0 && _measuredFooterHeight > 1.0)
            {
                _measuredTileHeight = Math.Ceiling(targetThumbH + _measuredFooterHeight + GetVerticalChromeOverhead());
            }

            double prevTileHeight = _lastTileHeight > 1.0 ? _lastTileHeight : GetFallbackTileHeight();
            double tileHeight = _measuredTileHeight > 1.0 ? _measuredTileHeight : GetFallbackTileHeight();

            // Preserve top visible photo when column count or card aspect height changes
            bool colsChanged = (_lastCols > 0 && cols != _lastCols);
            bool heightChanged = (_lastTileHeight > 1.0 && Math.Abs(tileHeight - _lastTileHeight) > 0.5);
            if ((colsChanged || heightChanged) && _verticalOffset > 0.5 && prevTileHeight > 1.0 && tileHeight > 1.0)
            {
                double exactRowOld = _verticalOffset / prevTileHeight;
                int topRowOld = (int)Math.Floor(exactRowOld);
                double subRowFrac = exactRowOld - topRowOld;
                int oldCols = _lastCols > 0 ? _lastCols : cols;
                int anchorItemIndex = topRowOld * oldCols;
                if (anchorItemIndex >= itemCount) anchorItemIndex = itemCount - 1;
                int topRowNew = anchorItemIndex / cols;
                _verticalOffset = (topRowNew + subRowFrac) * tileHeight;
            }
            _lastCols = cols;
            _lastTileHeight = tileHeight;

            int totalRows = (itemCount + cols - 1) / cols;
            double extentH = totalRows * tileHeight;
            double maxOffset = Math.Max(0.0, extentH - viewportH);
            if (_verticalOffset > maxOffset) _verticalOffset = maxOffset;
            if (_verticalOffset < 0.0) _verticalOffset = 0.0;

            // Realize visible rows plus 1 buffer row above and below
            int firstRow = Math.Max(0, (int)Math.Floor(_verticalOffset / tileHeight) - 1);
            int lastRow = Math.Min(totalRows - 1, (int)Math.Floor((_verticalOffset + viewportH) / tileHeight) + 1);
            int firstIndex = firstRow * cols;
            int lastIndex = Math.Min(itemCount - 1, (lastRow + 1) * cols - 1);
            int neededCount = Math.Max(0, lastIndex - firstIndex + 1);

            // Step 1: Map needed items so already-bound slots stay untouched during scrolling & overlapping category switches
            Dictionary<object, int> neededMap = new Dictionary<object, int>(neededCount);
            bool[] neededClaimed = new bool[neededCount];
            for (int k = 0; k < neededCount; k++)
            {
                object it = _items[firstIndex + k];
                if (it != null && !neededMap.ContainsKey(it))
                    neededMap[it] = k;
            }

            List<int> reusableSlots = new List<int>(_pool.Count);
            bool[] slotRebound = new bool[Math.Max(_pool.Count, neededCount)];

            for (int s = 0; s < _pool.Count; s++)
            {
                object bound = _slotBoundItem[s];
                int k;
                if (_slotItemIndex[s] >= 0 && bound != null && neededMap.TryGetValue(bound, out k) && !neededClaimed[k])
                {
                    neededClaimed[k] = true;
                    _slotItemIndex[s] = firstIndex + k;
                    if (_pool[s].Visibility != Visibility.Visible)
                        _pool[s].Visibility = Visibility.Visible;
                }
                else
                {
                    reusableSlots.Add(s);
                }
            }

            // Step 2: Rebind reusable pooled slots in-place (allocate new slot ONLY when pool grows)
            DataTemplate tpl = ItemTemplate;
            bool pureMode = PureImageMode;
            int reuseCursor = 0;
            for (int k = 0; k < neededCount; k++)
            {
                if (neededClaimed[k]) continue;
                object item = _items[firstIndex + k];
                int slotIdx;
                if (reuseCursor < reusableSlots.Count)
                {
                    slotIdx = reusableSlots[reuseCursor++];
                }
                else
                {
                    FrameworkElement created;
                    if (_cardFactory != null)
                    {
                        ThumbTileCard card = _cardFactory();
                        card.ApplyDisplayOptions(pureMode, _imageStretch, _coverMode);
                        created = card;
                    }
                    else
                    {
                        created = new ContentPresenter
                        {
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            VerticalAlignment = VerticalAlignment.Stretch,
                            ContentTemplate = tpl
                        };
                    }
                    InternalChildren.Add(created);
                    slotIdx = _pool.Count;
                    _pool.Add(created);
                    _slotItemIndex.Add(-1);
                    _slotBoundItem.Add(null);
                    _totalCreatedContainers++;
                    if (slotIdx >= slotRebound.Length)
                    {
                        bool[] bigger = new bool[slotIdx + 16];
                        Array.Copy(slotRebound, bigger, slotRebound.Length);
                        slotRebound = bigger;
                    }
                }

                FrameworkElement slot = _pool[slotIdx];
                if (slot.Visibility != Visibility.Visible)
                    slot.Visibility = Visibility.Visible;
                if (!ReferenceEquals(_slotBoundItem[slotIdx], item))
                {
                    ThumbTileCard card = slot as ThumbTileCard;
                    if (card != null)
                    {
                        card.BindItem(item as MediaItem);
                    }
                    else
                    {
                        ContentPresenter cp = slot as ContentPresenter;
                        slot.DataContext = item;
                        if (cp != null) cp.Content = item;
                    }
                    _slotBoundItem[slotIdx] = item;
                    slotRebound[slotIdx] = true;
                }
                _slotItemIndex[slotIdx] = firstIndex + k;
            }

            // Step 3: Hide excess pooled slots cleanly without tearing down visual trees or retaining MediaItem references
            for (int r = reuseCursor; r < reusableSlots.Count; r++)
            {
                int slotIdx = reusableSlots[r];
                FrameworkElement slot = _pool[slotIdx];
                ThumbTileCard card = slot as ThumbTileCard;
                if (card != null)
                {
                    card.ReleaseItem();
                    _slotBoundItem[slotIdx] = null;
                }
                else
                {
                    if (slot.Visibility != Visibility.Collapsed)
                        slot.Visibility = Visibility.Collapsed;
                    if (!ReferenceEquals(_slotBoundItem[slotIdx], MediaItem.EmptyPoolSentinel))
                    {
                        ContentPresenter cp = slot as ContentPresenter;
                        slot.DataContext = MediaItem.EmptyPoolSentinel;
                        if (cp != null) cp.Content = MediaItem.EmptyPoolSentinel;
                        _slotBoundItem[slotIdx] = MediaItem.EmptyPoolSentinel;
                    }
                }
                _slotItemIndex[slotIdx] = -1;
            }

            // Step 4: Measure ONLY active slots that actually need measuring
            bool needMeasureFooter = !PureImageMode && (_measuredFooterHeight <= 1.0 || _needsFooterRemeasure);
            bool constraintChanged = Math.Abs(tileWidth - _lastConstraintW) > 0.25
                || Math.Abs(tileHeight - _lastConstraintH) > 0.25;
            Size measureConstraint = new Size(tileWidth, tileHeight);
            double discoveredFooterH = 0.0;

            for (int s = 0; s < _pool.Count; s++)
            {
                if (_slotItemIndex[s] < 0) continue;
                FrameworkElement slot = _pool[s];
                bool mustMeasure = constraintChanged || needMeasureFooter || (s < slotRebound.Length && slotRebound[s]) || !slot.IsMeasureValid;
                if (mustMeasure)
                    slot.Measure(measureConstraint);

                if (needMeasureFooter && discoveredFooterH <= 0.0)
                {
                    ThumbTileCard card = slot as ThumbTileCard;
                    double fh = card != null ? card.FooterDesiredHeight : FindCardFooterDesiredHeight(slot);
                    if (fh > 10.0)
                        discoveredFooterH = fh;
                }
            }

            if (needMeasureFooter && discoveredFooterH > 10.0)
            {
                _needsFooterRemeasure = false;
                _measuredFooterHeight = discoveredFooterH;
                double exactTileH = Math.Ceiling(targetThumbH + discoveredFooterH + GetVerticalChromeOverhead());
                double prevMeasuredOrFallback = tileHeight;
                _measuredTileHeight = exactTileH;
                tileHeight = exactTileH;
                _lastTileHeight = tileHeight;

                if (Math.Abs(exactTileH - prevMeasuredOrFallback) > 0.5)
                {
                    if (_verticalOffset > 0.5 && prevMeasuredOrFallback > 1.0 && exactTileH > 1.0)
                    {
                        double exactRow = _verticalOffset / prevMeasuredOrFallback;
                        _verticalOffset = exactRow * exactTileH;
                    }
                    extentH = totalRows * tileHeight;
                    maxOffset = Math.Max(0.0, extentH - viewportH);
                    if (_verticalOffset > maxOffset) _verticalOffset = maxOffset;
                    if (_verticalOffset < 0.0) _verticalOffset = 0.0;

                    Size exactConstraint = new Size(tileWidth, exactTileH);
                    for (int s = 0; s < _pool.Count; s++)
                    {
                        if (_slotItemIndex[s] >= 0)
                            _pool[s].Measure(exactConstraint);
                    }
                    _lastConstraintW = tileWidth;
                    _lastConstraintH = exactTileH;
                    InvalidateMeasure();
                }
                else
                {
                    extentH = totalRows * tileHeight;
                    maxOffset = Math.Max(0.0, extentH - viewportH);
                    if (_verticalOffset > maxOffset) _verticalOffset = maxOffset;
                    _lastConstraintW = tileWidth;
                    _lastConstraintH = tileHeight;
                }
            }
            else
            {
                if (_measuredTileHeight <= 1.0 && _measuredFooterHeight > 1.0)
                {
                    _measuredTileHeight = Math.Ceiling(targetThumbH + _measuredFooterHeight + GetVerticalChromeOverhead());
                    _lastTileHeight = _measuredTileHeight;
                }
                _lastConstraintW = tileWidth;
                _lastConstraintH = tileHeight;
            }

            UpdateScrollMetrics(new Size(viewportW, extentH), new Size(viewportW, viewportH), _verticalOffset);

            return new Size(
                double.IsInfinity(availableSize.Width) ? viewportW : availableSize.Width,
                double.IsInfinity(availableSize.Height) ? Math.Min(viewportH, extentH) : availableSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (_pool.Count == 0 || _items == null || _items.Count == 0)
                return finalSize;

            int cols = _lastCols > 0 ? _lastCols : ComputeColumnsForWidth(finalSize.Width, CompactMode);
            double tileWidth = finalSize.Width / cols;
            double tileHeight = _measuredTileHeight > 1.0 ? _measuredTileHeight : GetFallbackTileHeight();

            for (int s = 0; s < _pool.Count; s++)
            {
                int itemIndex = _slotItemIndex[s];
                if (itemIndex < 0) continue;

                int row = itemIndex / cols;
                int col = itemIndex % cols;
                double x = col * tileWidth;
                double y = (row * tileHeight) - _verticalOffset;

                _pool[s].Arrange(new Rect(x, y, tileWidth, tileHeight));
            }

            return finalSize;
        }

        private void BringIndexIntoView(int index)
        {
            if (index < 0) return;
            int cols = _lastCols > 0 ? _lastCols : 1;
            double tileHeight = _measuredTileHeight > 1.0 ? _measuredTileHeight : GetFallbackTileHeight();
            int row = index / cols;
            double itemTop = row * tileHeight;
            double itemBottom = itemTop + tileHeight;

            if (itemTop < _verticalOffset)
                SetVerticalOffset(itemTop);
            else if (itemBottom > _verticalOffset + _viewport.Height)
                SetVerticalOffset(itemBottom - _viewport.Height);
        }

        private void UpdateScrollMetrics(Size extent, Size viewport, double verticalOffset)
        {
            bool changed =
                Math.Abs(extent.Width - _extent.Width) > 0.5 ||
                Math.Abs(extent.Height - _extent.Height) > 0.5 ||
                Math.Abs(viewport.Width - _viewport.Width) > 0.5 ||
                Math.Abs(viewport.Height - _viewport.Height) > 0.5 ||
                Math.Abs(verticalOffset - _verticalOffset) > 0.5;

            _extent = extent;
            _viewport = viewport;
            _verticalOffset = verticalOffset;

            if (changed && _scrollOwner != null)
                _scrollOwner.InvalidateScrollInfo();
        }

        // ------------------------------------------------------------
        // IScrollInfo Implementation (Exact Pixel Virtualized Scrolling)
        // ------------------------------------------------------------
        public bool CanHorizontallyScroll
        {
            get { return _canHorizontallyScroll; }
            set { _canHorizontallyScroll = value; }
        }

        public bool CanVerticallyScroll
        {
            get { return _canVerticallyScroll; }
            set { _canVerticallyScroll = value; }
        }

        public double ExtentWidth { get { return _extent.Width; } }
        public double ExtentHeight { get { return _extent.Height; } }
        public double ViewportWidth { get { return _viewport.Width; } }
        public double ViewportHeight { get { return _viewport.Height; } }
        public double HorizontalOffset { get { return _horizontalOffset; } }
        public double VerticalOffset { get { return _verticalOffset; } }

        public ScrollViewer ScrollOwner
        {
            get { return _scrollOwner; }
            set { _scrollOwner = value; }
        }

        public void LineUp() { SetVerticalOffset(_verticalOffset - 36.0); }
        public void LineDown() { SetVerticalOffset(_verticalOffset + 36.0); }
        public void LineLeft() { }
        public void LineRight() { }

        public void PageUp() { SetVerticalOffset(_verticalOffset - Math.Max(36.0, _viewport.Height * 0.85)); }
        public void PageDown() { SetVerticalOffset(_verticalOffset + Math.Max(36.0, _viewport.Height * 0.85)); }
        public void PageLeft() { }
        public void PageRight() { }

        public void MouseWheelUp() { SetVerticalOffset(_verticalOffset - (CompactMode ? 36.0 : 48.0)); }
        public void MouseWheelDown() { SetVerticalOffset(_verticalOffset + (CompactMode ? 36.0 : 48.0)); }
        public void MouseWheelLeft() { }
        public void MouseWheelRight() { }

        public void SetHorizontalOffset(double offset)
        {
            _horizontalOffset = 0.0;
        }

        public void SetVerticalOffset(double offset)
        {
            double maxOffset = Math.Max(0.0, _extent.Height - _viewport.Height);
            double clamped = offset;
            if (clamped < 0.0) clamped = 0.0;
            if (clamped > maxOffset) clamped = maxOffset;

            if (Math.Abs(clamped - _verticalOffset) > 0.25)
            {
                _verticalOffset = clamped;
                InvalidateMeasure();
                if (_scrollOwner != null)
                    _scrollOwner.InvalidateScrollInfo();
            }
        }

        public Rect MakeVisible(Visual visual, Rect rectangle)
        {
            if (visual == null) return rectangle;
            DependencyObject cur = visual;
            while (cur != null && !ReferenceEquals(VisualTreeHelper.GetParent(cur), this))
                cur = VisualTreeHelper.GetParent(cur);

            ContentPresenter slot = cur as ContentPresenter;
            if (slot == null) return rectangle;

            int s = _pool.IndexOf(slot);
            if (s >= 0 && _slotItemIndex[s] >= 0)
                BringIndexIntoView(_slotItemIndex[s]);

            return rectangle;
        }
    }
}
