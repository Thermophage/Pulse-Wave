using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using PulseRig.Models;
using PulseRig.Services;

namespace PulseRig;

public sealed class MainForm : Form
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ConfigService _configService = new();
    private readonly HardwareMonitorService _hw = new();
    private readonly FanCurveEngine _fanEngine = new();
    private readonly LampArrayService _lampArray = new();
    private readonly OpenRgbClient _openRgb = new();
    private readonly LightingEngine _lighting;

    private readonly WebView2 _webView = new();
    private readonly NotifyIcon _trayIcon = new();
    private readonly ContextMenuStrip _trayMenu = new();
    private MiniMonitorForm? _miniMonitor;
    private GameOverlayForm? _gameOverlay;
    private Process? _gameTarget;
    private volatile GameFpsCapture? _gameFps;
    private readonly System.Windows.Forms.Timer _gameOverlayTimer = new() { Interval = 250 };
    private bool _overlayHotkeyRegistered;
    private string _gameOverlayStatus = "";

    private AppConfig _config;
    private SystemTelemetrySnapshot? _latestSnapshot;
    private CancellationTokenSource? _cts;
    private bool _allowClose;
    private bool _webReady;
    private readonly object _configSync = new();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainForm(bool startMinimized)
    {
        _config = _configService.Load();
        _config.StartWithWindows = StartupService.IsEnabled();
        _lighting = new LightingEngine(_lampArray, _openRgb);

        Text = "PulseRig — Hardware & Lighting Control";
        Width = 1360;
        Height = 860;
        MinimumSize = new Size(1020, 680);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(13, 16, 23);
        Icon = CreateAppIcon();

        _webView.Dock = DockStyle.Fill;
        _webView.DefaultBackgroundColor = Color.FromArgb(13, 16, 23);
        Controls.Add(_webView);

        SetupTray();
        _gameOverlayTimer.Tick += (_, _) => RefreshGameOverlay();

        Load += async (_, _) =>
        {
            SetDarkTitleBar(this, true);
            await InitializeAsync();
            if (startMinimized || _config.StartMinimized)
            {
                HideToTray();
            }
        };

        FormClosing += OnFormClosing;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _overlayHotkeyRegistered = OverlayWindows.Register(Handle);
        _gameOverlayStatus = _overlayHotkeyRegistered
            ? "Ready. Focus the game, then press Ctrl + Shift + F11."
            : "Ctrl + Shift + F11 could not be registered. Close the app using that shortcut and restart PulseRig.";
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (_overlayHotkeyRegistered)
            OverlayWindows.Unregister(Handle);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == OverlayWindows.HotkeyMessage && message.WParam == OverlayWindows.HotkeyId)
        {
            ToggleGameOverlay();
            return;
        }
        base.WndProc(ref message);
    }

    private void ToggleGameOverlay()
    {
        if (_gameTarget != null)
        {
            StopGameOverlay();
            return;
        }

        int targetId = OverlayWindows.ForegroundProcess();
        if (targetId <= 0 || targetId == Environment.ProcessId)
        {
            SetGameOverlayStatus("Focus a game window before pressing the overlay shortcut.");
            return;
        }

        try
        {
            _gameTarget = Process.GetProcessById(targetId);
        }
        catch (ArgumentException)
        {
            SetGameOverlayStatus("The selected game has closed.");
            return;
        }

        _gameFps = GameFpsCapture.Start(targetId, out string? error);
        SetGameOverlayStatus(error ?? "Overlay active. Press Ctrl + Shift + F11 again to stop.");
        _gameOverlay = new GameOverlayForm();
        _gameOverlayTimer.Start();
        RefreshGameOverlay();
    }

    private void RefreshGameOverlay()
    {
        if (_gameTarget is not { } target || _gameOverlay is not { } overlay)
            return;

        try
        {
            if (target.HasExited)
            {
                StopGameOverlay();
                return;
            }
        }
        catch (Win32Exception)
        {
            StopGameOverlay();
            SetGameOverlayStatus("PulseRig could not read the selected process.");
            return;
        }

        var fps = _gameFps;
        if (fps != null && !fps.IsRunning)
        {
            _gameFps = null;
            fps.Dispose();
            SetGameOverlayStatus("PresentMon stopped. Hardware readings are still available.");
        }

        var area = OverlayWindows.GameArea(target.Id);
        if (area.Width < 100 || area.Height < 65 || _latestSnapshot is not { } snapshot)
        {
            overlay.Hide();
            return;
        }

        bool show = overlay.UpdateReadings(area, snapshot, _config.MiniMonitor, _config.GameOverlay,
            _config.Theme, _gameFps?.Fps);
        if (!show)
            overlay.Hide();
        else if (!overlay.Visible)
            overlay.Show();
    }

    private void StopGameOverlay()
    {
        _gameOverlayTimer.Stop();
        var fps = _gameFps;
        _gameFps = null;
        fps?.Dispose();
        _gameTarget?.Dispose();
        _gameTarget = null;
        _gameOverlay?.Dispose();
        _gameOverlay = null;
        SetGameOverlayStatus("Overlay off. Focus the game and press Ctrl + Shift + F11 to start again.");
    }

    private void SetGameOverlayStatus(string status)
    {
        _gameOverlayStatus = status;
        PushToUi("gameOverlayStatus", status);
    }

    internal static void SetDarkTitleBar(Form form, bool enabled)
    {
        try
        {
            int dark = enabled ? 1 : 0;
            DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
        }
        catch
        {
            // Ignore on unsupported Windows builds.
        }
    }

    private void SetupTray()
    {
        _trayIcon.Icon = Icon;
        _trayIcon.Text = "PulseRig";
        _trayIcon.Visible = true;
        _trayIcon.DoubleClick += (_, _) => ShowFromTray();
        RebuildTrayMenu();
        _trayIcon.ContextMenuStrip = _trayMenu;
    }

    private void RebuildTrayMenu()
    {
        _trayMenu.Items.Clear();

        var openItem = new ToolStripMenuItem("Open PulseRig");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => ShowFromTray();
        _trayMenu.Items.Add(openItem);
        var miniMonitorItem = new ToolStripMenuItem("Show mini monitor");
        miniMonitorItem.Click += (_, _) => ShowMiniMonitor();
        _trayMenu.Items.Add(miniMonitorItem);
        _trayMenu.Items.Add(new ToolStripSeparator());

        foreach (var profile in _config.Profiles)
        {
            var item = new ToolStripMenuItem($"Profile: {profile.Name}")
            {
                Checked = string.Equals(profile.Name, _config.ActiveProfile, StringComparison.OrdinalIgnoreCase)
            };
            var pName = profile.Name;
            item.Click += (_, _) => SwitchProfile(pName);
            _trayMenu.Items.Add(item);
        }

        _trayMenu.Items.Add(new ToolStripSeparator());
        var autoFans = new ToolStripMenuItem("Restore All Fans to BIOS Auto");
        autoFans.Click += (_, _) => RestoreAllFans();
        _trayMenu.Items.Add(autoFans);

        var exitItem = new ToolStripMenuItem("Exit PulseRig");
        exitItem.Click += (_, _) =>
        {
            _allowClose = true;
            Close();
        };
        _trayMenu.Items.Add(exitItem);
    }

    private async Task InitializeAsync()
    {
        _hw.Open();
        await _lampArray.RefreshAsync();
        _openRgb.EnsureConnected(_config.OpenRgbHost, _config.OpenRgbPort, forceNow: true);

        var userDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PulseRig",
            "WebView2");
        Directory.CreateDirectory(userDataFolder);

        var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
        await _webView.EnsureCoreWebView2Async(env);

        var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
        _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "pulserig.local",
            wwwroot,
            CoreWebView2HostResourceAccessKind.Allow);

        _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
        _webView.CoreWebView2.Navigate("https://pulserig.local/index.html");

        StartBackgroundLoops();
    }

    private void StartBackgroundLoops()
    {
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        // Hardware polling + fan curves loop.
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                int delayMs = 1000;
                try
                {
                    AppConfig cfgSnapshot;
                    ProfileConfig activeProfile;
                    lock (_configSync)
                    {
                        cfgSnapshot = _config;
                        delayMs = Math.Clamp(cfgSnapshot.PollIntervalMs, 400, 5000);
                        activeProfile = GetActiveProfileInternal();
                    }

                    _openRgb.EnsureConnected(cfgSnapshot.OpenRgbHost, cfgSnapshot.OpenRgbPort);

                    var status = new Dictionary<string, string>
                    {
                        ["lampArray"] = _lampArray.Status,
                        ["openRgb"] = _openRgb.Status
                    };

                    var snap = MonitorReadings.WithGameFps(_hw.Poll(activeProfile.Name, status), _gameFps?.Fps);
                    _fanEngine.ApplyRules(_hw, activeProfile, snap);
                    _latestSnapshot = snap;

                    PushToUi("telemetry", snap);
                    UpdateTrayTooltip(snap);
                }
                catch
                {
                    // Keep polling loop resilient.
                }

                try
                {
                    await Task.Delay(delayMs, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, token);

        // Lighting animation / sync loop (~15 Hz for smooth waves without high CPU).
        _ = Task.Run(async () =>
        {
            var last = DateTimeOffset.UtcNow;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var now = DateTimeOffset.UtcNow;
                    var dt = Math.Clamp((now - last).TotalSeconds, 0.02, 0.25);
                    last = now;

                    ProfileConfig activeProfile;
                    lock (_configSync)
                    {
                        activeProfile = GetActiveProfileInternal();
                    }

                    if (_latestSnapshot != null)
                    {
                        _lighting.Tick(activeProfile, _latestSnapshot, dt);
                    }
                }
                catch
                {
                    // Keep lighting loop resilient.
                }

                try
                {
                    await Task.Delay(65, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, token);
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp)) return;
            var msgType = typeProp.GetString();
            root.TryGetProperty("payload", out var payload);

            switch (msgType)
            {
                case "ready":
                    _webReady = true;
                    SendBootstrap();
                    PushToUi("gameOverlayStatus", _gameOverlayStatus);
                    break;

                case "setProfile":
                    var name = payload.GetProperty("name").GetString();
                    if (!string.IsNullOrWhiteSpace(name))
                        SwitchProfile(name);
                    break;

                case "updateFanRule":
                    var rule = JsonSerializer.Deserialize<FanRuleConfig>(payload.GetRawText(), JsonOpts);
                    if (rule != null && !string.IsNullOrWhiteSpace(rule.ControlId))
                    {
                        lock (_configSync)
                        {
                            var prof = GetActiveProfileInternal();
                            prof.FanRules[rule.ControlId] = rule;
                            if (!string.IsNullOrWhiteSpace(rule.CustomName))
                            {
                                _config.CustomLabels[rule.ControlId] = rule.CustomName;
                            }
                            _configService.Save(_config);
                        }
                        if (_latestSnapshot != null)
                        {
                            _fanEngine.ApplyRules(_hw, GetActiveProfileInternal(), _latestSnapshot);
                        }
                        SendBootstrap();
                    }
                    break;

                case "updateLighting":
                    HandleLightingUpdate(payload);
                    break;

                case "updateSettings":
                    HandleSettingsUpdate(payload);
                    break;

                case "showMiniMonitor":
                    ShowMiniMonitor();
                    break;

                case "updateMiniMonitor":
                    UpdateMiniMonitor(payload);
                    break;

                case "updateGameOverlay":
                    if (JsonSerializer.Deserialize<GameOverlayConfig>(payload.GetRawText(), JsonOpts) is { } overlay)
                    {
                        lock (_configSync)
                        {
                            _config.GameOverlay = overlay with
                            {
                                Corner = overlay.Corner is "top-right" or "bottom-left" or "bottom-right"
                                    ? overlay.Corner : "top-left",
                                HorizontalInset = Math.Clamp(overlay.HorizontalInset, 0, GameOverlayConfig.MaxInset),
                                VerticalInset = Math.Clamp(overlay.VerticalInset, 0, GameOverlayConfig.MaxInset)
                            };
                            _configService.Save(_config);
                        }
                        RefreshGameOverlay();
                    }
                    break;

                case "restoreAllFans":
                    RestoreAllFans();
                    break;

                case "reconnectLighting":
                    _ = Task.Run(async () =>
                    {
                        await _lampArray.RefreshAsync();
                        _openRgb.EnsureConnected(_config.OpenRgbHost, _config.OpenRgbPort, forceNow: true);
                        _lighting.InvalidateCache();
                        SendBootstrap();
                    });
                    break;
            }
        }
        catch
        {
            // Ignore malformed UI message.
        }
    }

    private void HandleLightingUpdate(JsonElement payload)
    {
        lock (_configSync)
        {
            var prof = GetActiveProfileInternal();
            if (payload.TryGetProperty("syncAll", out var syncProp))
            {
                prof.LightingSyncAll = syncProp.GetBoolean();
            }

            if (payload.TryGetProperty("master", out var masterProp))
            {
                var master = JsonSerializer.Deserialize<LightingDeviceConfig>(masterProp.GetRawText(), JsonOpts);
                if (master != null) prof.MasterLighting = master;
            }

            if (payload.TryGetProperty("device", out var devProp))
            {
                var devCfg = JsonSerializer.Deserialize<LightingDeviceConfig>(devProp.GetRawText(), JsonOpts);
                if (devCfg != null && !string.IsNullOrWhiteSpace(devCfg.DeviceId))
                {
                    prof.DeviceLighting[devCfg.DeviceId] = devCfg;
                }
            }

            _configService.Save(_config);
            _lighting.InvalidateCache();
        }
        SendBootstrap();
    }

    private void HandleSettingsUpdate(JsonElement payload)
    {
        lock (_configSync)
        {
            if (payload.TryGetProperty("theme", out var t) && t.GetString() is string theme)
                _config.Theme = theme;
            if (payload.TryGetProperty("pollIntervalMs", out var p))
                _config.PollIntervalMs = Math.Clamp(p.GetInt32(), 400, 5000);
            if (payload.TryGetProperty("minimizeToTray", out var mt))
                _config.MinimizeToTray = mt.GetBoolean();
            if (payload.TryGetProperty("startMinimized", out var sm))
                _config.StartMinimized = sm.GetBoolean();
            if (payload.TryGetProperty("startWithWindows", out var sw))
            {
                var want = sw.GetBoolean();
                if (StartupService.SetEnabled(want))
                    _config.StartWithWindows = want;
            }
            if (payload.TryGetProperty("openRgbHost", out var h) && h.GetString() is string host)
                _config.OpenRgbHost = host;
            if (payload.TryGetProperty("openRgbPort", out var port))
                _config.OpenRgbPort = port.GetInt32();

            _configService.Save(_config);
        }
        if (_miniMonitor is { IsDisposed: false } monitor)
            monitor.ApplySettings(_config.MiniMonitor, _config.Theme);
        SendBootstrap();
    }

    private void ShowMiniMonitor()
    {
        if (_miniMonitor is { IsDisposed: false } existing)
        {
            if (existing.WindowState == FormWindowState.Minimized)
                existing.WindowState = FormWindowState.Normal;
            existing.Activate();
            return;
        }

        if (_webView.CoreWebView2?.Environment is not { } environment)
            return;

        _miniMonitor = new MiniMonitorForm(
            environment, _config.MiniMonitor, _config.Theme,
            SaveMiniMonitorBounds, SaveMiniMonitorOrder, SaveMiniMonitorLabel);
        if (_latestSnapshot is { } snapshot)
            _miniMonitor.UpdateTelemetry(snapshot);
        _miniMonitor.Show();
    }

    private void UpdateMiniMonitor(JsonElement payload)
    {
        var requested = JsonSerializer.Deserialize<MiniMonitorConfig>(payload.GetRawText(), JsonOpts);
        if (requested == null)
            return;

        lock (_configSync)
        {
            _config.MiniMonitor = requested with
            {
                Columns = Math.Clamp(requested.Columns, 1, 8),
                VisibleRows = Math.Clamp(requested.VisibleRows, 1, 8),
                Bounds = _config.MiniMonitor.Bounds,
                TileLabels = _config.MiniMonitor.TileLabels
            };
            _configService.Save(_config);
        }
        if (_miniMonitor is { IsDisposed: false } monitor)
            monitor.ApplySettings(_config.MiniMonitor, _config.Theme);
    }

    private void SaveMiniMonitorBounds(MiniMonitorBounds bounds)
    {
        lock (_configSync)
        {
            _config.MiniMonitor = _config.MiniMonitor with { Bounds = bounds };
            _configService.Save(_config);
        }
    }

    private void SaveMiniMonitorOrder(MiniMonitorReading[] readings)
    {
        if (readings.Any(reading => reading == null || string.IsNullOrWhiteSpace(reading.Id)))
            return;

        var ids = readings.Select(reading => reading.Id).ToHashSet(StringComparer.Ordinal);
        if (ids.Count != readings.Length)
            return;

        lock (_configSync)
        {
            var widget = _config.MiniMonitor;
            if (widget.Readings is { } selected && !ids.SetEquals(selected.Select(reading => reading.Id)))
            {
                // A selection change in Settings supersedes an in-progress drag.
                _miniMonitor?.ApplySettings(widget, _config.Theme);
                return;
            }

            _config.MiniMonitor = widget with { Readings = readings };
            _configService.Save(_config);
        }
        PushToUi("miniMonitorOrder", readings);
    }

    private void SaveMiniMonitorLabel(MiniMonitorLabelChange change)
    {
        if (string.IsNullOrWhiteSpace(change.Id) || change.Label?.Length > 80)
            return;

        lock (_configSync)
        {
            var widget = _config.MiniMonitor;
            var labels = new Dictionary<string, string>(widget.TileLabels, StringComparer.Ordinal);
            if (change.Label == null)
                labels.Remove(change.Id);
            else
                labels[change.Id] = change.Label.Trim();

            _config.MiniMonitor = widget with { TileLabels = labels };
            _configService.Save(_config);
        }
    }

    private void SwitchProfile(string profileName)
    {
        lock (_configSync)
        {
            if (_config.Profiles.All(p => !string.Equals(p.Name, profileName, StringComparison.OrdinalIgnoreCase)))
                return;

            _config.ActiveProfile = profileName;
            _configService.Save(_config);
            _fanEngine.ResetState();
            _lighting.InvalidateCache();
        }

        if (_latestSnapshot != null)
        {
            _fanEngine.ApplyRules(_hw, GetActiveProfileInternal(), _latestSnapshot);
        }

        if (InvokeRequired)
            BeginInvoke(RebuildTrayMenu);
        else
            RebuildTrayMenu();

        SendBootstrap();
    }

    private void RestoreAllFans()
    {
        lock (_configSync)
        {
            var prof = GetActiveProfileInternal();
            foreach (var rule in prof.FanRules.Values)
            {
                rule.Mode = "Auto";
            }
            _configService.Save(_config);
        }
        _fanEngine.ResetState();
        _hw.RestoreAllFansToAuto();
        SendBootstrap();
    }

    private ProfileConfig GetActiveProfileInternal()
    {
        return _config.Profiles.FirstOrDefault(p =>
                   string.Equals(p.Name, _config.ActiveProfile, StringComparison.OrdinalIgnoreCase))
               ?? _config.Profiles[0];
    }

    private void SendBootstrap()
    {
        UiBootstrapState state;
        lock (_configSync)
        {
            state = new UiBootstrapState
            {
                Config = _config,
                LightingDevices = _lighting.GetAllDevices(),
                Telemetry = _latestSnapshot ?? MonitorReadings.WithGameFps(
                    _hw.Poll(_config.ActiveProfile, new Dictionary<string, string>
                {
                    ["lampArray"] = _lampArray.Status,
                    ["openRgb"] = _openRgb.Status
                }), _gameFps?.Fps)
            };
        }
        PushToUi("bootstrap", state);
    }

    private void PushToUi<T>(string type, T payload)
    {
        if (!_webReady || IsDisposed) return;

        var envelope = JsonSerializer.Serialize(new { type, payload }, JsonOpts);
        void Post()
        {
            try
            {
                if (!IsDisposed && _webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.PostWebMessageAsJson(envelope);
                }
            }
            catch
            {
                // Ignore WebView2 post failures during shutdown.
            }
        }

        if (InvokeRequired)
            BeginInvoke((Action)Post);
        else
            Post();
    }

    private void UpdateTrayTooltip(SystemTelemetrySnapshot snap)
    {
        var cpu = snap.Sensors.FirstOrDefault(s => s.Id == "/amdcpu/0/temperature/2")?.Value;
        var gpu = snap.Sensors.FirstOrDefault(s => s.Id == "/gpu-nvidia/0/temperature/0")?.Value;
        var text = $"PulseRig ({snap.ActiveProfile}) | CPU {cpu?.ToString("0") ?? "-"}°C | GPU {gpu?.ToString("0") ?? "-"}°C";
        if (text.Length > 63) text = text[..63];

        void Update()
        {
            if (IsDisposed)
                return;
            _trayIcon.Text = text;
            if (_miniMonitor is { IsDisposed: false } monitor)
                monitor.UpdateTelemetry(snap);
        }
        if (InvokeRequired) BeginInvoke((Action)Update);
        else Update();
    }

    private void HideToTray()
    {
        ShowInTaskbar = false;
        Hide();
    }

    private void ShowFromTray()
    {
        Show();
        ShowInTaskbar = true;
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_allowClose && _config.MinimizeToTray && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _cts?.Cancel();
        _webReady = false;
        StopGameOverlay();
        _gameOverlayTimer.Dispose();
        if (_miniMonitor is { IsDisposed: false } monitor)
            monitor.Close();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _hw.Dispose();
        _openRgb.Dispose();
        _lampArray.Dispose();
    }

    private static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(64, 64);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(13, 16, 23));

        using var ringBrush = new LinearGradientBrush(
            new Point(6, 6),
            new Point(58, 58),
            Color.FromArgb(92, 225, 230),
            Color.FromArgb(255, 110, 199));
        using var ringPen = new Pen(ringBrush, 6f);
        g.DrawEllipse(ringPen, 10, 10, 44, 44);

        using var pulsePen = new Pen(Color.FromArgb(92, 225, 230), 4f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawLines(pulsePen, new[]
        {
            new PointF(16, 34),
            new PointF(25, 34),
            new PointF(30, 21),
            new PointF(36, 44),
            new PointF(41, 31),
            new PointF(49, 31)
        });

        return Icon.FromHandle(bmp.GetHicon());
    }
}
