using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: System.Reflection.AssemblyFileVersion("2.0.14.0")]

internal sealed class DjVu : IPageDocument
{
    private const string Library = "libdjvulibre-21.dll";
    private IntPtr context, document;
    public int Count { get; private set; }
    public bool CanReadText { get { return true; } }
    internal bool IsSelfContained
    {
        get { int kind = ddjvu_document_get_type(document); return kind == 1 || kind == 2 || kind == 4; }
    }

    internal DjVu(string path)
    {
        try
        {
            context = ddjvu_context_create("DjVuReader");
            if (context == IntPtr.Zero) throw new IOException(UiLanguage.Text("Не удалось запустить декодер DjVu."));
            ddjvu_cache_set_size(context, 32 * 1024 * 1024);
            document = ddjvu_document_create_by_filename_utf8(context, Encoding.UTF8.GetBytes(path + "\0"), 1);
            if (document == IntPtr.Zero) throw new IOException(UiLanguage.Text("Не удалось открыть документ."));
            Wait(ddjvu_document_job(document));
            Count = ddjvu_document_get_pagenum(document);
            if (Count < 1) throw new IOException(UiLanguage.Text("В документе нет страниц."));
        }
        catch { Dispose(); throw; }
    }

    private void Wait(IntPtr job)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            while (ddjvu_message_peek(context) != IntPtr.Zero) ddjvu_message_pop(context);
            int status = ddjvu_job_status(job);
            if (status == 2) return;
            if (status > 2) throw new IOException(UiLanguage.Text("Не удалось прочитать данные DjVu."));
            if (timer.Elapsed.TotalSeconds > 30) throw new IOException(UiLanguage.Text("Превышено время чтения DjVu."));
            Thread.Sleep(2);
        }
    }

    public Bitmap Render(int index, int edgeLimit = 0)
    {
        IntPtr page = ddjvu_page_create_by_pageno(document, index);
        if (page == IntPtr.Zero) throw new IOException(UiLanguage.Text("Страница недоступна."));
        IntPtr job = ddjvu_page_job(page);
        IntPtr format = IntPtr.Zero;
        try
        {
            Wait(job);
            int width = ddjvu_page_get_width(page), height = ddjvu_page_get_height(page);
            if (width <= 0 || height <= 0) throw new IOException(UiLanguage.Text("Неверный размер страницы."));
            double scale = Reader.GetRenderScale(width, height, false, edgeLimit);
            var rectangle = new NativeRect {
                Width = Math.Max(1, (int)Math.Round(width * scale)),
                Height = Math.Max(1, (int)Math.Round(height * scale))
            };
            format = ddjvu_format_create(0, 0, IntPtr.Zero);
            if (format == IntPtr.Zero) throw new IOException(UiLanguage.Text("Не удалось подготовить изображение."));
            ddjvu_format_set_row_order(format, 1);
            var bitmap = new Bitmap(rectangle.Width, rectangle.Height, PixelFormat.Format24bppRgb);
            try
            {
                float dpi = (float)(ddjvu_page_get_resolution(page) * scale);
                if (dpi > 0) bitmap.SetResolution(dpi, dpi);
                var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                    ImageLockMode.WriteOnly, bitmap.PixelFormat);
                try
                {
                    if (ddjvu_page_render(page, 0, ref rectangle, ref rectangle, format, (uint)data.Stride, data.Scan0) == 0)
                        throw new IOException(UiLanguage.Text("Не удалось отобразить страницу."));
                }
                finally { bitmap.UnlockBits(data); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
        finally
        {
            if (format != IntPtr.Zero) ddjvu_format_release(format);
            ddjvu_job_release(job);
        }
    }

    public string ReadPageText(int index, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        IntPtr expression;
        while ((expression = ddjvu_document_get_pagetext(document, index, "page")) == new IntPtr(2))
        {
            token.ThrowIfCancellationRequested();
            if (timer.Elapsed.TotalSeconds > 10) return "";
            while (ddjvu_message_peek(context) != IntPtr.Zero) ddjvu_message_pop(context);
            Thread.Sleep(10);
        }
        if (expression == IntPtr.Zero || (expression.ToInt64() & 3) != 0) return "";
        try
        {
            IntPtr data;
            UIntPtr size = miniexp_to_lstr(miniexp_nth(5, expression), out data);
            if (data == IntPtr.Zero || size.ToUInt64() > 16777216) return "";
            var bytes = new byte[(int)size.ToUInt64()];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally { ddjvu_miniexp_release(document, expression); }
    }

    public void Dispose()
    {
        if (document != IntPtr.Zero) ddjvu_job_release(ddjvu_document_job(document));
        if (context != IntPtr.Zero) ddjvu_context_release(context);
        document = context = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int X, Y, Width, Height; }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ddjvu_context_create(string name);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void ddjvu_cache_set_size(IntPtr context, uint bytes);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void ddjvu_context_release(IntPtr context);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ddjvu_document_create_by_filename_utf8(IntPtr context, byte[] path, int cache);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ddjvu_document_job(IntPtr document);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int ddjvu_document_get_pagenum(IntPtr document);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int ddjvu_document_get_type(IntPtr document);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ddjvu_message_peek(IntPtr context);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void ddjvu_message_pop(IntPtr context);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int ddjvu_job_status(IntPtr job);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void ddjvu_job_release(IntPtr job);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ddjvu_page_create_by_pageno(IntPtr document, int index);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ddjvu_page_job(IntPtr page);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int ddjvu_page_get_width(IntPtr page);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int ddjvu_page_get_height(IntPtr page);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int ddjvu_page_get_resolution(IntPtr page);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ddjvu_format_create(int style, int count, IntPtr arguments);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void ddjvu_format_set_row_order(IntPtr format, int topDown);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void ddjvu_format_release(IntPtr format);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int ddjvu_page_render(IntPtr page, int mode, ref NativeRect pageRect, ref NativeRect renderRect, IntPtr format, uint stride, IntPtr pixels);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr ddjvu_document_get_pagetext(IntPtr document, int index, string detail);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void ddjvu_miniexp_release(IntPtr document, IntPtr expression);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr miniexp_nth(int index, IntPtr expression);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern UIntPtr miniexp_to_lstr(IntPtr expression, out IntPtr data);
}

internal sealed class Splash : Form
{
    private readonly Bitmap emblem;
    private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 5000 };
    private readonly System.Windows.Forms.Timer glowFrames = new System.Windows.Forms.Timer { Interval = 33 };
    private readonly Stopwatch glowTime = new Stopwatch();
    private GpuSurface glowGpu;
    private IntPtr glowContent;
    private Size glowSize;
    private bool glowFallback;
    private readonly int graphicsLimit;

    internal Splash(int graphicsLimit)
    {
        this.graphicsLimit = graphicsLimit;
        emblem = Reader.ReadCrest();
        Rectangle screen = Screen.FromPoint(Cursor.Position).Bounds;
        int width = (int)Math.Sqrt(screen.Width * (double)screen.Height * 0.1 * 2.7);
        int height = (int)(width / 2.7);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(screen.Left + (screen.Width - width) / 2, screen.Top + (screen.Height - height) / 2, width, height);
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.Black;
        timer.Tick += (sender, e) => Close();
        glowFrames.Tick += (sender, e) => Invalidate();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        glowTime.Start();
        glowFrames.Start();
        timer.Start();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (ClientSize.Width < 20 || ClientSize.Height < 20) return;
        using (var shape = Reader.RoundedPath(ClientRectangle, 26))
        {
            Region old = Region;
            Region = new Region(shape);
            if (old != null) old.Dispose();
        }
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (keys == Keys.Escape) { Close(); return true; }
        return base.ProcessCmdKey(ref message, keys);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Black);
        double pulse = GlowPulse;
        using (var outline = Reader.RoundedPath(Rectangle.Inflate(ClientRectangle, -8, -8), 18))
        {
            for (int glow = 14; glow >= 2; glow -= 2)
                using (var pen = new Pen(Color.FromArgb((int)((14 + (14 - glow) * 2) * (0.65 + pulse * 0.55)), Color.White), glow))
                    g.DrawPath(pen, outline);
            using (var pen = new Pen(Color.FromArgb((int)(176 + pulse * 79), Color.White), 1.6f))
                g.DrawPath(pen, outline);
        }
        PaintSplashContent(g, true);
    }

    private double GlowPulse { get { return 0.5 - 0.5 * Math.Cos(glowTime.Elapsed.TotalSeconds * 2 * Math.PI / 3.4); } }

    private Rectangle SplashLogoClip()
    {
        int height = ClientSize.Height;
        double progress = Math.Min(1, glowTime.Elapsed.TotalSeconds / .85);
        int reveal = (int)Math.Ceiling(height * (1 - Math.Pow(1 - progress, 3)));
        return new Rectangle(0, height - reveal, (int)(height * .94f), reveal);
    }

    private void PaintSplashContent(Graphics g, bool revealLogo = false)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        float width = ClientSize.Width, height = ClientSize.Height;
        float emblemSide = height * 0.69f;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        float emblemWidth = emblemSide * emblem.Width / emblem.Height;
        var iconBounds = Rectangle.Round(new RectangleF(height * 0.47f - emblemWidth / 2,
            (height - emblemSide) / 2, emblemWidth, emblemSide));
        var state = g.Save();
        using (var clip = Reader.RoundedPath(iconBounds, (int)(emblemSide * 0.23f))) g.SetClip(clip);
        if (revealLogo) g.SetClip(SplashLogoClip(), CombineMode.Intersect);
        g.DrawImage(emblem, iconBounds, emblem.Width * 0.035f, emblem.Height * 0.035f,
            emblem.Width * 0.93f, emblem.Height * 0.93f, GraphicsUnit.Pixel);
        g.Restore(state);
        float divider = height * 0.97f;
        using (var rule = new Pen(Color.FromArgb(105, 105, 105)))
            g.DrawLine(rule, divider, height * 0.19f, divider, height * 0.81f);
        float textX = height * 1.1f;
        using (var title = new Font("Georgia", height * 0.195f, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Pixel))
        using (var brush = new LinearGradientBrush(new RectangleF(textX, height * 0.19f, width - textX, height * 0.26f),
            Color.White, Color.FromArgb(200, 200, 200), LinearGradientMode.Vertical))
            g.DrawString(Reader.AppName, title, brush, textX, height * 0.19f);
        DrawLine(g, "Edit by ferget", textX, height * 0.48f, height * 0.10f, FontStyle.Regular, Color.FromArgb(216, 226, 239));
        DrawLine(g, "Featuring ChatGPT", textX, height * 0.63f, height * 0.085f, FontStyle.Regular, Color.FromArgb(157, 181, 210));
        DrawLine(g, Reader.BuildLabel, textX, height * 0.82f, height * 0.061f, FontStyle.Regular, Color.FromArgb(170, 190, 218));
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x000F && glowTime.IsRunning && graphicsLimit > 0 && !glowFallback && DrawGlowHardware())
        {
            GpuSurface.ValidateRect(Handle, IntPtr.Zero);
            message.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref message);
    }

    private bool DrawGlowHardware()
    {
        try
        {
            if (glowGpu == null) glowGpu = new GpuSurface(Handle, graphicsLimit);
            if (glowContent == IntPtr.Zero || glowSize != ClientSize)
            {
                GpuSurface.Release(ref glowContent);
                using (var buffer = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb))
                {
                    using (var graphics = Graphics.FromImage(buffer)) PaintSplashContent(graphics);
                    glowContent = glowGpu.Upload(buffer);
                }
                glowSize = ClientSize;
            }
            if (glowContent == IntPtr.Zero || !glowGpu.Begin(ClientSize, 0)) throw new InvalidOperationException("GPU splash unavailable");
            Rectangle logo = SplashLogoClip();
            if (logo.Height > 0) glowGpu.Draw(glowContent, ClientRectangle, 1, false, logo);
            var credits = Rectangle.FromLTRB(logo.Right, 0, ClientSize.Width, ClientSize.Height);
            if (credits.Width > 0) glowGpu.Draw(glowContent, ClientRectangle, 1, false, credits);
            glowGpu.Neon(ClientSize, (float)GlowPulse);
            if (glowGpu.End()) return true;
        }
        catch (Exception error)
        {
            if (!GpuSurface.Recoverable(error)) throw;
            Debug.WriteLine(error);
        }
        glowFallback = true;
        ReleaseGlow();
        return false;
    }

    private void ReleaseGlow()
    {
        GpuSurface.Release(ref glowContent);
        if (glowGpu != null) glowGpu.Dispose();
        glowGpu = null;
    }

    private static void DrawLine(Graphics g, string text, float x, float y, float size, FontStyle style, Color color)
    {
        using (var font = Reader.UiFont(size, style, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(color)) g.DrawString(text, font, brush, x, y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { ReleaseGlow(); timer.Dispose(); glowFrames.Dispose(); emblem.Dispose(); }
        base.Dispose(disposing);
    }
}

internal sealed partial class Reader : Form
{
    internal const string BuildLabel = "Test Build v2.14";
    internal const string AppName = "FCreater";
    private static readonly Color Ink = Color.FromArgb(235, 239, 245);
    private static readonly Color Surface = Color.FromArgb(22, 24, 28);
    private static readonly Color Muted = Color.FromArgb(166, 175, 188);
    private readonly Panel canvas = new PageViewport { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(8, 9, 11) };
    private readonly SmoothPageBox picture = new SmoothPageBox { Visible = false };
    private readonly Label hint = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        Text = UiLanguage.Text("Откройте или перетащите файл DjVu"), ForeColor = Muted };
    private readonly ToolStrip bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 4, 6, 4) };
    private readonly ToolStripTextBox pageBox = new ToolStripTextBox { AutoSize = false, Width = 48, TextBoxTextAlign = HorizontalAlignment.Center };
    private readonly ToolStripLabel countLabel = new ToolStripLabel();
    private readonly ToolStripButton open, previous, next, minus, plus, fit;
    private readonly ToolStrip drawing = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(12, 3, 12, 3) };
    private readonly ToolStripButton draw, color, undo, save;
    private readonly ToolStripDropDownButton widthBox = new ToolStripDropDownButton("4") { AutoSize = false, Width = 54 };
    private int lineWidth = 4;
    private readonly Dictionary<Mark, ToolStripButton> tools = new Dictionary<Mark, ToolStripButton>();
    private readonly List<ToolStripButton> swatches = new List<ToolStripButton>();
    private Dictionary<int, List<Stroke>> annotations = new Dictionary<int, List<Stroke>>();
    private Stroke activeStroke;
    private Color penColor = Color.FromArgb(238, 62, 75);
    private string documentPath;
    private Mark selectedTool = Mark.Pen;
    private IPageDocument document;
    private int page;
    private double zoom = 1;
    private bool busy;
    private bool shownPreview;
    private int pageTurnTarget = -1, queuedPage = -1;

    [STAThread]
    internal static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var reader = new Reader();
        using (var splash = new Splash(GraphicsLimit(reader.picture.Backend))) splash.ShowDialog();
        reader.PrepareEntrance(args.Length == 0 ? null : args[0]);
        Application.Run(reader);
    }

    private Reader()
    {
        Text = AppName;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(920, 730);
        MinimumSize = new Size(620, 420);
        StartPosition = FormStartPosition.CenterScreen;
        var home = new ToolStripButton("", LoadCrest(27, 30), (sender, e) => ShowStart())
            { ToolTipText = UiLanguage.Text("FCreater · стартовая страница"), AccessibleName = UiLanguage.Text("Стартовая страница"), ImageScaling = ToolStripItemImageScaling.None };
        bar.Items.Add(home);
        bar.Items.Add(new ToolStripLabel(AppName));
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        foreach (ToolStrip strip in new[] { bar, drawing })
        {
            strip.Font = new Font("Segoe UI", 9);
            strip.ForeColor = Ink;
            strip.BackColor = Surface;
            strip.Renderer = new DarkRenderer();
        }
        bar.Padding = new Padding(12, 6, 12, 6);
        bar.ImageScalingSize = new Size(24, 24);
        pageBox.BorderStyle = BorderStyle.FixedSingle;
        pageBox.BackColor = Color.FromArgb(39, 43, 51);
        pageBox.ForeColor = Ink;
        open = Button(UiLanguage.Text("Открыть…"), ChooseFile);
        open.Image = CreateFolderIcon();
        open.ImageScaling = ToolStripItemImageScaling.None;
        bar.Items.Add(new ToolStripSeparator());
        previous = Button("◀", async () => await GoTo(page - 1));
        previous.ToolTipText = UiLanguage.Text("Предыдущая страница");
        bar.Items.Add(new ToolStripLabel(UiLanguage.Text("Страница")));
        bar.Items.Add(pageBox);
        bar.Items.Add(countLabel);
        next = Button("▶", async () => await GoTo(page + 1));
        next.ToolTipText = UiLanguage.Text("Следующая страница");
        bar.Items.Add(new ToolStripSeparator());
        minus = Button("−", () => ChangeZoom(1 / 1.25));
        plus = Button("+", () => ChangeZoom(1.25));
        fit = Button(UiLanguage.Text("По ширине"), () => { StopZoom(); fitWholePage = false; zoom = 1; LayoutPage(true); });
        bar.Items.Add(new ToolStripLabel(UiLanguage.Text("Спроектировано by FerGet( Артём)"))
        {
            Alignment = ToolStripItemAlignment.Right,
            ForeColor = Muted
        });
        draw = AddTool(Mark.Pen, "✎", UiLanguage.Text("Карандаш"));
        AddTool(Mark.Eraser, "◇", UiLanguage.Text("Ластик"));
        AddTool(Mark.Text, "A", UiLanguage.Text("Текст"));
        AddTool(Mark.Sample, "◉", UiLanguage.Text("Пипетка"));
        AddTool(Mark.Highlight, "▰", UiLanguage.Text("Маркер"));
        drawing.Items.Add(new ToolStripSeparator());
        AddTool(Mark.Line, "╲", UiLanguage.Text("Линия"));
        AddTool(Mark.Rectangle, "□", UiLanguage.Text("Прямоугольник"));
        AddTool(Mark.Ellipse, "○", UiLanguage.Text("Эллипс"));
        AddTool(Mark.Triangle, "△", UiLanguage.Text("Треугольник"));
        AddTool(Mark.Diamond, "♢", UiLanguage.Text("Ромб"));
        AddTool(Mark.Arrow, "→", UiLanguage.Text("Стрелка"));
        AddTool(Mark.Star, "☆", UiLanguage.Text("Звезда"));
        drawing.Items.Add(new ToolStripSeparator());
        drawing.Items.Add(new ToolStripLabel(UiLanguage.Text("Толщина")));
        widthBox.DropDown.Renderer = drawing.Renderer;
        foreach (int width in new[] { 1, 2, 4, 6, 10, 16, 24 })
        {
            var item = new ToolStripMenuItem(width + " px") { ForeColor = Ink, Checked = width == lineWidth };
            item.Click += (sender, e) =>
            {
                lineWidth = width;
                widthBox.Text = width.ToString();
                foreach (ToolStripMenuItem choice in widthBox.DropDownItems) choice.Checked = choice == item;
            };
            widthBox.DropDownItems.Add(item);
        }
        drawing.Items.Add(widthBox);
        drawing.Items.Add(new ToolStripSeparator());
        foreach (Color shade in new[] { Color.Black, Color.White, penColor, Color.Orange,
            Color.Gold, Color.LimeGreen, Color.DeepSkyBlue, Color.MediumSlateBlue, Color.Orchid })
        {
            var swatch = Button("●", () => SelectColor(shade), drawing);
            swatch.Tag = shade;
            swatch.Font = new Font("Segoe UI", 13);
            swatch.ForeColor = shade == Color.Black ? Color.FromArgb(147, 156, 169) : shade;
            if (shade == Color.Black) swatch.Text = "◉";
            swatch.ToolTipText = shade == penColor ? UiLanguage.Text("Красный") : shade.Name;
            swatches.Add(swatch);
        }
        color = Button("…", ChooseColor, drawing);
        color.ToolTipText = UiLanguage.Text("Другие цвета");
        undo = Button("↶", UndoStroke, drawing);
        undo.ToolTipText = UiLanguage.Text("Отменить последнее действие · Ctrl+Z");
        drawing.Items.Add(new ToolStripSeparator());
        save = Button("PNG ↓", SavePage, drawing);
        save.ToolTipText = UiLanguage.Text("Сохранить страницу в PNG");
        picture.Paint += (sender, e) => PaintStrokes(e.Graphics, picture.Size);
        picture.Overlay = PaintStrokes;
        picture.HasOverlay = () => annotations.ContainsKey(page) && annotations[page].Count != 0;
        BindPagePanning();
        picture.MouseDown += StartStroke;
        picture.MouseMove += ExtendStroke;
        picture.MouseUp += FinishStroke;
        picture.MouseCaptureChanged += (sender, e) =>
        {
            if (!picture.Capture && activeStroke != null)
            {
                activeStroke = null;
                UpdateControls();
            }
        };
        pageBox.KeyDown += async (sender, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            int requested;
            if (int.TryParse(pageBox.Text, out requested) && requested > 0) await GoTo(requested - 1);
            UpdateControls();
            canvas.Focus();
        };
        canvas.Controls.Add(picture);
        canvas.Controls.Add(hint);
        Controls.Add(canvas);
        Controls.Add(drawing);
        Controls.Add(bar);
        BuildWorkspace();
        Activated += (sender, e) => picture.ResumePresentation();
        canvas.Resize += (sender, e) => LayoutPage(false);
        foreach (Control target in new Control[] { this, canvas, picture, hint })
        {
            target.AllowDrop = true;
            target.DragEnter += (sender, e) =>
            {
                if (!busy && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            };
            target.DragDrop += async (sender, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0) await Open(files[0]);
            };
        }
        UpdateControls();
        ApplyInterfaceLanguage();
    }

    private ToolStripButton Button(string text, Action action, ToolStrip strip = null)
    {
        var button = new ToolStripButton(text);
        button.Click += (sender, e) => action();
        (strip ?? bar).Items.Add(button);
        return button;
    }

    private ToolStripButton AddTool(Mark mark, string symbol, string label)
    {
        var button = Button(symbol, () =>
        {
            ToolStripButton current = tools[mark];
            bool enable = !current.Checked;
            foreach (var item in tools.Values) item.Checked = false;
            current.Checked = enable;
            selectedTool = mark;
            UpdateControls();
        }, drawing);
        button.Font = new Font("Segoe UI Symbol", 15);
        button.ToolTipText = label;
        button.AccessibleName = label;
        tools.Add(mark, button);
        return button;
    }

    private async void ChooseFile()
    {
        if (busy) return;
        string[] paths = PickDocuments(UiLanguage.Text("Открыть документ"), false, DocumentExtensions);
        if (paths != null) await Open(paths[0]);
    }

    private async Task Open(string path)
    {
        if (busy) return;
        try
        {
            string fullPath = Path.GetFullPath(path);
            DocumentTab existing = tabs.Find(item => string.Equals(item.Path, fullPath, StringComparison.OrdinalIgnoreCase));
            if (existing != null) { await ActivateTab(existing); return; }
            ReadingEntry remembered = FindRecent(fullPath);
            await ActivateTab(new DocumentTab { Path = fullPath, Page = remembered == null ? 0 : remembered.Page });
        }
        catch (Exception error) { ShowError(error); }
    }

    private async Task GoTo(int index)
    {
        if (document == null || index < 0 || index >= document.Count) return;
        if (busy)
        {
            if (pageTurnTarget >= 0) queuedPage = index;
            return;
        }
        while (index >= 0 && index != page)
        {
            readingDirection = Math.Sign(index - page);
            var cached = TakeCachedPage(activeTab, index);
            Bitmap bitmap = cached?.Bitmap;
            bool preview = cached?.Preview ?? false;
            try
            {
                if (bitmap == null)
                {
                    busy = true;
                    pageTurnTarget = index;
                    UpdateControls();
                    var pending = warmup;
                    if (pending != null && pending.Tab == activeTab && pending.Index == index && pending.RasterEdge == rasterEdge)
                    {
                        await pending.Completion;
                        cached = TakeCachedPage(activeTab, index);
                        bitmap = cached?.Bitmap;
                        preview = cached?.Preview ?? false;
                    }
                    if (bitmap == null)
                    {
                        int edge = PreviewEdge(), target = index;
                        var source = document;
                        bitmap = await Task.Run(() => RenderPage(source, target, edge));
                        preview = edge < rasterEdge && Math.Max(bitmap.Width, bitmap.Height) >= edge * .85;
                    }
                }
                if (queuedPage >= 0 && queuedPage != index)
                    CachePage(activeTab, index, bitmap, preview);
                else
                {
                    page = index;
                    ShowPage(bitmap, preview);
                    RememberPosition();
                }
            }
            catch (Exception error) { queuedPage = -1; ShowError(error); }
            finally
            {
                busy = false;
                pageTurnTarget = -1;
                UpdateControls();
            }
            index = queuedPage;
            queuedPage = -1;
        }
    }

    private Task GoRelative(int step)
    {
        int origin = queuedPage >= 0 ? queuedPage : pageTurnTarget >= 0 ? pageTurnTarget : page;
        return document == null ? Task.FromResult(0) : GoTo(Math.Max(0, Math.Min(document.Count - 1, origin + step)));
    }

    private void ShowPage(Bitmap bitmap, bool preview = false)
    {
        StopZoom();
        if (panningControl != null) FinishPan();
        StopWheel();
        warmAttempts.Clear();
        previewAttempts.Clear();
        bool oldIsPreview = shownPreview;
        Image old = picture.Image;
        Bitmap original = pageOriginal;
        DocumentTab previousTab = shownTab;
        int previousPage = shownPage;
        Image nextImage = GetReadingImage(bitmap);
        canvas.SuspendLayout();
        try
        {
            pageOriginal = bitmap;
            shownPreview = preview;
            picture.Image = nextImage;
            shownTab = activeTab;
            shownPage = page;
            hint.Visible = false;
            picture.Visible = true;
            ShowWorkspaceSurface(false);
            LayoutPage(true);
        }
        finally { canvas.ResumeLayout(false); }
        if (old != null && old != original) picture.DisposeBitmap((Bitmap)old);
        if (original != null) CachePage(previousTab, previousPage, original, oldIsPreview);
    }

    private void ReplacePreview(Bitmap bitmap)
    {
        Image old = picture.Image;
        Bitmap preview = pageOriginal;
        Image display = GetReadingImage(bitmap);
        pageOriginal = bitmap;
        shownPreview = false;
        picture.Image = display;
        if (old != preview) picture.DisposeBitmap((Bitmap)old);
        picture.DisposeBitmap(preview);
    }

    private void ShowError(Exception error)
    {
        string message = error is DllNotFoundException
            ? UiLanguage.Text("Распакуйте архив целиком: файлы DLL должны быть рядом с программой.")
            : error.Message;
        MessageBox.Show(this, message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void LayoutPage(bool reset)
    {
        if (picture.Image == null) return;
        const int margin = 14;
        int available = Math.Max(1, canvas.ClientSize.Width - 2 * margin - SystemInformation.VerticalScrollBarWidth);
        Image raster = pageOriginal ?? picture.Image;
        double aspect = (double)raster.Height / raster.Width;
        // The PDF renderer carries physical page dimensions in the resolution fields.
        // Use them so preview and detail rasters of the same page share one viewport.
        if (document is WindowsPdf && raster.HorizontalResolution > 0 && raster.VerticalResolution > 0)
            aspect = Math.Round(aspect * raster.HorizontalResolution / raster.VerticalResolution, 6);
        double targetWidth = fitWholePage ? Math.Min(available,
            Math.Max(1, canvas.ClientSize.Height - 2 * margin) / aspect) : available * zoom;
        int width = Math.Max(1, Math.Min(10000, (int)targetWidth));
        int height = Math.Max(1, Math.Min(20000, (int)Math.Round(width * aspect)));
        if (reset) canvas.AutoScrollPosition = Point.Empty;
        Point offset = canvas.AutoScrollPosition;
        int left = Math.Max(margin, (available + 2 * margin - width) / 2);
        picture.SetBounds(left + offset.X, margin + offset.Y, width, height);
        canvas.AutoScrollMinSize = new Size(left + width + margin, height + 2 * margin);
        UpdatePageCursor();
        UpdateStatus();
    }

    private void ChangeZoom(double factor)
    {
        BeginZoom(factor, new Point(canvas.ClientSize.Width / 2, canvas.ClientSize.Height / 2));
    }

    private void UpdateControls()
    {
        bool ready = !busy && document != null;
        open.Enabled = !busy;
        previous.Enabled = ready && page > 0;
        next.Enabled = ready && page + 1 < document.Count;
        pageBox.Enabled = minus.Enabled = plus.Enabled = fit.Enabled = ready;
        color.Enabled = save.Enabled = widthBox.Enabled = ready;
        foreach (ToolStripButton tool in tools.Values) tool.Enabled = ready;
        foreach (ToolStripButton swatch in swatches)
        {
            swatch.Enabled = ready;
            swatch.Checked = ((Color)swatch.Tag).ToArgb() == penColor.ToArgb();
        }
        List<Stroke> strokes;
        undo.Enabled = ready && annotations.TryGetValue(page, out strokes) && strokes.Count > 0;
        UpdatePageCursor();
        pageBox.Text = document == null ? "" : (page + 1).ToString();
        countLabel.Text = document == null ? "" : UiLanguage.Text("из ") + document.Count;
        UseWaitCursor = busy && pageTurnTarget < 0;
        if (ready && !closingReader) warmDelay.Start();
        UpdateWorkspace();
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (HandleWorkspaceShortcut(keys)) return true;
        if (keys == (Keys.Control | Keys.O)) { ChooseFile(); return true; }
        if (keys == (Keys.Control | Keys.S)) { SaveCurrentDocument(); return true; }
        if (keys == (Keys.Control | Keys.Z) && !pageBox.Focused) { UndoStroke(); return true; }
        if (!pageBox.Focused && !chatInput.Focused && !chatLog.Focused && !widthBox.DropDown.Visible &&
            (keys == Keys.Left || keys == Keys.Right))
        {
            GoRelative(keys == Keys.Left ? -1 : 1).ContinueWith(t => Debug.WriteLine(t.Exception), TaskContinuationOptions.OnlyOnFaulted);
            return true;
        }
        return base.ProcessCmdKey(ref message, keys);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int enabled, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int enabled = 1;
        if (DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int)) != 0)
            DwmSetWindowAttribute(Handle, 19, ref enabled, sizeof(int));
        int noBorder = unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(Handle, 34, ref noBorder, sizeof(int));
        int transitionsAllowed = 0;
        DwmSetWindowAttribute(Handle, 3, ref transitionsAllowed, sizeof(int));
    }

    private sealed class PageViewport : Panel
    {
        internal PageViewport()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
    }

    private enum Mark { Pen, Eraser, Text, Sample, Line, Rectangle, Ellipse, Triangle, Diamond, Arrow, Star, Highlight }

    private sealed class Stroke
    {
        internal Color Color;
        internal Mark Tool;
        internal float Width;
        internal string Text;
        internal readonly List<PointF> Points = new List<PointF>();
    }

    private PointF PagePoint(Point position)
    {
        return new PointF(
            Math.Max(0, Math.Min(1, (float)position.X / picture.Width)),
            Math.Max(0, Math.Min(1, (float)position.Y / picture.Height)));
    }

    private void StartStroke(object sender, MouseEventArgs e)
    {
        if (panningControl != null || SpacePressed() || !tools[selectedTool].Checked || !draw.Enabled ||
            e.Button != MouseButtons.Left) return;
        StopZoom();
        PointF location = PagePoint(e.Location);
        if (selectedTool == Mark.Sample)
        {
            var bitmap = (Bitmap)picture.Image;
            SelectColor(bitmap.GetPixel(Math.Min(bitmap.Width - 1, (int)(location.X * bitmap.Width)),
                Math.Min(bitmap.Height - 1, (int)(location.Y * bitmap.Height))));
            return;
        }
        string text = selectedTool == Mark.Text ? AskText() : null;
        if (selectedTool == Mark.Text && string.IsNullOrWhiteSpace(text)) return;
        List<Stroke> strokes;
        if (!annotations.TryGetValue(page, out strokes))
        {
            strokes = new List<Stroke>();
            annotations.Add(page, strokes);
        }
        activeStroke = new Stroke { Color = penColor, Tool = selectedTool,
            Width = lineWidth / (float)picture.Width, Text = text };
        activeStroke.Points.Add(location);
        strokes.Add(activeStroke);
        MarkNotesChanged();
        if (selectedTool == Mark.Text)
        {
            activeStroke = null;
            picture.RefreshOverlay();
            UpdateControls();
            return;
        }
        picture.Capture = true;
        picture.RefreshOverlay();
    }

    private void ExtendStroke(object sender, MouseEventArgs e)
    {
        if (activeStroke == null) return;
        PointF point = PagePoint(e.Location);
        if (point == activeStroke.Points[activeStroke.Points.Count - 1]) return;
        if (activeStroke.Tool != Mark.Pen && activeStroke.Tool != Mark.Eraser && activeStroke.Tool != Mark.Highlight && activeStroke.Points.Count == 2)
            activeStroke.Points[1] = point;
        else activeStroke.Points.Add(point);
        picture.RefreshOverlay();
    }

    private void FinishStroke(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || activeStroke == null) return;
        ExtendStroke(sender, e);
        activeStroke = null;
        picture.Capture = false;
        UpdateControls();
    }

    private void PaintStrokes(Graphics graphics, Size size)
    {
        List<Stroke> strokes;
        if (!annotations.TryGetValue(page, out strokes)) return;
        PaintDocumentStrokes(graphics, size, strokes);
    }

    private static void PaintDocumentStrokes(Graphics graphics, Size size, List<Stroke> strokes)
    {
        if (!strokes.Exists(stroke => stroke.Tool == Mark.Eraser))
        {
            RenderStrokes(graphics, size, strokes);
            return;
        }
        double scale = Math.Min(1, Math.Min(5600.0 / Math.Max(size.Width, size.Height),
            Math.Sqrt(20000000.0 / ((double)size.Width * size.Height))));
        using (var layer = new Bitmap(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale)), PixelFormat.Format32bppPArgb))
        {
            using (var overlay = Graphics.FromImage(layer)) RenderStrokes(overlay, layer.Size, strokes);
            graphics.DrawImage(layer, new Rectangle(Point.Empty, size));
        }
    }

    private static void RenderStrokes(Graphics graphics, Size size, List<Stroke> strokes)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (Stroke stroke in strokes)
        {
            bool erase = stroke.Tool == Mark.Eraser;
            graphics.CompositingMode = erase ? CompositingMode.SourceCopy : CompositingMode.SourceOver;
            Color ink = erase ? Color.Transparent : stroke.Tool == Mark.Highlight ? Color.FromArgb(85, stroke.Color) : stroke.Color;
            float width = Math.Max(0.75f, stroke.Width * size.Width) * (erase || stroke.Tool == Mark.Highlight ? 3 : 1);
            PointF[] points = stroke.Points.ConvertAll(p => new PointF(p.X * size.Width, p.Y * size.Height)).ToArray();
            if (stroke.Tool == Mark.Text)
            {
                using (var font = new Font("Segoe UI", Math.Max(10f, width * 5), FontStyle.Regular, GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(ink))
                    graphics.DrawString(stroke.Text, font, brush, points[0]);
                continue;
            }
            if (points.Length == 1)
            {
                using (var brush = new SolidBrush(ink))
                    graphics.FillEllipse(brush, points[0].X - width / 2, points[0].Y - width / 2, width, width);
                continue;
            }
            using (var pen = new Pen(ink, width))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                RenderShape(graphics, pen, stroke.Tool, points);
            }
        }
        graphics.CompositingMode = CompositingMode.SourceOver;
    }

    private static void RenderShape(Graphics graphics, Pen pen, Mark tool, PointF[] points)
    {
        PointF a = points[0], b = points[points.Length - 1];
        float left = Math.Min(a.X, b.X), right = Math.Max(a.X, b.X);
        float top = Math.Min(a.Y, b.Y), bottom = Math.Max(a.Y, b.Y);
        float midX = (left + right) / 2, midY = (top + bottom) / 2;
        switch (tool)
        {
            case Mark.Rectangle:
                graphics.DrawRectangle(pen, left, top, right - left, bottom - top);
                break;
            case Mark.Ellipse:
                graphics.DrawEllipse(pen, left, top, right - left, bottom - top);
                break;
            case Mark.Triangle:
                graphics.DrawPolygon(pen, new[] { new PointF(midX, top), new PointF(right, bottom), new PointF(left, bottom) });
                break;
            case Mark.Diamond:
                graphics.DrawPolygon(pen, new[] { new PointF(midX, top), new PointF(right, midY), new PointF(midX, bottom), new PointF(left, midY) });
                break;
            case Mark.Star:
                var vertices = new PointF[10];
                for (int i = 0; i < vertices.Length; i++)
                {
                    double angle = -Math.PI / 2 + i * Math.PI / 5;
                    double radius = i % 2 == 0 ? 0.5 : 0.22;
                    vertices[i] = new PointF(midX + (float)(Math.Cos(angle) * radius * (right - left)),
                        midY + (float)(Math.Sin(angle) * radius * (bottom - top)));
                }
                graphics.DrawPolygon(pen, vertices);
                break;
            case Mark.Arrow:
                double direction = Math.Atan2(b.Y - a.Y, b.X - a.X);
                double length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                double tip = Math.Min(length / 2, Math.Max(12, pen.Width * 5));
                var p = new PointF(b.X - (float)(tip * Math.Cos(direction - 0.5)), b.Y - (float)(tip * Math.Sin(direction - 0.5)));
                var q = new PointF(b.X - (float)(tip * Math.Cos(direction + 0.5)), b.Y - (float)(tip * Math.Sin(direction + 0.5)));
                graphics.DrawLine(pen, a, b);
                graphics.DrawLines(pen, new[] { p, b, q });
                break;
            default:
                graphics.DrawLines(pen, points);
                break;
        }
    }

    private string AskText()
    {
        using (var dialog = new Form { Text = UiLanguage.Text("Текст на странице"), ClientSize = new Size(360, 93),
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            BackColor = Surface, ForeColor = Ink, MaximizeBox = false, MinimizeBox = false })
        using (var input = new TextBox { Left = 12, Top = 12, Width = 336, BackColor = Color.FromArgb(39, 43, 51), ForeColor = Ink })
        using (var apply = new Button { Left = 258, Top = 48, Width = 90, Text = UiLanguage.Text("Добавить"), DialogResult = DialogResult.OK })
        {
            dialog.Controls.Add(input);
            dialog.Controls.Add(apply);
            dialog.AcceptButton = apply;
            return dialog.ShowDialog(this) == DialogResult.OK ? input.Text : null;
        }
    }

    private void ChooseColor()
    {
        using (var dialog = new ColorDialog { Color = penColor, FullOpen = true })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            SelectColor(dialog.Color);
        }
    }

    private void SelectColor(Color shade)
    {
        penColor = shade;
        if (!tools[selectedTool].Checked || selectedTool == Mark.Sample || selectedTool == Mark.Eraser)
        {
            tools[selectedTool].Checked = false;
            selectedTool = Mark.Pen;
            draw.Checked = true;
        }
        UpdateControls();
    }

    private void UndoStroke()
    {
        if (!undo.Enabled || activeStroke != null) return;
        List<Stroke> strokes = annotations[page];
        Stack<Stroke> history;
        if (!redoHistory.TryGetValue(page, out history)) redoHistory.Add(page, history = new Stack<Stroke>());
        history.Push(strokes[strokes.Count - 1]);
        strokes.RemoveAt(strokes.Count - 1);
        notesDirty = true;
        picture.RefreshOverlay();
        UpdateControls();
    }

    private void SavePage()
    {
        if (!save.Enabled || activeStroke != null) return;
        using (var dialog = new SaveFileDialog
        {
            Filter = UiLanguage.Text("Изображение PNG (*.png)|*.png"),
            DefaultExt = "png",
            FileName = Path.GetFileNameWithoutExtension(documentPath) + UiLanguage.Text(" — стр. ") + (page + 1) + ".png"
        })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try { ExportPage(dialog.FileName); }
            catch (Exception error) { ShowError(error); }
        }
    }

    private void ExportPage(string path)
    {
        using (var bitmap = new Bitmap(pageOriginal))
        {
            using (Graphics graphics = Graphics.FromImage(bitmap)) PaintStrokes(graphics, bitmap.Size);
            bitmap.Save(path, ImageFormat.Png);
        }
    }

    private sealed class DarkRenderer : ToolStripProfessionalRenderer
    {
        internal DarkRenderer() : base(new Palette()) { RoundedEdges = false; }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown) { base.OnRenderToolStripBackground(e); return; }
            e.Graphics.Clear(Frame);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = RoundedPath(e.AffectedBounds, 12))
            using (var brush = new SolidBrush(Surface)) e.Graphics.FillPath(brush, shape);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown) base.OnRenderToolStripBorder(e);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? e.Item.ForeColor : Color.FromArgb(121, 127, 139);
            base.OnRenderItemText(e);
        }
    }

    private sealed class Palette : ProfessionalColorTable
    {
        public override Color ToolStripGradientBegin { get { return Surface; } }
        public override Color ToolStripGradientMiddle { get { return Surface; } }
        public override Color ToolStripGradientEnd { get { return Surface; } }
        public override Color ToolStripBorder { get { return Color.FromArgb(43, 48, 57); } }
        public override Color ToolStripDropDownBackground { get { return Surface; } }
        public override Color ImageMarginGradientBegin { get { return Surface; } }
        public override Color ImageMarginGradientMiddle { get { return Surface; } }
        public override Color ImageMarginGradientEnd { get { return Surface; } }
        public override Color MenuItemSelected { get { return Color.FromArgb(42, 48, 60); } }
        public override Color SeparatorDark { get { return ToolStripBorder; } }
        public override Color SeparatorLight { get { return ToolStripBorder; } }
        public override Color ButtonSelectedHighlight { get { return Color.FromArgb(42, 48, 60); } }
        public override Color ButtonSelectedGradientBegin { get { return ButtonSelectedHighlight; } }
        public override Color ButtonSelectedGradientMiddle { get { return ButtonSelectedHighlight; } }
        public override Color ButtonSelectedGradientEnd { get { return ButtonSelectedHighlight; } }
        public override Color ButtonCheckedGradientBegin { get { return Color.FromArgb(35, 61, 93); } }
        public override Color ButtonCheckedGradientMiddle { get { return ButtonCheckedGradientBegin; } }
        public override Color ButtonCheckedGradientEnd { get { return ButtonCheckedGradientBegin; } }
        public override Color ButtonSelectedBorder { get { return Color.FromArgb(70, 99, 138); } }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        if (!e.Cancel && !busy && e.CloseReason == CloseReason.UserClosing && !ConfirmAllTabs()) e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        DisposeReadingMotion();
        if (historyTimer.Enabled) SaveReadingHistory();
        historyTimer.Dispose();
        StopAssistantSlide();
        if (languagePicker != null) languagePicker.Dispose();
        if (tabMenu != null) tabMenu.Dispose();
        if (!busy) foreach (var tab in tabs) RetireDocument(tab);
        if (picture.Image != null && picture.Image != pageOriginal) picture.Image.Dispose();
        if (pageOriginal != null) pageOriginal.Dispose();
        ClearCachedPages(null);
        base.OnFormClosed(e);
    }
}
