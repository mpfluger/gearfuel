namespace Gearfuel.Tests;

public class InputPauseTests
{
    [Fact]
    public void AfterASecondWithoutInput_GoesAhead() => Assert.Null(InputPause.Remaining(TimeSpan.FromSeconds(3), TimeSpan.Zero));

    [Fact]
    public void RightAfterInput_WaitsOutTheRestOfTheSecond() =>
        Assert.Equal(TimeSpan.FromMilliseconds(700), InputPause.Remaining(TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(5)));

    [Fact]
    public void ThroughNonstopInput_GoesAheadBeforeTheNextRefresh() =>
        Assert.Null(InputPause.Remaining(TimeSpan.Zero, InputPause.Longest));
}
