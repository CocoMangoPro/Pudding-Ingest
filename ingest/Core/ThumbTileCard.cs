using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PuddingIngest.Core
{
    /// <summary>
    /// Host interaction callbacks shared by all pooled ThumbTileCard / InspectorListRow elements.
    /// Avoids per-card RoutedEvent wiring and BindingExpression reflection overhead.
    /// </summary>
    public sealed class InspectorItemCallbacks
    {
        public Action<MediaItem> RequestThumbnail;
        public Action<MediaItem, MouseButtonEventArgs> CardLeftDown;
        public Action<MediaItem, MouseButtonEventArgs> CardRightUp;
        public Action<MediaItem, MouseButtonEventArgs> CheckBadgeLeftDown;
        public Action<MediaItem> RevealInExplorer;
        public Action<MediaItem> OpenInNxStudio;
        public Func<bool> IsNxStudioConfigured;
        public Func<bool> IsCopying;

        // List-row specific callbacks
        public Action<MediaItem, MouseButtonEventArgs> ListRowLeftDown;
        public Action<MediaItem, MouseButtonEventArgs> ListRowDoubleClick;
        public Action<MediaItem, MouseButtonEventArgs> ListRowRightUp;
        public Action<MediaItem> ListThumbLeftDown;
        public Action<MediaItem, bool> ListRowCheckBoxToggled;
    }

    /// <summary>
    /// Shared frozen brushes, fonts, templates, and styles reused across every pooled card and list row.
    /// </summary>
    internal static class InspectorVisualAssets
    {
        public static readonly SolidColorBrush CheckBgNormal = Freeze(Color.FromArgb(0x5C, 0, 0, 0));
        public static readonly SolidColorBrush CheckBgActive = Freeze(Color.FromArgb(0x8C, 0, 0, 0));
        public static readonly SolidColorBrush CheckStrokeWhite = Freeze(Color.FromArgb(0xCC, 255, 255, 255));
        public static readonly SolidColorBrush TagPillBg = Freeze(Color.FromArgb(0x9C, 0, 0, 0));
        public static readonly SolidColorBrush SpecialPillBg = Freeze(Color.FromArgb(0xB8, 0, 0, 0));
        public static readonly SolidColorBrush ListSpecialPillBg = Freeze(Color.FromArgb(0xCC, 0x14, 0x14, 0x16));
        public static readonly SolidColorBrush CornerBadgeBg = Freeze(Color.FromArgb(0xCC, 0, 0, 0));
        public static readonly SolidColorBrush CornerBadgeFg = Freeze(Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24));
        public static readonly SolidColorBrush PureWhiteFg = Freeze(Color.FromArgb(0xFF, 0xF8, 0xFA, 0xFC));
        public static readonly SolidColorBrush PureSubFg = Freeze(Color.FromArgb(0xD8, 0xE2, 0xE8, 0xF0));
        public static readonly SolidColorBrush WhiteBrush = Freeze(Colors.White);
        public static readonly SolidColorBrush VerifyMissingBg = Freeze(Color.FromArgb(0xCC, 0x1D, 0x4E, 0xD8));
        public static readonly SolidColorBrush VerifyMatchedBg = Freeze(Color.FromArgb(0xD9, 0x15, 0x80, 0x3D));
        public static readonly SolidColorBrush VerifyConflictBg = Freeze(Color.FromArgb(0xE6, 0xDC, 0x26, 0x26));
        public static readonly SolidColorBrush NikonYellowFg = Freeze(Color.FromArgb(0xFF, 0xFF, 0xE6, 0x00));
        public static readonly SolidColorBrush NonNikonSilverFg = Freeze(Color.FromArgb(0xFF, 0xE5, 0xE7, 0xEB));
        public static readonly SolidColorBrush HoverBtnBg = Freeze(Color.FromArgb(0x66, 0, 0, 0));
        public static readonly SolidColorBrush HoverBtnBorder = Freeze(Color.FromArgb(0x44, 255, 255, 255));
        public static readonly SolidColorBrush NxIconDarkBg = Freeze(Color.FromArgb(0xFF, 0x14, 0x14, 0x16));
        public static readonly LinearGradientBrush PureImageScrimBrush = CreateScrimBrush();

        private static bool _resourcesResolved;
        private static FontFamily _monoFont;
        private static FontFamily _iconFont;
        private static FontFamily _appFont;
        private static Style _fluentButtonStyle;
        private static Style _fluentCheckBoxStyle;
        private static ControlTemplate _pixelShiftGlyph;
        private static ControlTemplate _focusShiftGlyph;
        private static ControlTemplate _proxyGlyph;
        private static ControlTemplate _portraitGlyph;
        private static ControlTemplate _nxSquareIcon;

        private static SolidColorBrush Freeze(Color c)
        {
            SolidColorBrush b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static LinearGradientBrush CreateScrimBrush()
        {
            LinearGradientBrush g = new LinearGradientBrush();
            g.StartPoint = new Point(0, 0);
            g.EndPoint = new Point(0, 1);
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 0.0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0xA8, 0, 0, 0), 0.42));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0xDC, 0, 0, 0), 1.0));
            g.Freeze();
            return g;
        }

        public static void EnsureResources()
        {
            if (_resourcesResolved) return;
            Application app = Application.Current;
            if (app == null) return;
            _monoFont = app.TryFindResource("MonoFont") as FontFamily;
            _iconFont = app.TryFindResource("IconFont") as FontFamily;
            _appFont = app.TryFindResource("AppFont") as FontFamily;
            _fluentButtonStyle = app.TryFindResource("FluentButtonStyle") as Style;
            _fluentCheckBoxStyle = app.TryFindResource("FluentCheckBoxStyle") as Style;
            _pixelShiftGlyph = app.TryFindResource("NikonPixelShiftGlyphTemplate") as ControlTemplate;
            _focusShiftGlyph = app.TryFindResource("NikonFocusShiftGlyphTemplate") as ControlTemplate;
            _proxyGlyph = app.TryFindResource("NikonProxyGlyphTemplate") as ControlTemplate;
            _portraitGlyph = app.TryFindResource("PortraitGlyphTemplate") as ControlTemplate;
            _nxSquareIcon = app.TryFindResource("NikonPixelShiftSquareIconTemplate") as ControlTemplate;
            _resourcesResolved = true;
        }

        public static FontFamily MonoFont
        {
            get { EnsureResources(); return _monoFont ?? new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"); }
        }

        public static FontFamily IconFont
        {
            get { EnsureResources(); return _iconFont ?? new FontFamily("Segoe MDL2 Assets"); }
        }

        public static FontFamily AppFont
        {
            get { EnsureResources(); return _appFont ?? new FontFamily("Microsoft YaHei UI"); }
        }

        public static Style FluentButtonStyle
        {
            get { EnsureResources(); return _fluentButtonStyle; }
        }

        public static Style FluentCheckBoxStyle
        {
            get { EnsureResources(); return _fluentCheckBoxStyle; }
        }

        public static ControlTemplate PortraitGlyphTemplate
        {
            get { EnsureResources(); return _portraitGlyph; }
        }

        public static ControlTemplate NxSquareIconTemplate
        {
            get { EnsureResources(); return _nxSquareIcon; }
        }

        public static ControlTemplate GetSpecialGlyphTemplate(MediaItem item)
        {
            if (item == null) return null;
            EnsureResources();
            if (item.IsPixelShift) return _pixelShiftGlyph;
            if (item.IsFocusShift) return _focusShiftGlyph;
            if (item.IsProxyClip) return _proxyGlyph;
            return null;
        }
    }

    /// <summary>
    /// High-performance zero-binding direct-C# thumbnail card (both Large and Small grid modes).
    /// Eliminates ~48 WPF BindingExpressions / Style.Triggers per card and lazily constructs optional
    /// badges and hover controls on demand, cutting category-switch and first-open latency by 10-25x.
    /// </summary>
    public sealed class ThumbTileCard : Grid
    {
        private readonly bool _compact;
        private readonly InspectorItemCallbacks _callbacks;

        private MediaItem _item;
        private bool _pureImage;
        private bool _coverMode;
        private Stretch _imageStretch = Stretch.Uniform;
        private bool _isHovered;
        private bool _smokeHover;

        // Core always-present lightweight visual elements
        private readonly Grid _innerGrid;
        private readonly Grid _thumbHost;
        private readonly Border _matteBorder;
        private readonly StackPanel _placeholderStack;
        private readonly TextBlock _placeholderTagTb;
        private readonly Border _imageBorder;
        private readonly ImageBrush _imageBrush;

        private readonly StackPanel _topLeftStack;
        private readonly Border _checkBadgeBg;
        private readonly Border _checkFill;
        private readonly Border _checkStroke;
        private readonly TextBlock _checkTick;

        private readonly StackPanel _topRightStack;
        private readonly StackPanel _chromeTopRightStack;
        private readonly Border _tagPillBorder;
        private readonly StackPanel _tagPillStack;
        private readonly TextBlock _tagPillTb;

        private readonly Border _footerOuter;
        private readonly Border _footerInner;
        private readonly StackPanel _largeFooterStack;
        private readonly TextBlock _fileNameTb;
        private readonly TextBlock _videoSpecTb;
        private readonly TextBlock _shootTimeTb;
        private readonly TextBlock _sizeTb;
        private readonly Border _outerStroke;

        // Lazily instantiated optional overlays (0 allocations until actually needed)
        private Border _focusGlow;
        private Border _verifyPill;
        private TextBlock _verifyPillTb;
        private Border _purePortraitPill;
        private Control _chromePortraitGlyph;
        private Border _specialBadgeBorder;
        private Control _specialBadgeGlyph;
        private Border _cornerBadgeBorder;
        private TextBlock _cornerBadgeTb;

        // Lazily instantiated hover overlays (0 allocations until MouseEnter or SmokeHover)
        private FrameworkElement _normalHoverHost;
        private Button _hoverNxBtn;
        private Border _pureHoverScrim;
        private TextBlock _pureHoverNameTb;
        private TextBlock _pureHoverSummaryTb;

        // Cached state keys to avoid redundant SetResourceReference / layout writes
        private bool _hasLastVisualState;
        private bool _lastSelected;
        private bool _lastFocused;
        private bool _lastError;
        private bool _lastEffectiveHover;
        private string _lastOuterStrokeKey;
        private double _lastOuterStrokeThickness = -1.0;
        private string _lastFooterOuterKey;
        private string _lastFooterInnerKey;
        private string _lastPrimaryFgKey;
        private string _lastSecondaryFgKey;
        private double _lastFooterOpacity = -1.0;
        private bool _lastHasThumb = false;
        private string _lastVerifyKey;

        public ThumbTileCard(bool compact, InspectorItemCallbacks callbacks)
        {
            _compact = compact;
            _callbacks = callbacks;

            Margin = new Thickness(0, 0, 2, 2);
            Background = Brushes.Transparent;
            Cursor = Cursors.Hand;
            ToolTip = "";
            ToolTipService.SetInitialShowDelay(this, 1200);
            ToolTipOpening += OnCardToolTipOpening;

            _innerGrid = new Grid { Margin = new Thickness(compact ? 2.0 : 2.5) };
            _innerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            _innerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Children.Add(_innerGrid);

            // Row 0: Thumbnail viewport
            _thumbHost = new Grid
            {
                Margin = compact ? new Thickness(0.7, 0.7, 0.7, 0) : new Thickness(0.8, 0.8, 0.8, 0)
            };
            Grid.SetRow(_thumbHost, 0);
            _innerGrid.Children.Add(_thumbHost);

            CornerRadius clipRadius = compact ? new CornerRadius(5.3, 5.3, 0, 0) : new CornerRadius(7.2, 7.2, 0, 0);

            // Matte + placeholder
            _matteBorder = new Border { CornerRadius = clipRadius };
            _matteBorder.SetResourceReference(Border.BackgroundProperty, "ThumbMatteBgBrush");

            _placeholderStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            TextBlock phIcon = new TextBlock
            {
                FontFamily = InspectorVisualAssets.IconFont,
                Text = "\uE91B",
                FontSize = compact ? 15.0 : 20.0,
                Opacity = 0.68,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            phIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            _placeholderTagTb = new TextBlock
            {
                FontFamily = InspectorVisualAssets.MonoFont,
                FontWeight = FontWeights.Bold,
                Opacity = 0.86,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, compact ? 1 : 2, 0, 0)
            };
            _placeholderTagTb.SetResourceReference(TextBlock.FontSizeProperty, compact ? "FontSizeMicro" : "FontSizeTiny");
            _placeholderTagTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            _placeholderStack.Children.Add(phIcon);
            _placeholderStack.Children.Add(_placeholderTagTb);
            _matteBorder.Child = _placeholderStack;
            _thumbHost.Children.Add(_matteBorder);

            // Image surface
            _imageBrush = new ImageBrush { Stretch = _imageStretch };
            _imageBorder = new Border
            {
                CornerRadius = clipRadius,
                Background = _imageBrush
            };
            RenderOptions.SetBitmapScalingMode(_imageBorder, BitmapScalingMode.Linear);
            _thumbHost.Children.Add(_imageBorder);

            // Top-left: Check badge (+ lazy Verify pill)
            _topLeftStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(compact ? 4 : 6)
            };
            _checkBadgeBg = new Border
            {
                CornerRadius = new CornerRadius(compact ? 4 : 6),
                Padding = new Thickness(compact ? 2.5 : 3),
                Background = InspectorVisualAssets.CheckBgNormal,
                ToolTip = "勾选 / 取消勾选此文件（Shift+单击区间批量勾选）"
            };
            _checkBadgeBg.MouseLeftButtonDown += OnCheckBadgeMouseLeftButtonDown;

            Grid checkGrid = new Grid { Width = 17, Height = 17 };
            _checkFill = new Border { CornerRadius = new CornerRadius(4), Background = Brushes.Transparent };
            _checkStroke = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = Brushes.Transparent,
                BorderBrush = InspectorVisualAssets.CheckStrokeWhite,
                BorderThickness = new Thickness(compact ? 1.2 : 1.3)
            };
            _checkTick = new TextBlock
            {
                Text = "\uE73E",
                FontFamily = InspectorVisualAssets.IconFont,
                FontSize = compact ? 10.5 : 11.0,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            _checkTick.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
            checkGrid.Children.Add(_checkFill);
            checkGrid.Children.Add(_checkStroke);
            checkGrid.Children.Add(_checkTick);
            _checkBadgeBg.Child = checkGrid;
            _topLeftStack.Children.Add(_checkBadgeBg);
            _thumbHost.Children.Add(_topLeftStack);

            // Top-right: Category tag pill (+ lazy special & portrait glyphs)
            _topRightStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(compact ? 4 : 6)
            };
            _chromeTopRightStack = new StackPanel { Orientation = Orientation.Horizontal };
            _tagPillBorder = new Border
            {
                Background = InspectorVisualAssets.TagPillBg,
                CornerRadius = new CornerRadius(compact ? 3 : 4),
                Padding = compact ? new Thickness(4, 1, 4, 1) : new Thickness(6, 2, 6, 2)
            };
            _tagPillStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            _tagPillTb = new TextBlock
            {
                FontFamily = InspectorVisualAssets.MonoFont,
                FontWeight = FontWeights.SemiBold,
                Foreground = InspectorVisualAssets.PureWhiteFg,
                VerticalAlignment = VerticalAlignment.Center
            };
            _tagPillTb.SetResourceReference(TextBlock.FontSizeProperty, compact ? "FontSizeMicro" : "FontSizeTiny");
            _tagPillStack.Children.Add(_tagPillTb);
            _tagPillBorder.Child = _tagPillStack;
            _chromeTopRightStack.Children.Add(_tagPillBorder);
            _topRightStack.Children.Add(_chromeTopRightStack);
            _thumbHost.Children.Add(_topRightStack);

            // Row 1: Footer
            double inset = compact ? 0.7 : 0.8;
            CornerRadius footerRadius = compact ? new CornerRadius(0, 0, 5.3, 5.3) : new CornerRadius(0, 0, 7.2, 7.2);
            _footerOuter = new Border
            {
                Name = "CardFooterHost",
                Margin = new Thickness(inset, 0, inset, inset),
                CornerRadius = footerRadius,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            Grid.SetRow(_footerOuter, 1);

            _footerInner = new Border
            {
                CornerRadius = footerRadius,
                Padding = compact ? new Thickness(6, 3.5, 6, 4) : new Thickness(7, 4.5, 7, 5),
                VerticalAlignment = VerticalAlignment.Stretch
            };
            _footerOuter.Child = _footerInner;

            if (compact)
            {
                _fileNameTb = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.MonoFont,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _fileNameTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                _footerInner.Child = _fileNameTb;
            }
            else
            {
                _largeFooterStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                Grid row1 = new Grid();
                row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                row1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                _fileNameTb = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.MonoFont,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _fileNameTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeLabel");
                Grid.SetColumn(_fileNameTb, 0);

                _videoSpecTb = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.MonoFont,
                    FontWeight = FontWeights.Normal,
                    Margin = new Thickness(6, 0, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed
                };
                _videoSpecTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                Grid.SetColumn(_videoSpecTb, 1);

                row1.Children.Add(_fileNameTb);
                row1.Children.Add(_videoSpecTb);

                Grid row2 = new Grid { Margin = new Thickness(0, 1.5, 0, 0) };
                _shootTimeTb = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.MonoFont,
                    FontWeight = FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                _shootTimeTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");

                _sizeTb = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.MonoFont,
                    FontWeight = FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                _sizeTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");

                row2.Children.Add(_shootTimeTb);
                row2.Children.Add(_sizeTb);

                _largeFooterStack.Children.Add(row1);
                _largeFooterStack.Children.Add(row2);
                _footerInner.Child = _largeFooterStack;
            }
            _innerGrid.Children.Add(_footerOuter);

            // Outer card stroke spanning thumb + footer
            _outerStroke = new Border
            {
                CornerRadius = new CornerRadius(compact ? 6.0 : 8.0),
                Background = Brushes.Transparent,
                IsHitTestVisible = false
            };
            Grid.SetRow(_outerStroke, 0);
            Grid.SetRowSpan(_outerStroke, 2);
            _innerGrid.Children.Add(_outerStroke);

            ApplyInteractiveVisuals(true);
        }

        public MediaItem BoundItem
        {
            get { return _item; }
        }

        public double FooterDesiredHeight
        {
            get { return _pureImage ? 0.0 : _footerOuter.DesiredSize.Height; }
        }

        public void ApplyDisplayOptions(bool pureImage, Stretch imageStretch, bool coverMode)
        {
            bool pureChanged = (_pureImage != pureImage);
            bool coverChanged = (_coverMode != coverMode);
            _pureImage = pureImage;
            _coverMode = coverMode;
            if (_imageStretch != imageStretch)
            {
                _imageStretch = imageStretch;
                _imageBrush.Stretch = imageStretch;
            }

            if (pureChanged)
            {
                double inset = _compact ? 0.7 : 0.8;
                _thumbHost.Margin = pureImage ? new Thickness(inset) : new Thickness(inset, inset, inset, 0);
                double r = _compact ? 5.3 : 7.2;
                CornerRadius clip = pureImage ? new CornerRadius(r) : new CornerRadius(r, r, 0, 0);
                _matteBorder.CornerRadius = clip;
                _imageBorder.CornerRadius = clip;
                _chromeTopRightStack.Visibility = pureImage ? Visibility.Collapsed : Visibility.Visible;
                _footerOuter.Visibility = pureImage ? Visibility.Collapsed : Visibility.Visible;

                UpdateCornerBadge();
                UpdateHoverVisibility();
            }

            if (pureChanged || coverChanged)
                UpdatePortraitIndicators();
        }

        public void BindItem(MediaItem item)
        {
            if (ReferenceEquals(_item, item))
                return;

            DetachItemEvents();
            _item = item;
            Tag = item;

            if (item == null || ReferenceEquals(item, MediaItem.EmptyPoolSentinel))
            {
                if (_imageBrush.ImageSource != null) _imageBrush.ImageSource = null;
                if (_lastHasThumb)
                {
                    _placeholderStack.Visibility = Visibility.Visible;
                    _lastHasThumb = false;
                }
                return;
            }

            item.PropertyChanged += OnItemPropertyChanged;
            SyncAllFromItem(item);

            if (item.ThumbnailImage == null && !item.ThumbnailAttempted && _callbacks != null && _callbacks.RequestThumbnail != null)
                _callbacks.RequestThumbnail(item);
        }

        public void ReleaseItem()
        {
            DetachItemEvents();
            _item = null;
            Tag = null;
            _isHovered = false;
            _smokeHover = false;
            if (_imageBrush.ImageSource != null)
                _imageBrush.ImageSource = null;
            if (_lastHasThumb)
            {
                _placeholderStack.Visibility = Visibility.Visible;
                _lastHasThumb = false;
            }
            if (_normalHoverHost != null && _normalHoverHost.Visibility != Visibility.Collapsed)
                _normalHoverHost.Visibility = Visibility.Collapsed;
            if (_pureHoverScrim != null && _pureHoverScrim.Visibility != Visibility.Collapsed)
                _pureHoverScrim.Visibility = Visibility.Collapsed;
            if (Visibility != Visibility.Collapsed)
                Visibility = Visibility.Collapsed;
        }

        public void SetSmokeHover(bool hover)
        {
            _smokeHover = hover;
            UpdateHoverVisibility();
            ApplyInteractiveVisuals(false);
        }

        private void DetachItemEvents()
        {
            if (_item != null)
                _item.PropertyChanged -= OnItemPropertyChanged;
        }

        private void SyncAllFromItem(MediaItem item)
        {
            // Thumbnail & placeholder
            ImageSource thumb = item.ThumbnailImage;
            if (!ReferenceEquals(_imageBrush.ImageSource, thumb))
                _imageBrush.ImageSource = thumb;
            bool hasThumb = (thumb != null);
            if (hasThumb != _lastHasThumb)
            {
                _lastHasThumb = hasThumb;
                _placeholderStack.Visibility = hasThumb ? Visibility.Collapsed : Visibility.Visible;
            }

            // Text fields (delta-checked to avoid redundant glyph shaping)
            string tag = item.DisplayCategoryTag ?? "";
            if (!hasThumb && !string.Equals(_placeholderTagTb.Text, tag, StringComparison.Ordinal))
                _placeholderTagTb.Text = tag;
            if (!string.Equals(_tagPillTb.Text, tag, StringComparison.Ordinal))
                _tagPillTb.Text = tag;

            string fn = item.FileName ?? "";
            if (!string.Equals(_fileNameTb.Text, fn, StringComparison.Ordinal))
                _fileNameTb.Text = fn;

            if (!_compact)
            {
                string st = item.ShootTimeShort ?? "";
                if (!string.Equals(_shootTimeTb.Text, st, StringComparison.Ordinal))
                    _shootTimeTb.Text = st;
                string sz = item.FormattedSize ?? "";
                if (!string.Equals(_sizeTb.Text, sz, StringComparison.Ordinal))
                    _sizeTb.Text = sz;
                bool hasSpec = item.HasVideoSpecShort;
                if (hasSpec)
                {
                    string spec = item.VideoSpecShort ?? "";
                    if (!string.Equals(_videoSpecTb.Text, spec, StringComparison.Ordinal))
                        _videoSpecTb.Text = spec;
                    if (_videoSpecTb.Visibility != Visibility.Visible)
                        _videoSpecTb.Visibility = Visibility.Visible;
                }
                else if (_videoSpecTb.Visibility != Visibility.Collapsed)
                {
                    _videoSpecTb.Visibility = Visibility.Collapsed;
                }
            }

            UpdateVerifyPill();
            UpdateSpecialBadge();
            UpdatePortraitIndicators();
            UpdateCornerBadge();
            ApplyInteractiveVisuals(false);

            if (_isHovered || _smokeHover)
                UpdateHoverOverlayContent();
        }

        private void OnItemPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            MediaItem src = sender as MediaItem;
            if (src == null) return;
            string p = e != null ? e.PropertyName : null;

            // SafeCopier and other background workers mutate MediaItem properties (e.g. StatusBadge,
            // HasCopyError) off the UI thread. Marshal via BeginInvoke so WPF DependencyObject access
            // never throws cross-thread InvalidOperationException or blocks the worker thread.
            if (!Dispatcher.CheckAccess())
            {
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                    return;
                try
                {
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.DataBind, new Action(delegate
                    {
                        if (ReferenceEquals(_item, src))
                            ApplyItemPropertyChanged(src, p);
                    }));
                }
                catch { }
                return;
            }

            if (!ReferenceEquals(_item, src)) return;
            ApplyItemPropertyChanged(src, p);
        }

        private void ApplyItemPropertyChanged(MediaItem item, string p)
        {
            if (item == null) return;

            if (string.IsNullOrEmpty(p))
            {
                SyncAllFromItem(item);
                return;
            }

            if (p == "ThumbnailImage" || p == "HasThumbnail")
            {
                ImageSource thumb = item.ThumbnailImage;
                if (!ReferenceEquals(_imageBrush.ImageSource, thumb))
                    _imageBrush.ImageSource = thumb;
                bool hasThumb = (thumb != null);
                if (hasThumb != _lastHasThumb)
                {
                    _lastHasThumb = hasThumb;
                    _placeholderStack.Visibility = hasThumb ? Visibility.Collapsed : Visibility.Visible;
                    if (!hasThumb)
                        _placeholderTagTb.Text = item.DisplayCategoryTag ?? "";
                }
            }
            else if (p == "IsSelected" || p == "IsKeyboardFocused" || p == "HasCopyError")
            {
                ApplyInteractiveVisuals(false);
            }
            else if (p == "HasTargetVerifyState" || p == "TargetVerifyStateKey" || p == "TargetVerifyBadgeText" || p == "TargetVerifyToolTip")
            {
                UpdateVerifyPill();
            }
            else if (p == "IsPortrait")
            {
                UpdatePortraitIndicators();
            }
            else if (p == "ThumbCornerBadge" || p == "HasThumbCornerBadge" || p == "StatusBadge")
            {
                UpdateCornerBadge();
            }
            else if (p == "VideoSpecShort" || p == "HasVideoSpecShort")
            {
                if (!_compact)
                {
                    if (item.HasVideoSpecShort)
                    {
                        _videoSpecTb.Text = item.VideoSpecShort ?? "";
                        _videoSpecTb.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        _videoSpecTb.Visibility = Visibility.Collapsed;
                    }
                }
            }
            else if (p == "HasSpecialTag" || p == "IsPixelShift" || p == "IsFocusShift" || p == "IsProxyClip" || p == "IsNonNikon")
            {
                UpdateSpecialBadge();
                if (_isHovered || _smokeHover) UpdateHoverOverlayContent();
            }
            else if (p == "FileName")
            {
                _fileNameTb.Text = item.FileName ?? "";
                if (_isHovered || _smokeHover) UpdateHoverOverlayContent();
            }
            else if (p == "DisplayCategoryTag")
            {
                string tag = item.DisplayCategoryTag ?? "";
                _tagPillTb.Text = tag;
                if (!_lastHasThumb) _placeholderTagTb.Text = tag;
            }
        }

        private void ApplyInteractiveVisuals(bool force)
        {
            MediaItem item = _item;
            bool sel = item != null && item.IsSelected;
            bool foc = item != null && item.IsKeyboardFocused;
            bool err = item != null && item.HasCopyError;
            bool hov = _isHovered || _smokeHover;

            if (!force && _hasLastVisualState
                && sel == _lastSelected && foc == _lastFocused && err == _lastError && hov == _lastEffectiveHover)
            {
                return;
            }

            bool selOrHovChanged = force || !_hasLastVisualState || (sel != _lastSelected) || (hov != _lastEffectiveHover);
            bool selChanged = force || !_hasLastVisualState || (sel != _lastSelected);
            bool focChanged = force || !_hasLastVisualState || (foc != _lastFocused);

            _hasLastVisualState = true;
            _lastSelected = sel;
            _lastFocused = foc;
            _lastError = err;
            _lastEffectiveHover = hov;

            // Lazy Focus Glow
            if (focChanged)
            {
                if (foc)
                {
                    if (_focusGlow == null)
                    {
                        _focusGlow = new Border
                        {
                            IsHitTestVisible = false,
                            CornerRadius = new CornerRadius(_compact ? 7.2 : 9.5),
                            BorderThickness = new Thickness(_compact ? 3.6 : 4.2),
                            Opacity = 0.34,
                            Background = Brushes.Transparent
                        };
                        _focusGlow.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
                        Children.Insert(0, _focusGlow);
                    }
                    _focusGlow.Visibility = Visibility.Visible;
                }
                else if (_focusGlow != null)
                {
                    _focusGlow.Visibility = Visibility.Collapsed;
                }
            }

            // Check badge
            if (selOrHovChanged)
                _checkBadgeBg.Background = (sel || hov) ? InspectorVisualAssets.CheckBgActive : InspectorVisualAssets.CheckBgNormal;

            if (selChanged)
            {
                if (sel)
                    _checkFill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                else
                    _checkFill.Background = Brushes.Transparent;
                _checkStroke.Visibility = sel ? Visibility.Collapsed : Visibility.Visible;
                _checkTick.Visibility = sel ? Visibility.Visible : Visibility.Collapsed;
            }

            // Outer Stroke (priority: HasCopyError > Selected+Focused > Focused > Selected > Unselected Hover > Default)
            string strokeKey;
            double strokeThick;
            if (err)
            {
                strokeKey = "ErrorFgBrush";
                strokeThick = _compact ? 1.8 : 2.0;
            }
            else if (sel && foc)
            {
                strokeKey = "AccentBrush";
                strokeThick = _compact ? 2.0 : 2.2;
            }
            else if (foc)
            {
                strokeKey = "BorderStrongBrush";
                strokeThick = _compact ? 1.8 : 2.0;
            }
            else if (sel)
            {
                strokeKey = "AccentBrush";
                strokeThick = _compact ? 1.5 : 1.7;
            }
            else if (hov)
            {
                strokeKey = "BorderStrongBrush";
                strokeThick = _compact ? 1.2 : 1.3;
            }
            else
            {
                strokeKey = "BorderHairlineBrush";
                strokeThick = 1.0;
            }

            if (_lastOuterStrokeKey != strokeKey)
            {
                _lastOuterStrokeKey = strokeKey;
                _outerStroke.SetResourceReference(Border.BorderBrushProperty, strokeKey);
            }
            if (Math.Abs(_lastOuterStrokeThickness - strokeThick) > 0.01)
            {
                _lastOuterStrokeThickness = strokeThick;
                _outerStroke.BorderThickness = new Thickness(strokeThick);
            }

            // Footer outer/inner background
            string footerOuterKey = (sel && foc) ? "AccentBrush" : "CardBgBrush";
            if (_lastFooterOuterKey != footerOuterKey)
            {
                _lastFooterOuterKey = footerOuterKey;
                _footerOuter.SetResourceReference(Border.BackgroundProperty, footerOuterKey);
            }

            string footerInnerKey = (sel && foc) ? null : (foc ? "InfoBgBrush" : (sel ? "CardBgBrush" : "SurfaceLayerBrush"));
            if (_lastFooterInnerKey != footerInnerKey || force)
            {
                _lastFooterInnerKey = footerInnerKey;
                if (footerInnerKey == null)
                    _footerInner.Background = Brushes.Transparent;
                else
                    _footerInner.SetResourceReference(Border.BackgroundProperty, footerInnerKey);
            }

            // Footer text opacity & foregrounds
            double footerOp = (sel || foc || err || hov) ? 1.0 : 0.84;
            if (Math.Abs(_lastFooterOpacity - footerOp) > 0.01)
            {
                _lastFooterOpacity = footerOp;
                if (_compact)
                    _fileNameTb.Opacity = footerOp;
                else
                    _largeFooterStack.Opacity = footerOp;
            }

            string primaryKey = (sel && foc) ? "AccentTextBrush" : (foc ? "InfoFgBrush" : "TextPrimaryBrush");
            if (_lastPrimaryFgKey != primaryKey)
            {
                _lastPrimaryFgKey = primaryKey;
                _fileNameTb.SetResourceReference(TextBlock.ForegroundProperty, primaryKey);
            }

            if (!_compact)
            {
                string secKey = (sel && foc) ? "AccentTextBrush" : (foc ? "InfoFgBrush" : "TextSecondaryBrush");
                if (_lastSecondaryFgKey != secKey)
                {
                    _lastSecondaryFgKey = secKey;
                    _videoSpecTb.SetResourceReference(TextBlock.ForegroundProperty, secKey);
                    _shootTimeTb.SetResourceReference(TextBlock.ForegroundProperty, secKey);
                    _sizeTb.SetResourceReference(TextBlock.ForegroundProperty, secKey);
                    double secOp = (sel && foc) ? 0.90 : (foc ? 0.86 : 0.96);
                    _videoSpecTb.Opacity = secOp;
                    _shootTimeTb.Opacity = secOp;
                    _sizeTb.Opacity = secOp;
                }
            }
        }

        private void UpdateVerifyPill()
        {
            MediaItem item = _item;
            bool show = item != null && item.HasTargetVerifyState;
            if (!show)
            {
                if (_verifyPill != null && _verifyPill.Visibility != Visibility.Collapsed)
                    _verifyPill.Visibility = Visibility.Collapsed;
                return;
            }

            if (_verifyPill == null)
            {
                _verifyPill = new Border
                {
                    CornerRadius = new CornerRadius(_compact ? 3.5 : 4.0),
                    Padding = _compact ? new Thickness(4, 1, 4, 1) : new Thickness(5, 2, 5, 2),
                    Margin = new Thickness(_compact ? 3 : 4, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                _verifyPillTb = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.AppFont,
                    FontWeight = FontWeights.Normal,
                    Foreground = InspectorVisualAssets.WhiteBrush
                };
                _verifyPillTb.SetResourceReference(TextBlock.FontSizeProperty, _compact ? "FontSizeMicro" : "FontSizeTiny");
                _verifyPill.Child = _verifyPillTb;
                _topLeftStack.Children.Add(_verifyPill);
            }

            string key = item.TargetVerifyStateKey ?? "";
            if (_lastVerifyKey != key)
            {
                _lastVerifyKey = key;
                if (key == "matched") _verifyPill.Background = InspectorVisualAssets.VerifyMatchedBg;
                else if (key == "conflict") _verifyPill.Background = InspectorVisualAssets.VerifyConflictBg;
                else _verifyPill.Background = InspectorVisualAssets.VerifyMissingBg;
            }

            string text = item.TargetVerifyBadgeText ?? "";
            if (!string.Equals(_verifyPillTb.Text, text, StringComparison.Ordinal))
                _verifyPillTb.Text = text;
            _verifyPill.ToolTip = item.TargetVerifyToolTip;
            if (_verifyPill.Visibility != Visibility.Visible)
                _verifyPill.Visibility = Visibility.Visible;
        }

        private void UpdateSpecialBadge()
        {
            MediaItem item = _item;
            bool show = item != null && item.HasSpecialTag;
            if (!show)
            {
                if (_specialBadgeBorder != null && _specialBadgeBorder.Visibility != Visibility.Collapsed)
                    _specialBadgeBorder.Visibility = Visibility.Collapsed;
                return;
            }

            if (_specialBadgeBorder == null)
            {
                _specialBadgeBorder = new Border
                {
                    Background = InspectorVisualAssets.SpecialPillBg,
                    CornerRadius = new CornerRadius(_compact ? 3 : 4),
                    Padding = _compact ? new Thickness(3.5, 1.5, 3.5, 1.5) : new Thickness(5, 2, 5, 2),
                    Margin = new Thickness(0, 0, _compact ? 3 : 4, 0)
                };
                _specialBadgeGlyph = new Control
                {
                    Height = _compact ? 9.5 : 11.5,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _specialBadgeBorder.Child = _specialBadgeGlyph;
                _chromeTopRightStack.Children.Insert(0, _specialBadgeBorder);
            }

            ControlTemplate tpl = InspectorVisualAssets.GetSpecialGlyphTemplate(item);
            if (!ReferenceEquals(_specialBadgeGlyph.Template, tpl))
                _specialBadgeGlyph.Template = tpl;
            SolidColorBrush fg = item.IsNonNikon ? InspectorVisualAssets.NonNikonSilverFg : InspectorVisualAssets.NikonYellowFg;
            if (!ReferenceEquals(_specialBadgeGlyph.Foreground, fg))
                _specialBadgeGlyph.Foreground = fg;
            _specialBadgeBorder.ToolTip = item.SpecialBadgeToolTip;
            if (_specialBadgeBorder.Visibility != Visibility.Visible)
                _specialBadgeBorder.Visibility = Visibility.Visible;
        }

        private void UpdatePortraitIndicators()
        {
            MediaItem item = _item;
            bool showPortrait = item != null && _coverMode && item.IsPortrait;

            if (_pureImage)
            {
                if (_chromePortraitGlyph != null && _chromePortraitGlyph.Visibility != Visibility.Collapsed)
                    _chromePortraitGlyph.Visibility = Visibility.Collapsed;

                if (showPortrait)
                {
                    if (_purePortraitPill == null)
                    {
                        _purePortraitPill = new Border
                        {
                            Background = InspectorVisualAssets.TagPillBg,
                            CornerRadius = new CornerRadius(_compact ? 3 : 4),
                            Padding = _compact ? new Thickness(4, 2, 4, 2) : new Thickness(5, 2.5, 5, 2.5),
                            ToolTip = _compact
                                ? "竖屏素材（铺满裁切预览中）"
                                : "竖屏素材（当前为铺满裁切预览，双击或切换完整构图可查看完整竖屏画幅）"
                        };
                        Control g = new Control
                        {
                            Template = InspectorVisualAssets.PortraitGlyphTemplate,
                            Width = _compact ? 7.0 : 8.5,
                            Height = _compact ? 9.5 : 11.5,
                            VerticalAlignment = VerticalAlignment.Center,
                            HorizontalAlignment = HorizontalAlignment.Center
                        };
                        _purePortraitPill.Child = g;
                        _topRightStack.Children.Insert(0, _purePortraitPill);
                    }
                    if (_purePortraitPill.Visibility != Visibility.Visible)
                        _purePortraitPill.Visibility = Visibility.Visible;
                }
                else if (_purePortraitPill != null && _purePortraitPill.Visibility != Visibility.Collapsed)
                {
                    _purePortraitPill.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                if (_purePortraitPill != null && _purePortraitPill.Visibility != Visibility.Collapsed)
                    _purePortraitPill.Visibility = Visibility.Collapsed;

                if (showPortrait)
                {
                    if (_chromePortraitGlyph == null)
                    {
                        _chromePortraitGlyph = new Control
                        {
                            Template = InspectorVisualAssets.PortraitGlyphTemplate,
                            Width = _compact ? 6.5 : 8.0,
                            Height = _compact ? 9.0 : 11.0,
                            Margin = new Thickness(0, 0, _compact ? 3.0 : 4.5, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            ToolTip = _compact
                                ? "竖屏素材（铺满裁切预览中）"
                                : "竖屏素材（当前为铺满裁切预览，双击或切换完整构图可查看完整竖屏画幅）"
                        };
                        _tagPillStack.Children.Insert(0, _chromePortraitGlyph);
                    }
                    if (_chromePortraitGlyph.Visibility != Visibility.Visible)
                        _chromePortraitGlyph.Visibility = Visibility.Visible;
                }
                else if (_chromePortraitGlyph != null && _chromePortraitGlyph.Visibility != Visibility.Collapsed)
                {
                    _chromePortraitGlyph.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void UpdateCornerBadge()
        {
            MediaItem item = _item;
            bool show = !_pureImage && item != null && item.HasThumbCornerBadge;
            if (!show)
            {
                if (_cornerBadgeBorder != null && _cornerBadgeBorder.Visibility != Visibility.Collapsed)
                    _cornerBadgeBorder.Visibility = Visibility.Collapsed;
                return;
            }

            if (_cornerBadgeBorder == null)
            {
                _cornerBadgeBorder = new Border
                {
                    Background = InspectorVisualAssets.CornerBadgeBg,
                    CornerRadius = new CornerRadius(_compact ? 3 : 4),
                    Padding = _compact ? new Thickness(4, 1, 4, 1) : new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(_compact ? 4 : 6),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom
                };
                _cornerBadgeTb = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.MonoFont,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = InspectorVisualAssets.CornerBadgeFg
                };
                _cornerBadgeTb.SetResourceReference(TextBlock.FontSizeProperty, _compact ? "FontSizeMicro" : "FontSizeTiny");
                _cornerBadgeBorder.Child = _cornerBadgeTb;
                _thumbHost.Children.Add(_cornerBadgeBorder);
            }

            string text = item.ThumbCornerBadge ?? "";
            if (!string.Equals(_cornerBadgeTb.Text, text, StringComparison.Ordinal))
                _cornerBadgeTb.Text = text;
            if (_cornerBadgeBorder.Visibility != Visibility.Visible)
                _cornerBadgeBorder.Visibility = Visibility.Visible;
        }

        private void EnsureNormalHoverHost()
        {
            if (_normalHoverHost != null) return;
            Style btnStyle = InspectorVisualAssets.FluentButtonStyle;

            if (_compact)
            {
                Button reveal = new Button
                {
                    Width = 22,
                    Height = 22,
                    Padding = new Thickness(0),
                    Focusable = false,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(4),
                    Style = btnStyle,
                    ToolTip = "定位文件路径",
                    Content = new TextBlock
                    {
                        FontFamily = InspectorVisualAssets.IconFont,
                        Text = "\uE8DA",
                        FontSize = 11.0,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                reveal.Click += OnRevealButtonClick;
                _normalHoverHost = reveal;
            }
            else
            {
                StackPanel sp = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(6)
                };

                _hoverNxBtn = new Button
                {
                    Width = 26,
                    Height = 26,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 0, 4, 0),
                    Focusable = false,
                    Style = btnStyle,
                    Visibility = Visibility.Collapsed,
                    ToolTip = "在 Nikon NX Studio 中打开此像素变化照片",
                    Content = new Border
                    {
                        Width = 16,
                        Height = 16,
                        CornerRadius = new CornerRadius(3),
                        Background = InspectorVisualAssets.NxIconDarkBg,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Child = new Control
                        {
                            Template = InspectorVisualAssets.NxSquareIconTemplate,
                            Margin = new Thickness(2)
                        }
                    }
                };
                _hoverNxBtn.Click += OnNxStudioButtonClick;
                sp.Children.Add(_hoverNxBtn);

                Button reveal = new Button
                {
                    Width = 26,
                    Height = 26,
                    Padding = new Thickness(0),
                    Focusable = false,
                    Style = btnStyle,
                    ToolTip = "定位文件路径",
                    Content = new TextBlock
                    {
                        FontFamily = InspectorVisualAssets.IconFont,
                        Text = "\uE8DA",
                        FontSize = 12.5,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                reveal.Click += OnRevealButtonClick;
                sp.Children.Add(reveal);
                _normalHoverHost = sp;
            }
            _thumbHost.Children.Add(_normalHoverHost);
        }

        private void EnsurePureHoverScrim()
        {
            if (_pureHoverScrim != null) return;
            Style btnStyle = InspectorVisualAssets.FluentButtonStyle;

            _pureHoverScrim = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = _compact ? new CornerRadius(0, 0, 5.3, 5.3) : new CornerRadius(0, 0, 7.2, 7.2),
                Padding = _compact ? new Thickness(5, 10, 4, 4) : new Thickness(8, 14, 6, 6),
                Background = InspectorVisualAssets.PureImageScrimBrush
            };

            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            if (_compact)
            {
                _pureHoverNameTb = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.MonoFont,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = InspectorVisualAssets.PureWhiteFg,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                _pureHoverNameTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                Grid.SetColumn(_pureHoverNameTb, 0);
                g.Children.Add(_pureHoverNameTb);
            }
            else
            {
                StackPanel sp = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 6, 0) };
                _pureHoverNameTb = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.MonoFont,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = InspectorVisualAssets.PureWhiteFg,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                _pureHoverNameTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                _pureHoverSummaryTb = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.MonoFont,
                    FontWeight = FontWeights.Normal,
                    Foreground = InspectorVisualAssets.PureSubFg,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 1, 0, 0)
                };
                _pureHoverSummaryTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                sp.Children.Add(_pureHoverNameTb);
                sp.Children.Add(_pureHoverSummaryTb);
                Grid.SetColumn(sp, 0);
                g.Children.Add(sp);
            }

            Button reveal = new Button
            {
                Width = _compact ? 22 : 24,
                Height = _compact ? 22 : 24,
                Padding = new Thickness(0),
                Focusable = false,
                Background = InspectorVisualAssets.HoverBtnBg,
                BorderBrush = InspectorVisualAssets.HoverBtnBorder,
                Foreground = InspectorVisualAssets.PureWhiteFg,
                Style = btnStyle,
                VerticalAlignment = VerticalAlignment.Bottom,
                ToolTip = "定位文件路径",
                Content = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.IconFont,
                    Text = "\uE8DA",
                    FontSize = _compact ? 10.5 : 11.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            reveal.Click += OnRevealButtonClick;
            Grid.SetColumn(reveal, 1);
            g.Children.Add(reveal);

            _pureHoverScrim.Child = g;
            _thumbHost.Children.Add(_pureHoverScrim);
        }

        private void UpdateHoverVisibility()
        {
            bool hov = (_isHovered || _smokeHover) && _item != null;
            if (!hov)
            {
                if (_normalHoverHost != null && _normalHoverHost.Visibility != Visibility.Collapsed)
                    _normalHoverHost.Visibility = Visibility.Collapsed;
                if (_pureHoverScrim != null && _pureHoverScrim.Visibility != Visibility.Collapsed)
                    _pureHoverScrim.Visibility = Visibility.Collapsed;
                return;
            }

            if (_pureImage)
            {
                if (_normalHoverHost != null && _normalHoverHost.Visibility != Visibility.Collapsed)
                    _normalHoverHost.Visibility = Visibility.Collapsed;
                EnsurePureHoverScrim();
                UpdateHoverOverlayContent();
                _pureHoverScrim.Visibility = Visibility.Visible;
            }
            else
            {
                if (_pureHoverScrim != null && _pureHoverScrim.Visibility != Visibility.Collapsed)
                    _pureHoverScrim.Visibility = Visibility.Collapsed;
                EnsureNormalHoverHost();
                UpdateHoverOverlayContent();
                _normalHoverHost.Visibility = Visibility.Visible;
            }
        }

        private void UpdateHoverOverlayContent()
        {
            MediaItem item = _item;
            if (item == null) return;

            if (_pureImage && _pureHoverScrim != null)
            {
                if (_pureHoverNameTb != null)
                    _pureHoverNameTb.Text = item.FileName ?? "";
                if (_pureHoverSummaryTb != null)
                    _pureHoverSummaryTb.Text = item.PureImageHoverSummary ?? "";
            }
            else if (!_pureImage && _hoverNxBtn != null)
            {
                bool showNx = item.IsPixelShift && _callbacks != null && _callbacks.IsNxStudioConfigured != null && _callbacks.IsNxStudioConfigured();
                _hoverNxBtn.Visibility = showNx ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            if (!_isHovered)
            {
                _isHovered = true;
                UpdateHoverVisibility();
                ApplyInteractiveVisuals(false);
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_isHovered)
            {
                _isHovered = false;
                UpdateHoverVisibility();
                ApplyInteractiveVisuals(false);
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (e.Handled || _item == null) return;
            if (_callbacks != null && _callbacks.CardLeftDown != null)
                _callbacks.CardLeftDown(_item, e);
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonUp(e);
            if (e.Handled || _item == null) return;
            if (_callbacks != null && _callbacks.CardRightUp != null)
                _callbacks.CardRightUp(_item, e);
        }

        private void OnCheckBadgeMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_item == null) return;
            if (_callbacks != null && _callbacks.CheckBadgeLeftDown != null)
                _callbacks.CheckBadgeLeftDown(_item, e);
        }

        private void OnRevealButtonClick(object sender, RoutedEventArgs e)
        {
            if (_item != null && _callbacks != null && _callbacks.RevealInExplorer != null)
                _callbacks.RevealInExplorer(_item);
            e.Handled = true;
        }

        private void OnNxStudioButtonClick(object sender, RoutedEventArgs e)
        {
            if (_item != null && _callbacks != null && _callbacks.OpenInNxStudio != null)
                _callbacks.OpenInNxStudio(_item);
            e.Handled = true;
        }

        private void OnCardToolTipOpening(object sender, ToolTipEventArgs e)
        {
            if (_item != null)
                ToolTip = _item.ThumbnailToolTip;
        }
    }
}
