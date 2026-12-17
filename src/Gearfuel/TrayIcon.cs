using System.Runtime.InteropServices;

namespace Gearfuel;

/// <summary>
/// The notification-area icon, through Shell_NotifyIcon directly rather than WinForms' NotifyIcon. Version 4 of that
/// API tells a click from a right-click or the menu key, by mouse or keyboard alike.
/// </summary>
sealed unsafe partial class TrayIcon : NativeWindow, IDisposable
{
    // WinForms' NotifyIcon numbered its first icon 1 as well; Windows remembers the icon's place on the taskbar by it.
    const uint IconId = 1;
    const int CallbackMessage = 0x8001; // WM_APP + 1
    static readonly int TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    /// <summary>The most a tooltip holds.</summary>
    public const int TooltipLength = 127;

    Icon _icon;
    string _tooltip = "Gearfuel";
    bool _shown;

    /// <summary>Clicked, or chosen with Enter or Space.</summary>
    public event Action? Clicked;

    /// <summary>Right-clicked, or Shift+F10 or the menu key pressed on it.</summary>
    public event Action? MenuRequested;

    /// <summary>One of its notifications clicked.</summary>
    public event Action? NotificationClicked;

    public TrayIcon(Icon icon)
    {
        _icon = icon;
        CreateHandle(new CreateParams());
    }

    public Icon Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            if (_shown) Notify(NimModify);
        }
    }

    /// <summary>Shown on hover, and what screen readers say for the icon; cut to <see cref="TooltipLength"/>.</summary>
    public string Tooltip
    {
        get => _tooltip;
        set
        {
            if (value == _tooltip) return;
            _tooltip = value;
            if (_shown) Notify(NimModify);
        }
    }

    /// <summary>Where the icon is on screen, in pixels; null if Windows can't say, e.g. while it's hidden in the overflow.</summary>
    public Rectangle? Bounds
    {
        get
        {
            if (!_shown) return null;
            var icon = new NotifyIconIdentifier { Size = sizeof(NotifyIconIdentifier), Window = Handle, Id = IconId };
            if (Shell_NotifyIconGetRect(ref icon, out var rect) != 0) return null;
            var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            return bounds.Width > 0 && bounds.Height > 0 ? bounds : null;
        }
    }

    public void Show()
    {
        if (_shown) return;
        _shown = true;
        Add();
    }

    /// <summary>
    /// A Windows notification from the icon. Focus Assist holds it back like any other; it's also skipped during
    /// "quiet time", the first hour after someone signs in to a new Windows account.
    /// </summary>
    public void ShowNotification(string title, string text)
    {
        if (!_shown) return;
        // Without text Windows takes the notification away rather than showing it, so a title alone goes as its text.
        if (text.Length == 0) (title, text) = ("", title);
        var data = Data(NifInfo);
        Copy(text, data.Info, 256);
        Copy(title, data.InfoTitle, 64);
        data.InfoFlags = NiifRespectQuietTime;
        Shell_NotifyIconW(NimModify, ref data);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == CallbackMessage)
        {
            switch ((int)m.LParam & 0xFFFF)
            {
                case NinSelect or NinKeySelect:
                    Clicked?.Invoke();
                    break;
                case WmContextMenu:
                    MenuRequested?.Invoke();
                    break;
                case NinBalloonUserClick:
                    NotificationClicked?.Invoke();
                    break;
            }
            return;
        }
        if (m.Msg == TaskbarCreated && _shown) Add(); // Explorer restarted, with an empty notification area
        base.WndProc(ref m);
    }

    void Add()
    {
        Notify(NimAdd);
        var data = Data(0);
        data.TimeoutOrVersion = 4;
        Shell_NotifyIconW(NimSetVersion, ref data);
    }

    void Notify(uint message)
    {
        var data = Data(0);
        Shell_NotifyIconW(message, ref data);
    }

    NotifyIconData Data(uint flags)
    {
        var data = new NotifyIconData
        {
            Size = sizeof(NotifyIconData),
            Window = Handle,
            Id = IconId,
            // Version 4 shows the tooltip only when asked to.
            Flags = flags | NifMessage | NifIcon | NifTip | NifShowTip,
            CallbackMessage = CallbackMessage,
            Icon = _icon.Handle,
        };
        Copy(_tooltip, data.Tip, TooltipLength + 1);
        return data;
    }

    static void Copy(string text, char* buffer, int capacity)
    {
        var destination = new Span<char>(buffer, capacity);
        destination.Clear();
        text.AsSpan(0, Math.Min(text.Length, capacity - 1)).CopyTo(destination);
    }

    public void Dispose()
    {
        if (_shown)
        {
            // The window and id name the icon; its image may be disposed by now.
            var data = new NotifyIconData { Size = sizeof(NotifyIconData), Window = Handle, Id = IconId };
            Shell_NotifyIconW(NimDelete, ref data);
        }
        DestroyHandle();
    }

    const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4;
    const uint NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10, NifShowTip = 0x80;
    const uint NiifRespectQuietTime = 0x80;
    const int WmContextMenu = 0x7B, NinSelect = 0x400, NinKeySelect = 0x401, NinBalloonUserClick = 0x405;

    [StructLayout(LayoutKind.Sequential)]
    struct NotifyIconData
    {
        public int Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint TimeoutOrVersion;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NotifyIconIdentifier
    {
        public int Size;
        public nint Window;
        public uint Id;
        public Guid Item;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIconW(uint message, ref NotifyIconData data);

    [LibraryImport("shell32.dll")]
    private static partial int Shell_NotifyIconGetRect(ref NotifyIconIdentifier identifier, out Rect iconLocation);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegisterWindowMessageW(string name);
}
