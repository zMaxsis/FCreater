using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private Control panningControl;
    private MouseButtons panButton;
    private Point panPointerStart, panOffsetStart;
    private Point? pendingPan;
    private FrameClock panFrames;
    private DocumentTab shownTab;
    private int shownPage;
    private readonly LinkedList<CachedPage> pageCache = new LinkedList<CachedPage>();
    private long cachedBytes;
    private long pageCacheBudget = 4096L * 1024 * 1024;

    private sealed class CachedPage
    {
        internal DocumentTab Tab;
        internal int Index;
        internal Bitmap Bitmap;
        internal bool Preview;
        internal long Cost { get { return (long)Bitmap.Width * Bitmap.Height * 4; } }
    }

    private CachedPage TakeCachedPage(DocumentTab tab, int index)
    {
        for (var node = pageCache.First; node != null; node = node.Next)
        {
            if (node.Value.Tab != tab || node.Value.Index != index) continue;
            CachedPage result = node.Value;
            cachedBytes -= node.Value.Cost;
            pageCache.Remove(node);
            return result;
        }
        return null;
    }

    private void CachePage(DocumentTab tab, int index, Bitmap bitmap, bool preview = false)
    {
        var entry = new CachedPage { Tab = tab, Index = index, Bitmap = bitmap, Preview = preview };
        if (tab == null || entry.Cost > pageCacheBudget) { picture.DisposeBitmap(bitmap); return; }
        var previous = TakeCachedPage(tab, index);
        if (previous != null)
        {
            if (preview && !previous.Preview)
            {
                picture.DisposeBitmap(bitmap);
                entry = previous;
            }
            else picture.DisposeBitmap(previous.Bitmap);
        }
        pageCache.AddFirst(entry);
        cachedBytes += entry.Cost;
        TrimPageCache();
    }

    private void TrimPageCache()
    {
        while (cachedBytes > pageCacheBudget || pageCache.Count > 128)
        {
            CachedPage oldest = pageCache.Last.Value;
            cachedBytes -= oldest.Cost;
            pageCache.RemoveLast();
            picture.DisposeBitmap(oldest.Bitmap);
        }
    }

    private void ClearCachedPages(DocumentTab tab)
    {
        var node = pageCache.First;
        while (node != null)
        {
            var next = node.Next;
            if (tab == null || node.Value.Tab == tab)
            {
                cachedBytes -= node.Value.Cost;
                picture.DisposeBitmap(node.Value.Bitmap);
                pageCache.Remove(node);
            }
            node = next;
        }
    }

    private void BindPagePanning()
    {
        foreach (Control surface in new Control[] { picture, canvas })
        {
            surface.MouseDown += StartPan;
            surface.MouseMove += (sender, e) =>
            {
                if (panningControl == sender)
                    pendingPan = Cursor.Position;
                else UpdatePageCursor();
            };
            surface.MouseUp += (sender, e) =>
            {
                if (panningControl != sender || e.Button != panButton) return;
                pendingPan = Cursor.Position;
                FinishPan();
            };
            surface.MouseCaptureChanged += (sender, e) =>
            {
                if (panningControl == sender && !panningControl.Capture) FinishPan();
            };
        }
    }

    private bool CanPan()
    {
        return document != null && !busy && (canvas.HorizontalScroll.Visible || canvas.VerticalScroll.Visible);
    }

    private void StartPan(object sender, MouseEventArgs e)
    {
        if (!CanPan() || activeStroke != null || panningControl != null) return;
        bool drawingActive = sender == picture && tools[selectedTool].Checked;
        if (e.Button != MouseButtons.Middle && (e.Button != MouseButtons.Left || (drawingActive && !SpacePressed()))) return;
        StopZoom();
        StopWheel();
        panningControl = (Control)sender;
        panButton = e.Button;
        panPointerStart = panningControl.PointToScreen(e.Location);
        panOffsetStart = new Point(-canvas.AutoScrollPosition.X, -canvas.AutoScrollPosition.Y);
        panningControl.Capture = true;
        picture.Dragging = true;
        panFrames = new FrameClock(this, ApplyPendingPan);
        UpdatePageCursor();
    }

    private void ApplyPendingPan()
    {
        if (!pendingPan.HasValue) return;
        Point target = pendingPan.Value;
        pendingPan = null;
        MovePanTo(target);
    }

    private void MovePanTo(Point pointer)
    {
        if (panningControl == null) return;
        ScrollPageTo(panOffsetStart.X + panPointerStart.X - pointer.X, panOffsetStart.Y + panPointerStart.Y - pointer.Y);
    }

    private void ScrollPageTo(int x, int y)
    {
        int left = ClampPageOffset(canvas.HorizontalScroll, x);
        int top = ClampPageOffset(canvas.VerticalScroll, y);
        Point current = canvas.AutoScrollPosition;
        if (current.X == -left && current.Y == -top) return;
        canvas.AutoScrollPosition = new Point(left, top);
        picture.Invalidate();
    }

    private static int ClampPageOffset(ScrollProperties scroll, int value)
    {
        return scroll.Visible ? Math.Max(0, Math.Min(value, scroll.Maximum - scroll.LargeChange + 1)) : 0;
    }

    private void FinishPan()
    {
        Control surface = panningControl;
        ApplyPendingPan();
        panningControl = null;
        if (panFrames != null) { panFrames.Dispose(); panFrames = null; }
        picture.Dragging = false;
        if (surface != null && surface.Capture) surface.Capture = false;
        if (!closingReader && document != null) warmDelay.Start();
        UpdatePageCursor();
    }

    private void UpdatePageCursor()
    {
        if (panningControl != null)
        {
            picture.Cursor = canvas.Cursor = Cursors.SizeAll;
            return;
        }
        bool canPan = CanPan();
        canvas.Cursor = canPan ? Cursors.Hand : Cursors.Default;
        picture.Cursor = document != null && !busy && tools[selectedTool].Checked && !SpacePressed()
            ? Cursors.Cross : canvas.Cursor;
    }

    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    private static bool SpacePressed() { return GetKeyState((int)Keys.Space) < 0; }

    private void PrepareEntrance(string initialPath)
    {
        ToggleMaximize();
        if (initialPath == null) return;
        Shown += async (sender, e) =>
        {
            if (!IsDisposed) await Open(initialPath);
        };
    }
}
