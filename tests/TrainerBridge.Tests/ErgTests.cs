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

    static readonly RideSwitch.App FreeRide = new(Erg: false, Grades: true, AfterWorkout: false);
    static readonly RideSwitch.App Workout = new(Erg: true, Grades: false, AfterWorkout: false);
    static readonly RideSwitch.App AfterWorkout = new(Erg: false, Grades: true, AfterWorkout: true);
    static readonly RideSwitch.App Nothing = new(Erg: false, Grades: false, AfterWorkout: false);

    [Fact]
    public void InFreeRideBHeldGoesSimFlatErgAndTheOwnErgHoldsThePowerRiddenNow()
    {
        var sw = new RideSwitch(stepW: 10, maxW: 1000);
        Assert.Equal(RideMode.Sim, sw.Mode(FreeRide));                 // as MyWhoosh asks
        Assert.Equal([RideMode.Sim, RideMode.Flat, RideMode.Erg], RideSwitch.Available(FreeRide));
        Assert.Equal(RideMode.Flat, sw.Next(FreeRide, powerNowW: 140)); // FLAT: the gears at 0 %
        Assert.True(sw.On);
        Assert.False(sw.OwnErg(FreeRide));
        Assert.Equal(RideMode.Erg, sw.NextMode(FreeRide));
        Assert.Equal(RideMode.Erg, sw.Next(FreeRide, powerNowW: 183.4));
        Assert.True(sw.OwnErg(FreeRide));
        Assert.Equal(185, sw.OwnW);                                      // rounded to 5 W: nothing jumps
        sw.Step(1);
        sw.Step(1);
        sw.Step(-1);
        Assert.Equal(195, sw.OwnW);
        Assert.Equal(RideMode.Sim, sw.Next(FreeRide, powerNowW: 190));   // round to MyWhoosh's grades: no choice any more
        Assert.False(sw.On);
        sw.Next(FreeRide, 0);
        sw.Next(FreeRide, 0);                                            // ERG again while standing: the last own power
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
    public void InAWorkoutErgIsTheDefaultAndFlatTheOtherNoSimWithoutGrades()
    {
        var sw = new RideSwitch(10, 1000);
        Assert.Equal(RideMode.Erg, sw.Mode(Workout));
        Assert.False(sw.OwnErg(Workout));                      // the workout's targets, not an own power
        Assert.Equal([RideMode.Flat, RideMode.Erg], RideSwitch.Available(Workout));
        Assert.Equal(RideMode.Flat, sw.Next(Workout, powerNowW: 200));
        Assert.Equal(RideSwitch.DefaultW, sw.OwnW);            // the own power is not touched
        Assert.False(sw.Follow(appErg: true));                 // the workout's next targets: still FLAT
        Assert.Equal(RideMode.Flat, sw.Mode(Workout));
        Assert.Equal(RideMode.Erg, sw.Next(Workout, 200));     // back to the workout's ERG
        Assert.False(sw.On);
    }

    [Fact]
    public void AfterAWorkoutFlatIsTheDefaultAndSimCanBeChosen()
    {
        var sw = new RideSwitch(10, 1000);
        Assert.Equal(RideMode.Flat, sw.Mode(AfterWorkout));
        Assert.Equal(RideMode.Erg, sw.Next(AfterWorkout, 160));
        Assert.True(sw.OwnErg(AfterWorkout));
        Assert.Equal(RideMode.Sim, sw.Next(AfterWorkout, 160)); // the route's grades again
        Assert.Equal(RideMode.Flat, sw.Next(AfterWorkout, 160));
        Assert.False(sw.On);
        // MyWhoosh connected but sending nothing yet: FLAT, and no SIM to choose
        Assert.Equal(RideMode.Flat, sw.Mode(Nothing));
        Assert.Equal([RideMode.Flat, RideMode.Erg], RideSwitch.Available(Nothing));
    }

    [Fact]
    public void MyWhooshChangingModeItselfEndsTheChoice()
    {
        var sw = new RideSwitch(10, 1000);
        sw.Next(Workout, 200);                                  // FLAT in the workout
        Assert.True(sw.Follow(appErg: false));                  // the workout is over: MyWhoosh decides again
        Assert.False(sw.On);

        sw.Next(FreeRide, 150);                                 // FLAT in free ride...
        Assert.False(sw.Follow(appErg: false));                 // ...its grades keep coming: still FLAT
        Assert.True(sw.Follow(appErg: true));                   // a workout starts: its ERG
        Assert.False(sw.On);
        // a choice MyWhoosh cannot give now counts as none (SIM chosen, then no grades)
        sw.Next(FreeRide, 0); sw.Next(FreeRide, 0); sw.Next(AfterWorkout, 0);
        Assert.Equal(RideMode.Flat, sw.Mode(Nothing));
    }
}