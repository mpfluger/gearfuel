using System.Runtime.InteropServices;

namespace Gearfuel;

/// <summary>
/// Every device on a box of its own, opened by clicking the tray icon, as Windows' own flyouts are: in the taskbar's
/// corner, closed by another click on the icon, a click elsewhere, or Esc.
/// </summary>
sealed partial class Flyout : Form
{
    IReadOnlyList<DeviceStatus> _devices = [];
    Timeline?[] _timelines = [];
    Tiles _layout = new(Size.Empty, 0, 0, 0, []);
    Rectangle _target;
    Point _icon;
    DateTimeOffset _now;
    // The open tile and the one with the keyboard's focus, by device, as the order can change while the card is open.
    string? _expanded, _focused;
    int _hovered = -1;
    // Focus shows once the keyboard is used, as in Windows, not after a click.
    bool _keyboard;
    Rectangle _plot;
    Reading? _pointed;
    readonly ToolTip _tooltip = new();
    long _openedAt;

    /// <summary>Each device's battery history, for its chart.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string, Timeline?> Timelines { get; set; } = _ => null;

    public Flyout()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        // Painted in one go from the card's image, so nothing paints a background first.
        SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        Text = "Gearfuel";
    }

    /// <summary>Open, or coming in.</summary>
    public bool IsOpen => Visible;

    /// <summary>When it was last closed, in <see cref="Environment.TickCount64"/>'s milliseconds.</summary>
    public long DismissedAt { get; private set; }

    protected override void Dispose(bool disposing)
    {
        if (_canvas != 0) DeleteObject(_canvas);
        if (disposing)
        {
            _tooltip.Dispose();
            _image?.Dispose();
            _chartTile?.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Windows' background shows through the card wherever its pixels let it.
        var whole = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(Handle, ref whole);
        if (!Style.Current.Rounded) return;
        const int cornerPreference = 33, round = 2;
        var preference = round;
        DwmSetWindowAttribute(Handle, cornerPreference, ref preference, sizeof(int));
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int toolWindow = 0x80, topmost = 0x8;
            var createParams = base.CreateParams;
            createParams.ExStyle |= toolWindow | topmost;
            return createParams;
        }
    }

    /// <summary>
    /// Where the card goes: in the corner where the taskbar meets the screen's edge, as Windows' flyouts do, at the end
    /// of the taskbar the icon is on, or by the icon itself when the taskbar hides itself.
    /// </summary>
    internal static Rectangle Place(Size size, Point icon, Rectangle screen, Rectangle workingArea, int gap)
    {
        var area = Rectangle.Inflate(workingArea, -gap, -gap);
        var right = area.Right - size.Width;
        var bottom = area.Bottom - size.Height;
        var (x, y) = workingArea == screen
            ? (icon.X - size.Width / 2, icon.Y - size.Height / 2) // a taskbar that hides itself
            : TaskbarEdge(screen, workingArea) switch
            {
                Edge.Top => (right, area.Top),
                Edge.Left => (area.Left, bottom),
                _ => (right, bottom),
            };
        return new Rectangle(Math.Clamp(x, area.Left, Math.Max(area.Left, right)), Math.Clamp(y, area.Top, Math.Max(area.Top, bottom)), size.Width, size.Height);
    }

    /// <summary>
    /// Opens the card by the tray icon, or, while it's open, shows the devices anew in place. It takes the focus, so
    /// screen readers read it, and a click elsewhere closes it.
    /// </summary>
    /// <param name="icon">The icon's center.</param>
    public void ShowNear(Point icon, IReadOnlyList<DeviceStatus> devices)
    {
        Fill(icon, devices);
        if (Visible) return;

        // Windows animates the card as it opens and closes, as it does any window, and only while its animations are on.
        Show();
        // Painted right away: until then, the card is all see-through.
        Update();
        Activate();
        // Windows shows a hidden window where it last was in the stack of windows, which can be behind windows
        // activated since, topmost or not; so it's put on top each time.
        const nint top = -1;
        const uint noSize = 0x1, noMove = 0x2, noActivate = 0x10;
        SetWindowPos(Handle, top, 0, 0, 0, 0, noSize | noMove | noActivate);
        // Windows lets an app take the focus only right after the user acts on it. Without the focus, a click
        // elsewhere couldn't close the card, so it closes now instead.
        if (GetForegroundWindow() == Handle) return;
        Diagnostics.Note("The card didn't get the focus, so it closed");
        Dismiss();
    }

    /// <summary>Puts the devices on the card, without showing it.</summary>
    internal void Fill(Point icon, IReadOnlyList<DeviceStatus> devices)
    {
        // Each time it opens, it opens as it was at first: every tile closed, and the first with the focus, as in
        // Windows' own flyouts; it shows once the keyboard is used.
        if (!Visible)
        {
            _expanded = null;
            _focused = devices.Count > 0 ? devices[0].Id : null;
            _hovered = -1;
            _keyboard = false;
            _pointed = null;
            _openedAt = Environment.TickCount64;
        }
        _icon = icon;
        _devices = devices;
        // Screen readers read the window's title as it opens.
        Text = devices.Count == 0 ? $"Gearfuel. {NoDevices}" : "Gearfuel. " + string.Join(". ", devices.Select(DeviceLine));
        Relayout();
    }

    /// <summary>Closes the card.</summary>
    public void Dismiss()
    {
        if (!Visible) return;
        DismissedAt = Environment.TickCount64;
        _tooltip.Hide(this);
        Hide();
    }

    /// <summary>Opens a device's chart, or closes it if open; one at a time.</summary>
    internal void Expand(string id)
    {
        if (Index(id) is not (>= 0 and var index) || _timelines[index] is null) return;
        _expanded = _expanded == id ? null : id;
        ShowReading(null);
        Relayout();
        AccessibilityNotifyClients(AccessibleEvents.StateChange, index);
        AutomationExpandedChanged(index, _layout.Expanded == index);
    }

    int Index(string? id) => id is null ? -1 : _devices.ToList().FindIndex(d => d.Id == id);

    // Sizes and draws the card anew, as when a tile opens, and puts it in place: it grows away from the taskbar.
    void Relayout()
    {
        _now = DateTimeOffset.Now;
        // A chart for each device with a day of history.
        _timelines = _devices.Select(d => d.NoLevel is null && Timelines(d.Id) is { } timeline && HistoryChart.Charted(timeline, _now) ? timeline : null).ToArray();
        var expanded = Index(_expanded);
        if (expanded < 0 || _timelines[expanded] is null)
        {
            _expanded = null;
            expanded = -1;
        }
        var style = Style.Current;
        using (var fonts = new Fonts(Scale, style))
        {
            _layout = Arrange(_devices, Scale, fonts.Measure, expanded, chevrons: _timelines.Any(t => t is not null));
            _plot = expanded < 0 ? Rectangle.Empty : Plot(ChartArea(Boxes(_layout, _devices.Count, Scale).ElementAt(expanded), Scale), fonts, Scale);
            Render(fonts, style);
        }
        var screen = Screen.FromPoint(_icon);
        _target = Place(_layout.Size, _icon, screen.Bounds, screen.WorkingArea, Scale(style.Gap100));
        Bounds = _target;
        Invalidate();
    }

    // Draws tiles anew as they are now, as when the pointer moves to another one; only those, as drawing the whole card
    // at high scaling takes a tenth of a second.
    void Redraw(params int[] tiles)
    {
        tiles = tiles.Where(i => i >= 0 && i < _devices.Count).Distinct().ToArray();
        if (tiles.Length == 0) return;
        var style = Style.Current;
        using (var fonts = new Fonts(Scale, style)) Render(fonts, style, tiles);
        Invalidate();
    }

    TileState State(int index)
    {
        var timeline = index < _timelines.Length ? _timelines[index] : null;
        return new(Hovered: index == _hovered,
            Focused: _keyboard && Index(_focused) == index,
            Expandable: timeline is not null,
            Chart: index == _layout.Expanded && timeline is not null ? new(timeline, _now, _pointed) : null);
    }

    /// <summary>The device's tile at a point on the card, or -1.</summary>
    internal static int TileAt(Tiles layout, int devices, Func<int, int> scale, Point point)
    {
        var i = 0;
        foreach (var box in Boxes(layout, devices, scale))
        {
            if (i < devices && box.Contains(point)) return i;
            i++;
        }
        return -1;
    }

    int TileAt(Point point) => TileAt(_layout, _devices.Count, Scale, point);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hovered = TileAt(e.Location);
        var pointed = PointedAt(e.Location);
        if (hovered == _hovered && pointed == _pointed) return;
        var changed = new List<int> { _hovered, hovered };
        _hovered = hovered;
        if (pointed != _pointed)
        {
            ShowReading(pointed);
            changed.Add(_layout.Expanded);
        }
        Redraw([.. changed]);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        // The tooltip coming up near the pointer counts as leaving, though the pointer is still over the card.
        if (Bounds.Contains(Cursor.Position)) return;
        var hovered = _hovered;
        _hovered = -1;
        ShowReading(null);
        Redraw(hovered, _layout.Expanded);
    }

    // A click anywhere on a tile opens or closes its chart: opening one grows the card away from the taskbar, which
    // leaves the chart, not the tile's top, under the pointer.
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left || TileAt(e.Location) is not (>= 0 and var index)) return;
        _focused = _devices[index].Id;
        _keyboard = false;
        Expand(_devices[index].Id);
    }

    // The reading nearest the pointer, over the open chart.
    Reading? PointedAt(Point point)
    {
        if (_layout.Expanded < 0 || _timelines[_layout.Expanded] is not { } timeline) return null;
        var area = Rectangle.FromLTRB(_plot.Left - Scale(6), _plot.Top - Scale(6), _plot.Right + Scale(6), _plot.Bottom + Scale(6));
        if (!area.Contains(point) || _plot.Width <= 0) return null;
        var start = HistoryChart.Start(timeline, _now);
        var at = start + (_now - start) * Math.Clamp((point.X - _plot.Left) / (double)_plot.Width, 0, 1);
        // Only a reading close by, side to side: where readings are a few pixels apart, as while a device is in use,
        // the pointer moves smoothly along them; across a stretch without any, it shows none.
        return HistoryChart.Nearest(timeline, start, at, (_now - start) * (Scale(Snap100) / (double)_plot.Width));
    }

    /// <summary>
    /// Where a reading's tooltip goes: centered above its dot, clear of it; below, if it would reach above a given top,
    /// as over the device's name.
    /// </summary>
    internal static Point TipAt(PointF dot, Size tip, int top, int gap)
    {
        var x = (int)Math.Round(dot.X) - tip.Width / 2;
        var above = (int)Math.Round(dot.Y) - gap - tip.Height;
        return new(x, above >= top ? above : (int)Math.Round(dot.Y) + gap);
    }

    // Shows a reading's tooltip by its dot, or hides it.
    void ShowReading(Reading? reading)
    {
        _pointed = reading;
        if (reading is not { } r || _layout.Expanded < 0)
        {
            _tooltip.Hide(this);
            return;
        }
        var device = _devices[_layout.Expanded];
        var before = _timelines[_layout.Expanded] is { } timeline ? HistoryChart.Before(timeline, r) : null;
        var text = HistoryChart.Describe(r, before, device.Approximate);
        // Windows' tooltip: its text, with a few pixels around it and a border.
        var size = TextRenderer.MeasureText(text, SystemFonts.StatusFont) + new Size(Scale(3), Scale(3)) * 2;
        var start = HistoryChart.Start(_timelines[_layout.Expanded]!, _now);
        // Clear of the tile's top row, with the device's name and values.
        var row = Boxes(_layout, _devices.Count, Scale).ElementAt(_layout.Expanded).Top + _layout.TileHeight;
        var place = TipAt(Dot(_plot, start, _now, r), size, row, Scale(10));
        _tooltip.Show(text, this, place.X, place.Y);
    }

    // Alt+F4 closes the card as Esc does, rather than destroying it for good.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.CloseReason != CloseReason.UserClosing) return;
        e.Cancel = true;
        Dismiss();
    }

    // A click elsewhere takes the focus away, which closes the card, as with Windows' flyouts.
    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Dismiss();
    }

    // Esc closes the card; Tab and the arrow keys move between tiles, and Enter or Space opens or closes one's chart.
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                Dismiss();
                return true;
            case Keys.Tab or Keys.Down:
                MoveFocus(1);
                return true;
            case Keys.Shift | Keys.Tab or Keys.Up:
                MoveFocus(-1);
                return true;
            // Not the Enter that opened the card from its icon, which can arrive here too.
            case Keys.Enter or Keys.Space when Index(_focused) >= 0 && Environment.TickCount64 - _openedAt > 400:
                _keyboard = true;
                Expand(_focused!);
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    void MoveFocus(int by)
    {
        if (_devices.Count == 0) return;
        var before = Index(_focused);
        var index = NextFocus(before, _devices.Count, by, shown: _keyboard);
        _focused = _devices[index].Id;
        _keyboard = true;
        Redraw(before, index);
        AccessibilityNotifyClients(AccessibleEvents.Focus, index);
        AutomationFocusChanged(index);
    }

    /// <summary>
    /// Where the focus goes from a tile, round from the last to the first: the first key shows it where it is, as it
    /// doesn't show until the keyboard is used.
    /// </summary>
    internal static int NextFocus(int index, int count, int by, bool shown) =>
        index < 0 ? (by > 0 ? 0 : count - 1) : !shown ? index : (index + by + count) % count;

    internal enum Edge { Bottom, Top, Left, Right }

    /// <summary>Which edge of the screen the taskbar is on, from the part of the screen it leaves free.</summary>
    internal static Edge TaskbarEdge(Rectangle screen, Rectangle workingArea) =>
        workingArea.Top > screen.Top ? Edge.Top
        : workingArea.Left > screen.Left ? Edge.Left
        : workingArea.Right < screen.Right ? Edge.Right
        : Edge.Bottom;

    int Scale(int pixels) => (int)Math.Round(pixels * DeviceDpi / 96f);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();
}
