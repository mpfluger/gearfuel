using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Gearfuel;
using Microsoft.Win32;

namespace CardShot;

/// <summary>
/// Screenshots of the card and the menu as Windows shows them, in the dark and the light theme. GitHub's machines run
/// them on Windows versions not at hand otherwise: Windows Server 2025 has Windows 11's look.
/// </summary>
static partial class Program
{
    const string Personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    [STAThread]
    static void Main(string[] args)
    {
        var folder = Directory.CreateDirectory(args.Length > 0 ? args[0] : "shots").FullName;
        // As Gearfuel starts, spelled out: both projects generate an ApplicationConfiguration of their own.
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Console.WriteLine($"Windows {Environment.OSVersion.Version}, Windows 11's look: {Theme.Windows11}, transparency: {Theme.Transparency}");

        // The theme is switched for the screenshots and put back after, should this run on someone's own PC.
        var system = Registry.GetValue(Personalize, "SystemUsesLightTheme", null);
        var apps = Registry.GetValue(Personalize, "AppsUseLightTheme", null);
        try
        {
            foreach (var light in new[] { false, true })
            {
                Registry.SetValue(Personalize, "SystemUsesLightTheme", light ? 1 : 0, RegistryValueKind.DWord);
                Registry.SetValue(Personalize, "AppsUseLightTheme", light ? 1 : 0, RegistryValueKind.DWord);
                ThemeChanged();
                Shoot(folder, light ? "light" : "dark");
            }
        }
        finally
        {
            if (system is int s) Registry.SetValue(Personalize, "SystemUsesLightTheme", s, RegistryValueKind.DWord);
            if (apps is int a) Registry.SetValue(Personalize, "AppsUseLightTheme", a, RegistryValueKind.DWord);
            ThemeChanged();
        }
    }

    // Tells Windows, as Settings does, so the taskbar switches theme too.
    static void ThemeChanged()
    {
        const nint everyWindow = 0xFFFF;
        const uint settingChange = 0x1A, abortIfHung = 0x2;
        SendMessageTimeoutW(everyWindow, settingChange, 0, "ImmersiveColorSet", abortIfHung, 5000, out _);
        Wait(1500);
    }

    static void Shoot(string folder, string theme)
    {
        var screen = Screen.PrimaryScreen!;
        // Where the tray icon would be: in the taskbar's corner.
        var icon = new Point(screen.WorkingArea.Right - 40, screen.WorkingArea.Bottom + (screen.Bounds.Bottom - screen.WorkingArea.Bottom) / 2);

        using (var card = new Flyout())
        {
            // Windows lets a program take the focus, which the card needs to stay open, right after it was used.
            PressAlt();
            card.ShowNear(icon, Devices());
            Wait(1500); // Windows' animation
            Console.WriteLine($"{theme}: card open {card.IsOpen}, at {card.Bounds}");
            Capture(Rectangle.Intersect(Rectangle.Inflate(card.Bounds, 32, 32), screen.Bounds), Path.Combine(folder, $"card-{theme}.png"));
            Capture(screen.Bounds, Path.Combine(folder, $"screen-{theme}.png"));
            card.Dismiss();
        }

        // A tile open on its chart: a controller's week, charged every few days, and a mouse's few weeks on one charge.
        foreach (var id in new[] { "pad", "mouse" })
        {
            using var card = new Flyout { Timelines = Sample };
            PressAlt();
            card.ShowNear(icon, Devices());
            card.Expand(id);
            Wait(1500);
            Capture(Rectangle.Intersect(Rectangle.Inflate(card.Bounds, 32, 32), screen.Bounds), Path.Combine(folder, $"card-{id}-chart-{theme}.png"));
            card.Dismiss();
        }

        // Windows' own menus, to compare with: the taskbar's, and the sound icon's.
        if (Theme.Windows11)
        {
            var bar = screen.Bounds.Bottom - (screen.Bounds.Bottom - screen.WorkingArea.Bottom) / 2;
            Reference(new Point(screen.Bounds.Left + 120, bar), 60, Path.Combine(folder, $"windows-taskbar-menu-{theme}.png"));
            Reference(new Point(screen.Bounds.Right - 128, bar), -60, Path.Combine(folder, $"windows-sound-menu-{theme}.png"));

            // A classic menu Windows draws itself, as Gearfuel's is: a window's system menu, opened with Alt+Space.
            using var window = new Form { Text = "Classic menu", StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(80, 80, 420, 300) };
            PressAlt();
            window.Show();
            window.Activate();
            Wait(800);
            // The menu holds this thread while it's open, so a timer takes the screenshot, then closes it.
            using var shot = new System.Windows.Forms.Timer { Interval = 1000 };
            shot.Tick += (_, _) =>
            {
                shot.Stop();
                Capture(Rectangle.Intersect(new Rectangle(60, 60, 460, 420), screen.Bounds), Path.Combine(folder, $"windows-classic-menu-{theme}.png"));
                EndMenu();
            };
            shot.Start();
            keybd_event(0x12, 0, 0, 0); // Alt
            Press(0x20); // Space
            keybd_event(0x12, 0, 0x2, 0);
            Wait(2000);
            shot.Stop();
            window.Close();
        }

        // The menu waits for a choice; a timer types R, which opens Ring color's submenu, takes the screenshot, then
        // closes it.
        using var menu = new TrayMenu();
        using var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        var selected = false;
        timer.Tick += (_, _) =>
        {
            if (!selected)
            {
                selected = true;
                Press(0x52); // R
                return;
            }
            timer.Stop();
            var area = new Rectangle(icon.X - 360, icon.Y - 360, 400, 400);
            Capture(Rectangle.Intersect(area, screen.Bounds), Path.Combine(folder, $"menu-{theme}.png"));
            EndMenu();
        };
        timer.Start();
        PressAlt();
        menu.Show(icon,
        [
            new("Gearfuel 1.0.0", () => { }),
            new("Copy diagnostics", () => { }),
            TrayMenuItem.Separator,
            new("Ring color", Submenu: [new("Default", () => { }, Checked: true), new("Blue", () => { })]),
            new("Charge reminders", () => { }, Checked: true),
            new("Start with Windows", () => { }, Checked: true),
            TrayMenuItem.Separator,
            new("Exit", () => { }, TrayMenu.ExitIcon),
        ]);
    }

    // Right-clicks a spot, points at the last item of the menu that opens there, captures the screen's lower part,
    // then closes the menu.
    static void Reference(Point at, int across, string path)
    {
        const uint rightDown = 0x8, rightUp = 0x10;
        SetCursorPos(at.X, at.Y);
        mouse_event(rightDown, 0, 0, 0, 0);
        mouse_event(rightUp, 0, 0, 0, 0);
        Wait(1500);
        SetCursorPos(at.X + across, at.Y - 45);
        Wait(800);
        var screen = Screen.PrimaryScreen!.Bounds;
        Capture(new Rectangle(screen.Left, screen.Bottom - 420, screen.Width, 420), path);
        Press(0x1B); // Escape
        Wait(500);
    }

    static void Press(byte key)
    {
        keybd_event(key, 0, 0, 0);
        keybd_event(key, 0, 0x2, 0);
    }

    // Every kind of box: low, normal, charging, asleep, and without a level.
    static IReadOnlyList<DeviceStatus> Devices() =>
    [
        new("pad", "DualShock 4", 25, false, new TimeLeft(TimeSpan.FromMinutes(58)), TimeSpan.Zero) { AtYourPace = new(TimeSpan.FromDays(2)) },
        new("mouse", "Razer DeathAdder V3 HyperSpeed", 34, false, new TimeLeft(TimeSpan.FromHours(42)), TimeSpan.Zero) { AtYourPace = new(TimeSpan.FromDays(9)) },
        new("keys", "PRO X TKL", 48, false, new TimeLeft(TimeSpan.FromHours(65)), TimeSpan.FromHours(2)),
        new("headset", "Arctis Nova 7", 60, true, new TimeLeft(TimeSpan.FromMinutes(40)), TimeSpan.Zero),
        new("sense", "DualSense", 0, false, null, TimeSpan.Zero) { NoLevel = Gearfuel.Devices.PlayStationControllers.NotInFullMode },
    ];

    // Made-up history, read as Gearfuel reads: every minute while in use in the evenings, charged when low.
    static Timeline? Sample(string id) => id switch
    {
        "pad" => Simulate(id, days: 9, start: 70, perHour: 12, step: 10, evening: (19, 22), chargeBelow: 30),
        "mouse" => Simulate(id, days: 26, start: 60, perHour: 0.83, step: 100 / 255.0, evening: (18, 23), chargeBelow: 20),
        _ => null,
    };

    static Timeline? Simulate(string id, int days, double start, double perHour, double step, (int From, int To) evening, double chargeBelow)
    {
        var log = new BatteryLog(null);
        var level = start;
        var today = DateTime.Today;
        double Reported() => Math.Round(level / step) * step;
        for (var day = days; day >= 0; day--)
        {
            var date = today.AddDays(-day);
            if (level < chargeBelow)
            {
                for (var at = date.AddHours(10); level < 100; at = at.AddMinutes(1))
                {
                    level = Math.Min(100, level + 40 / 60.0);
                    log.Observe(id, Reported(), true, at, step);
                }
                log.Observe(id, Reported(), false, date.AddHours(12), step);
            }
            for (var at = date.AddHours(evening.From); at < date.AddHours(evening.To) && at < DateTime.Now; at = at.AddMinutes(1))
            {
                level -= perHour / 60;
                log.Observe(id, Reported(), false, at, step);
            }
        }
        return log.Timeline(id);
    }

    static void Capture(Rectangle area, string path)
    {
        using var image = new Bitmap(area.Width, area.Height);
        using (var g = Graphics.FromImage(image))
            g.CopyFromScreen(area.Location, Point.Empty, area.Size);
        image.Save(path, ImageFormat.Png);
    }

    static void Wait(int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < until)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }

    static void PressAlt()
    {
        const byte alt = 0x12;
        const uint keyUp = 0x2;
        keybd_event(alt, 0, 0, 0);
        keybd_event(alt, 0, keyUp, 0);
    }

    [LibraryImport("user32.dll")]
    private static partial void keybd_event(byte key, byte scan, uint flags, nint extraInfo);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EndMenu();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCursorPos(int x, int y);

    [LibraryImport("user32.dll")]
    private static partial void mouse_event(uint flags, int dx, int dy, int data, nint extraInfo);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeoutW(nint window, uint message, nint wParam, string lParam, uint flags, uint timeout, out nint result);
}
