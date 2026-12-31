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
        // Load & Save Settings
        // ------------------------------------------------------------
        private void LoadSettingsIntoUi()
        {
            _isLoadingUi = true;
            try
            {
                // Always start in By-Date mode on launch to avoid accidentally dumping new shoots into yesterday's direct folder
                _isDirectTargetMode = false;
                TargetRootBox.Text = _settings.TargetRootDir ?? "";
                if (SecondaryRootBox != null)
                    SecondaryRootBox.Text = _settings.SecondaryRootDir ?? "";
                if (EnableSecondaryBackupCheck != null)
                    EnableSecondaryBackupCheck.IsChecked = _settings.EnableSecondaryBackup;
                SyncSecondaryBackupVisibility();
                SyncTargetDirModeUi();
                LocationBox.Text = _settings.LastLocationText ?? "";
                UpdateSourceBarDisplay();
                if (InspectorSearchPlaceholder != null)
                    InspectorSearchPlaceholder.Visibility = Visibility.Visible;
                ShootDatePicker.SelectedDate = DateTime.Today;
                SyncDateStyleUi(_settings.DateFormatStyle);
                string normWriteMode = IngestSettings.NormalizeWriteVerifyMode(_settings.WriteVerifyMode);
                bool isBufferedWrite = string.Equals(normWriteMode, "buffered", StringComparison.OrdinalIgnoreCase);
                if (WriteModeStrictRadio != null) WriteModeStrictRadio.IsChecked = !isBufferedWrite;
                if (WriteModeBufferedRadio != null) WriteModeBufferedRadio.IsChecked = isBufferedWrite;
                if (ExportMhlCsvCheck != null)
                    ExportMhlCsvCheck.IsChecked = _settings.ExportMhlCsv;
                UpdateInspectorSortUi();

                _settings.InspectorViewMode = IngestSettings.NormalizeViewMode(_settings.InspectorViewMode);
                bool isSmall = string.Equals(_settings.InspectorViewMode, "small", StringComparison.OrdinalIgnoreCase);
                bool isList = string.Equals(_settings.InspectorViewMode, "list", StringComparison.OrdinalIgnoreCase);
                if (ViewModeGridRadio != null) ViewModeGridRadio.IsChecked = (!isSmall && !isList);
                if (ViewModeSmallRadio != null) ViewModeSmallRadio.IsChecked = isSmall;
                if (ViewModeListRadio != null) ViewModeListRadio.IsChecked = isList;
                UpdateInspectorViewModeVisual();

                GroupPixelShiftToggle.IsChecked = _settings.GroupPixelShift;
                GroupFocusShiftToggle.IsChecked = _settings.GroupFocusShift;
                MergeRawJpgToggle.IsChecked = _settings.MergeRawJpg;
                SeparateNevProxyToggle.IsChecked = _settings.SeparateNevProxy;
                SeparateR3dProxyToggle.IsChecked = _settings.SeparateR3dProxy;
                if (SplitByShootDateToggle != null)
                    SplitByShootDateToggle.IsChecked = _settings.SplitByShootDate;
                SyncMultiSourceSplitUi(_settings.MultiSourceSplitMode);

                AutoLaunchTranscoderToggle.IsChecked = _settings.AutoLaunchTranscoder;
                AutoStartTranscodeCheck.IsChecked = _settings.AutoStartTranscode;
                AutoStartTranscodeCheck.IsEnabled = _settings.AutoLaunchTranscoder;
                SyncTranscoderLinkageDetailsVisibility();

                bool isCut = string.Equals(_settings.Mode, "cut", StringComparison.OrdinalIgnoreCase);
                ModeCopyRadio.IsChecked = !isCut;
                ModeCutRadio.IsChecked = isCut;
                UpdateStartButtonVisual();

                int cb = _settings.CloseBehavior;
                if (cb != 0 && cb != 1 && cb != 2) cb = 2;
                if (CloseTrayWhenCopyingRadio != null) CloseTrayWhenCopyingRadio.IsChecked = (cb == 2);
                if (CloseAlwaysTrayRadio != null) CloseAlwaysTrayRadio.IsChecked = (cb == 1);
                if (CloseExitRadio != null) CloseExitRadio.IsChecked = (cb == 0);
                if (HideEmptyCategoryCardsToggle != null)
                    HideEmptyCategoryCardsToggle.IsChecked = _settings.HideEmptyCategoryCards;
                if (HideOtherCategoryCardToggle != null)
                    HideOtherCategoryCardToggle.IsChecked = _settings.HideOtherCategoryCard;
                if (PreventSleepToggle != null)
                    PreventSleepToggle.IsChecked = _settings.PreventSystemSleep;
                if (PromptNewCardToggle != null)
                    PromptNewCardToggle.IsChecked = _settings.PromptOnNewCardInserted;
                if (KeepProtectedOnCutToggle != null)
                    KeepProtectedOnCutToggle.IsChecked = _settings.KeepProtectedOnCut;
                if (PlayCompletionSoundToggle != null)
                    PlayCompletionSoundToggle.IsChecked = _settings.PlayCompletionSound;
                if (SyncPairedSelectionCheck != null)
                    SyncPairedSelectionCheck.IsChecked = _settings.SyncPairedSelection;
                _settings.ThumbnailFitMode = IngestSettings.NormalizeThumbnailFitMode(_settings.ThumbnailFitMode);
                bool isCoverFit = string.Equals(_settings.ThumbnailFitMode, "cover", StringComparison.OrdinalIgnoreCase);
                if (ThumbFitContainRadio != null) ThumbFitContainRadio.IsChecked = !isCoverFit;
                if (ThumbFitCoverRadio != null) ThumbFitCoverRadio.IsChecked = isCoverFit;
                ApplyThumbnailFitModeVisual();

                _settings.ThumbnailAspectRatio = IngestSettings.NormalizeThumbnailAspectRatio(_settings.ThumbnailAspectRatio);
                ApplyThumbnailAspectRatioVisual();
                ApplyPureImageModeVisual();

                if (_settings.RecentTargetRootDirs == null)
                    _settings.RecentTargetRootDirs = new List<string>();
                if (_settings.RecentTargetRootDirs.Count == 0 && !string.IsNullOrWhiteSpace(_settings.TargetRootDir))
                    _settings.RecentTargetRootDirs = IngestSettings.RecordRecentDirectory(_settings.RecentTargetRootDirs, _settings.TargetRootDir, IngestSettings.MaxRecentTargetDirs);
                if (_settings.RecentSecondaryRootDirs == null)
                    _settings.RecentSecondaryRootDirs = new List<string>();
                if (_settings.RecentSecondaryRootDirs.Count == 0 && !string.IsNullOrWhiteSpace(_settings.SecondaryRootDir))
                    _settings.RecentSecondaryRootDirs = IngestSettings.RecordRecentDirectory(_settings.RecentSecondaryRootDirs, _settings.SecondaryRootDir, IngestSettings.MaxRecentTargetDirs);
                if (_settings.RecentDirectTargetDirs == null)
                    _settings.RecentDirectTargetDirs = new List<string>();
                if (_settings.RecentDirectTargetDirs.Count == 0 && !string.IsNullOrWhiteSpace(_settings.DirectTargetDir))
                    _settings.RecentDirectTargetDirs = IngestSettings.RecordRecentDirectory(_settings.RecentDirectTargetDirs, _settings.DirectTargetDir, IngestSettings.MaxRecentTargetDirs);
                if (_settings.RecentDirectSecondaryDirs == null)
                    _settings.RecentDirectSecondaryDirs = new List<string>();
                if (_settings.RecentDirectSecondaryDirs.Count == 0 && !string.IsNullOrWhiteSpace(_settings.DirectSecondaryDir))
                    _settings.RecentDirectSecondaryDirs = IngestSettings.RecordRecentDirectory(_settings.RecentDirectSecondaryDirs, _settings.DirectSecondaryDir, IngestSettings.MaxRecentTargetDirs);
                UpdateRecentDirsButtonVisibility();
                SyncLogPanelState();
            }
            finally
            {
                _isLoadingUi = false;
            }
        }

        private void ReadRulesFromUi()
        {
            _settings.GroupPixelShift = GroupPixelShiftToggle.IsChecked == true;
            _settings.GroupFocusShift = GroupFocusShiftToggle.IsChecked == true;
            _settings.MergeRawJpg = MergeRawJpgToggle.IsChecked == true;
            _settings.SeparateNevProxy = SeparateNevProxyToggle.IsChecked == true;
            _settings.SeparateR3dProxy = SeparateR3dProxyToggle.IsChecked == true;
            if (SplitByShootDateToggle != null)
                _settings.SplitByShootDate = SplitByShootDateToggle.IsChecked == true;
            _settings.MultiSourceSplitMode = ReadMultiSourceSplitModeFromUi();
            _settings.AutoLaunchTranscoder = AutoLaunchTranscoderToggle.IsChecked == true;
            _settings.AutoStartTranscode = AutoStartTranscodeCheck.IsChecked == true;
            AutoStartTranscodeCheck.IsEnabled = _settings.AutoLaunchTranscoder;
            SyncTranscoderLinkageDetailsVisibility();
        }

        private void SyncTranscoderLinkageDetailsVisibility()
        {
            if (TranscoderLinkageDetailsPanel == null) return;
            bool expanded = AutoLaunchTranscoderToggle != null && AutoLaunchTranscoderToggle.IsChecked == true;
            TranscoderLinkageDetailsPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool? _lastPreviewShouldSplitByCamera;

        private void SyncMultiSourceSplitUi(string mode)
        {
            string norm = IngestSettings.NormalizeMultiSourceSplitMode(mode);
            bool prev = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                if (MultiSplitNoneRadio != null) MultiSplitNoneRadio.IsChecked = (norm == "none");
                if (MultiSplitCameraRadio != null) MultiSplitCameraRadio.IsChecked = (norm == "camera");
                if (MultiSplitCardRadio != null) MultiSplitCardRadio.IsChecked = (norm == "card");
                if (SplitByCameraModelToggle != null) SplitByCameraModelToggle.IsChecked = (norm == "camera");
            }
            finally
            {
                _isLoadingUi = prev;
            }
        }

        private string ReadMultiSourceSplitModeFromUi()
        {
            if (MultiSplitNoneRadio != null && MultiSplitNoneRadio.IsChecked == true) return "none";
            if (MultiSplitCardRadio != null && MultiSplitCardRadio.IsChecked == true) return "card";
            return "camera";
        }

        private void SplitByCameraModelToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            bool enableSplit = (SplitByCameraModelToggle != null && SplitByCameraModelToggle.IsChecked == true);
            string nextMode = enableSplit ? "camera" : "none";
            _settings.MultiSourceSplitMode = nextMode;
            SyncMultiSourceSplitUi(nextMode);
            if (!_isSmokeMode) SettingsStore.Save(_settings);

            IngestRules rules = BuildEffectiveIngestRules();
            if (_allItems != null)
            {
                foreach (MediaItem it in _allItems)
                    it.RefreshRelativePathPreview(rules);
            }
            _lastPreviewShouldSplitByCamera = rules.ShouldSplitByCamera;
            ClearTargetVerifyStateAndBanner(false);
            UpdateTargetPreviews();
        }

        private void MultiSourceSplitRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _settings == null) return;
            string nextMode = ReadMultiSourceSplitModeFromUi();
            _settings.MultiSourceSplitMode = nextMode;
            SyncMultiSourceSplitUi(nextMode);
            if (!_isSmokeMode) SettingsStore.Save(_settings);

            IngestRules rules = BuildEffectiveIngestRules();
            if (_allItems != null)
            {
                foreach (MediaItem it in _allItems)
                    it.RefreshRelativePathPreview(rules);
            }
            _lastPreviewShouldSplitByCamera = rules.ShouldSplitByCamera;
            ClearTargetVerifyStateAndBanner(false);
            UpdateTargetPreviews();
        }

        private void UpdateMultiCameraSplitControlVisibility()
        {
            int srcCount = _activeSources != null ? _activeSources.Count : 0;
            bool showMultiCard = srcCount >= 2;
            int totalDetectedCams = MediaScanner.CountDistinctCameraModels(_allItems, false, IsOtherCategoryHidden());
            bool showSingleMultiCam = !showMultiCard && totalDetectedCams >= 2;

            if (MultiCardStrategyPanel != null)
                MultiCardStrategyPanel.Visibility = showMultiCard ? Visibility.Visible : Visibility.Collapsed;
            if (SingleSourceSplitByCameraRow != null)
                SingleSourceSplitByCameraRow.Visibility = showSingleMultiCam ? Visibility.Visible : Visibility.Collapsed;
            UpdateLeftScrollFadeVisibility();
        }

        private IngestRules BuildEffectiveIngestRules()
        {
            IngestRules r = _settings != null ? _settings.ToRules() : new IngestRules();
            r.ActiveSourceCount = _activeSources != null ? _activeSources.Count : 0;
            // Count distinct cameras across actually SELECTED visible items so choosing only 1 camera
            // out of a multi-camera folder stays flat and updates target preview accurately.
            r.ActiveDistinctCameraCount = MediaScanner.CountDistinctCameraModels(_allItems, true, IsOtherCategoryHidden());
            r.DuplicatePolicy = _activeDuplicatePolicy;
            return r;
        }

        private List<string> GetActiveSourcePaths()
        {
            List<string> paths = new List<string>();
            if (_activeSources != null && _activeSources.Count > 0)
            {
                foreach (IngestSourceEntry s in _activeSources)
                {
                    if (s != null && !string.IsNullOrWhiteSpace(s.RootPath))
                        paths.Add(s.RootPath);
                }
            }
            else if (!string.IsNullOrWhiteSpace(_activeSourceDir))
            {
                paths.Add(_activeSourceDir);
            }
            return paths;
        }

        private string GetActiveSourcesSummaryForLog()
        {
            if (_activeSources == null || _activeSources.Count == 0)
                return _activeSourceDir ?? "";
            if (_activeSources.Count == 1)
                return _activeSources[0].RootPath ?? "";
            List<string> parts = new List<string>();
            foreach (IngestSourceEntry s in _activeSources)
                parts.Add(s.DisplayLabel);
            return string.Format("{0} 源 ({1})", _activeSources.Count, string.Join(" + ", parts.ToArray()));
        }

        // ------------------------------------------------------------
        // Drives & Source Card Discovery (Multi-Source Aware, Non-Blocking Async Polling)
        // ------------------------------------------------------------
        private void RefreshDrivesList(bool forceSelect)
        {
            List<DriveSourceInfo> latest = DriveService.GetAvailableDrives();
            ApplyRefreshedDrivesList(latest, forceSelect, null);
        }

        private async void RefreshDrivesListAsync(bool forceSelect)
        {
            if (_isClosingApp) return;
            if (Interlocked.CompareExchange(ref _isRefreshingDrivesFlag, 1, 0) != 0)
                return;

            List<string> activeSnapshot = GetActiveSourcePaths();
            try
            {
                List<DriveSourceInfo> latest = null;
                List<string> disconnectedSources = null;
                await Task.Run(delegate
                {
                    latest = DriveService.GetAvailableDrives();
                    if (activeSnapshot != null && activeSnapshot.Count > 0)
                    {
                        bool unusedSwapped;
                        List<string> eval = DriveService.EvaluateDisconnectedActiveSources(
                            activeSnapshot, latest, null, out unusedSwapped, null, null);
                        if (eval.Count > 0)
                            disconnectedSources = eval;
                    }
                });

                if (_isClosingApp || latest == null) return;
                ApplyRefreshedDrivesList(latest, forceSelect, disconnectedSources);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _isRefreshingDrivesFlag, 0);
            }
        }

        private void ApplyRefreshedDrivesList(List<DriveSourceInfo> latest, bool forceSelect, List<string> precomputedDisconnected)
        {
            if (latest == null) return;
            StringBuilder sig = new StringBuilder();
            foreach (DriveSourceInfo d in latest)
            {
                sig.Append(d.Path).Append('|').Append(d.VolumeSerialNumber).Append('|').Append(d.TotalBytes)
                   .Append('|').Append(d.FreeBytes).Append('|').Append(d.VolumeName ?? "").Append('|').Append(d.HasNikonMedia).Append(';');
            }
            string newSig = sig.ToString();
            if (!forceSelect && newSig == _driveSignature) return;

            _driveSignature = newSig;
            List<DriveSourceInfo> prevDrives = _drives;
            _drives = latest;

            // Prune session archive status for any non-network drive letter that is no longer connected OR whose VolumeSerialNumber changed!
            HashSet<string> mountedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> networkRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> changedSerialRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DriveSourceInfo d in latest)
            {
                string rk = NormalizeDriveRootKey(d != null ? d.Path : null);
                if (!string.IsNullOrEmpty(rk))
                {
                    mountedRoots.Add(rk);
                    if (d.IsNetworkDrive)
                    {
                        networkRoots.Add(rk);
                    }
                    else
                    {
                        uint prevSerial;
                        if (d.VolumeSerialNumber != 0 && _driveSerialByRoot.TryGetValue(rk, out prevSerial) && prevSerial != 0 && prevSerial != d.VolumeSerialNumber)
                            changedSerialRoots.Add(rk);
                        if (d.VolumeSerialNumber != 0)
                            _driveSerialByRoot[rk] = d.VolumeSerialNumber;
                    }
                }
            }
            if (_sessionCardArchiveStatuses.Count > 0 || _loadedCardHistoryMatches.Count > 0)
            {
                List<string> staleKeys = new List<string>();
                foreach (string k in _sessionCardArchiveStatuses.Keys)
                {
                    if (networkRoots.Contains(k) || DriveService.IsNetworkOrUncPath(k)) continue;
                    if (!mountedRoots.Contains(k) || changedSerialRoots.Contains(k)) staleKeys.Add(k);
                }
                foreach (string k in staleKeys) _sessionCardArchiveStatuses.Remove(k);

                staleKeys.Clear();
                foreach (string k in _loadedCardHistoryMatches.Keys)
                {
                    if (networkRoots.Contains(k) || DriveService.IsNetworkOrUncPath(k)) continue;
                    if (!mountedRoots.Contains(k) || changedSerialRoots.Contains(k)) staleKeys.Add(k);
                }
                foreach (string k in staleKeys) _loadedCardHistoryMatches.Remove(k);
            }
            if (changedSerialRoots.Count > 0 && _dismissedNewDrivePaths.Count > 0)
            {
                foreach (string swappedRoot in changedSerialRoots)
                    _dismissedNewDrivePaths.Remove(swappedRoot);
            }

            if (SourcePickerPopup != null && SourcePickerPopup.IsOpen)
                RebuildSourcePickerPopupContent();
            UpdateSourceBarDisplay(true);
            UpdateEjectButtonState();

            if (!_isCopying && !_isScanning && _activeSources != null && _activeSources.Count > 0)
            {
                List<string> disconnected = new List<string>();
                HashSet<string> disconnectedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool anySerialSwapped = false;
                if (precomputedDisconnected != null)
                {
                    HashSet<string> activeNow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (IngestSourceEntry s in _activeSources)
                        activeNow.Add(IngestSourceEntry.NormalizeSourceKey(s.RootPath));
                    foreach (string dp in precomputedDisconnected)
                    {
                        if (DriveService.IsNetworkOrUncPath(dp)) continue;
                        string nk = IngestSourceEntry.NormalizeSourceKey(dp);
                        if (activeNow.Contains(nk) && disconnectedKeys.Add(nk))
                            disconnected.Add(dp);
                    }
                    foreach (IngestSourceEntry s in _activeSources)
                    {
                        if (DriveService.IsNetworkOrUncPath(s.RootPath)) continue;
                        string rk = NormalizeDriveRootKey(s.RootPath);
                        if (!string.IsNullOrEmpty(rk) && !networkRoots.Contains(rk) && changedSerialRoots.Contains(rk))
                        {
                            anySerialSwapped = true;
                            string nk = IngestSourceEntry.NormalizeSourceKey(s.RootPath);
                            if (disconnectedKeys.Add(nk))
                                disconnected.Add(s.RootPath);
                        }
                    }
                }
                else
                {
                    disconnected = DriveService.EvaluateDisconnectedActiveSources(
                        GetActiveSourcePaths(), latest, changedSerialRoots, out anySerialSwapped, null, null);
                }
                if (disconnected.Count > 0)
                {
                    string reasonTag = anySerialSwapped ? "[热换卡检测] 检测到同盘符已更换存储卡，已重置旧卡列表：" : "[热拔出检测] 原存储卡或源目录已离线，已自动重置列表：";
                    if (disconnected.Count >= _activeSources.Count)
                    {
                        ClearSelectedSource();
                        AppendLog(reasonTag + string.Join(" / ", disconnected.ToArray()));
                    }
                    else
                    {
                        foreach (string gone in disconnected)
                            RemoveSingleActiveSource(gone, true);
                        AppendLog((anySerialSwapped ? "[热换卡检测] 已自动移除旧存储卡来源：" : "[热拔出检测] 已自动移除离线存储卡：") + string.Join(" / ", disconnected.ToArray()));
                    }
                }
            }

            if (_hasDriveBaseline)
            {
                HandleHotPlugDriveChanges(prevDrives, latest);
                if (IsVisible && !_isCopying && !_isScanning && !_isVerifyingTarget && !_isStartingIngest && !_isClosingApp)
                    RefreshTargetPreviewLiveAsync(false);
            }
            else
            {
                _hasDriveBaseline = true;
            }
        }

        private void ShowStartupDetectedCardsPrompt(List<DriveSourceInfo> detectedDrives)
        {
            List<DriveSourceInfo> startupCards = DriveService.SelectStartupPromptDrives(detectedDrives);
            if (startupCards == null || startupCards.Count == 0)
                return;

            _pendingPromptedDrives = startupCards;
            _isStartupCardPrompt = true;
            string summary = RenderNewCardPromptBanner();
            if (!string.IsNullOrEmpty(summary))
            {
                AppendLog("[启动检测] " + summary + "（已关闭启动自动扫盘，点击提示栏或素材源地址栏即可手动扫描）");
            }
        }

        private void HandleHotPlugDriveChanges(List<DriveSourceInfo> prevDrives, List<DriveSourceInfo> currentDrives)
        {
            List<DriveSourceInfo> newlyInserted = DriveService.DetectNewlyInsertedRemovableDrives(prevDrives, currentDrives);

            int addedCount;
            _pendingPromptedDrives = DriveService.MergePendingHotPlugDrives(
                _pendingPromptedDrives,
                (_settings != null && _settings.PromptOnNewCardInserted && !_isCopying && !_isScanning && !_isSmokeMode)
                    ? newlyInserted
                    : null,
                currentDrives,
                GetActiveSourcePaths(),
                _dismissedNewDrivePaths,
                out addedCount);

            if (_pendingPromptedDrives.Count == 0)
            {
                HideNewCardPromptBanner();
                return;
            }

            if (addedCount > 0)
                _isStartupCardPrompt = false;

            bool allowPrompt = _isStartupCardPrompt || (_settings != null && _settings.PromptOnNewCardInserted);
            if (!allowPrompt || _isCopying || _isScanning || _isSmokeMode)
            {
                if (NewCardPromptBanner != null) NewCardPromptBanner.Visibility = Visibility.Collapsed;
                return;
            }

            string bannerSummary = RenderNewCardPromptBanner();
            if (addedCount > 0 && !string.IsNullOrEmpty(bannerSummary))
            {
                AppendLog("[热插拔检测] " + bannerSummary);
                if (!IsVisible && _trayIcon != null)
                {
                    try
                    {
                        _trayIcon.ShowBalloonTip(4000, "Pudding 检测到新存储卡",
                            bannerSummary + "，点击托盘恢复窗口即可一键加入或扫描。",
                            System.Windows.Forms.ToolTipIcon.Info);
                    }
                    catch { }
                }
            }
        }

        private string RenderNewCardPromptBanner()
        {
            if (_pendingPromptedDrives == null || _pendingPromptedDrives.Count == 0)
            {
                HideNewCardPromptBanner();
                return "";
            }

            bool hasExistingSources = _activeSources != null && _activeSources.Count > 0;
            string prefixWord = _isStartupCardPrompt ? "已接入" : "新";
            string msg;
            string tip = null;

            if (_pendingPromptedDrives.Count == 1)
            {
                DriveSourceInfo pick = _pendingPromptedDrives[0];
                string letter = (pick.Path ?? "").TrimEnd('\\', '/');
                string vol = string.IsNullOrWhiteSpace(pick.VolumeName) ? "存储卡" : pick.VolumeName;
                string badge = pick.HasNikonMedia ? " [NIKON/DCIM]" : "";
                msg = string.Format("检测到{0}{1}：{2} {3}{4}（可用 {5}）",
                    prefixWord,
                    pick.HasNikonMedia ? "相机存储卡" : "存储卡",
                    letter,
                    vol,
                    badge,
                    FormatUtilities.FormatBytes(pick.FreeBytes));

                if (AddPromptedNewCardBtn != null)
                {
                    AddPromptedNewCardBtn.Content = "加入当前扫描";
                    AddPromptedNewCardBtn.Visibility = hasExistingSources ? Visibility.Visible : Visibility.Collapsed;
                }
                if (ScanPromptedNewCardBtn != null)
                {
                    ScanPromptedNewCardBtn.Content = hasExistingSources ? "仅扫此卡" : "立即扫描";
                    ScanPromptedNewCardBtn.Style = TryFindResource(hasExistingSources ? "FluentButtonStyle" : "FluentAccentButtonStyle") as Style;
                }
            }
            else
            {
                int n = _pendingPromptedDrives.Count;
                List<string> shortNames = new List<string>();
                List<string> tipLines = new List<string>();
                long totalFree = 0;
                for (int i = 0; i < n; i++)
                {
                    DriveSourceInfo d = _pendingPromptedDrives[i];
                    string letter = (d.Path ?? "").TrimEnd('\\', '/');
                    string vol = string.IsNullOrWhiteSpace(d.VolumeName) ? "存储卡" : d.VolumeName.Trim();
                    totalFree += Math.Max(0, d.FreeBytes);
                    if (i < 3)
                        shortNames.Add(string.Format("{0} {1}", letter, vol));
                    tipLines.Add(string.Format("• {0} {1}{2}（可用 {3}）",
                        letter, vol, d.HasNikonMedia ? " [NIKON/DCIM]" : "", FormatUtilities.FormatBytes(d.FreeBytes)));
                }
                string joinedNames = string.Join(" + ", shortNames.ToArray());
                if (n > 3) joinedNames = joinedNames + string.Format(" 等 {0} 张", n);
                msg = string.Format("检测到 {0} 张{1}存储卡：{2}（共可用 {3}）",
                    n, prefixWord, joinedNames, FormatUtilities.FormatBytes(totalFree));
                tip = string.Join("\n", tipLines.ToArray());

                if (AddPromptedNewCardBtn != null)
                {
                    AddPromptedNewCardBtn.Content = string.Format("全部加入扫描 ({0})", n);
                    AddPromptedNewCardBtn.Visibility = hasExistingSources ? Visibility.Visible : Visibility.Collapsed;
                }
                if (ScanPromptedNewCardBtn != null)
                {
                    ScanPromptedNewCardBtn.Content = hasExistingSources
                        ? string.Format("仅扫这 {0} 张卡", n)
                        : string.Format("全部立即扫描 ({0})", n);
                    ScanPromptedNewCardBtn.Style = TryFindResource(hasExistingSources ? "FluentButtonStyle" : "FluentAccentButtonStyle") as Style;
                }
            }

            if (NewCardPromptText != null)
            {
                NewCardPromptText.Text = msg;
                NewCardPromptText.ToolTip = tip;
            }
            if (NewCardPromptBanner != null)
                NewCardPromptBanner.Visibility = Visibility.Visible;
            return msg;
        }

        private void HideNewCardPromptBanner()
        {
            _isStartupCardPrompt = false;
            if (_pendingPromptedDrives != null)
                _pendingPromptedDrives.Clear();
            if (NewCardPromptBanner != null)
                NewCardPromptBanner.Visibility = Visibility.Collapsed;
        }

        private void AddPromptedNewCardBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isScanning) return;
            List<DriveSourceInfo> targets = new List<DriveSourceInfo>(_pendingPromptedDrives);
            HideNewCardPromptBanner();
            if (targets.Count == 0) return;

            List<string> validNew = new List<string>();
            foreach (DriveSourceInfo t in targets)
            {
                if (t != null && !string.IsNullOrEmpty(t.Path) && Directory.Exists(t.Path))
                    validNew.Add(t.Path);
            }
            if (validNew.Count == 0)
            {
                ShowInlineToast("检测到的存储卡已拔出或不可访问。", "warn");
                RefreshDrivesListAsync(true);
                return;
            }

            MergeAndScanAppendedSources(validNew);
        }

        private void ScanPromptedNewCardBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isScanning) return;
            List<DriveSourceInfo> targets = new List<DriveSourceInfo>(_pendingPromptedDrives);
            HideNewCardPromptBanner();
            if (targets.Count == 0) return;

            List<string> validNew = new List<string>();
            foreach (DriveSourceInfo t in targets)
            {
                if (t != null && !string.IsNullOrEmpty(t.Path) && Directory.Exists(t.Path))
                    validNew.Add(t.Path);
            }
            if (validNew.Count == 0)
            {
                ShowInlineToast("检测到的存储卡已拔出或不可访问。", "warn");
                RefreshDrivesListAsync(true);
                return;
            }
            SetActiveSourcesAndScan(validNew);
        }

        private void DismissNewCardPromptBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingPromptedDrives != null)
            {
                foreach (DriveSourceInfo d in _pendingPromptedDrives)
                {
                    if (d != null && !string.IsNullOrEmpty(d.Path))
                        _dismissedNewDrivePaths.Add(d.Path.TrimEnd('\\', '/'));
                }
            }
            HideNewCardPromptBanner();
        }

        private void SourcePickerBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleSourcePickerPopup();
        }

        private void ToggleSourcePickerPopup()
        {
            if (_isCopying || SourcePickerPopup == null) return;
            CloseAllPopupsExcept(SourcePickerPopup);

            if (SourcePickerPopup.IsOpen)
            {
                SourcePickerPopup.IsOpen = false;
                return;
            }
            if ((DateTime.UtcNow - _sourcePickerPopupClosedUtc).TotalMilliseconds < 220)
                return;

            _pendingSourcePickerPaths = GetActiveSourcePaths();
            _sourcePickerDirty = false;
            RebuildSourcePickerPopupContent();
            UpdateSourcePickerPopupOffset();
            if (SourcePathSplitBorder != null)
                SourcePathSplitBorder.Tag = "open";
            SourcePickerPopup.IsOpen = true;
        }

        private void SourcePickerPopup_Closed(object sender, EventArgs e)
        {
            _sourcePickerPopupClosedUtc = DateTime.UtcNow;
            if (SourcePathSplitBorder != null)
                SourcePathSplitBorder.Tag = null;
            if (_sourcePickerDirty && !_isCopying)
            {
                _sourcePickerDirty = false;
                ApplyPendingSourcePickerSelection();
            }
        }

        private void SourcePickerApplyBtn_Click(object sender, RoutedEventArgs e)
        {
            _sourcePickerDirty = false;
            if (SourcePickerPopup != null) SourcePickerPopup.IsOpen = false;
            ApplyPendingSourcePickerSelection();
        }

        private void ApplyPendingSourcePickerSelection()
        {
            if (_pendingSourcePickerPaths == null || _pendingSourcePickerPaths.Count == 0)
            {
                ClearSelectedSource();
                return;
            }
            List<string> current = GetActiveSourcePaths();
            if (ArePathListsEqual(current, _pendingSourcePickerPaths))
                return;
            SetActiveSourcesAndScan(_pendingSourcePickerPaths);
        }

        private static bool ArePathListsEqual(IList<string> a, IList<string> b)
        {
            int ca = a != null ? a.Count : 0;
            int cb = b != null ? b.Count : 0;
            if (ca != cb) return false;
            HashSet<string> sa = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ca; i++) sa.Add(IngestSourceEntry.NormalizeSourceKey(a[i]));
            for (int i = 0; i < cb; i++)
            {
                if (!sa.Contains(IngestSourceEntry.NormalizeSourceKey(b[i])))
                    return false;
            }
            return true;
        }

        private void UpdateSourcePickerApplyButton()
        {
            if (SourcePickerApplyBtn == null) return;
            List<string> cur = GetActiveSourcePaths();
            bool changed = !ArePathListsEqual(cur, _pendingSourcePickerPaths);
            _sourcePickerDirty = changed;
            if (!changed)
            {
                SourcePickerApplyBtn.Visibility = Visibility.Collapsed;
                return;
            }
            int cnt = _pendingSourcePickerPaths != null ? _pendingSourcePickerPaths.Count : 0;
            SourcePickerApplyBtn.Content = cnt == 0 ? "清空素材源" : string.Format("确认加载 ({0})", cnt);
            SourcePickerApplyBtn.Visibility = Visibility.Visible;
        }

        private void RebuildSourcePickerPopupContent()
        {
            if (SourcePickerListPanel == null) return;
            SourcePickerListPanel.Children.Clear();

            HashSet<string> pendingSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (_pendingSourcePickerPaths != null)
            {
                foreach (string p in _pendingSourcePickerPaths)
                {
                    string nk = IngestSourceEntry.NormalizeSourceKey(p);
                    if (!string.IsNullOrEmpty(nk)) pendingSet.Add(nk);
                }
            }

            List<DriveSourceInfo> removableCards = GetRemovableDrivesSnapshot();
            if (SourcePickerSelectAllCardsBtn != null)
            {
                if (removableCards.Count >= 2)
                {
                    SourcePickerSelectAllCardsBtn.Content = string.Format("全选存储卡 ({0})", removableCards.Count);
                    SourcePickerSelectAllCardsBtn.Visibility = Visibility.Visible;
                }
                else
                {
                    SourcePickerSelectAllCardsBtn.Visibility = Visibility.Collapsed;
                }
            }

            Style chkStyle = TryFindResource("FluentCheckBoxStyle") as Style;
            Style rowBtnStyle = TryFindResource("FluentMenuItemButtonStyle") as Style;
            HashSet<string> listedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (_drives != null && _drives.Count > 0)
            {
                foreach (DriveSourceInfo drv in _drives)
                {
                    if (drv == null || string.IsNullOrWhiteSpace(drv.Path)) continue;
                    string normKey = IngestSourceEntry.NormalizeSourceKey(drv.Path);
                    listedKeys.Add(normKey);
                    string capturedPath = normKey;
                    bool isChecked = pendingSet.Contains(normKey);

                    Grid rowGrid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    CheckBox cb = new CheckBox
                    {
                        Style = chkStyle,
                        IsChecked = isChecked,
                        Focusable = false,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(4, 0, 4, 0),
                        ToolTip = "勾选以多卡同时读取"
                    };
                    cb.Click += delegate
                    {
                        bool nowChecked = cb.IsChecked == true;
                        TogglePendingSourcePath(capturedPath, nowChecked);
                    };

                    Button labelBtn = new Button
                    {
                        Style = rowBtnStyle,
                        Padding = new Thickness(6, 5, 8, 5),
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        ToolTip = drv.Path + "\n单击直接切换为此卡 · 勾选左侧复选框可多卡同读"
                    };
                    TextBlock labelTb = new TextBlock
                    {
                        Text = drv.DisplayLabel,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    labelTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                    labelBtn.Content = labelTb;
                    labelBtn.Click += delegate
                    {
                        _sourcePickerDirty = false;
                        if (SourcePickerPopup != null) SourcePickerPopup.IsOpen = false;
                        if (Directory.Exists(capturedPath))
                            SetActiveSourceAndScan(capturedPath);
                    };

                    Grid.SetColumn(cb, 0);
                    Grid.SetColumn(labelBtn, 1);
                    rowGrid.Children.Add(cb);
                    rowGrid.Children.Add(labelBtn);
                    SourcePickerListPanel.Children.Add(rowGrid);
                }
            }

            // Also list any currently loaded custom folders that are not top-level drives
            if (_activeSources != null)
            {
                foreach (IngestSourceEntry src in _activeSources)
                {
                    if (src == null || string.IsNullOrWhiteSpace(src.RootPath)) continue;
                    string normKey = IngestSourceEntry.NormalizeSourceKey(src.RootPath);
                    if (listedKeys.Contains(normKey)) continue;
                    listedKeys.Add(normKey);
                    string capturedPath = normKey;
                    bool isChecked = pendingSet.Contains(normKey);

                    Grid rowGrid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    CheckBox cb = new CheckBox
                    {
                        Style = chkStyle,
                        IsChecked = isChecked,
                        Focusable = false,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(4, 0, 4, 0),
                        ToolTip = "取消勾选以移出多源列表"
                    };
                    cb.Click += delegate
                    {
                        TogglePendingSourcePath(capturedPath, cb.IsChecked == true);
                    };

                    Button labelBtn = new Button
                    {
                        Style = rowBtnStyle,
                        Padding = new Thickness(6, 5, 8, 5),
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        ToolTip = capturedPath + "\n自定义文件夹 · 单击仅扫描此目录"
                    };
                    TextBlock labelTb = new TextBlock
                    {
                        Text = "📁 " + src.DisplayLabel,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    labelTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                    labelBtn.Content = labelTb;
                    labelBtn.Click += delegate
                    {
                        _sourcePickerDirty = false;
                        if (SourcePickerPopup != null) SourcePickerPopup.IsOpen = false;
                        if (Directory.Exists(capturedPath))
                            SetActiveSourceAndScan(capturedPath);
                    };

                    Grid.SetColumn(cb, 0);
                    Grid.SetColumn(labelBtn, 1);
                    rowGrid.Children.Add(cb);
                    rowGrid.Children.Add(labelBtn);
                    SourcePickerListPanel.Children.Add(rowGrid);
                }
            }

            if (SourcePickerListPanel.Children.Count == 0)
            {
                TextBlock emptyTb = new TextBlock
                {
                    Text = "未检测到已接入存储卡，请插入读卡器或点击下方添加文件夹。",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, 8, 6, 8)
                };
                emptyTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                SourcePickerListPanel.Children.Add(emptyTb);
            }

            UpdateSourcePickerApplyButton();
        }

        private void TogglePendingSourcePath(string normPath, bool add)
        {
            if (_pendingSourcePickerPaths == null)
                _pendingSourcePickerPaths = new List<string>();
            string key = IngestSourceEntry.NormalizeSourceKey(normPath);
            bool needRebuildList = false;
            if (add)
            {
                bool exists = false;
                foreach (string p in _pendingSourcePickerPaths)
                {
                    if (string.Equals(IngestSourceEntry.NormalizeSourceKey(p), key, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists) _pendingSourcePickerPaths.Add(key);
                List<string> droppedNested;
                List<string> collapsed = IngestSourceEntry.CollapseNestedPaths(_pendingSourcePickerPaths, out droppedNested);
                if (droppedNested.Count > 0)
                {
                    _pendingSourcePickerPaths = collapsed;
                    needRebuildList = true;
                }
            }
            else
            {
                for (int i = _pendingSourcePickerPaths.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(IngestSourceEntry.NormalizeSourceKey(_pendingSourcePickerPaths[i]), key, StringComparison.OrdinalIgnoreCase))
                        _pendingSourcePickerPaths.RemoveAt(i);
                }
            }
            if (needRebuildList)
                RebuildSourcePickerPopupContent();
            else
                UpdateSourcePickerApplyButton();
        }

        private void SourcePickerSelectAllCardsBtn_Click(object sender, RoutedEventArgs e)
        {
            _sourcePickerDirty = false;
            if (SourcePickerPopup != null) SourcePickerPopup.IsOpen = false;
            List<DriveSourceInfo> cards = GetRemovableDrivesSnapshot();
            if (cards.Count == 0) return;
            List<string> paths = new List<string>();
            foreach (DriveSourceInfo d in cards)
            {
                if (d != null && !string.IsNullOrWhiteSpace(d.Path) && Directory.Exists(d.Path))
                    paths.Add(d.Path);
            }
            if (paths.Count > 0)
                SetActiveSourcesAndScan(paths);
        }

        private void SourcePickerAddFolderBtn_Click(object sender, RoutedEventArgs e)
        {
            _sourcePickerDirty = false;
            if (SourcePickerPopup != null) SourcePickerPopup.IsOpen = false;
            AddSourceFoldersViaDialog();
        }

        private void AddSourceFolderBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying) return;
            AddSourceFoldersViaDialog();
        }

        private void AddSourceFoldersViaDialog()
        {
            List<string> picked = Win11Backdrop.PickFolders(
                this,
                "追加素材源文件夹（可按住 Ctrl / Shift 多选，与当前源一同读取）",
                _activeSourceDir);
            if (picked == null || picked.Count == 0) return;
            MergeAndScanAppendedSources(picked);
        }

        private void MergeAndScanAppendedSources(IList<string> incomingPaths)
        {
            if (incomingPaths == null || incomingPaths.Count == 0) return;
            List<string> current = GetActiveSourcePaths();
            List<string> combined = new List<string>(current);
            foreach (string p in incomingPaths)
            {
                if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
                    combined.Add(p);
            }
            if (combined.Count == 0) return;

            List<string> droppedNested;
            List<string> collapsed = IngestSourceEntry.CollapseNestedPaths(combined, out droppedNested);
            if (collapsed.Count == 0) return;

            if (ArePathListsEqual(current, collapsed))
            {
                ShowInlineToast("所选目录已包含在当前素材源中，无需重复导入。", "info");
                return;
            }

            if (droppedNested.Count > 0)
            {
                string msg = string.Format("已自动合并被前级目录覆盖的 {0} 个子目录，避免文件重复。", droppedNested.Count);
                AppendLog(msg);
                ShowInlineToast(msg, "info");
            }
            SetActiveSourcesAndScan(collapsed);
        }

        private void RebuildActiveSourcesChips()
        {
            if (ActiveSourcesChipsWrap == null) return;
            ActiveSourcesChipsWrap.Children.Clear();
            if (_activeSources == null || _activeSources.Count <= 1)
            {
                ActiveSourcesChipsWrap.Visibility = Visibility.Collapsed;
                return;
            }

            foreach (IngestSourceEntry src in _activeSources)
            {
                IngestSourceEntry captured = src;
                bool isFiltered = !string.IsNullOrEmpty(_activeSourceFilter) &&
                    string.Equals(_activeSourceFilter, captured.RootPath, StringComparison.OrdinalIgnoreCase);

                Border chip = new Border
                {
                    CornerRadius = new CornerRadius(11),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 2, 4, 2),
                    Margin = new Thickness(0, 0, 5, 4),
                    Cursor = Cursors.Hand,
                    ToolTip = captured.RootPath + "\n单击筛选此源素材（再点恢复全部）· 点右侧 × 移出此源"
                };
                chip.SetResourceReference(Border.BackgroundProperty, isFiltered ? "InfoBgBrush" : "SurfaceLayerBrush");
                chip.SetResourceReference(Border.BorderBrushProperty, isFiltered ? "AccentBrush" : "BorderHairlineBrush");

                StackPanel sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                int visCnt = CountVisibleItemsForSource(captured.RootPath);
                string text = (_allItems != null && _allItems.Count > 0)
                    ? string.Format("{0} ({1})", captured.DisplayLabel, visCnt)
                    : captured.DisplayLabel;
                TextBlock tb = new TextBlock
                {
                    Text = text,
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 148,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                tb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                tb.SetResourceReference(TextBlock.ForegroundProperty, isFiltered ? "InfoFgBrush" : "TextPrimaryBrush");
                if (isFiltered) tb.FontWeight = FontWeights.SemiBold;

                Button closeBtn = new Button
                {
                    Style = TryFindResource("FluentMenuItemButtonStyle") as Style,
                    Padding = new Thickness(3, 1, 3, 1),
                    Margin = new Thickness(3, 0, 0, 0),
                    Focusable = false,
                    FocusVisualStyle = null,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "移出此素材源"
                };
                TextBlock closeIcon = new TextBlock
                {
                    FontFamily = TryFindResource("IconFont") as FontFamily ?? FontFamily,
                    Text = "\uE711",
                    FontSize = 8.5,
                    VerticalAlignment = VerticalAlignment.Center
                };
                closeIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                closeBtn.Content = closeIcon;
                closeBtn.Click += delegate(object s, RoutedEventArgs ev)
                {
                    ev.Handled = true;
                    if (!_isCopying && !_isScanning)
                        RemoveSingleActiveSource(captured.RootPath, false);
                };

                sp.Children.Add(tb);
                sp.Children.Add(closeBtn);
                chip.Child = sp;

                chip.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs ev)
                {
                    if (IsDescendantOfButtonOrCheckBox(ev.OriginalSource as DependencyObject, chip)) return;
                    ev.Handled = true;
                    _userChoseScopeDimension = true;
                    string next = string.Equals(_activeSourceFilter, captured.RootPath, StringComparison.OrdinalIgnoreCase)
                        ? ""
                        : captured.RootPath;
                    ApplyScopeSelection("source", next);
                };

                ActiveSourcesChipsWrap.Children.Add(chip);
            }

            ActiveSourcesChipsWrap.Visibility = Visibility.Visible;
        }

        private void RemoveSingleActiveSource(string rootPath, bool silent)
        {
            if (_activeSources == null || _activeSources.Count == 0) return;
            string norm = IngestSourceEntry.NormalizeSourceKey(rootPath);
            int removeIdx = -1;
            for (int i = 0; i < _activeSources.Count; i++)
            {
                if (string.Equals(_activeSources[i].RootPath, norm, StringComparison.OrdinalIgnoreCase))
                {
                    removeIdx = i;
                    break;
                }
            }
            if (removeIdx < 0) return;

            string removedLabel = _activeSources[removeIdx].DisplayLabel;
            _activeSources.RemoveAt(removeIdx);
            if (_perSourceItems != null) _perSourceItems.Remove(norm);
            string removedDriveRoot = NormalizeDriveRootKey(norm);
            if (!string.IsNullOrEmpty(removedDriveRoot))
            {
                bool stillHasSameDrive = false;
                foreach (IngestSourceEntry rem in _activeSources)
                {
                    if (string.Equals(NormalizeDriveRootKey(rem.RootPath), removedDriveRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        stillHasSameDrive = true;
                        break;
                    }
                }
                if (!stillHasSameDrive)
                    _loadedCardHistoryMatches.Remove(removedDriveRoot);
            }

            if (_activeSources.Count == 0)
            {
                ClearSelectedSource();
                return;
            }

            _activeSourceDir = _activeSources[0].RootPath;
            if (string.Equals(_activeSourceFilter, norm, StringComparison.OrdinalIgnoreCase))
                _activeSourceFilter = "";

            // Drop removed source's items cleanly without rescanning remaining cards
            List<MediaItem> kept = new List<MediaItem>();
            DateTime? earliest = null;
            foreach (MediaItem it in _allItems)
            {
                if (it == null) continue;
                if (string.Equals(IngestSourceEntry.NormalizeSourceKey(it.SourceRoot), norm, StringComparison.OrdinalIgnoreCase))
                    continue;
                kept.Add(it);
                if (it.ShootTime > DateTime.MinValue)
                {
                    if (!earliest.HasValue || it.ShootTime < earliest.Value)
                        earliest = it.ShootTime;
                }
            }
            _allItems = kept;
            _allItemsVersion++;
            ReleaseInactiveInspectorViewSources();
            _lastScanEarliestDate = earliest;
            _pairedGroupIndex = MediaScanner.BuildPairedGroupIndex(_allItems);

            // Rebuild scoped stats from remaining items
            RebuildScopedStatsFromItems();

            IngestRules rules = BuildEffectiveIngestRules();
            foreach (MediaItem it in _allItems)
                it.RefreshRelativePathPreview(rules);

            UpdateSourceBarDisplay();
            RebuildScopeBar();
            RebuildActiveSourcesChips();
            UpdateEjectButtonState();
            UpdateRescanButtonState();
            UpdateSourceStatusHintText();
            RebuildCategoryCards();
            RebuildSubFilterPills();
            RebuildInspectorList();
            UpdateSelectionSummaries();
            UpdateTargetPreviews();

            if (!silent)
                AppendLog("已从多源列表中移出：" + removedLabel);
        }

        private const string PendingSourceEditActionMessage = "素材源路径已修改，请按回车或点击重新扫描加载新目录";

        private void ShowPendingSourcePathEditToast()
        {
            ShowInlineToast(PendingSourceEditActionMessage, "warn");
        }

        private void UpdateSourceBarDisplay(bool preserveUncommittedSourceEdit = false)
        {
            int srcCount = _activeSources != null ? _activeSources.Count : 0;
            bool hasActivePath = srcCount > 0 || !string.IsNullOrEmpty(_activeSourceDir);

            if (ClearSourceBtn != null)
                ClearSourceBtn.Visibility = hasActivePath ? Visibility.Visible : Visibility.Collapsed;
            if (BrowseSourceSplitDivider != null)
                BrowseSourceSplitDivider.Visibility = hasActivePath ? Visibility.Visible : Visibility.Collapsed;
            if (AddSourceFolderBtn != null)
                AddSourceFolderBtn.Visibility = hasActivePath ? Visibility.Visible : Visibility.Collapsed;
            if (BrowseSourceBtn != null)
            {
                BrowseSourceBtn.ToolTip = hasActivePath
                    ? "选择 1 个或多个文件夹替换当前素材源（支持 Ctrl / Shift 多选；如需追加请点右侧 +）"
                    : "选择 1 个或多个文件夹作为素材源（支持 Ctrl / Shift 多选）";
            }
            if (ClearSourceHoverHintText != null)
                ClearSourceHoverHintText.Text = srcCount >= 2 ? "清空全部素材源" : "取消选择此路径";
            UpdateMultiCameraSplitControlVisibility();

            bool skipBoxSync = preserveUncommittedSourceEdit && (_sourcePathBoxUserEdited || HasUncommittedSourcePathEdit());
            if (!skipBoxSync)
            {
                SyncSourcePathBoxText();
            }
            else if (SourcePathPlaceholderText != null)
            {
                SourcePathPlaceholderText.Text = (_drives != null && _drives.Count > 0)
                    ? "输入或粘贴素材路径，或选择存储卡..."
                    : "输入或粘贴素材路径，或拖入文件夹...";
            }

            if (SourcePathSplitBorder != null)
            {
                if (srcCount >= 2)
                {
                    List<string> paths = GetActiveSourcePaths();
                    SourcePathSplitBorder.ToolTip = string.Join("\n", paths.ToArray()) + "\n点击右侧下拉管理多卡源，或直接输入新路径并回车加载";
                }
                else if (hasActivePath)
                {
                    string singlePath = srcCount == 1 ? _activeSources[0].RootPath : _activeSourceDir;
                    DriveSourceInfo matchedDrive = FindDriveMatchingPath(singlePath);
                    SourcePathSplitBorder.ToolTip = matchedDrive != null
                        ? (matchedDrive.DisplayLabel + "\n" + singlePath + "\n可直接粘贴新路径回车切换，或点击右侧下拉选择存储卡")
                        : (singlePath + "\n可直接粘贴新路径回车切换，或点击右侧下拉选择存储卡");
                }
                else
                {
                    SourcePathSplitBorder.ToolTip = "输入或粘贴素材路径（回车加载），或点击右侧下拉选择已接入存储卡 / 磁盘（支持多卡同读）";
                }
            }
        }

        private bool HasUncommittedSourcePathEdit()
        {
            if (_isSyncingSourcePathBox || SourcePathBox == null)
                return false;
            return IngestSourceEntry.IsSourceInputDiverged(
                SourcePathBox.Text,
                _lastSyncedSourcePathDisplayText,
                GetActiveSourcePaths());
        }

        private void UpdateVerifyTargetNowButtonState()
        {
            if (VerifyTargetNowBtn == null) return;
            bool hasItems = HasAnyVisibleSourceItems();
            bool pendingSourceEdit = HasUncommittedSourcePathEdit();
            VerifyTargetNowBtn.IsEnabled = hasItems && !_isCopying && !_isScanning && !_isVerifyingTarget && !_isStartingIngest && !pendingSourceEdit;
            VerifyTargetNowBtn.ToolTip = pendingSourceEdit
                ? PendingSourceEditActionMessage
                : "优先快速核对当前已选素材哪些已拷、哪些未拷（未勾选时自动核对全卡），并可选只拷未拷 / 重命名 / 覆盖";
        }

        private void UpdateRetryFailedButtonState()
        {
            if (BannerRetryFailedBtn == null) return;
            bool pendingSourceEdit = HasUncommittedSourcePathEdit();
            BannerRetryFailedBtn.IsEnabled = !_isCopying && !_isScanning && !_isVerifyingTarget && !_isStartingIngest && !pendingSourceEdit;
            BannerRetryFailedBtn.ToolTip = pendingSourceEdit
                ? PendingSourceEditActionMessage
                : "仅重新拷贝与校验上次失败/副盘异常的文件，跳过所有已成功文件";
        }

        private static bool IsMousePointInsideElement(FrameworkElement element, MouseEventArgs e)
        {
            if (element == null || e == null || !element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return false;
            Point pt = e.GetPosition(element);
            return pt.X >= 0 && pt.X <= element.ActualWidth && pt.Y >= 0 && pt.Y <= element.ActualHeight;
        }

        private void MainWindow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e == null || _isCopying || _isScanning || _isVerifyingTarget || _isStartingIngest)
                return;
            if (!HasUncommittedSourcePathEdit() || IsAnyMainPopupOpen())
                return;

            bool hitDisabledStart = StartIngestBtn != null && !StartIngestBtn.IsEnabled && IsMousePointInsideElement(StartIngestBtn, e);
            bool hitDisabledRetry = BannerRetryFailedBtn != null && !BannerRetryFailedBtn.IsEnabled && IsMousePointInsideElement(BannerRetryFailedBtn, e);
            bool hitDisabledVerify = VerifyTargetNowBtn != null && !VerifyTargetNowBtn.IsEnabled
                && IsMousePointInsideElement(VerifyTargetNowBtn, e)
                && (LeftScrollViewer == null || IsMousePointInsideElement(LeftScrollViewer, e));

            if (hitDisabledStart || hitDisabledRetry || hitDisabledVerify)
            {
                ShowPendingSourcePathEditToast();
                e.Handled = true;
            }
        }

        private void SyncSourcePathBoxText()
        {
            if (SourcePathBox == null) return;
            int srcCount = _activeSources != null ? _activeSources.Count : 0;
            bool hasActivePath = srcCount > 0 || !string.IsNullOrEmpty(_activeSourceDir);
            bool hadPendingEdit = _sourcePathBoxUserEdited || HasUncommittedSourcePathEdit();

            _isSyncingSourcePathBox = true;
            try
            {
                if (srcCount >= 2)
                {
                    List<string> labels = new List<string>();
                    int show = Math.Min(3, srcCount);
                    for (int i = 0; i < show; i++)
                        labels.Add(_activeSources[i].DisplayLabel);
                    string joined = string.Join(" + ", labels.ToArray());
                    if (srcCount > show) joined = joined + string.Format(" 等 {0} 源", srcCount);
                    SourcePathBox.Text = string.Format("已选 {0} 源 · {1}", srcCount, joined);
                    SourcePathBox.FontFamily = TryFindResource("AppFont") as FontFamily ?? SourcePathBox.FontFamily;
                    SourcePathBox.FontWeight = FontWeights.Normal;
                }
                else if (hasActivePath)
                {
                    string singlePath = srcCount == 1 ? _activeSources[0].RootPath : _activeSourceDir;
                    SourcePathBox.Text = singlePath ?? "";
                    SourcePathBox.FontFamily = TryFindResource("AppFont") as FontFamily ?? SourcePathBox.FontFamily;
                    SourcePathBox.FontWeight = FontWeights.Normal;
                }
                else
                {
                    SourcePathBox.Text = "";
                    SourcePathBox.FontFamily = TryFindResource("AppFont") as FontFamily ?? SourcePathBox.FontFamily;
                    SourcePathBox.FontWeight = FontWeights.Normal;
                }
                _lastSyncedSourcePathDisplayText = SourcePathBox.Text ?? "";
                _sourcePathBoxUserEdited = false;
            }
            finally
            {
                _isSyncingSourcePathBox = false;
            }

            if (SourcePathPlaceholderText != null)
            {
                SourcePathPlaceholderText.Text = (_drives != null && _drives.Count > 0)
                    ? "输入或粘贴素材路径，或选择存储卡..."
                    : "输入或粘贴素材路径，或拖入文件夹...";
            }

            if (hadPendingEdit && !_isLoadingUi)
            {
                UpdateStartIngestAvailability();
                UpdateRescanButtonState();
                UpdateSourceStatusHintText();
                UpdateVerifyTargetNowButtonState();
                UpdateRetryFailedButtonState();
            }
        }

        private void SourcePathBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isSyncingSourcePathBox || _isLoadingUi) return;
            _sourcePathBoxUserEdited = true;
            if (SourcePathBox != null)
            {
                SourcePathBox.FontFamily = TryFindResource("AppFont") as FontFamily ?? SourcePathBox.FontFamily;
                SourcePathBox.FontWeight = FontWeights.Normal;
            }
            UpdateStartIngestAvailability();
            UpdateRescanButtonState();
            UpdateSourceStatusHintText();
            UpdateVerifyTargetNowButtonState();
            UpdateRetryFailedButtonState();
        }

        private void SourcePathBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (SourcePathBox == null) return;
            if (_activeSources != null && _activeSources.Count >= 2 && !_sourcePathBoxUserEdited)
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (SourcePathBox != null && SourcePathBox.IsKeyboardFocusWithin)
                        SourcePathBox.SelectAll();
                }), System.Windows.Threading.DispatcherPriority.Input);
            }
        }

        private void SourcePathBox_LostFocus(object sender, RoutedEventArgs e)
        {
            // Keep uncommitted source path edits intact on focus loss:
            // never auto-revert back to the previous card and never auto-scan the edited path.
            // Loading a new typed path is explicitly triggered via Enter or RescanBtn.
        }

        private void SourcePathBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e == null || _isCopying) return;
            if (e.Key == Key.F4 || (e.Key == Key.System && e.SystemKey == Key.Down))
            {
                e.Handled = true;
                ToggleSourcePickerPopup();
                return;
            }
            if (e.Key == Key.Escape)
            {
                if (SourcePickerPopup != null && SourcePickerPopup.IsOpen)
                {
                    SourcePickerPopup.IsOpen = false;
                }
                else
                {
                    SyncSourcePathBoxText();
                    Keyboard.ClearFocus();
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                if (CommitSourcePathBoxInput(true))
                    Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        private bool CommitSourcePathBoxInput(bool explicitEnter)
        {
            if (_isLoadingUi || _isCopying || _isScanning || _isStartingIngest || SourcePathBox == null) return false;
            string raw = (SourcePathBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(raw))
            {
                if (explicitEnter && ((_activeSources != null && _activeSources.Count > 0) || !string.IsNullOrEmpty(_activeSourceDir)))
                {
                    _sourcePathBoxUserEdited = false;
                    ClearSelectedSource();
                    return true;
                }
                SyncSourcePathBoxText();
                return true;
            }

            string clean = FolderNaming.NormalizeUserDirectoryInput(raw);
            if (!FolderNaming.IsValidAbsoluteDirectoryInput(clean))
            {
                if (explicitEnter)
                    ShowInlineToast("素材源路径格式无效，请输入或粘贴完整绝对目录路径。", "warn");
                else
                    SyncSourcePathBoxText();
                return false;
            }

            string resolvedDir = clean;
            try
            {
                if (File.Exists(clean) && !Directory.Exists(clean))
                {
                    string parent = IOPath.GetDirectoryName(clean);
                    if (!string.IsNullOrEmpty(parent))
                        resolvedDir = parent;
                }
            }
            catch { }

            if (!Directory.Exists(resolvedDir))
            {
                if (explicitEnter)
                    ShowInlineToast("素材源目录不存在，请检查路径或确认存储卡已连接：" + resolvedDir, "warn");
                else
                    SyncSourcePathBoxText();
                return false;
            }

            List<string> cur = GetActiveSourcePaths();
            if (cur.Count == 1 && string.Equals(
                IngestSourceEntry.NormalizeSourceKey(cur[0]),
                IngestSourceEntry.NormalizeSourceKey(resolvedDir),
                StringComparison.OrdinalIgnoreCase))
            {
                SyncSourcePathBoxText();
                return true;
            }

            _sourcePathBoxUserEdited = false;
            SetActiveSourceAndScan(resolvedDir);
            return true;
        }

        private DriveSourceInfo FindDriveMatchingPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || _drives == null) return null;
            string norm = path.TrimEnd('\\', '/');
            foreach (DriveSourceInfo d in _drives)
            {
                if (d != null && !string.IsNullOrEmpty(d.Path) &&
                    string.Equals(d.Path.TrimEnd('\\', '/'), norm, StringComparison.OrdinalIgnoreCase))
                    return d;
            }
            return null;
        }

        private void RefreshDrivesBtn_Click(object sender, RoutedEventArgs e)
        {
            RefreshDrivesListAsync(true);
            AppendLog("已手动刷新磁盘与读卡器列表。");
        }

        private List<string> GetActiveRemovableDrivePaths()
        {
            List<string> result = new List<string>();
            HashSet<string> seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string sp in GetActiveSourcePaths())
            {
                if (string.IsNullOrWhiteSpace(sp) || sp.Length < 2 || sp[1] != ':') continue;
                try
                {
                    if (DriveService.IsSystemDrive(sp)) continue;
                    string root = IOPath.GetPathRoot(sp);
                    if (string.IsNullOrEmpty(root)) continue;
                    string rootKey = root.TrimEnd('\\', '/');
                    if (seenRoots.Contains(rootKey)) continue;

                    bool canEject = false;
                    bool matchedDriveList = false;
                    if (_drives != null)
                    {
                        foreach (DriveSourceInfo item in _drives)
                        {
                            if (item != null && !string.IsNullOrWhiteSpace(item.Path) &&
                                string.Equals(item.Path.TrimEnd('\\', '/'), rootKey, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedDriveList = true;
                                canEject = item.CanSafeEject;
                                break;
                            }
                        }
                    }
                    if (!matchedDriveList)
                        canEject = DriveService.IsPathOnEjectableDrive(sp);

                    if (canEject)
                    {
                        seenRoots.Add(rootKey);
                        result.Add(root);
                    }
                }
                catch { }
            }
            return result;
        }

        private List<DriveSourceInfo> GetRemovableDrivesSnapshot()
        {
            return DriveService.GetRemovableDrivesForEject(_drives);
        }

        private static string FormatCompactRemovableName(DriveSourceInfo d)
        {
            if (d == null || string.IsNullOrWhiteSpace(d.Path)) return "存储卡";
            string letter = d.Path.TrimEnd('\\', '/');
            string vol = string.IsNullOrWhiteSpace(d.VolumeName) ? "存储卡" : d.VolumeName.Trim();
            string badge = d.HasNikonMedia ? " [NIKON]" : "";
            return string.Format("{0} {1}{2}", letter, vol, badge);
        }

        private static string NormalizeDriveRootKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string root = IOPath.GetPathRoot(path.Trim());
                if (string.IsNullOrEmpty(root)) return "";
                return root.TrimEnd('\\', '/').ToUpperInvariant();
            }
            catch
            {
                return "";
            }
        }

        private static bool IsUncPath(string path)
        {
            return !string.IsNullOrWhiteSpace(path) && path.Trim().StartsWith("\\\\", StringComparison.Ordinal);
        }

        private CardEjectStatusInfo ResolveDriveEjectStatus(DriveSourceInfo drive)
        {
            string rootKey = NormalizeDriveRootKey(drive != null ? drive.Path : null);
            bool isLoaded = false;
            int loadedVisibleCount = 0;

            if (!string.IsNullOrEmpty(rootKey) && _activeSources != null && _activeSources.Count > 0)
            {
                foreach (IngestSourceEntry src in _activeSources)
                {
                    if (src == null) continue;
                    if (string.Equals(NormalizeDriveRootKey(src.RootPath), rootKey, StringComparison.OrdinalIgnoreCase))
                    {
                        isLoaded = true;
                        loadedVisibleCount += CountVisibleItemsForSource(src.RootPath);
                    }
                }
            }

            HistoryPathProbeSession probe = null;
            CardEjectStatusInfo sessionStatus = null;
            if (!string.IsNullOrEmpty(rootKey) && _sessionCardArchiveStatuses.TryGetValue(rootKey, out sessionStatus))
            {
                if (sessionStatus != null && !string.IsNullOrWhiteSpace(sessionStatus.TargetProjectDir))
                {
                    if (probe == null) probe = new HistoryPathProbeSession();
                    ArchiveTargetAvailability sessAvail = IngestHistoryStore.EvaluateTargetPathAvailability(sessionStatus.TargetProjectDir, probe);
                    if (sessAvail == ArchiveTargetAvailability.DeletedOrEmpty)
                    {
                        _sessionCardArchiveStatuses.Remove(rootKey);
                        sessionStatus = null;
                    }
                }
            }

            CardHistoryMatch histMatch = null;
            if (!string.IsNullOrEmpty(rootKey) && _loadedCardHistoryMatches.TryGetValue(rootKey, out histMatch))
            {
                if (histMatch != null &&
                    histMatch.Record != null &&
                    histMatch.MatchKind != CardMatchKind.None &&
                    !string.IsNullOrWhiteSpace(histMatch.Record.TargetProjectDir))
                {
                    // Avoid blocking UI thread re-probing already-known offline UNC shares
                    bool skipOfflineUncReprobe = histMatch.TargetAvailability == ArchiveTargetAvailability.TargetDiskOffline
                        && IsUncPath(histMatch.Record.TargetProjectDir);
                    if (!skipOfflineUncReprobe)
                    {
                        if (probe == null) probe = new HistoryPathProbeSession();
                        ArchiveTargetAvailability histAvail = IngestHistoryStore.EvaluateTargetPathAvailability(histMatch.Record.TargetProjectDir, probe);
                        if (histAvail == ArchiveTargetAvailability.DeletedOrEmpty)
                        {
                            _loadedCardHistoryMatches.Remove(rootKey);
                            histMatch = null;
                        }
                        else if (histAvail == ArchiveTargetAvailability.TargetDiskOffline)
                        {
                            histMatch.TargetAvailability = ArchiveTargetAvailability.TargetDiskOffline;
                        }
                        else if (histAvail == ArchiveTargetAvailability.VerifiedPresent)
                        {
                            histMatch.TargetAvailability = ArchiveTargetAvailability.VerifiedPresent;
                        }
                    }
                }
            }

            return CardEjectStatusResolver.Resolve(isLoaded, loadedVisibleCount, sessionStatus, histMatch);
        }

        private void RecordSessionCardArchiveStatuses(
            List<MediaItem> selected,
            CopyExecutionResult result,
            bool isCut,
            bool secEnabled,
            string targetProjectDir)
        {
            if (selected == null || selected.Count == 0 || result == null) return;

            // Collect all drive roots involved in this ingest batch
            HashSet<string> touchedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (MediaItem it in selected)
            {
                if (it == null) continue;
                string rk = NormalizeDriveRootKey(!string.IsNullOrEmpty(it.SourceRoot) ? it.SourceRoot : it.SourcePath);
                if (!string.IsNullOrEmpty(rk)) touchedRoots.Add(rk);
            }

            foreach (string rootKey in touchedRoots)
            {
                // Gather all visible items belonging to this drive root across currently loaded items
                List<MediaItem> cardVisibleItems = new List<MediaItem>();
                if (_allItems != null)
                {
                    foreach (MediaItem it in _allItems)
                    {
                        if (it == null || IsHiddenOtherItem(it)) continue;
                        string itRoot = NormalizeDriveRootKey(!string.IsNullOrEmpty(it.SourceRoot) ? it.SourceRoot : it.SourcePath);
                        if (string.Equals(itRoot, rootKey, StringComparison.OrdinalIgnoreCase))
                            cardVisibleItems.Add(it);
                    }
                }

                // Also track items from this card that were part of this batch
                int batchCount = 0;
                int batchOkCount = 0;
                int cardErrCount = 0;
                foreach (MediaItem it in selected)
                {
                    if (it == null) continue;
                    string itRoot = NormalizeDriveRootKey(!string.IsNullOrEmpty(it.SourceRoot) ? it.SourceRoot : it.SourcePath);
                    if (!string.Equals(itRoot, rootKey, StringComparison.OrdinalIgnoreCase)) continue;
                    batchCount++;
                    if (it.HasCopyError)
                        cardErrCount++;
                    else if (!string.IsNullOrEmpty(it.StatusBadge))
                        batchOkCount++;
                }

                // Check whether any remaining item on this card still has an unresolved copy error
                foreach (MediaItem it in cardVisibleItems)
                {
                    if (it.HasCopyError)
                    {
                        if (cardErrCount == 0) cardErrCount = 1;
                    }
                }

                bool hasSecondaryErr = secEnabled && result.SecondaryErrorCount > 0;
                if (cardErrCount > 0 || hasSecondaryErr)
                {
                    _sessionCardArchiveStatuses[rootKey] = new CardEjectStatusInfo
                    {
                        State = CardEjectArchiveState.Error,
                        BadgeText = "归档异常",
                        DetailText = hasSecondaryErr && cardErrCount == 0
                            ? string.Format("副盘备份存在 {0} 项异常，建议重试后再弹", result.SecondaryErrorCount)
                            : string.Format("有 {0} 项拷贝或校验异常，请检查后再弹", Math.Max(cardErrCount, result.SecondaryErrorCount)),
                        IsCurrentlyLoaded = true,
                        TargetProjectDir = targetProjectDir ?? ""
                    };
                    continue;
                }

                if (result.WasAborted)
                {
                    if (batchOkCount > 0)
                    {
                        _sessionCardArchiveStatuses[rootKey] = new CardEjectStatusInfo
                        {
                            State = CardEjectArchiveState.Partial,
                            BadgeText = "已中止",
                            DetailText = string.Format("中止前已完成 {0}/{1} 项", batchOkCount, Math.Max(batchCount, cardVisibleItems.Count)),
                            IsCurrentlyLoaded = true,
                            TargetProjectDir = targetProjectDir ?? ""
                        };
                    }
                    continue;
                }

                // Compute total covered items on this card (copied/skipped in this session OR already matched & verified in history)
                CardHistoryMatch histMatch = null;
                _loadedCardHistoryMatches.TryGetValue(rootKey, out histMatch);
                HashSet<MediaItem> histNewSet = new HashSet<MediaItem>();
                bool hasValidHist = histMatch != null &&
                    histMatch.Record != null &&
                    histMatch.MatchKind != CardMatchKind.None &&
                    histMatch.TargetAvailability != ArchiveTargetAvailability.DeletedOrEmpty &&
                    histMatch.TargetAvailability != ArchiveTargetAvailability.TargetDiskOffline;
                if (hasValidHist && histMatch.NewItems != null)
                {
                    foreach (MediaItem ni in histMatch.NewItems)
                        if (ni != null) histNewSet.Add(ni);
                }

                int totalOnCard = cardVisibleItems.Count > 0 ? cardVisibleItems.Count : batchCount;
                int coveredCount = 0;
                if (cardVisibleItems.Count > 0)
                {
                    foreach (MediaItem it in cardVisibleItems)
                    {
                        bool copiedNow = !it.HasCopyError && !string.IsNullOrEmpty(it.StatusBadge);
                        bool archivedBefore = hasValidHist && !histNewSet.Contains(it);
                        if (copiedNow || archivedBefore)
                            coveredCount++;
                    }
                }
                else
                {
                    coveredCount = batchOkCount;
                }

                bool coversDriveRoot = false;
                if (_activeSources != null)
                {
                    foreach (IngestSourceEntry s in _activeSources)
                    {
                        if (s == null || string.IsNullOrEmpty(s.RootPath)) continue;
                        if (string.Equals(NormalizeDriveRootKey(s.RootPath), rootKey, StringComparison.OrdinalIgnoreCase) &&
                            FolderNaming.IsVolumeOrShareRoot(s.RootPath))
                        {
                            coversDriveRoot = true;
                            break;
                        }
                    }
                }

                bool hasUncopiedHiddenMedia = false;
                if (_allItems != null)
                {
                    foreach (MediaItem it in _allItems)
                    {
                        if (it == null || !IsHiddenOtherItem(it)) continue;
                        string itRoot = NormalizeDriveRootKey(!string.IsNullOrEmpty(it.SourceRoot) ? it.SourceRoot : it.SourcePath);
                        if (!string.Equals(itRoot, rootKey, StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(it.Subcategory, "Video", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(it.Subcategory, "Audio", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(it.Subcategory, "Sidecar", StringComparison.OrdinalIgnoreCase))
                        {
                            hasUncopiedHiddenMedia = true;
                            break;
                        }
                    }
                }

                if (totalOnCard > 0 && coveredCount >= totalOnCard && coversDriveRoot && _lastScanErrorCount == 0 && !hasUncopiedHiddenMedia)
                {
                    _sessionCardArchiveStatuses[rootKey] = new CardEjectStatusInfo
                    {
                        State = CardEjectArchiveState.Archived,
                        BadgeText = "已拷完",
                        DetailText = isCut
                            ? string.Format("已安全剪切并校验 {0} 项", coveredCount)
                            : string.Format("本次已完整归档 {0} 项", coveredCount),
                        IsCurrentlyLoaded = true,
                        TargetProjectDir = targetProjectDir ?? ""
                    };
                }
                else if (coveredCount > 0)
                {
                    string reasonDetail = !coversDriveRoot
                        ? string.Format("仅归档所选子目录 {0} 项（整卡其余目录未扫描）", coveredCount)
                        : (_lastScanErrorCount > 0
                            ? string.Format("已归档 {0} 项，但扫描存在 {1} 处读取错误", coveredCount, _lastScanErrorCount)
                            : (hasUncopiedHiddenMedia
                                ? string.Format("已归档 {0} 项，尚有隐藏的音频/视频/附属文件未拷", coveredCount)
                                : string.Format("已归档 {0}/{1} 项 · 尚有未拷素材", coveredCount, totalOnCard)));
                    _sessionCardArchiveStatuses[rootKey] = new CardEjectStatusInfo
                    {
                        State = CardEjectArchiveState.Partial,
                        BadgeText = !coversDriveRoot ? "部分目录" : "部分已拷",
                        DetailText = reasonDetail,
                        IsCurrentlyLoaded = true,
                        TargetProjectDir = targetProjectDir ?? ""
                    };
                }
            }
        }

        private void UpdateEjectButtonState()
        {
            if (EjectDriveBtn == null) return;

            List<string> activeRemovablePaths = GetActiveRemovableDrivePaths();
            bool hasActiveRemovable = activeRemovablePaths.Count > 0;
            string activeRemovablePath = hasActiveRemovable ? activeRemovablePaths[0] : null;
            List<DriveSourceInfo> removableDrives = GetRemovableDrivesSnapshot();
            bool hasAnyRemovable = hasActiveRemovable || removableDrives.Count > 0;

            EjectDriveBtn.IsEnabled = hasAnyRemovable && !_isCopying && !_isEjecting;

            if (EjectDriveBtnText != null)
                EjectDriveBtnText.Text = "弹出";

            if (_isEjecting)
            {
                EjectDriveBtn.ToolTip = "正在锁定并安全弹出存储卡...";
            }
            else if (removableDrives.Count > 0)
            {
                EjectDriveBtn.ToolTip = removableDrives.Count == 1
                    ? string.Format("点击查看 {0} 的拷卡状态并安全弹出", FormatCompactRemovableName(removableDrives[0]))
                    : string.Format("点击查看已接入 {0} 张存储卡的拷卡状态并选择安全弹出", removableDrives.Count);
            }
            else if (hasActiveRemovable)
            {
                EjectDriveBtn.ToolTip = "点击查看当前存储卡状态并安全弹出";
            }
            else
            {
                EjectDriveBtn.ToolTip = "未检测到可移动存储卡";
            }

            if (!EjectDriveBtn.IsEnabled && EjectCardPickerPopup != null && EjectCardPickerPopup.IsOpen)
                EjectCardPickerPopup.IsOpen = false;

            if (BannerEjectSourceBtn != null && CompletionActionBanner != null &&
                CompletionActionBanner.Visibility == Visibility.Visible &&
                BannerEjectSourceBtn.Visibility == Visibility.Visible)
            {
                if (hasActiveRemovable)
                {
                    BannerEjectSourceBtn.IsEnabled = !_isCopying && !_isEjecting;
                    if (BannerEjectSourceLabel != null)
                    {
                        if (_isEjecting)
                        {
                            BannerEjectSourceLabel.Text = "正在弹出...";
                        }
                        else if (activeRemovablePaths.Count >= 2)
                        {
                            BannerEjectSourceLabel.Text = string.Format("弹出全部源卡 ({0})", activeRemovablePaths.Count);
                        }
                        else
                        {
                            string bLetter = (activeRemovablePath ?? "").Length >= 2
                                ? activeRemovablePath.Substring(0, 2).ToUpperInvariant()
                                : "";
                            BannerEjectSourceLabel.Text = string.IsNullOrEmpty(bLetter)
                                ? "弹出源卡"
                                : string.Format("弹出源卡 ({0})", bLetter);
                        }
                    }
                }
                else
                {
                    BannerEjectSourceBtn.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void EjectCardPickerPopup_Closed(object sender, EventArgs e)
        {
            _ejectPickerClosedUtc = DateTime.UtcNow;
        }

        private void ShowEjectCardPickerPopup(List<DriveSourceInfo> removableDrives)
        {
            if (EjectCardPickerPopup == null || EjectCardPickerPanel == null || removableDrives == null || removableDrives.Count == 0)
                return;

            EjectCardPickerPanel.Children.Clear();

            Grid headerGrid = new Grid { Margin = new Thickness(8, 2, 8, 6) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock header = new TextBlock
            {
                Text = "安全弹出存储卡",
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            header.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            header.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            Grid.SetColumn(header, 0);
            headerGrid.Children.Add(header);

            TextBlock headerHint = new TextBlock
            {
                Text = "点击对应卡片即弹出",
                VerticalAlignment = VerticalAlignment.Center
            };
            headerHint.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
            headerHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            Grid.SetColumn(headerHint, 1);
            headerGrid.Children.Add(headerHint);
            EjectCardPickerPanel.Children.Add(headerGrid);

            Style menuBtnStyle = TryFindResource("FluentMenuItemButtonStyle") as Style;
            List<string> archivedPaths = new List<string>();
            List<string> allPaths = new List<string>();

            foreach (DriveSourceInfo drive in removableDrives)
            {
                DriveSourceInfo captured = drive;
                allPaths.Add(captured.Path);
                CardEjectStatusInfo status = ResolveDriveEjectStatus(captured);
                if (status.State == CardEjectArchiveState.Archived)
                    archivedPaths.Add(captured.Path);

                string letter = (captured.Path ?? "").TrimEnd('\\', '/');
                string vol = string.IsNullOrWhiteSpace(captured.VolumeName) ? "存储卡" : captured.VolumeName.Trim();
                string freeStr = FormatUtilities.FormatBytes(captured.FreeBytes);
                string subText = !string.IsNullOrEmpty(status.DetailText)
                    ? string.Format("{0} · 可用 {1}", status.DetailText, freeStr)
                    : string.Format("可用 {0}", freeStr);

                Grid rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                Viewbox iconVb = new Viewbox
                {
                    Width = 11.5,
                    Height = 11.5,
                    Margin = new Thickness(0, 0, 9, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Stretch = Stretch.Uniform
                };
                Canvas iconCanvas = new Canvas { Width = 16, Height = 16 };
                System.Windows.Shapes.Path iconPath = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M 8,2.5 L 14,9.5 L 2,9.5 Z M 2,12 L 14,12 L 14,13.8 L 2,13.8 Z")
                };
                string iconBrushKey = status.State == CardEjectArchiveState.Archived
                    ? "SuccessFgBrush"
                    : (status.State == CardEjectArchiveState.Error
                        ? "ErrorFgBrush"
                        : (status.State == CardEjectArchiveState.NotCopied || status.State == CardEjectArchiveState.Partial
                            ? "WarnFgBrush"
                            : "TextMutedBrush"));
                iconPath.SetResourceReference(System.Windows.Shapes.Path.FillProperty, iconBrushKey);
                iconCanvas.Children.Add(iconPath);
                iconVb.Child = iconCanvas;
                Grid.SetColumn(iconVb, 0);
                rowGrid.Children.Add(iconVb);

                StackPanel textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

                Grid topLine = new Grid();
                topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock titleTb = new TextBlock
                {
                    Text = string.Format("{0} {1}", letter, vol),
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                titleTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeLabel");
                titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                Grid.SetColumn(titleTb, 0);
                topLine.Children.Add(titleTb);

                // Status badge pill (已拷完 / 部分已拷 / 有新增 / 归档异常 / 未拷贝 / 未扫描)
                Border statusPill = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center
                };
                string pillBgKey = "SurfaceLayerBrush";
                string pillBorderKey = "BorderHairlineBrush";
                string pillFgKey = "TextMutedBrush";
                if (status.State == CardEjectArchiveState.Archived)
                {
                    pillBgKey = "SuccessBgBrush";
                    pillBorderKey = "SuccessFgBrush";
                    pillFgKey = "SuccessFgBrush";
                }
                else if (status.State == CardEjectArchiveState.Error)
                {
                    pillBgKey = "WarnBgBrush";
                    pillBorderKey = "ErrorFgBrush";
                    pillFgKey = "ErrorFgBrush";
                }
                else if (status.State == CardEjectArchiveState.Partial)
                {
                    pillBgKey = "InfoBgBrush";
                    pillBorderKey = "InfoFgBrush";
                    pillFgKey = "InfoFgBrush";
                }
                else if (status.State == CardEjectArchiveState.NotCopied)
                {
                    pillBgKey = "WarnBgBrush";
                    pillBorderKey = "WarnFgBrush";
                    pillFgKey = "WarnFgBrush";
                }
                statusPill.SetResourceReference(Border.BackgroundProperty, pillBgKey);
                statusPill.SetResourceReference(Border.BorderBrushProperty, pillBorderKey);

                TextBlock badgeTb = new TextBlock
                {
                    Text = status.BadgeText,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                badgeTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeMicro");
                badgeTb.SetResourceReference(TextBlock.ForegroundProperty, pillFgKey);
                statusPill.Child = badgeTb;
                Grid.SetColumn(statusPill, 1);
                topLine.Children.Add(statusPill);

                textStack.Children.Add(topLine);

                TextBlock subTb = new TextBlock
                {
                    Text = subText,
                    FontFamily = TryFindResource("AppFont") as FontFamily ?? FontFamily,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                subTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                subTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                textStack.Children.Add(subTb);
                Grid.SetColumn(textStack, 1);
                rowGrid.Children.Add(textStack);

                string ejectTip = string.IsNullOrWhiteSpace(subText)
                    ? string.Format("点击立即安全弹出 {0} {1}（{2}）", letter, vol, status.BadgeText)
                    : string.Format("点击立即安全弹出 {0} {1}（{2}）\n{3}", letter, vol, status.BadgeText, subText);
                Button btn = new Button
                {
                    Style = menuBtnStyle,
                    Padding = new Thickness(8, 6, 8, 6),
                    MinHeight = 42,
                    Margin = new Thickness(0, 0, 0, 2),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = rowGrid,
                    ToolTip = ejectTip
                };
                btn.Click += delegate
                {
                    if (EjectCardPickerPopup != null) EjectCardPickerPopup.IsOpen = false;
                    EjectDriveTargetAsync(captured.Path);
                };
                EjectCardPickerPanel.Children.Add(btn);
            }

            if (removableDrives.Count >= 2)
            {
                Separator sep = new Separator { Margin = new Thickness(4, 4, 4, 5) };
                sep.SetResourceReference(Separator.BackgroundProperty, "BorderHairlineBrush");
                EjectCardPickerPanel.Children.Add(sep);

                bool showSplitBulk = archivedPaths.Count > 0 && archivedPaths.Count < removableDrives.Count;
                if (showSplitBulk)
                {
                    Grid bulkGrid = new Grid();
                    bulkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    bulkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
                    bulkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    TextBlock safeText = new TextBlock
                    {
                        Text = string.Format("仅弹已拷完 ({0})", archivedPaths.Count),
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center
                    };
                    safeText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                    safeText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFgBrush");
                    Button safeBtn = new Button
                    {
                        Style = menuBtnStyle,
                        Padding = new Thickness(6, 6, 6, 6),
                        MinHeight = 30,
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        Content = safeText,
                        ToolTip = "仅安全弹出已标记为「已拷完」的存储卡，保留未拷贝或未扫描的卡片"
                    };
                    safeBtn.Click += delegate
                    {
                        if (EjectCardPickerPopup != null) EjectCardPickerPopup.IsOpen = false;
                        EjectMultipleDrivesAsync(archivedPaths);
                    };
                    Grid.SetColumn(safeBtn, 0);
                    bulkGrid.Children.Add(safeBtn);

                    TextBlock allText = new TextBlock
                    {
                        Text = string.Format("全部弹出 ({0})", removableDrives.Count),
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center
                    };
                    allText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                    allText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                    Button allBtn = new Button
                    {
                        Style = menuBtnStyle,
                        Padding = new Thickness(6, 6, 6, 6),
                        MinHeight = 30,
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        Content = allText,
                        ToolTip = "安全弹出全部已接入的存储卡"
                    };
                    allBtn.Click += delegate
                    {
                        if (EjectCardPickerPopup != null) EjectCardPickerPopup.IsOpen = false;
                        EjectMultipleDrivesAsync(allPaths);
                    };
                    Grid.SetColumn(allBtn, 2);
                    bulkGrid.Children.Add(allBtn);

                    EjectCardPickerPanel.Children.Add(bulkGrid);
                }
                else
                {
                    TextBlock allText = new TextBlock
                    {
                        Text = string.Format("全部安全弹出 ({0} 张卡)", removableDrives.Count),
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center
                    };
                    allText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeLabel");
                    allText.SetResourceReference(TextBlock.ForegroundProperty,
                        archivedPaths.Count == removableDrives.Count ? "SuccessFgBrush" : "AccentBrush");

                    Button allBtn = new Button
                    {
                        Style = menuBtnStyle,
                        Padding = new Thickness(8, 6, 8, 6),
                        MinHeight = 32,
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        Content = allText
                    };
                    allBtn.Click += delegate
                    {
                        if (EjectCardPickerPopup != null) EjectCardPickerPopup.IsOpen = false;
                        EjectMultipleDrivesAsync(allPaths);
                    };
                    EjectCardPickerPanel.Children.Add(allBtn);
                }
            }

            UpdateEjectCardPickerPopupOffset();
            EjectCardPickerPopup.IsOpen = true;
        }

        private async void EjectDriveTargetAsync(string driveTarget)
        {
            if (_isCopying || _isEjecting || string.IsNullOrWhiteSpace(driveTarget))
                return;

            string targetRoot = "";
            try { targetRoot = IOPath.GetPathRoot(driveTarget) ?? ""; } catch { }

            _isEjecting = true;
            UpdateEjectButtonState();
            if (_openDetailWindow != null) _openDetailWindow.ReleaseActiveMediaHandle();
            ResetThumbnailPipeline();

            List<string> protectedTargets = BuildProtectedPathsForEject(driveTarget);
            string msg = "";
            bool ok = false;
            try
            {
                ok = await Task.Run(delegate
                {
                    string m;
                    bool res = DriveService.EjectRemovableDrive(driveTarget, protectedTargets, out m);
                    msg = m;
                    return res;
                });
            }
            catch (Exception ex)
            {
                ok = false;
                msg = "安全弹出异常：" + ex.Message;
            }
            finally
            {
                _isEjecting = false;
            }

            if (_isClosingApp) return;

            AppendLog(msg);
            if (ok)
            {
                string ejectedKey = NormalizeDriveRootKey(driveTarget);
                if (!string.IsNullOrEmpty(ejectedKey))
                {
                    _sessionCardArchiveStatuses.Remove(ejectedKey);
                    _loadedCardHistoryMatches.Remove(ejectedKey);
                }
                if (!string.IsNullOrEmpty(targetRoot) && _activeSources != null && _activeSources.Count > 0)
                {
                    List<string> matchingActive = new List<string>();
                    foreach (IngestSourceEntry s in _activeSources)
                    {
                        string sr = "";
                        try { sr = IOPath.GetPathRoot(s.RootPath) ?? ""; } catch { }
                        if (string.Equals(s.RootPath, driveTarget, StringComparison.OrdinalIgnoreCase)
                            || (!string.IsNullOrEmpty(sr) && string.Equals(sr, targetRoot, StringComparison.OrdinalIgnoreCase)))
                        {
                            matchingActive.Add(s.RootPath);
                        }
                    }
                    if (matchingActive.Count >= _activeSources.Count && matchingActive.Count > 0)
                        ClearSelectedSource();
                    else
                    {
                        foreach (string mp in matchingActive)
                            RemoveSingleActiveSource(mp, true);
                    }
                }
                RefreshDrivesListAsync(true);
                UpdateEjectButtonState();
                ShowInlineToast(msg, "success");
            }
            else
            {
                UpdateEjectButtonState();
                ShowInlineToast(msg, "warn");
            }
        }

        private async void EjectMultipleDrivesAsync(List<string> driveTargets)
        {
            if (_isCopying || _isEjecting || driveTargets == null || driveTargets.Count == 0)
                return;

            _isEjecting = true;
            UpdateEjectButtonState();
            if (_openDetailWindow != null) _openDetailWindow.ReleaseActiveMediaHandle();
            ResetThumbnailPipeline();

            int okCount = 0;
            int failCount = 0;
            List<string> logs = new List<string>();
            List<string> ejectedRoots = new List<string>();
            List<string> protectedTargets = BuildProtectedPathsForEject(null);

            try
            {
                await Task.Run(delegate
                {
                    foreach (string path in driveTargets)
                    {
                        if (string.IsNullOrWhiteSpace(path)) continue;
                        string m;
                        bool res = DriveService.EjectRemovableDrive(path, protectedTargets, out m);
                        logs.Add(m);
                        if (res)
                        {
                            okCount++;
                            try
                            {
                                string r = IOPath.GetPathRoot(path);
                                if (!string.IsNullOrEmpty(r)) ejectedRoots.Add(r);
                            }
                            catch { }
                        }
                        else
                        {
                            failCount++;
                        }
                    }
                });
            }
            finally
            {
                _isEjecting = false;
            }

            if (_isClosingApp) return;

            foreach (string line in logs)
                AppendLog(line);

            if (ejectedRoots.Count > 0)
            {
                foreach (string er in ejectedRoots)
                {
                    string ek = NormalizeDriveRootKey(er);
                    if (!string.IsNullOrEmpty(ek))
                    {
                        _sessionCardArchiveStatuses.Remove(ek);
                        _loadedCardHistoryMatches.Remove(ek);
                    }
                }
            }

            if (ejectedRoots.Count > 0 && _activeSources != null && _activeSources.Count > 0)
            {
                List<string> toRemove = new List<string>();
                foreach (IngestSourceEntry s in _activeSources)
                {
                    string sr = "";
                    try { sr = IOPath.GetPathRoot(s.RootPath) ?? ""; } catch { }
                    foreach (string er in ejectedRoots)
                    {
                        if (!string.IsNullOrEmpty(sr) && string.Equals(sr, er, StringComparison.OrdinalIgnoreCase))
                        {
                            toRemove.Add(s.RootPath);
                            break;
                        }
                    }
                }
                if (toRemove.Count >= _activeSources.Count && toRemove.Count > 0)
                    ClearSelectedSource();
                else
                {
                    foreach (string mp in toRemove)
                        RemoveSingleActiveSource(mp, true);
                }
            }

            RefreshDrivesListAsync(true);
            UpdateEjectButtonState();

            if (failCount == 0 && okCount > 0)
                ShowInlineToast(string.Format("已安全弹出全部 {0} 张存储卡，可放心拔出读卡器。", okCount), "success");
            else if (okCount > 0)
                ShowInlineToast(string.Format("已弹出 {0} 张存储卡，另有 {1} 张可能正被占用无法锁定。", okCount, failCount), "warn");
            else
                ShowInlineToast("未能锁定所选存储卡（可能有窗口正在占用），请关闭后重试。", "warn");
        }

        private void UpdateRescanButtonState()
        {
            if (RescanBtn == null) return;
            bool hasValidSource = false;
            foreach (string sp in GetActiveSourcePaths())
            {
                if (!string.IsNullOrWhiteSpace(sp) && Directory.Exists(sp))
                {
                    hasValidSource = true;
                    break;
                }
            }
            RescanBtn.IsEnabled = !_isCopying && !_isScanning && !_isStartingIngest && (hasValidSource || HasUncommittedSourcePathEdit());
        }

        private void BrowseSourceBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying) return;
            bool hasExisting = GetActiveSourcePaths().Count > 0;
            string title = hasExisting
                ? "选择素材源文件夹（替换当前源 · 支持 Ctrl / Shift 多选）"
                : "选择存储卡根目录或素材文件夹（支持 Ctrl / Shift 多选）";
            List<string> picked = Win11Backdrop.PickFolders(this, title, _activeSourceDir);
            if (picked == null || picked.Count == 0) return;
            SetActiveSourcesAndScan(picked);
        }

        private void RescanBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isScanning || _isStartingIngest) return;
            if (HasUncommittedSourcePathEdit())
            {
                CommitSourcePathBoxInput(true);
                return;
            }
            List<string> valid = new List<string>();
            foreach (string sp in GetActiveSourcePaths())
            {
                if (!string.IsNullOrWhiteSpace(sp) && Directory.Exists(sp))
                    valid.Add(sp);
            }
            if (valid.Count == 0)
            {
                UpdateRescanButtonState();
                ShowInlineToast("源目录不可用，请重新选择存储卡或素材文件夹。", "warn");
                return;
            }
            if (!_isCopying) UpdateTaskbarProgress(System.Windows.Shell.TaskbarItemProgressState.None, 0.0);
            SetActiveSourcesAndScan(valid);
        }

        private void EjectDriveBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isEjecting || EjectCardPickerPopup == null) return;

            CloseAllPopupsExcept(EjectCardPickerPopup);

            if (EjectCardPickerPopup.IsOpen)
            {
                EjectCardPickerPopup.IsOpen = false;
                return;
            }
            if ((DateTime.UtcNow - _ejectPickerClosedUtc).TotalMilliseconds < 220)
                return;

            List<DriveSourceInfo> removableDrives = GetRemovableDrivesSnapshot();
            if (removableDrives.Count == 0)
            {
                // Fallback if active removable drive wasn't yet in _drives snapshot
                List<string> activeRemovable = GetActiveRemovableDrivePaths();
                foreach (string p in activeRemovable)
                {
                    string letter = (p ?? "").TrimEnd('\\', '/');
                    removableDrives.Add(new DriveSourceInfo
                    {
                        Path = p,
                        VolumeName = "存储卡",
                        DisplayLabel = letter + " 存储卡",
                        IsRemovable = true
                    });
                }
            }

            if (removableDrives.Count == 0)
            {
                UpdateEjectButtonState();
                ShowInlineToast("未检测到可安全弹出的可移动存储卡。", "info");
                return;
            }

            ShowEjectCardPickerPopup(removableDrives);
        }

        private void ClearSourceBtn_Click(object sender, RoutedEventArgs e)
        {
            ClearSelectedSource();
        }

        private bool _isDirectTargetMode = false;
        private string _lastArchivedMatchedDir = "";
        private string _lastArchivedMatchedSecondaryDir = "";
        private int _targetProbeGen = 0;

        private void ClearSelectedSource()
        {
            if (_isCopying) return;
            if (_scanCts != null) { try { _scanCts.Cancel(); } catch { } }
            _scanCts = null;
            _isScanning = false;
            _isSilentRescan = false;
            SetScanSpinnerActive(false);
            ClearTargetVerifyStateAndBanner(true);
            ResetThumbnailPipeline();

            string clearedSummary = GetActiveSourcesSummaryForLog();
            _activeSourceDir = "";
            _activeSources.Clear();
            _perSourceItems.Clear();
            _loadedCardHistoryMatches.Clear();
            _activeSourceFilter = "";
            _activeCameraFilter = "";
            _userChoseScopeDimension = false;
            _userEditedDate = false;
            _lastScanEarliestDate = null;
            _lastCopiedVideoRawPaths.Clear();
            _lastCopiedPixelShiftPaths.Clear();
            _lastFailedItems.Clear();
            _historyNewItems.Clear();
            _lastReportPath = "";

            _isLoadingUi = true;
            try
            {
                if (ShootDatePicker != null) ShootDatePicker.SelectedDate = DateTime.Today;
                if (InspectorSearchBox != null) InspectorSearchBox.Text = "";
                if (OnlyFlaggedFilterCheck != null) OnlyFlaggedFilterCheck.IsChecked = false;
                if (OnlySelectedFilterCheck != null) OnlySelectedFilterCheck.IsChecked = false;
                if (OnlyErrorsFilterCheck != null)
                {
                    OnlyErrorsFilterCheck.IsChecked = false;
                    OnlyErrorsFilterCheck.Visibility = Visibility.Collapsed;
                }
                _activeOrientationFilter = "";
                if (OrientAllRadio != null) OrientAllRadio.IsChecked = true;
                if (OrientLandscapeRadio != null) OrientLandscapeRadio.IsChecked = false;
                if (OrientPortraitRadio != null) OrientPortraitRadio.IsChecked = false;
            }
            finally
            {
                _isLoadingUi = false;
            }

            UpdateSourceBarDisplay();
            RebuildActiveSourcesChips();
            UpdateEjectButtonState();
            UpdateRescanButtonState();
            UpdateInspectorFilterButtonVisual();

            if (SourceStatusHintText != null)
            {
                SourceStatusHintText.Text = "";
                SourceStatusHintText.Visibility = Visibility.Collapsed;
            }
            if (CompletionActionBanner != null)
                CompletionActionBanner.Visibility = Visibility.Collapsed;
            _hasCompletedIngestOnCurrentSource = false;
            _lastArchivedMatchedDir = "";
            _lastArchivedMatchedSecondaryDir = "";
            if (ResumeHistoryTargetBtn != null)
                ResumeHistoryTargetBtn.Visibility = Visibility.Collapsed;
            if (SelectHistoryNewOnlyBtn != null)
                SelectHistoryNewOnlyBtn.Visibility = Visibility.Collapsed;
            if (CardHistoryBanner != null)
                CardHistoryBanner.Visibility = Visibility.Collapsed;
            _lastNonNikonSummary = null;
            _nonNikonBannerDismissed = false;
            if (NonNikonNoticeBanner != null)
                NonNikonNoticeBanner.Visibility = Visibility.Collapsed;
            if (PreflightWarningBanner != null)
                PreflightWarningBanner.Visibility = Visibility.Collapsed;

            CloseActiveConfirmWindow();
            if (_openDetailWindow != null)
            {
                FileDetailWindow staleDet = _openDetailWindow;
                _openDetailWindow = null;
                SafeCloseWindow(staleDet);
            }
            _allItems = new List<MediaItem>();
            _allItemsVersion++;
            _filteredItems = new List<MediaItem>();
            ReleaseAllInspectorViewSources();
            _pairedGroupIndex = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
            SetFocusedInspectorItem(null, false);
            _selectionAnchorItem = null;
            _selectionAnchorTargetState = true;
            _stats = new Dictionary<string, CategoryStats>(StringComparer.Ordinal);
            foreach (string cat in MediaCategories.All)
                _stats[cat] = new CategoryStats(cat);
            _activeCategory = MediaCategories.NEF;
            _subFilterState.Reset();
            _activeCameraFilter = "";
            _detectedCameras.Clear();

            ResetProgressStripToIdle();
            UpdateTaskbarProgress(System.Windows.Shell.TaskbarItemProgressState.None, 0.0);

            RebuildScopeBar();
            RebuildCategoryCards();
            RebuildSubFilterPills();
            RebuildInspectorList();
            UpdateSelectionSummaries();
            UpdateTargetPreviews();

            if (!string.IsNullOrEmpty(clearedSummary))
                AppendLog("已清除当前素材源并重置素材列表：" + clearedSummary);
        }

        private static bool HasFileDropData(DragEventArgs e)
        {
            try { return e != null && e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop); }
            catch { return false; }
        }

        private void ShowDropOverlay()
        {
            _dropOverlayState.OnDragActive(true);
            if (DropOverlayBorder != null && DropOverlayBorder.Visibility != Visibility.Visible)
                DropOverlayBorder.Visibility = Visibility.Visible;

            if (_dragOverlayWatchdog == null)
            {
                _dragOverlayWatchdog = new System.Windows.Threading.DispatcherTimer();
                _dragOverlayWatchdog.Interval = TimeSpan.FromMilliseconds(120);
                _dragOverlayWatchdog.Tick += DragOverlayWatchdog_Tick;
            }
            if (!_dragOverlayWatchdog.IsEnabled)
                _dragOverlayWatchdog.Start();
        }

        private void HideDropOverlay()
        {
            _dropOverlayState.OnDropOrCancel();
            if (DropOverlayBorder != null && DropOverlayBorder.Visibility != Visibility.Collapsed)
                DropOverlayBorder.Visibility = Visibility.Collapsed;
            if (_dragOverlayWatchdog != null && _dragOverlayWatchdog.IsEnabled)
                _dragOverlayWatchdog.Stop();
        }

        private void ScheduleDeferredDropOverlayHide()
        {
            if (!_dropOverlayState.IsVisible) return;
            int leaveGen = _dropOverlayState.BeginDeferredDragLeave();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(delegate
            {
                if (_isClosingApp) return;
                if (_dropOverlayState.CompleteDeferredDragLeave(leaveGen))
                {
                    if (DropOverlayBorder != null && DropOverlayBorder.Visibility != Visibility.Collapsed)
                        DropOverlayBorder.Visibility = Visibility.Collapsed;
                    if (_dragOverlayWatchdog != null && _dragOverlayWatchdog.IsEnabled)
                        _dragOverlayWatchdog.Stop();
                }
            }));
        }

        private void DragOverlayWatchdog_Tick(object sender, EventArgs e)
        {
            if (_isClosingApp || !_dropOverlayState.IsVisible)
            {
                if (_dragOverlayWatchdog != null) _dragOverlayWatchdog.Stop();
                return;
            }
            if (!Win11Backdrop.IsActiveDragStillInsideWindow(this))
                HideDropOverlay();
        }

        private void HandleWindowFileDrag(DragEventArgs e)
        {
            if (!HasFileDropData(e))
            {
                HideDropOverlay();
                return;
            }
            bool allow = !_isCopying;
            e.Effects = allow ? DragDropEffects.Copy : DragDropEffects.None;
            if (allow)
                ShowDropOverlay();
            else
                HideDropOverlay();
            e.Handled = true;
        }

        private void Window_PreviewDragEnter(object sender, DragEventArgs e)
        {
            HandleWindowFileDrag(e);
        }

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            HandleWindowFileDrag(e);
        }

        private void Window_PreviewDragLeave(object sender, DragEventArgs e)
        {
            ScheduleDeferredDropOverlayHide();
        }

        private void Window_PreviewDrop(object sender, DragEventArgs e)
        {
            HideDropOverlay();
            if (!HasFileDropData(e)) return;
            e.Handled = true;
            if (_isCopying) return;
            string[] dropped = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (dropped == null || dropped.Length == 0) return;

            List<string> dirs = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in dropped)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string dir = File.Exists(raw) ? IOPath.GetDirectoryName(raw) : raw;
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                string norm = IngestSourceEntry.NormalizeSourceKey(dir);
                if (!string.IsNullOrEmpty(norm) && seen.Add(norm))
                    dirs.Add(norm);
            }
            if (dirs.Count == 0) return;

            bool append = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && GetActiveSourcePaths().Count > 0;
            if (append)
            {
                MergeAndScanAppendedSources(dirs);
            }
            else
            {
                SetActiveSourcesAndScan(dirs);
            }
        }

        private void SetActiveSourceAndScan(string dirPath)
        {
            SetActiveSourceAndScan(dirPath, false);
        }

        private void SetActiveSourceAndScan(string dirPath, bool preserveCompletionBanner)
        {
            if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath)) return;
            SetActiveSourcesAndScan(new List<string> { dirPath }, preserveCompletionBanner);
        }

        private void SetActiveSourcesAndScan(IList<string> dirPaths)
        {
            SetActiveSourcesAndScan(dirPaths, false);
        }

        private async void SetActiveSourcesAndScan(IList<string> dirPaths, bool preserveCompletionBanner)
        {
            List<string> existing = new List<string>();
            if (dirPaths != null)
            {
                foreach (string p in dirPaths)
                {
                    if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
                        existing.Add(p);
                }
            }
            if (existing.Count == 0) return;

            List<string> droppedNested;
            List<string> collapsedExisting = IngestSourceEntry.CollapseNestedPaths(existing, out droppedNested);
            if (collapsedExisting.Count == 0) return;
            if (droppedNested.Count > 0 && !preserveCompletionBanner)
            {
                string collapseMsg = string.Format("已自动合并被前级目录覆盖的 {0} 个子目录，避免文件重复。", droppedNested.Count);
                AppendLog(collapseMsg);
                ShowInlineToast(collapseMsg, "info");
            }

            List<IngestSourceEntry> entries = IngestSourceEntry.BuildEntries(collapsedExisting, _drives);
            if (entries.Count == 0) return;

            if (_scanCts != null) { try { _scanCts.Cancel(); } catch { } }
            CancellationTokenSource myCts = new CancellationTokenSource();
            _scanCts = myCts;
            CancellationToken token = myCts.Token;
            ClearTargetVerifyStateAndBanner(true);
            ResetThumbnailPipeline();

            _activeSources = entries;
            _perSourceItems = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
            _activeSourceDir = entries[0].RootPath;
            _activeSourceFilter = "";
            _userEditedDate = false;
            HideNewCardPromptBanner();
            UpdateSourceBarDisplay();
            RebuildActiveSourcesChips();
            UpdateEjectButtonState();

            _isSilentRescan = preserveCompletionBanner;
            _isScanning = true;
            _lastSessionArchiveSnapshot = null;
            if (!preserveCompletionBanner)
            {
                _hasCompletedIngestOnCurrentSource = false;
                _lastFailedItems.Clear();
                CompletionActionBanner.Visibility = Visibility.Collapsed;
                if (OnlyErrorsFilterCheck != null)
                {
                    _isLoadingUi = true;
                    OnlyErrorsFilterCheck.IsChecked = false;
                    OnlyErrorsFilterCheck.Visibility = Visibility.Collapsed;
                    _isLoadingUi = false;
                    UpdateInspectorFilterButtonVisual();
                }
                ResetProgressStripToIdle();
            }
            UpdateTargetPreviews();
            UpdateRescanButtonState();
            UpdateStartIngestAvailability();
            UpdateVerifyTargetNowButtonState();
            UpdateRetryFailedButtonState();
            UpdateInspectorEmptyState();
            if (!preserveCompletionBanner)
                UpdateScanOverlayProgress(0, 0, "init", entries.Count);
            _lastArchivedMatchedDir = "";
            _lastArchivedMatchedSecondaryDir = "";
            _lastSessionArchiveSnapshot = null;
            _historyNewItems.Clear();
            if (ResumeHistoryTargetBtn != null)
                ResumeHistoryTargetBtn.Visibility = Visibility.Collapsed;
            if (SelectHistoryNewOnlyBtn != null)
                SelectHistoryNewOnlyBtn.Visibility = Visibility.Collapsed;
            if (CardHistoryBanner != null)
                CardHistoryBanner.Visibility = Visibility.Collapsed;
            _lastNonNikonSummary = null;
            _nonNikonBannerDismissed = false;
            if (NonNikonNoticeBanner != null)
                NonNikonNoticeBanner.Visibility = Visibility.Collapsed;
            if (PreflightWarningBanner != null)
                PreflightWarningBanner.Visibility = Visibility.Collapsed;
            SourceStatusHintText.Visibility = Visibility.Visible;
            SourceStatusHintText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            bool isMulti = entries.Count >= 2;
            SourceStatusHintText.Text = isMulti
                ? string.Format("正在并行扫描 {0} 张存储卡及元数据...", entries.Count)
                : "正在高速扫描存储卡及 MakerNote 元数据...";
            SelectionSummaryText.Text = "正在扫描媒体分类...";
            AppendLog(isMulti
                ? string.Format("开始多卡并行扫描（{0}）：", entries.Count) + GetActiveSourcesSummaryForLog()
                : ("开始扫描源目录：" + _activeSourceDir));

            IngestRules rulesSnapshot = _settings.ToRules();
            List<KeyValuePair<IngestSourceEntry, CardHistoryMatch>> perSourceHistoryMatches =
                new List<KeyValuePair<IngestSourceEntry, CardHistoryMatch>>();
            bool scanCompleted = false;
            bool scanSucceeded = false;
            try
            {
                DateTime lastScanUi = DateTime.MinValue;
                object scanUiSync = new object();
                MultiScanResult multiRes = await Task.Run(delegate
                {
                    MultiScanResult mr = MediaScanner.ScanMultiple(entries, rulesSnapshot, token, delegate(int count, int total, string stage)
                    {
                        lock (scanUiSync)
                        {
                            DateTime now = DateTime.UtcNow;
                            if (total > 0 && count < total && (now - lastScanUi).TotalMilliseconds < 90)
                                return;
                            if (total == 0 && count > 1 && (now - lastScanUi).TotalMilliseconds < 120)
                                return;
                            lastScanUi = now;
                        }
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            if (token.IsCancellationRequested || scanCompleted || !ReferenceEquals(_scanCts, myCts)) return;
                            if (stage == "discover")
                            {
                                SourceStatusHintText.Text = isMulti
                                    ? string.Format("正在并行枚举 {0} 个源：已发现 {1} 个文件...", entries.Count, count)
                                    : string.Format("正在枚举存储卡目录：已发现 {0} 个文件...", count);
                                SelectionSummaryText.Text = string.Format("正在发现文件 ({0})...", count);
                            }
                            else
                            {
                                SourceStatusHintText.Text = isMulti
                                    ? string.Format("正在并行解析 {0} 个源元数据：{1} / {2}...", entries.Count, count, total)
                                    : string.Format("正在并行解析元数据：{0} / {1}...", count, total);
                                SelectionSummaryText.Text = string.Format("正在解析媒体元数据 {0}/{1}...", count, total);
                            }
                            if (!preserveCompletionBanner)
                                UpdateScanOverlayProgress(count, total, stage, entries.Count);
                        }));
                    });
                    if (!token.IsCancellationRequested && mr != null && mr.Sources.Count > 0)
                    {
                        foreach (IngestSourceEntry se in mr.Sources)
                        {
                            List<MediaItem> subItems;
                            if (mr.PerSourceItems.TryGetValue(se.RootPath, out subItems) && subItems != null && subItems.Count > 0)
                            {
                                try
                                {
                                    CardHistoryMatch m = IngestHistoryStore.MatchCard(subItems);
                                    perSourceHistoryMatches.Add(new KeyValuePair<IngestSourceEntry, CardHistoryMatch>(se, m));
                                }
                                catch { }
                            }
                        }
                    }
                    return mr;
                }, token);

                scanCompleted = true;
                if (token.IsCancellationRequested) return;

                ScanResult scanRes = multiRes.Merged;
                _lastScanErrorCount = scanRes.ScanErrors != null ? scanRes.ScanErrors.Count : 0;
                if (_lastScanErrorCount > 0)
                {
                    AppendLog(string.Format("[扫描警告] 扫描过程中有 {0} 处文件或目录读取失败（例如：{1}），请检查读卡器连接。",
                        _lastScanErrorCount, scanRes.ScanErrors[0]));
                    ShowInlineToast(string.Format("扫描发现 {0} 处读取错误，请检查读卡器与日志！", _lastScanErrorCount), "warn");
                }
                if (scanRes.SkippedReparseCount > 0)
                {
                    AppendLog(string.Format("[安全提示] 已跳过 {0} 个符号链接/目录联接重解析点，防止越界拷贝或删源。", scanRes.SkippedReparseCount));
                }
                CloseActiveConfirmWindow();
                if (_openDetailWindow != null)
                {
                    FileDetailWindow staleDet = _openDetailWindow;
                    _openDetailWindow = null;
                    SafeCloseWindow(staleDet);
                }
                _activeSources = multiRes.Sources;
                _perSourceItems = multiRes.PerSourceItems;
                _allItems = scanRes.Items;
                _allItemsVersion++;
                ReleaseInactiveInspectorViewSources();
                _pairedGroupIndex = MediaScanner.BuildPairedGroupIndex(_allItems);
                SetFocusedInspectorItem(null, false);
                _selectionAnchorItem = null;
                _selectionAnchorTargetState = true;
                _stats = scanRes.Stats;
                if (IsOtherCategoryHidden())
                {
                    foreach (MediaItem it in _allItems)
                    {
                        if (IsHiddenOtherItem(it))
                            it.IsSelected = false;
                    }
                    RebuildScopedStatsFromItems();
                }
                _lastCopiedVideoRawPaths.Clear();
                _lastCopiedPixelShiftPaths.Clear();

                if (!_userEditedDate && scanRes.EarliestShootDate.HasValue)
                {
                    _isLoadingUi = true;
                    ShootDatePicker.SelectedDate = scanRes.EarliestShootDate.Value.Date;
                    _isLoadingUi = false;
                }

                // Preserve AllScope or auto-select first non-empty visible category
                int visibleTotalAfterScan = CountVisibleSourceItems();
                bool currentHasItems = (_activeCategory == MediaCategories.AllScope && visibleTotalAfterScan > 0)
                    || (_stats.ContainsKey(_activeCategory) && _stats[_activeCategory].Count > 0);
                if (!currentHasItems)
                {
                    if (visibleTotalAfterScan == 0)
                    {
                        _activeCategory = MediaCategories.AllScope;
                    }
                    else
                    {
                        foreach (string cat in MediaCategories.All)
                        {
                            if (_stats[cat].Count > 0) { _activeCategory = cat; break; }
                        }
                    }
                }
                _subFilterState.Reset();
                _activeSourceFilter = "";
                _activeCameraFilter = "";
                _userChoseScopeDimension = false;
                _activeOrientationFilter = "";
                _isLoadingUi = true;
                try
                {
                    if (OrientAllRadio != null) OrientAllRadio.IsChecked = true;
                    if (OrientLandscapeRadio != null) OrientLandscapeRadio.IsChecked = false;
                    if (OrientPortraitRadio != null) OrientPortraitRadio.IsChecked = false;
                }
                finally
                {
                    _isLoadingUi = false;
                }
                UpdateInspectorFilterButtonVisual();
                _lastScanEarliestDate = scanRes.EarliestShootDate;
                _lastNonNikonSummary = scanRes.NonNikonSummary;
                _nonNikonBannerDismissed = false;

                IngestRules effRules = BuildEffectiveIngestRules();
                foreach (MediaItem it in _allItems)
                    it.RefreshRelativePathPreview(effRules);

                RebuildScopedStatsFromItems();
                UpdateSourceBarDisplay();
                RebuildScopeBar();
                RebuildActiveSourcesChips();
                RebuildCategoryCards();
                RebuildSubFilterPills();
                RebuildInspectorList();
                UpdateSelectionSummaries();
                UpdateTargetPreviews();
                UpdateNonNikonNoticeBanner(true);
                string hifSummary = _stats.ContainsKey(MediaCategories.HIF) && _stats[MediaCategories.HIF].Count > 0
                    ? string.Format(" HIF:{0}", _stats[MediaCategories.HIF].Count)
                    : string.Empty;
                string h264Summary = _stats.ContainsKey(MediaCategories.H264) && _stats[MediaCategories.H264].Count > 0
                    ? string.Format(" H264:{0}", _stats[MediaCategories.H264].Count)
                    : string.Empty;
                AppendLog(string.Format("扫描完成{0}：共发现 {1} 个文件，其中 NEF:{2} JPG:{3}{4} NEV:{5} R3D:{6} ProRes:{7} H265:{8}{9}。",
                    _activeSources.Count >= 2 ? string.Format("（{0} 源合并）", _activeSources.Count) : "",
                    _allItems.Count,
                    _stats[MediaCategories.NEF].Count,
                    _stats[MediaCategories.JPG].Count,
                    hifSummary,
                    _stats[MediaCategories.NEV].Count,
                    _stats[MediaCategories.R3D].Count,
                    _stats[MediaCategories.ProRes].Count,
                    _stats[MediaCategories.H265].Count,
                    h264Summary));

                ApplyMultiCardHistoryMatches(perSourceHistoryMatches);
                scanSucceeded = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    SourceStatusHintText.Visibility = Visibility.Visible;
                    SourceStatusHintText.Text = "扫描失败：" + ex.Message;
                    AppendLog("[错误] 扫描目录失败: " + ex.Message);
                }
            }
            finally
            {
                scanCompleted = true;
                if (ReferenceEquals(_scanCts, myCts))
                {
                    _isScanning = false;
                    _isSilentRescan = false;
                    if (scanSucceeded && !token.IsCancellationRequested)
                        UpdateSourceStatusHintText();
                    UpdateRescanButtonState();
                    UpdateStartIngestAvailability();
                    UpdateVerifyTargetNowButtonState();
                    UpdateRetryFailedButtonState();
                    UpdateInspectorEmptyState();
                }
            }
        }

        // ------------------------------------------------------------
        // Destination Naming, Space Check & Rule Previews
        // ------------------------------------------------------------
        private void TargetDirModeRadio_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _isCopying) return;
            RadioButton rb = sender as RadioButton;
            bool wantDirect = (rb != null && rb.Tag != null && string.Equals(rb.Tag.ToString(), "direct", StringComparison.OrdinalIgnoreCase));
            SetTargetDirMode(wantDirect);
        }

        private void SetTargetDirMode(bool isDirect)
        {
            if (_isCopying) return;
            if (RecentDirsPopup != null) RecentDirsPopup.IsOpen = false;
            if (DateStylePopup != null) DateStylePopup.IsOpen = false;

            if (_isDirectTargetMode == isDirect)
            {
                SyncTargetDirModeUi();
                return;
            }

            // Save current text into the leaving mode's dedicated slot so switching never pollutes the other mode
            if (_settings != null)
            {
                string curPri = TargetRootBox != null ? TargetRootBox.Text.Trim() : "";
                string curSec = SecondaryRootBox != null ? SecondaryRootBox.Text.Trim() : "";
                if (_isDirectTargetMode)
                {
                    _settings.DirectTargetDir = curPri;
                    _settings.DirectSecondaryDir = curSec;
                }
                else
                {
                    _settings.TargetRootDir = curPri;
                    _settings.SecondaryRootDir = curSec;
                }
                if (!_isSmokeMode) SettingsStore.Save(_settings);
            }

            _isDirectTargetMode = isDirect;
            bool prevLoading = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                if (_settings != null)
                {
                    if (TargetRootBox != null)
                        TargetRootBox.Text = _isDirectTargetMode ? (_settings.DirectTargetDir ?? "") : (_settings.TargetRootDir ?? "");
                    if (SecondaryRootBox != null)
                        SecondaryRootBox.Text = _isDirectTargetMode ? (_settings.DirectSecondaryDir ?? "") : (_settings.SecondaryRootDir ?? "");
                }
                SyncTargetDirModeUi();
            }
            finally
            {
                _isLoadingUi = prevLoading;
            }

            UpdateRecentDirsButtonVisibility();
            UpdateTargetPreviews();
            AppendLog(_isDirectTargetMode
                ? "[归档目标] 已切换为「直入指定目录」模式（不再自动套一层日期文件夹，仍保留 NEF/JPG 分类子目录）。"
                : "[归档目标] 已切换为「按日期建目录」模式。");
        }

        private void SyncTargetDirModeUi()
        {
            if (TargetModeByDateRadio != null) TargetModeByDateRadio.IsChecked = !_isDirectTargetMode;
            if (TargetModeDirectRadio != null) TargetModeDirectRadio.IsChecked = _isDirectTargetMode;
            if (DateNamingPanel != null) DateNamingPanel.Visibility = _isDirectTargetMode ? Visibility.Collapsed : Visibility.Visible;
            if (TargetRootLabelText != null) TargetRootLabelText.Text = _isDirectTargetMode ? "指定归档目录" : "目标根目录";
            if (SecondaryRootLabelText != null) SecondaryRootLabelText.Text = _isDirectTargetMode ? "副盘指定目录" : "副盘镜像根目录";
            if (TargetRootPlaceholderText != null)
            {
                TargetRootPlaceholderText.Text = _isDirectTargetMode
                    ? "输入或粘贴直入目标目录..."
                    : "输入或粘贴目标根目录...";
            }
            if (SecondaryRootPlaceholderText != null)
            {
                SecondaryRootPlaceholderText.Text = _isDirectTargetMode
                    ? "输入或粘贴副盘直入目录..."
                    : "输入或粘贴副盘根目录...";
            }
            if (RecentTargetDirsBtn != null)
            {
                RecentTargetDirsBtn.ToolTip = _isDirectTargetMode
                    ? "展开收藏地址与最近使用的直入目录（快捷键 Alt+↓）"
                    : "展开收藏地址与最近使用的目标根目录（快捷键 Alt+↓）";
            }
            if (RecentSecondaryDirsBtn != null)
            {
                RecentSecondaryDirsBtn.ToolTip = _isDirectTargetMode
                    ? "展开收藏地址与最近使用的副盘直入目录（快捷键 Alt+↓）"
                    : "展开收藏地址与最近使用的副盘根目录（快捷键 Alt+↓）";
            }
        }

        private void BrowseTargetBtn_Click(object sender, RoutedEventArgs e)
        {
            string title = _isDirectTargetMode
                ? "选择直接归档的目标目录（不额外建日期文件夹）"
                : "选择素材归档存储根目录";
            string seed = TargetRootBox.Text.Trim();
            if (string.IsNullOrEmpty(seed) && _isDirectTargetMode && _settings != null)
                seed = _settings.TargetRootDir ?? "";
            string picked = Win11Backdrop.PickFolder(this, title, seed);
            if (!string.IsNullOrEmpty(picked))
            {
                TargetRootBox.Text = picked;
                RecordRecentTargetDir(picked, false);
            }
        }

        private void BrowseSecondaryBtn_Click(object sender, RoutedEventArgs e)
        {
            if (SecondaryRootBox == null) return;
            string title = _isDirectTargetMode
                ? "选择副盘直接归档的目标目录（DIT 第二份备份，不额外建日期文件夹）"
                : "选择副盘镜像归档根目录 (DIT 第二份备份)";
            string seed = SecondaryRootBox.Text.Trim();
            if (string.IsNullOrEmpty(seed) && _isDirectTargetMode && _settings != null)
                seed = _settings.SecondaryRootDir ?? "";
            string picked = Win11Backdrop.PickFolder(this, title, seed);
            if (!string.IsNullOrEmpty(picked))
            {
                SecondaryRootBox.Text = picked;
                RecordRecentTargetDir(picked, true);
            }
        }

        private void RecordRecentTargetDir(string dirPath, bool isSecondary)
        {
            if (_settings == null) return;
            string norm = IngestSettings.NormalizeRecentDirectoryPath(dirPath);
            if (string.IsNullOrEmpty(norm)) return;

            if (_isDirectTargetMode)
            {
                if (isSecondary)
                {
                    _settings.RecentDirectSecondaryDirs = IngestSettings.RecordRecentDirectory(
                        _settings.RecentDirectSecondaryDirs, norm, IngestSettings.MaxRecentTargetDirs);
                }
                else
                {
                    _settings.RecentDirectTargetDirs = IngestSettings.RecordRecentDirectory(
                        _settings.RecentDirectTargetDirs, norm, IngestSettings.MaxRecentTargetDirs);
                }
            }
            else
            {
                if (isSecondary)
                {
                    _settings.RecentSecondaryRootDirs = IngestSettings.RecordRecentDirectory(
                        _settings.RecentSecondaryRootDirs, norm, IngestSettings.MaxRecentTargetDirs);
                }
                else
                {
                    _settings.RecentTargetRootDirs = IngestSettings.RecordRecentDirectory(
                        _settings.RecentTargetRootDirs, norm, IngestSettings.MaxRecentTargetDirs);
                }
            }

            if (!_isLoadingUi && !_isSmokeMode)
                SettingsStore.Save(_settings);

            UpdateRecentDirsButtonVisibility();
        }

        private List<string> GetActiveRecentDirsList(bool isSecondary)
        {
            if (_settings == null) return null;
            if (_isDirectTargetMode)
                return isSecondary ? _settings.RecentDirectSecondaryDirs : _settings.RecentDirectTargetDirs;
            return isSecondary ? _settings.RecentSecondaryRootDirs : _settings.RecentTargetRootDirs;
        }

        private List<string> GetActiveFavoriteDirsList()
        {
            if (_settings == null) return null;
            return _isDirectTargetMode ? _settings.FavoriteDirectTargetDirs : _settings.FavoriteTargetRootDirs;
        }

        private void SetActiveFavoriteDirsList(List<string> list)
        {
            if (_settings == null) return;
            List<string> safe = list ?? new List<string>();
            if (_isDirectTargetMode)
                _settings.FavoriteDirectTargetDirs = safe;
            else
                _settings.FavoriteTargetRootDirs = safe;
        }

        private bool ToggleFavoriteTargetDir(string dirPath)
        {
            if (_settings == null) return false;
            List<string> cur = GetActiveFavoriteDirsList();
            bool wasFav = IngestSettings.IsDirectoryInList(cur, dirPath);
            bool isNowFav;
            List<string> updated = IngestSettings.ToggleFavoriteDirectory(
                cur, dirPath, IngestSettings.MaxFavoriteTargetDirs, out isNowFav);
            if (!wasFav && !isNowFav && cur != null && cur.Count >= IngestSettings.MaxFavoriteTargetDirs)
            {
                ShowInlineToast(
                    string.Format("收藏地址最多保留 {0} 条，请先取消不常用的收藏。", IngestSettings.MaxFavoriteTargetDirs),
                    "warn");
                return false;
            }

            SetActiveFavoriteDirsList(updated);
            if (!_isLoadingUi && !_isSmokeMode)
                SettingsStore.Save(_settings);
            return isNowFav;
        }

        private void SetDirectoryBarPopupHighlight(bool? openIsSecondary)
        {
            if (TargetRootSplitBorder != null)
                TargetRootSplitBorder.Tag = (openIsSecondary.HasValue && !openIsSecondary.Value) ? "open" : null;
            if (SecondaryRootSplitBorder != null)
                SecondaryRootSplitBorder.Tag = (openIsSecondary.HasValue && openIsSecondary.Value) ? "open" : null;
        }

        private void UpdateRecentDirsButtonVisibility()
        {
            // Dual-segment address bar keeps its right dropdown button permanently visible so the input width never jumps.
            if (RecentTargetDirsBtn != null)
                RecentTargetDirsBtn.Visibility = Visibility.Visible;
            if (RecentSecondaryDirsBtn != null)
                RecentSecondaryDirsBtn.Visibility = Visibility.Visible;
        }

        private void CommitTargetBoxInput(bool isSecondary)
        {
            if (_isLoadingUi || _isCopying) return;
            TextBox box = isSecondary ? SecondaryRootBox : TargetRootBox;
            if (box == null) return;
            string text = box.Text.Trim();
            if (string.IsNullOrEmpty(text)) return;
            string clean = FolderNaming.NormalizeUserDirectoryInput(text);
            if (!FolderNaming.IsValidAbsoluteDirectoryInput(clean))
            {
                ShowInlineToast(isSecondary
                    ? "副盘路径格式无效（请输入完整绝对路径且勿含非法字符），未保存该路径。"
                    : "目标路径格式无效（请输入完整绝对路径且勿含非法字符），未保存该路径。", "warn");
                return;
            }
            if (!clean.StartsWith("\\\\", StringComparison.Ordinal))
            {
                try
                {
                    if (Directory.Exists(clean))
                        RecordRecentTargetDir(clean, isSecondary);
                }
                catch { }
            }
        }

        private void TargetRootBox_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitTargetBoxInput(false);
        }

        private void SecondaryRootBox_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitTargetBoxInput(true);
        }

        private void TargetRootBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            HandleTargetBoxKeyDown(false, e);
        }

        private void SecondaryRootBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            HandleTargetBoxKeyDown(true, e);
        }

        private void HandleTargetBoxKeyDown(bool isSecondary, KeyEventArgs e)
        {
            if (e == null || _isCopying) return;
            if (e.Key == Key.F4 || (e.Key == Key.System && e.SystemKey == Key.Down))
            {
                e.Handled = true;
                ToggleRecentDirsPopup(isSecondary);
                return;
            }
            if (e.Key == Key.Escape && RecentDirsPopup != null && RecentDirsPopup.IsOpen)
            {
                RecentDirsPopup.IsOpen = false;
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                CommitTargetBoxInput(isSecondary);
                UpdateTargetPreviews();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        private void RecentTargetDirsBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleRecentDirsPopup(false);
        }

        private void RecentSecondaryDirsBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleRecentDirsPopup(true);
        }

        private void RecentDirsPopup_Closed(object sender, EventArgs e)
        {
            _recentDirsPopupClosedUtc = DateTime.UtcNow;
            SetDirectoryBarPopupHighlight(null);
        }

        private void ToggleRecentDirsPopup(bool isSecondary)
        {
            if (_isCopying || RecentDirsPopup == null) return;
            CloseAllPopupsExcept(RecentDirsPopup);

            if (RecentDirsPopup.IsOpen)
            {
                bool sameTarget = (_recentPopupIsSecondary == isSecondary);
                RecentDirsPopup.IsOpen = false;
                if (sameTarget) return;
            }
            else if (_recentPopupIsSecondary == isSecondary &&
                     (DateTime.UtcNow - _recentDirsPopupClosedUtc).TotalMilliseconds < 220)
            {
                return;
            }

            ShowRecentDirsPopup(isSecondary);
        }

        private bool IsLocalDriveRootMounted(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return false;
            if (dirPath.StartsWith("\\\\", StringComparison.Ordinal)) return true; // UNC path: never stall UI thread probing network
            if (dirPath.Length >= 2 && dirPath[1] == ':')
            {
                string targetPrefix = dirPath.Substring(0, 2);
                if (_drives != null && _drives.Count > 0)
                {
                    foreach (DriveSourceInfo d in _drives)
                    {
                        if (d != null && !string.IsNullOrEmpty(d.Path) &&
                            d.Path.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    return false;
                }
            }
            return true;
        }

        private void ShowRecentDirsPopup(bool isSecondary)
        {
            if (RecentDirsPopup == null || RecentDirsPopupPanel == null || _settings == null)
                return;

            _recentPopupIsSecondary = isSecondary;
            PopulateRecentDirsPopupContent(isSecondary);

            FrameworkElement anchor = isSecondary
                ? (FrameworkElement)(SecondaryRootSplitBorder != null ? (object)SecondaryRootSplitBorder : RecentSecondaryDirsBtn)
                : (FrameworkElement)(TargetRootSplitBorder != null ? (object)TargetRootSplitBorder : RecentTargetDirsBtn);
            RecentDirsPopup.PlacementTarget = anchor;
            UpdatePopupLeftAlignedOffset(RecentDirsPopup, anchor, 336.0);
            SetDirectoryBarPopupHighlight(isSecondary);
            RecentDirsPopup.IsOpen = true;
        }

        private void PopulateRecentDirsPopupContent(bool isSecondary)
        {
            if (RecentDirsPopupPanel == null || _settings == null)
                return;

            RecentDirsPopupPanel.Children.Clear();

            string activeNorm = IngestSettings.NormalizeRecentDirectoryPath(
                isSecondary
                    ? (SecondaryRootBox != null ? SecondaryRootBox.Text : "")
                    : (TargetRootBox != null ? TargetRootBox.Text : ""));
            string otherNorm = IngestSettings.NormalizeRecentDirectoryPath(
                isSecondary
                    ? (TargetRootBox != null ? TargetRootBox.Text : "")
                    : ((EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true && SecondaryRootBox != null)
                        ? SecondaryRootBox.Text : ""));

            List<string> favDirs = GetActiveFavoriteDirsList() ?? new List<string>();
            List<string> recentDirs = GetActiveRecentDirsList(isSecondary) ?? new List<string>();

            // Deduplicate recent items already shown in Favorites so the dropdown never repeats the same path twice.
            List<string> unpinnedRecent = new List<string>();
            for (int i = 0; i < recentDirs.Count; i++)
            {
                if (!IngestSettings.IsDirectoryInList(favDirs, recentDirs[i]))
                    unpinnedRecent.Add(recentDirs[i]);
            }

            Style menuBtnStyle = TryFindResource("FluentMenuItemButtonStyle") as Style;
            FontFamily iconFont = TryFindResource("IconFont") as FontFamily ?? FontFamily;
            FontFamily appFont = TryFindResource("AppFont") as FontFamily ?? FontFamily;

            bool canQuickPinCurrent = !string.IsNullOrEmpty(activeNorm) && !IngestSettings.IsDirectoryInList(favDirs, activeNorm);
            bool hasAnySection = favDirs.Count > 0 || unpinnedRecent.Count > 0;

            if (canQuickPinCurrent)
            {
                string pinDir = activeNorm;
                Grid pinGrid = new Grid();
                pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                TextBlock starTb = new TextBlock
                {
                    FontFamily = iconFont,
                    Text = "\uE734",
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                starTb.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                Grid.SetColumn(starTb, 0);
                pinGrid.Children.Add(starTb);

                TextBlock pinTitleTb = new TextBlock
                {
                    Text = "收藏当前目录",
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                pinTitleTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                pinTitleTb.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                Grid.SetColumn(pinTitleTb, 1);
                pinGrid.Children.Add(pinTitleTb);

                TextBlock pinPathTb = new TextBlock
                {
                    Text = pinDir,
                    FontFamily = appFont,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                pinPathTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                pinPathTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                Grid.SetColumn(pinPathTb, 2);
                pinGrid.Children.Add(pinPathTb);

                Button pinBtn = new Button
                {
                    Style = menuBtnStyle,
                    Focusable = false,
                    Padding = new Thickness(8, 6, 8, 6),
                    MinHeight = 30,
                    Margin = new Thickness(0, 0, 0, 2),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = pinGrid,
                    ToolTip = "将当前路径固定到「收藏地址」：\n" + pinDir
                };
                pinBtn.Click += delegate(object s, RoutedEventArgs args)
                {
                    args.Handled = true;
                    ToggleFavoriteTargetDir(pinDir);
                    PopulateRecentDirsPopupContent(isSecondary);
                };
                RecentDirsPopupPanel.Children.Add(pinBtn);

                if (hasAnySection)
                {
                    Separator topSep = new Separator { Margin = new Thickness(4, 3, 4, 5) };
                    topSep.SetResourceReference(Separator.BackgroundProperty, "BorderHairlineBrush");
                    RecentDirsPopupPanel.Children.Add(topSep);
                }
            }

            if (favDirs.Count > 0)
            {
                Grid favHeaderGrid = new Grid { Margin = new Thickness(8, 2, 6, 5) };
                favHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                favHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock favHeader = new TextBlock
                {
                    Text = _isDirectTargetMode ? "收藏的直入目录" : "收藏地址",
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                favHeader.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                favHeader.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                Grid.SetColumn(favHeader, 0);
                favHeaderGrid.Children.Add(favHeader);

                TextBlock favCountTb = new TextBlock
                {
                    Text = string.Format("{0}/{1}", favDirs.Count, IngestSettings.MaxFavoriteTargetDirs),
                    FontFamily = appFont,
                    VerticalAlignment = VerticalAlignment.Center
                };
                favCountTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                favCountTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                Grid.SetColumn(favCountTb, 1);
                favHeaderGrid.Children.Add(favCountTb);

                RecentDirsPopupPanel.Children.Add(favHeaderGrid);

                for (int i = 0; i < favDirs.Count; i++)
                {
                    RecentDirsPopupPanel.Children.Add(
                        BuildDirectoryDropdownRow(favDirs[i], isSecondary, true, activeNorm, otherNorm, menuBtnStyle, iconFont, appFont));
                }
            }

            if (unpinnedRecent.Count > 0)
            {
                if (favDirs.Count > 0)
                {
                    Separator midSep = new Separator { Margin = new Thickness(4, 5, 4, 5) };
                    midSep.SetResourceReference(Separator.BackgroundProperty, "BorderHairlineBrush");
                    RecentDirsPopupPanel.Children.Add(midSep);
                }

                Grid recentHeaderGrid = new Grid { Margin = new Thickness(8, 2, 4, 5) };
                recentHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                recentHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock recentHeader = new TextBlock
                {
                    Text = _isDirectTargetMode
                        ? (isSecondary ? "副盘最近直入记录" : "最近直入记录")
                        : (isSecondary ? "副盘历史记录" : "历史记录"),
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                recentHeader.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                recentHeader.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                Grid.SetColumn(recentHeader, 0);
                recentHeaderGrid.Children.Add(recentHeader);

                TextBlock clearLinkTb = new TextBlock { Text = "清空历史" };
                clearLinkTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                clearLinkTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

                Button clearBtn = new Button
                {
                    Style = menuBtnStyle,
                    Focusable = false,
                    Padding = new Thickness(6, 2, 6, 2),
                    MinHeight = 20,
                    VerticalAlignment = VerticalAlignment.Center,
                    Content = clearLinkTb,
                    ToolTip = "清空当前模式的历史记录（保留收藏地址）"
                };
                clearBtn.Click += delegate(object s, RoutedEventArgs args)
                {
                    args.Handled = true;
                    if (_isDirectTargetMode)
                    {
                        if (isSecondary)
                            _settings.RecentDirectSecondaryDirs = new List<string>();
                        else
                            _settings.RecentDirectTargetDirs = new List<string>();
                    }
                    else
                    {
                        if (isSecondary)
                            _settings.RecentSecondaryRootDirs = new List<string>();
                        else
                            _settings.RecentTargetRootDirs = new List<string>();
                    }
                    if (!_isSmokeMode) SettingsStore.Save(_settings);
                    PopulateRecentDirsPopupContent(isSecondary);
                };
                Grid.SetColumn(clearBtn, 1);
                recentHeaderGrid.Children.Add(clearBtn);

                RecentDirsPopupPanel.Children.Add(recentHeaderGrid);

                for (int i = 0; i < unpinnedRecent.Count; i++)
                {
                    RecentDirsPopupPanel.Children.Add(
                        BuildDirectoryDropdownRow(unpinnedRecent[i], isSecondary, false, activeNorm, otherNorm, menuBtnStyle, iconFont, appFont));
                }
            }

            if (!hasAnySection)
            {
                TextBlock emptyTb = new TextBlock
                {
                    Text = canQuickPinCurrent
                        ? "暂无收藏或历史记录。可点击上方按钮收藏当前目录，或通过「浏览...」切换目录后自动记录。"
                        : "暂无收藏或历史记录。在左侧直接输入路径或点击「浏览...」选择目录后会自动记录。",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(8, canQuickPinCurrent ? 6 : 8, 8, 6)
                };
                emptyTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
                emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                RecentDirsPopupPanel.Children.Add(emptyTb);
            }
        }

        private UIElement BuildDirectoryDropdownRow(
            string rawDir,
            bool isSecondary,
            bool isFavorite,
            string activeNorm,
            string otherNorm,
            Style menuBtnStyle,
            FontFamily iconFont,
            FontFamily textFont)
        {
            string capturedDir = rawDir;
            bool isCurrent = !string.IsNullOrEmpty(activeNorm) &&
                string.Equals(capturedDir, activeNorm, StringComparison.OrdinalIgnoreCase);
            bool isUsedByOther = !isCurrent && !string.IsNullOrEmpty(otherNorm) &&
                string.Equals(capturedDir, otherNorm, StringComparison.OrdinalIgnoreCase);
            bool isUnc = capturedDir.StartsWith("\\\\", StringComparison.Ordinal);
            bool mounted = IsLocalDriveRootMounted(capturedDir);

            string leafTitle = capturedDir;
            try
            {
                string root = IOPath.GetPathRoot(capturedDir) ?? "";
                if (!string.Equals(capturedDir, root, StringComparison.OrdinalIgnoreCase))
                {
                    string leaf = IOPath.GetFileName(capturedDir.TrimEnd('\\', '/'));
                    if (!string.IsNullOrEmpty(leaf))
                        leafTitle = leaf;
                }
            }
            catch { }

            Grid outerRow = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            outerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock iconTb = new TextBlock
            {
                FontFamily = iconFont,
                Text = isCurrent ? "\uE73E" : "\uE8B7",
                FontSize = 12,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            iconTb.SetResourceReference(
                TextBlock.ForegroundProperty,
                (isFavorite || isCurrent) ? "AccentBrush" : "TextSecondaryBrush");
            Grid.SetColumn(iconTb, 0);
            rowGrid.Children.Add(iconTb);

            StackPanel textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            TextBlock titleTb = new TextBlock
            {
                Text = leafTitle,
                FontWeight = isCurrent ? FontWeights.Bold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            titleTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeLabel");
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, mounted ? "TextPrimaryBrush" : "TextMutedBrush");
            textStack.Children.Add(titleTb);

            TextBlock pathTb = new TextBlock
            {
                Text = capturedDir,
                FontFamily = textFont,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0)
            };
            pathTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
            pathTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            textStack.Children.Add(pathTb);

            Grid.SetColumn(textStack, 1);
            rowGrid.Children.Add(textStack);

            string badgeText = isCurrent
                ? "当前"
                : (isUsedByOther
                    ? (isSecondary ? "主盘" : "副盘")
                    : (isUnc ? "网络" : (mounted ? "" : "未挂载")));
            if (!string.IsNullOrEmpty(badgeText))
            {
                Border badgeBorder = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                badgeBorder.SetResourceReference(Border.BackgroundProperty, isCurrent ? "InfoBgBrush" : "NeutralBadgeBgBrush");
                TextBlock badgeTb = new TextBlock { Text = badgeText };
                badgeTb.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTiny");
                badgeTb.SetResourceReference(TextBlock.ForegroundProperty, isCurrent ? "AccentBrush" : "TextMutedBrush");
                badgeBorder.Child = badgeTb;
                Grid.SetColumn(badgeBorder, 2);
                rowGrid.Children.Add(badgeBorder);
            }

            Button itemBtn = new Button
            {
                Style = menuBtnStyle,
                Padding = new Thickness(8, 5, 6, 5),
                MinHeight = 36,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = rowGrid,
                ToolTip = capturedDir
            };
            itemBtn.Click += delegate
            {
                if (RecentDirsPopup != null) RecentDirsPopup.IsOpen = false;
                if (isSecondary)
                {
                    if (SecondaryRootBox != null) SecondaryRootBox.Text = capturedDir;
                }
                else
                {
                    if (TargetRootBox != null) TargetRootBox.Text = capturedDir;
                }
                RecordRecentTargetDir(capturedDir, isSecondary);
            };
            Grid.SetColumn(itemBtn, 0);
            outerRow.Children.Add(itemBtn);

            TextBlock favIconTb = new TextBlock
            {
                FontFamily = iconFont,
                Text = isFavorite ? "\uE735" : "\uE734",
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            favIconTb.SetResourceReference(TextBlock.ForegroundProperty, isFavorite ? "AccentBrush" : "TextMutedBrush");

            Button favToggleBtn = new Button
            {
                Style = menuBtnStyle,
                Focusable = false,
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                Margin = new Thickness(2, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = favIconTb,
                ToolTip = isFavorite ? "取消收藏" : "添加到收藏地址"
            };
            favToggleBtn.Click += delegate(object s, RoutedEventArgs args)
            {
                args.Handled = true;
                ToggleFavoriteTargetDir(capturedDir);
                PopulateRecentDirsPopupContent(isSecondary);
            };
            Grid.SetColumn(favToggleBtn, 1);
            outerRow.Children.Add(favToggleBtn);

            return outerRow;
        }

        private void SecondaryBackupToggle_Changed(object sender, RoutedEventArgs e)
        {
            SyncSecondaryBackupVisibility();
            if (_isLoadingUi) return;
            _settings.EnableSecondaryBackup = EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true;
            SettingsStore.Save(_settings);
            UpdateTargetPreviews();
        }

        private void SyncSecondaryBackupVisibility()
        {
            bool enabled = EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true;
            Visibility vis = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (SecondaryBackupPanel != null) SecondaryBackupPanel.Visibility = vis;
            if (TargetSecondaryPreviewPanel != null) TargetSecondaryPreviewPanel.Visibility = vis;
        }

        private void ShootDatePicker_SelectedDateChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            _userEditedDate = true;
            UpdateTargetPreviews();
        }

        private List<string> BuildProtectedPathsForEject(string ejectingTarget)
        {
            List<string> list = new List<string>();
            if (!string.IsNullOrWhiteSpace(_activeProjectMainDir)) list.Add(_activeProjectMainDir);
            if (!string.IsNullOrWhiteSpace(_activeSecondaryMainDir)) list.Add(_activeSecondaryMainDir);
            if (_settings != null)
            {
                if (!string.IsNullOrWhiteSpace(_settings.TargetRootDir)) list.Add(_settings.TargetRootDir);
                if (!string.IsNullOrWhiteSpace(_settings.SecondaryRootDir)) list.Add(_settings.SecondaryRootDir);
            }
            string ejRoot = "";
            try { if (!string.IsNullOrWhiteSpace(ejectingTarget)) ejRoot = (IOPath.GetPathRoot(ejectingTarget) ?? "").TrimEnd('\\', '/'); } catch { }
            foreach (string sp in GetActiveSourcePaths())
            {
                if (string.IsNullOrWhiteSpace(sp)) continue;
                try
                {
                    string sr = (IOPath.GetPathRoot(sp) ?? "").TrimEnd('\\', '/');
                    if (string.IsNullOrEmpty(ejRoot) || !string.Equals(sr, ejRoot, StringComparison.OrdinalIgnoreCase))
                        list.Add(sp);
                }
                catch { }
            }
            return list;
        }

        private void NamingInput_Changed(object sender, TextChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            string rawPri = TargetRootBox != null ? TargetRootBox.Text : "";
            string cleanPri = FolderNaming.NormalizeUserDirectoryInput(rawPri);
            bool priValid = string.IsNullOrEmpty(cleanPri) || FolderNaming.IsValidAbsoluteDirectoryInput(cleanPri);

            string rawSec = SecondaryRootBox != null ? SecondaryRootBox.Text : "";
            string cleanSec = FolderNaming.NormalizeUserDirectoryInput(rawSec);
            bool secValid = string.IsNullOrEmpty(cleanSec) || FolderNaming.IsValidAbsoluteDirectoryInput(cleanSec);

            if (priValid)
            {
                if (_isDirectTargetMode) _settings.DirectTargetDir = cleanPri;
                else _settings.TargetRootDir = cleanPri;
            }
            if (secValid && SecondaryRootBox != null)
            {
                if (_isDirectTargetMode) _settings.DirectSecondaryDir = cleanSec;
                else _settings.SecondaryRootDir = cleanSec;
            }
            if (!_isDirectTargetMode && LocationBox != null)
                _settings.LastLocationText = LocationBox.Text.Trim();

            SettingsStore.Save(_settings);
            UpdateTargetPreviews();
        }

        private void UpdateDateStylePreviewText(string style)
        {
            DateTime previewDt = (ShootDatePicker != null && ShootDatePicker.SelectedDate.HasValue)
                ? ShootDatePicker.SelectedDate.Value
                : DateTime.Today;
            string preview = FolderNaming.BuildStylePreview(style, previewDt);
            if (DateStyleBtnPreviewText != null) DateStyleBtnPreviewText.Text = preview;
            if (DateStylePopupPreviewText != null) DateStylePopupPreviewText.Text = preview;
        }

        private void SyncDateStyleUi(string style)
        {
            string dateSep;
            bool padDigits;
            bool joinWithSpace;
            bool showYear;
            FolderNaming.ParseStyle(style, out dateSep, out padDigits, out joinWithSpace, out showYear);

            bool prevLoading = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                if (DateYearShowRadio != null) DateYearShowRadio.IsChecked = showYear;
                if (DateYearHideRadio != null) DateYearHideRadio.IsChecked = !showYear;

                if (DateSepDashRadio != null) DateSepDashRadio.IsChecked = (dateSep == "dash");
                if (DateSepDotRadio != null) DateSepDotRadio.IsChecked = (dateSep == "dot");
                if (DateSepNoneRadio != null) DateSepNoneRadio.IsChecked = (dateSep == "none");

                bool allowSingle = (dateSep != "none");
                if (DatePadSingleRadio != null) DatePadSingleRadio.IsEnabled = allowSingle;
                if (DatePadDoubleRadio != null) DatePadDoubleRadio.IsChecked = padDigits || !allowSingle;
                if (DatePadSingleRadio != null) DatePadSingleRadio.IsChecked = allowSingle && !padDigits;

                if (DateJoinUnderRadio != null) DateJoinUnderRadio.IsChecked = !joinWithSpace;
                if (DateJoinSpaceRadio != null) DateJoinSpaceRadio.IsChecked = joinWithSpace;

                UpdateDateStylePreviewText(FolderNaming.ComposeStyle(dateSep, padDigits, joinWithSpace, showYear));
            }
            finally
            {
                _isLoadingUi = prevLoading;
            }
        }

        private void DateStyleBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAllPopupsExcept(DateStylePopup);
            if (DateStylePopup == null) return;
            if (DateStylePopup.IsOpen)
            {
                DateStylePopup.IsOpen = false;
                return;
            }
            if ((DateTime.UtcNow - _dateStylePopupClosedUtc).TotalMilliseconds < 220)
                return;
            SyncDateStyleUi(_settings != null ? _settings.DateFormatStyle : "dash_pad");
            UpdateDateStylePopupOffset();
            DateStylePopup.IsOpen = true;
        }

        private void DateStylePopup_Closed(object sender, EventArgs e)
        {
            _dateStylePopupClosedUtc = DateTime.UtcNow;
        }

        private void DateStyleOptionRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;

            bool showYear = (DateYearHideRadio == null || DateYearHideRadio.IsChecked != true);
            string dateSep = "dash";
            if (DateSepDotRadio != null && DateSepDotRadio.IsChecked == true) dateSep = "dot";
            else if (DateSepNoneRadio != null && DateSepNoneRadio.IsChecked == true) dateSep = "none";

            bool allowSingle = (dateSep != "none");
            bool padDigits = !allowSingle || (DatePadSingleRadio == null || DatePadSingleRadio.IsChecked != true);
            bool joinWithSpace = (DateJoinSpaceRadio != null && DateJoinSpaceRadio.IsChecked == true);

            string composed = FolderNaming.ComposeStyle(dateSep, padDigits, joinWithSpace, showYear);
            _settings.DateFormatStyle = composed;
            SyncDateStyleUi(composed);
            SettingsStore.Save(_settings);

            if (_settings.SplitByShootDate && _allItems != null)
            {
                IngestRules rules = BuildEffectiveIngestRules();
                foreach (MediaItem it in _allItems)
                    it.RefreshRelativePathPreview(rules);
            }
            UpdateTargetPreviews();
        }

        private void WriteVerifyModeRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            if (WriteModeBufferedRadio != null && WriteModeBufferedRadio.IsChecked == true)
                _settings.WriteVerifyMode = "buffered";
            else
                _settings.WriteVerifyMode = "strict";
            SettingsStore.Save(_settings);
            UpdateStartButtonVisual();
        }

        private void WriteVerifyOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            _settings.ExportMhlCsv = ExportMhlCsvCheck != null && ExportMhlCsvCheck.IsChecked == true;
            SettingsStore.Save(_settings);
        }

        private int CountVisibleSourceItems()
        {
            if (_allItems == null || _allItems.Count == 0) return 0;
            int cnt = 0;
            for (int i = 0; i < _allItems.Count; i++)
            {
                MediaItem it = _allItems[i];
                if (it != null && !IsHiddenOtherItem(it))
                    cnt++;
            }
            return cnt;
        }

        private bool HasAnyVisibleSourceItems()
        {
            return CountVisibleSourceItems() > 0;
        }

        private void FormatSpaceInfoFromFreeBytes(string targetMainDir, long free, long needed, TextBlock infoText)
        {
            if (infoText == null) return;
            infoText.Visibility = Visibility.Visible;
            DiskSpaceAssessment assess = DriveService.EvaluateDiskSpace(
                free, needed, DriveService.GetVolumeDisplayRoot(targetMainDir));
            if (assess.Status == DiskSpaceStatus.Unknown)
            {
                infoText.Text = "无法查询可用空间";
                infoText.Foreground = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gray;
                infoText.FontWeight = FontWeights.Normal;
            }
            else if (assess.Status == DiskSpaceStatus.Insufficient)
            {
                infoText.Text = string.Format("⚠ 空间不足，缺 {0} · 可用 {1} \u2212 已选 {2}",
                    FormatUtilities.FormatCompactBytes(assess.ShortageBytes),
                    FormatUtilities.FormatCompactBytes(free),
                    FormatUtilities.FormatCompactBytes(needed));
                infoText.Foreground = TryFindResource("ErrorFgBrush") as Brush ?? Brushes.Red;
                infoText.FontWeight = FontWeights.SemiBold;
            }
            else if (assess.Status == DiskSpaceStatus.LowHeadroom)
            {
                infoText.Text = needed > 0
                    ? string.Format("⚠ 归档后仅剩 {0} · 可用 {1} \u2212 已选 {2}（建议 ≥ 5 GB）",
                        FormatUtilities.FormatCompactBytes(Math.Max(0, assess.RemainingAfterBytes)),
                        FormatUtilities.FormatCompactBytes(free),
                        FormatUtilities.FormatCompactBytes(needed))
                    : string.Format("⚠ 可用空间偏低 {0}（建议 ≥ 10 GB）",
                        FormatUtilities.FormatCompactBytes(free));
                infoText.Foreground = TryFindResource("WarnFgBrush") as Brush ?? Brushes.Gold;
                infoText.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                infoText.Text = needed > 0
                    ? string.Format("归档后剩余 {0} · 可用 {1} \u2212 已选 {2}",
                        FormatUtilities.FormatCompactBytes(assess.RemainingAfterBytes),
                        FormatUtilities.FormatCompactBytes(free),
                        FormatUtilities.FormatCompactBytes(needed))
                    : string.Format("当前可用 {0}", FormatUtilities.FormatCompactBytes(free));
                infoText.Foreground = TryFindResource("SuccessFgBrush") as Brush ?? Brushes.LightGreen;
                infoText.FontWeight = FontWeights.Normal;
            }
        }

        private List<MediaItem> GetSelectedVisibleItems()
        {
            List<MediaItem> selected = new List<MediaItem>();
            if (_allItems == null) return selected;
            foreach (MediaItem it in _allItems)
            {
                if (it != null && it.IsSelected && !IsHiddenOtherItem(it))
                    selected.Add(it);
            }
            return selected;
        }

        private void UpdateTargetPreviews()
        {
            string root = TargetRootBox.Text.Trim();
            DateTime shootDt = ShootDatePicker.SelectedDate.HasValue ? ShootDatePicker.SelectedDate.Value : DateTime.Today;
            string style = FolderNaming.NormalizeStyle(_settings != null ? _settings.DateFormatStyle : "dash_pad");
            UpdateDateStylePreviewText(style);
            string mainFolder = FolderNaming.BuildMainFolderName(shootDt, LocationBox.Text.Trim(), style);
            List<MediaItem> selectedItems = _isScanning ? new List<MediaItem>() : GetSelectedVisibleItems();
            long needed = _isScanning ? 0 : CalculateSelectedBytes();

            IngestRules effRules = BuildEffectiveIngestRules();
            bool? prevSplitByCamera = _lastPreviewShouldSplitByCamera;
            if (prevSplitByCamera != effRules.ShouldSplitByCamera)
            {
                _lastPreviewShouldSplitByCamera = effRules.ShouldSplitByCamera;
                if (_allItems != null)
                {
                    foreach (MediaItem it in _allItems)
                        it.RefreshRelativePathPreview(effRules);
                }
                if (prevSplitByCamera.HasValue && (_isVerifyingTarget || _lastTargetVerifySummary != null))
                    ClearTargetVerifyStateAndBanner(false);
            }
            bool splitByDate = effRules.SplitByShootDate;
            string groupSuffix = "";
            if (splitByDate)
            {
                List<DateTime> distinctDates = MediaScanner.CollectDistinctShootDates(_allItems, true, IsOtherCategoryHidden());
                if (distinctDates.Count >= 2)
                {
                    string firstStr = FolderNaming.FormatDateStr(distinctDates[0], style);
                    string lastStr = FolderNaming.FormatDateStr(distinctDates[distinctDates.Count - 1], style);
                    groupSuffix += string.Format("\\<拍摄日期>（跨 {0} 天：{1}~{2}）", distinctDates.Count, firstStr, lastStr);
                }
                else
                {
                    groupSuffix += "\\<拍摄日期>";
                }
            }
            if (effRules.ShouldSplitByCard)
                groupSuffix += string.Format("\\<来源卡>（{0} 源）", effRules.ActiveSourceCount);
            else if (effRules.ShouldSplitByCamera)
                groupSuffix += string.Format("\\<机身型号>（{0} 机型）", effRules.ActiveDistinctCameraCount);

            string secGroupSuffix = (splitByDate ? "\\<拍摄日期>" : "")
                + (effRules.ShouldSplitByCard ? "\\<来源卡>" : (effRules.ShouldSplitByCamera ? "\\<机身型号>" : ""));

            if (string.IsNullOrWhiteSpace(root))
            {
                _activeProjectMainDir = "";
                if (!_lastVerifyWasCustomDir && (_isVerifyingTarget || _lastTargetVerifySummary != null))
                    ClearTargetVerifyStateAndBanner(true);
                TargetFullPreviewText.Text = _isDirectTargetMode ? "请先指定归档目标目录" : "请先指定目标根目录";
                TargetFullPreviewText.SetResourceReference(TextBlock.FontFamilyProperty, "AppFont");
                TargetFullPreviewText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                TargetSpaceInfoText.Text = "";
                TargetSpaceInfoText.Visibility = Visibility.Collapsed;
                if (TargetDirectRootWarnText != null)
                {
                    TargetDirectRootWarnText.Text = "";
                    TargetDirectRootWarnText.Visibility = Visibility.Collapsed;
                }
                TriggerTargetExistingProbe("", true);
            }
            else
            {
                string nextMainDir = FolderNaming.ResolveArchiveMainDir(root, _isDirectTargetMode, shootDt, LocationBox.Text.Trim(), style);
                bool dirChanged = !string.Equals(_activeProjectMainDir, nextMainDir, StringComparison.OrdinalIgnoreCase);
                _activeProjectMainDir = nextMainDir;
                if (dirChanged && !_lastVerifyWasCustomDir && (_isVerifyingTarget || _lastTargetVerifySummary != null))
                    ClearTargetVerifyStateAndBanner(true);

                if (string.IsNullOrEmpty(_activeProjectMainDir))
                {
                    TargetFullPreviewText.Text = "⚠ 路径格式无效（请输入完整绝对路径，如 D:\\Photos）";
                    TargetFullPreviewText.SetResourceReference(TextBlock.FontFamilyProperty, "AppFont");
                    TargetFullPreviewText.SetResourceReference(TextBlock.ForegroundProperty, "WarnFgBrush");
                    TargetSpaceInfoText.Text = "";
                    TargetSpaceInfoText.Visibility = Visibility.Collapsed;
                    if (TargetDirectRootWarnText != null)
                    {
                        TargetDirectRootWarnText.Text = "";
                        TargetDirectRootWarnText.Visibility = Visibility.Collapsed;
                    }
                    TriggerTargetExistingProbe("", true);
                }
                else
                {
                    TargetFullPreviewText.Text = _activeProjectMainDir + groupSuffix;
                    TargetFullPreviewText.SetResourceReference(TextBlock.FontFamilyProperty, "AppFont");
                    TargetFullPreviewText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                    long priFree = DriveService.GetDiskFreeBytes(_activeProjectMainDir);
                    _lastLiveTargetDir = _activeProjectMainDir;
                    _lastLiveTargetFreeBytes = priFree;
                    FormatSpaceInfoFromFreeBytes(_activeProjectMainDir, priFree, needed, TargetSpaceInfoText);
                    if (TargetDirectRootWarnText != null)
                    {
                        bool isDirectVolumeRoot = _isDirectTargetMode && FolderNaming.IsVolumeOrShareRoot(_activeProjectMainDir);
                        if (isDirectVolumeRoot)
                        {
                            TargetDirectRootWarnText.Text = string.Format("⚠ 当前将直接写入盘符根目录 {0}，建议选择具体项目文件夹", _activeProjectMainDir);
                            TargetDirectRootWarnText.Visibility = Visibility.Visible;
                        }
                        else
                        {
                            TargetDirectRootWarnText.Text = "";
                            TargetDirectRootWarnText.Visibility = Visibility.Collapsed;
                        }
                    }
                    TriggerTargetExistingProbe(_activeProjectMainDir, dirChanged);
                }
            }

            bool secEnabled = EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true;
            string secRoot = SecondaryRootBox != null ? SecondaryRootBox.Text.Trim() : "";
            if (!secEnabled || string.IsNullOrWhiteSpace(secRoot))
            {
                _activeSecondaryMainDir = "";
                if (TargetSecondaryPreviewText != null)
                {
                    TargetSecondaryPreviewText.Text = _isDirectTargetMode ? "请先指定副盘目标目录" : "请先指定副盘根目录";
                    TargetSecondaryPreviewText.SetResourceReference(TextBlock.FontFamilyProperty, "AppFont");
                    TargetSecondaryPreviewText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                }
                if (TargetSecondarySpaceText != null)
                {
                    TargetSecondarySpaceText.Text = "";
                    TargetSecondarySpaceText.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                _activeSecondaryMainDir = FolderNaming.ResolveArchiveMainDir(secRoot, _isDirectTargetMode, shootDt, LocationBox.Text.Trim(), style);
                if (string.IsNullOrEmpty(_activeSecondaryMainDir))
                {
                    if (TargetSecondaryPreviewText != null)
                    {
                        TargetSecondaryPreviewText.Text = "⚠ 副盘路径格式无效（请输入完整绝对路径，如 E:\\Backup）";
                        TargetSecondaryPreviewText.SetResourceReference(TextBlock.FontFamilyProperty, "AppFont");
                        TargetSecondaryPreviewText.SetResourceReference(TextBlock.ForegroundProperty, "WarnFgBrush");
                    }
                    if (TargetSecondarySpaceText != null)
                    {
                        TargetSecondarySpaceText.Text = "";
                        TargetSecondarySpaceText.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    if (TargetSecondaryPreviewText != null)
                    {
                        TargetSecondaryPreviewText.Text = _activeSecondaryMainDir + secGroupSuffix;
                        TargetSecondaryPreviewText.SetResourceReference(TextBlock.FontFamilyProperty, "AppFont");
                        TargetSecondaryPreviewText.SetResourceReference(TextBlock.ForegroundProperty, "InfoFgBrush");
                    }
                    long secFree = DriveService.GetDiskFreeBytes(_activeSecondaryMainDir);
                    _lastLiveSecondaryDir = _activeSecondaryMainDir;
                    _lastLiveSecondaryFreeBytes = secFree;
                    FormatSpaceInfoFromFreeBytes(_activeSecondaryMainDir, secFree, needed, TargetSecondarySpaceText);
                }
            }

            long? priFreeForPreflight = (!string.IsNullOrEmpty(_activeProjectMainDir)
                && string.Equals(_lastLiveTargetDir, _activeProjectMainDir, StringComparison.OrdinalIgnoreCase))
                ? (long?)_lastLiveTargetFreeBytes
                : null;
            long? secFreeForPreflight = (secEnabled && !string.IsNullOrEmpty(_activeSecondaryMainDir)
                && string.Equals(_lastLiveSecondaryDir, _activeSecondaryMainDir, StringComparison.OrdinalIgnoreCase))
                ? (long?)_lastLiveSecondaryFreeBytes
                : null;

            _latestPreflightReport = IngestPreflightValidator.EvaluateMultiple(
                GetActiveSourcePaths(),
                _activeProjectMainDir,
                _activeSecondaryMainDir,
                secEnabled,
                selectedItems,
                _smokePrimaryFsOverride,
                null,
                _activeDuplicatePolicy,
                priFreeForPreflight,
                secFreeForPreflight,
                null,
                null);

            ApplyPreflightAndWriteProbeUi();

            string proResDir = TranscoderBridge.ResolveDefaultProResOutputDir(_activeProjectMainDir, _settings.CustomTranscodeOutDir);
            TranscodeOutPreviewText.Text = string.IsNullOrEmpty(proResDir)
                ? "<项目目录>\\ProRes"
                : proResDir;

            UpdateStartIngestAvailability();
            ScheduleTargetWriteabilityProbeIfNeeded(false);
        }

        private string NormalizeWriteProbeKey(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return "";
            return IngestHistoryStore.NormalizeDirPathForCompare(dir);
        }

        private TargetWriteProbeResult GetActivePrimaryBlockingWriteProbe()
        {
            string curKey = NormalizeWriteProbeKey(_activeProjectMainDir);
            if (string.IsNullOrEmpty(curKey)) return null;
            if (_livePrimaryWriteProbe != null && !_livePrimaryWriteProbe.CanWrite &&
                string.Equals(_livePrimaryWriteProbeKey, curKey, StringComparison.OrdinalIgnoreCase))
            {
                return _livePrimaryWriteProbe;
            }
            return null;
        }

        private TargetWriteProbeResult GetActiveSecondaryBlockingWriteProbe()
        {
            bool secEnabled = EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true;
            if (!secEnabled) return null;
            string curKey = NormalizeWriteProbeKey(_activeSecondaryMainDir);
            if (string.IsNullOrEmpty(curKey)) return null;
            if (_liveSecondaryWriteProbe != null && !_liveSecondaryWriteProbe.CanWrite &&
                string.Equals(_liveSecondaryWriteProbeKey, curKey, StringComparison.OrdinalIgnoreCase))
            {
                return _liveSecondaryWriteProbe;
            }
            return null;
        }

        private TargetWriteProbeResult GetActiveBlockingWriteProbe(out bool isSecondary)
        {
            TargetWriteProbeResult pri = GetActivePrimaryBlockingWriteProbe();
            if (pri != null)
            {
                isSecondary = false;
                return pri;
            }
            TargetWriteProbeResult sec = GetActiveSecondaryBlockingWriteProbe();
            if (sec != null)
            {
                isSecondary = true;
                return sec;
            }
            isSecondary = false;
            return null;
        }

        private void ApplyLiveWriteProbeResults(
            string priDir,
            TargetWriteProbeResult priRes,
            string secDir,
            TargetWriteProbeResult secRes)
        {
            string priKey = NormalizeWriteProbeKey(priDir);
            if (string.IsNullOrEmpty(priKey))
            {
                _livePrimaryWriteProbe = null;
                _livePrimaryWriteProbeKey = "";
            }
            else if (string.Equals(priKey, NormalizeWriteProbeKey(_activeProjectMainDir), StringComparison.OrdinalIgnoreCase))
            {
                _livePrimaryWriteProbe = priRes;
                _livePrimaryWriteProbeKey = priKey;
            }

            string secKey = NormalizeWriteProbeKey(secDir);
            if (string.IsNullOrEmpty(secKey))
            {
                _liveSecondaryWriteProbe = null;
                _liveSecondaryWriteProbeKey = "";
            }
            else if (string.Equals(secKey, NormalizeWriteProbeKey(_activeSecondaryMainDir), StringComparison.OrdinalIgnoreCase))
            {
                _liveSecondaryWriteProbe = secRes;
                _liveSecondaryWriteProbeKey = secKey;
            }
        }

        private void ApplyPreflightAndWriteProbeUi()
        {
            TargetWriteProbeResult priWriteErr = GetActivePrimaryBlockingWriteProbe();
            TargetWriteProbeResult secWriteErr = GetActiveSecondaryBlockingWriteProbe();

            if (TargetPreflightWarnText != null)
            {
                bool hasPriReportBlock = _latestPreflightReport != null
                    && (_latestPreflightReport.PrimarySourceOverlap != PathOverlapKind.None
                        || _latestPreflightReport.PrimaryFsIssue != null
                        || (_latestPreflightReport.PrimarySpaceIssue != null && _latestPreflightReport.PrimarySpaceIssue.IsBlocking));
                string priWarn = _latestPreflightReport != null ? _latestPreflightReport.BuildPrimaryInlineWarning() : "";
                if (priWriteErr != null && !hasPriReportBlock)
                    priWarn = "⛔ " + priWriteErr.BuildShortMessage();
                TargetPreflightWarnText.Text = priWarn;
                TargetPreflightWarnText.Visibility = string.IsNullOrEmpty(priWarn) ? Visibility.Collapsed : Visibility.Visible;
            }
            if (TargetSecondaryPreflightWarnText != null)
            {
                bool hasSecReportBlock = _latestPreflightReport != null
                    && (_latestPreflightReport.SecondarySourceOverlap != PathOverlapKind.None
                        || _latestPreflightReport.PrimarySecondaryOverlap != PathOverlapKind.None
                        || _latestPreflightReport.SecondaryFsIssue != null
                        || (_latestPreflightReport.SecondarySpaceIssue != null && _latestPreflightReport.SecondarySpaceIssue.IsBlocking));
                string secWarn = _latestPreflightReport != null ? _latestPreflightReport.BuildSecondaryInlineWarning() : "";
                if (secWriteErr != null && !hasSecReportBlock)
                    secWarn = "⛔ " + secWriteErr.BuildShortMessage();
                TargetSecondaryPreflightWarnText.Text = secWarn;
                TargetSecondaryPreflightWarnText.Visibility = string.IsNullOrEmpty(secWarn) ? Visibility.Collapsed : Visibility.Visible;
            }
            UpdatePreflightWarningBanner();
        }

        private void ScheduleTargetWriteabilityProbeIfNeeded(bool forceReprobe)
        {
            if (_isSmokeMode || _isClosingApp || _isCopying || _isScanning || _isStartingIngest)
                return;

            string curPriKey = NormalizeWriteProbeKey(_activeProjectMainDir);
            bool secEnabled = EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true;
            string curSecKey = secEnabled ? NormalizeWriteProbeKey(_activeSecondaryMainDir) : "";

            bool priChanged = !string.Equals(curPriKey, _livePrimaryWriteProbeKey, StringComparison.OrdinalIgnoreCase);
            bool secChanged = !string.Equals(curSecKey, _liveSecondaryWriteProbeKey, StringComparison.OrdinalIgnoreCase);

            if (priChanged)
            {
                _livePrimaryWriteProbe = null;
                _livePrimaryWriteProbeKey = "";
            }
            if (secChanged)
            {
                _liveSecondaryWriteProbe = null;
                _liveSecondaryWriteProbeKey = "";
            }

            bool needPri = !string.IsNullOrEmpty(curPriKey) && (forceReprobe || priChanged || _livePrimaryWriteProbe == null);
            bool needSec = !string.IsNullOrEmpty(curSecKey) && (forceReprobe || secChanged || _liveSecondaryWriteProbe == null);
            if (!needPri && !needSec)
                return;

            if (_targetWriteProbeDebounceTimer == null)
            {
                _targetWriteProbeDebounceTimer = new System.Windows.Threading.DispatcherTimer();
                _targetWriteProbeDebounceTimer.Interval = TimeSpan.FromMilliseconds(260);
                _targetWriteProbeDebounceTimer.Tick += delegate
                {
                    if (_targetWriteProbeDebounceTimer != null)
                        _targetWriteProbeDebounceTimer.Stop();
                    if (!_isClosingApp)
                        RunTargetWriteabilityProbeAsync();
                };
            }
            _targetWriteProbeDebounceTimer.Stop();
            _targetWriteProbeDebounceTimer.Start();
        }

        private async void RunTargetWriteabilityProbeAsync()
        {
            if (_isSmokeMode || _isClosingApp || _isCopying || _isScanning || _isStartingIngest)
                return;

            string priDir = _activeProjectMainDir ?? "";
            bool secEnabled = EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true;
            string secDir = secEnabled ? (_activeSecondaryMainDir ?? "") : "";
            if (string.IsNullOrWhiteSpace(priDir) && string.IsNullOrWhiteSpace(secDir))
                return;

            int myGen = Interlocked.Increment(ref _targetWriteProbeGen);
            TargetWriteProbeResult priRes = null;
            TargetWriteProbeResult secRes = null;
            try
            {
                await Task.Run(delegate
                {
                    if (!string.IsNullOrWhiteSpace(priDir))
                        priRes = IngestPreflightValidator.ProbeTargetDirectoryWritable(priDir, "归档主目标盘");
                    if (!string.IsNullOrWhiteSpace(secDir))
                        secRes = IngestPreflightValidator.ProbeTargetDirectoryWritable(secDir, "副盘镜像目标");
                });
            }
            catch
            {
                return;
            }

            if (_isClosingApp || _isCopying || myGen != _targetWriteProbeGen)
                return;

            ApplyLiveWriteProbeResults(priDir, priRes, secDir, secRes);
            ApplyPreflightAndWriteProbeUi();
            UpdateStartIngestAvailability();
        }

        private void UpdatePreflightWarningBanner()
        {
            if (PreflightWarningBanner == null || PreflightWarningText == null) return;

            bool hasReportBlocking = _latestPreflightReport != null && _latestPreflightReport.HasBlockingError;
            bool writeErrIsSec;
            TargetWriteProbeResult blockingWriteProbe = GetActiveBlockingWriteProbe(out writeErrIsSec);
            bool hasWriteBlocking = !hasReportBlocking && blockingWriteProbe != null;
            bool hasBlocking = hasReportBlocking || hasWriteBlocking;
            bool hasSpaceWarn = _latestPreflightReport != null && !hasBlocking && _latestPreflightReport.HasSpaceWarning;
            if (!hasBlocking && !hasSpaceWarn)
            {
                PreflightWarningBanner.Visibility = Visibility.Collapsed;
                return;
            }

            bool hasFsIssue = _latestPreflightReport != null && _latestPreflightReport.HasFileSystemLimitIssue;
            bool hasOverlap = _latestPreflightReport != null && _latestPreflightReport.HasPathOverlap;
            bool hasBlockingSpace = _latestPreflightReport != null && _latestPreflightReport.HasBlockingSpaceError;
            string bannerMsg = "";

            if (hasOverlap)
            {
                string pWarn = _latestPreflightReport.BuildPrimaryInlineWarning();
                string sWarn = _latestPreflightReport.BuildSecondaryInlineWarning();
                if (!string.IsNullOrEmpty(pWarn)) bannerMsg = pWarn.Replace("⛔ ", "");
                else if (!string.IsNullOrEmpty(sWarn)) bannerMsg = sWarn.Replace("⛔ ", "");
            }
            else if (hasFsIssue)
            {
                FileSystemLimitIssue issue = _latestPreflightReport.PrimaryFsIssue ?? _latestPreflightReport.SecondaryFsIssue;
                bannerMsg = string.Format("{0}（{1}）为 {2} 格式（上限 {3}），已选 {4} 个超限文件（最大 {5} · {6}），无法写入。",
                    issue.DiskLabel,
                    issue.VolumeRoot,
                    issue.FileSystemName,
                    IngestPreflightValidator.FormatLimitLabel(issue.MaxFileBytes),
                    issue.OversizedItemCount,
                    issue.LargestFileName,
                    FormatUtilities.FormatBytes(issue.LargestFileBytes));
            }
            else if (hasBlockingSpace || hasSpaceWarn)
            {
                string pWarn = _latestPreflightReport.BuildPrimaryInlineWarning();
                string sWarn = _latestPreflightReport.BuildSecondaryInlineWarning();
                if (!string.IsNullOrEmpty(pWarn) && (!hasBlockingSpace || (_latestPreflightReport.PrimarySpaceIssue != null && _latestPreflightReport.PrimarySpaceIssue.IsBlocking)))
                    bannerMsg = pWarn.Replace("⛔ ", "").Replace("⚠ ", "");
                else if (!string.IsNullOrEmpty(sWarn))
                    bannerMsg = sWarn.Replace("⛔ ", "").Replace("⚠ ", "");
            }
            else if (hasWriteBlocking)
            {
                bannerMsg = blockingWriteProbe.BuildShortMessage() + "，请检查写入权限或更换可写目录。";
            }

            PreflightWarningBanner.SetResourceReference(Border.BackgroundProperty, hasBlocking ? "ErrorBgBrush" : "WarnBgBrush");
            PreflightWarningBanner.SetResourceReference(Border.BorderBrushProperty, hasBlocking ? "ErrorFgBrush" : "WarnFgBrush");
            PreflightWarningText.SetResourceReference(TextBlock.ForegroundProperty, hasBlocking ? "ErrorFgBrush" : "WarnFgBrush");
            if (PreflightWarningIconText != null)
            {
                PreflightWarningIconText.Text = hasBlocking ? "\uEA39" : "\uE7BA";
                PreflightWarningIconText.SetResourceReference(TextBlock.ForegroundProperty, hasBlocking ? "ErrorFgBrush" : "WarnFgBrush");
            }
            PreflightWarningText.Text = bannerMsg;

            if (UncheckOversizedFilesBtn != null)
            {
                if (hasFsIssue)
                {
                    int oversizedCount = _latestPreflightReport.GetUniqueOversizedItems().Count;
                    UncheckOversizedFilesBtn.Content = string.Format("取消勾选超限项 ({0})", oversizedCount);
                    UncheckOversizedFilesBtn.Visibility = oversizedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                else
                {
                    UncheckOversizedFilesBtn.Visibility = Visibility.Collapsed;
                }
            }

            if (FixPreflightTargetBtn != null)
            {
                bool secondaryFocused = hasReportBlocking
                    ? _latestPreflightReport.IsSecondaryPrimaryFocus
                    : (hasWriteBlocking ? writeErrIsSec : (_latestPreflightReport != null && _latestPreflightReport.IsSecondaryPrimaryFocus));
                FixPreflightTargetBtn.Content = secondaryFocused ? "更换副盘目录" : "更换目标目录";
                FixPreflightTargetBtn.Visibility = Visibility.Visible;
            }

            PreflightWarningBanner.Visibility = Visibility.Visible;
        }

        private void UncheckOversizedFilesBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _latestPreflightReport == null || !_latestPreflightReport.HasFileSystemLimitIssue)
                return;

            List<MediaItem> oversized = _latestPreflightReport.GetUniqueOversizedItems();
            if (oversized.Count == 0) return;

            FileSystemLimitIssue issue = _latestPreflightReport.PrimaryFsIssue ?? _latestPreflightReport.SecondaryFsIssue;
            foreach (MediaItem it in oversized)
                it.IsSelected = false;

            RecomputeStatsFromItems();
            string msg = string.Format("已取消勾选 {0} 个超过 {1} 上限的超大文件（{2} 文件系统限制）。",
                oversized.Count,
                IngestPreflightValidator.FormatLimitLabel(issue.MaxFileBytes),
                issue.FileSystemName);
            AppendLog("[安全提示] " + msg);
            ShowInlineToast(msg, "info");
        }

        private void FixPreflightTargetBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying) return;
            bool secondaryFocused;
            if (_latestPreflightReport != null && _latestPreflightReport.HasBlockingError)
            {
                secondaryFocused = _latestPreflightReport.IsSecondaryPrimaryFocus;
            }
            else
            {
                bool writeIsSec;
                TargetWriteProbeResult wp = GetActiveBlockingWriteProbe(out writeIsSec);
                secondaryFocused = wp != null
                    ? writeIsSec
                    : (_latestPreflightReport != null && _latestPreflightReport.IsSecondaryPrimaryFocus);
            }
            if (secondaryFocused)
                BrowseSecondaryBtn_Click(sender, e);
            else
                BrowseTargetBtn_Click(sender, e);
        }

        private void UpdateNonNikonNoticeBanner(bool logOnDetect)
        {
            if (NonNikonNoticeBanner == null || NonNikonNoticeText == null) return;

            if (_nonNikonBannerDismissed || _lastNonNikonSummary == null || !_lastNonNikonSummary.HasNonNikonFootage)
            {
                NonNikonNoticeBanner.Visibility = Visibility.Collapsed;
                return;
            }

            NonNikonDetectionSummary s = _lastNonNikonSummary;
            string rawExtDesc = s.FormatRawExtSummary();
            string brandDesc = s.FormatBrandSummary();
            bool otherHidden = IsOtherCategoryHidden();

            StringBuilder msg = new StringBuilder();
            if (s.OtherBrandRawCount > 0 && s.NonNikonMediaCount > 0)
            {
                msg.AppendFormat("检测到 {0} 个非尼康拍摄素材（含 {1} 个其他品牌 RAW：{2}",
                    s.TotalCount, s.OtherBrandRawCount, rawExtDesc);
                if (!string.IsNullOrEmpty(brandDesc))
                    msg.AppendFormat("；识别品牌：{0}", brandDesc);
                msg.Append("）。其他品牌 RAW 归入「其他文件」默认不勾选，且尼康专属模式识别不适用");
            }
            else if (s.OtherBrandRawCount > 0)
            {
                msg.AppendFormat("检测到 {0} 个非尼康相机 RAW 素材（{1}），已归入「其他文件」且默认不勾选，避免误漏请核对",
                    s.OtherBrandRawCount, rawExtDesc);
            }
            else
            {
                msg.AppendFormat("检测到 {0} 个非尼康拍摄素材", s.TotalCount);
                if (!string.IsNullOrEmpty(brandDesc))
                    msg.AppendFormat("（识别品牌：{0}）", brandDesc);
                msg.Append("。文件可正常校验归档，但尼康专属特殊模式识别不适用");
            }

            if (s.OtherBrandRawCount > 0 && otherHidden)
                msg.Append("（当前已开启隐藏「其他文件」卡片）");
            msg.Append("。");

            NonNikonNoticeText.Text = msg.ToString();

            if (ViewNonNikonOtherBtn != null)
            {
                if (s.OtherBrandRawCount > 0)
                {
                    ViewNonNikonOtherBtn.Content = otherHidden ? "显示并查看" : "查看其他文件";
                    ViewNonNikonOtherBtn.Visibility = Visibility.Visible;
                }
                else
                {
                    ViewNonNikonOtherBtn.Visibility = Visibility.Collapsed;
                }
            }

            NonNikonNoticeBanner.Visibility = Visibility.Visible;
            if (logOnDetect)
                AppendLog("[非尼康提醒] " + msg.ToString());
        }

        private void ViewNonNikonOtherBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying) return;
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
                RebuildCategoryCards();
                UpdateSourceStatusHintText();
                RecomputeStatsFromItems();
                UpdateNonNikonNoticeBanner(false);
            }
            ActivateCategoryInspector(MediaCategories.Other);
        }

        private void DismissNonNikonBannerBtn_Click(object sender, RoutedEventArgs e)
        {
            _nonNikonBannerDismissed = true;
            if (NonNikonNoticeBanner != null)
                NonNikonNoticeBanner.Visibility = Visibility.Collapsed;
        }

        private void MainWindow_Activated(object sender, EventArgs e)
        {
            if (_isSmokeMode || _isClosingApp || _isCopying || _isScanning || _isVerifyingTarget || _isStartingIngest)
                return;
            DateTime now = DateTime.UtcNow;
            if ((now - _lastActivatedRefreshUtc).TotalMilliseconds < 400.0)
                return;
            _lastActivatedRefreshUtc = now;
            RefreshTargetPreviewLiveAsync(true);
        }

        private void RefreshPreflightAndStartAvailabilityFromLiveProbe()
        {
            if (_isScanning) return;
            bool secEnabled = EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true;
            List<MediaItem> selectedItems = GetSelectedVisibleItems();
            long? priFreeForPreflight = (!string.IsNullOrEmpty(_activeProjectMainDir)
                && string.Equals(_lastLiveTargetDir, _activeProjectMainDir, StringComparison.OrdinalIgnoreCase))
                ? (long?)_lastLiveTargetFreeBytes
                : null;
            long? secFreeForPreflight = (secEnabled && !string.IsNullOrEmpty(_activeSecondaryMainDir)
                && string.Equals(_lastLiveSecondaryDir, _activeSecondaryMainDir, StringComparison.OrdinalIgnoreCase))
                ? (long?)_lastLiveSecondaryFreeBytes
                : null;

            _latestPreflightReport = IngestPreflightValidator.EvaluateMultiple(
                GetActiveSourcePaths(),
                _activeProjectMainDir,
                _activeSecondaryMainDir,
                secEnabled,
                selectedItems,
                _smokePrimaryFsOverride,
                null,
                _activeDuplicatePolicy,
                priFreeForPreflight,
                secFreeForPreflight,
                null,
                null);

            ApplyPreflightAndWriteProbeUi();
            UpdateStartIngestAvailability();
        }

        private async void RefreshTargetPreviewLiveAsync(bool force)
        {
            if (_isSmokeMode || _isClosingApp || _isCopying || _isScanning || _isVerifyingTarget || _isStartingIngest)
                return;
            if (Interlocked.CompareExchange(ref _isLiveRefreshingTargetFlag, 1, 0) != 0)
                return;

            string priDir = _activeProjectMainDir ?? "";
            bool secEnabled = EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true;
            string secDir = secEnabled ? (_activeSecondaryMainDir ?? "") : "";
            string histDir = (CardHistoryBanner != null && CardHistoryBanner.Visibility == Visibility.Visible)
                ? (_lastArchivedMatchedDir ?? "")
                : "";
            string sessSnapDir = (_lastSessionArchiveSnapshot != null)
                ? (_lastSessionArchiveSnapshot.TargetProjectDir ?? "")
                : "";
            int sessSnapExpectedCount = (_lastSessionArchiveSnapshot != null && _lastSessionArchiveSnapshot.ItemSignatureHashes != null)
                ? _lastSessionArchiveSnapshot.ItemSignatureHashes.Count
                : 0;

            try
            {
                long priFree = -1;
                long secFree = -1;
                TargetDirectoryVerifier.DirectoryProbeResult probe = null;
                bool histDeleted = false;
                bool sessSnapInvalidated = false;

                bool priWriteWasBlocked = GetActivePrimaryBlockingWriteProbe() != null;
                bool secWriteWasBlocked = GetActiveSecondaryBlockingWriteProbe() != null;
                bool shouldProbePriWrite = !string.IsNullOrWhiteSpace(priDir)
                    && (force || priWriteWasBlocked || !string.Equals(NormalizeWriteProbeKey(priDir), _livePrimaryWriteProbeKey, StringComparison.OrdinalIgnoreCase));
                bool shouldProbeSecWrite = !string.IsNullOrWhiteSpace(secDir)
                    && (force || secWriteWasBlocked || !string.Equals(NormalizeWriteProbeKey(secDir), _liveSecondaryWriteProbeKey, StringComparison.OrdinalIgnoreCase));
                TargetWriteProbeResult livePriWrite = null;
                TargetWriteProbeResult liveSecWrite = null;

                await Task.Run(delegate
                {
                    if (!string.IsNullOrWhiteSpace(priDir))
                    {
                        priFree = DriveService.GetDiskFreeBytes(priDir);
                        probe = TargetDirectoryVerifier.ProbeExistingFiles(priDir, 5000, delegate { return _isClosingApp || _isCopying; });
                        if (shouldProbePriWrite)
                            livePriWrite = IngestPreflightValidator.ProbeTargetDirectoryWritable(priDir, "归档主目标盘");
                    }
                    if (!string.IsNullOrWhiteSpace(secDir))
                    {
                        secFree = DriveService.GetDiskFreeBytes(secDir);
                        if (shouldProbeSecWrite)
                            liveSecWrite = IngestPreflightValidator.ProbeTargetDirectoryWritable(secDir, "副盘镜像目标");
                    }
                    if (!string.IsNullOrWhiteSpace(histDir))
                    {
                        histDeleted = IngestHistoryStore.EvaluateTargetPathAvailability(histDir) == ArchiveTargetAvailability.DeletedOrEmpty;
                    }
                    if (!string.IsNullOrWhiteSpace(sessSnapDir))
                    {
                        ArchiveTargetAvailability sessAvail = IngestHistoryStore.EvaluateTargetPathAvailability(sessSnapDir);
                        if (sessAvail == ArchiveTargetAvailability.DeletedOrEmpty)
                        {
                            sessSnapInvalidated = true;
                        }
                        else if (sessAvail == ArchiveTargetAvailability.VerifiedPresent && sessSnapExpectedCount > 0)
                        {
                            int onDiskSessFiles = IngestHistoryStore.CountArchivedContentUpTo(sessSnapDir, sessSnapExpectedCount, CancellationToken.None);
                            if (onDiskSessFiles < sessSnapExpectedCount)
                                sessSnapInvalidated = true;
                        }
                    }
                });

                if (_isClosingApp || _isCopying || _isScanning)
                    return;

                // Ensure active target directory did not change while probing in background
                if (!string.Equals(priDir, _activeProjectMainDir ?? "", StringComparison.OrdinalIgnoreCase))
                    return;

                long needed = CalculateSelectedBytes();
                bool anyLiveChange = false;
                if (!string.IsNullOrWhiteSpace(priDir))
                {
                    bool priFreeChanged = force
                        || !string.Equals(_lastLiveTargetDir, priDir, StringComparison.OrdinalIgnoreCase)
                        || _lastLiveTargetFreeBytes == long.MinValue
                        || (priFree != _lastLiveTargetFreeBytes && Math.Abs(priFree - _lastLiveTargetFreeBytes) >= 1024 * 1024)
                        || (priFree < 0) != (_lastLiveTargetFreeBytes < 0);
                    if (priFreeChanged)
                    {
                        _lastLiveTargetDir = priDir;
                        _lastLiveTargetFreeBytes = priFree;
                        FormatSpaceInfoFromFreeBytes(priDir, priFree, needed, TargetSpaceInfoText);
                        anyLiveChange = true;
                    }

                    int prevCnt = _lastLiveExistingCount;
                    bool prevCap = _lastLiveExistingCapped;
                    int nextCnt = (probe != null && probe.DirectoryExists) ? probe.FileCount : 0;
                    bool nextCap = probe != null && probe.Capped;
                    bool existingChanged = (nextCnt != prevCnt || nextCap != prevCap);
                    bool targetDirLostFiles = (prevCnt > 0 && nextCnt < prevCnt) || (prevCap && !nextCap);

                    if (force || existingChanged)
                    {
                        ApplyTargetExistingProbeResult(nextCnt, nextCap);
                    }
                    if (existingChanged)
                        anyLiveChange = true;

                    if (targetDirLostFiles)
                    {
                        string normPri = IngestHistoryStore.NormalizeDirPathForCompare(priDir);
                        if (_lastTargetVerifySummary != null && !_lastVerifyWasCustomDir &&
                            string.Equals(IngestHistoryStore.NormalizeDirPathForCompare(_lastVerifiedTargetDir), normPri, StringComparison.OrdinalIgnoreCase))
                        {
                            ClearTargetVerifyStateAndBanner(false);
                            AppendLog(string.Format("[目录变动] 检测到目标目录文件数减少（{0} -> {1}），已自动清除过期核对结果。",
                                prevCap ? "5000+" : prevCnt.ToString(CultureInfo.InvariantCulture), nextCnt));
                        }
                        if (_lastSessionArchiveSnapshot != null &&
                            string.Equals(IngestHistoryStore.NormalizeDirPathForCompare(_lastSessionArchiveSnapshot.TargetProjectDir), normPri, StringComparison.OrdinalIgnoreCase))
                        {
                            _lastSessionArchiveSnapshot = null;
                            anyLiveChange = true;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(secDir) && string.Equals(secDir, _activeSecondaryMainDir ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    bool secFreeChanged = force
                        || !string.Equals(_lastLiveSecondaryDir, secDir, StringComparison.OrdinalIgnoreCase)
                        || _lastLiveSecondaryFreeBytes == long.MinValue
                        || (secFree != _lastLiveSecondaryFreeBytes && Math.Abs(secFree - _lastLiveSecondaryFreeBytes) >= 1024 * 1024)
                        || (secFree < 0) != (_lastLiveSecondaryFreeBytes < 0);
                    if (secFreeChanged)
                    {
                        _lastLiveSecondaryDir = secDir;
                        _lastLiveSecondaryFreeBytes = secFree;
                        FormatSpaceInfoFromFreeBytes(secDir, secFree, needed, TargetSecondarySpaceText);
                        anyLiveChange = true;
                    }
                }

                if (sessSnapInvalidated && _lastSessionArchiveSnapshot != null &&
                    string.Equals(_lastSessionArchiveSnapshot.TargetProjectDir ?? "", sessSnapDir, StringComparison.OrdinalIgnoreCase))
                {
                    _lastSessionArchiveSnapshot = null;
                    anyLiveChange = true;
                }

                if (shouldProbePriWrite || shouldProbeSecWrite)
                {
                    bool prevPriOk = _livePrimaryWriteProbe == null || _livePrimaryWriteProbe.CanWrite;
                    bool prevSecOk = _liveSecondaryWriteProbe == null || _liveSecondaryWriteProbe.CanWrite;
                    if (shouldProbePriWrite)
                    {
                        string pk = NormalizeWriteProbeKey(priDir);
                        if (string.Equals(pk, NormalizeWriteProbeKey(_activeProjectMainDir), StringComparison.OrdinalIgnoreCase))
                        {
                            _livePrimaryWriteProbe = livePriWrite;
                            _livePrimaryWriteProbeKey = pk;
                        }
                    }
                    if (shouldProbeSecWrite)
                    {
                        string sk = NormalizeWriteProbeKey(secDir);
                        if (string.Equals(sk, NormalizeWriteProbeKey(_activeSecondaryMainDir), StringComparison.OrdinalIgnoreCase))
                        {
                            _liveSecondaryWriteProbe = liveSecWrite;
                            _liveSecondaryWriteProbeKey = sk;
                        }
                    }
                    bool nextPriOk = _livePrimaryWriteProbe == null || _livePrimaryWriteProbe.CanWrite;
                    bool nextSecOk = _liveSecondaryWriteProbe == null || _liveSecondaryWriteProbe.CanWrite;
                    if (force || prevPriOk != nextPriOk || prevSecOk != nextSecOk)
                        anyLiveChange = true;
                }

                if (anyLiveChange)
                {
                    RefreshPreflightAndStartAvailabilityFromLiveProbe();
                }

                if (histDeleted && !string.IsNullOrEmpty(histDir) &&
                    string.Equals(_lastArchivedMatchedDir ?? "", histDir, StringComparison.OrdinalIgnoreCase))
                {
                    List<string> staleKeys = new List<string>();
                    foreach (KeyValuePair<string, CardHistoryMatch> kv in _loadedCardHistoryMatches)
                    {
                        if (kv.Value != null && kv.Value.Record != null &&
                            string.Equals(kv.Value.Record.TargetProjectDir, histDir, StringComparison.OrdinalIgnoreCase))
                            staleKeys.Add(kv.Key);
                    }
                    foreach (string k in staleKeys) _loadedCardHistoryMatches.Remove(k);
                    _lastArchivedMatchedDir = "";
                    _lastArchivedMatchedSecondaryDir = "";
                    if (CardHistoryBanner != null) CardHistoryBanner.Visibility = Visibility.Collapsed;
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _isLiveRefreshingTargetFlag, 0);
            }
        }

        private void ApplyTargetExistingProbeResult(int existingCount, bool capped)
        {
            _lastLiveExistingCount = existingCount;
            _lastLiveExistingCapped = capped;
            if (TargetExistingInfoText == null) return;

            if (existingCount > 0)
            {
                string countLabel = capped ? "5000+" : existingCount.ToString(CultureInfo.InvariantCulture);
                TargetExistingInfoText.Text = string.Format("⚠ 目标目录已存在 {0} 个文件", countLabel);
                TargetExistingInfoText.ToolTip = "点击右侧「比对校验」可核对哪些已拷、哪些未拷，并可选只拷未拷 / 重命名 / 校验后覆盖";
                if (TargetExistingRow != null) TargetExistingRow.Visibility = Visibility.Visible;
                else TargetExistingInfoText.Visibility = Visibility.Visible;
                if (VerifyTargetNowBtn != null)
                {
                    bool hasItems = HasAnyVisibleSourceItems();
                    VerifyTargetNowBtn.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
                    UpdateVerifyTargetNowButtonState();
                }
            }
            else
            {
                TargetExistingInfoText.Text = "";
                if (TargetExistingRow != null) TargetExistingRow.Visibility = Visibility.Collapsed;
                else TargetExistingInfoText.Visibility = Visibility.Collapsed;
            }
        }

        private async void TriggerTargetExistingProbe(string projectDir, bool clearImmediately)
        {
            int myGen = Interlocked.Increment(ref _targetProbeGen);
            if (TargetExistingInfoText == null) return;

            if (string.IsNullOrWhiteSpace(projectDir))
            {
                ApplyTargetExistingProbeResult(0, false);
                return;
            }

            if (clearImmediately)
            {
                ApplyTargetExistingProbeResult(0, false);
            }

            string probePath = projectDir;
            TargetDirectoryVerifier.DirectoryProbeResult probe = null;
            try
            {
                await Task.Run(delegate
                {
                    probe = TargetDirectoryVerifier.ProbeExistingFiles(
                        probePath,
                        5000,
                        delegate { return myGen != Volatile.Read(ref _targetProbeGen); });
                });
            }
            catch
            {
                return;
            }

            if (myGen != _targetProbeGen) return;

            int existingCount = (probe != null && probe.DirectoryExists) ? probe.FileCount : 0;
            bool capped = probe != null && probe.Capped;
            ApplyTargetExistingProbeResult(existingCount, capped);
        }

        private void UpdateSourceStatusHintText()
        {
            if (SourceStatusHintText == null || _isScanning) return;
            if (HasUncommittedSourcePathEdit())
            {
                SourceStatusHintText.Visibility = Visibility.Visible;
                SourceStatusHintText.SetResourceReference(TextBlock.ForegroundProperty, "WarnFgBrush");
                SourceStatusHintText.Text = string.IsNullOrEmpty(_activeSourceDir)
                    ? "已输入路径，请按回车或点击「重新扫描」开始扫描"
                    : "路径已修改，按回车或点「重新扫描」加载新目录（当前列表仍为旧源）";
                return;
            }
            SourceStatusHintText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            if (string.IsNullOrEmpty(_activeSourceDir))
            {
                SourceStatusHintText.Text = "";
                SourceStatusHintText.Visibility = Visibility.Collapsed;
                return;
            }
            int visibleCount = 0;
            int hiddenOtherCount = 0;
            if (_allItems != null)
            {
                foreach (MediaItem it in _allItems)
                {
                    if (IsHiddenOtherItem(it)) hiddenOtherCount++;
                    else visibleCount++;
                }
            }
            string dateDesc = _lastScanEarliestDate.HasValue
                ? ("最早拍摄 " + _lastScanEarliestDate.Value.ToString("yyyy-MM-dd"))
                : "按文件修改日期";
            SourceStatusHintText.Visibility = Visibility.Visible;
            if (hiddenOtherCount > 0)
            {
                SourceStatusHintText.Text = string.Format("已就绪 · 识别 {0} 个素材（已隐藏 {1} 项其他文件 · {2}）",
                    visibleCount, hiddenOtherCount, dateDesc);
            }
            else
            {
                SourceStatusHintText.Text = string.Format("已就绪 · 识别 {0} 个素材文件（{1}）",
                    visibleCount, dateDesc);
            }
        }

        private void ApplyMultiCardHistoryMatches(List<KeyValuePair<IngestSourceEntry, CardHistoryMatch>> perSourceMatches)
        {
            _loadedCardHistoryMatches.Clear();
            HistoryPathProbeSession sessionProbe = null;
            if (perSourceMatches != null)
            {
                foreach (KeyValuePair<IngestSourceEntry, CardHistoryMatch> kv in perSourceMatches)
                {
                    if (kv.Key == null) continue;
                    string rk = NormalizeDriveRootKey(kv.Key.RootPath);
                    if (string.IsNullOrEmpty(rk)) continue;
                    if (kv.Value != null)
                        _loadedCardHistoryMatches[rk] = kv.Value;

                    // Clear stale session archive status if new unarchived files exist OR previous target dir was deleted
                    CardEjectStatusInfo prevSess;
                    if (_sessionCardArchiveStatuses.TryGetValue(rk, out prevSess) && prevSess != null)
                    {
                        bool clearStale = false;
                        if (prevSess.State == CardEjectArchiveState.Archived &&
                            (kv.Value == null || kv.Value.MatchKind == CardMatchKind.None || kv.Value.MatchKind == CardMatchKind.AppendNewFiles))
                        {
                            clearStale = true;
                        }
                        else if (!string.IsNullOrWhiteSpace(prevSess.TargetProjectDir))
                        {
                            if (sessionProbe == null) sessionProbe = new HistoryPathProbeSession();
                            if (IngestHistoryStore.EvaluateTargetPathAvailability(prevSess.TargetProjectDir, sessionProbe) == ArchiveTargetAvailability.DeletedOrEmpty)
                                clearStale = true;
                        }
                        if (clearStale)
                            _sessionCardArchiveStatuses.Remove(rk);
                    }
                }
            }

            if (perSourceMatches == null || perSourceMatches.Count == 0)
            {
                ApplyCardHistoryMatch(null);
                return;
            }
            if (perSourceMatches.Count == 1)
            {
                ApplyCardHistoryMatch(perSourceMatches[0].Value);
                return;
            }

            if (CardHistoryBanner == null || CardHistoryBannerText == null) return;
            _historyNewItems.Clear();
            if (SelectHistoryNewOnlyBtn != null)
                SelectHistoryNewOnlyBtn.Visibility = Visibility.Collapsed;

            List<string> cardSummaries = new List<string>();
            List<string> skippedDeletedDirs = new List<string>();
            HashSet<string> skippedDeletedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int matchedCardCount = 0;
            string lastDir = "";
            string lastSecDir = "";
            bool lastDirVerifiedOnline = false;

            foreach (KeyValuePair<IngestSourceEntry, CardHistoryMatch> kv in perSourceMatches)
            {
                IngestSourceEntry src = kv.Key;
                CardHistoryMatch hm = kv.Value;
                List<MediaItem> srcItems = null;
                if (_perSourceItems != null)
                    _perSourceItems.TryGetValue(src.RootPath, out srcItems);

                if (hm != null && hm.SkippedDeletedTargetDirs != null)
                {
                    foreach (string sd in hm.SkippedDeletedTargetDirs)
                    {
                        if (!string.IsNullOrWhiteSpace(sd) && skippedDeletedSet.Add(sd))
                            skippedDeletedDirs.Add(sd);
                    }
                }

                if (hm == null || hm.MatchKind == CardMatchKind.None || hm.Record == null)
                {
                    // Completely new card -> all non-hidden items from this card are new!
                    if (srcItems != null)
                    {
                        foreach (MediaItem it in srcItems)
                        {
                            if (it != null && !IsHiddenOtherItem(it))
                                _historyNewItems.Add(it);
                        }
                    }
                    cardSummaries.Add(string.Format("{0} 全新", src.DisplayLabel));
                }
                else
                {
                    matchedCardCount++;
                    bool isOfflineTarget = hm.TargetAvailability == ArchiveTargetAvailability.TargetDiskOffline;
                    if (!isOfflineTarget && string.IsNullOrEmpty(lastDir) && !string.IsNullOrEmpty(hm.Record.TargetProjectDir))
                    {
                        lastDir = hm.Record.TargetProjectDir;
                        lastSecDir = hm.Record.TargetSecondaryDir ?? "";
                        lastDirVerifiedOnline = true;
                    }
                    if (hm.NewItems != null)
                    {
                        foreach (MediaItem ni in hm.NewItems)
                        {
                            if (ni != null && !IsHiddenOtherItem(ni))
                                _historyNewItems.Add(ni);
                        }
                    }
                    string offlineTag = isOfflineTarget ? "（原盘未连接）" : "";
                    if (hm.MatchKind == CardMatchKind.Exact)
                        cardSummaries.Add(string.Format("{0} 已完整归档{1}", src.DisplayLabel, offlineTag));
                    else if (hm.MatchKind == CardMatchKind.AppendNewFiles)
                        cardSummaries.Add(string.Format("{0} 新增 {1} 项{2}", src.DisplayLabel, hm.NewFileCount, offlineTag));
                    else
                        cardSummaries.Add(string.Format("{0} 部分已归档 ({1}/{2}){3}", src.DisplayLabel, hm.MatchedCount, hm.TotalCurrentCount, offlineTag));
                }
            }

            if (skippedDeletedDirs.Count > 0)
            {
                AppendLog("[历史识别] 已忽略原目标目录已删除或已清空的历史归档记录：" + string.Join("；", skippedDeletedDirs.ToArray()));
            }

            if (matchedCardCount == 0)
            {
                _historyNewItems.Clear();
                _lastArchivedMatchedDir = "";
                _lastArchivedMatchedSecondaryDir = "";
                if (ResumeHistoryTargetBtn != null) ResumeHistoryTargetBtn.Visibility = Visibility.Collapsed;
                CardHistoryBanner.Visibility = Visibility.Collapsed;
                return;
            }

            _lastArchivedMatchedDir = lastDir;
            _lastArchivedMatchedSecondaryDir = lastSecDir;
            string msg = "多卡历史识别：" + string.Join("；", cardSummaries.ToArray()) + "。";
            CardHistoryBannerText.Text = msg;
            bool canResumeDir = lastDirVerifiedOnline && !string.IsNullOrEmpty(_lastArchivedMatchedDir) && Directory.Exists(_lastArchivedMatchedDir);
            if (ResumeHistoryTargetBtn != null)
                ResumeHistoryTargetBtn.Visibility = canResumeDir ? Visibility.Visible : Visibility.Collapsed;
            if (SelectHistoryNewOnlyBtn != null && _historyNewItems.Count > 0)
            {
                SelectHistoryNewOnlyBtn.Content = string.Format("仅选新增 ({0})", _historyNewItems.Count);
                SelectHistoryNewOnlyBtn.Style = TryFindResource(canResumeDir ? "FluentButtonStyle" : "FluentAccentButtonStyle") as Style;
                SelectHistoryNewOnlyBtn.Visibility = Visibility.Visible;
            }
            if (OpenHistoryTargetBtn != null)
            {
                OpenHistoryTargetBtn.Visibility = canResumeDir ? Visibility.Visible : Visibility.Collapsed;
            }
            CardHistoryBanner.Visibility = Visibility.Visible;
            AppendLog("[历史识别] " + msg);
        }

        private void ApplyCardHistoryMatch(CardHistoryMatch histMatch)
        {
            if (CardHistoryBanner == null || CardHistoryBannerText == null) return;

            _historyNewItems.Clear();
            if (SelectHistoryNewOnlyBtn != null)
                SelectHistoryNewOnlyBtn.Visibility = Visibility.Collapsed;
            if (ResumeHistoryTargetBtn != null)
                ResumeHistoryTargetBtn.Visibility = Visibility.Collapsed;

            if (histMatch != null && histMatch.SkippedDeletedTargetDirs != null && histMatch.SkippedDeletedTargetDirs.Count > 0)
            {
                AppendLog("[历史识别] 已忽略原目标目录已删除或已清空的历史归档记录："
                    + string.Join("；", histMatch.SkippedDeletedTargetDirs.ToArray()));
            }

            if (histMatch == null || histMatch.MatchKind == CardMatchKind.None || histMatch.Record == null)
            {
                _lastArchivedMatchedDir = "";
                _lastArchivedMatchedSecondaryDir = "";
                CardHistoryBanner.Visibility = Visibility.Collapsed;
                return;
            }

            _lastArchivedMatchedDir = histMatch.Record.TargetProjectDir ?? "";
            _lastArchivedMatchedSecondaryDir = histMatch.Record.TargetSecondaryDir ?? "";
            string whenStr = histMatch.Record.ArchivedAtLocal.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            bool isOfflineTarget = histMatch.TargetAvailability == ArchiveTargetAvailability.TargetDiskOffline;
            string offlineRoot = isOfflineTarget
                ? HistoryPathProbeSession.ExtractVolumeOrShareRoot(_lastArchivedMatchedDir).TrimEnd('\\')
                : "";
            string offlineSuffix = isOfflineTarget
                ? (string.IsNullOrEmpty(offlineRoot)
                    ? "（原目标盘当前未连接，请确认备份仍在）"
                    : string.Format("（原目标盘 {0} 当前未连接，请确认备份仍在）", offlineRoot))
                : "";

            if (histMatch.NewItems != null && histMatch.NewItems.Count > 0)
            {
                foreach (MediaItem ni in histMatch.NewItems)
                {
                    if (ni != null && !IsHiddenOtherItem(ni))
                        _historyNewItems.Add(ni);
                }
            }

            string msg;
            if (histMatch.MatchKind == CardMatchKind.Exact)
            {
                if (isOfflineTarget)
                {
                    msg = string.IsNullOrEmpty(offlineRoot)
                        ? string.Format("此存储卡 {0} 个素材曾于 {1} 完整归档，但原目标盘当前未连接，请确认备份仍在。",
                            histMatch.TotalCurrentCount, whenStr)
                        : string.Format("此存储卡 {0} 个素材曾于 {1} 归档至 {2}（当前未连接），请确认原备份仍在。",
                            histMatch.TotalCurrentCount, whenStr, offlineRoot);
                }
                else
                {
                    msg = string.Format("此存储卡 {0} 个素材已于 {1} 完整归档（再次运行将自动校验跳过）。",
                        histMatch.TotalCurrentCount, whenStr);
                }
            }
            else if (histMatch.MatchKind == CardMatchKind.AppendNewFiles)
            {
                msg = string.Format("检测到同卡追加拍摄：{0}有 {1} 个旧素材于 {2} 归档，另有 {3} 个新增素材{4}。",
                    isOfflineTarget ? "曾" : "已",
                    histMatch.MatchedCount, whenStr, histMatch.NewFileCount, offlineSuffix);
            }
            else
            {
                msg = string.Format("此卡有 {0} / {1} 个素材匹配 {2} 的历史归档记录{3}。",
                    histMatch.MatchedCount, histMatch.TotalCurrentCount, whenStr, offlineSuffix);
            }

            CardHistoryBannerText.Text = msg;
            bool canResumeDir = !isOfflineTarget && !string.IsNullOrEmpty(_lastArchivedMatchedDir) && Directory.Exists(_lastArchivedMatchedDir);
            if (ResumeHistoryTargetBtn != null)
                ResumeHistoryTargetBtn.Visibility = canResumeDir ? Visibility.Visible : Visibility.Collapsed;
            if (SelectHistoryNewOnlyBtn != null && _historyNewItems.Count > 0)
            {
                SelectHistoryNewOnlyBtn.Content = string.Format("仅选新增 ({0})", _historyNewItems.Count);
                SelectHistoryNewOnlyBtn.Style = TryFindResource(canResumeDir ? "FluentButtonStyle" : "FluentAccentButtonStyle") as Style;
                SelectHistoryNewOnlyBtn.Visibility = Visibility.Visible;
            }
            if (OpenHistoryTargetBtn != null)
            {
                OpenHistoryTargetBtn.Visibility = canResumeDir ? Visibility.Visible : Visibility.Collapsed;
            }
            CardHistoryBanner.Visibility = Visibility.Visible;
            AppendLog("[历史识别] " + msg + (string.IsNullOrEmpty(_lastArchivedMatchedDir) ? "" : (" 上次目录: " + _lastArchivedMatchedDir)));
        }

        private void ResumeHistoryTargetBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _isScanning || _isVerifyingTarget) return;
            if (string.IsNullOrWhiteSpace(_lastArchivedMatchedDir)) return;

            ArchiveTargetAvailability avail = IngestHistoryStore.EvaluateTargetPathAvailability(_lastArchivedMatchedDir);
            if (avail == ArchiveTargetAvailability.DeletedOrEmpty)
            {
                List<string> staleKeys = new List<string>();
                foreach (KeyValuePair<string, CardHistoryMatch> kv in _loadedCardHistoryMatches)
                {
                    if (kv.Value != null && kv.Value.Record != null &&
                        string.Equals(kv.Value.Record.TargetProjectDir, _lastArchivedMatchedDir, StringComparison.OrdinalIgnoreCase))
                        staleKeys.Add(kv.Key);
                }
                foreach (string k in staleKeys) _loadedCardHistoryMatches.Remove(k);
                if (CardHistoryBanner != null) CardHistoryBanner.Visibility = Visibility.Collapsed;
                ShowInlineToast("原归档目录已删除或已清空，已自动取消「已拷贝」提示。", "warn");
                return;
            }
            if (!Directory.Exists(_lastArchivedMatchedDir))
            {
                ShowInlineToast("上次归档目录当前不可访问或所属磁盘未连接：" + _lastArchivedMatchedDir, "warn");
                return;
            }

            string targetToResume = _lastArchivedMatchedDir;
            string secToResume = _lastArchivedMatchedSecondaryDir;

            SetTargetDirMode(true);
            if (TargetRootBox != null)
                TargetRootBox.Text = targetToResume;
            RecordRecentTargetDir(targetToResume, false);

            if (EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true &&
                !string.IsNullOrWhiteSpace(secToResume) && Directory.Exists(secToResume) &&
                SecondaryRootBox != null)
            {
                SecondaryRootBox.Text = secToResume;
                RecordRecentTargetDir(secToResume, true);
            }

            if (CardHistoryBanner != null)
                CardHistoryBanner.Visibility = Visibility.Collapsed;

            AppendLog("[续拷模式] 已自动切至「指定目录」并定位上次归档目录：" + targetToResume);
            StartTargetVerificationAsync(targetToResume, TargetVerifyMode.Quick, false);
        }

        private void UseHistoryTargetDirectoryFromHistory(string targetDir, string secondaryDir)
        {
            if (_isCopying || _isScanning || _isVerifyingTarget) return;
            if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir)) return;

            SetTargetDirMode(true);
            if (TargetRootBox != null)
                TargetRootBox.Text = targetDir;
            RecordRecentTargetDir(targetDir, false);

            if (EnableSecondaryBackupCheck != null && EnableSecondaryBackupCheck.IsChecked == true &&
                !string.IsNullOrWhiteSpace(secondaryDir) && Directory.Exists(secondaryDir) &&
                SecondaryRootBox != null)
            {
                SecondaryRootBox.Text = secondaryDir;
                RecordRecentTargetDir(secondaryDir, true);
            }

            AppendLog("[历史记录] 已切换至「指定目录」并设为目标归档目录：" + targetDir);
            ShowInlineToast("已切换至「指定目录」：" + targetDir, "info");
        }

        private void SelectHistoryNewOnlyBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCopying || _historyNewItems == null || _historyNewItems.Count == 0) return;

            HashSet<MediaItem> newSet = new HashSet<MediaItem>(_historyNewItems);
            int selectedNew = 0;
            int uncheckedOld = 0;
            foreach (MediaItem it in _allItems)
            {
                if (IsHiddenOtherItem(it))
                {
                    it.IsSelected = false;
                    continue;
                }
                if (newSet.Contains(it))
                {
                    it.IsSelected = true;
                    selectedNew++;
                }
                else
                {
                    if (it.IsSelected) uncheckedOld++;
                    it.IsSelected = false;
                }
            }

            RecomputeStatsFromItems();
            RebuildInspectorList();
            string note = string.Format("已仅勾选 {0} 项新增素材（已取消勾选 {1} 项已归档旧素材）。", selectedNew, uncheckedOld);
            AppendLog("[历史识别] " + note);
            ShowInlineToast(note, "success");
        }

        private void OpenHistoryTargetBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_lastArchivedMatchedDir) && Directory.Exists(_lastArchivedMatchedDir))
            {
                try
                {
                    string explorerExe = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    string normMatch = IOPath.GetFullPath(_lastArchivedMatchedDir);
                    string argMatch = normMatch.Length > 3 ? normMatch.TrimEnd('\\', '/') : normMatch;
                    Process.Start(explorerExe, "\"" + argMatch + "\"");
                }
                catch (Exception ex)
                {
                    AppendLog("[警告] 无法打开上次归档目录: " + ex.Message);
                }
            }
            else
            {
                ArchiveTargetAvailability avail = IngestHistoryStore.EvaluateTargetPathAvailability(_lastArchivedMatchedDir);
                if (avail == ArchiveTargetAvailability.DeletedOrEmpty)
                {
                    List<string> staleKeys = new List<string>();
                    foreach (KeyValuePair<string, CardHistoryMatch> kv in _loadedCardHistoryMatches)
                    {
                        if (kv.Value != null && kv.Value.Record != null &&
                            string.Equals(kv.Value.Record.TargetProjectDir, _lastArchivedMatchedDir, StringComparison.OrdinalIgnoreCase))
                            staleKeys.Add(kv.Key);
                    }
                    foreach (string k in staleKeys) _loadedCardHistoryMatches.Remove(k);
                    if (CardHistoryBanner != null) CardHistoryBanner.Visibility = Visibility.Collapsed;
                    ShowInlineToast("原归档目录已删除或已清空，已取消「已拷贝」提示。", "warn");
                }
                else
                {
                    ShowInlineToast("上次归档目录已不存在或所属磁盘未连接：" + _lastArchivedMatchedDir, "warn");
                }
            }
        }

        private void DismissHistoryBannerBtn_Click(object sender, RoutedEventArgs e)
        {
            if (CardHistoryBanner != null)
                CardHistoryBanner.Visibility = Visibility.Collapsed;
        }

        private void RuleToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _isCopying) return;
            ReadRulesFromUi();
            SettingsStore.Save(_settings);

            IngestRules rules = BuildEffectiveIngestRules();
            foreach (MediaItem it in _allItems)
                it.RefreshRelativePathPreview(rules);
            ClearTargetVerifyStateAndBanner(false);
            UpdateTargetPreviews();
        }

        private void LinkageOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            ReadRulesFromUi();
            SettingsStore.Save(_settings);
            RefreshTranscoderLocatorStatus();
        }

        private void CustomTranscodeOutBtn_Click(object sender, RoutedEventArgs e)
        {
            if (ToolboxPopup != null)
                ToolboxPopup.IsOpen = false;
            string seed = !string.IsNullOrWhiteSpace(_settings.CustomTranscodeOutDir)
                ? _settings.CustomTranscodeOutDir
                : TranscoderBridge.ResolveDefaultProResOutputDir(_activeProjectMainDir, "");
            string picked = Win11Backdrop.PickFolder(this, "指定联动转码 ProRes 导出目录", seed);
            if (!string.IsNullOrEmpty(picked))
            {
                _settings.CustomTranscodeOutDir = picked;
                SettingsStore.Save(_settings);
                UpdateTargetPreviews();
            }
        }

        private void ResetTranscodeOutBtn_Click(object sender, RoutedEventArgs e)
        {
            _settings.CustomTranscodeOutDir = "";
            SettingsStore.Save(_settings);
            UpdateTargetPreviews();
        }

        private void ClearTranscoderExeBtn_Click(object sender, RoutedEventArgs e)
        {
            _settings.TranscoderExePath = "";
            SettingsStore.Save(_settings);
            RefreshTranscoderLocatorStatus();
            ShowInlineToast("已清除自定义转码器路径。", "info");
        }

        private void PickTranscoderExeBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAllPopupsExcept(null);
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = "定位 NXTranscode.exe";
            dlg.Filter = "可执行程序 (*.exe)|*.exe";
            if (dlg.ShowDialog(this) == true)
            {
                _settings.TranscoderExePath = dlg.FileName;
                SettingsStore.Save(_settings);
                RefreshTranscoderLocatorStatus();
                ShowInlineToast("已关联转码器：" + IOPath.GetFileName(dlg.FileName), "success");
            }
        }

        private static readonly bool EnableTranscoderLinkageUi = false;

        private void RefreshTranscoderLocatorStatus()
        {
            RefreshNxStudioLocatorStatus();
            if (!EnableTranscoderLinkageUi)
            {
                if (ToolboxTranscoderHeaderBtn != null)
                    ToolboxTranscoderHeaderBtn.IsEnabled = false;
                if (ToolboxTranscoderPanel != null)
                    ToolboxTranscoderPanel.Visibility = Visibility.Collapsed;
                if (ToolboxTranscoderChevron != null)
                    ToolboxTranscoderChevron.Visibility = Visibility.Collapsed;
                if (ToolboxTranscoderBadgeText != null && ToolboxTranscoderBadgeBorder != null)
                {
                    ToolboxTranscoderBadgeText.Text = "即将上线";
                    ToolboxTranscoderBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                    ToolboxTranscoderBadgeBorder.SetResourceReference(Border.BackgroundProperty, "NeutralBadgeBgBrush");
                }
                if (BannerTranscodeBtn != null)
                    BannerTranscodeBtn.Visibility = Visibility.Collapsed;
                return;
            }

            string resolved = TranscoderBridge.ResolveTranscoderExePath(_settings.TranscoderExePath);
            bool hasTranscoder = !string.IsNullOrEmpty(resolved);
            bool hasCustomPath = !string.IsNullOrWhiteSpace(_settings.TranscoderExePath);
            bool autoLaunchOn = hasTranscoder && _settings != null && _settings.AutoLaunchTranscoder;

            if (TranscoderLinkageSection != null)
                TranscoderLinkageSection.Visibility = hasTranscoder ? Visibility.Visible : Visibility.Collapsed;
            SyncTranscoderLinkageDetailsVisibility();

            if (ClearTranscoderExeBtn != null)
                ClearTranscoderExeBtn.Visibility = hasCustomPath ? Visibility.Visible : Visibility.Collapsed;

            if (ToolboxTranscoderBadgeText != null && ToolboxTranscoderBadgeBorder != null)
            {
                if (autoLaunchOn)
                {
                    ToolboxTranscoderBadgeText.Text = "自动联动";
                    ToolboxTranscoderBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFgBrush");
                    ToolboxTranscoderBadgeBorder.SetResourceReference(Border.BackgroundProperty, "SuccessBgBrush");
                }
                else if (hasTranscoder)
                {
                    ToolboxTranscoderBadgeText.Text = "已关联";
                    ToolboxTranscoderBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "InfoFgBrush");
                    ToolboxTranscoderBadgeBorder.SetResourceReference(Border.BackgroundProperty, "InfoBgBrush");
                }
                else
                {
                    ToolboxTranscoderBadgeText.Text = "未关联";
                    ToolboxTranscoderBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                    ToolboxTranscoderBadgeBorder.SetResourceReference(Border.BackgroundProperty, "NeutralBadgeBgBrush");
                }
            }

            if (TranscoderExeStatusText != null)
            {
                if (hasTranscoder)
                {
                    TranscoderExeStatusText.Text = (hasCustomPath ? "已关联：" : "已自动发现：") + IOPath.GetFileName(resolved);
                    TranscoderExeStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFgBrush");
                    if (TranscoderExePathText != null)
                    {
                        TranscoderExePathText.Text = resolved;
                        TranscoderExePathText.ToolTip = resolved;
                        TranscoderExePathText.Visibility = Visibility.Visible;
                    }
                }
                else
                {
                    TranscoderExeStatusText.Text = "未关联，如需联动可定位 NXTranscode.exe";
                    TranscoderExeStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                    if (TranscoderExePathText != null)
                    {
                        TranscoderExePathText.Text = "";
                        TranscoderExePathText.ToolTip = null;
                        TranscoderExePathText.Visibility = Visibility.Collapsed;
                    }
                }
            }

            if (CompletionActionBanner != null && CompletionActionBanner.Visibility == Visibility.Visible && BannerTranscodeBtn != null)
            {
                BannerTranscodeBtn.Visibility = (hasTranscoder && _lastCopiedVideoRawPaths.Count > 0)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void AutoDetectNxStudioBtn_Click(object sender, RoutedEventArgs e)
        {
            string detected = NxStudioBridge.DetectInstalledExePath();
            if (string.IsNullOrEmpty(detected))
            {
                ShowInlineToast("未在本机默认位置检测到 NXStudio.exe，请点击「定位...」手动指定。", "warn");
                RefreshNxStudioLocatorStatus();
                return;
            }
            _settings.NxStudioExePath = detected;
            SettingsStore.Save(_settings);
            RefreshNxStudioLocatorStatus();
            ShowInlineToast("已关联 Nikon NX Studio：" + IOPath.GetFileName(detected), "success");
        }

        private void ClearNxStudioExeBtn_Click(object sender, RoutedEventArgs e)
        {
            _settings.NxStudioExePath = "";
            SettingsStore.Save(_settings);
            RefreshNxStudioLocatorStatus();
            ShowInlineToast("已清除 NX Studio 路径并隐藏打开入口。", "info");
        }

        private void PickNxStudioExeBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAllPopupsExcept(null);
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = "定位 Nikon NX Studio (NXStudio.exe)";
            dlg.Filter = "NX Studio (NXStudio.exe)|NXStudio.exe|可执行程序 (*.exe)|*.exe";
            string seedPath = NxStudioBridge.ResolveConfiguredExePath(_settings != null ? _settings.NxStudioExePath : "")
                ?? NxStudioBridge.DetectInstalledExePath();
            if (!string.IsNullOrEmpty(seedPath))
            {
                try
                {
                    string seedDir = IOPath.GetDirectoryName(seedPath);
                    if (!string.IsNullOrEmpty(seedDir) && Directory.Exists(seedDir))
                        dlg.InitialDirectory = seedDir;
                }
                catch { }
            }
            if (dlg.ShowDialog(this) == true)
            {
                _settings.NxStudioExePath = dlg.FileName;
                SettingsStore.Save(_settings);
                RefreshNxStudioLocatorStatus();
                ShowInlineToast("已关联 Nikon NX Studio：" + IOPath.GetFileName(dlg.FileName), "success");
            }
        }

        private void RefreshNxStudioLocatorStatus()
        {
            string rawConfigured = _settings != null ? (_settings.NxStudioExePath ?? "") : "";
            string resolved = NxStudioBridge.ResolveConfiguredExePath(rawConfigured);
            bool hasConfigured = !string.IsNullOrEmpty(resolved);
            bool hasRawText = !string.IsNullOrWhiteSpace(rawConfigured);
            string detected = hasConfigured ? null : NxStudioBridge.DetectInstalledExePath();

            if (ToolboxNxStudioBadgeText != null && ToolboxNxStudioBadgeBorder != null)
            {
                if (hasConfigured)
                {
                    ToolboxNxStudioBadgeText.Text = "已关联";
                    ToolboxNxStudioBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFgBrush");
                    ToolboxNxStudioBadgeBorder.SetResourceReference(Border.BackgroundProperty, "SuccessBgBrush");
                }
                else if (hasRawText)
                {
                    ToolboxNxStudioBadgeText.Text = "路径失效";
                    ToolboxNxStudioBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "WarnFgBrush");
                    ToolboxNxStudioBadgeBorder.SetResourceReference(Border.BackgroundProperty, "WarnBgBrush");
                }
                else
                {
                    ToolboxNxStudioBadgeText.Text = "未关联";
                    ToolboxNxStudioBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                    ToolboxNxStudioBadgeBorder.SetResourceReference(Border.BackgroundProperty, "NeutralBadgeBgBrush");
                }
            }

            if (NxStudioExeStatusText != null)
            {
                if (hasConfigured)
                {
                    NxStudioExeStatusText.Text = "已关联：" + IOPath.GetFileName(resolved);
                    NxStudioExeStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFgBrush");
                }
                else if (hasRawText)
                {
                    NxStudioExeStatusText.Text = "已填写路径无效或文件已移动，请重新定位 NXStudio.exe";
                    NxStudioExeStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarnFgBrush");
                }
                else if (!string.IsNullOrEmpty(detected))
                {
                    NxStudioExeStatusText.Text = "未关联（检测到本机已安装 NX Studio，可点「自动填入」启用）";
                    NxStudioExeStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                }
                else
                {
                    NxStudioExeStatusText.Text = "未关联，填写 NXStudio.exe 路径后启用像素变化一键打开";
                    NxStudioExeStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                }
            }

            if (NxStudioExePathText != null)
            {
                if (hasConfigured)
                {
                    NxStudioExePathText.Text = resolved;
                    NxStudioExePathText.ToolTip = resolved;
                    NxStudioExePathText.Visibility = Visibility.Visible;
                }
                else if (hasRawText)
                {
                    NxStudioExePathText.Text = rawConfigured;
                    NxStudioExePathText.ToolTip = rawConfigured;
                    NxStudioExePathText.Visibility = Visibility.Visible;
                }
                else
                {
                    NxStudioExePathText.Text = "";
                    NxStudioExePathText.ToolTip = null;
                    NxStudioExePathText.Visibility = Visibility.Collapsed;
                }
            }

            if (AutoDetectNxStudioBtn != null)
                AutoDetectNxStudioBtn.Visibility = (!hasConfigured && !string.IsNullOrEmpty(detected)) ? Visibility.Visible : Visibility.Collapsed;
            if (ClearNxStudioExeBtn != null)
                ClearNxStudioExeBtn.Visibility = hasRawText ? Visibility.Visible : Visibility.Collapsed;
            if (LaunchNxStudioDirectBtn != null)
                LaunchNxStudioDirectBtn.Visibility = hasConfigured ? Visibility.Visible : Visibility.Collapsed;

            if (CompletionActionBanner != null && CompletionActionBanner.Visibility == Visibility.Visible && BannerNxStudioBtn != null)
            {
                BannerNxStudioBtn.Visibility = (hasConfigured && _lastCopiedPixelShiftPaths.Count > 0)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                if (BannerNxStudioLabel != null && _lastCopiedPixelShiftPaths.Count > 0)
                    BannerNxStudioLabel.Text = string.Format("在 NX Studio 中打开 ({0})", _lastCopiedPixelShiftPaths.Count);
            }

            if (_openHistoryWindow != null && !_isClosingApp)
                _openHistoryWindow.RefreshNxStudioExePath(rawConfigured);
            if (_openDetailWindow != null && !_isClosingApp)
                _openDetailWindow.RefreshNxStudioExePath(rawConfigured);
        }

    }
}
