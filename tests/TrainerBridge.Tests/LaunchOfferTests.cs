using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Tests;

public class LaunchOfferTests
{
    sealed class App : IAppLauncher
    {
        public bool IsRunning { get; set; }
        public int Launches { get; private set; }
        public bool Launch() { Launches++; return true; }
    }

    [Fact]
    public void AWokenClickOffersToStartMyWhooshHoldYThenAConfirms()
    {
        var app = new App();
        var offer = new LaunchOffer(app, holdMs: 50, checkEvery: TimeSpan.Zero);
        offer.Tick(clickConnected: false);
        offer.Tick(clickConnected: true);                      // the Click woke up and connected
        Assert.Equal(LaunchStage.Offer, offer.Stage);

        Assert.True(offer.Pressed(ClickButtons.Y));            // hold Y...
        Assert.True(SpinWait.SpinUntil(() => offer.Stage == LaunchStage.Confirm, 10_000));
        Assert.Equal(LaunchStage.Confirm, offer.Stage);
        Assert.Equal(ClickButtons.Y, offer.Released(ClickButtons.Y)); // its release is the offer's too
        Assert.Equal(0, app.Launches);

        Assert.True(offer.Pressed(ClickButtons.A));            // ...then A starts MyWhoosh
        Assert.Equal(1, app.Launches);
        Assert.Equal(LaunchStage.None, offer.Stage);
    }

    [Fact]
    public void AShortYDoesNotAskAndAnyOtherButtonCancelsTheQuestion()
    {
        var app = new App();
        var offer = new LaunchOffer(app, holdMs: 100, checkEvery: TimeSpan.Zero);
        Assert.True(offer.Pressed(ClickButtons.Plus));         // a press while MyWhoosh is closed: shows the offer
        Assert.Equal(LaunchStage.Offer, offer.Stage);
        offer.Released(ClickButtons.Plus);

        offer.Pressed(ClickButtons.Y);
        offer.Released(ClickButtons.Y);                        // let go before the hold time
        Thread.Sleep(250);
        Assert.Equal(LaunchStage.Offer, offer.Stage);

        offer.Pressed(ClickButtons.Y);
        Assert.True(SpinWait.SpinUntil(() => offer.Stage == LaunchStage.Confirm, 10_000));
        offer.Released(ClickButtons.Y);
        offer.Pressed(ClickButtons.B);                         // not A: cancelled
        Assert.Equal(LaunchStage.None, offer.Stage);
        Assert.Equal(0, app.Launches);
    }

    [Fact]
    public void MyWhooshOnAnotherDeviceMeansNoOffer()
    {
        var app = new App();                                   // not running on this PC...
        var offer = new LaunchOffer(app, holdMs: 50, checkEvery: TimeSpan.Zero);
        offer.Tick(clickConnected: false, appConnected: true); // ...but connected to the bridge (a tablet)
        offer.Tick(clickConnected: true, appConnected: true);  // the Click reconnected after its keep-alive RESET
        Assert.Equal(LaunchStage.None, offer.Stage);
        Assert.False(offer.Pressed(ClickButtons.Plus));        // the press is a shift, not the offer's
        Assert.Equal(0, app.Launches);
    }

    [Fact]
    public void HoldingYFillsItsRing()
    {
        var offer = new LaunchOffer(new App(), holdMs: 80, checkEvery: TimeSpan.Zero);
        var seen = new List<HoldStage>();
        var downs = new HashSet<DateTime>();
        offer.Holding += (stage, down) => { lock (seen) { seen.Add(stage); downs.Add(down); } };
        offer.Pressed(ClickButtons.Plus);                      // shows the offer: no hold
        offer.Released(ClickButtons.Plus);
        Assert.Empty(seen);

        offer.Pressed(ClickButtons.Y);                         // let go early: the ring goes back
        offer.Released(ClickButtons.Y);
        Assert.Equal([HoldStage.Started, HoldStage.Released], seen);

        offer.Pressed(ClickButtons.Y);                         // held: the ring fills and flashes, then the question
        Assert.True(SpinWait.SpinUntil(() => offer.Stage == LaunchStage.Confirm, 10_000));
        Assert.True(SpinWait.SpinUntil(() => { lock (seen) return seen.Count == 4; }, 10_000));
        offer.Released(ClickButtons.Y);                        // after it fired: nothing more
        Assert.Equal([HoldStage.Started, HoldStage.Released, HoldStage.Started, HoldStage.Fired], seen);
        Assert.Equal(2, downs.Count);                          // each hold by when it went down
    }

    [Fact]
    public void NothingIsOfferedWhileMyWhooshRunsAndTheOfferEndsWhenItStarts()
    {
        var app = new App { IsRunning = true };
        var offer = new LaunchOffer(app, holdMs: 50, checkEvery: TimeSpan.Zero);
        offer.Tick(false);
        offer.Tick(true);
        Assert.Equal(LaunchStage.None, offer.Stage);
        Assert.False(offer.Pressed(ClickButtons.Plus));        // the buttons are the bridge's (gears, menus)

        app.IsRunning = false;
        offer.Tick(true);                                      // the tick notices (a press never looks for the process)
        offer.Pressed(ClickButtons.Plus);
        Assert.Equal(LaunchStage.Offer, offer.Stage);
        app.IsRunning = true;                                  // started some other way
        offer.Tick(true);
        Assert.Equal(LaunchStage.None, offer.Stage);
    }
}
