using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClutterSweep.Core;

namespace ClutterSweep;

public partial class MainWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly AppSettings _settings;
    private readonly ObservableCollection<CleanTarget> _targets;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly TrayService _trayService;

    private DateTime _lastAutoCleanUtc = DateTime.MinValue;
    private bool _isBusy;
    private bool _isExiting;
    private bool _isInitializing = true;
    private long _sessionDiskFreed;
    private long _sessionRamFreed;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => EnableDarkTitleBar();

        _settings = AppSettings.Load();
        _targets = new ObservableCollection<CleanTarget>(JunkCleaner.CreateDefaultTargets());
        ItemsCleanTargets.ItemsSource = _targets;

        ApplySettingsToUi();
        UpdateAdminBadge();
        GaugeTrackPath.Data = BuildArcGeometry(61, 61, 48, 135, 270);

        _trayService = new TrayService(_settings.AutoCleanEnabled);
        _trayService.OpenRequested += () => Dispatcher.Invoke(RestoreFromTray);
        _trayService.OneClickCleanRequested += () => Dispatcher.Invoke(() => _ = RunOneClickCleanAsync(fromTray: true));
        _trayService.StandbyRamOnlyRequested += () => Dispatcher.Invoke(() => _ = RunSingleRamActionAsync(RamMapAction.EmptyStandbyList, fromTray: true));
        _trayService.AutoCleanToggled += enabled => Dispatcher.Invoke(() =>
        {
            ChkAutoCleanEnabled.IsChecked = enabled;
        });
        _trayService.ExitRequested += () => Dispatcher.Invoke(ExitCompletely);

        _telemetryTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _telemetryTimer.Tick += TelemetryTimer_Tick;
        _telemetryTimer.Start();

        _isInitializing = false;

        RefreshMemoryTelemetry();
        RefreshTopProcesses();
        AppendLog(RamOptimizer.IsRunningAsAdmin()
            ? "ClutterSweep started with Administrator privileges (full RAMMap & System Temp access)."
            : "ClutterSweep started in Standard Mode. Click 'Restart as Admin' for full RAMMap Standby List cleaning.");
    }

    private void EnableDarkTitleBar()
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int useDark = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
            }
        }
        catch { }
    }

    private static Geometry BuildArcGeometry(double cx, double cy, double radius, double startAngleDeg, double sweepAngleDeg)
    {
        if (sweepAngleDeg <= 0.5) sweepAngleDeg = 0.5;
        if (sweepAngleDeg >= 359.5) sweepAngleDeg = 359.5;

        double startRad = startAngleDeg * Math.PI / 180.0;
        double endRad = (startAngleDeg + sweepAngleDeg) * Math.PI / 180.0;

        var startPt = new System.Windows.Point(cx + radius * Math.Cos(startRad), cy + radius * Math.Sin(startRad));
        var endPt = new System.Windows.Point(cx + radius * Math.Cos(endRad), cy + radius * Math.Sin(endRad));
        bool isLargeArc = sweepAngleDeg > 180.0;

        var figure = new PathFigure { StartPoint = startPt, IsClosed = false };
        figure.Segments.Add(new ArcSegment(
            endPt,
            new System.Windows.Size(radius, radius),
            0,
            isLargeArc,
            SweepDirection.Clockwise,
            true));

        var geo = new PathGeometry();
        geo.Figures.Add(figure);
        return geo;
    }

    private void ApplySettingsToUi()
    {
        ChkIncludeRam.IsChecked = _settings.OneClickIncludeRam;
        ChkIncludeJunk.IsChecked = _settings.OneClickIncludeJunk;
        ChkIncludeBrowsers.IsChecked = _settings.OneClickIncludeBrowsers;
        ChkIncludeSystemFixes.IsChecked = _settings.OneClickIncludeSystemFixes;

        ChkAutoCleanEnabled.IsChecked = _settings.AutoCleanEnabled;
        SliderThreshold.Value = Math.Clamp(_settings.AutoCleanRamThresholdPercent, 60, 95);
        TxtThresholdValue.Text = $"{(int)SliderThreshold.Value}%";
        ChkMinimizeToTray.IsChecked = _settings.MinimizeToTrayOnClose;
        ChkShowTrayNotifications.IsChecked = _settings.ShowTrayNotifications;

        string coolStr = _settings.AutoCleanCooldownMinutes.ToString();
        foreach (ComboBoxItem item in CmbCooldown.Items)
        {
            if (item.Content?.ToString() == coolStr)
            {
                CmbCooldown.SelectedItem = item;
                break;
            }
        }
        if (CmbCooldown.SelectedIndex < 0) CmbCooldown.SelectedIndex = 1;
    }

    private void UpdateAdminBadge()
    {
        bool isAdmin = RamOptimizer.IsRunningAsAdmin();
        if (isAdmin)
        {
            AdminDot.Fill = (System.Windows.Media.Brush)FindResource("AccentTeal");
            AdminStatusTitle.Text = "Admin Mode Active";
            AdminStatusDesc.Text = "Full RAMMap kernel memory & system temp privileges enabled.";
            BtnElevate.Visibility = Visibility.Collapsed;
        }
        else
        {
            AdminDot.Fill = (System.Windows.Media.Brush)FindResource("AccentAmber");
            AdminStatusTitle.Text = "Standard Mode";
            AdminStatusDesc.Text = "Elevate for full RAMMap Standby List & Windows Temp access.";
            BtnElevate.Visibility = Visibility.Visible;
        }
    }

    private void TelemetryTimer_Tick(object? sender, EventArgs e)
    {
        var snap = RefreshMemoryTelemetry();
        CheckAutoClean(snap);
    }

    private MemorySnapshot RefreshMemoryTelemetry()
    {
        var snap = RamOptimizer.GetMemorySnapshot();
        TxtRamPercent.Text = $"{snap.MemoryLoadPercent}%";
        TxtRamUsedTotal.Text = $"{FormatHelper.FormatBytes((long)snap.UsedPhysicalBytes)} / {FormatHelper.FormatBytes((long)snap.TotalPhysicalBytes)}";
        TxtRamAvailable.Text = FormatHelper.FormatBytes((long)snap.AvailablePhysicalBytes);
        TxtRamCache.Text = FormatHelper.FormatBytes((long)snap.SystemCacheBytes);

        // Update circular arc gauge (270-degree sweep from 135° to 405°)
        double sweep = 270.0 * Math.Clamp(snap.MemoryLoadPercent, 0, 100) / 100.0;
        GaugeValuePath.Data = BuildArcGeometry(61, 61, 48, 135, sweep);

        var accentBrush = snap.MemoryLoadPercent >= 85
            ? (System.Windows.Media.Brush)FindResource("AccentRed")
            : snap.MemoryLoadPercent >= 70
                ? (System.Windows.Media.Brush)FindResource("AccentAmber")
                : (System.Windows.Media.Brush)FindResource("AccentTeal");
        GaugeValuePath.Stroke = accentBrush;
        TxtRamPercent.Foreground = accentBrush;

        // Kernel / Commit details on RAMMap tab
        TxtCommitInfo.Text = $"{FormatHelper.FormatBytes((long)snap.CommitTotalBytes)} / {FormatHelper.FormatBytes((long)snap.CommitLimitBytes)}";
        TxtKernelPaged.Text = FormatHelper.FormatBytes((long)snap.KernelPagedBytes);
        TxtKernelNonPaged.Text = FormatHelper.FormatBytes((long)snap.KernelNonPagedBytes);
        TxtProcHandles.Text = $"{snap.ProcessCount} / {snap.HandleCount:N0}";

        _trayService.UpdateTooltip(snap.MemoryLoadPercent, snap.AvailablePhysicalBytes);
        return snap;
    }

    private void CheckAutoClean(MemorySnapshot snap)
    {
        if (!_settings.AutoCleanEnabled || _isBusy) return;
        if (snap.MemoryLoadPercent < _settings.AutoCleanRamThresholdPercent) return;

        var elapsed = DateTime.UtcNow - _lastAutoCleanUtc;
        if (elapsed.TotalMinutes < _settings.AutoCleanCooldownMinutes) return;

        _lastAutoCleanUtc = DateTime.UtcNow;
        _ = Task.Run(() =>
        {
            var res = RamOptimizer.ExecuteAction(RamMapAction.EmptyStandbyList);
            if (!res.Succeeded)
                res = RamOptimizer.ExecuteAction(RamMapAction.EmptyWorkingSets);

            Dispatcher.Invoke(() =>
            {
                _sessionRamFreed += res.BytesFreed;
                TxtSessionRamFreed.Text = FormatHelper.FormatBytes(_sessionRamFreed);
                AppendLog($"[Auto-Clean] RAM hit {snap.MemoryLoadPercent}%. {res.Message} Freed {FormatHelper.FormatBytes(res.BytesFreed)}.");
                if (_settings.ShowTrayNotifications && res.Succeeded)
                {
                    _trayService.ShowBalloon("ClutterSweep Auto-Clean",
                        $"RAM was at {snap.MemoryLoadPercent}%. Reclaimed {FormatHelper.FormatBytes(res.BytesFreed)}.");
                }
            });
        });
    }

    private void RefreshTopProcesses()
    {
        LstTopProcesses.ItemsSource = RamOptimizer.GetTopProcesses(12);
    }

    private void SetBusy(bool busy, string status)
    {
        _isBusy = busy;
        BtnOneClickClean.IsEnabled = !busy;
        BtnScanJunk.IsEnabled = !busy;
        ProgressBusy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TxtStatusBar.Text = status;
    }

    private void AppendLog(string line)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {line}";
        if (string.IsNullOrEmpty(TxtActivityLog.Text))
            TxtActivityLog.Text = entry;
        else
            TxtActivityLog.AppendText(Environment.NewLine + entry);
        TxtActivityLog.ScrollToEnd();
    }

    #region Navigation & Window Events

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelDashboard == null) return;
        PanelDashboard.Visibility = NavDashboard.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelRamMap.Visibility = NavRamMap.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelJunk.Visibility = NavJunk.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelAutoClean.Visibility = NavAutoClean.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (NavRamMap.IsChecked == true)
            RefreshTopProcesses();
    }

    private void BtnElevate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath)) return;
            var psi = new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            ExitCompletely();
        }
        catch (Win32Exception)
        {
            AppendLog("Administrator elevation was cancelled by user.");
        }
        catch (Exception ex)
        {
            AppendLog($"Failed to elevate: {ex.Message}");
        }
    }

    private void BtnMinimizeToTray_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        if (_settings.ShowTrayNotifications)
            _trayService.ShowBalloon("ClutterSweep", "Running in the System Tray. Double-click the icon to reopen.");
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isExiting && _settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            if (_settings.ShowTrayNotifications)
                _trayService.ShowBalloon("ClutterSweep", "Minimized to System Tray. Right-click the tray icon to exit.");
            return;
        }
        base.OnClosing(e);
    }

    private void BtnExitApp_Click(object sender, RoutedEventArgs e) => ExitCompletely();

    private void ExitCompletely()
    {
        _isExiting = true;
        _telemetryTimer.Stop();
        _trayService.Dispose();
        System.Windows.Application.Current.Shutdown();
    }

    #endregion

    #region Cleaning & RAMMap Actions

    private async void BtnScanJunk_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Scanning Windows junk & browser caches...");
        AppendLog("Starting junk scan...");

        long totalBytes = 0;
        int totalFiles = 0;

        await Task.Run(() =>
        {
            foreach (var t in _targets)
            {
                var (bytes, files) = JunkCleaner.ScanTarget(t);
                totalBytes += bytes;
                totalFiles += files;
                Dispatcher.Invoke(() =>
                {
                    t.ScannedBytes = bytes;
                    t.ScannedFiles = files;
                    t.StatusText = t.Id == "dns_flush"
                        ? "Ready to flush"
                        : (files > 0 ? $"{files:N0} files" : "Clean");
                });
            }
        });

        TxtDetectedJunk.Text = FormatHelper.FormatBytes(totalBytes);
        TxtDetectedFiles.Text = $"{totalFiles:N0} files found";
        AppendLog($"Scan complete: {FormatHelper.FormatBytes(totalBytes)} across {totalFiles:N0} files.");
        SetBusy(false, $"Scan complete — {FormatHelper.FormatBytes(totalBytes)} of clutter detected.");
    }

    private async void BtnOneClickClean_Click(object sender, RoutedEventArgs e)
    {
        await RunOneClickCleanAsync(fromTray: false);
    }

    private async Task RunOneClickCleanAsync(bool fromTray)
    {
        if (_isBusy) return;
        SetBusy(true, "Running One-Click Clean...");
        AppendLog("=== Starting One-Click Clean ===");

        long diskFreedThisRun = 0;
        long ramFreedThisRun = 0;
        int filesDeletedThisRun = 0;

        bool doRam = _settings.OneClickIncludeRam;
        bool doJunk = _settings.OneClickIncludeJunk;
        bool doBrowsers = _settings.OneClickIncludeBrowsers;
        bool doFixes = _settings.OneClickIncludeSystemFixes;

        await Task.Run(() =>
        {
            var selectedTargets = _targets.Where(t =>
                t.IsSelected && (
                    (t.Group == CleanCategoryGroup.WindowsJunk && doJunk) ||
                    (t.Group == CleanCategoryGroup.BrowserCache && doBrowsers) ||
                    (t.Group == CleanCategoryGroup.SystemQuickFix && doFixes)
                )).ToList();

            foreach (var target in selectedTargets)
            {
                Dispatcher.Invoke(() => TxtStatusBar.Text = $"Cleaning {target.Name}...");
                var res = JunkCleaner.CleanTargetItem(target);
                diskFreedThisRun += res.BytesFreed;
                filesDeletedThisRun += res.FilesDeleted;

                Dispatcher.Invoke(() =>
                {
                    target.ScannedBytes = 0;
                    target.ScannedFiles = 0;
                    target.StatusText = res.Note;
                    AppendLog($"[Clean] {target.Name}: {res.Note}");
                });
            }

            if (doRam)
            {
                Dispatcher.Invoke(() => TxtStatusBar.Text = "Optimizing RAM (RAMMap kernel lists)...");
                var beforeRam = RamOptimizer.GetMemorySnapshot();
                var ramResults = RamOptimizer.RunRecommendedOneClickRamClean();
                var afterRam = RamOptimizer.GetMemorySnapshot();

                long netRamFreed = (long)afterRam.AvailablePhysicalBytes - (long)beforeRam.AvailablePhysicalBytes;
                if (netRamFreed < 0) netRamFreed = 0;
                ramFreedThisRun = netRamFreed;

                foreach (var r in ramResults)
                {
                    Dispatcher.Invoke(() =>
                        AppendLog($"[RAMMap] {r.Action}: {(r.Succeeded ? "OK" : "Skipped")} — {r.Message}"));
                }
            }
        });

        _sessionDiskFreed += diskFreedThisRun;
        _sessionRamFreed += ramFreedThisRun;

        TxtSessionDiskFreed.Text = FormatHelper.FormatBytes(_sessionDiskFreed);
        TxtSessionRamFreed.Text = FormatHelper.FormatBytes(_sessionRamFreed);
        TxtDetectedJunk.Text = "0 B";
        TxtDetectedFiles.Text = "Cleaned!";

        RefreshMemoryTelemetry();
        RefreshTopProcesses();

        string summary = $"Freed {FormatHelper.FormatBytes(diskFreedThisRun)} disk ({filesDeletedThisRun:N0} files) & {FormatHelper.FormatBytes(ramFreedThisRun)} RAM.";
        AppendLog($"=== Done! {summary} ===");
        SetBusy(false, summary);

        if (fromTray && _settings.ShowTrayNotifications)
            _trayService.ShowBalloon("ClutterSweep Complete", summary);
    }

    private async void BtnCleanSelectedJunk_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Cleaning selected junk categories...");
        long freed = 0;
        int deleted = 0;

        var selected = _targets.Where(t => t.IsSelected).ToList();
        await Task.Run(() =>
        {
            foreach (var target in selected)
            {
                var res = JunkCleaner.CleanTargetItem(target);
                freed += res.BytesFreed;
                deleted += res.FilesDeleted;
                Dispatcher.Invoke(() =>
                {
                    target.ScannedBytes = 0;
                    target.ScannedFiles = 0;
                    target.StatusText = res.Note;
                    AppendLog($"[Clean] {target.Name}: {res.Note}");
                });
            }
        });

        _sessionDiskFreed += freed;
        TxtSessionDiskFreed.Text = FormatHelper.FormatBytes(_sessionDiskFreed);
        SetBusy(false, $"Cleaned {deleted:N0} files ({FormatHelper.FormatBytes(freed)} freed).");
    }

    private async void BtnRamAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag && Enum.TryParse<RamMapAction>(tag, out var action))
        {
            await RunSingleRamActionAsync(action, fromTray: false);
        }
    }

    private async void BtnRamEmptyAll_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Executing all RAMMap empty commands...");
        long netFreed = 0;

        await Task.Run(() =>
        {
            var before = RamOptimizer.GetMemorySnapshot();
            var results = RamOptimizer.RunRecommendedOneClickRamClean();
            var after = RamOptimizer.GetMemorySnapshot();
            netFreed = Math.Max(0, (long)after.AvailablePhysicalBytes - (long)before.AvailablePhysicalBytes);

            foreach (var r in results)
            {
                Dispatcher.Invoke(() => AppendLog($"[RAMMap] {r.Action}: {r.Message}"));
            }
        });

        _sessionRamFreed += netFreed;
        TxtSessionRamFreed.Text = FormatHelper.FormatBytes(_sessionRamFreed);
        RefreshMemoryTelemetry();
        RefreshTopProcesses();
        SetBusy(false, $"RAMMap full sweep reclaimed {FormatHelper.FormatBytes(netFreed)}.");
    }

    private async Task RunSingleRamActionAsync(RamMapAction action, bool fromTray)
    {
        if (_isBusy) return;
        SetBusy(true, $"Running {action}...");

        var result = await Task.Run(() => RamOptimizer.ExecuteAction(action));
        _sessionRamFreed += result.BytesFreed;
        TxtSessionRamFreed.Text = FormatHelper.FormatBytes(_sessionRamFreed);

        RefreshMemoryTelemetry();
        RefreshTopProcesses();

        string msg = $"{action}: {result.Message} (Reclaimed {FormatHelper.FormatBytes(result.BytesFreed)})";
        AppendLog($"[RAMMap] {msg}");
        SetBusy(false, msg);

        if (fromTray && _settings.ShowTrayNotifications)
            _trayService.ShowBalloon("ClutterSweep RAMMap", msg);
    }

    private void BtnRefreshProcs_Click(object sender, RoutedEventArgs e) => RefreshTopProcesses();
    private void BtnClearLog_Click(object sender, RoutedEventArgs e) => TxtActivityLog.Clear();

    #endregion

    #region Settings Handlers

    private void OneClickOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.OneClickIncludeRam = ChkIncludeRam.IsChecked == true;
        _settings.OneClickIncludeJunk = ChkIncludeJunk.IsChecked == true;
        _settings.OneClickIncludeBrowsers = ChkIncludeBrowsers.IsChecked == true;
        _settings.OneClickIncludeSystemFixes = ChkIncludeSystemFixes.IsChecked == true;
        _settings.Save();
    }

    private void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.AutoCleanEnabled = ChkAutoCleanEnabled.IsChecked == true;
        _settings.MinimizeToTrayOnClose = ChkMinimizeToTray.IsChecked == true;
        _settings.ShowTrayNotifications = ChkShowTrayNotifications.IsChecked == true;
        _trayService.UpdateAutoCleanCheck(_settings.AutoCleanEnabled);
        _settings.Save();
    }

    private void SliderThreshold_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtThresholdValue == null) return;
        int val = (int)e.NewValue;
        TxtThresholdValue.Text = $"{val}%";
        if (_isInitializing) return;
        _settings.AutoCleanRamThresholdPercent = val;
        _settings.Save();
    }

    private void CmbCooldown_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbCooldown.SelectedItem is ComboBoxItem item && int.TryParse(item.Content?.ToString(), out int mins))
        {
            _settings.AutoCleanCooldownMinutes = mins;
            _settings.Save();
        }
    }

    #endregion
}
