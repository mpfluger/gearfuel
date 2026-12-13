using System.Runtime.InteropServices;

namespace Gearfuel;

/// <summary>The list of all devices, shown while the pointer rests on the tray icon.</summary>
sealed partial class HoverCard : Form
{
    // Windows 11 rounds its popups' corners and draws their border; Windows 10's are square, with a drawn border.
    static readonly bool RoundsCorners = Environment.OSVersion.Version.Build >= 22000;

    // Layout in pixels at 100% scaling.
    const int Padding100 = 10, HeaderHeight100 = 18, RowHeight100 = 26, Marker100 = 16, Gap100 = 10;
    // The name column is as wide as the longest name, up to this; the others are as wide as their longest values.
    const int MaxName100 = 220, PercentColumn100 = 40, TimeColumn100 = 76, PaceColumn100 = 70;
    const string NoDevices = "No devices with a battery found";
    // Beyond this, how long a device lasts no longer matters for when to charge it.
    static readonly TimeSpan MaxPace = TimeSpan.FromDays(12 * 7);

    const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;

    IReadOnlyList<DeviceStatus> _devices = [];
    Columns _layout;

    /// <summary>Where each column starts, in pixels for the card's monitor.</summary>
    internal readonly record struct Columns(Size Size, int NameX, int NameWidth, int PercentX, int TimeX, int PaceX, bool ShowsPace);

    public HoverCard()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
    }

    // Shown on top without taking focus from the app in use.
    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!RoundsCorners) return;
        const int cornerPreference = 33, round = 2;
        var preference = round;
        DwmSetWindowAttribute(Handle, cornerPreference, ref preference, sizeof(int));
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int toolWindow = 0x80, topmost = 0x8, noActivate = 0x8000000;
            var createParams = base.CreateParams;
            createParams.ExStyle |= toolWindow | topmost | noActivate;
            return createParams;
        }
    }

    /// <summary>Shows the devices next to the pointer, on the side of the taskbar facing the screen.</summary>
    /// <param name="showsPace">Whether to show how long each device lasts at its usual use.</param>
    public void ShowNear(Point pointer, IReadOnlyList<DeviceStatus> devices, bool showsPace)
    {
        _devices = devices;
        using (var font = CardFont())
            _layout = Arrange(devices, showsPace, Scale, text => TextRenderer.MeasureText(text, font, Size.Empty, Line).Width);
        var size = _layout.Size;
        var area = Screen.FromPoint(pointer).WorkingArea;
        var margin = Scale(8);
        var x = Math.Clamp(pointer.X - size.Width / 2, area.Left + margin, area.Right - size.Width - margin);
        var y = Math.Clamp(pointer.Y - size.Height / 2, area.Top + margin, area.Bottom - size.Height - margin);
        Bounds = new Rectangle(new Point(x, y), size);
        if (!Visible) Show();
        // Windows shows a hidden window where it last was in the stack of windows, which can be behind windows
        // activated since, topmost or not; so it's put on top each time.
        const nint top = -1;
        const uint noSize = 0x1, noMove = 0x2, noActivate = 0x10;
        SetWindowPos(Handle, top, 0, 0, 0, 0, noSize | noMove | noActivate);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using var font = CardFont();
        g.Clear(Theme.Background);
        if (!RoundsCorners)
        {
            using var border = new Pen(Theme.Border);
            g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }

        int padding = Scale(Padding100), header = Scale(HeaderHeight100), rowHeight = Scale(RowHeight100), marker = Scale(Marker100);
        int percentWidth = Scale(PercentColumn100), timeWidth = Scale(TimeColumn100), paceWidth = Scale(PaceColumn100);
        var (_, nameX, nameWidth, percentX, timeX, paceX, showsPace) = _layout;

        if (_devices.Count == 0)
        {
            TextRenderer.DrawText(g, NoDevices, font, new Rectangle(padding, padding, Width - 2 * padding, rowHeight), Theme.SecondaryText, Line);
            return;
        }

        // The time columns name what they count once, rather than on every row.
        using (var small = new Font("Segoe UI", Scale(11), GraphicsUnit.Pixel))
        {
            TextRenderer.DrawText(g, "use left", small, new Rectangle(timeX, padding, timeWidth, header), Theme.SecondaryText, Line | TextFormatFlags.Right);
            if (showsPace) TextRenderer.DrawText(g, "at your pace", small, new Rectangle(paceX, padding, paceWidth, header), Theme.SecondaryText, Line | TextFormatFlags.Right);
        }

        for (var i = 0; i < _devices.Count; i++)
        {
            var device = _devices[i];
            var y = padding + header + i * rowHeight;
            // The same ring as in the tray icon, for every device: its level, in its color.
            RingIcon.Draw(g, new RectangleF(padding, y + (rowHeight - marker) / 2f, marker, marker), RingIcon.For(device), inner: null);

            // The ring says a device is low; red text says why: its level, its time left, or both.
            var textColor = device.Unreachable ? Theme.SecondaryText : Theme.Text;
            var levelColor = device.Charging || device.LowLevel ? Theme.For(device.Tone) : textColor;
            var timeColor = device.LowTime ? Theme.For(device.Tone) : Theme.SecondaryText;
            TextRenderer.DrawText(g, device.Name, font, new Rectangle(nameX, y, nameWidth, rowHeight), textColor, Line | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, device.Level, font, new Rectangle(percentX, y, percentWidth, rowHeight), levelColor, Line | TextFormatFlags.Right);
            TextRenderer.DrawText(g, TimeColumn(device), font, new Rectangle(timeX, y, timeWidth, rowHeight), timeColor, Line | TextFormatFlags.Right);
            // Never red: the hours of use alone decide when a device needs charging.
            if (showsPace) TextRenderer.DrawText(g, PaceColumn(device), font, new Rectangle(paceX, y, paceWidth, rowHeight), Theme.SecondaryText, Line | TextFormatFlags.Right);
        }
    }

    /// <summary>
    /// Sizes the card to what it shows: the name column fits the longest name, up to a limit, and the pace column is
    /// there only once a device has a pace. Painting uses the same positions.
    /// </summary>
    /// <param name="scale">From pixels at 100% to pixels on the card's monitor.</param>
    /// <param name="measure">A text's width in the card's font.</param>
    internal static Columns Arrange(IReadOnlyList<DeviceStatus> devices, bool showsPace, Func<int, int> scale, Func<string, int> measure)
    {
        var padding = scale(Padding100);
        if (devices.Count == 0)
            return new(new(padding + measure(NoDevices) + padding, padding + scale(RowHeight100) + padding), padding, measure(NoDevices), 0, 0, 0, false);

        var shows = ShowsPaceColumn(devices, showsPace);
        var gap = scale(Gap100);
        var nameX = padding + scale(Marker100) + gap;
        var nameWidth = Math.Min(devices.Max(d => measure(d.Name)), scale(MaxName100));
        var percentX = nameX + nameWidth + gap;
        var timeX = percentX + scale(PercentColumn100) + gap;
        var paceX = timeX + scale(TimeColumn100) + gap;
        var width = (shows ? paceX + scale(PaceColumn100) : timeX + scale(TimeColumn100)) + padding;
        var height = padding + scale(HeaderHeight100) + devices.Count * scale(RowHeight100) + padding;
        return new(new(width, height), nameX, nameWidth, percentX, timeX, paceX, shows);
    }

    // Sized in pixels for this window's monitor; points would follow the system DPI instead.
    Font CardFont() => new("Segoe UI", Scale(12), GraphicsUnit.Pixel);

    internal static string TimeColumn(DeviceStatus device) => device switch
    {
        { Charging: true, Percent: >= 100 } => "full",
        { TimeLeft: null } => "learning…", // until the forecast has enough history
        { TimeLeft: { } left, Charging: true } => $"full in {TimeText.Short(left.Duration)}",
        // A floor only says "plenty" beyond a point, and stays short that way.
        { TimeLeft: { AtLeast: true } left } => $"{TimeText.Hours(TimeSpan.FromHours(Math.Min(left.Duration.TotalHours, 100)))}+",
        { TimeLeft: { } left } => TimeText.Hours(left.Duration),
    };

    /// <summary>Once a device has a pace to show: an empty column would only take room from the names.</summary>
    internal static bool ShowsPaceColumn(IReadOnlyList<DeviceStatus> devices, bool chosen) =>
        chosen && devices.Any(d => d.AtYourPace is not null);

    /// <summary>Blank while charging, and until the device has been used on a whole day.</summary>
    internal static string PaceColumn(DeviceStatus device) => device.AtYourPace switch
    {
        { } pace when pace.Duration > MaxPace => $"{TimeText.Short(MaxPace)}+",
        { AtLeast: true } pace => $"{TimeText.Short(pace.Duration)}+",
        { } pace => TimeText.Short(pace.Duration),
        null => "",
    };

    int Scale(int pixels) => (int)Math.Round(pixels * DeviceDpi / 96f);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
