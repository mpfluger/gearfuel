namespace Gearfuel.Tests;

public class TrayIconTests
{
    [Fact]
    public void RemovingTheIcon_DoesntNeedItsImage()
    {
        // As at exit: the image is disposed along with the rest, possibly before the icon is removed.
        var image = RingIcon.Render([]);
        var trayIcon = new TrayIcon(image);
        trayIcon.Show();
        image.Dispose();

        trayIcon.Dispose();
    }
}
