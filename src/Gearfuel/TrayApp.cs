using System.Diagnostics;
using Gearfuel.Devices;
using Microsoft.Win32;

namespace Gearfuel;

/// <summary>Polls the battery sources and shows the result as one tray icon, with a card listing every device on a click.</summary>
sealed class TrayApp : ApplicationContext
{
    static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);
    static readonly TimeSpan OpenRefreshAfter = TimeSpan.FromSeconds(5);
    /// <summary>Set by Gearfuel started again while it's running, to open the card.</summary>
    public const string OpenCardEvent = "Gearfuel.OpenCard";

    readonly IBatterySource[] _sources;
    readonly Forecast _forecast = new(Forecast.DefaultPath);
    readonly BatteryLog _log = new(BatteryLog.DefaultFolder);
    readonly DeviceTracker _tracker;
    readonly TrayIcon _trayIcon = new(RingIcon.Render([]));
    readonly Flyout _card = new();
    readonly DeviceWatcher _deviceWatcher = new();
    readonly TrayMenu _menu = new();
    ChargeReminders _reminders = new();

    /// <summary>Restarted after an update: devices that are low were reminded about before it.</summary>
    public bool Updated
    {
        init { if (value) _reminders = new() { QuietUntil = DateTimeOffset.Now.AddMinutes(5) }; }
    }
    readonly EventWaitHandle _openCard = new(false, EventResetMode.AutoReset, OpenCardEvent);
    readonly RegisteredWaitHandle _openCardWait;
    Settings _settings = Settings.Load(Settings.DefaultPath);
    readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = (int)PollInterval.TotalMilliseconds };
    // A device that just arrived may not answer yet; a second look a little later catches it.
    readonly System.Windows.Forms.Timer _followUpTimer = new() { Interval = 3000 };
    readonly System.Windows.Forms.Timer _comebackTimer = new() { Interval = 1000 };
    readonly Comeback _comeback = new();
    IReadOnlyList<DeviceStatus> _devices = [];

    /// <summary>
    /// Just installed: a notification says where Gearfuel is, as Windows puts new icons out of sight in the overflow.
    /// Set before the first readings are in, when the icon appears.
    /// </summary>
    public bool Welcome { get; set; }

    DateTimeOffset _lastRefresh;
    string? _listed;
    Rectangle _iconBounds;
    long _cardToggledAt;
    bool _refreshing, _refreshAgain, _menuOpen, _waitingForPause;

    public TrayApp(params IBatterySource[] sources)
    {
        _sources = sources;
        _tracker = new(_forecast, _log);
        _card.Timelines = _log.Timeline;
        Theme.RingColor = _settings.RingColor;

        // Shown once the first readings are in, rather than flashing empty rings first.
        _trayIcon.Clicked += ToggleCard;
        _trayIcon.MenuRequested += ShowMenu;
        // A reminder clicked opens the card, as other apps' notifications open their window.
        _trayIcon.NotificationClicked += OpenCard;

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

        // Signaled on a thread of its own; the card opens on this one.
        var ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _openCardWait = ThreadPool.RegisterWaitForSingleObject(_openCard, (_, _) => ui.Post(_ => OpenCard(), null), null, Timeout.Infinite, executeOnlyOnce: false);

        // Only the minute's refresh waits; one asked for, like opening the card, runs right away.
        _pollTimer.Tick += async (_, _) =>
        {
            if (_waitingForPause) return;
            _waitingForPause = true;
            try
            {
                await InputPause.WaitAsync();
            }
            finally
            {
                _waitingForPause = false;
            }
            _ = RefreshAsync();
        };
        _pollTimer.Start();

        // A mouse waking behind its receiver sends Windows no signal; you coming back to it is the sign instead.
        _comebackTimer.Tick += async (_, _) =>
        {
            if (_comeback.Check(InputPause.SinceInput()) is not { } wait) return;
            await Task.Delay(wait);
            _ = RefreshAsync();
            _followUpTimer.Stop();
            _followUpTimer.Start();
        };
        _comebackTimer.Start();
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
            if (_card.IsOpen) _card.ShowNear(IconCenter, _devices);
            foreach (var reminder in _reminders.Update(_devices, _lastRefresh))
                if (_settings.ChargeReminders) Remind(reminder);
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
            if (Welcome)
            {
                Welcome = false;
                _trayIcon.ShowNotification("Gearfuel is running", "Click its icon in the notification area, or this notification, for your devices' batteries. Windows may hide new icons behind the ^ arrow: drag it onto the taskbar to keep it in sight.");
            }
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
        _trayIcon.Tooltip = Tooltip(_devices);
    }

    /// <summary>
    /// The icon's tooltip, as Windows' own battery and volume icons show their state on hover: every device as on the
    /// card, in its order, e.g. "DualShock 4: 25%, 58m", as many as fit, then how many more there are.
    /// </summary>
    internal static string Tooltip(IReadOnlyList<DeviceStatus> devices)
    {
        const string name = "Gearfuel";
        if (devices.Count == 0) return $"{name}\n{Flyout.NoDevices}";
        var lines = devices.Select(TooltipLine).ToList();
        for (var shown = lines.Count; ; shown--)
        {
            var more = lines.Count - shown;
            var text = string.Join("\n", [name, .. lines.Take(shown), .. more > 0 ? [$"and {more} more"] : Array.Empty<string>()]);
            if (text.Length <= TrayIcon.TooltipLength || shown == 0) return text;
        }
    }

    static string TooltipLine(DeviceStatus device)
    {
        if (device.NoLevel is not null) return $"{device.Name}: no level yet";
        var detail = device switch
        {
            { Unreachable: true } => "asleep",
            { Charging: true, Percent: >= 100 } => "full",
            { Charging: true } => Flyout.UseColumn(device) is { Value: var value } && value != "Learning…" ? $"full in {value}" : "charging",
            _ => Flyout.UseColumn(device) is { Value: var value } && value != "Learning…" ? value : null,
        };
        return $"{device.Name}: {device.Level}{(detail is null ? "" : $", {detail}")}";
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
        _log.Flush();
    }

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock) _ = RefreshAsync();
    }

    // Theme, accent color or display scaling changed: redraw with the new colors and sizes.
    void OnAppearanceChanged(object? sender, EventArgs e)
    {
        UpdateIcon();
        if (_card.IsOpen) _card.ShowNear(IconCenter, _devices);
    }

    void ShowMenu()
    {
        // Right-clicking the icon while the menu is open closes the menu, and Windows then passes that same click on
        // to the icon, which opens it again where the pointer is, as other icons' menus do.
        if (_menuOpen) return;

        HideCard();
        _menuOpen = true;
        _menu.Show(Cursor.Position,
        [
            new($"Gearfuel {AppInfo.Version}", () => Process.Start(new ProcessStartInfo(AppInfo.RepositoryUrl) { UseShellExecute = true })),
            new("Copy diagnostics", CopyDiagnostics),
            TrayMenuItem.Separator,
            new("Ring color", Submenu: [.. Enum.GetValues<RingColor>().Where(color => color != RingColor.Yellow).Select(color => new TrayMenuItem(Name(color), () => SetRingColor(color), Checked: color == Theme.RingColor))]),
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

        static string Name(RingColor color) => color switch
        {
            RingColor.Automatic => "Default",
            RingColor.Accent => "Windows accent color",
            _ => color.ToString(),
        };
    }

    /// <summary>
    /// Nearly empty: a reminder that stays until dismissed or snoozed; but in a full-screen game, whose mouse can't
    /// reach its buttons, a banner that goes by itself, with the reminder's sound. Otherwise a banner. Banners wait
    /// while Do Not Disturb is on; reminders show unless they're turned off in its settings.
    /// </summary>
    void Remind(Reminder reminder)
    {
        var xml = reminder.Urgent && !FullScreen.Running
            ? Toasts.Reminder(reminder.Title, reminder.Text)
            : Toasts.Banner(reminder.Title, reminder.Text, reminderSound: reminder.Urgent);
        if (!Toasts.Show(xml)) _trayIcon.ShowNotification(reminder.Title, reminder.Text);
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

    // The card opens from the icon, not the pointer, in the taskbar's corner, as Windows' own flyouts do.
    void ToggleCard()
    {
        // A click on the icon while the card is open first takes the focus from the card, which closes it; that same
        // click must not open it again. Enter can also arrive twice.
        var now = Environment.TickCount64;
        if (_menuOpen || now - _cardToggledAt < 300 || now - _card.DismissedAt < 300) return;
        _cardToggledAt = now;
        if (_card.IsOpen)
        {
            _card.Dismiss();
            return;
        }
        _iconBounds = IconBounds(clicked: true);
        if (DateTimeOffset.Now - _lastRefresh > OpenRefreshAfter) _ = RefreshAsync();
        _card.ShowNear(IconCenter, _devices);
    }

    // Started again while running, or a reminder clicked: opens the card, or leaves it open.
    void OpenCard()
    {
        if (_menuOpen || _card.IsOpen) return;
        _cardToggledAt = Environment.TickCount64;
        _iconBounds = IconBounds(clicked: false);
        if (DateTimeOffset.Now - _lastRefresh > OpenRefreshAfter) _ = RefreshAsync();
        _card.ShowNear(IconCenter, _devices);
    }

    Point IconCenter => new(_iconBounds.Left + _iconBounds.Width / 2, _iconBounds.Top + _iconBounds.Height / 2);

    // Where Windows says the icon is. If it can't: when clicked, an icon's size around the pointer, which clicked it;
    // otherwise the corner of the main screen, whose taskbar holds the notification area.
    Rectangle IconBounds(bool clicked)
    {
        if (_trayIcon.Bounds is { } bounds) return bounds;
        var size = SystemInformation.SmallIconSize;
        var at = clicked ? Cursor.Position : Screen.PrimaryScreen is { } primary ? new Point(primary.WorkingArea.Right - size.Width, primary.WorkingArea.Bottom - size.Height) : Cursor.Position;
        return new Rectangle(at.X - size.Width, at.Y - size.Height, 2 * size.Width, 2 * size.Height);
    }

    void HideCard() => _card.Dismiss();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.SessionEnding -= OnSessionEnding;
            _forecast.Save();
            _log.Flush();
            SystemEvents.UserPreferenceChanged -= OnAppearanceChanged;
            SystemEvents.DisplaySettingsChanged -= OnAppearanceChanged;
            _openCardWait.Unregister(null);
            _openCard.Dispose();
            _deviceWatcher.Dispose();
            _menu.Dispose();
            _pollTimer.Dispose();
            _comebackTimer.Dispose();
            _followUpTimer.Dispose();
            _card.Dispose();
            var icon = _trayIcon.Icon;
            _trayIcon.Dispose();
            icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
