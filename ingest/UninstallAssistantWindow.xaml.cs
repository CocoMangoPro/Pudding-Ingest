using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PuddingIngest.Core;

namespace PuddingIngest
{
    public partial class UninstallAssistantWindow : Window
    {
        private sealed class TargetRowEntry
        {
            public PuddingCleanupTarget Target;
            public CheckBox Check;
        }

        private bool _darkTheme;
        private readonly string _exePath;
        private readonly Func<bool> _canRunCleanupCheck;
        private readonly Func<List<string>, List<string>, bool, bool> _executeCleanupAndExit;
        private readonly List<TargetRowEntry> _rows = new List<TargetRowEntry>();
        private List<PuddingCleanupTarget> _currentTargets = new List<PuddingCleanupTarget>();
        private bool _isScanning = false;
        private bool _isClosing = false;

        public UninstallAssistantWindow(
            bool darkTheme,
            string exePath,
            Func<bool> canRunCleanupCheck,
            Func<List<string>, List<string>, bool, bool> executeCleanupAndExit)
        {
            InitializeComponent();
            _darkTheme = darkTheme;
            _exePath = exePath ?? "";
            _canRunCleanupCheck = canRunCleanupCheck;
            _executeCleanupAndExit = executeCleanupAndExit;

            if (ExePathText != null)
            {
                ExePathText.Text = string.IsNullOrEmpty(_exePath) ? "Pudding.exe" : _exePath;
                ExePathText.ToolTip = _exePath;
            }
            if (RevealExeBtn != null)
                RevealExeBtn.IsEnabled = !string.IsNullOrEmpty(_exePath) && File.Exists(_exePath);

            SourceInitialized += delegate
            {
                if (WindowStartupLocation != WindowStartupLocation.Manual)
                    Win11Backdrop.ClampDialogToOwnerMonitor(this, Owner);
                Win11Backdrop.ApplyWin11Theme(this, _darkTheme);
            };
            Loaded += delegate { RefreshTargetsAsync(); };
            Closed += delegate { _isClosing = true; };
        }

        public void RefreshTheme(bool darkTheme)
        {
            if (_isClosing) return;
            _darkTheme = darkTheme;
            try { Win11Backdrop.ApplyWin11Theme(this, _darkTheme); } catch { }
        }

        internal void RefreshSyncForSmoke()
        {
            _currentTargets = PuddingCleanupHelper.InspectDefaultTargets();
            RenderTargetRows();
            if (RefreshBtn != null) RefreshBtn.IsEnabled = true;
        }

        private async void RefreshTargetsAsync()
        {
            if (_isScanning || _isClosing) return;
            _isScanning = true;
            if (RefreshBtn != null) RefreshBtn.IsEnabled = false;
            if (TotalSummaryText != null) TotalSummaryText.Text = "正在扫描...";

            try
            {
                List<PuddingCleanupTarget> scanned = await Task.Run(delegate
                {
                    return PuddingCleanupHelper.InspectDefaultTargets();
                });
                if (_isClosing) return;

                _currentTargets = scanned ?? new List<PuddingCleanupTarget>();
                RenderTargetRows();
            }
            catch
            {
                if (!_isClosing && TotalSummaryText != null)
                    TotalSummaryText.Text = "扫描状态不可用";
            }
            finally
            {
                _isScanning = false;
                if (!_isClosing && RefreshBtn != null) RefreshBtn.IsEnabled = true;
            }
        }

        private void RenderTargetRows()
        {
            _rows.Clear();
            if (CleanupTargetsPanel == null) return;
            CleanupTargetsPanel.Children.Clear();

            int existingDirs = 0;
            int totalFiles = 0;
            long totalBytes = 0;

            for (int i = 0; i < _currentTargets.Count; i++)
            {
                PuddingCleanupTarget t = _currentTargets[i];
                if (t == null) continue;
                if (t.Exists)
                {
                    existingDirs++;
                    totalFiles += t.FileCount;
                    totalBytes += t.TotalBytes;
                }

                Border rowCard = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 8, 8, 8),
                    Margin = new Thickness(0, 0, 0, i < _currentTargets.Count - 1 ? 6 : 0)
                };
                rowCard.SetResourceReference(Border.BackgroundProperty, "SurfaceLayerBrush");
                rowCard.SetResourceReference(Border.BorderBrushProperty, "BorderHairlineBrush");

                Grid grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                CheckBox chk = new CheckBox
                {
                    IsChecked = t.Exists && t.DefaultChecked,
                    IsEnabled = t.Exists,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 2, 10, 0)
                };
                chk.SetResourceReference(CheckBox.StyleProperty, "FluentCheckBoxStyle");
                chk.Checked += TargetCheck_Changed;
                chk.Unchecked += TargetCheck_Changed;
                Grid.SetColumn(chk, 0);
                grid.Children.Add(chk);

                StackPanel infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                Grid titleRow = new Grid();
                titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock titleTb = new TextBlock
                {
                    Text = t.Title,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                titleTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeLabel");
                titleTb.SetResourceReference(TextBlock.ForegroundProperty, t.Exists ? "TextPrimaryBrush" : "TextMutedBrush");
                Grid.SetColumn(titleTb, 0);
                titleRow.Children.Add(titleTb);

                TextBlock statTb = new TextBlock
                {
                    Text = t.FormattedStats,
                    FontFamily = TryFindResource("AppFont") as FontFamily ?? new FontFamily("Microsoft YaHei UI"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                statTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                statTb.SetResourceReference(TextBlock.ForegroundProperty, t.Exists ? "InfoFgBrush" : "SuccessFgBrush");
                Grid.SetColumn(statTb, 1);
                titleRow.Children.Add(statTb);
                infoStack.Children.Add(titleRow);

                TextBlock descTb = new TextBlock
                {
                    Text = t.Description,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                descTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                descTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                infoStack.Children.Add(descTb);

                TextBlock pathTb = new TextBlock
                {
                    Text = t.DirectoryPath,
                    ToolTip = t.DirectoryPath,
                    FontFamily = TryFindResource("AppFont") as FontFamily ?? new FontFamily("Microsoft YaHei UI"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 3, 0, 0)
                };
                pathTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeMicro");
                pathTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                infoStack.Children.Add(pathTb);

                Grid.SetColumn(infoStack, 1);
                grid.Children.Add(infoStack);

                string capturedDir = t.DirectoryPath;
                Button locateBtn = new Button
                {
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(2, 0, 0, 0),
                    IsEnabled = t.Exists,
                    ToolTip = t.Exists ? "在资源管理器中打开此目录" : "目录不存在（已清空）",
                    Content = new TextBlock
                    {
                        FontFamily = TryFindResource("IconFont") as FontFamily ?? new FontFamily("Segoe MDL2 Assets"),
                        Text = "\uE8DA",
                        FontSize = 12
                    }
                };
                locateBtn.SetResourceReference(Button.StyleProperty, "UninstallLocateBtnStyle");
                locateBtn.Click += delegate { OpenFolderInExplorer(capturedDir); };
                Grid.SetColumn(locateBtn, 2);
                grid.Children.Add(locateBtn);

                rowCard.Child = grid;
                CleanupTargetsPanel.Children.Add(rowCard);
                _rows.Add(new TargetRowEntry { Target = t, Check = chk });
            }

            if (TotalSummaryText != null)
            {
                TotalSummaryText.Text = existingDirs > 0
                    ? string.Format("检测到 {0} 个目录 · {1} 个文件 · {2}", existingDirs, totalFiles, FormatUtilities.FormatBytes(totalBytes))
                    : "所有关联数据目录均已清空";
            }

            UpdateExecuteButtonState();
        }

        private void TargetCheck_Changed(object sender, RoutedEventArgs e)
        {
            UpdateExecuteButtonState();
        }

        private void UpdateExecuteButtonState()
        {
            if (ExecuteCleanupBtn == null) return;
            int selectedCount = 0;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Target.Exists && _rows[i].Check != null && _rows[i].Check.IsChecked == true)
                    selectedCount++;
            }

            if (selectedCount > 0)
            {
                ExecuteCleanupBtn.Content = "清理所选目录并退出";
                ExecuteCleanupBtn.SetResourceReference(Button.StyleProperty, "FluentDangerButtonStyle");
            }
            else
            {
                ExecuteCleanupBtn.Content = "退出并定位 Pudding.exe";
                ExecuteCleanupBtn.SetResourceReference(Button.StyleProperty, "FluentPrimaryButtonStyle");
            }
        }

        private void OpenFolderInExplorer(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath)) return;
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = dirPath,
                    UseShellExecute = true
                });
            }
            catch { }
        }

        private void RevealExeBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_exePath)) return;
            string msg;
            DriveService.RevealInExplorer(_exePath, out msg);
        }

        private void RefreshBtn_Click(object sender, RoutedEventArgs e)
        {
            RefreshTargetsAsync();
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void ExecuteCleanupBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_canRunCleanupCheck != null && !_canRunCleanupCheck())
            {
                MessageBox.Show(
                    this,
                    "当前正在执行扫描、校验或归档任务，请等待任务完成或中止后再执行卸载清理。",
                    "任务运行中",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            List<string> selectedPaths = new List<string>();
            List<string> allowedRoots = new List<string>();
            int selFiles = 0;
            long selBytes = 0;
            bool includesAppData = false;

            for (int i = 0; i < _rows.Count; i++)
            {
                PuddingCleanupTarget t = _rows[i].Target;
                if (t == null) continue;
                allowedRoots.Add(t.DirectoryPath);
                if (t.Exists && _rows[i].Check != null && _rows[i].Check.IsChecked == true)
                {
                    selectedPaths.Add(t.DirectoryPath);
                    selFiles += t.FileCount;
                    selBytes += t.TotalBytes;
                    if (string.Equals(t.Id, "appdata", StringComparison.OrdinalIgnoreCase))
                        includesAppData = true;
                }
            }

            if (selectedPaths.Count > 0)
            {
                string extraNote = includesAppData
                    ? "\n\n注意：「配置、历史与日志」包含软件设置、收藏目录与全部传输历史记录，删除后无法恢复（不会影响你硬盘上已归档的任何素材文件）。"
                    : "\n\n仅删除缓存文件，不会影响软件配置或硬盘上的任何素材文件。";
                string prompt = string.Format(
                    "确定立即删除所选的 {0} 个 Pudding 数据目录（共 {1} 个文件，{2}）并退出程序吗？{3}",
                    selectedPaths.Count,
                    selFiles,
                    FormatUtilities.FormatBytes(selBytes),
                    extraNote);
                MessageBoxResult r = MessageBox.Show(
                    this,
                    prompt,
                    "确认卸载清理",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (r != MessageBoxResult.Yes)
                    return;
            }

            bool revealExe = RevealExeAfterExitCheck != null && RevealExeAfterExitCheck.IsChecked == true;
            if (_executeCleanupAndExit != null)
            {
                bool shouldCloseSelf = _executeCleanupAndExit(selectedPaths, allowedRoots, revealExe);
                if (shouldCloseSelf)
                    Close();
                else
                    RefreshTargetsAsync();
            }
        }
    }
}
