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
        // Copy / Safe Cut Execution & Transcoder Linkage
        // ------------------------------------------------------------
        private void TransferModeRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            _settings.Mode = (ModeCutRadio.IsChecked == true) ? "cut" : "copy";
            SettingsStore.Save(_settings);
            UpdateStartButtonVisual();
        }

        private string BuildActiveSourcePathsKey()
        {
            List<string> paths = GetActiveSourcePaths();
            if (paths == null || paths.Count == 0) return "";
            List<string> norm = new List<string>(paths.Count);
            for (int i = 0; i < paths.Count; i++)
            {
                string p = IngestSourceEntry.NormalizeSourceKey(paths[i]);
                if (!string.IsNullOrEmpty(p))
                    norm.Add(p.ToUpperInvariant());
            }
            norm.Sort(StringComparer.Ordinal);
            return string.Join("|", norm.ToArray());
        }

        private void UpdateStartButtonVisual()
        {
            if (StartIngestBtn == null || StartIngestBtnLabel == null) return;
            bool isCut = (ModeCutRadio != null && ModeCutRadio.IsChecked == true);

            bool showCompletedGreen = false;
            StartButtonCompletedState completedState = null;
            if (!_isCopying && !_isScanning && !_isVerifyingTarget && StartIngestBtn.IsEnabled &&
                _lastSessionArchiveSnapshot != null && _allItems != null)
            {
                List<MediaItem> selected = new List<MediaItem>();
                for (int i = 0; i < _allItems.Count; i++)
                {
                    MediaItem it = _allItems[i];
                    if (it != null && it.IsSelected && !IsHiddenOtherItem(it))
                        selected.Add(it);
                }
                bool secEnabled = EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true;
                string curVerifyMode = (WriteModeBufferedRadio != null && WriteModeBufferedRadio.IsChecked == true)
                    ? "buffered"
                    : IngestSettings.NormalizeWriteVerifyMode(_settings != null ? _settings.WriteVerifyMode : "strict");
                completedState = IngestHistoryStore.EvaluateStartButtonCompletedState(
                    _lastSessionArchiveSnapshot,
                    selected,
                    BuildActiveSourcePathsKey(),
                    _activeProjectMainDir,
                    secEnabled ? _activeSecondaryMainDir : "",
                    secEnabled,
                    isCut,
                    curVerifyMode,
                    _lastVerifiedTargetDir,
                    _activeDuplicatePolicy);
                showCompletedGreen = completedState != null && completedState.IsCompleted;
            }

            if (showCompletedGreen)
            {
                StartIngestBtnLabel.Text = completedState.ButtonLabel;
                if (StartIngestBtnIcon != null) StartIngestBtnIcon.Text = "\uE73E";
                StartIngestBtn.Style = TryFindResource("FluentSuccessButtonStyle") as Style;
                StartIngestBtn.ToolTip = completedState.ToolTipText;
            }
            else
            {
                StartIngestBtnLabel.Text = "归档";
                if (StartIngestBtnIcon != null) StartIngestBtnIcon.Text = "\uE768";
                StartIngestBtn.Style = TryFindResource(isCut ? "FluentDangerButtonStyle" : "FluentAccentButtonStyle") as Style;
                if (StartIngestBtn.IsEnabled)
                {
                    StartIngestBtn.ToolTip = isCut
                        ? "剪切模式：归档写入并按保护逻辑校验确认后，从源卡移除对应文件"
                        : "复制模式：安全归档至目标目录，完整保留源卡原件";
                }
            }
        }

        private void UpdateStartIngestAvailability()
        {
            if (StartIngestBtn == null) return;

            if (_isCopying || _isScanning || _isVerifyingTarget || _isStartingIngest)
            {
                StartIngestBtn.IsEnabled = false;
                StartIngestBtn.ToolTip = _isVerifyingTarget ? "正在核对目标目录，请稍候或先取消核对" : null;
                UpdateStartButtonVisual();
                return;
            }

            if (HasUncommittedSourcePathEdit())
            {
                StartIngestBtn.IsEnabled = false;
                StartIngestBtn.ToolTip = PendingSourceEditActionMessage;
                UpdateStartButtonVisual();
                return;
            }

            string reason = null;

            int selectedCount = 0;
            if (_allItems != null)
            {
                foreach (MediaItem it in _allItems)
                {
                    if (it.IsSelected && !IsHiddenOtherItem(it)) { selectedCount++; break; }
                }
            }

            bool secEnabled = EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true;
            string targetRoot = TargetRootBox != null ? TargetRootBox.Text.Trim() : "";
            string secRoot = SecondaryRootBox != null ? SecondaryRootBox.Text.Trim() : "";

            if (_allItems == null || _allItems.Count == 0)
            {
                reason = _hasCompletedIngestOnCurrentSource ? "源卡已清空" : "请先选择或拖入素材源";
            }
            else if (selectedCount == 0)
            {
                reason = "请至少勾选 1 个文件";
            }
            else if (string.IsNullOrWhiteSpace(targetRoot))
            {
                reason = _isDirectTargetMode ? "请先指定归档目标目录" : "请先指定目标根目录";
            }
            else if (secEnabled && string.IsNullOrWhiteSpace(secRoot))
            {
                reason = _isDirectTargetMode ? "请先指定副盘目标目录" : "请先指定副盘根目录";
            }
            else if (_latestPreflightReport != null && _latestPreflightReport.HasBlockingError)
            {
                reason = _latestPreflightReport.BuildShortStartHint();
            }
            else
            {
                bool writeIsSec;
                TargetWriteProbeResult blockingWrite = GetActiveBlockingWriteProbe(out writeIsSec);
                if (blockingWrite != null)
                    reason = blockingWrite.BuildShortMessage();
            }

            bool canStart = string.IsNullOrEmpty(reason);
            StartIngestBtn.IsEnabled = canStart;
            StartIngestBtn.ToolTip = canStart ? null : reason;
            UpdateStartButtonVisual();
        }

        private static string BuildMetadataWriteFailureTooltip(CopyExecutionResult result, bool historyFailed, string historyError)
        {
            StringBuilder sb = new StringBuilder();
            if (result != null && result.ManifestWriteFailed)
                sb.AppendLine("主盘校验清单写入失败：" + (result.ManifestWriteError ?? "未知原因"));
            if (result != null && result.SecondaryManifestWriteFailed)
                sb.AppendLine("副盘校验清单写入失败：" + (result.SecondaryManifestWriteError ?? "未知原因"));
            if (historyFailed)
                sb.AppendLine("本地传输历史记录保存失败：" + (string.IsNullOrEmpty(historyError) ? "历史文件可能被占用或磁盘已满" : historyError));
            return sb.ToString().Trim();
        }

        private async void StartIngestBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isScanning || _isVerifyingTarget || _isStartingIngest) return;

            if (HasUncommittedSourcePathEdit())
            {
                UpdateStartIngestAvailability();
                ShowPendingSourcePathEditToast();
                return;
            }

            List<MediaItem> selected = new List<MediaItem>();
            foreach (MediaItem it in _allItems)
            {
                if (it.IsSelected && !IsHiddenOtherItem(it)) selected.Add(it);
            }

            if (selected.Count == 0 || string.IsNullOrWhiteSpace(TargetRootBox.Text))
            {
                UpdateStartIngestAvailability();
                return;
            }

            bool secEnabled = EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true;
            if (secEnabled && (SecondaryRootBox == null || string.IsNullOrWhiteSpace(SecondaryRootBox.Text)))
            {
                UpdateStartIngestAvailability();
                return;
            }

            UpdateTargetPreviews();
            if (string.IsNullOrWhiteSpace(_activeProjectMainDir)) return;
            if (secEnabled && string.IsNullOrWhiteSpace(_activeSecondaryMainDir)) return;
            if (_latestPreflightReport != null && _latestPreflightReport.HasBlockingError)
            {
                UpdateStartIngestAvailability();
                MessageBox.Show(this,
                    _latestPreflightReport.BuildDetailedBlockingDialogMessage(),
                    "归档前置安全拦截", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            string mode = (ModeCutRadio.IsChecked == true) ? "cut" : "copy";
            await RunIngestBatchAsync(selected, _activeProjectMainDir, secEnabled ? _activeSecondaryMainDir : "", secEnabled, mode, false);
        }

        private async void RetryFailedBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isScanning || _isVerifyingTarget || _isStartingIngest) return;
            if (HasUncommittedSourcePathEdit())
            {
                UpdateRetryFailedButtonState();
                ShowPendingSourcePathEditToast();
                return;
            }
            if (_lastFailedItems == null || _lastFailedItems.Count == 0)
            {
                ShowInlineToast("当前没有可重试的失败项。", "info");
                return;
            }

            List<MediaItem> retryItems = new List<MediaItem>();
            foreach (MediaItem it in _lastFailedItems)
            {
                if (it != null && !IsHiddenOtherItem(it) && !string.IsNullOrEmpty(it.SourcePath) && File.Exists(it.SourcePath))
                    retryItems.Add(it);
            }
            if (retryItems.Count == 0)
            {
                ShowInlineToast("上次失败的源文件已不存在或不可访问，无法重试。", "warn");
                return;
            }

            string projectDir = !string.IsNullOrWhiteSpace(_lastIngestProjectDir) ? _lastIngestProjectDir : _activeProjectMainDir;
            bool secEnabled = !string.IsNullOrWhiteSpace(_lastIngestSecondaryDir)
                || (EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true);
            string secondaryDir = !string.IsNullOrWhiteSpace(_lastIngestSecondaryDir)
                ? _lastIngestSecondaryDir
                : (secEnabled ? _activeSecondaryMainDir : "");
            if (string.IsNullOrWhiteSpace(projectDir))
            {
                ShowInlineToast("未指定归档目标目录，无法重试失败项。", "warn");
                return;
            }
            if (secEnabled && string.IsNullOrWhiteSpace(secondaryDir))
                secEnabled = false;

            string mode = !string.IsNullOrEmpty(_lastIngestMode)
                ? _lastIngestMode
                : ((ModeCutRadio.IsChecked == true) ? "cut" : "copy");
            await RunIngestBatchAsync(retryItems, projectDir, secondaryDir, secEnabled, mode, true);
        }

        private void InspectErrorsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_allItems == null || _allItems.Count == 0) return;

            _activeCategory = MediaCategories.AllScope;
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
                if (OrientAllRadio != null) OrientAllRadio.IsChecked = true;
                if (OrientLandscapeRadio != null) OrientLandscapeRadio.IsChecked = false;
                if (OrientPortraitRadio != null) OrientPortraitRadio.IsChecked = false;
                if (VerifyFilterAllRadio != null) VerifyFilterAllRadio.IsChecked = true;
                if (VerifyFilterMissingRadio != null) VerifyFilterMissingRadio.IsChecked = false;
                if (VerifyFilterMatchedRadio != null) VerifyFilterMatchedRadio.IsChecked = false;
                if (VerifyFilterConflictRadio != null) VerifyFilterConflictRadio.IsChecked = false;
                if (OnlyErrorsFilterCheck != null)
                {
                    OnlyErrorsFilterCheck.Visibility = Visibility.Visible;
                    OnlyErrorsFilterCheck.IsChecked = true;
                }
                if (ViewModeListRadio != null)
                {
                    ViewModeListRadio.IsChecked = true;
                    _settings.InspectorViewMode = "list";
                }
            }
            finally
            {
                _isLoadingUi = false;
            }
            if (InspectorFilterPopup != null) InspectorFilterPopup.IsOpen = false;
            UpdateInspectorViewModeVisual();
            _lastListColWidthBucket = -1;
            UpdateResponsiveLayout();
            RebuildScopedStatsFromItems();
            RebuildScopeBar();
            RebuildActiveSourcesChips();
            RebuildCategoryCards();
            UpdateCategoryCardHighlights();
            RebuildSubFilterPills();
            UpdateSelectionSummaries();
            UpdateInspectorFilterButtonVisual();
            RebuildInspectorList();
        }

        private static long CalculateItemsTotalBytes(IList<MediaItem> items)
        {
            long sum = 0;
            if (items == null) return 0;
            foreach (MediaItem it in items)
            {
                if (it != null) sum += it.EffectiveTotalBytes;
            }
            return sum;
        }

        private void StyleCompletionBanner(bool hasErrors)
        {
            if (CompletionActionBanner == null || CompletionBannerText == null) return;
            if (hasErrors)
            {
                CompletionActionBanner.SetResourceReference(Border.BackgroundProperty, "WarnBgBrush");
                CompletionActionBanner.SetResourceReference(Border.BorderBrushProperty, "ErrorFgBrush");
                CompletionBannerText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorFgBrush");
            }
            else
            {
                CompletionActionBanner.SetResourceReference(Border.BackgroundProperty, "SuccessBgBrush");
                CompletionActionBanner.SetResourceReference(Border.BorderBrushProperty, "SuccessFgBrush");
                CompletionBannerText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFgBrush");
            }
        }

        private Task ShowNonBlockingConfirmAsync(Window dialog)
        {
            TaskCompletionSource<bool> tcs = new TaskCompletionSource<bool>();
            if (dialog == null || _isClosingApp)
            {
                tcs.TrySetResult(false);
                return tcs.Task;
            }

            CloseActiveConfirmWindow();
            _activeConfirmWindow = dialog;
            dialog.Owner = this;
            dialog.Closed += delegate
            {
                if (_activeConfirmWindow == dialog)
                    _activeConfirmWindow = null;
                tcs.TrySetResult(true);
            };
            dialog.Show();
            dialog.Activate();
            return tcs.Task;
        }

        private async Task RunIngestBatchAsync(
            List<MediaItem> selected,
            string projectDir,
            string secondaryDir,
            bool secEnabled,
            string mode,
            bool isRetryBatch)
        {
            if (selected == null || selected.Count == 0) return;
            if (_isCopying || _isScanning || _isVerifyingTarget || _isStartingIngest) return;
            if (HasUncommittedSourcePathEdit())
            {
                UpdateStartIngestAvailability();
                UpdateRetryFailedButtonState();
                ShowPendingSourcePathEditToast();
                return;
            }
            _isStartingIngest = true;
            SetIngestConfigurationLocked(true);
            CloseAllPopupsExcept(null);
            string pendingVerifyDirAfterExit = null;
            TargetVerifyMode pendingVerifyModeAfterExit = TargetVerifyMode.Quick;
            bool pendingSelectMissingAfterExit = false;
            try
            {
            bool isCut = string.Equals(mode, "cut", StringComparison.OrdinalIgnoreCase);
            List<string> frozenSourcePaths = GetActiveSourcePaths();
            DuplicateFilePolicy frozenDuplicatePolicy = _activeDuplicatePolicy;
            string frozenVerifyMode = IngestSettings.NormalizeWriteVerifyMode(_settings != null ? _settings.WriteVerifyMode : "strict");
            bool frozenExportMhlCsv = _settings != null && _settings.ExportMhlCsv;
            IngestRules frozenRules = BuildEffectiveIngestRules();
            frozenRules.DuplicatePolicy = frozenDuplicatePolicy;

            PreflightCheckReport preflight = IngestPreflightValidator.EvaluateMultiple(
                frozenSourcePaths,
                projectDir,
                secondaryDir,
                secEnabled,
                selected,
                _smokePrimaryFsOverride,
                null,
                frozenDuplicatePolicy,
                null,
                null,
                null,
                null);
            if (preflight.HasBlockingError)
            {
                AppendLog("[安全拦截] " + preflight.BuildShortStartHint());
                MessageBox.Show(this,
                    preflight.BuildDetailedBlockingDialogMessage(),
                    "归档前置安全拦截", MessageBoxButton.OK, MessageBoxImage.Error);
                UpdateTargetPreviews();
                return;
            }

            string probePrimaryDir = projectDir;
            string probeSecondaryDir = secEnabled ? secondaryDir : "";
            TargetWriteProbeResult primaryWriteProbe = null;
            TargetWriteProbeResult secondaryWriteProbe = null;
            await Task.Run(delegate
            {
                primaryWriteProbe = IngestPreflightValidator.ProbeTargetDirectoryWritable(probePrimaryDir, "归档主目标盘");
                if (!string.IsNullOrWhiteSpace(probeSecondaryDir))
                    secondaryWriteProbe = IngestPreflightValidator.ProbeTargetDirectoryWritable(probeSecondaryDir, "副盘镜像目标");
            });
            if (_isClosingApp) return;

            ApplyLiveWriteProbeResults(probePrimaryDir, primaryWriteProbe, probeSecondaryDir, secondaryWriteProbe);
            ApplyPreflightAndWriteProbeUi();
            UpdateStartIngestAvailability();

            bool primaryUnwritable = primaryWriteProbe != null && !primaryWriteProbe.CanWrite;
            bool secondaryUnwritable = secondaryWriteProbe != null && !secondaryWriteProbe.CanWrite;
            if (primaryUnwritable || secondaryUnwritable)
            {
                StringBuilder logSb = new StringBuilder();
                StringBuilder dlgSb = new StringBuilder();
                if (primaryUnwritable)
                {
                    logSb.Append(primaryWriteProbe.BuildShortMessage());
                    if (!string.IsNullOrEmpty(primaryWriteProbe.SystemError))
                        logSb.Append("（").Append(primaryWriteProbe.SystemError).Append("）");
                    dlgSb.Append(primaryWriteProbe.BuildDetailedBlockingDialogMessage());
                }
                if (secondaryUnwritable)
                {
                    if (logSb.Length > 0) logSb.Append("；");
                    logSb.Append(secondaryWriteProbe.BuildShortMessage());
                    if (!string.IsNullOrEmpty(secondaryWriteProbe.SystemError))
                        logSb.Append("（").Append(secondaryWriteProbe.SystemError).Append("）");
                    if (dlgSb.Length > 0) dlgSb.AppendLine().AppendLine();
                    dlgSb.Append(secondaryWriteProbe.BuildDetailedBlockingDialogMessage());
                }

                string fullLogReason = logSb.ToString();
                AppendLog("[安全拦截] " + fullLogReason);
                if (StatusDot != null) StatusDot.Fill = TryFindResource("ErrorFgBrush") as Brush ?? Brushes.IndianRed;
                if (ProgressHeadlineText != null)
                {
                    ProgressHeadlineText.Text = primaryUnwritable && secondaryUnwritable
                        ? "归档已拦截：主盘与副盘均不可写入"
                        : (primaryUnwritable ? "归档已拦截：主目标目录不可写入" : "归档已拦截：副盘目标目录不可写入");
                }
                if (CurrentFileProgressText != null)
                {
                    CurrentFileProgressText.Text = primaryUnwritable
                        ? primaryWriteProbe.BuildShortMessage()
                        : secondaryWriteProbe.BuildShortMessage();
                    CurrentFileProgressText.ToolTip = fullLogReason;
                }
                UpdateProgressStripToolTip(fullLogReason);
                MessageBox.Show(this,
                    dlgSb.ToString(),
                    "归档前置安全拦截", MessageBoxButton.OK, MessageBoxImage.Error);
                UpdateTargetPreviews();
                return;
            }

            if (!isRetryBatch)
            {
                DuplicateArchivePromptInfo dupGuard = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    selected,
                    projectDir,
                    secEnabled ? secondaryDir : "",
                    secEnabled,
                    isRetryBatch,
                    _lastSessionArchiveSnapshot,
                    null,
                    DateTime.UtcNow,
                    true,
                    _lastVerifiedTargetDir,
                    frozenDuplicatePolicy);
                if ((dupGuard == null || !dupGuard.ShouldPrompt) &&
                    frozenDuplicatePolicy == DuplicateFilePolicy.SkipIdenticalRenameConflict &&
                    Directory.Exists(projectDir))
                {
                    List<MediaItem> preMatchSnap = new List<MediaItem>(selected);
                    string preMatchTarget = projectDir;
                    string preMatchVerifiedDir = _lastVerifiedTargetDir;
                    DuplicateFilePolicy preMatchPolicy = frozenDuplicatePolicy;
                    IngestRules preMatchRules = frozenRules;
                    dupGuard = await Task.Run(delegate
                    {
                        return TargetDirectoryVerifier.EvaluateQuickOnDiskOverlapGuard(
                            preMatchSnap, preMatchTarget, false, preMatchVerifiedDir, preMatchPolicy, preMatchRules);
                    });
                    if (_isClosingApp) return;
                }
                if (dupGuard != null && dupGuard.ShouldPrompt)
                {
                    long selBytesForPrompt = CalculateItemsTotalBytes(selected);
                    DuplicateArchiveConfirmWindow dupWin = new DuplicateArchiveConfirmWindow(
                        _settings != null && _settings.DarkTheme,
                        dupGuard,
                        FormatUtilities.FormatBytes(selBytesForPrompt),
                        GetActiveSourcesSummaryForLog(),
                        projectDir,
                        secEnabled ? secondaryDir : "",
                        isCut);
                    await ShowNonBlockingConfirmAsync(dupWin);
                    if (_isClosingApp) return;

                    if (dupWin.SelectedAction == DuplicateArchiveDialogAction.VerifyTarget)
                    {
                        AppendLog(string.Format("[防误触提醒] 此卡已于 {0} 归档至目标目录，用户选择改为执行目标目录校验：{1}",
                            dupGuard.RelativeTimeText, projectDir));
                        pendingVerifyDirAfterExit = projectDir;
                        pendingVerifyModeAfterExit = TargetVerifyMode.Quick;
                        return;
                    }
                    if (dupWin.SelectedAction == DuplicateArchiveDialogAction.DeepVerifyTarget)
                    {
                        AppendLog(string.Format("[防误触提醒] 目标目录已完成快速核对，用户选择升级为深度 SHA-256 校验：{0}", projectDir));
                        pendingVerifyDirAfterExit = projectDir;
                        pendingVerifyModeAfterExit = TargetVerifyMode.DeepSha256;
                        return;
                    }
                    if (dupWin.SelectedAction == DuplicateArchiveDialogAction.SelectMissingOnly)
                    {
                        AppendLog("[防误触提醒] 用户选择仅勾选未拷素材，跳过重复拷贝已一致文件。");
                        pendingSelectMissingAfterExit = true;
                        return;
                    }
                    if (dupWin.SelectedAction != DuplicateArchiveDialogAction.ProceedArchive)
                    {
                        AppendLog("[防误触提醒] 用户取消了重复归档至同一目录的操作。");
                        return;
                    }
                    AppendLog(string.Format("[重复归档确认] 此卡曾于 {0} 归档至同一目录，用户确认继续执行归档。", dupGuard.RelativeTimeText));
                }
            }

            if (secEnabled && preflight.PrimarySecondarySamePhysicalDisk)
            {
                MessageBoxResult sameDiskRes = MessageBox.Show(this,
                    "检测到「主归档盘」与「副盘镜像」位于同一物理磁盘。\n这仅能提供同盘多副本保护，无法抵御该物理硬盘的硬件损坏。\n\n仍要继续执行吗？",
                    "同物理磁盘预警", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (sameDiskRes != MessageBoxResult.Yes)
                    return;
            }

            if (frozenDuplicatePolicy == DuplicateFilePolicy.OverwriteVerified)
            {
                int selectedMatched = 0;
                int selectedConflict = 0;
                foreach (MediaItem it in selected)
                {
                    if (it.TargetVerifyState == TargetVerifyState.Matched) selectedMatched++;
                    else if (it.TargetVerifyState == TargetVerifyState.Conflict) selectedConflict++;
                }
                string warnDetail = (selectedMatched + selectedConflict > 0)
                    ? string.Format("当前已选 {0} 项中包含 {1} 项冲突同名文件与 {2} 项已一致文件。\n\n", selected.Count, selectedConflict, selectedMatched)
                    : string.Format("当前已选 {0} 项待归档文件。\n\n", selected.Count);
                MessageBoxResult ovrRes = MessageBox.Show(this,
                    warnDetail + "你已选择「校验后覆盖」同名策略：\n· 程序会先写入 .puddingpart 临时文件并完成全量 SHA-256 校验，通过后再原子替换目标目录中的同名文件；\n· 原目标同名文件将被新文件永久替代（若存在双机位撞号请务必先确认）。\n\n确认按「校验后覆盖」模式开始归档吗？",
                    "确认校验后覆盖同名文件", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (ovrRes != MessageBoxResult.Yes)
                    return;
                AppendLog("[同名策略] 用户已确认按「校验后覆盖」模式执行本次归档。");
            }

            long needed = CalculateItemsTotalBytes(selected);
            if (preflight.HasSpaceWarning)
            {
                string spaceConfirmMsg = preflight.BuildSpaceConfirmationMessage();
                if (!string.IsNullOrEmpty(spaceConfirmMsg))
                {
                    MessageBoxResult spaceRes = MessageBox.Show(this,
                        spaceConfirmMsg,
                        "磁盘空间预检提醒", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (spaceRes != MessageBoxResult.Yes) return;
                    AppendLog("[预警] 用户确认在目标盘空间紧张的情况下继续拷卡。");
                }
            }

            if (isCut)
            {
                string activeVerifyMode = frozenVerifyMode;
                bool isFastCut = string.Equals(activeVerifyMode, "buffered", StringComparison.OrdinalIgnoreCase);

                if (_settings != null && _settings.SkipSafeCutConfirm)
                {
                    AppendLog(isFastCut
                        ? "[剪切模式] 已启用「不再弹出确认」，直接按高速模式开始剪切归档。"
                        : "[剪切模式] 已启用「不再弹出确认」，直接开始安全剪切归档。");
                }
                else
                {
                    int lockedCount = 0;
                    foreach (MediaItem it in selected)
                    {
                        if (SafeCopier.IsItemProtected(it))
                            lockedCount++;
                    }

                    SafeCutConfirmWindow confirmWin = new SafeCutConfirmWindow(
                        _settings.DarkTheme,
                        selected.Count,
                        FormatUtilities.FormatBytes(needed),
                        GetActiveSourcesSummaryForLog(),
                        projectDir,
                        secEnabled ? secondaryDir : "",
                        lockedCount,
                        _settings.KeepProtectedOnCut,
                        isFastCut);
                    await ShowNonBlockingConfirmAsync(confirmWin);
                    if (_isClosingApp || !confirmWin.IsConfirmed) return;

                    bool settingsChanged = false;
                    if (confirmWin.DontShowAgain && !_settings.SkipSafeCutConfirm)
                    {
                        _settings.SkipSafeCutConfirm = true;
                        settingsChanged = true;
                        AppendLog("[剪切模式] 已记住「以后不再弹出剪切确认」（在设置中重置所有设置可恢复）。");
                    }

                    if (confirmWin.SwitchToStrictRequested)
                    {
                        _settings.WriteVerifyMode = "strict";
                        frozenVerifyMode = "strict";
                        settingsChanged = true;
                        _isLoadingUi = true;
                        try
                        {
                            if (WriteModeStrictRadio != null) WriteModeStrictRadio.IsChecked = true;
                            if (WriteModeBufferedRadio != null) WriteModeBufferedRadio.IsChecked = false;
                        }
                        finally
                        {
                            _isLoadingUi = false;
                        }
                        isFastCut = false;
                        AppendLog("[写入模式] 已切回「安全模式」执行安全剪切。");
                    }
                    else if (isFastCut)
                    {
                        AppendLog("[写入模式] 按「高速模式」执行剪切归档。");
                    }

                    if (_settings.KeepProtectedOnCut != confirmWin.KeepProtectedOnCut)
                    {
                        _settings.KeepProtectedOnCut = confirmWin.KeepProtectedOnCut;
                        frozenRules.KeepProtectedOnCut = _settings.KeepProtectedOnCut;
                        settingsChanged = true;
                        _isLoadingUi = true;
                        try
                        {
                            if (KeepProtectedOnCutToggle != null)
                                KeepProtectedOnCutToggle.IsChecked = _settings.KeepProtectedOnCut;
                        }
                        finally
                        {
                            _isLoadingUi = false;
                        }
                    }

                    if (settingsChanged)
                        SettingsStore.Save(_settings);
                }
            }

            if (_isClosingApp || _isScanning || _isVerifyingTarget)
                return;

            // Release any open inline video handle in FileDetailWindow before copy/cut so Safe-Cut never hits a locked source file.
            if (_openDetailWindow != null)
                _openDetailWindow.ReleaseActiveMediaHandle();

            // Close open renamer window before copying to avoid external suffix edits mid-transfer.
            if (_openRenamerWindow != null)
            {
                RenamerWindow renToClose = _openRenamerWindow;
                _openRenamerWindow = null;
                SafeCloseWindow(renToClose);
            }

            List<MediaItem> initialSelectedSnapshot = new List<MediaItem>();
            if (_allItems != null)
            {
                foreach (MediaItem it in _allItems)
                {
                    if (it != null && it.IsSelected && !IsHiddenOtherItem(it))
                        initialSelectedSnapshot.Add(it);
                }
            }

            _lastIngestProjectDir = projectDir;
            _lastIngestSecondaryDir = secEnabled ? secondaryDir : "";
            _lastIngestMode = mode;

            if (TargetRootBox != null && !string.IsNullOrWhiteSpace(TargetRootBox.Text))
                RecordRecentTargetDir(TargetRootBox.Text.Trim(), false);
            if (secEnabled && SecondaryRootBox != null && !string.IsNullOrWhiteSpace(SecondaryRootBox.Text))
                RecordRecentTargetDir(SecondaryRootBox.Text.Trim(), true);

            if (isCut)
                ResetThumbnailPipeline();

            _isCopying = true;
            _isActiveDualDiskCopy = secEnabled;
            _hasCompletedIngestOnCurrentSource = false;
            _smoothedSpeedBps = 0.0;
            _smoothedEtaSec = -1.0;
            _lastDisplayedRatePhase = "";
            _lastRateDisplayUtc = DateTime.MinValue;
            _lastRawPhase = "copy";
            _lastPhaseFileName = "";
            _phaseEnteredUtc = DateTime.UtcNow;
            lock (_progressSnapLock)
            {
                _pendingProgressSnap = null;
            }

            _copyCts = new CancellationTokenSource();
            SetRunningState(true);
            if (_settings != null && _settings.PreventSystemSleep)
            {
                Win11Backdrop.SetSystemSleepPrevented(true);
                AppendLog("[电源] 已开启防休眠保护（拷卡校验期间保持主机唤醒）。");
            }
            UpdateTaskbarProgress(System.Windows.Shell.TaskbarItemProgressState.Indeterminate, 0.0);
            SetDynamicWindowTitle(string.Format("{0} · 0% ({1} · 0/{2})", BaseWindowTitle, isRetryBatch ? "重试中" : "归档中", selected.Count));
            CompletionActionBanner.Visibility = Visibility.Collapsed;
            OverallProgressBar.Value = 0;
            StatusDot.Fill = TryFindResource("AccentBrush") as Brush ?? Brushes.Gold;
            string batchTag = isRetryBatch ? "失败项重试" : (secEnabled ? "双盘归档" : "归档校验中");
            ProgressHeadlineText.Text = batchTag;
            CurrentFileProgressText.Text = "初始化校验管线...";
            ProgressStatsRatioText.Text = string.Format("0/{0}", selected.Count);
            _lastProgressVolumeSummary = string.Format("0 B / {0}", FormatUtilities.FormatBytes(needed));
            ProgressSpeedText.Text = "-- MB/s";
            ProgressSpeedText.ToolTip = null;
            ProgressSpeedText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            ProgressEtaText.Text = "剩余 --";
            if (ProgressPercentText != null)
            {
                ProgressPercentText.Text = "0%";
                ProgressPercentText.Visibility = Visibility.Visible;
                ProgressPercentText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            }
            if (ProgressMetricsPanel != null) ProgressMetricsPanel.Visibility = Visibility.Visible;
            UpdateFooterMetricsSeparators();
            UpdateCurrentFileInlineVisibility();
            UpdateProgressStripToolTip();
            StartProgressUiTimer();

            string verifyMode = frozenVerifyMode;
            bool exportMhlCsv = frozenExportMhlCsv;
            IngestRules rules = frozenRules;
            SafeCopier copier = new SafeCopier();

            AppendLog(string.Format("=== 开始{0}{1} ({2} 项, 主目标: {3}{4}, 写入模式: {5}) ===",
                isRetryBatch ? "重试失败项 - " : "",
                isCut ? "安全剪切归档" : "安全复制归档",
                selected.Count,
                projectDir,
                secEnabled ? ", 副盘镜像: " + secondaryDir : "",
                verifyMode == "buffered" ? "高速模式（原子刷盘）" : "安全模式（直写 + 回读 SHA-256）"));

            CopyExecutionResult result = null;
            CopyProgressSnapshot lastSnap = null;
            Exception fatalEx = null;
            CancellationTokenSource localCopyCts = _copyCts;
            try
            {
                result = await Task.Run(delegate
                {
                    return copier.Execute(
                        selected,
                        projectDir,
                        secondaryDir,
                        mode,
                        verifyMode,
                        exportMhlCsv,
                        rules,
                        localCopyCts.Token,
                        delegate(CopyProgressSnapshot snap)
                        {
                            lock (_progressSnapLock)
                            {
                                _pendingProgressSnap = snap;
                            }
                        },
                        delegate(string msg)
                        {
                            Dispatcher.BeginInvoke(new Action(delegate { AppendLog(msg); }));
                        });
                });
            }
            catch (Exception ex)
            {
                fatalEx = ex;
                AppendLog("[致命异常] " + ex.ToString());
                App.LogCrash(ex);
            }
            finally
            {
                StopProgressUiTimer();
                lock (_progressSnapLock)
                {
                    lastSnap = _pendingProgressSnap;
                    _pendingProgressSnap = null;
                }
                _isCopying = false;
                Win11Backdrop.SetSystemSleepPrevented(false);
                SetRunningState(false);
                if (localCopyCts != null)
                {
                    try { localCopyCts.Dispose(); } catch { }
                    if (ReferenceEquals(_copyCts, localCopyCts))
                        _copyCts = null;
                }
            }

            if (result == null)
            {
                UpdateTaskbarProgress(System.Windows.Shell.TaskbarItemProgressState.Error, 1.0);
                if (StatusDot != null) StatusDot.Fill = TryFindResource("ErrorFgBrush") as Brush ?? Brushes.IndianRed;
                if (ProgressHeadlineText != null) ProgressHeadlineText.Text = "归档发生致命异常，请查看日志";
                if (CurrentFileProgressText != null) CurrentFileProgressText.Text = fatalEx != null ? fatalEx.Message : "未知错误";
                if (ProgressSpeedText != null)
                {
                    ProgressSpeedText.Text = "-- MB/s";
                    ProgressSpeedText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorFgBrush");
                }
                if (ProgressMetricsPanel != null) ProgressMetricsPanel.Visibility = Visibility.Collapsed;
                if (CurrentFileInlinePanel != null) CurrentFileInlinePanel.Visibility = Visibility.Collapsed;
                UpdateProgressStripToolTip(fatalEx != null ? fatalEx.Message : null);
                if (!_pendingCloseAfterCopy && !_isClosingApp)
                {
                    MessageBox.Show(this,
                        "归档过程发生致命异常，任务已中止：\n" + (fatalEx != null ? fatalEx.Message : "未知错误") + "\n\n完整堆栈已写入日志，请检查磁盘与连接状态。",
                        "归档致命异常", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                if (_pendingCloseAfterCopy && !_isClosingApp)
                {
                    _pendingCloseAfterCopy = false;
                    _isExplicitExit = true;
                    Close();
                }
                return;
            }

            _lastReportPath = result.ReportPath ?? "";
            if (isRetryBatch)
            {
                if (result.CopiedVideoRawPaths != null && result.CopiedVideoRawPaths.Count > 0)
                {
                    foreach (string vp in result.CopiedVideoRawPaths)
                    {
                        if (!_lastCopiedVideoRawPaths.Contains(vp))
                            _lastCopiedVideoRawPaths.Add(vp);
                    }
                }
                if (result.CopiedPixelShiftPaths != null && result.CopiedPixelShiftPaths.Count > 0)
                {
                    foreach (string pp in result.CopiedPixelShiftPaths)
                    {
                        if (!_lastCopiedPixelShiftPaths.Contains(pp))
                            _lastCopiedPixelShiftPaths.Add(pp);
                    }
                }
            }
            else
            {
                _lastCopiedVideoRawPaths = result.CopiedVideoRawPaths ?? new List<string>();
                _lastCopiedPixelShiftPaths = result.CopiedPixelShiftPaths ?? new List<string>();
            }

            _lastFailedItems = result.FailedItems != null
                ? new List<MediaItem>(result.FailedItems)
                : new List<MediaItem>();

            UpdateSelectionSummaries();

            if (result.WasAborted)
            {
                bool abortHistorySaved = true;
                string abortHistoryErr = "";
                try
                {
                    abortHistorySaved = IngestHistoryStore.RecordBatchArchive(
                        selected,
                        projectDir,
                        secEnabled ? secondaryDir : "",
                        mode,
                        new TransferHistoryMetadata
                        {
                            SourceDir = GetActiveSourcesSummaryForLog(),
                            SuccessCount = result.SuccessCount,
                            SkippedCount = result.SkippedCount,
                            ProtectedKeptCount = result.ProtectedKeptCount,
                            ErrorCount = result.ErrorCount,
                            SecondaryErrorCount = result.SecondaryErrorCount,
                            BytesProcessed = result.BytesProcessed,
                            ElapsedSeconds = result.ElapsedSeconds,
                            WasAborted = true,
                            IsRetryBatch = isRetryBatch,
                            VideoRawCount = result.CopiedVideoRawPaths != null ? result.CopiedVideoRawPaths.Count : 0,
                            PixelShiftCount = result.CopiedPixelShiftPaths != null ? result.CopiedPixelShiftPaths.Count : 0,
                            PixelShiftTargetDir = NxStudioBridge.ComputePixelShiftArchiveDir(result.CopiedPixelShiftPaths),
                            PixelShiftSampleFile = NxStudioBridge.ResolvePixelShiftLaunchTarget(result.CopiedPixelShiftPaths, ""),
                            ReportPath = result.ReportPath ?? "",
                            SecondaryReportPath = result.SecondaryReportPath ?? ""
                        },
                        out abortHistoryErr);
                }
                catch (Exception ex)
                {
                    abortHistorySaved = false;
                    abortHistoryErr = ex.Message;
                }
                if (!abortHistorySaved)
                    AppendLog("[历史记录警告] 中止批次未能写入本地传输历史: " + abortHistoryErr);
                if (result.ManifestWriteFailed || result.SecondaryManifestWriteFailed || !abortHistorySaved)
                {
                    ShowInlineToast("任务已中止，但部分校验清单或本地历史记录写入失败，请查看日志。", "warn");
                }
                UpdateTaskbarProgress(System.Windows.Shell.TaskbarItemProgressState.None, 0.0);
                RecordSessionCardArchiveStatuses(selected, result, isCut, secEnabled, projectDir);
                long plannedAbortBytes = (lastSnap != null && lastSnap.TotalBytes > 0)
                    ? lastSnap.TotalBytes
                    : (needed > 0 ? needed : result.BytesProcessed);
                double abortPct = plannedAbortBytes > 0
                    ? Math.Min(100.0, Math.Max(0.0, 100.0 * result.BytesProcessed / plannedAbortBytes))
                    : 0.0;
                double abortAvgSpeed = SafeCopier.ComputeEffectiveAverageSpeedBytesPerSec(result, plannedAbortBytes);
                OverallProgressBar.Value = abortPct;
                StatusDot.Fill = TryFindResource("WarnFgBrush") as Brush ?? Brushes.Gold;
                ProgressHeadlineText.Text = "归档已手动中止";
                if (ProgressMetricsPanel != null) ProgressMetricsPanel.Visibility = Visibility.Visible;
                ProgressSpeedText.Text = FormatSpeedBytesPerSec(abortAvgSpeed);
                ProgressSpeedText.ToolTip = null;
                ProgressSpeedText.SetResourceReference(TextBlock.ForegroundProperty, "WarnFgBrush");
                ProgressStatsRatioText.Text = string.Format("{0}/{1}", result.SuccessCount + result.SkippedCount, selected.Count);
                _lastProgressVolumeSummary = string.Format("{0} / {1}", FormatUtilities.FormatBytes(result.BytesProcessed), FormatUtilities.FormatBytes(plannedAbortBytes));
                ProgressEtaText.Text = "已中止";
                if (ProgressPercentText != null)
                {
                    ProgressPercentText.Text = FormatUtilities.FormatProgressPercent(abortPct, true);
                    ProgressPercentText.Visibility = Visibility.Visible;
                    ProgressPercentText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                }
                if (result.SuccessCount == 0 && result.SkippedCount == 0 && string.IsNullOrEmpty(result.ReportPath))
                {
                    CurrentFileProgressText.Text = "归档已手动中止 · 未写入任何文件";
                    AppendLog("=== 用户中止任务，中止前无已完成文件，未生成空校验清单 ===");
                }
                else
                {
                    CurrentFileProgressText.Text = string.Format("已完成 {0} 项 · 校验记录已保留（清单已标注中途中止）", result.SuccessCount);
                    AppendLog("=== 用户中止任务，已完成文件的 SHA-256 校验记录已保留（清单已标注中途中止） ===");
                }
                if (CurrentFileInlinePanel != null) CurrentFileInlinePanel.Visibility = Visibility.Collapsed;
                UpdateFooterMetricsSeparators();
                UpdateProgressStripToolTip();
                return;
            }

            int totalErr = result.ErrorCount + result.SecondaryErrorCount;
            string batchErrorMsg = (result.ErrorMessage ?? "").Trim();
            bool hasFatalBatchError = !result.Succeeded && (!string.IsNullOrEmpty(batchErrorMsg) || totalErr == 0);
            bool hasAnyFailure = totalErr > 0 || hasFatalBatchError;
            if (hasAnyFailure)
            {
                UpdateTaskbarProgress(System.Windows.Shell.TaskbarItemProgressState.Error, 1.0);
            }
            else
            {
                UpdateTaskbarProgress(System.Windows.Shell.TaskbarItemProgressState.None, 0.0);
            }

            if (!hasFatalBatchError || (result.SuccessCount + result.SkippedCount) > 0)
                _hasCompletedIngestOnCurrentSource = true;
            StatusDot.Fill = hasAnyFailure
                ? (TryFindResource("ErrorFgBrush") as Brush ?? Brushes.Red)
                : (TryFindResource("SuccessFgBrush") as Brush ?? Brushes.LightGreen);

            long plannedTotalBytes = (lastSnap != null && lastSnap.TotalBytes > 0)
                ? lastSnap.TotalBytes
                : (needed > 0 ? needed : result.BytesProcessed);
            long effectiveBytes = (hasAnyFailure || result.CircuitBreakerTripped)
                ? result.BytesProcessed
                : (result.BytesProcessed > 0 ? result.BytesProcessed : plannedTotalBytes);
            double avgSpeedBps = SafeCopier.ComputeEffectiveAverageSpeedBytesPerSec(result, plannedTotalBytes);

            double finalPct;
            if ((hasAnyFailure || result.CircuitBreakerTripped) && plannedTotalBytes > 0)
            {
                finalPct = Math.Min(100.0, Math.Max(0.0, 100.0 * result.BytesProcessed / plannedTotalBytes));
            }
            else if (hasFatalBatchError)
            {
                finalPct = 0.0;
            }
            else
            {
                finalPct = 100.0;
            }
            OverallProgressBar.Value = finalPct;

            // CompletionActionBanner is displayed directly above the frameless bar with full item/skip/error/speed/duration stats;
            // keep the bottom progress strip concise without repeating counts or speed metrics.
            if (result.CircuitBreakerTripped)
            {
                ProgressHeadlineText.Text = "源卡硬件异常已熔断";
            }
            else if (hasFatalBatchError && (result.SuccessCount + result.SkippedCount) == 0)
            {
                ProgressHeadlineText.Text = "归档失败";
            }
            else if (totalErr > 0)
            {
                ProgressHeadlineText.Text = "归档完成（存在异常）";
            }
            else if (result.UsedFastNoReadback)
            {
                ProgressHeadlineText.Text = isCut ? "高速剪切完成" : "高速归档完成";
            }
            else
            {
                ProgressHeadlineText.Text = isCut ? "安全剪切完成" : "校验全部通过";
            }
            if (ProgressMetricsPanel != null) ProgressMetricsPanel.Visibility = Visibility.Collapsed;
            if (CurrentFileInlinePanel != null) CurrentFileInlinePanel.Visibility = Visibility.Collapsed;
            ProgressSpeedText.Text = FormatSpeedBytesPerSec(avgSpeedBps);
            ProgressSpeedText.ToolTip = null;
            ProgressSpeedText.SetResourceReference(TextBlock.ForegroundProperty, hasAnyFailure ? "ErrorFgBrush" : "AccentBrush");
            ProgressEtaText.Text = "用时 " + FormatCompactDuration(result.ElapsedSeconds);
            if (ProgressPercentText != null)
            {
                ProgressPercentText.Text = FormatUtilities.FormatProgressPercent(finalPct, true);
                ProgressPercentText.Visibility = Visibility.Visible;
                ProgressPercentText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            }
            CurrentFileProgressText.Text = result.CircuitBreakerTripped
                ? (result.CircuitBreakerAbortedCount > 0
                    ? string.Format("写入 {0} · 跳过 {1} · 异常 {2}（已熔断未读 {3} 项，请检查读卡器/数据线）",
                        result.SuccessCount, result.SkippedCount, totalErr, result.CircuitBreakerAbortedCount)
                    : string.Format("写入 {0} · 跳过 {1} · 异常 {2}（已触发源卡保护熔断，请检查读卡器/数据线）",
                        result.SuccessCount, result.SkippedCount, totalErr))
                : (!string.IsNullOrEmpty(batchErrorMsg)
                    ? batchErrorMsg
                    : (hasFatalBatchError && totalErr == 0
                        ? "归档未能完成，请检查目标目录权限或磁盘状态并查看日志"
                        : (totalErr > 0
                            ? string.Format("写入 {0} · 跳过 {1} · 异常 {2}", result.SuccessCount, result.SkippedCount, totalErr)
                            : (result.UsedFastNoReadback
                                ? (isCut && result.Succeeded
                                    ? (result.ProtectedKeptCount > 0
                                        ? string.Format("源卡已清理（保留 {0} 个加锁原件）· 高速归档完成", result.ProtectedKeptCount)
                                        : "源卡已清理 · 高速归档完成")
                                    : (result.UsedConcurrentWorkers >= 2
                                        ? string.Format("全部文件高速归档完成 · {0} 卡并发", result.UsedConcurrentWorkers)
                                        : "全部文件高速归档完成（已原子刷盘）"))
                                : (isCut && result.Succeeded
                                    ? (result.ProtectedKeptCount > 0
                                        ? string.Format("源卡已安全清理（保留 {0} 个加锁原件）· 校验全部通过", result.ProtectedKeptCount)
                                        : "源卡已安全清理 · 校验全部通过")
                                    : (result.UsedConcurrentWorkers >= 2
                                        ? string.Format("全部文件 SHA-256 校验通过 · {0} 卡并发完成", result.UsedConcurrentWorkers)
                                        : "全部文件 SHA-256 校验通过"))))));
            CurrentFileProgressText.ToolTip = (result.CircuitBreakerTripped && !string.IsNullOrEmpty(result.CircuitBreakerReason))
                ? result.CircuitBreakerReason
                : (!string.IsNullOrEmpty(batchErrorMsg)
                    ? batchErrorMsg
                    : (!string.IsNullOrEmpty(result.ScheduleSummary) ? result.ScheduleSummary : null));
            ProgressStatsRatioText.Text = "";
            _lastProgressVolumeSummary = "";
            UpdateProgressStripToolTip(CurrentFileProgressText.ToolTip as string);

            bool hasRetryableErrors = _lastFailedItems.Count > 0;
            StyleCompletionBanner(hasAnyFailure);
            if (BannerRetryFailedBtn != null)
            {
                BannerRetryFailedBtn.Visibility = hasRetryableErrors ? Visibility.Visible : Visibility.Collapsed;
                if (hasRetryableErrors)
                    BannerRetryFailedBtn.Content = string.Format("仅重试失败项 ({0})", _lastFailedItems.Count);
                UpdateRetryFailedButtonState();
            }
            if (BannerInspectErrorsBtn != null)
                BannerInspectErrorsBtn.Visibility = hasRetryableErrors ? Visibility.Visible : Visibility.Collapsed;
            if (OnlyErrorsFilterCheck != null)
            {
                OnlyErrorsFilterCheck.Visibility = hasRetryableErrors ? Visibility.Visible : Visibility.Collapsed;
                if (!hasRetryableErrors && OnlyErrorsFilterCheck.IsChecked == true)
                {
                    _isLoadingUi = true;
                    OnlyErrorsFilterCheck.IsChecked = false;
                    _isLoadingUi = false;
                    UpdateInspectorFilterButtonVisual();
                    RebuildInspectorList();
                }
            }

            CompletionActionBanner.Visibility = Visibility.Visible;
            bool historySaveFailed = false;
            string historySaveError = "";
            try
            {
                List<MediaItem> historyScope = selected;
                if (isRetryBatch && result.ErrorCount == 0 && initialSelectedSnapshot.Count > 0)
                {
                    List<MediaItem> fullSelected = new List<MediaItem>();
                    foreach (MediaItem it in initialSelectedSnapshot)
                    {
                        if (it != null && !IsHiddenOtherItem(it) && !it.HasCopyError)
                            fullSelected.Add(it);
                    }
                    if (fullSelected.Count > 0) historyScope = fullSelected;
                }
                if (_activeSources != null && _activeSources.Count >= 2)
                {
                    // Record per-source card fingerprints so each card is independently recognized on future re-insertion
                    Dictionary<string, List<MediaItem>> bySource = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
                    foreach (MediaItem it in historyScope)
                    {
                        if (it == null) continue;
                        string key = IngestSourceEntry.NormalizeSourceKey(string.IsNullOrEmpty(it.SourceRoot) ? _activeSourceDir : it.SourceRoot);
                        List<MediaItem> bucket;
                        if (!bySource.TryGetValue(key, out bucket))
                        {
                            bucket = new List<MediaItem>();
                            bySource[key] = bucket;
                        }
                        bucket.Add(it);
                    }
                    foreach (KeyValuePair<string, List<MediaItem>> kv in bySource)
                    {
                        if (kv.Value.Count == 0) continue;
                        int srcErr = 0;
                        long srcBytes = 0;
                        int srcRawVid = 0;
                        int srcPsCount = 0;
                        List<string> srcPsPaths = new List<string>();
                        foreach (MediaItem it in kv.Value)
                        {
                            srcBytes += it.EffectiveTotalBytes;
                            if (it.HasCopyError) srcErr++;
                            if ((it.Category == MediaCategories.NEV || it.Category == MediaCategories.R3D) && it.Subcategory == "RAW")
                                srcRawVid++;
                            if (it.IsPixelShift && !it.HasCopyError)
                            {
                                srcPsCount++;
                                string relPs = it.GetTargetRelativePath(rules);
                                if (!string.IsNullOrEmpty(relPs))
                                    srcPsPaths.Add(IOPath.Combine(projectDir, relPs));
                            }
                        }
                        int effectiveSrcErr = (hasFatalBatchError && result.ErrorCount >= selected.Count && srcErr == 0)
                            ? kv.Value.Count
                            : ((hasFatalBatchError && result.ErrorCount == 0 && result.SecondaryErrorCount == 0) ? kv.Value.Count : srcErr);
                        int effectiveSrcSuccess = (result.SuccessCount + result.SkippedCount == 0)
                            ? 0
                            : Math.Max(0, kv.Value.Count - effectiveSrcErr);
                        string srcHistErr;
                        if (!IngestHistoryStore.RecordBatchArchive(
                            kv.Value,
                            projectDir,
                            secEnabled ? secondaryDir : "",
                            mode,
                            new TransferHistoryMetadata
                            {
                                SourceDir = kv.Key,
                                SuccessCount = effectiveSrcSuccess,
                                SkippedCount = 0,
                                ProtectedKeptCount = 0,
                                ErrorCount = effectiveSrcErr,
                                SecondaryErrorCount = result.SecondaryErrorCount,
                                BytesProcessed = (result.SuccessCount + result.SkippedCount == 0) ? 0 : srcBytes,
                                ElapsedSeconds = result.ElapsedSeconds,
                                WasAborted = false,
                                IsRetryBatch = isRetryBatch,
                                VideoRawCount = srcRawVid,
                                PixelShiftCount = srcPsCount,
                                PixelShiftTargetDir = NxStudioBridge.ComputePixelShiftArchiveDir(srcPsPaths),
                                PixelShiftSampleFile = NxStudioBridge.ResolvePixelShiftLaunchTarget(srcPsPaths, ""),
                                ReportPath = result.ReportPath ?? "",
                                SecondaryReportPath = result.SecondaryReportPath ?? ""
                            },
                            out srcHistErr))
                        {
                            historySaveFailed = true;
                            if (string.IsNullOrEmpty(historySaveError))
                                historySaveError = srcHistErr;
                        }
                    }
                }
                else
                {
                    if (!IngestHistoryStore.RecordBatchArchive(
                        historyScope,
                        projectDir,
                        secEnabled ? secondaryDir : "",
                        mode,
                        new TransferHistoryMetadata
                        {
                            SourceDir = _activeSourceDir ?? "",
                            SuccessCount = result.SuccessCount,
                            SkippedCount = result.SkippedCount,
                            ProtectedKeptCount = result.ProtectedKeptCount,
                            ErrorCount = (hasFatalBatchError && result.ErrorCount == 0 && result.SecondaryErrorCount == 0)
                                ? selected.Count
                                : result.ErrorCount,
                            SecondaryErrorCount = result.SecondaryErrorCount,
                            BytesProcessed = effectiveBytes,
                            ElapsedSeconds = result.ElapsedSeconds,
                            WasAborted = false,
                            IsRetryBatch = isRetryBatch,
                            VideoRawCount = _lastCopiedVideoRawPaths != null ? _lastCopiedVideoRawPaths.Count : 0,
                            PixelShiftCount = _lastCopiedPixelShiftPaths != null ? _lastCopiedPixelShiftPaths.Count : 0,
                            PixelShiftTargetDir = NxStudioBridge.ComputePixelShiftArchiveDir(_lastCopiedPixelShiftPaths),
                            PixelShiftSampleFile = NxStudioBridge.ResolvePixelShiftLaunchTarget(_lastCopiedPixelShiftPaths, ""),
                            ReportPath = result.ReportPath ?? "",
                            SecondaryReportPath = result.SecondaryReportPath ?? ""
                        },
                        out historySaveError))
                    {
                        historySaveFailed = true;
                    }
                }
            }
            catch (Exception histEx)
            {
                historySaveFailed = true;
                historySaveError = histEx.Message ?? "写入传输历史记录失败";
            }
            if (historySaveFailed)
            {
                AppendLog("[历史记录警告] 归档已完成，但本地传输历史保存失败（后续插卡防重拷识别可能失效）：" + historySaveError);
            }
            if (!hasAnyFailure && !result.WasAborted && (result.SuccessCount + result.SkippedCount) > 0)
            {
                List<MediaItem> snapItems = (isRetryBatch && initialSelectedSnapshot.Count > 0)
                    ? initialSelectedSnapshot
                    : selected;
                _lastSessionArchiveSnapshot = IngestHistoryStore.BuildSessionArchiveSnapshot(
                    snapItems,
                    projectDir,
                    secEnabled ? secondaryDir : "",
                    DateTime.UtcNow,
                    mode,
                    verifyMode,
                    BuildActiveSourcePathsKey(),
                    _lastSessionArchiveSnapshot);
            }

            RecordSessionCardArchiveStatuses(selected, result, isCut, secEnabled, projectDir);
            ClearTargetVerifyStateAndBanner(true);
            UpdateTargetPreviews();
            string lockedKeptTag = result.ProtectedKeptCount > 0
                ? string.Format(" · 保留加锁 {0}", result.ProtectedKeptCount)
                : "";
            bool anyMetaWriteFailed = result.ManifestWriteFailed || result.SecondaryManifestWriteFailed || historySaveFailed;
            List<string> metaFailParts = new List<string>();
            if (result.ManifestWriteFailed) metaFailParts.Add("主盘清单");
            if (result.SecondaryManifestWriteFailed) metaFailParts.Add("副盘清单");
            if (historySaveFailed) metaFailParts.Add("本地历史记录");
            string metaFailSummary = metaFailParts.Count > 0 ? string.Join("、", metaFailParts.ToArray()) : "";
            string metaWarnSuffix = anyMetaWriteFailed
                ? string.Format(" · ⚠ {0}写入失败", metaFailSummary)
                : "";

            if (!hasAnyFailure && anyMetaWriteFailed)
            {
                StatusDot.Fill = TryFindResource("WarnFgBrush") as Brush ?? Brushes.Gold;
                ShowInlineToast(
                    string.Format("文件已归档成功，但{0}写入失败（请检查磁盘空间/权限与日志）。", metaFailSummary),
                    "warn");
            }
            else if (hasFatalBatchError && !string.IsNullOrEmpty(batchErrorMsg))
            {
                ShowInlineToast(batchErrorMsg, "warn");
            }

            string avgSpeedBannerTag = avgSpeedBps > 1.0
                ? (" · " + FormatUtilities.FormatAverageSpeedLabel(avgSpeedBps))
                : "";

            if (result.CircuitBreakerTripped)
            {
                CompletionBannerText.Text = result.CircuitBreakerAbortedCount > 0
                    ? string.Format("{0}源卡硬件异常已自动熔断：写入 {1} · 跳过 {2}{3} · 异常 {4}（熔断未读 {5}）{6}{7} · 请重插读卡器/检查线缆后重试",
                        isRetryBatch ? "[重试] " : "",
                        result.SuccessCount, result.SkippedCount, lockedKeptTag, totalErr, result.CircuitBreakerAbortedCount, avgSpeedBannerTag, metaWarnSuffix)
                    : string.Format("{0}源卡硬件异常已自动熔断：写入 {1} · 跳过 {2}{3} · 异常 {4}{5}{6} · 请重插读卡器/检查线缆后重试",
                        isRetryBatch ? "[重试] " : "",
                        result.SuccessCount, result.SkippedCount, lockedKeptTag, totalErr, avgSpeedBannerTag, metaWarnSuffix);
                CompletionBannerText.ToolTip = result.CircuitBreakerReason;
            }
            else if (hasFatalBatchError && (result.SuccessCount + result.SkippedCount) == 0)
            {
                string failReason = !string.IsNullOrEmpty(batchErrorMsg)
                    ? batchErrorMsg
                    : "未能写入目标目录，请检查磁盘权限与日志";
                if (secEnabled)
                {
                    CompletionBannerText.Text = string.Format("{0}双盘归档失败（主异常 {1} · 副异常 {2}）：{3}",
                        isRetryBatch ? "[重试] " : "",
                        result.ErrorCount, result.SecondaryErrorCount, failReason);
                }
                else
                {
                    int displayErr = totalErr > 0 ? totalErr : selected.Count;
                    CompletionBannerText.Text = string.Format("{0}归档失败（异常 {1}）：{2}",
                        isRetryBatch ? "[重试] " : "",
                        displayErr, failReason);
                }
                CompletionBannerText.ToolTip = failReason;
            }
            else if (secEnabled)
            {
                string errSuffix = !string.IsNullOrEmpty(batchErrorMsg) ? (" · " + batchErrorMsg) : "";
                CompletionBannerText.Text = string.Format("{0}双盘归档完成：写入 {1} · 跳过 {2}{3} · 主异常 {4} · 副异常 {5} · 耗时 {6:0.0}s{7}{8}{9}",
                    isRetryBatch ? "[重试] " : "",
                    result.SuccessCount, result.SkippedCount, lockedKeptTag, result.ErrorCount, result.SecondaryErrorCount, result.ElapsedSeconds, avgSpeedBannerTag, metaWarnSuffix, errSuffix);
                CompletionBannerText.ToolTip = anyMetaWriteFailed
                    ? BuildMetadataWriteFailureTooltip(result, historySaveFailed, historySaveError)
                    : (!string.IsNullOrEmpty(batchErrorMsg) ? batchErrorMsg : CompletionBannerText.Text);
            }
            else
            {
                string errSuffix = !string.IsNullOrEmpty(batchErrorMsg) ? (" · " + batchErrorMsg) : "";
                CompletionBannerText.Text = string.Format("{0}归档校验完成：写入 {1} · 跳过 {2}{3} · 异常 {4} · 耗时 {5:0.0}s{6}{7}{8}",
                    isRetryBatch ? "[重试] " : "",
                    result.SuccessCount, result.SkippedCount, lockedKeptTag, result.ErrorCount, result.ElapsedSeconds, avgSpeedBannerTag, metaWarnSuffix, errSuffix);
                CompletionBannerText.ToolTip = anyMetaWriteFailed
                    ? BuildMetadataWriteFailureTooltip(result, historySaveFailed, historySaveError)
                    : (!string.IsNullOrEmpty(batchErrorMsg) ? batchErrorMsg : CompletionBannerText.Text);
            }

            ViewManifestBtn.IsEnabled = !string.IsNullOrEmpty(_lastReportPath) && File.Exists(_lastReportPath);
            StringBuilder reportTip = new StringBuilder();
            if (!string.IsNullOrEmpty(result.ReportPath)) reportTip.Append("主校验清单: ").Append(result.ReportPath);
            else if (result.ManifestWriteFailed) reportTip.Append("⚠ 主盘校验清单写入失败: ").Append(result.ManifestWriteError ?? "未知原因");
            if (!string.IsNullOrEmpty(result.SecondaryReportPath)) reportTip.Append("\n副盘清单: ").Append(result.SecondaryReportPath);
            else if (result.SecondaryManifestWriteFailed) reportTip.Append("\n⚠ 副盘校验清单写入失败: ").Append(result.SecondaryManifestWriteError ?? "未知原因");
            if (!string.IsNullOrEmpty(result.MhlReportPath)) reportTip.Append("\nASC MHL: ").Append(result.MhlReportPath);
            if (!string.IsNullOrEmpty(result.CsvReportPath)) reportTip.Append("\nCSV 清单: ").Append(result.CsvReportPath);
            ViewManifestBtn.ToolTip = reportTip.Length > 0 ? reportTip.ToString() : "查看 SHA-256 校验清单";

            bool hasNxStudio = !string.IsNullOrEmpty(NxStudioBridge.ResolveConfiguredExePath(_settings != null ? _settings.NxStudioExePath : ""));
            if (BannerNxStudioBtn != null)
            {
                BannerNxStudioBtn.Visibility = (hasNxStudio && _lastCopiedPixelShiftPaths.Count > 0)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                if (BannerNxStudioLabel != null)
                    BannerNxStudioLabel.Text = string.Format("在 NX Studio 中打开 ({0})", _lastCopiedPixelShiftPaths.Count);
            }

            bool hasTranscoder = EnableTranscoderLinkageUi
                && !string.IsNullOrEmpty(TranscoderBridge.ResolveTranscoderExePath(_settings.TranscoderExePath));
            BannerTranscodeBtn.Visibility = (hasTranscoder && _lastCopiedVideoRawPaths.Count > 0)
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (BannerTranscodeLabel != null)
                BannerTranscodeLabel.Text = string.Format("ProRes 转码 ({0})", _lastCopiedVideoRawPaths.Count);

            List<string> activeEjectPaths = GetActiveRemovableDrivePaths();
            bool canBannerEject = !hasAnyFailure && activeEjectPaths.Count > 0;
            if (BannerEjectSourceBtn != null)
            {
                BannerEjectSourceBtn.Visibility = canBannerEject ? Visibility.Visible : Visibility.Collapsed;
                BannerEjectSourceBtn.IsEnabled = canBannerEject && !_isEjecting;
                if (canBannerEject && BannerEjectSourceLabel != null)
                {
                    if (activeEjectPaths.Count >= 2)
                    {
                        BannerEjectSourceLabel.Text = string.Format("弹出全部源卡 ({0})", activeEjectPaths.Count);
                    }
                    else
                    {
                        string ejectLetter = (activeEjectPaths[0] ?? "").Length >= 2
                            ? activeEjectPaths[0].Substring(0, 2).ToUpperInvariant()
                            : "";
                        BannerEjectSourceLabel.Text = string.IsNullOrEmpty(ejectLetter)
                            ? "弹出源卡"
                            : string.Format("弹出源卡 ({0})", ejectLetter);
                    }
                }
            }

            PlayCompletionNotificationSound(hasAnyFailure);

            if (isCut && !result.Succeeded && secEnabled && result.ErrorCount == 0 && result.SecondaryErrorCount > 0)
            {
                AppendLog("[安全保护] 由于副盘镜像写入存在异常，安全剪切已自动中止删卡并完整保留所有源卡文件。");
            }
            if (isCut && result.Succeeded && (!secEnabled || result.SecondaryErrorCount == 0))
            {
                AppendLog(result.ProtectedKeptCount > 0
                    ? string.Format("安全剪切已完成且 100% 通过 SHA-256 核验（已保留 {0} 个机内加锁原件），正在重新扫描源卡状态...", result.ProtectedKeptCount)
                    : "安全剪切已完成且 100% 通过 SHA-256 核验，正在重新扫描源卡状态...");
                SetActiveSourcesAndScan(GetActiveSourcePaths(), true);
            }

            if (_openHistoryWindow != null && !_isClosingApp)
                _openHistoryWindow.RefreshHistory();
            if (!_isClosingApp)
                RefreshHistoryButtonTooltip();

            if (!IsVisible && _trayIcon != null)
            {
                try
                {
                    if (hasAnyFailure)
                    {
                        string failTip = !string.IsNullOrEmpty(batchErrorMsg)
                            ? batchErrorMsg
                            : string.Format("归档存在 {0} 项异常（成功 {1}，跳过 {2}），请打开主窗口查看日志。",
                                totalErr > 0 ? totalErr : selected.Count, result.SuccessCount, result.SkippedCount);
                        _trayIcon.ShowBalloonTip(5000, "Pudding 归档失败或存在异常", failTip,
                            System.Windows.Forms.ToolTipIcon.Warning);
                    }
                    else
                    {
                        _trayIcon.ShowBalloonTip(4000, "Pudding 归档校验完成",
                            string.Format("完成 {0} 个文件（跳过 {1} 个），耗时 {2:0.0} 秒。",
                                result.SuccessCount, result.SkippedCount, result.ElapsedSeconds),
                            System.Windows.Forms.ToolTipIcon.Info);
                    }
                }
                catch { }
            }

            // Trigger optional automatic handoff to NX Transcode only when detected
            if (_settings.AutoLaunchTranscoder && hasTranscoder && _lastCopiedVideoRawPaths.Count > 0 && result.ErrorCount == 0)
            {
                string proResOut = TranscoderBridge.ResolveDefaultProResOutputDir(projectDir, _settings.CustomTranscodeOutDir);
                string err;
                if (TranscoderBridge.SendToTranscoder(_settings.TranscoderExePath, _lastCopiedVideoRawPaths, proResOut, _settings.AutoStartTranscode, out err))
                {
                    AppendLog(string.Format("[转码联动] 已将 {0} 个视频 RAW 推送至 NX Transcode -> 输出至 {1}",
                        _lastCopiedVideoRawPaths.Count, proResOut));
                }
                else
                {
                    AppendLog("[转码联动] 推送失败: " + err);
                    ShowInlineToast("转码联动失败：" + err, "warn");
                }
            }
            }
            finally
            {
                _isStartingIngest = false;
                if (!_isCopying)
                    SetIngestConfigurationLocked(false);
                UpdateStartIngestAvailability();
                if (_pendingCloseAfterCopy && !_isClosingApp)
                {
                    _pendingCloseAfterCopy = false;
                    _isExplicitExit = true;
                    System.Windows.Threading.DispatcherOperation unusedOp = Dispatcher.BeginInvoke(new Action(delegate { Close(); }));
                }
                else if (pendingSelectMissingAfterExit && !_isClosingApp)
                {
                    System.Windows.Threading.DispatcherOperation selOp = Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (!_isClosingApp && !_isCopying && !_isScanning && !_isVerifyingTarget)
                            SelectMissingItemsAfterVerify(true);
                    }));
                    if (selOp == null) { }
                }
                else if (!string.IsNullOrEmpty(pendingVerifyDirAfterExit) && !_isClosingApp)
                {
                    string dirToVerify = pendingVerifyDirAfterExit;
                    TargetVerifyMode modeToVerify = pendingVerifyModeAfterExit;
                    System.Windows.Threading.DispatcherOperation verifyOp = Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (!_isClosingApp && !_isCopying && !_isScanning && !_isVerifyingTarget)
                            StartTargetVerificationAsync(dirToVerify, modeToVerify, false, false);
                    }));
                    if (verifyOp == null) { }
                }
            }
        }

        private void StartProgressUiTimer()
        {
            if (_progressUiTimer == null)
            {
                _progressUiTimer = new System.Windows.Threading.DispatcherTimer();
                _progressUiTimer.Interval = TimeSpan.FromMilliseconds(100);
                _progressUiTimer.Tick += delegate { FlushPendingProgressSnapshot(); };
            }
            _progressUiTimer.Start();
        }

        private void StopProgressUiTimer()
        {
            if (_progressUiTimer != null)
                _progressUiTimer.Stop();
        }

        private void FlushPendingProgressSnapshot()
        {
            if (!_isCopying) return;
            CopyProgressSnapshot snap;
            lock (_progressSnapLock)
            {
                snap = _pendingProgressSnap;
                _pendingProgressSnap = null;
            }
            if (snap != null)
                ApplyProgressSnapshot(snap);
        }

        private string _lastProgressVolumeSummary = "";

        private void UpdateFooterMetricsSeparators()
        {
            bool hasCount = ProgressStatsRatioText != null && !string.IsNullOrWhiteSpace(ProgressStatsRatioText.Text);
            bool hasEta = ProgressEtaText != null && !string.IsNullOrWhiteSpace(ProgressEtaText.Text);
            if (ProgressCountSeparator != null)
                ProgressCountSeparator.Visibility = hasCount ? Visibility.Visible : Visibility.Collapsed;
            if (ProgressStatsRatioText != null)
                ProgressStatsRatioText.Visibility = hasCount ? Visibility.Visible : Visibility.Collapsed;
            if (ProgressEtaSeparator != null)
                ProgressEtaSeparator.Visibility = hasEta ? Visibility.Visible : Visibility.Collapsed;
            if (ProgressEtaText != null)
                ProgressEtaText.Visibility = hasEta ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateCurrentFileInlineVisibility()
        {
            if (CurrentFileInlinePanel == null) return;
            bool hasText = CurrentFileProgressText != null && !string.IsNullOrWhiteSpace(CurrentFileProgressText.Text);
            bool show = _isCopying && hasText &&
                        (CompletionActionBanner == null || CompletionActionBanner.Visibility != Visibility.Visible);
            CurrentFileInlinePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateProgressStripToolTip(string explicitDetail = null)
        {
            if (ProgressStripContainer == null) return;
            StringBuilder sb = new StringBuilder();
            string headline = ProgressHeadlineText != null ? (ProgressHeadlineText.Text ?? "").Trim() : "";
            string countText = ProgressStatsRatioText != null ? (ProgressStatsRatioText.Text ?? "").Trim() : "";
            if (!string.IsNullOrEmpty(headline))
                sb.Append(!string.IsNullOrEmpty(countText) ? (headline + " · " + countText) : headline);

            string detail = !string.IsNullOrEmpty(explicitDetail)
                ? explicitDetail.Trim()
                : (CurrentFileProgressText != null ? (CurrentFileProgressText.Text ?? "").Trim() : "");
            if (!string.IsNullOrEmpty(detail) && !string.Equals(detail, headline, StringComparison.Ordinal))
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(detail);
            }

            if (!string.IsNullOrEmpty(_lastProgressVolumeSummary))
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append("进度体积：").Append(_lastProgressVolumeSummary);
            }

            string text = sb.ToString().Trim();
            string tip = string.IsNullOrEmpty(text) ? null : text;
            ProgressStripContainer.ToolTip = tip;
            if (FooterHeroMetricsGrid != null) FooterHeroMetricsGrid.ToolTip = tip;
        }

        private void ResetProgressStripToIdle()
        {
            if (OverallProgressBar != null) OverallProgressBar.Value = 0;
            if (StatusDot != null) StatusDot.SetResourceReference(Ellipse.FillProperty, "SuccessFgBrush");
            if (ProgressHeadlineText != null) ProgressHeadlineText.Text = "空闲就绪";
            if (ProgressMetricsPanel != null) ProgressMetricsPanel.Visibility = Visibility.Collapsed;
            if (CurrentFileInlinePanel != null) CurrentFileInlinePanel.Visibility = Visibility.Collapsed;
            if (ProgressSpeedText != null)
            {
                ProgressSpeedText.Text = "-- MB/s";
                ProgressSpeedText.ToolTip = null;
                ProgressSpeedText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            }
            if (ProgressEtaText != null) ProgressEtaText.Text = "剩余 --";
            if (ProgressPercentText != null)
            {
                ProgressPercentText.Text = "0%";
                ProgressPercentText.Visibility = Visibility.Visible;
                ProgressPercentText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            }
            if (CurrentFileProgressText != null)
            {
                CurrentFileProgressText.Text = "等待开始归档";
                CurrentFileProgressText.ToolTip = null;
            }
            if (ProgressStatsRatioText != null) ProgressStatsRatioText.Text = "";
            _lastProgressVolumeSummary = "";
            UpdateProgressStripToolTip();
        }

        private static string FormatSpeedBytesPerSec(double bytesPerSec)
        {
            if (double.IsNaN(bytesPerSec) || double.IsInfinity(bytesPerSec) || bytesPerSec <= 1.0)
                return "-- MB/s";
            double mbps = bytesPerSec / (1024.0 * 1024.0);
            if (mbps >= 1000.0)
                return string.Format("{0:0.00} GB/s", mbps / 1024.0);
            return string.Format("{0:0.0} MB/s", mbps);
        }

        private static string FormatCompactCardSpeed(double bytesPerSec)
        {
            if (double.IsNaN(bytesPerSec) || double.IsInfinity(bytesPerSec) || bytesPerSec <= 1.0)
                return "";
            double mbps = bytesPerSec / (1024.0 * 1024.0);
            if (mbps >= 1000.0)
                return string.Format("{0:0.00} GB/s", mbps / 1024.0);
            if (mbps >= 100.0)
                return string.Format("{0:0} MB/s", mbps);
            return string.Format("{0:0.0} MB/s", mbps);
        }

        private static string BuildMultiCardSublineText(IList<SourceCardProgress> cards)
        {
            if (cards == null || cards.Count == 0)
                return "多卡并发处理中...";

            List<string> parts = new List<string>(cards.Count);
            for (int i = 0; i < cards.Count; i++)
            {
                SourceCardProgress c = cards[i];
                if (c == null) continue;
                string label = string.IsNullOrWhiteSpace(c.SourceLabel) ? ("卡" + (i + 1)) : c.SourceLabel.Trim();
                if (label.Length > 18)
                    label = label.Substring(0, 17) + "…";

                if (string.Equals(c.State, "done", StringComparison.Ordinal))
                {
                    parts.Add(string.Format("{0} ✓", label));
                }
                else if (string.Equals(c.State, "error", StringComparison.Ordinal))
                {
                    parts.Add(string.Format("{0} 异常", label));
                }
                else if (string.Equals(c.State, "queued", StringComparison.Ordinal))
                {
                    parts.Add(string.Format("{0} 排队", label));
                }
                else
                {
                    int pct = (int)Math.Round(c.Percent);
                    if (pct < 0) pct = 0;
                    if (pct > 100) pct = 100;
                    string spd = FormatCompactCardSpeed(c.SpeedBytesPerSec);
                    if (!string.IsNullOrEmpty(spd))
                        parts.Add(string.Format("{0} {1}% ({2})", label, pct, spd));
                    else
                        parts.Add(string.Format("{0} {1}%", label, pct));
                }
            }
            return parts.Count > 0 ? string.Join(" · ", parts.ToArray()) : "多卡并发处理中...";
        }

        private static string BuildMultiCardProgressToolTip(CopyProgressSnapshot snap)
        {
            if (snap == null) return null;
            StringBuilder sb = new StringBuilder();
            if (!string.IsNullOrEmpty(snap.ScheduleSummary))
                sb.AppendLine(snap.ScheduleSummary);
            else
                sb.AppendLine(string.Format("多卡并发归档（{0} 路）", Math.Max(2, snap.PlannedWorkerCount)));

            if (snap.SourceProgressList != null && snap.SourceProgressList.Count > 0)
            {
                for (int i = 0; i < snap.SourceProgressList.Count; i++)
                {
                    SourceCardProgress c = snap.SourceProgressList[i];
                    if (c == null) continue;
                    string label = string.IsNullOrWhiteSpace(c.SourceLabel) ? ("源卡 " + (i + 1)) : c.SourceLabel.Trim();
                    string st = c.State == "done" ? "已完成"
                        : (c.State == "error" ? "已完成(有异常)"
                        : (c.State == "queued" ? "排队等待" : "读取校验中"));
                    string spd = c.State == "running" && c.SpeedBytesPerSec > 1.0
                        ? (" · " + FormatSpeedBytesPerSec(c.SpeedBytesPerSec))
                        : "";
                    string curFile = c.State == "running" && !string.IsNullOrEmpty(c.CurrentFileName)
                        ? (" · " + c.CurrentFileName)
                        : "";
                    sb.AppendFormat("• {0}：[{1}] {2}/{3} 项 ({4:0}% · {5}/{6}){7}{8}\n",
                        label, st, c.DoneFiles, c.TotalFiles, c.Percent,
                        FormatUtilities.FormatBytes(c.DoneBytes),
                        FormatUtilities.FormatBytes(c.TotalBytes),
                        spd, curFile);
                }
            }
            return sb.ToString().TrimEnd();
        }

        private static string FormatCompactDuration(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
                return "--";
            int total = (int)Math.Round(seconds);
            if (total < 60) return string.Format("{0}s", total);
            if (total < 3600) return string.Format("{0}m{1:00}s", total / 60, total % 60);
            return string.Format("{0}h{1:00}m", total / 3600, (total % 3600) / 60);
        }

        private void ApplyProgressSnapshot(CopyProgressSnapshot snap)
        {
            if (snap == null) return;
            if (!_isCopying && string.Equals(snap.State, "running", StringComparison.Ordinal))
                return;

            DateTime now = DateTime.UtcNow;
            string rawPhase = snap.CurrentPhase ?? "copy";
            string fileName = snap.CurrentFileName ?? "";
            if (!string.Equals(rawPhase, _lastRawPhase, StringComparison.Ordinal) ||
                !string.Equals(fileName, _lastPhaseFileName, StringComparison.Ordinal))
            {
                _lastRawPhase = rawPhase;
                _lastPhaseFileName = fileName;
                _phaseEnteredUtc = now;
            }

            bool isConcurrentMulti = snap.IsMultiCardConcurrent;
            int activeWorkers = snap.ActiveWorkerCount > 0 ? snap.ActiveWorkerCount : snap.PlannedWorkerCount;
            if (activeWorkers < 1) activeWorkers = 1;

            // Stabilize headline so rapid small-file copy/verify transitions do not strobe
            string headlinePrefix;
            string displayRatePhase = "copy";
            double phaseHoldMs = (now - _phaseEnteredUtc).TotalMilliseconds;
            if (isConcurrentMulti)
            {
                headlinePrefix = _isActiveDualDiskCopy
                    ? string.Format("双盘并发归档 ({0}卡)", activeWorkers)
                    : string.Format("多卡并发归档 ({0}卡)", activeWorkers);
            }
            else
            {
                headlinePrefix = _isActiveDualDiskCopy ? "双盘归档校验" : "归档校验中";
                if (string.Equals(rawPhase, "dedup", StringComparison.Ordinal) && phaseHoldMs >= 300.0)
                {
                    headlinePrefix = "增量比对中";
                    displayRatePhase = "dedup";
                }
                else if (string.Equals(rawPhase, "verify", StringComparison.Ordinal) && phaseHoldMs >= 450.0)
                {
                    headlinePrefix = _isActiveDualDiskCopy ? "双盘校验 SHA-256" : "校验 SHA-256";
                    displayRatePhase = "verify";
                }
            }

            ProgressHeadlineText.Text = headlinePrefix;

            double overallPct = snap.TotalBytes > 0 ? Math.Min(100.0, 100.0 * snap.BytesCopied / snap.TotalBytes) : 100.0;
            OverallProgressBar.Value = overallPct;
            if (ProgressSpeedText != null)
                ProgressSpeedText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            if (ProgressPercentText != null)
            {
                ProgressPercentText.Text = FormatUtilities.FormatProgressPercent(overallPct, !_isCopying);
                ProgressPercentText.Visibility = Visibility.Visible;
                ProgressPercentText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            }

            // Use real 1.5s sliding-window rate matching the visible phase; avoid flickering
            // to brief small-file verify bursts while headline stays in copy phase.
            double rawSpeedBps = snap.SpeedBytesPerSec;
            if (!isConcurrentMulti &&
                string.Equals(displayRatePhase, "copy", StringComparison.Ordinal) &&
                string.Equals(rawPhase, "verify", StringComparison.Ordinal) &&
                snap.CopySpeedBytesPerSec > 0)
            {
                rawSpeedBps = snap.CopySpeedBytesPerSec;
            }

            if (rawSpeedBps > 0)
            {
                if (_smoothedSpeedBps <= 1.0 || !string.Equals(displayRatePhase, _lastDisplayedRatePhase, StringComparison.Ordinal))
                {
                    _smoothedSpeedBps = rawSpeedBps;
                    _lastDisplayedRatePhase = displayRatePhase;
                }
                else
                {
                    // Light EMA (75% live window + 25% previous) keeps numbers jitter-free yet responsive within ~0.3s
                    _smoothedSpeedBps = _smoothedSpeedBps * 0.25 + rawSpeedBps * 0.75;
                }
            }

            if (snap.EtaSeconds >= 0.0 && !double.IsNaN(snap.EtaSeconds) && !double.IsInfinity(snap.EtaSeconds))
            {
                _smoothedEtaSec = _smoothedEtaSec < 0.0
                    ? snap.EtaSeconds
                    : (_smoothedEtaSec * 0.35 + snap.EtaSeconds * 0.65);
            }

            if ((now - _lastRateDisplayUtc).TotalMilliseconds >= 200.0)
            {
                _lastRateDisplayUtc = now;
                ProgressSpeedText.Text = FormatSpeedBytesPerSec(_smoothedSpeedBps);
                double etaSec = _smoothedEtaSec >= 0.0
                    ? _smoothedEtaSec
                    : (_smoothedSpeedBps > 1024.0
                        ? Math.Max(0.0, (snap.TotalBytes - snap.BytesCopied) / _smoothedSpeedBps)
                        : snap.EtaSeconds);
                ProgressEtaText.Text = "剩余 " + FormatCompactDuration(etaSec);
            }

            if (isConcurrentMulti && snap.SourceProgressList != null && snap.SourceProgressList.Count > 0)
            {
                CurrentFileProgressText.Text = BuildMultiCardSublineText(snap.SourceProgressList);
                string multiTip = BuildMultiCardProgressToolTip(snap);
                CurrentFileProgressText.ToolTip = multiTip;
                ProgressSpeedText.ToolTip = null;
            }
            else
            {
                CurrentFileProgressText.Text = string.IsNullOrEmpty(fileName) ? "处理中..." : fileName;
                CurrentFileProgressText.ToolTip = string.IsNullOrEmpty(fileName)
                    ? null
                    : string.Format("{0} ({1:0}%)", fileName, snap.CurrentFilePercent);
                ProgressSpeedText.ToolTip = null;
            }
            ProgressStatsRatioText.Text = string.Format("{0}/{1}", snap.CurrentIndex, snap.TotalFiles);
            _lastProgressVolumeSummary = string.Format("{0} / {1}",
                FormatUtilities.FormatBytes(snap.BytesCopied),
                FormatUtilities.FormatBytes(snap.TotalBytes));
            UpdateFooterMetricsSeparators();
            UpdateCurrentFileInlineVisibility();
            UpdateProgressStripToolTip(CurrentFileProgressText.ToolTip as string);

            if (_isCopying)
            {
                UpdateTaskbarProgress(
                    overallPct > 0.01 ? System.Windows.Shell.TaskbarItemProgressState.Normal : System.Windows.Shell.TaskbarItemProgressState.Indeterminate,
                    overallPct / 100.0);
                if (_copyCts != null && _copyCts.IsCancellationRequested)
                {
                    SetDynamicWindowTitle(BaseWindowTitle + " · 正在中止...");
                }
                else
                {
                    string titlePhase;
                    if (isConcurrentMulti)
                    {
                        titlePhase = string.Format("{0}卡并发", activeWorkers);
                    }
                    else
                    {
                        titlePhase = _isActiveDualDiskCopy ? "双盘归档中" : "归档中";
                        if (string.Equals(rawPhase, "dedup", StringComparison.Ordinal) && phaseHoldMs >= 300.0)
                            titlePhase = "比对中";
                        else if (string.Equals(rawPhase, "verify", StringComparison.Ordinal) && phaseHoldMs >= 450.0)
                            titlePhase = "校验中";
                    }
                    int pctInt = (int)Math.Round(overallPct);
                    if (pctInt < 0) pctInt = 0;
                    if (pctInt > 100) pctInt = 100;
                    SetDynamicWindowTitle(string.Format("{0} · {1}% ({2} · {3}/{4})",
                        BaseWindowTitle, pctInt, titlePhase, snap.CurrentIndex, snap.TotalFiles));
                }
            }

            if ((now - _lastTrayUpdateUtc).TotalMilliseconds > 800)
            {
                _lastTrayUpdateUtc = now;
                UpdateTrayStatus(string.Format("归档中 {0:0}% ({1}/{2})", overallPct, snap.CurrentIndex, snap.TotalFiles));
            }
        }

        private const string BaseWindowTitle = "Pudding";

        private void SetDynamicWindowTitle(string title)
        {
            string target = string.IsNullOrEmpty(title) ? BaseWindowTitle : title;
            if (!string.Equals(Title, target, StringComparison.Ordinal))
                Title = target;
        }

        private System.Windows.Shell.TaskbarItemProgressState _taskbarProgressState = System.Windows.Shell.TaskbarItemProgressState.None;
        private double _taskbarProgressValue;

        private void UpdateTaskbarProgress(System.Windows.Shell.TaskbarItemProgressState state, double fraction)
        {
            double clamped = fraction;
            if (double.IsNaN(clamped) || double.IsInfinity(clamped) || clamped < 0.0) clamped = 0.0;
            if (clamped > 1.0) clamped = 1.0;

            _taskbarProgressState = state;
            _taskbarProgressValue = clamped;

            uint flag = Win11Backdrop.TBPF_NOPROGRESS;
            if (state == System.Windows.Shell.TaskbarItemProgressState.Indeterminate) flag = Win11Backdrop.TBPF_INDETERMINATE;
            else if (state == System.Windows.Shell.TaskbarItemProgressState.Normal) flag = Win11Backdrop.TBPF_NORMAL;
            else if (state == System.Windows.Shell.TaskbarItemProgressState.Error) flag = Win11Backdrop.TBPF_ERROR;
            else if (state == System.Windows.Shell.TaskbarItemProgressState.Paused) flag = Win11Backdrop.TBPF_PAUSED;

            Win11Backdrop.SetTaskbarProgress(this, flag, clamped);
        }

        private void SetIngestConfigurationLocked(bool locked)
        {
            UpdateStartIngestAvailability();
            if (SourcePathSplitBorder != null) SourcePathSplitBorder.IsEnabled = !locked;
            if (SourcePathBox != null) SourcePathBox.IsEnabled = !locked;
            if (SourcePickerBtn != null) SourcePickerBtn.IsEnabled = !locked;
            if (locked && SourcePickerPopup != null) SourcePickerPopup.IsOpen = false;
            if (ActiveSourcesChipsWrap != null) ActiveSourcesChipsWrap.IsEnabled = !locked;
            if (BrowseSourceSplitBorder != null) BrowseSourceSplitBorder.IsEnabled = !locked;
            if (BrowseSourceBtn != null) BrowseSourceBtn.IsEnabled = !locked;
            if (AddSourceFolderBtn != null) AddSourceFolderBtn.IsEnabled = !locked;
            if (ClearSourceBtn != null) ClearSourceBtn.IsEnabled = !locked;
            UpdateRescanButtonState();
            if (TargetModeByDateRadio != null) TargetModeByDateRadio.IsEnabled = !locked;
            if (TargetModeDirectRadio != null) TargetModeDirectRadio.IsEnabled = !locked;
            if (locked && RecentDirsPopup != null) RecentDirsPopup.IsOpen = false;
            if (TargetRootSplitBorder != null) TargetRootSplitBorder.IsEnabled = !locked;
            TargetRootBox.IsEnabled = !locked;
            if (RecentTargetDirsBtn != null) RecentTargetDirsBtn.IsEnabled = !locked;
            BrowseTargetBtn.IsEnabled = !locked;
            if (EnableSecondaryBackupCheck != null) EnableSecondaryBackupCheck.IsEnabled = !locked;
            if (SecondaryRootSplitBorder != null) SecondaryRootSplitBorder.IsEnabled = !locked;
            if (SecondaryRootBox != null) SecondaryRootBox.IsEnabled = !locked;
            if (RecentSecondaryDirsBtn != null) RecentSecondaryDirsBtn.IsEnabled = !locked;
            if (BrowseSecondaryBtn != null) BrowseSecondaryBtn.IsEnabled = !locked;
            if (ShootDatePicker != null) ShootDatePicker.IsEnabled = !locked;
            if (LocationBox != null) LocationBox.IsEnabled = !locked;
            if (DateStyleBtn != null) DateStyleBtn.IsEnabled = !locked;
            if (locked && DateStylePopup != null) DateStylePopup.IsOpen = false;
            if (SplitByShootDateToggle != null) SplitByShootDateToggle.IsEnabled = !locked;
            if (SplitByCameraModelToggle != null) SplitByCameraModelToggle.IsEnabled = !locked;
            if (MultiSplitNoneRadio != null) MultiSplitNoneRadio.IsEnabled = !locked;
            if (MultiSplitCameraRadio != null) MultiSplitCameraRadio.IsEnabled = !locked;
            if (MultiSplitCardRadio != null) MultiSplitCardRadio.IsEnabled = !locked;
            if (MultiCardIoAutoRadio != null) MultiCardIoAutoRadio.IsEnabled = !locked;
            if (MultiCardIoParallelRadio != null) MultiCardIoParallelRadio.IsEnabled = !locked;
            if (MultiCardIoSequentialRadio != null) MultiCardIoSequentialRadio.IsEnabled = !locked;
            if (VerifyTargetNowBtn != null) VerifyTargetNowBtn.IsEnabled = !locked && !_isScanning && !_isVerifyingTarget && !HasUncommittedSourcePathEdit() && _allItems != null && _allItems.Count > 0;
            if (VerifyReverifySelectedBtn != null) VerifyReverifySelectedBtn.IsEnabled = !locked && !_isVerifyingTarget;
            if (VerifySelectMissingBtn != null) VerifySelectMissingBtn.IsEnabled = !locked;
            if (VerifySelectConflictBtn != null) VerifySelectConflictBtn.IsEnabled = !locked;
            if (VerifyFullCardBtn != null) VerifyFullCardBtn.IsEnabled = !locked && !_isVerifyingTarget;
            if (VerifyDeepShaBtn != null) VerifyDeepShaBtn.IsEnabled = !locked && !_isVerifyingTarget;
            if (DuplicatePolicySkipRadio != null) DuplicatePolicySkipRadio.IsEnabled = !locked;
            if (DuplicatePolicyRenameRadio != null) DuplicatePolicyRenameRadio.IsEnabled = !locked;
            if (DuplicatePolicyOverwriteRadio != null) DuplicatePolicyOverwriteRadio.IsEnabled = !locked;
            if (WriteModeStrictRadio != null) WriteModeStrictRadio.IsEnabled = !locked;
            if (WriteModeBufferedRadio != null) WriteModeBufferedRadio.IsEnabled = !locked;
            if (ExportMhlCsvCheck != null) ExportMhlCsvCheck.IsEnabled = !locked;
            if (ResumeHistoryTargetBtn != null) ResumeHistoryTargetBtn.IsEnabled = !locked;
            if (SelectHistoryNewOnlyBtn != null) SelectHistoryNewOnlyBtn.IsEnabled = !locked;
            if (BannerRetryFailedBtn != null)
            {
                if (locked)
                    BannerRetryFailedBtn.IsEnabled = false;
                else
                    UpdateRetryFailedButtonState();
            }
            if (AddPromptedNewCardBtn != null) AddPromptedNewCardBtn.IsEnabled = !locked;
            if (ScanPromptedNewCardBtn != null) ScanPromptedNewCardBtn.IsEnabled = !locked;
            if (OpenRenamerBtn != null) OpenRenamerBtn.IsEnabled = !locked;
            if (LaunchTranscoderDirectBtn != null) LaunchTranscoderDirectBtn.IsEnabled = !locked;
            if (BannerTranscodeBtn != null) BannerTranscodeBtn.IsEnabled = !locked;
            if (GroupPixelShiftToggle != null) GroupPixelShiftToggle.IsEnabled = !locked;
            if (GroupFocusShiftToggle != null) GroupFocusShiftToggle.IsEnabled = !locked;
            if (MergeRawJpgToggle != null) MergeRawJpgToggle.IsEnabled = !locked;
            if (SeparateNevProxyToggle != null) SeparateNevProxyToggle.IsEnabled = !locked;
            if (SeparateR3dProxyToggle != null) SeparateR3dProxyToggle.IsEnabled = !locked;
            if (KeepProtectedOnCutToggle != null) KeepProtectedOnCutToggle.IsEnabled = !locked;
            if (SelectFlaggedOnlyBtn != null) SelectFlaggedOnlyBtn.IsEnabled = !locked;
            if (ListHeaderSelectAllCheck != null) ListHeaderSelectAllCheck.IsEnabled = !locked && _filteredItems != null && _filteredItems.Count > 0;
            if (AllFilesCheckBox != null) AllFilesCheckBox.IsEnabled = !locked;
            UpdateCategoryCardCheckBoxesEnabled(!locked);
            ModeCopyRadio.IsEnabled = !locked;
            ModeCutRadio.IsEnabled = !locked;
            if (locked)
            {
                HideDropOverlay();
                if (EjectCardPickerPopup != null) EjectCardPickerPopup.IsOpen = false;
                if (RecentDirsPopup != null) RecentDirsPopup.IsOpen = false;
            }
            UpdateEjectButtonState();
        }

        private void SetRunningState(bool running)
        {
            AbortBtn.IsEnabled = running;
            SetIngestConfigurationLocked(running);
            UpdateCurrentFileInlineVisibility();
            if (!running)
            {
                UpdateTrayStatus("空闲就绪");
                SetDynamicWindowTitle(BaseWindowTitle);
            }
        }

        private void AbortBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_copyCts != null && !_copyCts.IsCancellationRequested)
            {
                _copyCts.Cancel();
                AbortBtn.IsEnabled = false;
                ProgressHeadlineText.Text = "正在安全中止当前文件写入并回滚...";
                SetDynamicWindowTitle(BaseWindowTitle + " · 正在中止...");
            }
        }

        private void SendToTranscoderBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying) return;
            List<string> pathsToSend = new List<string>();
            if (_lastCopiedVideoRawPaths.Count > 0)
            {
                foreach (string p in _lastCopiedVideoRawPaths)
                {
                    if (File.Exists(p)) pathsToSend.Add(p);
                }
            }

            if (pathsToSend.Count == 0 && !string.IsNullOrWhiteSpace(_activeProjectMainDir) && Directory.Exists(_activeProjectMainDir))
            {
                string nevDir = IOPath.Combine(_activeProjectMainDir, "NEV");
                string r3dDir = IOPath.Combine(_activeProjectMainDir, "R3D");
                if (Directory.Exists(nevDir)) pathsToSend.Add(nevDir);
                if (Directory.Exists(r3dDir)) pathsToSend.Add(r3dDir);
                if (pathsToSend.Count == 0) pathsToSend.Add(_activeProjectMainDir);
            }

            if (pathsToSend.Count == 0)
            {
                // Fallback: pass selected source RAWs directly if user wants to preview/transcode straight off card!
                foreach (MediaItem it in _allItems)
                {
                    if (it.IsSelected && (it.Category == MediaCategories.NEV || it.Category == MediaCategories.R3D) &&
                        string.Equals(it.Subcategory, "RAW", StringComparison.OrdinalIgnoreCase))
                    {
                        pathsToSend.Add(it.SourcePath);
                    }
                }
            }

            if (pathsToSend.Count == 0)
            {
                ShowInlineToast("当前没有找到可送去转码的 .NEV / .R3D 视频素材。", "info");
                return;
            }

            string proResOut = TranscoderBridge.ResolveDefaultProResOutputDir(_activeProjectMainDir, _settings.CustomTranscodeOutDir);
            string err;
            if (TranscoderBridge.SendToTranscoder(_settings.TranscoderExePath, pathsToSend, proResOut, _settings.AutoStartTranscode, out err))
            {
                AppendLog(string.Format("[转码联动] 已发送 {0} 项至 NX Transcode（输出至 {1}）", pathsToSend.Count, proResOut));
            }
            else
            {
                ShowInlineToast(err, "warn");
            }
        }

        private void OpenArchiveBtn_Click(object sender, RoutedEventArgs e)
        {
            string target = !string.IsNullOrWhiteSpace(_activeProjectMainDir)
                ? _activeProjectMainDir
                : TargetRootBox.Text.Trim();
            string msg;
            if (!DriveService.RevealInExplorer(target, out msg))
                ShowInlineToast(msg, "info");
        }

        private void ViewManifestBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastReportPath) || !File.Exists(_lastReportPath)) return;
            try
            {
                string fullReport = IOPath.GetFullPath(_lastReportPath.Trim());
                string ext = IOPath.GetExtension(fullReport) ?? "";
                bool validExt = string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".mhl", StringComparison.OrdinalIgnoreCase);
                if (!validExt || (File.GetAttributes(fullReport) & FileAttributes.ReparsePoint) != 0)
                {
                    ShowInlineToast("出于安全校验限制，仅允许打开常规 .txt / .csv / .mhl 校验清单文件。", "warn");
                    return;
                }
                if (string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase))
                {
                    string notepadExe = IOPath.Combine(Environment.SystemDirectory, "notepad.exe");
                    Process.Start(new ProcessStartInfo { FileName = notepadExe, Arguments = "\"" + fullReport + "\"", UseShellExecute = false });
                }
                else
                {
                    Process.Start(new ProcessStartInfo { FileName = fullReport, UseShellExecute = true });
                }
            }
            catch (Exception ex)
            {
                ShowInlineToast("无法打开校验清单：" + ex.Message, "warn");
            }
        }

        private void BannerEjectSourceBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isEjecting) return;
            List<string> activeRemovablePaths = GetActiveRemovableDrivePaths();
            if (activeRemovablePaths.Count >= 2)
            {
                EjectMultipleDrivesAsync(activeRemovablePaths);
            }
            else if (activeRemovablePaths.Count == 1)
            {
                EjectDriveTargetAsync(activeRemovablePaths[0]);
            }
            else
            {
                if (BannerEjectSourceBtn != null)
                    BannerEjectSourceBtn.Visibility = Visibility.Collapsed;
                ShowInlineToast("当前源卡已拔出或不是可弹出的外置存储卡。", "info");
            }
        }

        private void PlayCompletionNotificationSound(bool hasErrors)
        {
            if (_isSmokeMode || _settings == null || !_settings.PlayCompletionSound)
                return;
            try
            {
                if (hasErrors)
                    System.Media.SystemSounds.Exclamation.Play();
                else
                    System.Media.SystemSounds.Asterisk.Play();
            }
            catch { }
        }

        private void ToolboxBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAllPopupsExcept(ToolboxPopup);
            if (ToolboxPopup == null) return;
            if (ToolboxPopup.IsOpen)
            {
                ToolboxPopup.IsOpen = false;
                return;
            }
            if ((DateTime.UtcNow - _toolboxPopupClosedUtc).TotalMilliseconds < 220)
                return;
            RefreshToolboxPopupState();
            UpdateToolboxPopupOffset();
            ToolboxPopup.IsOpen = true;
        }

        private void ToolboxPopup_Closed(object sender, EventArgs e)
        {
            _toolboxPopupClosedUtc = DateTime.UtcNow;
        }

        private void RefreshHistoryButtonTooltip()
        {
            if (CaptionHistoryBtn == null) return;
            int cnt = 0;
            try { cnt = IngestHistoryStore.LoadAllRecords().Count; } catch { }
            CaptionHistoryBtn.ToolTip = cnt > 0
                ? string.Format("传输历史记录（{0} 条）", cnt)
                : "传输历史记录";
        }

        private void RefreshToolboxPopupState()
        {
            bool logVisible = _settings != null && _settings.ShowLogPanel;
            if (ToolboxLogActiveDot != null)
                ToolboxLogActiveDot.Visibility = logVisible ? Visibility.Visible : Visibility.Collapsed;
            if (ToolboxLogHintText != null)
            {
                ToolboxLogHintText.Text = logVisible ? "已开启" : "Ctrl+L";
                ToolboxLogHintText.SetResourceReference(TextBlock.ForegroundProperty, logVisible ? "AccentBrush" : "TextMutedBrush");
            }
            RefreshHistoryButtonTooltip();
            bool canVerify = HasAnyVisibleSourceItems() && !_isCopying && !_isScanning;
            if (ToolboxVerifyTargetBtn != null) ToolboxVerifyTargetBtn.IsEnabled = canVerify;
            if (ToolboxVerifyPickDirBtn != null) ToolboxVerifyPickDirBtn.IsEnabled = canVerify;
            RefreshTranscoderLocatorStatus();
        }

        private void ToolboxNxStudioHeaderBtn_Click(object sender, RoutedEventArgs e)
        {
            if (ToolboxNxStudioPanel == null) return;
            bool nextOpen = ToolboxNxStudioPanel.Visibility != Visibility.Visible;
            ToolboxNxStudioPanel.Visibility = nextOpen ? Visibility.Visible : Visibility.Collapsed;
            if (ToolboxNxStudioChevron != null)
                ToolboxNxStudioChevron.Text = nextOpen ? "\uE70E" : "\uE70D";
            if (nextOpen)
                RefreshNxStudioLocatorStatus();
            UpdateToolboxPopupOffset();
        }

        private void LaunchNxStudioDirectBtn_Click(object sender, RoutedEventArgs e)
        {
            if (ToolboxPopup != null) ToolboxPopup.IsOpen = false;
            string cfgPath = _settings != null ? _settings.NxStudioExePath : "";
            string target = NxStudioBridge.ResolvePixelShiftLaunchTarget(_lastCopiedPixelShiftPaths, "");
            string err;
            if (NxStudioBridge.LaunchInNxStudio(cfgPath, target, true, out err))
            {
                AppendLog(string.IsNullOrEmpty(target)
                    ? "[NX Studio] 已直接启动 Nikon NX Studio。"
                    : "[NX Studio] 已在 Nikon NX Studio 中打开像素变化素材：" + target);
            }
            else
            {
                ShowInlineToast(err, "warn");
            }
        }

        private void OpenPixelShiftInNxStudioBtn_Click(object sender, RoutedEventArgs e)
        {
            string cfgPath = _settings != null ? _settings.NxStudioExePath : "";
            if (string.IsNullOrEmpty(NxStudioBridge.ResolveConfiguredExePath(cfgPath)))
                return;

            string target = NxStudioBridge.ResolvePixelShiftLaunchTarget(_lastCopiedPixelShiftPaths, _lastIngestProjectDir);
            string err;
            if (NxStudioBridge.LaunchInNxStudio(cfgPath, target, false, out err))
            {
                string msg = string.Format("已在 Nikon NX Studio 中打开像素变化素材（共 {0} 张）。",
                    Math.Max(1, _lastCopiedPixelShiftPaths.Count));
                AppendLog("[NX Studio] " + msg + " 定位：" + target);
                ShowInlineToast(msg, "success");
            }
            else
            {
                AppendLog("[NX Studio] 启动失败: " + err);
                ShowInlineToast(err, "warn");
            }
        }

        private void ToolboxTranscoderHeaderBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!EnableTranscoderLinkageUi || ToolboxTranscoderPanel == null) return;
            bool nextOpen = ToolboxTranscoderPanel.Visibility != Visibility.Visible;
            ToolboxTranscoderPanel.Visibility = nextOpen ? Visibility.Visible : Visibility.Collapsed;
            if (ToolboxTranscoderChevron != null)
                ToolboxTranscoderChevron.Text = nextOpen ? "\uE70E" : "\uE70D";
            if (nextOpen)
                RefreshTranscoderLocatorStatus();
            UpdateToolboxPopupOffset();
        }

        private void LaunchTranscoderDirectBtn_Click(object sender, RoutedEventArgs e)
        {
            if (ToolboxPopup != null) ToolboxPopup.IsOpen = false;
            string resolved = TranscoderBridge.ResolveTranscoderExePath(_settings != null ? _settings.TranscoderExePath : "");
            if (string.IsNullOrEmpty(resolved))
            {
                ShowInlineToast("未找到 NXTranscode.exe，请先点击「定位...」指定路径。", "warn");
                return;
            }
            // If we have RAW video paths available, forward them; otherwise launch the transcoder UI directly
            bool hasAnyRaw = _lastCopiedVideoRawPaths.Count > 0;
            if (!hasAnyRaw && _allItems != null)
            {
                foreach (MediaItem it in _allItems)
                {
                    if (it != null && it.IsSelected &&
                        (it.Category == MediaCategories.NEV || it.Category == MediaCategories.R3D) &&
                        string.Equals(it.Subcategory, "RAW", StringComparison.OrdinalIgnoreCase))
                    {
                        hasAnyRaw = true;
                        break;
                    }
                }
            }
            if (hasAnyRaw)
            {
                SendToTranscoderBtn_Click(sender, e);
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = resolved,
                    WorkingDirectory = IOPath.GetDirectoryName(resolved) ?? "",
                    UseShellExecute = true
                });
                AppendLog("[转码联动] 已直接启动 NX Transcode。");
            }
            catch (Exception ex)
            {
                ShowInlineToast("无法启动 NX Transcode：" + ex.Message, "warn");
            }
        }

        // ------------------------------------------------------------
        // Target Directory Diff & Verification (Quick 64KB + Deep SHA-256)
        // ------------------------------------------------------------
        private void VerifyTargetNowBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isScanning || _isVerifyingTarget) return;
            if (HasUncommittedSourcePathEdit())
            {
                UpdateVerifyTargetNowButtonState();
                ShowPendingSourcePathEditToast();
                return;
            }
            if (string.IsNullOrWhiteSpace(_activeProjectMainDir) || !Directory.Exists(_activeProjectMainDir))
            {
                ShowInlineToast("当前归档目标目录尚未创建或不存在，请先检查目标路径或从工具箱选择已有目录。", "info");
                return;
            }
            StartTargetVerificationAsync(_activeProjectMainDir, TargetVerifyMode.Quick, false);
        }

        private void ToolboxVerifyTargetBtn_Click(object sender, RoutedEventArgs e)
        {
            if (ToolboxPopup != null) ToolboxPopup.IsOpen = false;
            if (_isCopying || _isScanning || _isVerifyingTarget) return;
            if (HasUncommittedSourcePathEdit())
            {
                UpdateVerifyTargetNowButtonState();
                ShowPendingSourcePathEditToast();
                return;
            }
            if (!HasAnyVisibleSourceItems())
            {
                ShowInlineToast("请先扫描加载存储卡或素材目录，再执行目标校验比对。", "info");
                return;
            }
            if (!string.IsNullOrWhiteSpace(_activeProjectMainDir) && Directory.Exists(_activeProjectMainDir))
            {
                StartTargetVerificationAsync(_activeProjectMainDir, TargetVerifyMode.Quick, false);
            }
            else
            {
                PickAndVerifyCustomTargetDir();
            }
        }

        private void ToolboxVerifyPickDirBtn_Click(object sender, RoutedEventArgs e)
        {
            if (ToolboxPopup != null) ToolboxPopup.IsOpen = false;
            if (_isCopying || _isScanning || _isVerifyingTarget) return;
            if (!HasAnyVisibleSourceItems())
            {
                ShowInlineToast("请先扫描加载存储卡或素材目录，再选择目标目录核对。", "info");
                return;
            }
            PickAndVerifyCustomTargetDir();
        }

        private void PickAndVerifyCustomTargetDir()
        {
            string seed = !string.IsNullOrWhiteSpace(_lastVerifiedTargetDir) && Directory.Exists(_lastVerifiedTargetDir)
                ? _lastVerifiedTargetDir
                : (!string.IsNullOrWhiteSpace(_activeProjectMainDir) && Directory.Exists(_activeProjectMainDir)
                    ? _activeProjectMainDir
                    : (TargetRootBox != null ? TargetRootBox.Text.Trim() : ""));
            string picked = Win11Backdrop.PickFolder(this, "选择要与当前存储卡比对的已归档目录", seed);
            if (!string.IsNullOrEmpty(picked) && Directory.Exists(picked))
            {
                bool isCustom = !string.Equals(picked.TrimEnd('\\', '/'), (_activeProjectMainDir ?? "").TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
                StartTargetVerificationAsync(picked, TargetVerifyMode.Quick, isCustom);
            }
        }

        private void VerifyDeepShaBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isScanning || _isVerifyingTarget) return;
            string dir = !string.IsNullOrWhiteSpace(_lastVerifiedTargetDir) ? _lastVerifiedTargetDir : _activeProjectMainDir;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                ShowInlineToast("目标目录不存在或已移除，无法执行深度 SHA-256 校验。", "warn");
                return;
            }
            StartTargetVerificationAsync(dir, TargetVerifyMode.DeepSha256, _lastVerifyWasCustomDir, _lastVerifyWasForcedAllVisible);
        }

        private void VerifyFullCardBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isScanning || _isVerifyingTarget) return;
            string dir = !string.IsNullOrWhiteSpace(_lastVerifiedTargetDir) ? _lastVerifiedTargetDir : _activeProjectMainDir;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                ShowInlineToast("目标目录不存在或已移除，无法执行全卡快速核对。", "warn");
                return;
            }
            StartTargetVerificationAsync(dir, TargetVerifyMode.Quick, _lastVerifyWasCustomDir, true);
        }

        private void VerifyReverifySelectedBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isScanning || _isVerifyingTarget) return;
            string dir = !string.IsNullOrWhiteSpace(_lastVerifiedTargetDir) ? _lastVerifiedTargetDir : _activeProjectMainDir;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                ShowInlineToast("目标目录不存在或已移除，无法重新核对。", "warn");
                return;
            }
            StartTargetVerificationAsync(dir, TargetVerifyMode.Quick, _lastVerifyWasCustomDir, false);
        }

        private void VerifyCancelBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_verifyTargetCts != null && !_verifyTargetCts.IsCancellationRequested)
            {
                try { _verifyTargetCts.Cancel(); } catch { }
            }
        }

        private void VerifyFilterRadio_Click(object sender, RoutedEventArgs e)
        {
            RadioButton rb = sender as RadioButton;
            if (rb == null || rb.Tag == null) return;
            string tag = rb.Tag.ToString();
            if (tag != "missing" && tag != "matched" && tag != "conflict")
                tag = "all";
            _activeVerifyStateFilter = tag;
            RebuildInspectorList();
        }

        private void VerifySelectMissingBtn_Click(object sender, RoutedEventArgs e)
        {
            SelectMissingItemsAfterVerify(false);
        }

        private void SelectMissingItemsAfterVerify(bool restrictToCurrentlySelected)
        {
            if (_isCopying || _isVerifyingTarget || _allItems == null) return;
            TargetVerifySelectionResult selRes = TargetDirectoryVerifier.ApplyVerifyStateSelection(
                _allItems, IsOtherCategoryHidden(), TargetVerifyState.Missing, restrictToCurrentlySelected);
            RecomputeStatsFromItems();
            RebuildInspectorList();
            string note = selRes.SelectedCount > 0
                ? string.Format("已仅勾选 {0} 项未拷贝素材（已取消勾选 {1} 项）。", selRes.SelectedCount, selRes.UncheckedCount)
                : string.Format("当前核对范围内无未拷素材（已取消勾选 {0} 项）。", selRes.UncheckedCount);
            AppendLog("[目标校验] " + note);
            ShowInlineToast(note, selRes.SelectedCount > 0 ? "success" : "info");
        }

        private void VerifySelectConflictBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isVerifyingTarget || _allItems == null) return;
            TargetVerifySelectionResult selRes = TargetDirectoryVerifier.ApplyVerifyStateSelection(
                _allItems, IsOtherCategoryHidden(), TargetVerifyState.Conflict, false);
            _activeVerifyStateFilter = "conflict";
            if (VerifyFilterConflictRadio != null) VerifyFilterConflictRadio.IsChecked = true;
            RecomputeStatsFromItems();
            RebuildInspectorList();
            string note = string.Format("已筛选并仅勾选 {0} 项同名冲突文件，请在下方选择「重命名保留」或「校验后覆盖」。", selRes.SelectedCount);
            AppendLog("[目标校验] " + note);
            ShowInlineToast(note, "warn");
        }

        private void DuplicatePolicyRadio_Click(object sender, RoutedEventArgs e)
        {
            RadioButton rb = sender as RadioButton;
            if (rb == null || rb.Tag == null) return;
            string tag = rb.Tag.ToString();
            if (tag == "rename")
                _activeDuplicatePolicy = DuplicateFilePolicy.AlwaysRename;
            else if (tag == "overwrite")
                _activeDuplicatePolicy = DuplicateFilePolicy.OverwriteVerified;
            else
                _activeDuplicatePolicy = DuplicateFilePolicy.SkipIdenticalRenameConflict;

            UpdateTargetVerifyPolicyVisual();
            UpdateTargetPreviews();
        }

        private void UpdateTargetVerifyPolicyVisual()
        {
            if (DuplicatePolicySkipRadio != null)
                DuplicatePolicySkipRadio.IsChecked = (_activeDuplicatePolicy == DuplicateFilePolicy.SkipIdenticalRenameConflict);
            if (DuplicatePolicyRenameRadio != null)
                DuplicatePolicyRenameRadio.IsChecked = (_activeDuplicatePolicy == DuplicateFilePolicy.AlwaysRename);
            if (DuplicatePolicyOverwriteRadio != null)
                DuplicatePolicyOverwriteRadio.IsChecked = (_activeDuplicatePolicy == DuplicateFilePolicy.OverwriteVerified);

            bool hasConflict = _lastTargetVerifySummary != null && _lastTargetVerifySummary.ConflictCount > 0;
            bool isOverwrite = (_activeDuplicatePolicy == DuplicateFilePolicy.OverwriteVerified);

            if (TargetVerifyPolicyHintText != null)
            {
                if (isOverwrite)
                {
                    TargetVerifyPolicyHintText.Text = "⚠ 将替换同名旧文件，确认无损后再覆盖（开始前会二次确认）";
                    TargetVerifyPolicyHintText.ToolTip = "安全机制：先写入 .puddingpart 临时文件并完成全量 SHA-256 回读校验，100% 通过后再原子替换同名目标文件（中途断电或异常不破坏旧文件；开始前仍会弹出二次确认）。";
                    TargetVerifyPolicyHintText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorFgBrush");
                    TargetVerifyPolicyHintText.FontWeight = FontWeights.SemiBold;
                }
                else if (_activeDuplicatePolicy == DuplicateFilePolicy.AlwaysRename)
                {
                    TargetVerifyPolicyHintText.Text = "保留旧文件，所有同名文件自动加 _1 / _2 区分";
                    TargetVerifyPolicyHintText.ToolTip = "不跳过也不覆盖任何已有目标文件：所有同名文件均自动顺延 _1 / _2 完整写入，适合双机位撞号或需要保留全部副本的场景。";
                    TargetVerifyPolicyHintText.SetResourceReference(TextBlock.ForegroundProperty, "InfoFgBrush");
                    TargetVerifyPolicyHintText.FontWeight = FontWeights.Normal;
                }
                else
                {
                    TargetVerifyPolicyHintText.Text = "已拷文件自动跳过，内容不同则重命名保留（最安全）";
                    TargetVerifyPolicyHintText.ToolTip = "默认最安全策略：通过 SHA-256 比对确认内容一致后自动跳过；若同名但内容不同，则自动顺延 _1 / _2 写入，绝不覆盖旧文件。";
                    TargetVerifyPolicyHintText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                    TargetVerifyPolicyHintText.FontWeight = FontWeights.Normal;
                }
            }

            if (TargetVerifyBanner != null)
            {
                if (isOverwrite || hasConflict || _verifySelectionNeedsRefresh)
                {
                    TargetVerifyBanner.SetResourceReference(Border.BackgroundProperty, "WarnBgBrush");
                    TargetVerifyBanner.SetResourceReference(Border.BorderBrushProperty, isOverwrite ? "ErrorFgBrush" : "WarnFgBrush");
                }
                else
                {
                    TargetVerifyBanner.SetResourceReference(Border.BackgroundProperty, "InfoBgBrush");
                    TargetVerifyBanner.SetResourceReference(Border.BorderBrushProperty, "AccentSoftBorderBrush");
                }
            }
        }

        private void SyncTargetVerifyBannerWithSelection()
        {
            if (_isVerifyingTarget || _lastTargetVerifySummary == null || TargetVerifyBanner == null || TargetVerifyBanner.Visibility != Visibility.Visible)
                return;
            if (_allItems == null) return;

            int allVisible = 0;
            int selCount = 0;
            int selMatched = 0;
            int selMissing = 0;
            int selConflict = 0;
            int selUnverified = 0;
            int totalVerified = 0;
            int totalMissing = 0;
            int totalMatched = 0;
            int totalConflict = 0;

            for (int i = 0; i < _allItems.Count; i++)
            {
                MediaItem it = _allItems[i];
                if (it == null || IsHiddenOtherItem(it)) continue;
                allVisible++;
                if (it.HasTargetVerifyState)
                {
                    totalVerified++;
                    if (it.TargetVerifyState == TargetVerifyState.Matched) totalMatched++;
                    else if (it.TargetVerifyState == TargetVerifyState.Missing) totalMissing++;
                    else if (it.TargetVerifyState == TargetVerifyState.Conflict) totalConflict++;
                }
                if (it.IsSelected)
                {
                    selCount++;
                    if (!it.HasTargetVerifyState) selUnverified++;
                    else if (it.TargetVerifyState == TargetVerifyState.Matched) selMatched++;
                    else if (it.TargetVerifyState == TargetVerifyState.Missing) selMissing++;
                    else if (it.TargetVerifyState == TargetVerifyState.Conflict) selConflict++;
                }
            }

            bool hasUnverifiedInSelection = (selCount > 0 && selUnverified > 0);
            _verifySelectionNeedsRefresh = hasUnverifiedInSelection;

            if (VerifyReverifySelectedBtn != null)
            {
                VerifyReverifySelectedBtn.Content = string.Format("重新核对已选 ({0})", selCount);
                VerifyReverifySelectedBtn.ToolTip = string.Format("当前已勾选的 {0} 项中有 {1} 项尚未核对；点击立即按最新勾选重新快速核对", selCount, selUnverified);
                VerifyReverifySelectedBtn.Visibility = hasUnverifiedInSelection ? Visibility.Visible : Visibility.Collapsed;
                VerifyReverifySelectedBtn.IsEnabled = !_isCopying;
            }

            if (hasUnverifiedInSelection)
            {
                if (TargetVerifySummaryText != null)
                    TargetVerifySummaryText.Text = string.Format("勾选已变动：已选 {0} 项中有 {1} 项未核对", selCount, selUnverified);
                if (VerifySelectMissingBtn != null) VerifySelectMissingBtn.Visibility = Visibility.Collapsed;
                if (VerifySelectConflictBtn != null) VerifySelectConflictBtn.Visibility = Visibility.Collapsed;
                if (VerifyFullCardBtn != null)
                {
                    bool showFull = !_lastVerifyWasForcedAllVisible && allVisible > selCount;
                    VerifyFullCardBtn.Content = string.Format("核对全卡 ({0})", allVisible);
                    VerifyFullCardBtn.Visibility = showFull ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            else
            {
                bool alreadyMissingOnly = (selCount > 0 && selMissing == selCount && selMatched == 0 && selConflict == 0);
                bool alreadyConflictOnly = (selCount > 0 && selConflict == selCount && selMatched == 0 && selMissing == 0);
                bool isDeep = _lastTargetVerifySummary.Mode == TargetVerifyMode.DeepSha256;
                string modeLabel = isDeep ? "深度 SHA-256 校验" : "快速核对";

                if (TargetVerifySummaryText != null)
                {
                    if (selCount == 0)
                    {
                        TargetVerifySummaryText.Text = string.Format("未勾选文件 · 上次{0}：已拷 {1} · 未拷 {2}", modeLabel, totalMatched, totalMissing);
                    }
                    else if (alreadyMissingOnly)
                    {
                        TargetVerifySummaryText.Text = string.Format("已仅选 {0} 项未拷文件（已跳过 {1} 项已拷）", selMissing, totalMatched);
                    }
                    else if (alreadyConflictOnly)
                    {
                        TargetVerifySummaryText.Text = string.Format("已仅选 {0} 项同名冲突文件（请在下方选择处理方式）", selConflict);
                    }
                    else if (!_lastVerifyWasForcedAllVisible && totalVerified < allVisible)
                    {
                        TargetVerifySummaryText.Text = string.Format("已选{0}完成（当前已选 {1}/{2} · 已拷 {3} · 未拷 {4}）",
                            modeLabel, selCount, allVisible, selMatched, selMissing);
                    }
                    else if (_lastVerifyWasForcedAllVisible)
                    {
                        TargetVerifySummaryText.Text = string.Format("全卡{0}完成（当前已选 {1} 项：已拷 {2} · 未拷 {3}）",
                            modeLabel, selCount, selMatched, selMissing);
                    }
                    else
                    {
                        TargetVerifySummaryText.Text = string.Format("{0}完成（当前已选 {1} 项：已拷 {2} · 未拷 {3}）",
                            isDeep ? "深度 SHA-256 校验" : "目标快速核对", selCount, selMatched, selMissing);
                    }
                }

                if (VerifySelectMissingBtn != null)
                {
                    bool showMissingBtn = !alreadyMissingOnly && totalMissing > 0 && (selMatched > 0 || selConflict > 0 || selCount == 0);
                    VerifySelectMissingBtn.Content = string.Format("仅选未拷 ({0})", totalMissing);
                    VerifySelectMissingBtn.Visibility = showMissingBtn ? Visibility.Visible : Visibility.Collapsed;
                }
                if (VerifySelectConflictBtn != null)
                {
                    bool showConflictBtn = !alreadyConflictOnly && totalConflict > 0;
                    VerifySelectConflictBtn.Content = string.Format("仅选冲突 ({0})", totalConflict);
                    VerifySelectConflictBtn.Visibility = showConflictBtn ? Visibility.Visible : Visibility.Collapsed;
                }
                if (VerifyFullCardBtn != null)
                {
                    bool showFull = !_lastVerifyWasForcedAllVisible && totalVerified < allVisible;
                    VerifyFullCardBtn.Content = string.Format("核对全卡 ({0})", allVisible);
                    VerifyFullCardBtn.Visibility = showFull ? Visibility.Visible : Visibility.Collapsed;
                }
            }

            UpdateTargetVerifyPolicyVisual();
        }

        private void DismissTargetVerifyBannerBtn_Click(object sender, RoutedEventArgs e)
        {
            ClearTargetVerifyStateAndBanner(true);
        }

        private void ClearTargetVerifyStateAndBanner(bool resetPolicy)
        {
            if (_verifyTargetCts != null)
            {
                try { _verifyTargetCts.Cancel(); } catch { }
                try { _verifyTargetCts.Dispose(); } catch { }
                _verifyTargetCts = null;
            }
            _isVerifyingTarget = false;
            _lastTargetVerifySummary = null;
            _lastVerifiedTargetDir = "";
            _lastVerifyWasCustomDir = false;
            _lastVerifyWasForcedAllVisible = false;
            _verifySelectionNeedsRefresh = false;
            bool hadFilter = !string.Equals(_activeVerifyStateFilter, "all", StringComparison.Ordinal);
            _activeVerifyStateFilter = "all";

            if (resetPolicy)
                _activeDuplicatePolicy = DuplicateFilePolicy.SkipIdenticalRenameConflict;

            if (_allItems != null)
            {
                foreach (MediaItem it in _allItems)
                {
                    if (it != null && it.HasTargetVerifyState)
                        it.ClearTargetVerifyState();
                }
            }

            if (VerifyFilterAllRadio != null)
            {
                VerifyFilterAllRadio.IsChecked = true;
                VerifyFilterAllRadio.ToolTip = null;
            }
            if (VerifyReverifySelectedBtn != null) VerifyReverifySelectedBtn.Visibility = Visibility.Collapsed;
            if (VerifyFullCardBtn != null) VerifyFullCardBtn.Visibility = Visibility.Collapsed;
            if (TargetVerifyLiveStatsBadge != null) TargetVerifyLiveStatsBadge.Visibility = Visibility.Collapsed;
            if (TargetVerifyCurrentFileText != null) TargetVerifyCurrentFileText.Visibility = Visibility.Collapsed;
            if (TargetVerifyProgressBar != null)
            {
                TargetVerifyProgressBar.Visibility = Visibility.Collapsed;
                TargetVerifyProgressBar.Value = 0;
            }
            if (TargetVerifyBanner != null) TargetVerifyBanner.Visibility = Visibility.Collapsed;
            UpdateTargetVerifyPolicyVisual();
            UpdateStartIngestAvailability();
            if (VerifyTargetNowBtn != null)
            {
                bool hasVisible = HasAnyVisibleSourceItems();
                VerifyTargetNowBtn.Visibility = hasVisible ? Visibility.Visible : Visibility.Collapsed;
                UpdateVerifyTargetNowButtonState();
            }
            if (hadFilter)
                RebuildInspectorList();
        }

        private async void StartTargetVerificationAsync(string targetDir, TargetVerifyMode mode, bool isCustomDir, bool forceAllVisible = false)
        {
            if (_isCopying || _isScanning || string.IsNullOrWhiteSpace(targetDir)) return;
            if (HasUncommittedSourcePathEdit())
            {
                UpdateVerifyTargetNowButtonState();
                ShowPendingSourcePathEditToast();
                return;
            }

            TargetVerifyScopeResolution scopeRes = TargetDirectoryVerifier.ResolveVerifyScope(
                _allItems, IsOtherCategoryHidden(), forceAllVisible);
            List<MediaItem> scopeItems = scopeRes.Items;
            if (scopeItems == null || scopeItems.Count == 0)
            {
                ShowInlineToast("当前没有可比对的素材文件。", "info");
                return;
            }

            if (_verifyTargetCts != null)
            {
                try { _verifyTargetCts.Cancel(); _verifyTargetCts.Dispose(); } catch { }
            }
            CancellationTokenSource myCts = new CancellationTokenSource();
            _verifyTargetCts = myCts;
            CancellationToken token = myCts.Token;

            _isVerifyingTarget = true;
            _lastVerifiedTargetDir = targetDir;
            _lastVerifyWasCustomDir = isCustomDir;
            _lastVerifyWasForcedAllVisible = scopeRes.WasForcedAllVisible;
            _verifySelectionNeedsRefresh = false;
            _activeVerifyStateFilter = "all";
            if (VerifyFilterAllRadio != null) VerifyFilterAllRadio.IsChecked = true;
            if (CardHistoryBanner != null) CardHistoryBanner.Visibility = Visibility.Collapsed;

            bool isDeep = (mode == TargetVerifyMode.DeepSha256);
            string modeLabel = isDeep ? "深度 SHA-256 校验" : "快速核对";
            string scopeProgressPrefix = scopeRes.IsSelectedSubset ? "已选 " : (scopeRes.WasForcedAllVisible ? "全卡 " : "");

            if (TargetVerifyBanner != null)
            {
                TargetVerifyBanner.SetResourceReference(Border.BackgroundProperty, "InfoBgBrush");
                TargetVerifyBanner.SetResourceReference(Border.BorderBrushProperty, "AccentSoftBorderBrush");
                TargetVerifyBanner.Visibility = Visibility.Visible;
            }
            if (TargetVerifySummaryText != null)
                TargetVerifySummaryText.Text = string.Format("正在{0}目标目录（{1}0/{2}）...", modeLabel, scopeProgressPrefix, scopeItems.Count);
            if (TargetVerifyLiveStatsText != null)
                TargetVerifyLiveStatsText.Text = "0.0%";
            if (TargetVerifyLiveStatsBadge != null)
                TargetVerifyLiveStatsBadge.Visibility = Visibility.Visible;
            if (TargetVerifyCurrentFileText != null)
            {
                TargetVerifyCurrentFileText.Text = "";
                TargetVerifyCurrentFileText.Visibility = Visibility.Collapsed;
            }
            if (TargetVerifyProgressBar != null)
            {
                TargetVerifyProgressBar.Value = 0;
                TargetVerifyProgressBar.Visibility = Visibility.Visible;
            }
            if (TargetVerifyFilterPanel != null) TargetVerifyFilterPanel.Visibility = Visibility.Collapsed;
            if (TargetVerifyPolicyRow != null) TargetVerifyPolicyRow.Visibility = Visibility.Collapsed;
            if (VerifyReverifySelectedBtn != null) VerifyReverifySelectedBtn.Visibility = Visibility.Collapsed;
            if (VerifySelectMissingBtn != null) VerifySelectMissingBtn.Visibility = Visibility.Collapsed;
            if (VerifySelectConflictBtn != null) VerifySelectConflictBtn.Visibility = Visibility.Collapsed;
            if (VerifyFullCardBtn != null) VerifyFullCardBtn.Visibility = Visibility.Collapsed;
            if (VerifyDeepShaBtn != null) VerifyDeepShaBtn.Visibility = Visibility.Collapsed;
            if (VerifyCancelBtn != null) VerifyCancelBtn.Visibility = Visibility.Visible;
            if (VerifyTargetNowBtn != null) VerifyTargetNowBtn.IsEnabled = false;
            if (BannerRetryFailedBtn != null) BannerRetryFailedBtn.IsEnabled = false;
            UpdateStartIngestAvailability();

            IngestRules rulesSnapshot = BuildEffectiveIngestRules();
            TargetVerifySummary summary = null;
            try
            {
                summary = await Task.Run(delegate
                {
                    return TargetDirectoryVerifier.Verify(scopeItems, targetDir, rulesSnapshot, mode, token, delegate(TargetVerifyProgress p)
                    {
                        if (token.IsCancellationRequested || _isClosingApp) return;
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            if (_verifyTargetCts != myCts || _isClosingApp) return;
                            if (TargetVerifySummaryText != null)
                            {
                                TargetVerifySummaryText.Text = string.Format("正在{0}（{1}{2}/{3}）· 已拷 {4} · 未拷 {5}{6}",
                                    modeLabel, scopeProgressPrefix, p.Processed, p.Total, p.MatchedCount, p.MissingCount,
                                    p.ConflictCount > 0 ? string.Format(" · 冲突 {0}", p.ConflictCount) : "");
                            }
                            if (TargetVerifyLiveStatsText != null && TargetVerifyLiveStatsBadge != null)
                            {
                                string telemetry = TargetDirectoryVerifier.FormatLiveTelemetryText(p);
                                if (!string.IsNullOrEmpty(telemetry))
                                {
                                    TargetVerifyLiveStatsText.Text = telemetry;
                                    TargetVerifyLiveStatsBadge.Visibility = Visibility.Visible;
                                }
                            }
                            if (TargetVerifyCurrentFileText != null)
                            {
                                bool showFile = !string.IsNullOrEmpty(p.CurrentFileName) && (isDeep || p.CurrentFileBytes >= 64 * 1024 * 1024);
                                if (showFile)
                                {
                                    TargetVerifyCurrentFileText.Text = p.CurrentFileName;
                                    TargetVerifyCurrentFileText.Visibility = Visibility.Visible;
                                }
                                else
                                {
                                    TargetVerifyCurrentFileText.Visibility = Visibility.Collapsed;
                                }
                            }
                            if (TargetVerifyProgressBar != null)
                            {
                                double pctVal = p.OverallPercent;
                                if (double.IsNaN(pctVal) || double.IsInfinity(pctVal) || pctVal < 0.0) pctVal = 0.0;
                                if (pctVal > 100.0) pctVal = 100.0;
                                TargetVerifyProgressBar.Value = pctVal;
                                TargetVerifyProgressBar.Visibility = Visibility.Visible;
                            }
                        }));
                    });
                }, token);
            }
            catch (OperationCanceledException)
            {
                summary = new TargetVerifySummary { TargetDir = targetDir, Mode = mode, WasCancelled = true };
            }
            catch (Exception ex)
            {
                if (_verifyTargetCts == myCts)
                {
                    _isVerifyingTarget = false;
                    if (VerifyCancelBtn != null) VerifyCancelBtn.Visibility = Visibility.Collapsed;
                    if (TargetVerifyLiveStatsBadge != null) TargetVerifyLiveStatsBadge.Visibility = Visibility.Collapsed;
                    if (TargetVerifyCurrentFileText != null) TargetVerifyCurrentFileText.Visibility = Visibility.Collapsed;
                    if (TargetVerifyProgressBar != null)
                    {
                        TargetVerifyProgressBar.Visibility = Visibility.Collapsed;
                        TargetVerifyProgressBar.Value = 0;
                    }
                    if (TargetVerifyBanner != null) TargetVerifyBanner.Visibility = Visibility.Collapsed;
                    UpdateVerifyTargetNowButtonState();
                    UpdateRetryFailedButtonState();
                    UpdateStartIngestAvailability();
                    ShowInlineToast("目标校验失败：" + ex.Message, "warn");
                    AppendLog("[目标校验] 异常：" + ex.Message);
                }
                return;
            }

            if (_verifyTargetCts != myCts || _isClosingApp)
                return;

            _isVerifyingTarget = false;
            if (VerifyCancelBtn != null) VerifyCancelBtn.Visibility = Visibility.Collapsed;
            if (TargetVerifyLiveStatsBadge != null) TargetVerifyLiveStatsBadge.Visibility = Visibility.Collapsed;
            if (TargetVerifyCurrentFileText != null) TargetVerifyCurrentFileText.Visibility = Visibility.Collapsed;
            if (TargetVerifyProgressBar != null)
            {
                TargetVerifyProgressBar.Visibility = Visibility.Collapsed;
                TargetVerifyProgressBar.Value = 0;
            }
            UpdateVerifyTargetNowButtonState();
            UpdateRetryFailedButtonState();
            UpdateStartIngestAvailability();

            if (summary == null || summary.WasCancelled)
            {
                ClearTargetVerifyStateAndBanner(false);
                ShowInlineToast("已取消目标目录校验。", "info");
                return;
            }

            _lastTargetVerifySummary = summary;
            foreach (MediaItem it in _allItems)
            {
                if (it != null) it.ClearTargetVerifyState();
            }
            foreach (TargetVerifyItemResult r in summary.Items)
            {
                if (r == null || r.Item == null) continue;
                r.Item.IsTargetVerifyDeep = r.IsDeepSha256;
                r.Item.TargetVerifyMatchedPath = r.MatchedTargetPath ?? "";
                r.Item.TargetVerifyDetail = r.Reason ?? "";
                r.Item.TargetVerifyState = r.State;
            }

            string dirLeaf = IOPath.GetFileName(targetDir.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(dirLeaf)) dirLeaf = targetDir;
            string customTag = isCustomDir ? string.Format("（自选：{0}）", dirLeaf) : "";

            string scopeDescForTip = scopeRes.IsSelectedSubset
                ? string.Format("仅已选素材（{0} / {1} 项）", summary.TotalCount, scopeRes.TotalVisibleCount)
                : (scopeRes.FallbackFromZeroSelection
                    ? string.Format("当前未勾选文件，已自动核对全卡（{0} 项）", summary.TotalCount)
                    : string.Format("全卡可见素材（{0} 项）", summary.TotalCount));

            if (TargetVerifySummaryText != null)
            {
                if (scopeRes.IsSelectedSubset)
                {
                    string subDetail = isCustomDir
                        ? string.Format("自选：{0} · {1}/{2} · {3:0.0}s", dirLeaf, summary.TotalCount, scopeRes.TotalVisibleCount, summary.ElapsedSeconds)
                        : string.Format("{0}/{1} · {2:0.0}s", summary.TotalCount, scopeRes.TotalVisibleCount, summary.ElapsedSeconds);
                    TargetVerifySummaryText.Text = string.Format("已选{0}完成（{1}）", modeLabel, subDetail);
                }
                else if (scopeRes.WasForcedAllVisible)
                {
                    string fullDetail = isCustomDir
                        ? string.Format("自选：{0} · {1:0.0}s", dirLeaf, summary.ElapsedSeconds)
                        : string.Format("{0:0.0}s", summary.ElapsedSeconds);
                    TargetVerifySummaryText.Text = string.Format("全卡{0}完成（{1}）", modeLabel, fullDetail);
                }
                else if (scopeRes.FallbackFromZeroSelection)
                {
                    string fbDetail = isCustomDir
                        ? string.Format("自选：{0} · 未勾选·全卡 · {1:0.0}s", dirLeaf, summary.ElapsedSeconds)
                        : string.Format("未勾选·已查全卡 · {0:0.0}s", summary.ElapsedSeconds);
                    TargetVerifySummaryText.Text = string.Format("目标{0}完成（{1}）", modeLabel, fbDetail);
                }
                else
                {
                    TargetVerifySummaryText.Text = string.Format("{0}完成{1}（{2:0.0}s）",
                        isDeep ? "深度 SHA-256 校验" : "目标快速核对",
                        customTag,
                        summary.ElapsedSeconds);
                }
                string speedTipLine = (summary.AverageSpeedBytesPerSec >= 1024.0 && summary.TotalIoBytesRead > 0)
                    ? string.Format("\n平均校验速率：{0}/s · 累计读取 {1}",
                        FormatUtilities.FormatBytes((long)summary.AverageSpeedBytesPerSec),
                        FormatUtilities.FormatBytes(summary.TotalIoBytesRead))
                    : "";
                TargetVerifySummaryText.ToolTip = string.Format("核对范围：{0}\n核对目标目录：{1}\n共 {2} 项：已拷一致 {3} · 未拷 {4} · 同名冲突 {5}{6}",
                    scopeDescForTip, targetDir, summary.TotalCount, summary.MatchedCount, summary.MissingCount, summary.ConflictCount, speedTipLine);
            }

            if (TargetVerifyFilterPanel != null) TargetVerifyFilterPanel.Visibility = Visibility.Visible;
            if (VerifyFilterAllRadio != null)
            {
                VerifyFilterAllRadio.Content = scopeRes.IsSelectedSubset
                    ? "全部"
                    : string.Format("全部 {0}", summary.TotalCount);
                VerifyFilterAllRadio.ToolTip = scopeRes.IsSelectedSubset
                    ? string.Format("不按核对状态筛选（本次仅核对已勾选的 {0} / {1} 项）", summary.TotalCount, scopeRes.TotalVisibleCount)
                    : null;
                VerifyFilterAllRadio.IsChecked = true;
            }
            if (VerifyFilterMissingRadio != null)
                VerifyFilterMissingRadio.Content = string.Format("未拷 {0}", summary.MissingCount);
            if (VerifyFilterMatchedRadio != null)
                VerifyFilterMatchedRadio.Content = string.Format("{0} {1}", isDeep ? "已校验" : "已拷", summary.MatchedCount);
            if (VerifyFilterConflictRadio != null)
            {
                VerifyFilterConflictRadio.Content = string.Format("冲突 {0}", summary.ConflictCount);
                VerifyFilterConflictRadio.Visibility = summary.ConflictCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            if (VerifySelectMissingBtn != null)
            {
                VerifySelectMissingBtn.Content = string.Format("仅选未拷 ({0})", summary.MissingCount);
                VerifySelectMissingBtn.Visibility = (summary.MissingCount > 0 && (summary.MatchedCount > 0 || summary.ConflictCount > 0))
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                VerifySelectMissingBtn.IsEnabled = !_isCopying;
            }
            if (VerifySelectConflictBtn != null)
            {
                VerifySelectConflictBtn.Content = string.Format("仅选冲突 ({0})", summary.ConflictCount);
                VerifySelectConflictBtn.Visibility = summary.ConflictCount > 0 ? Visibility.Visible : Visibility.Collapsed;
                VerifySelectConflictBtn.IsEnabled = !_isCopying;
            }
            if (VerifyFullCardBtn != null)
            {
                VerifyFullCardBtn.Content = string.Format("核对全卡 ({0})", scopeRes.TotalVisibleCount);
                VerifyFullCardBtn.ToolTip = string.Format("当前仅核对已勾选的 {0} 项；点击切换为快速核对全卡全部 {1} 个可见素材",
                    summary.TotalCount, scopeRes.TotalVisibleCount);
                VerifyFullCardBtn.Visibility = scopeRes.IsSelectedSubset ? Visibility.Visible : Visibility.Collapsed;
                VerifyFullCardBtn.IsEnabled = !_isCopying;
            }
            if (VerifyDeepShaBtn != null)
            {
                bool hasExistingToDeepCheck = summary.MatchedCount > 0 || summary.ConflictCount > 0;
                VerifyDeepShaBtn.Content = isDeep ? "重新 SHA-256" : "深度 SHA-256";
                VerifyDeepShaBtn.ToolTip = scopeRes.IsSelectedSubset
                    ? string.Format("仅对当前已选范围（{0} 项）内目标已存在文件执行全量 SHA-256 回读核验", summary.TotalCount)
                    : "对目标已存在文件执行全量 SHA-256 回读核验，100% 确认字节级无损一致";
                VerifyDeepShaBtn.Visibility = hasExistingToDeepCheck ? Visibility.Visible : Visibility.Collapsed;
                VerifyDeepShaBtn.IsEnabled = !_isCopying;
            }
            if (TargetVerifyPolicyRow != null)
            {
                bool showPolicy = !isCustomDir && (summary.MatchedCount > 0 || summary.ConflictCount > 0);
                TargetVerifyPolicyRow.Visibility = showPolicy ? Visibility.Visible : Visibility.Collapsed;
            }

            UpdateTargetVerifyPolicyVisual();
            RebuildInspectorList();
            UpdateStartButtonVisual();

            string scopeLogTag = scopeRes.IsSelectedSubset
                ? string.Format("（已选 {0}/{1}）", summary.TotalCount, scopeRes.TotalVisibleCount)
                : (scopeRes.FallbackFromZeroSelection ? "（未勾选·自动全卡）" : (scopeRes.WasForcedAllVisible ? "（全卡）" : ""));
            string logMsg = string.Format("[目标校验] {0}完成{1} -> {2}：共 {3} 项 · 已拷一致 {4} · 未拷 {5} · 冲突 {6}（耗时 {7:0.00}s）",
                modeLabel, scopeLogTag, targetDir, summary.TotalCount, summary.MatchedCount, summary.MissingCount, summary.ConflictCount, summary.ElapsedSeconds);
            AppendLog(logMsg);

            string scopeLead = scopeRes.IsSelectedSubset
                ? "已选"
                : (scopeRes.FallbackFromZeroSelection ? "当前未勾选文件，已自动核对全卡：" : (scopeRes.WasForcedAllVisible ? "全卡" : ""));
            string matchedCountNoun = scopeRes.IsSelectedSubset ? "所选" : "全部";

            if (summary.MissingCount == 0 && summary.ConflictCount == 0 && summary.ScanErrorCount == 0)
                ShowInlineToast(isDeep
                    ? string.Format("深度 SHA-256 校验完成：{0} {1} 项均已在目标目录完整一致。", matchedCountNoun, summary.MatchedCount)
                    : string.Format("快速抽样核对完成：{0} {1} 项头尾指纹一致（建议后续用深度 SHA-256 终验）。", matchedCountNoun, summary.MatchedCount), "success");
            else if (summary.ScanErrorCount > 0)
                ShowInlineToast(string.Format("{0}核对完成（目标扫描有 {1} 处读取错误）：已拷 {2} 项，未拷 {3} 项，冲突 {4} 项。",
                    scopeRes.FallbackFromZeroSelection ? "全卡" : scopeLead, summary.ScanErrorCount, summary.MatchedCount, summary.MissingCount, summary.ConflictCount), "warn");
            else if (summary.ConflictCount > 0)
                ShowInlineToast(string.Format("{0}核对完成：未拷 {1} 项，已拷 {2} 项，发现 {3} 项同名冲突！",
                    scopeRes.FallbackFromZeroSelection ? "全卡" : scopeLead, summary.MissingCount, summary.MatchedCount, summary.ConflictCount), "warn");
            else if (scopeRes.FallbackFromZeroSelection)
                ShowInlineToast(string.Format("当前未勾选文件，已自动核对全卡：已拷 {0} 项，仍有 {1} 项未拷。", summary.MatchedCount, summary.MissingCount), "info");
            else
                ShowInlineToast(string.Format("{0}核对完成：已拷 {1} 项，仍有 {2} 项未拷。", scopeLead, summary.MatchedCount, summary.MissingCount), "info");
        }

        private void OpenHistoryBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAllPopupsExcept(null);
            if (_openHistoryWindow != null)
            {
                try
                {
                    if (_openHistoryWindow.WindowState == WindowState.Minimized)
                        _openHistoryWindow.WindowState = WindowState.Normal;
                    _openHistoryWindow.Activate();
                    return;
                }
                catch { _openHistoryWindow = null; }
            }

            string resolvedTranscoder = (EnableTranscoderLinkageUi && _settings != null)
                ? TranscoderBridge.ResolveTranscoderExePath(_settings.TranscoderExePath)
                : null;
            HistoryWindow win = new HistoryWindow(
                _settings != null && _settings.DarkTheme,
                null,
                !string.IsNullOrEmpty(resolvedTranscoder),
                _settings != null ? _settings.TranscoderExePath : "",
                _settings != null ? _settings.CustomTranscodeOutDir : "",
                _settings != null && _settings.AutoStartTranscode,
                AppendLog,
                UseHistoryTargetDirectoryFromHistory,
                (_isSmokeMode || _settings == null) ? null : _settings.HistoryWindowBounds,
                delegate(WindowBoundsState nextBounds)
                {
                    if (_isSmokeMode || _isUninstallCleanupExit || _settings == null || nextBounds == null) return;
                    _settings.HistoryWindowBounds = nextBounds;
                    SettingsStore.Save(_settings);
                },
                _settings != null ? _settings.NxStudioExePath : "");
            win.Owner = this;
            _openHistoryWindow = win;
            if (CaptionHistoryBtn != null) CaptionHistoryBtn.Tag = "open";
            win.Closed += delegate
            {
                if (_openHistoryWindow == win)
                {
                    _openHistoryWindow = null;
                    if (CaptionHistoryBtn != null) CaptionHistoryBtn.Tag = null;
                }
                if (!_isClosingApp) RefreshHistoryButtonTooltip();
            };
            win.Show();
        }

        private void OpenRenamerBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isStartingIngest) return;
            if (ToolboxPopup != null) ToolboxPopup.IsOpen = false;
            if (_openRenamerWindow != null)
            {
                try
                {
                    if (_openRenamerWindow.WindowState == WindowState.Minimized)
                        _openRenamerWindow.WindowState = WindowState.Normal;
                    _openRenamerWindow.Activate();
                    return;
                }
                catch { _openRenamerWindow = null; }
            }

            RenamerWindow win = new RenamerWindow(
                _settings.DarkTheme,
                _activeSourceDir,
                !string.IsNullOrWhiteSpace(_activeProjectMainDir) ? _activeProjectMainDir : _settings.TargetRootDir,
                _settings.RecentRenamerDirs,
                _settings.FavoriteRenamerDirs,
                delegate(List<string> nextRecent, List<string> nextFavorites)
                {
                    _settings.RecentRenamerDirs = nextRecent ?? new List<string>();
                    _settings.FavoriteRenamerDirs = nextFavorites ?? new List<string>();
                    if (!_isSmokeMode && !_isUninstallCleanupExit) SettingsStore.Save(_settings);
                },
                (_isSmokeMode || _settings == null) ? null : _settings.RenamerWindowBounds,
                delegate(WindowBoundsState nextBounds)
                {
                    if (_isSmokeMode || _isUninstallCleanupExit || _settings == null || nextBounds == null) return;
                    _settings.RenamerWindowBounds = nextBounds;
                    SettingsStore.Save(_settings);
                });
            win.Owner = this;
            _openRenamerWindow = win;
            win.Closed += delegate
            {
                if (_openRenamerWindow == win) _openRenamerWindow = null;
            };
            win.Show();
        }

        private void ToggleLogBtn_Click(object sender, RoutedEventArgs e)
        {
            if (ToolboxPopup != null) ToolboxPopup.IsOpen = false;
            _settings.ShowLogPanel = !_settings.ShowLogPanel;
            if (!_isSmokeMode) SettingsStore.Save(_settings);
            SyncLogPanelState();
        }

        private void OpenUninstallAssistantBtn_Click(object sender, RoutedEventArgs e)
        {
            if (ToolboxPopup != null) ToolboxPopup.IsOpen = false;
            if (_openUninstallWindow != null)
            {
                try
                {
                    if (_openUninstallWindow.WindowState == WindowState.Minimized)
                        _openUninstallWindow.WindowState = WindowState.Normal;
                    _openUninstallWindow.Activate();
                    return;
                }
                catch { _openUninstallWindow = null; }
            }

            string selfExePath = "";
            try { selfExePath = Process.GetCurrentProcess().MainModule.FileName; } catch { }

            UninstallAssistantWindow win = new UninstallAssistantWindow(
                _settings != null && _settings.DarkTheme,
                selfExePath,
                delegate { return !_isCopying && !_isScanning && !_isVerifyingTarget && !_isStartingIngest; },
                ExecuteUninstallCleanupAndExit);
            win.Owner = this;
            _openUninstallWindow = win;
            win.Closed += delegate
            {
                if (_openUninstallWindow == win) _openUninstallWindow = null;
            };
            win.Show();
        }

        private bool ExecuteUninstallCleanupAndExit(List<string> selectedPaths, List<string> allowedRoots, bool revealExeOnExit)
        {
            if (_isCopying || _isScanning || _isVerifyingTarget || _isStartingIngest)
                return false;

            _isUninstallCleanupExit = true;

            // Cancel background thumbnail/scan/verify workers so cached files are released cleanly
            try { if (_thumbCts != null && !_thumbCts.IsCancellationRequested) _thumbCts.Cancel(); } catch { }
            try { if (_scanCts != null && !_scanCts.IsCancellationRequested) _scanCts.Cancel(); } catch { }
            try { if (_verifyTargetCts != null && !_verifyTargetCts.IsCancellationRequested) _verifyTargetCts.Cancel(); } catch { }

            // Close other owned child windows before deleting AppData so none rewrite settings/history
            FileDetailWindow det = _openDetailWindow; _openDetailWindow = null; SafeCloseWindow(det);
            RenamerWindow ren = _openRenamerWindow; _openRenamerWindow = null; SafeCloseWindow(ren);
            HistoryWindow hist = _openHistoryWindow; _openHistoryWindow = null; SafeCloseWindow(hist);
            CloseActiveConfirmWindow();

            if (selectedPaths != null && selectedPaths.Count > 0)
            {
                System.Threading.Thread.Sleep(80);
                PuddingCleanupResult res = PuddingCleanupHelper.DeleteAllowedDirectories(selectedPaths, allowedRoots);
                if (!res.AllSucceeded)
                {
                    _isUninstallCleanupExit = false;
                    string errDetail = res.Errors.Count > 0 ? string.Join("\n", res.Errors.ToArray()) : "部分文件可能正被其他程序占用。";
                    MessageBox.Show(
                        this,
                        "部分 Pudding 数据目录未能完全清理：\n\n" + errDetail + "\n\n你可以点击目录右侧定位按钮在资源管理器中手动删除。",
                        "清理未完全完成",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return false;
                }
            }

            if (revealExeOnExit)
            {
                try
                {
                    string selfExePath = Process.GetCurrentProcess().MainModule.FileName;
                    string revealMsg;
                    DriveService.RevealInExplorer(selfExePath, out revealMsg);
                }
                catch { }
            }

            // Force clean full exit (bypassing CloseBehavior=AlwaysTray and SettingsStore.Save)
            _isExplicitExit = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(delegate
            {
                Close();
            }));
            return true;
        }

        private void CopyLogBtn_Click(object sender, RoutedEventArgs e)
        {
            string text = LogTextBox != null ? LogTextBox.Text : "";
            if (string.IsNullOrWhiteSpace(text)) return;
            try
            {
                Clipboard.SetText(text);
                if (CopyLogBtn != null)
                {
                    CopyLogBtn.Content = "已复制";
                    Task.Delay(1200).ContinueWith(delegate
                    {
                        if (_isClosingApp) return;
                        try
                        {
                            Dispatcher.BeginInvoke(new Action(delegate
                            {
                                if (CopyLogBtn != null) CopyLogBtn.Content = "复制日志";
                            }));
                        }
                        catch { }
                    });
                }
            }
            catch { }
        }

        private void ClearLogBtn_Click(object sender, RoutedEventArgs e)
        {
            if (LogTextBox != null) LogTextBox.Clear();
            _logLineCount = 0;
            if (LatestLogLineText != null) LatestLogLineText.Text = "日志已清空。";
        }

        private void SyncLogPanelState()
        {
            bool visible = _settings != null && _settings.ShowLogPanel;
            if (LogDrawer != null)
                LogDrawer.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (InspectorCard != null)
                InspectorCard.Margin = visible ? new Thickness(0, 0, 0, 6) : new Thickness(0);
            if (ToolboxLogActiveDot != null)
                ToolboxLogActiveDot.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (ToolboxLogHintText != null)
            {
                ToolboxLogHintText.Text = visible ? "已开启" : "Ctrl+L";
                ToolboxLogHintText.SetResourceReference(TextBlock.ForegroundProperty, visible ? "AccentBrush" : "TextMutedBrush");
            }
        }

        private static void SetSelectablePillState(Button btn, bool active)
        {
            if (btn == null) return;
            if (active)
            {
                btn.SetResourceReference(Control.BackgroundProperty, "InfoBgBrush");
                btn.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
                btn.SetResourceReference(Control.ForegroundProperty, "InfoFgBrush");
                btn.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                btn.ClearValue(Control.BackgroundProperty);
                btn.ClearValue(Control.BorderBrushProperty);
                btn.ClearValue(Control.ForegroundProperty);
                btn.ClearValue(Control.FontWeightProperty);
            }
        }

        private void AppendLog(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            string line = string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, message);
            if (LatestLogLineText != null) LatestLogLineText.Text = line;
            if (LogTextBox != null)
            {
                LogTextBox.AppendText(line + Environment.NewLine);
                _logLineCount++;
                if (_logLineCount > MaxLogLines)
                {
                    string text = LogTextBox.Text;
                    int linesToDrop = _logLineCount - TrimLogLinesTo;
                    int cutIdx = 0;
                    int dropped = 0;
                    while (dropped < linesToDrop && cutIdx < text.Length)
                    {
                        int nl = text.IndexOf('\n', cutIdx);
                        if (nl < 0) break;
                        cutIdx = nl + 1;
                        dropped++;
                    }
                    if (cutIdx > 0 && cutIdx < text.Length)
                    {
                        LogTextBox.Text = text.Substring(cutIdx);
                        _logLineCount -= dropped;
                    }
                }
                LogTextBox.ScrollToEnd();
            }
        }

    }
}
