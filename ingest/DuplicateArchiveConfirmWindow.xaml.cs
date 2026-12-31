using System;
using System.Windows;
using System.Windows.Input;
using PuddingIngest.Core;

namespace PuddingIngest
{
    public enum DuplicateArchiveDialogAction
    {
        Cancel = 0,
        VerifyTarget = 1,
        ProceedArchive = 2,
        SelectMissingOnly = 3,
        DeepVerifyTarget = 4
    }

    public partial class DuplicateArchiveConfirmWindow : Window
    {
        private bool _darkTheme;
        private bool _isClosed;
        private DuplicateArchiveDialogAction _primaryVerifyAction = DuplicateArchiveDialogAction.VerifyTarget;

        public DuplicateArchiveDialogAction SelectedAction { get; private set; }

        public DuplicateArchiveConfirmWindow(
            bool darkTheme,
            DuplicateArchivePromptInfo info,
            string formattedSize,
            string sourceDir,
            string targetDir,
            string secondaryDir,
            bool isCutMode)
        {
            InitializeComponent();
            _darkTheme = darkTheme;
            SelectedAction = DuplicateArchiveDialogAction.Cancel;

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
                    SelectedAction = DuplicateArchiveDialogAction.Cancel;
                    Close();
                    ev.Handled = true;
                }
            };

            string relTime = (info != null && !string.IsNullOrEmpty(info.RelativeTimeText)) ? info.RelativeTimeText : "此前";
            int matched = info != null ? info.MatchedSelectedCount : 0;
            int total = info != null ? info.TotalSelectedCount : 0;
            bool isExact = info != null && info.IsExactFullMatch;
            bool needsSec = info != null && info.NeedsSecondaryBackfill;
            bool alreadyVerified = info != null && info.AlreadyVerifiedCurrentTarget;
            bool wasDeepVerified = info != null && info.WasDeepVerified;
            bool isOnDiskPreMatch = info != null && info.IsOnDiskPreMatch;
            int verMissing = info != null ? info.VerifiedMissingCount : 0;
            long matchedBytes = info != null ? info.MatchedSelectedBytes : 0L;
            string modeLabel = isCutMode ? "安全剪切" : "复制归档";

            ArchivedTimeText.Text = relTime;
            string partialDetail = matchedBytes > 0
                ? string.Format("（其中 {0} 项 · {1} 已存在）", matched, FormatUtilities.FormatBytes(matchedBytes))
                : string.Format("（其中 {0} 项已归档）", matched);
            SelectedSummaryText.Text = string.Format("{0} 个素材文件 · {1}{2}",
                total,
                formattedSize ?? "",
                isExact ? (isOnDiskPreMatch ? "（目标已存在同名文件）" : "（已全部归档）") : partialDetail);
            SourceText.Text = sourceDir ?? "";
            TargetText.Text = targetDir ?? "";

            if (!string.IsNullOrWhiteSpace(secondaryDir))
            {
                SecondaryLabel.Visibility = Visibility.Visible;
                SecondaryText.Visibility = Visibility.Visible;
                SecondaryText.Text = secondaryDir;
            }

            if (isOnDiskPreMatch)
            {
                HeaderTitleText.Text = isExact ? "目标目录已存在全部同名文件" : "目标目录已存在大量同名文件";
                HeaderSubText.Text = "建议先执行目标目录校验，确认一致后再仅补拷未拷素材";
                MessageBodyText.Text = isExact
                    ? string.Format("检测到目标目录已存在与所选 {0} 个素材同名且内容抽样一致的文件。直接{1}会重新读取源卡比对，建议先执行目标目录校验快速确认完整性。", total, modeLabel)
                    : string.Format("检测到目标目录已存在 {0} / {1} 个同名且内容抽样一致的文件{2}。建议先执行目标目录校验，再一键勾选未拷文件补拷。",
                        matched, total, matchedBytes > 0 ? string.Format("（共 {0}）", FormatUtilities.FormatBytes(matchedBytes)) : "");
                ProceedBtn.Content = isCutMode ? "仍要继续安全剪切" : "仍要继续复制";
            }
            else if (needsSec)
            {
                HeaderTitleText.Text = "主盘已归档此卡 · 检测到新副盘镜像";
                HeaderSubText.Text = "主盘文件已就绪，本次仅需为新副盘补写镜像";
                MessageBodyText.Text = string.Format(
                    "所选 {0} 个素材已于 {1} 归档至主目录。直接继续将跳过主盘一致文件并补备副盘；若需先核对目录现状，也可执行目标目录校验。",
                    total, relTime);
                ProceedBtn.Content = isCutMode ? "继续补备并剪切" : "继续补备副盘";
                if (alreadyVerified && wasDeepVerified)
                {
                    VerifyTargetBtn.Visibility = Visibility.Collapsed;
                    VerifyTargetBtn.IsDefault = false;
                    ProceedBtn.IsDefault = true;
                }
                else if (alreadyVerified)
                {
                    _primaryVerifyAction = DuplicateArchiveDialogAction.DeepVerifyTarget;
                    VerifyTargetBtn.Content = "改为深度 SHA-256 校验";
                }
            }
            else if (alreadyVerified && !isExact && verMissing > 0)
            {
                HeaderTitleText.Text = "实盘核对：所选大部分素材已存在目标目录";
                HeaderSubText.Text = "无需重复核对，可直接一键勾选未拷文件补拷";
                MessageBodyText.Text = string.Format(
                    "刚刚完成的目标目录核对已确认：所选 {0} 个素材中已有 {1} 项一致，另有 {2} 项未拷。点击「仅选未拷」可自动剔除已拷项，避免重复读取整卡。",
                    total, matched, verMissing);
                ProceedBtn.Content = isCutMode ? "仍要全量安全剪切" : "仍要继续复制";
                _primaryVerifyAction = DuplicateArchiveDialogAction.SelectMissingOnly;
                VerifyTargetBtn.Content = string.Format("仅选未拷 ({0})", verMissing);
            }
            else if (alreadyVerified && isExact)
            {
                HeaderTitleText.Text = "实盘核对确认：所选素材已全部归档";
                if (wasDeepVerified)
                {
                    HeaderSubText.Text = "深度 SHA-256 校验已 100% 一致，无需重复复制或校验";
                    MessageBodyText.Text = string.Format(
                        "刚刚完成的深度 SHA-256 校验已逐字节确认所选 {0} 个素材在目标目录中全部一致，无需再次读取存储卡。",
                        total);
                    ProceedBtn.Content = isCutMode ? "仍要继续安全剪切" : "仍要重新复制";
                    VerifyTargetBtn.Visibility = Visibility.Collapsed;
                    VerifyTargetBtn.IsDefault = false;
                    if (CancelBtn != null) CancelBtn.IsDefault = true;
                }
                else
                {
                    HeaderSubText.Text = "快速核对已 100% 一致，无需重复复制";
                    MessageBodyText.Text = string.Format(
                        "刚刚完成的目标目录快速核对已确认所选 {0} 个素材全部一致。若想做逐字节完整性复查，可改用深度 SHA-256 校验。",
                        total);
                    ProceedBtn.Content = isCutMode ? "仍要继续安全剪切" : "仍要重新复制";
                    _primaryVerifyAction = DuplicateArchiveDialogAction.DeepVerifyTarget;
                    VerifyTargetBtn.Content = "改为深度 SHA-256 校验";
                }
            }
            else if (isExact)
            {
                HeaderTitleText.Text = "此卡已归档至同一目标目录";
                HeaderSubText.Text = "为避免误触重读整卡，建议先执行目标目录校验";
                MessageBodyText.Text = string.Format(
                    "所选 {0} 个素材已于 {1} 完整归档至该目录。再次直接{2}需重新读取全卡做 SHA-256 比对（耗时长且增加读卡器发热），改用目录校验可快速确认完整性。",
                    total, relTime, modeLabel);
                ProceedBtn.Content = isCutMode ? "仍要继续安全剪切" : "仍要重新复制";
            }
            else
            {
                int newCount = Math.Max(0, total - matched);
                HeaderTitleText.Text = "所选大部分素材已归档至同一目标目录";
                HeaderSubText.Text = "建议先核对目标目录，仅补拷尚未归档的新增文件";
                MessageBodyText.Text = string.Format(
                    "所选 {0} 个素材中已有 {1} 项于 {2} 归档（另有 {3} 项未归档）。执行目标目录校验可一键筛出未拷项，避免重复读取整张存储卡。",
                    total, matched, relTime, newCount);
                ProceedBtn.Content = isCutMode ? "仍要全量安全剪切" : "仍要继续复制";
            }
        }

        public void RefreshTheme(bool darkTheme)
        {
            if (_isClosed) return;
            _darkTheme = darkTheme;
            try { Win11Backdrop.ApplyWin11Theme(this, _darkTheme); } catch { }
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            SelectedAction = DuplicateArchiveDialogAction.Cancel;
            Close();
        }

        private void ProceedBtn_Click(object sender, RoutedEventArgs e)
        {
            SelectedAction = DuplicateArchiveDialogAction.ProceedArchive;
            Close();
        }

        private void VerifyTargetBtn_Click(object sender, RoutedEventArgs e)
        {
            SelectedAction = _primaryVerifyAction;
            Close();
        }
    }
}
