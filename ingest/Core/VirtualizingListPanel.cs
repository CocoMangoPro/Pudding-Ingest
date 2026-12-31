using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PuddingIngest.Core
{
    /// <summary>
    /// High-performance zero-binding direct-C# inspector list row matching the exact 9-column Fluent layout.
    /// Reused persistently inside VirtualizingListPanel across category switches with zero container teardown.
    /// </summary>
    public sealed class InspectorListRow : Border
    {
        private readonly InspectorItemCallbacks _callbacks;
        private MediaItem _item;
        private bool _isHovered;
        private bool _coverMode;
        private Stretch _imageStretch = Stretch.Uniform;
        private bool _isSyncingCheck;

        private readonly ColumnDefinition[] _cols = new ColumnDefinition[9];
        private readonly CheckBox _selectCheck;
        private readonly Border _thumbBorder;
        private readonly TextBlock _thumbPlaceholderTb;
        private readonly ImageBrush _thumbBrush;
        private Border _thumbPortraitBadge;

        private readonly TextBlock _nameTb;
        private readonly StackPanel _tagStack;
        private readonly TextBlock _tagTextTb;
        private Border _specialBadgeBorder;
        private Control _specialBadgeGlyph;

        private readonly TextBlock _flagTb;
        private readonly TextBlock _exifTb;
        private readonly TextBlock _timeTb;
        private readonly TextBlock _sizeTb;

        private readonly Grid _targetGrid;
        private Border _verifyBadgeBorder;
        private TextBlock _verifyBadgeTb;
        private readonly TextBlock _sourcePreviewTb;

        private bool _lastFocused;
        private bool _lastHasThumb;
        private bool _lastHasError;
        private string _lastBgKey;
        private string _lastVerifyKey;

        public InspectorListRow(InspectorItemCallbacks callbacks)
        {
            _callbacks = callbacks;

            Height = 48.0;
            CornerRadius = new CornerRadius(6.0);
            Padding = new Thickness(0.0, 2.0, 0.0, 2.0);
            Background = Brushes.Transparent;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            ToolTip = "";
            ToolTipService.SetInitialShowDelay(this, 850);
            ToolTipOpening += OnRowToolTipOpening;

            Grid root = new Grid { VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 9; i++)
            {
                ColumnDefinition cd = new ColumnDefinition { Width = new GridLength(60.0) };
                _cols[i] = cd;
                root.ColumnDefinitions.Add(cd);
            }
            Child = root;

            // Col 0: Select CheckBox
            _selectCheck = new CheckBox
            {
                Style = InspectorVisualAssets.FluentCheckBoxStyle,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Focusable = false
            };
            _selectCheck.PreviewMouseLeftButtonDown += OnCheckPreviewMouseLeftButtonDown;
            _selectCheck.Click += OnCheckClick;
            Grid.SetColumn(_selectCheck, 0);
            root.Children.Add(_selectCheck);

            // Col 1: 60x40 Thumbnail
            _thumbBorder = new Border
            {
                Width = 60,
                Height = 40,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                UseLayoutRounding = true,
                SnapsToDevicePixels = true,
                Cursor = Cursors.Hand,
                ToolTip = ""
            };
            ToolTipService.SetInitialShowDelay(_thumbBorder, 1200);
            _thumbBorder.SetResourceReference(Border.BorderBrushProperty, "BorderHairlineBrush");
            _thumbBorder.SetResourceReference(Border.BackgroundProperty, "ThumbMatteBgBrush");
            _thumbBorder.ToolTipOpening += OnThumbToolTipOpening;
            _thumbBorder.MouseLeftButtonDown += OnThumbMouseLeftButtonDown;

            Grid thumbInner = new Grid();
            _thumbPlaceholderTb = new TextBlock
            {
                FontFamily = InspectorVisualAssets.MonoFont,
                FontWeight = FontWeights.Bold,
                Opacity = 0.86,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _thumbPlaceholderTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeMicro");
            _thumbPlaceholderTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            thumbInner.Children.Add(_thumbPlaceholderTb);

            _thumbBrush = new ImageBrush { Stretch = _imageStretch };
            Border thumbImgBorder = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = _thumbBrush
            };
            RenderOptions.SetBitmapScalingMode(thumbImgBorder, BitmapScalingMode.Linear);
            thumbInner.Children.Add(thumbImgBorder);
            _thumbBorder.Child = thumbInner;
            Grid.SetColumn(_thumbBorder, 1);
            root.Children.Add(_thumbBorder);

            // Col 2: FileName
            _nameTb = new TextBlock
            {
                FontFamily = InspectorVisualAssets.MonoFont,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            _nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            _nameTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeBody");
            Grid.SetColumn(_nameTb, 2);
            root.Children.Add(_nameTb);

            // Col 3: Category Tag + lazy Special Media badge
            _tagStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 4, 0)
            };
            Border tagPill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(5, 2, 5, 2),
                MinWidth = 34,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            tagPill.SetResourceReference(Border.BackgroundProperty, "InfoBgBrush");
            _tagTextTb = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _tagTextTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            _tagTextTb.SetResourceReference(TextBlock.ForegroundProperty, "InfoFgBrush");
            tagPill.Child = _tagTextTb;
            _tagStack.Children.Add(tagPill);
            Grid.SetColumn(_tagStack, 3);
            root.Children.Add(_tagStack);

            // Col 4: Star / Lock Flag
            _flagTb = new TextBlock
            {
                FontFamily = InspectorVisualAssets.AppFont,
                FontWeight = FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            _flagTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            _flagTb.SetResourceReference(TextBlock.ForegroundProperty, "StarBadgeFgBrush");
            Grid.SetColumn(_flagTb, 4);
            root.Children.Add(_flagTb);

            // Col 5: EXIF / MediaSpec
            _exifTb = new TextBlock
            {
                FontFamily = InspectorVisualAssets.AppFont,
                FontWeight = FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            _exifTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            _exifTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetColumn(_exifTb, 5);
            root.Children.Add(_exifTb);

            // Col 6: ShootTime (compact MM-dd HH:mm display; full yyyy-MM-dd HH:mm:ss on hover)
            _timeTb = new TextBlock
            {
                FontFamily = InspectorVisualAssets.AppFont,
                FontWeight = FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent,
                Margin = new Thickness(6, 0, 6, 0),
                ToolTip = ""
            };
            ToolTipService.SetInitialShowDelay(_timeTb, 450);
            _timeTb.ToolTipOpening += OnTimeToolTipOpening;
            _timeTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            _timeTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetColumn(_timeTb, 6);
            root.Children.Add(_timeTb);

            // Col 7: FormattedSize
            _sizeTb = new TextBlock
            {
                FontFamily = InspectorVisualAssets.AppFont,
                FontWeight = FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            _sizeTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            _sizeTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetColumn(_sizeTb, 7);
            root.Children.Add(_sizeTb);

            // Col 8: Verify pill + Source/Error preview + Locate button
            _targetGrid = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 4, 0)
            };
            _targetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _targetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            _targetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _sourcePreviewTb = new TextBlock
            {
                FontFamily = InspectorVisualAssets.AppFont,
                FontWeight = FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _sourcePreviewTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            _sourcePreviewTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetColumn(_sourcePreviewTb, 1);
            _targetGrid.Children.Add(_sourcePreviewTb);

            Button revealBtn = new Button
            {
                Width = 26,
                Height = 26,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Focusable = false,
                Style = InspectorVisualAssets.FluentButtonStyle,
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
            revealBtn.Click += OnRevealClick;
            Grid.SetColumn(revealBtn, 2);
            _targetGrid.Children.Add(revealBtn);

            Grid.SetColumn(_targetGrid, 8);
            root.Children.Add(_targetGrid);
        }

        public MediaItem BoundItem
        {
            get { return _item; }
        }

        public void ApplyColumnWidths(ListColumnWidths cols)
        {
            if (cols == null) return;
            _cols[0].Width = new GridLength(cols.Select);
            _cols[1].Width = new GridLength(cols.Thumb);
            _cols[2].Width = new GridLength(cols.Name);
            _cols[3].Width = new GridLength(cols.Tag);
            _cols[4].Width = new GridLength(cols.Flag);
            _cols[5].Width = new GridLength(cols.Exif);
            _cols[6].Width = new GridLength(cols.Time);
            _cols[7].Width = new GridLength(cols.Size);
            _cols[8].Width = new GridLength(cols.Target);
        }

        public void ApplyDisplayOptions(Stretch imageStretch, bool coverMode)
        {
            bool coverChanged = (_coverMode != coverMode);
            _coverMode = coverMode;
            if (_imageStretch != imageStretch)
            {
                _imageStretch = imageStretch;
                _thumbBrush.Stretch = imageStretch;
            }
            if (coverChanged)
                UpdatePortraitBadge();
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
                if (_thumbBrush.ImageSource != null) _thumbBrush.ImageSource = null;
                if (_lastHasThumb)
                {
                    _thumbPlaceholderTb.Visibility = Visibility.Visible;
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
            if (_thumbBrush.ImageSource != null)
                _thumbBrush.ImageSource = null;
            if (_lastHasThumb)
            {
                _thumbPlaceholderTb.Visibility = Visibility.Visible;
                _lastHasThumb = false;
            }
            UpdateRowBackground(true);
            if (Visibility != Visibility.Collapsed)
                Visibility = Visibility.Collapsed;
        }

        private void DetachItemEvents()
        {
            if (_item != null)
                _item.PropertyChanged -= OnItemPropertyChanged;
        }

        private void SyncAllFromItem(MediaItem item)
        {
            _isSyncingCheck = true;
            try
            {
                if (_selectCheck.IsChecked != item.IsSelected)
                    _selectCheck.IsChecked = item.IsSelected;
            }
            finally
            {
                _isSyncingCheck = false;
            }

            ImageSource thumb = item.ThumbnailImage;
            if (!ReferenceEquals(_thumbBrush.ImageSource, thumb))
                _thumbBrush.ImageSource = thumb;
            bool hasThumb = (thumb != null);
            if (hasThumb != _lastHasThumb)
            {
                _lastHasThumb = hasThumb;
                _thumbPlaceholderTb.Visibility = hasThumb ? Visibility.Collapsed : Visibility.Visible;
            }
            if (!hasThumb)
            {
                string cTag = item.DisplayCategoryTag ?? "";
                if (!string.Equals(_thumbPlaceholderTb.Text, cTag, StringComparison.Ordinal))
                    _thumbPlaceholderTb.Text = cTag;
            }

            SetTextIfChanged(_nameTb, item.FileName ?? "");
            string pillText = item.HasSpecialTag ? (item.DisplayCategoryTag ?? "") : (item.BadgeSummary ?? "");
            SetTextIfChanged(_tagTextTb, pillText);
            SetTextIfChanged(_flagTb, item.RatingLockBadge ?? "");
            SetTextIfChanged(_exifTb, item.MediaSpecSummary ?? "");
            _exifTb.ToolTip = string.IsNullOrEmpty(item.MediaSpecToolTip) ? null : item.MediaSpecToolTip;
            SetTextIfChanged(_timeTb, item.ShootTimeShort ?? "");
            SetTextIfChanged(_sizeTb, item.FormattedSize ?? "");
            SetTextIfChanged(_sourcePreviewTb, item.SourceOrErrorPreview ?? "");
            _targetGrid.ToolTip = item.SourcePathColumnToolTip;

            UpdateSpecialBadge();
            UpdatePortraitBadge();
            UpdateVerifyBadge();
            UpdateErrorVisual();
            UpdateRowBackground(false);
        }

        private static void SetTextIfChanged(TextBlock tb, string val)
        {
            if (!string.Equals(tb.Text, val, StringComparison.Ordinal))
                tb.Text = val;
        }

        private void OnItemPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            MediaItem src = sender as MediaItem;
            if (src == null) return;
            string p = e != null ? e.PropertyName : null;

            // Marshal cross-thread MediaItem mutations (e.g. StatusBadge / HasCopyError from SafeCopier)
            // cleanly onto the UI thread without blocking or throwing on background workers.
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

            if (p == "IsSelected")
            {
                _isSyncingCheck = true;
                try
                {
                    if (_selectCheck.IsChecked != item.IsSelected)
                        _selectCheck.IsChecked = item.IsSelected;
                }
                finally
                {
                    _isSyncingCheck = false;
                }
            }
            else if (p == "IsKeyboardFocused")
            {
                UpdateRowBackground(false);
            }
            else if (p == "ThumbnailImage" || p == "HasThumbnail")
            {
                ImageSource thumb = item.ThumbnailImage;
                if (!ReferenceEquals(_thumbBrush.ImageSource, thumb))
                    _thumbBrush.ImageSource = thumb;
                bool hasThumb = (thumb != null);
                if (hasThumb != _lastHasThumb)
                {
                    _lastHasThumb = hasThumb;
                    _thumbPlaceholderTb.Visibility = hasThumb ? Visibility.Collapsed : Visibility.Visible;
                    if (!hasThumb)
                        _thumbPlaceholderTb.Text = item.DisplayCategoryTag ?? "";
                }
            }
            else if (p == "HasCopyError" || p == "SourceOrErrorPreview" || p == "StatusBadge")
            {
                SetTextIfChanged(_sourcePreviewTb, item.SourceOrErrorPreview ?? "");
                UpdateErrorVisual();
                UpdateVerifyBadge();
            }
            else if (p == "HasTargetVerifyState" || p == "TargetVerifyStateKey" || p == "TargetVerifyBadgeText")
            {
                UpdateVerifyBadge();
            }
            else if (p == "IsPortrait")
            {
                UpdatePortraitBadge();
            }
            else if (p == "MediaSpecSummary" || p == "MediaSpecToolTip")
            {
                SetTextIfChanged(_exifTb, item.MediaSpecSummary ?? "");
                _exifTb.ToolTip = string.IsNullOrEmpty(item.MediaSpecToolTip) ? null : item.MediaSpecToolTip;
            }
            else if (p == "RatingLockBadge")
            {
                SetTextIfChanged(_flagTb, item.RatingLockBadge ?? "");
            }
        }

        private void UpdateErrorVisual()
        {
            MediaItem item = _item;
            bool hasErr = item != null && item.HasCopyError;
            if (hasErr == _lastHasError) return;
            _lastHasError = hasErr;
            if (hasErr)
            {
                _sourcePreviewTb.SetResourceReference(TextBlock.ForegroundProperty, "ErrorFgBrush");
                _sourcePreviewTb.FontWeight = FontWeights.Normal;
            }
            else
            {
                _sourcePreviewTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                _sourcePreviewTb.FontWeight = FontWeights.Normal;
            }
        }

        private void UpdateRowBackground(bool force)
        {
            bool foc = _item != null && _item.IsKeyboardFocused;
            string bgKey = foc ? "InfoBgBrush" : (_isHovered ? "CardHoverBrush" : null);
            if (!force && foc == _lastFocused && bgKey == _lastBgKey)
                return;
            _lastFocused = foc;
            _lastBgKey = bgKey;
            if (bgKey == null)
                Background = Brushes.Transparent;
            else
                SetResourceReference(Border.BackgroundProperty, bgKey);
        }

        private void UpdatePortraitBadge()
        {
            MediaItem item = _item;
            bool show = item != null && _coverMode && item.IsPortrait;
            if (!show)
            {
                if (_thumbPortraitBadge != null && _thumbPortraitBadge.Visibility != Visibility.Collapsed)
                    _thumbPortraitBadge.Visibility = Visibility.Collapsed;
                return;
            }

            if (_thumbPortraitBadge == null)
            {
                _thumbPortraitBadge = new Border
                {
                    Background = InspectorVisualAssets.SpecialPillBg,
                    CornerRadius = new CornerRadius(2.5),
                    Padding = new Thickness(2.5, 1.5, 2.5, 1.5),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(2),
                    ToolTip = "竖屏素材（铺满裁切预览中）",
                    Child = new Control
                    {
                        Template = InspectorVisualAssets.PortraitGlyphTemplate,
                        Width = 6.5,
                        Height = 9.0
                    }
                };
                Grid g = _thumbBorder.Child as Grid;
                if (g != null) g.Children.Add(_thumbPortraitBadge);
            }
            if (_thumbPortraitBadge.Visibility != Visibility.Visible)
                _thumbPortraitBadge.Visibility = Visibility.Visible;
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
                    Background = InspectorVisualAssets.ListSpecialPillBg,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(4.5, 2, 4.5, 2),
                    Margin = new Thickness(3.5, 0, 0, 0)
                };
                _specialBadgeGlyph = new Control
                {
                    Height = 9.5,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _specialBadgeBorder.Child = _specialBadgeGlyph;
                _tagStack.Children.Add(_specialBadgeBorder);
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

        private void UpdateVerifyBadge()
        {
            MediaItem item = _item;
            bool show = item != null && item.HasTargetVerifyState && !item.HasCopyError;
            if (!show)
            {
                if (_verifyBadgeBorder != null && _verifyBadgeBorder.Visibility != Visibility.Collapsed)
                    _verifyBadgeBorder.Visibility = Visibility.Collapsed;
                return;
            }

            if (_verifyBadgeBorder == null)
            {
                _verifyBadgeBorder = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                _verifyBadgeTb = new TextBlock
                {
                    FontFamily = InspectorVisualAssets.AppFont,
                    FontWeight = FontWeights.Normal
                };
                _verifyBadgeTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeMicro");
                _verifyBadgeBorder.Child = _verifyBadgeTb;
                Grid.SetColumn(_verifyBadgeBorder, 0);
                _targetGrid.Children.Add(_verifyBadgeBorder);
            }

            string key = item.TargetVerifyStateKey ?? "";
            if (_lastVerifyKey != key)
            {
                _lastVerifyKey = key;
                if (key == "matched")
                {
                    _verifyBadgeBorder.SetResourceReference(Border.BackgroundProperty, "SuccessBgBrush");
                    _verifyBadgeTb.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFgBrush");
                }
                else if (key == "conflict")
                {
                    _verifyBadgeBorder.SetResourceReference(Border.BackgroundProperty, "WarnBgBrush");
                    _verifyBadgeTb.SetResourceReference(TextBlock.ForegroundProperty, "ErrorFgBrush");
                }
                else
                {
                    _verifyBadgeBorder.SetResourceReference(Border.BackgroundProperty, "InfoBgBrush");
                    _verifyBadgeTb.SetResourceReference(TextBlock.ForegroundProperty, "InfoFgBrush");
                }
            }

            SetTextIfChanged(_verifyBadgeTb, item.TargetVerifyBadgeText ?? "");
            if (_verifyBadgeBorder.Visibility != Visibility.Visible)
                _verifyBadgeBorder.Visibility = Visibility.Visible;
        }

        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            if (!_isHovered)
            {
                _isHovered = true;
                UpdateRowBackground(false);
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_isHovered)
            {
                _isHovered = false;
                UpdateRowBackground(false);
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (e.Handled || _item == null) return;
            if (e.ClickCount >= 2)
            {
                if (_callbacks != null && _callbacks.ListRowDoubleClick != null)
                    _callbacks.ListRowDoubleClick(_item, e);
            }
            else
            {
                if (_callbacks != null && _callbacks.ListRowLeftDown != null)
                    _callbacks.ListRowLeftDown(_item, e);
            }
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonUp(e);
            if (e.Handled || _item == null) return;
            if (_callbacks != null && _callbacks.ListRowRightUp != null)
                _callbacks.ListRowRightUp(_item, e);
        }

        private void OnCheckPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_callbacks != null && _callbacks.IsCopying != null && _callbacks.IsCopying())
                e.Handled = true;
        }

        private void OnCheckClick(object sender, RoutedEventArgs e)
        {
            if (_isSyncingCheck || _item == null) return;
            if (_callbacks != null && _callbacks.IsCopying != null && _callbacks.IsCopying())
            {
                e.Handled = true;
                return;
            }
            bool nextChecked = _selectCheck.IsChecked == true;
            if (_callbacks != null && _callbacks.ListRowCheckBoxToggled != null)
                _callbacks.ListRowCheckBoxToggled(_item, nextChecked);
            e.Handled = true;
        }

        private void OnThumbMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_item != null && _callbacks != null && _callbacks.ListThumbLeftDown != null)
                _callbacks.ListThumbLeftDown(_item);
            e.Handled = true;
        }

        private void OnRowToolTipOpening(object sender, ToolTipEventArgs e)
        {
            if (_item == null)
            {
                e.Handled = true;
                return;
            }
            ToolTip = _item.ThumbnailToolTip;
        }

        private void OnTimeToolTipOpening(object sender, ToolTipEventArgs e)
        {
            if (_item == null || _item.ShootTime <= DateTime.MinValue)
            {
                e.Handled = true;
                return;
            }
            _timeTb.ToolTip = "拍摄时间：" + _item.ShootTimeText;
        }

        private void OnThumbToolTipOpening(object sender, ToolTipEventArgs e)
        {
            if (_item == null)
            {
                e.Handled = true;
                return;
            }
            _thumbBorder.ToolTip = _item.ThumbnailToolTip;
        }

        private void OnRevealClick(object sender, RoutedEventArgs e)
        {
            if (_item != null && _callbacks != null && _callbacks.RevealInExplorer != null)
                _callbacks.RevealInExplorer(_item);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Persistent-pool virtualizing list panel with O(1) pixel scrolling and zero ListView/GridView container teardown.
    /// Keeps ~16-22 InspectorListRow instances alive across category, search, and view-mode switches.
    /// </summary>
    public sealed class VirtualizingListPanel : Panel, IScrollInfo
    {
        public const double DefaultRowStride = 50.0; // 48px row + 2px vertical margin

        private IList _items;
        private Func<InspectorListRow> _rowFactory;
        private ListColumnWidths _columnWidths;
        private Stretch _imageStretch = Stretch.Uniform;
        private bool _coverMode;

        private readonly List<InspectorListRow> _pool = new List<InspectorListRow>();
        private readonly List<int> _slotItemIndex = new List<int>();
        private readonly List<MediaItem> _slotBoundItem = new List<MediaItem>();
        private int _totalCreatedRows;

        private ScrollViewer _scrollOwner;
        private bool _canHorizontallyScroll = true;
        private bool _canVerticallyScroll = true;
        private Size _extent = new Size(0, 0);
        private Size _viewport = new Size(0, 0);
        private double _verticalOffset = 0.0;
        private double _horizontalOffset = 0.0;
        private double _lastRowWidth = 0.0;

        public double RowStride
        {
            get { return DefaultRowStride; }
        }

        public IList ItemsSource
        {
            get { return _items; }
            set { SetItemsSource(value, true); }
        }

        public Func<InspectorListRow> RowFactory
        {
            get { return _rowFactory; }
            set { _rowFactory = value; }
        }

        public int PooledRowCount
        {
            get { return _pool.Count; }
        }

        public int TotalCreatedRowCount
        {
            get { return _totalCreatedRows; }
        }

        public void SetDisplayOptions(Stretch imageStretch, bool coverMode)
        {
            if (_imageStretch == imageStretch && _coverMode == coverMode) return;
            _imageStretch = imageStretch;
            _coverMode = coverMode;
            for (int i = 0; i < _pool.Count; i++)
                _pool[i].ApplyDisplayOptions(imageStretch, coverMode);
        }

        public void ApplyColumnWidths(ListColumnWidths cols)
        {
            _columnWidths = cols;
            for (int i = 0; i < _pool.Count; i++)
                _pool[i].ApplyColumnWidths(cols);
            InvalidateMeasure();
        }

        public void SetItemsSource(IList items, bool resetScroll)
        {
            _items = items;
            if (resetScroll)
            {
                _verticalOffset = 0.0;
                _horizontalOffset = 0.0;
            }
            if (_items == null || _items.Count == 0)
            {
                HideAndReleaseAllRows();
                UpdateScrollMetrics(new Size(_viewport.Width, 0.0), _viewport, 0.0, 0.0);
            }
            InvalidateMeasure();
        }

        public void ReleaseItemReferences()
        {
            _items = null;
            _verticalOffset = 0.0;
            _horizontalOffset = 0.0;
            HideAndReleaseAllRows();
            UpdateScrollMetrics(new Size(_viewport.Width, 0.0), _viewport, 0.0, 0.0);
        }

        public void ScrollIndexIntoView(int index)
        {
            if (index < 0) return;
            double itemTop = index * RowStride;
            double itemBottom = itemTop + RowStride;
            if (itemTop < _verticalOffset)
                SetVerticalOffset(itemTop);
            else if (itemBottom > _verticalOffset + _viewport.Height)
                SetVerticalOffset(itemBottom - _viewport.Height);
        }

        private void HideAndReleaseAllRows()
        {
            for (int i = 0; i < _pool.Count; i++)
            {
                _pool[i].ReleaseItem();
                _slotBoundItem[i] = null;
                _slotItemIndex[i] = -1;
            }
        }

        private double GetTotalColumnsWidth()
        {
            if (_columnWidths == null) return 0.0;
            return _columnWidths.Select + _columnWidths.Thumb + _columnWidths.Name + _columnWidths.Tag
                + _columnWidths.Flag + _columnWidths.Exif + _columnWidths.Time + _columnWidths.Size + _columnWidths.Target;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            int itemCount = _items != null ? _items.Count : 0;
            double viewportW = double.IsInfinity(availableSize.Width) ? 820.0 : Math.Max(1.0, availableSize.Width);
            double viewportH = double.IsInfinity(availableSize.Height) ? 600.0 : Math.Max(1.0, availableSize.Height);
            double contentW = Math.Max(viewportW, GetTotalColumnsWidth());

            if (itemCount == 0)
            {
                HideAndReleaseAllRows();
                UpdateScrollMetrics(new Size(contentW, 0.0), new Size(viewportW, viewportH), 0.0, 0.0);
                return new Size(
                    double.IsInfinity(availableSize.Width) ? 0.0 : availableSize.Width,
                    double.IsInfinity(availableSize.Height) ? 0.0 : availableSize.Height);
            }

            double extentH = itemCount * RowStride;
            double maxV = Math.Max(0.0, extentH - viewportH);
            if (_verticalOffset > maxV) _verticalOffset = maxV;
            if (_verticalOffset < 0.0) _verticalOffset = 0.0;

            double maxH = Math.Max(0.0, contentW - viewportW);
            if (_horizontalOffset > maxH) _horizontalOffset = maxH;
            if (_horizontalOffset < 0.0) _horizontalOffset = 0.0;

            int firstIndex = Math.Max(0, (int)Math.Floor(_verticalOffset / RowStride) - 1);
            int lastIndex = Math.Min(itemCount - 1, (int)Math.Floor((_verticalOffset + viewportH) / RowStride) + 1);
            int neededCount = Math.Max(0, lastIndex - firstIndex + 1);

            Dictionary<MediaItem, int> neededMap = new Dictionary<MediaItem, int>(neededCount);
            bool[] neededClaimed = new bool[neededCount];
            for (int k = 0; k < neededCount; k++)
            {
                MediaItem it = _items[firstIndex + k] as MediaItem;
                if (it != null && !neededMap.ContainsKey(it))
                    neededMap[it] = k;
            }

            List<int> reusable = new List<int>(_pool.Count);
            bool[] rebound = new bool[Math.Max(_pool.Count, neededCount)];

            for (int s = 0; s < _pool.Count; s++)
            {
                MediaItem bound = _slotBoundItem[s];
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
                    reusable.Add(s);
                }
            }

            int reuseCursor = 0;
            for (int k = 0; k < neededCount; k++)
            {
                if (neededClaimed[k]) continue;
                MediaItem item = _items[firstIndex + k] as MediaItem;
                int slotIdx;
                if (reuseCursor < reusable.Count)
                {
                    slotIdx = reusable[reuseCursor++];
                }
                else
                {
                    InspectorListRow row = _rowFactory != null ? _rowFactory() : new InspectorListRow(null);
                    row.ApplyDisplayOptions(_imageStretch, _coverMode);
                    if (_columnWidths != null) row.ApplyColumnWidths(_columnWidths);
                    InternalChildren.Add(row);
                    slotIdx = _pool.Count;
                    _pool.Add(row);
                    _slotItemIndex.Add(-1);
                    _slotBoundItem.Add(null);
                    _totalCreatedRows++;
                    if (slotIdx >= rebound.Length)
                    {
                        bool[] bigger = new bool[slotIdx + 16];
                        Array.Copy(rebound, bigger, rebound.Length);
                        rebound = bigger;
                    }
                }

                InspectorListRow slot = _pool[slotIdx];
                if (slot.Visibility != Visibility.Visible)
                    slot.Visibility = Visibility.Visible;
                if (!ReferenceEquals(_slotBoundItem[slotIdx], item))
                {
                    slot.BindItem(item);
                    _slotBoundItem[slotIdx] = item;
                    rebound[slotIdx] = true;
                }
                _slotItemIndex[slotIdx] = firstIndex + k;
            }

            for (int r = reuseCursor; r < reusable.Count; r++)
            {
                int slotIdx = reusable[r];
                _pool[slotIdx].ReleaseItem();
                _slotBoundItem[slotIdx] = null;
                _slotItemIndex[slotIdx] = -1;
            }

            bool widthChanged = Math.Abs(contentW - _lastRowWidth) > 0.25;
            Size rowConstraint = new Size(contentW, 48.0);
            for (int s = 0; s < _pool.Count; s++)
            {
                if (_slotItemIndex[s] < 0) continue;
                InspectorListRow slot = _pool[s];
                if (widthChanged || (s < rebound.Length && rebound[s]) || !slot.IsMeasureValid)
                    slot.Measure(rowConstraint);
            }
            _lastRowWidth = contentW;

            UpdateScrollMetrics(new Size(contentW, extentH), new Size(viewportW, viewportH), _verticalOffset, _horizontalOffset);

            return new Size(
                double.IsInfinity(availableSize.Width) ? viewportW : availableSize.Width,
                double.IsInfinity(availableSize.Height) ? Math.Min(viewportH, extentH) : availableSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (_pool.Count == 0 || _items == null || _items.Count == 0)
                return finalSize;

            double contentW = Math.Max(finalSize.Width, GetTotalColumnsWidth());
            for (int s = 0; s < _pool.Count; s++)
            {
                int idx = _slotItemIndex[s];
                if (idx < 0) continue;
                double y = (idx * RowStride) - _verticalOffset + 1.0;
                _pool[s].Arrange(new Rect(-_horizontalOffset, y, contentW, 48.0));
            }
            return finalSize;
        }

        private void UpdateScrollMetrics(Size extent, Size viewport, double vOffset, double hOffset)
        {
            bool changed = Math.Abs(_extent.Width - extent.Width) > 0.25
                || Math.Abs(_extent.Height - extent.Height) > 0.25
                || Math.Abs(_viewport.Width - viewport.Width) > 0.25
                || Math.Abs(_viewport.Height - viewport.Height) > 0.25
                || Math.Abs(_verticalOffset - vOffset) > 0.25
                || Math.Abs(_horizontalOffset - hOffset) > 0.25;
            _extent = extent;
            _viewport = viewport;
            _verticalOffset = vOffset;
            _horizontalOffset = hOffset;
            if (changed && _scrollOwner != null)
                _scrollOwner.InvalidateScrollInfo();
        }

        public bool CanVerticallyScroll { get { return _canVerticallyScroll; } set { _canVerticallyScroll = value; } }
        public bool CanHorizontallyScroll { get { return _canHorizontallyScroll; } set { _canHorizontallyScroll = value; } }
        public double ExtentWidth { get { return _extent.Width; } }
        public double ExtentHeight { get { return _extent.Height; } }
        public double ViewportWidth { get { return _viewport.Width; } }
        public double ViewportHeight { get { return _viewport.Height; } }
        public double HorizontalOffset { get { return _horizontalOffset; } }
        public double VerticalOffset { get { return _verticalOffset; } }
        public ScrollViewer ScrollOwner { get { return _scrollOwner; } set { _scrollOwner = value; } }

        public void LineUp() { SetVerticalOffset(_verticalOffset - RowStride); }
        public void LineDown() { SetVerticalOffset(_verticalOffset + RowStride); }
        public void LineLeft() { SetHorizontalOffset(_horizontalOffset - 32.0); }
        public void LineRight() { SetHorizontalOffset(_horizontalOffset + 32.0); }
        public void PageUp() { SetVerticalOffset(_verticalOffset - Math.Max(RowStride, _viewport.Height - RowStride)); }
        public void PageDown() { SetVerticalOffset(_verticalOffset + Math.Max(RowStride, _viewport.Height - RowStride)); }
        public void PageLeft() { SetHorizontalOffset(_horizontalOffset - Math.Max(64.0, _viewport.Width * 0.8)); }
        public void PageRight() { SetHorizontalOffset(_horizontalOffset + Math.Max(64.0, _viewport.Width * 0.8)); }
        public void MouseWheelUp() { SetVerticalOffset(_verticalOffset - RowStride * 3.0); }
        public void MouseWheelDown() { SetVerticalOffset(_verticalOffset + RowStride * 3.0); }
        public void MouseWheelLeft() { SetHorizontalOffset(_horizontalOffset - 48.0); }
        public void MouseWheelRight() { SetHorizontalOffset(_horizontalOffset + 48.0); }

        public void SetHorizontalOffset(double offset)
        {
            double maxOff = Math.Max(0.0, _extent.Width - _viewport.Width);
            double clamped = Math.Max(0.0, Math.Min(maxOff, offset));
            if (Math.Abs(clamped - _horizontalOffset) < 0.25) return;
            _horizontalOffset = clamped;
            InvalidateArrange();
            if (_scrollOwner != null) _scrollOwner.InvalidateScrollInfo();
        }

        public void SetVerticalOffset(double offset)
        {
            double maxOff = Math.Max(0.0, _extent.Height - _viewport.Height);
            double clamped = Math.Max(0.0, Math.Min(maxOff, offset));
            if (Math.Abs(clamped - _verticalOffset) < 0.25) return;
            _verticalOffset = clamped;
            InvalidateMeasure();
            if (_scrollOwner != null) _scrollOwner.InvalidateScrollInfo();
        }

        public Rect MakeVisible(Visual visual, Rect rectangle)
        {
            return rectangle;
        }
    }
}
