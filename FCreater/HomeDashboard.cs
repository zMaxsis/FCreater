using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private HomeDashboard homePage;
    private bool workspaceRedrawQueued;

    private void BuildWelcome()
    {
        welcome.BackColor = Color.FromArgb(11, 12, 14);
        homePage = new HomeDashboard(this);
        welcome.Controls.Add(homePage);
        welcome.ClientSizeChanged += (s, e) =>
        {
            if (WindowState != FormWindowState.Minimized) homePage.Fit(welcome);
            welcome.Invalidate();
        };
        welcome.VisibleChanged += (s, e) =>
        {
            if (!welcome.Visible) return;
            homePage.Fit(welcome);
            homePage.RefreshRecent();
            QueueWorkspaceRedraw();
        };
        Shown += (s, e) => QueueWorkspaceRedraw();
        Activated += (s, e) => QueueWorkspaceRedraw();
        FormWindowState previousState = WindowState;
        SizeChanged += (s, e) =>
        {
            if (WindowState == previousState) return;
            previousState = WindowState;
            QueueWorkspaceRedraw();
        };
        homePage.Fit(welcome);
        homePage.RefreshRecent();
    }

    private void ShowWorkspaceSurface(bool home)
    {
        Control shown = home ? (Control)welcome : canvas;
        Control hidden = home ? (Control)canvas : welcome;
        if (shown.Visible && !hidden.Visible) return;
        hidden.Visible = false;
        shown.BringToFront();
        assistant.BringToFront();
        shown.Visible = true;
        if (home) QueueWorkspaceRedraw();
        else shown.Parent.PerformLayout();
    }

    private void QueueWorkspaceRedraw()
    {
        if (workspaceRedrawQueued || IsDisposed || Disposing || !IsHandleCreated ||
            WindowState == FormWindowState.Minimized) return;
        workspaceRedrawQueued = true;
        BeginInvoke(new Action(() =>
        {
            workspaceRedrawQueued = false;
            if (IsDisposed || Disposing || WindowState == FormWindowState.Minimized) return;
            if (welcome.Visible) homePage.Fit(welcome);
            if (workspaceLayout.IsHandleCreated)
                RedrawWindow(workspaceLayout.Handle, IntPtr.Zero, IntPtr.Zero, 0x0185); // invalidate, erase, include children and update
        }));
    }

    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);

    private void UpdateHomeChrome()
    {
        if (homePage == null || workspaceLayout == null) return;
        bool home = document == null;
        bar.Visible = !fullScreen && !home;
        drawing.Visible = !fullScreen && !home && showDrawing;
        bool tabsVisible = !fullScreen && !home;
        tabStrip.Visible = tabsVisible;
        tabRow.Height = tabsVisible ? TabRowHeight : 0;
        status.Parent.Visible = !fullScreen && !home;
        UpdateDockVisibility();
        homePage.SetBusy(busy);
    }

    private sealed class HomeDashboard : Control
    {
        private const int DesignWidth = 960, DesignHeight = 690;
        private static readonly Color CanvasColor = Color.FromArgb(11,12,14);
        private static readonly Color PanelColor = Color.FromArgb(23,25,29);
        private static readonly Color ButtonColor = Color.FromArgb(41,47,58);
        private static readonly Color Blue = Color.FromArgb(157,196,255);
        private static readonly Color White = Color.FromArgb(241,243,247);
        private static readonly Color Hint = Color.FromArgb(166,173,185);
        private readonly Reader reader;
        private readonly Image logo, mascot;
        private readonly List<HomeButton> buttons = new List<HomeButton>();
        private readonly Stopwatch time = Stopwatch.StartNew();
        private FrameClock animation;
        private Bitmap scene;
        private double nextFrame;
        private readonly HomeButton settingsButton;
        private readonly HomeButton languageButton;
        private readonly HomeButton recentButton;
        private readonly HomeButton dropButton;
        private ReadingEntry mostRecent;
        private bool dragging, loading;
        private float scale = 1, glow;

        internal HomeDashboard(Reader reader)
        {
            this.reader = reader;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            BackColor = CanvasColor;
            logo = LoadCrest(176,176);
            using (var stream = typeof(Reader).Assembly.GetManifestResourceStream("Mascot.png"))
            using (var image = Image.FromStream(stream))
            {
                var crop = new Bitmap(215, 215, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(crop))
                using (var mask = new GraphicsPath())
                {
                    mask.AddEllipse(0,0,215,215);
                    g.SetClip(mask);
                    g.DrawImage(image, new Rectangle(0,0,215,215), 15,13,215,215,GraphicsUnit.Pixel);
                }
                mascot = crop;
            }
            languageButton = Add("", 804, 24, 84, 36, () => reader.ShowLanguagePicker(languageButton));
            languageButton.LanguageChoice = true;
            settingsButton = Add("", 897, 24, 35, 36, reader.ShowPerformanceSettings, false, UiLanguage.Text("Настройки"));
            settingsButton.Gear = true;
            dropButton = Add(UiLanguage.Text("Перетащите документ сюда PDF или DjVu"), 32, 252, 896, 231, reader.ChooseFile,
                false, UiLanguage.Text("Перетащите документ сюда PDF или DjVu. Нажмите, чтобы открыть файл"));
            dropButton.DrawDrop = PaintDrop;
            recentButton = Add("", 47, 547, 399, 37, async () =>
            {
                var entry = Recent;
                if (entry != null) await reader.Open(entry.Path);
            });
            Add(UiLanguage.Text("Посмотреть историю  →"), 47, 605, 399, 39, () => reader.ShowReadingPicker(false));
            Add(UiLanguage.Text("Начать общение  →"), 514, 605, 398, 39, reader.ToggleAssistant);
            EnableDrop(this);
            EnableDrop(reader.welcome);
            foreach (Control rail in reader.welcome.Controls) EnableDrop(rail);
            foreach (var button in buttons)
                button.BackColor = button.DesignBounds.Y >= 502 ? PanelColor : CanvasColor;
            RefreshLanguage();
        }

        private void Animate()
        {
            if (reader.WindowState == FormWindowState.Minimized || reader.assistantFrames != null ||
                reader.pickerOpen || reader.languagePicker?.Visible == true) return;
            double elapsed = time.Elapsed.TotalSeconds;
            bool lowPower = reader.picture.Backend == GraphicsBackend.DirectX10 || GraphicsLimit(reader.picture.Backend) == 0;
            if (elapsed + .001 < nextFrame) return;
            double interval = lowPower ? 1.0 / 30 : 1.0 / 60;
            nextFrame = Math.Max(nextFrame + interval, elapsed + interval / 2);
            glow += ((dragging ? 1f : 0f) - glow) * .13f;
            if (reader.animateMascot) Invalidate(Scaled(new Rectangle(503, 504, 86, 96)));
            float angle = (float)(elapsed * 27 % 360);
            if (Math.Abs(angle - settingsButton.GearAngle) >= 1)
            {
                settingsButton.GearAngle = angle;
                settingsButton.Invalidate();
            }
            reader.welcome.AdvanceBackdrop(reader);
            if (loading || dragging || glow > .01f) dropButton.Invalidate();
        }

        private ReadingEntry Recent { get { return mostRecent; } }

        internal void RefreshLanguage()
        {
            languageButton.Text = UiLanguage.English ? "EN  ▾" : "RU  ▾";
            languageButton.AccessibleName = UiLanguage.Text("Язык интерфейса");
            languageButton.AccessibleDescription = UiLanguage.English ? "English" : "Русский";
            dropButton.AccessibleName = UiLanguage.Text("Перетащите документ сюда PDF или DjVu. Нажмите, чтобы открыть файл");
            foreach (var button in buttons) button.Invalidate();
            RefreshRecent();
        }

        internal void RefreshRecent()
        {
            var entry = mostRecent = reader.recent.FirstOrDefault();
            recentButton.Enabled = entry != null && !loading;
            recentButton.Text = entry == null ? UiLanguage.Text("Открытые файлы появятся здесь") : entry.ToString();
            InvalidateScene();
        }

        internal void Reveal()
        {
            if (!Visible || !IsHandleCreated) return;
            if (animation == null) animation = new FrameClock(this, Animate, 8);
            Invalidate();
        }

        internal void SetBusy(bool busy)
        {
            if (loading == busy) return;
            loading = busy;
            foreach (var button in buttons) button.Enabled = !busy || button.LanguageChoice;
            RefreshRecent();
        }

        internal void Fit(Control host)
        {
            Size available = host.ClientSize;
            int width = Math.Min(1100, Math.Max(0, available.Width - 28));
            int height = Math.Max(0, available.Height - 18);
            float nextScale = Math.Min(width / (float)DesignWidth, height / (float)DesignHeight);
            Size targetSize = new Size((int)(DesignWidth * nextScale), (int)(DesignHeight * nextScale));
            var target = new Rectangle((available.Width - targetSize.Width) / 2,
                (available.Height - targetSize.Height) / 2, targetSize.Width, targetSize.Height);
            bool resized = scale != nextScale || Size != targetSize;
            ((WelcomeBackdrop)host).LayoutRails(target);
            if (target == Bounds && !resized) return;
            scale = nextScale;
            Bounds = target;
            if (!resized) return;
            UpdateButtonPositions();
            InvalidateScene();
        }

        private void UpdateButtonPositions()
        {
            foreach (var button in buttons)
            {
                button.Bounds = Scaled(button.DesignBounds);
                button.ScaleFactor = scale;
            }
        }

        private Rectangle Scaled(Rectangle r)
        {
            return Rectangle.Ceiling(new RectangleF(r.X * scale, r.Y * scale, r.Width * scale, r.Height * scale));
        }

        private void PaintDrop(Graphics g, Rectangle bounds, float hover, bool focused)
        {
            var drop = Rectangle.Inflate(bounds, -2, -2);
            Color text = White;
            Color accent = Blue;
            Color background = Color.FromArgb(19 + (int)(4 * hover), 22 + (int)(7 * hover), 28 + (int)(11 * hover));
            int radius = Math.Max(9, (int)Math.Round(16 * scale));
            Fill(g, drop, background, radius);
            float pulse = (float)(.73 + .27 * Math.Sin(time.Elapsed.TotalSeconds * 3.2));
            using (var path = RoundedPath(drop, radius))
            {
                if (glow > .01f)
                    for (int width = 12; width >= 4; width -= 4)
                        using (var halo = new Pen(Color.FromArgb((int)((22 - width) * glow * pulse), accent), width))
                            g.DrawPath(halo, path);
                using (var outline = new Pen(Color.FromArgb((int)Math.Min(255, 95 + glow * 135 * pulse + hover * 50), accent), 1.15f + glow))
                {
                    outline.DashStyle = glow > .55f || focused ? DashStyle.Solid : DashStyle.Dash;
                    g.DrawPath(outline, path);
                }
            }
            var saved = g.Save();
            g.TranslateTransform(bounds.Width / 2f, bounds.Height * .38f);
            g.ScaleTransform(scale, scale);
            if (loading) { g.TranslateTransform(-480, -290); DrawLoading(g, time.Elapsed.TotalSeconds); }
            else using (var icon = new Pen(accent, 2.4f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                DrawFolder(g, icon);
            }
            g.Restore(saved);
            HomeButton.DrawLabel(g, loading ? UiLanguage.Text("Открываю документ…") : UiLanguage.Text("Перетащите документ сюда"),
                new Rectangle(4, (int)(bounds.Height * .50), bounds.Width - 8, (int)(36 * scale)), 25 * scale, text);
            HomeButton.DrawLabel(g, loading ? "" : UiLanguage.Text("PDF или DjVu"),
                new Rectangle(4, (int)(bounds.Height * .70), bounds.Width - 8, (int)(28 * scale)), 17 * scale, accent);
        }

        private HomeButton Add(string label, int x, int y, int width, int height, Action action, bool primary = false, string name = null)
        {
            var button = new HomeButton { Text = label, AccessibleName = name ?? label.Replace('\n',' '),
                Primary = primary, DesignBounds = new Rectangle(x,y,width,height), Cursor = Cursors.Hand };
            button.Click += (s,e) => action();
            EnableDrop(button);
            Controls.Add(button);
            buttons.Add(button);
            return button;
        }

        private void EnableDrop(Control control)
        {
            control.AllowDrop = true;
            control.DragOver += (s, e) =>
            {
                dragging = !loading && e.Data.GetDataPresent(DataFormats.FileDrop);
                e.Effect = dragging ? DragDropEffects.Copy : DragDropEffects.None;
            };
            control.DragLeave += (s,e) => dragging = false;
            control.DragDrop += async (s,e) =>
            {
                dragging = false;
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (!loading && paths != null)
                    foreach (string path in paths.Where(p => File.Exists(p) && new[] { ".pdf", ".djvu", ".djv" }.Contains(Path.GetExtension(p).ToLowerInvariant())))
                        await reader.Open(path);
            };
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (time == null) return;
            if (Visible) Reveal(); else { StopAnimation(); dragging = false; }
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); if (Visible) Reveal(); }
        protected override void OnHandleDestroyed(EventArgs e) { StopAnimation(); base.OnHandleDestroyed(e); }

        private void StopAnimation() { if (animation != null) { animation.Dispose(); animation = null; } }

        private void InvalidateScene()
        {
            if (scene != null) { scene.Dispose(); scene = null; }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Width < 1 || Height < 1) return;
            if (scene == null)
            {
                scene = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var background = Graphics.FromImage(scene)) PaintStatic(background);
            }
            double elapsed = time.Elapsed.TotalSeconds;
            g.DrawImageUnscaled(scene, 0, 0);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.ScaleTransform(scale, scale);
            float drift = reader.animateMascot ? (float)(Math.Sin(elapsed * 1.48) * 5) : 0;
            var face = new RectangleF(513, 518 + drift, 68, 68);
            g.DrawImage(mascot, face);
            if (reader.animateMascot) PaintMascotBlink(g, face, MascotBlink(elapsed));
        }

        private void PaintStatic(Graphics g)
        {
            Color background = BackColor;
            Color heading = Blue;
            Color text = White;
            Color hint = Hint;
            Color card = PanelColor;
            g.Clear(background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.ScaleTransform(scale, scale);

            g.DrawImage(logo, new Rectangle(32,22,44,44));
            Write(g, "FCreater", 88, 31, 26, text, true);
            Rule(g, 32, 81, 928);
            Center(g, UiLanguage.Text("Добро пожаловать в FCreater"), 110, 42, heading, true);
            Center(g, UiLanguage.Text("Ваше пространство для работы с документами"), 171, 17, hint);
            Pill(g, "PDF", 427); Pill(g, "DjVu", 482);
            Fill(g, new Rectangle(32,502,430,155), card, 16);
            Fill(g, new Rectangle(498,502,430,155), card, 16);
            Write(g, UiLanguage.Text("Недавние документы"), 48, 518, 18, text, true);
            var entry = Recent;
            if (entry != null) Write(g, Path.GetExtension(entry.Path).ToUpperInvariant().TrimStart('.') + UiLanguage.Text("  ·  Страница ") + (entry.Page + 1), 53, 586, 14, hint);
            Write(g, UiLanguage.Text("Помощник FCreater"), 594, 521, 19, text, true);
            Write(g, UiLanguage.Text("Подскажу, как работать с документами"), 594, 550, 15, hint);
        }

        private static void DrawLoading(Graphics g, double t)
        {
            float turn = (float)(Math.Cos(t * 9) * 11);
            using (var pen = new Pen(Blue, 2))
            {
                g.DrawRectangle(pen, 460, 276, 40, 31);
                g.DrawLine(pen, 480, 276, 480, 307);
                g.DrawLine(pen, 480, 276, 480 + turn, 281);
                g.DrawLine(pen, 480 + turn, 281, 480 + turn, 302);
                g.DrawLine(pen, 480 + turn, 302, 480, 307);
            }
        }
        private static void Rule(Graphics g, int x, int y, int end) { using (var p = new Pen(ButtonColor)) g.DrawLine(p,x,y,end,y); }
        private static void Fill(Graphics g, Rectangle box, Color color, int radius)
        { using (var path = RoundedPath(box,radius)) using (var b = new SolidBrush(color)) g.FillPath(b,path); }
        private static void Pill(Graphics g, string text, int x)
        { Fill(g,new Rectangle(x,203,49,26),ButtonColor,12); Write(g,text,x+8,207,14,White,true); }
        private static void Write(Graphics g,string value,int x,int y,int px,Color shade,bool bold=false)
        { using (var font=UiFont(px,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel)) using(var b=new SolidBrush(shade)) g.DrawString(value,font,b,x,y); }
        private static void Center(Graphics g,string value,int y,int px,Color shade,bool bold=false)
        {
            using (var font=UiFont(px,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using (var b=new SolidBrush(shade))
            using (var f=new StringFormat { Alignment=StringAlignment.Center })
                g.DrawString(value,font,b,new RectangleF(20,y,DesignWidth-40,px*2),f);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopAnimation();
                if (scene != null) scene.Dispose();
                logo.Dispose();
                mascot.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class HomeButton : Button
        {
            internal Rectangle DesignBounds { get; set; }
            internal bool Primary;
            internal bool LanguageChoice;
            internal Action<Graphics, Rectangle, float, bool> DrawDrop;
            internal float ScaleFactor = 1;
            internal bool Gear;
            internal float GearAngle;
            private float hover;
            private readonly Timer animation = new Timer { Interval = 16 };
            private bool inside;
            internal HomeButton()
            {
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                BackColor = CanvasColor;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
                animation.Tick += (s,e) => { float target=inside?1:0; hover+=(target-hover)*.28f; Invalidate(); if (Math.Abs(target-hover)<.02f) animation.Stop(); };
            }
            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); inside=true; animation.Start(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); inside=false; animation.Start(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g=e.Graphics;
                using (var background = new SolidBrush(BackColor)) g.FillRectangle(background, e.ClipRectangle);
                g.SmoothingMode=SmoothingMode.AntiAlias; g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                if (DrawDrop != null) { DrawDrop(g, ClientRectangle, hover, Focused && ShowFocusCues); return; }
                int inset = LanguageChoice ? 1 : Math.Max(1, (int)Math.Round(3 * (1 - hover)));
                var box = Rectangle.Inflate(ClientRectangle, -inset, -inset);
                Color baseColor=Primary?Blue:ButtonColor;
                Color hoverColor=Primary?Color.FromArgb(195,218,255):Color.FromArgb(52,64,83);
                Color text = White;
                Color fill=Color.FromArgb((int)(baseColor.R+(hoverColor.R-baseColor.R)*hover),(int)(baseColor.G+(hoverColor.G-baseColor.G)*hover),(int)(baseColor.B+(hoverColor.B-baseColor.B)*hover));
                g.SmoothingMode=SmoothingMode.AntiAlias; g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                Fill(g,box,fill,Math.Max(5,(int)(12*ScaleFactor)));
                if (hover > .01f || Focused && ShowFocusCues)
                    using (var focus = RoundedPath(Rectangle.Inflate(box, -1, -1), Math.Max(5, (int)(12 * ScaleFactor))))
                    using (var p = new Pen(Color.FromArgb((int)Math.Max(hover * 113, Focused && ShowFocusCues ? 200 : 0), Blue)))
                        g.DrawPath(p, focus);
                if (Gear)
                {
                    PaintGear(g, box, text, GearAngle, ScaleFactor);
                    return;
                }
                var lines=Text.Split('\n');
                if(lines.Length==1) DrawLabel(g,lines[0],box,Math.Max(10,16*ScaleFactor),Enabled?(Primary?CanvasColor:text):Hint);
                else
                {
                    var top = new Rectangle(box.X,box.Y,box.Width,box.Height/2+3);
                    var bottom = new Rectangle(box.X,top.Bottom-4,box.Width,box.Height/2);
                    DrawLabel(g,lines[0],top,22*ScaleFactor,Blue);
                    DrawLabel(g,lines[1],bottom,15*ScaleFactor,text);
                }
            }
            private static void PaintGear(Graphics g, Rectangle box, Color color, float angle, float scale)
            {
                var state = g.Save();
                g.TranslateTransform(box.Left + box.Width / 2f, box.Top + box.Height / 2f);
                g.RotateTransform(angle);
                g.ScaleTransform(scale, scale);
                using (var pen = new Pen(color, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawEllipse(pen, -5.8f, -5.8f, 11.6f, 11.6f);
                    g.DrawEllipse(pen, -2.0f, -2.0f, 4, 4);
                    for (int i = 0; i < 8; i++)
                    {
                        g.DrawLine(pen, 0, -6.1f, 0, -8.0f);
                        g.RotateTransform(45);
                    }
                }
                g.Restore(state);
            }
            internal static void DrawLabel(Graphics g,string value,Rectangle bounds,float px,Color color)
            {
                using (var f=UiFont(px,FontStyle.Bold,GraphicsUnit.Pixel))
                using (var b=new SolidBrush(color))
                using (var sf=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap })
                    g.DrawString(value,f,b,bounds,sf);
            }
            protected override void Dispose(bool disposing) { if(disposing) animation.Dispose(); base.Dispose(disposing); }
        }
    }
}
