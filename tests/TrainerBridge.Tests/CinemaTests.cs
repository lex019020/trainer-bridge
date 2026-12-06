using TrainerBridge.Core;

namespace TrainerBridge.Tests;

public class CinemaTests
{
    static readonly DateTime T0 = new(2026, 12, 6, 18, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("vlc", true)]
    [InlineData("chrome", true)]
    [InlineData("msedge", true)]
    [InlineData("firefox", true)]
    [InlineData("ApplicationFrameHost", true)]   // a Store app's film (Netflix, Movies & TV)
    [InlineData("MyWhoosh", false)]
    [InlineData("MyWhoosh-Win64-Shipping", false)]
    [InlineData("ZwiftApp", false)]
    [InlineData("TrainerBridge", false)]
    [InlineData("explorer", false)]
    [InlineData("LockApp", false)]
    [InlineData("?", false)]
    [InlineData("", false)]
    public void FilmsAreAnyAppButMyWhooshZwiftTheBridgeAndWindows(string process, bool film) =>
        Assert.Equal(film, Cinema.Counts(process));

    [Fact]
    public void ItStartsAfterASecondOfAFilmAndEndsASecondAfterIt()
    {
        var c = new Cinema();
        Assert.False(c.Update(true, T0));
        Assert.False(c.Update(true, T0.AddMilliseconds(500)));
        Assert.True(c.Update(true, T0.AddMilliseconds(1000)));
        Assert.True(c.On);
        Assert.False(c.Update(true, T0.AddSeconds(30)));
        Assert.False(c.Update(false, T0.AddSeconds(31)));
        Assert.True(c.On);
        Assert.True(c.Update(false, T0.AddSeconds(32)));
        Assert.False(c.On);
    }

    [Fact]
    public void AltTabOrAWindowFlashingPastChangesNothing()
    {
        var c = new Cinema();
        // a film for half a second, then MyWhoosh again: no cinema mode
        c.Update(true, T0);
        c.Update(true, T0.AddMilliseconds(500));
        c.Update(false, T0.AddMilliseconds(1000));
        Assert.False(c.Update(true, T0.AddMilliseconds(1500)));
        Assert.False(c.On);
        Assert.True(c.Update(true, T0.AddMilliseconds(2500)));
        // during the film, alt-tab to MyWhoosh and back within a second: still on
        Assert.False(c.Update(false, T0.AddSeconds(10)));
        Assert.False(c.Update(false, T0.AddSeconds(10.5)));
        Assert.False(c.Update(true, T0.AddSeconds(11)));
        Assert.False(c.Update(false, T0.AddSeconds(11.5)));
        Assert.True(c.On);
    }

    [Fact]
    public void StopEndsItAtOnce()
    {
        var c = new Cinema();
        c.Update(true, T0);
        c.Update(true, T0.AddSeconds(1));
        Assert.True(c.Stop());
        Assert.False(c.On);
        Assert.False(c.Stop());
        // and it starts again only after a whole second of a film
        Assert.False(c.Update(true, T0.AddSeconds(2)));
        Assert.True(c.Update(true, T0.AddSeconds(3)));
    }
}
