using HPPH;
using ScreenCapture.NET;

namespace HueDualSync.Core;

public sealed record DisplayChoice(string DeviceName, string Label, Display Display)
{
    public override string ToString() => Label;
}

/// <summary>A small, GPU-downscaled BGRA copy of the screen.</summary>
public sealed class ScreenImage(int width, int height)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Bgra { get; } = new byte[width * height * 4];

    /// <summary>Average colour (0..1, averaged in approximately linear light) of a normalised rectangle.</summary>
    public void Average(RectangleF r, Span<float> rgbOut)
    {
        int x0 = Math.Clamp((int)(r.Left * Width), 0, Width - 1), x1 = Math.Clamp((int)MathF.Ceiling(r.Right * Width), x0 + 1, Width);
        int y0 = Math.Clamp((int)(r.Top * Height), 0, Height - 1), y1 = Math.Clamp((int)MathF.Ceiling(r.Bottom * Height), y0 + 1, Height);
        double sr = 0, sg = 0, sb = 0;
        int n = 0;
        for (int y = y0; y < y1; y++)
        {
            int o = (y * Width + x0) * 4;
            for (int x = x0; x < x1; x++, o += 4)
            {
                // squaring ≈ sRGB → linear; averaging there keeps small bright areas from washing out
                double b = Bgra[o], g = Bgra[o + 1], rr = Bgra[o + 2];
                sb += b * b; sg += g * g; sr += rr * rr;
                n++;
            }
        }
        rgbOut[0] = (float)(Math.Sqrt(sr / n) / 255.0);
        rgbOut[1] = (float)(Math.Sqrt(sg / n) / 255.0);
        rgbOut[2] = (float)(Math.Sqrt(sb / n) / 255.0);
    }
}

/// <summary>Captures one display with DXGI desktop duplication and raises <see cref="Frame"/> for each new frame.</summary>
public sealed class ScreenSampler : IDisposable
{
    private const int TargetWidth = 256;

    private readonly DX11ScreenCaptureService _service = new();
    private Thread? _thread;
    private volatile bool _running;

    /// <summary>Raised on the capture thread. The image is reused; copy what you need.</summary>
    public event Action<ScreenImage>? Frame;
    public double Fps { get; private set; }

    public IReadOnlyList<DisplayChoice> GetDisplays()
    {
        var list = new List<DisplayChoice>();
        foreach (var card in _service.GetGraphicsCards())
            foreach (var d in _service.GetDisplays(card))
                list.Add(new DisplayChoice(d.DeviceName, $"Display {list.Count + 1}: {d.Width}×{d.Height} ({card.Name})", d));
        return list;
    }

    public void Start(string deviceName)
    {
        if (_running) return;
        var displays = GetDisplays();
        if (displays.Count == 0) throw new InvalidOperationException("No display available for capture");
        var display = (displays.FirstOrDefault(d => d.DeviceName == deviceName) ?? displays[0]).Display;
        _running = true;
        _thread = new Thread(() => Run(display)) { IsBackground = true, Name = "ScreenCapture", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Run(Display display)
    {
        IScreenCapture? capture = null;
        try
        {
            capture = _service.GetScreenCapture(display);
            int level = 0;
            while ((display.Width >> level) > TargetWidth) level++;
            var zone = capture.RegisterCaptureZone(new CaptureRegion(0, 0, display.Width, display.Height), level);
            ScreenImage? image = null;
            Log.Write($"Capture started on {display.DeviceName} {display.Width}x{display.Height}, downscale level {level}");

            int frames = 0;
            var fpsClock = System.Diagnostics.Stopwatch.StartNew();
            while (_running)
            {
                var result = capture.CaptureScreen();
                if (result == CaptureResult.NewFrame)
                {
                    using (var frame = zone.AcquireFrame())
                    {
                        if (image is null || image.Width != frame.Width || image.Height != frame.Height)
                            image = new ScreenImage(frame.Width, frame.Height);
                        var raw = frame.RawBuffer;
                        int rowBytes = frame.Width * 4;
                        for (int y = 0; y < frame.Height; y++)
                            raw.Slice(y * frame.Stride, rowBytes).CopyTo(image.Bgra.AsSpan(y * rowBytes, rowBytes));
                    }
                    Frame?.Invoke(image);
                    frames++;
                }
                else if (result is CaptureResult.Failed or CaptureResult.Unavailable)
                {
                    Thread.Sleep(250); // e.g. secure desktop / display mode change; the library restarts itself
                }
                if (fpsClock.ElapsedMilliseconds >= 1000)
                {
                    Fps = frames * 1000.0 / fpsClock.ElapsedMilliseconds;
                    frames = 0;
                    fpsClock.Restart();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Capture stopped with error: {ex.Message}");
        }
        finally
        {
            capture?.Dispose();
            _running = false;
        }
    }

    public void Stop()
    {
        _running = false;
        _thread?.Join(2000);
        _thread = null;
        Fps = 0;
    }

    public void Dispose()
    {
        Stop();
        _service.Dispose();
    }
}
