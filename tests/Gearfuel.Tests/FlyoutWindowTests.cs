using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Forms;
using Accessibility;

namespace Gearfuel.Tests;

// The card as a window, never shown: what Windows is given to show, and what screen readers find on it.
public class FlyoutWindowTests
{
    static readonly DateTimeOffset Now = DateTimeOffset.Now;
    // A reading an hour for ten days, so one is near the pointer anywhere along the chart.
    static readonly Timeline History = new(
        [.. Enumerable.Range(0, 241).Select(hour => new Reading(Now.AddHours(hour - 240), 90 - hour / 4, false))], []);

    static readonly IReadOnlyList<DeviceStatus> Devices =
    [
        new("pad", "DualShock 4", 25, false, new(TimeSpan.FromMinutes(58)), TimeSpan.Zero),
        new("mouse", "Razer DeathAdder V3 HyperSpeed", 30, false, new(TimeSpan.FromHours(42)), TimeSpan.Zero),
        new("headset", "Arctis Nova 7", 80, false, null, TimeSpan.Zero),
    ];

    static Flyout HiddenCard()
    {
        var card = new Flyout { Timelines = id => id == "mouse" ? History : null };
        card.Fill(Point.Empty, Devices);
        return card;
    }

    [Fact]
    public void DrawingOnlyWhatChanges_GivesWindowsTheSameAsDrawingItAll() => OnWindowsThread(() =>
    {
        using var card = HiddenCard();
        card.Expand("mouse");
        int Scale(int pixels) => (int)Math.Round(pixels * card.DeviceDpi / 96f);
        using var fonts = new Flyout.Fonts(Scale, Flyout.Style.Current);
        var layout = Flyout.Arrange(Devices, Scale, fonts.Measure, expanded: 1, chevrons: true);
        var boxes = Flyout.Boxes(layout, Devices.Count, Scale).ToList();
        var plot = Flyout.Plot(Flyout.ChartArea(boxes[1], Scale), fonts, Scale);
        Point Along(double part) => new(plot.Left + (int)(plot.Width * part), plot.Top + plot.Height / 2);
        Point Middle(Rectangle box) => new(box.Left + box.Width / 2, box.Top + box.Height / 2);
        void PointAt(Point at) => SendMessage(card.Handle, WmMouseMove, 0, at.Y << 16 | at.X & 0xFFFF);
        void AssertAsDrawnWhole(string when)
        {
            var drawn = card.Published();
            card.RenderWhole();
            var whole = card.Published();
            var differ = Enumerable.Range(0, drawn.Length / 4).Count(p => drawn.AsSpan(p * 4, 4).SequenceCompareTo(whole.AsSpan(p * 4, 4)) != 0);
            Assert.True(differ == 0, $"{when}: {differ} pixels differ from the card drawn whole");
        }

        PointAt(Middle(boxes[0]));
        AssertAsDrawnWhole("pointing at a tile");
        var before = card.Published();
        // The second reading pointed at is drawn over the chart as kept from the first.
        PointAt(Along(0.4));
        PointAt(Along(0.6));
        Assert.False(before.AsSpan().SequenceEqual(card.Published()), "no reading was pointed at");
        AssertAsDrawnWhole("pointing along a chart");
        PointAt(Middle(boxes[2]));
        AssertAsDrawnWhole("leaving the chart for another tile");
    });

    [Fact]
    public void ScreenReaders_FindEachDevice_AndOpenItsChart_EitherWayTheyRead() => OnWindowsThread(() =>
    {
        using var card = HiddenCard();
        var names = Devices.Select(Flyout.DeviceLine).ToArray();

        // UI Automation, as Narrator reads.
        var (type, items, open) = WhilePumping(() =>
        {
            var root = Answered(() => AutomationElement.FromHandle(card.Handle));
            var tiles = root.FindAll(TreeScope.Children, Condition.TrueCondition).Cast<AutomationElement>().ToList();
            var read = tiles.Select(t => (t.Current.Name, t.Current.ControlType, t.Current.AutomationId, Opens: t.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _))).ToList();
            ((ExpandCollapsePattern)tiles[1].GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
            var expanded = (ExpandCollapsePattern)tiles[1].GetCurrentPattern(ExpandCollapsePattern.Pattern);
            return (root.Current.ControlType, read, (expanded.Current.ExpandCollapseState, tiles[1].Current.HelpText));
        });
        Assert.Equal(ControlType.List, type);
        Assert.Equal(names, items.Select(i => i.Name));
        Assert.All(items, i => Assert.Equal(ControlType.ListItem, i.ControlType));
        Assert.Equal(["Device1", "Device2", "Device3"], items.Select(i => i.AutomationId));
        // Only a device with a history opens.
        Assert.Equal([false, true, false], items.Select(i => i.Opens));
        Assert.Equal(ExpandCollapseState.Expanded, open.ExpandCollapseState);
        Assert.StartsWith("Last ", open.HelpText);

        // The older way, as some screen readers still read, made by WinForms from the card's accessible objects.
        var (count, oldNames, state, description, closed) = WhilePumping(() =>
        {
            var iid = typeof(IAccessible).GUID;
            Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(card.Handle, ObjIdClient, ref iid, out var found));
            var list = (IAccessible)found;
            var tiles = Enumerable.Range(1, list.accChildCount).Select(i => (IAccessible)list.get_accChild(i)).ToList();
            var state = (int)tiles[1].get_accState(0);
            var description = tiles[1].get_accDescription(0);
            // Closes the chart opened above.
            tiles[1].accDoDefaultAction(0);
            return (list.accChildCount, tiles.Select(t => t.get_accName(0)).ToArray(), state, description, (int)tiles[1].get_accState(0));
        });
        Assert.Equal(Devices.Count, count);
        Assert.Equal(names, oldNames);
        Assert.Equal(StateExpanded, state & StateExpanded);
        Assert.Equal(open.HelpText, description);
        Assert.Equal(StateCollapsed, closed & (StateExpanded | StateCollapsed));
    });

    const int StateExpanded = 0x200, StateCollapsed = 0x400;
    const uint WmMouseMove = 0x200, ObjIdClient = 0xFFFFFFFC;

    // Windows' windows want a thread of their own that handles their messages, as an app's has.
    static void OnWindowsThread(Action test)
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception e) { failed = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    // UI Automation can fail to reach a window it has only just been asked about, as on GitHub's test machines; asked
    // again a moment later, it answers.
    static T Answered<T>(Func<T> ask)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return ask();
            }
            catch (COMException) when (attempt < 5)
            {
                Thread.Sleep(200);
            }
        }
    }

    // Screen readers ask from outside the window's thread, and wait on it to answer.
    static T WhilePumping<T>(Func<T> read)
    {
        var asked = Task.Run(read);
        while (!asked.IsCompleted)
        {
            Application.DoEvents();
            Thread.Sleep(1);
        }
        return asked.GetAwaiter().GetResult();
    }

    [DllImport("user32.dll")]
    static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(nint window, uint objectId, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object accessible);
}
