using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace PulseRig;

internal sealed partial class MiniMonitorForm
{
    private const int ResizableWindowStyles = 0x00040000 | 0x00080000 | 0x00020000 | 0x00010000;
    private const int NonClientSize = 0x0083;
    private const int HitTest = 0x0084;
    private const int NonClientPaint = 0x0085;
    private const int NonClientActivate = 0x0086;
    private const int ThemeChanged = 0x031A;
    private const int DwmCompositionChanged = 0x031E;
    private const int DwmCornerPreference = 33;
    private const int DwmBorderColor = 34;
    private const int Caption = 2;
    private const int LeftEdge = 10, RightEdge = 11, TopEdge = 12;
    private const int TopLeft = 13, TopRight = 14, BottomEdge = 15, BottomLeft = 16, BottomRight = 17;
    private static readonly Font CaptionTitleFont = new("Segoe UI Semibold", 10);
    private static readonly Font CaptionIconFont = new("Segoe MDL2 Assets", 9);
    private readonly Button _minimizeButton = CreateCaptionButton("Minimize", "\uE921");
    private readonly Button _maximizeButton = CreateCaptionButton("Maximize", "\uE922");
    private readonly Button _closeButton = CreateCaptionButton("Close", "\uE8BB");
    private CaptionColors _captionColors = CaptionColors.For("neon-rider");

    private int ChromePixels(int logicalPixels) => (logicalPixels * DeviceDpi + 48) / 96;
    private int CaptionHeight => ChromePixels(40);
    private int ResizeBorder => WindowState == FormWindowState.Maximized ? 0 : ChromePixels(6);

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.Style |= ResizableWindowStyles;
            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDwmFrame(Handle);
    }

    private static void ApplyDwmFrame(IntPtr window)
    {
        int roundCorners = 2;
        int noWindowsBorder = unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(window, DwmCornerPreference, ref roundCorners, sizeof(int));
        DwmSetWindowAttribute(window, DwmBorderColor, ref noWindowsBorder, sizeof(int));
    }

    private void InitializeCaption()
    {
        FormBorderStyle = FormBorderStyle.None;
        DoubleBuffered = true;
        ResizeRedraw = true;
        _minimizeButton.Click += (_, _) => WindowState = FormWindowState.Minimized;
        _maximizeButton.Click += (_, _) => WindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal
            : FormWindowState.Maximized;
        _closeButton.Click += (_, _) => Close();
        Controls.AddRange([_minimizeButton, _maximizeButton, _closeButton]);
        Resize += (_, _) => PositionCaption();
        DpiChanged += (_, _) => PositionCaption();
        ApplyCaptionTheme();
        PositionCaption();
    }

    private static Button CreateCaptionButton(string name, string glyph)
    {
        var button = new Button
        {
            AccessibleName = name,
            Text = glyph,
            Font = CaptionIconFont,
            FlatStyle = FlatStyle.Flat,
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderSize = 0;
        return button;
    }

    private void PositionCaption()
    {
        int edge = ResizeBorder;
        int width = ChromePixels(40);
        int height = CaptionHeight - edge - 1;
        Padding = new Padding(edge, CaptionHeight, edge, edge);
        _closeButton.SetBounds(ClientSize.Width - edge - width, edge, width, height);
        _maximizeButton.SetBounds(_closeButton.Left - width, edge, width, height);
        _minimizeButton.SetBounds(_maximizeButton.Left - width, edge, width, height);

        bool maximized = WindowState == FormWindowState.Maximized;
        _maximizeButton.Text = maximized ? "\uE923" : "\uE922";
        _maximizeButton.AccessibleName = maximized ? "Restore" : "Maximize";
    }

    private void ApplyCaptionTheme()
    {
        _captionColors = CaptionColors.For(_theme);
        BackColor = _captionColors.Background;
        ForeColor = _captionColors.Text;
        foreach (var button in new[] { _minimizeButton, _maximizeButton, _closeButton })
        {
            button.BackColor = BackColor;
            button.ForeColor = ForeColor;
            button.FlatAppearance.MouseOverBackColor = _captionColors.Hover;
            button.FlatAppearance.MouseDownBackColor = _captionColors.Hover;
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Width < 1 || ClientSize.Height < 1)
            return;

        int markSize = ChromePixels(18);
        int left = ChromePixels(13);
        var mark = new Rectangle(left, (CaptionHeight - markSize) / 2, markSize, markSize);
        int corner = ChromePixels(7);
        using var markPath = new GraphicsPath();
        markPath.AddArc(mark.Left, mark.Top, corner, corner, 180, 90);
        markPath.AddArc(mark.Right - corner, mark.Top, corner, corner, 270, 90);
        markPath.AddArc(mark.Right - corner, mark.Bottom - corner, corner, corner, 0, 90);
        markPath.AddArc(mark.Left, mark.Bottom - corner, corner, corner, 90, 90);
        markPath.CloseFigure();
        using var markBrush = new LinearGradientBrush(mark, _captionColors.Accent, _captionColors.Secondary, 135f);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.FillPath(markBrush, markPath);

        int titleLeft = mark.Right + ChromePixels(9);
        var titleBounds = new Rectangle(titleLeft, 0, Math.Max(0, _minimizeButton.Left - titleLeft - 4), CaptionHeight);
        TextRenderer.DrawText(e.Graphics, "PulseRig · Mini Monitor", CaptionTitleFont, titleBounds, ForeColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

        var line = new Rectangle(0, CaptionHeight - 1, ClientSize.Width, 1);
        using var lineBrush = new LinearGradientBrush(line, _captionColors.Accent, _captionColors.Secondary, 0f);
        e.Graphics.FillRectangle(lineBrush, line);
    }

    private bool HandleCaptionMessage(ref Message message)
    {
        if (message.Msg == NonClientPaint && !IsIconic(message.HWnd))
        {
            // The client area already contains the entire custom frame.
            message.Result = IntPtr.Zero;
            return true;
        }

        if (message.Msg == NonClientSize && message.LParam != IntPtr.Zero)
        {
            if (IsZoomed(message.HWnd))
            {
                var rect = Marshal.PtrToStructure<NativeRect>(message.LParam);
                var area = Screen.FromRectangle(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)).WorkingArea;
                Marshal.StructureToPtr(new NativeRect
                {
                    Left = area.Left, Top = area.Top, Right = area.Right, Bottom = area.Bottom
                }, message.LParam, false);
            }
            message.Result = IntPtr.Zero;
            return true;
        }

        if (message.Msg != HitTest)
            return false;

        long packed = message.LParam.ToInt64();
        var point = PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
        if (!ClientRectangle.Contains(point))
            return false;

        int border = ResizeBorder;
        bool left = point.X < border;
        bool right = point.X >= ClientSize.Width - border;
        bool top = point.Y < border;
        bool bottom = point.Y >= ClientSize.Height - border;
        int hit = (left, right, top, bottom) switch
        {
            (true, _, true, _) => TopLeft,
            (_, true, true, _) => TopRight,
            (true, _, _, true) => BottomLeft,
            (_, true, _, true) => BottomRight,
            (true, _, _, _) => LeftEdge,
            (_, true, _, _) => RightEdge,
            (_, _, true, _) => TopEdge,
            (_, _, _, true) => BottomEdge,
            _ when point.Y < CaptionHeight && point.X < _minimizeButton.Left => Caption,
            _ => 0
        };
        if (hit == 0)
            return false;

        message.Result = new IntPtr(hit);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    private sealed record CaptionColors(Color Background, Color Text, Color Accent, Color Secondary, Color Hover)
    {
        public static CaptionColors For(string theme)
        {
            var (background, text, accent, secondary, hover) = theme switch
            {
                "afterglow" => ("#0e0b13", "#f5effa", "#67e8f9", "#f472b6", "#20192c"),
                "minimal-dark" => ("#101216", "#f1f5f9", "#38bdf8", "#818cf8", "#1f242c"),
                "clean-light" => ("#f2f5f9", "#0f172a", "#0284c7", "#db2777", "#e8eef6"),
                _ => ("#0b0e16", "#eef3fb", "#5ce1e6", "#ff6ec7", "#171d2d")
            };
            return new CaptionColors(ColorTranslator.FromHtml(background), ColorTranslator.FromHtml(text),
                ColorTranslator.FromHtml(accent), ColorTranslator.FromHtml(secondary), ColorTranslator.FromHtml(hover));
        }
    }
}
