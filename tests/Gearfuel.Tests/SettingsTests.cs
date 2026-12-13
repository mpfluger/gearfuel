namespace Gearfuel.Tests;

public sealed class SettingsTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"gearfuel-settings-{Guid.NewGuid()}.json");

    [Fact]
    public void FileFromAnOlderVersion_KeepsItsChoices_AndGetsDefaultsForNewOnes()
    {
        File.WriteAllText(_path, """{"RingColor":"Purple"}""");

        Assert.Equal(new Settings(RingColor.Purple, ChargeReminders: true), Settings.Load(_path));
    }

    [Fact]
    public void FileWithAChoiceNoLongerOffered_KeepsTheOthers()
    {
        File.WriteAllText(_path, """{"RingColor":"Pink","ChargeReminders":false,"DaysAtYourPace":false}""");

        Assert.Equal(new Settings(RingColor.Pink, ChargeReminders: false), Settings.Load(_path));
    }

    [Theory]
    [InlineData(null)] // first start
    [InlineData("""{"RingColor":"Teal"}""")] // a color a later version added, or a typo
    [InlineData("not json")]
    public void MissingOrUnreadableFile_FallsBackToTheDefaults(string? contents)
    {
        if (contents is not null) File.WriteAllText(_path, contents);

        Assert.Equal(new Settings(), Settings.Load(_path));
    }

    [Fact]
    public void Saving_ReplacesTheFileWhole_AndLeavesNothingBeside()
    {
        File.WriteAllText(_path, """{"RingColor":"Purple","ChargeReminders":false,"SomethingLonger":"than what replaces it"}""");

        new Settings(RingColor.Blue).Save(_path);

        Assert.Equal(new Settings(RingColor.Blue), Settings.Load(_path));
        Assert.False(File.Exists(_path + ".tmp"));
    }

    public void Dispose() => File.Delete(_path);
}
