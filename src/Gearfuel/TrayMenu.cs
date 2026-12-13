using System.Runtime.InteropServices;

namespace Gearfuel;

/// <param name="Click">Runs after the menu has closed.</param>
/// <param name="Enabled">False for a line that only informs, such as the version.</param>
sealed record TrayMenuItem(string Text, Action? Click = null, bool Checked = false, IReadOnlyList<TrayMenuItem>? Submenu = null, bool Enabled = true)
{
    public static readonly TrayMenuItem Separator = new("");

    public bool IsSeparator => Text.Length == 0;
}

/// <summary>
/// The tray icon's menu: a native Windows menu, drawn by Windows in the taskbar's light or dark theme, as Explorer's own
/// menus are.
/// </summary>
sealed partial class TrayMenu : NativeWindow, IDisposable
{
    // Every item of the open menu and its submenus; an item's index + 1 is its command id.
    readonly List<TrayMenuItem> _entries = [];

    public TrayMenu() => CreateHandle(new CreateParams());

    public void Show(Point at, IReadOnlyList<TrayMenuItem> items)
    {
        _entries.Clear();
        var menu = Build(items);
        int command;
        try
        {
            MatchTaskbarTheme();
            // Both as the TrackPopupMenu documentation prescribes for notification icons: without them,
            // the menu doesn't close when clicking elsewhere.
            SetForegroundWindow(Handle);
            var screen = Screen.FromPoint(at).Bounds;
            var opensUpward = at.Y > screen.Top + screen.Height / 2;
            command = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton | (opensUpward ? TpmBottomAlign : 0), at.X, at.Y, Handle, 0);
            PostMessageW(Handle, WmNull, 0, 0);
        }
        finally
        {
            Destroy(menu);
        }
        if (command > 0) _entries[command - 1].Click?.Invoke();
    }

    internal nint Build(IReadOnlyList<TrayMenuItem> items)
    {
        var menu = CreatePopupMenu();
        foreach (var item in items)
        {
            _entries.Add(item);
            var id = _entries.Count;
            var flags = (item.IsSeparator ? MfSeparator : 0) | (item.Checked ? MfChecked : 0) | (item.Enabled ? 0 : MfGrayed) | (item.Submenu is null ? 0 : MfPopup);
            AppendMenuW(menu, flags, item.Submenu is { } submenu ? Build(submenu) : id, item.IsSeparator ? null : item.Text);
        }
        return menu;
    }

    internal static void Destroy(nint menu) => DestroyMenu(menu); // and its submenus

    // Windows themes an app's menus dark only through this undocumented uxtheme call (Windows 10 1903+), which
    // Explorer's menus follow too, and apps such as Notepad++ rely on. Menus follow the taskbar's theme.
    static void MatchTaskbarTheme()
    {
        if (Environment.OSVersion.Version.Build < 18362) return;
        const int forceDark = 2, forceLight = 3;
        SetPreferredAppMode(Theme.IsLight ? forceLight : forceDark);
        FlushMenuThemes();
    }

    public void Dispose() => DestroyHandle();

    const int WmNull = 0x0;
    const uint MfGrayed = 0x1, MfChecked = 0x8, MfPopup = 0x10, MfSeparator = 0x800;
    const uint TpmRightButton = 0x2, TpmBottomAlign = 0x20, TpmReturnCmd = 0x100;

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenuW(nint menu, uint flags, nint id, string? text);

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

    [LibraryImport("uxtheme.dll", EntryPoint = "#135")]
    private static partial int SetPreferredAppMode(int mode);

    [LibraryImport("uxtheme.dll", EntryPoint = "#136")]
    private static partial void FlushMenuThemes();
}
