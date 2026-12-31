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
        // ------------------------------------------------------------
        // Appearance & Win11 Fluent Theme Sync
        // ------------------------------------------------------------
        private sealed class Win32WindowOwner : System.Windows.Forms.IWin32Window
        {
            private readonly IntPtr _handle;
            public Win32WindowOwner(IntPtr handle) { _handle = handle; }
            public IntPtr Handle { get { return _handle; } }
        }

        private Border CreateCircularSwatchItem(string tag, string toolTip, double rightMargin, Border innerCircle, MouseButtonEventHandler clickHandler)
        {
            Border outer = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Margin = new Thickness(0, 0, rightMargin, 0),
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent,
                Padding = new Thickness(2),
                Cursor = Cursors.Hand,
                Tag = tag,
                ToolTip = toolTip,
                Child = innerCircle
            };
            outer.MouseLeftButtonDown += clickHandler;
            return outer;
        }

        private static Brush CreateLiquidGlassSwatchBrush(bool isBackgroundSwatch, bool darkTheme)
        {
            LinearGradientBrush lg = new LinearGradientBrush();
            lg.StartPoint = new Point(0.1, 0.05);
            lg.EndPoint = new Point(0.92, 0.95);
            if (!isBackgroundSwatch)
            {
                // Crystalline glacial liquid-glass accent orb
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#F5FFFFFF"), 0.0));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FF9ED5FB"), 0.28));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FF4E8FCA"), 0.72));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFC6E9FF"), 1.0));
            }
            else if (darkTheme)
            {
                // Dark smoked liquid-glass background orb
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#B8DDF0FF"), 0.0));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FF324B68"), 0.26));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FF141F30"), 0.72));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FF547BA3"), 1.0));
            }
            else
            {
                // Light crystal-ice liquid-glass background orb
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFFFFFFF"), 0.0));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFE6F3FF"), 0.30));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFBAD8F6"), 0.74));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFF4FAFF"), 1.0));
            }
            lg.Freeze();
            return lg;
        }

        private static Brush CreateLiquidGlassSwatchBorderBrush(bool darkTheme)
        {
            LinearGradientBrush lg = new LinearGradientBrush();
            lg.StartPoint = new Point(0, 0);
            lg.EndPoint = new Point(1, 1);
            if (darkTheme)
            {
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#D8FFFFFF"), 0.0));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#6898C6EE"), 0.52));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#A8D8EEFF"), 1.0));
            }
            else
            {
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFFFFFFF"), 0.0));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#B476A0C8"), 0.52));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#E8FFFFFF"), 1.0));
            }
            lg.Freeze();
            return lg;
        }

        private static Brush CreateAmberFrostAccentSwatchBrush()
        {
            LinearGradientBrush lg = new LinearGradientBrush();
            lg.StartPoint = new Point(0.1, 0.05);
            lg.EndPoint = new Point(0.92, 0.95);
            lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFFFF1CE"), 0.0));
            lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFF4C264"), 0.26));
            lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFE2A13A"), 0.72));
            lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFF3C66A"), 1.0));
            lg.Freeze();
            return lg;
        }

        private static Brush CreateAmberFrostAccentSwatchBorderBrush()
        {
            LinearGradientBrush lg = new LinearGradientBrush();
            lg.StartPoint = new Point(0, 0);
            lg.EndPoint = new Point(1, 1);
            lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#F0FFFFFF"), 0.0));
            lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#8CCE963C"), 0.52));
            lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#C8FFE0A0"), 1.0));
            lg.Freeze();
            return lg;
        }

        private static Brush CreateFrostedPuddingSwatchBrush(bool darkTheme)
        {
            LinearGradientBrush lg = new LinearGradientBrush();
            lg.StartPoint = new Point(0.12, 0.08);
            lg.EndPoint = new Point(0.90, 0.94);
            if (darkTheme)
            {
                // 焦糖布丁：烤焦糖微透光泽珠
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFD99A54"), 0.0));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FF8C4E1B"), 0.32));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FF4E270C"), 0.78));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFA86428"), 1.0));
            }
            else
            {
                // 奶油布丁：温润奶油毛玻璃珠
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFFFFDF4"), 0.0));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFFAEAAC"), 0.38));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFEED07E"), 0.80));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFFFF6D6"), 1.0));
            }
            lg.Freeze();
            return lg;
        }

        private static Brush CreateCustomRainbowBrush()
        {
            LinearGradientBrush lg = new LinearGradientBrush();
            lg.StartPoint = new Point(0, 0);
            lg.EndPoint = new Point(1, 1);
            lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FF3B82F6"), 0.0));
            lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FF8B5CF6"), 0.35));
            lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFEC4899"), 0.7));
            lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFF59E0B"), 1.0));
            lg.Freeze();
            return lg;
        }

        private Border CreateCustomPickerInner(Brush innerBorderBr)
        {
            TextBlock customIcon = new TextBlock
            {
                FontFamily = TryFindResource("IconFont") as FontFamily ?? new FontFamily("Segoe MDL2 Assets"),
                Text = "\uE790",
                FontSize = 10.5,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Border inner = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(innerBorderBr != null ? 1 : 0),
                Background = CreateCustomRainbowBrush(),
                Child = customIcon
            };
            if (innerBorderBr != null)
                inner.BorderBrush = innerBorderBr;
            return inner;
        }

        private void BuildAppearanceSwatches()
        {
            AccentSwatchesPanel.Children.Clear();
            foreach (AccentPaletteInfo pal in ThemeCatalog.Palettes)
            {
                bool isGlassAccent = string.Equals(pal.Id, "glass", StringComparison.OrdinalIgnoreCase);
                bool isAmberFrostAccent = string.Equals(pal.Id, "pudding", StringComparison.OrdinalIgnoreCase);
                bool isSpecialAccent = isGlassAccent || isAmberFrostAccent;
                Border inner = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(isSpecialAccent ? 1 : 0),
                    Background = isGlassAccent
                        ? CreateLiquidGlassSwatchBrush(false, false)
                        : (isAmberFrostAccent
                            ? CreateAmberFrostAccentSwatchBrush()
                            : (Brush)new SolidColorBrush((Color)ColorConverter.ConvertFromString(pal.SwatchHex)))
                };
                if (isGlassAccent)
                    inner.BorderBrush = CreateLiquidGlassSwatchBorderBrush(false);
                else if (isAmberFrostAccent)
                    inner.BorderBrush = CreateAmberFrostAccentSwatchBorderBrush();
                AccentSwatchesPanel.Children.Add(CreateCircularSwatchItem(
                    pal.Id, pal.Name, 6, inner, AccentSwatch_MouseLeftButtonDown));
            }
            AccentSwatchesPanel.Children.Add(CreateCircularSwatchItem(
                "custom", "自定义强调色...", 0, CreateCustomPickerInner(null), AccentCustomSwatch_MouseLeftButtonDown));

            BackgroundSwatchesPanel.Children.Clear();
            foreach (BackgroundPaletteInfo bg in ThemeCatalog.Backgrounds)
            {
                Border inner = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(1)
                };
                BackgroundSwatchesPanel.Children.Add(CreateCircularSwatchItem(
                    bg.Id, bg.DarkTooltip, 6, inner, BackgroundSwatch_MouseLeftButtonDown));
            }
            BackgroundSwatchesPanel.Children.Add(CreateCircularSwatchItem(
                "custom", "自定义背景色...", 0, CreateCustomPickerInner(Brushes.Transparent), BackgroundCustomSwatch_MouseLeftButtonDown));
        }

        private bool _hasAppliedAppearanceOnce = false;
        private bool _lastAppliedDwmDark = true;
        private WindowBackdropKind _lastAppliedDwmBackdrop = WindowBackdropKind.None;
        private Color? _lastAppliedDwmFallback = null;
        private double _lastAppliedUiFontScale = double.NaN;
        private bool? _lastSyncedSwatchDark = null;

        private void AccentSwatch_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Border b = sender as Border;
            if (b == null || b.Tag == null) return;
            string nextId = IngestSettings.NormalizeThemeAccentId(b.Tag.ToString());
            if (string.Equals(_settings.ThemeAccentId, nextId, StringComparison.OrdinalIgnoreCase))
                return;
            _settings.ThemeAccentId = nextId;
            ScheduleAsyncSettingsSave();
            ApplyAppearance();
        }

        private void AccentCustomSwatch_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            PickCustomAccentColor();
        }

        private void PickCustomAccentColor()
        {
            AccentPaletteInfo curPal = ThemeCatalog.ResolveAccentPalette(_settings.ThemeAccentId, _settings.CustomAccentHex);
            System.Drawing.Color initCol = ThemeCatalog.ParseDrawingColor(
                curPal.SwatchHex, System.Drawing.Color.FromArgb(0, 120, 212));

            CloseAllPopupsExcept(null);

            using (System.Windows.Forms.ColorDialog dlg = new System.Windows.Forms.ColorDialog())
            {
                dlg.AllowFullOpen = true;
                dlg.FullOpen = true;
                dlg.AnyColor = true;
                dlg.SolidColorOnly = true;
                dlg.Color = initCol;
                dlg.CustomColors = ThemeCatalog.BuildColorDialogCustomColors();

                IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (dlg.ShowDialog(new Win32WindowOwner(hwnd)) == System.Windows.Forms.DialogResult.OK)
                {
                    string hex = string.Format("#FF{0:X2}{1:X2}{2:X2}", dlg.Color.R, dlg.Color.G, dlg.Color.B);
                    _settings.CustomAccentHex = hex;
                    _settings.ThemeAccentId = "custom";
                    SettingsStore.Save(_settings);
                    ApplyAppearance();
                }
            }
        }

        private void BackgroundSwatch_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Border b = sender as Border;
            if (b == null || b.Tag == null) return;
            string nextBg = IngestSettings.NormalizeThemeBackgroundId(b.Tag.ToString());
            if (string.Equals(_settings.ThemeBackgroundId, nextBg, StringComparison.OrdinalIgnoreCase))
                return;
            _settings.ThemeBackgroundId = nextBg;
            ScheduleAsyncSettingsSave();
            ApplyAppearance();
        }

        private void BackgroundCustomSwatch_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            PickCustomBackgroundColor();
        }

        private void PickCustomBackgroundColor()
        {
            ResolvedSurfacePalette curSurf = ThemeCatalog.ResolveSurfacePalette(
                _settings.DarkTheme, _settings.ThemeBackgroundId, _settings.CustomBackgroundHex);
            System.Drawing.Color initCol = ThemeCatalog.ParseDrawingColor(
                _settings.ThemeBackgroundId == "custom" ? _settings.CustomBackgroundHex : curSurf.WindowBgHex,
                System.Drawing.Color.FromArgb(24, 26, 31));

            CloseAllPopupsExcept(null);

            using (System.Windows.Forms.ColorDialog dlg = new System.Windows.Forms.ColorDialog())
            {
                dlg.AllowFullOpen = true;
                dlg.FullOpen = true;
                dlg.AnyColor = true;
                dlg.SolidColorOnly = true;
                dlg.Color = initCol;
                dlg.CustomColors = ThemeCatalog.BuildColorDialogCustomColors();

                IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (dlg.ShowDialog(new Win32WindowOwner(hwnd)) == System.Windows.Forms.DialogResult.OK)
                {
                    string hex = string.Format("#FF{0:X2}{1:X2}{2:X2}", dlg.Color.R, dlg.Color.G, dlg.Color.B);
                    _settings.CustomBackgroundHex = hex;
                    _settings.ThemeBackgroundId = "custom";
                    _settings.DarkTheme = ThemeCatalog.IsColorDark(hex);
                    _settings.ThemeMode = _settings.DarkTheme ? "dark" : "light";
                    SettingsStore.Save(_settings);
                    ApplyAppearance();
                }
            }
        }

        private void ApplyAppearance()
        {
            _settings.ThemeMode = IngestSettings.NormalizeThemeMode(_settings.ThemeMode);
            _settings.ThemeAccentId = IngestSettings.NormalizeThemeAccentId(_settings.ThemeAccentId);
            _settings.CustomAccentHex = IngestSettings.NormalizeCustomAccentHex(_settings.CustomAccentHex);
            _settings.ThemeBackgroundId = IngestSettings.NormalizeThemeBackgroundId(_settings.ThemeBackgroundId);
            _settings.CustomBackgroundHex = IngestSettings.NormalizeCustomBackgroundHex(_settings.CustomBackgroundHex);
            _settings.UiFontScale = IngestSettings.NormalizeFontScale(_settings.UiFontScale);
            if (!string.Equals(_settings.ThemeBackgroundId, "custom", StringComparison.OrdinalIgnoreCase))
                _settings.DarkTheme = IngestSettings.ResolveEffectiveDarkTheme(_settings.ThemeMode, Win11Backdrop.IsSystemDarkTheme());

            bool isFirstApply = !_hasAppliedAppearanceOnce;
            bool fontChanged = isFirstApply || double.IsNaN(_lastAppliedUiFontScale)
                || Math.Abs(_settings.UiFontScale - _lastAppliedUiFontScale) > 0.001;

            ResolvedSurfacePalette surf = App.ApplyThemeResources(
                _settings.DarkTheme,
                _settings.ThemeAccentId,
                _settings.CustomAccentHex,
                _settings.ThemeBackgroundId,
                _settings.CustomBackgroundHex,
                _settings.UiFontScale);
            if (_settings.ThemeBackgroundId == "custom")
                _settings.DarkTheme = surf.EffectiveDark;

            Color? winFallback = null;
            try { winFallback = (Color)ColorConverter.ConvertFromString(surf.WindowBgHex); } catch { }
            bool dwmChanged = isFirstApply
                || _lastAppliedDwmDark != surf.EffectiveDark
                || _lastAppliedDwmBackdrop != surf.BackdropKind
                || _lastAppliedDwmFallback != winFallback;

            if (dwmChanged)
            {
                Win11Backdrop.ApplyWin11Theme(this, surf.EffectiveDark, surf.BackdropKind, winFallback);
                if (_openHistoryWindow != null) _openHistoryWindow.RefreshTheme(surf.EffectiveDark);
                if (_openRenamerWindow != null) _openRenamerWindow.RefreshTheme(surf.EffectiveDark);
                if (_openDetailWindow != null) _openDetailWindow.RefreshTheme(surf.EffectiveDark);
                if (_openUninstallWindow != null) _openUninstallWindow.RefreshTheme(surf.EffectiveDark);
                RefreshActiveConfirmWindowTheme(surf.EffectiveDark);
                _lastAppliedDwmDark = surf.EffectiveDark;
                _lastAppliedDwmBackdrop = surf.BackdropKind;
                _lastAppliedDwmFallback = winFallback;
            }
            else if (_openHistoryWindow != null)
            {
                _openHistoryWindow.RefreshAccentVisuals();
            }

            _hasAppliedAppearanceOnce = true;
            _lastAppliedUiFontScale = _settings.UiFontScale;

            if (AppearanceScaleBadgeText != null)
                AppearanceScaleBadgeText.Text = string.Format("{0}%", (int)Math.Round(_settings.UiFontScale * 100.0));

            AccentPaletteInfo resolvedAccent = ThemeCatalog.ResolveAccentPalette(_settings.ThemeAccentId, _settings.CustomAccentHex);
            if (isFirstApply)
                SyncSettingsPopupState();
            else
                SyncSettingsAppearanceSwatchesOnly(surf, resolvedAccent);

            RefreshTrayIconVisual(resolvedAccent);

            if (isFirstApply)
            {
                SyncLogPanelState();
                RebuildCategoryCards();
            }

            // Only recalculate tile heights, list column widths, and responsive layout when font scale actually changed
            if (fontChanged)
            {
                if (AppearancePopup != null && AppearancePopup.IsOpen)
                    UpdateAppearancePopupOffset();
                if (SettingsPopup != null && SettingsPopup.IsOpen)
                    UpdateSettingsPopupOffset();
                if (ToolboxPopup != null && ToolboxPopup.IsOpen)
                    UpdateToolboxPopupOffset();
                InvalidateTilePanelMetrics();
                _lastListColWidthBucket = -1;
                UpdateResponsiveLayout();
            }
        }

        private void RefreshActiveConfirmWindowTheme(bool darkTheme)
        {
            Window confirm = _activeConfirmWindow;
            if (confirm == null) return;

            SafeCutConfirmWindow safeCut = confirm as SafeCutConfirmWindow;
            if (safeCut != null)
            {
                safeCut.RefreshTheme(darkTheme);
                return;
            }
            DuplicateArchiveConfirmWindow dup = confirm as DuplicateArchiveConfirmWindow;
            if (dup != null)
            {
                dup.RefreshTheme(darkTheme);
            }
        }

        private static string GetAppDisplayVersion()
        {
            try
            {
                System.Reflection.Assembly asm = typeof(MainWindow).Assembly;
                object[] attrs = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false);
                if (attrs != null && attrs.Length > 0)
                {
                    System.Reflection.AssemblyInformationalVersionAttribute info =
                        attrs[0] as System.Reflection.AssemblyInformationalVersionAttribute;
                    if (info != null && !string.IsNullOrWhiteSpace(info.InformationalVersion))
                        return info.InformationalVersion.Trim();
                }
                Version v = asm.GetName().Version;
                if (v != null)
                    return string.Format("{0}.{1}", v.Major, v.Minor);
            }
            catch { }
            return "1.0";
        }

        private void SyncSettingsAppearanceSwatchesOnly(ResolvedSurfacePalette surf, AccentPaletteInfo resolvedAccent)
        {
            bool prevLoading = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                string themeMode = IngestSettings.NormalizeThemeMode(_settings.ThemeMode);
                if (SystemThemeRadio != null) SystemThemeRadio.IsChecked = string.Equals(themeMode, "system", StringComparison.Ordinal);
                if (DarkThemeRadio != null) DarkThemeRadio.IsChecked = string.Equals(themeMode, "dark", StringComparison.Ordinal);
                if (LightThemeRadio != null) LightThemeRadio.IsChecked = string.Equals(themeMode, "light", StringComparison.Ordinal);

                Brush accentBr = TryFindResource("AccentBrush") as Brush ?? Brushes.Orange;
                Brush innerBorderBr = TryFindResource("BorderStrongBrush") as Brush ?? Brushes.Gray;
                bool darkModeChanged = !_lastSyncedSwatchDark.HasValue || _lastSyncedSwatchDark.Value != surf.EffectiveDark;
                _lastSyncedSwatchDark = surf.EffectiveDark;

                if (AccentSwatchesPanel != null)
                {
                    string accentId = resolvedAccent.Id;
                    foreach (UIElement el in AccentSwatchesPanel.Children)
                    {
                        Border b = el as Border;
                        if (b == null || b.Tag == null) continue;
                        string tagId = b.Tag.ToString();
                        bool match = string.Equals(tagId, accentId, StringComparison.OrdinalIgnoreCase);
                        b.BorderBrush = match ? accentBr : Brushes.Transparent;

                        if (string.Equals(tagId, "custom", StringComparison.OrdinalIgnoreCase))
                        {
                            Border inner = b.Child as Border;
                            if (inner != null)
                            {
                                string normHex = IngestSettings.NormalizeCustomAccentHex(_settings.CustomAccentHex);
                                UpdateCustomSwatchInnerVisual(b, inner, accentId == "custom", normHex, "自定义强调色", innerBorderBr);
                            }
                        }
                        else if (darkModeChanged && string.Equals(tagId, "glass", StringComparison.OrdinalIgnoreCase))
                        {
                            Border inner = b.Child as Border;
                            if (inner != null)
                            {
                                inner.Background = CreateLiquidGlassSwatchBrush(false, surf.EffectiveDark);
                                inner.BorderBrush = CreateLiquidGlassSwatchBorderBrush(surf.EffectiveDark);
                            }
                        }
                    }
                }

                if (AccentModeBadgeText != null)
                    AccentModeBadgeText.Text = resolvedAccent.Name;

                if (BackgroundSwatchesPanel != null)
                {
                    string activeBgId = ThemeCatalog.NormalizeBackgroundId(_settings.ThemeBackgroundId);
                    foreach (UIElement el in BackgroundSwatchesPanel.Children)
                    {
                        Border b = el as Border;
                        if (b == null || b.Tag == null) continue;
                        string tagId = b.Tag.ToString();
                        bool match = string.Equals(tagId, activeBgId, StringComparison.OrdinalIgnoreCase);
                        b.BorderBrush = match ? accentBr : Brushes.Transparent;

                        Border inner = b.Child as Border;
                        if (inner == null) continue;

                        if (string.Equals(tagId, "custom", StringComparison.OrdinalIgnoreCase))
                        {
                            inner.BorderBrush = innerBorderBr;
                            string normHex = IngestSettings.NormalizeCustomBackgroundHex(_settings.CustomBackgroundHex);
                            UpdateCustomSwatchInnerVisual(b, inner, activeBgId == "custom", normHex, "自定义背景色", innerBorderBr);
                        }
                        else if (darkModeChanged)
                        {
                            inner.BorderBrush = innerBorderBr;
                            if (string.Equals(tagId, "glass", StringComparison.OrdinalIgnoreCase))
                            {
                                BackgroundPaletteInfo info = ThemeCatalog.GetBackgroundPalette(tagId);
                                inner.Background = CreateLiquidGlassSwatchBrush(true, surf.EffectiveDark);
                                inner.BorderBrush = CreateLiquidGlassSwatchBorderBrush(surf.EffectiveDark);
                                if (!Win11Backdrop.SupportsMicaAlt)
                                    b.ToolTip = "液态玻璃（静态光泽模式；Win11 22H2+ 支持 Mica Alt 柔透）";
                                else
                                    b.ToolTip = surf.EffectiveDark ? info.DarkTooltip : info.LightTooltip;
                            }
                            else if (string.Equals(tagId, "pudding", StringComparison.OrdinalIgnoreCase))
                            {
                                BackgroundPaletteInfo info = ThemeCatalog.GetBackgroundPalette(tagId);
                                inner.Background = CreateFrostedPuddingSwatchBrush(surf.EffectiveDark);
                                if (!Win11Backdrop.SupportsMicaAlt)
                                    b.ToolTip = surf.EffectiveDark
                                        ? "焦糖布丁（静态暖焦糖模式；Win11 22H2+ 支持 Mica Alt 柔透）"
                                        : "奶油布丁（静态奶油色模式；Win11 22H2+ 支持 Mica Alt 柔透）";
                                else
                                    b.ToolTip = surf.EffectiveDark ? info.DarkTooltip : info.LightTooltip;
                            }
                            else
                            {
                                BackgroundPaletteInfo info = ThemeCatalog.GetBackgroundPalette(tagId);
                                string swatchHex = surf.EffectiveDark ? info.DarkSwatchHex : info.LightSwatchHex;
                                SolidColorBrush swBr = new SolidColorBrush((Color)ColorConverter.ConvertFromString(swatchHex));
                                swBr.Freeze();
                                inner.Background = swBr;
                                if (string.Equals(tagId, "mica", StringComparison.OrdinalIgnoreCase) && !Win11Backdrop.SupportsMica)
                                    b.ToolTip = "默认实色（当前系统不支持 Win11 Mica 透明，已自动切换实色）";
                                else
                                    b.ToolTip = surf.EffectiveDark ? info.DarkTooltip : info.LightTooltip;
                            }
                        }
                    }
                }

                if (BackgroundModeBadgeText != null)
                    BackgroundModeBadgeText.Text = surf.DisplayLabel;
            }
            finally
            {
                _isLoadingUi = prevLoading;
            }
        }

        private void SyncAppearancePopupState()
        {
            bool prevLoading = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                ResolvedSurfacePalette surf = ThemeCatalog.ResolveSurfacePalette(
                    _settings.DarkTheme, _settings.ThemeBackgroundId, _settings.CustomBackgroundHex);
                AccentPaletteInfo resolvedAccent = ThemeCatalog.ResolveAccentPalette(
                    _settings.ThemeAccentId, _settings.CustomAccentHex);

                SyncSettingsAppearanceSwatchesOnly(surf, resolvedAccent);

                bool isCoverFit = string.Equals(
                    IngestSettings.NormalizeThumbnailFitMode(_settings.ThumbnailFitMode), "cover", StringComparison.OrdinalIgnoreCase);
                if (ThumbFitContainRadio != null) ThumbFitContainRadio.IsChecked = !isCoverFit;
                if (ThumbFitCoverRadio != null) ThumbFitCoverRadio.IsChecked = isCoverFit;
                bool isAspect169 = string.Equals(
                    IngestSettings.NormalizeThumbnailAspectRatio(_settings.ThumbnailAspectRatio), "16:9", StringComparison.OrdinalIgnoreCase);
                if (ThumbAspect32Radio != null) ThumbAspect32Radio.IsChecked = !isAspect169;
                if (ThumbAspect169Radio != null) ThumbAspect169Radio.IsChecked = isAspect169;
                if (PureImageModeToggle != null)
                    PureImageModeToggle.IsChecked = _settings.PureImageGridMode;
            }
            finally
            {
                _isLoadingUi = prevLoading;
            }
        }

        private void SyncSettingsPopupState()
        {
            _isLoadingUi = true;
            try
            {
                SyncAppearancePopupState();

                string tqMode = IngestSettings.NormalizeThumbnailQualityMode(_settings.ThumbnailQualityMode);
                if (ThumbQualityAutoRadio != null) ThumbQualityAutoRadio.IsChecked = (tqMode == "auto");
                if (ThumbQualityHighRadio != null) ThumbQualityHighRadio.IsChecked = (tqMode == "high");
                if (ThumbQualityMediumRadio != null) ThumbQualityMediumRadio.IsChecked = (tqMode == "medium");
                if (ThumbQualityLowRadio != null) ThumbQualityLowRadio.IsChecked = (tqMode == "low");

                if (PreventSleepToggle != null)
                    PreventSleepToggle.IsChecked = _settings.PreventSystemSleep;
                if (PromptNewCardToggle != null)
                    PromptNewCardToggle.IsChecked = _settings.PromptOnNewCardInserted;
                if (KeepProtectedOnCutToggle != null)
                    KeepProtectedOnCutToggle.IsChecked = _settings.KeepProtectedOnCut;
                if (PlayCompletionSoundToggle != null)
                    PlayCompletionSoundToggle.IsChecked = _settings.PlayCompletionSound;
                if (ExportMhlCsvCheck != null)
                    ExportMhlCsvCheck.IsChecked = _settings.ExportMhlCsv;
                if (HideEmptyCategoryCardsToggle != null)
                    HideEmptyCategoryCardsToggle.IsChecked = _settings.HideEmptyCategoryCards;
                if (HideOtherCategoryCardToggle != null)
                    HideOtherCategoryCardToggle.IsChecked = _settings.HideOtherCategoryCard;

                string ioMode = IngestSettings.NormalizeMultiCardIoMode(_settings.MultiCardIoMode);
                if (MultiCardIoAutoRadio != null) MultiCardIoAutoRadio.IsChecked = (ioMode == "auto");
                if (MultiCardIoParallelRadio != null) MultiCardIoParallelRadio.IsChecked = (ioMode == "parallel");
                if (MultiCardIoSequentialRadio != null) MultiCardIoSequentialRadio.IsChecked = (ioMode == "sequential");

                int cb = _settings.CloseBehavior;
                if (cb != 0 && cb != 1 && cb != 2) cb = 2;
                if (CloseTrayWhenCopyingRadio != null) CloseTrayWhenCopyingRadio.IsChecked = (cb == 2);
                if (CloseAlwaysTrayRadio != null) CloseAlwaysTrayRadio.IsChecked = (cb == 1);
                if (CloseExitRadio != null) CloseExitRadio.IsChecked = (cb == 0);

                if (AppVersionFooterText != null)
                    AppVersionFooterText.Text = "Pudding v" + GetAppDisplayVersion();
            }
            finally
            {
                _isLoadingUi = false;
            }
        }

        private static void UpdateCustomSwatchInnerVisual(Border outer, Border inner, bool isActive, string normHex, string titlePrefix, Brush innerBorderBr)
        {
            TextBlock glyph = inner.Child as TextBlock;
            if (isActive)
            {
                inner.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(normHex));
                inner.BorderThickness = new Thickness(1);
                inner.BorderBrush = innerBorderBr;
                outer.ToolTip = titlePrefix + " (#" + normHex.Substring(3) + ") · 点击重选";
                if (glyph != null)
                    glyph.Foreground = ThemeCatalog.IsColorDark(normHex) ? Brushes.White : new SolidColorBrush(Color.FromRgb(24, 25, 27));
            }
            else
            {
                inner.Background = CreateCustomRainbowBrush();
                inner.BorderThickness = new Thickness(0);
                outer.ToolTip = titlePrefix + "...";
                if (glyph != null) glyph.Foreground = Brushes.White;
            }
        }

        private void AppearanceBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAllPopupsExcept(AppearancePopup);
            if (AppearancePopup == null) return;
            if (AppearancePopup.IsOpen)
            {
                AppearancePopup.IsOpen = false;
                return;
            }
            if ((DateTime.UtcNow - _appearancePopupClosedUtc).TotalMilliseconds < 220)
                return;
            SyncAppearancePopupState();
            UpdateAppearancePopupOffset();
            AppearancePopup.IsOpen = true;
        }

        private void AppearancePopup_Closed(object sender, EventArgs e)
        {
            _appearancePopupClosedUtc = DateTime.UtcNow;
        }

        private void SettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAllPopupsExcept(SettingsPopup);
            if (SettingsPopup == null) return;
            if (SettingsPopup.IsOpen)
            {
                SettingsPopup.IsOpen = false;
                return;
            }
            if ((DateTime.UtcNow - _settingsPopupClosedUtc).TotalMilliseconds < 220)
                return;
            SyncSettingsPopupState();
            UpdateSettingsPopupOffset();
            SettingsPopup.IsOpen = true;
            RefreshThumbCacheStatsAsync();
        }

        private async void RefreshThumbCacheStatsAsync()
        {
            if (ThumbCacheStatsText == null) return;
            ThumbCacheStatsText.Text = "正在统计缓存...";
            if (ClearThumbCacheBtn != null) ClearThumbCacheBtn.IsEnabled = false;
            try
            {
                int count = 0;
                long bytes = 0;
                await Task.Run(delegate
                {
                    IngestThumbnailService.GetCacheStats(out count, out bytes);
                });
                if (_isClosingApp) return;
                ThumbCacheStatsText.Text = count > 0
                    ? string.Format("已缓存 {0} 项 · {1}", count, FormatUtilities.FormatBytes(bytes))
                    : "暂无磁盘缓存（0 B）";
                if (ClearThumbCacheBtn != null) ClearThumbCacheBtn.IsEnabled = count > 0;
            }
            catch
            {
                if (!_isClosingApp && ThumbCacheStatsText != null)
                    ThumbCacheStatsText.Text = "缓存状态不可用";
            }
        }

        private async void ClearThumbCacheBtn_Click(object sender, RoutedEventArgs e)
        {
            if (ClearThumbCacheBtn != null) ClearThumbCacheBtn.IsEnabled = false;
            if (ThumbCacheStatsText != null) ThumbCacheStatsText.Text = "正在清理缓存...";
            try
            {
                int deleted = 0;
                long freed = 0;
                await Task.Run(delegate
                {
                    deleted = IngestThumbnailService.ClearDiskCache(out freed);
                });
                if (_isClosingApp) return;
                if (ThumbCacheStatsText != null)
                    ThumbCacheStatsText.Text = "暂无磁盘缓存（0 B）";
                string msg = deleted > 0
                    ? string.Format("已清理 {0} 项本地缩略图缓存，释放 {1}。", deleted, FormatUtilities.FormatBytes(freed))
                    : "本地缩略图缓存已为空。";
                AppendLog("[缓存] " + msg);
                ShowInlineToast(msg, "success");
            }
            catch (Exception ex)
            {
                if (!_isClosingApp)
                {
                    AppendLog("[缓存] 清理失败: " + ex.Message);
                    ShowInlineToast("清理缩略图缓存失败：" + ex.Message, "warn");
                    RefreshThumbCacheStatsAsync();
                }
            }
        }

        private void SettingsPopup_Closed(object sender, EventArgs e)
        {
            _settingsPopupClosedUtc = DateTime.UtcNow;
        }

        private void AppVersionFooterBtn_Click(object sender, RoutedEventArgs e)
        {
            if (SettingsPopup != null) SettingsPopup.IsOpen = false;
            try
            {
                string logsDir = IOPath.Combine(SettingsStore.GetSettingsDirectory(), "logs");
                Directory.CreateDirectory(logsDir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = logsDir,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                ShowInlineToast("无法打开日志目录：" + ex.Message, "warn");
            }
        }

        private void ResetAppearanceMenuBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_settings == null) return;
            _settings.ResetAppearanceToDefaults();
            SettingsStore.Save(_settings);
            ApplyAppearance();
            SyncAppearancePopupState();
            ApplyThumbnailFitModeVisual();
            ApplyThumbnailAspectRatioVisual();
            ApplyPureImageModeVisual();

            AppendLog("[设置] 已重置外观设置为默认值（跟随系统 Mica · 经典钴蓝 · 100% 字号）。");
            ShowInlineToast("已重置外观设置为默认值。", "success");
        }

        private void ResetAllSettingsMenuBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_settings == null) return;

            if (_isCopying || _isStartingIngest)
            {
                CloseAllPopupsExcept(null);
                ShowInlineToast("正在执行归档校验任务，请等待完成后再重置软件所有设置。", "warn");
                return;
            }

            CloseAllPopupsExcept(null);

            MessageBoxResult confirm = MessageBox.Show(
                this,
                "确定要将 Pudding 的所有设置恢复为出厂默认值吗？\n\n"
                + "将重置外观主题、归档目标与收藏/最近目录、智能分拣与校验策略、转码联动及窗口尺寸记忆。\n"
                + "（不会删除磁盘上的任何素材文件，也不会清空「传输历史记录」。）",
                "重置软件所有设置",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes)
                return;

            _settings = IngestSettings.ResetAllToDefaults();
            SettingsStore.Save(_settings);

            ClearTargetVerifyStateAndBanner(true);
            LoadSettingsIntoUi();
            ApplyAppearance();

            RebuildScopedStatsFromItems();
            RebuildScopeBar();
            RebuildActiveSourcesChips();
            RebuildCategoryCards();
            RebuildSubFilterPills();
            RebuildInspectorList();
            UpdateSelectionSummaries();
            UpdateTargetPreviews();
            UpdateSourceStatusHintText();
            UpdateNonNikonNoticeBanner(false);

            AppendLog("[设置] 已将软件所有设置恢复为出厂默认值（传输历史记录已保留）。");
            ShowInlineToast("已将软件所有设置恢复为默认值（传输历史记录已保留）。", "success");
        }

        private void ThemeModeRadio_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            RadioButton rb = sender as RadioButton;
            string mode = null;
            if (rb != null && rb.Tag != null)
                mode = IngestSettings.NormalizeThemeMode(rb.Tag.ToString());
            else if (SystemThemeRadio != null && SystemThemeRadio.IsChecked == true)
                mode = "system";
            else if (DarkThemeRadio != null && DarkThemeRadio.IsChecked == true)
                mode = "dark";
            else
                mode = "light";

            if (string.Equals(_settings.ThemeMode, mode, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(_settings.ThemeBackgroundId, "custom", StringComparison.OrdinalIgnoreCase))
                return;

            _settings.ThemeMode = mode;
            bool wantDark = IngestSettings.ResolveEffectiveDarkTheme(mode, Win11Backdrop.IsSystemDarkTheme());
            _settings.DarkTheme = wantDark;
            if (string.Equals(_settings.ThemeBackgroundId, "custom", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(mode, "system", StringComparison.Ordinal) ||
                    ThemeCatalog.IsColorDark(_settings.CustomBackgroundHex) != wantDark)
                {
                    _settings.ThemeBackgroundId = "mica";
                }
            }
            ScheduleAsyncSettingsSave();
            ApplyAppearance();
        }

        private void ScheduleSystemThemeSync()
        {
            if (_isClosingApp || _isSmokeMode || _settings == null) return;
            if (!string.Equals(IngestSettings.NormalizeThemeMode(_settings.ThemeMode), "system", StringComparison.Ordinal))
                return;
            try
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(delegate
                {
                    if (_isClosingApp || _isSmokeMode || _settings == null) return;
                    if (!string.Equals(IngestSettings.NormalizeThemeMode(_settings.ThemeMode), "system", StringComparison.Ordinal))
                        return;
                    if (string.Equals(_settings.ThemeBackgroundId, "custom", StringComparison.OrdinalIgnoreCase))
                        return;
                    bool sysDark = Win11Backdrop.IsSystemDarkTheme();
                    if (sysDark != _settings.DarkTheme)
                    {
                        _settings.DarkTheme = sysDark;
                        ApplyAppearance();
                    }
                }));
            }
            catch { }
        }

        private void FontScaleDown_Click(object sender, RoutedEventArgs e) { StepFontScale(-1, false); }
        private void FontScaleUp_Click(object sender, RoutedEventArgs e) { StepFontScale(1, false); }
        private void FontScaleReset_Click(object sender, RoutedEventArgs e)
        {
            if (Math.Abs(IngestSettings.NormalizeFontScale(_settings.UiFontScale) - 1.0) < 0.005)
                return;
            _settings.UiFontScale = 1.0;
            ScheduleAsyncSettingsSave();
            ApplyAppearance();
        }

        private void StepFontScale(int delta, bool showToast)
        {
            double cur = IngestSettings.NormalizeFontScale(_settings.UiFontScale);
            double nextScale = ThemeCatalog.StepFontScaleValue(cur, delta);
            int pct = (int)Math.Round(nextScale * 100.0);
            if (Math.Abs(nextScale - cur) < 0.005)
            {
                if (showToast)
                    ShowInlineToast(delta > 0 ? string.Format("界面字号已达最大 ({0}%)", pct) : string.Format("界面字号已达最小 ({0}%)", pct), "info");
                return;
            }
            _settings.UiFontScale = nextScale;
            ScheduleAsyncSettingsSave();
            ApplyAppearance();
            if (showToast)
                ShowInlineToast(string.Format("界面字号已调整为 {0}% (Ctrl+/-)", pct), "info");
        }

        private void CategoryVisibilityToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            bool prevHideOther = _settings.HideOtherCategoryCard;
            if (HideEmptyCategoryCardsToggle != null)
                _settings.HideEmptyCategoryCards = (HideEmptyCategoryCardsToggle.IsChecked == true);
            if (HideOtherCategoryCardToggle != null)
                _settings.HideOtherCategoryCard = (HideOtherCategoryCardToggle.IsChecked == true);
            SettingsStore.Save(_settings);

            bool hideOtherChanged = (_settings.HideOtherCategoryCard != prevHideOther);
            if (_settings.HideOtherCategoryCard && hideOtherChanged)
            {
                foreach (MediaItem it in _allItems)
                {
                    if (IsHiddenOtherItem(it))
                        it.IsSelected = false;
                }
            }

            RebuildScopedStatsFromItems();
            RebuildScopeBar();
            RebuildActiveSourcesChips();
            RebuildCategoryCards();
            RebuildSubFilterPills();
            if (hideOtherChanged)
                RebuildInspectorList();
            UpdateSelectionSummaries();
            UpdateTargetPreviews();
            UpdateSourceStatusHintText();
            UpdateNonNikonNoticeBanner(false);
        }

        private void PreventSleepToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            _settings.PreventSystemSleep = (PreventSleepToggle.IsChecked == true);
            SettingsStore.Save(_settings);
            if (_isCopying)
            {
                Win11Backdrop.SetSystemSleepPrevented(_settings.PreventSystemSleep);
                AppendLog(_settings.PreventSystemSleep
                    ? "[电源] 已开启防休眠保护（拷卡校验期间保持主机唤醒）。"
                    : "[电源] 已关闭防休眠保护，允许系统按电源计划自动休眠。");
            }
        }

        private void PromptNewCardToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            _settings.PromptOnNewCardInserted = (PromptNewCardToggle.IsChecked == true);
            SettingsStore.Save(_settings);
            if (!_settings.PromptOnNewCardInserted)
                HideNewCardPromptBanner();
        }

        private void KeepProtectedOnCutToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            _settings.KeepProtectedOnCut = (KeepProtectedOnCutToggle.IsChecked == true);
            SettingsStore.Save(_settings);
            AppendLog(_settings.KeepProtectedOnCut
                ? "[安全剪切] 已开启「剪切时保留机内加锁原件」保护。"
                : "[安全剪切] 已关闭「剪切时保留机内加锁原件」保护（机内加锁文件校验后也将被移除）。");
        }

        private void PlayCompletionSoundToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            _settings.PlayCompletionSound = (PlayCompletionSoundToggle.IsChecked == true);
            SettingsStore.Save(_settings);
            AppendLog(_settings.PlayCompletionSound
                ? "[提示音] 已开启归档完成轻提示音。"
                : "[提示音] 已关闭归档完成提示音。");
        }

        private void ThumbnailQualityRadio_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            RadioButton rb = sender as RadioButton;
            if (rb == null || rb.Tag == null) return;
            string nextMode = IngestSettings.NormalizeThumbnailQualityMode(rb.Tag.ToString());
            if (string.Equals(_settings.ThumbnailQualityMode, nextMode, StringComparison.Ordinal))
                return;
            _settings.ThumbnailQualityMode = nextMode;
            SettingsStore.Save(_settings);
            AppendLog(nextMode == "auto"
                ? string.Format("[缩略图] 已切换为「自动」画质模式（本机基线：{0}，慢卡按卡独立降档不误伤快卡）。",
                    _hardwareThumbBaseline == ThumbnailQualityTier.Medium ? "中画质 200px" : "高画质 420px")
                : (nextMode == "low"
                    ? "[缩略图] 已切换为「低画质」极致轻量模式（128px 解码 + 极小机内嵌图 + 单路低优先级读取 + 450 张低内存上限）。"
                    : (nextMode == "medium"
                        ? "[缩略图] 已切换为「中画质」省资源模式（200px 轻量解码 + 小尺寸嵌图优先 + 单路低优先级读取）。"
                        : "[缩略图] 已切换为「高画质」模式（锁定 420px 高清缩略图）。")));
            ReloadVisibleThumbnailsForQualityChange();
        }

        private void MultiCardIoModeRadio_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            RadioButton rb = sender as RadioButton;
            if (rb == null || rb.Tag == null) return;
            string mode = IngestSettings.NormalizeMultiCardIoMode(rb.Tag.ToString());
            if (string.Equals(_settings.MultiCardIoMode, mode, StringComparison.Ordinal))
                return;
            _settings.MultiCardIoMode = mode;
            SettingsStore.Save(_settings);
            string label = mode == "parallel"
                ? "强制并发（最多 3 路独立物理源并发）"
                : (mode == "sequential"
                    ? "顺序排队（单流逐卡读取）"
                    : "自动（目标为 SSD/NVMe 时多卡并发，机械硬盘/NAS 自动顺序）");
            AppendLog("[多卡调度] 已切换多卡读取调度为：" + label);
        }

        private void CloseBehaviorRadio_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            RadioButton rb = sender as RadioButton;
            int val;
            if (rb != null && rb.Tag != null && int.TryParse(rb.Tag.ToString(), out val))
            {
                _settings.CloseBehavior = (val == 0 || val == 1 || val == 2) ? val : 2;
                SettingsStore.Save(_settings);
            }
        }

        // Custom caption bar button handlers (drag/double-click maximize handled natively via WindowChrome CaptionHeight=32)
        private void MinimizeCaptionBtn_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void MaximizeCaptionBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleMaximizeCaptionState();
        }

        private void CloseCaptionBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void ToggleMaximizeCaptionState()
        {
            WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
            UpdateWindowChromeForState();
        }

        private void UpdateWindowChromeForState()
        {
            bool isMax = (WindowState == WindowState.Maximized);
            if (MaximizeCaptionGlyph != null)
                MaximizeCaptionGlyph.Text = isMax ? "\uE923" : "\uE922";
            if (MaximizeCaptionBtn != null)
                MaximizeCaptionBtn.ToolTip = isMax ? "还原" : "最大化";

            Thickness comp = isMax
                ? Win11Backdrop.GetMaximizedChromeBorderCompensationDip(this)
                : new Thickness(0.0);
            if (RootGrid != null && !RootGrid.Margin.Equals(comp))
                RootGrid.Margin = comp;
            if (MainWindowChrome != null)
            {
                double desiredCapH = 32.0 + comp.Top;
                if (Math.Abs(MainWindowChrome.CaptionHeight - desiredCapH) > 0.25)
                    MainWindowChrome.CaptionHeight = desiredCapH;
            }
        }

        private void ReapplyDwmBackdropAfterStateChange()
        {
            if (!_hasAppliedAppearanceOnce || _isClosingApp) return;
            Win11Backdrop.ApplyWin11Theme(this, _lastAppliedDwmDark, _lastAppliedDwmBackdrop, _lastAppliedDwmFallback);
        }

    }
}
