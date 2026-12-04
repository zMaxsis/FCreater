using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

internal sealed partial class Reader
{
    private static readonly Color Field = Color.FromArgb(32, 36, 44);
    private static readonly Color Accent = Color.FromArgb(48, 77, 120);
    private static readonly Color Frame = Color.FromArgb(12, 14, 18);
    private static readonly Color Highlight = Color.FromArgb(155, 194, 255);
    private static readonly string UiTypeface = FindTypeface();
    private const int NavigationWidth = 224;
    private readonly Panel navigation = new RoundedPanel { Dock = DockStyle.Fill, Width = NavigationWidth, BackColor = Surface };
    private readonly Panel assistant = new RoundedPanel { BackColor = Surface, Visible = false };
    private readonly WelcomeBackdrop welcome = new WelcomeBackdrop { Dock = DockStyle.Fill, BackColor = Color.FromArgb(8, 9, 11) };
    private readonly ListBox navigationList = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None, BackColor = Surface, ForeColor = Ink };
    private readonly TextBox chatInput = new TextBox { Dock = DockStyle.Bottom, BackColor = Field, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle };
    private readonly RichTextBox chatLog = new RichTextBox { Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Ink, ReadOnly = true, BorderStyle = BorderStyle.None, DetectUrls = false };
    private readonly Label listTitle = new Label { Dock = DockStyle.Top, Height = 26, ForeColor = Muted, Padding = new Padding(6, 4, 0, 0) };
    private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 26, ForeColor = Muted, BackColor = Surface, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };
    private readonly ToolStripButton bookmark = new ToolStripButton("☆") { ToolTipText = UiLanguage.Text("Закладка · Ctrl+D") };
    private readonly ToolStripDropDownButton menu = new ToolStripDropDownButton(UiLanguage.Text("Меню"));
    private readonly List<ToolStripMenuItem> documentCommands = new List<ToolStripMenuItem>();
    private readonly List<ReadingEntry> recent = new List<ReadingEntry>();
    private SortedSet<int> bookmarks = new SortedSet<int>();
    private Dictionary<int, Stack<Stroke>> redoHistory = new Dictionary<int, Stack<Stroke>>();
    private Dictionary<int, string> textCache = new Dictionary<int, string>();
    private readonly string historyFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FerGetDjVuReader", "reading.xml");
    private Bitmap pageOriginal;
    private bool fitWholePage, nightPage, notesDirty, fullScreen, wasMaximized;
    private bool showNavigation = true, showDrawing = true, showAssistant;
    private bool listingAllPages;
    private int navigationMode;
    private readonly System.Windows.Forms.Timer historyTimer = new System.Windows.Forms.Timer { Interval = 550 };
    private ToolStripMenuItem copyTextCommand;
    private TableLayoutPanel workspaceLayout;

    private static string FindTypeface()
    {
        using (var candidate = new Font("Segoe UI Variable Text", 10))
            return candidate.Name.StartsWith("Segoe UI Variable", StringComparison.OrdinalIgnoreCase) ? candidate.Name : "Segoe UI";
    }

    internal static GraphicsPath RoundedPath(Rectangle area, int radius)
    {
        var path = new GraphicsPath();
        int size = Math.Min(radius * 2, Math.Min(area.Width, area.Height));
        if (size <= 1) { path.AddRectangle(area); return path; }
        path.AddArc(area.Left, area.Top, size, size, 180, 90);
        path.AddArc(area.Right - size, area.Top, size, size, 270, 90);
        path.AddArc(area.Right - size, area.Bottom - size, size, size, 0, 90);
        path.AddArc(area.Left, area.Bottom - size, size, size, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class RoundedPanel : Panel
    {
        internal RoundedPanel() { DoubleBuffered = true; ResizeRedraw = true; }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            PaintRoundedSurface(e.Graphics, ClientRectangle, Parent == null ? Frame : Parent.BackColor, BackColor, 13);
        }
    }

    private sealed class RoundedButton : Button
    {
        private bool hover, pressed;

        internal RoundedButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color fill = pressColor();
            PaintRoundedSurface(e.Graphics, ClientRectangle, Parent == null ? Surface : Parent.BackColor, fill, 8);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                (TextAlign == ContentAlignment.MiddleLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
            if (AutoEllipsis) flags |= TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(e.Graphics, Text, Font, Rectangle.Inflate(ClientRectangle, -5, 0), Enabled ? ForeColor : Muted, flags);
            if (Focused && ShowFocusCues)
            {
                using (var path = RoundedPath(Rectangle.Inflate(ClientRectangle, -2, -2), 7))
                using (var pen = new Pen(Highlight)) e.Graphics.DrawPath(pen, path);
            }
        }

        private Color pressColor()
        {
            if (!Enabled) return BackColor;
            if (pressed) return Color.FromArgb(56, 83, 125);
            return hover ? Accent : BackColor;
        }
    }

    private static void PaintRoundedSurface(Graphics graphics, Rectangle bounds, Color behind, Color front, int radius)
    {
        using (var background = new SolidBrush(behind.A == 255 ? behind : Surface))
            graphics.FillRectangle(background, bounds);
        if (bounds.Width < 2 || bounds.Height < 2) return;
        var saved = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        bounds.Width -= 1;
        bounds.Height -= 1;
        using (var path = RoundedPath(bounds, Math.Max(1, (int)Math.Round(radius * graphics.DpiX / 96f))))
        using (var brush = new SolidBrush(front)) graphics.FillPath(brush, path);
        graphics.Restore(saved);
    }

    private sealed class ReadingEntry
    {
        internal string Path;
        internal int Page;
        internal int[] Bookmarks = new int[0];
        public override string ToString() { return System.IO.Path.GetFileName(Path); }
    }

    private sealed class PageHit
    {
        internal int Page;
        public override string ToString() { return UiLanguage.Text("Страница ") + (Page + 1); }
    }

    private static Button WorkspaceButton(string text, Action action)
    {
        var button = new RoundedButton { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Field,
            ForeColor = Ink, Height = 29, Margin = new Padding(3), Padding = new Padding(4, 0, 4, 0), UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Accent;
        button.Click += (sender, e) => action();
        return button;
    }

    private void BuildWorkspace()
    {
        Font = UiFont(10);
        bar.Font = drawing.Font = Font;
        drawing.Padding = new Padding(12, 9, 12, 9);
        foreach (ToolStripItem item in drawing.Items)
            if (item is ToolStripButton || item is ToolStripComboBox) item.Margin = new Padding(2, 4, 2, 4);
        BuildWindowHeader();
        MinimumSize = new Size(800, 480);
        ClientSize = new Size(1140, 760);
        LoadReadingHistory();
        historyTimer.Tick += (sender, e) => SaveReadingHistory();
        BuildNavigation();
        BuildAssistant();
        BuildWelcome();
        canvas.Controls.Remove(hint);
        var area = new RoundedPanel { Dock = DockStyle.Fill, BackColor = canvas.BackColor, Margin = new Padding(4), Padding = new Padding(5) };
        Controls.Remove(canvas);
        Controls.Remove(bar);
        Controls.Remove(drawing);
        canvas.Visible = false;
        area.Controls.Add(canvas);
        area.Controls.Add(welcome);
        AttachAssistantDrawer(area);
        workspaceLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2,
            Margin = Padding.Empty, BackColor = Frame };
        workspaceLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, NavigationWidth));
        workspaceLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        workspaceLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        workspaceLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        navigation.Margin = new Padding(4);
        workspaceLayout.Controls.Add(navigation, 0, 0);
        workspaceLayout.Controls.Add(area, 1, 0);
        var statusCard = new RoundedPanel { Dock = DockStyle.Top, Height = 27, Margin = new Padding(4, 2, 4, 4),
            BackColor = Surface, Padding = new Padding(5, 0, 5, 1) };
        status.Dock = DockStyle.Fill;
        statusCard.Controls.Add(status);
        BuildReadingMode(statusCard);
        workspaceLayout.Controls.Add(statusCard, 0, 1);
        workspaceLayout.SetColumnSpan(statusCard, 2);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
            Padding = new Padding(7, 5, 7, 5), BackColor = Frame };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(tabRow);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bar.Dock = drawing.Dock = DockStyle.Fill;
        bar.Margin = drawing.Margin = new Padding(4, 2, 4, 4);
        windowHeader.Margin = new Padding(4, 2, 4, 4);
        windowHeader.MinimumSize = new Size(0, 42);
        layout.Controls.Add(windowHeader, 0, 0);
        layout.Controls.Add(bar, 0, 1);
        layout.Controls.Add(tabStrip, 0, 2);
        layout.Controls.Add(drawing, 0, 3);
        layout.Controls.Add(workspaceLayout, 0, 4);
        Controls.Add(layout);
        BuildTabs();
        bar.Items.Insert(0, new ToolStripButton("☰", null, (s, e) => ToggleNavigation()) { ToolTipText = UiLanguage.Text("Боковая панель · Ctrl+B") });
        bar.Items.Add(bookmark);
        bookmark.Click += (sender, e) => ToggleBookmark();
        bar.Items.Add(menu);
        bar.Items.Add(new ToolStripButton(UiLanguage.Text("Помощник"), null, (s, e) => ToggleAssistant()));
        AddCommand(UiLanguage.Text("Открыть файл…"), ChooseFile);
        AddCommand(UiLanguage.Text("Объединить PDF…"), MergePdf);
        AddCommand(UiLanguage.Text("Разделить PDF…"), SplitPdf);
        AddCommand(UiLanguage.Text("Конвертация…"), ConvertFromHome);
        AddCommand(UiLanguage.Text("Все закладки…"), () => ShowReadingPicker(true));
        AddCommand(UiLanguage.Text("Сохранить · Ctrl+S"), SaveCurrentDocument, true);
        AddCommand(UiLanguage.Text("Сохранить как… · Ctrl+Shift+S"), SaveDocumentAs, true);
        BuildSaveButtons();
        AddCommand(UiLanguage.Text("Показать всю страницу"), () => { StopZoom(); fitWholePage = true; LayoutPage(true); }, true);
        AddCommand(UiLanguage.Text("Ночной режим страницы"), ToggleNightPage, true);
        AddCommand(UiLanguage.Text("Полноэкранный режим · F11"), ToggleFullScreen);
        AddCommand(UiLanguage.Text("Панель рисования"), ToggleDrawing);
        BuildGraphicsMenu();
        AddCommand(UiLanguage.Text("Настройки…"), ShowPerformanceSettings);
        BuildLanguageCommand();
        menu.DropDownItems.Add(new ToolStripSeparator());
        copyTextCommand = AddCommand(UiLanguage.Text("Копировать текст страницы"), CopyPageText, true);
        AddCommand(UiLanguage.Text("Сохранить PNG…"), SavePage, true);
        AddCommand(UiLanguage.Text("Сохранить пометки…"), () => SaveNotes(), true);
        AddCommand(UiLanguage.Text("Открыть пометки…"), LoadNotes, true);
        AddCommand(UiLanguage.Text("Повторить действие · Ctrl+Y"), RedoStroke, true);
        AddCommand(UiLanguage.Text("Очистить пометки страницы"), ClearPageNotes, true);
        AddCommand(UiLanguage.Text("Помощник · F1"), ToggleAssistant);
        RefreshNavigation();
        UpdateStatus();
    }

    private ToolStripMenuItem AddCommand(string title, Action run, bool needsDocument = false)
    {
        var item = new ToolStripMenuItem(title) { BackColor = Surface, ForeColor = Ink };
        item.Click += (sender, e) => run();
        menu.DropDownItems.Add(item);
        if (needsDocument) documentCommands.Add(item);
        return item;
    }

    private void BuildNavigation()
    {
        navigation.Padding = new Padding(8, 6, 8, 6);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 71, WrapContents = true };
        actions.Controls.Add(WorkspaceButton(UiLanguage.Text("Страницы"), () => SetNavigationMode(0)));
        actions.Controls.Add(WorkspaceButton(UiLanguage.Text("Закладки"), () => SetNavigationMode(1)));
        actions.Controls.Add(WorkspaceButton(UiLanguage.Text("Недавние файлы"), () => SetNavigationMode(3)));
        navigationList.DrawMode = DrawMode.OwnerDrawFixed;
        navigationList.ItemHeight = 28;
        navigationList.DrawItem += DrawNavigationItem;
        navigationList.DoubleClick += async (sender, e) => await OpenSelection();
        navigationList.KeyDown += async (sender, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await OpenSelection(); }
        };
        navigation.Controls.Add(navigationList);
        navigation.Controls.Add(listTitle);
        navigation.Controls.Add(actions);
    }

    private void DrawNavigationItem(object sender, DrawItemEventArgs e)
    {
        using (var background = new SolidBrush(navigationList.BackColor))
            e.Graphics.FillRectangle(background, e.Bounds);
        if (e.Index < 0 || e.Index >= navigationList.Items.Count) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        var item = navigationList.Items[e.Index];
        string title = item.ToString();
        var entry = item as PageHit;
        bool starred = entry != null && bookmarks.Contains(entry.Page);
        if (entry != null) title = (starred ? "★  " : "     ") + title;
        Rectangle box = Rectangle.Inflate(e.Bounds, -2, -2);
        if (selected)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = RoundedPath(box, 7))
            using (var fill = new SolidBrush(Accent)) e.Graphics.FillPath(fill, shape);
        }
        box.Inflate(-7, 0);
        TextRenderer.DrawText(e.Graphics, title, navigationList.Font, box,
            selected || starred ? Highlight : Ink,
            TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    private void SetNavigationMode(int mode)
    {
        navigationMode = mode;
        RefreshNavigation();
    }

    private void RefreshNavigation()
    {
        UpdateNavigationLanguage();
        navigationList.BeginUpdate();
        try
        {
            bool pages = document != null && navigationMode == 0;
            var items = navigationList.Items;
            if (!pages || !listingAllPages) items.Clear();
            listingAllPages = pages;
            if (pages)
            {
                while (items.Count > document.Count) items.RemoveAt(items.Count - 1);
                if (items.Count < document.Count)
                    items.AddRange(Enumerable.Range(items.Count, document.Count - items.Count)
                        .Select(index => new PageHit { Page = index }).ToArray());
                navigationList.SelectedIndex = page;
            }
            else if (document == null || navigationMode == 3) items.AddRange(recent.ToArray());
            else items.AddRange(bookmarks.Select(index => new PageHit { Page = index }).ToArray());
        }
        finally { navigationList.EndUpdate(); }
    }

    private void UpdateNavigationLanguage()
    {
        listTitle.Text = document == null || navigationMode == 3 ? UiLanguage.Text("Недавние файлы") :
            navigationMode == 1 ? UiLanguage.Text("Закладки · ") + bookmarks.Count : UiLanguage.Text("Страницы · ") + document.Count;
        navigationList.Invalidate();
    }

    private async Task OpenSelection()
    {
        var result = navigationList.SelectedItem as PageHit;
        if (result != null) { await GoTo(result.Page); return; }
        var entry = navigationList.SelectedItem as ReadingEntry;
        if (entry != null) await Open(entry.Path);
    }

    private void ToggleBookmark()
    {
        if (document == null || busy) return;
        if (!bookmarks.Add(page)) bookmarks.Remove(page);
        RememberPosition(true);
        SaveReadingHistory();
        UpdateWorkspace();
    }

    private ReadingEntry FindRecent(string path)
    {
        return recent.Find(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
    }

    private void RememberPosition(bool refresh = false)
    {
        var item = FindRecent(documentPath);
        if (item != null) recent.Remove(item);
        recent.Insert(0, new ReadingEntry { Path = documentPath, Page = page, Bookmarks = bookmarks.ToArray() });
        if (recent.Count > 14) recent.RemoveAt(recent.Count - 1);
        ScheduleReadingHistorySave();
        if (refresh) RefreshNavigation();
    }

    private void ScheduleReadingHistorySave()
    {
        historyTimer.Stop();
        historyTimer.Start();
    }

    private void SaveReadingHistory()
    {
        historyTimer.Stop();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(historyFile));
            var xml = new XElement("reading", new XAttribute("pageWheel", pageWheel),
                new XAttribute("language", UiLanguage.English ? "en" : "ru"),
                new XAttribute("pickerDirectory", lastPickerDirectory ?? ""),
                new XAttribute("backdropStyle", backdropStyle), new XAttribute("backdropIntensity", backdropIntensity),
                new XAttribute("backdropParallax", backdropParallax), new XAttribute("animateMascot", animateMascot),
                new XAttribute("pauseBackdrop", pauseBackdrop),
                new XAttribute("graphicsQuality", picture.Quality), new XAttribute("graphicsBackend", picture.Backend),
                new XAttribute("performanceRamMb", pageCacheBudget / 1048576),
                new XAttribute("performanceGpuMb", SmoothPageBox.TextureBudget / 1048576),
                new XAttribute("performanceDiskMb", diskLimitMb), new XAttribute("performanceEdge", rasterEdge),
                recent.Select(entry => new XElement("file",
                new XAttribute("path", entry.Path), new XAttribute("page", entry.Page),
                entry.Bookmarks.Select(index => new XElement("bookmark", index)))),
                tabs.Where(tab => tab.Pinned).Select(tab => new XElement("pinned", new XAttribute("path", tab.Path),
                    new XAttribute("color", tab.Color.ToArgb()))));
            WriteXml(xml, historyFile);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void LoadReadingHistory()
    {
        try
        {
            if (!File.Exists(historyFile)) return;
            XElement data = ReadXml(historyFile, 1000000);
            pageWheel = (bool?)data.Attribute("pageWheel") ?? false;
            UiLanguage.English = (string)data.Attribute("language") == "en";
            lastPickerDirectory = (string)data.Attribute("pickerDirectory");
            BackdropStyle savedStyle;
            if (Enum.TryParse((string)data.Attribute("backdropStyle"), out savedStyle) && Enum.IsDefined(typeof(BackdropStyle), savedStyle))
                backdropStyle = savedStyle;
            backdropIntensity = Math.Max(0, Math.Min(100, (int?)data.Attribute("backdropIntensity") ?? 65));
            backdropParallax = (bool?)data.Attribute("backdropParallax") ?? true;
            animateMascot = (bool?)data.Attribute("animateMascot") ?? true;
            RefreshAssistantMotion();
            pauseBackdrop = (bool?)data.Attribute("pauseBackdrop") ?? true;
            GraphicsQuality quality;
            if (Enum.TryParse((string)data.Attribute("graphicsQuality"), out quality) && Enum.IsDefined(typeof(GraphicsQuality), quality))
                picture.Quality = quality == GraphicsQuality.Windows || quality == GraphicsQuality.Detail ? GraphicsQuality.Adaptive : quality;
            GraphicsBackend backend;
            if (Enum.TryParse((string)data.Attribute("graphicsBackend"), out backend) && Enum.IsDefined(typeof(GraphicsBackend), backend))
                picture.Backend = backend;
            else if (quality == GraphicsQuality.Windows || quality == GraphicsQuality.Detail)
                picture.Backend = quality == GraphicsQuality.Windows ? GraphicsBackend.Windows : GraphicsBackend.Skia;
            long cacheMb = (long?)data.Attribute("performanceRamMb") ?? 4096;
            if (cacheMb >= 96 && cacheMb <= 4096) pageCacheBudget = cacheMb * 1048576;
            long gpuMb = (long?)data.Attribute("performanceGpuMb") ?? 1024;
            if (gpuMb >= 128 && gpuMb <= 4096) SmoothPageBox.TextureBudget = gpuMb * 1048576;
            int diskMb = (int?)data.Attribute("performanceDiskMb") ?? 8192;
            if (diskMb >= 0 && diskMb <= 32768) diskLimitMb = diskMb;
            int edge = (int?)data.Attribute("performanceEdge") ?? 6400;
            if (new[] { 1920, 2560, 3840, 4800, 6400, 7680 }.Contains(edge)) rasterEdge = edge;
            foreach (XElement file in data.Elements("file").Take(14))
                recent.Add(new ReadingEntry { Path = (string)file.Attribute("path"), Page = (int)file.Attribute("page"),
                    Bookmarks = file.Elements("bookmark").Select(x => (int)x).ToArray() });
            foreach (XElement item in data.Elements("pinned").Take(40))
            {
                string path = (string)item.Attribute("path");
                if (string.IsNullOrWhiteSpace(path) || tabs.Exists(tab => string.Equals(tab.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
                ReadingEntry saved = FindRecent(path);
                tabs.Add(new DocumentTab { Path = path, Pinned = true, Page = saved == null ? 0 : saved.Page,
                    Color = Color.FromArgb((int?)item.Attribute("color") ?? 0) });
            }
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is XmlException || error is UnauthorizedAccessException ||
                error is FormatException || error is OverflowException || error is ArgumentException)) throw;
            recent.Clear();
        }
    }

    private string PageText(int index, CancellationToken token)
    {
        string words;
        if (!textCache.TryGetValue(index, out words))
        {
            lock (document) words = document.ReadPageText(index, token);
            if (textCache.Count < 256) textCache[index] = words;
        }
        return words;
    }

    private async void CopyPageText()
    {
        if (document == null || !document.CanReadText || busy) return;
        busy = true;
        UpdateControls();
        try
        {
            string words = await Task.Run(() => PageText(page, CancellationToken.None));
            if (string.IsNullOrWhiteSpace(words))
                MessageBox.Show(this, UiLanguage.Text("На этой странице нет текстового слоя."), UiLanguage.Text("Текст страницы"));
            else Clipboard.SetText(words);
        }
        catch (Exception error) { ShowError(error); }
        finally { busy = false; UpdateControls(); }
    }

    private void UpdateWorkspace()
    {
        UpdateHomeChrome();
        bool ready = document != null && !busy;
        bookmark.Enabled = ready;
        bookmark.Text = bookmarks.Contains(page) ? "★" : "☆";
        foreach (var item in documentCommands) item.Enabled = ready;
        bool textAvailable = document != null && document.CanReadText;
        copyTextCommand.Enabled = ready && textAvailable;
        saveCurrentButton.Enabled = saveAsButton.Enabled = ready;
        navigationList.Enabled = !busy;
        if (ready && navigationMode == 0 && navigationList.Items.Count == document.Count)
            navigationList.SelectedIndex = page;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (documentSaveStatus != null) { status.Text = documentSaveStatus + "    ·    " + BuildLabel; return; }
        status.Text = (document == null ? UiLanguage.Text("Файл не открыт   ·   Ctrl+O открыть   ·   F1 помощник") :
            UiLanguage.Text("Страница ") + (page + 1) + UiLanguage.Text(" из ") + document.Count + "    ·    " +
            (fitWholePage ? UiLanguage.Text("Вся страница") : Math.Round(zoom * 100) + UiLanguage.Text("% от ширины")) +
            (notesDirty ? UiLanguage.Text("    ·    Есть несохранённые пометки") : "")) + "    ·    " + BuildLabel;
    }

    private void ToggleNavigation()
    {
        showNavigation = !showNavigation;
        UpdateDockVisibility();
    }

    private void UpdateDockVisibility()
    {
        bool navigatorVisible = !fullScreen && document != null && showNavigation;
        int left = navigatorVisible ? NavigationWidth : 0;
        if (workspaceLayout.ColumnStyles[0].Width == left && navigation.Visible == navigatorVisible) return;
        workspaceLayout.SuspendLayout();
        try
        {
            if (!navigatorVisible) navigation.Hide();
            workspaceLayout.ColumnStyles[0].Width = left;
            if (navigatorVisible) navigation.Show();
        }
        finally { workspaceLayout.ResumeLayout(true); }
        QueueWorkspaceRedraw();
    }

    private void ToggleDrawing()
    {
        showDrawing = !showDrawing;
        UpdateHomeChrome();
    }

    private void ToggleFullScreen()
    {
        Control layout = workspaceLayout.Parent;
        layout.SuspendLayout();
        workspaceLayout.SuspendLayout();
        try
        {
            fullScreen = !fullScreen;
            if (fullScreen)
            {
                SetAssistantDrawer(false);
                wasMaximized = WindowState == FormWindowState.Maximized;
                Rectangle screen = Screen.FromHandle(Handle).Bounds;
                restoredWindow = wasMaximized ? RestoreBounds : Bounds;
                UpdateDockVisibility();
                WindowState = FormWindowState.Normal;
                Bounds = screen;
            }
            else
            {
                Bounds = restoredWindow;
                if (wasMaximized) ToggleMaximize();
            }
            windowHeader.Visible = !fullScreen;
            UpdateHomeChrome();
        }
        finally
        {
            workspaceLayout.ResumeLayout(true);
            layout.ResumeLayout(true);
        }
        QueueWorkspaceRedraw();
        if (!fullScreen) SetAssistantDrawer(false);
    }

    private Image GetReadingImage(Bitmap source)
    {
        if (!nightPage) return source;
        var result = new Bitmap(source.Width, source.Height);
        using (var attributes = new ImageAttributes())
        using (var graphics = Graphics.FromImage(result))
        {
            attributes.SetColorMatrix(new ColorMatrix(new[] {
                new[] { -.86f, 0, 0, 0, 0 }, new[] { 0, -.86f, 0, 0, 0 },
                new[] { 0, 0, -.86f, 0, 0 }, new[] { 0f, 0, 0, 1, 0 }, new[] { .91f, .92f, .95f, 0, 1 } }));
            graphics.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
        }
        return result;
    }

    private void ToggleNightPage()
    {
        if (pageOriginal == null || busy) return;
        nightPage = !nightPage;
        Image old = picture.Image;
        picture.Image = GetReadingImage(pageOriginal);
        if (old != pageOriginal) picture.DisposeBitmap((Bitmap)old);
    }

    private bool HandleWorkspaceShortcut(Keys keys)
    {
        switch (keys)
        {
            case Keys.F1: ToggleAssistant(); return true;
            case Keys.F11: ToggleFullScreen(); return true;
            case Keys.Escape:
                if (fullScreen) { ToggleFullScreen(); return true; }
                if (showAssistant) { ToggleAssistant(); return true; }
                return false;
            case Keys.Control | Keys.B: ToggleNavigation(); return true;
            case Keys.Control | Keys.D: ToggleBookmark(); return true;
            case Keys.Control | Keys.Y: RedoStroke(); return true;
            case Keys.Control | Keys.W: if (activeTab != null) CloseTab(activeTab); return true;
            case Keys.Control | Keys.Tab: CycleTab(1); return true;
            case Keys.Control | Keys.Shift | Keys.Tab: CycleTab(-1); return true;
            case Keys.Control | Keys.Shift | Keys.S: SaveDocumentAs(); return true;
            default: return false;
        }
    }

    private void MarkNotesChanged()
    {
        notesDirty = true;
        redoHistory.Remove(page);
        UpdateStatus();
    }

    private void RedoStroke()
    {
        Stack<Stroke> history;
        if (busy || activeStroke != null || !redoHistory.TryGetValue(page, out history) || history.Count == 0) return;
        annotations[page].Add(history.Pop());
        notesDirty = true;
        picture.RefreshOverlay();
        UpdateControls();
    }

    private void ClearPageNotes()
    {
        if (!annotations.ContainsKey(page) || annotations[page].Count == 0) return;
        if (MessageBox.Show(this, UiLanguage.Text("Очистить все пометки на этой странице?"), UiLanguage.Text("Пометки"), MessageBoxButtons.YesNo,
            MessageBoxIcon.Question) != DialogResult.Yes) return;
        annotations.Remove(page);
        MarkNotesChanged();
        picture.RefreshOverlay();
        UpdateControls();
    }

    private bool ConfirmNotes()
    {
        if (!notesDirty) return true;
        DialogResult answer = MessageBox.Show(this, UiLanguage.Text("Сохранить редактируемые пометки?"), UiLanguage.Text("Пометки"),
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return answer == DialogResult.No || (answer == DialogResult.Yes && SaveNotes());
    }

    private bool SaveNotes()
    {
        if (document == null || busy) return false;
        using (var dialog = new SaveFileDialog { Filter = UiLanguage.Text("Пометки FCreater (*.djvunotes)|*.djvunotes"),
            DefaultExt = "djvunotes", FileName = Path.GetFileNameWithoutExtension(documentPath) + ".djvunotes" })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return false;
            try { WriteNotes(dialog.FileName); return true; }
            catch (Exception error) { ShowError(error); return false; }
        }
    }

    private void WriteNotes(string path)
    {
        WriteDocumentNotes(path, documentPath, document.Count, annotations);
        notesDirty = false;
        UpdateStatus();
    }

    private static void WriteDocumentNotes(string path, string sourcePath, int pageCount, Dictionary<int, List<Stroke>> marks)
    {
        var root = new XElement("notes", new XAttribute("version", 1), new XAttribute("pages", pageCount),
            new XAttribute("length", new FileInfo(sourcePath).Length),
            marks.Where(pair => pair.Value.Count > 0).Select(pair =>
                new XElement("page", new XAttribute("index", pair.Key), pair.Value.Select(stroke =>
                    new XElement("stroke", new XAttribute("tool", stroke.Tool), new XAttribute("color", stroke.Color.ToArgb()),
                        new XAttribute("width", stroke.Width), stroke.Text == null ? null : new XElement("text", stroke.Text),
                        stroke.Points.Select(point => new XElement("p", new XAttribute("x", point.X), new XAttribute("y", point.Y))))))));
        WriteXml(root, path);
    }

    private void LoadNotes()
    {
        if (document == null || busy || !ConfirmNotes()) return;
        string[] paths = PickDocuments(UiLanguage.Text("Открыть пометки…"), false, new[] { ".djvunotes" });
        if (paths == null) return;
        try { ReadNotes(paths[0]); }
        catch (Exception error) { ShowError(error); }
    }

    private void ReadNotes(string path)
    {
        XElement root = ReadXml(path, 24000000);
        if (root.Name != "notes" || (int?)root.Attribute("version") != 1 || (int?)root.Attribute("pages") != document.Count ||
            (long?)root.Attribute("length") != new FileInfo(documentPath).Length)
            throw new InvalidDataException(UiLanguage.Text("Пометки сделаны для другого документа."));
        var loaded = new Dictionary<int, List<Stroke>>();
        foreach (var node in root.Elements("page"))
        {
            int index = (int)node.Attribute("index");
            if (index < 0 || index >= document.Count || loaded.ContainsKey(index)) throw new InvalidDataException(UiLanguage.Text("Неверный номер страницы."));
            var strokes = new List<Stroke>();
            foreach (XElement element in node.Elements("stroke"))
            {
                Mark tool;
                float width = (float)element.Attribute("width");
                if (!Enum.TryParse((string)element.Attribute("tool"), out tool) || !Enum.IsDefined(typeof(Mark), tool) ||
                    tool == Mark.Sample || !(width > 0 && width <= 24)) throw new InvalidDataException(UiLanguage.Text("Неизвестный тип пометки."));
                var stroke = new Stroke { Tool = tool, Width = width, Color = Color.FromArgb((int)element.Attribute("color")), Text = (string)element.Element("text") };
                foreach (XElement point in element.Elements("p"))
                {
                    float x = (float)point.Attribute("x"), y = (float)point.Attribute("y");
                    if (!(x >= 0 && x <= 1 && y >= 0 && y <= 1)) throw new InvalidDataException(UiLanguage.Text("Неверные координаты пометки."));
                    stroke.Points.Add(new PointF(x, y));
                }
                if (stroke.Points.Count == 0 || (tool == Mark.Text && string.IsNullOrWhiteSpace(stroke.Text)))
                    throw new InvalidDataException(UiLanguage.Text("Неполная пометка."));
                strokes.Add(stroke);
            }
            loaded.Add(index, strokes);
        }
        annotations.Clear();
        foreach (var entry in loaded) annotations.Add(entry.Key, entry.Value);
        redoHistory.Clear();
        notesDirty = false;
        picture.RefreshOverlay();
        UpdateControls();
    }

    private static XElement ReadXml(string path, long limit)
    {
        using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = limit }))
            return XElement.Load(reader);
    }

    private static void WriteXml(XElement content, string path)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            content.Save(temp);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private Label assistantTitle;
    private readonly List<AssistantMessage> assistantMessages = new List<AssistantMessage>();

    private void BuildAssistant()
    {
        assistant.Padding = new Padding(12, 9, 12, 10);
        assistantTitle = new Label { Dock = DockStyle.Fill, Text = UiLanguage.Text("Помощник FCreater"),
            ForeColor = Highlight, Font = UiFont(12, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Surface };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in new[] { 31, 63, 38 })
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty, BackColor = Surface };
        for (int i = 0; i < 2; i++) actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var notes = WorkspaceButton(UiLanguage.Text("Пометки"), () => AskAssistant(UiLanguage.Text("Как сохранять пометки?")));
        var shortcuts = WorkspaceButton(UiLanguage.Text("Клавиши"), () => AskAssistant(UiLanguage.Text("Какие горячие клавиши?")));
        var send = WorkspaceButton(UiLanguage.Text("Спросить"), SubmitChat);
        foreach (var button in new[] { notes, shortcuts, send }) { button.Dock = DockStyle.Fill; button.AutoSize = false; }
        actions.Controls.Add(notes, 0, 0);
        actions.Controls.Add(shortcuts, 1, 0);
        chatInput.AccessibleName = UiLanguage.Text("Вопрос помощнику");
        chatLog.Font = UiFont(11);
        chatInput.KeyDown += (sender, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SubmitChat(); }
        };
        assistantGreeting.Dock = DockStyle.Fill;
        var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Surface };
        var close = WorkspaceButton("×", ToggleAssistant);
        close.AccessibleName = UiLanguage.Text("Закрыть помощника");
        close.Dock = DockStyle.Right;
        close.Width = 31;
        close.AutoSize = false;
        header.Controls.Add(assistantTitle);
        header.Controls.Add(close);
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(assistantGreeting, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        layout.Controls.Add(chatLog, 0, 3);
        layout.Controls.Add(WrapInput(chatInput, DockStyle.Fill), 0, 4);
        layout.Controls.Add(send, 0, 5);
        assistant.Controls.Add(layout);
    }

    private void SubmitChat()
    {
        string value = chatInput.Text.Trim();
        if (value.Length == 0) return;
        chatInput.Clear();
        AskAssistant(value);
    }

    private sealed class AssistantMessage
    {
        internal string Question, Russian, English;
    }

    private void AskAssistant(string question)
    {
        var message = new AssistantMessage { Question = question,
            Russian = AnswerQuestion(question, false), English = AnswerQuestion(question, true) };
        assistantMessages.Add(message);
        AppendAssistantMessage(message);
        chatLog.ScrollToCaret();
    }

    private void AppendAssistantMessage(AssistantMessage message)
    {
        AppendChat(UiLanguage.Text("Вы"), message.Question, Highlight);
        AppendChat(UiLanguage.Text("Помощник"), UiLanguage.English ? message.English : message.Russian, Ink);
    }

    private void RefreshAssistantLanguage()
    {
        chatLog.Clear();
        AppendChat(UiLanguage.Text("Помощник"),
            UiLanguage.Text("Спросите, как открыть файл, поставить закладку или сохранить пометки."), Muted);
        foreach (var message in assistantMessages) AppendAssistantMessage(message);
        chatLog.ScrollToCaret();
    }

    private void AppendChat(string name, string text, Color shade)
    {
        using (var bold = UiFont(chatLog.Font.Size, FontStyle.Bold))
        {
            InsertChatText(name + "\n", Highlight, bold);
            foreach (string part in Regex.Split(text, @"(Ctrl\+(?:Shift\+)?[A-Z]|F(?:1|11)\b|Esc\b|«[^»]+»|\.djvunotes|PNG)"))
            {
                if (part.Length == 0) continue;
                bool emphasized = Regex.IsMatch(part, @"^(?:Ctrl\+|F(?:1|11)$|Esc$|«|\.djvunotes$|PNG$)");
                InsertChatText(part, emphasized ? Highlight : shade, emphasized ? bold : chatLog.Font);
            }
            InsertChatText("\n\n", shade, chatLog.Font);
        }
    }

    private void InsertChatText(string text, Color shade, Font font)
    {
        chatLog.Select(chatLog.TextLength, 0);
        chatLog.SelectionColor = shade;
        chatLog.SelectionFont = font;
        chatLog.SelectedText = text;
    }

    private string AnswerQuestion(string question, bool english)
    {
        string q = question.ToLowerInvariant().Replace('ё', 'е');
        if (QuestionMentions(q, "клавиш", "горяч", "shortcut", "keyboard", "hotkey", "key binding", "keybind"))
            return UiLanguage.Text("Ctrl+O — открыть, Ctrl+D — закладка, Ctrl+B — навигация, Ctrl+S — сохранить пометки, Ctrl+Shift+S — сохранить копию в DjVu или PDF. Ctrl+Z и Ctrl+Y — отмена и повтор. F11 — весь экран, F1 — помощник.", english);
        if (QuestionMentions(q, "save as", "save a copy", "save to pdf", "convert", "конверт", "сохранить как"))
            return UiLanguage.Text("Нажмите Ctrl+Shift+S, чтобы сохранить копию. В окне сохранения выберите PDF или DjVu.", english);
        bool opening = QuestionMentions(q, "откры", "загруз", "open", "load", "import");
        if (opening && QuestionMentions(q, "annotation", "note", "помет"))
            return UiLanguage.Text("Откройте исходный документ, затем выберите «Меню» → «Открыть пометки…» и укажите файл .djvunotes.", english);
        if (opening)
            return UiLanguage.Text("Нажмите Ctrl+O и выберите файл DjVu или PDF либо перетащите его в окно. Для недавних файлов программа запоминает последнюю страницу.", english);
        if (QuestionMentions(q, "заклад", "bookmark"))
            return UiLanguage.Text("Нажмите звезду рядом с меню или Ctrl+D. Откройте вкладку «Закладки» слева. Закладки запоминаются для недавних документов.", english);
        if (QuestionMentions(q, "скопир", "копиров", "copy text", "copy page text", "copy the text", "text layer"))
            return UiLanguage.Text("Откройте «Меню» → «Копировать текст страницы». Команда использует встроенный текстовый слой текущей страницы.", english);
        if (QuestionMentions(q, "png", "картин", "экспорт", "export", "snapshot"))
            return UiLanguage.Text("Нажмите «PNG ↓» для снимка текущей страницы с пометками. Дискета со стрелкой сохраняет весь документ в DjVu или PDF.", english);
        if (QuestionMentions(q, "помет", "сохран", "annotat", "note", "save", "mark up", "markup"))
            return UiLanguage.Text("Ctrl+S сохраняет редактируемые пометки рядом с документом. При повторном открытии они подгрузятся автоматически. Ctrl+Shift+S сохраняет копию документа в DjVu или PDF.", english);
        if (QuestionMentions(q, "цвет", "толщ", "рисов", "фигур", "маркер", "color", "colour", "thickness", "draw", "shape", "pencil", "highlight", "erase"))
            return UiLanguage.Text("Выберите карандаш, маркер или фигуру в верхней панели. Рядом находятся толщина и палитра. Чтобы исправить пометку, воспользуйтесь ластиком или Ctrl+Z.", english);
        if (QuestionMentions(q, "масштаб", "экран", "темн", "ночн", "zoom", "screen", "dark", "night"))
            return UiLanguage.Text("Масштаб меняют кнопки плюс и минус или Ctrl с колёсиком мыши. В «Меню» есть режимы «Показать всю страницу» и «Ночной режим страницы». F11 включает полноэкранный режим, Esc возвращает окно.", english);
        if (QuestionMentions(q, "страниц", "перейти", "лист", "jump", "page", "scroll"))
            return (document == null ? "" : UiLanguage.Text("Сейчас открыта страница ", english) + (page + 1) + UiLanguage.Text(" из ", english) + document.Count + ". ") +
                UiLanguage.Text("Введите номер в верхнее поле и нажмите Enter. Можно листать стрелками или выбирать страницы в боковой панели.", english);
        if (QuestionMentions(q, "откры", "файл", "open", "file"))
            return UiLanguage.Text("Нажмите Ctrl+O и выберите файл DjVu или PDF либо перетащите его в окно. Для недавних файлов программа запоминает последнюю страницу.", english);
        return UiLanguage.Text("Могу подсказать, как пользоваться FCreater. Попробуйте «как открыть файл», «как поставить закладку» или «как сохранить пометки».", english);
    }

    private static bool QuestionMentions(string text, params string[] aliases)
    {
        return aliases.Any(alias =>
        {
            int index = text.IndexOf(alias, StringComparison.Ordinal);
            while (index >= 0)
            {
                // Both languages use stems. Ensure the stem starts at a word boundary.
                if (index == 0 || !char.IsLetterOrDigit(text[index - 1])) return true;
                index = text.IndexOf(alias, index + alias.Length, StringComparison.Ordinal);
            }
            return false;
        });
    }
}
