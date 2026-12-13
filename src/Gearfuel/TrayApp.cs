using System.Diagnostics;
using Gearfuel.Devices;
using Microsoft.Win32;

namespace Gearfuel;

/// <summary>Polls the battery sources and shows the result as one tray icon, with a card listing every device on hover.</summary>
sealed class TrayApp : ApplicationContext
{
    static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);
    static readonly TimeSpan HoverRefreshAfter = TimeSpan.FromSeconds(5);

    readonly IBatterySource[] _sources;
    readonly Forecast _forecast = new(Forecast.DefaultPath);
    readonly DeviceTracker _tracker;
    readonly TrayIcon _trayIcon = new(RingIcon.Render([]));
    readonly HoverCard _card = new();
    readonly DeviceWatcher _deviceWatcher = new();
    readonly TrayMenu _menu = new();
    readonly ChargeReminders _reminders = new();
    Settings _settings = Settings.Load(Settings.DefaultPath);
    readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = (int)PollInterval.TotalMilliseconds };
    // A device that just arrived may not answer yet; a second look a little later catches it.
    readonly System.Windows.Forms.Timer _followUpTimer = new() { Interval = 3000 };
    // Windows reports the pointer moving over a tray icon, but not leaving it, so the card checks for that itself.
    readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 100 };
    // The pointer must be gone this long before the card goes, so a wobble on the way to it doesn't close it.
    static readonly TimeSpan LeaveAfter = TimeSpan.FromMilliseconds(300);
    IReadOnlyList<DeviceStatus> _devices = [];
    DateTimeOffset _lastRefresh;
    string? _listed;
    Rectangle _iconBounds;
    long _pointerLeftAt;
    bool _refreshing, _refreshAgain, _menuOpen;
    long _menuClosedAt;

    public TrayApp(params IBatterySource[] sources)
    {
        _sources = sources;
        _tracker = new(_forecast);
        Theme.RingColor = _settings.RingColor;

        // Shown once the first readings are in, rather than flashing empty rings first.
        _trayIcon.Hovered += ShowCard;
        _trayIcon.Activated += ShowMenu;
        _hoverTimer.Tick += (_, _) => HideCardIfPointerLeft();

        _deviceWatcher.Changed += (_, _) =>
        {
            _ = RefreshAsync();
            _followUpTimer.Stop();
            _followUpTimer.Start();
        };
        _followUpTimer.Tick += (_, _) =>
        {
            _followUpTimer.Stop();
            _ = RefreshAsync();
        };
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.UserPreferenceChanged += OnAppearanceChanged;
        SystemEvents.DisplaySettingsChanged += OnAppearanceChanged;

        _pollTimer.Tick += (_, _) => _ = RefreshAsync();
        _pollTimer.Start();
        _ = RefreshAsync();
    }

    async Task RefreshAsync()
    {
        // A request during a refresh may be about a device that refresh already missed, so it runs again after.
        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }
        _refreshing = true;
        try
        {
            var hidDevices = await Task.Run(HidDevice.All);
            var readings = await Task.WhenAll(_sources.Select(source => ReadAsync(source, hidDevices)));
            _lastRefresh = DateTimeOffset.Now;
            _devices = _tracker.Update(readings.SelectMany(r => r).ToList(), _lastRefresh, hidDevices.Select(h => h.Path).ToHashSet());
            Diagnostics.Cleared(nameof(RefreshAsync));
            // Devices coming and going, logged so a problem can be matched to, say, a controller switched on.
            var listed = string.Join(", ", _devices.Select(d => d.Name).Order());
            if (listed != _listed) Diagnostics.Note($"Devices: {(listed.Length > 0 ? listed : "none")}");
            _listed = listed;
            UpdateIcon();
            _trayIcon.Text = Summary(_devices);
            if (_card.IsOpen) _card.ShowNear(IconCenter, _devices);
            // Shown as notifications, which wait while Focus Assist is on, e.g. during a full-screen game.
            foreach (var reminder in _reminders.Update(_devices))
                if (_settings.ChargeReminders) _trayIcon.ShowNotification(reminder.Title, reminder.Text);
        }
        catch (Exception e)
        {
            // Refreshes run unobserved, so this is the only place a failure can still be seen: in Copy diagnostics.
            Diagnostics.ReportFailure(nameof(RefreshAsync), $"Refresh failed: {e}");
        }
        finally
        {
            _refreshing = false;
            _trayIcon.Show();
        }
        if (_refreshAgain)
        {
            _refreshAgain = false;
            await RefreshAsync();
        }
    }

    // Sources block on device I/O, so they run off the UI thread; one failing must not hide the others.
    static async Task<IReadOnlyList<BatteryReading>> ReadAsync(IBatterySource source, IReadOnlyList<HidDevice> hidDevices)
    {
        var name = source.GetType().Name;
        try
        {
            var readings = await Task.Run(() => source.ReadAsync(hidDevices));
            Diagnostics.Cleared(name);
            return readings;
        }
        catch (Exception e)
        {
            Diagnostics.ReportFailure(name, $"{name} failed: {e}");
            return [];
        }
    }

    void UpdateIcon()
    {
        var previous = _trayIcon.Icon;
        _trayIcon.Icon = RingIcon.Render(_devices);
        previous.Dispose();
    }

    /// <summary>What screen readers say for the icon, e.g. "Gearfuel: DualShock 4 18%, low; Arctis Nova 7 60%, charging".</summary>
    internal static string Summary(IReadOnlyList<DeviceStatus> devices) =>
        devices.Count == 0
            ? "Gearfuel: no devices with a battery found"
            : "Gearfuel: " + string.Join("; ", devices.Select(d => $"{d.Name} {(d.Approximate ? "about " : "")}{d.Percent}%{(d.Charging ? ", charging" : d.Low ? ", low" : "")}"));

    /// <summary>A device as the menu lists it, in the card's words, e.g. "DualShock 4: 37%, 1h of use, 3 weeks until empty".</summary>
    internal static string MenuLine(DeviceStatus device)
    {
        var details = device switch
        {
            { Charging: true, Percent: >= 100 } => ", full",
            { Charging: true, TimeLeft: { } left } => $", {TimeText.Short(left.Duration)} until full",
            { Charging: true } => ", charging",
            { TimeLeft: not null } => $", {HoverCard.UseColumn(device)?.Value} of use{(HoverCard.PaceColumn(device) is { } pace ? $", {pace.Value} until empty" : "")}",
            _ => "",
        };
        return $"{device.Name}: {device.Level}{details}";
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) _ = RefreshAsync();
    }

    // Windows may end the process without Exit being chosen, so the history is saved now.
    void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        Diagnostics.Note($"Windows is ending the session ({e.Reason})");
        _forecast.Save();
    }

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock) _ = RefreshAsync();
    }

    // Theme, accent color or display scaling changed: redraw with the new colors and icon size.
    void OnAppearanceChanged(object? sender, EventArgs e) => UpdateIcon();

    void ShowMenu(bool withKeyboard)
    {
        // Clicking the icon while the menu is open closes the menu, and Windows then passes that same click
        // on to the icon; it must not reopen the menu. Enter can also arrive twice while the menu opens.
        if (_menuOpen || Environment.TickCount64 - _menuClosedAt < 300) return;

        HideCard();
        _menuOpen = true;
        // Opened with the keyboard, the menu lists each device too, as the card shows only on hover; screen readers
        // read these lines. With the mouse, the card has shown them already.
        IEnumerable<TrayMenuItem> devices = !withKeyboard ? []
            : _devices.Count > 0 ? [.. _devices.Select(d => new TrayMenuItem(MenuLine(d), Enabled: false)), TrayMenuItem.Separator]
            : [new("No devices with a battery found", Enabled: false), TrayMenuItem.Separator];
        _menu.Show(Cursor.Position,
        [
            .. devices,
            new($"Gearfuel {AppInfo.Version}", () => Process.Start(new ProcessStartInfo(AppInfo.RepositoryUrl) { UseShellExecute = true })),
            new("Copy diagnostics", CopyDiagnostics),
            TrayMenuItem.Separator,
            new("Ring color", Submenu: [.. Enum.GetValues<RingColor>().Select(color => new TrayMenuItem(Name(color), () => SetRingColor(color), Checked: color == Theme.RingColor))]),
            new("Charge reminders", () => Save(_settings with { ChargeReminders = !_settings.ChargeReminders }), Checked: _settings.ChargeReminders),
            new("Start with Windows", () => StartWithWindows.Enabled = !StartWithWindows.Enabled, Checked: StartWithWindows.Enabled),
            TrayMenuItem.Separator,
            new("Exit", () =>
            {
                Diagnostics.Note("Exit chosen");
                ExitThread();
            }, TrayMenu.ExitIcon),
        ]);
        _menuOpen = false;
        _menuClosedAt = Environment.TickCount64;

        static string Name(RingColor color) => color switch
        {
            RingColor.Automatic => "Default",
            RingColor.Accent => "Windows accent color",
            _ => color.ToString(),
        };
    }

    void CopyDiagnostics()
    {
        IReadOnlyList<HidDevice> hidDevices = [];
        try
        {
            hidDevices = HidDevice.All();
        }
        catch (Exception e)
        {
            Diagnostics.Report($"Listing HID devices failed: {e.Message}");
        }
        Clipboard.SetText(Diagnostics.Describe(_devices, hidDevices));
    }

    void SetRingColor(RingColor color)
    {
        Theme.RingColor = color;
        Save(_settings with { RingColor = color });
        UpdateIcon();
    }

    void Save(Settings settings)
    {
        _settings = settings;
        settings.Save(Settings.DefaultPath);
    }

    // The card is placed by the icon, not the pointer, so it stays put while the pointer moves over the icon.
    void ShowCard()
    {
        if (_menuOpen) return;
        _pointerLeftAt = 0;
        if (_card.IsOpen) return;
        _iconBounds = IconBounds();
        if (DateTimeOffset.Now - _lastRefresh > HoverRefreshAfter) _ = RefreshAsync();
        _card.ShowNear(IconCenter, _devices);
        _hoverTimer.Start();
    }

    Point IconCenter => new(_iconBounds.Left + _iconBounds.Width / 2, _iconBounds.Top + _iconBounds.Height / 2);

    // Where Windows says the icon is; if it can't, an icon's size around the pointer, which is over it.
    Rectangle IconBounds()
    {
        if (_trayIcon.Bounds is { } bounds) return bounds;
        var size = SystemInformation.SmallIconSize;
        var pointer = Cursor.Position;
        return new Rectangle(pointer.X - size.Width, pointer.Y - size.Height, 2 * size.Width, 2 * size.Height);
    }

    void HideCardIfPointerLeft()
    {
        var pointer = Cursor.Position;
        if (HoverCard.KeepsOpen(pointer, _iconBounds, _card.Bounds, Screen.FromPoint(pointer).WorkingArea))
        {
            _pointerLeftAt = 0;
            return;
        }
        if (_pointerLeftAt == 0) _pointerLeftAt = Environment.TickCount64;
        if (Environment.TickCount64 - _pointerLeftAt >= LeaveAfter.TotalMilliseconds) HideCard();
    }

    void HideCard()
    {
        _hoverTimer.Stop();
        _card.FadeOut();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.SessionEnding -= OnSessionEnding;
            _forecast.Save();
            SystemEvents.UserPreferenceChanged -= OnAppearanceChanged;
            SystemEvents.DisplaySettingsChanged -= OnAppearanceChanged;
            _deviceWatcher.Dispose();
            _menu.Dispose();
            _pollTimer.Dispose();
            _followUpTimer.Dispose();
            _hoverTimer.Dispose();
            _card.Dispose();
            var icon = _trayIcon.Icon;
            _trayIcon.Dispose();
            icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
