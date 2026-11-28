using TrainerBridge.Core;
using Xunit;

namespace TrainerBridge.Tests;

public class ErgTests
{
    [Fact]
    public void AWorkoutWaitingForTheRiderKeepsItsTarget()
    {
        var silence = new ErgSilence();
        silence.Target();                                    // the workout loaded: 113 W, then nothing for minutes
        for (int i = 0; i < 4 * 180; i++)
            Assert.False(silence.Tick(0.25, pedalling: false));
        for (int i = 0; i < 4 * 5; i++)                       // the first strokes: MyWhoosh answers within 5 s
            Assert.False(silence.Tick(0.25, pedalling: true));
        silence.Target();
        for (int i = 0; i < 4 * 15; i++)
            Assert.False(silence.Tick(0.25, pedalling: true));
    }

    [Fact]
    public void PedallingWithoutTargetsMeansErgIsOff()
    {
        var silence = new ErgSilence();
        silence.Target();
        int ticks = 0;
        while (!silence.Tick(0.25, pedalling: ticks % 2 == 0))   // a pause in the middle does not count
            ticks++;
        Assert.InRange(ticks / 2 * 0.25, ErgSilence.Limit.TotalSeconds - 0.5, ErgSilence.Limit.TotalSeconds + 0.5);
    }

    [Fact]
    public void InFreeRideTheSwitchHoldsThePowerRiddenNow()
    {
        var sw = new RideSwitch(stepW: 10, maxW: 1000);
        sw.Toggle(appErg: false, powerNowW: 183.4);
        Assert.True(sw.OwnErg(appErg: false));
        Assert.Equal(185, sw.OwnW);                          // rounded to 5 W: nothing jumps
        sw.Step(1);
        sw.Step(1);
        sw.Step(-1);
        Assert.Equal(195, sw.OwnW);
        sw.Toggle(appErg: false, powerNowW: 190);             // back to SIM
        Assert.False(sw.On);
        sw.Toggle(appErg: false, powerNowW: 0);               // standing: the last own power
        Assert.Equal(195, sw.OwnW);
    }

    [Fact]
    public void TheOwnPowerStaysWithinLimits()
    {
        var sw = new RideSwitch(stepW: 50, maxW: 400);
        sw.SetOwn(0);
        Assert.Equal(RideSwitch.DefaultW, sw.OwnW);           // never used: 150 W
        for (int i = 0; i < 10; i++) sw.Step(-1);
        Assert.Equal(RideSwitch.MinW, sw.OwnW);
        for (int i = 0; i < 20; i++) sw.Step(1);
        Assert.Equal(400, sw.OwnW);
    }

    [Fact]
    public void InAWorkoutTheSwitchMeansGears()
    {
        var sw = new RideSwitch(10, 1000);
        sw.Toggle(appErg: true, powerNowW: 200);
        Assert.True(sw.Gears(appErg: true));
        Assert.False(sw.OwnErg(appErg: true));
        Assert.Equal(RideSwitch.DefaultW, sw.OwnW);           // the own power is not touched
        Assert.False(sw.Follow(appErg: true));                // the workout's next targets: still on
        Assert.True(sw.On);
    }

    [Fact]
    public void MyWhooshChangingModeItselfEndsTheSwitch()
    {
        var sw = new RideSwitch(10, 1000);
        sw.Toggle(appErg: true, powerNowW: 200);
        Assert.True(sw.Follow(appErg: false));                // ERG switched off in MyWhoosh: its SIM again
        Assert.False(sw.On);

        sw.Toggle(appErg: false, powerNowW: 150);             // own ERG in free ride...
        Assert.False(sw.Follow(appErg: false));               // ...its grades keep coming: still on
        Assert.True(sw.Follow(appErg: true));                 // MyWhoosh sends ERG targets: they win
        Assert.False(sw.On);
    }
}
