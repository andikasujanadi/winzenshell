using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using WinZenShell.Native;
using WinZenShell.Services;
using Forms = System.Windows.Forms;

namespace WinZenShell.Windows;

public partial class TaskbarWebWindow : Window
{
    private readonly ShellStateService _shellState;
    private readonly SystemMetricsService _metricsService;
    private readonly BrightnessService _brightnessService;
    private readonly AudioService _audioService;
    private readonly VirtualDesktopService _virtualDesktopService;
    private readonly AppLauncherService _appLauncherService;
    private readonly Action _openSettingsCallback;
    private readonly DispatcherTimer _metricsTimer;
    private readonly DispatcherTimer _fullscreenTimer;
    private BrightnessFlyoutWindow? _brightnessFlyout;
    private VolumeFlyoutWindow? _volumeFlyout;
    private ControlCenterFlyoutWindow? _controlCenterFlyout;
    private ClockFlyoutWindow? _clockFlyout;
    private AppLauncherFlyoutWindow? _appLauncherFlyout;
    private SystemMonitorFlyoutWindow? _systemMonitorFlyout;
    private WindowSelectorFlyoutWindow? _windowSelectorFlyout;
    private NetworkFlyoutWindow? _networkFlyout;
    private BluetoothFlyoutWindow? _bluetoothFlyout;
    private BatteryFlyoutWindow? _batteryFlyout;
    private PowerFlyoutWindow? _powerFlyout;
    private MediaFlyoutWindow? _mediaFlyout;
    private TrayOverflowFlyoutWindow? _trayOverflowFlyout;
    public DynamicIslandWindow? DynamicIslandOverlayWindow { get; set; }
    public MediaService MediaService => _mediaService;
    private readonly NetworkService _networkService;
    private readonly BluetoothService _bluetoothService;
    private readonly TrayIconService _trayIconService;
    private readonly MediaService _mediaService;
    private readonly WallpaperBackdropService _wallpaperBackdrop = new();
    private readonly RealtimeBlurService _realtimeBlur;
    private FileSystemWatcher? _triggerWatcher;
    private Forms.ContextMenuStrip? _activeNativeMenu;
    private IntPtr _hwnd = IntPtr.Zero;
    private bool _webViewReady;
    private bool _isApplyingWorkArea;
    private bool _isFullscreenActive;
    private string _lastDockEdge = "";
    private string _lastBackdropSig = "";
    private double _taskbarDipLeft;
    private double _taskbarDipTop;
    private double _taskbarDipWidth;
    private double _taskbarDipHeight;

    public IntPtr Handle => _hwnd;

    public TaskbarWebWindow(
        ShellStateService shellState,
        SystemMetricsService metricsService,
        BrightnessService brightnessService,
        AppLauncherService appLauncherService,
        Action openSettingsCallback)
    {
        string logPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinZenShell", "startup.log");
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: InitializeComponent...\n");
        InitializeComponent();
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: InitializeComponent done\n");
        TaskbarWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 28, 28, 28);
        _realtimeBlur = new RealtimeBlurService(Dispatcher);
        Closed += (_, _) => _realtimeBlur.Dispose();
        _shellState = shellState;
        _metricsService = metricsService;
        _brightnessService = brightnessService;
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: AudioService...\n");
        _audioService = new AudioService();
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: VirtualDesktopService...\n");
        _virtualDesktopService = new VirtualDesktopService();
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: NetworkService...\n");
        _networkService = new NetworkService();
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: BluetoothService...\n");
        _bluetoothService = new BluetoothService();
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: TrayIconService...\n");
        _trayIconService = new TrayIconService();
        Closed += (_, _) => _trayIconService.Dispose();
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: MediaService...\n");
        _mediaService = new MediaService();
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: Wire up metrics...\n");
        _metricsService.Audio = _audioService;
        _metricsService.VirtualDesktops = _virtualDesktopService;
        _metricsService.Network = _networkService;
        _metricsService.Bluetooth = _bluetoothService;
        _metricsService.TrayIcons = _trayIconService;
        _metricsService.Media = _mediaService;
        _appLauncherService = appLauncherService;
        _openSettingsCallback = openSettingsCallback;

        _shellState.StateChanged += OnShellStateChanged;
        _shellState.TaskbarVisibilityRequested += OnTaskbarVisibilityRequested;
        _shellState.TaskbarBoundsUpdated += OnTaskbarBoundsUpdated;
        _networkService.NetworkChanged += (_, _) => Dispatcher.Invoke(BroadcastMetrics);
        _bluetoothService.BluetoothChanged += (_, _) => Dispatcher.Invoke(BroadcastMetrics);
        _mediaService.MediaChanged += _ => Dispatcher.Invoke(BroadcastMetrics);
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: InitializeAsync media...\n");
        _ = Task.Run(async () =>
        {
            try
            {
                await _mediaService.InitializeAsync();
            }
            catch (Exception ex)
            {
                System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] Media init ex: {ex}\n");
            }
        });
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: BrightnessChanged...\n");
        _brightnessService.BrightnessChanged += val => Dispatcher.InvokeAsync(() =>
        {
            if (_brightnessFlyout != null && _brightnessFlyout.IsVisible)
            {
                _brightnessFlyout.UpdateBrightness(val);
            }
            BroadcastMetrics();
        });
        _audioService.VolumeChanged += (_, _) => Dispatcher.InvokeAsync(BroadcastMetrics);

        _metricsTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1.2)
        };
        _lastDockEdge = _shellState.Settings.DockEdge;
        _metricsTimer.Tick += (_, _) => BroadcastMetrics();
        _metricsTimer.Start();

        _fullscreenTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _fullscreenTimer.Tick += (_, _) => CheckFullscreenApp();

        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            _metricsTimer.Stop();
            _fullscreenTimer.Stop();
        };
        System.IO.File.AppendAllText(logPath, $"[{DateTime.Now}] TaskbarWebWindow: Constructor finished successfully!\n");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        FlyoutAnimationHelper.TaskbarHwnd = _hwnd;

        // Set WS_EX_TOOLWINDOW | WS_EX_TOPMOST so taskbar does not appear in Alt+Tab
        int exStyle = Win32Api.GetWindowLong(_hwnd, Win32Api.GWL_EXSTYLE);
        exStyle |= Win32Api.WS_EX_TOOLWINDOW | Win32Api.WS_EX_TOPMOST;
        exStyle &= ~Win32Api.WS_EX_APPWINDOW;
        Win32Api.SetWindowLong(_hwnd, Win32Api.GWL_EXSTYLE, exStyle);

        var source = HwndSource.FromHwnd(_hwnd);
        source?.AddHook(WndProc);

        _shellState.SyncTaskbarAndWorkArea();
        ApplyTaskbarBackdrop();

        try
        {
            _triggerWatcher = new FileSystemWatcher(AppDomain.CurrentDomain.BaseDirectory, "cmd_trigger.txt")
            {
                EnableRaisingEvents = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
            };
            _triggerWatcher.Changed += (_, _) => HandleExternalTrigger();
            _triggerWatcher.Created += (_, _) => HandleExternalTrigger();
            HandleExternalTrigger();
        }
        catch { }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var env = await WebViewEnvironmentManager.GetSharedEnvironmentAsync();
            await TaskbarWebView.EnsureCoreWebView2Async(env);
            ApplyTaskbarCornerRegion();
            _realtimeBlur.Invalidate();

            var core = TaskbarWebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = true;

            string webUiDir = ResolveWebUiDirectory();
            core.SetVirtualHostNameToFolderMapping(
                "app.winzenshell.local",
                webUiDir,
                CoreWebView2HostResourceAccessKind.Allow);

            core.SetVirtualHostNameToFolderMapping(
                "widgets.winzenshell.local",
                _shellState.WidgetManager.WidgetsRootPath,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += OnWebMessageReceived;
            core.NavigationCompleted += (_, _) =>
            {
                _webViewReady = true;
                PushStateToWeb(_shellState.BuildPayload());
                BroadcastMetrics();
                _metricsTimer.Start();
                _fullscreenTimer.Start();
                _trayOverflowFlyout ??= new TrayOverflowFlyoutWindow(_trayIconService, _openSettingsCallback, () => Dispatcher.Invoke(BroadcastMetrics));
                DynamicIslandOverlayWindow ??= new DynamicIslandWindow(_shellState, _mediaService);
                DynamicIslandOverlayWindow.TaskbarWindow = this;
            };

            core.Navigate($"https://app.winzenshell.local/taskbar.html?v={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Taskbar WebView2 init error: {ex.Message}");
        }
    }

    private readonly object _triggerLock = new();

    private void HandleExternalTrigger()
    {
        try
        {
            string cmd;
            lock (_triggerLock)
            {
                string triggerPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cmd_trigger.txt");
                if (!File.Exists(triggerPath)) return;
                System.Threading.Thread.Sleep(60);
                if (!File.Exists(triggerPath)) return;
                cmd = File.ReadAllText(triggerPath).Trim();
                try { File.Delete(triggerPath); } catch { }
            }
            if (string.IsNullOrWhiteSpace(cmd)) return;

            if (cmd.StartsWith("dump_debug", StringComparison.OrdinalIgnoreCase))
            {
                Dispatcher.Invoke(() =>
                {
                    string info = $"TaskbarWeb: Vis={Visibility}, Left={Left}, Top={Top}, W={Width}, H={Height}, ActW={ActualWidth}, ActH={ActualHeight}\n" +
                                  $"TaskbarWebView: Vis={TaskbarWebView?.Visibility}, W={TaskbarWebView?.Width}, H={TaskbarWebView?.Height}, ActW={TaskbarWebView?.ActualWidth}, ActH={TaskbarWebView?.ActualHeight}, Hwnd={TaskbarWebView?.Handle}\n";
                    File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "taskbar_debug.txt"), info);
                });
                return;
            }

            if (cmd.StartsWith("test_fullscreen_toggle", StringComparison.OrdinalIgnoreCase))
            {
                Dispatcher.InvokeAsync(async () =>
                {
                    SetFullscreenState(true);
                    await System.Threading.Tasks.Task.Delay(600);
                    SetFullscreenState(false);
                });
                return;
            }

            if (cmd.StartsWith("eval_taskbar_file", StringComparison.OrdinalIgnoreCase))
            {
                var parts = cmd.Split(new[] { ' ' }, 3);
                string outPath = parts[1];
                string script = parts[2];
                Dispatcher.InvokeAsync(async () =>
                {
                    if (TaskbarWebView?.CoreWebView2 != null)
                    {
                        var res = await TaskbarWebView.CoreWebView2.ExecuteScriptAsync(script);
                        File.WriteAllText(outPath, res);
                    }
                });
                return;
            }

            if (cmd.StartsWith("eval_taskbar", StringComparison.OrdinalIgnoreCase))
            {
                string script = cmd.Substring("eval_taskbar".Length).Trim();
                Dispatcher.InvokeAsync(async () =>
                {
                    if (TaskbarWebView?.CoreWebView2 != null)
                    {
                        await TaskbarWebView.CoreWebView2.ExecuteScriptAsync(script);
                    }
                });
                return;
            }

            if (cmd.StartsWith("eval_di", StringComparison.OrdinalIgnoreCase))
            {
                string script = cmd.Substring("eval_di".Length).Trim();
                Dispatcher.InvokeAsync(async () =>
                {
                    if (DynamicIslandOverlayWindow?.DiWebView?.CoreWebView2 != null)
                    {
                        await DynamicIslandOverlayWindow.DiWebView.CoreWebView2.ExecuteScriptAsync(script);
                    }
                });
                return;
            }

            if (cmd.StartsWith("capture_taskbar", StringComparison.OrdinalIgnoreCase))
            {
                var parts = cmd.Split(' ');
                string outPath = parts.Length > 1 ? parts[1] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "taskbar_capture.png");
                Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        if (TaskbarWebView != null && TaskbarWebView.CoreWebView2 != null)
                        {
                            using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None))
                            {
                                await TaskbarWebView.CoreWebView2.CapturePreviewAsync(
                                    Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,
                                    fs);
                                await fs.FlushAsync();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "capture_err.txt"), ex.ToString());
                    }
                });
                return;
            }

            if (cmd.StartsWith("capture_di", StringComparison.OrdinalIgnoreCase))
            {
                var parts = cmd.Split(' ');
                string outPath = parts.Length > 1 ? parts[1] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "di_capture.png");
                Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        var diWin = DynamicIslandOverlayWindow ?? System.Windows.Application.Current.Windows.OfType<DynamicIslandWindow>().FirstOrDefault();
                        if (diWin?.DiWebView?.CoreWebView2 != null)
                        {
                            using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                            await diWin.DiWebView.CoreWebView2.CapturePreviewAsync(
                                Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,
                                fs);
                            await fs.FlushAsync();
                        }
                        else
                        {
                            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "capture_err.txt"), $"DynamicIslandOverlayWindow={DynamicIslandOverlayWindow != null}, CoreWebView2={DynamicIslandOverlayWindow?.DiWebView?.CoreWebView2 != null}");
                        }
                    }
                    catch (Exception ex)
                    {
                        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "capture_err.txt"), ex.ToString());
                    }
                });
                return;
            }

            if (cmd.StartsWith("capture_cc", StringComparison.OrdinalIgnoreCase))
            {
                var parts = cmd.Split(' ');
                string outPath = parts.Length > 1 ? parts[1] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cc_capture.png");
                Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        var mon = WorkAreaAppBarService.GetPrimaryMonitorInfo().rcMonitor;
                        var ccFlyout = EnsureControlCenterFlyout();
                        ccFlyout.ShowAt(mon.Right - 380, 34, Top, Height, _shellState.Settings.DockEdge);
                        await System.Threading.Tasks.Task.Delay(600);
                        if (parts.Length > 2 && string.Equals(parts[2], "edit", StringComparison.OrdinalIgnoreCase) && _controlCenterFlyout?.CcWebView?.CoreWebView2 != null)
                        {
                            await _controlCenterFlyout.CcWebView.CoreWebView2.ExecuteScriptAsync("document.getElementById('btnEditControls')?.click();");
                            await System.Threading.Tasks.Task.Delay(500);
                        }
                        if (_controlCenterFlyout?.CcWebView?.CoreWebView2 != null)
                        {
                            using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                            await _controlCenterFlyout.CcWebView.CoreWebView2.CapturePreviewAsync(
                                Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,
                                fs);
                            await fs.FlushAsync();
                        }
                    }
                    catch (Exception ex)
                    {
                        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "capture_err.txt"), ex.ToString());
                    }
                });
                return;
            }

            if (cmd.StartsWith("capture_settings", StringComparison.OrdinalIgnoreCase))
            {
                var parts = cmd.Split(' ');
                string outPath = parts.Length > 1 ? parts[1] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings_capture.png");
                string targetTab = parts.Length > 2 ? parts[2] : "tab-shell";
                Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        var settingsWin = System.Windows.Application.Current.Windows.OfType<SettingsWebWindow>().FirstOrDefault();
                        if (settingsWin != null && settingsWin.SettingsWebView?.CoreWebView2 != null)
                        {
                            if (!string.IsNullOrWhiteSpace(targetTab))
                            {
                                await settingsWin.SettingsWebView.CoreWebView2.ExecuteScriptAsync($"window.switchTab && window.switchTab('{targetTab}');");
                                await System.Threading.Tasks.Task.Delay(400);
                            }
                            if (parts.Length > 3)
                            {
                                string script = string.Join(" ", System.Linq.Enumerable.Skip(parts, 3));
                                await settingsWin.SettingsWebView.CoreWebView2.ExecuteScriptAsync(script);
                                await System.Threading.Tasks.Task.Delay(300);
                            }
                            using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                            await settingsWin.SettingsWebView.CoreWebView2.CapturePreviewAsync(
                                Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,
                                fs);
                            await fs.FlushAsync();
                        }
                        else
                        {
                            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "capture_err.txt"), $"settingsWin={settingsWin != null}, CoreWebView2={settingsWin?.SettingsWebView?.CoreWebView2 != null}");
                        }
                    }
                    catch (Exception ex)
                    {
                        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "capture_err.txt"), ex.ToString());
                    }
                });
                return;
            }

            Dispatcher.Invoke(() =>
            {
                try
                {
                    var mon = WorkAreaAppBarService.GetPrimaryMonitorInfo().rcMonitor;

                    if (cmd.StartsWith("open_cc", StringComparison.OrdinalIgnoreCase))
                    {
                        var ccFlyout = EnsureControlCenterFlyout();
                        ccFlyout.ShowAt(mon.Right - 380, 34, Top, Height, _shellState.Settings.DockEdge);
                        if (cmd.Contains("edit", StringComparison.OrdinalIgnoreCase))
                        {
                            _ = System.Threading.Tasks.Task.Delay(500).ContinueWith(_ => Dispatcher.Invoke(async () =>
                            {
                                if (_controlCenterFlyout?.CcWebView?.CoreWebView2 != null)
                                {
                                    await _controlCenterFlyout.CcWebView.CoreWebView2.ExecuteScriptAsync("document.getElementById('btnEditControls')?.click();");
                                }
                            }));
                        }
                    }
                    else if (cmd.StartsWith("close_cc", StringComparison.OrdinalIgnoreCase))
                    {
                        _controlCenterFlyout?.Hide();
                    }
                    else if (cmd.StartsWith("open_brightness", StringComparison.OrdinalIgnoreCase))
                    {
                        _brightnessFlyout ??= new BrightnessFlyoutWindow(_brightnessService);
                        _brightnessFlyout.ShowAt(mon.Right - 420, 34, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                    else if (cmd.StartsWith("open_volume", StringComparison.OrdinalIgnoreCase))
                    {
                        _volumeFlyout ??= new VolumeFlyoutWindow(_audioService);
                        _volumeFlyout.ShowAt(mon.Right - 420, 34, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                    else if (cmd.StartsWith("open_clock", StringComparison.OrdinalIgnoreCase))
                    {
                        _clockFlyout ??= new ClockFlyoutWindow();
                        _clockFlyout.ShowAt(mon.Right - 320, 34, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                    else if (cmd.StartsWith("open_sys_monitor", StringComparison.OrdinalIgnoreCase))
                    {
                        _systemMonitorFlyout ??= new SystemMonitorFlyoutWindow(_metricsService, _shellState);
                        _systemMonitorFlyout.ShowAt(mon.Right - 460, 34, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                    else if (cmd.StartsWith("open_battery", StringComparison.OrdinalIgnoreCase))
                    {
                        _batteryFlyout ??= new BatteryFlyoutWindow();
                        _batteryFlyout.ShowAt(mon.Right - 220, 48, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                    else if (cmd.StartsWith("open_tray", StringComparison.OrdinalIgnoreCase))
                    {
                        _trayOverflowFlyout ??= new TrayOverflowFlyoutWindow(_trayIconService, _openSettingsCallback, () => Dispatcher.Invoke(BroadcastMetrics));
                        _trayOverflowFlyout.ShowAt(mon.Right - 480, 24, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                    else if (cmd.StartsWith("open_launcher", StringComparison.OrdinalIgnoreCase))
                    {
                        _appLauncherFlyout ??= new AppLauncherFlyoutWindow(_appLauncherService, _openSettingsCallback, _shellState);
                        string reg = "left";
                        if (cmd.Contains("center", StringComparison.OrdinalIgnoreCase)) reg = "center";
                        else if (cmd.Contains("right", StringComparison.OrdinalIgnoreCase)) reg = "right";
                        else if (cmd.Contains("left", StringComparison.OrdinalIgnoreCase)) reg = "left";
                        else if (_shellState.Settings.WidgetOverrides.TryGetValue("community.zen-start-button", out var ov) && !string.IsNullOrWhiteSpace(ov.Slot))
                            reg = ov.Slot;

                        _appLauncherFlyout.ShowAt(mon.Left + 40, 34, Top, Height, _shellState.Settings.DockEdge, reg);
                    }
                    else if (cmd.StartsWith("open_settings", StringComparison.OrdinalIgnoreCase))
                    {
                        _openSettingsCallback.Invoke();
                    }
                    else if (cmd.StartsWith("set_theme", StringComparison.OrdinalIgnoreCase))
                    {
                        string targetTheme = cmd.Contains("light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
                        _shellState.UpdateTheme(targetTheme);
                    }
                    else if (cmd.StartsWith("close_all", StringComparison.OrdinalIgnoreCase))
                    {
                        CloseAllFlyouts();
                    }
                    else if (cmd.StartsWith("open_window_selector", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = cmd.Split(' ');
                        string outPath = parts.Length > 1 ? parts[1] : "";
                        bool showThumbMode = !cmd.Contains("list_mode", StringComparison.OrdinalIgnoreCase);
                        var snap = _metricsService.GetSnapshot(_hwnd, IntPtr.Zero);
                        var multiGroup = System.Linq.Enumerable.FirstOrDefault(
                            System.Linq.Enumerable.GroupBy(snap.Windows, w => (w.AppId ?? w.ProcessName).ToLowerInvariant()),
                            g => System.Linq.Enumerable.Count(g) > 1);
                        var targetWins = multiGroup != null
                            ? System.Linq.Enumerable.ToList(multiGroup)
                            : System.Linq.Enumerable.Take(snap.Windows, 2).ToList();
                        if (targetWins.Count > 0)
                        {
                            var first = targetWins[0];
                            var entries = System.Linq.Enumerable.Select(targetWins, w => new SelectorWindowEntry
                            {
                                Hwnd = w.Hwnd,
                                Title = w.Title,
                                IsActive = w.IsActive,
                                IsMinimized = w.IsMinimized
                            }).ToList();

                            _windowSelectorFlyout ??= new WindowSelectorFlyoutWindow(_metricsService, BroadcastMetrics);
                            _windowSelectorFlyout.ShowAt(
                                first.AppId,
                                first.ProcessName,
                                first.IconDataUrl,
                                entries,
                                mon.Left + (mon.Width / 2.0) - 20,
                                38,
                                Top,
                                Height,
                                _shellState.Settings.DockEdge,
                                _shellState.Settings.Theme,
                                showThumbMode,
                                false,
                                _shellState.Settings.AccentColor);

                            if (!string.IsNullOrWhiteSpace(outPath))
                            {
                                _windowSelectorFlyout.CaptureToFile(outPath);
                            }
                        }
                    }
                    else if (cmd.StartsWith("toggle_volume", StringComparison.OrdinalIgnoreCase))
                    {
                        _volumeFlyout ??= new VolumeFlyoutWindow(_audioService);
                        bool wasJustOpen = _volumeFlyout.IsVisible ||
                            (DateTime.UtcNow - _volumeFlyout.LastDeactivatedTime).TotalMilliseconds < 350;
                        CloseAllFlyouts();
                        if (!wasJustOpen)
                        {
                            _volumeFlyout.ShowAt(mon.Right - 420, 34, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    }
                    else if (cmd.StartsWith("toggle_brightness", StringComparison.OrdinalIgnoreCase))
                    {
                        _brightnessFlyout ??= new BrightnessFlyoutWindow(_brightnessService);
                        bool wasJustOpen = _brightnessFlyout.IsVisible ||
                            (DateTime.UtcNow - _brightnessFlyout.LastDeactivatedTime).TotalMilliseconds < 350;
                        CloseAllFlyouts();
                        if (!wasJustOpen)
                        {
                            _brightnessFlyout.ShowAt(mon.Right - 420, 34, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    }
                    else if (cmd.StartsWith("open_network", StringComparison.OrdinalIgnoreCase))
                    {
                        _networkFlyout ??= new NetworkFlyoutWindow(_networkService);
                        _networkFlyout.ShowAt(mon.Right - 420, 34, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                    else if (cmd.StartsWith("toggle_network", StringComparison.OrdinalIgnoreCase))
                    {
                        _networkFlyout ??= new NetworkFlyoutWindow(_networkService);
                        bool wasJustOpen = _networkFlyout.IsVisible ||
                            (DateTime.UtcNow - _networkFlyout.LastDeactivatedTime).TotalMilliseconds < 350;
                        CloseAllFlyouts();
                        if (!wasJustOpen)
                        {
                            _networkFlyout.ShowAt(mon.Right - 420, 34, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    }
                    else if (cmd.StartsWith("status_flyout", StringComparison.OrdinalIgnoreCase))
                    {
                        string status = $"Volume={_volumeFlyout?.IsVisible == true};Brightness={_brightnessFlyout?.IsVisible == true};Clock={_clockFlyout?.IsVisible == true};Telemetry={_systemMonitorFlyout?.IsVisible == true};CC={_controlCenterFlyout?.IsVisible == true};Launcher={_appLauncherFlyout?.IsVisible == true};Network={_networkFlyout?.IsVisible == true};Battery={_batteryFlyout?.IsVisible == true};Tray={_trayOverflowFlyout?.IsVisible == true}";
                        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "flyout_status.txt"), status);
                    }
                    else if (cmd.StartsWith("volume_click_0", StringComparison.OrdinalIgnoreCase))
                    {
                        if (_volumeFlyout != null && _volumeFlyout.VolumeSlider != null)
                        {
                            _volumeFlyout.UpdateSliderValueFromMouse(_volumeFlyout.VolumeSlider, new System.Windows.Point(0, 10));
                        }
                    }
                    else if (cmd.StartsWith("brightness_click_0", StringComparison.OrdinalIgnoreCase))
                    {
                        if (_brightnessFlyout != null && _brightnessFlyout.BrightnessSlider != null)
                        {
                            _brightnessFlyout.UpdateSliderValueFromMouse(_brightnessFlyout.BrightnessSlider, new System.Windows.Point(0, 10));
                        }
                    }
                    else if (cmd.StartsWith("set_brightness_val", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = cmd.Split(' ');
                        if (parts.Length > 1 && int.TryParse(parts[1], out int val))
                        {
                            _brightnessService.SetBrightness(val);
                            if (_brightnessFlyout != null && _brightnessFlyout.IsVisible)
                            {
                                _brightnessFlyout.UpdateBrightness(val);
                            }
                            BroadcastMetrics();
                        }
                    }
                    else if (cmd.StartsWith("trigger_menu", StringComparison.OrdinalIgnoreCase))
                    {
                        var sampleDoc = JsonDocument.Parse("{\"appId\":\"firefox\",\"processName\":\"Firefox\",\"title\":\"Mozilla Firefox\",\"windows\":[{\"hwnd\":12345,\"title\":\"Mozilla Firefox\",\"isActive\":true,\"isMinimized\":false}]}");
                        ShowNativeWindowContextMenu(sampleDoc.RootElement);
                    }
                    else if (cmd.StartsWith("reload_settings", StringComparison.OrdinalIgnoreCase))
                    {
                        _shellState.LoadSettings();
                        _shellState.SyncTaskbarAndWorkArea();
                        _shellState.BroadcastState();
                        BroadcastMetrics();
                    }
                    else if (cmd.StartsWith("test_battery", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = cmd.Split(' ');
                        string bStyle = parts.Length > 1 ? parts[1] : "win11";
                        string bMode = parts.Length > 2 ? parts[2] : "outside-right";
                        _shellState.UpdateWidgetState(
                            "community.zen-battery",
                            true,
                            "right",
                            80,
                            true,
                            true,
                            5,
                            false,
                            null,
                            null,
                            false,
                            "widget",
                            "1:1",
                            true,
                            bStyle,
                            bMode);
                        BroadcastMetrics();
                    }
                    else if (cmd.StartsWith("capture_screen_bar", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = cmd.Split(' ');
                        string outPath = parts.Length > 1 ? parts[1] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "screen_bar_capture.png");
                        if (Win32Api.GetWindowRect(_hwnd, out var wr))
                        {
                            int cx = Math.Max(0, wr.Left - 4);
                            int cy = Math.Max(0, wr.Top - 4);
                            int cw = wr.Width + 8;
                            int ch = wr.Height + 8;
                            using var bmp = new Bitmap(cw, ch, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                            using (var g = Graphics.FromImage(bmp))
                            {
                                IntPtr destHdc = g.GetHdc();
                                IntPtr screenHdc = Win32Api.GetDC(IntPtr.Zero);
                                Win32Api.BitBlt(destHdc, 0, 0, cw, ch, screenHdc, cx, cy, Win32Api.SRCCOPY);
                                Win32Api.ReleaseDC(IntPtr.Zero, screenHdc);
                                g.ReleaseHdc(destHdc);
                            }
                            bmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    else if (cmd.StartsWith("capture_screen_corner", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = cmd.Split(' ');
                        string outPath = parts.Length > 1 ? parts[1] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "corner_capture.png");
                        if (Win32Api.GetWindowRect(_hwnd, out var wr))
                        {
                            int cx = Math.Max(0, wr.Left - 8);
                            int cy = Math.Max(0, wr.Top - 8);
                            int cw = Math.Min(360, wr.Width + 16);
                            int ch = wr.Height + 16;
                            using var bmp = new Bitmap(cw, ch, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                            using (var g = Graphics.FromImage(bmp))
                            {
                                IntPtr destHdc = g.GetHdc();
                                IntPtr screenHdc = Win32Api.GetDC(IntPtr.Zero);
                                Win32Api.BitBlt(destHdc, 0, 0, cw, ch, screenHdc, cx, cy, Win32Api.SRCCOPY);
                                Win32Api.ReleaseDC(IntPtr.Zero, screenHdc);
                                g.ReleaseHdc(destHdc);
                            }
                            bmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    else if (cmd.StartsWith("capture_menu", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = cmd.Split(' ');
                        string outPath = parts.Length > 1 ? parts[1] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "menu_capture.png");
                        if (_activeNativeMenu != null)
                        {
                            using var bmp = new Bitmap(_activeNativeMenu.Width, _activeNativeMenu.Height);
                            _activeNativeMenu.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                            bmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    else if (cmd.StartsWith("capture_screen_full", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = cmd.Split(' ');
                        string outPath = parts.Length > 1 ? parts[1] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "screen_capture.png");
                        int w = mon.Width;
                        int h = mon.Height;
                        using var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                        using (var g = Graphics.FromImage(bmp))
                        {
                            IntPtr destHdc = g.GetHdc();
                            IntPtr screenHdc = Win32Api.GetDC(IntPtr.Zero);
                            Win32Api.BitBlt(destHdc, 0, 0, w, h, screenHdc, mon.Left, mon.Top, Win32Api.SRCCOPY);
                            Win32Api.ReleaseDC(IntPtr.Zero, screenHdc);
                            g.ReleaseHdc(destHdc);
                        }
                        bmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                catch (Exception ex)
                {
                    try
                    {
                        File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "trigger_error.txt"), $"[{DateTime.Now}] Dispatcher {ex}\n");
                    }
                    catch { }
                }
            });
        }
        catch (Exception ex)
        {
            try
            {
                File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "trigger_error.txt"), $"[{DateTime.Now}] {ex}\n");
            }
            catch { }
        }
    }

    public static string ResolveWebUiDirectory()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var dir = new DirectoryInfo(baseDir);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "WinZenShell", "WebUI");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        return Path.Combine(baseDir, "WebUI");
    }

    private void OnTaskbarBoundsUpdated(Win32Api.RECT rect)
    {
        Dispatcher.Invoke(() =>
        {
            string currentEdge = _shellState.Settings.DockEdge ?? "Bottom";
            bool flippedEdge = !string.IsNullOrWhiteSpace(_lastDockEdge) &&
                               !string.Equals(_lastDockEdge, currentEdge, StringComparison.OrdinalIgnoreCase);
            _lastDockEdge = currentEdge;

            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
            double targetLeft = rect.Left / dpiX;
            double targetTop = rect.Top / dpiY;
            double targetWidth = rect.Width / dpiX;
            double targetHeight = rect.Height / dpiY;

            _taskbarDipLeft = targetLeft;
            _taskbarDipTop = targetTop;
            _taskbarDipWidth = targetWidth;
            _taskbarDipHeight = targetHeight;

            if (flippedEdge)
            {
                BeginAnimation(Window.TopProperty, null);
                DynamicIslandOverlayWindow?.ResetOverlayImmediate();
            }

            bool changed = Math.Abs(Left - targetLeft) > 0.5 ||
                           Math.Abs(Top - targetTop) > 0.5 ||
                           Math.Abs(Width - targetWidth) > 0.5 ||
                           Math.Abs(Height - targetHeight) > 0.5;
            if (!changed && !flippedEdge) return;

            BeginAnimation(Window.TopProperty, null);
            Left = targetLeft;
            Top = targetTop;
            Width = targetWidth;
            Height = targetHeight;
            TaskbarWebView.Width = double.NaN;
            TaskbarWebView.Height = double.NaN;
            if (_hwnd != IntPtr.Zero)
            {
                Win32Api.SetWindowPos(
                    _hwnd,
                    Win32Api.HWND_TOPMOST,
                    rect.Left,
                    rect.Top,
                    rect.Width,
                    rect.Height,
                    Win32Api.SWP_NOACTIVATE);
            }
            ApplyTaskbarCornerRegion();
            _realtimeBlur.Invalidate();

            if (flippedEdge && IsVisible && !_isFullscreenActive)
            {
                bool isTopNow = string.Equals(currentEdge, "Top", StringComparison.OrdinalIgnoreCase);
                FlyoutAnimationHelper.AnimateTaskbarFlip(this, targetTop, isTopNow);
            }
        });
    }

    private void ApplyTaskbarCornerRegion()
    {
        int margin = _shellState.Settings.FloatingMarginPx;
        int radius = _shellState.Settings.TaskbarCornerRadiusPx;
        bool isLight = string.Equals(_shellState.Settings.Theme, "light", StringComparison.OrdinalIgnoreCase);
        int opacity = Math.Clamp(_shellState.Settings.BackgroundOpacity, 0, 100);
        FlyoutAnimationHelper.IsLightTheme = isLight;
        FlyoutAnimationHelper.FlyoutBackgroundOpacity = Math.Clamp(_shellState.Settings.FlyoutBackgroundOpacity, 0, 100);
        FlyoutAnimationHelper.FlyoutBackgroundBlurStrength = Math.Clamp(_shellState.Settings.FlyoutBackgroundBlurStrength, 0, 100);
        FlyoutAnimationHelper.BlurEngine = _shellState.Settings.BlurEngine ?? "wallpaper";
        bool isOpaque = opacity >= 100;
        bool isFloatingRounded = margin > 0 && radius > 0;

        if (_hwnd == IntPtr.Zero || _isFullscreenActive) return;

        int darkAttr = isLight ? 0 : 1;
        Win32Api.DwmSetWindowAttribute(_hwnd, Win32Api.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkAttr, sizeof(int));

        // Always disable DWM non-client rendering and DWM border so Windows 11 DWM never adds a drop shadow
        int ncrp = 1; // DWMNCRP_DISABLED
        Win32Api.DwmSetWindowAttribute(_hwnd, 2, ref ncrp, sizeof(int)); // DWMWA_NCRENDERING_POLICY = 2

        // Always keep DWMWCP_DONOTROUND so WebView2's anti-aliased CSS border-radius owns the exact corner radius.
        int cornerPref = 1; // DWMWCP_DONOTROUND
        Win32Api.DwmSetWindowAttribute(_hwnd, Win32Api.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

        int borderColor = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
        Win32Api.DwmSetWindowAttribute(_hwnd, 34, ref borderColor, sizeof(int));

        // Never apply 1-bit GDI SetWindowRgn clipping (which causes stair-stepped non-antialiased corners
        // and conflicts with DWM glass/acrylic transparency). Anti-aliased rounding is rendered via CSS border-radius.
        Win32Api.SetWindowRgn(_hwnd, IntPtr.Zero, true);
        if (TaskbarWebView.Handle != IntPtr.Zero)
        {
            Win32Api.SetWindowRgn(TaskbarWebView.Handle, IntPtr.Zero, true);
        }

        ApplyTaskbarBackdrop();
    }

    private void OnTaskbarVisibilityRequested(bool visible)
    {
        Dispatcher.Invoke(() =>
        {
            if (visible)
            {
                Show();
                if (_hwnd != IntPtr.Zero)
                {
                    Win32Api.SetWindowPos(_hwnd, Win32Api.HWND_TOPMOST, 0, 0, 0, 0,
                        Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_NOACTIVATE | Win32Api.SWP_SHOWWINDOW);
                }
                _shellState.SyncTaskbarAndWorkArea();
            }
            else
            {
                CloseAllFlyouts();
                Hide();
            }
        });
    }

    private void ApplyTaskbarBackdrop(bool force = false)
    {
        if (_hwnd == IntPtr.Zero) return;

        bool isLight = string.Equals(_shellState.Settings.Theme, "light", StringComparison.OrdinalIgnoreCase);
        int opacity = Math.Clamp(_shellState.Settings.BackgroundOpacity, 0, 100);
        FlyoutAnimationHelper.IsLightTheme = isLight;
        FlyoutAnimationHelper.FlyoutBackgroundOpacity = Math.Clamp(_shellState.Settings.FlyoutBackgroundOpacity, 0, 100);
        FlyoutAnimationHelper.FlyoutBackgroundBlurStrength = Math.Clamp(_shellState.Settings.FlyoutBackgroundBlurStrength, 0, 100);
        FlyoutAnimationHelper.BlurEngine = _shellState.Settings.BlurEngine ?? "wallpaper";
        bool isOpaque = opacity >= 100;
        bool isFloatingRounded = _shellState.Settings.FloatingMarginPx > 0 && _shellState.Settings.TaskbarCornerRadiusPx > 0;
        bool isSeparated = string.Equals(_shellState.Settings.TaskbarStyle, "separated", StringComparison.OrdinalIgnoreCase);
        bool glassNeeded = !isOpaque || isFloatingRounded || isSeparated;

        string sig = $"{isLight}|{glassNeeded}";
        if (!force && sig == _lastBackdropSig) return;
        _lastBackdropSig = sig;

        try
        {
            var source = HwndSource.FromHwnd(_hwnd);
            if (!glassNeeded)
            {
                var wpfBg = isLight
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3))
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1C, 0x1C, 0x1C));
                Background = wpfBg;
                OuterBorder.Background = wpfBg;
                if (TaskbarWebView != null)
                {
                    TaskbarWebView.DefaultBackgroundColor = isLight
                        ? Color.FromArgb(255, 0xF3, 0xF3, 0xF3)
                        : Color.FromArgb(255, 0x1C, 0x1C, 0x1C);
                }
                if (source?.CompositionTarget != null)
                {
                    source.CompositionTarget.BackgroundColor = isLight
                        ? System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3)
                        : System.Windows.Media.Color.FromRgb(0x1C, 0x1C, 0x1C);
                }

                var zeroMargins = new Win32Api.MARGINS { cxLeftWidth = 0, cxRightWidth = 0, cyTopHeight = 0, cyBottomHeight = 0 };
                Win32Api.DwmExtendFrameIntoClientArea(_hwnd, ref zeroMargins);
            }
            else
            {
                Background = System.Windows.Media.Brushes.Transparent;
                OuterBorder.Background = System.Windows.Media.Brushes.Transparent;
                if (TaskbarWebView != null)
                {
                    TaskbarWebView.DefaultBackgroundColor = Color.Transparent;
                }
                if (source?.CompositionTarget != null)
                {
                    source.CompositionTarget.BackgroundColor = System.Windows.Media.Colors.Transparent;
                }

                var glassMargins = new Win32Api.MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
                Win32Api.DwmExtendFrameIntoClientArea(_hwnd, ref glassMargins);
            }
        }
        catch { }
    }

    private void SetAccentPolicy(Win32Api.AccentState state, uint flags, uint gradientColor)
    {
        if (_hwnd == IntPtr.Zero) return;
        var accent = new Win32Api.AccentPolicy
        {
            AccentState = state,
            AccentFlags = flags,
            GradientColor = gradientColor,
            AnimationId = 0
        };
        int size = Marshal.SizeOf(accent);
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new Win32Api.WindowCompositionAttributeData
            {
                Attribute = Win32Api.WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size
            };
            Win32Api.SetWindowCompositionAttribute(_hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private void OnShellStateChanged(ShellFullStatePayload payload)
    {
        Dispatcher.Invoke(() =>
        {
            ApplyTaskbarCornerRegion();
            _realtimeBlur.Invalidate();
            ApplyTaskbarBackdrop();
            string theme = payload.Settings.Theme;
            string accent = payload.Settings.AccentColor;
            if (_brightnessFlyout != null)
            {
                _brightnessFlyout.ApplyTheme(theme);
                _brightnessFlyout.ApplyAccentColor(accent);
            }
            if (_volumeFlyout != null)
            {
                _volumeFlyout.ApplyTheme(theme);
                _volumeFlyout.ApplyAccentColor(accent);
            }
            if (_clockFlyout != null)
            {
                _clockFlyout.ApplyAccentColor(accent);
                _clockFlyout.ApplyTheme(theme);
            }
            if (_systemMonitorFlyout != null)
            {
                _systemMonitorFlyout.ApplyAccentColor(accent);
                _systemMonitorFlyout.ApplyTheme(theme);
            }
            if (_batteryFlyout != null)
            {
                _batteryFlyout.ApplyAccentColor(accent);
                _batteryFlyout.ApplyTheme(theme);
            }
            if (_powerFlyout != null)
            {
                _powerFlyout.ApplyAccentColor(accent);
                _powerFlyout.ApplyTheme(theme);
            }
            if (_trayOverflowFlyout != null)
            {
                _trayOverflowFlyout.ApplyAccentColor(accent);
                _trayOverflowFlyout.ApplyTheme(theme);
            }
            PushStateToWeb(payload);
            BroadcastMetrics();
        });
    }

    private void PushStateToWeb(ShellFullStatePayload payload)
    {
        if (!_webViewReady || TaskbarWebView.CoreWebView2 == null) return;

        bool isBlurEnabled = _hwnd != IntPtr.Zero &&
                             payload.Settings.BackgroundOpacity < 100 &&
                             payload.Settings.BackgroundBlurStrength > 0;
        bool useRealtime = isBlurEnabled &&
                           string.Equals(payload.Settings.BlurEngine, "realtime", StringComparison.OrdinalIgnoreCase);

        _realtimeBlur.UpdateConfig(_hwnd, TaskbarWebView.CoreWebView2, useRealtime, payload.Settings.BackgroundBlurStrength);

        if (isBlurEnabled && !useRealtime && Win32Api.GetWindowRect(_hwnd, out var rect))
        {
            var primaryBounds = Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            payload.BackdropImageUrl = _wallpaperBackdrop.GetBlurredTaskbarStripDataUrl(
                rect.Left,
                rect.Top,
                rect.Width,
                rect.Height,
                primaryBounds.Width,
                primaryBounds.Height,
                payload.Settings.BackgroundBlurStrength);
        }
        else
        {
            payload.BackdropImageUrl = "";
        }

        string json = JsonSerializer.Serialize(new
        {
            type = "state_update",
            payload
        }, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        TaskbarWebView.CoreWebView2.PostWebMessageAsJson(json);
        if (DynamicIslandOverlayWindow?.DiWebView?.CoreWebView2 != null &&
            (DynamicIslandOverlayWindow.IsVisible || (_shellState.Settings.DynamicIsland.Enabled && _shellState.Settings.DynamicIsland.PinLyrics)))
        {
            DynamicIslandOverlayWindow.DiWebView.CoreWebView2.PostWebMessageAsJson(json);
        }
    }

    private void BroadcastMetrics()
    {
        if (!_webViewReady || TaskbarWebView.CoreWebView2 == null || !IsVisible) return;

        var snapshot = _metricsService.GetSnapshot(_hwnd, IntPtr.Zero);
        snapshot.PinnedApps = _shellState.Settings.PinnedApps ?? new();
        string json = JsonSerializer.Serialize(new
        {
            type = "metrics_update",
            payload = snapshot
        }, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        TaskbarWebView.CoreWebView2.PostWebMessageAsJson(json);
        if (DynamicIslandOverlayWindow?.DiWebView?.CoreWebView2 != null &&
            (DynamicIslandOverlayWindow.IsVisible || (_shellState.Settings.DynamicIsland.Enabled && _shellState.Settings.DynamicIsland.PinLyrics)))
        {
            DynamicIslandOverlayWindow.DiWebView.CoreWebView2.PostWebMessageAsJson(json);
        }
        if (_controlCenterFlyout != null && _controlCenterFlyout.IsVisible)
        {
            _controlCenterFlyout.BroadcastMetrics();
        }
        if (_systemMonitorFlyout != null && _systemMonitorFlyout.IsVisible)
        {
            _systemMonitorFlyout.UpdateTelemetry(snapshot);
        }
        if (_volumeFlyout != null && _volumeFlyout.IsVisible)
        {
            _volumeFlyout.UpdateVolume(snapshot.VolumePercent, snapshot.IsMuted);
        }
        if (_brightnessFlyout != null && _brightnessFlyout.IsVisible)
        {
            _brightnessFlyout.UpdateBrightness(snapshot.BrightnessPercent);
        }
        if (_batteryFlyout != null && _batteryFlyout.IsVisible)
        {
            _batteryFlyout.UpdateStatus();
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string action = root.TryGetProperty("action", out var actProp) ? actProp.GetString() ?? "" : "";

            switch (action)
            {
                case "request_state":
                    _realtimeBlur.ResetSharedBufferPosting();
                    PushStateToWeb(_shellState.BuildPayload());
                    BroadcastMetrics();
                    break;

                case "open_settings":
                    _openSettingsCallback.Invoke();
                    break;

                case "media_play":
                    _ = _mediaService.TryPlayAsync();
                    break;

                case "media_pause":
                    _ = _mediaService.TryPauseAsync();
                    break;

                case "media_play_pause":
                    _ = _mediaService.TryTogglePlayPauseAsync();
                    break;

                case "media_next":
                    _ = _mediaService.TrySkipNextAsync();
                    break;

                case "media_previous":
                    _ = _mediaService.TrySkipPreviousAsync();
                    break;

                case "media_seek":
                    if (root.TryGetProperty("position", out var posProp) && posProp.TryGetDouble(out double posVal))
                    {
                        _ = _mediaService.TryChangePlaybackPositionAsync(posVal);
                    }
                    break;

                case "open_start_menu":
                    _metricsService.TriggerWindowsStartMenu();
                    break;

                case "open_uri":
                    if (root.TryGetProperty("uri", out var uriProp))
                    {
                        string uriStr = uriProp.GetString() ?? "";
                        if (!string.IsNullOrWhiteSpace(uriStr))
                        {
                            try
                            {
                                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uriStr) { UseShellExecute = true });
                            }
                            catch { }
                        }
                    }
                    break;

                case "activate_window":
                    if (root.TryGetProperty("hwnd", out var hwndProp) && hwndProp.TryGetInt64(out long hwndVal))
                    {
                        bool? wasActive = root.TryGetProperty("wasActive", out var waProp) &&
                                          (waProp.ValueKind == JsonValueKind.True || waProp.ValueKind == JsonValueKind.False)
                            ? waProp.GetBoolean()
                            : null;
                        Dispatcher.Invoke(() => CloseAllFlyouts());
                        _metricsService.ActivateOrToggleWindow(hwndVal, wasActive);
                        System.Threading.Tasks.Task.Delay(60).ContinueWith(_ => Dispatcher.Invoke(BroadcastMetrics));
                    }
                    break;

                case "hover_window_selector":
                case "toggle_window_selector":
                    bool isHoverReq = string.Equals(action, "hover_window_selector", StringComparison.OrdinalIgnoreCase);
                    string wsAppId = root.TryGetProperty("appId", out var wsAidProp) ? wsAidProp.GetString() ?? "" : "";
                    string wsProc = root.TryGetProperty("processName", out var wsProcProp) ? wsProcProp.GetString() ?? "App" : "App";
                    string wsIcon = root.TryGetProperty("iconDataUrl", out var wsIcoProp) ? wsIcoProp.GetString() ?? "" : "";
                    double wsX = root.TryGetProperty("x", out var wsXProp) && wsXProp.TryGetDouble(out double wsXd) ? wsXd : 0;
                    double wsW = root.TryGetProperty("width", out var wsWProp) && wsWProp.TryGetDouble(out double wsWd) ? wsWd : 38;
                    bool wsShowThumbs = !root.TryGetProperty("showThumbnails", out var wsStProp) ||
                                        wsStProp.ValueKind != JsonValueKind.False;
                    var wsList = new List<SelectorWindowEntry>();
                    if (root.TryGetProperty("windows", out var wsWins) && wsWins.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in wsWins.EnumerateArray())
                        {
                            wsList.Add(new SelectorWindowEntry
                            {
                                Hwnd = item.TryGetProperty("hwnd", out var hP) && hP.TryGetInt64(out long hv) ? hv : 0,
                                Title = item.TryGetProperty("title", out var tP) ? tP.GetString() ?? "" : "",
                                IsActive = item.TryGetProperty("isActive", out var aP) && aP.GetBoolean(),
                                IsMinimized = item.TryGetProperty("isMinimized", out var mP) && mP.GetBoolean()
                            });
                        }
                    }

                    Dispatcher.Invoke(() =>
                    {
                        _windowSelectorFlyout ??= new WindowSelectorFlyoutWindow(_metricsService, BroadcastMetrics);
                        bool sameApp = string.Equals(_windowSelectorFlyout.CurrentAppId, wsAppId, StringComparison.OrdinalIgnoreCase);

                        if (!isHoverReq)
                        {
                            bool wasAlreadyPinned = sameApp && _windowSelectorFlyout.IsVisible && _windowSelectorFlyout.IsPinnedByClick;
                            CloseAllFlyouts();
                            if (wasAlreadyPinned || wsList.Count == 0)
                            {
                                return;
                            }
                        }
                        else
                        {
                            CloseAllFlyouts(_windowSelectorFlyout);
                            if (wsList.Count == 0)
                            {
                                _windowSelectorFlyout.HideSelector();
                                return;
                            }
                        }

                        _windowSelectorFlyout.ShowAt(
                            wsAppId,
                            wsProc,
                            wsIcon,
                            wsList,
                            Left + wsX,
                            wsW,
                            Top,
                            Height,
                            _shellState.Settings.DockEdge,
                            _shellState.Settings.Theme,
                            wsShowThumbs,
                            isHoverReq,
                            _shellState.Settings.AccentColor);
                    });
                    break;

                case "leave_window_selector":
                    Dispatcher.Invoke(() =>
                    {
                        if (_windowSelectorFlyout != null && _windowSelectorFlyout.IsVisible)
                        {
                            _windowSelectorFlyout.NotifyTaskbarHoverLeave();
                        }
                    });
                    break;

                case "hide_app":
                case "hide_window":
                    long hideHwnd = root.TryGetProperty("hwnd", out var hwProp) && hwProp.TryGetInt64(out long hVal) ? hVal : 0;
                    string? pName = root.TryGetProperty("processName", out var pnProp) ? pnProp.GetString() : null;
                    string? wTitle = root.TryGetProperty("title", out var wtProp) ? wtProp.GetString() : null;
                    _shellState.HideApp(hideHwnd, pName, wTitle);
                    BroadcastMetrics();
                    break;

                case "unhide_app":
                    if (root.TryGetProperty("appId", out var uhaProp) && !string.IsNullOrWhiteSpace(uhaProp.GetString()))
                    {
                        _shellState.UnhideApp(uhaProp.GetString()!);
                        BroadcastMetrics();
                    }
                    break;

                case "unhide_all_apps":
                case "unhide_all_windows":
                    _shellState.UnhideAllApps();
                    BroadcastMetrics();
                    break;

                case "close_window":
                    if (root.TryGetProperty("hwnd", out var cwProp) && cwProp.TryGetInt64(out long cwHwnd))
                    {
                        _shellState.CloseWindow(cwHwnd);
                        BroadcastMetrics();
                    }
                    break;

                case "pin_app":
                    string pAppId = root.TryGetProperty("appId", out var pai) ? pai.GetString() ?? "" : "";
                    string pProc = root.TryGetProperty("processName", out var ppn) ? ppn.GetString() ?? "" : "";
                    string pTitle = root.TryGetProperty("title", out var ppt) ? ppt.GetString() ?? "" : "";
                    string pExe = root.TryGetProperty("exePath", out var ppe) ? ppe.GetString() ?? "" : "";
                    string pIcon = root.TryGetProperty("iconDataUrl", out var ppi) ? ppi.GetString() ?? "" : "";
                    _shellState.PinApp(pAppId, pProc, pTitle, pExe, pIcon);
                    BroadcastMetrics();
                    break;

                case "unpin_app":
                    string uAppId = root.TryGetProperty("appId", out var uai) ? uai.GetString() ?? "" : "";
                    string uProc = root.TryGetProperty("processName", out var upn) ? upn.GetString() ?? "" : "";
                    _shellState.UnpinApp(uAppId, uProc);
                    BroadcastMetrics();
                    break;

                case "reorder_pinned_apps":
                    if (root.TryGetProperty("appKeys", out var rakProp) && rakProp.ValueKind == JsonValueKind.Array)
                    {
                        var keys = new List<string>();
                        foreach (var item in rakProp.EnumerateArray())
                        {
                            string? val = item.GetString();
                            if (!string.IsNullOrWhiteSpace(val)) keys.Add(val);
                        }
                        _shellState.ReorderPinnedApps(keys);
                        BroadcastMetrics();
                    }
                    break;

                case "launch_app":
                    string lExe = root.TryGetProperty("exePath", out var lei) ? lei.GetString() ?? "" : "";
                    string lName = root.TryGetProperty("processName", out var lpn) ? lpn.GetString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(lExe))
                    {
                        _appLauncherService.Launch(lExe, lName);
                    }
                    else if (!string.IsNullOrWhiteSpace(lName))
                    {
                        _appLauncherService.Launch(lName, lName);
                    }
                    break;

                case "show_window_context_menu":
                    ShowNativeWindowContextMenu(root);
                    break;

                case "toggle_brightness_flyout":
                    double bx = root.TryGetProperty("x", out var bxProp) && bxProp.TryGetDouble(out double bxd) ? bxd : 0;
                    double bw = root.TryGetProperty("width", out var bwProp) && bwProp.TryGetDouble(out double bwd) ? bwd : 34;

                    Dispatcher.Invoke(() =>
                    {
                        _brightnessFlyout ??= new BrightnessFlyoutWindow(_brightnessService);
                        bool wasJustOpen = _brightnessFlyout.IsVisible ||
                            (DateTime.UtcNow - _brightnessFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

                        CloseAllFlyouts();

                        if (!wasJustOpen)
                        {
                            _brightnessFlyout.ShowAt(Left + bx, bw, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    });
                    break;

                case "toggle_volume_flyout":
                    double vx = root.TryGetProperty("x", out var vxProp) && vxProp.TryGetDouble(out double vxd) ? vxd : 0;
                    double vw = root.TryGetProperty("width", out var vwProp) && vwProp.TryGetDouble(out double vwd) ? vwd : 34;

                    Dispatcher.Invoke(() =>
                    {
                        _volumeFlyout ??= new VolumeFlyoutWindow(_audioService);
                        bool wasJustOpen = _volumeFlyout.IsVisible ||
                            (DateTime.UtcNow - _volumeFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

                        CloseAllFlyouts();

                        if (!wasJustOpen)
                        {
                            _volumeFlyout.ShowAt(Left + vx, vw, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    });
                    break;

                case "toggle_control_center":
                    double ccX = root.TryGetProperty("x", out var ccXProp) && ccXProp.TryGetDouble(out double ccXd) ? ccXd : 0;
                    double ccW = root.TryGetProperty("width", out var ccWProp) && ccWProp.TryGetDouble(out double ccWd) ? ccWd : 34;

                    Dispatcher.Invoke(() =>
                    {
                        var ccFlyout = EnsureControlCenterFlyout();
                        bool wasJustOpen = ccFlyout.IsVisible ||
                            (DateTime.UtcNow - ccFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

                        CloseAllFlyouts();

                        if (!wasJustOpen)
                        {
                            ccFlyout.ShowAt(Left + ccX, ccW, Top, Height, _shellState.Settings.DockEdge);
                        }
                    });
                    break;

                case "toggle_dynamic_island_expand":
                    double diX = root.TryGetProperty("x", out var diXProp) && diXProp.TryGetDouble(out double diXd) ? diXd : (Width / 2.0 - 40);
                    double diW = root.TryGetProperty("width", out var diWProp) && diWProp.TryGetDouble(out double diWd) ? diWd : 80;
                    double diY = root.TryGetProperty("y", out var diYProp) && diYProp.TryGetDouble(out double diYd) ? diYd : 0;
                    double diH = root.TryGetProperty("height", out var diHProp) && diHProp.TryGetDouble(out double diHd) ? diHd : Height;
                    string diSlot = root.TryGetProperty("slot", out var sProp) ? sProp.GetString() ?? "center" : "center";
                    string diTarget = root.TryGetProperty("target", out var tProp) ? tProp.GetString() ?? "clock" : "clock";
                    double diClockW = root.TryGetProperty("clockWidth", out var diCwProp) && diCwProp.TryGetDouble(out double diCwd) ? diCwd : diW;
                    double diMusicW = root.TryGetProperty("musicWidth", out var diMwProp) && diMwProp.TryGetDouble(out double diMwd) ? diMwd : 0;
                    bool diHasMusic = root.TryGetProperty("hasMusicPill", out var diHmProp) && diHmProp.GetBoolean();
                    bool diIsMusicWide = root.TryGetProperty("isMusicWide", out var diImwProp) && diImwProp.GetBoolean();
                    ToggleDynamicIslandOverlay(diX, diW, diY, diH, diSlot, diTarget, diClockW, diMusicW, diHasMusic, diIsMusicWide);
                    break;

                case "taskbar_clicked_outside":
                    Dispatcher.Invoke(() =>
                    {
                        if (DynamicIslandOverlayWindow != null && DynamicIslandOverlayWindow.IsVisible && DynamicIslandOverlayWindow.IsOverlayOpen)
                        {
                            DynamicIslandOverlayWindow.CloseOverlay();
                        }
                    });
                    break;

                case "toggle_clock_flyout":
                    double clkX = root.TryGetProperty("x", out var clkXProp) && clkXProp.TryGetDouble(out double clkXd) ? clkXd : 0;
                    double clkW = root.TryGetProperty("width", out var clkWProp) && clkWProp.TryGetDouble(out double clkWd) ? clkWd : 34;

                    ToggleClockFlyout(Left + clkX, clkW, Top, Height);
                    break;

                case "toggle_system_monitor_flyout":
                    double smX = root.TryGetProperty("x", out var smXProp) && smXProp.TryGetDouble(out double smXd) ? smXd : 0;
                    double smW = root.TryGetProperty("width", out var smWProp) && smWProp.TryGetDouble(out double smWd) ? smWd : 34;

                    Dispatcher.Invoke(() =>
                    {
                        _systemMonitorFlyout ??= new SystemMonitorFlyoutWindow(_metricsService, _shellState);
                        bool wasJustOpen = _systemMonitorFlyout.IsVisible ||
                            (DateTime.UtcNow - _systemMonitorFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

                        CloseAllFlyouts();

                        if (!wasJustOpen)
                        {
                            _systemMonitorFlyout.ShowAt(Left + smX, smW, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    });
                    break;

                case "toggle_network_flyout":
                    double nwX = root.TryGetProperty("x", out var nwXProp) && nwXProp.TryGetDouble(out double nwXd) ? nwXd : 0;
                    double nwW = root.TryGetProperty("width", out var nwWProp) && nwWProp.TryGetDouble(out double nwWd) ? nwWd : 34;

                    Dispatcher.Invoke(() =>
                    {
                        _networkFlyout ??= new NetworkFlyoutWindow(_networkService);
                        bool wasJustOpen = _networkFlyout.IsVisible ||
                            (DateTime.UtcNow - _networkFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

                        CloseAllFlyouts();

                        if (!wasJustOpen)
                        {
                            _networkFlyout.ShowAt(Left + nwX, nwW, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    });
                    break;

                case "toggle_bluetooth":
                    _ = _bluetoothService.ToggleBluetoothAsync();
                    break;

                case "toggle_bluetooth_flyout":
                    double btX = root.TryGetProperty("x", out var btXProp) && btXProp.TryGetDouble(out double btXd) ? btXd : 0;
                    double btW = root.TryGetProperty("width", out var btWProp) && btWProp.TryGetDouble(out double btWd) ? btWd : 34;

                    Dispatcher.Invoke(() =>
                    {
                        _bluetoothFlyout ??= new BluetoothFlyoutWindow(_bluetoothService);
                        bool wasJustOpen = _bluetoothFlyout.IsVisible ||
                            (DateTime.UtcNow - _bluetoothFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

                        CloseAllFlyouts();

                        if (!wasJustOpen)
                        {
                            _bluetoothFlyout.ShowAt(Left + btX, btW, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    });
                    break;

                case "open_bluetooth_settings":
                    BluetoothService.OpenWindowsBluetoothSettings();
                    break;

                case "toggle_battery_flyout":
                    double batX = root.TryGetProperty("x", out var batXProp) && batXProp.TryGetDouble(out double batXd) ? batXd : 0;
                    double batW = root.TryGetProperty("width", out var batWProp) && batWProp.TryGetDouble(out double batWd) ? batWd : 40;

                    Dispatcher.Invoke(() =>
                    {
                        _batteryFlyout ??= new BatteryFlyoutWindow();
                        bool wasJustOpen = _batteryFlyout.IsVisible ||
                            (DateTime.UtcNow - _batteryFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

                        CloseAllFlyouts();

                        if (!wasJustOpen)
                        {
                            _batteryFlyout.ShowAt(Left + batX, batW, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    });
                    break;

                case "toggle_power_flyout":
                    double pwrX = root.TryGetProperty("x", out var pwrXProp) && pwrXProp.TryGetDouble(out double pwrXd) ? pwrXd : 0;
                    double pwrW = root.TryGetProperty("width", out var pwrWProp) && pwrWProp.TryGetDouble(out double pwrWd) ? pwrWd : 34;

                    Dispatcher.Invoke(() =>
                    {
                        _powerFlyout ??= new PowerFlyoutWindow();
                        bool wasJustOpen = _powerFlyout.IsVisible ||
                            (DateTime.UtcNow - _powerFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

                        CloseAllFlyouts();

                        if (!wasJustOpen)
                        {
                            _powerFlyout.ShowAt(Left + pwrX, pwrW, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    });
                    break;

                case "toggle_media_flyout":
                    double medX = root.TryGetProperty("x", out var medXProp) && medXProp.TryGetDouble(out double medXd) ? medXd : 0;
                    double medW = root.TryGetProperty("width", out var medWProp) && medWProp.TryGetDouble(out double medWd) ? medWd : 180;

                    Dispatcher.Invoke(() =>
                    {
                        _mediaFlyout ??= new MediaFlyoutWindow(_shellState, _metricsService, _mediaService);
                        bool wasJustOpen = _mediaFlyout.IsVisible ||
                            (DateTime.UtcNow - _mediaFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

                        CloseAllFlyouts();

                        if (!wasJustOpen)
                        {
                            _mediaFlyout.ShowAt(Left + medX, medW, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    });
                    break;

                case "toggle_tray_overflow":
                    double trX = root.TryGetProperty("x", out var trXProp) && trXProp.TryGetDouble(out double trXd) ? trXd : 0;
                    double trW = root.TryGetProperty("width", out var trWProp) && trWProp.TryGetDouble(out double trWd) ? trWd : 24;

                    Dispatcher.Invoke(() =>
                    {
                        _trayOverflowFlyout ??= new TrayOverflowFlyoutWindow(_trayIconService, _openSettingsCallback, () => Dispatcher.Invoke(BroadcastMetrics));
                        bool wasJustOpen = _trayOverflowFlyout.IsVisible ||
                            (DateTime.UtcNow - _trayOverflowFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

                        CloseAllFlyouts();

                        if (!wasJustOpen)
                        {
                            _trayOverflowFlyout.ShowAt(Left + trX, trW, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                        }
                    });
                    break;

                case "activate_tray_icon":
                    string trayId = root.TryGetProperty("id", out var trayIdProp) ? trayIdProp.GetString() ?? "" : "";
                    bool trayRight = root.TryGetProperty("rightClick", out var trayRightProp) && trayRightProp.GetBoolean();
                    Dispatcher.Invoke(() =>
                    {
                        if (trayRight)
                        {
                            bool shiftHeld = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0;
                            var trayItem = _trayIconService.GetActiveTrayIcons().Find(i => string.Equals(i.Id, trayId, StringComparison.Ordinal));
                            if (trayItem != null && trayItem.HasNativeCallback && !shiftHeld)
                            {
                                _trayIconService.ActivateTrayIcon(trayId, rightClick: true, _openSettingsCallback);
                            }
                            else
                            {
                                ShowTrayIconContextMenu(trayId);
                            }
                        }
                        else
                        {
                            _trayIconService.ActivateTrayIcon(trayId, false, _openSettingsCallback);
                        }
                    });
                    break;

                case "toggle_app_launcher":
                    double alX = root.TryGetProperty("x", out var alXProp) && alXProp.TryGetDouble(out double alXd) ? alXd : 0;
                    double alW = root.TryGetProperty("width", out var alWProp) && alWProp.TryGetDouble(out double alWd) ? alWd : 34;
                    string alRegion = root.TryGetProperty("region", out var alRegProp) ? alRegProp.GetString() ?? "" : "";

                    Dispatcher.Invoke(() =>
                    {
                        _appLauncherFlyout ??= new AppLauncherFlyoutWindow(_appLauncherService, _openSettingsCallback, _shellState);
                        bool wasJustOpen = _appLauncherFlyout.IsVisible ||
                            (DateTime.UtcNow - _appLauncherFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

                        CloseAllFlyouts();

                        if (!wasJustOpen)
                        {
                            double screenX = Left + alX;

                            if (string.IsNullOrWhiteSpace(alRegion))
                            {
                                if (_shellState.Settings.WidgetOverrides.TryGetValue("community.zen-start-button", out var ov) && !string.IsNullOrWhiteSpace(ov.Slot))
                                {
                                    alRegion = ov.Slot;
                                }
                                else
                                {
                                    double anchorCenter = screenX + (alW / 2.0);
                                    if (anchorCenter < Left + (Width * 0.35))
                                        alRegion = "left";
                                    else if (anchorCenter > Left + (Width * 0.65))
                                        alRegion = "right";
                                    else
                                        alRegion = "center";
                                }
                            }

                            _appLauncherFlyout.ShowAt(screenX, alW, Top, Height, _shellState.Settings.DockEdge, alRegion);
                        }
                    });
                    break;

                case "set_brightness":
                    if (root.TryGetProperty("value", out var bValProp) && bValProp.TryGetInt32(out int bVal))
                    {
                        _brightnessService.SetBrightness(bVal);
                        if (_brightnessFlyout != null && _brightnessFlyout.IsVisible)
                        {
                            _brightnessFlyout.UpdateBrightness(bVal);
                        }
                        BroadcastMetrics();
                    }
                    break;

                case "set_volume":
                    if (root.TryGetProperty("value", out var vValProp) && vValProp.TryGetInt32(out int vVal))
                    {
                        _audioService.SetVolume(vVal);
                        BroadcastMetrics();
                    }
                    break;

                case "toggle_mute":
                    _audioService.ToggleMute();
                    BroadcastMetrics();
                    break;

                case "lock_workstation":
                    Win32Api.LockWorkStation();
                    break;

                case "switch_desktop":
                    if (root.TryGetProperty("index", out var dIdxProp) && dIdxProp.TryGetInt32(out int dIdx))
                    {
                        _virtualDesktopService.SwitchToDesktop(dIdx);
                        System.Threading.Tasks.Task.Delay(350).ContinueWith(_ => Dispatcher.Invoke(BroadcastMetrics));
                    }
                    break;

                case "next_desktop":
                    _virtualDesktopService.NextDesktop();
                    System.Threading.Tasks.Task.Delay(350).ContinueWith(_ => Dispatcher.Invoke(BroadcastMetrics));
                    break;

                case "previous_desktop":
                    _virtualDesktopService.PreviousDesktop();
                    System.Threading.Tasks.Task.Delay(350).ContinueWith(_ => Dispatcher.Invoke(BroadcastMetrics));
                    break;

                case "create_desktop":
                    _virtualDesktopService.CreateNewDesktop();
                    System.Threading.Tasks.Task.Delay(600).ContinueWith(_ => Dispatcher.Invoke(BroadcastMetrics));
                    break;

                case "open_task_view":
                    _virtualDesktopService.OpenTaskView();
                    break;

                case "reorder_widgets":
                    if (root.TryGetProperty("items", out var itemsProp) && itemsProp.ValueKind == JsonValueKind.Array)
                    {
                        var updates = JsonSerializer.Deserialize<List<WidgetOrderUpdate>>(
                            itemsProp.GetRawText(),
                            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                        if (updates != null)
                        {
                            _shellState.ReorderWidgets(updates);
                        }
                    }
                    break;

                case "emergency_restore":
                    _shellState.EmergencyRestoreAll();
                    break;
            }
        }
        catch
        {
            // Ignore malformed message
        }
    }

    public void ToggleDynamicIslandOverlay(double x, double w, double y, double h, string slot = "center", string target = "clock", double clockW = 0, double musicW = 0, bool hasMusic = false, bool isMusicWide = false)
    {
        Dispatcher.Invoke(() =>
        {
            DynamicIslandOverlayWindow ??= new DynamicIslandWindow(_shellState, _mediaService);
            DynamicIslandOverlayWindow.TaskbarWindow = this;
            DynamicIslandOverlayWindow.Owner = null;
            if (DynamicIslandOverlayWindow.IsVisible && DynamicIslandOverlayWindow.IsOverlayOpen)
            {
                DynamicIslandOverlayWindow.CloseOverlay();
            }
            else
            {
                CloseAllFlyouts();
                double tbLeft = _taskbarDipWidth > 0 ? _taskbarDipLeft : Left;
                double tbTop = _taskbarDipHeight > 0 ? _taskbarDipTop : Top;
                double tbHeight = _taskbarDipHeight > 0 ? _taskbarDipHeight : Height;
                DynamicIslandOverlayWindow.ShowAsOverlay(tbLeft + x, w, tbTop, tbHeight, _shellState.Settings.DockEdge, slot, target, clockW > 0 ? clockW : w, musicW, hasMusic, y, h, isMusicWide);
                BroadcastMetrics();
            }
        });
    }

    public void ToggleClockFlyout(double x, double w, double y, double h)
    {
        Dispatcher.Invoke(() =>
        {
            _clockFlyout ??= new ClockFlyoutWindow();
            bool wasJustOpen = _clockFlyout.IsVisible ||
                (DateTime.UtcNow - _clockFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

            CloseAllFlyouts();

            if (!wasJustOpen)
            {
                _clockFlyout.ShowAt(x, w, y, h, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
            }
        });
    }

    public static Bitmap? GetBitmapFromDataUrl(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl)) return null;
        try
        {
            int commaIdx = dataUrl.IndexOf(',');
            string base64 = commaIdx >= 0 ? dataUrl[(commaIdx + 1)..] : dataUrl;
            byte[] bytes = Convert.FromBase64String(base64);
            using var ms = new MemoryStream(bytes);
            using var orig = Image.FromStream(ms);
            return new Bitmap(orig, new System.Drawing.Size(16, 16));
        }
        catch
        {
            return null;
        }
    }

    private void ShowNativeWindowContextMenu(JsonElement root)
    {
        string appId = root.TryGetProperty("appId", out var appIdProp) ? appIdProp.GetString() ?? "" : "";
        string processName = root.TryGetProperty("processName", out var pn) ? pn.GetString() ?? "App" : "App";
        string title = root.TryGetProperty("title", out var tt) ? tt.GetString() ?? processName : processName;
        string iconDataUrl = root.TryGetProperty("iconDataUrl", out var ic) ? ic.GetString() ?? "" : "";
        string exePath = root.TryGetProperty("exePath", out var ep) ? ep.GetString() ?? "" : "";

        if (string.IsNullOrWhiteSpace(iconDataUrl))
        {
            iconDataUrl = _metricsService.GetIconForApp(appId, processName) ?? "";
        }
        if (string.IsNullOrWhiteSpace(exePath))
        {
            exePath = _metricsService.GetExePathForApp(appId, processName) ?? "";
        }

        bool isPinned = _shellState.IsAppPinned(appId, processName);

        var windows = new List<(long Hwnd, string Title, bool IsActive, bool IsMinimized)>();
        if (root.TryGetProperty("windows", out var winArr) && winArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var w in winArr.EnumerateArray())
            {
                long h = w.TryGetProperty("hwnd", out var hp) && hp.TryGetInt64(out long hv) ? hv : 0;
                string wt = w.TryGetProperty("title", out var tp) ? tp.GetString() ?? title : title;
                bool active = w.TryGetProperty("isActive", out var ap) && ap.GetBoolean();
                bool min = w.TryGetProperty("isMinimized", out var mp) && mp.GetBoolean();
                if (h != 0)
                {
                    windows.Add((h, wt, active, min));
                }
            }
        }

        var menu = new Forms.ContextMenuStrip
        {
            Renderer = new Win11DarkContextMenuRenderer(),
            ForeColor = Color.FromArgb(245, 245, 245),
            BackColor = Color.FromArgb(44, 44, 44),
            ShowImageMargin = false,
            ShowCheckMargin = false,
            Font = new Font("Segoe UI", 9.5f, System.Drawing.FontStyle.Regular),
            Padding = new Forms.Padding(4, 4, 4, 4)
        };

        menu.HandleCreated += (_, _) =>
        {
            int corner = 2; // DWMWCP_ROUND (Windows 11 round corners)
            Win32Api.DwmSetWindowAttribute(menu.Handle, 33, ref corner, sizeof(int));
            int dark = 1;
            Win32Api.DwmSetWindowAttribute(menu.Handle, 20, ref dark, sizeof(int));
        };

        bool isMulti = windows.Count > 1;
        string headerText = isMulti
            ? $"{processName} ({windows.Count} windows)"
            : (!string.IsNullOrWhiteSpace(title) ? title : processName);

        Color accentDrawingColor = ParseDrawingAccentColor(_shellState.Settings.AccentColor);
        var itemPadding = new Forms.Padding(0, 6, 0, 6);

        var headerItem = new Forms.ToolStripMenuItem(headerText)
        {
            Enabled = false,
            ForeColor = Color.FromArgb(170, 170, 170),
            Font = new Font("Segoe UI", 9.0f, System.Drawing.FontStyle.Bold),
            Padding = itemPadding
        };
        menu.Items.Add(headerItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        if (windows.Count == 0)
        {
            // Closed pinned app context menu
            var launchItem = new Forms.ToolStripMenuItem("Open")
            {
                ForeColor = Color.FromArgb(245, 245, 245),
                Padding = itemPadding
            };
            launchItem.Click += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(exePath))
                    _appLauncherService.Launch(exePath, processName);
                else
                    _appLauncherService.Launch(processName, processName);
            };
            menu.Items.Add(launchItem);

            menu.Items.Add(new Forms.ToolStripSeparator());

            var unpinClosedItem = new Forms.ToolStripMenuItem("Unpin from taskbar")
            {
                ForeColor = Color.FromArgb(245, 245, 245),
                Padding = itemPadding
            };
            unpinClosedItem.Click += (_, _) =>
            {
                _shellState.UnpinApp(appId, processName);
                BroadcastMetrics();
            };
            menu.Items.Add(unpinClosedItem);

            var cPos = Forms.Cursor.Position;
            _activeNativeMenu = menu;
            NativeContextMenuHelper.AttachAutoDismiss(menu);
            menu.Show(cPos, Forms.ToolStripDropDownDirection.AboveRight);
            return;
        }

        if (isMulti)
        {
            for (int i = 0; i < windows.Count; i++)
            {
                var w = windows[i];
                string itemLabel = string.IsNullOrWhiteSpace(w.Title) ? $"Window {i + 1}" : w.Title;
                var winItem = new Forms.ToolStripMenuItem(itemLabel)
                {
                    ForeColor = w.IsActive ? accentDrawingColor : Color.FromArgb(245, 245, 245),
                    Padding = itemPadding
                };
                long targetHwnd = w.Hwnd;
                winItem.Click += (_, _) =>
                {
                    _metricsService.ActivateOrToggleWindow(targetHwnd);
                    BroadcastMetrics();
                };
                menu.Items.Add(winItem);
            }
            menu.Items.Add(new Forms.ToolStripSeparator());
        }
        else
        {
            long targetHwnd = windows[0].Hwnd;
            var switchItem = new Forms.ToolStripMenuItem("Switch to window")
            {
                ForeColor = Color.FromArgb(245, 245, 245),
                Padding = itemPadding
            };
            switchItem.Click += (_, _) =>
            {
                _metricsService.ActivateOrToggleWindow(targetHwnd);
                BroadcastMetrics();
            };
            menu.Items.Add(switchItem);
        }

        var minimizeItem = new Forms.ToolStripMenuItem(isMulti ? "Minimize all" : "Minimize")
        {
            ForeColor = Color.FromArgb(245, 245, 245),
            Padding = itemPadding
        };
        minimizeItem.Click += (_, _) =>
        {
            foreach (var w in windows)
            {
                if (!w.IsMinimized)
                {
                    Win32Api.ShowWindow(new IntPtr(w.Hwnd), Win32Api.SW_MINIMIZE);
                }
            }
            BroadcastMetrics();
        };
        menu.Items.Add(minimizeItem);

        menu.Items.Add(new Forms.ToolStripSeparator());

        // Pin to taskbar / Unpin from taskbar
        if (isPinned)
        {
            var unpinItem = new Forms.ToolStripMenuItem("Unpin from taskbar")
            {
                ForeColor = Color.FromArgb(255, 153, 164),
                Padding = itemPadding,
                Tag = "danger"
            };
            unpinItem.Click += (_, _) =>
            {
                _shellState.UnpinApp(appId, processName);
                BroadcastMetrics();
            };
            menu.Items.Add(unpinItem);
        }
        else
        {
            var pinItem = new Forms.ToolStripMenuItem("Pin to taskbar")
            {
                ForeColor = Color.FromArgb(245, 245, 245),
                Padding = itemPadding
            };
            pinItem.Click += (_, _) =>
            {
                _shellState.PinApp(appId, processName, title, exePath, iconDataUrl);
                BroadcastMetrics();
            };
            menu.Items.Add(pinItem);
        }

        var hideItem = new Forms.ToolStripMenuItem("Hide app from taskbar")
        {
            ForeColor = Color.FromArgb(220, 220, 220),
            Padding = itemPadding
        };
        hideItem.Click += (_, _) =>
        {
            _shellState.HideApp(windows[0].Hwnd, appId, processName, title);
            BroadcastMetrics();
        };
        menu.Items.Add(hideItem);

        var closeItem = new Forms.ToolStripMenuItem(isMulti ? "Close all windows" : "Close window")
        {
            ForeColor = Color.FromArgb(255, 153, 164),
            Padding = itemPadding,
            Tag = "danger"
        };
        closeItem.Click += (_, _) =>
        {
            foreach (var w in windows)
            {
                _shellState.CloseWindow(w.Hwnd);
            }
            BroadcastMetrics();
        };
        menu.Items.Add(closeItem);

        var cursorPos = Forms.Cursor.Position;
        _activeNativeMenu = menu;
        NativeContextMenuHelper.AttachAutoDismiss(menu);
        menu.Show(cursorPos, Forms.ToolStripDropDownDirection.AboveRight);
    }

    private void ShowTrayIconContextMenu(string trayId, System.Drawing.Point? screenPos = null)
    {
        var item = _trayIconService.GetTrayItemById(trayId);
        if (item == null) return;

        _activeNativeMenu?.Close();

        var menu = new Forms.ContextMenuStrip
        {
            Renderer = new Win11DarkContextMenuRenderer(),
            ForeColor = Color.FromArgb(245, 245, 245),
            BackColor = Color.FromArgb(44, 44, 44),
            ShowImageMargin = false,
            ShowCheckMargin = false,
            Font = new Font("Segoe UI", 9.5f, System.Drawing.FontStyle.Regular),
            Padding = new Forms.Padding(4, 4, 4, 4)
        };

        menu.HandleCreated += (_, _) =>
        {
            int corner = 2; // DWMWCP_ROUND
            Win32Api.DwmSetWindowAttribute(menu.Handle, 33, ref corner, sizeof(int));
            int dark = 1;
            Win32Api.DwmSetWindowAttribute(menu.Handle, 20, ref dark, sizeof(int));
        };

        string headerText = !string.IsNullOrWhiteSpace(item.Name)
            ? item.Name
            : (!string.IsNullOrWhiteSpace(item.Tooltip) ? item.Tooltip.Split('\n')[0].Trim() : "Tray App");

        var itemPadding = new Forms.Padding(0, 6, 0, 6);

        var headerItem = new Forms.ToolStripMenuItem(headerText)
        {
            Enabled = false,
            ForeColor = Color.FromArgb(170, 170, 170),
            Font = new Font("Segoe UI", 9.0f, System.Drawing.FontStyle.Bold),
            Padding = itemPadding
        };
        menu.Items.Add(headerItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var openItem = new Forms.ToolStripMenuItem("Open")
        {
            ForeColor = Color.FromArgb(245, 245, 245),
            Padding = itemPadding
        };
        openItem.Click += (_, _) =>
        {
            _trayIconService.ActivateTrayIcon(item.Id, false, _openSettingsCallback);
        };
        menu.Items.Add(openItem);

        if (!string.IsNullOrWhiteSpace(item.ExecutablePath) && File.Exists(item.ExecutablePath))
        {
            var locationItem = new Forms.ToolStripMenuItem("Open file location")
            {
                ForeColor = Color.FromArgb(245, 245, 245),
                Padding = itemPadding
            };
            locationItem.Click += (_, _) =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{item.ExecutablePath}\"",
                        UseShellExecute = true
                    });
                }
                catch { }
            };
            menu.Items.Add(locationItem);

            var restartItem = new Forms.ToolStripMenuItem("Restart app")
            {
                ForeColor = Color.FromArgb(245, 245, 245),
                Padding = itemPadding
            };
            restartItem.Click += async (_, _) =>
            {
                string exePath = item.ExecutablePath;
                _trayIconService.EndTask(item);
                BroadcastMetrics();
                if (_trayOverflowFlyout != null && _trayOverflowFlyout.IsVisible)
                    _trayOverflowFlyout.RefreshIcons(forceScan: false);
                await System.Threading.Tasks.Task.Delay(400);
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = exePath,
                        UseShellExecute = true
                    });
                }
                catch { }
            };
            menu.Items.Add(restartItem);
        }

        string pinText = item.IsPromoted ? "Unpin from taskbar" : "Pin to taskbar";
        var pinItem = new Forms.ToolStripMenuItem(pinText)
        {
            ForeColor = item.IsPromoted ? Color.FromArgb(255, 153, 164) : Color.FromArgb(245, 245, 245),
            Padding = itemPadding,
            Tag = item.IsPromoted ? "danger" : null
        };
        pinItem.Click += (_, _) =>
        {
            _trayIconService.TogglePromoted(item);
            BroadcastMetrics();
            _trayOverflowFlyout?.RefreshIcons(forceScan: false);
        };
        menu.Items.Add(pinItem);

        var endTaskItem = new Forms.ToolStripMenuItem("End task")
        {
            ForeColor = Color.FromArgb(255, 153, 164),
            Padding = itemPadding,
            Tag = "danger"
        };
        endTaskItem.Click += (_, _) =>
        {
            _trayIconService.EndTask(item);
            BroadcastMetrics();
            if (_trayOverflowFlyout != null && _trayOverflowFlyout.IsVisible)
            {
                _trayOverflowFlyout.RefreshIcons(forceScan: false);
            }
        };
        menu.Items.Add(endTaskItem);

        var cursorPos = screenPos ?? Forms.Cursor.Position;
        _activeNativeMenu = menu;
        NativeContextMenuHelper.AttachAutoDismiss(menu);
        var dir = string.Equals(_shellState.Settings.DockEdge, "top", StringComparison.OrdinalIgnoreCase)
            ? Forms.ToolStripDropDownDirection.BelowRight
            : Forms.ToolStripDropDownDirection.AboveRight;
        menu.Show(cursorPos, dir);
    }

    public static Color ParseDrawingAccentColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                var c = ColorTranslator.FromHtml(hex);
                return Color.FromArgb(255, c.R, c.G, c.B);
            }
            catch { }
        }
        return Color.FromArgb(54, 132, 227);
    }

    public static Bitmap CreateFluentIcon(string type, bool isActive = false, Color? accentOverride = null)
    {
        Color accent = accentOverride ?? Color.FromArgb(54, 132, 227);
        var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

        switch (type.ToLowerInvariant())
        {
            case "window":
                Color winColor = isActive ? accent : Color.FromArgb(200, 200, 200);
                using (var pen = new Pen(winColor, 1.25f))
                {
                    g.DrawRectangle(pen, 2f, 2.5f, 12f, 10.5f);
                    g.DrawLine(pen, 2f, 5.5f, 14f, 5.5f);
                }
                if (isActive)
                {
                    using var dotBrush = new SolidBrush(accent);
                    g.FillEllipse(dotBrush, 4f, 7.5f, 2.5f, 2.5f);
                }
                break;

            case "focus":
                // Layered windows indicating "Switch to window"
                using (var backPen = new Pen(Color.FromArgb(140, 160, 180), 1.1f))
                {
                    g.DrawRectangle(backPen, 2f, 2f, 9f, 8f);
                }
                using (var frontBrush = new SolidBrush(Color.FromArgb(44, 44, 44)))
                {
                    g.FillRectangle(frontBrush, 5f, 5f, 9f, 8f);
                }
                using (var frontPen = new Pen(accent, 1.3f))
                {
                    g.DrawRectangle(frontPen, 5f, 5f, 9f, 8f);
                    g.DrawLine(frontPen, 5f, 7.5f, 14f, 7.5f);
                }
                break;

            case "minimize":
                // Centered rounded bar
                using (var pen = new Pen(Color.FromArgb(230, 230, 230), 2.0f))
                {
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawLine(pen, 3.5f, 8.0f, 12.5f, 8.0f);
                }
                break;

            case "pin":
                // Windows 11 Fluent angled pushpin
                using (var pen = new Pen(Color.FromArgb(220, 220, 220), 1.25f))
                using (var brush = new SolidBrush(Color.FromArgb(220, 220, 220)))
                using (var needlePen = new Pen(Color.FromArgb(180, 180, 180), 1.25f))
                {
                    g.DrawLine(needlePen, 6.0f, 10.0f, 2.5f, 13.5f);
                    g.DrawLine(pen, 4.5f, 8.5f, 7.5f, 11.5f);
                    var pts = new PointF[]
                    {
                        new(5.5f, 7.5f),
                        new(8.5f, 10.5f),
                        new(11.0f, 8.0f),
                        new(8.0f, 5.0f)
                    };
                    g.FillPolygon(brush, pts);
                    g.DrawLine(pen, 10.0f, 3.5f, 12.5f, 6.0f);
                }
                break;

            case "unpin":
                // Windows 11 Fluent pushpin with slash
                using (var pen = new Pen(Color.FromArgb(180, 180, 180), 1.25f))
                using (var brush = new SolidBrush(Color.FromArgb(180, 180, 180)))
                using (var needlePen = new Pen(Color.FromArgb(150, 150, 150), 1.25f))
                using (var slashPen = new Pen(Color.FromArgb(255, 120, 135), 1.4f))
                {
                    g.DrawLine(needlePen, 6.0f, 10.0f, 2.5f, 13.5f);
                    g.DrawLine(pen, 4.5f, 8.5f, 7.5f, 11.5f);
                    var pts = new PointF[]
                    {
                        new(5.5f, 7.5f),
                        new(8.5f, 10.5f),
                        new(11.0f, 8.0f),
                        new(8.0f, 5.0f)
                    };
                    g.FillPolygon(brush, pts);
                    g.DrawLine(pen, 10.0f, 3.5f, 12.5f, 6.0f);

                    slashPen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    slashPen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawLine(slashPen, 2.5f, 2.5f, 13.5f, 13.5f);
                }
                break;

            case "hide":
                // Fluent Eye-off
                using (var pen = new Pen(Color.FromArgb(210, 210, 210), 1.25f))
                using (var brush = new SolidBrush(Color.FromArgb(210, 210, 210)))
                {
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;

                    var ptsTop = new PointF[] { new(2.5f, 8.0f), new(8.0f, 4.5f), new(13.5f, 8.0f) };
                    var ptsBot = new PointF[] { new(2.5f, 8.0f), new(8.0f, 11.5f), new(13.5f, 8.0f) };
                    g.DrawCurve(pen, ptsTop, 0.5f);
                    g.DrawCurve(pen, ptsBot, 0.5f);

                    g.FillEllipse(brush, 6.75f, 6.75f, 2.5f, 2.5f);
                    g.DrawLine(pen, 3.0f, 3.0f, 13.0f, 13.0f);
                }
                break;

            case "close":
                // Fluent soft dismiss cross
                using (var pen = new Pen(Color.FromArgb(255, 115, 130), 1.5f))
                {
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawLine(pen, 4.0f, 4.0f, 12.0f, 12.0f);
                    g.DrawLine(pen, 12.0f, 4.0f, 4.0f, 12.0f);
                }
                break;

            case "launch":
                // Fluent Open in new window / Launch
                using (var pen = new Pen(accent, 1.25f))
                {
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;

                    g.DrawLine(pen, 7.5f, 8.5f, 13.0f, 3.0f);
                    g.DrawLine(pen, 9.5f, 3.0f, 13.0f, 3.0f);
                    g.DrawLine(pen, 13.0f, 3.0f, 13.0f, 6.5f);

                    g.DrawLine(pen, 6.5f, 3.5f, 3.0f, 3.5f);
                    g.DrawLine(pen, 3.0f, 3.5f, 3.0f, 13.0f);
                    g.DrawLine(pen, 3.0f, 13.0f, 12.5f, 13.0f);
                    g.DrawLine(pen, 12.5f, 13.0f, 12.5f, 9.5f);
                }
                break;

            case "settings":
                using (var pen = new Pen(accent, 1.25f))
                {
                    g.DrawEllipse(pen, 4, 4, 7, 7);
                    g.DrawLine(pen, 8, 1, 8, 4);
                    g.DrawLine(pen, 8, 11, 8, 14);
                    g.DrawLine(pen, 1, 8, 4, 8);
                    g.DrawLine(pen, 11, 8, 14, 8);
                }
                break;

            case "restore":
                using (var pen = new Pen(Color.FromArgb(220, 220, 220), 1.25f))
                {
                    g.DrawRectangle(pen, 2, 3, 11, 8);
                    g.DrawLine(pen, 2, 9, 13, 9);
                }
                break;

            case "restart":
                using (var pen = new Pen(Color.FromArgb(220, 220, 220), 1.25f))
                {
                    g.DrawArc(pen, 3, 3, 10, 10, 45, 270);
                    g.DrawLine(pen, 10, 1, 13, 4);
                    g.DrawLine(pen, 10, 7, 13, 4);
                }
                break;

            case "quit":
                using (var pen = new Pen(Color.FromArgb(255, 128, 140), 1.35f))
                {
                    g.DrawArc(pen, 3, 3, 10, 10, -50, 280);
                    g.DrawLine(pen, 8, 1, 8, 6);
                }
                break;
        }

        return bmp;
    }

    public sealed class Win11DarkContextMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        public Win11DarkContextMenuRenderer() : base(new Win11DarkMenuColorTable())
        {
        }

        protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(Color.FromArgb(44, 44, 44));
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(Color.FromArgb(44, 44, 44));
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(58, 58, 58), 1);
            var r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            e.Graphics.DrawRectangle(pen, r);
        }

        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled) return;

            if (e.Item.Selected || e.Item.Pressed)
            {
                int menuWidth = e.ToolStrip != null ? e.ToolStrip.ClientSize.Width : e.Item.Width;
                var bounds = new Rectangle(4, 1, Math.Max(10, menuWidth - 8), e.Item.Height - 2);
                bool isDanger = string.Equals(e.Item.Tag as string, "danger", StringComparison.OrdinalIgnoreCase) ||
                                (e.Item.Text?.IndexOf("unpin", StringComparison.OrdinalIgnoreCase) >= 0);
                Color bgColor = isDanger ? Color.FromArgb(68, 32, 38) : Color.FromArgb(60, 60, 60);
                using var brush = new SolidBrush(bgColor);
                using var path = CreateRoundedRect(bounds, 4);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.FillPath(brush, path);
            }
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            bool isDanger = string.Equals(e.Item.Tag as string, "danger", StringComparison.OrdinalIgnoreCase) ||
                            (e.Text?.IndexOf("unpin", StringComparison.OrdinalIgnoreCase) >= 0);
            Color textColor = isDanger
                ? Color.FromArgb(255, 153, 164)
                : (e.Item.Selected ? Color.White : e.TextColor);

            e.TextColor = textColor;
            if (e.ToolStrip is Forms.ToolStripDropDownMenu ddm && !ddm.ShowImageMargin)
            {
                int menuWidth = e.ToolStrip != null ? e.ToolStrip.ClientSize.Width : e.Item.Width;
                var rect = new Rectangle(14, 0, Math.Max(10, menuWidth - 28), e.Item.Height);
                Forms.TextRenderer.DrawText(
                    e.Graphics,
                    e.Text,
                    e.TextFont,
                    rect,
                    textColor,
                    Forms.TextFormatFlags.Left | Forms.TextFormatFlags.VerticalCenter | Forms.TextFormatFlags.EndEllipsis | Forms.TextFormatFlags.SingleLine);
                return;
            }
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            int menuWidth = e.ToolStrip != null ? e.ToolStrip.ClientSize.Width : e.Item.Width;
            using var pen = new Pen(Color.FromArgb(58, 58, 58), 1);
            e.Graphics.DrawLine(pen, 10, y, Math.Max(10, menuWidth - 10), y);
        }

        protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e)
        {
            if (e.Item != null)
            {
                bool isDanger = string.Equals(e.Item.Tag as string, "danger", StringComparison.OrdinalIgnoreCase);
                Color arrowColor = isDanger
                    ? Color.FromArgb(255, 153, 164)
                    : (e.Item.Selected ? Color.White : Color.FromArgb(220, 220, 220));
                e.ArrowColor = arrowColor;
            }
            base.OnRenderArrow(e);
        }

        private static System.Drawing.Drawing2D.GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            int d = radius * 2;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public sealed class Win11DarkMenuColorTable : Forms.ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(44, 44, 44);
        public override Color MenuBorder => Color.FromArgb(58, 58, 58);
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Color.FromArgb(60, 60, 60);
        public override Color MenuItemSelectedGradientBegin => Color.FromArgb(60, 60, 60);
        public override Color MenuItemSelectedGradientEnd => Color.FromArgb(60, 60, 60);
        public override Color SeparatorDark => Color.FromArgb(58, 58, 58);
        public override Color SeparatorLight => Color.FromArgb(58, 58, 58);
        public override Color ImageMarginGradientBegin => Color.FromArgb(44, 44, 44);
        public override Color ImageMarginGradientMiddle => Color.FromArgb(44, 44, 44);
        public override Color ImageMarginGradientEnd => Color.FromArgb(44, 44, 44);
    }

    private ControlCenterFlyoutWindow EnsureControlCenterFlyout()
    {
        return _controlCenterFlyout ??= new ControlCenterFlyoutWindow(
            _shellState,
            _metricsService,
            _brightnessService,
            _openSettingsCallback,
            _audioService,
            ForwardControlCenterAction);
    }

    private void ForwardControlCenterAction(string action, string rawJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (action == "activate_tray_icon")
            {
                string trayId = root.TryGetProperty("id", out var p) ? p.GetString() ?? "" : "";
                bool rightClick = root.TryGetProperty("rightClick", out var r) && r.GetBoolean();
                Dispatcher.Invoke(() =>
                {
                    if (rightClick)
                    {
                        ShowTrayIconContextMenu(trayId);
                    }
                    else
                    {
                        _trayIconService.ActivateTrayIcon(trayId, false, _openSettingsCallback);
                    }
                });
            }
            else if (action == "toggle_network_flyout")
            {
                Dispatcher.Invoke(() =>
                {
                    double ccLeft = _controlCenterFlyout != null && _controlCenterFlyout.Left > 0 ? _controlCenterFlyout.Left : -1;
                    double ccTop = _controlCenterFlyout != null && _controlCenterFlyout.Top > 0 ? _controlCenterFlyout.Top : -1;
                    double ccWidth = _controlCenterFlyout?.Width ?? 368;
                    _networkFlyout ??= new NetworkFlyoutWindow(_networkService);
                    CloseAllFlyouts();
                    if (ccLeft > 0 && ccTop > 0)
                    {
                        double targetLeft = ccLeft + (ccWidth - _networkFlyout.Width);
                        _networkFlyout.ShowAt(targetLeft, _networkFlyout.Width, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                    else
                    {
                        var mon = WorkAreaAppBarService.GetPrimaryMonitorInfo().rcMonitor;
                        _networkFlyout.ShowAt(mon.Right - 420, 34, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                });
            }
            else if (action == "toggle_battery_flyout")
            {
                Dispatcher.Invoke(() =>
                {
                    double ccLeft = _controlCenterFlyout != null && _controlCenterFlyout.Left > 0 ? _controlCenterFlyout.Left : -1;
                    double ccTop = _controlCenterFlyout != null && _controlCenterFlyout.Top > 0 ? _controlCenterFlyout.Top : -1;
                    double ccWidth = _controlCenterFlyout?.Width ?? 368;
                    _batteryFlyout ??= new BatteryFlyoutWindow();
                    CloseAllFlyouts();
                    if (ccLeft > 0 && ccTop > 0)
                    {
                        double targetLeft = ccLeft + (ccWidth - _batteryFlyout.Width);
                        _batteryFlyout.ShowAt(targetLeft, _batteryFlyout.Width, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                    else
                    {
                        var mon = WorkAreaAppBarService.GetPrimaryMonitorInfo().rcMonitor;
                        _batteryFlyout.ShowAt(mon.Right - 220, 48, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                });
            }
            else if (action == "toggle_power_flyout")
            {
                Dispatcher.Invoke(() =>
                {
                    double ccLeft = _controlCenterFlyout != null && _controlCenterFlyout.Left > 0 ? _controlCenterFlyout.Left : -1;
                    double ccTop = _controlCenterFlyout != null && _controlCenterFlyout.Top > 0 ? _controlCenterFlyout.Top : -1;
                    double ccWidth = _controlCenterFlyout?.Width ?? 368;
                    _powerFlyout ??= new PowerFlyoutWindow();
                    CloseAllFlyouts();
                    if (ccLeft > 0 && ccTop > 0)
                    {
                        double targetLeft = ccLeft + (ccWidth - _powerFlyout.Width);
                        _powerFlyout.ShowAt(targetLeft, _powerFlyout.Width, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                    else
                    {
                        var mon = WorkAreaAppBarService.GetPrimaryMonitorInfo().rcMonitor;
                        _powerFlyout.ShowAt(mon.Right - 140, 34, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                });
            }
            else if (action == "toggle_bluetooth_flyout")
            {
                Dispatcher.Invoke(() =>
                {
                    double ccLeft = _controlCenterFlyout != null && _controlCenterFlyout.Left > 0 ? _controlCenterFlyout.Left : -1;
                    double ccTop = _controlCenterFlyout != null && _controlCenterFlyout.Top > 0 ? _controlCenterFlyout.Top : -1;
                    double ccWidth = _controlCenterFlyout?.Width ?? 368;
                    _bluetoothFlyout ??= new BluetoothFlyoutWindow(_bluetoothService);
                    CloseAllFlyouts();
                    if (ccLeft > 0 && ccTop > 0)
                    {
                        double targetLeft = ccLeft + (ccWidth - _bluetoothFlyout.Width);
                        _bluetoothFlyout.ShowAt(targetLeft, _bluetoothFlyout.Width, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                    else
                    {
                        var mon = WorkAreaAppBarService.GetPrimaryMonitorInfo().rcMonitor;
                        _bluetoothFlyout.ShowAt(mon.Right - 420, 34, Top, Height, _shellState.Settings.DockEdge, _shellState.Settings.Theme, _shellState.Settings.AccentColor);
                    }
                });
            }
            else if (action == "toggle_bluetooth")
            {
                _ = _bluetoothService.ToggleBluetoothAsync();
            }
            else if (action == "open_bluetooth_settings")
            {
                BluetoothService.OpenWindowsBluetoothSettings();
            }
            else if (action == "media_play")
            {
                _ = _mediaService.TryPlayAsync();
            }
            else if (action == "media_pause")
            {
                _ = _mediaService.TryPauseAsync();
            }
            else if (action == "media_play_pause")
            {
                _ = _mediaService.TryTogglePlayPauseAsync();
            }
            else if (action == "media_next")
            {
                _ = _mediaService.TrySkipNextAsync();
            }
            else if (action == "media_previous")
            {
                _ = _mediaService.TrySkipPreviousAsync();
            }
            else if (action == "media_seek")
            {
                if (root.TryGetProperty("position", out var posProp) && posProp.TryGetDouble(out double posVal))
                {
                    _ = _mediaService.TryChangePlaybackPositionAsync(posVal);
                }
            }
        }
        catch { }
    }

    public void ToggleAppLauncherFromWinKey()
    {
        Dispatcher.Invoke(() =>
        {
            _appLauncherFlyout ??= new AppLauncherFlyoutWindow(_appLauncherService, _openSettingsCallback, _shellState);
            bool wasJustOpen = _appLauncherFlyout.IsVisible ||
                (DateTime.UtcNow - _appLauncherFlyout.LastDeactivatedTime).TotalMilliseconds < 350;

            CloseAllFlyouts();

            if (!wasJustOpen)
            {
                string alRegion = "center";
                if (_shellState.Settings.WidgetOverrides.TryGetValue("community.zen-start-button", out var ov) && !string.IsNullOrWhiteSpace(ov.Slot))
                {
                    alRegion = ov.Slot;
                }
                double screenX = alRegion == "left"
                    ? Left + 24
                    : (alRegion == "right" ? Left + Width - 68 : Left + (Width / 2.0) - 17);
                _appLauncherFlyout.ShowAt(screenX, 34, Top, Height, _shellState.Settings.DockEdge, alRegion);
            }
        });
    }

    private void CloseAllFlyouts(Window? except = null)
    {
        if (_brightnessFlyout != null && _brightnessFlyout != except && _brightnessFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_brightnessFlyout);
        if (_volumeFlyout != null && _volumeFlyout != except && _volumeFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_volumeFlyout);
        if (_controlCenterFlyout != null && _controlCenterFlyout != except && _controlCenterFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_controlCenterFlyout);
        if (_clockFlyout != null && _clockFlyout != except && _clockFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_clockFlyout);
        if (_systemMonitorFlyout != null && _systemMonitorFlyout != except && _systemMonitorFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_systemMonitorFlyout);
        if (_appLauncherFlyout != null && _appLauncherFlyout != except && _appLauncherFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_appLauncherFlyout);
        if (_networkFlyout != null && _networkFlyout != except && _networkFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_networkFlyout);
        if (_bluetoothFlyout != null && _bluetoothFlyout != except && _bluetoothFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_bluetoothFlyout);
        if (_batteryFlyout != null && _batteryFlyout != except && _batteryFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_batteryFlyout);
        if (_powerFlyout != null && _powerFlyout != except && _powerFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_powerFlyout);
        if (_mediaFlyout != null && _mediaFlyout != except && _mediaFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_mediaFlyout);
        if (_trayOverflowFlyout != null && _trayOverflowFlyout != except && _trayOverflowFlyout.IsVisible)
            FlyoutAnimationHelper.AnimateHide(_trayOverflowFlyout);
        if (_windowSelectorFlyout != null && _windowSelectorFlyout != except && _windowSelectorFlyout.IsVisible)
            _windowSelectorFlyout.HideSelector();
        if (DynamicIslandOverlayWindow != null && DynamicIslandOverlayWindow.IsOverlayOpen)
            DynamicIslandOverlayWindow.CloseOverlay();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEACTIVATE = 0x0021;
        const int MA_ACTIVATE = 1;
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(MA_ACTIVATE);
        }

        if (msg == Win32Api.WM_DISPLAYCHANGE || msg == Win32Api.WM_DPICHANGED)
        {
            if (!_isApplyingWorkArea)
            {
                _isApplyingWorkArea = true;
                try
                {
                    _shellState.SyncTaskbarAndWorkArea();
                    _shellState.BroadcastState();
                }
                finally
                {
                    _isApplyingWorkArea = false;
                }
            }
        }
        else if (msg == (Win32Api.WM_USER + 101))
        {
            if (wParam.ToInt32() == Win32Api.ABN_FULLSCREENAPP)
            {
                bool isFsOpening = lParam != IntPtr.Zero;
                if (isFsOpening)
                {
                    SetFullscreenState(true);
                }
                else
                {
                    CheckFullscreenApp();
                }
            }
        }
        return IntPtr.Zero;
    }

    private void CheckFullscreenApp()
    {
        bool isFs = DetectFullscreenWindow();
        SetFullscreenState(isFs);
    }

    private void SetFullscreenState(bool isFullscreen)
    {
        if (_isFullscreenActive == isFullscreen) return;
        _isFullscreenActive = isFullscreen;

        Dispatcher.Invoke(() =>
        {
            if (_isFullscreenActive)
            {
                CloseAllFlyouts();
                IsHitTestVisible = false;

                // Keep AppBar HWND visible (so Windows keeps the WorkArea reserved) while clipping
                // all pixels to an empty 0x0 region and sending z-order behind the fullscreen app.
                if (_hwnd != IntPtr.Zero)
                {
                    IntPtr emptyRgn = Win32Api.CreateRectRgn(0, 0, 0, 0);
                    if (Win32Api.SetWindowRgn(_hwnd, emptyRgn, true) == 0)
                    {
                        Win32Api.DeleteObject(emptyRgn);
                    }
                    if (TaskbarWebView?.Handle is IntPtr childHwnd && childHwnd != IntPtr.Zero)
                    {
                        IntPtr childEmptyRgn = Win32Api.CreateRectRgn(0, 0, 0, 0);
                        if (Win32Api.SetWindowRgn(childHwnd, childEmptyRgn, true) == 0)
                        {
                            Win32Api.DeleteObject(childEmptyRgn);
                        }
                    }
                    Win32Api.SetWindowPos(_hwnd, new IntPtr(1), 0, 0, 0, 0,
                        Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_NOACTIVATE);
                }
            }
            else
            {
                if (_shellState.Settings.EnableWinZenTaskbar)
                {
                    IsHitTestVisible = true;
                    if (Visibility != Visibility.Visible)
                    {
                        Visibility = Visibility.Visible;
                    }
                    _lastBackdropSig = "";
                    ApplyTaskbarCornerRegion();
            _realtimeBlur.Invalidate();
                    RestoreTopmostAfterFullscreen();
                    TaskbarWebView?.InvalidateVisual();
                    _ = System.Threading.Tasks.Task.Delay(180).ContinueWith(_ =>
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (!_isFullscreenActive && _shellState.Settings.EnableWinZenTaskbar)
                            {
                                RestoreTopmostAfterFullscreen();
                            }
                        });
                    });
                }
            }
        });
    }

    private void RestoreTopmostAfterFullscreen()
    {
        if (_hwnd == IntPtr.Zero) return;
        const uint flags = Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_NOACTIVATE | Win32Api.SWP_SHOWWINDOW;
        // Bump NOTOPMOST -> TOPMOST so Windows DWM reliably promotes the HWND back above active/closing overlays
        Win32Api.SetWindowPos(_hwnd, new IntPtr(-2), 0, 0, 0, 0, flags);
        Win32Api.SetWindowPos(_hwnd, Win32Api.HWND_TOPMOST, 0, 0, 0, 0, flags);
        Win32Api.InvalidateRect(_hwnd, IntPtr.Zero, true);
    }

    private bool DetectFullscreenWindow()
    {
        IntPtr fgWnd = Win32Api.GetForegroundWindow();
        if (fgWnd == IntPtr.Zero) return false;

        // Ignore our own taskbar, settings window, and all internal shell flyouts
        if (fgWnd == _hwnd) return _isFullscreenActive;
        Win32Api.GetWindowThreadProcessId(fgWnd, out uint fgPid);
        if (fgPid == Environment.ProcessId) return _isFullscreenActive;

        if (_controlCenterFlyout != null && _controlCenterFlyout.IsVisible)
        {
            try
            {
                if (new WindowInteropHelper(_controlCenterFlyout).Handle == fgWnd)
                    return false;
            }
            catch { }
        }
        if (_brightnessFlyout != null && _brightnessFlyout.IsVisible)
        {
            try
            {
                if (new WindowInteropHelper(_brightnessFlyout).Handle == fgWnd)
                    return false;
            }
            catch { }
        }

        // Ignore shell desktop window (Progman, WorkerW, native taskbar)
        IntPtr shellWnd = Win32Api.GetShellWindow();
        if (fgWnd == shellWnd) return false;

        var sbClass = new StringBuilder(256);
        Win32Api.GetClassName(fgWnd, sbClass, sbClass.Capacity);
        string className = sbClass.ToString();
        if (className == "Progman" || className == "WorkerW" || className == "Shell_TrayWnd" || className == "Shell_SecondaryTrayWnd")
            return false;

        if (className.Contains("WinZenShell") || className.StartsWith("HwndWrapper[WinZenShell", StringComparison.OrdinalIgnoreCase))
            return false;

        // Must be visible, non-minimized, and non-cloaked
        if (!Win32Api.IsWindowVisible(fgWnd) || Win32Api.IsIconic(fgWnd))
            return false;

        if (Win32Api.DwmGetWindowAttribute(fgWnd, Win32Api.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        // Get window bounds
        if (!Win32Api.GetWindowRect(fgWnd, out Win32Api.RECT fgRect))
            return false;

        // Get monitor info of foreground window
        IntPtr hMon = Win32Api.MonitorFromWindow(fgWnd, Win32Api.MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return false;

        var mi = new Win32Api.MONITORINFO { cbSize = Marshal.SizeOf<Win32Api.MONITORINFO>() };
        if (!Win32Api.GetMonitorInfo(hMon, ref mi)) return false;

        // If multi-monitor, verify window is on the same monitor as the taskbar
        IntPtr tbMon = Win32Api.MonitorFromWindow(_hwnd, Win32Api.MONITOR_DEFAULTTONEAREST);
        if (tbMon != IntPtr.Zero && hMon != tbMon) return false;

        // Check if foreground window completely covers or exceeds the monitor
        bool coversMonitor = fgRect.Left <= mi.rcMonitor.Left &&
                             fgRect.Top <= mi.rcMonitor.Top &&
                             fgRect.Right >= mi.rcMonitor.Right &&
                             fgRect.Bottom >= mi.rcMonitor.Bottom;

        if (!coversMonitor) return false;

        // If RespectDesktopWorkArea is enabled, a standard maximized window's rect is bounded by rcWork.
        // It cannot reach or exceed rcMonitor.Bottom.
        // Therefore, if it covers the entire rcMonitor, it is running in true fullscreen (video, game, F11, etc.)!
        if (_shellState.Settings.RespectDesktopWorkArea)
            return true;

        // If work area is not respected, check whether window style removes WS_CAPTION
        int style = Win32Api.GetWindowLong(fgWnd, Win32Api.GWL_STYLE);
        bool hasCaption = (style & Win32Api.WS_CAPTION) == Win32Api.WS_CAPTION;
        return !hasCaption;
    }
}
