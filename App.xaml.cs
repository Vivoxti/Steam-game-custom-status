using System;
using System.Diagnostics;
using System.Reflection;
using SteamGameCustomStatus.Infrastructure;
using SteamGameCustomStatus.Nintendo;
using SteamGameCustomStatus.Steam;
using SteamGameCustomStatus.UI.Windows;
using SteamGameCustomStatus.Workflows;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using Threading = System.Windows.Threading;
using Wpf = System.Windows;

namespace SteamGameCustomStatus;

public partial class App : Wpf.Application
{
    private static readonly TimeSpan ActiveTrayRefreshInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SteamLaunchActiveGracePeriod = TimeSpan.FromMinutes(2);
    private const string ActiveTrayIconResourceName = "SteamGameCustomStatus.Assets.Icon.ico";
    private const string InactiveTrayIconResourceName = "SteamGameCustomStatus.Assets.IconInactive.ico";
    private const string SwitchTrayIconResourceName = "SteamGameCustomStatus.Assets.IconSwitch.ico";

    private Forms.NotifyIcon? _notifyIcon;
    private Forms.ToolStripMenuItem? _renameMenuItem;
    private Forms.ToolStripMenuItem? _createDesktopShortcutMenuItem;
    private Forms.ToolStripMenuItem? _launchViaSteamMenuItem;
    private Forms.ToolStripSeparator? _actionsSeparator;
    private Forms.ToolStripMenuItem? _switchStatusMenuItem;
    private Forms.ToolStripMenuItem? _autostartMenuItem;
    private MainWindow? _mainWindow;
    private SingleInstanceCoordinator? _singleInstanceCoordinator;
    private SwitchPresenceController? _switchPresenceController;
    private Threading.DispatcherTimer? _activeTrayRefreshTimer;
    private Drawing.Icon? _activeTrayIcon;
    private Drawing.Icon? _inactiveTrayIcon;
    private Drawing.Icon? _switchTrayIcon;
    private DateTime? _steamLaunchActiveGraceDeadlineUtc;
    private uint _steamSessionAppId;
    private bool _isSteamLaunch;
    private bool _isExiting;
    private bool _skipSteamExitCleanup;
    private bool _steamExitCleanupScheduled;
    private bool _directRunningAppIdCleared;

    protected override void OnStartup(Wpf.StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = Wpf.ShutdownMode.OnExplicitShutdown;

        if (SwitchPresenceHolder.TryGetHoldKey(e.Args, out var holdKey))
        {
            // Launched by Steam from a per-game Switch shortcut: no tray, no single-instance, no Steam cleanup.
            _isExiting = true;
            _skipSteamExitCleanup = true;
            Task.Run(() => SwitchPresenceHolder.Run(holdKey))
                .ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() => Shutdown())));
            return;
        }

        _isSteamLaunch = LaunchContextDetector.IsSteamLaunch();
        _steamLaunchActiveGraceDeadlineUtc = _isSteamLaunch
            ? DateTime.UtcNow.Add(SteamLaunchActiveGracePeriod)
            : null;
        CaptureSteamSessionAppId(SteamShortcutRenamer.GetRunningSteamAppId());
        _singleInstanceCoordinator = new SingleInstanceCoordinator(HandleInstanceStartupRequest);

        var startupResult = _singleInstanceCoordinator.RegisterCurrentInstance(_isSteamLaunch);
        if (!startupResult.ShouldContinueAsPrimary)
        {
            Shutdown();
            return;
        }

        WindowsAutostart.RepairPathIfMoved();
        InitializeTrayIcon();
        InitializeSwitchPresence();
    }

    protected override void OnExit(Wpf.ExitEventArgs e)
    {
        EnsureSteamExitCleanupScheduled();
        TryClearRunningAppIdDirect();

        if (_switchPresenceController is not null)
        {
            _switchPresenceController.StatusChanged -= SwitchPresenceController_StatusChanged;
            _switchPresenceController.Dispose();
            _switchPresenceController = null;
        }

        if (_activeTrayRefreshTimer is not null)
        {
            _activeTrayRefreshTimer.Stop();
            _activeTrayRefreshTimer.Tick -= ActiveTrayRefreshTimer_Tick;
            _activeTrayRefreshTimer = null;
        }

        _singleInstanceCoordinator?.Dispose();
        _singleInstanceCoordinator = null;

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        _activeTrayIcon?.Dispose();
        _activeTrayIcon = null;

        _inactiveTrayIcon?.Dispose();
        _inactiveTrayIcon = null;

        _switchTrayIcon?.Dispose();
        _switchTrayIcon = null;

        base.OnExit(e);
    }

    protected override void OnSessionEnding(Wpf.SessionEndingCancelEventArgs e)
    {
        _isExiting = true;
        EnsureSteamExitCleanupScheduled();
        _mainWindow?.ForceClose();
        base.OnSessionEnding(e);
    }

    private void InitializeTrayIcon()
    {
        _activeTrayIcon = LoadEmbeddedIcon(ActiveTrayIconResourceName) ?? GetFallbackProcessIcon();
        _inactiveTrayIcon = LoadEmbeddedIcon(InactiveTrayIconResourceName) ?? (Drawing.Icon)_activeTrayIcon.Clone();
        _switchTrayIcon = LoadEmbeddedIcon(SwitchTrayIconResourceName) ?? (Drawing.Icon)_activeTrayIcon.Clone();
        _activeTrayRefreshTimer = new Threading.DispatcherTimer
        {
            Interval = ActiveTrayRefreshInterval
        };
        _activeTrayRefreshTimer.Tick += ActiveTrayRefreshTimer_Tick;

        var contextMenu = new Forms.ContextMenuStrip();
        _switchStatusMenuItem = new Forms.ToolStripMenuItem { Enabled = false, Visible = false };
        contextMenu.Items.Add(_switchStatusMenuItem);
        contextMenu.Items.Add("Open", null, (_, _) => ShowMainWindow());
        contextMenu.Items.Add("Nintendo Switch…", null, (_, _) => RunNintendoSetupWorkflow());
        _renameMenuItem = new Forms.ToolStripMenuItem("Rename", null, (_, _) => RunRenameWorkflow());
        _createDesktopShortcutMenuItem = new Forms.ToolStripMenuItem(
            "Create Desktop Shortcut",
            null,
            (_, _) => RunCreateDesktopShortcutWorkflow());
        _launchViaSteamMenuItem = new Forms.ToolStripMenuItem(
            "Launch via Steam",
            null,
            (_, _) => RunLaunchViaSteamWorkflow());
        _actionsSeparator = new Forms.ToolStripSeparator();
        contextMenu.Items.Add(_renameMenuItem);
        contextMenu.Items.Add(_createDesktopShortcutMenuItem);
        contextMenu.Items.Add(_launchViaSteamMenuItem);
        _autostartMenuItem = new Forms.ToolStripMenuItem(
            "Start with Windows",
            null,
            (_, _) => ToggleWindowsAutostart());
        contextMenu.Items.Add(_actionsSeparator);
        contextMenu.Items.Add(_autostartMenuItem);
        contextMenu.Items.Add("Exit", null, (_, _) => ExitApplication());
        contextMenu.Opening += (_, _) => RefreshTrayMenuState();

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _inactiveTrayIcon,
            Text = "Steam Game Custom Status",
            Visible = true,
            ContextMenuStrip = contextMenu
        };

        _notifyIcon.DoubleClick += (_, _) => ShowMainWindow();
        RefreshTrayMenuState();
    }

    private void ShowMainWindow()
    {
        _mainWindow ??= new MainWindow();
        _mainWindow.RefreshSteamRegistrationStatus();
        RefreshTrayMenuState();

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == Wpf.WindowState.Minimized)
        {
            _mainWindow.WindowState = Wpf.WindowState.Normal;
        }

        _mainWindow.Activate();

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_mainWindow is null || !_mainWindow.IsVisible)
            {
                return;
            }

            _mainWindow.RefreshSteamRegistrationStatus();
        }));
    }

    private void InitializeSwitchPresence()
    {
        _switchPresenceController = new SwitchPresenceController(
            Dispatcher,
            isSteamLaunch: () => _isSteamLaunch,
            isOwnSteamAppId: IsOwnSteamAppId,
            exitForSteamRelaunch: ExitForSteamRelaunch,
            notify: ShowTrayNotification);
        _switchPresenceController.StatusChanged += SwitchPresenceController_StatusChanged;
        _switchPresenceController.Start();
    }

    private void SwitchPresenceController_StatusChanged(object? sender, EventArgs e)
    {
        if (_switchPresenceController is null || _notifyIcon is null || _switchStatusMenuItem is null)
        {
            return;
        }

        var status = _switchPresenceController.Status;
        var isVisible = status.Kind is not (SwitchPresenceStatusKind.Disabled or SwitchPresenceStatusKind.NotConfigured);
        _switchStatusMenuItem.Text = "Switch: " + status.Text;
        _switchStatusMenuItem.Visible = isVisible;

        var trayText = status.Kind == SwitchPresenceStatusKind.Playing && status.Title is not null
            ? $"Steam Game Custom Status — {status.Title}"
            : "Steam Game Custom Status";
        _notifyIcon.Text = trayText.Length > 127 ? trayText[..127] : trayText;
        RefreshTrayMenuState();
    }

    private bool IsOwnSteamAppId(uint appId)
    {
        if (appId == 0)
        {
            return false;
        }

        if (_steamSessionAppId != 0 && appId == _steamSessionAppId)
        {
            return true;
        }

        var shortcutInfoResult = SteamShortcutRenamer.GetCurrentShortcutInfoForLaunch();
        return shortcutInfoResult is { Success: true, ShortcutInfo: not null } && shortcutInfoResult.ShortcutInfo.AppId == appId;
    }

    private void ShowTrayNotification(string message) => ShowTrayNotification("Nintendo Switch", message);

    private void ShowTrayNotification(string title, string message)
    {
        _notifyIcon?.ShowBalloonTip(5000, title, message, Forms.ToolTipIcon.None);
    }

    private void RunNintendoSetupWorkflow()
    {
        var visibleOwner = _mainWindow is { IsVisible: true, WindowState: not Wpf.WindowState.Minimized }
            ? _mainWindow
            : null;

        NintendoSetupWorkflow.Run(visibleOwner);
    }

    internal SwitchPresenceController? SwitchPresence => _switchPresenceController;

    private void RunRenameWorkflow()
    {
        var visibleOwner = _mainWindow is { IsVisible: true, WindowState: not Wpf.WindowState.Minimized }
            ? _mainWindow
            : null;

        var suppressWindowForSilentResult = visibleOwner is null;
        RenameShortcutWorkflow.Run(visibleOwner, suppressWindowForSilentResult);
        RefreshTrayMenuState();
    }

    private void RunCreateDesktopShortcutWorkflow()
    {
        var result = SteamShortcutRenamer.CreateDesktopShortcutForCurrentShortcut();
        if (!result.Success)
        {
            ShowMainWindowInlineMessage(result.Message, isWarning: true);
        }

        RefreshTrayMenuState();
    }

    internal void RunLaunchViaSteamWorkflow()
    {
        var shortcutInfoResult = SteamShortcutRenamer.GetCurrentShortcutInfoForLaunch();
        if (!shortcutInfoResult.Success || shortcutInfoResult.ShortcutInfo is null)
        {
            ShowMainWindowInlineMessage(shortcutInfoResult.Message, isWarning: true);
            RefreshTrayMenuState();
            return;
        }

        var runGameId = shortcutInfoResult.ShortcutInfo.RunGameId;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"steam://rungameid/{runGameId}",
                UseShellExecute = true
            });
        }
        catch
        {
            ShowMainWindowInlineMessage("Failed to launch via Steam.", isWarning: true);
            RefreshTrayMenuState();
            return;
        }

        ExitForSteamRelaunch();
    }

    internal void ShowMainWindowInlineMessage(string message, bool isWarning = false, Action? onDismissed = null)
    {
        ShowMainWindow();
        _mainWindow?.ShowInlineMessage(message, isWarning, onDismissed);
    }

    public void RefreshTrayMenuState(bool? isRegisteredOverride = null)
    {
        var isRegistered = isRegisteredOverride ?? SteamShortcutRenamer.GetCurrentShortcutRegistrationStatus().IsRegistered;

        if (_renameMenuItem is not null &&
            _createDesktopShortcutMenuItem is not null &&
            _launchViaSteamMenuItem is not null &&
            _actionsSeparator is not null)
        {
            var showLaunchViaSteamAction = ShouldShowLaunchViaSteamAction(isRegistered);
            _renameMenuItem.Visible = isRegistered;
            _createDesktopShortcutMenuItem.Visible = isRegistered;
            _launchViaSteamMenuItem.Visible = showLaunchViaSteamAction;
            _actionsSeparator.Visible = isRegistered;
        }

        if (_autostartMenuItem is not null)
        {
            _autostartMenuItem.Checked = WindowsAutostart.IsEnabled();
        }

        RefreshTrayVisualState(isRegistered);
    }

    private void ToggleWindowsAutostart()
    {
        var enable = !WindowsAutostart.IsEnabled();
        if (!WindowsAutostart.SetEnabled(enable))
        {
            ShowTrayNotification("Steam Game Custom Status", enable
                ? "Could not enable start with Windows."
                : "Could not disable start with Windows.");
        }

        RefreshTrayMenuState();
    }

    internal bool ShouldShowLaunchViaSteamAction(bool isRegistered)
    {
        return isRegistered && !_isSteamLaunch;
    }

    internal bool IsCurrentShortcutActiveForDisplay(bool isRegistered)
    {
        if (!isRegistered)
        {
            return false;
        }

        var shortcutInfoResult = SteamShortcutRenamer.GetCurrentShortcutInfoForLaunch();
        if (!shortcutInfoResult.Success || shortcutInfoResult.ShortcutInfo is null)
        {
            return false;
        }

        var shortcutAppId = shortcutInfoResult.ShortcutInfo.AppId;
        var runningAppId = SteamShortcutRenamer.GetRunningSteamAppId();
        var expectedAppId = GetExpectedSteamAppId(shortcutAppId, runningAppId);
        if (runningAppId != 0 && expectedAppId != 0 && runningAppId == expectedAppId)
        {
            return true;
        }

        return _isSteamLaunch &&
               _steamLaunchActiveGraceDeadlineUtc is { } graceDeadline &&
               DateTime.UtcNow <= graceDeadline;
    }

    private InstanceStartupResponse HandleInstanceStartupRequest(InstanceStartupRequest request)
    {
        var shouldKeepCurrentInstance = _isSteamLaunch && !request.IsSteamLaunch;
        if (shouldKeepCurrentInstance)
        {
            Dispatcher.BeginInvoke(new Action(ShowMainWindow));
            return new InstanceStartupResponse(InstanceTransferAction.ActivateExistingInstance);
        }

        Dispatcher.BeginInvoke(new Action(() => ExitApplication(skipSteamExitCleanup: true)));
        return new InstanceStartupResponse(InstanceTransferAction.YieldToNewInstance);
    }

    private void RefreshTrayVisualState(bool isRegistered)
    {
        if (_notifyIcon is null)
        {
            return;
        }

        var isActive = IsCurrentShortcutActiveForDisplay(isRegistered);
        var isSwitchPlaying = _switchPresenceController?.Status.Kind == SwitchPresenceStatusKind.Playing;
        var desiredIcon = isSwitchPlaying ? _switchTrayIcon : isActive ? _activeTrayIcon : _inactiveTrayIcon;
        if (desiredIcon is not null && !ReferenceEquals(_notifyIcon.Icon, desiredIcon))
        {
            _notifyIcon.Icon = desiredIcon;
        }

        if (_activeTrayRefreshTimer is not null)
        {
            if (isActive)
            {
                if (!_activeTrayRefreshTimer.IsEnabled)
                {
                    _activeTrayRefreshTimer.Start();
                }
            }
            else if (_activeTrayRefreshTimer.IsEnabled)
            {
                _activeTrayRefreshTimer.Stop();
            }
        }
    }

    private void ActiveTrayRefreshTimer_Tick(object? sender, EventArgs e)
    {
        if (_mainWindow is { IsVisible: true })
        {
            _mainWindow.RefreshSteamRegistrationStatus();
            return;
        }

        RefreshTrayMenuState();
    }

    private static Drawing.Icon? LoadEmbeddedIcon(string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return null;
        }

        using var icon = new Drawing.Icon(stream);
        return (Drawing.Icon)icon.Clone();
    }

    private static Drawing.Icon GetFallbackProcessIcon()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            using var extractedIcon = Drawing.Icon.ExtractAssociatedIcon(processPath);
            if (extractedIcon is not null)
            {
                return (Drawing.Icon)extractedIcon.Clone();
            }
        }

        return (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
    }

    private void ExitApplication(bool skipSteamExitCleanup = false)
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        _skipSteamExitCleanup = skipSteamExitCleanup;
        if (!skipSteamExitCleanup)
        {
            // A handoff to a newer instance keeps the current Switch holder; a real exit ends the Switch status.
            _switchPresenceController?.StopHolders();
        }

        EnsureSteamExitCleanupScheduled();
        TryClearRunningAppIdDirect();
        _mainWindow?.ForceClose();
        Shutdown();
    }

    private void EnsureSteamExitCleanupScheduled()
    {
        if (_skipSteamExitCleanup || _steamExitCleanupScheduled)
        {
            return;
        }

        var runningAppId = SteamShortcutRenamer.GetRunningSteamAppId();
        if (runningAppId == 0)
        {
            return;
        }

        var cleanupAppId = ResolveCleanupAppId(runningAppId);
        if (cleanupAppId == 0)
        {
            return;
        }

        _steamExitCleanupScheduled = SteamLifecycleGuard.TryScheduleRunningAppIdCleanup(Environment.ProcessId, cleanupAppId);
    }

    private uint ResolveCleanupAppId(uint runningAppId)
    {
        if (_steamSessionAppId != 0 && runningAppId == _steamSessionAppId)
        {
            return runningAppId;
        }

        var shortcutInfoResult = SteamShortcutRenamer.GetCurrentShortcutInfoForLaunch();
        if (shortcutInfoResult.Success && shortcutInfoResult.ShortcutInfo is not null)
        {
            var shortcutAppId = shortcutInfoResult.ShortcutInfo.AppId;
            if (runningAppId == shortcutAppId)
            {
                return runningAppId;
            }
        }

        if (_isSteamLaunch)
        {
            return runningAppId;
        }

        return 0;
    }

    private void TryClearRunningAppIdDirect()
    {
        if (_skipSteamExitCleanup || _directRunningAppIdCleared)
        {
            return;
        }

        var runningAppId = SteamShortcutRenamer.GetRunningSteamAppId();
        if (runningAppId == 0)
        {
            return;
        }

        var cleanupAppId = ResolveCleanupAppId(runningAppId);
        if (cleanupAppId == 0)
        {
            return;
        }

        _directRunningAppIdCleared = SteamShortcutRenamer.TryClearRunningAppId(cleanupAppId);
    }

    private uint GetExpectedSteamAppId(uint shortcutAppId, uint runningAppId)
    {
        CaptureSteamSessionAppId(runningAppId);
        return _steamSessionAppId != 0 ? _steamSessionAppId : shortcutAppId;
    }

    private void CaptureSteamSessionAppId(uint runningAppId)
    {
        if (!_isSteamLaunch || _steamSessionAppId != 0 || runningAppId == 0)
        {
            return;
        }

        if (_steamLaunchActiveGraceDeadlineUtc is { } graceDeadline &&
            DateTime.UtcNow <= graceDeadline &&
            SteamShortcutRenamer.GetSwitchGameShortcuts().All(shortcut => shortcut.AppId != runningAppId))
        {
            _steamSessionAppId = runningAppId;
        }
    }

    public bool IsExiting => _isExiting;

    internal bool IsSteamLaunch => _isSteamLaunch;

    internal void ExitForSteamRelaunch()
    {
        ExitApplication();
    }
}
