using TrainerBridge.Core;

namespace TrainerBridge.Tests;

/// <summary>
/// The ride's decisions (<see cref="RideController"/>): MyWhoosh's commands, the gears, the workout's intensity and the
/// ride modes, with a clock and MyWhoosh's connection in the test's hands (no waits, no devices).
/// </summary>
public class RideControllerTests
{
    /// <summary>A controller with its clock and MyWhoosh's link, and what it sends at once and asks to save.</summary>
    sealed class Ride
    {
        public DateTime Now = new(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);
        public AppLink Link;
        public readonly BridgeConfig Cfg;
        /// <summary>The commands sent at once (a shift, the switch), between ticks.</summary>
        public readonly List<TrainerCommand?> Applied = [];
        public int Saves;
        public readonly RideController R;

        public Ride(BridgeConfig? cfg = null)
        {
            Cfg = cfg ?? new BridgeConfig();
            // MyWhoosh connected 5 min ago, after none for a while before
            Link = new AppLink(1, Now.AddMinutes(-10), Now.AddMinutes(-5));
            R = new RideController(Cfg, () => Now, () => Link, c => Applied.Add(c), () => Saves++);
        }

        public void RequestControl() => R.Command(Ftms.RequestControl());
        public void Sim(double grade) => R.Command((SimParams.Flat with { GradePercent = grade }).Encode());
        public void Erg(int watts) => R.Command(Ftms.SetTargetPower(watts));

        /// <summary>Rides on for <paramref name="seconds"/> in ticks of 250 ms: the trainer's command after the last one.</summary>
        public TrainerCommand? Pedal(double seconds, double rpm = 85, int watts = 180, double kmh = 30)
        {
            TrainerCommand? last = null;
            for (int i = 0; i < (int)Math.Round(seconds * 4); i++)
            {
                Now += TimeSpan.FromMilliseconds(250);
                last = R.Tick(0.25, new RideSample(rpm, watts, kmh));
            }
            return last;
        }

        /// <summary>A "+" / B press in a ride, as the Click's: counted, then its step.</summary>
        public RideController.Undo Press(ClickButtons b)
        {
            var before = R.Press();
            R.Step(b, $"click {b}");
            return before;
        }

        /// <summary>The trainer's load for the flat road (or <paramref name="sim"/>) in this ratio at 30 km/h (TrainerSim).</summary>
        public TrainerCommand Load(double ratio, SimParams? sim = null) =>
            new TrainerCommand.Simulation(TrainerSimGears.For(sim ?? SimParams.Flat, ratio, 30 / 3.6, Cfg));
    }

    static SimParams Grade(double g) => SimParams.Flat with { GradePercent = g };

    [Fact]
    public void InFreeRideSimAShiftChangesTheLoadAtOnce()
    {
        var ride = new Ride();
        ride.RequestControl();
        ride.Sim(3);
        Assert.Equal(RideMode.Sim, ride.R.RideModeNow);
        Assert.Equal(12, ride.R.Gear);                                         // the start gear, 2.40
        Assert.Equal(ride.Load(2.40, Grade(3)), ride.Pedal(1));                // MyWhoosh's grade in the gear
        ride.Press(ClickButtons.Plus);
        Assert.Equal(13, ride.R.Gear);
        Assert.Equal(ride.Load(GearTable.Default[12], Grade(3)), ride.Applied[^1]);   // not on the next tick
        var harder = Assert.IsType<TrainerCommand.Simulation>(ride.Applied[^1]);
        Assert.True(harder.Sim.GradePercent > ((TrainerCommand.Simulation)ride.Load(2.40, Grade(3))).Sim.GradePercent);
        ride.Press(ClickButtons.B);
        ride.Press(ClickButtons.B);
        Assert.Equal(11, ride.R.Gear);
        var s = ride.R.Snapshot();
        Assert.Equal("Sim", s.ModeName);
        Assert.Equal(("SIM", "3.0 %  180 W"), (s.WindowMode, s.WindowDetail));
        Assert.Null(s.WindowValue);                                             // the big number is the gear
        Assert.Equal(GearTable.Default[11 - 1], ride.R.Chosen);
    }

    [Fact]
    public void AWorkoutHoldsItsTargetAndTheButtonsChangeItsIntensity()
    {
        var ride = new Ride();
        ride.RequestControl();
        ride.Erg(200);
        Assert.Equal(RideMode.Erg, ride.R.RideModeNow);
        Assert.Equal(new TrainerCommand.Power(200), ride.Pedal(1));
        int saves = ride.Saves;
        ride.Press(ClickButtons.Plus);
        Assert.Equal(105, ride.R.ErgIntensity);
        Assert.Equal(new TrainerCommand.Power(210), ride.Applied[^1]);
        Assert.Equal(saves + 1, ride.Saves);                                    // kept for a restart
        for (int i = 0; i < 3; i++) ride.Press(ClickButtons.B);
        Assert.Equal(90, ride.R.ErgIntensity);
        Assert.Equal(new TrainerCommand.Power(180), ride.Applied[^1]);
        Assert.Equal(12, ride.R.Gear);                                         // the gear stays
        ride.Erg(250);                                                          // the next interval
        Assert.Equal(new TrainerCommand.Power(225), ride.Pedal(0.25));
        var s = ride.R.Snapshot();
        Assert.Equal("Erg", s.ModeName);
        Assert.Equal(("ERG", "target 225 W", "90", "%"), (s.WindowMode, s.WindowDetail, s.WindowValue, s.WindowUnit));
        for (int i = 0; i < 20; i++) ride.Press(ClickButtons.B);
        Assert.Equal(ride.Cfg.ErgIntensityMin, ride.R.ErgIntensity);
        ride.R.Press();
        Assert.False(ride.R.Step(ClickButtons.B, "click B"));                  // at the limit nothing changes
    }

    [Fact]
    public void FlatInAWorkoutRidesTheGearsOnTheFlatTable()
    {
        var ride = new Ride();
        ride.RequestControl();
        ride.Erg(200);
        ride.Pedal(1);
        ride.R.Toggle("B");                                                     // ERG -> FLAT: no SIM without grades
        Assert.Equal(RideMode.Flat, ride.R.RideModeNow);
        int gear = GearTable.Nearest(GearTable.FlatRoad, 2.40);                 // FLAT's gear nearest the ratio ridden
        Assert.Equal(gear, ride.R.Gear);
        Assert.Equal(ride.Load(GearTable.FlatRoad[gear - 1]), ride.Applied[^1]);
        var s = ride.R.Snapshot();
        Assert.Equal(("FlatInWorkout", 30), (s.ModeName, s.GearCount));
        Assert.Equal("FLAT: the workout with gears", s.Notice);
        ride.Press(ClickButtons.Plus);                                          // a gear, not the intensity
        Assert.Equal(gear + 1, ride.R.Gear);
        Assert.Equal(100, ride.R.ErgIntensity);
        ride.Erg(300);                                                          // MyWhoosh's targets do not count
        Assert.Equal(ride.Load(GearTable.FlatRoad[gear]), ride.Pedal(0.5));
        ride.Now += TimeSpan.FromSeconds(5);
        Assert.Null(ride.R.Snapshot().Notice);                                  // said for 5 s
    }

    [Fact]
    public void BHeldGoesToTheNextModeRememberedPerMyWhooshModeAndPerRider()
    {
        var ride = new Ride();
        var noRider = new Dictionary<RideContext, RideMode>();
        ride.R.Modes = noRider;
        ride.RequestControl();
        ride.Sim(2);
        ride.Pedal(30, watts: 183);
        Assert.Equal(RideMode.Sim, ride.R.RideModeNow);
        ride.R.Toggle("B");
        Assert.Equal(RideMode.Flat, ride.R.RideModeNow);
        ride.R.Toggle("B");                                                     // the own ERG at the power ridden now
        Assert.Equal(RideMode.Erg, ride.R.RideModeNow);
        Assert.Equal(new TrainerCommand.Power(185), ride.Applied[^1]);
        Assert.Equal("own ERG: + / B ±10 W", ride.R.Snapshot().Notice);
        Assert.Equal("now 183 W", ride.R.Snapshot().WindowDetail);            // the target is the big number
        ride.Press(ClickButtons.Plus);
        Assert.Equal(new TrainerCommand.Power(195), ride.Applied[^1]);
        Assert.Equal(("OwnErg", "195", "W"), (ride.R.Snapshot().ModeName, ride.R.Snapshot().WindowValue, ride.R.Snapshot().WindowUnit));
        ride.R.Toggle("B");
        Assert.Equal(RideMode.Sim, noRider[RideContext.FreeRide]);

        // a workout has its own: ERG the first time, FLAT once set before its start (B held within it: that one only)
        ride.Erg(200);
        Assert.Equal(RideMode.Erg, ride.R.RideModeNow);
        ride.R.Toggle("B");
        Assert.False(noRider.ContainsKey(RideContext.Workout));
        Assert.Equal(RideMode.Sim, noRider[RideContext.FreeRide]);
        Assert.Equal(RideMode.Flat, ride.R.NextWorkoutStart("test"));
        Assert.Equal(RideMode.Flat, noRider[RideContext.Workout]);

        // the next free ride starts as chosen last time, the next workout in its start mode
        ride.RequestControl();
        ride.Sim(1);
        Assert.Equal(RideMode.Sim, ride.R.RideModeNow);
        ride.RequestControl();
        ride.Erg(150);
        Assert.Equal(RideMode.Flat, ride.R.RideModeNow);
        Assert.Equal("workout: FLAT (start mode)", ride.R.Snapshot().Notice);

        // another rider: their own modes (none yet: ERG in a workout), applied at once
        var ann = new Dictionary<RideContext, RideMode>();
        Assert.True(ride.R.UseModes(ann));
        Assert.Equal(new TrainerCommand.Power(150), ride.Applied[^1]);
        ride.R.NextWorkoutStart("test");
        Assert.Equal(RideMode.Flat, ann[RideContext.Workout]);
        Assert.Equal(2, noRider.Count);
        Assert.False(ride.R.UseModes(noRider));                                // FLAT there too: nothing changes
    }

    [Fact]
    public void AWorkoutStartsInTheModeSetBeforeItNotInTheOneChosenLastWithinOne()
    {
        // 2026-12-05: FLAT chosen within a workout made the next workout start in FLAT ("workout: Flat as last time")
        var ride = new Ride();
        var modes = new Dictionary<RideContext, RideMode>();
        ride.R.Modes = modes;
        Assert.Equal(RideMode.Erg, ride.R.WorkoutStart);
        ride.RequestControl();
        ride.Erg(200);
        Assert.Equal(new TrainerCommand.Power(200), ride.Pedal(1));
        ride.R.Toggle("B");                                                     // FLAT for this workout
        Assert.Equal(RideMode.Flat, ride.R.RideModeNow);
        Assert.Contains("(chosen in this workout)", ride.R.Snapshot().RideModeWhy);
        Assert.Equal(RideMode.Erg, ride.R.WorkoutStart);

        // a Wi-Fi blip within the workout: still FLAT
        var drop = ride.Now;
        ride.Link = new AppLink(0, drop, drop);
        ride.Pedal(5);
        ride.Link = new AppLink(1, drop, ride.Now);
        ride.RequestControl();
        ride.Sim(0);
        ride.Erg(200);
        Assert.Equal(RideMode.Flat, ride.R.RideModeNow);
        Assert.Equal("workout: FLAT (chosen in it)", ride.R.Snapshot().Notice);

        // the workout over (MyWhoosh rides on with its grades), the next ride's workout: ERG, its start mode
        ride.Sim(3);
        ride.Pedal(1);
        ride.Link = new AppLink(1, ride.Now.AddSeconds(20), ride.Now.AddSeconds(25));
        ride.Now += TimeSpan.FromSeconds(25);
        ride.RequestControl();
        ride.Erg(150);
        Assert.Equal(RideMode.Erg, ride.R.RideModeNow);
        Assert.Equal(new TrainerCommand.Power(150), ride.Pedal(1));

        // FLAT set before the start: the next workouts start in it, and status says why
        ride.Sim(1);
        int saves = ride.Saves;
        Assert.Equal(RideMode.Flat, ride.R.NextWorkoutStart("click B held on workout"));
        Assert.Equal(saves + 1, ride.Saves);                                     // kept for the next start of the bridge
        Assert.Equal(RideMode.Flat, modes[RideContext.Workout]);
        ride.RequestControl();
        ride.Erg(150);
        Assert.Equal(RideMode.Flat, ride.R.RideModeNow);
        Assert.Contains("(the workout start mode)", ride.R.Snapshot().RideModeWhy);
        ride.R.Toggle("B");                                                     // ERG within this one
        Assert.Equal(RideMode.Erg, ride.R.RideModeNow);
        Assert.Equal(RideMode.Flat, modes[RideContext.Workout]);
        // its ERG goes quiet (switched off in MyWhoosh): the workout is over for the switch too
        ride.Pedal(ErgSilence.Limit.TotalSeconds + 0.5);
        ride.Erg(150);                                                          // ERG on again: the start mode
        Assert.Equal(RideMode.Flat, ride.R.RideModeNow);

        // switched during a workout (the control port): that workout changes at once
        Assert.Equal(RideMode.Erg, ride.R.NextWorkoutStart("test"));
        Assert.Equal(new TrainerCommand.Power(150), ride.Applied[^1]);
    }

    [Fact]
    public void AHeldBTakesItsStepBackByRatioEvenAcrossTables()
    {
        var ride = new Ride();
        var flat = new Dictionary<RideContext, RideMode> { [RideContext.FreeRide] = RideMode.Flat };
        ride.R.Modes = flat;
        ride.RequestControl();
        ride.Sim(2);
        ride.Pedal(1);
        Assert.Equal(30, ride.R.Snapshot().GearCount);                         // FLAT's table
        ride.Press(ClickButtons.Plus);                                          // a FLAT gear chosen
        int flatGear = ride.R.Gear;
        Assert.Equal(GearTable.FlatRoad[flatGear - 1], ride.R.Chosen);
        int saves = ride.Saves;
        var press = ride.Press(ClickButtons.B);                                 // B shifts at once...
        Assert.Equal(flatGear - 1, ride.R.Gear);
        ride.R.UseModes(new Dictionary<RideContext, RideMode>());               // ...and within the hold SIM's table comes
        Assert.Equal(24, ride.R.Snapshot().GearCount);
        Assert.True(ride.R.TakeBack(press));                                    // held past a press: no step
        Assert.Equal(GearTable.FlatRoad[flatGear - 1], ride.R.Chosen);          // by its ratio, not SIM's nearest gear
        Assert.Equal(saves + 2, ride.Saves);                                    // the step was saved, so is its taking back
        ride.R.UseModes(flat);
        Assert.Equal(flatGear, ride.R.Gear);                                    // FLAT's own gear again

        // something pressed within the hold: B's step stays
        var held = ride.Press(ClickButtons.B);
        ride.Press(ClickButtons.Plus);
        ride.Press(ClickButtons.Plus);
        Assert.False(ride.R.TakeBack(held));
        Assert.Equal(flatGear + 1, ride.R.Gear);
    }

    [Fact]
    public void TheRepeatsStepsArePressesTheHoldDoesNotTakeThemBack()
    {
        // review 2026-12-04: "+" held, then B held: B's take-back wiped the steps the repeat made since B went down
        var ride = new Ride();
        ride.RequestControl();
        ride.Sim(2);
        ride.Pedal(1);
        ride.Press(ClickButtons.Plus);                                          // "+" down: 13, held...
        ride.R.RepeatStep(ClickButtons.Plus, "click + held");                   // 14
        var b = ride.Press(ClickButtons.B);                                     // B down meanwhile: 13
        Assert.True(ride.R.RepeatStep(ClickButtons.Plus, "click + held"));      // the repeat goes on: 14, 15
        Assert.True(ride.R.RepeatStep(ClickButtons.Plus, "click + held"));
        Assert.False(ride.R.TakeBack(b));                                       // B held past a press
        Assert.Equal(15, ride.R.Gear);
    }

    [Fact]
    public void ARestoredFlatGearIsFlatsAgainOnceFlatRides()
    {
        // SIM: Climbing (up to 3.50); the rider was in FLAT 27 of FlatRoad (4.44) 10 min before the restart
        var cfg = new BridgeConfig { Gears = GearPreset.Climbing };
        cfg.ApplyGears();
        var ride = new Ride(cfg);
        double flat27 = GearTable.FlatRoad[26];
        ride.R.Restore(new BridgeState { Gear = 27, GearRatio = flat27, ErgIntensity = 85, SavedUtc = ride.Now.AddMinutes(-10) });
        Assert.Equal(24, ride.R.Gear);                                         // the nearest SIM gear for now
        Assert.Equal(flat27, ride.R.Chosen);
        ride.R.Modes = new Dictionary<RideContext, RideMode> { [RideContext.FreeRide] = RideMode.Flat };
        ride.RequestControl();
        Assert.Equal(85, ride.R.ErgIntensity);                                  // MyWhoosh's first reconnect: the saved one
        ride.Sim(1);
        ride.Pedal(0.25);
        Assert.Equal(27, ride.R.Gear);                                         // FLAT 27, not about 21
        Assert.Equal(ride.Load(flat27), ride.Pedal(0.25));

        // three hours later: the start gear, no intensity
        var late = new Ride(cfg);
        late.R.Restore(new BridgeState { Gear = 27, GearRatio = flat27, ErgIntensity = 85, SavedUtc = late.Now.AddHours(-3) });
        Assert.Equal(cfg.FirstGear, late.R.Gear);
        late.RequestControl();
        Assert.Equal(100, late.R.ErgIntensity);
    }

    [Fact]
    public void AfterAWorkoutTheRoadStaysFlatUntilTheNextRide()
    {
        var ride = new Ride();
        var modes = new Dictionary<RideContext, RideMode>();
        ride.R.Modes = modes;
        ride.RequestControl();
        ride.Erg(200);
        ride.Pedal(1);
        ride.Sim(5);                                                            // the workout is over: MyWhoosh rides on with its grades
        Assert.Equal(RideMode.Flat, ride.R.RideModeNow);
        int gear = GearTable.Nearest(GearTable.FlatRoad, 2.40);
        Assert.Equal(ride.Load(GearTable.FlatRoad[gear - 1]), ride.Pedal(1));   // 0 %, not 5 %
        var s = ride.R.Snapshot();
        Assert.Equal("FlatAfterWorkout", s.ModeName);
        Assert.Equal(5, s.AppGrade);                                            // the ride CSV keeps MyWhoosh's grade
        Assert.Equal(("FLAT", "after workout  180 W"), (s.WindowMode, s.WindowDetail));
        Assert.Equal(RideContext.AfterWorkout, s.Context);
        Assert.Equal("workout over: FLAT", s.Notice);
        ride.R.Toggle("B");                                                     // remembered for after workouts
        Assert.Equal(RideMode.Erg, modes[RideContext.AfterWorkout]);
        Assert.False(modes.ContainsKey(RideContext.FreeRide));

        // the next ride: free ride's mode with the route's grades
        ride.RequestControl();
        ride.Sim(5);
        Assert.Equal(RideMode.Sim, ride.R.RideModeNow);
        Assert.Equal("Sim", ride.R.Snapshot().ModeName);
    }

    [Fact]
    public void WhenTheWorkoutsErgGoesQuietTheGearsComeNotFreeRidesOwnErg()
    {
        // review 2026-12-04: the silence left MyWhoosh's mode Idle, which counted as free ride: own ERG chosen in a free
        // ride once held its power instead of the gears, and B held then changed free ride's choice
        var ride = new Ride();
        var modes = new Dictionary<RideContext, RideMode> { [RideContext.FreeRide] = RideMode.Erg };
        ride.R.Modes = modes;
        ride.RequestControl();
        ride.Erg(200);
        Assert.Equal(new TrainerCommand.Power(200), ride.Pedal(5));
        Assert.Equal(new TrainerCommand.Power(200), ride.Pedal(60, rpm: 0, watts: 0));   // standing: the target stays
        // ERG switched off in MyWhoosh with Gradient off: nothing more comes while the rider pedals
        Assert.Equal(new TrainerCommand.Power(200), ride.Pedal(ErgSilence.Limit.TotalSeconds - 5));
        Assert.Equal(ride.Load(2.40), ride.Pedal(0.5));                        // the gears, on the flat road
        var s = ride.R.Snapshot();
        Assert.Equal(("FlatAfterWorkout", RideContext.AfterWorkout), (s.ModeName, s.Context));
        Assert.Equal("workout over: FLAT", s.Notice);
        ride.R.Toggle("B");
        ride.R.Toggle("B");
        Assert.Equal(RideMode.Flat, modes[RideContext.AfterWorkout]);          // B held is the after-workout choice...
        Assert.Equal(RideMode.Erg, modes[RideContext.FreeRide]);               // ...free ride's stays
        ride.RequestControl();
        ride.Sim(2);
        Assert.Equal(RideMode.Erg, ride.R.RideModeNow);                        // the next free ride: as chosen there

        // FlatAfterWorkout off: after the workout free ride's mode, as with MyWhoosh's grades
        var cfg = new BridgeConfig { FlatAfterWorkout = false };
        var own = new Ride(cfg);
        own.R.Modes = new Dictionary<RideContext, RideMode> { [RideContext.FreeRide] = RideMode.Flat };
        own.RequestControl();
        own.Erg(200);
        own.Pedal(ErgSilence.Limit.TotalSeconds + 0.5);
        Assert.Equal((RideMode.Flat, RideContext.FreeRide), (own.R.RideModeNow, own.R.Snapshot().Context));
    }

    [Fact]
    public void AReconnectWithinAWorkoutKeepsTheRidersIntensity()
    {
        // review 2026-12-04: every RequestControl was taken as a new workout: a Wi-Fi blip took a rider at 85 % to 100 %
        var ride = new Ride();
        ride.RequestControl();
        ride.Erg(200);
        for (int i = 0; i < 3; i++) ride.Press(ClickButtons.B);
        Assert.Equal(new TrainerCommand.Power(170), ride.Pedal(5));
        // the connection drops for 12 s (the trainer is let go meanwhile), then MyWhoosh is back as it always comes:
        // RequestControl, Reset, a zero grade, the target
        var drop = ride.Now;
        ride.Link = new AppLink(0, drop, drop);
        Assert.Null(ride.Pedal(12));
        ride.Link = new AppLink(1, drop, ride.Now);
        ride.RequestControl();
        ride.R.Command(Ftms.Reset());
        ride.Sim(0);
        ride.Erg(200);
        Assert.Equal(85, ride.R.ErgIntensity);
        Assert.Equal(new TrainerCommand.Power(170), ride.Pedal(0.25));

        // the workout over, MyWhoosh reconnects as the ride ends (the intensity still stays) and as the next one
        // starts: that one starts at 100 %
        ride.Sim(3);
        ride.Pedal(5);
        ride.Link = new AppLink(1, ride.Now, ride.Now.AddSeconds(2));
        ride.Now += TimeSpan.FromSeconds(2);
        ride.RequestControl();
        Assert.Equal(85, ride.R.ErgIntensity);
        ride.Link = new AppLink(1, ride.Now.AddSeconds(20), ride.Now.AddSeconds(25));
        ride.Now += TimeSpan.FromSeconds(25);
        ride.RequestControl();
        Assert.Equal(100, ride.R.ErgIntensity);

        // MyWhoosh gone for a minute is a new session, even within a workout
        ride.Erg(200);
        ride.Press(ClickButtons.B);
        Assert.Equal(95, ride.R.ErgIntensity);
        ride.Link = new AppLink(1, ride.Now, ride.Now.AddMinutes(1));
        ride.Now += TimeSpan.FromMinutes(1);
        ride.RequestControl();
        Assert.Equal(100, ride.R.ErgIntensity);
    }

    [Fact]
    public void ClosingNothingTakesTheTrainerAgain()
    {
        // review 2026-12-04: a press during exit took control again after the trainer was let go
        var ride = new Ride();
        ride.RequestControl();
        ride.Sim(2);
        ride.Pedal(1);
        ride.Press(ClickButtons.Plus);
        int sent = ride.Applied.Count;
        ride.R.Stop();
        ride.Press(ClickButtons.Plus);                                          // a press, the "+" repeat...
        ride.R.Toggle("B");                                                     // ...the B hold's timer
        ride.R.UseModes(new Dictionary<RideContext, RideMode> { [RideContext.FreeRide] = RideMode.Erg });
        Assert.Equal(sent, ride.Applied.Count);
        Assert.Null(ride.Pedal(1));
        Assert.True(ride.R.Stopped);
    }

    [Fact]
    public void WithMyWhooshGoneTheTrainerIsLetGo()
    {
        var ride = new Ride();
        ride.RequestControl();
        ride.Sim(2);
        Assert.NotNull(ride.Pedal(1));
        ride.Link = new AppLink(0, ride.Now, ride.Now);                         // the connection dropped
        Assert.NotNull(ride.Pedal(ride.Cfg.AppGoneSeconds));                    // a few seconds: it may come back
        Assert.Null(ride.Pedal(1));
        var s = ride.R.Snapshot();
        Assert.True(s.Free);
        Assert.Equal(("Idle", "—", "trainer free"), (s.ModeName, s.WindowMode, s.WindowDetail));
    }

    [Fact]
    public void ASprintOfAnErgWorkoutIsRiddenInTheFlatGears()
    {
        var ride = new Ride();
        ride.RequestControl();
        ride.Erg(124);
        Assert.Equal(new TrainerCommand.Power(124), ride.Pedal(2, rpm: 95, watts: 124));
        // the ride log of 2026-12-05: a 15 s sprint in steps of 5 s, 495 → 698 → 844 W, then 124 W again
        ride.Erg(495);
        Assert.True(ride.R.Sprinting);
        // the gear that needs 495 W on a flat road at 95 rpm, of the FLAT table
        int gear = GearTable.Nearest(ride.Cfg.FlatGearRatios, GearInfo.FlatRatioFor(495, 95, ride.Cfg.MassKg, ride.Cfg));
        Assert.Equal(gear, ride.R.Gear);
        Assert.Equal(ride.Load(ride.Cfg.FlatGearRatios[gear - 1]), ride.Pedal(1, rpm: 100, watts: 480));
        var s = ride.R.Snapshot();
        Assert.Equal(("Sprint", "SPRINT", "target 495  now 480 W", null), (s.ModeName, s.WindowMode, s.WindowDetail, s.WindowValue));
        ride.Erg(698);
        ride.Erg(844);
        Assert.True(ride.R.Sprinting);                                         // the sprint's next steps
        // "+" shifts in a sprint, not the workout's intensity; the gear kept for a restart is the one before it
        ride.Press(ClickButtons.Plus);
        Assert.Equal(gear + 1, ride.R.Gear);
        Assert.Equal(100, ride.R.ErgIntensity);
        Assert.Equal(ride.Load(ride.Cfg.FlatGearRatios[gear]), ride.Applied[^1]);
        Assert.Equal(2.40, ride.R.Chosen);
        // over: ERG again, and the gear before it
        ride.Erg(124);
        Assert.False(ride.R.Sprinting);
        Assert.Equal(new TrainerCommand.Power(124), ride.Pedal(1, rpm: 90, watts: 124));
        Assert.Equal("Erg", ride.R.Snapshot().ModeName);
        Assert.Equal(2.40, ride.R.Chosen);
        // the next sprint starts in the gear shifted to in the last one
        // (MyWhoosh sends its target again every few seconds)
        for (int i = 0; i < 6; i++) { ride.Pedal(10, rpm: 90, watts: 124); ride.Erg(124); }
        ride.Erg(495);
        Assert.True(ride.R.Sprinting);
        Assert.Equal(gear + 1, ride.R.Gear);
    }

    [Fact]
    public void HeavyIntervalsStayInErgAndSprintsCanBeOff()
    {
        var ride = new Ride();
        ride.RequestControl();
        ride.Erg(124);
        ride.Pedal(1);
        ride.Erg(220);                                                          // 1.8 times: an interval
        Assert.Equal(new TrainerCommand.Power(220), ride.Pedal(1));
        ride.Erg(150);
        ride.Erg(350);                                                          // more than twice, under 400 W
        Assert.Equal(new TrainerCommand.Power(350), ride.Pedal(1));
        Assert.False(ride.R.Sprinting);

        var off = new Ride(new BridgeConfig { SprintsInGears = false });
        off.RequestControl();
        off.Erg(124);
        off.Pedal(1);
        off.Erg(495);
        Assert.False(off.R.Sprinting);
        Assert.Equal(new TrainerCommand.Power(495), off.Pedal(1));
    }

    [Fact]
    public void BHeldInASprintGoesToFlatInTheGearBeforeIt()
    {
        var ride = new Ride();
        ride.RequestControl();
        ride.Erg(124);
        ride.Pedal(1, rpm: 95);
        ride.Erg(495);
        Assert.True(ride.R.Sprinting);
        ride.R.Toggle("B");                                                     // ERG -> FLAT for this workout
        Assert.False(ride.R.Sprinting);
        Assert.Equal(RideMode.Flat, ride.R.RideModeNow);
        Assert.Equal(GearTable.Nearest(ride.Cfg.FlatGearRatios, 2.40), ride.R.Gear);
        ride.Erg(124);
        ride.Erg(495);                                                          // in FLAT a sprint is the gears anyway
        Assert.False(ride.R.Sprinting);
    }

    [Fact]
    public void TheRideTimeRunsFromTheRidesStartStopsIncluded()
    {
        var ride = new Ride();
        Assert.Null(ride.R.RideTime);
        ride.RequestControl();
        ride.Sim(0);
        ride.Pedal(60);
        ride.Now += TimeSpan.FromSeconds(10);                                   // a stop counts too
        Assert.Equal(TimeSpan.FromSeconds(70), ride.R.RideTime);
        Assert.Equal("1:10", RideClock.Format(ride.R.RideTime!.Value));
        ride.Erg(150);                                                          // a workout within it: on
        ride.Pedal(30);
        var drop = ride.Now;                                                    // MyWhoosh back within the workout
        ride.Link = new AppLink(1, drop, drop.AddSeconds(2));
        ride.RequestControl();
        Assert.Equal(TimeSpan.FromSeconds(100), ride.R.RideTime);
    }

    [Fact]
    public void ANewRideStartsItsTimeFromZero()
    {
        var ride = new Ride();
        ride.RequestControl();
        ride.Sim(0);
        ride.Pedal(60);
        ride.RequestControl();                                                  // the next ride (no workout before)
        Assert.Equal(TimeSpan.Zero, ride.R.RideTime);
    }

    [Fact]
    public void ARestartOfTheBridgeKeepsTheRidesTime()
    {
        var ride = new Ride();
        var start = ride.Now.AddMinutes(-25);
        ride.R.Restore(new BridgeState { RideStartUtc = start, SavedUtc = ride.Now.AddSeconds(-30) });
        Assert.Equal(TimeSpan.FromMinutes(25), ride.R.RideTime);
        ride.RequestControl();                                                  // MyWhoosh's first reconnect: the same ride
        ride.Sim(0);
        ride.Pedal(5);
        Assert.Equal(TimeSpan.FromMinutes(25) + TimeSpan.FromSeconds(5), ride.R.RideTime);
        ride.RequestControl();                                                  // a ride after it: from 0
        Assert.Equal(TimeSpan.Zero, ride.R.RideTime);

        // a state saved long ago: no ride going on
        var later = new Ride();
        later.R.Restore(new BridgeState { RideStartUtc = later.Now.AddHours(-2), SavedUtc = later.Now.AddMinutes(-40) });
        Assert.Null(later.R.RideTime);
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(65, "1:05")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    [InlineData(5025, "1:23:45")]
    public void TheRideTimeReadsAsAClock(int seconds, string text) =>
        Assert.Equal(text, RideClock.Format(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void FlatSaysNoGrade()
    {
        var ride = new Ride(new BridgeConfig());
        ride.RequestControl();
        ride.Sim(4);
        for (int i = 0; i < 3 && ride.R.RideModeNow != RideMode.Flat; i++) ride.R.Toggle("click B held");
        Assert.Equal(RideMode.Flat, ride.R.RideModeNow);
        ride.Pedal(1);
        var s = ride.R.Snapshot();
        Assert.Equal("FLAT", s.WindowMode);
        Assert.DoesNotContain("%", s.WindowDetail);
    }
}
