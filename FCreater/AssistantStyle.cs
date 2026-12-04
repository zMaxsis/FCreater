using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private static readonly Color InputSurface = Color.FromArgb(43, 48, 61);
    private readonly AssistantGreeting assistantGreeting = new AssistantGreeting { Dock = DockStyle.Top, Height = 63 };
    private readonly Stopwatch assistantSlide = new Stopwatch();
    private FrameClock assistantFrames;
    private float drawerProgress, drawerFrom, drawerTo;
    private Control assistantHost;
    private Control assistantReturnFocus;

    private void AttachAssistantDrawer(Control host)
    {
        assistantHost = host;
        host.Controls.Add(assistant);
        assistant.BringToFront();
        host.ClientSizeChanged += (sender, e) => PlaceAssistantDrawer();
    }

    private void ToggleAssistant()
    {
        if (fullScreen) { ToggleFullScreen(); if (showAssistant) return; }
        showAssistant = !showAssistant;
        SetAssistantDrawer(true);
    }

    private void SetAssistantDrawer(bool animate)
    {
        bool openDrawer = showAssistant && !fullScreen;
        StopAssistantSlide();
        drawerFrom = drawerProgress;
        drawerTo = openDrawer ? 1 : 0;
        if (animate && openDrawer && !assistant.ContainsFocus) assistantReturnFocus = ActiveControl;
        if (animate && !openDrawer && assistant.ContainsFocus && assistantReturnFocus?.CanFocus == true)
            assistantReturnFocus.Focus();

        if (!animate || drawerFrom == drawerTo || !IsHandleCreated)
        {
            CompleteAssistantSlide();
        }
        else
        {
            PlaceAssistantDrawer();
            if (openDrawer)
            {
                assistant.Show();
                assistant.BringToFront();
                assistantGreeting.Introduce();
            }
            assistantSlide.Restart();
            assistantFrames = new FrameClock(assistant, AdvanceAssistantSlide, 8);
        }
        if (openDrawer) chatInput.Focus();
    }

    private void AdvanceAssistantSlide()
    {
        double duration = 110 + 210 * Math.Abs(drawerTo - drawerFrom);
        double time = assistantSlide.Elapsed.TotalMilliseconds / duration;
        if (time >= 1 || WindowState == FormWindowState.Minimized)
        {
            CompleteAssistantSlide();
            return;
        }
        double inverse = 1 - time;
        double eased = drawerTo > drawerFrom ? 1 - inverse * inverse * inverse : time * time * (3 - 2 * time);
        drawerProgress = drawerFrom + (drawerTo - drawerFrom) * (float)eased;
        PlaceAssistantDrawer();
    }

    private void CompleteAssistantSlide()
    {
        StopAssistantSlide();
        drawerProgress = drawerTo;
        if (drawerTo == 0) assistant.Hide();
        PlaceAssistantDrawer();
        if (drawerTo != 0)
        {
            assistant.Show();
            assistant.BringToFront();
        }
    }

    private void StopAssistantSlide()
    {
        if (assistantFrames == null) return;
        assistantFrames.Dispose();
        assistantFrames = null;
        assistantSlide.Stop();
    }

    private void PlaceAssistantDrawer()
    {
        const int inset = 11;
        int width = Math.Min(318, Math.Max(0, assistantHost.ClientSize.Width - inset * 2));
        int x = assistantHost.ClientSize.Width - (int)Math.Round((width + inset) * drawerProgress);
        assistant.SetBounds(x, inset, width, Math.Max(0, assistantHost.ClientSize.Height - inset * 2));
    }

    private void RefreshAssistantMotion() { assistantGreeting.SetMotion(animateMascot); }

    private static float MascotBlink(double elapsed)
    { return (float)Math.Max(0, 1 - Math.Abs(elapsed % 5.2 - 5.02) / .12); }

    private static void PaintMascotBlink(Graphics g, RectangleF face, float blink)
    {
        if (blink <= 0) return;
        var state = g.Save();
        g.TranslateTransform(face.X, face.Y);
        g.ScaleTransform(face.Width / 68, face.Height / 68);
        using (var cover = new SolidBrush(Color.FromArgb((int)(255 * blink), 29, 34, 45)))
            g.FillRectangle(cover, 25, 23, 22, 7);
        using (var pen = new Pen(Color.FromArgb((int)(255 * blink), Color.White), 1.15f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawArc(pen, 27, 24, 6, 4, 20, 140);
            g.DrawArc(pen, 38, 24, 6, 4, 20, 140);
        }
        g.Restore(state);
    }

    private static Control WrapInput(TextBox input, DockStyle dock)
    {
        var shell = new RoundedPanel { Dock = dock, Height = 34, BackColor = InputSurface, Padding = new Padding(9, 8, 9, 3) };
        input.BorderStyle = BorderStyle.None;
        input.BackColor = InputSurface;
        input.Dock = DockStyle.Fill;
        shell.Controls.Add(input);
        shell.Click += (sender, e) => input.Focus();
        return shell;
    }

    private sealed class AssistantGreeting : Control
    {
        private readonly Stopwatch clock = new Stopwatch();
        private readonly Font labelFont = UiFont(10, FontStyle.Bold);
        private FrameClock animation;
        private bool motion = true;
        private long lastFrame;
        private readonly Bitmap mascot = LoadMascot();

        internal AssistantGreeting()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Surface;
            AccessibleName = UiLanguage.Text("Чем вам сегодня помочь?");
        }

        private static Bitmap LoadMascot()
        {
            using (var stream = typeof(Reader).Assembly.GetManifestResourceStream("Mascot.png"))
            using (var source = Image.FromStream(stream))
            {
                const int size = 176;
                var result = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var graphics = Graphics.FromImage(result))
                using (var clip = new GraphicsPath())
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    clip.AddEllipse(1, 1, size - 2, size - 2);
                    graphics.SetClip(clip);
                    graphics.DrawImage(source, new Rectangle(0, 0, size, size), 15, 13, 215, 215, GraphicsUnit.Pixel);
                }
                return result;
            }
        }

        internal void Introduce()
        {
            clock.Restart();
            lastFrame = 0;
            StartMotion();
        }

        internal void RefreshLanguage()
        {
            AccessibleName = UiLanguage.Text("Чем вам сегодня помочь?");
            Invalidate();
        }

        internal void SetMotion(bool enabled)
        {
            motion = enabled;
            StartMotion();
            Invalidate();
        }

        private void StartMotion()
        {
            StopMotion();
            if (!Visible || !IsHandleCreated || !clock.IsRunning || (!motion && clock.ElapsedMilliseconds >= 490)) return;
            animation = new FrameClock(this, () =>
            {
                if (FindForm()?.WindowState == FormWindowState.Minimized) return;
                long elapsed = clock.ElapsedMilliseconds;
                if (elapsed - lastFrame < (elapsed < 490 ? 15 : 30)) return;
                lastFrame = elapsed;
                Invalidate(elapsed < 505 ? ClientRectangle : new Rectangle(0, 0, 51, Height));
                if (elapsed >= 490 && !motion) StopMotion();
            });
        }

        private void StopMotion()
        {
            if (animation == null) return;
            animation.Dispose();
            animation = null;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) StartMotion(); else StopMotion();
        }

        private RectangleF FaceBounds
        { get { return new RectangleF(3, 8 + (motion ? (float)Math.Sin(clock.Elapsed.TotalSeconds * 1.48) * 2.5f : 0), 47, 47); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            RectangleF face = FaceBounds;
            g.DrawImage(mascot, face);
            if (motion) PaintMascotBlink(g, face, MascotBlink(clock.Elapsed.TotalSeconds));
            double progress = clock.IsRunning ? Math.Min(1, clock.ElapsedMilliseconds / 480.0) : 1;
            float eased = (float)(1 - Math.Pow(1 - progress, 3));
            int left = 54 + (int)(8 * (1 - eased));
            if (Width <= left + 16) return;
            var bubble = new Rectangle(left, 9, Width - left - 3, 45);
            DrawBubble(g, bubble, eased);
        }

        private void DrawBubble(Graphics g, Rectangle bubble, float eased)
        {
            using (var path = RoundedPath(bubble, 11))
            using (var fill = new SolidBrush(Color.FromArgb((int)(255 * eased), InputSurface))) g.FillPath(fill, path);
            using (var brush = new SolidBrush(Color.FromArgb((int)(255 * eased), Ink)))
            using (var format = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord })
                g.DrawString(UiLanguage.Text("Чем вам сегодня помочь?"), labelFont, brush, Rectangle.Inflate(bubble, -8, 0), format);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            StopMotion();
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopMotion();
                labelFont.Dispose();
                mascot.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
