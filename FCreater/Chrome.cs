using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private readonly Panel windowHeader = new RoundedPanel { Dock = DockStyle.Fill, Height = 42, BackColor = Surface };
    private CaptionButton restoreButton;
    private Rectangle restoredWindow;

    private void BuildWindowHeader()
    {
        FormBorderStyle = FormBorderStyle.None;
        var title = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, Padding = new Padding(6, 0, 4, 0),
            ForeColor = Ink, Text = Text, TextAlign = ContentAlignment.MiddleLeft, Font = UiFont(11, FontStyle.Bold) };
        var controls = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(5, 0, 0, 0) };
        var minimize = Caption(UiLanguage.Text("Свернуть"), "−", Color.FromArgb(248, 190, 75),
            MinimizeWindow);
        restoreButton = Caption(UiLanguage.Text("Развернуть"), "□", Color.FromArgb(100, 211, 155), ToggleMaximize);
        var close = Caption(UiLanguage.Text("Закрыть"), "×", Color.FromArgb(250, 111, 121), Close);
        controls.Controls.AddRange(new Control[] { minimize, restoreButton, close });
        windowHeader.Padding = new Padding(9, 3, 5, 3);
        windowHeader.Controls.Add(title);
        windowHeader.Controls.Add(controls);
        TextChanged += (sender, e) => title.Text = Text;
        Resize += (sender, e) =>
        {
            bool maximized = WindowState == FormWindowState.Maximized;
            restoreButton.Symbol = maximized ? "❐" : "□";
            restoreButton.AccessibleName = maximized ? UiLanguage.Text("Восстановить размер") : UiLanguage.Text("Развернуть");
            restoreButton.Invalidate();
        };
        foreach (Control surface in new Control[] { title, windowHeader })
        {
            surface.MouseDown += DragWindow;
            surface.MouseDoubleClick += (sender, e) => { if (e.Button == MouseButtons.Left) ToggleMaximize(); };
        }
    }

    private CaptionButton Caption(string name, string symbol, Color shade, Action click)
    {
        var button = new CaptionButton { Symbol = symbol, Shade = shade, AccessibleName = name,
            Size = new Size(35, 33), Margin = new Padding(2, 0, 2, 0) };
        button.Click += (sender, e) => click();
        return button;
    }

    private void ToggleMaximize()
    {
        if (WindowState == FormWindowState.Maximized)
        {
            WindowState = FormWindowState.Normal;
            return;
        }
        MaximizedBounds = Screen.FromHandle(Handle).WorkingArea;
        WindowState = FormWindowState.Maximized;
    }

    private void DragWindow(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.Clicks > 1 || fullScreen) return;
        if (WindowState == FormWindowState.Maximized)
        {
            Point pointer = Cursor.Position;
            double fraction = (pointer.X - Left) / (double)Math.Max(1, Width);
            WindowState = FormWindowState.Normal;
            Location = new Point(pointer.X - (int)(Width * fraction), pointer.Y - 16);
        }
        Point start = Cursor.Position;
        ReleaseCapture();
        int position = unchecked((int)((uint)(ushort)start.X | ((uint)(ushort)start.Y << 16)));
        SendMessage(Handle, 0xA1, (IntPtr)2, (IntPtr)position);
    }

    protected override void WndProc(ref Message message)
    {
        if (FormBorderStyle == FormBorderStyle.None)
        {
            if (message.Msg == 0x83 || message.Msg == 0x85)
            {
                message.Result = IntPtr.Zero;
                return;
            }
            if (message.Msg == 0x86)
                message.LParam = new IntPtr(-1);
        }
        base.WndProc(ref message);
        if (message.Msg != 0x84 || fullScreen || WindowState != FormWindowState.Normal || message.Result.ToInt32() != 1)
            return;
        long packed = message.LParam.ToInt64();
        Point local = PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
        const int edge = 7;
        bool left = local.X < edge, right = local.X >= ClientSize.Width - edge;
        bool top = local.Y < edge, bottom = local.Y >= ClientSize.Height - edge;
        int hit = top ? (left ? 13 : right ? 14 : 12) : bottom ? (left ? 16 : right ? 17 : 15) : left ? 10 : right ? 11 : 1;
        message.Result = (IntPtr)hit;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            if (FormBorderStyle == FormBorderStyle.None)
                parameters.Style = (parameters.Style & ~0xC00000) | 0x40000 | 0x80000 | 0x10000 | 0x20000;
            return parameters;
        }
    }

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    private void MinimizeWindow()
    {
        WindowState = FormWindowState.Minimized;
    }

    private sealed class CaptionButton : Button
    {
        internal Color Shade;
        internal string Symbol;
        private bool hover;

        internal CaptionButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle bounds = Rectangle.Inflate(ClientRectangle, -4, -4);
            using (var shape = RoundedPath(bounds, 8))
            using (var fill = new SolidBrush(Color.FromArgb(hover ? 72 : 30, Shade)))
            {
                e.Graphics.FillPath(fill, shape);
                if (Focused) using (var focus = new Pen(Shade)) e.Graphics.DrawPath(focus, shape);
            }
            using (var font = new Font("Segoe UI Symbol", 11, FontStyle.Bold))
                TextRenderer.DrawText(e.Graphics, Symbol, font, bounds, Shade,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private static Bitmap LoadCrest(int width, int height)
    {
        using (var source = ReadCrest())
        {
            var result = new Bitmap(width, height);
            using (var graphics = Graphics.FromImage(result))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float scale = Math.Min(width / (float)source.Width, height / (float)source.Height);
                float w = source.Width * scale, h = source.Height * scale;
                var target = Rectangle.Round(new RectangleF((width - w) / 2, (height - h) / 2, w, h));
                using (var clip = RoundedPath(target, (int)(Math.Min(w, h) * 0.235f))) graphics.SetClip(clip);
                graphics.DrawImage(source, target, source.Width * 0.035f, source.Height * 0.035f,
                    source.Width * 0.93f, source.Height * 0.93f, GraphicsUnit.Pixel);
            }
            return result;
        }
    }

    internal static Bitmap ReadCrest()
    {
        using (var stream = typeof(Reader).Assembly.GetManifestResourceStream("Crest.png"))
        using (var source = Image.FromStream(stream)) return new Bitmap(source);
    }

    private static class Typography
    {
        internal static readonly PrivateFontCollection Collection = new PrivateFontCollection();
        internal static readonly FontFamily Family = Load();

        private static FontFamily Load()
        {
            foreach (string file in new[] { "Inter-Regular.ttf", "Inter-Bold.ttf" })
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fonts", file);
                if (!File.Exists(path)) continue;
                AddFontResourceEx(path, 0x10, IntPtr.Zero);
                Collection.AddFontFile(path);
            }
            foreach (var family in Collection.Families)
                if (family.Name == "Inter") return family;
            return null;
        }

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        private static extern int AddFontResourceEx(string filename, uint flags, IntPtr reserved);
    }

    internal static Font UiFont(float size, FontStyle style = FontStyle.Regular, GraphicsUnit unit = GraphicsUnit.Point)
    {
        return Typography.Family == null ? new Font(UiTypeface, size, style, unit) : new Font(Typography.Family, size, style, unit);
    }
}
