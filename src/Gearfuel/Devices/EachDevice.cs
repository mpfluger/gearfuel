using System.ComponentModel;

namespace Gearfuel.Devices;

static class EachDevice
{
    /// <summary>
    /// Reads each device on its own, so one that can't be opened, e.g. a controller another app holds exclusively,
    /// doesn't hide the others. Its failure is logged once rather than at every refresh.
    /// </summary>
    public static async Task<List<BatteryReading>> ReadAsync(IEnumerable<HidDevice> devices, Func<HidDevice, Task<IEnumerable<BatteryReading>>> read)
    {
        var readings = new List<BatteryReading>();
        foreach (var device in devices)
        {
            try
            {
                readings.AddRange(await read(device));
                Diagnostics.Cleared(device.Path);
            }
            catch (Exception e) when (e is IOException or Win32Exception or UnauthorizedAccessException)
            {
                Diagnostics.ReportFailure(device.Path, $"Couldn't read {device.ProductName} ({device.VendorId:X4}:{device.ProductId:X4}): {e.Message}");
            }
        }
        return readings;
    }
}
