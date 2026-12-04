using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SkiaSharp;

internal sealed partial class Reader
{
    private enum GraphicsQuality { Adaptive, Detail, Fast, Pixels, Windows }
    private enum GraphicsBackend { Automatic, DirectX12, DirectX11, DirectX10, Skia, Windows }

    private static int GraphicsLimit(GraphicsBackend backend)
    {
        switch (backend)
        {
            case GraphicsBackend.DirectX11: return 11;
            case GraphicsBackend.DirectX10: return 10;
            case GraphicsBackend.Skia:
            case GraphicsBackend.Windows: return 0;
            default: return 12;
        }
    }

    private void BuildGraphicsMenu()
    {
        var graphics = new ToolStripMenuItem(UiLanguage.Text("Графика")) { ForeColor = Ink };
        var filter = new ToolStripMenuItem(UiLanguage.Text("Отрисовка страницы")) { ForeColor = Ink };
        foreach (var choice in new[]
        {
            Tuple.Create(UiLanguage.Text("Адаптивная"), GraphicsQuality.Adaptive),
            Tuple.Create(UiLanguage.Text("Быстрая"), GraphicsQuality.Fast),
            Tuple.Create(UiLanguage.Text("Пиксельная"), GraphicsQuality.Pixels)
        })
        {
            var option = new ToolStripMenuItem(choice.Item1) { ForeColor = Ink, Tag = choice.Item2 };
            option.Click += (sender, e) => { picture.Quality = choice.Item2; SaveReadingHistory(); };
            filter.DropDownItems.Add(option);
        }
        filter.DropDownOpening += (sender, e) =>
        {
            foreach (ToolStripMenuItem option in filter.DropDownItems) option.Checked = (GraphicsQuality)option.Tag == picture.Quality;
        };
        var cache = new ToolStripMenuItem(UiLanguage.Text("Кэш страниц")) { ForeColor = Ink };
        foreach (int size in new[] { 96, 160, 256 })
        {
            long bytes = size * 1024L * 1024;
            var option = new ToolStripMenuItem(size + UiLanguage.Text(" МБ")) { ForeColor = Ink, Tag = bytes };
            option.Click += (sender, e) =>
            {
                pageCacheBudget = bytes;
                TrimPageCache();
                SaveReadingHistory();
            };
            cache.DropDownItems.Add(option);
        }
        cache.DropDownOpening += (sender, e) =>
        {
            foreach (ToolStripMenuItem option in cache.DropDownItems) option.Checked = (long)option.Tag == pageCacheBudget;
        };
        graphics.DropDownItems.Add(filter);
        graphics.DropDownItems.Add(cache);
        menu.DropDownItems.Add(graphics);
    }

    private sealed class SmoothPageBox : Control
    {
        private Image image;
        private GraphicsQuality quality;
        private GraphicsBackend backend;
        private int hardwareLimit = 12;
        private bool moving, fallback;
        private PageGraphics skia;
        private GpuSurface gpu;
        private IntPtr overlayTexture;
        private readonly LinkedList<PageTexture> textures = new LinkedList<PageTexture>();
        private readonly Dictionary<Bitmap, LinkedListNode<PageTexture>> textureLookup = new Dictionary<Bitmap, LinkedListNode<PageTexture>>();
        private long textureBytes;
        private readonly Timer deferredPresent = new Timer { Interval = 18 };
        private Size presentedSize, zoomSurfaceSize;
        private bool frameCurrent, softwareFallback, zooming;
        private bool gpuPresented, overlayDirty = true;
        internal static long TextureBudget = 1024L * 1024 * 1024;
        private bool UseWindows { get { return backend == GraphicsBackend.Windows || quality == GraphicsQuality.Windows; } }
        internal string BackendName
        {
            get
            {
                if (!gpuPresented) return UseWindows || fallback ? "Windows (CPU)" : "Skia (CPU)";
                return gpu.Backend >= 10 ? "DirectX " + gpu.Backend + " + Direct2D" : "Direct2D (GPU)";
            }
        }

        internal GraphicsBackend Backend
        {
            get { return backend; }
            set
            {
                if (backend == value) return;
                backend = value;
                RetryGraphics();
            }
        }

        internal void RetryGraphics()
        {
            ReleaseGpu();
            ReleaseGraphics();
            hardwareLimit = GraphicsLimit(backend);
            fallback = false;
            Invalidate();
        }

        internal void ResumePresentation()
        {
            frameCurrent = false;
            softwareFallback = false;
            deferredPresent.Interval = 18;
            if (Visible && image != null) Invalidate();
        }
        internal Action<Graphics, Size> Overlay;
        internal Func<bool> HasOverlay;

        internal void RefreshOverlay()
        {
            frameCurrent = false;
            overlayDirty = true;
            Invalidate();
        }

        internal SmoothPageBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            deferredPresent.Tick += (s, e) =>
            {
                deferredPresent.Stop();
                if (softwareFallback && moving) return;
                softwareFallback = false;
                if (Visible && image != null && FindForm()?.WindowState != FormWindowState.Minimized) Invalidate();
            };
        }

        private sealed class PageTexture
        {
            internal Bitmap Page;
            internal IntPtr Texture;
            internal long Bytes;
            internal Size Size;
        }

        private long SurfaceReserve { get { return ((long)Width * Height * 3 + 2048L * 2048) * 4; } }

        internal bool CanWarmTextures { get { return gpuPresented && gpu != null; } }

        internal void WarmTexture(Bitmap bitmap, Bitmap uploadImage)
        {
            Bitmap upload = uploadImage ?? bitmap;
            if (!CanWarmTextures || upload.Width * (long)upload.Height * 4 > (TextureBudget - SurfaceReserve) / 3) return;
            try { GetTexture(bitmap, upload); }
            catch (Exception error)
            {
                if (!GpuSurface.Recoverable(error)) throw;
                Debug.WriteLine(error);
            }
        }

        private IntPtr GetTexture(Bitmap bitmap, Bitmap upload = null)
        {
            long capacity = TextureBudget - SurfaceReserve;
            LinkedListNode<PageTexture> node;
            if (textureLookup.TryGetValue(bitmap, out node))
            {
                if (upload != null || node.Value.Size.Width >= Math.Min(bitmap.Width, ClientSize.Width) &&
                    node.Value.Size.Height >= Math.Min(bitmap.Height, ClientSize.Height))
                {
                    textures.Remove(node);
                    textures.AddFirst(node);
                    TrimTextures(capacity, 0);
                    return node.Value.Texture;
                }
                DropTexture(node);
            }
            upload = upload ?? bitmap;
            long bytes = upload.Width * (long)upload.Height * 4;
            if (bytes > capacity || upload.Width > gpu.MaxTexture || upload.Height > gpu.MaxTexture) return IntPtr.Zero;
            TrimTextures(capacity - bytes, 1);
            IntPtr texture = gpu.Upload(upload);
            if (texture == IntPtr.Zero) return texture;
            textureLookup.Add(bitmap, textures.AddFirst(new PageTexture { Page = bitmap, Texture = texture, Bytes = bytes, Size = upload.Size }));
            textureBytes += bytes;
            return texture;
        }

        private void TrimTextures(long capacity, int incoming)
        {
            while (textures.Count > 0 && (textureBytes > capacity || textures.Count + incoming > 12))
                DropTexture(textures.Last);
        }

        private void DropTexture(LinkedListNode<PageTexture> node)
        {
            textureBytes -= node.Value.Bytes;
            GpuSurface.Release(ref node.Value.Texture);
            textureLookup.Remove(node.Value.Page);
            textures.Remove(node);
        }

        internal void DisposeBitmap(Bitmap bitmap)
        {
            if (bitmap == null) return;
            LinkedListNode<PageTexture> node;
            if (textureLookup.TryGetValue(bitmap, out node)) DropTexture(node);
            bitmap.Dispose();
        }

        internal Image Image
        {
            get { return image; }
            set
            {
                if (ReferenceEquals(image, value)) return;
                image = value;
                frameCurrent = false;
                deferredPresent.Interval = 18;
                overlayDirty = true;
                ReleaseGraphics();
                if (image == null) ReleaseGpu();
                Invalidate();
            }
        }

        internal GraphicsQuality Quality
        {
            get { return quality; }
            set
            {
                if (quality == value) return;
                quality = value;
                ReleaseGpu();
                ReleaseGraphics();
                Invalidate();
            }
        }

        internal bool Dragging
        {
            get { return moving; }
            set
            {
                if (moving == value) return;
                moving = value;
                if (!moving && softwareFallback)
                {
                    softwareFallback = false;
                    deferredPresent.Stop();
                }
                Invalidate();
            }
        }

        internal void SetZooming(bool value)
        {
            zooming = value;
            zoomSurfaceSize = value && gpuPresented ? presentedSize : Size.Empty;
            Dragging = value;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (image != null && ClientSize.Width > 0 && ClientSize.Height > 0)
            {
                Rectangle clip = Rectangle.Intersect(e.ClipRectangle, ClientRectangle);
                bool rendered = false;
                if (Parent != null)
                {
                    Rectangle visible = Parent.ClientRectangle;
                    visible.Offset(-Left, -Top);
                    clip = Rectangle.Intersect(clip, visible);
                }
                if (!UseWindows && !fallback && !clip.IsEmpty)
                {
                    try
                    {
                        if (skia == null) skia = new PageGraphics((Bitmap)image);
                        skia.Draw(e.Graphics, ClientSize, clip, quality, moving);
                        rendered = true;
                    }
                    catch (Exception error)
                    {
                        if (!(error is TypeInitializationException || error is DllNotFoundException ||
                            error is EntryPointNotFoundException || error is FileNotFoundException ||
                            error is BadImageFormatException || error is ExternalException ||
                            error is OutOfMemoryException || error is InvalidOperationException)) throw;
                        Debug.WriteLine(error);
                        fallback = true;
                        ReleaseGraphics();
                    }
                }
                if (!rendered && !clip.IsEmpty)
                {
                    var state = e.Graphics.Save();
                    e.Graphics.SetClip(clip, CombineMode.Intersect);
                    e.Graphics.InterpolationMode = moving ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
                    e.Graphics.PixelOffsetMode = moving ? PixelOffsetMode.Half : PixelOffsetMode.HighQuality;
                    using (var edges = new ImageAttributes())
                    {
                        edges.SetWrapMode(WrapMode.TileFlipXY);
                        e.Graphics.DrawImage(image, ClientRectangle, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, edges);
                    }
                    e.Graphics.Restore(state);
                }
            }
            base.OnPaint(e);
            if (image == null) e.Graphics.Clear(BackColor);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x000F && image != null && !softwareFallback && !UseWindows &&
                quality != GraphicsQuality.Detail && hardwareLimit > 0 && DrawHardware())
            {
                GpuSurface.ValidateRect(Handle, IntPtr.Zero);
                message.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref message);
        }

        private bool DrawHardware()
        {
            long footprint = (long)image.Width * image.Height * 4 + SurfaceReserve;
            if (Width < 1 || Height < 1 || Width > 8192 || Height > 8192 || footprint > TextureBudget)
            {
                ReleaseGpu();
                return false;
            }
            try
            {
                if (gpu == null) gpu = new GpuSurface(Handle, hardwareLimit);
                if (Width > gpu.MaxTexture || Height > gpu.MaxTexture ||
                    image.Width > gpu.MaxTexture || image.Height > gpu.MaxTexture) { gpuPresented = false; return false; }
                IntPtr pageTexture = GetTexture((Bitmap)image);
                if (pageTexture == IntPtr.Zero) return HandleHardwareFailure();
                if (overlayDirty)
                {
                    GpuSurface.Release(ref overlayTexture);
                    if (Overlay != null && HasOverlay != null && HasOverlay())
                    {
                        double scale = Math.Min(1, 1800.0 / Math.Max(image.Width, image.Height));
                        using (var overlay = new Bitmap(Math.Max(1, (int)(image.Width * scale)),
                            Math.Max(1, (int)(image.Height * scale)), PixelFormat.Format32bppPArgb))
                        {
                            using (var g = Graphics.FromImage(overlay)) Overlay(g, overlay.Size);
                            overlayTexture = gpu.Upload(overlay);
                            if (overlayTexture == IntPtr.Zero) return HandleHardwareFailure();
                        }
                    }
                    overlayDirty = false;
                }
                Size target = ClientSize;
                if (zooming && gpu.Backend == 12)
                {
                    if (zoomSurfaceSize.IsEmpty) zoomSurfaceSize = target;
                    target = zoomSurfaceSize;
                }
                var renderBounds = new Rectangle(Point.Empty, target);
                if (!gpu.Begin(target, 0xFFFFFFu)) return HandleHardwareFailure();
                gpu.Draw(pageTexture, renderBounds, 1, quality == GraphicsQuality.Pixels, renderBounds);
                if (overlayTexture != IntPtr.Zero) gpu.Draw(overlayTexture, renderBounds, 1, false, renderBounds);
                bool deferred;
                if (gpu.End(out deferred))
                {
                    if (deferred)
                    {
                        if (!frameCurrent || presentedSize != target)
                        {
                            PaintWithSoftware();
                            return false;
                        }
                        if (!deferredPresent.Enabled)
                        {
                            deferredPresent.Interval = Math.Min(240, deferredPresent.Interval + 12);
                            deferredPresent.Start();
                        }
                    }
                    else
                    {
                        deferredPresent.Stop();
                        deferredPresent.Interval = 18;
                        gpuPresented = true;
                        frameCurrent = true;
                        presentedSize = target;
                    }
                    return true;
                }
                return HandleHardwareFailure();
            }
            catch (Exception error)
            {
                if (!GpuSurface.Recoverable(error)) throw;
                Debug.WriteLine(error);
                return HandleHardwareFailure();
            }
        }

        private bool HandleHardwareFailure()
        {
            if (moving) PaintWithSoftware();
            else LowerHardwareLimit();
            return false;
        }

        private void PaintWithSoftware()
        {
            ReleaseGpu();
            softwareFallback = true;
            if (moving) return;
            deferredPresent.Interval = 80;
            deferredPresent.Start();
        }

        private void LowerHardwareLimit()
        {
            int failed = gpu == null ? 1 : gpu.Backend;
            hardwareLimit = failed == 12 ? 11 : failed == 11 ? 10 : failed == 10 ? 1 : 0;
            ReleaseGpu();
            if (hardwareLimit > 0) deferredPresent.Start();
        }

        private void ReleaseGpu()
        {
            deferredPresent.Stop();
            softwareFallback = false;
            frameCurrent = false;
            while (textures.Count > 0) DropTexture(textures.Last);
            GpuSurface.Release(ref overlayTexture);
            if (gpu != null) gpu.Dispose();
            gpu = null;
            gpuPresented = false;
            overlayDirty = true;
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            ReleaseGpu();
            hardwareLimit = GraphicsLimit(backend);
            base.OnHandleDestroyed(e);
        }

        private void ReleaseGraphics()
        {
            if (skia != null) skia.Dispose();
            skia = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { ReleaseGpu(); ReleaseGraphics(); }
            base.Dispose(disposing);
            if (disposing) deferredPresent.Dispose();
        }
    }

    private sealed class PageGraphics : IDisposable
    {
        private readonly SKImage source;
        private Bitmap scratch;
        private Rectangle lastClip;
        private Size lastSize;
        private int lastQuality = -1;

        internal PageGraphics(Bitmap image)
        {
            var bounds = new Rectangle(Point.Empty, image.Size);
            BitmapData pixels = image.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var info = new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                source = SKImage.FromPixelCopy(info, pixels.Scan0, pixels.Stride);
                if (source == null) throw new InvalidOperationException(UiLanguage.Text("Не удалось создать графический слой страницы."));
            }
            finally { image.UnlockBits(pixels); }
        }

        internal void Draw(Graphics display, Size page, Rectangle clip, GraphicsQuality quality, bool moving)
        {
            int filter = quality == GraphicsQuality.Pixels ? 0 :
                quality == GraphicsQuality.Fast || (quality == GraphicsQuality.Adaptive && moving) ? 1 : 2;
            if (scratch == null || !lastClip.Contains(clip) || lastSize != page || lastQuality != filter)
            {
                Rectangle sample = moving
                    ? Rectangle.Intersect(new Rectangle(Point.Empty, page), Rectangle.Inflate(clip, 96, 96)) : clip;
                if (scratch == null || scratch.Size != sample.Size)
                {
                    scratch?.Dispose();
                    scratch = new Bitmap(sample.Width, sample.Height, PixelFormat.Format32bppPArgb);
                }
                RenderVisible(page, sample, filter);
                lastClip = sample;
                lastSize = page;
                lastQuality = filter;
            }
            display.DrawImageUnscaled(scratch, lastClip.Location);
        }

        private void RenderVisible(Size page, Rectangle clip, int filter)
        {
            BitmapData pixels = scratch.LockBits(new Rectangle(Point.Empty, clip.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var info = new SKImageInfo(clip.Width, clip.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using (var surface = SKSurface.Create(info, pixels.Scan0, pixels.Stride))
                {
                    if (surface == null) throw new InvalidOperationException(UiLanguage.Text("Не удалось создать буфер области просмотра."));
                    SKCanvas canvas = surface.Canvas;
                    canvas.Clear(SKColors.White);
                    var sample = filter == 2 ? new SKSamplingOptions(SKCubicResampler.Mitchell) :
                        new SKSamplingOptions(filter == 1 ? SKFilterMode.Linear : SKFilterMode.Nearest, SKMipmapMode.None);
                    canvas.DrawImage(source, new SKRect(-clip.X, -clip.Y, page.Width - clip.X, page.Height - clip.Y), sample);
                    canvas.Flush();
                }
            }
            finally { scratch.UnlockBits(pixels); }
        }

        public void Dispose()
        {
            source.Dispose();
            if (scratch != null) scratch.Dispose();
        }
    }
}
