#if HYPLAYER_LINUX
#nullable enable
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace HyPlayer.Platform.SystemServices.Linux.DesktopWidget;

/// <summary>
/// Creates a thread-local headless EGL + OpenGL ES 3 context backed by a 1x1 PBuffer
/// so SkiaSharp can run SKSL shaders (Isolation / LikeApple) and lyric blurs on the GPU
/// without interfering with Avalonia's Wayland EGL display.
/// Must be created, used, and disposed on the same dedicated OS thread.
/// </summary>
internal sealed unsafe partial class LinuxHeadlessEglContext : IDisposable
{
    private const uint EglPlatformSurfacelessMesa = 0x31DD;
    private const uint EglOpenglEsApi = 0x30A0;
    private const int EglNone = 0x3038;
    private const int EglSurfaceType = 0x3033;
    private const int EglPbufferBit = 0x0001;
    private const int EglRenderableType = 0x3040;
    private const int EglOpenglEs3Bit = 0x0040;
    private const int EglOpenglEs2Bit = 0x0004;
    private const int EglRedSize = 0x3024;
    private const int EglGreenSize = 0x3023;
    private const int EglBlueSize = 0x3022;
    private const int EglAlphaSize = 0x3021;
    private const int EglWidth = 0x3057;
    private const int EglHeight = 0x3056;
    private const int EglContextClientVersion = 0x3098;

    private nint _display;
    private nint _surface;
    private nint _context;
    private GRGlInterface? _glInterface;
    private GRContext? _grContext;
    private bool _disposed;

    [LibraryImport("libEGL.so.1", EntryPoint = "eglGetPlatformDisplay")]
    private static partial nint EglGetPlatformDisplay(uint platform, nint nativeDisplay, nint attribList);

    [LibraryImport("libEGL.so.1", EntryPoint = "eglGetDisplay")]
    private static partial nint EglGetDisplay(nint nativeDisplay);

    [LibraryImport("libEGL.so.1", EntryPoint = "eglInitialize")]
    private static partial uint EglInitialize(nint display, int* major, int* minor);

    [LibraryImport("libEGL.so.1", EntryPoint = "eglBindAPI")]
    private static partial uint EglBindAPI(uint api);

    [LibraryImport("libEGL.so.1", EntryPoint = "eglChooseConfig")]
    private static partial uint EglChooseConfig(nint display, int* attribList, nint* configs, int configSize, int* numConfig);

    [LibraryImport("libEGL.so.1", EntryPoint = "eglCreatePbufferSurface")]
    private static partial nint EglCreatePbufferSurface(nint display, nint config, int* attribList);

    [LibraryImport("libEGL.so.1", EntryPoint = "eglCreateContext")]
    private static partial nint EglCreateContext(nint display, nint config, nint shareContext, int* attribList);

    [LibraryImport("libEGL.so.1", EntryPoint = "eglMakeCurrent")]
    private static partial uint EglMakeCurrent(nint display, nint draw, nint read, nint context);

    [LibraryImport("libEGL.so.1", EntryPoint = "eglDestroyContext")]
    private static partial uint EglDestroyContext(nint display, nint context);

    [LibraryImport("libEGL.so.1", EntryPoint = "eglDestroySurface")]
    private static partial uint EglDestroySurface(nint display, nint surface);

    [LibraryImport("libEGL.so.1", EntryPoint = "eglGetProcAddress")]
    private static partial nint EglGetProcAddress(byte* procName);

    private LinuxHeadlessEglContext(
        nint display,
        nint surface,
        nint context,
        GRGlInterface glInterface,
        GRContext grContext)
    {
        _display = display;
        _surface = surface;
        _context = context;
        _glInterface = glInterface;
        _grContext = grContext;
    }

    public GRContext GrContext => _grContext!;

    public static LinuxHeadlessEglContext? TryCreate()
    {
        nint display = 0;
        nint surface = 0;
        nint context = 0;
        GRGlInterface? glInterface = null;
        GRContext? grContext = null;

        try
        {
            display = TryInitDisplay(useSurfaceless: true);
            if (display == 0)
                display = TryInitDisplay(useSurfaceless: false);
            if (display == 0)
                return null;

            if (EglBindAPI(EglOpenglEsApi) == 0)
                return null;

            nint config = 0;
            var glesVersion = 3;
            if (!TryChooseConfig(display, EglOpenglEs3Bit, out config))
            {
                glesVersion = 2;
                if (!TryChooseConfig(display, EglOpenglEs2Bit, out config))
                    return null;
            }

            var pbufferAttribs = stackalloc int[5] { EglWidth, 1, EglHeight, 1, EglNone };
            surface = EglCreatePbufferSurface(display, config, pbufferAttribs);
            if (surface == 0)
                return null;

            var ctxAttribs = stackalloc int[3] { EglContextClientVersion, glesVersion, EglNone };
            context = EglCreateContext(display, config, 0, ctxAttribs);
            if (context == 0)
                return null;

            if (EglMakeCurrent(display, surface, surface, context) == 0)
                return null;

            glInterface = GRGlInterface.CreateGles(GetGlProcAddress);
            if (glInterface is null || !glInterface.Validate())
                return null;

            grContext = GRContext.CreateGl(glInterface);
            if (grContext is null)
                return null;

            return new LinuxHeadlessEglContext(display, surface, context, glInterface, grContext);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[DesktopWidget] Headless EGL GPU init failed, falling back to CPU: {ex.Message}");
            grContext?.Dispose();
            glInterface?.Dispose();
            if (display != 0)
            {
                if (context != 0)
                {
                    EglMakeCurrent(display, 0, 0, 0);
                    EglDestroyContext(display, context);
                }
                if (surface != 0)
                    EglDestroySurface(display, surface);
            }
            return null;
        }
    }

    private static nint TryInitDisplay(bool useSurfaceless)
    {
        try
        {
            var dpy = useSurfaceless
                ? EglGetPlatformDisplay(EglPlatformSurfacelessMesa, 0, 0)
                : EglGetDisplay(0);
            if (dpy == 0)
                return 0;

            int major = 0, minor = 0;
            return EglInitialize(dpy, &major, &minor) != 0 ? dpy : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static bool TryChooseConfig(nint display, int renderableBit, out nint config)
    {
        config = 0;
        var attribs = stackalloc int[13]
        {
            EglSurfaceType, EglPbufferBit,
            EglRenderableType, renderableBit,
            EglRedSize, 8,
            EglGreenSize, 8,
            EglBlueSize, 8,
            EglAlphaSize, 8,
            EglNone
        };

        nint chosen = 0;
        int numConfigs = 0;
        if (EglChooseConfig(display, attribs, &chosen, 1, &numConfigs) == 0 || numConfigs <= 0)
            return false;

        config = chosen;
        return true;
    }

    private static IntPtr GetGlProcAddress(string name)
    {
        if (string.IsNullOrEmpty(name))
            return IntPtr.Zero;

        var maxBytes = Encoding.UTF8.GetMaxByteCount(name.Length) + 1;
        Span<byte> buf = maxBytes <= 256 ? stackalloc byte[maxBytes] : new byte[maxBytes];
        var written = Encoding.UTF8.GetBytes(name, buf);
        buf[written] = 0;
        fixed (byte* ptr = buf)
        {
            return (IntPtr)EglGetProcAddress(ptr);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try { _grContext?.AbandonContext(false); } catch { }
        try { _grContext?.Dispose(); } catch { }
        _grContext = null;

        try { _glInterface?.Dispose(); } catch { }
        _glInterface = null;

        if (_display != 0)
        {
            try { EglMakeCurrent(_display, 0, 0, 0); } catch { }
            if (_context != 0)
            {
                try { EglDestroyContext(_display, _context); } catch { }
                _context = 0;
            }
            if (_surface != 0)
            {
                try { EglDestroySurface(_display, _surface); } catch { }
                _surface = 0;
            }
            // Intentionally do not call eglTerminate on a display that may be shared process-wide.
            _display = 0;
        }
    }
}
#endif
