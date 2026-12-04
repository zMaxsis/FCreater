using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private readonly List<DocumentTab> tabs = new List<DocumentTab>();
    private const string TabDragFormat = "FerGetDjVuReader.DocumentTab";
    private const int TabRowHeight = 61;
    private readonly RowStyle tabRow = new RowStyle(SizeType.Absolute, TabRowHeight);
    private readonly Panel tabStrip = new RoundedPanel { Dock = DockStyle.Fill,
        Margin = new Padding(4, 2, 4, 4), BackColor = Surface, Padding = new Padding(7, 3, 7, 3) };
    private readonly Panel tabViewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Surface };
    private readonly FlowLayoutPanel tabItems = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = false, Margin = Padding.Empty, BackColor = Surface };
    private readonly ToolTip tabHints = new ToolTip();
    private DocumentTab activeTab;
    private ContextMenuStrip tabMenu;
    private ToolStripMenuItem pinMenuItem, colorMenuItem;
    private DocumentTab menuTab;

    private sealed class DocumentTab
    {
        internal string Path;
        internal IPageDocument Document;
        internal int Page, NavigationMode;
        internal bool Pinned, Dirty, WholePage, NightPage;
        internal Color Color;
        internal double Zoom = 1;
        internal Point Scroll;
        internal Dictionary<int, List<Stroke>> Annotations = new Dictionary<int, List<Stroke>>();
        internal SortedSet<int> Bookmarks = new SortedSet<int>();
        internal Dictionary<int, Stack<Stroke>> Redo = new Dictionary<int, Stack<Stroke>>();
        internal Dictionary<int, string> TextCache = new Dictionary<int, string>();
        internal string Name { get { return System.IO.Path.GetFileName(Path); } }
    }

    private Button tabAddButton;

    private void BuildTabs()
    {
        var add = WorkspaceButton("+", ChooseFile);
        tabAddButton = add;
        add.AutoSize = false;
        add.Size = new Size(31, 28);
        add.Location = new Point(2, 2);
        add.AccessibleName = UiLanguage.Text("Открыть файл в новой вкладке");
        tabHints.SetToolTip(add, UiLanguage.Text("Открыть файл в новой вкладке · Ctrl+O"));
        tabViewport.Controls.Add(tabItems);
        tabStrip.Controls.Add(tabViewport);
        var actions = new Panel { Dock = DockStyle.Right, Width = 39 };
        actions.Controls.Add(add);
        tabStrip.Controls.Add(actions);
        EnableTabDrop(tabViewport, null);
        EnableTabDrop(tabItems, null);
        RefreshTabs();
    }

    private void RefreshTabs()
    {
        UpdateHomeChrome();
        int scroll = -tabViewport.AutoScrollPosition.X;
        var cards = tabItems.Controls.Cast<DocumentTabCard>().ToDictionary(card => (DocumentTab)card.Tag);
        tabItems.SuspendLayout();
        try
        {
            foreach (var card in cards.Where(item => !tabs.Contains(item.Key))) card.Value.Dispose();
            for (int index = 0; index < tabs.Count; index++)
            {
                var tab = tabs[index];
                DocumentTabCard card;
                if (!cards.TryGetValue(tab, out card))
                {
                    card = BuildTab(tab);
                    tabItems.Controls.Add(card);
                }
                if (tabItems.Controls.GetChildIndex(card) != index) tabItems.Controls.SetChildIndex(card, index);
                card.RefreshAppearance(tab == activeTab);
            }
        }
        finally { tabItems.ResumeLayout(true); }
        tabViewport.AutoScrollPosition = new Point(scroll, 0);
        if (activeTab != null)
        {
            Control visible = tabItems.Controls.Cast<Control>().FirstOrDefault(c => c.Tag == activeTab);
            if (visible != null) tabViewport.ScrollControlIntoView(visible);
        }
    }

    private DocumentTabCard BuildTab(DocumentTab tab)
    {
        var card = new DocumentTabCard(tab, tab == activeTab);
        RegisterTabPointer(card, tab);
        tabHints.SetToolTip(card, tab.Path);
        card.CloseHoverChanged += overClose => tabHints.SetToolTip(card, overClose ? UiLanguage.Text("Закрыть вкладку") : tab.Path);
        card.KeyDown += async (sender, e) =>
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                e.SuppressKeyPress = true;
                await ActivateTab(tab);
            }
            else if (e.KeyCode == Keys.Delete && !tab.Pinned)
            {
                e.SuppressKeyPress = true;
                CloseTab(tab);
            }
            else if (e.KeyCode == Keys.Apps || e.KeyCode == Keys.F10 && e.Shift)
            {
                e.SuppressKeyPress = true;
                ShowTabMenu(card, new Point(4, card.Height), tab);
            }
        };
        return card;
    }

    private sealed class DocumentTabCard : Control
    {
        private readonly DocumentTab tab;
        private bool selected, pinned;
        private Color tabColor;
        private bool closeHover;
        internal Action<bool> CloseHoverChanged;

        internal DocumentTabCard(DocumentTab tab, bool selected)
        {
            this.tab = tab;
            this.selected = selected;
            pinned = tab.Pinned;
            tabColor = tab.Color;
            Tag = tab;
            Size = new Size(189, 30);
            Margin = new Padding(2, 2, 4, 0);
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.PageTab;
            TabStop = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.Opaque, true);
            RefreshLanguage();
        }

        internal void RefreshAppearance(bool active)
        {
            if (selected == active && pinned == tab.Pinned && tabColor == tab.Color) return;
            selected = active;
            pinned = tab.Pinned;
            tabColor = tab.Color;
            RefreshLanguage();
            Invalidate();
        }

        internal void RefreshLanguage()
        {
            AccessibleName = tab.Pinned ? UiLanguage.Text("Закреплённая вкладка") + " · " + tab.Name : tab.Name;
        }

        private Rectangle CloseBounds { get { return new Rectangle(Width - 28, (Height - 22) / 2, 22, 22); } }
        internal bool IsClose(Point location) { return !tab.Pinned && CloseBounds.Contains(location); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            SetCloseHover(IsClose(e.Location));
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { SetCloseHover(false); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        private void SetCloseHover(bool value)
        {
            if (closeHover == value) return;
            closeHover = value;
            CloseHoverChanged?.Invoke(value);
            Invalidate(CloseBounds);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            bool marked = !tab.Color.IsEmpty && tab.Color.A != 0;
            Color baseColor = selected ? Accent : Field;
            Color background = marked ? Color.FromArgb((tab.Color.R + baseColor.R * 3) / 4,
                (tab.Color.G + baseColor.G * 3) / 4, (tab.Color.B + baseColor.B * 3) / 4) : baseColor;
            Color edge = marked ? tab.Color : selected || Focused ? Highlight : Color.FromArgb(52, 59, 71);
            using (var shape = RoundedPath(new Rectangle(1, 1, Width - 3, Height - 3), 8))
            using (var fill = new SolidBrush(background))
            using (var border = new Pen(Color.FromArgb(selected || Focused ? 195 : 115, edge)))
            {
                g.FillPath(fill, shape);
                g.DrawPath(border, shape);
            }
            int left = tab.Pinned ? 27 : 10;
            TextRenderer.DrawText(g, tab.Name, Font, new Rectangle(left, 0, Width - left - (tab.Pinned ? 9 : 31), Height),
                selected ? Color.White : Ink, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis |
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (tab.Pinned)
            {
                using (var pen = new Pen(edge, 1.35f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    int mid = Height / 2;
                    g.DrawLines(pen, new[] { new Point(10, mid - 5), new Point(20, mid - 5), new Point(18, mid),
                        new Point(20, mid + 2), new Point(10, mid + 2), new Point(12, mid), new Point(10, mid - 5) });
                    g.DrawLine(pen, 15, mid + 2, 15, mid + 7);
                }
            }
            else
            {
                Rectangle close = CloseBounds;
                if (closeHover)
                    using (var shape = RoundedPath(close, 6))
                    using (var fill = new SolidBrush(Color.FromArgb(44, Ink))) g.FillPath(fill, shape);
                float x = close.Left + close.Width / 2f, y = close.Top + close.Height / 2f;
                using (var pen = new Pen(closeHover ? Color.White : Ink, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, x - 3, y - 3, x + 3, y + 3);
                    g.DrawLine(pen, x + 3, y - 3, x - 3, y + 3);
                }
            }
        }
    }

    private void RegisterTabPointer(DocumentTabCard control, DocumentTab tab)
    {
        Point start = Point.Empty;
        bool down = false, close = false;
        control.MouseDown += (sender, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            control.Focus();
            close = control.IsClose(e.Location);
            start = e.Location;
            down = !close;
        };
        control.MouseMove += (sender, e) =>
        {
            if (!down || e.Button != MouseButtons.Left ||
                (Math.Abs(e.X - start.X) < SystemInformation.DragSize.Width / 2 &&
                 Math.Abs(e.Y - start.Y) < SystemInformation.DragSize.Height / 2)) return;
            down = false;
            var data = new DataObject();
            data.SetData(TabDragFormat, false, tab.Path);
            control.DoDragDrop(data, DragDropEffects.Move);
        };
        control.MouseUp += async (sender, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                bool open = down;
                bool closeTab = close && control.IsClose(e.Location);
                down = close = false;
                if (closeTab) CloseTab(tab);
                else if (open) await ActivateTab(tab);
            }
            if (e.Button == MouseButtons.Right) ShowTabMenu(control, e.Location, tab);
            if (e.Button == MouseButtons.Middle && !tab.Pinned) CloseTab(tab);
        };
        EnableTabDrop(control, tab);
    }

    private void EnableTabDrop(Control control, DocumentTab target)
    {
        control.AllowDrop = true;
        DragEventHandler preview = (sender, e) =>
        {
            var source = TabFromDrag(e.Data);
            e.Effect = source != null && target != source && (target == null || target.Pinned == source.Pinned)
                ? DragDropEffects.Move : DragDropEffects.None;
        };
        control.DragEnter += preview;
        control.DragOver += preview;
        control.DragDrop += (sender, e) =>
        {
            var source = TabFromDrag(e.Data);
            if (source == null || source == target || (target != null && source.Pinned != target.Pinned)) return;
            Control card = target == null ? null : tabItems.Controls.Cast<Control>().FirstOrDefault(c => c.Tag == target);
            bool after = card == null || card.PointToClient(new Point(e.X, e.Y)).X >= card.Width / 2;
            MoveTab(source, target, after);
        };
    }

    private DocumentTab TabFromDrag(IDataObject data)
    {
        string path = data.GetData(TabDragFormat, false) as string;
        return path == null ? null : tabs.Find(tab => tab.Path == path);
    }

    private void MoveTab(DocumentTab source, DocumentTab target, bool after)
    {
        if (!tabs.Remove(source)) return;
        int index = target != null ? tabs.IndexOf(target) + (after ? 1 : 0) :
            source.Pinned ? tabs.Count(tab => tab.Pinned) : tabs.Count;
        tabs.Insert(index, source);
        if (source.Pinned) SaveReadingHistory();
        RefreshTabs();
    }

    private void ShowTabMenu(Control owner, Point position, DocumentTab tab)
    {
        if (tabMenu == null) BuildTabMenu();
        menuTab = tab;
        pinMenuItem.Text = tab.Pinned ? UiLanguage.Text("Открепить вкладку") : UiLanguage.Text("Закрепить вкладку");
        foreach (ToolStripMenuItem item in colorMenuItem.DropDownItems)
            item.Checked = ((Color)item.Tag).ToArgb() == tab.Color.ToArgb();
        tabMenu.Show(owner.PointToScreen(position));
    }

    private void BuildTabMenu()
    {
        tabMenu = new ContextMenuStrip { Renderer = new DarkRenderer(), BackColor = Surface, ForeColor = Color.White, Font = Font };
        pinMenuItem = new ToolStripMenuItem { ForeColor = Color.White };
        pinMenuItem.Click += (sender, e) => QueueTabAction(TogglePin);
        colorMenuItem = new ToolStripMenuItem(UiLanguage.Text("Цвет вкладки")) { ForeColor = Color.White };
        colorMenuItem.DropDown.BackColor = Surface;
        colorMenuItem.DropDown.ForeColor = Color.White;
        colorMenuItem.DropDown.Renderer = tabMenu.Renderer;
        AddTabColor(UiLanguage.Text("Без цвета"), Color.Empty);
        AddTabColor(UiLanguage.Text("Синий"), Color.CornflowerBlue);
        AddTabColor(UiLanguage.Text("Зелёный"), Color.MediumSeaGreen);
        AddTabColor(UiLanguage.Text("Жёлтый"), Color.Gold);
        AddTabColor(UiLanguage.Text("Красный"), Color.LightCoral);
        AddTabColor(UiLanguage.Text("Фиолетовый"), Color.MediumOrchid);
        tabMenu.Items.Add(pinMenuItem);
        tabMenu.Items.Add(colorMenuItem);
        tabMenu.Items.Add(new ToolStripSeparator());
        var close = new ToolStripMenuItem(UiLanguage.Text("Закрыть вкладку")) { ForeColor = Color.White };
        close.Click += (sender, e) => QueueTabAction(CloseTab);
        tabMenu.Items.Add(close);
    }

    private void QueueTabAction(Action<DocumentTab> action)
    {
        DocumentTab tab = menuTab;
        BeginInvoke(new Action(() =>
        {
            if (!IsDisposed && tab != null && tabs.Contains(tab)) action(tab);
        }));
    }

    private void AddTabColor(string title, Color shade)
    {
        var item = new ToolStripMenuItem(title) { Tag = shade, ForeColor = Color.White };
        item.Click += (sender, e) => QueueTabAction(tab =>
        {
            tab.Color = shade;
            if (tab.Pinned) SaveReadingHistory();
            RefreshTabs();
        });
        colorMenuItem.DropDownItems.Add(item);
    }

    private void TogglePin(DocumentTab tab)
    {
        tabs.Remove(tab);
        tab.Pinned = !tab.Pinned;
        tabs.Insert(tabs.Count(item => item.Pinned), tab);
        SaveReadingHistory();
        RefreshTabs();
    }

    private void SnapshotTab()
    {
        if (activeTab == null) return;
        activeTab.Page = page;
        activeTab.Zoom = zoom;
        activeTab.WholePage = fitWholePage;
        activeTab.NightPage = nightPage;
        activeTab.Scroll = new Point(-canvas.AutoScrollPosition.X, -canvas.AutoScrollPosition.Y);
        activeTab.Dirty = notesDirty;
        activeTab.NavigationMode = navigationMode;
    }

    private async Task ActivateTab(DocumentTab tab)
    {
        if (busy || tab == activeTab) return;
        IPageDocument added = null;
        bool firstLoad = tab.Document == null;
        try
        {
            int edge = PreviewEdge();
            var cached = TakeCachedPage(tab, tab.Page);
            Bitmap bitmap = cached?.Bitmap;
            bool preview = cached?.Preview ?? false;
            if (bitmap == null)
            {
                busy = true;
                UpdateControls();
                bitmap = await Task.Run(() =>
                {
                    IPageDocument source = tab.Document;
                    if (source == null) source = added = OpenPageDocument(tab.Path);
                    tab.Page = Math.Max(0, Math.Min(source.Count - 1, tab.Page));
                    return RenderPage(source, tab.Page, edge);
                });
                preview = edge < rasterEdge && Math.Max(bitmap.Width, bitmap.Height) >= edge * .85;
            }
            SnapshotTab();
            if (added != null)
            {
                tab.Document = added;
                added = null;
                ReadingEntry saved = FindRecent(tab.Path);
                if (saved != null) foreach (int index in saved.Bookmarks)
                    if (index >= 0 && index < tab.Document.Count) tab.Bookmarks.Add(index);
            }
            if (!tabs.Contains(tab)) tabs.Add(tab);
            activeTab = tab;
            document = tab.Document;
            documentPath = tab.Path;
            page = tab.Page;
            zoom = tab.Zoom;
            fitWholePage = tab.WholePage;
            nightPage = tab.NightPage;
            notesDirty = tab.Dirty;
            annotations = tab.Annotations;
            bookmarks = tab.Bookmarks;
            redoHistory = tab.Redo;
            textCache = tab.TextCache;
            navigationMode = tab.NavigationMode;
            ShowPage(bitmap, preview);
            canvas.AutoScrollPosition = tab.Scroll;
            if (firstLoad) RestoreSavedNotes();
            RememberPosition(true);
            RefreshTabs();
        }
        catch (Exception error) { ShowError(error); }
        finally
        {
            if (added != null) added.Dispose();
            busy = false;
            UpdateControls();
        }
    }

    private void ShowStart()
    {
        if (busy) return;
        if (document == null && welcome.Visible) return;
        if (panningControl != null) FinishPan();
        StopZoom();
        StopWheel();
        warmDelay.Stop();
        SnapshotTab();
        activeTab = null;
        document = null;
        documentPath = null;
        page = 0;
        notesDirty = false;
        navigationMode = 3;
        canvas.Visible = false;
        Image display = picture.Image;
        picture.Image = null;
        if (display != null && display != pageOriginal) picture.DisposeBitmap((Bitmap)display);
        if (pageOriginal != null) CachePage(shownTab, shownPage, pageOriginal, shownPreview);
        pageOriginal = null;
        shownPreview = false;
        shownTab = null;
        picture.Visible = false;
        canvas.AutoScrollMinSize = Size.Empty;
        canvas.AutoScrollPosition = Point.Empty;
        ShowWorkspaceSurface(true);
        RefreshTabs();
        RefreshNavigation();
        UpdateControls();
    }

    private async void CloseTab(DocumentTab tab)
    {
        if (busy || !tabs.Contains(tab)) return;
        SnapshotTab();
        if (!ConfirmTabNotes(tab)) return;
        int index = tabs.IndexOf(tab);
        bool selected = activeTab == tab;
        if (selected) ShowStart();
        tabs.Remove(tab);
        ClearCachedPages(tab);
        RetireDocument(tab);
        SaveReadingHistory();
        RefreshTabs();
        if (selected && tabs.Count > 0) await ActivateTab(tabs[Math.Min(index, tabs.Count - 1)]);
    }

    private async void CycleTab(int direction)
    {
        if (busy || tabs.Count == 0) return;
        int index = activeTab == null ? (direction > 0 ? 0 : tabs.Count - 1) : (tabs.IndexOf(activeTab) + direction + tabs.Count) % tabs.Count;
        await ActivateTab(tabs[index]);
    }

    private bool ConfirmAllTabs()
    {
        SnapshotTab();
        return tabs.All(ConfirmTabNotes);
    }

    private bool ConfirmTabNotes(DocumentTab tab)
    {
        if (!tab.Dirty) return true;
        DialogResult answer = MessageBox.Show(this, UiLanguage.Text("Сохранить редактируемые пометки для «") + tab.Name + "»?", UiLanguage.Text("Пометки"),
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return answer == DialogResult.No;
        using (var dialog = new SaveFileDialog { Filter = UiLanguage.Text("Пометки FCreater (*.djvunotes)|*.djvunotes"),
            DefaultExt = "djvunotes", FileName = Path.GetFileNameWithoutExtension(tab.Path) + ".djvunotes" })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return false;
            try
            {
                WriteDocumentNotes(dialog.FileName, tab.Path, tab.Document.Count, tab.Annotations);
                tab.Dirty = false;
                if (tab == activeTab) { notesDirty = false; UpdateStatus(); }
                return true;
            }
            catch (Exception error) { ShowError(error); return false; }
        }
    }
}
