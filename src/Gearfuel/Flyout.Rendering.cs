using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Gearfuel;

// Handing the card to Windows: drawn into an image whose pixels say how much of Windows' blurred background shows
// through, all of it around the boxes and a little through them, as in Action Center and Windows 11's flyouts; only the
// parts that change are drawn again.
unsafe sealed partial class Flyout
{
    // The card's image, as Windows takes it: each pixel says how much of the background behind shows through.
    nint _canvas;
    Size _canvasSize;
    // The card's image as last drawn, so a change to one tile redraws just that tile.
    Bitmap? _image;
    bool _imageSeeThrough;

    // Windows 11 has a background of its own for flyouts, see-through and blurred, from version 22H2.
    static readonly bool SystemBackdrop = Environment.OSVersion.Version.Build >= 22621;

    // Windows 11's own flyouts lay their color over that blur, mostly covering it: its background gives other apps the
    // blur alone, which a light window behind washes out, and on some PCs only a flat gray. So the card lays that color
    // itself, as much as Windows' flyouts do (96% on dark, 85% on light): it looks like them either way.
    static Color Tint => SystemBackdrop ? Color.FromArgb(Theme.IsLight ? 0xD9 : 0xF5, Theme.Card) : Color.Transparent;

    // What's behind a box drawn to show through, over black and over white: the tint over each.
    static Color Behind(Color backdrop) => Theme.Over(Tint, backdrop);

    // The open tile as drawn without a reading pointed at, so pointing along its chart only draws the reading's guide
    // and dot over it, not the whole tile twice.
    sealed record ChartTile(object Key, Bitmap Whole, Bitmap Over, Bitmap? OverWhite) : IDisposable
    {
        public void Dispose()
        {
            Whole.Dispose();
            if (Over != Whole) Over.Dispose();
            OverWhite?.Dispose();
        }
    }

    ChartTile? _chartTile;

    // The open tile as last put on the canvas, so a move of the pointer only changes the band its chart is in.
    object? _chartTileShown;

    /// <returns>The part of the canvas that changed.</returns>
    Rectangle RenderChartTile(Bitmap canvas, int index, Rectangle tile, DeviceStatus device, TileState state, Chart chart, Color overlay, bool seeThrough, Fonts fonts, Style style)
    {
        var plain = state with { Chart = chart with { Pointed = null } };
        var key = (index, plain, tile.Size, overlay, seeThrough, style);
        if (_chartTile is not { } drawn || !drawn.Key.Equals(key))
        {
            _chartTile?.Dispose();
            if (seeThrough)
            {
                var overBlack = DrawBox(device, plain, tile.Size, Behind(Color.Black), Theme.Over(overlay, Behind(Color.Black)), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
                var overWhite = DrawBox(device, plain, tile.Size, Behind(Color.White), Theme.Over(overlay, Behind(Color.White)), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
                var whole = new Bitmap(tile.Width, tile.Height, PixelFormat.Format32bppArgb);
                Combine(whole, Point.Empty, overBlack, overWhite);
                drawn = new(key, whole, overBlack, overWhite);
            }
            else
            {
                var box = DrawBox(device, plain, tile.Size, Theme.Card, Theme.Over(overlay, Theme.Card), fonts, style, System.Drawing.Text.TextRenderingHint.ClearTypeGridFit);
                drawn = new(key, box, box, null);
            }
            _chartTile = drawn;
        }
        Copy(canvas, tile.Location, drawn.Whole);
        // Just the band the guide and dot are in changes as the pointer moves.
        var plot = Plot(ChartArea(new Rectangle(Point.Empty, tile.Size), Scale), fonts, Scale);
        var band = Rectangle.Intersect(Rectangle.Inflate(plot, Scale(8), Scale(8)), new Rectangle(Point.Empty, tile.Size));
        var changed = Equals(_chartTileShown, key) ? new Rectangle(tile.X + band.X, tile.Y + band.Y, band.Width, band.Height) : tile;
        _chartTileShown = key;
        if (chart.Pointed is not { } pointed) return changed;

        var start = HistoryChart.Start(chart.Timeline, chart.Now);
        Bitmap Pointed(Bitmap from)
        {
            var part = from.Clone(band, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(part);
            g.TranslateTransform(-band.X, -band.Y);
            DrawPointed(g, plot, start, chart.Now, pointed, Scale, style);
            return part;
        }
        var at = new Point(tile.X + band.X, tile.Y + band.Y);
        using var over = Pointed(drawn.Over);
        if (drawn.OverWhite is null)
        {
            Copy(canvas, at, over);
            return changed;
        }
        using var overWhitePart = Pointed(drawn.OverWhite);
        Combine(canvas, at, over, overWhitePart);
        return changed;
    }

    nint _canvasBits;

    // Hands the canvas to Windows, or the parts of it that changed: in its own bitmap, kept from one drawing to the
    // next, with each pixel's color multiplied by how solid it is, as Windows wants it.
    /// <summary>What Windows was last given to show, for tests.</summary>
    internal byte[] Published() => new ReadOnlySpan<byte>((void*)_canvasBits, _canvasSize.Width * _canvasSize.Height * 4).ToArray();

    /// <summary>Draws the whole card anew, with nothing kept from before, for tests: the same as drawing only what changed.</summary>
    internal void RenderWhole()
    {
        _chartTile?.Dispose();
        _chartTile = null;
        _image?.Dispose();
        _image = null;
        var style = Style.Current;
        using var fonts = new Fonts(Scale, style);
        Render(fonts, style);
    }

    void Publish(Bitmap canvas, List<Rectangle> changed)
    {
        var whole = new Rectangle(Point.Empty, canvas.Size);
        if (_canvas == 0 || _canvasSize != canvas.Size)
        {
            if (_canvas != 0) DeleteObject(_canvas);
            var header = new BitmapInfoHeader { Size = sizeof(BitmapInfoHeader), Width = canvas.Width, Height = -canvas.Height, Planes = 1, BitCount = 32 };
            _canvas = CreateDIBSection(0, header, 0, out _canvasBits, 0, 0);
            if (_canvas == 0) throw new System.ComponentModel.Win32Exception();
            _canvasSize = canvas.Size;
            changed = [whole];
        }
        GdiFlush();
        foreach (var part in changed.Select(c => Rectangle.Intersect(c, whole)).Where(c => !c.IsEmpty))
        {
            var source = canvas.LockBits(part, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (var y = 0; y < part.Height; y++)
                {
                    var s = (byte*)source.Scan0 + y * source.Stride;
                    var t = (byte*)_canvasBits + ((part.Y + y) * canvas.Width + part.X) * 4;
                    for (var x = 0; x < part.Width; x++, s += 4, t += 4)
                    {
                        var alpha = s[3];
                        t[0] = (byte)((s[0] * alpha + 127) / 255);
                        t[1] = (byte)((s[1] * alpha + 127) / 255);
                        t[2] = (byte)((s[2] * alpha + 127) / 255);
                        t[3] = alpha;
                    }
                }
            }
            finally
            {
                canvas.UnlockBits(source);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ColorsUsed, ColorsImportant;
    }

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint CreateDIBSection(nint dc, in BitmapInfoHeader header, uint usage, out nint bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GdiFlush();

    /// <summary>Puts an image into the canvas as it is, pixel for pixel, see-through parts included.</summary>
    internal static void Copy(Bitmap canvas, Point at, Bitmap image)
    {
        var size = image.Size;
        var source = image.LockBits(new(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var target = canvas.LockBits(new(at, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < size.Height; y++)
                Buffer.MemoryCopy((byte*)source.Scan0 + y * source.Stride, (byte*)target.Scan0 + y * target.Stride, size.Width * 4, size.Width * 4);
        }
        finally
        {
            image.UnlockBits(source);
            canvas.UnlockBits(target);
        }
    }

    // Draws the card, or just the given tiles over it as last drawn.
    void Render(Fonts fonts, Style style, int[]? only = null)
    {
        // While transparency effects are off, the background is turned off and the card drawn solid, in Windows' own
        // card colors, rather than in whatever Windows shows instead of its background then.
        var seeThrough = !Theme.HighContrast && Theme.Transparency;
        var changed = new List<Rectangle>();
        if (only is null || _image is null || _image.Size != _layout.Size || _imageSeeThrough != seeThrough)
        {
            changed.Add(new Rectangle(Point.Empty, _layout.Size));
            _chartTileShown = null;
            only = null;
            _image?.Dispose();
            _image = new Bitmap(_layout.Size.Width, _layout.Size.Height, PixelFormat.Format32bppArgb);
            _imageSeeThrough = seeThrough;
            using var g = Graphics.FromImage(_image);
            g.Clear(seeThrough ? Tint : Theme.Card);
        }
        var canvas = _image;
        var i = -1;
        foreach (var tile in Boxes(_layout, _devices.Count, Scale))
        {
            i++;
            if (only is not null && !only.Contains(i)) continue;
            var state = i < _devices.Count ? State(i) : null;
            var device = i < _devices.Count ? _devices[i] : null;
            // A tile that opens lights up under the pointer, as Windows' own do.
            var overlay = state is { Hovered: true, Expandable: true } ? Theme.TileHoverOverlay : Theme.TileOverlay;
            if (device is not null && state?.Chart is { } chart)
            {
                changed.Add(RenderChartTile(canvas, i, tile, device, state, chart, overlay, seeThrough, fonts, style));
                continue;
            }
            changed.Add(tile);
            if (!seeThrough)
            {
                using var box = DrawBox(device, state, tile.Size, Theme.Card, Theme.Over(overlay, Theme.Card), fonts, style, System.Drawing.Text.TextRenderingHint.ClearTypeGridFit);
                using var g = Graphics.FromImage(canvas);
                g.DrawImageUnscaled(box, tile.Location);
                continue;
            }
            // A box that shows through can't be drawn as such with smoothed text; drawn over black and over white
            // instead, how much the two differ says how much of each pixel shows through.
            using var overBlack = DrawBox(device, state, tile.Size, Behind(Color.Black), Theme.Over(overlay, Behind(Color.Black)), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
            using var overWhite = DrawBox(device, state, tile.Size, Behind(Color.White), Theme.Over(overlay, Behind(Color.White)), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
            Combine(canvas, tile.Location, overBlack, overWhite);
        }
        Publish(canvas, changed);
        Backdrop(seeThrough);
    }

    // A device's box, drawn on an image of what's behind it: outside its rounded corners, that shows.
    Bitmap DrawBox(DeviceStatus? device, TileState? state, Size size, Color behind, Color color, Fonts fonts, Style style, System.Drawing.Text.TextRenderingHint text)
    {
        var box = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(box);
        g.TextRenderingHint = text;
        g.Clear(behind);
        DrawBox(g, device, new Rectangle(Point.Empty, size), _layout, fonts, Scale, style with { Box = color }, state);
        return box;
    }

    /// <summary>
    /// Puts into the canvas, at a given place, an image that shows through: drawn over black, each pixel is its color
    /// times how solid it is; over white, it's lighter by how much shows through.
    /// </summary>
    internal static void Combine(Bitmap canvas, Point at, Bitmap overBlack, Bitmap overWhite)
    {
        var size = overBlack.Size;
        var black = overBlack.LockBits(new(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var white = overWhite.LockBits(new(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var target = canvas.LockBits(new(at, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < size.Height; y++)
            {
                var k = (byte*)black.Scan0 + y * black.Stride;
                var w = (byte*)white.Scan0 + y * white.Stride;
                var t = (byte*)target.Scan0 + y * target.Stride;
                for (var x = 0; x < size.Width; x++, k += 3, w += 3, t += 4)
                {
                    var shows = (w[0] - k[0] + w[1] - k[1] + w[2] - k[2]) / 3;
                    var alpha = Math.Clamp(255 - shows, 0, 255);
                    for (var c = 0; c < 3; c++) t[c] = alpha == 0 ? (byte)0 : (byte)Math.Min(255, k[c] * 255 / alpha);
                    t[3] = (byte)alpha;
                }
            }
        }
        finally
        {
            overBlack.UnlockBits(black);
            overWhite.UnlockBits(white);
            canvas.UnlockBits(target);
        }
    }

    // Windows' blurred background behind the card, light or dark with the taskbar: Windows 11's own for flyouts, or on
    // Windows 10 Action Center's, through an undocumented call that's the only way there; acrylic from version 1803, a
    // plain blur before.
    void Backdrop(bool seeThrough)
    {
        const int immersiveDarkMode = 20, systemBackdropType = 38, transientWindow = 3;
        var dark = Theme.IsLight ? 0 : 1;
        DwmSetWindowAttribute(Handle, immersiveDarkMode, ref dark, sizeof(int));
        if (SystemBackdrop)
        {
            const int noBackdrop = 1;
            var type = seeThrough ? transientWindow : noBackdrop;
            DwmSetWindowAttribute(Handle, systemBackdropType, ref type, sizeof(int));
            return;
        }
        const int accentPolicy = 19, blur = 3, acrylic = 4, none = 0;
        var tint = Theme.Card;
        var accent = new AccentPolicy
        {
            State = !seeThrough ? none : Environment.OSVersion.Version.Build >= 17134 ? acrylic : blur,
            // Alpha, blue, green, red: Action Center's tint, mostly covering what's behind.
            Color = 0xDFu << 24 | (uint)tint.B << 16 | (uint)tint.G << 8 | tint.R,
        };
        var data = new CompositionAttribute { Attribute = accentPolicy, Data = (nint)(&accent), Size = sizeof(AccentPolicy) };
        SetWindowCompositionAttribute(Handle, ref data);
    }

    // Nothing to paint first: the image covers the whole card.
    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    // Copied as is, with how much shows through each pixel, which drawing on the window otherwise loses.
    protected override void OnPaint(PaintEventArgs e)
    {
        if (_canvas == 0) return;
        var window = e.Graphics.GetHdc();
        var memory = CreateCompatibleDC(window);
        var previous = SelectObject(memory, _canvas);
        try
        {
            const int sourceCopy = 0xCC0020;
            BitBlt(window, 0, 0, _canvasSize.Width, _canvasSize.Height, memory, 0, 0, sourceCopy);
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteDC(memory);
            e.Graphics.ReleaseHdc(window);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AccentPolicy
    {
        public int State, Flags;
        public uint Color;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CompositionAttribute
    {
        public int Attribute;
        public nint Data;
        public int Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowCompositionAttribute(nint window, ref CompositionAttribute data);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(nint window, ref Margins margins);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, int operation);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint dc, nint obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint obj);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
