using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PuddingIngest.Core;

namespace PuddingIngest
{
    public partial class SafeCutConfirmWindow : Window
    {
        private bool _darkTheme;
        private readonly int _totalCount;
        private readonly int _lockedCount;
        private bool _isInitializing;
        private bool _isClosed;

        public bool KeepProtectedOnCut { get; private set; }
        public bool IsConfirmed { get; private set; }
        public bool SwitchToStrictRequested { get; private set; }
        public bool DontShowAgain { get; private set; }

        public SafeCutConfirmWindow(
            bool darkTheme,
            int fileCount,
            string formattedSize,
            string sourceDir,
            string targetDir,
            int lockedCount,
            bool keepProtectedOnCut)
            : this(darkTheme, fileCount, formattedSize, sourceDir, targetDir, null, lockedCount, keepProtectedOnCut)
        {
        }

        public SafeCutConfirmWindow(
            bool darkTheme,
            int fileCount,
            string formattedSize,
            string sourceDir,
            string targetDir,
            string secondaryDir,
            int lockedCount,
            bool keepProtectedOnCut,
            bool isFastNoReadback = false)
        {
            _isInitializing = true;
            InitializeComponent();
            _darkTheme = darkTheme;
            _totalCount = Math.Max(0, fileCount);
            _lockedCount = Math.Max(0, Math.Min(lockedCount, _totalCount));
            KeepProtectedOnCut = keepProtectedOnCut;

            SourceInitialized += delegate
            {
                if (WindowStartupLocation != WindowStartupLocation.Manual)
                    Win11Backdrop.ClampDialogToOwnerMonitor(this, Owner);
                Win11Backdrop.ApplyWin11Theme(this, _darkTheme);
            };
            Closed += delegate { _isClosed = true; };
            PreviewKeyDown += delegate(object s, KeyEventArgs ev)
            {
                if (ev.Key == Key.Escape)
                {
                    IsConfirmed = false;
                    Close();
                    ev.Handled = true;
                }
            };

            if (isFastNoReadback)
            {
                Title = "高速剪切确认";
                TitleText.Text = "高速剪切确认 · 源卡文件将被移除";
                SubtitleText.Text = "当前为高速模式，强制刷盘后将移除源卡原件（跳过写后回读）";
                NoticeText.Text = "高速模式仍会通过原子临时文件写入并强制刷盘，但不做写后目标盘 SHA-256 回读；若中途中止或写入失败，源卡原片将完好保留。如需逐一复核目标盘文件，可直接点下方「切回安全模式并剪切」。";
                SwitchStrictCutBtn.Visibility = Visibility.Visible;
                ConfirmCutBtn.Content = "按高速模式剪切";
            }

            CountText.Text = string.Format("{0} 个素材文件（含配对语音备忘）", _totalCount);
            SizeText.Text = formattedSize;
            SourceText.Text = sourceDir ?? "";
            TargetText.Text = targetDir ?? "";

            if (!string.IsNullOrWhiteSpace(secondaryDir))
            {
                SecondaryTargetLabel.Visibility = Visibility.Visible;
                SecondaryTargetText.Visibility = Visibility.Visible;
                SecondaryTargetText.Text = secondaryDir;
            }

            if (_lockedCount > 0)
            {
                LockedCountLabel.Visibility = Visibility.Visible;
                LockedCountText.Visibility = Visibility.Visible;
                LockedCountText.Text = string.Format("{0} 个受保护文件（ReadOnly）", _lockedCount);
            }

            KeepProtectedOnCutCheck.IsChecked = keepProtectedOnCut;
            _isInitializing = false;
            UpdateProtectedOptionVisuals();
        }

        public void RefreshTheme(bool darkTheme)
        {
            if (_isClosed) return;
            _darkTheme = darkTheme;
            try { Win11Backdrop.ApplyWin11Theme(this, _darkTheme); } catch { }
        }

        private void KeepProtectedOnCutCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            KeepProtectedOnCut = KeepProtectedOnCutCheck.IsChecked == true;
            UpdateProtectedOptionVisuals();
        }

        private void UpdateProtectedOptionVisuals()
        {
            bool keep = KeepProtectedOnCutCheck.IsChecked == true;
            KeepProtectedOnCut = keep;

            if (_lockedCount > 0)
            {
                int normalCount = Math.Max(0, _totalCount - _lockedCount);
                if (keep)
                {
                    ProtectedOptionBorder.SetResourceReference(Border.BackgroundProperty, "InfoBgBrush");
                    ProtectedOptionBorder.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
                    KeepProtectedHintText.SetResourceReference(TextBlock.ForegroundProperty, "InfoFgBrush");
                    KeepProtectedHintText.Text = normalCount > 0
                        ? string.Format("已开启保护：本次包含 {0} 个机内加锁文件，校验归档后将完整保留源卡加锁原件（含配对语音），仅删除其余 {1} 个普通文件。", _lockedCount, normalCount)
                        : string.Format("已开启保护：本次选中的 {0} 个文件均为机内加锁原件，校验归档后将全部保留在源卡上，不执行删除。", _lockedCount);
                }
                else
                {
                    ProtectedOptionBorder.SetResourceReference(Border.BackgroundProperty, "ErrorBgBrush");
                    ProtectedOptionBorder.SetResourceReference(Border.BorderBrushProperty, "ErrorFgBrush");
                    KeepProtectedHintText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorFgBrush");
                    KeepProtectedHintText.Text = string.Format("注意：未勾选保留原件！这 {0} 个机内加锁（ReadOnly）文件在 SHA-256 校验通过后也将被清除只读属性并从源卡删除。", _lockedCount);
                }
            }
            else
            {
                ProtectedOptionBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceLayerBrush");
                ProtectedOptionBorder.SetResourceReference(Border.BorderBrushProperty, "BorderHairlineBrush");
                KeepProtectedHintText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                KeepProtectedHintText.Text = keep
                    ? "当前批次不含机内加锁文件；保持开启可在后续含加锁原件的剪切任务中自动保留源卡原件。"
                    : "当前批次不含机内加锁文件；关闭状态下，后续含加锁原件在校验通过后也将从源卡删除。";
            }
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            IsConfirmed = false;
            SwitchToStrictRequested = false;
            DontShowAgain = false;
            Close();
        }

        private void SwitchStrictCutBtn_Click(object sender, RoutedEventArgs e)
        {
            KeepProtectedOnCut = KeepProtectedOnCutCheck.IsChecked == true;
            DontShowAgain = DontShowAgainCheck != null && DontShowAgainCheck.IsChecked == true;
            SwitchToStrictRequested = true;
            IsConfirmed = true;
            Close();
        }

        private void ConfirmBtn_Click(object sender, RoutedEventArgs e)
        {
            KeepProtectedOnCut = KeepProtectedOnCutCheck.IsChecked == true;
            DontShowAgain = DontShowAgainCheck != null && DontShowAgainCheck.IsChecked == true;
            SwitchToStrictRequested = false;
            IsConfirmed = true;
            Close();
        }
    }
}
