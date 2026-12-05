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
        Assert.Equal(RideMode.Sim, sw.Mode(FreeRide));                 // the first time: as MyWhoosh asks
        Assert.False(sw.Remembers(FreeRide));
        Assert.Equal([RideMode.Sim, RideMode.Flat, RideMode.Erg], RideSwitch.Available(FreeRide));
        Assert.Equal(RideMode.Flat, sw.Next(FreeRide, powerNowW: 140)); // FLAT: the gears at 0 %
        Assert.True(sw.Remembers(FreeRide));
        Assert.False(sw.OwnErg(FreeRide));
        Assert.Equal(RideMode.Erg, sw.NextMode(FreeRide));
        Assert.Equal(RideMode.Erg, sw.Next(FreeRide, powerNowW: 183.4));
        Assert.True(sw.OwnErg(FreeRide));
        Assert.Equal(185, sw.OwnW);                                      // rounded to 5 W: nothing jumps
        sw.Step(1);
        sw.Step(1);
        sw.Step(-1);
        Assert.Equal(195, sw.OwnW);
        Assert.Equal(RideMode.Sim, sw.Next(FreeRide, powerNowW: 190));
        // SIM chosen, but MyWhoosh sends no grades (Gradient off, or before its first command): FLAT, not "as chosen"
        Assert.Equal(RideMode.Flat, sw.Mode(Nothing));
        Assert.False(sw.Remembers(Nothing));
        Assert.True(sw.Remembers(FreeRide));
        sw.Next(FreeRide, 0);
        sw.Next(FreeRide, 0);                                            // ERG again while standing: the last own power
        Assert.Equal(195, sw.OwnW);
    }

    [Fact]
    public void BHeldInAWorkoutIsForThatWorkoutTheNextStartsInTheModeSetBeforeIt()
    {
        var sw = new RideSwitch(10, 1000);
        Assert.Equal(RideMode.Erg, sw.WorkoutStart);            // the first time: as MyWhoosh asks
        Assert.Equal(RideMode.Flat, sw.Next(Workout, 200));     // FLAT within the workout (the D500's cadence at a rest...)
        Assert.Equal(RideMode.Flat, sw.Mode(Workout));
        Assert.True(sw.ChosenInWorkout(Workout));
        Assert.False(sw.Remembers(Workout));
        Assert.Equal(RideMode.Erg, sw.WorkoutStart);            // ...not for the next one
        Assert.False(sw.Remembered.ContainsKey(RideContext.Workout));
        Assert.Equal(RideMode.Sim, sw.Mode(FreeRide));          // the other modes do not see it
        sw.EndWorkout();                                        // the workout over: the next one starts in ERG
        Assert.Equal(RideMode.Erg, sw.Mode(Workout));
        Assert.False(sw.ChosenInWorkout(Workout));

        // set before the start (B held on the workout's screen): remembered, the next workouts start in it
        Assert.Equal(RideMode.Flat, sw.NextWorkoutStart());
        Assert.Equal(RideMode.Flat, sw.Mode(Workout));
        Assert.True(sw.Remembers(Workout));
        Assert.Equal(RideMode.Erg, sw.Next(Workout, 200));      // ERG within this one...
        Assert.True(sw.ChosenInWorkout(Workout));
        sw.EndWorkout();
        Assert.Equal(RideMode.Flat, sw.Mode(Workout));          // ...the next one in FLAT again
        Assert.Equal(RideMode.Erg, sw.NextWorkoutStart());      // and back: ERG
        Assert.Equal(RideMode.Erg, sw.WorkoutStart);

        // switched before the start while a choice within a workout stood: the start mode wins
        sw.Next(Workout, 200);
        Assert.Equal(RideMode.Flat, sw.Mode(Workout));
        Assert.Equal(RideMode.Flat, sw.NextWorkoutStart());
        Assert.Null(sw.ThisWorkout);
        // another account: their own start mode, nothing chosen within a workout carried over
        sw.Next(Workout, 200);
        sw.Remembered = new Dictionary<RideContext, RideMode>();
        Assert.Null(sw.ThisWorkout);
        Assert.Equal(RideMode.Erg, sw.Mode(Workout));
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
    public void InAWorkoutErgTheFirstTimeAndFlatTheOtherNoSimWithoutGrades()
    {
        var sw = new RideSwitch(10, 1000);
        Assert.Equal(RideMode.Erg, sw.Mode(Workout));
        Assert.False(sw.OwnErg(Workout));                      // the workout's targets, not an own power
        Assert.Equal([RideMode.Flat, RideMode.Erg], RideSwitch.Available(Workout));
        Assert.Equal(RideMode.Flat, sw.Next(Workout, powerNowW: 200));
        Assert.Equal(RideSwitch.DefaultW, sw.OwnW);            // the own power is not touched
        Assert.Equal(RideMode.Erg, sw.Next(Workout, 200));
        Assert.Equal(RideMode.Erg, sw.Mode(Workout));
    }

    [Fact]
    public void FreeRideAndAfterAWorkoutStartInTheModeChosenForThemLastTime()
    {
        var sw = new RideSwitch(10, 1000);
        sw.NextWorkoutStart();                                  // workouts start in FLAT
        sw.Next(FreeRide, 150);                                 // FLAT in free ride...
        sw.Next(FreeRide, 150);                                 // ...then ERG
        Assert.Equal(RideMode.Flat, sw.Mode(Workout));          // the next workout: its start mode
        Assert.Equal(RideMode.Erg, sw.Mode(FreeRide));          // free ride: the own ERG, as last time
        Assert.Equal(RideMode.Flat, sw.Mode(AfterWorkout));     // after a workout: its own (FLAT the first time)
        sw.Next(AfterWorkout, 160);
        sw.Next(AfterWorkout, 160);                             // FLAT -> ERG -> SIM: the route's grades
        Assert.Equal(RideMode.Sim, sw.Mode(AfterWorkout));
        Assert.Equal(RideMode.Erg, sw.Mode(FreeRide));          // the others stay

        // MyWhoosh connected and sending nothing yet: free ride's mode where it can be, FLAT for a SIM without grades
        Assert.Equal(RideMode.Erg, sw.Mode(Nothing));
        sw.Next(FreeRide, 0);                                   // ERG -> SIM
        Assert.Equal(RideMode.Flat, sw.Mode(Nothing));
        Assert.Equal([RideMode.Flat, RideMode.Erg], RideSwitch.Available(Nothing));
    }

    [Fact]
    public void EachAccountHasItsOwnModesAndTheySurviveARestart()
    {
        var anna = new RiderState { Name = "Anna" };
        var bob = new RiderState { Name = "Bob" };
        var sw = new RideSwitch(10, 1000) { Remembered = anna.Modes };
        sw.NextWorkoutStart();                                  // Anna: workouts start in FLAT
        sw.Remembered = bob.Modes;
        Assert.Equal(RideMode.Erg, sw.Mode(Workout));           // Bob has chosen nothing: the workout's ERG
        sw.Remembered = anna.Modes;
        Assert.Equal(RideMode.Flat, sw.Mode(Workout));

        var path = Path.Combine(Path.GetTempPath(), $"tb-state-{Guid.NewGuid():N}.json");
        try
        {
            new BridgeState { Riders = [anna, bob], Modes = new() { [RideContext.FreeRide] = RideMode.Erg } }.Save(path);
            Assert.Contains("\"Workout\":\"Flat\"", File.ReadAllText(path));   // readable names, not numbers
            var back = BridgeState.Load(path)!;
            Assert.Equal(RideMode.Flat, back.Riders.Single(r => r.Name == "Anna").Modes[RideContext.Workout]);
            Assert.Empty(back.Riders.Single(r => r.Name == "Bob").Modes);
            Assert.Equal(RideMode.Erg, back.Modes[RideContext.FreeRide]);
        }
        finally { File.Delete(path); }
    }
}