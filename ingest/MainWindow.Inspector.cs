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
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Microsoft.Win32;
using PuddingIngest.Core;
using IOPath = System.IO.Path;

namespace PuddingIngest
{
    public partial class MainWindow : Window
    {
        // ------------------------------------------------------------
        // Category Cards + Subfilters + File Inspector
        // ------------------------------------------------------------
        private sealed class CategoryCardRefs
        {
            public Border Card;
            public CheckBox CheckBox;
            public TextBlock CountText;
            public TextBlock DetailText;
            public TextBlock SizeText;
        }

        private readonly Dictionary<string, CategoryCardRefs> _categoryCardRefs =
            new Dictionary<string, CategoryCardRefs>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _visibleCategoryOrder = new List<string>();
        private int _currentCategoryMaxCols = 4;
        private int _currentCategoryColumns = 4;
        private bool _currentCategoryCompact = false;

        private static int ComputeCategoryGridColumns(double rightColW)
        {
            int cols = (int)Math.Floor((rightColW + 6.0) / 148.0);
            if (cols < 2) cols = 2;
            if (cols > 10) cols = 10;
            return cols;
        }

        private bool HasCategoryItems(string cat)
        {
            return _stats != null && _stats.ContainsKey(cat) && _stats[cat].Count > 0;
        }

        private bool IsOtherCategoryHidden()
        {
            return _settings != null && _settings.HideOtherCategoryCard;
        }

        private bool IsHiddenOtherItem(MediaItem it)
        {
            return MediaScanner.IsHiddenOtherMedia(it, IsOtherCategoryHidden());
        }

        private void RebuildCategoryCards()
        {
            if (CategoryGrid != null)
            {
                for (int i = CategoryGrid.Children.Count - 1; i >= 0; i--)
                {
                    if (!ReferenceEquals(CategoryGrid.Children[i], AllFilesSummaryCard))
                        CategoryGrid.Children.RemoveAt(i);
                }
            }
            _categoryCardBorders.Clear();
            _categoryCardRefs.Clear();
            _visibleCategoryOrder.Clear();

            bool hideEmpty = _settings != null && _settings.HideEmptyCategoryCards;

            if (!hideEmpty || HasCategoryItems(MediaCategories.NEF))
                _visibleCategoryOrder.Add(MediaCategories.NEF);
            if (!hideEmpty || HasCategoryItems(MediaCategories.JPG))
                _visibleCategoryOrder.Add(MediaCategories.JPG);
            if (HasCategoryItems(MediaCategories.HIF))
                _visibleCategoryOrder.Add(MediaCategories.HIF);
            if (!hideEmpty || HasCategoryItems(MediaCategories.NEV))
                _visibleCategoryOrder.Add(MediaCategories.NEV);
            if (!hideEmpty || HasCategoryItems(MediaCategories.R3D))
                _visibleCategoryOrder.Add(MediaCategories.R3D);
            if (!hideEmpty || HasCategoryItems(MediaCategories.ProRes))
                _visibleCategoryOrder.Add(MediaCategories.ProRes);
            if (!hideEmpty || HasCategoryItems(MediaCategories.H265))
                _visibleCategoryOrder.Add(MediaCategories.H265);
            if (HasCategoryItems(MediaCategories.H264))
                _visibleCategoryOrder.Add(MediaCategories.H264);
            if (!IsOtherCategoryHidden() && HasCategoryItems(MediaCategories.Other))
                _visibleCategoryOrder.Add(MediaCategories.Other);

            foreach (string cat in _visibleCategoryOrder)
            {
                CategoryStats cs = _stats.ContainsKey(cat) ? _stats[cat] : new CategoryStats(cat);
                Border card = BuildCategoryCardElement(cat, cs);
                _categoryCardBorders[cat] = card;
                if (CategoryGrid != null)
                    CategoryGrid.Children.Add(card);
            }

            if (!string.Equals(_activeCategory, MediaCategories.AllScope, StringComparison.Ordinal) &&
                !_categoryCardBorders.ContainsKey(_activeCategory))
            {
                _activeCategory = _visibleCategoryOrder.Count > 0 ? _visibleCategoryOrder[0] : MediaCategories.AllScope;
                _subFilterState.Reset();
            }

            LayoutCategoryGrid(_currentCategoryMaxCols, _currentCategoryCompact, true);
            UpdateCategoryCardHighlights();
        }

        private void LayoutCategoryGrid(int cols, bool compact, bool force)
        {
            if (CategoryGrid == null) return;
            int maxCols = cols < 2 ? 2 : cols;
            _currentCategoryMaxCols = maxCols;
            int summarySpan = Math.Min(2, maxCols);
            int totalSlots = summarySpan + _visibleCategoryOrder.Count;
            int totalRows = Math.Max(1, (totalSlots + maxCols - 1) / maxCols);
            int balancedCols = Math.Max(summarySpan, (totalSlots + totalRows - 1) / totalRows);
            int effectiveCols = Math.Min(maxCols, balancedCols);

            bool layoutChanged = force || effectiveCols != _currentCategoryColumns || compact != _currentCategoryCompact
                || CategoryGrid.ColumnDefinitions.Count == 0;
            _currentCategoryColumns = effectiveCols;
            _currentCategoryCompact = compact;

            if (!layoutChanged) return;

            double gap = compact ? 5.0 : 6.0;
            double cardMinH = compact ? 58.0 : 66.0;
            Thickness cardPadding = compact ? new Thickness(7, 6, 7, 6) : new Thickness(8, 8, 8, 8);

            CategoryGrid.ColumnDefinitions.Clear();
            for (int c = 0; c < effectiveCols; c++)
            {
                CategoryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (c < effectiveCols - 1)
                    CategoryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            }

            CategoryGrid.RowDefinitions.Clear();
            for (int r = 0; r < totalRows; r++)
            {
                CategoryGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = "CatCardRow" });
                if (r < totalRows - 1)
                    CategoryGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(gap) });
            }

            if (AllFilesSummaryCard != null)
            {
                AllFilesSummaryCard.Padding = cardPadding;
                AllFilesSummaryCard.MinHeight = cardMinH;
                AllFilesSummaryCard.Margin = new Thickness(0);
                Grid.SetRow(AllFilesSummaryCard, 0);
                Grid.SetColumn(AllFilesSummaryCard, 0);
                Grid.SetColumnSpan(AllFilesSummaryCard, summarySpan * 2 - 1);
            }

            for (int i = 0; i < _visibleCategoryOrder.Count; i++)
            {
                Border card;
                if (!_categoryCardBorders.TryGetValue(_visibleCategoryOrder[i], out card) || card == null)
                    continue;
                int slot = summarySpan + i;
                int r = slot / effectiveCols;
                int c = slot % effectiveCols;
                card.Padding = cardPadding;
                card.MinHeight = cardMinH;
                card.Margin = new Thickness(0);
                Grid.SetRow(card, r * 2);
                Grid.SetColumn(card, c * 2);
                Grid.SetColumnSpan(card, 1);
            }
            UpdateCategoryCardHighlights();
        }

        private int _lastAllFilesScopedTotal = 0;

        private static void ApplyCategoryCountBrush(TextBlock countTb, int count, bool isActive)
        {
            if (countTb == null) return;
            string brushKey = count <= 0
                ? "TextMutedBrush"
                : (isActive ? "AccentBrush" : "TextSecondaryBrush");
            countTb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        }

        private void RefreshCategoryCardStats()
        {
            if (_categoryCardRefs.Count == 0)
            {
                RebuildCategoryCards();
                return;
            }

            foreach (KeyValuePair<string, CategoryCardRefs> kv in _categoryCardRefs)
            {
                CategoryStats cs = _stats.ContainsKey(kv.Key) ? _stats[kv.Key] : new CategoryStats(kv.Key);
                CategoryCardRefs r = kv.Value;
                bool hasItems = cs.Count > 0;
                r.Card.Opacity = hasItems ? 1.0 : 0.62;
                r.Card.ToolTip = BuildCategoryCardToolTip(kv.Key, cs);
                r.CheckBox.IsChecked = hasItems && cs.SelectedCount == cs.Count;
                r.CheckBox.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
                r.CountText.Text = cs.Count.ToString(CultureInfo.InvariantCulture);

                string detail = FormatCategoryBreakdown(kv.Key, cs);
                bool hasDetail = !string.IsNullOrEmpty(detail);
                r.DetailText.Text = detail;
                r.DetailText.Visibility = hasDetail ? Visibility.Visible : Visibility.Collapsed;
                r.SizeText.Text = FormatCategoryFooter(kv.Key, cs);
                r.SizeText.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
                r.SizeText.Margin = hasDetail ? new Thickness(0) : new Thickness(0, 4, 0, 0);
            }
            UpdateCategoryCardHighlights();
        }

        private Border BuildCategoryCardElement(string cat, CategoryStats cs)
        {
            Border card = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = _currentCategoryCompact ? new Thickness(7, 6, 7, 6) : new Thickness(8, 8, 8, 8),
                MinHeight = _currentCategoryCompact ? 58.0 : 66.0,
                Margin = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Stretch,
                Cursor = Cursors.Hand,
                Tag = cat,
                Opacity = cs.Count > 0 ? 1.0 : 0.62,
                ToolTip = BuildCategoryCardToolTip(cat, cs)
            };

            StackPanel stack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            CheckBox chk = new CheckBox
            {
                Style = TryFindResource("FluentCheckBoxStyle") as Style,
                Focusable = false,
                IsEnabled = !_isCopying,
                IsChecked = cs.Count > 0 && cs.SelectedCount == cs.Count,
                Visibility = cs.Count > 0 ? Visibility.Visible : Visibility.Collapsed,
                Width = 17,
                Height = 17,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0),
                ToolTip = "仅勾选 / 取消勾选此分类全部文件",
                Tag = cat
            };
            chk.Click += delegate(object s, RoutedEventArgs ev)
            {
                ev.Handled = true;
                if (_isCopying)
                {
                    RefreshCategoryCardStats();
                    return;
                }
                CheckBox cb = s as CheckBox;
                if (cb == null) return;
                bool targetCheck = cb.IsChecked == true;
                SetCategorySelected(cat, targetCheck);
            };
            TextBlock titleTb = new TextBlock
            {
                Text = GetCategoryTitle(cat),
                FontFamily = TryFindResource("AppFont") as FontFamily ?? FontFamily,
                FontWeight = FontWeights.Bold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            };
            titleTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeLabel");
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            TextBlock countTb = new TextBlock
            {
                Text = cs.Count.ToString(CultureInfo.InvariantCulture),
                FontFamily = TryFindResource("AppFont") as FontFamily ?? FontFamily,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            ApplyCategoryCountBrush(countTb, cs.Count, string.Equals(cat, _activeCategory, StringComparison.Ordinal));
            Grid.SetColumn(chk, 0);
            Grid.SetColumn(titleTb, 1);
            Grid.SetColumn(countTb, 2);
            topRow.Children.Add(chk);
            topRow.Children.Add(titleTb);
            topRow.Children.Add(countTb);

            string detail = FormatCategoryBreakdown(cat, cs);
            bool hasDetail = !string.IsNullOrEmpty(detail);
            TextBlock detailTb = new TextBlock
            {
                Text = detail,
                FontFamily = TryFindResource("AppFont") as FontFamily ?? FontFamily,
                Visibility = hasDetail ? Visibility.Visible : Visibility.Collapsed,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 4, 0, 1)
            };
            detailTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
            detailTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

            TextBlock sizeTb = new TextBlock
            {
                Text = FormatCategoryFooter(cat, cs),
                FontFamily = TryFindResource("MonoFont") as FontFamily ?? FontFamily,
                Visibility = cs.Count > 0 ? Visibility.Visible : Visibility.Collapsed,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = hasDetail ? new Thickness(0) : new Thickness(0, 4, 0, 0)
            };
            sizeTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
            sizeTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

            stack.Children.Add(topRow);
            stack.Children.Add(detailTb);
            stack.Children.Add(sizeTb);
            card.Child = stack;

            card.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (IsDescendantOfButtonOrCheckBox(e.OriginalSource as DependencyObject, card))
                    return;
                ActivateCategoryInspector(cat);
                e.Handled = true;
            };

            _categoryCardRefs[cat] = new CategoryCardRefs
            {
                Card = card,
                CheckBox = chk,
                CountText = countTb,
                DetailText = detailTb,
                SizeText = sizeTb
            };

            return card;
        }

        private static string BuildCategoryCardToolTip(string cat, CategoryStats cs)
        {
            if (cat == MediaCategories.Other)
                return "卡内杂项与非主力文件（默认不勾选纳入归档）";
            if ((cat == MediaCategories.NEV || cat == MediaCategories.R3D) && cs != null && cs.Count > 0)
                return string.Format("RAW 正片: {0} ({1}) · 机内代理: {2}",
                    GetSub(cs, "RAW"), FormatUtilities.FormatBytes(cs.RawBytes), GetSub(cs, "Proxy"));
            return null;
        }

        private void AllFilesSummaryCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsDescendantOfButtonOrCheckBox(e.OriginalSource as DependencyObject, AllFilesSummaryCard))
                return;
            ActivateCategoryInspector(MediaCategories.AllScope);
            e.Handled = true;
        }

        private bool IsItemInActiveScope(MediaItem it)
        {
            if (it == null) return false;
            if (!string.IsNullOrEmpty(_activeSourceFilter))
            {
                string itemSrc = IngestSourceEntry.NormalizeSourceKey(it.SourceRoot);
                if (!string.Equals(itemSrc, IngestSourceEntry.NormalizeSourceKey(_activeSourceFilter), StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            if (!string.IsNullOrEmpty(_activeCameraFilter))
            {
                string cam = (it.CameraModel ?? "").Trim();
                if (string.Equals(_activeCameraFilter, "__UNKNOWN__", StringComparison.Ordinal))
                {
                    if (!string.IsNullOrEmpty(cam)) return false;
                }
                else if (!string.Equals(cam, _activeCameraFilter, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return true;
        }

        private bool IsScopedViewActive()
        {
            return !string.IsNullOrEmpty(_activeSourceFilter) || !string.IsNullOrEmpty(_activeCameraFilter);
        }

        private int CountVisibleItemsForSource(string rootPath)
        {
            if (_allItems == null || _allItems.Count == 0 || string.IsNullOrWhiteSpace(rootPath)) return 0;
            string norm = IngestSourceEntry.NormalizeSourceKey(rootPath);
            int count = 0;
            foreach (MediaItem it in _allItems)
            {
                if (it == null || IsHiddenOtherItem(it)) continue;
                if (string.Equals(IngestSourceEntry.NormalizeSourceKey(it.SourceRoot), norm, StringComparison.OrdinalIgnoreCase))
                    count++;
            }
            return count;
        }

        private void UpdateCategoryCardCheckBoxesEnabled(bool enabled)
        {
            if (_categoryCardRefs == null) return;
            foreach (CategoryCardRefs r in _categoryCardRefs.Values)
            {
                if (r != null && r.CheckBox != null)
                    r.CheckBox.IsEnabled = enabled;
            }
        }

        private void RebuildScopedStatsFromItems()
        {
            Dictionary<string, CategoryStats> next = new Dictionary<string, CategoryStats>(StringComparer.Ordinal);
            foreach (string cat in MediaCategories.All)
                next[cat] = new CategoryStats(cat);

            if (_allItems != null)
            {
                foreach (MediaItem it in _allItems)
                {
                    if (it == null || !IsItemInActiveScope(it) || IsHiddenOtherItem(it)) continue;
                    string cat = string.IsNullOrEmpty(it.Category) ? MediaCategories.Other : it.Category;
                    CategoryStats cs;
                    if (!next.TryGetValue(cat, out cs))
                    {
                        cs = new CategoryStats(cat);
                        next[cat] = cs;
                    }
                    long effBytes = it.EffectiveTotalBytes;
                    cs.Count++;
                    cs.TotalBytes += effBytes;
                    if (it.IsSelected && !IsHiddenOtherItem(it))
                    {
                        cs.SelectedCount++;
                        cs.SelectedBytes += effBytes;
                    }
                    if (!string.IsNullOrEmpty(it.Subcategory))
                    {
                        int cur;
                        cs.SubCounts.TryGetValue(it.Subcategory, out cur);
                        cs.SubCounts[it.Subcategory] = cur + 1;
                        if (cat == MediaCategories.NEV || cat == MediaCategories.R3D)
                        {
                            if (string.Equals(it.Subcategory, "Proxy", StringComparison.OrdinalIgnoreCase))
                                cs.ProxyBytes += effBytes;
                            else
                                cs.RawBytes += effBytes;
                        }
                        else if (cat == MediaCategories.JPG || cat == MediaCategories.HIF)
                        {
                            if (string.Equals(it.Subcategory, "Paired", StringComparison.OrdinalIgnoreCase))
                                cs.PairedBytes += effBytes;
                            else
                                cs.SoloBytes += effBytes;
                        }
                    }
                }
            }

            _stats = next;
        }

        private string GetActiveScopeDisplayName()
        {
            if (!string.IsNullOrEmpty(_activeSourceFilter) && _activeSources != null)
            {
                string norm = IngestSourceEntry.NormalizeSourceKey(_activeSourceFilter);
                foreach (IngestSourceEntry s in _activeSources)
                {
                    if (string.Equals(s.RootPath, norm, StringComparison.OrdinalIgnoreCase))
                        return s.DisplayLabel;
                }
            }
            if (!string.IsNullOrEmpty(_activeCameraFilter))
            {
                if (string.Equals(_activeCameraFilter, "__UNKNOWN__", StringComparison.Ordinal))
                    return "未标注机型";
                string disp = FormatUtilities.FormatCameraModelDisplay(_activeCameraFilter);
                return string.IsNullOrEmpty(disp) ? _activeCameraFilter : disp;
            }
            return "";
        }

        private string GetActiveInspectorTitle()
        {
            if (_activeCategory == MediaCategories.AllScope)
            {
                string scopeName = GetActiveScopeDisplayName();
                if (!string.IsNullOrEmpty(scopeName))
                    return scopeName + " · 全部";
                return (_activeSources != null && _activeSources.Count >= 2) ? "全部已加载文件" : "卡内全部文件";
            }
            return GetCategoryTitle(_activeCategory);
        }

        private void AllFilesCheckBox_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _isCopying) return;
            bool target = (AllFilesCheckBox != null && AllFilesCheckBox.IsChecked == true);
            foreach (MediaItem it in _allItems)
            {
                if (IsHiddenOtherItem(it))
                {
                    it.IsSelected = false;
                    continue;
                }
                if (!IsItemInActiveScope(it))
                    continue;
                it.IsSelected = target;
            }
            ClearSelectionAnchor();
            RecomputeStatsFromItems();
        }

        private void ActivateCategoryInspector(string cat)
        {
            bool sameCat = string.Equals(_activeCategory, cat, StringComparison.Ordinal);
            if (sameCat && _subFilterState.IsAll)
            {
                FocusActiveInspectorIfNotTyping();
                return;
            }
            _activeCategory = cat;
            _subFilterState.Reset();
            UpdateCategoryCardHighlights();
            RebuildSubFilterPills();
            RebuildInspectorList();
            FocusActiveInspectorIfNotTyping();
        }

        private Thickness GetCategoryCardPadding(bool active)
        {
            double hPad = _currentCategoryCompact ? 7.0 : 8.0;
            double vPad = _currentCategoryCompact ? 6.0 : 8.0;
            if (active)
            {
                hPad -= 0.5;
                vPad -= 0.5;
            }
            return new Thickness(hPad, vPad, hPad, vPad);
        }

        private void UpdateCategoryCardHighlights()
        {
            if (AllFilesSummaryCard != null)
            {
                bool allActive = string.Equals(_activeCategory, MediaCategories.AllScope, StringComparison.Ordinal);
                AllFilesSummaryCard.SetResourceReference(Border.BackgroundProperty, allActive ? "CardHoverBrush" : "CardBgBrush");
                AllFilesSummaryCard.SetResourceReference(Border.BorderBrushProperty, allActive ? "AccentBrush" : "BorderHairlineBrush");
                AllFilesSummaryCard.BorderThickness = allActive ? new Thickness(1.5) : new Thickness(1.0);
                AllFilesSummaryCard.Padding = GetCategoryCardPadding(allActive);
                ApplyCategoryCountBrush(AllFilesCountText, _lastAllFilesScopedTotal, allActive);
            }

            foreach (KeyValuePair<string, Border> kv in _categoryCardBorders)
            {
                bool active = string.Equals(kv.Key, _activeCategory, StringComparison.Ordinal);
                kv.Value.SetResourceReference(Border.BackgroundProperty, active ? "CardHoverBrush" : "CardBgBrush");
                kv.Value.SetResourceReference(Border.BorderBrushProperty, active ? "AccentBrush" : "BorderHairlineBrush");
                kv.Value.BorderThickness = active ? new Thickness(1.5) : new Thickness(1.0);
                kv.Value.Padding = GetCategoryCardPadding(active);
                CategoryCardRefs cardRef;
                if (_categoryCardRefs.TryGetValue(kv.Key, out cardRef) && cardRef != null)
                {
                    int catCount = (_stats != null && _stats.ContainsKey(kv.Key)) ? _stats[kv.Key].Count : 0;
                    ApplyCategoryCountBrush(cardRef.CountText, catCount, active);
                }
            }
        }

        private static string GetCategoryTitle(string cat)
        {
            if (cat == MediaCategories.AllScope) return "卡内全部文件";
            if (cat == MediaCategories.NEF) return "NEF 照片";
            if (cat == MediaCategories.JPG) return "JPG 照片";
            if (cat == MediaCategories.HIF) return "HIF 照片";
            if (cat == MediaCategories.NEV) return "N-RAW (.NEV)";
            if (cat == MediaCategories.R3D) return "RED (.R3D)";
            if (cat == MediaCategories.ProRes) return "Apple ProRes";
            if (cat == MediaCategories.H265) return "H.265 视频";
            if (cat == MediaCategories.H264) return "H.264 视频";
            return "其他文件";
        }

        private static string FormatCategoryBreakdown(string cat, CategoryStats cs)
        {
            if (cs == null || cs.Count == 0) return "";
            if (cat == MediaCategories.NEF)
            {
                return string.Format("Pixel:{0} · Focus:{1}",
                    GetSub(cs, "PixelShift"), GetSub(cs, "FocusShift"));
            }
            if (cat == MediaCategories.JPG || cat == MediaCategories.HIF)
            {
                return string.Format("+RAW:{0}", GetSub(cs, "Paired"));
            }
            if (cat == MediaCategories.NEV || cat == MediaCategories.R3D)
            {
                return "";
            }
            if (cat == MediaCategories.Other)
            {
                return "卡内杂项";
            }
            return "";
        }

        private static string FormatCategoryFooter(string cat, CategoryStats cs)
        {
            int sel = cs != null ? cs.SelectedCount : 0;
            int cnt = cs != null ? cs.Count : 0;
            long bytes = cs != null ? cs.SelectedBytes : 0L;
            return string.Format("已选 {0}/{1} · {2}", sel, cnt, FormatUtilities.FormatBytes(bytes));
        }

        private static int GetSub(CategoryStats cs, string key)
        {
            int v;
            return (cs != null && cs.SubCounts.TryGetValue(key, out v)) ? v : 0;
        }

        private static string GetSubFilterGroupKey(string cat)
        {
            if (cat == MediaCategories.NEF) return "nef";
            if (cat == MediaCategories.JPG || cat == MediaCategories.HIF) return "jpg_hif";
            if (cat == MediaCategories.NEV || cat == MediaCategories.R3D) return "raw_vid";
            return "none";
        }

        private void RebuildSubFilterPills()
        {
            string groupKey = GetSubFilterGroupKey(_activeCategory);
            Visibility prevVis = SubFilterContainer != null ? SubFilterContainer.Visibility : Visibility.Collapsed;

            if (string.Equals(groupKey, _lastSubFilterGroupKey, StringComparison.Ordinal))
            {
                if (groupKey == "none")
                {
                    _subFilterState.Reset();
                    if (SubFilterContainer != null)
                        SubFilterContainer.Visibility = Visibility.Collapsed;
                }
                else
                {
                    RefreshSubFilterPillVisuals();
                    if (SubFilterContainer != null)
                        SubFilterContainer.Visibility = Visibility.Visible;
                }
            }
            else
            {
                _lastSubFilterGroupKey = groupKey;
                SubFilterPanel.Children.Clear();
                List<KeyValuePair<string, string>> pills = new List<KeyValuePair<string, string>>();

                if (groupKey == "nef")
                {
                    pills.Add(new KeyValuePair<string, string>("all", "全部"));
                    pills.Add(new KeyValuePair<string, string>("Standard", "标准"));
                    pills.Add(new KeyValuePair<string, string>("PixelShift", "像素变化"));
                    pills.Add(new KeyValuePair<string, string>("FocusShift", "对焦包围"));
                }
                else if (groupKey == "jpg_hif")
                {
                    pills.Add(new KeyValuePair<string, string>("all", "全部"));
                    pills.Add(new KeyValuePair<string, string>("Paired", "与RAW配对"));
                    pills.Add(new KeyValuePair<string, string>("Solo", "独立直出"));
                }
                else if (groupKey == "raw_vid")
                {
                    pills.Add(new KeyValuePair<string, string>("all", "全部"));
                    pills.Add(new KeyValuePair<string, string>("RAW", "RAW 正片"));
                    pills.Add(new KeyValuePair<string, string>("Proxy", "MP4 代理"));
                }

                if (pills.Count <= 1)
                {
                    _subFilterState.Reset();
                    if (SubFilterContainer != null)
                        SubFilterContainer.Visibility = Visibility.Collapsed;
                }
                else
                {
                    Style pillStyle = TryFindResource("FilterPillTriStateButtonStyle") as Style;
                    foreach (KeyValuePair<string, string> p in pills)
                    {
                        bool isAllPill = string.Equals(p.Key, "all", StringComparison.OrdinalIgnoreCase);
                        Button btn = new Button
                        {
                            Content = p.Value,
                            Tag = p.Key,
                            Uid = _subFilterState.GetPillState(p.Key),
                            Style = pillStyle,
                            Focusable = false,
                            Margin = new Thickness(0, 1, 5, 1),
                            ToolTip = isAllPill
                                ? "点击重置所有子分类筛选与排除"
                                : "左键：筛选此项（Ctrl+左键可多选，再点取消） · 右键：排除此项（可多选排除）"
                        };
                        btn.Click += delegate(object s, RoutedEventArgs ev)
                        {
                            Button clicked = s as Button;
                            if (clicked != null && clicked.Tag != null)
                            {
                                bool additive = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
                                _subFilterState.LeftClick(clicked.Tag.ToString(), additive);
                                RefreshSubFilterPillVisuals();
                                RebuildInspectorList();
                                FocusActiveInspectorIfNotTyping();
                            }
                        };
                        btn.MouseRightButtonDown += delegate(object s, MouseButtonEventArgs ev)
                        {
                            ev.Handled = true;
                        };
                        btn.MouseRightButtonUp += delegate(object s, MouseButtonEventArgs ev)
                        {
                            ev.Handled = true;
                            Button clicked = s as Button;
                            if (clicked != null && clicked.Tag != null)
                            {
                                if (_subFilterState.RightClick(clicked.Tag.ToString()))
                                {
                                    RefreshSubFilterPillVisuals();
                                    RebuildInspectorList();
                                    FocusActiveInspectorIfNotTyping();
                                }
                            }
                        };
                        SubFilterPanel.Children.Add(btn);
                    }
                    if (SubFilterContainer != null)
                        SubFilterContainer.Visibility = Visibility.Visible;
                }
            }

            InspectorTitleText.Text = GetActiveInspectorTitle();
            Visibility nextVis = SubFilterContainer != null ? SubFilterContainer.Visibility : Visibility.Collapsed;
            if (IsLoaded && prevVis != nextVis)
                UpdateResponsiveLayout();
        }

        private void RefreshSubFilterPillVisuals()
        {
            if (SubFilterPanel == null) return;
            foreach (UIElement child in SubFilterPanel.Children)
            {
                Button btn = child as Button;
                if (btn != null && btn.Tag != null)
                    btn.Uid = _subFilterState.GetPillState(btn.Tag.ToString());
            }
        }

        private static StackPanel BuildScopeFilterContent(string label, int count, bool isActive)
        {
            StackPanel sp = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            // Lock horizontal width to SemiBold metrics via an invisible ghost TextBlock so
            // switching active scope chips (Normal <-> SemiBold) causes zero horizontal shift.
            Grid nameHost = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center
            };
            TextBlock ghostTb = new TextBlock
            {
                Text = label ?? "",
                FontWeight = FontWeights.SemiBold,
                Visibility = Visibility.Hidden,
                IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center
            };
            ghostTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");

            TextBlock nameTb = new TextBlock
            {
                Text = label ?? "",
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            nameTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            nameHost.Children.Add(ghostTb);
            nameHost.Children.Add(nameTb);

            TextBlock countTb = new TextBlock
            {
                Text = string.Format(" ({0})", count),
                FontWeight = FontWeights.Normal,
                Opacity = isActive ? 0.90 : 0.78,
                VerticalAlignment = VerticalAlignment.Center
            };
            countTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            countTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

            sp.Children.Add(nameHost);
            sp.Children.Add(countTb);
            return sp;
        }

        private void RebuildScopeBar()
        {
            if (ScopeBarBorder == null || ScopePillsPanel == null) return;

            int unknownCamCount;
            _detectedCameras = MediaScanner.CollectCameraModelSummaries(_allItems, IsOtherCategoryHidden(), out unknownCamCount);
            UpdateMultiCameraSplitControlVisibility();
            bool hasMultiSource = _activeSources != null && _activeSources.Count >= 2;
            bool hasMultiCamera = _detectedCameras.Count >= 2;

            if (!hasMultiSource && !hasMultiCamera)
            {
                _activeSourceFilter = "";
                _activeCameraFilter = "";
                _userChoseScopeDimension = false;
                ScopePillsPanel.Children.Clear();
                ScopeBarBorder.Visibility = Visibility.Collapsed;
                if (ScopeDimensionToggleBorder != null) ScopeDimensionToggleBorder.Visibility = Visibility.Collapsed;
                return;
            }

            // Pick valid dimension automatically unless user explicitly chose one and both exist
            if (hasMultiSource && hasMultiCamera)
            {
                if (!_userChoseScopeDimension)
                    _activeScopeDimension = "source";
            }
            else if (hasMultiSource)
            {
                _activeScopeDimension = "source";
            }
            else
            {
                _activeScopeDimension = "camera";
            }

            // Ensure only the active dimension filter can be populated (prevents conflicting cross-filters)
            if (_activeScopeDimension == "source")
            {
                _activeCameraFilter = "";
                bool srcValid = false;
                if (!string.IsNullOrEmpty(_activeSourceFilter))
                {
                    foreach (IngestSourceEntry s in _activeSources)
                    {
                        if (string.Equals(s.RootPath, _activeSourceFilter, StringComparison.OrdinalIgnoreCase))
                        {
                            srcValid = true;
                            break;
                        }
                    }
                }
                if (!srcValid) _activeSourceFilter = "";
            }
            else
            {
                _activeSourceFilter = "";
                bool camValid = string.IsNullOrEmpty(_activeCameraFilter)
                    || (string.Equals(_activeCameraFilter, "__UNKNOWN__", StringComparison.Ordinal) && unknownCamCount > 0);
                if (!camValid)
                {
                    foreach (CameraModelSummary cs in _detectedCameras)
                    {
                        if (string.Equals(cs.Model, _activeCameraFilter, StringComparison.OrdinalIgnoreCase))
                        {
                            camValid = true;
                            break;
                        }
                    }
                }
                if (!camValid) _activeCameraFilter = "";
            }

            if (ScopeDimensionToggleBorder != null)
            {
                ScopeDimensionToggleBorder.Visibility = (hasMultiSource && hasMultiCamera) ? Visibility.Visible : Visibility.Collapsed;
                bool prev = _isLoadingUi;
                _isLoadingUi = true;
                try
                {
                    if (ScopeDimSourceRadio != null) ScopeDimSourceRadio.IsChecked = (_activeScopeDimension == "source");
                    if (ScopeDimCameraRadio != null) ScopeDimCameraRadio.IsChecked = (_activeScopeDimension == "camera");
                }
                finally
                {
                    _isLoadingUi = prev;
                }
            }

            if (ScopeBarIconText != null)
                ScopeBarIconText.Text = (_activeScopeDimension == "camera") ? "\uE722" : "\uE88E";
            if (ScopeBarLabelText != null)
                ScopeBarLabelText.Text = (_activeScopeDimension == "camera") ? "拍摄设备" : "源卡视角";

            int totalVisible = 0;
            if (_allItems != null)
            {
                foreach (MediaItem it in _allItems)
                {
                    if (it != null && !IsHiddenOtherItem(it)) totalVisible++;
                }
            }

            ScopePillsPanel.Children.Clear();
            Style scopeBtnStyle = TryFindResource("ScopeFilterButtonStyle") as Style;

            // Chip 0: All
            bool isAllActive = !IsScopedViewActive();
            Button allBtn = new Button
            {
                Content = BuildScopeFilterContent("全部", totalVisible, isAllActive),
                Uid = isAllActive ? "included" : "normal",
                Style = scopeBtnStyle,
                Focusable = false,
                ToolTip = "显示全部已加载素材的统计卡片与明细"
            };
            allBtn.Click += delegate
            {
                ApplyScopeSelection(_activeScopeDimension, "");
            };
            ScopePillsPanel.Children.Add(allBtn);

            if (_activeScopeDimension == "source")
            {
                foreach (IngestSourceEntry src in _activeSources)
                {
                    IngestSourceEntry captured = src;
                    int visCnt = CountVisibleItemsForSource(captured.RootPath);
                    bool active = !string.IsNullOrEmpty(_activeSourceFilter)
                        && string.Equals(_activeSourceFilter, captured.RootPath, StringComparison.OrdinalIgnoreCase);
                    Button btn = new Button
                    {
                        Content = BuildScopeFilterContent(captured.DisplayLabel, visCnt, active),
                        Uid = active ? "included" : "normal",
                        Style = scopeBtnStyle,
                        Focusable = false,
                        ToolTip = captured.RootPath + "\n点击仅查看并统计此源卡素材（上方卡片与勾选将同步联动，不影响其他卡已选）"
                    };
                    btn.Click += delegate
                    {
                        string next = active ? "" : captured.RootPath;
                        ApplyScopeSelection("source", next);
                    };
                    ScopePillsPanel.Children.Add(btn);
                }
            }
            else
            {
                foreach (CameraModelSummary cs in _detectedCameras)
                {
                    CameraModelSummary captured = cs;
                    bool active = !string.IsNullOrEmpty(_activeCameraFilter)
                        && string.Equals(_activeCameraFilter, captured.Model, StringComparison.OrdinalIgnoreCase);
                    string displayName = FormatUtilities.FormatCameraModelDisplay(captured.Model);
                    if (string.IsNullOrEmpty(displayName)) displayName = captured.Model;
                    Button btn = new Button
                    {
                        Content = BuildScopeFilterContent(displayName, captured.Count, active),
                        Uid = active ? "included" : "normal",
                        Style = scopeBtnStyle,
                        Focusable = false,
                        ToolTip = displayName + "\n点击仅查看并统计此机身拍摄的素材（上方卡片与勾选将同步联动，不影响其他机型已选）"
                    };
                    btn.Click += delegate
                    {
                        string next = active ? "" : captured.Model;
                        ApplyScopeSelection("camera", next);
                    };
                    ScopePillsPanel.Children.Add(btn);
                }
                if (unknownCamCount > 0)
                {
                    bool active = string.Equals(_activeCameraFilter, "__UNKNOWN__", StringComparison.Ordinal);
                    Button unkBtn = new Button
                    {
                        Content = BuildScopeFilterContent("未标注机型", unknownCamCount, active),
                        Uid = active ? "included" : "normal",
                        Style = scopeBtnStyle,
                        Focusable = false,
                        ToolTip = "点击查看未携带机身 EXIF 信息的素材（如部分视频或外录文件）"
                    };
                    unkBtn.Click += delegate
                    {
                        string next = active ? "" : "__UNKNOWN__";
                        ApplyScopeSelection("camera", next);
                    };
                    ScopePillsPanel.Children.Add(unkBtn);
                }
            }

            ScopeBarBorder.Visibility = Visibility.Visible;
        }

        private void ScopeDimensionRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            string nextDim = (ScopeDimCameraRadio != null && ScopeDimCameraRadio.IsChecked == true) ? "camera" : "source";
            if (nextDim == _activeScopeDimension) return;
            _userChoseScopeDimension = true;
            _activeScopeDimension = nextDim;
            ApplyScopeSelection(nextDim, "");
        }

        private void ApplyScopeSelection(string dimension, string value)
        {
            if (dimension == "camera")
            {
                _activeScopeDimension = "camera";
                _activeSourceFilter = "";
                _activeCameraFilter = value ?? "";
            }
            else
            {
                _activeScopeDimension = "source";
                _activeCameraFilter = "";
                _activeSourceFilter = value ?? "";
            }

            RebuildScopedStatsFromItems();

            // If currently active category has zero items in the newly chosen scope, switch smoothly to AllScope
            if (!string.Equals(_activeCategory, MediaCategories.AllScope, StringComparison.Ordinal) && !HasCategoryItems(_activeCategory))
            {
                _activeCategory = MediaCategories.AllScope;
                _subFilterState.Reset();
            }

            RebuildScopeBar();
            RebuildActiveSourcesChips();
            RebuildCategoryCards();
            RebuildSubFilterPills();
            RebuildInspectorList();
            UpdateSelectionSummaries();
            FocusActiveInspectorIfNotTyping();
        }

        private List<MediaItem> GetSortedAllItems(string sortMode)
        {
            if (_sortedAllItemsVersion == _allItemsVersion
                && string.Equals(_sortedAllItemsMode, sortMode, StringComparison.Ordinal)
                && _sortedAllItems != null)
            {
                return _sortedAllItems;
            }

            List<MediaItem> copy = (_allItems != null && _allItems.Count > 0)
                ? new List<MediaItem>(_allItems)
                : new List<MediaItem>();

            copy.Sort(delegate(MediaItem a, MediaItem b)
            {
                int cmp;
                if (sortMode == "name_desc")
                    cmp = string.Compare(b.FileName, a.FileName, StringComparison.OrdinalIgnoreCase);
                else if (sortMode == "flag_desc")
                    cmp = b.FlagSortScore.CompareTo(a.FlagSortScore);
                else if (sortMode == "flag_asc")
                    cmp = a.FlagSortScore.CompareTo(b.FlagSortScore);
                else if (sortMode == "date_asc")
                    cmp = a.ShootTime.CompareTo(b.ShootTime);
                else if (sortMode == "date_desc")
                    cmp = b.ShootTime.CompareTo(a.ShootTime);
                else if (sortMode == "size_desc")
                    cmp = b.SizeBytes.CompareTo(a.SizeBytes);
                else if (sortMode == "size_asc")
                    cmp = a.SizeBytes.CompareTo(b.SizeBytes);
                else
                    cmp = string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);

                if (cmp != 0) return cmp;
                return string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
            });

            _sortedAllItems = copy;
            _sortedAllItemsVersion = _allItemsVersion;
            _sortedAllItemsMode = sortMode;
            return copy;
        }

        private void RebuildInspectorList()
        {
            string query = InspectorSearchBox != null ? InspectorSearchBox.Text.Trim() : "";
            bool onlySelected = OnlySelectedFilterCheck != null && OnlySelectedFilterCheck.IsChecked == true;
            bool onlyFlagged = OnlyFlaggedFilterCheck != null && OnlyFlaggedFilterCheck.IsChecked == true;
            bool onlyErrors = OnlyErrorsFilterCheck != null && OnlyErrorsFilterCheck.IsChecked == true;
            bool isAllScope = string.Equals(_activeCategory, MediaCategories.AllScope, StringComparison.Ordinal);
            string normSourceFilter = !string.IsNullOrEmpty(_activeSourceFilter)
                ? IngestSourceEntry.NormalizeSourceKey(_activeSourceFilter)
                : "";
            string sortMode = NormalizeSortMode(_activeSortMode);
            List<MediaItem> sortedSource = GetSortedAllItems(sortMode);
            List<MediaItem> matches = new List<MediaItem>(sortedSource.Count);

            foreach (MediaItem it in sortedSource)
            {
                if (IsHiddenOtherItem(it))
                    continue;
                if (!isAllScope && !string.Equals(it.Category, _activeCategory, StringComparison.Ordinal))
                    continue;
                if (onlySelected && !it.IsSelected)
                    continue;
                if (onlyFlagged && !it.IsStarOrProtected)
                    continue;
                if (onlyErrors && !it.HasCopyError)
                    continue;
                if (string.Equals(_activeVerifyStateFilter, "missing", StringComparison.Ordinal) &&
                    it.TargetVerifyState != TargetVerifyState.Missing)
                    continue;
                if (string.Equals(_activeVerifyStateFilter, "matched", StringComparison.Ordinal) &&
                    it.TargetVerifyState != TargetVerifyState.Matched)
                    continue;
                if (string.Equals(_activeVerifyStateFilter, "conflict", StringComparison.Ordinal) &&
                    it.TargetVerifyState != TargetVerifyState.Conflict)
                    continue;
                if (string.Equals(_activeOrientationFilter, "portrait", StringComparison.OrdinalIgnoreCase) && !it.IsPortrait)
                    continue;
                if (string.Equals(_activeOrientationFilter, "landscape", StringComparison.OrdinalIgnoreCase) && !it.IsLandscape)
                    continue;
                if (!string.IsNullOrEmpty(normSourceFilter))
                {
                    string itemSrc = IngestSourceEntry.NormalizeSourceKey(it.SourceRoot);
                    if (!string.Equals(itemSrc, normSourceFilter, StringComparison.OrdinalIgnoreCase))
                        continue;
                }
                if (!string.IsNullOrEmpty(_activeCameraFilter))
                {
                    string cam = (it.CameraModel ?? "").Trim();
                    if (string.Equals(_activeCameraFilter, "__UNKNOWN__", StringComparison.Ordinal))
                    {
                        if (!string.IsNullOrEmpty(cam)) continue;
                    }
                    else if (!string.Equals(cam, _activeCameraFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }
                if (!_subFilterState.Matches(it.Subcategory))
                    continue;
                if (!string.IsNullOrEmpty(query))
                {
                    bool hit = (it.FileName != null && it.FileName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (it.SourcePath != null && it.SourcePath.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (it.TargetRelativePathPreview != null && it.TargetRelativePathPreview.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (it.DisplayCategoryTag != null && it.DisplayCategoryTag.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (it.BadgeSummary != null && it.BadgeSummary.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (it.Subcategory != null && it.Subcategory.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (it.VideoCodec != null && it.VideoCodec.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (it.ExifSummary != null && it.ExifSummary.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (it.LensModel != null && it.LensModel.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (it.RatingLockBadge != null && it.RatingLockBadge.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (!hit) continue;
                }
                matches.Add(it);
            }

            UpdateListHeaderSortIndicators(sortMode);

            _filteredItems = matches;
            _inspectorDataVersion++;
            if (_focusedInspectorItem != null && !_filteredItems.Contains(_focusedInspectorItem))
            {
                _focusedInspectorItem.IsKeyboardFocused = false;
                _focusedInspectorItem = null;
            }
            if (_selectionAnchorItem != null && !_filteredItems.Contains(_selectionAnchorItem))
            {
                _selectionAnchorItem = null;
            }

            if (_filteredItems.Count == 0)
            {
                ReleaseAllInspectorViewSources();
            }
            else
            {
                if (!IsGridViewActive())
                    PrepareListColumnWidthsForSwitch();
                BindActiveInspectorViewIfNeeded(false);
            }

            UpdateListHeaderSelectAllState();

            // Defer visible thumbnail sweep slightly so WPF paints the newly switched category immediately
            // without worker-thread dispatcher contention; already-decoded thumbnails display on frame 1.
            if (_filteredItems.Count > 0 && !_isClosingApp)
                ScheduleVisibleThumbnailsRefresh(25);

            UpdateInspectorEmptyState();
        }

        private void SetScanIndeterminateBarActive(bool active)
        {
            if (EmptyStateScanIndeterminateTrack == null || EmptyStateScanIndeterminateTranslate == null)
                return;

            if (active)
            {
                EmptyStateScanIndeterminateTrack.Visibility = Visibility.Visible;
                if (!_scanIndeterminateActive)
                {
                    _scanIndeterminateActive = true;
                    DoubleAnimation sweep = new DoubleAnimation(-76.0, 214.0, new Duration(TimeSpan.FromSeconds(1.25)));
                    sweep.RepeatBehavior = RepeatBehavior.Forever;
                    PowerEase ease = new PowerEase();
                    ease.Power = 2.0;
                    ease.EasingMode = EasingMode.EaseInOut;
                    sweep.EasingFunction = ease;
                    EmptyStateScanIndeterminateTranslate.BeginAnimation(TranslateTransform.XProperty, sweep);
                }
            }
            else
            {
                if (_scanIndeterminateActive)
                {
                    _scanIndeterminateActive = false;
                    EmptyStateScanIndeterminateTranslate.BeginAnimation(TranslateTransform.XProperty, null);
                    EmptyStateScanIndeterminateTranslate.X = -76.0;
                }
                EmptyStateScanIndeterminateTrack.Visibility = Visibility.Collapsed;
            }
        }

        private void SetScanSpinnerActive(bool active)
        {
            if (active)
            {
                if (EmptyStateIconText != null) EmptyStateIconText.Visibility = Visibility.Collapsed;
                if (EmptyStateScanSpinner != null) EmptyStateScanSpinner.Visibility = Visibility.Visible;
                if (EmptyStateScanProgressHost != null) EmptyStateScanProgressHost.Visibility = Visibility.Visible;

                if (!_scanSpinnerActive)
                {
                    _scanSpinnerActive = true;
                    if (EmptyStateSpinnerRotate != null)
                    {
                        DoubleAnimation innerSpin = new DoubleAnimation(0.0, 360.0, new Duration(TimeSpan.FromSeconds(1.15)));
                        innerSpin.RepeatBehavior = RepeatBehavior.Forever;
                        EmptyStateSpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, innerSpin);
                    }
                    if (EmptyStateOuterArcRotate != null)
                    {
                        DoubleAnimation outerSpin = new DoubleAnimation(0.0, 360.0, new Duration(TimeSpan.FromSeconds(1.65)));
                        outerSpin.RepeatBehavior = RepeatBehavior.Forever;
                        EmptyStateOuterArcRotate.BeginAnimation(RotateTransform.AngleProperty, outerSpin);
                    }
                }
            }
            else
            {
                if (_scanSpinnerActive)
                {
                    _scanSpinnerActive = false;
                    if (EmptyStateSpinnerRotate != null)
                    {
                        EmptyStateSpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                        EmptyStateSpinnerRotate.Angle = 0.0;
                    }
                    if (EmptyStateOuterArcRotate != null)
                    {
                        EmptyStateOuterArcRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                        EmptyStateOuterArcRotate.Angle = 0.0;
                    }
                }
                SetScanIndeterminateBarActive(false);
                if (EmptyStateScanProgressBar != null)
                {
                    EmptyStateScanProgressBar.Visibility = Visibility.Collapsed;
                    EmptyStateScanProgressBar.Value = 0;
                }
                if (EmptyStateScanProgressHost != null) EmptyStateScanProgressHost.Visibility = Visibility.Collapsed;
                if (EmptyStateScanSpinner != null) EmptyStateScanSpinner.Visibility = Visibility.Collapsed;
                if (EmptyStateIconText != null) EmptyStateIconText.Visibility = Visibility.Visible;
            }
        }

        private void UpdateScanOverlayProgress(int count, int total, string stage, int sourceCount)
        {
            if (!_isScanning || _isSilentRescan || EmptyStateDescText == null) return;
            bool isMulti = sourceCount >= 2;

            if (stage == "init")
            {
                EmptyStateDescText.Text = isMulti
                    ? string.Format("正在并行读取 {0} 张存储卡的文件目录与元数据，请稍候。", sourceCount)
                    : "正在高速读取 NEF MakerNote、视频编码、时长与配对语音文件，请稍候。";
                if (EmptyStateScanProgressBar != null) EmptyStateScanProgressBar.Visibility = Visibility.Collapsed;
                SetScanIndeterminateBarActive(true);
            }
            else if (stage == "discover" || total <= 0)
            {
                EmptyStateDescText.Text = isMulti
                    ? string.Format("正在并行枚举 {0} 个源（已发现 {1} 个文件）...", sourceCount, count)
                    : string.Format("正在枚举存储卡目录（已发现 {0} 个文件）...", count);
                if (EmptyStateScanProgressBar != null) EmptyStateScanProgressBar.Visibility = Visibility.Collapsed;
                SetScanIndeterminateBarActive(true);
            }
            else
            {
                SetScanIndeterminateBarActive(false);
                if (EmptyStateScanProgressBar != null)
                {
                    EmptyStateScanProgressBar.Maximum = total;
                    EmptyStateScanProgressBar.Value = Math.Min(total, Math.Max(0, count));
                    EmptyStateScanProgressBar.Visibility = Visibility.Visible;
                }
                EmptyStateDescText.Text = isMulti
                    ? string.Format("正在并行解析 {0} 个源元数据：{1} / {2}...", sourceCount, count, total)
                    : string.Format("正在高速解析元数据：{0} / {1}...", count, total);
            }
        }

        private void UpdateInspectorEmptyState()
        {
            if (InspectorEmptyStatePanel == null) return;
            bool hasFiltered = (_filteredItems != null && _filteredItems.Count > 0);
            bool showScanOverlay = _isScanning && !_isSilentRescan;

            if (!showScanOverlay && hasFiltered)
            {
                SetScanSpinnerActive(false);
                if (InspectorEmptyStateScrim != null) InspectorEmptyStateScrim.Visibility = Visibility.Collapsed;
                InspectorEmptyStatePanel.Visibility = Visibility.Collapsed;
                return;
            }

            if (InspectorEmptyStateScrim != null)
                InspectorEmptyStateScrim.Visibility = (showScanOverlay && hasFiltered) ? Visibility.Visible : Visibility.Collapsed;
            InspectorEmptyStatePanel.Visibility = Visibility.Visible;
            if (showScanOverlay)
            {
                bool isMulti = (_activeSources != null && _activeSources.Count >= 2);
                EmptyStateTitleText.Text = isMulti ? "正在并行扫描多张存储卡与元数据..." : "正在扫描存储卡与元数据...";
                if (!_scanSpinnerActive)
                {
                    EmptyStateDescText.Text = isMulti
                        ? string.Format("正在并行读取 {0} 张存储卡的文件目录与元数据，请稍候。", _activeSources.Count)
                        : "正在高速读取 NEF MakerNote、视频编码、时长与配对语音文件，请稍候。";
                }
                EmptyStateActionBtn.Visibility = Visibility.Collapsed;
                SetScanSpinnerActive(true);
                return;
            }

            SetScanSpinnerActive(false);

            if (_allItems == null || _allItems.Count == 0)
            {
                if (!string.IsNullOrEmpty(_activeSourceDir))
                {
                    EmptyStateIconText.Text = "\uE8B7";
                    EmptyStateTitleText.Text = "当前文件夹内未发现文件";
                    EmptyStateDescText.Text = "所选目录为空或无可访问文件，可重新选择存储卡或直接拖入其他文件夹。";
                    EmptyStateActionBtn.Content = "选择其他文件夹...";
                }
                else
                {
                    EmptyStateIconText.Text = "\uE8B7";
                    EmptyStateTitleText.Text = "等待导入存储卡或拍摄文件夹";
                    EmptyStateDescText.Text = "将存储卡或文件夹直接拖放到窗口内，或点击下方按钮选择目录开始扫描与分拣。";
                    EmptyStateActionBtn.Content = "选择文件夹扫描...";
                }
                EmptyStateActionBtn.Tag = "browse";
                EmptyStateActionBtn.Visibility = Visibility.Visible;
                return;
            }

            int visibleTotalCount = 0;
            int hiddenOtherTotalCount = 0;
            int hiddenEssentialOrRawCount = 0;
            for (int i = 0; i < _allItems.Count; i++)
            {
                MediaItem it = _allItems[i];
                if (it == null) continue;
                if (IsHiddenOtherItem(it))
                {
                    hiddenOtherTotalCount++;
                    string ext = IOPath.GetExtension(it.FileName ?? "");
                    if (MediaScanner.IsEssentialOtherMedia(it) || MediaScanner.IsOtherBrandRawExtension(ext))
                        hiddenEssentialOrRawCount++;
                }
                else
                {
                    visibleTotalCount++;
                }
            }

            if (visibleTotalCount == 0 && hiddenOtherTotalCount > 0)
            {
                EmptyStateIconText.Text = "\uED1A";
                EmptyStateTitleText.Text = string.Format("卡内未发现主力拍摄素材（已隐藏 {0} 个其他文件）", hiddenOtherTotalCount);
                EmptyStateDescText.Text = hiddenEssentialOrRawCount > 0
                    ? string.Format("当前已开启「隐藏『其他文件』卡片」，其中包含 {0} 个其他品牌 RAW、独立音视频或附属文件，均已按设置隐藏且不会纳入归档。", hiddenEssentialOrRawCount)
                    : "当前已开启「隐藏『其他文件』卡片」，卡内杂项/其他文件已按设置隐藏且不会纳入归档。如需查看可点击下方按钮临时显示。";
                EmptyStateActionBtn.Content = "显示「其他文件」";
                EmptyStateActionBtn.Tag = "show_hidden_other";
                EmptyStateActionBtn.Visibility = Visibility.Visible;
                return;
            }

            bool isAllScope = string.Equals(_activeCategory, MediaCategories.AllScope, StringComparison.Ordinal);
            CategoryStats activeStats = (!isAllScope && _stats != null && _stats.ContainsKey(_activeCategory))
                ? _stats[_activeCategory]
                : null;
            if (!isAllScope && (activeStats == null || activeStats.Count == 0))
            {
                EmptyStateIconText.Text = "\uE8F1";
                EmptyStateTitleText.Text = string.Format("「{0}」分类下暂无素材", GetCategoryTitle(_activeCategory));
                EmptyStateDescText.Text = "当前目录未包含此类文件，可点击上方有数字标记的卡片或切换至「卡内全部文件」。";
                EmptyStateActionBtn.Content = "查看卡内全部文件";
                EmptyStateActionBtn.Tag = "show_all";
                EmptyStateActionBtn.Visibility = Visibility.Visible;
                return;
            }

            EmptyStateIconText.Text = "\uE71C";
            EmptyStateTitleText.Text = "当前筛选条件下无匹配文件";
            EmptyStateDescText.Text = "搜索关键词、子分类标签或「仅看 ★/锁 / 仅看已选」过滤掉了所有条目。";
            EmptyStateActionBtn.Content = "重置筛选条件";
            EmptyStateActionBtn.Tag = "reset_filter";
            EmptyStateActionBtn.Visibility = Visibility.Visible;
        }

        private void EmptyStateActionBtn_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string action = btn != null && btn.Tag != null ? btn.Tag.ToString() : "";
            if (action == "browse")
            {
                BrowseSourceBtn_Click(sender, e);
            }
            else if (action == "show_hidden_other")
            {
                if (IsOtherCategoryHidden() && _settings != null)
                {
                    _settings.HideOtherCategoryCard = false;
                    SettingsStore.Save(_settings);
                    _isLoadingUi = true;
                    try
                    {
                        if (HideOtherCategoryCardToggle != null)
                            HideOtherCategoryCardToggle.IsChecked = false;
                    }
                    finally
                    {
                        _isLoadingUi = false;
                    }
                    RebuildScopedStatsFromItems();
                    RebuildScopeBar();
                    RebuildActiveSourcesChips();
                    RebuildCategoryCards();
                    RebuildSubFilterPills();
                    UpdateSourceStatusHintText();
                    RecomputeStatsFromItems();
                    UpdateNonNikonNoticeBanner(false);
                }
                ActivateCategoryInspector(MediaCategories.Other);
            }
            else if (action == "show_all")
            {
                ActivateCategoryInspector(MediaCategories.AllScope);
            }
            else if (action == "reset_filter")
            {
                _subFilterState.Reset();
                _activeSourceFilter = "";
                _activeCameraFilter = "";
                _activeOrientationFilter = "";
                _activeVerifyStateFilter = "all";
                if (_searchDebounceTimer != null) _searchDebounceTimer.Stop();
                _isLoadingUi = true;
                try
                {
                    if (InspectorSearchBox != null) InspectorSearchBox.Text = "";
                    if (InspectorSearchPlaceholder != null) InspectorSearchPlaceholder.Visibility = Visibility.Visible;
                    if (OnlyFlaggedFilterCheck != null) OnlyFlaggedFilterCheck.IsChecked = false;
                    if (OnlySelectedFilterCheck != null) OnlySelectedFilterCheck.IsChecked = false;
                    if (OnlyErrorsFilterCheck != null) OnlyErrorsFilterCheck.IsChecked = false;
                    if (OrientAllRadio != null) OrientAllRadio.IsChecked = true;
                    if (OrientLandscapeRadio != null) OrientLandscapeRadio.IsChecked = false;
                    if (OrientPortraitRadio != null) OrientPortraitRadio.IsChecked = false;
                    if (VerifyFilterAllRadio != null) VerifyFilterAllRadio.IsChecked = true;
                    if (VerifyFilterMissingRadio != null) VerifyFilterMissingRadio.IsChecked = false;
                    if (VerifyFilterMatchedRadio != null) VerifyFilterMatchedRadio.IsChecked = false;
                    if (VerifyFilterConflictRadio != null) VerifyFilterConflictRadio.IsChecked = false;
                }
                finally
                {
                    _isLoadingUi = false;
                }
                RebuildScopedStatsFromItems();
                RebuildScopeBar();
                RebuildActiveSourcesChips();
                RebuildCategoryCards();
                RebuildSubFilterPills();
                UpdateSelectionSummaries();
                UpdateInspectorFilterButtonVisual();
                RebuildInspectorList();
            }
        }

        private bool IsGridViewActive()
        {
            return !string.Equals(_settings.InspectorViewMode, "list", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsSmallGridViewActive()
        {
            return string.Equals(_settings.InspectorViewMode, "small", StringComparison.OrdinalIgnoreCase);
        }

        private ScrollViewer GetActiveGridBox()
        {
            return IsSmallGridViewActive() ? InspectorSmallGridBox : InspectorGridBox;
        }

        private VirtualizingTilePanel GetActiveTilePanel()
        {
            return IsSmallGridViewActive() ? InspectorSmallTilePanel : InspectorLargeTilePanel;
        }

        private InspectorItemCallbacks _inspectorItemCallbacks;

        private void InitializeInspectorPanels()
        {
            _inspectorItemCallbacks = new InspectorItemCallbacks
            {
                RequestThumbnail = RequestThumbnailIfNeeded,
                CardLeftDown = HandleThumbCardLeftDown,
                CardRightUp = HandleThumbCardRightUp,
                CheckBadgeLeftDown = HandleThumbCardCheckBadgeLeftDown,
                RevealInExplorer = RevealMediaItemInExplorer,
                OpenInNxStudio = OpenMediaItemInNxStudio,
                IsNxStudioConfigured = delegate
                {
                    string cfgPath = _settings != null ? _settings.NxStudioExePath : "";
                    return !string.IsNullOrEmpty(NxStudioBridge.ResolveConfiguredExePath(cfgPath));
                },
                IsCopying = delegate { return _isCopying; },
                ListRowLeftDown = HandleListRowLeftDown,
                ListRowDoubleClick = HandleListRowDoubleClick,
                ListRowRightUp = HandleListRowRightUp,
                ListThumbLeftDown = HandleListThumbLeftDown,
                ListRowCheckBoxToggled = HandleListRowCheckBoxToggled
            };

            if (InspectorLargeTilePanel != null)
            {
                InspectorLargeTilePanel.CardFactory = delegate
                {
                    return new ThumbTileCard(false, _inspectorItemCallbacks);
                };
            }
            if (InspectorSmallTilePanel != null)
            {
                InspectorSmallTilePanel.CardFactory = delegate
                {
                    return new ThumbTileCard(true, _inspectorItemCallbacks);
                };
            }
            if (InspectorListPanel != null)
            {
                InspectorListPanel.RowFactory = delegate
                {
                    return new InspectorListRow(_inspectorItemCallbacks);
                };
            }
        }

        private void ReleaseAllInspectorViewSources()
        {
            if (InspectorLargeTilePanel != null) InspectorLargeTilePanel.ReleaseItemReferences();
            if (InspectorSmallTilePanel != null) InspectorSmallTilePanel.ReleaseItemReferences();
            if (InspectorListPanel != null) InspectorListPanel.ReleaseItemReferences();
            _largeGridBoundVersion = -1;
            _smallGridBoundVersion = -1;
            _listViewBoundVersion = -1;
        }

        private void ReleaseInactiveInspectorViewSources()
        {
            bool isGrid = IsGridViewActive();
            bool isSmall = IsSmallGridViewActive();
            if (!(isGrid && !isSmall) && InspectorLargeTilePanel != null)
            {
                InspectorLargeTilePanel.ReleaseItemReferences();
                _largeGridBoundVersion = -1;
            }
            if (!(isGrid && isSmall) && InspectorSmallTilePanel != null)
            {
                InspectorSmallTilePanel.ReleaseItemReferences();
                _smallGridBoundVersion = -1;
            }
            if (isGrid && InspectorListPanel != null)
            {
                InspectorListPanel.ReleaseItemReferences();
                _listViewBoundVersion = -1;
            }
        }

        private void BindActiveInspectorViewIfNeeded(bool forceRebind)
        {
            bool isGrid = IsGridViewActive();
            bool isSmall = IsSmallGridViewActive();
            if (isGrid && !isSmall)
            {
                if (InspectorLargeTilePanel != null &&
                    (forceRebind || _largeGridBoundVersion != _inspectorDataVersion || !ReferenceEquals(InspectorLargeTilePanel.ItemsSource, _filteredItems)))
                {
                    InspectorLargeTilePanel.SetItemsSource(_filteredItems, true);
                    _largeGridBoundVersion = _inspectorDataVersion;
                }
            }
            else if (isGrid && isSmall)
            {
                if (InspectorSmallTilePanel != null &&
                    (forceRebind || _smallGridBoundVersion != _inspectorDataVersion || !ReferenceEquals(InspectorSmallTilePanel.ItemsSource, _filteredItems)))
                {
                    InspectorSmallTilePanel.SetItemsSource(_filteredItems, true);
                    _smallGridBoundVersion = _inspectorDataVersion;
                }
            }
            else if (InspectorListPanel != null)
            {
                bool needRebind = forceRebind
                    || _listViewBoundVersion != _inspectorDataVersion
                    || !ReferenceEquals(InspectorListPanel.ItemsSource, _filteredItems);
                if (needRebind)
                {
                    InspectorListPanel.SetItemsSource(_filteredItems, true);
                    _listViewBoundVersion = _inspectorDataVersion;
                }
            }
        }

        private void PrepareListColumnWidthsForSwitch()
        {
            if (ColListSelect == null || ColListTarget == null) return;
            double availW = 0.0;
            bool fromViewport = false;
            if (InspectorListScrollViewer != null && InspectorListView != null && InspectorListView.IsVisible && InspectorListScrollViewer.ViewportWidth > 100.0)
            {
                availW = InspectorListScrollViewer.ViewportWidth;
                fromViewport = true;
            }
            if (availW <= 100.0 && InspectorViewportHost != null && InspectorViewportHost.ActualWidth > 100.0)
            {
                availW = InspectorViewportHost.ActualWidth;
                bool likelyScrollbar = _filteredItems != null && _filteredItems.Count > 10;
                fromViewport = !likelyScrollbar;
            }
            else if (availW <= 100.0 && RightColumnGrid != null && RightColumnGrid.ActualWidth > 100.0)
            {
                availW = Math.Max(480.0, RightColumnGrid.ActualWidth - 24.0);
                fromViewport = false;
            }
            if (availW > 100.0)
                ApplyListColumnWidthsImmediate(availW, false, fromViewport);
        }

        private void ScheduleAsyncSettingsSave()
        {
            if (_isSmokeMode || _isUninstallCleanupExit || _settings == null) return;
            SettingsStore.SaveAsyncCoalesced(_settings);
        }

        private void UpdateInspectorViewModeVisual()
        {
            bool isGrid = IsGridViewActive();
            bool isSmall = IsSmallGridViewActive();
            if (InspectorGridBox != null)
                InspectorGridBox.Visibility = (isGrid && !isSmall) ? Visibility.Visible : Visibility.Collapsed;
            if (InspectorSmallGridBox != null)
                InspectorSmallGridBox.Visibility = (isGrid && isSmall) ? Visibility.Visible : Visibility.Collapsed;
            if (InspectorListView != null)
                InspectorListView.Visibility = isGrid ? Visibility.Collapsed : Visibility.Visible;
        }

        private void InvalidateTilePanelMetrics()
        {
            bool isGrid = IsGridViewActive();
            bool isSmall = IsSmallGridViewActive();
            if (InspectorLargeTilePanel != null)
            {
                if (isGrid && !isSmall)
                    InspectorLargeTilePanel.InvalidateTileMetrics();
                else
                    InspectorLargeTilePanel.MarkMetricsPending();
            }
            if (InspectorSmallTilePanel != null)
            {
                if (isGrid && isSmall)
                    InspectorSmallTilePanel.InvalidateTileMetrics();
                else
                    InspectorSmallTilePanel.MarkMetricsPending();
            }
        }

        private static T FindVisualChild<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                T match = child as T;
                if (match != null) return match;
                T nested = FindVisualChild<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private static bool CanScrollViewerScrollInDirection(ScrollViewer sv, int wheelDelta)
        {
            if (sv == null || wheelDelta == 0) return false;
            if (sv.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled) return false;
            if (sv.ScrollableHeight <= 0.01) return false;
            // wheelDelta > 0 scrolls up (decreases VerticalOffset); wheelDelta < 0 scrolls down (increases VerticalOffset)
            if (wheelDelta > 0) return sv.VerticalOffset > 0.01;
            return sv.VerticalOffset < sv.ScrollableHeight - 0.01;
        }

        private static bool HasScrollableDescendant(ScrollViewer outer, DependencyObject source, int wheelDelta)
        {
            DependencyObject cur = source;
            while (cur != null && !ReferenceEquals(cur, outer))
            {
                ScrollViewer innerSv = cur as ScrollViewer;
                if (innerSv != null && CanScrollViewerScrollInDirection(innerSv, wheelDelta))
                    return true;
                DependencyObject parent = null;
                if (cur is Visual || cur is System.Windows.Media.Media3D.Visual3D)
                    parent = VisualTreeHelper.GetParent(cur);
                if (parent == null)
                    parent = LogicalTreeHelper.GetParent(cur);
                cur = parent;
            }
            return false;
        }

        private static void ApplyGentleVerticalWheel(ScrollViewer sv, MouseWheelEventArgs e, double pixelsPerNotch)
        {
            if (sv == null || e == null || e.Delta == 0) return;
            if (!CanScrollViewerScrollInDirection(sv, e.Delta)) return;

            double deltaPx = -(e.Delta / 120.0) * pixelsPerNotch;
            double nextOffset = Math.Max(0.0, Math.Min(sv.ScrollableHeight, sv.VerticalOffset + deltaPx));
            sv.ScrollToVerticalOffset(nextOffset);
            e.Handled = true;
        }

        private void InspectorGridBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer ?? GetActiveGridBox();
            double step = IsSmallGridViewActive() ? 36.0 : 48.0;
            ApplyGentleVerticalWheel(sv, e, step);
        }

        private void InspectorListView_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer ?? InspectorListScrollViewer;
            ApplyGentleVerticalWheel(sv, e, VirtualizingListPanel.DefaultRowStride * 3.0);
        }

        private void GentleScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer;
            if (sv == null || e == null || e.Delta == 0) return;
            // Never steal wheel input from a nested scrollable viewer (e.g., InspectorGridBox / ListView / LogTextBox)
            // while that inner viewer still has room to scroll in the requested direction.
            if (HasScrollableDescendant(sv, e.OriginalSource as DependencyObject, e.Delta))
                return;
            ApplyGentleVerticalWheel(sv, e, 30.0);
        }

        private void PopupScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer;
            if (sv == null || e == null || e.Delta == 0) return;
            ApplyGentleVerticalWheel(sv, e, 30.0);
            // Always swallow wheel events inside popups so scrolling never leaks through the logical tree into MainWindow.
            e.Handled = true;
        }

        private void RestoreFocusedItemAndControl(bool returnKeyboardFocus)
        {
            if (_focusedInspectorItem != null && _filteredItems != null && _filteredItems.Contains(_focusedInspectorItem))
            {
                MediaItem keepFocus = _focusedInspectorItem;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(delegate
                {
                    if (!_isClosingApp && ReferenceEquals(_focusedInspectorItem, keepFocus))
                        ScrollInspectorItemIntoView(keepFocus);
                }));
            }
            if (returnKeyboardFocus)
                FocusActiveInspectorIfNotTyping();
        }

        private void ViewModeRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            string nextMode = "grid";
            if (ViewModeSmallRadio != null && ViewModeSmallRadio.IsChecked == true)
                nextMode = "small";
            else if (ViewModeListRadio != null && ViewModeListRadio.IsChecked == true)
                nextMode = "list";
            if (string.Equals(_settings.InspectorViewMode, nextMode, StringComparison.OrdinalIgnoreCase))
                return;

            _settings.InspectorViewMode = nextMode;
            ScheduleAsyncSettingsSave();

            if (!IsGridViewActive())
                PrepareListColumnWidthsForSwitch();

            if (_filteredItems != null && _filteredItems.Count > 0)
                BindActiveInspectorViewIfNeeded(false);

            UpdateInspectorViewModeVisual();
            RestoreFocusedItemAndControl(true);

            if (_filteredItems != null && _filteredItems.Count > 0 && !_isClosingApp)
                ScheduleVisibleThumbnailsRefresh(35);
        }

        private void OnlySelectedFilterCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            UpdateInspectorFilterButtonVisual();
            RebuildInspectorList();
            bool popupOpen = InspectorFilterPopup != null && InspectorFilterPopup.IsOpen;
            RestoreFocusedItemAndControl(!popupOpen);
        }

        private void InspectorFilterBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAllPopupsExcept(InspectorFilterPopup);
            if (InspectorFilterPopup == null) return;
            if (InspectorFilterPopup.IsOpen)
            {
                InspectorFilterPopup.IsOpen = false;
                return;
            }
            if ((DateTime.UtcNow - _inspectorFilterPopupClosedUtc).TotalMilliseconds < 220)
                return;
            UpdateInspectorFilterPopupOffset();
            InspectorFilterPopup.IsOpen = true;
        }

        private void InspectorFilterPopup_Closed(object sender, EventArgs e)
        {
            _inspectorFilterPopupClosedUtc = DateTime.UtcNow;
            FocusActiveInspectorIfNotTyping();
        }

        private void ResetInspectorFiltersBtn_Click(object sender, RoutedEventArgs e)
        {
            _activeSourceFilter = "";
            _activeCameraFilter = "";
            _activeOrientationFilter = "";
            _activeVerifyStateFilter = "all";
            _subFilterState.Reset();
            if (_searchDebounceTimer != null) _searchDebounceTimer.Stop();
            _isLoadingUi = true;
            try
            {
                if (InspectorSearchBox != null) InspectorSearchBox.Text = "";
                if (OnlyFlaggedFilterCheck != null) OnlyFlaggedFilterCheck.IsChecked = false;
                if (OnlySelectedFilterCheck != null) OnlySelectedFilterCheck.IsChecked = false;
                if (OnlyErrorsFilterCheck != null) OnlyErrorsFilterCheck.IsChecked = false;
                if (OrientAllRadio != null) OrientAllRadio.IsChecked = true;
                if (OrientLandscapeRadio != null) OrientLandscapeRadio.IsChecked = false;
                if (OrientPortraitRadio != null) OrientPortraitRadio.IsChecked = false;
                if (VerifyFilterAllRadio != null) VerifyFilterAllRadio.IsChecked = true;
                if (VerifyFilterMissingRadio != null) VerifyFilterMissingRadio.IsChecked = false;
                if (VerifyFilterMatchedRadio != null) VerifyFilterMatchedRadio.IsChecked = false;
                if (VerifyFilterConflictRadio != null) VerifyFilterConflictRadio.IsChecked = false;
            }
            finally
            {
                _isLoadingUi = false;
            }
            if (InspectorFilterPopup != null) InspectorFilterPopup.IsOpen = false;
            RebuildScopedStatsFromItems();
            RebuildScopeBar();
            RebuildActiveSourcesChips();
            RebuildCategoryCards();
            RebuildSubFilterPills();
            UpdateSelectionSummaries();
            UpdateInspectorFilterButtonVisual();
            RebuildInspectorList();
            RestoreFocusedItemAndControl(true);
        }

        private void OrientationFilterRadio_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            RadioButton rb = sender as RadioButton;
            if (rb == null || rb.IsChecked != true) return;
            _activeOrientationFilter = (rb.Tag != null) ? rb.Tag.ToString() : "";
            UpdateInspectorFilterButtonVisual();
            RebuildInspectorList();
            bool popupOpen = InspectorFilterPopup != null && InspectorFilterPopup.IsOpen;
            RestoreFocusedItemAndControl(!popupOpen);
        }

        private void ThumbFitRadio_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            RadioButton rb = sender as RadioButton;
            if (rb == null || rb.IsChecked != true) return;
            string mode = (rb.Tag != null) ? rb.Tag.ToString() : "contain";
            _settings.ThumbnailFitMode = IngestSettings.NormalizeThumbnailFitMode(mode);
            ScheduleAsyncSettingsSave();
            ApplyThumbnailFitModeVisual();
        }

        private void ApplyThumbnailFitModeVisual()
        {
            bool cover = _settings != null && string.Equals(
                IngestSettings.NormalizeThumbnailFitMode(_settings.ThumbnailFitMode), "cover", StringComparison.OrdinalIgnoreCase);
            Stretch stretch = cover ? Stretch.UniformToFill : Stretch.Uniform;
            if (InspectorLargeTilePanel != null)
                InspectorLargeTilePanel.SetDisplayOptions(stretch, cover);
            if (InspectorSmallTilePanel != null)
                InspectorSmallTilePanel.SetDisplayOptions(stretch, cover);
            if (InspectorListPanel != null)
                InspectorListPanel.SetDisplayOptions(stretch, cover);
        }

        private void ThumbAspectRadio_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            RadioButton rb = sender as RadioButton;
            if (rb == null || rb.IsChecked != true) return;
            string ratio = (rb.Tag != null) ? rb.Tag.ToString() : "3:2";
            _settings.ThumbnailAspectRatio = IngestSettings.NormalizeThumbnailAspectRatio(ratio);
            ScheduleAsyncSettingsSave();
            ApplyThumbnailAspectRatioVisual();
        }

        private void ApplyThumbnailAspectRatioVisual()
        {
            string norm = _settings != null
                ? IngestSettings.NormalizeThumbnailAspectRatio(_settings.ThumbnailAspectRatio)
                : "3:2";
            bool is169 = string.Equals(norm, "16:9", StringComparison.OrdinalIgnoreCase);
            double ratioVal = IngestSettings.GetThumbnailAspectRatioValue(norm);

            ResourceDictionary res = Application.Current != null ? Application.Current.Resources : null;
            if (res != null)
                res["ThumbAspectRatioValue"] = ratioVal;

            bool prevLoading = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                if (ThumbAspect32Radio != null) ThumbAspect32Radio.IsChecked = !is169;
                if (ThumbAspect169Radio != null) ThumbAspect169Radio.IsChecked = is169;
            }
            finally
            {
                _isLoadingUi = prevLoading;
            }
            InvalidateTilePanelMetrics();
        }

        private void PureImageModeToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            _settings.PureImageGridMode = PureImageModeToggle != null && PureImageModeToggle.IsChecked == true;
            ScheduleAsyncSettingsSave();
            ApplyPureImageModeVisual();
        }

        private void ApplyPureImageModeVisual()
        {
            bool pure = _settings != null && _settings.PureImageGridMode;
            ResourceDictionary res = Application.Current != null ? Application.Current.Resources : null;
            if (res != null)
                res["PureImageGridBool"] = pure;
            bool prevLoading = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                if (PureImageModeToggle != null)
                    PureImageModeToggle.IsChecked = pure;
            }
            finally
            {
                _isLoadingUi = prevLoading;
            }
            InvalidateTilePanelMetrics();
        }

        private void TogglePureImageModeByShortcut()
        {
            if (_settings == null) return;
            bool nextPure = !_settings.PureImageGridMode;
            if (nextPure && !IsGridViewActive() && ViewModeGridRadio != null && ViewModeGridRadio.IsEnabled)
                ViewModeGridRadio.IsChecked = true;
            _settings.PureImageGridMode = nextPure;
            ScheduleAsyncSettingsSave();
            ApplyPureImageModeVisual();
            ShowInlineToast(nextPure ? "已开启纯图模式 (Ctrl+0)" : "已关闭纯图模式 (Ctrl+0)", "info");
        }

        private void UpdateInspectorFilterButtonVisual()
        {
            bool onlyFlagged = OnlyFlaggedFilterCheck != null && OnlyFlaggedFilterCheck.IsChecked == true;
            bool onlySelected = OnlySelectedFilterCheck != null && OnlySelectedFilterCheck.IsChecked == true;
            bool onlyErrors = OnlyErrorsFilterCheck != null && OnlyErrorsFilterCheck.IsChecked == true;
            bool onlyPortrait = string.Equals(_activeOrientationFilter, "portrait", StringComparison.OrdinalIgnoreCase);
            bool onlyLandscape = string.Equals(_activeOrientationFilter, "landscape", StringComparison.OrdinalIgnoreCase);
            bool hasOrient = onlyPortrait || onlyLandscape;
            int activeCount = (onlyFlagged ? 1 : 0) + (onlySelected ? 1 : 0) + (onlyErrors ? 1 : 0) + (hasOrient ? 1 : 0);

            if (InspectorFilterActiveDot != null)
                InspectorFilterActiveDot.Visibility = activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (InspectorFilterBtn != null)
            {
                if (activeCount == 0)
                {
                    InspectorFilterBtn.ToolTip = "筛选与勾选：显示筛选、画面方向与快速批量勾选";
                }
                else
                {
                    List<string> activeTags = new List<string>();
                    if (onlyFlagged) activeTags.Add("仅看 ★/锁");
                    if (onlySelected) activeTags.Add("仅看已选");
                    if (onlyErrors) activeTags.Add("仅看异常");
                    if (onlyPortrait) activeTags.Add("仅竖屏");
                    else if (onlyLandscape) activeTags.Add("仅横屏");
                    InspectorFilterBtn.ToolTip = "筛选与勾选（已启：" + string.Join(" · ", activeTags.ToArray()) + "）";
                }
            }
            if (ResetInspectorFiltersPanel != null)
                ResetInspectorFiltersPanel.Visibility = activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;

            SetSelectablePillState(InspectorFilterBtn, activeCount > 0);
        }

        // ------------------------------------------------------------
        // Lazy Virtualized Thumbnail Extraction Pipeline (Per-Source Dedicated Lanes + Adaptive Slow-Card Throttle)
        // ------------------------------------------------------------
        private readonly Queue<MediaItem> _decodedThumbLru = new Queue<MediaItem>();

        private string GetConfiguredThumbnailQualityMode()
        {
            return IngestSettings.NormalizeThumbnailQualityMode(_settings != null ? _settings.ThumbnailQualityMode : "auto");
        }

        private ThumbnailQualityTier GetActiveThumbnailQualityTier()
        {
            string mode = GetConfiguredThumbnailQualityMode();
            if (string.Equals(mode, "auto", StringComparison.Ordinal))
                return _hardwareThumbBaseline;
            return IngestThumbnailService.ParseQualityTier(mode);
        }

        private bool IsLightweightThumbnailMode()
        {
            return GetActiveThumbnailQualityTier() != ThumbnailQualityTier.High;
        }

        private int GetMaxInMemoryThumbnails()
        {
            ThumbnailQualityTier tier = GetActiveThumbnailQualityTier();
            if (tier == ThumbnailQualityTier.Low) return 450;
            if (tier == ThumbnailQualityTier.Medium) return 900;
            return 1600;
        }

        private int GetActiveSourceCountForThumbnails()
        {
            return _activeSources != null && _activeSources.Count > 0 ? _activeSources.Count : 1;
        }

        private void ResetThumbnailPipeline()
        {
            if (_thumbCts != null)
            {
                try { _thumbCts.Cancel(); } catch { }
                try { _thumbCts.Dispose(); } catch { }
            }
            _thumbCts = new CancellationTokenSource();
            lock (_thumbLock)
            {
                _thumbGeneration++;
                _hasShownManualHighSlowToast = false;
                _fastLaneScheduler.Clear();
                _shellLaneScheduler.Clear();
            }
            _decodedThumbLru.Clear();
        }

        private void ReloadVisibleThumbnailsForQualityChange()
        {
            if (_allItems != null)
            {
                foreach (MediaItem it in _allItems)
                {
                    if (it == null) continue;
                    it.ThumbnailImage = null;
                    it.ThumbnailAttempted = false;
                    it.ThumbnailRetryCount = 0;
                    it.ThumbnailSourceLabel = "";
                }
            }
            ResetThumbnailPipeline();
            RefreshVisibleThumbnailsAfterResize();
        }

        private void ScheduleVisibleThumbnailsRefresh(int delayMs)
        {
            if (_isClosingApp || _filteredItems == null || _filteredItems.Count == 0)
                return;
            if (_thumbViewportRefreshTimer == null)
            {
                _thumbViewportRefreshTimer = new System.Windows.Threading.DispatcherTimer();
                _thumbViewportRefreshTimer.Tick += delegate
                {
                    if (_thumbViewportRefreshTimer != null) _thumbViewportRefreshTimer.Stop();
                    if (!_isClosingApp)
                        RefreshVisibleThumbnailsAfterResize();
                };
            }
            _thumbViewportRefreshTimer.Interval = TimeSpan.FromMilliseconds(delayMs > 15 ? delayMs : 55);
            _thumbViewportRefreshTimer.Stop();
            _thumbViewportRefreshTimer.Start();
        }

        private void RequestThumbnailIfNeeded(MediaItem item)
        {
            if (item == null || _isClosingApp || item.ThumbnailImage != null || item.ThumbnailAttempted)
                return;
            // During active window resize / fullscreen transition, defer queueing until the 130ms settle tick
            if (IsResizePaused())
                return;

            item.ThumbnailAttempted = true;
            if (!IngestThumbnailService.CanUseFastLane(item))
                return;

            int srcCount = GetActiveSourceCountForThumbnails();
            bool lightweightMode = IsLightweightThumbnailMode();
            int curGen;
            string laneKey;
            int toSpawn;
            lock (_thumbLock)
            {
                curGen = _thumbGeneration;
                toSpawn = _fastLaneScheduler.Enqueue(item, srcCount, lightweightMode, out laneKey);
            }
            for (int i = 0; i < toSpawn && !_isClosingApp; i++)
                KickFastThumbnailWorker(curGen, laneKey);
        }

        private void RefreshVisibleThumbnailsAfterResize()
        {
            if (_isClosingApp || _filteredItems == null || _filteredItems.Count == 0)
                return;

            bool isLowTier = (GetActiveThumbnailQualityTier() == ThumbnailQualityTier.Low);
            int startIdx = 0;
            int count = isLowTier
                ? (IsSmallGridViewActive() ? 28 : 18)
                : (IsSmallGridViewActive() ? 48 : 28);
            if (!IsGridViewActive() && InspectorListScrollViewer != null)
            {
                ScrollViewer sv = InspectorListScrollViewer;
                double rowH = VirtualizingListPanel.DefaultRowStride;
                int padAbove = isLowTier ? 1 : 4;
                int padExtra = isLowTier ? 4 : 10;
                int cap = isLowTier ? 36 : 64;
                startIdx = Math.Max(0, (int)Math.Floor(sv.VerticalOffset / rowH) - padAbove);
                int visibleRows = (int)Math.Ceiling((sv.ViewportHeight > 20.0 ? sv.ViewportHeight : 600.0) / rowH);
                count = Math.Min(cap, Math.Max(12, visibleRows + padExtra));
            }
            else
            {
                VirtualizingTilePanel panel = GetActiveTilePanel();
                ScrollViewer sv = GetActiveGridBox();
                if (panel != null && sv != null)
                {
                    int cols = Math.Max(1, panel.CurrentColumns);
                    double estRowH = panel.CurrentTileHeight > 20.0
                        ? panel.CurrentTileHeight
                        : (IsSmallGridViewActive() ? 120.0 : 170.0);
                    int firstRow = Math.Max(0, (int)Math.Floor(sv.VerticalOffset / estRowH) - (isLowTier ? 0 : 1));
                    int visRows = (int)Math.Ceiling((sv.ViewportHeight > 50.0 ? sv.ViewportHeight : 600.0) / estRowH) + (isLowTier ? 1 : 3);
                    int cap = isLowTier ? 40 : 72;
                    startIdx = firstRow * cols;
                    count = Math.Min(cap, Math.Max(cols * 2, visRows * cols));
                }
            }

            int endIdx = Math.Min(_filteredItems.Count - 1, startIdx + count - 1);
            for (int i = endIdx; i >= startIdx; i--)
            {
                if (i >= 0 && i < _filteredItems.Count)
                    RequestThumbnailIfNeeded(_filteredItems[i]);
            }
        }

        private void KickFastThumbnailWorker(int myGen, string laneKey)
        {
            CancellationTokenSource ctsSnap = _thumbCts;
            CancellationToken token = ctsSnap != null ? ctsSnap.Token : CancellationToken.None;
            string cfgModeSnap = GetConfiguredThumbnailQualityMode();
            bool lightweightSnap = IsLightweightThumbnailMode();

            Task.Run(delegate
            {
                Stopwatch sw = new Stopwatch();
                ThreadPriority origPriority = Thread.CurrentThread.Priority;
                bool loweredPriority = false;
                try
                {
                    while (!_isClosingApp && !token.IsCancellationRequested)
                    {
                        while ((IsResizePaused() || _isCopying || _isEjecting) && !_isClosingApp && !token.IsCancellationRequested)
                            Thread.Sleep(60);
                        if (_isClosingApp || token.IsCancellationRequested) break;

                        MediaItem next = null;
                        bool shouldRetireBecauseSlow = false;
                        ThumbnailQualityTier effTier = _hardwareThumbBaseline;
                        bool newlyDowngraded = false;
                        double laneEwmaForLog = -1.0;
                        lock (_thumbLock)
                        {
                            if (_isClosingApp || token.IsCancellationRequested || myGen != _thumbGeneration)
                                break;
                            // If this lane got downgraded to 1 serial worker (slow CF card detected) and we are an extra worker, retire cleanly!
                            int allowedNow = _fastLaneScheduler.GetAllowedWorkers(laneKey, GetActiveSourceCountForThumbnails(), lightweightSnap);
                            if (_fastLaneScheduler.GetLaneActiveWorkers(laneKey) > allowedNow)
                            {
                                shouldRetireBecauseSlow = true;
                            }
                            else if (!_fastLaneScheduler.TryDequeueForLane(laneKey, out next))
                            {
                                break;
                            }
                            else
                            {
                                effTier = _fastLaneScheduler.ResolveEffectiveQualityTier(
                                    laneKey, cfgModeSnap, _hardwareThumbBaseline, out newlyDowngraded);
                                if (newlyDowngraded)
                                    laneEwmaForLog = _fastLaneScheduler.GetLaneEwmaMs(laneKey);
                            }
                        }
                        if (shouldRetireBecauseSlow) break;
                        if (next == null || next.ThumbnailImage != null)
                            continue;

                        int decodeEdge = IngestThumbnailService.GetDecodeEdgeForTier(effTier);

                        if (newlyDowngraded)
                        {
                            string tierName = effTier == ThumbnailQualityTier.Low ? "低画质 (128px)" : "中画质 (200px)";
                            double capturedMs = laneEwmaForLog;
                            string capturedLane = laneKey;
                            Dispatcher.BeginInvoke(new Action(delegate
                            {
                                if (!_isClosingApp)
                                    AppendLog(string.Format("[缩略图] 检测到源 {0} 读卡偏慢（约 {1:0} ms/张），已仅对该源自动降为{2}，不影响其他高速卡。",
                                        capturedLane, capturedMs, tierName));
                            }));
                        }

                        // Lower thread priority on Medium / Low / auto-downgraded lanes so legacy CPUs keep UI scrolling smooth
                        bool wantBelowNormal = (effTier != ThumbnailQualityTier.High);
                        if (wantBelowNormal && !loweredPriority)
                        {
                            try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; loweredPriority = true; } catch { }
                        }

                        bool needsShell;
                        sw.Restart();
                        ThumbnailResult res = IngestThumbnailService.ExtractFastThumbnail(next, decodeEdge, effTier, out needsShell);
                        sw.Stop();

                        if (token.IsCancellationRequested || _isClosingApp) break;

                        // Only update slow-card latency EWMA when we actually read from card (not instant local disk cache)
                        bool fromLocalCache = res.Success && !string.IsNullOrEmpty(res.SourceLabel) &&
                            res.SourceLabel.IndexOf("本地缓存", StringComparison.Ordinal) >= 0;
                        bool suggestLowerForManualHigh = false;
                        if (!fromLocalCache)
                        {
                            lock (_thumbLock)
                            {
                                if (myGen == _thumbGeneration)
                                {
                                    _fastLaneScheduler.RecordLatencyMs(laneKey, sw.Elapsed.TotalMilliseconds);
                                    if (string.Equals(cfgModeSnap, "high", StringComparison.Ordinal) &&
                                        !_hasShownManualHighSlowToast &&
                                        _fastLaneScheduler.ShouldSuggestLowerQualityForManualHigh(laneKey))
                                    {
                                        _hasShownManualHighSlowToast = true;
                                        suggestLowerForManualHigh = true;
                                    }
                                }
                            }
                        }

                        if (suggestLowerForManualHigh)
                        {
                            Dispatcher.BeginInvoke(new Action(delegate
                            {
                                if (!_isClosingApp)
                                    ShowInlineToast("检测到部分源卡读图偏慢，可在右上角设置将缩略图画质调为「自动」或「中/低」以提速。", "info");
                            }));
                        }

                        if (res.Success && res.Bitmap != null)
                        {
                            next.ThumbnailRetryCount = 0;
                            ApplyThumbnailResultToUi(next, res, myGen);
                            // In Low tier, yield briefly after live card decodes so legacy dual-core CPUs keep UI butter-smooth
                            if (effTier == ThumbnailQualityTier.Low && !fromLocalCache && !token.IsCancellationRequested)
                                Thread.Sleep(6);
                        }
                        else if (needsShell)
                        {
                            string shellLaneKey = null;
                            int shellSpawn = 0;
                            lock (_thumbLock)
                            {
                                if (!_isClosingApp && !token.IsCancellationRequested && myGen == _thumbGeneration)
                                {
                                    shellSpawn = _shellLaneScheduler.Enqueue(next, GetActiveSourceCountForThumbnails(), lightweightSnap, out shellLaneKey);
                                }
                            }
                            for (int s = 0; s < shellSpawn && !_isClosingApp; s++)
                                KickStaShellThumbnailWorker(myGen, shellLaneKey);
                        }
                        else
                        {
                            // Allow up to 2 automatic retries on next viewport sweep in case card I/O was momentarily busy
                            if (next.ThumbnailRetryCount < 2)
                            {
                                next.ThumbnailRetryCount++;
                                next.ThumbnailAttempted = false;
                            }
                        }
                    }
                }
                finally
                {
                    if (loweredPriority)
                    {
                        try { Thread.CurrentThread.Priority = origPriority; } catch { }
                    }
                    int respawn = 0;
                    lock (_thumbLock)
                    {
                        if (myGen == _thumbGeneration && !_isClosingApp)
                            respawn = _fastLaneScheduler.OnWorkerExit(laneKey, GetActiveSourceCountForThumbnails(), lightweightSnap);
                    }
                    for (int r = 0; r < respawn && !_isClosingApp; r++)
                        KickFastThumbnailWorker(myGen, laneKey);
                }
            });
        }

        private void KickStaShellThumbnailWorker(int myGen, string laneKey)
        {
            CancellationTokenSource ctsSnap = _thumbCts;
            CancellationToken token = ctsSnap != null ? ctsSnap.Token : CancellationToken.None;
            string cfgModeSnap = GetConfiguredThumbnailQualityMode();
            bool lightweightSnap = IsLightweightThumbnailMode();

            Thread staThread = new Thread(delegate()
            {
                try
                {
                    while (!_isClosingApp && !token.IsCancellationRequested)
                    {
                        while ((IsResizePaused() || _isCopying || _isEjecting) && !_isClosingApp && !token.IsCancellationRequested)
                            Thread.Sleep(60);
                        if (_isClosingApp || token.IsCancellationRequested) break;

                        MediaItem next = null;
                        ThumbnailQualityTier effTier = _hardwareThumbBaseline;
                        lock (_thumbLock)
                        {
                            if (_isClosingApp || token.IsCancellationRequested || myGen != _thumbGeneration)
                                break;
                            if (!_shellLaneScheduler.TryDequeueForLane(laneKey, out next))
                                break;
                            bool unusedDowngrade;
                            effTier = _fastLaneScheduler.ResolveEffectiveQualityTier(
                                laneKey, cfgModeSnap, _hardwareThumbBaseline, out unusedDowngrade);
                        }

                        if (next == null || next.ThumbnailImage != null)
                            continue;

                        // Yield slightly during heavy active file copy or window resize / fullscreen transitions
                        while ((_isCopying || IsResizePaused()) && !_isClosingApp && !token.IsCancellationRequested)
                            Thread.Sleep(IsResizePaused() ? 40 : 250);

                        if (_isClosingApp || token.IsCancellationRequested) break;

                        int decodeEdge = IngestThumbnailService.GetDecodeEdgeForTier(effTier);
                        ThumbnailResult res = IngestThumbnailService.ExtractShellThumbnailSta(next, decodeEdge, effTier);
                        if (token.IsCancellationRequested || _isClosingApp) break;

                        if (res.Success && res.Bitmap != null)
                        {
                            next.ThumbnailRetryCount = 0;
                            ApplyThumbnailResultToUi(next, res, myGen);
                            if (effTier == ThumbnailQualityTier.Low && !token.IsCancellationRequested)
                                Thread.Sleep(10);
                        }
                        else if (next.ThumbnailRetryCount < 1)
                        {
                            next.ThumbnailRetryCount++;
                            next.ThumbnailAttempted = false;
                        }
                    }
                }
                finally
                {
                    int respawn = 0;
                    lock (_thumbLock)
                    {
                        if (myGen == _thumbGeneration && !_isClosingApp)
                            respawn = _shellLaneScheduler.OnWorkerExit(laneKey, GetActiveSourceCountForThumbnails(), lightweightSnap);
                    }
                    for (int r = 0; r < respawn && !_isClosingApp; r++)
                        KickStaShellThumbnailWorker(myGen, laneKey);
                }
            });
            staThread.IsBackground = true;
            if (lightweightSnap)
                staThread.Priority = ThreadPriority.BelowNormal;
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
        }

        private void ApplyThumbnailResultToUi(MediaItem item, ThumbnailResult res, int myGen)
        {
            if (item == null || res == null || res.Bitmap == null || _isClosingApp) return;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(delegate
            {
                if (_isClosingApp || myGen != _thumbGeneration) return;
                bool wasNull = (item.ThumbnailImage == null);
                item.ThumbnailImage = res.Bitmap;
                if (!string.IsNullOrEmpty(res.SourceLabel))
                    item.ThumbnailSourceLabel = res.SourceLabel;
                item.UpdateOrientationFromBitmap(res.Bitmap.PixelWidth, res.Bitmap.PixelHeight);

                if (wasNull)
                {
                    int maxMem = GetMaxInMemoryThumbnails();
                    _decodedThumbLru.Enqueue(item);
                    while (_decodedThumbLru.Count > maxMem)
                    {
                        MediaItem oldest = _decodedThumbLru.Dequeue();
                        if (oldest != null && !ReferenceEquals(oldest, item) && oldest.ThumbnailImage != null)
                        {
                            oldest.ThumbnailImage = null;
                            oldest.ThumbnailAttempted = false;
                            oldest.ThumbnailRetryCount = 0;
                        }
                    }
                }
            }));
        }

        private void SyncPairedSelectionCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            _settings.SyncPairedSelection = SyncPairedSelectionCheck != null && SyncPairedSelectionCheck.IsChecked == true;
            SettingsStore.Save(_settings);
            AppendLog(_settings.SyncPairedSelection
                ? "[选片设置] 已开启「联动勾选配对文件」（NEF ⇄ JPG/HIF / 视频 RAW ⇄ 代理同步勾选）。"
                : "[选片设置] 已关闭「联动勾选配对文件」。");
        }

        private int ApplyItemSelection(MediaItem item, bool targetSelected)
        {
            if (item == null) return 0;
            bool syncPaired = _settings != null && _settings.SyncPairedSelection;
            return MediaScanner.ApplySelectionWithPairing(_allItems, _pairedGroupIndex, item, targetSelected, syncPaired);
        }

        private void FocusActiveInspectorIfNotTyping()
        {
            DependencyObject focused = Keyboard.FocusedElement as DependencyObject;
            if (IsTextInputElement(focused)) return;
            if (IsGridViewActive())
            {
                ScrollViewer activeGrid = GetActiveGridBox();
                if (activeGrid != null && activeGrid.IsVisible)
                    activeGrid.Focus();
            }
            else if (InspectorListScrollViewer != null && InspectorListView != null && InspectorListView.IsVisible)
            {
                InspectorListScrollViewer.Focus();
            }
        }

        private void SetSelectionAnchor(MediaItem item, bool targetState)
        {
            _selectionAnchorItem = item;
            _selectionAnchorTargetState = targetState;
        }

        private void ClearSelectionAnchor()
        {
            _selectionAnchorItem = null;
            _selectionAnchorTargetState = true;
        }

        private void SetFocusedInspectorItem(MediaItem item, bool scrollIntoView)
        {
            if (ReferenceEquals(_focusedInspectorItem, item))
            {
                if (item != null && scrollIntoView)
                    ScrollInspectorItemIntoView(item);
                return;
            }
            if (_focusedInspectorItem != null)
                _focusedInspectorItem.IsKeyboardFocused = false;
            _focusedInspectorItem = item;
            if (item != null)
            {
                item.IsKeyboardFocused = true;
                if (scrollIntoView)
                    ScrollInspectorItemIntoView(item);
            }
        }

        private void ScrollInspectorItemIntoView(MediaItem item)
        {
            if (item == null || _filteredItems == null) return;
            int idx = _filteredItems.IndexOf(item);
            if (idx < 0) return;

            if (IsGridViewActive())
            {
                VirtualizingTilePanel panel = GetActiveTilePanel();
                if (panel != null)
                    panel.ScrollIndexIntoView(idx);
            }
            else if (InspectorListPanel != null)
            {
                InspectorListPanel.ScrollIndexIntoView(idx);
            }
        }

        private int GetActiveGridColumnCount()
        {
            VirtualizingTilePanel panel = GetActiveTilePanel();
            if (panel != null && panel.CurrentColumns > 0)
                return panel.CurrentColumns;
            return 1;
        }

        private bool StepInspectorFocus(int delta, bool jumpHome, bool jumpEnd)
        {
            if (_filteredItems == null || _filteredItems.Count == 0)
                return false;

            int targetIdx;
            if (jumpHome)
            {
                targetIdx = 0;
            }
            else if (jumpEnd)
            {
                targetIdx = _filteredItems.Count - 1;
            }
            else
            {
                int curIdx = _focusedInspectorItem != null ? _filteredItems.IndexOf(_focusedInspectorItem) : -1;
                if (curIdx < 0)
                {
                    targetIdx = 0;
                }
                else
                {
                    targetIdx = curIdx + delta;
                    if (targetIdx < 0) targetIdx = 0;
                    if (targetIdx >= _filteredItems.Count) targetIdx = _filteredItems.Count - 1;
                }
            }

            SetFocusedInspectorItem(_filteredItems[targetIdx], true);
            if (IsGridViewActive())
            {
                ScrollViewer activeGrid = GetActiveGridBox();
                if (activeGrid != null && activeGrid.IsVisible)
                    activeGrid.Focus();
            }
            else if (InspectorListScrollViewer != null && InspectorListView != null && InspectorListView.IsVisible)
            {
                InspectorListScrollViewer.Focus();
            }
            return true;
        }

        private static bool IsDescendantOfListItemOrScrollBar(DependencyObject current, DependencyObject rootStop)
        {
            while (current != null && current != rootStop)
            {
                if (current is ThumbTileCard || current is InspectorListRow || current is ListBoxItem || current is System.Windows.Controls.Primitives.ScrollBar)
                    return true;
                if (current is ContentPresenter && VisualTreeHelper.GetParent(current) is VirtualizingTilePanel)
                    return true;
                if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                {
                    current = VisualTreeHelper.GetParent(current);
                }
                else
                {
                    ContentElement ce = current as ContentElement;
                    current = ce != null ? ContentOperations.GetParent(ce) : LogicalTreeHelper.GetParent(current);
                }
            }
            return false;
        }

        private void InspectorGridBox_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer ?? GetActiveGridBox();
            // Ignore clicks on card containers or on the ScrollBar
            // so rapid mouse clicks near card borders never clear the active focus highlight.
            if (IsDescendantOfListItemOrScrollBar(e.OriginalSource as DependencyObject, sv))
                return;
            SetFocusedInspectorItem(null, false);
            if (sv != null && sv.IsVisible)
                sv.Focus();
        }

        private void InspectorListScrollViewer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer ?? InspectorListScrollViewer;
            if (IsDescendantOfListItemOrScrollBar(e.OriginalSource as DependencyObject, sv))
                return;
            SetFocusedInspectorItem(null, false);
            if (sv != null && sv.IsVisible)
                sv.Focus();
        }

        private bool ApplyShiftRangeFromClick(MediaItem clickedItem)
        {
            int lo, hi;
            bool desired;
            if (!MediaScanner.ResolveShiftRangeSelection(
                    _filteredItems, _selectionAnchorItem, _selectionAnchorTargetState,
                    _focusedInspectorItem, clickedItem, out lo, out hi, out desired))
            {
                return false;
            }
            for (int i = lo; i <= hi; i++)
                ApplyItemSelection(_filteredItems[i], desired);
            SetSelectionAnchor(clickedItem, desired);
            return true;
        }

        private void HandleThumbCardCheckBadgeLeftDown(MediaItem item, MouseButtonEventArgs e)
        {
            if (_isCopying) { e.Handled = true; return; }
            if (item == null) return;

            bool isShift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            if (isShift && ApplyShiftRangeFromClick(item))
            {
                SetFocusedInspectorItem(item, false);
                RecomputeStatsFromItems();
            }
            else
            {
                bool nextState = !item.IsSelected;
                ApplyItemSelection(item, nextState);
                SetSelectionAnchor(item, nextState);
                SetFocusedInspectorItem(item, false);
                RecomputeStatsFromItems();
            }
            ScrollViewer activeGrid = GetActiveGridBox();
            if (activeGrid != null && activeGrid.IsVisible)
                activeGrid.Focus();
            e.Handled = true;
        }

        private void HandleThumbCardLeftDown(MediaItem item, MouseButtonEventArgs e)
        {
            if (item == null) return;
            DependencyObject orig = e.OriginalSource as DependencyObject;
            if (IsDescendantOfButtonOrCheckBox(orig, InspectorViewportHost))
                return;

            // Double-click card body -> preview detail WITHOUT toggling selection!
            if (e.ClickCount >= 2)
            {
                SetFocusedInspectorItem(item, false);
                OpenDetailForItem(item);
                e.Handled = true;
                return;
            }

            // Shift+Click card body -> range selection using explicit anchor state
            bool isShift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            if (!_isCopying && isShift && ApplyShiftRangeFromClick(item))
            {
                SetFocusedInspectorItem(item, false);
                RecomputeStatsFromItems();
                ScrollViewer shiftGrid = GetActiveGridBox();
                if (shiftGrid != null && shiftGrid.IsVisible)
                    shiftGrid.Focus();
                e.Handled = true;
                return;
            }

            SetFocusedInspectorItem(item, false);
            SetSelectionAnchor(item, true);
            ScrollViewer clickGrid = GetActiveGridBox();
            if (clickGrid != null && clickGrid.IsVisible)
                clickGrid.Focus();
            e.Handled = true;
        }

        private void HandleThumbCardRightUp(MediaItem item, MouseButtonEventArgs e)
        {
            if (item == null) return;
            if (IsDescendantOfButtonOrCheckBox(e.OriginalSource as DependencyObject, InspectorViewportHost))
                return;
            SetFocusedInspectorItem(item, false);
            OpenDetailForItem(item);
            e.Handled = true;
        }

        private void HandleListThumbLeftDown(MediaItem item)
        {
            if (item == null) return;
            SetFocusedInspectorItem(item, false);
            OpenDetailForItem(item);
        }

        private void HandleListRowLeftDown(MediaItem item, MouseButtonEventArgs e)
        {
            if (item == null) return;
            if (IsDescendantOfButtonOrCheckBox(e.OriginalSource as DependencyObject, InspectorListScrollViewer))
                return;
            bool isShift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            if (!_isCopying && isShift && ApplyShiftRangeFromClick(item))
            {
                SetFocusedInspectorItem(item, false);
                RecomputeStatsFromItems();
            }
            else
            {
                SetFocusedInspectorItem(item, false);
                SetSelectionAnchor(item, true);
            }
            if (InspectorListScrollViewer != null && InspectorListScrollViewer.IsVisible)
                InspectorListScrollViewer.Focus();
            e.Handled = true;
        }

        private void HandleListRowDoubleClick(MediaItem item, MouseButtonEventArgs e)
        {
            if (item == null) return;
            if (IsDescendantOfButtonOrCheckBox(e.OriginalSource as DependencyObject, InspectorListScrollViewer))
                return;
            SetFocusedInspectorItem(item, false);
            OpenDetailForItem(item);
            e.Handled = true;
        }

        private void HandleListRowRightUp(MediaItem item, MouseButtonEventArgs e)
        {
            if (item == null) return;
            if (IsDescendantOfButtonOrCheckBox(e.OriginalSource as DependencyObject, InspectorListScrollViewer))
                return;
            SetFocusedInspectorItem(item, false);
            OpenDetailForItem(item);
            e.Handled = true;
        }

        private void HandleListRowCheckBoxToggled(MediaItem item, bool nextChecked)
        {
            if (_isCopying || item == null) return;
            bool isShift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            bool handledShift = false;
            if (isShift && _filteredItems != null)
            {
                int idxAnchor = _selectionAnchorItem != null ? _filteredItems.IndexOf(_selectionAnchorItem) : -1;
                int idxClicked = _filteredItems.IndexOf(item);
                if (idxAnchor >= 0 && idxClicked >= 0)
                {
                    int lo = Math.Min(idxAnchor, idxClicked);
                    int hi = Math.Max(idxAnchor, idxClicked);
                    for (int i = lo; i <= hi; i++)
                        ApplyItemSelection(_filteredItems[i], _selectionAnchorTargetState);
                    SetSelectionAnchor(item, _selectionAnchorTargetState);
                    handledShift = true;
                }
                else
                {
                    int idxFocused = _focusedInspectorItem != null ? _filteredItems.IndexOf(_focusedInspectorItem) : -1;
                    if (idxFocused >= 0 && idxClicked >= 0)
                    {
                        int lo = Math.Min(idxFocused, idxClicked);
                        int hi = Math.Max(idxFocused, idxClicked);
                        for (int i = lo; i <= hi; i++)
                            ApplyItemSelection(_filteredItems[i], nextChecked);
                        SetSelectionAnchor(item, nextChecked);
                        handledShift = true;
                    }
                }
            }
            if (!handledShift)
            {
                ApplyItemSelection(item, nextChecked);
                SetSelectionAnchor(item, nextChecked);
            }
            SetFocusedInspectorItem(item, false);
            RecomputeStatsFromItems();
        }

        private static bool IsDescendantOfButtonOrCheckBox(DependencyObject current, DependencyObject rootStop)
        {
            while (current != null && current != rootStop)
            {
                if (current is Button || current is CheckBox) return true;
                if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                {
                    current = VisualTreeHelper.GetParent(current);
                }
                else
                {
                    ContentElement ce = current as ContentElement;
                    current = ce != null ? ContentOperations.GetParent(ce) : LogicalTreeHelper.GetParent(current);
                }
            }
            return false;
        }

        private static bool IsDescendantOf(DependencyObject current, DependencyObject ancestor)
        {
            if (ancestor == null) return false;
            while (current != null)
            {
                if (current == ancestor) return true;
                current = VisualTreeHelper.GetParent(current);
            }
            return false;
        }

        private static bool IsTextInputElement(DependencyObject current)
        {
            while (current != null)
            {
                if (current is System.Windows.Controls.Primitives.TextBoxBase ||
                    current is PasswordBox ||
                    current is ComboBox)
                    return true;
                current = VisualTreeHelper.GetParent(current);
            }
            return false;
        }

        private MediaItem ResolveActiveInspectorItem()
        {
            if (_focusedInspectorItem != null && _filteredItems != null && _filteredItems.Contains(_focusedInspectorItem))
                return _focusedInspectorItem;
            if (_filteredItems != null && _filteredItems.Count > 0)
                return _filteredItems[0];
            return null;
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_dropOverlayState.IsVisible)
                HideDropOverlay();

            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && TryCloseOpenMainPopups(true))
            {
                e.Handled = true;
                return;
            }

            // Global Ctrl+F: jump straight to inspector search box
            if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (InspectorSearchBox != null)
                {
                    InspectorSearchBox.Focus();
                    InspectorSearchBox.SelectAll();
                    e.Handled = true;
                }
                return;
            }

            // Global Ctrl+L: toggle real-time log drawer
            if (e.Key == Key.L && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                ToggleLogBtn_Click(null, null);
                e.Handled = true;
                return;
            }

            // Global Ctrl +/- : adjust UI font scale (supports main keyboard =/+/- and Numpad +/-; keeps Ctrl+0 for Pure Image mode)
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control
                && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.None)
            {
                if (e.Key == Key.OemPlus || e.Key == Key.Add)
                {
                    StepFontScale(1, true);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.OemMinus || e.Key == Key.Subtract)
                {
                    StepFontScale(-1, true);
                    e.Handled = true;
                    return;
                }
            }

            // Global Ctrl+0 / Ctrl+1/2/3: toggle Pure Image Mode or switch Inspector view mode
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control
                && (Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Shift)) == ModifierKeys.None)
            {
                if (e.Key == Key.D0 || e.Key == Key.NumPad0)
                {
                    TogglePureImageModeByShortcut();
                    e.Handled = true;
                    return;
                }
                RadioButton targetViewRadio = null;
                if (e.Key == Key.D1 || e.Key == Key.NumPad1) targetViewRadio = ViewModeGridRadio;
                else if (e.Key == Key.D2 || e.Key == Key.NumPad2) targetViewRadio = ViewModeSmallRadio;
                else if (e.Key == Key.D3 || e.Key == Key.NumPad3) targetViewRadio = ViewModeListRadio;
                if (targetViewRadio != null && targetViewRadio.IsEnabled)
                {
                    if (InspectorFilterPopup != null && InspectorFilterPopup.IsOpen)
                        InspectorFilterPopup.IsOpen = false;
                    if (targetViewRadio.IsChecked != true)
                        targetViewRadio.IsChecked = true;
                    e.Handled = true;
                    return;
                }
            }

            DependencyObject focused = Keyboard.FocusedElement as DependencyObject;

            // Escape inside search box clears filter and returns focus to grid/list
            if (e.Key == Key.Escape && InspectorSearchBox != null && IsDescendantOf(focused, InspectorSearchBox))
            {
                if (!string.IsNullOrEmpty(InspectorSearchBox.Text))
                {
                    InspectorSearchBox.Text = "";
                }
                ScrollViewer escGrid = GetActiveGridBox();
                if (IsGridViewActive() && escGrid != null && escGrid.IsVisible)
                    escGrid.Focus();
                else if (InspectorListScrollViewer != null && InspectorListView != null && InspectorListView.IsVisible)
                    InspectorListScrollViewer.Focus();
                e.Handled = true;
                return;
            }

            if (_isCopying || _allItems == null || _allItems.Count == 0) return;
            if (IsTextInputElement(focused)) return;
            if (focused is DatePicker) return;

            if (e.Key == Key.A && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (_filteredItems != null && _filteredItems.Count > 0)
                {
                    CheckFilteredBtn_Click(null, null);
                    e.Handled = true;
                }
                return;
            }

            // Escape outside search box clears active focus halo cleanly
            if (e.Key == Key.Escape && _focusedInspectorItem != null)
            {
                SetFocusedInspectorItem(null, false);
                e.Handled = true;
                return;
            }

            bool isGrid = IsGridViewActive();
            bool focusOnExternalButton = (focused is System.Windows.Controls.Primitives.ButtonBase)
                && !IsDescendantOf(focused, InspectorGridBox)
                && !IsDescendantOf(focused, InspectorSmallGridBox)
                && !IsDescendantOf(focused, InspectorListView);

            // Grid directional keys always navigate the grid (unless inside a popup or text input)
            if (IsAnyMainPopupOpen()) return;

            if (_filteredItems != null && _filteredItems.Count > 0 && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (isGrid && e.Key == Key.Left)
                {
                    StepInspectorFocus(-1, false, false);
                    e.Handled = true;
                    return;
                }
                if (isGrid && e.Key == Key.Right)
                {
                    StepInspectorFocus(1, false, false);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Up)
                {
                    StepInspectorFocus(isGrid ? -GetActiveGridColumnCount() : -1, false, false);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Down)
                {
                    StepInspectorFocus(isGrid ? GetActiveGridColumnCount() : 1, false, false);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Home)
                {
                    StepInspectorFocus(0, true, false);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.End)
                {
                    StepInspectorFocus(0, false, true);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.PageUp)
                {
                    StepInspectorFocus(isGrid ? -GetActiveGridColumnCount() * 3 : -10, false, false);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.PageDown)
                {
                    StepInspectorFocus(isGrid ? GetActiveGridColumnCount() * 3 : 10, false, false);
                    e.Handled = true;
                    return;
                }
            }

            // Do not hijack Space/Enter when user explicitly focused an external action button (e.g. Start/Abort)
            if (focusOnExternalButton)
                return;

            bool focusInInspector = IsDescendantOf(focused, InspectorCard)
                || IsDescendantOf(focused, InspectorListView)
                || IsDescendantOf(focused, InspectorGridBox)
                || IsDescendantOf(focused, InspectorSmallGridBox);
            if (!focusInInspector && _focusedInspectorItem == null)
                return;

            if (e.Key == Key.Space)
            {
                MediaItem active = ResolveActiveInspectorItem();
                if (active != null)
                {
                    bool nextState = !active.IsSelected;
                    ApplyItemSelection(active, nextState);
                    SetSelectionAnchor(active, nextState);
                    SetFocusedInspectorItem(active, false);
                    RecomputeStatsFromItems();
                    e.Handled = true;
                }
            }
            else if ((e.Key == Key.P || e.Key == Key.X) && Keyboard.Modifiers == ModifierKeys.None)
            {
                MediaItem active = ResolveActiveInspectorItem();
                if (active != null)
                {
                    bool nextState = (e.Key == Key.P);
                    ApplyItemSelection(active, nextState);
                    SetSelectionAnchor(active, nextState);
                    SetFocusedInspectorItem(active, false);
                    RecomputeStatsFromItems();
                    StepInspectorFocus(1, false, false);
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Enter)
            {
                MediaItem active = ResolveActiveInspectorItem();
                if (active != null)
                {
                    SetFocusedInspectorItem(active, false);
                    OpenDetailForItem(active);
                    e.Handled = true;
                }
            }
        }

        private void OpenDetailForItem(MediaItem item)
        {
            if (item == null || _isClosingApp) return;
            if (_openDetailWindow != null)
            {
                FileDetailWindow prev = _openDetailWindow;
                _openDetailWindow = null;
                SafeCloseWindow(prev);
            }
            List<MediaItem> playlist = (_filteredItems != null && _filteredItems.Contains(item))
                ? new List<MediaItem>(_filteredItems)
                : new List<MediaItem>(_allItems);
            ResolvedSurfacePalette surf = ThemeCatalog.ResolveSurfacePalette(
                _settings.DarkTheme, _settings.ThemeBackgroundId, _settings.CustomBackgroundHex);
            FileDetailWindow win = new FileDetailWindow(
                surf.EffectiveDark,
                item,
                playlist,
                _activeProjectMainDir,
                BuildEffectiveIngestRules(),
                delegate { if (!_isClosingApp) RecomputeStatsFromItems(); },
                delegate(MediaItem target, bool selected)
                {
                    if (_isClosingApp) return;
                    ApplyItemSelection(target, selected);
                    SetSelectionAnchor(target, selected);
                    RecomputeStatsFromItems();
                },
                (_isSmokeMode || _settings == null) ? null : _settings.DetailWindowBounds,
                delegate(WindowBoundsState nextBounds)
                {
                    if (_isSmokeMode || _isUninstallCleanupExit || _settings == null || nextBounds == null) return;
                    _settings.DetailWindowBounds = nextBounds;
                    SettingsStore.Save(_settings);
                },
                _settings != null ? _settings.NxStudioExePath : "",
                _settings,
                delegate
                {
                    if (_isSmokeMode || _isUninstallCleanupExit || _settings == null) return;
                    SettingsStore.Save(_settings);
                });
            win.Owner = this;
            _openDetailWindow = win;
            win.Closed += delegate
            {
                if (_openDetailWindow == win) _openDetailWindow = null;
                if (!_isClosingApp)
                {
                    if (win.CurrentItem != null && _filteredItems != null && _filteredItems.Contains(win.CurrentItem))
                        SetFocusedInspectorItem(win.CurrentItem, true);
                    FocusActiveInspectorIfNotTyping();
                }
            };
            win.Show();
        }

        private void InspectorSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            string text = InspectorSearchBox != null ? InspectorSearchBox.Text : "";
            if (InspectorSearchPlaceholder != null)
                InspectorSearchPlaceholder.Visibility = string.IsNullOrEmpty(text) ? Visibility.Visible : Visibility.Collapsed;

            if (_isLoadingUi || string.IsNullOrEmpty(text))
            {
                if (_searchDebounceTimer != null) _searchDebounceTimer.Stop();
                RebuildInspectorList();
                return;
            }

            if (_searchDebounceTimer == null)
            {
                _searchDebounceTimer = new System.Windows.Threading.DispatcherTimer();
                _searchDebounceTimer.Interval = TimeSpan.FromMilliseconds(150);
                _searchDebounceTimer.Tick += delegate
                {
                    if (_searchDebounceTimer != null) _searchDebounceTimer.Stop();
                    if (!_isClosingApp) RebuildInspectorList();
                };
            }
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Start();
        }

        private static string NormalizeSortMode(string sortMode)
        {
            if (sortMode == "name_desc" || sortMode == "flag_desc" || sortMode == "flag_asc"
                || sortMode == "date_asc" || sortMode == "date_desc"
                || sortMode == "size_desc" || sortMode == "size_asc")
                return sortMode;
            return "name_asc";
        }

        private void SetInspectorSortMode(string sortMode, bool rebuildList)
        {
            _activeSortMode = NormalizeSortMode(sortMode);
            UpdateInspectorSortUi();
            if (rebuildList)
            {
                RebuildInspectorList();
                RestoreFocusedItemAndControl(true);
            }
        }

        private void UpdateInspectorSortUi()
        {
            string mode = NormalizeSortMode(_activeSortMode);
            string field = "name";
            string shortLabel = "名称";
            string fullLabel = "文件名";
            bool isDesc = false;

            if (mode == "name_desc") { field = "name"; shortLabel = "名称"; fullLabel = "文件名"; isDesc = true; }
            else if (mode == "flag_desc") { field = "flag"; shortLabel = "精选"; fullLabel = "精选 ★/锁"; isDesc = true; }
            else if (mode == "flag_asc") { field = "flag"; shortLabel = "精选"; fullLabel = "精选 ★/锁"; isDesc = false; }
            else if (mode == "date_asc") { field = "date"; shortLabel = "时间"; fullLabel = "拍摄时间"; isDesc = false; }
            else if (mode == "date_desc") { field = "date"; shortLabel = "时间"; fullLabel = "拍摄时间"; isDesc = true; }
            else if (mode == "size_desc") { field = "size"; shortLabel = "大小"; fullLabel = "文件大小"; isDesc = true; }
            else if (mode == "size_asc") { field = "size"; shortLabel = "大小"; fullLabel = "文件大小"; isDesc = false; }

            if (InspectorSortLabelText != null) InspectorSortLabelText.Text = shortLabel;
            if (InspectorSortArrowText != null) InspectorSortArrowText.Text = isDesc ? "↓" : "↑";
            if (InspectorSortDirectionBtn != null)
            {
                InspectorSortDirectionBtn.ToolTip = string.Format("当前按{0}{1}排序，点击切换为{2}",
                    fullLabel, isDesc ? "降序" : "升序", isDesc ? "升序" : "降序");
            }

            SetSortMenuRowState(SortMenuNameBtn, SortMenuNameCheck, field == "name");
            SetSortMenuRowState(SortMenuFlagBtn, SortMenuFlagCheck, field == "flag");
            SetSortMenuRowState(SortMenuDateBtn, SortMenuDateCheck, field == "date");
            SetSortMenuRowState(SortMenuSizeBtn, SortMenuSizeCheck, field == "size");
            UpdateListHeaderSortIndicators(mode);
        }

        private static void SetSortMenuRowState(Button btn, FrameworkElement checkIcon, bool active)
        {
            if (btn != null) btn.Uid = active ? "active" : "";
            if (checkIcon != null) checkIcon.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }

        private void InspectorSortDirectionBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            if (InspectorSortPopup != null && InspectorSortPopup.IsOpen)
                InspectorSortPopup.IsOpen = false;

            string cur = NormalizeSortMode(_activeSortMode);
            string next;
            if (cur == "name_asc") next = "name_desc";
            else if (cur == "name_desc") next = "name_asc";
            else if (cur == "flag_desc") next = "flag_asc";
            else if (cur == "flag_asc") next = "flag_desc";
            else if (cur == "date_asc") next = "date_desc";
            else if (cur == "date_desc") next = "date_asc";
            else if (cur == "size_desc") next = "size_asc";
            else next = "size_desc";

            SetInspectorSortMode(next, true);
        }

        private void InspectorSortMenuBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAllPopupsExcept(InspectorSortPopup);
            if (InspectorSortPopup == null) return;
            if (InspectorSortPopup.IsOpen)
            {
                InspectorSortPopup.IsOpen = false;
                return;
            }
            if ((DateTime.UtcNow - _inspectorSortPopupClosedUtc).TotalMilliseconds < 220)
                return;
            UpdateInspectorSortUi();
            UpdateInspectorSortPopupOffset();
            InspectorSortPopup.IsOpen = true;
        }

        private void InspectorSortPopup_Closed(object sender, EventArgs e)
        {
            _inspectorSortPopupClosedUtc = DateTime.UtcNow;
            FocusActiveInspectorIfNotTyping();
        }

        private void InspectorSortFieldMenuItem_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            string field = (btn != null && btn.Tag != null) ? btn.Tag.ToString() : "";
            if (InspectorSortPopup != null) InspectorSortPopup.IsOpen = false;
            if (string.IsNullOrEmpty(field)) return;

            string cur = NormalizeSortMode(_activeSortMode);
            if (cur.StartsWith(field + "_", StringComparison.OrdinalIgnoreCase))
                return;

            string next;
            if (string.Equals(field, "flag", StringComparison.OrdinalIgnoreCase)) next = "flag_desc";
            else if (string.Equals(field, "date", StringComparison.OrdinalIgnoreCase)) next = "date_asc";
            else if (string.Equals(field, "size", StringComparison.OrdinalIgnoreCase)) next = "size_desc";
            else next = "name_asc";

            SetInspectorSortMode(next, true);
        }

        private void ListColumnHeader_Click(object sender, RoutedEventArgs e)
        {
            GridViewColumnHeader hdr = sender as GridViewColumnHeader;
            string field = (hdr != null && hdr.Tag != null) ? hdr.Tag.ToString() : "";
            if (string.IsNullOrEmpty(field)) return;

            string cur = NormalizeSortMode(_activeSortMode);
            string next;
            if (string.Equals(field, "name", StringComparison.OrdinalIgnoreCase))
                next = string.Equals(cur, "name_asc", StringComparison.OrdinalIgnoreCase) ? "name_desc" : "name_asc";
            else if (string.Equals(field, "flag", StringComparison.OrdinalIgnoreCase))
                next = string.Equals(cur, "flag_desc", StringComparison.OrdinalIgnoreCase) ? "flag_asc" : "flag_desc";
            else if (string.Equals(field, "date", StringComparison.OrdinalIgnoreCase))
                next = string.Equals(cur, "date_asc", StringComparison.OrdinalIgnoreCase) ? "date_desc" : "date_asc";
            else if (string.Equals(field, "size", StringComparison.OrdinalIgnoreCase))
                next = string.Equals(cur, "size_desc", StringComparison.OrdinalIgnoreCase) ? "size_asc" : "size_desc";
            else
                return;

            SetInspectorSortMode(next, true);
        }

        private void UpdateListHeaderSortIndicators(string sortMode)
        {
            if (HdrListName != null)
                HdrListName.Uid = sortMode == "name_asc" ? "asc" : (sortMode == "name_desc" ? "desc" : "");
            if (HdrListFlag != null)
                HdrListFlag.Uid = sortMode == "flag_asc" ? "asc" : (sortMode == "flag_desc" ? "desc" : "");
            if (HdrListTime != null)
                HdrListTime.Uid = sortMode == "date_asc" ? "asc" : (sortMode == "date_desc" ? "desc" : "");
            if (HdrListSize != null)
                HdrListSize.Uid = sortMode == "size_asc" ? "asc" : (sortMode == "size_desc" ? "desc" : "");
        }

        private void ListHeaderSelectAllCheck_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _isCopying) { UpdateListHeaderSelectAllState(); return; }
            int total = _filteredItems != null ? _filteredItems.Count : 0;
            if (total == 0)
            {
                UpdateListHeaderSelectAllState();
                return;
            }
            bool allSelected = true;
            for (int i = 0; i < total; i++)
            {
                if (_filteredItems[i] != null && !_filteredItems[i].IsSelected)
                {
                    allSelected = false;
                    break;
                }
            }
            if (allSelected)
                UncheckFilteredBtn_Click(null, null);
            else
                CheckFilteredBtn_Click(null, null);
            FocusActiveInspectorIfNotTyping();
        }

        private void UpdateListHeaderSelectAllState()
        {
            if (ListHeaderSelectAllCheck == null) return;
            int total = _filteredItems != null ? _filteredItems.Count : 0;
            int selected = 0;
            for (int i = 0; i < total; i++)
            {
                if (_filteredItems[i] != null && _filteredItems[i].IsSelected)
                    selected++;
            }
            bool prevLoading = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                ListHeaderSelectAllCheck.IsEnabled = total > 0;
                if (total == 0 || selected == 0)
                    ListHeaderSelectAllCheck.IsChecked = false;
                else if (selected == total)
                    ListHeaderSelectAllCheck.IsChecked = true;
                else
                    ListHeaderSelectAllCheck.IsChecked = null;
            }
            finally
            {
                _isLoadingUi = prevLoading;
            }
        }

        private void CheckFilteredBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying) return;
            if (InspectorFilterPopup != null) InspectorFilterPopup.IsOpen = false;
            foreach (MediaItem it in _filteredItems) ApplyItemSelection(it, true);
            ClearSelectionAnchor();
            RecomputeStatsFromItems();
        }

        private void UncheckFilteredBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying) return;
            if (InspectorFilterPopup != null) InspectorFilterPopup.IsOpen = false;
            foreach (MediaItem it in _filteredItems) ApplyItemSelection(it, false);
            ClearSelectionAnchor();
            RecomputeStatsFromItems();
        }

        private void SelectAllBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying) return;
            if (InspectorFilterPopup != null) InspectorFilterPopup.IsOpen = false;
            foreach (MediaItem it in _allItems)
                it.IsSelected = !IsHiddenOtherItem(it);
            ClearSelectionAnchor();
            RecomputeStatsFromItems();
        }

        private void SelectNoneBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying) return;
            if (InspectorFilterPopup != null) InspectorFilterPopup.IsOpen = false;
            foreach (MediaItem it in _allItems) it.IsSelected = false;
            ClearSelectionAnchor();
            RecomputeStatsFromItems();
        }

        private void SelectRawOnlyBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying) return;
            if (InspectorFilterPopup != null) InspectorFilterPopup.IsOpen = false;
            foreach (MediaItem it in _allItems)
            {
                bool isRaw = it.Category == MediaCategories.NEF
                    || (it.Category == MediaCategories.NEV && it.Subcategory == "RAW")
                    || (it.Category == MediaCategories.R3D && it.Subcategory == "RAW");
                it.IsSelected = isRaw;
            }
            ClearSelectionAnchor();
            RecomputeStatsFromItems();
        }

        private void SelectFlaggedOnlyBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying) return;
            if (InspectorFilterPopup != null) InspectorFilterPopup.IsOpen = false;
            int flaggedCount = 0;
            foreach (MediaItem it in _allItems)
            {
                if (!IsHiddenOtherItem(it) && it.IsStarOrProtected) flaggedCount++;
            }
            if (flaggedCount == 0)
            {
                ShowInlineToast("当前目录中未检测到带机内星标 (1~5★) 或加锁保护的素材。", "info");
                return;
            }
            foreach (MediaItem it in _allItems)
                it.IsSelected = !IsHiddenOtherItem(it) && it.IsStarOrProtected;
            AppendLog(string.Format("[快速选片] 已仅勾选 {0} 项带星标 / 加锁保护素材。", flaggedCount));
            ClearSelectionAnchor();
            RecomputeStatsFromItems();
        }

        private void SetCategorySelected(string cat, bool selected)
        {
            if (_isCopying) return;
            foreach (MediaItem it in _allItems)
            {
                if (!IsItemInActiveScope(it) || IsHiddenOtherItem(it)) continue;
                if (string.Equals(it.Category, cat, StringComparison.Ordinal))
                    it.IsSelected = selected;
            }
            ClearSelectionAnchor();
            RecomputeStatsFromItems();
        }

        private void RecomputeStatsFromItems()
        {
            foreach (CategoryStats cs in _stats.Values)
            {
                cs.SelectedCount = 0;
                cs.SelectedBytes = 0;
            }
            foreach (MediaItem it in _allItems)
            {
                if (!IsItemInActiveScope(it)) continue;
                CategoryStats cs;
                if (_stats.TryGetValue(it.Category, out cs) && it.IsSelected && !IsHiddenOtherItem(it))
                {
                    cs.SelectedCount++;
                    cs.SelectedBytes += it.EffectiveTotalBytes;
                }
            }
            RefreshCategoryCardStats();
            UpdateSelectionSummaries();
            UpdateTargetPreviews();
            SyncTargetVerifyBannerWithSelection();
        }

        private long CalculateSelectedBytes()
        {
            long sum = 0;
            foreach (MediaItem it in _allItems)
            {
                if (!it.IsSelected || IsHiddenOtherItem(it)) continue;
                sum += it.EffectiveTotalBytes;
            }
            return sum;
        }

        private void UpdateSelectionSummaries()
        {
            int globalTotal = 0;
            int globalSel = 0;
            long globalSelBytes = 0;
            long globalTotalBytes = 0;

            int scopedTotal = 0;
            int scopedSel = 0;
            long scopedSelBytes = 0;
            long scopedTotalBytes = 0;
            bool scoped = IsScopedViewActive();

            foreach (MediaItem it in _allItems)
            {
                if (IsHiddenOtherItem(it))
                    continue;
                long effBytes = it.EffectiveTotalBytes;
                globalTotal++;
                globalTotalBytes += effBytes;
                if (it.IsSelected)
                {
                    globalSel++;
                    globalSelBytes += effBytes;
                }
                if (!scoped || IsItemInActiveScope(it))
                {
                    scopedTotal++;
                    scopedTotalBytes += effBytes;
                    if (it.IsSelected)
                    {
                        scopedSel++;
                        scopedSelBytes += effBytes;
                    }
                }
            }

            _lastAllFilesScopedTotal = scopedTotal;
            if (AllFilesTitleText != null)
                AllFilesTitleText.Text = scoped ? "当前全部" : "全部文件";
            if (AllFilesCountText != null)
            {
                AllFilesCountText.Text = scopedTotal.ToString(CultureInfo.InvariantCulture);
                ApplyCategoryCountBrush(AllFilesCountText, scopedTotal, string.Equals(_activeCategory, MediaCategories.AllScope, StringComparison.Ordinal));
            }

            if (scoped)
            {
                SelectionSummaryText.Text = scopedTotal > 0
                    ? string.Format("本范围已选 {0}/{1} · {2}", scopedSel, scopedTotal, FormatUtilities.FormatBytes(scopedSelBytes))
                    : "当前范围无素材";
                SourceSummaryText.Text = string.Format("全卡待归档 {0}/{1} · {2}", globalSel, globalTotal, FormatUtilities.FormatBytes(globalSelBytes));
                SourceSummaryText.Visibility = Visibility.Visible;
            }
            else
            {
                SelectionSummaryText.Text = globalTotal > 0
                    ? string.Format("已选 {0}/{1} · {2}", globalSel, globalTotal, FormatUtilities.FormatBytes(globalSelBytes))
                    : "等待扫描或拖入目录...";
                SourceSummaryText.Text = string.Format("总计 {0} 项 · {1}", globalTotal, FormatUtilities.FormatBytes(globalTotalBytes));
                bool allSelectedEquivalent = globalTotal > 0 && globalSel == globalTotal && globalSelBytes == globalTotalBytes;
                SourceSummaryText.Visibility = (globalTotal > 0 && !allSelectedEquivalent) ? Visibility.Visible : Visibility.Collapsed;
            }

            if (AllFilesCheckBox != null)
            {
                AllFilesCheckBox.Visibility = scopedTotal > 0 ? Visibility.Visible : Visibility.Collapsed;
                AllFilesCheckBox.ToolTip = scoped
                    ? "全选 / 取消当前查看范围内的全部文件（不影响其他卡或机型的勾选）"
                    : "全选 / 取消全部文件";
                bool prevLoading = _isLoadingUi;
                _isLoadingUi = true;
                if (scopedTotal == 0 || scopedSel == 0)
                    AllFilesCheckBox.IsChecked = false;
                else if (scopedSel == scopedTotal)
                    AllFilesCheckBox.IsChecked = true;
                else
                    AllFilesCheckBox.IsChecked = null;
                _isLoadingUi = prevLoading;
            }

            UpdateListHeaderSelectAllState();
            UpdateStartIngestAvailability();
        }

        private void RevealMediaItemInExplorer(MediaItem item)
        {
            if (item == null) return;
            string msg;
            DriveService.RevealInExplorer(item.SourcePath, out msg);
        }

        private void OpenMediaItemInNxStudio(MediaItem item)
        {
            if (item == null || !item.IsPixelShift) return;

            string cfgPath = _settings != null ? _settings.NxStudioExePath : "";
            if (string.IsNullOrEmpty(NxStudioBridge.ResolveConfiguredExePath(cfgPath)))
                return;

            string target = item.SourcePath ?? "";
            if (!string.IsNullOrWhiteSpace(_activeProjectMainDir))
            {
                try
                {
                    string rel = item.GetTargetRelativePath(BuildEffectiveIngestRules());
                    string archived = !string.IsNullOrEmpty(rel) ? IOPath.Combine(_activeProjectMainDir, rel) : "";
                    if (!string.IsNullOrEmpty(archived) && File.Exists(archived))
                        target = archived;
                }
                catch { }
            }

            string err;
            if (NxStudioBridge.LaunchInNxStudio(cfgPath, target, false, out err))
            {
                AppendLog("[NX Studio] 已在 Nikon NX Studio 中打开：" + target);
                ShowInlineToast("已在 Nikon NX Studio 中打开：" + item.FileName, "success");
            }
            else
            {
                ShowInlineToast(err, "warn");
            }
        }

    }
}
