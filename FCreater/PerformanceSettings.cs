using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private static volatile int rasterEdge = 6400;
    private static volatile int diskLimitMb = 8192;
    private static string documentCachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FerGetDjVuReader", "FileCache");
    private static readonly object CacheWriter = new object();
    private static readonly SemaphoreSlim CacheCopySlots = new SemaphoreSlim(1);
    private static readonly HashSet<string> PendingCopies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private static double RenderScale(double width, double height, bool pdf, int edgeLimit)
    {
        double maximum = edgeLimit > 0 ? Math.Min(edgeLimit, rasterEdge) : rasterEdge;
        double pixels = Math.Min(maximum > 6400 ? 38000000.0 : 26000000.0, maximum * maximum * 0.75);
        double scaling = Math.Min(maximum / Math.Max(width, height), Math.Sqrt(pixels / (width * height)));
        return pdf ? scaling : Math.Min(1, scaling);
    }

    internal static double GetRenderScale(double width, double height, bool pdf, int edgeLimit = 0)
    { return RenderScale(width, height, pdf, edgeLimit); }

    private static readonly string[] EngineLabels = {
        "Автоматически", "DirectX 12", "DirectX 11", "DirectX 10 · совместимость", "Skia · процессор", "Windows · процессор"
    };

    private static readonly string[] EngineHelp = {
        "Рекомендуемый режим. Программа пробует DirectX 12, 11, 10 и Direct2D, затем переключается на процессор.",
        "Приоритет DirectX 12. При сбое или несовместимости программа выбирает следующий доступный движок.",
        "Использует возможности видеокарты уровня DirectX 11. Подходит для систем, где DirectX 12 работает нестабильно.",
        "Использует Direct3D 11 в режиме возможностей 10_0. Подходит для более старых видеокарт с подходящим драйвером.",
        "Рисует страницы на процессоре через Skia. Попробуйте этот режим при сбоях видеодрайвера.",
        "Рисует страницы средствами Windows. Запасной режим для систем, где другие варианты дают сбои."
    };

    private void ShowPerformanceSettings()
    {
        if (busy) return;
        using (var dialog = new Form { Text = UiLanguage.Text("Настройки FCreater"), ClientSize = new Size(680, 550),
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.None,
            BackColor = Color.Black, ForeColor = Ink, Font = Font, Padding = new Padding(2), AutoScaleMode = AutoScaleMode.Dpi })
        using (var shell = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Padding = new Padding(25, 21, 25, 21) })
        using (var tools = new ToolTip { AutoPopDelay = 18000 })
        {
            var title = new Label { Dock = DockStyle.Top, Height = 40, Text = UiLanguage.Text("Графика и ресурсы"), ForeColor = Ink, Font = UiFont(20, FontStyle.Bold) };
            var subtitle = new Label { Dock = DockStyle.Top, Height = 35, ForeColor = Muted,
                Text = UiLanguage.Text("Выберите режим отрисовки или готовый профиль для вашего ПК.") };
            var presets = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, WrapContents = false };
            var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 5, Padding = new Padding(0, 6, 0, 4) };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 37));
            for (int i = 0; i < 5; i++) rows.RowStyles.Add(new RowStyle(SizeType.Percent, 20));
            var engine = new SettingsChoice(EngineLabels.Select(UiLanguage.Text).ToArray(), (int)picture.Backend)
                { AccessibleName = UiLanguage.Text("Движок отрисовки") };
            int[] edges = { 1920, 2560, 3840, 4800, 6400, 7680 };
            var resolution = new SettingsChoice(edges.Select(edge => edge + " px").ToArray(), Array.IndexOf(edges, rasterEdge))
                { AccessibleName = UiLanguage.Text("Детализация страницы") };
            var ram = MakeBudgetField(pageCacheBudget / 1048576);
            var vram = MakeBudgetField(SmoothPageBox.TextureBudget / 1048576);
            var disk = MakeBudgetField(diskLimitMb);
            var explanation = new Label { Dock = DockStyle.Bottom, Height = 65, BackColor = Field, ForeColor = Ink,
                Padding = new Padding(12, 8, 12, 5), Text = UiLanguage.Text(EngineHelp[engine.Index]) };
            engine.Changed += () => explanation.Text = UiLanguage.Text(EngineHelp[engine.Index]);
            AddSettingRow(rows, tools, explanation, UiLanguage.Text("Движок отрисовки"), engine, 0,
                UiLanguage.Text("Автоматический режим выбирает совместимый движок. DirectX 10 подходит для старых видеокарт, Skia и Windows работают на процессоре."));
            AddSettingRow(rows, tools, explanation, UiLanguage.Text("Детализация страницы · пиксели"), resolution, 1,
                UiLanguage.Text("Предел длинной стороны изображения страницы. Начните с 3840 px. Для мелких PDF-чертежей попробуйте 4800–7680. Крупные страницы также ограничены общим числом пикселей."));
            AddSettingRow(rows, tools, explanation, UiLanguage.Text("Кэш страниц в ОЗУ · МБ"), WrapBudgetField(ram), 2,
                UiLanguage.Text("Хранит недавно показанные страницы. 1024 МБ — отправная точка, 2048 МБ подойдёт при 8–16 ГБ ОЗУ, 4096 МБ — для крупных документов на ПК с запасом памяти."));
            AddSettingRow(rows, tools, explanation, UiLanguage.Text("Лимит видеопамяти · МБ"), WrapBudgetField(vram), 3,
                UiLanguage.Text("Ограничивает текстуры и буферы FCreater. Начните с 1024 МБ. Для встроенной графики попробуйте 512 МБ. Это предел для программы, память не выделяется заранее."));
            AddSettingRow(rows, tools, explanation, UiLanguage.Text("Дисковый кэш · МБ"), WrapBudgetField(disk), 4,
                UiLanguage.Text("Хранит локальные копии файлов для повторного открытия. Обычно достаточно 4096–8192 МБ. Введите 0, чтобы отключить кэш."));
            Action<GraphicsBackend,int,int,int,int> preset = (backend, edge, memory, gpu, drive) =>
            { engine.Index = (int)backend; resolution.Index = Array.IndexOf(edges, edge); ram.Text = memory.ToString(); vram.Text = gpu.ToString(); disk.Text = drive.ToString(); };
            presets.Controls.Add(WorkspaceButton(UiLanguage.Text("Слабый ПК"), () => preset(GraphicsBackend.DirectX10,1920,256,256,2048)));
            presets.Controls.Add(WorkspaceButton(UiLanguage.Text("Сбалансированный"), () => preset(GraphicsBackend.Automatic,3840,1024,1024,4096)));
            presets.Controls.Add(WorkspaceButton(UiLanguage.Text("Высокая чёткость"), () => preset(GraphicsBackend.DirectX12,6400,2048,1024,8192)));
            presets.Controls.Add(WorkspaceButton(UiLanguage.Text("Персонализация"), () => ShowHomePersonalization(dialog)));
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 43, FlowDirection = FlowDirection.RightToLeft };
            int memoryMb=0, gpuMb=0, storageMb=0;
            var accept = WorkspaceButton(UiLanguage.Text("Применить"), () =>
            {
                if (!TryBudget(ram,96,4096,out memoryMb) || !TryBudget(vram,128,4096,out gpuMb) || !TryBudget(disk,0,32768,out storageMb))
                { explanation.Text = UiLanguage.Text("Проверьте пределы: ОЗУ 96–4096 МБ, видеопамять 128–4096 МБ, диск 0–32768 МБ."); return; }
                dialog.DialogResult = DialogResult.OK;
            });
            var cancelButton = WorkspaceButton(UiLanguage.Text("Отмена"), () => dialog.DialogResult = DialogResult.Cancel);
            accept.BackColor = Accent;
            footer.Controls.Add(accept); footer.Controls.Add(cancelButton);
            dialog.AcceptButton = accept; dialog.CancelButton = cancelButton;
            var current = new Label { Dock = DockStyle.Bottom, Height = 34, ForeColor = Muted, Padding = new Padding(0, 8, 0, 0),
                Text = document == null ? UiLanguage.Text("Фактический движок появится здесь после открытия документа.") : UiLanguage.Text("Активный движок  ·  ") + picture.BackendName };
            shell.Controls.Add(rows); shell.Controls.Add(explanation); shell.Controls.Add(current); shell.Controls.Add(footer);
            shell.Controls.Add(presets); shell.Controls.Add(subtitle); shell.Controls.Add(title);
            dialog.Controls.Add(shell);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            int previous = rasterEdge;
            rasterEdge = edges[resolution.Index];
            if (picture.Backend == (GraphicsBackend)engine.Index) picture.RetryGraphics();
            else picture.Backend = (GraphicsBackend)engine.Index;
            pageCacheBudget = memoryMb * 1048576L;
            SmoothPageBox.TextureBudget = gpuMb * 1048576L;
            diskLimitMb = storageMb;
            if (previous != rasterEdge) { ClearCachedPages(null); ReloadCurrentRaster(); }
            else TrimPageCache();
            picture.Invalidate();
            SaveReadingHistory();
            Task.Run(() => TrimDocumentCache(null));
        }
    }

    private sealed class SettingsChoice : Button
    {
        private readonly string[] values;
        private readonly ContextMenuStrip options = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowCheckMargin = true, ShowImageMargin = false };
        private int index;
        internal Action Changed;
        internal int Index
        {
            get { return index; }
            set
            {
                index = Math.Max(0, Math.Min(values.Length - 1, value));
                Text = values[index];
                for (int i = 0; i < options.Items.Count; i++) ((ToolStripMenuItem)options.Items[i]).Checked = i == index;
                Changed?.Invoke();
                Invalidate();
            }
        }

        internal SettingsChoice(string[] values, int index)
        {
            this.values = values;
            Dock = DockStyle.Fill;
            FlatStyle = FlatStyle.Flat;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            for (int i = 0; i < values.Length; i++)
            {
                int selected = i;
                options.Items.Add(new ToolStripMenuItem(values[i], null, (s, e) => Index = selected) { ForeColor = Ink });
            }
            Index = index;
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            options.Show(this, new Point(0, Height));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = RoundedPath(Rectangle.Inflate(ClientRectangle, -1, -1), 8))
            using (var fill = new SolidBrush(Field))
            using (var border = new Pen(Focused ? Muted : Color.FromArgb(49, 56, 68)))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
                e.Graphics.DrawLines(border, new[] { new Point(Width - 21, Height / 2 - 2),
                    new Point(Width - 17, Height / 2 + 2), new Point(Width - 13, Height / 2 - 2) });
            }
            var textBounds = new Rectangle(11, 0, Math.Max(0, Width - 37), Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) options.Dispose();
            base.Dispose(disposing);
        }
    }

    private static Panel WrapBudgetField(TextBox input)
    {
        var host = new Panel { Dock = DockStyle.Fill, BackColor = Field, Padding = new Padding(11, 7, 10, 0) };
        input.BorderStyle = BorderStyle.None;
        host.Controls.Add(input);
        return host;
    }

    private static ComboBox MakeDarkChoice(object[] values)
    {
        var box = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat, BackColor = Field, ForeColor = Ink, DrawMode = DrawMode.OwnerDrawFixed };
        box.Items.AddRange(values);
        box.DrawItem += (sender, e) =>
        {
            if (e.Index < 0) return;
            using (var fill = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Accent : Field))
                e.Graphics.FillRectangle(fill, e.Bounds);
            TextRenderer.DrawText(e.Graphics, box.Items[e.Index].ToString(), box.Font, e.Bounds, Ink, TextFormatFlags.VerticalCenter);
        };
        return box;
    }

    private static TextBox MakeBudgetField(long value)
    { return new TextBox { Dock = DockStyle.Fill, BackColor = Field, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle, MaxLength = 5, Text = value.ToString() }; }

    private static bool TryBudget(TextBox field, int minimum, int maximum, out int value)
    { return int.TryParse(field.Text, out value) && value >= minimum && value <= maximum; }

    private static void AddSettingRow(TableLayoutPanel rows, ToolTip tips, Label explanation, string title, Control field, int row, string help)
    {
        rows.Controls.Add(new Label { Text = title, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ink }, 0, row);
        field.Margin = new Padding(0, 8, 6, 3);
        rows.Controls.Add(field, 1, row);
        var button = WorkspaceButton("?", () => explanation.Text = help);
        button.AccessibleName = UiLanguage.Text("Подсказка: ") + title;
        tips.SetToolTip(button, help);
        rows.Controls.Add(button, 2, row);
    }

    private async void ReloadCurrentRaster()
    {
        if (document == null) return;
        busy = true;
        UpdateControls();
        try
        {
            Point scroll = new Point(-canvas.AutoScrollPosition.X, -canvas.AutoScrollPosition.Y);
            Bitmap refreshed = await Task.Run(() => RenderPage(document, page));
            if (pageOriginal != null)
            {
                shownTab = null; // The old bitmap has a different resolution and must not enter the cache.
            }
            ShowPage(refreshed);
            canvas.AutoScrollPosition = scroll;
        }
        catch (Exception error) { ShowError(error); }
        finally { busy = false; UpdateControls(); }
    }

    private static string CacheKey(string source, FileInfo file)
    {
        string version = Path.GetFullPath(source).ToUpperInvariant() + "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks;
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(version))).Replace("-", "");
    }

    private static string GetCachedDocument(string source)
    {
        if (diskLimitMb == 0) return null;
        try
        {
            var file = new FileInfo(source);
            var target = Path.Combine(documentCachePath, CacheKey(source, file) + Path.GetExtension(source).ToLowerInvariant());
            if (!File.Exists(target) || new FileInfo(target).Length != file.Length) return null;
            try { File.SetLastAccessTimeUtc(target, DateTime.UtcNow); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return target;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static void ScheduleCacheCopy(string source)
    {
        if (diskLimitMb == 0) return;
        lock (CacheWriter)
        {
            if (!PendingCopies.Add(source)) return;
        }
        Task.Run(async () =>
        {
            await CacheCopySlots.WaitAsync().ConfigureAwait(false);
            string staged = null;
            try
            {
                if (diskLimitMb == 0) return;
                var file = new FileInfo(source);
                string key = CacheKey(source, file);
                long capacity = diskLimitMb * 1048576L;
                if (file.Length > capacity) return;
                Directory.CreateDirectory(documentCachePath);
                string target = Path.Combine(documentCachePath, key + Path.GetExtension(source).ToLowerInvariant());
                if (File.Exists(target)) return;
                staged = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.Copy(source, staged);
                file.Refresh();
                if (CacheKey(source, file) != key || diskLimitMb == 0) return;
                File.Move(staged, target);
                TrimDocumentCache(target);
            }
            catch (Exception error) { Debug.WriteLine(error); }
            finally
            {
                try { if (staged != null && File.Exists(staged)) File.Delete(staged); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                lock (CacheWriter) PendingCopies.Remove(source);
                CacheCopySlots.Release();
            }
        });
    }

    private static void TrimDocumentCache(string keep)
    {
        try
        {
            if (!Directory.Exists(documentCachePath)) return;
            var files = new DirectoryInfo(documentCachePath).EnumerateFiles().Where(file =>
                file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ||
                file.Extension.Equals(".djvu", StringComparison.OrdinalIgnoreCase) ||
                file.Extension.Equals(".djv", StringComparison.OrdinalIgnoreCase))
                .OrderBy(file => file.LastAccessTimeUtc).ToArray();
            long total = files.Sum(file => file.Length);
            long budget = diskLimitMb * 1048576L;
            foreach (FileInfo file in files)
            {
                if (total <= budget) break;
                if (string.Equals(file.FullName, keep, StringComparison.OrdinalIgnoreCase)) continue;
                try { long size = file.Length; file.Delete(); total -= size; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
