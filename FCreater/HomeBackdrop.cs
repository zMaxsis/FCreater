using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private enum BackdropStyle { Combined, Particles, Documents, Aurora, Grid, Off }
    private BackdropStyle backdropStyle;
    private int backdropIntensity = 65;
    private bool backdropParallax = true, animateMascot = true, pauseBackdrop = true;

    private sealed class WelcomeBackdrop : Panel
    {
        private readonly Stopwatch time = Stopwatch.StartNew();
        private readonly Particle[] particles = new Particle[16];
        private readonly PointF[] positions = new PointF[16];
        private double firstBackdropFrame = -1;
        private double firstDocumentFrame = -1;
        private const double FlightDuration = 2.45;
        private PointF parallax;
        private Bitmap aura;
        private readonly BackdropRail leftRail, rightRail;
        private double lastAdvance;

        private struct Particle
        {
            public double X, Y, Phase;
        }

        internal WelcomeBackdrop()
        {
            ResizeRedraw = true;
            leftRail = new BackdropRail(this, false);
            rightRail = new BackdropRail(this, true);
            Controls.Add(leftRail);
            Controls.Add(rightRail);
            var random = new Random(41);
            for (int i = 0; i < particles.Length; i++)
                particles[i] = new Particle { X = random.NextDouble(), Y = random.NextDouble(), Phase = random.NextDouble() * 6.28 };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.Style |= 0x02000000; // WS_CLIPCHILDREN
                return parameters;
            }
        }

        internal void LayoutRails(Rectangle center)
        {
            SetRailBounds(leftRail, new Rectangle(0, 0, center.Left, ClientSize.Height));
            SetRailBounds(rightRail, new Rectangle(center.Right, 0, ClientSize.Width - center.Right, ClientSize.Height));
        }

        private static void SetRailBounds(Control rail, Rectangle bounds)
        {
            rail.Visible = bounds.Width >= 48 && bounds.Height > 0;
            if (rail.Visible && bounds != rail.Bounds) rail.Bounds = bounds;
        }

        internal void RefreshBackdrop()
        {
            leftRail.AmbientAt = rightRail.AmbientAt = double.NegativeInfinity;
            leftRail.Invalidate();
            rightRail.Invalidate();
            if (FindForm() is Reader reader) SetClock(reader);
        }

        private sealed class BackdropRail : Control
        {
            private readonly WelcomeBackdrop backdrop;
            private readonly bool right;
            internal Bitmap GlowLayer, Ambient;
            internal double AmbientAt = double.NegativeInfinity;

            internal BackdropRail(WelcomeBackdrop backdrop, bool right)
            {
                this.backdrop = backdrop;
                this.right = right;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                backdrop.PaintRail(e, this, right);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    GlowLayer?.Dispose();
                    Ambient?.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (FindForm() is Reader reader) SetClock(reader);
        }

        private void SetClock(Reader reader)
        {
            if (!Visible && reader.pauseBackdrop) time.Stop(); else time.Start();
        }

        internal void AdvanceBackdrop(Reader reader)
        {
            if (reader.backdropStyle == BackdropStyle.Off || reader.backdropIntensity == 0) return;
            Point mouse = PointToClient(Cursor.Position);
            bool track = reader.backdropParallax && ClientRectangle.Contains(mouse);
            float x = track ? 2f * mouse.X / Math.Max(1, Width) - 1 : 0;
            float y = track ? 2f * mouse.Y / Math.Max(1, Height) - 1 : 0;
            double now = time.Elapsed.TotalSeconds;
            float blend = (float)(1 - Math.Exp(-Math.Min(.15, now - lastAdvance) * 8));
            lastAdvance = now;
            parallax.X += (x - parallax.X) * blend;
            parallax.Y += (y - parallax.Y) * blend;
            if (leftRail.Visible) leftRail.Invalidate();
            if (rightRail.Visible) rightRail.Invalidate();
        }

        private void PaintRail(PaintEventArgs paint, BackdropRail surface, bool right)
        {
            Graphics g = paint.Graphics;
            var reader = FindForm() as Reader;
            if (reader == null || reader.backdropStyle == BackdropStyle.Off || reader.backdropIntensity == 0)
            {
                using (var fill = new SolidBrush(BackColor)) g.FillRectangle(fill, paint.ClipRectangle);
                return;
            }
            Rectangle rail = surface.Bounds;
            double t = time.Elapsed.TotalSeconds;
            if (firstBackdropFrame < 0) firstBackdropFrame = t;
            float strength = reader.backdropIntensity / 100f;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color tint = Color.FromArgb(130, 178, 246);
            float width = rail.Width, height = rail.Height;
            double phase = t + (right ? 4.1 : 0);
            double opening = t - firstBackdropFrame;
            BackdropStyle style = reader.backdropStyle;
            PaintAmbient(g, surface, style, right, tint, t, phase, opening, strength);
            if (style == BackdropStyle.Combined || style == BackdropStyle.Grid)
                PaintGridMotion(g, width, height, phase, tint, strength * (.20f + .80f * Ease(opening / 1.4)), style == BackdropStyle.Combined);
            if (style == BackdropStyle.Combined || style == BackdropStyle.Documents)
            {
                if (width >= 75 && firstDocumentFrame < 0) firstDocumentFrame = t;
                PaintDocuments(g, width, height, phase, t - firstDocumentFrame, tint, strength, right);
            }
            if (style == BackdropStyle.Combined || style == BackdropStyle.Particles)
                PaintParticles(g, rail, phase, tint, strength * (.25f + .75f * Ease(opening / 2.1)),
                    reader.backdropParallax, style == BackdropStyle.Combined);
            int fadeWidth = Math.Min(58, rail.Width / 3);
            var fade = new Rectangle(right ? 0 : rail.Width - fadeWidth, 0, fadeWidth, rail.Height);
            Color clear = Color.FromArgb(0, BackColor);
            using (var edge = new LinearGradientBrush(fade, right ? BackColor : clear, right ? clear : BackColor, LinearGradientMode.Horizontal))
                g.FillRectangle(edge, fade);
            g.Restore(state);
        }

        private void PaintAmbient(Graphics g, BackdropRail surface, BackdropStyle style, bool right,
            Color tint, double now, double phase, double opening, float strength)
        {
            if (surface.Ambient == null || surface.Ambient.Size != surface.ClientSize)
            {
                surface.Ambient?.Dispose();
                surface.Ambient = new Bitmap(surface.Width, surface.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                surface.AmbientAt = double.NegativeInfinity;
            }
            if (now - surface.AmbientAt >= .12)
            {
                using (var background = Graphics.FromImage(surface.Ambient))
                {
                    background.Clear(BackColor);
                    if (style == BackdropStyle.Combined || style == BackdropStyle.Aurora)
                        PaintAurora(background, surface, right, surface.Width, surface.Height, phase,
                            strength * (.18f + .82f * Ease(opening / 1.9)));
                    if (style == BackdropStyle.Combined || style == BackdropStyle.Grid)
                        PaintGrid(background, surface.Width, surface.Height, tint, strength * (.20f + .80f * Ease(opening / 1.4)),
                            style == BackdropStyle.Combined);
                }
                surface.AmbientAt = now;
            }
            g.DrawImageUnscaled(surface.Ambient, 0, 0);
        }

        private void PaintAurora(Graphics g, BackdropRail surface, bool right, float width, float height, double t, float strength)
        {
            if (aura == null)
            {
                aura = new Bitmap(160, 192, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var buffer = Graphics.FromImage(aura))
                using (var ellipse = new GraphicsPath())
                {
                    ellipse.AddEllipse(0, 0, 159, 191);
                    using (var glow = new PathGradientBrush(ellipse))
                    {
                        glow.CenterColor = Color.FromArgb(92, 48, 101, 175);
                        glow.SurroundColors = new[] { Color.Transparent };
                        glow.FocusScales = new PointF(.06f, .10f);
                        buffer.FillPath(glow, ellipse);
                    }
                }
            }
            var reduced = new Size(Math.Max(1, (int)width / 4), Math.Max(1, (int)height / 4));
            if (surface.GlowLayer == null || surface.GlowLayer.Size != reduced)
            {
                surface.GlowLayer?.Dispose();
                surface.GlowLayer = new Bitmap(reduced.Width, reduced.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            }
            float x = (float)(-width * (right ? .36 : .70) + Math.Sin(t * .17) * width * .26 + parallax.X * 18);
            float y = (float)(height * (.15 + Math.Cos(t * .23) * .20) + parallax.Y * 20);
            using (var layer = Graphics.FromImage(surface.GlowLayer))
            using (var opacity = new System.Drawing.Imaging.ImageAttributes())
            {
                layer.Clear(BackColor);
                layer.InterpolationMode = InterpolationMode.Bilinear;
                layer.ScaleTransform(reduced.Width / width, reduced.Height / height);
                opacity.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = strength });
                var location = new[] { new PointF(x, y), new PointF(x + width * 2.04f, y),
                    new PointF(x, y + height * .78f) };
                layer.DrawImage(aura, location, new RectangleF(0, 0, aura.Width, aura.Height), GraphicsUnit.Pixel, opacity);
            }
            InterpolationMode previous = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(surface.GlowLayer, new Rectangle(0, 0, (int)width, (int)height));
            g.InterpolationMode = previous;
        }

        private static void PaintGrid(Graphics g, float width, float height, Color tint, float strength, bool soft)
        {
            using (var pen = new Pen(Color.FromArgb((int)((soft ? 13 : 26) * strength), tint)))
            {
                for (int x = 14; x < width; x += 38) g.DrawLine(pen, x, 0, x, height);
                for (int y = 16; y < height; y += 38) g.DrawLine(pen, 0, y, width, y);
            }
        }

        private static void PaintGridMotion(Graphics g, float width, float height, double t, Color tint, float strength, bool soft)
        {
            using (var pen = new Pen(Color.FromArgb((int)((soft ? 13 : 26) * strength), tint)))
            {
                g.DrawEllipse(pen, -width * .72f, (float)(height * .21 + Math.Sin(t * .28) * 32), width * 1.65f, height * .48f);
                float scan = (float)(height * (.50 + Math.Sin(t * .22) * .40));
                pen.Color = Color.FromArgb((int)((soft ? 24 : 52) * strength), tint);
                g.DrawLine(pen, 10, scan, width * .86f, scan);
            }
        }

        private static float Ease(double progress)
        {
            float p = (float)Math.Max(0, Math.Min(1, progress));
            return p * p * (3 - 2 * p);
        }

        private static PointF FlightPosition(float width, float height, float size, int index, bool right, float p)
        {
            float remaining = 1 - p;
            float startY = height * (index == 0 ? .43f : .91f);
            float endY = height * (index == 0 ? .26f : .73f);
            float bend = Math.Min(135, height * .16f);
            // Mirror each curve so both flights start outside the window and arc into the side panels.
            float endX = width * (index == 0 ? .50f : .56f);
            float x = remaining * remaining * remaining * (-55 * size) +
                3 * remaining * remaining * p * width * .10f +
                3 * remaining * p * p * width * .70f + p * p * p * endX;
            float y = remaining * remaining * remaining * startY +
                3 * remaining * remaining * p * (endY - bend * .32f) +
                3 * remaining * p * p * (endY - bend) + p * p * p * endY;
            return new PointF(right ? width - x : x, y);
        }

        private static void PaintFlightTrail(Graphics g, float width, float height, float size,
            int index, bool right, float travel, Color tint, float strength)
        {
            if (travel <= .08f || travel >= .98f) return;
            float glow = (float)Math.Sin(travel * Math.PI) * strength;
            using (var pen = new Pen(tint) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                PointF previous = FlightPosition(width, height, size, index, right, travel);
                for (int step = 1; step <= 7; step++)
                {
                    float position = Math.Max(0, travel - step * .021f);
                    PointF next = FlightPosition(width, height, size, index, right, position);
                    pen.Width = (9 - step) * .49f * size;
                    pen.Color = Color.FromArgb((int)((9 - step) * 9 * glow), tint);
                    g.DrawLine(pen, previous, next);
                    previous = next;
                }
            }
        }

        private void PaintDocuments(Graphics g, float width, float height, double t, double opening, Color tint, float strength, bool right)
        {
            float size = Math.Min(1.55f, width / 166);
            if (size < .45f) return;
            for (int i = 0; i < 2; i++)
            {
                double flight = (opening - i * .38 - (right ? .16 : 0)) / FlightDuration;
                if (flight <= 0) continue;
                float travel = Ease(flight);
                float opacity = Ease(flight * 3);
                PaintFlightTrail(g, width, height, size, i, right, travel, tint, strength);
                PointF center = FlightPosition(width, height, size, i, right, travel);
                double phase = t * .58 + i * 2.7;
                float side = right ? 1f : -1f;
                float drift = Ease((travel - .52) / .48);
                float weight = strength * opacity;
                float flare = (float)Math.Sin(travel * Math.PI) * weight;
                var saved = g.Save();
                g.TranslateTransform(center.X + ((float)(Math.Cos(phase) * 9) + parallax.X * 13) * drift,
                    center.Y + ((float)(Math.Sin(phase) * 12) + parallax.Y * 16) * drift);
                g.RotateTransform(side * ((i == 0 ? 17 : -12) + (1 - travel) * 37) + (float)(Math.Sin(phase) * 4) * drift);
                float cardScale = size * (.73f + .27f * travel);
                g.ScaleTransform(cardScale, cardScale);
                using (var card = new GraphicsPath())
                using (var fill = new SolidBrush(Color.FromArgb((int)(26 * weight), tint)))
                using (var pen = new Pen(Color.FromArgb((int)(119 * weight + 67 * flare), tint), 1.25f) { LineJoin = LineJoin.Round })
                using (var font = UiFont(15, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    card.AddPolygon(new[] { new Point(-31,-39), new Point(15,-39), new Point(31,-22),
                        new Point(31,39), new Point(-31,39) });
                    if (flare > .02f)
                        using (var halo = new Pen(Color.FromArgb((int)(25 * flare), tint), 5.5f) { LineJoin = LineJoin.Round })
                            g.DrawPath(halo, card);
                    g.FillPath(fill, card);
                    g.DrawPath(pen, card);
                    g.DrawLines(pen, new[] { new Point(15,-39), new Point(15,-22), new Point(31,-22) });
                    fill.Color = pen.Color;
                    g.DrawString((i == 0) != right ? "PDF" : "DjVu", font, fill, -23, -15);
                    g.DrawLine(pen, -20, 10, 20, 10);
                    g.DrawLine(pen, -20, 18, 12, 18);
                    g.DrawLine(pen, -20, 26, 3, 26);
                }
                g.Restore(saved);
            }
        }

        private void PaintParticles(Graphics g, Rectangle rail, double t, Color tint, float strength, bool track, bool soft)
        {
            Point mouse = track ? PointToClient(Cursor.Position) : new Point(-1000, -1000);
            int count = soft ? 10 : particles.Length;
            using (var line = new Pen(tint))
            using (var dot = new SolidBrush(tint))
            for (int i = 0; i < count; i++)
            {
                Particle particle = particles[i];
                float x = 12 + (float)particle.X * (rail.Width - 24) + (float)Math.Sin(t * .42 + particle.Phase) * 9 + parallax.X * 7;
                float y = 16 + (float)particle.Y * (rail.Height - 32) + (float)Math.Cos(t * .57 + particle.Phase) * 13 + parallax.Y * 9;
                float dx = x + rail.X - mouse.X, dy = y + rail.Y - mouse.Y;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                float retreat = distance > 1 && distance < 112 ? (float)((1 - distance / 112) * 22 / distance) : 0;
                x += dx * retreat;
                y += dy * retreat;
                positions[i] = new PointF(x, y);
                for (int j = 0; j < i; j++)
                {
                    float nx = x - positions[j].X, ny = y - positions[j].Y;
                    float separation = nx * nx + ny * ny;
                    if (separation >= 8100) continue;
                    line.Color = Color.FromArgb((int)((soft ? 33 : 68) * strength * (1 - separation / 8100)), tint);
                    g.DrawLine(line, x, y, positions[j].X, positions[j].Y);
                }
                dot.Color = Color.FromArgb((int)((96 + 49 * Math.Sin(t * .9 + particle.Phase)) * strength), tint);
                float radius = i % 4 == 0 ? 1.65f : 1.05f;
                g.FillEllipse(dot, x - radius, y - radius, radius * 2, radius * 2);
            }
        }

        private void ReleaseAura()
        {
            if (aura == null) return;
            aura.Dispose();
            aura = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ReleaseAura();
            base.Dispose(disposing);
        }
    }
}
