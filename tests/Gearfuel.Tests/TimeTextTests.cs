namespace Gearfuel.Tests;

public class TimeTextTests
{
    [Theory]
    [InlineData(0.5, "1m")] // never "0m"
    [InlineData(59, "59m")]
    [InlineData(60, "1h")]
    [InlineData(2 * 24 * 60 - 1, "47h")]
    [InlineData(2 * 24 * 60, "2d")]
    [InlineData(14 * 24 * 60 - 1, "13d")]
    [InlineData(14 * 24 * 60, "2w")]
    [InlineData(21 * 24 * 60, "3w")]
    public void Short_UsesOneNumberAndTheLargestUnitThatFits(double minutes, string text) =>
        Assert.Equal(text, TimeText.Short(TimeSpan.FromMinutes(minutes)));

    [Theory]
    [InlineData(30, "30m")]
    [InlineData(72 * 60, "72h")] // not "3d"
    public void Hours_StaysInHours_PastTwoDays(double minutes, string text) =>
        Assert.Equal(text, TimeText.Hours(TimeSpan.FromMinutes(minutes)));
}
