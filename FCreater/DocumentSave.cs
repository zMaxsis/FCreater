using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Reader
{
    private ToolStripButton saveCurrentButton, saveAsButton;
    private string documentSaveStatus;

    private void BuildSaveButtons()
    {
        saveCurrentButton = MakeSaveButton(UiLanguage.Text("Сохранить · Ctrl+S"), false, SaveCurrentDocument);
        saveAsButton = MakeSaveButton(UiLanguage.Text("Сохранить как DjVu или PDF · Ctrl+Shift+S"), true, SaveDocumentAs);
        int index = bar.Items.IndexOf(open) + 1;
        bar.Items.Insert(index, saveCurrentButton);
        bar.Items.Insert(index + 1, saveAsButton);
    }

    private static ToolStripButton MakeSaveButton(string title, bool arrow, Action action)
    {
        var bitmap = new Bitmap(24, 24);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        using (var pen = new Pen(Color.White, 1.35f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TranslateTransform(arrow ? -2 : 0, 0);
            graphics.DrawPolygon(pen, new[] { new Point(5, 4), new Point(16, 4), new Point(19, 7), new Point(19, 20), new Point(5, 20) });
            graphics.DrawLines(pen, new[] { new Point(8, 4), new Point(8, 9), new Point(15, 9), new Point(15, 4) });
            graphics.DrawLines(pen, new[] { new Point(8, 20), new Point(8, 13), new Point(16, 13), new Point(16, 20) });
            if (arrow)
            {
                graphics.TranslateTransform(2, 0);
                graphics.FillRectangle(Brushes.Black, 12, 12, 11, 11);
                graphics.DrawLines(pen, new[] { new Point(14, 17), new Point(22, 17), new Point(19, 14) });
                graphics.DrawLine(pen, 22, 17, 19, 20);
            }
        }
        return new ToolStripButton("", bitmap, (sender, e) => action())
        {
            DisplayStyle = ToolStripItemDisplayStyle.Image, ImageScaling = ToolStripItemImageScaling.None,
            ToolTipText = title, AccessibleName = title
        };
    }

    private string NotesBesideDocument()
    {
        return documentPath + ".djvunotes";
    }

    private void SaveCurrentDocument()
    {
        if (document == null || busy || activeStroke != null) return;
        try
        {
            string path = NotesBesideDocument();
            if (notesDirty || annotations.Values.Any(strokes => strokes.Count > 0) || File.Exists(path)) WriteNotes(path);
            status.Text = UiLanguage.Text("Документ и пометки сохранены    ·    ") + BuildLabel;
        }
        catch (Exception error) { ShowError(error); }
    }

    private void RestoreSavedNotes()
    {
        string path = NotesBesideDocument();
        if (!File.Exists(path)) return;
        try { ReadNotes(path); }
        catch (Exception error) { ShowError(error); }
    }

    private void SaveDocumentAs() { SaveDocumentCopy(false); }

    private async void SaveDocumentCopy(bool convert)
    {
        if (document == null || busy || activeStroke != null) return;
        bool sourceIsPdf = document is WindowsPdf;
        using (var dialog = new SaveFileDialog
        {
            Filter = UiLanguage.Text("Документ DjVu (*.djvu)|*.djvu|Документ PDF (*.pdf)|*.pdf"),
            FilterIndex = sourceIsPdf != convert ? 2 : 1,
            FileName = Path.GetFileNameWithoutExtension(documentPath) + UiLanguage.Text(" — копия"),
            AddExtension = true
        })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            bool pdf = dialog.FilterIndex == 2;
            string extension = Path.GetExtension(dialog.FileName);
            if (!(pdf ? extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) :
                extension.Equals(".djvu", StringComparison.OrdinalIgnoreCase) || extension.Equals(".djv", StringComparison.OrdinalIgnoreCase)))
            {
                ShowError(new IOException(UiLanguage.Text("Выберите расширение, соответствующее формату файла.")));
                return;
            }
            if (tabs.Any(tab => string.Equals(tab.Path, dialog.FileName, StringComparison.OrdinalIgnoreCase)))
            {
                ShowError(new IOException(UiLanguage.Text("Укажите другой файл или закройте вкладку, которую нужно заменить.")));
                return;
            }
            await ExportDocument(dialog.FileName, pdf);
        }
    }

    private async Task ExportDocument(string target, bool pdf)
    {
        busy = true;
        documentSaveStatus = UiLanguage.Text("Сохранение документа…");
        UpdateControls();
        try
        {
            IPageDocument source = document;
            string sourcePath = documentPath;
            Dictionary<int, List<Stroke>> marks = annotations;
            var progress = new Progress<int>(pages =>
            {
                if (!busy || documentSaveStatus == null) return;
                documentSaveStatus = UiLanguage.Text("Сохранение · ") + pages + UiLanguage.Text(" из ") + source.Count;
                UpdateStatus();
            });
            await Task.Run(() => { lock (source) WriteExport(target, pdf, source, sourcePath, marks, progress); });
            documentSaveStatus = UiLanguage.Text("Сохранено · ") + Path.GetFileName(target);
        }
        catch (Exception error) { documentSaveStatus = null; ShowError(error); }
        finally
        {
            busy = false;
            UpdateControls();
            documentSaveStatus = null;
        }
    }

    private static void WriteExport(string target, bool pdf, IPageDocument source, string sourcePath,
        Dictionary<int, List<Stroke>> marks, IProgress<int> progress)
    {
        string staged = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var djvu = source as DjVu;
            bool formatMatches = pdf ? source is WindowsPdf : djvu != null && djvu.IsSelfContained;
            if (formatMatches && !marks.Values.Any(strokes => strokes.Count > 0))
                File.Copy(sourcePath, staged);
            else if (pdf) WriteRasterPdf(staged, source, marks, progress);
            else WriteRasterDjVu(staged, source, marks, progress);
            if (File.Exists(target)) File.Replace(staged, target, null);
            else File.Move(staged, target);
        }
        finally { if (File.Exists(staged)) File.Delete(staged); }
    }

    private static Bitmap RenderExportPage(IPageDocument source, Dictionary<int, List<Stroke>> marks, int index)
    {
        Bitmap page = source.Render(index);
        try
        {
            List<Stroke> strokes;
            if (marks.TryGetValue(index, out strokes) && strokes.Count > 0)
                using (var graphics = Graphics.FromImage(page)) PaintDocumentStrokes(graphics, page.Size, strokes);
            return page;
        }
        catch { page.Dispose(); throw; }
    }

    private static void SaveJpeg(Bitmap page, Stream stream)
    {
        var jpeg = ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);
        using (var parameters = new EncoderParameters(1))
        {
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
            page.Save(stream, jpeg, parameters);
        }
    }

    private static void WriteRasterDjVu(string target, IPageDocument source, Dictionary<int, List<Stroke>> marks, IProgress<int> progress)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "DjVuReader-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var batch = new List<string>();
        try
        {
            for (int index = 0; index < source.Count; index++)
            {
                string pageName = "p" + index.ToString(CultureInfo.InvariantCulture) + ".djvu";
                int dpi;
                using (Bitmap page = RenderExportPage(source, marks, index))
                {
                    dpi = Math.Max(25, Math.Min(1200, (int)Math.Round(page.HorizontalResolution)));
                    using (var jpeg = File.Create(Path.Combine(scratch, "page.jpg"))) SaveJpeg(page, jpeg);
                }
                RunDjVuTool(scratch, "c44.exe", "-dpi " + dpi + " -slice 110 page.jpg " + pageName);
                batch.Add(pageName);
                if (batch.Count == 96 || index + 1 == source.Count)
                {
                    string bundle = Path.Combine(scratch, "book.djvu");
                    bool append = File.Exists(bundle);
                    RunDjVuTool(scratch, "djvm.exe", "-c " + (append ? "batch.djvu" : "book.djvu") + " " + string.Join(" ", batch));
                    if (append)
                    {
                        RunDjVuTool(scratch, "djvm.exe", "-i book.djvu batch.djvu");
                        File.Delete(Path.Combine(scratch, "batch.djvu"));
                    }
                    foreach (string part in batch) File.Delete(Path.Combine(scratch, part));
                    batch.Clear();
                }
                progress.Report(index + 1);
            }
            File.Copy(Path.Combine(scratch, "book.djvu"), target);
        }
        finally
        {
            try { Directory.Delete(scratch, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void RunDjVuTool(string workingFolder, string executable, string command)
    {
        var start = new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, executable), command)
        {
            WorkingDirectory = workingFolder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true
        };
        using (Process child = Process.Start(start))
        {
            Task<string> error = child.StandardError.ReadToEndAsync();
            if (!child.WaitForExit(90000))
            {
                child.Kill();
                child.WaitForExit();
                throw new IOException(UiLanguage.Text("Истекло время кодирования DjVu."));
            }
            if (child.ExitCode != 0) throw new IOException(UiLanguage.Text("Ошибка кодирования DjVu. ") + error.GetAwaiter().GetResult().Trim());
        }
    }

    private static void WriteRasterPdf(string destination, IPageDocument source, Dictionary<int, List<Stroke>> marks, IProgress<int> progress)
    {
        using (var stream = File.Create(destination))
        {
            int count = source.Count;
            long[] offsets = new long[checked(count * 3 + 3)];
            Action<string> write = value =>
            {
                byte[] ascii = Encoding.ASCII.GetBytes(value);
                stream.Write(ascii, 0, ascii.Length);
            };
            Action<int> begin = number =>
            {
                offsets[number] = stream.Position;
                write(number.ToString(CultureInfo.InvariantCulture) + " 0 obj\n");
            };
            write("%PDF-1.4\n");
            stream.Write(new byte[] { 37, 226, 227, 207, 211, 10 }, 0, 6);
            begin(1);
            write("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            begin(2);
            var kids = string.Join(" ", Enumerable.Range(0, count).Select(i => (i * 3 + 3) + " 0 R"));
            write("<< /Type /Pages /Count " + count + " /Kids [" + kids + "] >>\nendobj\n");
            for (int index = 0; index < count; index++)
            {
                using (Bitmap page = RenderExportPage(source, marks, index))
                using (var jpeg = new MemoryStream())
                {
                    SaveJpeg(page, jpeg);
                    string w = PdfPoints(page.Width, page.HorizontalResolution), h = PdfPoints(page.Height, page.VerticalResolution);
                    int pageId = 3 + index * 3, imageId = pageId + 1, contentId = pageId + 2;
                    begin(pageId);
                    write("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + w + " " + h + "] /Resources << /XObject << /Im0 " +
                        imageId + " 0 R >> >> /Contents " + contentId + " 0 R >>\nendobj\n");
                    begin(imageId);
                    write("<< /Type /XObject /Subtype /Image /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Width " +
                        page.Width + " /Height " + page.Height + " /Length " + jpeg.Length + " >>\nstream\n");
                    jpeg.WriteTo(stream);
                    write("\nendstream\nendobj\n");
                    string draw = "q\n" + w + " 0 0 " + h + " 0 0 cm\n/Im0 Do\nQ\n";
                    begin(contentId);
                    write("<< /Length " + draw.Length + " >>\nstream\n" + draw + "endstream\nendobj\n");
                }
                progress.Report(index + 1);
            }
            long crossReference = stream.Position;
            write("xref\n0 " + offsets.Length + "\n0000000000 65535 f \n");
            for (int i = 1; i < offsets.Length; i++)
                write(offsets[i].ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
            write("trailer\n<< /Size " + offsets.Length + " /Root 1 0 R >>\nstartxref\n" + crossReference + "\n%%EOF\n");
        }
    }

    private static string PdfPoints(int pixels, float dpi)
    {
        return (pixels * 72 / Math.Max(1f, dpi)).ToString("0.##", CultureInfo.InvariantCulture);
    }
}
