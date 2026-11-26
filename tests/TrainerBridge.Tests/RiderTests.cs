using TrainerBridge.Core;
using TrainerBridge.Core.Menus;
using TrainerBridge.Core.Platform;
using Xunit;

namespace TrainerBridge.Tests;

public class RiderTests
{
    [Theory]
    [InlineData("FTP:\nWeight:\nW/kg:\n250 W\n72 kg\n3.47", 72)]      // the home screen's box, column by column
    [InlineData("FTP: Weight: W/kg:\n250 W 72 kg 3.47", 72)]          // row by row
    [InlineData("Male | 180cm | 72kg", 72)]                            // the pause menu
    [InlineData("Male 1180cm 1 72kg", 72)]                              // as Windows OCR reads it (the bars as 1)
    [InlineData("Male 1180cm 172kg", 72)]                               // and without the space after a bar
    [InlineData("Male 1180cm 1 104kg", 104)]
    [InlineData("250 w / Weight: / 72 kg / W/kg: / 3.47", 72)]         // the home screen as Windows OCR reads it
    [InlineData("Female | 165cm | 55,5 kg", 55.5)]
    [InlineData("Male | 180cm | 159 lbs", 72)]                          // imperial units
    [InlineData("72 kq", 72)]                                           // OCR took g for q
    public void WeightIsReadFromMyWhooshText(string text, double kg) => Assert.Equal(kg, RiderText.Weight(text)!.Value, 0);

    [Theory]
    [InlineData("FTP: Weight: W/kg:\n250 W 3.47")]                      // no weight: W/kg is not one
    [InlineData("Male | 180cm")]
    [InlineData("7 kg")]                                                // not a person's weight
    [InlineData("")]
    public void NoWeightWhereThereIsNone(string text) => Assert.Null(RiderText.Weight(text));

    [Fact]
    public void TheNameIsTheFirstLineWithLetters()
    {
        Assert.Equal("Jane Rider", RiderText.Name("| Jane  Rider .\nPortugal"));
        Assert.Null(RiderText.Name("13\n-"));
    }

    [Fact]
    public void ARiderIsFoundThoughOcrReadsTheirNameALittleDifferently()
    {
        var riders = new List<RiderState> { new() { Name = "Jane Rider" }, new() { Name = "John Smith" } };
        Assert.Same(riders[0], RiderText.Find(riders, "Jane Rlder"));   // l for i
        Assert.Same(riders[1], RiderText.Find(riders, "JOHN SMITH"));
        Assert.Null(RiderText.Find(riders, "Anna Ivanova"));
    }

    sealed class FakeText(Func<int, int, string> byPlace) : ITextReader
    {
        public int Reads;
        public string Read(int x, int y, int width, int height) { Reads++; return byPlace(x, y); }
    }

    static ScreenState On(MenuScreen s, bool front = true) =>
        new(new MenuState(s, s.Targets, 0, null, 1, 1), [], front, DateTime.UtcNow);

    [Fact]
    public void TheRiderIsReadOnceTheHomeScreenHasSettled()
    {
        var now = DateTime.UtcNow;
        var text = new FakeText((x, y) => y < 100 ? "Jane Rider\nPortugal" : "FTP: Weight: W/kg:\n210 W 57 kg 3.68");
        var watch = new RiderWatch(text, () => now, background: false);
        var seen = new List<RiderInfo>();
        watch.Seen += seen.Add;
        watch.OnScreen(On(MenuScreens.Home));                // entered: wait for MyWhoosh's animation
        Assert.Empty(seen);
        now += RiderWatch.Settle;
        watch.OnScreen(On(MenuScreens.Home));
        Assert.Equal([new RiderInfo("Jane Rider", 57)], seen);
        now += TimeSpan.FromSeconds(5);
        watch.OnScreen(On(MenuScreens.Home));                // read once per visit
        Assert.Single(seen);
        watch.OnScreen(On(MenuScreens.Ride));
        watch.OnScreen(On(MenuScreens.Paused));              // the pause menu: read again
        now += RiderWatch.Settle;
        text = new FakeText((x, y) => y < 400 ? "Jane Rider" : "Female | 165cm | 57kg");
        watch = new RiderWatch(text, () => now, background: false);
        watch.Seen += seen.Add;
        watch.OnScreen(On(MenuScreens.Paused));
        now += RiderWatch.Settle;
        watch.OnScreen(On(MenuScreens.Paused));
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public void NothingIsReadOnOtherScreensOrWithMyWhooshBehind()
    {
        var now = DateTime.UtcNow;
        var text = new FakeText((_, _) => "Jane Rider 57 kg");
        var watch = new RiderWatch(text, () => now, background: false);
        foreach (var s in new[] { MenuScreens.Ride, MenuScreens.Settings, MenuScreens.Worlds })
        {
            watch.OnScreen(On(s));
            now += TimeSpan.FromSeconds(2);
            watch.OnScreen(On(s));
        }
        watch.OnScreen(On(MenuScreens.Home, front: false));
        now += TimeSpan.FromSeconds(2);
        watch.OnScreen(On(MenuScreens.Home, front: false));
        Assert.Equal(0, text.Reads);
    }

    [Fact]
    public void AnUnreadableScreenIsTriedThreeTimes()
    {
        var now = DateTime.UtcNow;
        var text = new FakeText((_, _) => "");
        var watch = new RiderWatch(text, () => now, background: false);
        watch.OnScreen(On(MenuScreens.Home));
        for (int i = 0; i < 10; i++)
        {
            now += TimeSpan.FromSeconds(2);
            watch.OnScreen(On(MenuScreens.Home));
        }
        Assert.Equal(3 * 2, text.Reads);                       // name and weight, three tries
    }

    [Fact]
    public void TheMassIsTheRidersWeightPlusTheBikeOnceRead()
    {
        var cfg = new BridgeConfig { RiderMassKg = 75, BikeMassKg = 11 };
        Assert.Equal(75, cfg.MassKg);
        cfg.AppRiderWeightKg = 57;
        Assert.Equal(68, cfg.MassKg);
        Assert.DoesNotContain("AppRiderWeightKg", cfg.ToJson());   // read every session, never saved
    }
}
