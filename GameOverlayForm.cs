using System.Runtime.InteropServices;
using PulseRig.Models;
using PulseRig.Services;

namespace PulseRig;

internal sealed class GameOverlayForm : Form
{
    private const int ClickThrough = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
    private const int NoActivationHitTest = 0x0084;
    private readonly Font _valueFont = new("Segoe UI Semibold", 12);
    private (string Name, string Value)[] _rows = [];
    private int _columns = 1;
    private const int RowHeight = 25;
    private const int MarginSize = 8;

    public GameOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Opacity = 0.88;
        DoubleBuffered = true;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= ClickThrough | ToolWindow | NoActivate;
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == NoActivationHitTest)
        {
            message.Result = new IntPtr(-1); // HTTRANSPARENT
            return;
        }
        base.WndProc(ref message);
    }

    public bool UpdateReadings(Rectangle gameArea, SystemTelemetrySnapshot snapshot,
        MiniMonitorConfig settings, GameOverlayConfig overlay, string theme, double? fps)
    {
        var readings = MonitorReadings.ForOverlay(snapshot, settings, overlay);
        if (readings.Length == 0)
            return false;

        var current = snapshot.Sensors.DistinctBy(sensor => sensor.Id).ToDictionary(sensor => sensor.Id);
        var rows = readings.Select(reading =>
        {
            current.TryGetValue(reading.Id, out var sensor);
            bool isFps = reading.Id == MonitorReadings.FpsId;
            var defaultName = isFps ? "Game FPS" : sensor?.Name ?? reading.Name;
            var label = settings.TileLabels.GetValueOrDefault(reading.Id, defaultName);
            var unit = isFps ? "FPS" : sensor?.Unit ?? reading.Unit ?? "";
            var value = isFps ? fps : sensor?.Value;
            string formatted = value is double number
                ? number.ToString(unit is "RPM" or "MHz" or "%" or "FPS" ? "0" : "0.#")
                    + (unit.Length == 0 || unit == "%" ? unit : " " + unit)
                : "—";
            return (label, formatted);
        }).ToArray();

        int rowsPerColumn = Math.Max(1, (gameArea.Height - MarginSize * 4) / RowHeight);
        int columns = (rows.Length + rowsPerColumn - 1) / rowsPerColumn;
        int columnWidth = Math.Min(225, Math.Max(1, (gameArea.Width - MarginSize * 4) / columns));
        var size = new Size(
            columnWidth * columns + MarginSize * 2,
            Math.Min(rows.Length, rowsPerColumn) * RowHeight + MarginSize * 2);
        var bounds = new Rectangle(overlay.PositionIn(gameArea, size), size);
        var (background, foreground) = theme switch
        {
            "afterglow" => (Color.FromArgb(14, 11, 19), Color.FromArgb(245, 239, 250)),
            "minimal-dark" => (Color.FromArgb(16, 18, 22), Color.FromArgb(241, 245, 249)),
            "clean-light" => (Color.FromArgb(242, 245, 249), Color.FromArgb(15, 23, 42)),
            _ => (Color.FromArgb(11, 14, 22), Color.FromArgb(238, 243, 251))
        };
        if (_rows.SequenceEqual(rows) && _columns == columns && Bounds == bounds &&
            BackColor == background && ForeColor == foreground)
            return true;

        _rows = rows;
        _columns = columns;
        BackColor = background;
        ForeColor = foreground;
        Bounds = bounds;
        Invalidate();
        return true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int rowsPerColumn = Math.Max(1, (ClientSize.Height - MarginSize * 2) / RowHeight);
        int columnWidth = (ClientSize.Width - MarginSize * 2) / _columns;
        const TextFormatFlags textStyle = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        for (int index = 0; index < _rows.Length; index++)
        {
            var (name, value) = _rows[index];
            int x = MarginSize + index / rowsPerColumn * columnWidth;
            int y = MarginSize + index % rowsPerColumn * RowHeight;
            int valueWidth = Math.Min(columnWidth, TextRenderer.MeasureText(value, _valueFont).Width + 5);
            var valueBounds = new Rectangle(x + columnWidth - valueWidth, y, valueWidth, RowHeight);
            TextRenderer.DrawText(e.Graphics, value, _valueFont, valueBounds, ForeColor,
                textStyle | TextFormatFlags.Right);
            if (name.Length > 0 && valueWidth < columnWidth)
            {
                var nameBounds = new Rectangle(x, y, columnWidth - valueWidth, RowHeight);
                TextRenderer.DrawText(e.Graphics, name, Font, nameBounds, ForeColor, textStyle);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _valueFont.Dispose();
        base.Dispose(disposing);
    }
}

internal static class OverlayWindows
{
    public const int HotkeyMessage = 0x0312;
    public const int HotkeyId = 1;
    private const uint CtrlShiftNoRepeat = 0x4006;

    public static bool Register(IntPtr window) => RegisterHotKey(window, HotkeyId, CtrlShiftNoRepeat, (uint)Keys.F11);
    public static void Unregister(IntPtr window) => UnregisterHotKey(window, HotkeyId);

    public static int ForegroundProcess()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || window == GetShellWindow())
            return 0;
        GetWindowThreadProcessId(window, out uint process);
        return (int)process;
    }

    public static Rectangle GameArea(int gameProcessId)
    {
        var window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out uint process);
        if (process != gameProcessId || !GetClientRect(window, out var rect))
            return Rectangle.Empty;

        var point = new NativePoint();
        if (!ClientToScreen(window, ref point))
            return Rectangle.Empty;

        var area = new Rectangle(point.X, point.Y, rect.Right, rect.Bottom);
        return Rectangle.Intersect(area, Screen.FromHandle(window).Bounds);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rectangle);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }
}
