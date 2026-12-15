namespace Gearfuel.Tests;

public class ComebackTests
{
    readonly Comeback _comeback = new();

    [Fact]
    public void InputAfterAMinuteAway_RefreshesASecondLater_Once()
    {
        Assert.Null(_comeback.Check(TimeSpan.FromSeconds(75)));

        Assert.Equal(TimeSpan.FromMilliseconds(700), _comeback.Check(TimeSpan.FromMilliseconds(300)));
        Assert.Null(_comeback.Check(TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public void InputNoticedLate_RefreshesRightAway()
    {
        _comeback.Check(TimeSpan.FromSeconds(75));

        Assert.Equal(TimeSpan.Zero, _comeback.Check(TimeSpan.FromSeconds(1.5)));
    }

    [Fact]
    public void ShortPauses_DontRefresh()
    {
        Assert.Null(_comeback.Check(TimeSpan.FromSeconds(40)));

        Assert.Null(_comeback.Check(TimeSpan.FromMilliseconds(200)));
    }
}
