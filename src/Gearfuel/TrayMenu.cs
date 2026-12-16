using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Gearfuel;

/// <param name="Click">Runs after the menu has closed.</param>
sealed record TrayMenuItem(string Text, Action? Click = null, char? Icon = null, bool Checked = false, IReadOnlyList<TrayMenuItem>? Submenu = null)
{
    public static readonly TrayMenuItem Separator = new("");

    public bool IsSeparator => Text.Length == 0;
}

/// <summary>
/// The tray icon's menu: a native Windows menu whose items Gearfuel draws to the measurements and colors of the
/// taskbar's own menus, as Explorer does, on Windows 10 and Windows 11 alike: Windows' plain menu for apps is more
/// cramped than either. Windows still provides the frame, shadow, rounded corners and keyboard handling.
/// </summary>
sealed unsafe partial class TrayMenu : NativeWindow, IDisposable
{
    public const char ExitIcon = (char)0xE711; // Segoe icon font: Cancel
    const char CheckIcon = (char)0xE73E, SubmenuIcon = (char)0xE76C; // CheckMark, ChevronRight

    /// <summary>
    /// The taskbar menus' measurements, in pixels at 100% scaling, from the menu's frame in. Icons and check marks are
    /// centered in a column at the left; a submenu's chevron ends <paramref name="ChevronInset"/> from the right.
    /// </summary>
    /// <param name="HoverInset">How far in from the row's sides the highlight under the pointer is.</param>
    internal sealed record Metrics(int RowHeight, int SeparatorHeight, int TextIndent, int IconColumn, int RightPadding, int TopPadding, int BottomPadding,
        int MinWidth, string Font, float TextSize, float IconSize, int SeparatorInset, int HoverInset, int HoverRadius, int ChevronInset)
    {
        // Measured from Windows 10's taskbar menu: square rows across the whole menu, text in Segoe UI at 12 px.
        public static readonly Metrics Windows10 = new(RowHeight: 32, SeparatorHeight: 9, TextIndent: 28, IconColumn: 32, RightPadding: 24, TopPadding: 4, BottomPadding: 8,
            MinWidth: 180, Font: "Segoe UI", TextSize: 12, IconSize: 14, SeparatorInset: 8, HoverInset: 0, HoverRadius: 0, ChevronInset: 8);

        // Measured from Windows 11's taskbar menus: icons 16 px wide centered 22 px in, text 43 px in, in Segoe UI
        // Variable at 14 px, rows 31 px apart, separators across the whole menu, 17 px after the longest text; a
        // highlight inset with rounded corners. Less what Windows' frame takes.
        public static readonly Metrics Windows11 = new(RowHeight: 31, SeparatorHeight: 5, TextIndent: 37, IconColumn: 39, RightPadding: 14, TopPadding: 0, BottomPadding: 1,
            MinWidth: 0, Font: Theme.TextFont, TextSize: 14, IconSize: 16, SeparatorInset: 0, HoverInset: 2, HoverRadius: 4, ChevronInset: 12);

        public static Metrics Current => Theme.Windows11 ? Windows11 : Windows10;
    }

    Metrics _metrics = Metrics.Current;

    // Every item of the open menu and its submenus. An item's index here is in its item data in measure and draw
    // messages, and its index + 1 is its command id.
    readonly List<(TrayMenuItem Item, IReadOnlyList<TrayMenuItem> Siblings, int Position)> _entries = [];
    readonly List<nint> _itemData = [];
    // The items of each open menu and submenu, by its handle.
    readonly Dictionary<nint, IReadOnlyList<TrayMenuItem>> _menus = [];
    nint _background;

    public TrayMenu() => CreateHandle(new CreateParams());

    public void Show(Point at, IReadOnlyList<TrayMenuItem> items)
    {
        _entries.Clear();
        _metrics = Metrics.Current;
        // Sized for the screen it opens on, as scaled now: Gearfuel's own window keeps the scaling it was made with.
        if (GetDpiForMonitor(MonitorFromPoint((long)at.Y << 32 | (uint)at.X, MonitorDefaultToNearest), 0, out _dpi, out _) < 0) _dpi = GetDpiForSystem();
        _background = CreateSolidBrush(ColorTranslator.ToWin32(Theme.Background));
        var menu = Build(items);
        var rounding = RoundMenus();
        int command;
        try
        {
            MatchTaskbarTheme();
            // Both as the TrackPopupMenu documentation prescribes for notification icons: without them,
            // the menu doesn't close when clicking elsewhere.
            SetForegroundWindow(Handle);
            var screen = Screen.FromPoint(at);
            var opensUpward = at.Y > screen.Bounds.Top + screen.Bounds.Height / 2;
            var (x, y, align) = (at.X, at.Y, opensUpward ? TpmBottomAlign : 0);
            // Windows 11's own menus for the taskbar's icons open above it, centered on the icon, and as far from the
            // taskbar and the screen's edges as its flyouts: so does Gearfuel's there. Windows 10's open at the pointer.
            if (Theme.Windows11 && at.Y >= screen.WorkingArea.Bottom)
            {
                var gap = S(12);
                var half = RowWidth(items) / 2;
                var area = screen.WorkingArea;
                (x, y, align) = (Math.Clamp(at.X, area.Left + gap + half, Math.Max(area.Left + gap + half, area.Right - gap - half)), area.Bottom - gap, TpmBottomAlign | TpmCenterAlign);
            }
            command = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton | align, x, y, Handle, 0);
            PostMessageW(Handle, WmNull, 0, 0);
        }
        finally
        {
            if (rounding != 0) UnhookWindowsHookEx(rounding);
            Destroy(menu);
            DeleteObject(_background);
        }
        if (command > 0) _entries[command - 1].Item.Click?.Invoke();
    }

    // Windows 11 rounds its menus' corners, but not those of a menu whose items an app draws, and gives those a light
    // gray border. So Gearfuel asks Windows for the taskbar menus' corners and a border like theirs, their translucent
    // edge over the menu's color, as each of its menu windows is created, before it shows, and again once it shows, in
    // case Windows only takes the request then. Windows then draws the menu's shadow rounded too, so the square one
    // menus have otherwise is turned off.
    static bool RoundsMenus => Theme.Windows11 && !Theme.HighContrast;

    static nint RoundMenus() =>
        RoundsMenus ? SetWindowsHookExW(WhCbt, (nint)(delegate* unmanaged<int, nint, nint, nint>)&OnWindowEvent, 0, GetCurrentThreadId()) : 0;

    [UnmanagedCallersOnly]
    static nint OnWindowEvent(int code, nint wParam, nint lParam)
    {
        const int created = 3;
        // An exception can't leave a function Windows calls directly: it would end Gearfuel on the spot.
        try
        {
            if (code == created) Round(wParam);
        }
        catch (Exception e)
        {
            Diagnostics.Note($"The menu couldn't be rounded: {e.Message}");
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    static void Round(nint window)
    {
        const int classAtom = -32, menuClass = 0x8000, cornerPreference = 33, round = 2, borderColor = 34, classStyle = -26, dropShadow = 0x20000;
        if (GetClassLongPtrW(window, classAtom) != menuClass) return;
        var corners = round;
        if (DwmSetWindowAttribute(window, cornerPreference, ref corners, sizeof(int)) < 0) return;
        var border = ColorTranslator.ToWin32(Theme.IsLight ? Color.FromArgb(0xEA, 0xEA, 0xEA) : Color.FromArgb(0x1A, 0x1A, 0x1A));
        DwmSetWindowAttribute(window, borderColor, ref border, sizeof(int));
        var style = GetClassLongPtrW(window, classStyle);
        if ((style & dropShadow) != 0) SetClassLongPtrW(window, classStyle, style & ~dropShadow);
    }

    /// <summary>
    /// The item a typed letter picks, as in Windows' own menus, which pick by an item's first letter: the only item
    /// starting with it is chosen; with several, the next one after <paramref name="current"/> is highlighted.
    /// </summary>
    internal static (int Position, bool Choose)? ItemForLetter(IReadOnlyList<TrayMenuItem> items, char letter, int current)
    {
        var matches = Enumerable.Range(0, items.Count)
            .Where(i => !items[i].IsSeparator && char.ToUpperInvariant(items[i].Text[0]) == char.ToUpperInvariant(letter))
            .ToList();
        return matches.Count switch
        {
            0 => null,
            1 => (matches[0], true),
            _ => (matches.FirstOrDefault(i => i > current, matches[0]), false),
        };
    }

    nint MenuChar(char letter, nint menu)
    {
        const uint byPosition = 0x400, highlighted = 0x80;
        const int ignore = 0, execute = 2, select = 3;
        if (!_menus.TryGetValue(menu, out var items)) return ignore;
        var current = Enumerable.Range(0, items.Count).FirstOrDefault(i => (GetMenuState(menu, (uint)i, byPosition) & highlighted) != 0, -1);
        return ItemForLetter(items, letter, current) is { } match ? (nint)(((match.Choose ? execute : select) << 16) | match.Position) : ignore;
    }

    internal nint Build(IReadOnlyList<TrayMenuItem> items)
    {
        var menu = CreatePopupMenu();
        for (var position = 0; position < items.Count; position++)
        {
            var item = items[position];
            var index = _entries.Count;
            _entries.Add((item, items, position));
            var flags = (item.IsSeparator ? MfSeparator : 0) | (item.Checked ? MfChecked : 0) | (item.Submenu is null ? 0 : MfPopup);
            var id = item.Submenu is { } submenu ? Build(submenu) : index + 1;
            AppendMenuW(menu, flags | MfOwnerDraw, id, Describe(item, index));
        }
        _menus[menu] = items;
        // Paints the frame's inner padding in the same color as the items.
        var info = new MenuInfo { Size = sizeof(MenuInfo), Mask = MimBackground, Background = _background };
        SetMenuInfo(menu, ref info);
        return menu;
    }

    // An owner-drawn item has no text of its own, so screen readers find its name in its item data, which starts with
    // this signature, then the name; Gearfuel adds the item's index after that.
    nint Describe(TrayMenuItem item, int index)
    {
        var data = (ItemData*)NativeMemory.AllocZeroed((nuint)(sizeof(ItemData) + (item.Text.Length + 1) * sizeof(char)));
        _itemData.Add((nint)data);
        data->Signature = MsaaMenuSignature;
        data->TextLength = item.Text.Length;
        data->Text = (char*)(data + 1);
        item.Text.AsSpan().CopyTo(new Span<char>(data->Text, item.Text.Length));
        data->Index = index;
        return (nint)data;
    }

    static int IndexOf(nint itemData) => ((ItemData*)itemData)->Index;

    internal void Destroy(nint menu)
    {
        DestroyMenu(menu); // and its submenus
        foreach (var data in _itemData) NativeMemory.Free((void*)data);
        _itemData.Clear();
        _menus.Clear();
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WmMeasureItem:
                Measure((MeasureItem*)m.LParam);
                m.Result = 1;
                return;
            case WmDrawItem:
                var draw = (DrawItem*)m.LParam;
                Draw(draw);
                // Windows draws a small triangle over submenu items after this; clipping the whole item away
                // keeps the chevron drawn here, like the taskbar menu's.
                if (_entries[IndexOf(draw->ItemData)].Item.Submenu is not null)
                    _ = ExcludeClipRect(draw->Dc, draw->Item.Left, draw->Item.Top, draw->Item.Right, draw->Item.Bottom);
                m.Result = 1;
                return;
            // Owner-drawn items have no text Windows could match typed letters with.
            case WmMenuChar:
                m.Result = MenuChar((char)(m.WParam & 0xFFFF), m.LParam);
                return;
            case WmEnterIdle when m.WParam == MsgfMenu && RoundsMenus:
                Round(m.LParam);
                break;
        }
        base.WndProc(ref m);
    }

    uint _dpi = 96;

    float Scale => _dpi / 96f;

    int S(float pixels) => (int)Math.Round(pixels * Scale);

    Font CreateFont() => new(_metrics.Font, _metrics.TextSize * Scale, GraphicsUnit.Pixel);

    // The first and last rows of each menu carry its top and bottom padding.
    (int Top, int Bottom) EdgePadding(int index)
    {
        var (_, siblings, position) = _entries[index];
        return (position == 0 ? S(_metrics.TopPadding) : 0, position == siblings.Count - 1 ? S(_metrics.BottomPadding) : 0);
    }

    void Measure(MeasureItem* measure)
    {
        var index = IndexOf(measure->ItemData);
        var (item, siblings, _) = _entries[index];
        // Windows adds room for a check mark, less a pixel, to every owner-drawn item's width; take it back.
        measure->ItemWidth = (uint)Math.Max(S(_metrics.MinWidth), RowWidth(siblings) - (GetSystemMetricsForDpi(SmCxMenuCheck, _dpi) - 1));
        var (top, bottom) = EdgePadding(index);
        measure->ItemHeight = (uint)(S(item.IsSeparator ? _metrics.SeparatorHeight : _metrics.RowHeight) + top + bottom);
    }

    // A menu's rows as wide as its longest text needs, with the indent and padding: the menu's width, but for Windows
    // 10's least width.
    int RowWidth(IReadOnlyList<TrayMenuItem> items)
    {
        using var font = CreateFont();
        return S(_metrics.TextIndent) + items.Max(i => TextRenderer.MeasureText(i.Text, font, Size.Empty, TextFormatFlags.NoPrefix).Width) + S(_metrics.RightPadding);
    }

    void Draw(DrawItem* draw)
    {
        var index = IndexOf(draw->ItemData);
        var item = _entries[index].Item;
        using var g = Graphics.FromHdc(draw->Dc);
        var bounds = Rectangle.FromLTRB(draw->Item.Left, draw->Item.Top, draw->Item.Right, draw->Item.Bottom);
        var (top, bottom) = EdgePadding(index);
        var row = Rectangle.FromLTRB(bounds.Left, bounds.Top + top, bounds.Right, bounds.Bottom - bottom);
        var selected = (draw->State & OdsSelected) != 0 && !item.IsSeparator;

        using (var background = new SolidBrush(Theme.Background)) g.FillRectangle(background, bounds);
        if (selected)
        {
            using var hover = new SolidBrush(Theme.Hover);
            var highlight = Rectangle.Inflate(row, -S(_metrics.HoverInset), -S(_metrics.HoverInset));
            if (_metrics.HoverRadius == 0) g.FillRectangle(hover, highlight);
            else
            {
                using var shape = Rounded(highlight, S(_metrics.HoverRadius));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(hover, shape);
            }
        }

        if (item.IsSeparator)
        {
            using var line = new Pen(Theme.Separator, Math.Max(1, (int)Scale));
            var y = row.Top + row.Height / 2;
            g.DrawLine(line, row.Left + S(_metrics.SeparatorInset), y, row.Right - S(_metrics.SeparatorInset), y);
            return;
        }

        var text = selected ? Theme.HoverText : Theme.Text;
        if ((item.Checked ? CheckIcon : item.Icon) is { } glyph)
            DrawGlyph(g, glyph, item.Checked ? 14 : _metrics.IconSize, new RectangleF(row.Left, row.Top, S(_metrics.IconColumn), row.Height), text);
        if (item.Submenu is not null) DrawGlyph(g, SubmenuIcon, 12, new RectangleF(row.Right - S(_metrics.ChevronInset + 7), row.Top, S(7), row.Height), text);

        using var font = CreateFont();
        // Up to the row's end, not its padding: the menu is measured to fit the longest text with its padding, but its
        // frame can take a pixel or two of that, which would cut the text short.
        var textBounds = Rectangle.FromLTRB(row.Left + S(_metrics.TextIndent), row.Top, row.Right, row.Bottom);
        // Over a rounded highlight, the text's background isn't all one color, so it's drawn without one there.
        var textBackground = !selected ? Theme.Background : _metrics.HoverRadius == 0 ? Theme.Hover : Color.Empty;
        TextRenderer.DrawText(g, item.Text, font, textBounds, text, textBackground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    static GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var corner = new Size(2 * radius, 2 * radius);
        path.AddArc(new Rectangle(bounds.Location, corner), 180, 90);
        path.AddArc(new Rectangle(new Point(bounds.Right - corner.Width, bounds.Top), corner), 270, 90);
        path.AddArc(new Rectangle(new Point(bounds.Right - corner.Width, bounds.Bottom - corner.Height), corner), 0, 90);
        path.AddArc(new Rectangle(new Point(bounds.Left, bounds.Bottom - corner.Height), corner), 90, 90);
        path.CloseFigure();
        return path;
    }

    // Centered by the glyph's own outline: icon font glyphs don't sit in the middle of their text box.
    void DrawGlyph(Graphics g, char glyph, float size, RectangleF cell, Color color)
    {
        using var family = new FontFamily(Theme.IconFont);
        using var path = new GraphicsPath();
        path.AddString(glyph.ToString(), family, (int)FontStyle.Regular, size * Scale, PointF.Empty, StringFormat.GenericTypographic);
        var outline = path.GetBounds();
        using var center = new Matrix();
        center.Translate(cell.X + cell.Width / 2 - outline.X - outline.Width / 2, cell.Y + cell.Height / 2 - outline.Y - outline.Height / 2);
        path.Transform(center);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    // Windows themes an app's menus dark only through this undocumented uxtheme call (Windows 10 1903+),
    // which apps such as Notepad++ rely on too. It colors the frame; the items are drawn here.
    static void MatchTaskbarTheme()
    {
        if (Environment.OSVersion.Version.Build < 18362) return;
        const int forceDark = 2, forceLight = 3;
        _ = SetPreferredAppMode(Theme.IsLight ? forceLight : forceDark);
        FlushMenuThemes();
    }

    public void Dispose() => DestroyHandle();

    const int WmMeasureItem = 0x2C, WmDrawItem = 0x2B, WmNull = 0x0, WhCbt = 5, WmMenuChar = 0x120, WmEnterIdle = 0x121, MsgfMenu = 2;
    const uint MsaaMenuSignature = 0xAA0DF00D;
    const uint MfChecked = 0x8, MfPopup = 0x10, MfSeparator = 0x800, MfOwnerDraw = 0x100;
    const uint TpmRightButton = 0x2, TpmCenterAlign = 0x4, TpmBottomAlign = 0x20, TpmReturnCmd = 0x100, MonitorDefaultToNearest = 2;
    const uint MimBackground = 0x2, OdsSelected = 0x1;
    const int SmCxMenuCheck = 71;

    // MSAAMENUINFO, then the item's index.
    [StructLayout(LayoutKind.Sequential)]
    struct ItemData
    {
        public uint Signature;
        public int TextLength;
        public char* Text;
        public int Index;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MeasureItem
    {
        public uint ControlType, ControlId, ItemId, ItemWidth, ItemHeight;
        public nint ItemData;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DrawItem
    {
        public uint ControlType, ControlId, ItemId, Action, State;
        public nint Window, Dc;
        public Rect Item;
        public nint ItemData;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MenuInfo
    {
        public int Size;
        public uint Mask, Style, MaxHeight;
        public nint Background;
        public uint ContextHelpId;
        public nint MenuData;
    }

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll")]
    private static partial nint SetWindowsHookExW(int hook, nint procedure, nint module, uint thread);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    private static partial uint GetMenuState(nint menu, uint item, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetClassLongPtrW(nint window, int index);

    [LibraryImport("user32.dll")]
    private static partial nint SetClassLongPtrW(nint window, int index, nint value);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenuW(nint menu, uint flags, nint id, nint itemData);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetMenuInfo(nint menu, ref MenuInfo info);

    [LibraryImport("user32.dll")]
    private static partial int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint parameters);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(long point, uint flags);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForSystem();

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateSolidBrush(int color);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint gdiObject);

    [LibraryImport("gdi32.dll")]
    private static partial int ExcludeClipRect(nint dc, int left, int top, int right, int bottom);

    [LibraryImport("uxtheme.dll", EntryPoint = "#135")]
    private static partial int SetPreferredAppMode(int mode);

    [LibraryImport("uxtheme.dll", EntryPoint = "#136")]
    private static partial void FlushMenuThemes();
}
