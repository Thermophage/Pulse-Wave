using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using PulseRig.Models;

namespace PulseRig;

internal sealed partial class MiniMonitorForm : Form
{
    private const string PageUrl = "https://pulserig.local/mini-monitor.html";
    private const int DisplayChangedMessage = 0x007E;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly WebView2 _webView = new() { Dock = DockStyle.Fill };
    private MiniMonitorConfig _settings;
    private string _theme;
    private SystemTelemetrySnapshot? _snapshot;
    private bool _ready;

    public MiniMonitorForm(
        CoreWebView2Environment environment,
        MiniMonitorConfig settings,
        string theme,
        Action<MiniMonitorBounds> saveBounds,
        Action<MiniMonitorReading[]> saveReadingOrder,
        Action<MiniMonitorLabelChange> saveReadingLabel)
    {
        _settings = settings;
        _theme = theme;
        Text = "PulseRig Mini Monitor";
        TopMost = settings.AlwaysOnTop;
        MinimumSize = new Size(300, 200);
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(11, 14, 22);
        _webView.DefaultBackgroundColor = BackColor;
        Controls.Add(_webView);
        InitializeCaption();

        if (settings.Bounds is { Width: > 0, Height: > 0 } saved)
            Bounds = new Rectangle(saved.X, saved.Y, saved.Width, saved.Height);
        else
        {
            var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
            Bounds = new Rectangle(workArea.Right - 416, workArea.Top + 16, 400, 300);
        }
        FitOnScreen();

        Shown += async (_, _) => await InitializeAsync(environment, saveReadingOrder, saveReadingLabel);
        FormClosing += (_, _) =>
        {
            var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (bounds.Width > 0 && bounds.Height > 0)
                saveBounds(new MiniMonitorBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        };
    }

    public void ApplySettings(MiniMonitorConfig settings, string theme)
    {
        _settings = settings;
        _theme = theme;
        TopMost = settings.AlwaysOnTop;
        ApplyCaptionTheme();
        SendSettings();
    }

    public void UpdateTelemetry(SystemTelemetrySnapshot snapshot)
    {
        _snapshot = snapshot;
        Post("telemetry", new { snapshot.Sensors, snapshot.SuggestedWidgetReadings });
    }

    protected override void WndProc(ref Message message)
    {
        if (HandleCaptionMessage(ref message))
            return;

        // Let Windows process activation without repainting its frame over ours.
        if (message.Msg == NonClientActivate && !IsIconic(message.HWnd))
            message.LParam = new IntPtr(-1);
        base.WndProc(ref message);
        if (message.Msg is NonClientActivate or ThemeChanged or DwmCompositionChanged)
            ApplyDwmFrame(message.HWnd);

        if (message.Msg == DisplayChangedMessage && WindowState == FormWindowState.Normal)
            FitOnScreen();
    }

    private void FitOnScreen()
    {
        var workArea = Screen.FromRectangle(Bounds).WorkingArea;
        int width = Math.Min(Bounds.Width, workArea.Width);
        int height = Math.Min(Bounds.Height, workArea.Height);
        Bounds = new Rectangle(
            Math.Clamp(Left, workArea.Left, workArea.Right - width),
            Math.Clamp(Top, workArea.Top, workArea.Bottom - height),
            width,
            height);
    }

    private async Task InitializeAsync(
        CoreWebView2Environment environment,
        Action<MiniMonitorReading[]> saveReadingOrder,
        Action<MiniMonitorLabelChange> saveReadingLabel)
    {
        try
        {
            await _webView.EnsureCoreWebView2Async(environment);
            if (IsDisposed)
                return;

            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(
                "pulserig.local",
                Path.Combine(AppContext.BaseDirectory, "wwwroot"),
                CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting += (_, args) => args.Cancel = args.Uri != PageUrl;
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.WebMessageReceived += (_, args) =>
            {
                if (args.Source != PageUrl)
                    return;

                using var message = JsonDocument.Parse(args.WebMessageAsJson);
                var root = message.RootElement;
                if (root.ValueKind == JsonValueKind.String && root.GetString() == "ready")
                {
                    _ready = true;
                    SendSettings();
                    if (_snapshot is { } snapshot)
                        UpdateTelemetry(snapshot);
                }
                else if (_ready && root.ValueKind == JsonValueKind.Object)
                {
                    try
                    {
                        if (root.TryGetProperty("reorder", out var order) &&
                            order.Deserialize<MiniMonitorReading[]>(JsonOptions) is { } readings)
                            saveReadingOrder(readings);
                        if (root.TryGetProperty("rename", out var rename) &&
                            rename.Deserialize<MiniMonitorLabelChange>(JsonOptions) is { } label)
                            saveReadingLabel(label);
                    }
                    catch (JsonException)
                    {
                        // Ignore malformed tile messages.
                    }
                }
            };
            core.Navigate(PageUrl);
        }
        catch (Exception) when (IsDisposed)
        {
            // The window can close while the WebView is starting.
        }
        catch (Exception)
        {
            _webView.Visible = false;
            Controls.Add(new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = Color.White,
                TextAlign = ContentAlignment.MiddleCenter,
                Text = "The mini monitor could not open. Close it and try again."
            });
        }
    }

    private void SendSettings() => Post("settings", new { theme = _theme, config = _settings });

    private void Post<T>(string type, T payload)
    {
        if (_ready && !IsDisposed)
            _webView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type, payload }, JsonOptions));
    }
}
