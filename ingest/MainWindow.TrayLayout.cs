using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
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
        // System Tray & Single-Instance Wake IPC
        // ------------------------------------------------------------
        private void InitializeTrayIcon()
        {
            if (_trayIcon != null) return;
            try
            {
                try
                {
                    string exeLoc = System.Reflection.Assembly.GetExecutingAssembly().Location;
                    if (!string.IsNullOrEmpty(exeLoc) && File.Exists(exeLoc))
                    {
                        _generatedTrayIcon = System.Drawing.Icon.ExtractAssociatedIcon(exeLoc);
                        if (_generatedTrayIcon != null) _usingBrandTrayIcon = true;
                    }
                }
                catch { }

                if (_generatedTrayIcon == null)
                {
                    AccentPaletteInfo pal = ThemeCatalog.ResolveAccentPalette(_settings.ThemeAccentId, _settings.CustomAccentHex);
                    _generatedTrayIcon = ThemeCatalog.CreateSafeTrayIcon(pal.SwatchHex, ThemeCatalog.GetContrastingTextHex(pal.SwatchHex));
                }

                System.Windows.Forms.ContextMenuStrip menu = new System.Windows.Forms.ContextMenuStrip();
                _trayStatusItem = new System.Windows.Forms.ToolStripMenuItem("状态：空闲就绪");
                _trayStatusItem.Enabled = false;
                menu.Items.Add(_trayStatusItem);
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

                System.Windows.Forms.ToolStripMenuItem showItem = new System.Windows.Forms.ToolStripMenuItem("显示主窗口");
                showItem.Click += delegate { Dispatcher.BeginInvoke(new Action(RestoreFromTray)); };
                menu.Items.Add(showItem);

                System.Windows.Forms.ToolStripMenuItem exitItem = new System.Windows.Forms.ToolStripMenuItem("彻底退出");
                exitItem.Click += delegate { Dispatcher.BeginInvoke(new Action(RequestRealExit)); };
                menu.Items.Add(exitItem);

                _trayIcon = new System.Windows.Forms.NotifyIcon();
                _trayIcon.Icon = _generatedTrayIcon;
                _trayIcon.Text = "Pudding - 空闲就绪";
                _trayIcon.ContextMenuStrip = menu;
                _trayIcon.Visible = true;
                _trayIcon.DoubleClick += delegate { Dispatcher.BeginInvoke(new Action(RestoreFromTray)); };
                _trayIcon.MouseClick += delegate(object s, System.Windows.Forms.MouseEventArgs args)
                {
                    if (args.Button == System.Windows.Forms.MouseButtons.Left)
                        Dispatcher.BeginInvoke(new Action(RestoreFromTray));
                };
            }
            catch { }
        }

        private void RefreshTrayIconVisual(AccentPaletteInfo pal)
        {
            if (_trayIcon == null || pal == null || _usingBrandTrayIcon) return;
            try
            {
                System.Drawing.Icon next = ThemeCatalog.CreateSafeTrayIcon(pal.SwatchHex, ThemeCatalog.GetContrastingTextHex(pal.SwatchHex));
                System.Drawing.Icon prev = _generatedTrayIcon;
                _generatedTrayIcon = next;
                _trayIcon.Icon = next;
                if (prev != null) prev.Dispose();
            }
            catch { }
        }

        private void UpdateTrayStatus(string statusText)
        {
            if (_trayIcon == null) return;
            string t = string.IsNullOrEmpty(statusText) ? "Pudding" : statusText;
            if (_trayStatusItem != null) _trayStatusItem.Text = "状态：" + t;
            if (t.Length > 63) t = t.Substring(0, 60) + "...";
            _trayIcon.Text = t;
        }

        private void MinimizeToTray()
        {
            ShowInTaskbar = false;
            Hide();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = true;
                UpdateTrayStatus(_isCopying ? "正在后台拷卡校验..." : "后台待命");
                if (!_trayBalloonShown)
                {
                    _trayBalloonShown = true;
                    string msg = _isCopying
                        ? "拷卡与 SHA-256 校验仍在后台运行，点击右下角托盘图标可恢复界面。"
                        : "已缩进系统托盘，点击右下角图标可随时恢复，右键可彻底退出。";
                    try { _trayIcon.ShowBalloonTip(3000, "Pudding 已最小化到托盘", msg, System.Windows.Forms.ToolTipIcon.Info); }
                    catch { }
                }
            }
        }

        private void RestoreFromTray()
        {
            ShowInTaskbar = true;
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }

        private void RequestRealExit()
        {
            if (_isCopying)
            {
                RestoreFromTray();
                MessageBoxResult r = MessageBox.Show(this, "当前正在执行拷卡与 SHA-256 校验，确定中止并退出吗？", "确认退出",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r != MessageBoxResult.Yes) return;
            }
            _isExplicitExit = true;
            Close();
        }

        private void StartIpcServer()
        {
            _ipcCts = new CancellationTokenSource();
            CancellationToken token = _ipcCts.Token;
            string pipeName = App.GetScopedIpcPipeName();
            PipeSecurity pipeSec = null;
            try
            {
                WindowsIdentity currentId = WindowsIdentity.GetCurrent();
                if (currentId != null && currentId.User != null)
                {
                    pipeSec = new PipeSecurity();
                    pipeSec.AddAccessRule(new PipeAccessRule(currentId.User, PipeAccessRights.FullControl, AccessControlType.Allow));
                }
            }
            catch { pipeSec = null; }

            Task.Run(async delegate
            {
                while (!token.IsCancellationRequested && !_isClosingApp)
                {
                    try
                    {
                        using (NamedPipeServerStream server = pipeSec != null
                            ? new NamedPipeServerStream(pipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, pipeSec)
                            : new NamedPipeServerStream(pipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                        {
                            await server.WaitForConnectionAsync(token);
                            MemoryStream ms = new MemoryStream();
                            byte[] chunk = new byte[4096];
                            using (CancellationTokenSource readCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                            {
                                readCts.CancelAfter(1500);
                                while (ms.Length < 1024 * 1024)
                                {
                                    int n = await server.ReadAsync(chunk, 0, chunk.Length, readCts.Token);
                                    if (n <= 0) break;
                                    int zeroIdx = Array.IndexOf(chunk, (byte)0, 0, n);
                                    if (zeroIdx >= 0)
                                    {
                                        if (zeroIdx > 0) ms.Write(chunk, 0, zeroIdx);
                                        break;
                                    }
                                    ms.Write(chunk, 0, n);
                                }
                            }
                            try { server.WriteByte(1); server.Flush(); } catch { }

                            string raw = Encoding.UTF8.GetString(ms.ToArray());
                            string[] args = string.IsNullOrEmpty(raw)
                                ? new string[0]
                                : raw.Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

                            await Dispatcher.InvokeAsync(new Action(delegate
                            {
                                RestoreFromTray();
                                if (args.Length > 0 && !_isCopying && !_isStartingIngest)
                                {
                                    string scanCand = null;
                                    for (int ai = 0; ai < args.Length; ai++)
                                    {
                                        string cand = (args[ai] ?? "").Trim();
                                        if (!string.IsNullOrEmpty(cand) &&
                                            !cand.StartsWith("\\\\", StringComparison.Ordinal) &&
                                            Directory.Exists(cand))
                                        {
                                            scanCand = cand;
                                        }
                                    }
                                    if (!string.IsNullOrEmpty(scanCand))
                                    {
                                        SetActiveSourceAndScan(scanCand);
                                    }
                                }
                            }));
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch
                    {
                        if (!token.IsCancellationRequested) Thread.Sleep(200);
                    }
                }
            }, token);
        }

        private int _lastLayoutMode = -1; // 0 = stacked, 1 = compactHalf, 2 = full
        private int _lastWrapSearchSort = -1;
        private int _lastSubFilterLayoutMode = -1; // 0 = hidden, 1 = inline Row 0, 2 = dropped Row 2
        private int _lastWrapBanner = -1;
        private int _lastFooterMode = -1;
        private int _lastListColWidthBucket = -1;
        private double _lastStackedLeftMaxH = -1.0;
        private bool _displayEventsSubscribed = false;

        private void SubscribeDisplaySettingsEvents()
        {
            if (_displayEventsSubscribed || _isSmokeMode) return;
            try
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;
                Microsoft.Win32.SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
                _displayEventsSubscribed = true;
            }
            catch { }
        }

        private void UnsubscribeDisplaySettingsEvents()
        {
            if (!_displayEventsSubscribed) return;
            _displayEventsSubscribed = false;
            try
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
                Microsoft.Win32.SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
            }
            catch { }
        }

        private void SystemEvents_DisplaySettingsChanged(object sender, EventArgs e)
        {
            ScheduleDisplayEnvironmentRefresh(true);
        }

        private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e != null && (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color))
                ScheduleSystemThemeSync();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            ScheduleDisplayEnvironmentRefresh(true);
        }

        private void ScheduleDisplayEnvironmentRefresh(bool clampWindows)
        {
            if (_isClosingApp || _isSmokeMode) return;
            try
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(delegate
                {
                    if (_isClosingApp || _isSmokeMode) return;
                    if (clampWindows)
                    {
                        Win11Backdrop.EnsureWindowVisibleOnOnlineMonitor(this);
                        if (_openHistoryWindow != null) Win11Backdrop.EnsureWindowVisibleOnOnlineMonitor(_openHistoryWindow);
                        if (_openRenamerWindow != null) Win11Backdrop.EnsureWindowVisibleOnOnlineMonitor(_openRenamerWindow);
                        if (_openDetailWindow != null) Win11Backdrop.EnsureWindowVisibleOnOnlineMonitor(_openDetailWindow);
                        if (_openUninstallWindow != null) Win11Backdrop.EnsureWindowVisibleOnOnlineMonitor(_openUninstallWindow);
                        if (_activeConfirmWindow != null) Win11Backdrop.EnsureWindowVisibleOnOnlineMonitor(_activeConfirmWindow);
                    }
                    _lastListColWidthBucket = -1;
                    InvalidateTilePanelMetrics();
                    UpdateResponsiveLayout();
                }));
            }
            catch { }
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!e.WidthChanged && !e.HeightChanged) return;
            if (!_isSmokeMode)
                BeginResizeCooldown(150);
            UpdateResponsiveLayout();
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            UpdateWindowChromeForState();
            if (!_isSmokeMode)
                BeginResizeCooldown(180);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(delegate
            {
                if (!_isClosingApp)
                {
                    UpdateWindowChromeForState();
                    ReapplyDwmBackdropAfterStateChange();
                    UpdateResponsiveLayout();
                }
            }));
        }

        private static void PlaceGridElement(FrameworkElement el, int row, int col, int colSpan, HorizontalAlignment align, Thickness margin)
        {
            if (el == null) return;
            Grid.SetRow(el, row);
            Grid.SetColumn(el, col);
            Grid.SetColumnSpan(el, colSpan);
            el.HorizontalAlignment = align;
            el.Margin = margin;
        }

        private System.Windows.Controls.Primitives.CustomPopupPlacement[] ComputeCustomPopupPlacements(
            FrameworkElement anchor, Size popupSize, Size targetSize, double fallbackPopupW, bool alignRight, double gapDip)
        {
            double dpiX = 1.0;
            double dpiY = 1.0;
            try
            {
                PresentationSource src = anchor != null ? PresentationSource.FromVisual(anchor) : null;
                if (src != null && src.CompositionTarget != null)
                {
                    dpiX = src.CompositionTarget.TransformToDevice.M11;
                    dpiY = src.CompositionTarget.TransformToDevice.M22;
                }
            }
            catch { }
            if (dpiX <= 0.01) dpiX = 1.0;
            if (dpiY <= 0.01) dpiY = 1.0;

            double dxDip = 0.0;
            try
            {
                if (anchor != null && PresentationSource.FromVisual(anchor) != null && PresentationSource.FromVisual(this) != null)
                {
                    Point pt = anchor.TransformToAncestor(this).Transform(new Point(0, 0));
                    double btnW = anchor.ActualWidth > 1.0 ? anchor.ActualWidth : 32.0;
                    double winW = ActualWidth > 1.0 ? ActualWidth : (Width > 1.0 ? Width : 1280.0);
                    double popupWDip = popupSize.Width > 1.0 ? (popupSize.Width / dpiX) : fallbackPopupW;
                    double desiredLeft = alignRight ? (pt.X + btnW - popupWDip) : pt.X;
                    double maxLeft = Math.Max(8.0, winW - popupWDip - 8.0);
                    if (desiredLeft > maxLeft) desiredLeft = maxLeft;
                    if (desiredLeft < 8.0) desiredLeft = 8.0;
                    dxDip = desiredLeft - pt.X;
                    if (double.IsNaN(dxDip) || double.IsInfinity(dxDip)) dxDip = 0.0;
                }
            }
            catch { dxDip = 0.0; }

            double dxPx = Math.Round(dxDip * dpiX);
            double gapPx = Math.Round(gapDip * dpiY);

            return new System.Windows.Controls.Primitives.CustomPopupPlacement[]
            {
                new System.Windows.Controls.Primitives.CustomPopupPlacement(
                    new Point(dxPx, targetSize.Height + gapPx),
                    System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal),
                new System.Windows.Controls.Primitives.CustomPopupPlacement(
                    new Point(dxPx, -popupSize.Height - gapPx),
                    System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal)
            };
        }

        private void UpdatePopupRightAlignedOffset(System.Windows.Controls.Primitives.Popup popup, FrameworkElement anchor, double popupW)
        {
            if (popup == null || anchor == null) return;
            popup.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
            popup.HorizontalOffset = 0.0;
            popup.VerticalOffset = 0.0;
            popup.CustomPopupPlacementCallback = delegate(Size popupSize, Size targetSize, Point offset)
            {
                return ComputeCustomPopupPlacements(anchor, popupSize, targetSize, popupW, true, 4.0);
            };
            NudgeOpenPopupReposition(popup);
        }

        private void UpdatePopupLeftAlignedOffset(System.Windows.Controls.Primitives.Popup popup, FrameworkElement anchor, double popupW)
        {
            if (popup == null || anchor == null) return;
            popup.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
            popup.HorizontalOffset = 0.0;
            popup.VerticalOffset = 0.0;
            popup.CustomPopupPlacementCallback = delegate(Size popupSize, Size targetSize, Point offset)
            {
                return ComputeCustomPopupPlacements(anchor, popupSize, targetSize, popupW, false, 4.0);
            };
            NudgeOpenPopupReposition(popup);
        }

        private System.Windows.Controls.Primitives.Popup[] GetAllMainPopups()
        {
            return new System.Windows.Controls.Primitives.Popup[]
            {
                AppearancePopup,
                SettingsPopup,
                ToolboxPopup,
                InspectorFilterPopup,
                InspectorSortPopup,
                SourcePickerPopup,
                EjectCardPickerPopup,
                RecentDirsPopup,
                DateStylePopup
            };
        }

        private bool IsAnyMainPopupOpen()
        {
            System.Windows.Controls.Primitives.Popup[] popups = GetAllMainPopups();
            for (int i = 0; i < popups.Length; i++)
            {
                if (popups[i] != null && popups[i].IsOpen)
                    return true;
            }
            return false;
        }

        private void CloseAllPopupsExcept(System.Windows.Controls.Primitives.Popup keepOpen)
        {
            System.Windows.Controls.Primitives.Popup[] popups = GetAllMainPopups();
            for (int i = 0; i < popups.Length; i++)
            {
                System.Windows.Controls.Primitives.Popup p = popups[i];
                if (p != null && !ReferenceEquals(p, keepOpen))
                    p.IsOpen = false;
            }
        }

        private void AttachMainPopupEscapeHandlers()
        {
            System.Windows.Controls.Primitives.Popup[] popups = GetAllMainPopups();
            for (int i = 0; i < popups.Length; i++)
            {
                System.Windows.Controls.Primitives.Popup p = popups[i];
                if (p == null) continue;
                p.PreviewKeyDown += MainPopup_PreviewKeyDown;
                if (p.Child != null)
                    p.Child.PreviewKeyDown += MainPopup_PreviewKeyDown;
            }
        }

        private UIElement ResolvePopupFocusRestoreTarget(System.Windows.Controls.Primitives.Popup popup)
        {
            if (popup == null) return null;
            if (ReferenceEquals(popup, SourcePickerPopup))
                return SourcePathBox;
            if (ReferenceEquals(popup, RecentDirsPopup))
                return _recentPopupIsSecondary ? (UIElement)SecondaryRootBox : (UIElement)TargetRootBox;
            if (ReferenceEquals(popup, InspectorFilterPopup) || ReferenceEquals(popup, InspectorSortPopup))
                return null;
            UIElement target = popup.PlacementTarget;
            if (target != null && target.Focusable && target.IsVisible && target.IsEnabled)
                return target;
            return null;
        }

        private bool TryCloseOpenMainPopups(bool restoreFocusIfInsidePopup)
        {
            System.Windows.Controls.Primitives.Popup[] popups = GetAllMainPopups();
            bool closedAny = false;
            bool hadFocusInsidePopup = false;
            bool closedInspectorPopup = false;
            UIElement restoreTarget = null;

            for (int i = 0; i < popups.Length; i++)
            {
                System.Windows.Controls.Primitives.Popup p = popups[i];
                if (p != null && p.IsOpen)
                {
                    if (restoreFocusIfInsidePopup && (p.IsKeyboardFocusWithin || (p.Child != null && p.Child.IsKeyboardFocusWithin)))
                    {
                        hadFocusInsidePopup = true;
                        if (restoreTarget == null)
                            restoreTarget = ResolvePopupFocusRestoreTarget(p);
                    }
                    if (ReferenceEquals(p, InspectorFilterPopup) || ReferenceEquals(p, InspectorSortPopup))
                        closedInspectorPopup = true;
                    p.IsOpen = false;
                    closedAny = true;
                }
            }

            if (closedAny && hadFocusInsidePopup)
            {
                if (restoreTarget != null && restoreTarget.Focusable && restoreTarget.IsVisible && restoreTarget.IsEnabled)
                    restoreTarget.Focus();
                else if (!closedInspectorPopup)
                    Keyboard.Focus(this);
            }

            return closedAny;
        }

        private void MainPopup_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e == null) return;
            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (TryCloseOpenMainPopups(true))
                    e.Handled = true;
            }
        }

        private void EnsureHeaderPopupPlacementCallbacks()
        {
            if (AppearancePopup != null && AppearancePopup.CustomPopupPlacementCallback == null)
            {
                AppearancePopup.CustomPopupPlacementCallback = delegate(Size popupSize, Size targetSize, Point offset)
                {
                    return ComputeCustomPopupPlacements(AppearanceBtn, popupSize, targetSize, 316.0, false, 6.0);
                };
            }
            if (SettingsPopup != null && SettingsPopup.CustomPopupPlacementCallback == null)
            {
                SettingsPopup.CustomPopupPlacementCallback = delegate(Size popupSize, Size targetSize, Point offset)
                {
                    return ComputeCustomPopupPlacements(SettingsBtn, popupSize, targetSize, 316.0, false, 6.0);
                };
            }
            if (ToolboxPopup != null && ToolboxPopup.CustomPopupPlacementCallback == null)
            {
                ToolboxPopup.CustomPopupPlacementCallback = delegate(Size popupSize, Size targetSize, Point offset)
                {
                    return ComputeCustomPopupPlacements(ToolboxBtn, popupSize, targetSize, 304.0, false, 6.0);
                };
            }
        }

        private static void NudgeOpenPopupReposition(System.Windows.Controls.Primitives.Popup popup)
        {
            if (popup == null || !popup.IsOpen) return;
            double cur = popup.HorizontalOffset;
            popup.HorizontalOffset = cur + 0.01;
            popup.HorizontalOffset = cur;
        }

        private void UpdateAppearancePopupOffset()
        {
            EnsureHeaderPopupPlacementCallbacks();
            if (AppearancePopupScrollViewer != null)
            {
                double workH = Win11Backdrop.GetCurrentMonitorWorkAreaHeightDip(this);
                AppearancePopupScrollViewer.MaxHeight = ResponsiveLayoutHelper.ComputePopupMaxHeight(workH, 110.0, 320.0, 780.0);
            }
            NudgeOpenPopupReposition(AppearancePopup);
        }

        private void UpdateSettingsPopupOffset()
        {
            EnsureHeaderPopupPlacementCallbacks();
            if (SettingsPopupScrollViewer != null)
            {
                double workH = Win11Backdrop.GetCurrentMonitorWorkAreaHeightDip(this);
                SettingsPopupScrollViewer.MaxHeight = ResponsiveLayoutHelper.ComputePopupMaxHeight(workH, 110.0, 320.0, 780.0);
            }
            NudgeOpenPopupReposition(SettingsPopup);
        }

        private void UpdateToolboxPopupOffset()
        {
            EnsureHeaderPopupPlacementCallbacks();
            if (ToolboxPopupScrollViewer != null)
            {
                double workH = Win11Backdrop.GetCurrentMonitorWorkAreaHeightDip(this);
                ToolboxPopupScrollViewer.MaxHeight = ResponsiveLayoutHelper.ComputePopupMaxHeight(workH, 110.0, 260.0, 640.0);
            }
            NudgeOpenPopupReposition(ToolboxPopup);
        }

        private void UpdateInspectorFilterPopupOffset()
        {
            if (InspectorFilterPopupScrollViewer != null)
            {
                double workH = Win11Backdrop.GetCurrentMonitorWorkAreaHeightDip(this);
                InspectorFilterPopupScrollViewer.MaxHeight = ResponsiveLayoutHelper.ComputePopupMaxHeight(workH, 110.0, 240.0, 560.0);
            }
            UpdatePopupRightAlignedOffset(InspectorFilterPopup, InspectorFilterBtn, 268.0);
        }

        private void UpdateInspectorSortPopupOffset()
        {
            UpdatePopupRightAlignedOffset(InspectorSortPopup, InspectorSortSplitBorder, 136.0);
        }

        private void UpdateSourcePickerPopupOffset()
        {
            FrameworkElement anchor = (FrameworkElement)SourcePathSplitBorder ?? (FrameworkElement)SourcePickerBtn;
            if (SourcePickerPopup == null || anchor == null) return;
            if (SourcePickerScrollViewer != null)
            {
                double workH = Win11Backdrop.GetCurrentMonitorWorkAreaHeightDip(this);
                SourcePickerScrollViewer.MaxHeight = ResponsiveLayoutHelper.ComputePopupMaxHeight(workH, 240.0, 140.0, 260.0);
            }
            SourcePickerPopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
            SourcePickerPopup.HorizontalOffset = 0.0;
            SourcePickerPopup.VerticalOffset = 0.0;
            SourcePickerPopup.CustomPopupPlacementCallback = delegate(Size popupSize, Size targetSize, Point offset)
            {
                return ComputeCustomPopupPlacements(anchor, popupSize, targetSize, 304.0, true, 4.0);
            };
            NudgeOpenPopupReposition(SourcePickerPopup);
        }

        private void UpdateDateStylePopupOffset()
        {
            if (DateStylePopup == null || DateStyleBtn == null) return;
            if (DateStyleScrollViewer != null)
            {
                double workH = Win11Backdrop.GetCurrentMonitorWorkAreaHeightDip(this);
                DateStyleScrollViewer.MaxHeight = ResponsiveLayoutHelper.ComputePopupMaxHeight(workH, 140.0, 180.0, 360.0);
            }
            DateStylePopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
            DateStylePopup.HorizontalOffset = 0.0;
            DateStylePopup.VerticalOffset = 0.0;
            DateStylePopup.CustomPopupPlacementCallback = delegate(Size popupSize, Size targetSize, Point offset)
            {
                return ComputeCustomPopupPlacements(DateStyleBtn, popupSize, targetSize, 264.0, true, 4.0);
            };
            NudgeOpenPopupReposition(DateStylePopup);
        }

        private void UpdateEjectCardPickerPopupOffset()
        {
            if (EjectCardPickerPopup == null || EjectDriveBtn == null) return;
            if (EjectCardPickerScrollViewer != null)
            {
                double workH = Win11Backdrop.GetCurrentMonitorWorkAreaHeightDip(this);
                EjectCardPickerScrollViewer.MaxHeight = ResponsiveLayoutHelper.ComputePopupMaxHeight(workH, 110.0, 220.0, 480.0);
            }
            UpdatePopupRightAlignedOffset(EjectCardPickerPopup, EjectDriveBtn, 316.0);
        }

        private void UpdateRecentDirsPopupOffset()
        {
            if (RecentDirsPopup == null) return;
            if (RecentDirsScrollViewer != null)
            {
                double workH = Win11Backdrop.GetCurrentMonitorWorkAreaHeightDip(this);
                RecentDirsScrollViewer.MaxHeight = ResponsiveLayoutHelper.ComputePopupMaxHeight(workH, 160.0, 180.0, 400.0);
            }
            FrameworkElement anchor = _recentPopupIsSecondary
                ? (FrameworkElement)(SecondaryRootSplitBorder != null ? (object)SecondaryRootSplitBorder : RecentSecondaryDirsBtn)
                : (FrameworkElement)(TargetRootSplitBorder != null ? (object)TargetRootSplitBorder : RecentTargetDirsBtn);
            if (anchor == null) return;
            RecentDirsPopup.PlacementTarget = anchor;
            UpdatePopupLeftAlignedOffset(RecentDirsPopup, anchor, 336.0);
        }

        private void ShowInlineToast(string message, string level)
        {
            if (string.IsNullOrWhiteSpace(message) || InlineToastBanner == null || ToastMessageText == null)
                return;

            string glyph = "\uE946";
            string colorKey = "InfoFgBrush";
            if (string.Equals(level, "success", StringComparison.OrdinalIgnoreCase))
            {
                glyph = "\uE73E";
                colorKey = "SuccessFgBrush";
            }
            else if (string.Equals(level, "warn", StringComparison.OrdinalIgnoreCase))
            {
                glyph = "\uE7BA";
                colorKey = "WarnFgBrush";
            }
            else if (string.Equals(level, "error", StringComparison.OrdinalIgnoreCase))
            {
                glyph = "\uEA39";
                colorKey = "ErrorFgBrush";
            }

            if (ToastIconText != null)
            {
                ToastIconText.Text = glyph;
                ToastIconText.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
            }
            InlineToastBanner.SetResourceReference(Border.BorderBrushProperty, colorKey);
            ToastMessageText.Text = message;
            InlineToastBanner.Visibility = Visibility.Visible;

            if (_toastTimer == null)
            {
                _toastTimer = new System.Windows.Threading.DispatcherTimer();
                _toastTimer.Interval = TimeSpan.FromSeconds(4.5);
                _toastTimer.Tick += delegate
                {
                    if (_toastTimer != null) _toastTimer.Stop();
                    if (InlineToastBanner != null) InlineToastBanner.Visibility = Visibility.Collapsed;
                };
            }
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void DismissToastBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_toastTimer != null) _toastTimer.Stop();
            if (InlineToastBanner != null) InlineToastBanner.Visibility = Visibility.Collapsed;
        }

        private void SyncLeftCardsStackMinHeight(bool isStacked)
        {
            if (LeftCardsStack == null || LeftScrollViewer == null) return;
            if (isStacked || LeftScrollViewer.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
            {
                if (LeftCardsStack.MinHeight != 0.0)
                    LeftCardsStack.MinHeight = 0.0;
                return;
            }
            double safeMinH = ResponsiveLayoutHelper.ComputeSafeScrollChildMinHeight(LeftScrollViewer.ViewportHeight);
            if (Math.Abs(LeftCardsStack.MinHeight - safeMinH) >= 1.0)
                LeftCardsStack.MinHeight = safeMinH;
        }

        private void LeftScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!e.HeightChanged && !e.WidthChanged) return;
            bool isStacked = (_lastLayoutMode == 0);
            SyncLeftCardsStackMinHeight(isStacked);
            SyncLeftCardsScrollPadding(isStacked);
        }

        private void LeftScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            bool isStacked = (_lastLayoutMode == 0);
            SyncLeftCardsStackMinHeight(isStacked);
            SyncLeftCardsScrollPadding(isStacked);
            UpdateLeftScrollFadeVisibility();
        }

        private void UpdateLeftScrollFadeVisibility()
        {
            if (LeftScrollBottomFade == null || LeftScrollViewer == null) return;
            if (_lastLayoutMode == 0 || LeftScrollViewer.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
            {
                LeftScrollBottomFade.Visibility = Visibility.Collapsed;
                return;
            }
            bool hasMoreBelow = LeftScrollViewer.ScrollableHeight > 3.0
                && LeftScrollViewer.VerticalOffset < LeftScrollViewer.ScrollableHeight - 3.0;
            LeftScrollBottomFade.Visibility = hasMoreBelow ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SyncLeftCardsScrollPadding(bool isStacked)
        {
            bool hasVScroll = !isStacked &&
                              LeftScrollViewer != null &&
                              LeftScrollViewer.ComputedVerticalScrollBarVisibility == Visibility.Visible;
            double cardRightPad = (isStacked || hasVScroll) ? 4.0 : 0.0;
            if (LeftCardsStack != null && Math.Abs(LeftCardsStack.Margin.Right - cardRightPad) > 0.5)
                LeftCardsStack.Margin = new Thickness(0, 0, cardRightPad, 0);
            UpdateLeftScrollFadeVisibility();
        }

        private void UpdateResponsiveLayout()
        {
            if (OuterLayoutGrid == null || MainSplitGrid == null) return;

            double winW = ActualWidth > 50 ? ActualWidth : Width;
            double winH = ActualHeight > 50 ? ActualHeight : Height;
            if (double.IsNaN(winW) || winW <= 0) winW = 1280.0;
            if (double.IsNaN(winH) || winH <= 0) winH = 840.0;

            bool isStacked = winW < ResponsiveLayoutHelper.StackedBreakpointWidth;
            int layoutMode = isStacked ? 0 : 1;
            bool layoutModeChanged = (layoutMode != _lastLayoutMode);

            Thickness targetOuterMargin = isStacked ? new Thickness(10, 36, 10, 14) : new Thickness(14, 36, 14, 14);
            if (layoutModeChanged)
            {
                OuterLayoutGrid.Margin = targetOuterMargin;
                if (DropOverlayBorder != null)
                    DropOverlayBorder.Margin = targetOuterMargin;
                if (CaptionBarInnerGrid != null)
                    CaptionBarInnerGrid.Margin = new Thickness(targetOuterMargin.Left, 0, 0, 0);
            }
            double innerW = winW - targetOuterMargin.Left - targetOuterMargin.Right;

            double leftW = ResponsiveLayoutHelper.ComputeSideBySideLeftWidth(winW);
            if (AppearancePopup != null && AppearancePopup.IsOpen)
                UpdateAppearancePopupOffset();
            if (SettingsPopup != null && SettingsPopup.IsOpen)
                UpdateSettingsPopupOffset();
            if (ToolboxPopup != null && ToolboxPopup.IsOpen)
                UpdateToolboxPopupOffset();
            SyncLeftCardsScrollPadding(isStacked);

            if (InspectorFilterPopup != null && InspectorFilterPopup.IsOpen)
                UpdateInspectorFilterPopupOffset();
            if (InspectorSortPopup != null && InspectorSortPopup.IsOpen)
                UpdateInspectorSortPopupOffset();
            if (SourcePickerPopup != null && SourcePickerPopup.IsOpen)
                UpdateSourcePickerPopupOffset();
            if (DateStylePopup != null && DateStylePopup.IsOpen)
                UpdateDateStylePopupOffset();
            if (EjectCardPickerPopup != null && EjectCardPickerPopup.IsOpen)
                UpdateEjectCardPickerPopupOffset();
            if (RecentDirsPopup != null && RecentDirsPopup.IsOpen)
                UpdateRecentDirsPopupOffset();

            double rightColW;
            if (isStacked)
            {
                if (layoutModeChanged)
                {
                    if (MainSplitScrollViewer != null)
                        MainSplitScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

                    SplitColLeft.Width = new GridLength(1, GridUnitType.Star);
                    SplitColSpacer.Width = new GridLength(0);
                    SplitColRight.Width = new GridLength(0);

                    SplitRowTop.Height = GridLength.Auto;
                    SplitRowSpacer.Height = new GridLength(6);
                    SplitRowBottom.Height = new GridLength(1, GridUnitType.Star);

                    if (LeftColumnGrid != null)
                    {
                        Grid.SetColumn(LeftColumnGrid, 0);
                        Grid.SetRow(LeftColumnGrid, 0);
                    }
                    if (LeftScrollViewer != null)
                    {
                        // Single unified page scroll in stacked narrow mode: let Source, Target & Rules
                        // flow naturally at full readable height without a cramped inner 154px scrollbox.
                        LeftScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                        LeftScrollViewer.MaxHeight = double.PositiveInfinity;
                        LeftScrollViewer.ScrollToTop();
                    }
                    SyncLeftCardsStackMinHeight(true);
                    _lastStackedLeftMaxH = -1.0;

                    if (RightColumnGrid != null)
                    {
                        Grid.SetColumn(RightColumnGrid, 0);
                        Grid.SetRow(RightColumnGrid, 2);
                        RightColumnGrid.Margin = new Thickness(0, 0, 4, 0);
                    }
                    if (CategoryGrid != null)
                        CategoryGrid.Margin = new Thickness(0, 0, 0, 6);
                    if (InspectorCard != null)
                        InspectorCard.MinHeight = 250.0;
                    if (LogTextBox != null)
                        LogTextBox.Height = 72.0;
                }

                // Keep InspectorCard bounded in stacked mode so MainSplitScrollViewer never passes
                // PositiveInfinity height to VirtualizingTilePanel / InspectorListView (preserving virtualization).
                if (InspectorCard != null)
                {
                    double listMaxH = ResponsiveLayoutHelper.ComputeStackedInspectorMaxHeight(winH);
                    if (layoutModeChanged || Math.Abs(listMaxH - _lastStackedLeftMaxH) >= 4.0)
                    {
                        _lastStackedLeftMaxH = listMaxH;
                        InspectorCard.MaxHeight = listMaxH;
                    }
                }

                rightColW = Math.Max(320.0, innerW - 18.0);
            }
            else
            {
                double spacerW = ResponsiveLayoutHelper.SideBySideSpacerWidth;

                if (layoutModeChanged)
                {
                    bool wasStacked = (_lastLayoutMode == 0);
                    if (MainSplitScrollViewer != null)
                    {
                        MainSplitScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                        if (wasStacked)
                            MainSplitScrollViewer.ScrollToTop();
                    }

                    SplitColLeft.Width = new GridLength(leftW);
                    SplitColSpacer.Width = new GridLength(spacerW);
                    SplitColRight.Width = new GridLength(1, GridUnitType.Star);

                    SplitRowTop.Height = new GridLength(1, GridUnitType.Star);
                    SplitRowSpacer.Height = new GridLength(0);
                    SplitRowBottom.Height = new GridLength(0);

                    if (LeftColumnGrid != null)
                    {
                        Grid.SetColumn(LeftColumnGrid, 0);
                        Grid.SetRow(LeftColumnGrid, 0);
                    }
                    if (LeftScrollViewer != null)
                    {
                        LeftScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                        LeftScrollViewer.MaxHeight = double.PositiveInfinity;
                    }
                    SyncLeftCardsStackMinHeight(false);
                    _lastStackedLeftMaxH = -1.0;

                    if (RightColumnGrid != null)
                    {
                        Grid.SetColumn(RightColumnGrid, 2);
                        Grid.SetRow(RightColumnGrid, 0);
                        RightColumnGrid.Margin = new Thickness(0);
                    }
                    if (CategoryGrid != null)
                        CategoryGrid.Margin = new Thickness(0, 0, 0, 8);
                    if (InspectorCard != null)
                    {
                        InspectorCard.MinHeight = 0.0;
                        InspectorCard.MaxHeight = double.PositiveInfinity;
                    }
                    if (LogTextBox != null)
                        LogTextBox.Height = 96.0;
                }
                else if (Math.Abs(SplitColLeft.Width.Value - leftW) >= 0.5)
                {
                    SplitColLeft.Width = new GridLength(leftW);
                }

                rightColW = Math.Max(320.0, innerW - leftW - spacerW);
            }
            _lastLayoutMode = layoutMode;
            SyncLeftCardsStackMinHeight(isStacked);
            SyncLeftCardsScrollPadding(isStacked);

            if (CategoryGrid != null)
            {
                int catCols = ComputeCategoryGridColumns(rightColW);
                LayoutCategoryGrid(catCols, isStacked, false);
            }

            if (InspectorSearchSortGrid != null && InspectorSearchCol != null)
            {
                double fontScale = IngestSettings.NormalizeFontScale(_settings != null ? _settings.UiFontScale : 1.0);
                double sortW = Math.Round(78.0 * Math.Max(1.0, fontScale));
                if (InspectorSortCol != null && Math.Abs(InspectorSortCol.Width.Value - sortW) > 0.5)
                    InspectorSortCol.Width = new GridLength(sortW);

                double wrapThreshold = 540.0 + (sortW - 78.0);
                int wrapSearchSort = rightColW < wrapThreshold ? 1 : 0;
                if (wrapSearchSort != _lastWrapSearchSort)
                {
                    _lastWrapSearchSort = wrapSearchSort;
                    bool wrap = wrapSearchSort == 1;
                    PlaceGridElement(
                        InspectorSearchSortGrid,
                        wrap ? 1 : 0,
                        wrap ? 0 : 3,
                        wrap ? 4 : 1,
                        HorizontalAlignment.Stretch,
                        wrap ? new Thickness(0, 6, 0, 0) : new Thickness(0));
                    InspectorSearchCol.Width = wrap ? new GridLength(1, GridUnitType.Star) : new GridLength(155.0);
                }

                if (SubFilterContainer != null)
                {
                    bool hasSubFilters = SubFilterContainer.Visibility == Visibility.Visible;
                    int subMode = 0;
                    if (hasSubFilters)
                    {
                        int pillCount = SubFilterPanel != null ? SubFilterPanel.Children.Count : 0;
                        double pillsNeedW = Math.Round((pillCount >= 4 ? 326.0 : 216.0) * Math.Max(1.0, fontScale));
                        double camNeedW = 0.0;
                        double titleNeedW = Math.Round((pillCount >= 4 ? 68.0 : 94.0) * Math.Max(1.0, fontScale));
                        double rightToolsW = 307.0 + sortW;
                        double inlineThreshold = titleNeedW + camNeedW + pillsNeedW + rightToolsW + 36.0;
                        subMode = (wrapSearchSort == 0 && rightColW >= inlineThreshold) ? 1 : 2;
                    }
                    if (subMode != _lastSubFilterLayoutMode)
                    {
                        _lastSubFilterLayoutMode = subMode;
                        if (subMode == 1)
                        {
                            if (InspectorTitleCameraGrid != null)
                                Grid.SetColumnSpan(InspectorTitleCameraGrid, 1);
                            if (SubFilterInlineDivider != null)
                                SubFilterInlineDivider.Visibility = Visibility.Visible;
                            PlaceGridElement(SubFilterContainer, 0, 1, 1, HorizontalAlignment.Left, new Thickness(2, 0, 8, 0));
                        }
                        else if (subMode == 2)
                        {
                            if (InspectorTitleCameraGrid != null)
                                Grid.SetColumnSpan(InspectorTitleCameraGrid, 2);
                            if (SubFilterInlineDivider != null)
                                SubFilterInlineDivider.Visibility = Visibility.Collapsed;
                            PlaceGridElement(SubFilterContainer, 2, 0, 4, HorizontalAlignment.Stretch, new Thickness(0, 6, 0, 0));
                        }
                        else
                        {
                            if (InspectorTitleCameraGrid != null)
                                Grid.SetColumnSpan(InspectorTitleCameraGrid, 2);
                        }
                    }
                }
            }

            if (!IsGridViewActive())
                UpdateListColumnWidths(rightColW);

            int wrapBanner = innerW < 760.0 ? 1 : 0;
            if (wrapBanner != _lastWrapBanner)
            {
                _lastWrapBanner = wrapBanner;
                bool wrap = wrapBanner == 1;
                PlaceGridElement(
                    CompletionBannerActions,
                    wrap ? 1 : 0,
                    wrap ? 0 : 1,
                    wrap ? 2 : 1,
                    wrap ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    wrap ? new Thickness(0, 5, 0, 0) : new Thickness(0));
            }

            if (FooterHeroMetricsGrid != null)
            {
                double footerFontScale = IngestSettings.NormalizeFontScale(_settings != null ? _settings.UiFontScale : 1.0);
                double heroW = Math.Round(176.0 * footerFontScale);
                if (Math.Abs(FooterHeroMetricsGrid.Width - heroW) > 0.5)
                    FooterHeroMetricsGrid.Width = heroW;
            }

            if (ProgressStripContainer != null && FooterButtonsPanel != null)
            {
                int footerMode = innerW >= 760.0 ? 1 : 0;
                if (footerMode != _lastFooterMode)
                {
                    _lastFooterMode = footerMode;
                    if (footerMode == 1)
                    {
                        ProgressStripContainer.MinWidth = 160.0;
                        ProgressStripContainer.MaxWidth = double.PositiveInfinity;
                        PlaceGridElement(ProgressStripContainer, 0, 1, 1, HorizontalAlignment.Stretch, new Thickness(12, 0, 12, 0));
                        PlaceGridElement(FooterButtonsPanel, 0, 2, 1, HorizontalAlignment.Right, new Thickness(0));
                    }
                    else
                    {
                        ProgressStripContainer.MinWidth = 0.0;
                        ProgressStripContainer.MaxWidth = double.PositiveInfinity;
                        PlaceGridElement(ProgressStripContainer, 0, 1, 2, HorizontalAlignment.Stretch, new Thickness(12, 0, 0, 8));
                        PlaceGridElement(FooterButtonsPanel, 1, 0, 3, HorizontalAlignment.Right, new Thickness(0));
                    }
                }
            }
        }

        private void InspectorGridBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer;
            if (sv == null || !sv.IsVisible) return;
            if (Math.Abs(e.VerticalChange) > 0.5 || Math.Abs(e.ViewportHeightChange) > 0.5 || Math.Abs(e.ExtentHeightChange) > 0.5)
            {
                ScheduleVisibleThumbnailsRefresh(55);
            }
        }

        private void InspectorListView_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (InspectorListView == null || !InspectorListView.IsVisible) return;
            if (InspectorListHeaderTranslate != null && Math.Abs(e.HorizontalChange) > 0.25)
                InspectorListHeaderTranslate.X = -e.HorizontalOffset;
            if (Math.Abs(e.ViewportWidthChange) > 0.5 || Math.Abs(e.ExtentHeightChange) > 0.5)
            {
                double vw = e.ViewportWidth > 100.0 ? e.ViewportWidth : InspectorListView.ActualWidth;
                if (vw > 100.0)
                    ApplyListColumnWidthsImmediate(vw, false, true);
            }
            if (Math.Abs(e.VerticalChange) > 0.5 || Math.Abs(e.ViewportHeightChange) > 0.5 || Math.Abs(e.ExtentHeightChange) > 0.5)
            {
                ScheduleVisibleThumbnailsRefresh(55);
            }
        }

        private void UpdateListColumnWidths(double rightColW)
        {
            if (ColListSelect == null || ColListTarget == null) return;
            double estAvail = Math.Max(480.0, rightColW - 24.0);
            bool fromScrollViewport = false;
            if (InspectorListView != null && InspectorListView.IsVisible)
            {
                if (InspectorListScrollViewer != null && InspectorListScrollViewer.ViewportWidth > 100.0)
                {
                    estAvail = InspectorListScrollViewer.ViewportWidth;
                    fromScrollViewport = true;
                }
                else if (InspectorListView.ActualWidth > 100.0)
                {
                    estAvail = InspectorListView.ActualWidth;
                }
            }
            _pendingListAvailWidth = estAvail;

            // During active drag-resize, defer column updates until the 130ms settle tick
            // so the UI thread never re-measures all rows on every mouse pixel.
            if (!_isSmokeMode && _isInteractiveResizing)
                return;

            ApplyListColumnWidthsImmediate(estAvail, false, fromScrollViewport);
        }

        private void ApplyListColumnWidthsImmediate(double listViewportWidth, bool force)
        {
            bool fromScrollViewport = false;
            if (InspectorListView != null && InspectorListView.IsVisible
                && InspectorListScrollViewer != null && InspectorListScrollViewer.ViewportWidth > 100.0)
            {
                listViewportWidth = InspectorListScrollViewer.ViewportWidth;
                fromScrollViewport = true;
            }
            ApplyListColumnWidthsImmediate(listViewportWidth, force, fromScrollViewport);
        }

        private void ApplyListColumnWidthsImmediate(double listViewportWidth, bool force, bool fromScrollViewport)
        {
            if (ColListSelect == null || ColListTarget == null) return;
            double inset = fromScrollViewport ? 4.0 : 12.0;
            double usableW = Math.Max(480.0, Math.Floor(listViewportWidth - inset));
            int bucket = (int)Math.Round(usableW / 2.0);
            if (!force && bucket == _lastListColWidthBucket) return;
            _lastListColWidthBucket = bucket;

            double fontScale = IngestSettings.NormalizeFontScale(_settings != null ? _settings.UiFontScale : 1.0);
            ListColumnWidths cols = ListColumnLayoutHelper.Compute(usableW, fontScale);
            ColListSelect.Width = new GridLength(cols.Select);
            ColListThumb.Width = new GridLength(cols.Thumb);
            ColListName.Width = new GridLength(cols.Name);
            ColListTag.Width = new GridLength(cols.Tag);
            if (ColListFlag != null) ColListFlag.Width = new GridLength(cols.Flag);
            if (ColListExif != null) ColListExif.Width = new GridLength(cols.Exif);
            ColListTime.Width = new GridLength(cols.Time);
            ColListSize.Width = new GridLength(cols.Size);
            ColListTarget.Width = new GridLength(cols.Target);
            if (InspectorListPanel != null)
                InspectorListPanel.ApplyColumnWidths(cols);
        }

        private static void SafeCloseWindow(Window w)
        {
            if (w == null) return;
            try { w.Close(); } catch { }
        }

        private void CloseActiveConfirmWindow()
        {
            Window w = _activeConfirmWindow;
            _activeConfirmWindow = null;
            SafeCloseWindow(w);
        }

        private void CloseOwnedAuxiliaryWindows(bool includeHistory)
        {
            CloseActiveConfirmWindow();

            FileDetailWindow det = _openDetailWindow;
            _openDetailWindow = null;
            SafeCloseWindow(det);

            RenamerWindow ren = _openRenamerWindow;
            _openRenamerWindow = null;
            SafeCloseWindow(ren);

            UninstallAssistantWindow uninst = _openUninstallWindow;
            _openUninstallWindow = null;
            SafeCloseWindow(uninst);

            if (includeHistory)
            {
                HistoryWindow hist = _openHistoryWindow;
                _openHistoryWindow = null;
                SafeCloseWindow(hist);
            }
        }

        private void SaveMainWindowBoundsIfAllowed()
        {
            if (_isSmokeMode || _isUninstallCleanupExit || _settings == null || !IsVisible) return;
            WindowBoundsState captured = Win11Backdrop.CaptureWindowBounds(this, _settings.MainWindowBounds);
            if (captured != null)
            {
                _settings.MainWindowBounds = captured;
                SettingsStore.Save(_settings);
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            HideDropOverlay();
            CloseAllPopupsExcept(null);

            if (!_isExplicitExit && !_isSmokeMode && _trayIcon != null)
            {
                bool shouldTray = (_settings.CloseBehavior == 1) || (_settings.CloseBehavior == 2 && _isCopying);
                if (shouldTray)
                {
                    SaveMainWindowBoundsIfAllowed();
                    CloseActiveConfirmWindow();
                    e.Cancel = true;
                    MinimizeToTray();
                    return;
                }
            }

            if (_isCopying)
            {
                if (!_isExplicitExit)
                {
                    MessageBoxResult r = MessageBox.Show(this, "当前正在执行拷卡归档，确定安全中止并写入校验清单后退出吗？", "确认退出",
                        MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (r != MessageBoxResult.Yes)
                    {
                        e.Cancel = true;
                        return;
                    }
                }
                e.Cancel = true;
                _pendingCloseAfterCopy = true;
                if (AbortBtn != null) AbortBtn.IsEnabled = false;
                if (ProgressHeadlineText != null) ProgressHeadlineText.Text = "正在安全中止并写入校验清单，完成后自动退出...";
                if (_copyCts != null && !_copyCts.IsCancellationRequested)
                    _copyCts.Cancel();
                return;
            }

            // Idle exit: persist current window geometry, flush any pending async settings writes, then exit cleanly.
            SaveMainWindowBoundsIfAllowed();
            SettingsStore.FlushPendingSaves();
            _isClosingApp = true;
            SetScanSpinnerActive(false);
            CloseOwnedAuxiliaryWindows(true);
            try
            {
                if (OwnedWindows != null && OwnedWindows.Count > 0)
                {
                    Window[] snapshot = new Window[OwnedWindows.Count];
                    OwnedWindows.CopyTo(snapshot, 0);
                    for (int i = 0; i < snapshot.Length; i++)
                        SafeCloseWindow(snapshot[i]);
                }
            }
            catch { }
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            _isClosingApp = true;
            SettingsStore.FlushPendingSaves();
            UnsubscribeDisplaySettingsEvents();
            SetScanSpinnerActive(false);
            CloseOwnedAuxiliaryWindows(true);
            Win11Backdrop.SetSystemSleepPrevented(false);
            UpdateTaskbarProgress(System.Windows.Shell.TaskbarItemProgressState.None, 0.0);
            Win11Backdrop.ReleaseTaskbarProgress();
            if (_driveTimer != null) { _driveTimer.Stop(); _driveTimer = null; }
            if (_toastTimer != null) { _toastTimer.Stop(); _toastTimer = null; }
            if (_dragOverlayWatchdog != null) { _dragOverlayWatchdog.Stop(); _dragOverlayWatchdog = null; }
            if (_progressUiTimer != null) { _progressUiTimer.Stop(); _progressUiTimer = null; }
            if (_searchDebounceTimer != null) { _searchDebounceTimer.Stop(); _searchDebounceTimer = null; }
            if (_resizeSettleTimer != null) { _resizeSettleTimer.Stop(); _resizeSettleTimer = null; }
            if (_thumbViewportRefreshTimer != null) { _thumbViewportRefreshTimer.Stop(); _thumbViewportRefreshTimer = null; }
            if (_scanCts != null) { try { _scanCts.Cancel(); _scanCts.Dispose(); } catch { } }
            if (!_isCopying && _copyCts != null) { try { _copyCts.Cancel(); _copyCts.Dispose(); } catch { } }
            if (_verifyTargetCts != null) { try { _verifyTargetCts.Cancel(); _verifyTargetCts.Dispose(); } catch { } }
            if (_ipcCts != null) { try { _ipcCts.Cancel(); _ipcCts.Dispose(); } catch { } }
            if (_thumbCts != null) { try { _thumbCts.Cancel(); _thumbCts.Dispose(); } catch { } }

            if (_trayIcon != null)
            {
                try
                {
                    _trayIcon.Visible = false;
                    if (_trayIcon.ContextMenuStrip != null) _trayIcon.ContextMenuStrip.Dispose();
                    _trayIcon.Dispose();
                }
                catch { }
                _trayIcon = null;
            }
            if (_generatedTrayIcon != null)
            {
                try { _generatedTrayIcon.Dispose(); } catch { }
                _generatedTrayIcon = null;
            }
        }
    }
}
