namespace TrainerBridge.Core;

/// <summary>What MyWhoosh asks the trainer for, by its last command.</summary>
enum AppMode { Idle, Erg, Sim, Resistance }

/// <summary>
/// MyWhoosh's DirCon connections as the ride needs them: how many now (null before the server runs), when the last one
/// went, and when their number last changed.
/// </summary>
readonly record struct AppLink(int? Clients, DateTime NoClientsSince, DateTime ChangedUtc);

/// <summary>A tick's measurements: the cadence (the meter's, else the trainer's, checked), the power reported to MyWhoosh, the trainer's speed.</summary>
readonly record struct RideSample(double CadenceRpm, int PowerW, double TrainerSpeedKmh);

/// <summary>The ride now, for the gear window, the status and the ride CSV.</summary>
/// <param name="Free">MyWhoosh is not there and sent nothing: the trainer is let go.</param>
/// <param name="ModeName">For the log, status and the ride CSV: Idle, Sim, Flat, FlatInWorkout, FlatAfterWorkout, Erg, Sprint, OwnErg, Resistance.</param>
/// <param name="WindowMode">The gear window's mode (SIM, FLAT, ERG, SPRINT, RES, —) and its detail.</param>
/// <param name="WindowValue">The big number: what "+" / B change now (null: the gear), with its unit.</param>
/// <param name="Notice">What the ride mode did, for a few seconds (null: nothing to say).</param>
sealed record RideSnapshot(
    bool Free, string ModeName, int Gear, int GearCount, double Ratio, int TargetW,
    SimParams Sim, SimParams AppSim, bool FlatAfterWorkout, int ErgTarget, int ErgIntensity, int OwnW,
    RideMode RideMode, RideContext Context, string RideModeWhy,
    string WindowMode, string WindowDetail, string? WindowValue, string? WindowUnit,
    bool SimAvailable, RideMode NextMode, string? Notice)
{
    /// <summary>The grade for the ride CSV: MyWhoosh's, also while the road is kept flat after a workout.</summary>
    public double AppGrade => (FlatAfterWorkout ? AppSim : Sim).GradePercent;
}

/// <summary>
/// The ride's decisions, without devices, threads or files: MyWhoosh's commands (an FTMS control point write), the
/// rider's ride mode (B held), gears, the workout's intensity and the own ERG power, the ERG-silence fallback and the
/// gear physics become the command for the real trainer. The engine calls it under its lock and does the wiring: what
/// <c>apply</c> gets between ticks and what <see cref="Tick"/> returns goes to the trainer, <c>save</c> asks it to keep
/// <see cref="Gear"/>, <see cref="Chosen"/>, <see cref="ErgIntensity"/> and <see cref="OwnW"/> (state.json).
/// </summary>
sealed class RideController
{
    readonly BridgeConfig _cfg;
    readonly Func<DateTime> _now;
    readonly Func<AppLink> _app;
    readonly Action<TrainerCommand?> _apply;
    readonly Action _save;
    readonly GearBox _gears;
    readonly GearPowerModel _model;
    readonly ShiftSmoother _shift = new();

    AppMode _mode = AppMode.Idle;
    int _ergTarget;
    int _ergIntensity = 100;
    int? _restoredIntensity;
    /// <summary>MyWhoosh sent ERG targets since its last RequestControl (a reconnect then is within a workout).</summary>
    bool _workoutTargets;
    SimParams _sim = SimParams.Flat;
    double _resistance;
    bool _lowCadence = true;
    int _targetW;
    int _sentW = -1;
    DateTime _sentAt;
    /// <summary>The last tick's measurements (a shift between ticks is applied with them).</summary>
    RideSample _sample;
    /// <summary>The workout is over and MyWhoosh rides on: the road stays flat until the next ride (FlatAfterWorkout).</summary>
    bool _flatAfterWorkout;
    /// <summary>The simulation MyWhoosh sent last (its grade, while the bridge keeps the road flat after a workout).</summary>
    SimParams _appSim = SimParams.Flat;
    /// <summary>Whether MyWhoosh's ERG targets have gone quiet while the rider pedals (then ERG is off: back to gears).</summary>
    readonly ErgSilence _ergSilence = new();
    /// <summary>The rider's ERG/SIM switch against MyWhoosh (B held in a ride).</summary>
    readonly RideSwitch _switch;
    /// <summary>The power ridden over the last few seconds (where the own ERG starts).</summary>
    double _powerAvg;
    /// <summary>The ride's time (cinema badge): since MyWhoosh started the ride.</summary>
    public RideClock Clock { get; } = new();
    /// <summary>The ride's time now; null before a ride started.</summary>
    public TimeSpan? RideTime => Clock.StartUtc is null ? null : Clock.Elapsed(_now());
    /// <summary>The ride's start before a restart of the bridge, for MyWhoosh's first reconnect.</summary>
    DateTime? _restoredRideStart;
    /// <summary>"+" / B presses in a ride, counted: the switch takes B's step back only when nothing was pressed since.</summary>
    long _ridePresses;
    /// <summary>What the switch did, in the gear window for a few seconds.</summary>
    (string Text, DateTime Until)? _switchNotice;
    /// <summary>The bridge is closing: the trainer was let go, nothing is sent to it any more.</summary>
    bool _stopped;
    /// <summary>
    /// A sprint of an ERG workout ridden in the FLAT gears (<see cref="BridgeConfig.SprintsInGears"/>): MyWhoosh's
    /// target before it, and the gear the rider had chosen before it (back after it).
    /// </summary>
    sealed record Sprint(int FromW, double ChosenBefore);
    Sprint? _sprint;
    /// <summary>The gear the rider shifted to in a sprint: the next one starts in it (until then, one for its power).</summary>
    double? _sprintRatio;

    /// <param name="utcNow">The clock.</param>
    /// <param name="app">MyWhoosh's connections now.</param>
    /// <param name="apply">The trainer should do this at once (a shift, the switch; null: let it go).</param>
    /// <param name="save">The gear, the intensity or the own power changed: keep them for the next start.</param>
    public RideController(BridgeConfig cfg, Func<DateTime> utcNow, Func<AppLink> app, Action<TrainerCommand?> apply, Action save)
    {
        _cfg = cfg;
        _now = utcNow;
        _app = app;
        _apply = apply;
        _save = save;
        _gears = new GearBox(cfg.GearRatios, cfg.FirstGear);
        _model = new GearPowerModel(cfg);
        _switch = new RideSwitch(cfg.OwnErgStepW, cfg.MaxPowerW);
    }

    /// <summary>
    /// The bridge is closing (call before letting the trainer go): no command from now on. A press, the "+" repeat or
    /// the B hold's timer during exit took control again, and the trainer stayed loaded after the app quit (review
    /// 2026-12-04).
    /// </summary>
    public void Stop() => _stopped = true;
    public bool Stopped => _stopped;

    public int Gear => _gears.Gear;
    /// <summary>
    /// The ratio of the gear chosen last, in whichever table it was (what the state and the riders keep): in a sprint,
    /// the one before it.
    /// </summary>
    public double Chosen => _sprint?.ChosenBefore ?? _gears.Chosen;
    /// <summary>A sprint of the workout is ridden in the gears now.</summary>
    public bool Sprinting => _sprint is not null;
    public int ErgIntensity => _ergIntensity;
    public int OwnW => _switch.OwnW;

    /// <summary>The ride modes chosen last in each of MyWhoosh's modes: the riding account's, or those while no rider is known.</summary>
    public IDictionary<RideContext, RideMode> Modes
    {
        get => _switch.Remembered;
        set => _switch.Remembered = value;
    }

    /// <summary>
    /// A restart of the bridge keeps the gear (if within 2 h), the own ERG power, the ERG intensity of the workout (if
    /// within 30 min: for MyWhoosh's first reconnect), and the ride's start (if within 10 min).
    /// </summary>
    public void Restore(BridgeState saved)
    {
        _switch.SetOwn(saved.OwnErgW);
        var age = _now() - saved.SavedUtc;
        if (age <= TimeSpan.FromHours(2) && saved.Gear > 0)
        {
            _gears.SetRatio(SavedRatio(saved.Gear, saved.GearRatio));
            Log.Info($"gear {_gears.Gear} restored");
        }
        if (age <= TimeSpan.FromMinutes(30) && saved.ErgIntensity != 100)
        {
            _restoredIntensity = Math.Clamp(saved.ErgIntensity, _cfg.ErgIntensityMin, _cfg.ErgIntensityMax);
            Log.Info($"ERG intensity {_restoredIntensity} % will be restored when MyWhoosh reconnects");
        }
        // (the bridge saves its state as it stops: a ride going on then, minutes ago, goes on)
        if (age <= TimeSpan.FromMinutes(10) && saved.RideStartUtc is { } start && _now() - start < TimeSpan.FromHours(12))
        {
            _restoredRideStart = start;
            Clock.Start(start);
        }
    }

    /// <summary>A saved gear's ratio (an older state.json kept only the number, of the Zwift table).</summary>
    public double SavedRatio(int gear, double ratio)
    {
        if (ratio <= 0 && gear >= 1 && gear <= GearTable.Default.Length) ratio = GearTable.Default[gear - 1];
        return ratio > 0 ? ratio : FirstRatio;
    }

    /// <summary>The start gear's ratio (a gear of the SIM table, <see cref="BridgeConfig.FirstGear"/>).</summary>
    public double FirstRatio => _cfg.GearRatios[_cfg.FirstGear - 1];

    /// <summary>Another rider's gear (theirs, or the start gear): true when the gear changed (applied at once).</summary>
    public bool RiderGear(double ratio)
    {
        // (in a sprint: the gear after it)
        if (_sprint is not null) { _sprint = _sprint with { ChosenBefore = ratio }; return false; }
        int was = _gears.Gear;
        _gears.SetRatio(ratio);
        if (_gears.Gear == was) return false;
        _model.OnGearChanged();
        _sentW = -1;
        ApplyNow();
        return true;
    }

    /// <summary>Another rider's ride modes from now on: true when the ride mode changed with them (applied at once).</summary>
    public bool UseModes(IDictionary<RideContext, RideMode> modes)
    {
        var modeBefore = RideModeNow;
        _switch.Remembered = modes;
        if (RideModeNow == modeBefore) return false;
        _sentW = -1;
        ApplyNow();
        return true;
    }

    // ------------------------------------------------------------------ MyWhoosh's commands

    /// <summary>An FTMS control point write from MyWhoosh (not empty): the reply's result and the status to notify.</summary>
    public (FtmsResult Result, byte[]? Status) Command(byte[] data)
    {
        var op = (FtmsOp)data[0];
        var result = FtmsResult.Success;
        byte[]? status = null;
        switch (op)
        {
            case FtmsOp.RequestControl:
                // MyWhoosh sends it once per connection, and it reconnects whenever a ride or workout starts or
                // ends: forget the old target (an ERG target must not outlive its workout) until the next command.
                SetMode(AppMode.Idle);
                _sim = SimParams.Flat;
                _flatAfterWorkout = false;
                if (ResumesWorkout())
                    Log.Info($"MyWhoosh reconnected after its workout's targets: ERG intensity stays {_ergIntensity} %");
                else
                {
                    // MyWhoosh reconnects after a restart of the bridge too: the first time, keep the saved intensity.
                    _ergIntensity = _restoredIntensity ?? 100;
                    _restoredIntensity = null;
                    // a new ride: its workout starts in the start mode, not in one chosen within the last workout
                    _switch.EndWorkout();
                    // the ride's time from now (the first time after a restart of the bridge: from the ride's start before it)
                    Clock.Start(_restoredRideStart ?? _now());
                    _restoredRideStart = null;
                }
                _workoutTargets = false;
                _save();
                break;
            case FtmsOp.StartOrResume:
            case FtmsOp.StopOrPause:
            case FtmsOp.SetWheelCircumference:
                break;
            case FtmsOp.Reset:
                SetMode(AppMode.Idle);
                _sim = SimParams.Flat;
                _flatAfterWorkout = false;
                status = Ftms.StatusReset();
                break;
            case FtmsOp.SetTargetPower when data.Length >= 3:
                int before = _mode == AppMode.Erg ? _ergTarget : 0;
                _ergTarget = BitConverter.ToInt16(data, 1);
                _workoutTargets = true;
                _ergSilence.Target();
                SetMode(AppMode.Erg);
                SprintOrNot(before);
                status = Ftms.StatusTargetPower(_ergTarget);
                break;
            case FtmsOp.SetIndoorBikeSimulation when data.Length >= 5:
                var sim = SimParams.Parse(data.AsSpan(1));
                // the workout is over (or its ERG switched off): a mode chosen within it was for it only
                if (_mode == AppMode.Erg) _switch.EndWorkout();
                // ...and MyWhoosh rides on with the route's grades: the road stays flat, as in the workout, until the
                // next ride
                if (_mode == AppMode.Erg && _cfg.FlatAfterWorkout && !_flatAfterWorkout)
                {
                    _flatAfterWorkout = true;
                    Log.Info("after the workout: a flat road until the next ride (MyWhoosh's grades are not used)");
                }
                _appSim = sim;
                SetMode(AppMode.Sim);
                _sim = RideModeNow == RideMode.Sim ? sim : SimParams.Flat;
                status = Ftms.StatusSimulation(sim);
                break;
            case FtmsOp.SetTargetResistance when data.Length >= 2:
                _resistance = data[1] / 10.0;
                SetMode(AppMode.Resistance);
                status = Ftms.StatusTargetResistance(data[1]);
                break;
            case FtmsOp.SetTargetPower or FtmsOp.SetIndoorBikeSimulation or FtmsOp.SetTargetResistance:
                result = FtmsResult.InvalidParameter;
                break;
            default:
                result = FtmsResult.OpCodeNotSupported;
                break;
        }
        return (result, status);
    }

    /// <summary>MyWhoosh gone this long and back is a new session (the engine's rule for its connections).</summary>
    static readonly TimeSpan SessionGap = TimeSpan.FromSeconds(30);

    /// <summary>
    /// MyWhoosh's RequestControl is a reconnect within a workout (a Wi-Fi blip): its ERG targets came on the connection
    /// before, and it was not gone for <see cref="SessionGap"/>. That is not a new workout: the rider's intensity stays
    /// (it went back to 100 %, review 2026-12-04). A new workout starts after a connection without targets: MyWhoosh
    /// reconnects as a ride ends and again as the next one starts.
    /// </summary>
    bool ResumesWorkout()
    {
        var app = _app();
        bool newSession = app.Clients == 1 && app.ChangedUtc - app.NoClientsSince > SessionGap;
        return _workoutTargets && !newSession;
    }

    void SetMode(AppMode mode)
    {
        if (_mode == mode) return;
        Log.Info($"mode {_mode} -> {mode}");
        var before = _mode;
        _mode = mode;
        EndSprint("the workout's targets are over");
        _model.Reset();
        _sentW = -1;
        // into a workout, out of one, or the first command of a ride: the ride mode is the one chosen last for that
        // MyWhoosh mode
        if (mode is AppMode.Erg or AppMode.Sim && (before == AppMode.Idle || (before == AppMode.Erg) != (mode == AppMode.Erg)))
            SayMode();
    }

    /// <summary>
    /// MyWhoosh's target jumped to <see cref="BridgeConfig.SprintJump"/> times the one before, and to at least
    /// <see cref="BridgeConfig.SprintMinW"/>, in a workout ridden in ERG: a sprint, ridden in the FLAT gears
    /// (<see cref="BridgeConfig.SprintsInGears"/>). Its next steps (495 → 698 → 844 W) stay the sprint; a target below
    /// that jump from the one before the sprint ends it: ERG again.
    /// </summary>
    /// <param name="beforeW">MyWhoosh's target before this one (0: the workout's first).</param>
    void SprintOrNot(int beforeW)
    {
        if (_sprint is { } s)
        {
            if (_ergTarget >= s.FromW * _cfg.SprintJump) return;
            EndSprint(null);
            Notice($"sprint over (MyWhoosh {_ergTarget} W, {s.FromW} W before it): ERG {ErgWatts()} W", "ERG after the sprint");
            return;
        }
        if (!_cfg.SprintsInGears || RideModeNow != RideMode.Erg || beforeW <= 0) return;
        if (_ergTarget < beforeW * _cfg.SprintJump || _ergTarget < _cfg.SprintMinW) return;
        _sprint = new Sprint(beforeW, _gears.Chosen);
        _gears.Replace(_cfg.FlatGearRatios);
        // the gear for the sprint's power on a flat road at the cadence now (a sprint's cadence, not a slow one), or the
        // one the rider shifted to in the last sprint
        double rpm = Math.Clamp(_sample.CadenceRpm, 80, 120);
        _gears.SetRatio(_sprintRatio ?? GearInfo.FlatRatioFor(ErgWatts(), rpm, _cfg.MassKg, _cfg));
        _shift.Advance(_gears.Ratio, 0, 0);   // no settling: the sprint's gear at once
        _model.Reset();
        _sentW = -1;
        string how = _sprintRatio is null ? $"for {ErgWatts()} W at {rpm:0} rpm" : "as in the last sprint";
        Notice($"sprint: MyWhoosh {beforeW} -> {_ergTarget} W, ridden in FLAT gear {_gears.Gear} ({_gears.Ratio:0.00}, {how})",
            $"SPRINT: gear {_gears.Gear}");
    }

    /// <summary>The sprint is over (or ERG is: the mode changed): the gear chosen before it comes back.</summary>
    void EndSprint(string? why)
    {
        if (_sprint is not { } s) return;
        _sprint = null;
        _gears.SetRatio(s.ChosenBefore);
        _model.Reset();
        _sentW = -1;
        if (why is not null) Log.Info($"sprint over: {why}");
    }

    /// <summary>The ride mode now, said when it is not what MyWhoosh asks for, and always when a workout ends.</summary>
    void SayMode()
    {
        var app = AppNow;
        var context = RideSwitch.Context(app);
        var rm = _switch.Mode(app);
        if (rm != RideSwitch.FirstTime(context) || context == RideContext.AfterWorkout)
        {
            string where = context switch { RideContext.Workout => "workout", RideContext.AfterWorkout => "workout over", _ => "free ride" };
            string why = _switch.ChosenInWorkout(app) ? " (chosen in it)"
                : !_switch.Remembers(app) ? ""
                : context == RideContext.Workout ? " (start mode)" : " as last time";
            Notice($"{where}: {rm}{why}", $"{where}: {rm.ToString().ToUpperInvariant()}{why}");
        }
    }

    void Notice(string logText, string windowText)
    {
        Log.Info(logText);
        _switchNotice = (windowText, _now().AddSeconds(5));
    }

    /// <summary>What MyWhoosh does now, for the ride mode.</summary>
    RideSwitch.App AppNow => new(_mode == AppMode.Erg, _mode == AppMode.Sim, _flatAfterWorkout);

    /// <summary>SIM, FLAT or ERG now: the rider's choice, else what MyWhoosh asks for.</summary>
    public RideMode RideModeNow => _switch.Mode(AppNow);

    /// <summary>For status: why the ride mode is what it is.</summary>
    string RideModeWhy()
    {
        var app = AppNow;
        if (_switch.ChosenInWorkout(app)) return " (chosen in this workout)";
        if (_switch.Remembers(app)) return RideSwitch.Context(app) == RideContext.Workout ? " (the workout start mode)" : " (chosen last time)";
        return _switch.Remembered.TryGetValue(RideSwitch.Context(app), out var chosen)
            ? $" ({chosen} chosen last time is not there now: MyWhoosh sends no grades)"
            : " (first time: as MyWhoosh asks)";
    }

    // ------------------------------------------------------------------ the rider's buttons

    /// <summary>Where the ride was before a "+" / B press: what a B press that turns out a hold goes back to.</summary>
    /// <param name="Ratio">The gear chosen, by its ratio: the table may change within the hold.</param>
    /// <param name="Seq">The press's number: the step is taken back only when nothing was pressed since.</param>
    public sealed record Undo(double Ratio, int Intensity, int OwnW, long Seq);

    /// <summary>"+" / B pressed in a ride (counted before its step).</summary>
    public Undo Press()
    {
        _ridePresses++;
        return new Undo(_gears.Chosen, _ergIntensity, _switch.OwnW, _ridePresses);
    }

    /// <summary>
    /// "+" / B in a ride: the own ERG power, the workout's intensity, or the gear. False when nothing changed (the last
    /// gear, a limit).
    /// </summary>
    public bool Step(ClickButtons pressed, string who)
    {
        if (_switch.OwnErg(AppNow))
        {
            int before = _switch.OwnW;
            if (pressed.HasFlag(ClickButtons.Plus)) _switch.Step(1);
            if (pressed.HasFlag(ClickButtons.B)) _switch.Step(-1);
            ApplyNow();
            Log.Info($"{who}: own ERG {before} -> {_switch.OwnW} W");
            _save();
            return _switch.OwnW != before;
        }
        if (_mode == AppMode.Erg && RideModeNow == RideMode.Erg && _sprint is null)
        {
            // In a workout the buttons change its intensity, like the workout intensity in MyWhoosh/Zwift.
            int before = _ergIntensity;
            if (pressed.HasFlag(ClickButtons.Plus)) _ergIntensity += _cfg.ErgIntensityStep;
            if (pressed.HasFlag(ClickButtons.B)) _ergIntensity -= _cfg.ErgIntensityStep;
            _ergIntensity = Math.Clamp(_ergIntensity, _cfg.ErgIntensityMin, _cfg.ErgIntensityMax);
            ApplyNow();
            Log.Info($"{who}: ERG intensity {before} -> {_ergIntensity} % ({ErgWatts()} W)");
            _save();
            return _ergIntensity != before;
        }
        FitTable();
        bool changed = false;
        if (pressed.HasFlag(ClickButtons.Plus)) changed |= _gears.Up();
        if (pressed.HasFlag(ClickButtons.B)) changed |= _gears.Down();
        if (!changed) { Log.Info($"{who}: gear stays {_gears.Gear}"); return false; }
        _model.OnGearChanged();
        _sentW = -1;
        ApplyNow();
        if (_sprint is not null) _sprintRatio = _gears.Ratio;
        Log.Info($"{who}: {(_sprint is null ? "" : "sprint ")}gear {_gears.Gear} (ratio {_gears.Ratio:0.00})");
        _save();
        return true;
    }

    /// <summary>
    /// A step of "+" / "−" held (the repeat), counted as a press: uncounted, "+" held and then B held had B's take-back
    /// wipe the steps the repeat made meanwhile (review 2026-12-04).
    /// </summary>
    public bool RepeatStep(ClickButtons button, string who)
    {
        _ridePresses++;
        return Step(button, who);
    }

    /// <summary>
    /// The switch's B was a hold, not a step: its gear / intensity / power step is taken back, when nothing was pressed
    /// since (true then).
    /// </summary>
    public bool TakeBack(Undo press)
    {
        if (_ridePresses != press.Seq) return false;
        int was = _gears.Gear;
        _gears.SetRatio(press.Ratio);
        if (_gears.Gear != was) _model.OnGearChanged();
        _ergIntensity = press.Intensity;
        _switch.SetOwn(press.OwnW);
        _save();   // the step was saved: so is its taking back
        _sentW = -1;
        ApplyNow();
        return true;
    }

    /// <summary>B held in a ride: the next ride mode, SIM → FLAT → ERG (SIM only with MyWhoosh's grades). <paramref name="down"/> names the step-down button.</summary>
    public void Toggle(string down)
    {
        var app = AppNow;
        var next = _switch.Next(app, _powerAvg);
        _ergSilence.Target();
        _model.Reset();
        _sentW = -1;
        ApplyNow();
        switch (next)
        {
            case RideMode.Sim:
                Notice("click B held: SIM, MyWhoosh's grades with the gears", "SIM: the route's grades");
                break;
            case RideMode.Flat:
                Notice($"click B held: FLAT{(app.Erg ? ", the workout with the gears (this workout only)" : "")}", app.Erg ? "FLAT: the workout with gears" : "FLAT: 0 %, gears");
                break;
            case RideMode.Erg when app.Erg:
                Notice("click B held: ERG as the workout asks (this workout only)", "ERG: the workout's power");
                break;
            default:
                Notice($"click B held: own ERG {_switch.OwnW} W (+ / {down}: ±{_switch.StepW} W)", $"own ERG: + / {down} ±{_switch.StepW} W");
                break;
        }
        _save();
    }

    /// <summary>The mode the next workout starts in: ERG or FLAT (shown, and switched, on the screens a workout starts from).</summary>
    public RideMode WorkoutStart => _switch.WorkoutStart;

    /// <summary>
    /// B held on a screen a workout starts from: the other start mode, remembered for the riding account (the next
    /// workouts start in it until it is switched here again; B held within a workout changes that workout only).
    /// </summary>
    public RideMode NextWorkoutStart(string who)
    {
        var before = RideModeNow;
        var next = _switch.NextWorkoutStart();
        Log.Info($"{who}: workouts start in {next.ToString().ToUpperInvariant()}");
        if (RideModeNow != before)
        {
            // (a workout on: it changes now too)
            _model.Reset();
            _sentW = -1;
            ApplyNow();
        }
        _save();
        return next;
    }

    /// <summary>Control port: a gear by its number (none: the gear stays, applied again).</summary>
    public void SetGear(int? gear)
    {
        if (gear is { } g) _gears.Set(g);
        _model.OnGearChanged();
        _sentW = -1;
        ApplyNow();
        Log.Info($"gear {_gears.Gear} (control port)");
        _save();
    }

    /// <summary>
    /// The gear settings changed (the Gears window): the new tables from <see cref="BridgeConfig.GearRatios"/> and
    /// <see cref="BridgeConfig.FlatGearRatios"/>, in the gear nearest the ratio ridden now.
    /// </summary>
    public string ApplyGearTable()
    {
        int before = _gears.Gear;
        double ratio = _gears.Ratio;
        _gears.Replace(TableNow);
        _model.OnGearChanged();
        _sentW = -1;
        ApplyNow();
        _save();
        string what = $"gears: {_gears.Count} ({_gears.Ratios[0]:0.00}..{_gears.Ratios[^1]:0.00}), gear {before} ({ratio:0.00}) is now {_gears.Gear} ({_gears.Ratio:0.00})";
        Log.Info(what);
        return what;
    }

    // ------------------------------------------------------------------ the trainer's command

    /// <summary><paramref name="dt"/> seconds passed: the command for the trainer now (null: let it go).</summary>
    public TrainerCommand? Tick(double dt, RideSample sample)
    {
        if (_stopped) return null;
        _sample = sample;
        FitTable();
        // a shift settles over ShiftSmoothingS while riding on the gears (at once otherwise)
        _shift.Advance(_gears.Ratio, dt, OnGears ? _cfg.ShiftSmoothingS : 0);
        _powerAvg += (sample.PowerW - _powerAvg) * Math.Min(1, dt / 3);
        return ComputeDesired(dt);
    }

    /// <summary>The ratio ridden now: the gear's, or on the way to it while a shift settles (<see cref="BridgeConfig.ShiftSmoothingS"/>).</summary>
    double RatioNow => _cfg.ShiftSmoothingS > 0 && _shift.Now > 0 ? _shift.Now : _gears.Ratio;

    /// <summary>A shift is applied at once instead of on the next 250 ms tick (not once the bridge is closing).</summary>
    void ApplyNow()
    {
        if (!_stopped) _apply(ComputeDesired(0));
    }

    TrainerCommand? ComputeDesired(double dt)
    {
        TrainerCommand? desired;
        FitTable();
        {
            // (with the switch on the workout is ridden with the gears: whether MyWhoosh's ERG is still on does not matter)
            if (_mode == AppMode.Erg && RideModeNow == RideMode.Erg && _ergSilence.Tick(dt, _sample.CadenceRpm > 0 || _sample.PowerW > 0))
            {
                Log.Info($"ERG: no target from MyWhoosh in {ErgSilence.Limit.TotalSeconds:0} s of pedalling (ERG is off): back to gears");
                // ERG off in the workout, or the workout over, as MyWhoosh's grades after ERG say (with Gradient off it
                // sends none): the after-workout mode, FLAT the first time. Idle alone was free ride's: with own ERG
                // chosen in a free ride once, the trainer held that power instead of the gears, and B held then changed
                // free ride's choice (review 2026-12-04)
                if (_cfg.FlatAfterWorkout) _flatAfterWorkout = true;
                _switch.EndWorkout();
                SetMode(AppMode.Idle);
                SayMode();
            }
            // the rider switched away from ERG within a sprint (B held): the gear before it
            if (_sprint is not null && RideModeNow != RideMode.Erg) EndSprint($"{RideModeNow} chosen");
            var app = _app();
            if (app.Clients == 0 && _mode != AppMode.Idle && (_now() - app.NoClientsSince).TotalSeconds > _cfg.AppGoneSeconds)
            {
                Log.Warn("MyWhoosh is gone: releasing the trainer");
                SetMode(AppMode.Idle);
                _sim = SimParams.Flat;
            }

            if (_mode == AppMode.Idle && app.Clients is null or 0)
            {
                desired = null; // no MyWhoosh: the trainer is released
                _targetW = 0;
            }
            else if (_mode == AppMode.Resistance)
                desired = new TrainerCommand.Resistance(_resistance);
            else switch (RideModeNow)
            {
                case RideMode.Sim:
                    // MyWhoosh's grades with the virtual gears
                    _sim = _appSim;
                    desired = SimCommand(dt);
                    break;
                case RideMode.Flat:
                    // the gears on a flat road: in a workout (MyWhoosh sends no grade in ERG), after it, before MyWhoosh
                    // sends anything, or chosen
                    _sim = SimParams.Flat;
                    desired = SimCommand(dt);
                    break;
                case RideMode.Erg when _mode == AppMode.Erg && _sprint is not null:
                    // a sprint: the gears on a flat road, MyWhoosh's target only a guide
                    _sim = SimParams.Flat;
                    desired = SimCommand(dt);
                    break;
                case RideMode.Erg when _mode == AppMode.Erg:
                    _targetW = ErgWatts();
                    desired = new TrainerCommand.Power(_targetW);
                    break;
                default:
                    // ERG outside MyWhoosh's workout: the bridge's own power ("+" / "−" change it)
                    _targetW = _switch.OwnW;
                    desired = new TrainerCommand.Power(_targetW);
                    break;
            }
        }
        return desired;
    }

    int ErgWatts() => Math.Clamp((int)Math.Round(_ergTarget * _ergIntensity / 100.0), 0, _cfg.MaxPowerW);

    TrainerCommand SimCommand(double dt)
    {
        double cadence = _sample.CadenceRpm;
        if (_cfg.GearMode == GearMode.TrainerSim)
        {
            // The trainer does the physics: one command per gear or grade change, no ERG-like power targets.
            _lowCadence = false;
            double crr = _sim.Crr > 0 ? _sim.Crr : _cfg.Crr;
            _targetW = (int)Math.Round(Math.Max(0, Physics.Power(VirtualSpeedMps(_sample.TrainerSpeedKmh), _sim.GradePercent * _cfg.GradeScale, _cfg.MassKg, crr, _cfg.CdA, _sim.WindMps)));
            return new TrainerCommand.Simulation(TrainerSimGears.For(_sim, RatioNow, _sample.TrainerSpeedKmh / 3.6, _cfg));
        }
        if (_cfg.GearMode == GearMode.GradeOffset)
        {
            double grade = _sim.GradePercent * _cfg.GradeScale + _cfg.GradePerGear * (GearTable.Nearest(_cfg.GearRatios, _gears.Ratio) - _cfg.FirstGear);
            grade = Math.Round(Math.Clamp(grade, -10, 20), 1);
            _targetW = (int)_model.RawPower(cadence, RatioNow, _sim);
            return new TrainerCommand.Simulation(_sim with { GradePercent = grade });
        }

        if (_lowCadence && cadence >= _cfg.LowCadenceRpm + 5) _lowCadence = false;
        else if (!_lowCadence && cadence < _cfg.LowCadenceRpm) _lowCadence = true;
        if (_lowCadence)
        {
            _model.Reset();
            _sentW = -1;
            _targetW = 0;
            return new TrainerCommand.Simulation(SimParams.Flat); // light, natural resistance to start pedalling
        }

        int w = _model.Update(cadence, RatioNow, _sim, dt);
        _targetW = w;
        // Avoid a control point write every 250 ms for tiny changes.
        if (_sentW < 0 || Math.Abs(w - _sentW) >= 5 || (w != _sentW && _now() - _sentAt > TimeSpan.FromSeconds(1)))
        {
            _sentW = w;
            _sentAt = _now();
        }
        return new TrainerCommand.Power(_sentW);
    }

    /// <summary>
    /// Speed of the virtual bike. With the trainer's own simulation it is the flywheel speed times k: the flywheel is
    /// tied to the cranks by the Cog, so this is exact and instant, unlike the trainer's cadence estimate.
    /// </summary>
    double VirtualSpeedMps(double trainerSpeedKmh) => _cfg.GearMode == GearMode.TrainerSim
        ? trainerSpeedKmh / 3.6 * RatioNow / _cfg.TrainerGearRatio
        : Physics.Speed(_sample.CadenceRpm, RatioNow, _cfg.WheelCircumferenceM);

    /// <summary>The speed MyWhoosh is told: the virtual bike's while it rides the gears, else the trainer's.</summary>
    public double ReportedSpeedKmh(double trainerSpeedKmh) => OnGears ? VirtualSpeedMps(trainerSpeedKmh) * 3.6 : trainerSpeedKmh;

    /// <summary>The trainer rides the virtual gears now: MyWhoosh's free ride, its workout switched to the gears, or a sprint.</summary>
    bool OnGears => _mode != AppMode.Resistance && (RideModeNow is RideMode.Sim or RideMode.Flat || _sprint is not null);

    /// <summary>The table of the ride mode now: FLAT's own gears (<see cref="BridgeConfig.FlatGears"/>, also in a sprint), else the table.</summary>
    double[] TableNow => OnGears && (RideModeNow == RideMode.Flat || _sprint is not null) ? _cfg.FlatGearRatios : _cfg.GearRatios;

    /// <summary>
    /// SIM and FLAT ride on tables of their own: when the ride mode goes from one to the other the gear becomes the one
    /// nearest the ratio last chosen, so the load stays and going back lands in the same gear (in ERG, and before
    /// MyWhoosh rides, the table stays as it is).
    /// </summary>
    void FitTable()
    {
        if (!OnGears || _mode == AppMode.Idle) return;
        var table = TableNow;
        if (_gears.Uses(table)) return;
        int before = _gears.Gear;
        double ratio = _gears.Ratio;
        _gears.Replace(table);
        _model.OnGearChanged();
        _sentW = -1;
        Log.Info($"{(RideModeNow == RideMode.Sim ? "SIM" : "FLAT")} gears: {_gears.Count} ({table[0]:0.00}..{table[^1]:0.00}), gear {before} ({ratio:0.00}) is now {_gears.Gear} ({_gears.Ratio:0.00})");
    }

    // ------------------------------------------------------------------ what it shows

    /// <summary>MyWhoosh is not there and sent nothing: the trainer is let go.</summary>
    bool Free => _mode == AppMode.Idle && _app().Clients is null or 0;

    /// <summary>The mode for the log and status: MyWhoosh's, or what the rider's switch made of it.</summary>
    string ModeName => Free ? "Idle"
        : _mode == AppMode.Resistance ? "Resistance"
        : RideModeNow switch
        {
            RideMode.Sim => "Sim",
            RideMode.Flat => _mode == AppMode.Erg ? "FlatInWorkout" : _flatAfterWorkout ? "FlatAfterWorkout" : "Flat",
            _ => _sprint is not null ? "Sprint" : _mode == AppMode.Erg ? "Erg" : "OwnErg",
        };

    /// <summary>In free ride the overlay shows what the trainer measures (with TrainerSim the trainer sets the load).</summary>
    string SimWattsText() => _cfg.GearMode == GearMode.TrainerSim || !_lowCadence ? $"{(_cfg.GearMode == GearMode.TrainerSim ? _sample.PowerW : _targetW)} W" : "pedal";

    public RideSnapshot Snapshot()
    {
        var app = AppNow;
        var rm = RideModeNow;
        // the big number is what "+" / B change now: the gear, the workout's intensity, or the own ERG's power
        var (mode, detail, value, unit) =
            Free ? ("—", "trainer free", null, null)
            : _mode == AppMode.Resistance ? ("RES", $"res. {_resistance:0.0}", null, null)
            : rm switch
            {
                RideMode.Sim => ("SIM", $"{_appSim.GradePercent:0.0} %  {SimWattsText()}", null, null),
                RideMode.Flat when _mode == AppMode.Erg => ("FLAT", $"workout  {SimWattsText()}", null, null),
                RideMode.Flat when _flatAfterWorkout => ("FLAT", $"after workout  {SimWattsText()}", null, null),
                RideMode.Flat => ("FLAT", SimWattsText(), null, (string?)null),
                // the big number is the gear: "+" / "−" shift in a sprint
                RideMode.Erg when _mode == AppMode.Erg && _sprint is not null => ("SPRINT", $"target {ErgWatts()}  now {_sample.PowerW} W", null, null),
                RideMode.Erg when _mode == AppMode.Erg => ("ERG", $"target {_targetW} W", _ergIntensity.ToString(), "%"),
                // the own ERG: its power is the big number (in W, where the workout's ERG has a %), so no "own" and no
                // second target: cinema mode's badge puts it all on one line ("150 W  ERG  own  now 150 W" read as nonsense)
                _ => ("ERG", $"now {_sample.PowerW} W", _switch.OwnW.ToString(), "W"),
            };
        string? notice = _switchNotice is { } sn && _now() <= sn.Until ? sn.Text : null;
        return new RideSnapshot(Free, ModeName, _gears.Gear, _gears.Count, _gears.Ratio, _targetW,
            _sim, _appSim, _flatAfterWorkout, _ergTarget, _ergIntensity, _switch.OwnW,
            rm, RideSwitch.Context(app), RideModeWhy(), mode, detail, value, unit,
            RideSwitch.Available(app).Contains(RideMode.Sim), _switch.NextMode(app), notice);
    }
}
