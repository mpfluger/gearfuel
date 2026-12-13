using System.Runtime.InteropServices;
using System.Windows.Forms;
using Accessibility;

namespace Gearfuel.Tests;

public class TrayMenuTests
{
    static readonly IReadOnlyList<TrayMenuItem> Items =
        [new("Gearfuel 1.0.0"), new("Copy diagnostics"), TrayMenuItem.Separator, new("Ring color"), new("Charge reminders"), new("Exit")];

    [Fact]
    public void ALetter_ChoosesTheOnlyItemStartingWithIt()
    {
        Assert.Equal((5, true), TrayMenu.ItemForLetter(Items, 'e', -1));
        Assert.Equal((3, true), TrayMenu.ItemForLetter(Items, 'R', 0));
    }

    [Fact]
    public void ALetter_SharedByItems_HighlightsTheNextOne()
    {
        Assert.Equal((1, false), TrayMenu.ItemForLetter(Items, 'c', -1));
        Assert.Equal((4, false), TrayMenu.ItemForLetter(Items, 'c', 1));
        Assert.Equal((1, false), TrayMenu.ItemForLetter(Items, 'c', 4));
    }

    [Fact]
    public void ALetter_NoItemStartsWith_IsIgnored() => Assert.Null(TrayMenu.ItemForLetter(Items, 'z', -1));

    // On Windows 10, Gearfuel draws the items itself, which leaves them without text unless it supplies their names.
    [Fact]
    public void Items_AreNamedForScreenReaders()
    {
        using var trayMenu = new TrayMenu();
        var menu = trayMenu.Build([new("Gearfuel 1.0.0", () => { }), TrayMenuItem.Separator, new("Exit", () => { })]);
        using var window = new Form();
        // Screen readers' view of a menu is read here through a menu bar holding it, as an open popup isn't at hand.
        var bar = CreateMenu();
        try
        {
            AppendMenuW(bar, MfPopup, menu, "Gearfuel");
            SetMenu(window.Handle, bar);
            var iid = typeof(IAccessible).GUID;
            Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(window.Handle, ObjIdMenu, ref iid, out var menuBar));
            var items = (IAccessible)((IAccessible)((IAccessible)menuBar).get_accChild(1)).get_accChild(1);

            Assert.Equal(["Gearfuel 1.0.0", null, "Exit"], Enumerable.Range(1, items.accChildCount).Select(i => items.get_accName(i)).ToArray());
        }
        finally
        {
            SetMenu(window.Handle, 0);
            RemoveMenu(bar, 0, MfByPosition); // the menu itself goes as the tray menu does
            DestroyMenu(bar);
            trayMenu.Destroy(menu);
        }
    }

    const uint MfPopup = 0x10, MfByPosition = 0x400, ObjIdMenu = 0xFFFFFFFD;

    [DllImport("user32.dll")]
    static extern nint CreateMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool AppendMenuW(nint menu, uint flags, nint id, string text);

    [DllImport("user32.dll")]
    static extern bool SetMenu(nint window, nint menu);

    [DllImport("user32.dll")]
    static extern bool RemoveMenu(nint menu, uint position, uint flags);

    [DllImport("user32.dll")]
    static extern bool DestroyMenu(nint menu);

    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(nint window, uint objectId, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object accessible);
}
