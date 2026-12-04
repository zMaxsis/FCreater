using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal sealed class GpuSurface : IDisposable
{
    private const string Library = "FCreater.Gpu.dll";
    private IntPtr engine;
    internal readonly int MaxTexture;
    internal readonly int Backend;

    internal GpuSurface(IntPtr window, int preferred = 12)
    {
        engine = fc_gpu_create_mode(window, preferred);
        if (engine == IntPtr.Zero) throw new InvalidOperationException("Direct2D hardware target unavailable");
        MaxTexture = (int)fc_gpu_max_texture(engine);
        Backend = fc_gpu_backend(engine);
    }

    internal IntPtr Upload(Bitmap image)
    {
        if (image.Width > MaxTexture || image.Height > MaxTexture) return IntPtr.Zero;
        BitmapData bits = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try { return fc_gpu_upload(engine, image.Width, image.Height, bits.Scan0, (uint)bits.Stride); }
        finally { image.UnlockBits(bits); }
    }

    internal bool Begin(Size size, uint background)
    {
        return size.Width > 0 && size.Height > 0 && size.Width <= MaxTexture && size.Height <= MaxTexture &&
            fc_gpu_begin(engine, (uint)size.Width, (uint)size.Height, background) != 0;
    }

    internal void Draw(IntPtr image, RectangleF bounds, float opacity, bool nearest, RectangleF clip, float radius = 0)
    {
        fc_gpu_draw(engine, image, bounds.X, bounds.Y, bounds.Width, bounds.Height, opacity, nearest ? 1 : 0,
            clip.X, clip.Y, clip.Width, clip.Height, radius);
    }

    internal bool End() { bool deferred; return End(out deferred); }
    internal bool End(out bool deferred)
    {
        int result = fc_gpu_end(engine);
        deferred = result == 2;
        return result != 0;
    }
    internal void Neon(Size size, float pulse) { fc_gpu_neon(engine, size.Width, size.Height, pulse); }
    internal static void Release(ref IntPtr image)
    {
        if (image != IntPtr.Zero) fc_gpu_release_image(image);
        image = IntPtr.Zero;
    }

    internal static bool Recoverable(Exception error)
    {
        return error is InvalidOperationException || error is DllNotFoundException || error is BadImageFormatException ||
            error is EntryPointNotFoundException || error is ExternalException || error is OutOfMemoryException;
    }

    public void Dispose()
    {
        if (engine == IntPtr.Zero) return;
        fc_gpu_destroy(engine);
        engine = IntPtr.Zero;
    }

    [DllImport("user32.dll")] internal static extern bool ValidateRect(IntPtr window, IntPtr rect);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr fc_gpu_create_mode(IntPtr window, int preferred);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void fc_gpu_destroy(IntPtr engine);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern uint fc_gpu_max_texture(IntPtr engine);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int fc_gpu_backend(IntPtr engine);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr fc_gpu_upload(IntPtr engine, int w, int h, IntPtr data, uint stride);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void fc_gpu_release_image(IntPtr image);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int fc_gpu_begin(IntPtr engine, uint w, uint h, uint rgb);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int fc_gpu_end(IntPtr engine);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void fc_gpu_neon(IntPtr engine, int width, int height, float pulse);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void fc_gpu_draw(IntPtr engine, IntPtr image, float x, float y, float w, float h,
        float opacity, int nearest, float clipX, float clipY, float clipW, float clipH, float radius);
}
