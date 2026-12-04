using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private bool pageWheel;
    private int wheelRemainder, wheelTarget;
    private ContextMenuStrip readingModes;
    private Button readingModeButton;
    private ViewportWheel wheelFilter;
    private FrameClock wheelFrames;
    private FrameClock zoomFrames;
    private readonly Stopwatch zoomAnimation = new Stopwatch();
    private double zoomStart, zoomGoal;
    private Point zoomAnchor;
    private PointF zoomDocumentPoint;
    private readonly Stopwatch wheelWatch = new Stopwatch();
    private int wheelStart;
    private readonly System.Windows.Forms.Timer warmDelay = new System.Windows.Forms.Timer { Interval = 40 };
    private readonly HashSet<int> warmAttempts = new HashSet<int>();
    private readonly HashSet<int> previewAttempts = new HashSet<int>();
    private PageWarmup warmup;
    private int readingDirection = 1;
    private bool closingReader;

    private sealed class PageWarmup
    {
        internal DocumentTab Tab;
        internal int Index, RasterEdge;
        internal Task<Bitmap> Work;
        internal Task Completion;
        internal Bitmap UploadImage;
        internal bool Preview;
    }

    private static Bitmap RenderPage(IPageDocument source, int index, int edgeLimit = 0)
    { lock (source) return source.Render(index, edgeLimit); }

    private int PreviewEdge()
    {
        int physicalEdge = Math.Max(canvas.ClientSize.Width, canvas.ClientSize.Height);
        return Math.Min(rasterEdge, Math.Max(1920, Math.Min(3200, physicalEdge * 2)));
    }

    private void BuildReadingMode(Control parent)
    {
        readingModes = new ContextMenuStrip { Renderer = new DarkRenderer(), ForeColor = Ink, BackColor = Surface };
        foreach (bool paged in new[] { false, true })
        {
            var item = new ToolStripMenuItem(paged ? UiLanguage.Text("Постранично · колесо меняет страницу") : UiLanguage.Text("Прокрутка колёсиком · плавно по странице"))
                { ForeColor = Ink, Tag = paged };
            item.Click += (sender, e) =>
            {
                StopWheel();
                wheelRemainder = 0;
                pageWheel = paged;
                UpdateReadingMode();
                SaveReadingHistory();
            };
            readingModes.Items.Add(item);
        }
        readingModeButton = WorkspaceButton("", () =>
        {
            readingModes.Show(readingModeButton.PointToScreen(Point.Empty), ToolStripDropDownDirection.AboveLeft);
        });
        readingModeButton.Dock = DockStyle.Right;
        readingModeButton.AutoSize = false;
        readingModeButton.Width = 174;
        readingModeButton.AccessibleName = UiLanguage.Text("Режим колеса мыши");
        parent.Controls.Add(readingModeButton);
        UpdateReadingMode();
        warmDelay.Tick += (sender, e) => { warmDelay.Stop(); WarmNextPage(); };
        Shown += (sender, e) =>
        {
            wheelFilter = new ViewportWheel(this);
            Application.AddMessageFilter(wheelFilter);
        };
    }

    private void UpdateReadingMode()
    {
        readingModeButton.Text = pageWheel ? UiLanguage.Text("Постранично ▾") : UiLanguage.Text("Прокрутка колёсиком ▾");
        foreach (ToolStripMenuItem item in readingModes.Items) item.Checked = (bool)item.Tag == pageWheel;
    }

    private async void ProcessWheel(int delta)
    {
        if (document == null || busy && pageTurnTarget < 0 || activeStroke != null || panningControl != null) return;
        StopZoom();
        if (pageWheel)
        {
            wheelRemainder += delta;
            if (Math.Abs(wheelRemainder) < 120) return;
            int steps = wheelRemainder / 120;
            wheelRemainder %= 120;
            await GoRelative(-steps);
            return;
        }
        if (busy) return;

        int current = -canvas.AutoScrollPosition.Y;
        int max = Math.Max(0, canvas.VerticalScroll.Maximum - canvas.VerticalScroll.LargeChange + 1);
        if (!canvas.VerticalScroll.Visible) max = 0;
        if (wheelFrames == null && (delta < 0 && current >= max || delta > 0 && current <= 0))
        {
            int previous = page;
            await GoTo(page - Math.Sign(delta));
            if (delta > 0 && page != previous)
                canvas.AutoScrollPosition = new Point(-canvas.AutoScrollPosition.X, canvas.VerticalScroll.Maximum);
            return;
        }
        wheelStart = current;
        int change = (int)Math.Round(delta * 1.15);
        wheelTarget = Math.Max(0, Math.Min(max, (wheelFrames == null ? current : wheelTarget) - change));
        wheelWatch.Restart();
        if (wheelFrames == null)
        {
            picture.Dragging = true;
            wheelFrames = new FrameClock(this, AdvanceWheel);
        }
    }

    private void AdvanceWheel()
    {
        double progress = Math.Min(1, wheelWatch.Elapsed.TotalMilliseconds / 175.0);
        int offset = (int)Math.Round(wheelStart + (wheelTarget - wheelStart) * (1 - Math.Pow(1 - progress, 3)));
        ScrollPageTo(-canvas.AutoScrollPosition.X, offset);
        if (progress >= 1) StopWheel();
    }

    private void StopWheel()
    {
        if (wheelFrames == null) return;
        wheelFrames.Dispose();
        wheelFrames = null;
        if (panningControl == null) picture.Dragging = false;
        if (!closingReader && document != null) warmDelay.Start();
    }

    private void ZoomAtWheel(int delta, Point anchor)
    {
        BeginZoom(Math.Pow(1.16, delta / 120.0), anchor);
    }

    private void BeginZoom(double factor, Point anchor)
    {
        if (document == null || busy || picture.Image == null || activeStroke != null || panningControl != null) return;
        StopWheel();
        if (fitWholePage)
        {
            zoom = (double)picture.Width / Math.Max(1, canvas.ClientSize.Width - 28 - SystemInformation.VerticalScrollBarWidth);
            fitWholePage = false;
        }
        double previousGoal = zoomFrames == null ? zoom : zoomGoal;
        double next = Math.Max(.35, Math.Min(4, previousGoal * factor));
        if (Math.Abs(previousGoal - next) < .001) return;
        zoomStart = zoom;
        zoomGoal = next;
        zoomAnchor = anchor;
        zoomDocumentPoint = PagePoint(new Point(anchor.X - picture.Left, anchor.Y - picture.Top));
        zoomAnimation.Restart();
        if (zoomFrames != null) return;
        picture.SetZooming(true);
        zoomFrames = new FrameClock(this, AnimateZoom, 15);
    }

    private void AnimateZoom()
    {
        double remaining = 1 - Math.Min(1, zoomAnimation.Elapsed.TotalMilliseconds / 135.0);
        zoom = zoomGoal + (zoomStart - zoomGoal) * remaining * remaining * remaining;
        LayoutPage(false);
        Point offset = canvas.AutoScrollPosition;
        ScrollPageTo((int)Math.Round(picture.Left - offset.X + picture.Width * zoomDocumentPoint.X - zoomAnchor.X),
            (int)Math.Round(picture.Top - offset.Y + picture.Height * zoomDocumentPoint.Y - zoomAnchor.Y));
        if (remaining <= 0) StopZoom();
    }

    private void StopZoom()
    {
        if (zoomFrames == null) return;
        zoomFrames.Dispose();
        zoomFrames = null;
        picture.SetZooming(false);
        if (!closingReader && document != null) warmDelay.Start();
    }

    private void DisposeReadingMotion()
    {
        closingReader = true;
        StopZoom();
        if (panningControl != null) FinishPan();
        StopWheel();
        warmDelay.Dispose();
        if (wheelFilter != null) Application.RemoveMessageFilter(wheelFilter);
        if (readingModes != null) readingModes.Dispose();
    }

    private void WarmNextPage()
    {
        DocumentTab tab = activeTab;
        if (closingReader || busy || warmup != null || tab == null || pageOriginal == null ||
            panningControl != null || wheelFrames != null || zoomFrames != null || activeStroke != null) return;
        int edge = rasterEdge;
        long estimatedCost = shownPreview ? (long)(4 * Math.Min(edge > 6400 ? 38000000 : 26000000, edge * (double)edge * .75))
            : (long)pageOriginal.Width * pageOriginal.Height * 4;
        int ahead = (int)Math.Min(3, pageCacheBudget / Math.Max(1, estimatedCost));
        var candidates = new List<int>(5);
        if (shownPreview && zoom > 1.15) candidates.Add(page);
        if (ahead > 0) candidates.Add(page + readingDirection);
        if (shownPreview && zoom <= 1.15) candidates.Add(page);
        for (int step = 2; step <= ahead; step++) candidates.Add(page + readingDirection * step);
        if (ahead > 1) candidates.Add(page - readingDirection);
        int next = page + readingDirection;
        int previewEdge = PreviewEdge();
        bool quick = (!shownPreview || zoom <= 1.15) && ahead > 0 && previewEdge < edge && next >= 0 && next < tab.Document.Count &&
            !pageCache.Any(entry => entry.Tab == tab && entry.Index == next) && previewAttempts.Add(next);
        int index = quick ? next : candidates.Where(candidate => candidate >= 0 && candidate < tab.Document.Count &&
            !warmAttempts.Contains(candidate) && !pageCache.Any(entry => entry.Tab == tab && entry.Index == candidate && !entry.Preview))
            .Select(candidate => (int?)candidate).FirstOrDefault() ?? -1;
        if (index < 0) return;
        if (!quick) warmAttempts.Add(index);
        int renderEdge = quick ? previewEdge : edge;
        var source = tab.Document;
        var job = new PageWarmup { Tab = tab, Index = index, RasterEdge = edge };
        warmup = job;
        Size display = picture.ClientSize;
        bool prepareTexture = !nightPage && picture.CanWarmTextures;
        job.Work = Task.Run(() =>
        {
            Bitmap rendered = RenderPage(source, index, renderEdge);
            job.Preview = quick && Math.Max(rendered.Width, rendered.Height) >= renderEdge * .85;
            if (prepareTexture)
            {
                try { job.UploadImage = CreateUploadImage(rendered, display); }
                catch (Exception error)
                {
                    if (!GpuSurface.Recoverable(error) && !(error is ArgumentException)) { rendered.Dispose(); throw; }
                    Debug.WriteLine(error);
                }
            }
            return rendered;
        });
        job.Completion = FinishWarmup(job);
    }

    private async Task FinishWarmup(PageWarmup job)
    {
        Bitmap preview = null;
        try
        {
            preview = await job.Work;
            if (closingReader || IsDisposed || activeTab != job.Tab || rasterEdge != job.RasterEdge) return;
            if (job.Index == page)
            {
                if (!job.Preview && !busy && shownPreview && panningControl == null && wheelFrames == null &&
                    zoomFrames == null && activeStroke == null)
                {
                    if (!nightPage && job.UploadImage != null) picture.WarmTexture(preview, job.UploadImage);
                    ReplacePreview(preview);
                    preview = null;
                }
                else if (shownPreview && !job.Preview) warmAttempts.Remove(job.Index);
            }
            else if (!pageCache.Any(entry => entry.Tab == job.Tab && entry.Index == job.Index && !entry.Preview))
            {
                if (!busy && panningControl == null && wheelFrames == null && zoomFrames == null && activeStroke == null &&
                    !nightPage && Math.Abs(job.Index - page) <= 3)
                    picture.WarmTexture(preview, job.UploadImage);
                CachePage(job.Tab, job.Index, preview, job.Preview);
                preview = null;
            }
        }
        catch (Exception error) { Debug.WriteLine(error); }
        finally
        {
            if (preview != null) preview.Dispose();
            if (job.UploadImage != null) job.UploadImage.Dispose();
            warmup = null;
            if (!closingReader && !IsDisposed && !busy && activeTab != null) warmDelay.Start();
        }
    }

    private static Bitmap CreateUploadImage(Bitmap source, Size destination)
    {
        double scale = Math.Min(1, Math.Max(destination.Width / (double)source.Width, destination.Height / (double)source.Height) * 1.18);
        if (scale >= .93 || Math.Max(source.Width, source.Height) * scale > 5200) return null;
        var image = new Bitmap(Math.Max(1, (int)Math.Ceiling(source.Width * scale)),
            Math.Max(1, (int)Math.Ceiling(source.Height * scale)), PixelFormat.Format32bppPArgb);
        try
        {
            using (var graphics = Graphics.FromImage(image))
            using (var edges = new ImageAttributes())
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                edges.SetWrapMode(WrapMode.TileFlipXY);
                graphics.DrawImage(source, new Rectangle(Point.Empty, image.Size), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, edges);
            }
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    private void RetireDocument(DocumentTab tab)
    {
        var source = tab.Document;
        if (source == null) return;
        tab.Document = null;
        if (warmup != null && warmup.Tab == tab)
            warmup.Work.ContinueWith(task => source.Dispose(), TaskScheduler.Default);
        else source.Dispose();
    }

    private sealed class ViewportWheel : IMessageFilter
    {
        private readonly Reader reader;
        internal ViewportWheel(Reader reader) { this.reader = reader; }
        public bool PreFilterMessage(ref Message message)
        {
            if (message.Msg != 0x020A || reader.document == null || !reader.canvas.Visible) return false;
            long point = message.LParam.ToInt64();
            var screenPoint = new Point(unchecked((short)point), unchecked((short)(point >> 16)));
            Point anchor = reader.canvas.PointToClient(screenPoint);
            if (!reader.canvas.ClientRectangle.Contains(anchor)) return false;
            long wheel = message.WParam.ToInt64();
            int delta = unchecked((short)(wheel >> 16));
            if ((wheel & 0x0008) != 0) reader.ZoomAtWheel(delta, anchor);
            else reader.ProcessWheel(delta);
            return true;
        }
    }

    private sealed class FrameClock : IDisposable
    {
        private readonly Control owner;
        private readonly Action tick;
        private readonly System.Threading.Timer timer;
        private readonly bool precise;
        private int queued, stopped;

        internal FrameClock(Control owner, Action tick, int period = 7)
        {
            this.owner = owner;
            this.tick = tick;
            precise = timeBeginPeriod(1) == 0;
            timer = new System.Threading.Timer(QueueFrame, null, period, period);
        }

        private void QueueFrame(object state)
        {
            if (Volatile.Read(ref stopped) != 0 || Interlocked.Exchange(ref queued, 1) != 0) return;
            try
            {
                owner.BeginInvoke(new Action(() =>
                {
                    try { if (Volatile.Read(ref stopped) == 0) tick(); }
                    finally { Interlocked.Exchange(ref queued, 0); }
                }));
            }
            catch (InvalidOperationException) { Interlocked.Exchange(ref queued, 0); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref stopped, 1) != 0) return;
            timer.Dispose();
            if (precise) timeEndPeriod(1);
        }

        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
    }
}
