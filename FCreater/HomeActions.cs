using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private async void MergePdf()
    {
        if (busy) return;
        string[] paths = PickDocuments(UiLanguage.Text("Выберите PDF для объединения"), true, new[] { ".pdf" });
        if (paths == null) return;
        if (paths.Length < 2) { ShowError(new IOException(UiLanguage.Text("Выберите хотя бы два PDF."))); return; }
        string[] ordered = OrderPdf(paths);
        if (ordered != null) await SavePdfSelection(ordered, UiLanguage.Text("Объединённый документ.pdf"), null);
    }

    private string[] OrderPdf(string[] files)
    {
        using (var dialog = new Form { Text = UiLanguage.Text("Порядок документов"), ClientSize = new Size(495,310), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, BackColor = Surface, ForeColor = Ink, Font = Font })
        {
            var list = new ListBox { Dock = DockStyle.Fill, BackColor = Field, ForeColor = Ink, HorizontalScrollbar = true };
            foreach (string file in files) list.Items.Add(file);
            list.SelectedIndex = 0;
            Action<int> move = offset =>
            {
                int index = list.SelectedIndex, next = index + offset;
                if (index < 0 || next < 0 || next >= list.Items.Count) return;
                object file = list.Items[index];
                list.Items.RemoveAt(index); list.Items.Insert(next,file); list.SelectedIndex = next;
            };
            var controls = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 41 };
            controls.Controls.Add(WorkspaceButton(UiLanguage.Text("↑ Выше"), () => move(-1)));
            controls.Controls.Add(WorkspaceButton(UiLanguage.Text("↓ Ниже"), () => move(1)));
            var ok = WorkspaceButton(UiLanguage.Text("Продолжить"), () => dialog.DialogResult = DialogResult.OK);
            controls.Controls.Add(ok); dialog.AcceptButton = ok;
            dialog.Controls.Add(list); dialog.Controls.Add(controls);
            return dialog.ShowDialog(this) == DialogResult.OK ? list.Items.Cast<string>().ToArray() : null;
        }
    }

    private async void SplitPdf()
    {
        if (busy) return;
        string[] paths = PickDocuments(UiLanguage.Text("Выберите PDF для разделения"), false, new[] { ".pdf" });
        if (paths == null) return;
        string range = PickPageRange();
        if (range != null)
            await SavePdfSelection(paths, Path.GetFileNameWithoutExtension(paths[0]) + UiLanguage.Text(" — страницы.pdf"), range);
    }

    private string PickPageRange()
    {
        using (var dialog = new Form { Text = UiLanguage.Text("Разделить PDF"), ClientSize = new Size(420,122), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, BackColor = Surface, ForeColor = Ink, MaximizeBox = false, MinimizeBox = false, Font = Font })
        {
            var label = new Label { Left = 14, Top = 13, AutoSize = true, Text = UiLanguage.Text("Страницы для нового PDF. Например: 1–3, 5, 8-z") };
            var input = new TextBox { Left = 14, Top = 41, Width = 390, BackColor = Field, ForeColor = Ink, Text = "1" };
            var button = WorkspaceButton(UiLanguage.Text("Извлечь страницы"), () =>
            {
                string text = NormalizePdfRange(input.Text);
                if (text == null) { MessageBox.Show(dialog,UiLanguage.Text("Укажите номера или диапазоны страниц через запятую."),UiLanguage.Text("Разделить PDF")); return; }
                input.Tag = text;
                dialog.DialogResult = DialogResult.OK;
            });
            button.Location = new Point(14,77); dialog.AcceptButton = button;
            dialog.Controls.AddRange(new Control[]{label,input,button});
            return dialog.ShowDialog(this) == DialogResult.OK ? (string)input.Tag : null;
        }
    }

    private static string NormalizePdfRange(string input)
    {
        string value = Regex.Replace(input, @"\s+", "").Replace('–','-').Replace('—','-').ToLowerInvariant();
        return value.Length <= 200 && Regex.IsMatch(value, @"^(?:[1-9][0-9]*|z)(?:-(?:[1-9][0-9]*|z))?(?:,(?:[1-9][0-9]*|z)(?:-(?:[1-9][0-9]*|z))?)*$") ? value : null;
    }

    private async Task SavePdfSelection(string[] files, string defaultName, string range)
    {
        using (var save = new SaveFileDialog { Filter = UiLanguage.Text("Документ PDF (*.pdf)|*.pdf"), FileName = defaultName, DefaultExt = "pdf", AddExtension = true })
        {
            if (save.ShowDialog(this) != DialogResult.OK) return;
            string target = save.FileName;
            if (files.Any(path => string.Equals(path,target,StringComparison.OrdinalIgnoreCase)) ||
                tabs.Any(tab => string.Equals(tab.Path,target,StringComparison.OrdinalIgnoreCase)))
            { ShowError(new IOException(UiLanguage.Text("Укажите другой файл для результата."))); return; }
            busy = true;
            UpdateControls();
            bool created = false;
            try { await Task.Run(() => WritePdfSelection(files,target,range)); created = true; }
            catch (Exception error) { ShowError(error); }
            finally { busy = false; UpdateControls(); }
            if (created) await Open(target);
        }
    }

    private static void WritePdfSelection(string[] input, string target, string range)
    {
        string tool = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "qpdf", "qpdf.exe");
        if (!File.Exists(tool)) throw new IOException(UiLanguage.Text("Распакуйте архив целиком: отсутствует папка qpdf."));
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".pdf";
        try
        {
            string arguments = "--empty --pages " + string.Join(" ", input.Select(path => "--file=\"" + Path.GetFullPath(path) + "\"")) +
                (range == null ? "" : " --range=" + range) + " -- \"" + temporary + "\"";
            using (var command = Process.Start(new ProcessStartInfo(tool,arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true }))
            {
                Task<string> errors = command.StandardError.ReadToEndAsync();
                if (!command.WaitForExit(180000))
                {
                    command.Kill(); command.WaitForExit();
                    throw new IOException(UiLanguage.Text("Истекло время обработки PDF."));
                }
                if ((command.ExitCode != 0 && command.ExitCode != 3) || !File.Exists(temporary))
                    throw new IOException(UiLanguage.Text("Не удалось обработать PDF. ") + errors.GetAwaiter().GetResult().Trim());
            }
            if (File.Exists(target)) File.Replace(temporary,target,null);
            else File.Move(temporary,target);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private async void ConvertFromHome()
    {
        if (busy) return;
        string[] paths = PickDocuments(UiLanguage.Text("Выберите документ для конвертации"), false, DocumentExtensions);
        if (paths == null) return;
        await Open(paths[0]);
        if (string.Equals(documentPath, paths[0], StringComparison.OrdinalIgnoreCase)) SaveDocumentCopy(true);
    }

    private sealed class ReadingChoice
    {
        internal string Path;
        internal int Page;
        public override string ToString() { return System.IO.Path.GetFileName(Path) + UiLanguage.Text("  ·  страница ") + (Page + 1); }
    }

    private async void ShowReadingPicker(bool bookmarksOnly)
    {
        if (busy) return;
        var choices = new List<ReadingChoice>();
        foreach (var item in recent)
        {
            IEnumerable<int> pages = bookmarksOnly ? item.Bookmarks : new[] { item.Page };
            choices.AddRange(pages.Select(index => new ReadingChoice { Path = item.Path, Page = index }));
        }
        if (choices.Count == 0) { MessageBox.Show(this,bookmarksOnly?UiLanguage.Text("Сохранённых закладок пока нет."):UiLanguage.Text("Недавно открытых документов пока нет."),AppName); return; }
        ReadingChoice selection;
        using (var dialog = new Form { Text = bookmarksOnly?UiLanguage.Text("Закладки"):UiLanguage.Text("История документов"), ClientSize = new Size(480,335), BackColor = Surface,
            ForeColor = Ink, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, Font = Font })
        {
            var list = new ListBox { Dock = DockStyle.Fill, BackColor = Field, ForeColor = Ink };
            list.Items.AddRange(choices.ToArray()); list.SelectedIndex = 0;
            var button = WorkspaceButton(UiLanguage.Text("Открыть"), () => dialog.DialogResult = DialogResult.OK);
            button.Dock = DockStyle.Bottom;
            list.DoubleClick += (s,e) => { if(list.SelectedIndex >= 0) dialog.DialogResult = DialogResult.OK; };
            dialog.AcceptButton = button;
            dialog.Controls.Add(list); dialog.Controls.Add(button);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            selection = list.SelectedItem as ReadingChoice;
        }
        if (selection == null) return;
        await Open(selection.Path);
        if (string.Equals(documentPath,selection.Path,StringComparison.OrdinalIgnoreCase)) await GoTo(selection.Page);
    }
}
