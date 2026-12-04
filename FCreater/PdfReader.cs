using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

internal interface IPageDocument : IDisposable
{
    int Count { get; }
    bool CanReadText { get; }
    Bitmap Render(int index, int edgeLimit = 0);
    string ReadPageText(int index, CancellationToken token);
}

internal sealed class WindowsPdf : IPageDocument
{
    private PdfDocument pdf;
    private IRandomAccessStream input;

    internal WindowsPdf(string path)
    {
        Guid interfaceId = typeof(IRandomAccessStream).GUID;
        IntPtr stream;
        Marshal.ThrowExceptionForHR(CreateRandomAccessStreamOnFile(Path.GetFullPath(path), FileAccessMode.Read, ref interfaceId, out stream));
        try
        {
            input = (IRandomAccessStream)Marshal.GetObjectForIUnknown(stream);
            pdf = Complete(PdfDocument.LoadFromStreamAsync(input));
            if (pdf.PageCount == 0) throw new InvalidDataException(UiLanguage.Text("В PDF нет страниц."));
        }
        catch { Dispose(); throw; }
        finally { Marshal.Release(stream); }
    }

    public int Count { get { return checked((int)pdf.PageCount); } }
    public bool CanReadText { get { return false; } }

    public Bitmap Render(int index, int edgeLimit = 0)
    {
        using (var page = pdf.GetPage(checked((uint)index)))
        using (var output = new InMemoryRandomAccessStream())
        {
            double width = page.Size.Width, height = page.Size.Height;
            if (width <= 0 || height <= 0)
                throw new InvalidDataException(UiLanguage.Text("Неверный размер страницы PDF."));
            double scale = Reader.GetRenderScale(width, height, true, edgeLimit);
            var options = new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Max(1, Math.Round(width * scale)),
                DestinationHeight = (uint)Math.Max(1, Math.Round(height * scale)),
                IsIgnoringHighContrast = true,
                BitmapEncoderId = BitmapEncoder.BmpEncoderId
            };
            IAsyncAction render = page.RenderToStreamAsync(output, options);
            try { Wait(render); render.GetResults(); }
            finally { render.Close(); }
            output.Seek(0);
            using (var reader = new DataReader(output))
            {
                uint length = checked((uint)output.Size);
                uint loaded = Complete(reader.LoadAsync(length));
                if (loaded != length) throw new EndOfStreamException(UiLanguage.Text("Не удалось прочитать изображение страницы PDF."));
                var bytes = new byte[loaded];
                reader.ReadBytes(bytes);
                using (var stream = new MemoryStream(bytes, false))
                using (var image = Image.FromStream(stream))
                {
                    var bitmap = new Bitmap(image);
                    bitmap.SetResolution((float)(bitmap.Width * 96.0 / width), (float)(bitmap.Height * 96.0 / height));
                    return bitmap;
                }
            }
        }
    }

    public string ReadPageText(int index, CancellationToken token) { return ""; }

    public void Dispose()
    {
        pdf = null;
        if (input == null) return;
        input.Dispose();
        input = null;
    }

    [DllImport("shcore.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CreateRandomAccessStreamOnFile(string path, FileAccessMode mode, ref Guid interfaceId, out IntPtr stream);

    private static T Complete<T>(IAsyncOperation<T> operation)
    {
        try { Wait(operation); return operation.GetResults(); }
        finally { operation.Close(); }
    }

    private static void Wait(IAsyncInfo operation)
    {
        var clock = Stopwatch.StartNew();
        while (operation.Status == AsyncStatus.Started)
        {
            if (clock.Elapsed.TotalSeconds > 45)
            {
                operation.Cancel();
                throw new IOException(UiLanguage.Text("Истекло время ожидания обработки PDF."));
            }
            Thread.Sleep(2);
        }
    }
}

internal sealed partial class Reader
{
    private static IPageDocument OpenPageDocument(string path)
    {
        bool pdf = string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);
        string cached = GetCachedDocument(path);
        if (cached != null)
        {
            try { return pdf ? (IPageDocument)new WindowsPdf(cached) : new DjVu(cached); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (COMException) { }
        }
        IPageDocument document = pdf ? (IPageDocument)new WindowsPdf(path) : new DjVu(path);
        if (pdf || ((DjVu)document).IsSelfContained) ScheduleCacheCopy(path);
        return document;
    }
}
