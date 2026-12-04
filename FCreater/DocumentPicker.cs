using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private static void DrawFolder(Graphics graphics, Pen pen)
    {
        graphics.DrawPolygon(pen, new[] { new Point(-17, 8), new Point(-17, -15), new Point(-6, -15),
            new Point(-2, -11), new Point(14, -11), new Point(14, -6), new Point(19, -6), new Point(15, 8) });
        graphics.DrawLines(pen, new[] { new Point(-17, 8), new Point(-12, -6), new Point(14, -6) });
    }

    private static Image CreateFolderIcon()
    {
        var image = new Bitmap(20, 20, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(image))
        using (var pen = new Pen(Highlight, 2.8f) { LineJoin = LineJoin.Round })
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TranslateTransform(9.5f, 11.5f);
            graphics.ScaleTransform(.44f, .44f);
            DrawFolder(graphics, pen);
        }
        return image;
    }

    private string lastPickerDirectory;
    private bool pickerOpen;
    private static readonly string[] DocumentExtensions = { ".pdf", ".djvu", ".djv" };

    private string[] PickDocuments(string title, bool multiple, string[] extensions)
    {
        using (var picker = new DocumentPicker(title, lastPickerDirectory, multiple, extensions, Font))
        {
            pickerOpen = true;
            try { if (picker.ShowDialog(this) != DialogResult.OK) return null; }
            finally { pickerOpen = false; }
            lastPickerDirectory = Path.GetDirectoryName(picker.SelectedPaths[0]);
            ScheduleReadingHistorySave();
            return picker.SelectedPaths;
        }
    }

    private sealed class DocumentPicker : Form
    {
        private readonly TextBox location = new TextBox { Dock = DockStyle.Fill, BackColor = Field, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle };
        private readonly Label info = new Label { Dock = DockStyle.Bottom, Height = 36, ForeColor = Muted, TextAlign = ContentAlignment.MiddleLeft };
        private readonly ListView files = new ListView { Dock = DockStyle.Fill, View = View.Details,
            VirtualMode = true, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true,
            BackColor = Field, ForeColor = Ink, BorderStyle = BorderStyle.None, HideSelection = false };
        private readonly Button openButton, upButton;
        private readonly HashSet<string> extensions;
        private Entry[] entries = new Entry[0];
        private CancellationTokenSource pending;
        private string currentDirectory;
        internal string[] SelectedPaths { get; private set; }

        private sealed class Entry
        {
            internal string Path;
            internal string Name;
            internal bool IsFolder;
        }

        private sealed class Listing
        {
            internal string Folder;
            internal string SelectedFile;
            internal Entry[] Entries;
        }

        internal DocumentPicker(string title, string initial, bool multiple, string[] extensions, Font font)
        {
            this.extensions = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
            Text = title;
            Font = font;
            ClientSize = new Size(690, 480);
            MinimumSize = new Size(530, 350);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            BackColor = Surface;
            ForeColor = Ink;
            Padding = new Padding(17, 12, 17, 10);
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify);
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolderOption.DoNotVerify);
            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            var places = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 39, WrapContents = false };
            places.Controls.Add(WorkspaceButton(UiLanguage.Text("Рабочий стол"), async () => await Browse(desktop)));
            places.Controls.Add(WorkspaceButton(UiLanguage.Text("Документы"), async () => await Browse(documents)));
            places.Controls.Add(WorkspaceButton(UiLanguage.Text("Загрузки"), async () => await Browse(downloads)));
            places.Controls.Add(WorkspaceButton(UiLanguage.Text("Диски"), async () => await Browse(null)));
            var row = new Panel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(0, 3, 0, 6) };
            upButton = WorkspaceButton("↑", async () =>
            {
                if (currentDirectory == null) return;
                await Browse(Path.GetDirectoryName(currentDirectory));
            });
            upButton.Dock = DockStyle.Left;
            upButton.AutoSize = false;
            upButton.Width = 36;
            upButton.Enabled = false;
            upButton.AccessibleName = UiLanguage.Text("На уровень выше");
            location.AccessibleName = UiLanguage.Text("Путь к папке или файлу");
            location.KeyDown += async (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                await Browse(location.Text);
            };
            var go = WorkspaceButton(UiLanguage.Text("Перейти"), async () => await Browse(location.Text));
            go.Dock = DockStyle.Right;
            row.Controls.Add(location);
            row.Controls.Add(upButton);
            row.Controls.Add(go);
            files.MultiSelect = multiple;
            files.AccessibleName = UiLanguage.Text("Файлы и папки");
            files.Columns.Add("");
            files.Resize += (s, e) => files.Columns[0].Width = Math.Max(0, files.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
            files.RetrieveVirtualItem += (s, e) =>
            {
                if (e.ItemIndex >= entries.Length) { e.Item = new ListViewItem(""); return; }
                Entry item = entries[e.ItemIndex];
                e.Item = new ListViewItem((item.IsFolder ? "▸  " : "     ") + item.Name)
                    { ForeColor = item.IsFolder ? Highlight : Ink };
            };
            files.DoubleClick += async (s, e) => await OpenSelected();
            files.KeyDown += async (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                await OpenSelected();
            };
            files.SelectedIndexChanged += (s, e) => openButton.Enabled = files.SelectedIndices.Count > 0;
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, FlowDirection = FlowDirection.RightToLeft };
            openButton = WorkspaceButton(UiLanguage.Text("Открыть"), async () => await OpenSelected());
            openButton.Enabled = false;
            var cancel = WorkspaceButton(UiLanguage.Text("Отмена"), () => DialogResult = DialogResult.Cancel);
            CancelButton = cancel;
            footer.Controls.Add(openButton);
            footer.Controls.Add(cancel);
            Controls.Add(files);
            Controls.Add(info);
            Controls.Add(footer);
            Controls.Add(row);
            Controls.Add(places);
            Shown += async (s, e) => await Browse(string.IsNullOrEmpty(initial) ? documents : initial);
        }

        private async Task OpenSelected()
        {
            var selected = files.SelectedIndices.Cast<int>().Where(index => index < entries.Length)
                .Select(index => entries[index]).ToArray();
            if (selected.Length == 1 && selected[0].IsFolder) await Browse(selected[0].Path);
            else if (selected.Length > 0 && selected.All(item => !item.IsFolder))
                AcceptPaths(selected.Select(item => item.Path).ToArray());
            else if (selected.Length > 0) info.Text = UiLanguage.Text("Выберите документы одного типа или откройте папку.");
        }

        private async Task Browse(string target)
        {
            pending?.Cancel();
            var request = new CancellationTokenSource();
            pending = request;
            string origin = currentDirectory;
            info.Text = UiLanguage.Text("Загружаю папку…");
            files.Enabled = openButton.Enabled = false;
            try
            {
                Listing listing = await Task.Run(() => ReadLocation(target, origin, request.Token));
                if (request.IsCancellationRequested || IsDisposed) return;
                if (listing.SelectedFile != null) { AcceptPaths(new[] { listing.SelectedFile }); return; }
                currentDirectory = listing.Folder;
                location.Text = currentDirectory ?? "";
                files.VirtualListSize = 0;
                entries = listing.Entries;
                files.VirtualListSize = entries.Length;
                upButton.Enabled = currentDirectory != null;
                info.Text = UiLanguage.Text(entries.Length == 0 ? "Папка пуста или здесь нет подходящих файлов." :
                    "Выберите файл. Папки открываются двойным щелчком.");
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is ArgumentException || error is NotSupportedException)
            {
                if (!request.IsCancellationRequested && !IsDisposed)
                    info.Text = UiLanguage.Text("Не удалось открыть этот путь. Проверьте адрес и права доступа.");
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (pending == request)
                {
                    pending = null;
                    if (!IsDisposed && DialogResult == DialogResult.None)
                    {
                        files.Enabled = true;
                        openButton.Enabled = files.SelectedIndices.Count > 0;
                    }
                }
                request.Dispose();
            }
        }

        private Listing ReadLocation(string target, string origin, CancellationToken token)
        {
            if (target == null)
                return new Listing { Entries = Directory.GetLogicalDrives().Select(drive =>
                    new Entry { Path = drive, Name = drive, IsFolder = true }).ToArray() };
            string input = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
            if (input.Length == 0) throw new ArgumentException();
            string path = Path.GetFullPath(Path.IsPathRooted(input) || origin == null ? input : Path.Combine(origin, input));
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == 0)
            {
                if (!extensions.Contains(Path.GetExtension(path))) throw new IOException();
                return new Listing { SelectedFile = path };
            }
            var result = new List<Entry>();
            foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                bool folder = item is DirectoryInfo;
                if (folder || extensions.Contains(item.Extension))
                    result.Add(new Entry { Path = item.FullName, Name = item.Name, IsFolder = folder });
            }
            return new Listing { Folder = path, Entries = result.OrderByDescending(item => item.IsFolder)
                .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray() };
        }

        private void AcceptPaths(string[] paths)
        {
            SelectedPaths = paths;
            DialogResult = DialogResult.OK;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            pending?.Cancel();
            base.OnFormClosed(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int enabled = 1;
            if (DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(Handle, 19, ref enabled, sizeof(int));
            int caption = ColorTranslator.ToWin32(Surface);
            int text = ColorTranslator.ToWin32(Ink);
            DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
            DwmSetWindowAttribute(Handle, 36, ref text, sizeof(int));
        }
    }
}
