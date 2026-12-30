namespace TrainerBridge.Core.Menus;

/// <summary>
/// The timings of the menu navigation and the screen watcher, together because they depend on one another (each says
/// on what).
/// </summary>
public static class MenuTiming
{
    /// <summary>How often the watcher looks at the screen while MyWhoosh is in front.</summary>
    public static readonly TimeSpan WatchPeriod = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// A look at the screen this recent is used for a press without a new capture (moving the frame is instant): more
    /// than two <see cref="WatchPeriod"/>s, so that a look of the watcher is always this recent while it runs.
    /// </summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMilliseconds(600);

    /// <summary>
    /// The engine takes the Click buttons for the menu only while the watcher's last look is this recent (several
    /// <see cref="WatchPeriod"/>s: one slow capture does not turn them back into gear changes).
    /// </summary>
    public static readonly TimeSpan StateFresh = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// After a click the watcher looks every <see cref="BurstStep"/> until the same screen and item showed
    /// <see cref="BurstSame"/> more times in a row, for at most <see cref="BurstFor"/> (the frame shows on the new screen
    /// as soon as its animation ends).
    /// </summary>
    public static readonly TimeSpan BurstStep = TimeSpan.FromMilliseconds(40), BurstFor = TimeSpan.FromSeconds(1.5);
    /// <inheritdoc cref="BurstStep"/>
    public const int BurstSame = 3;

    /// <summary>A press that needs a second one (<see cref="MenuTarget.Confirm"/>, a held button that asks first) waits this long for it.</summary>
    public static readonly TimeSpan ConfirmWindow = TimeSpan.FromSeconds(4);

    /// <summary>
    /// A scroll the same way as the last one within this time tells whether the last one moved the list (if not, the
    /// list is at its end); a separate window from <see cref="ConfirmWindow"/> that happens to be as long.
    /// </summary>
    public static readonly TimeSpan ScrollWindow = TimeSpan.FromSeconds(4);

    /// <summary>
    /// A press should lead to the next screen within <see cref="ExpectWait"/> (<see cref="ExpectSlowWait"/> when a loading
    /// screen or an upload comes first); still on the same screen <see cref="LostPress"/> after it (less than the wait),
    /// the click seems lost and is pressed once more.
    /// </summary>
    public static readonly TimeSpan ExpectWait = TimeSpan.FromSeconds(6), ExpectSlowWait = TimeSpan.FromSeconds(45),
        LostPress = TimeSpan.FromSeconds(2.5);

    /// <summary>
    /// A press waits for the last one to show: until its screen has left for another one when it leads away, or
    /// <see cref="PressSettle"/> when it may stay (a scroll, a tab, a slider); never longer than <see cref="PressCap"/>
    /// (MyWhoosh drops a click now and then), which is less than <see cref="LostPress"/>: a lost press is pressed again
    /// only after the next one could go on. Looked at every <see cref="BurstStep"/>.
    /// </summary>
    public static readonly TimeSpan PressSettle = TimeSpan.FromMilliseconds(400), PressCap = TimeSpan.FromSeconds(2);

    /// <summary>
    /// A list where a click chooses and MyWhoosh's focus only frames (<see cref="FocusChoice"/>, the routes): the framed
    /// card is clicked once the focus has rested for <see cref="ChooseAfter"/> (walking on through the list clicks
    /// nothing), and once more when it does not show as chosen <see cref="ChosenShows"/> after that. A press that needs
    /// the choice (Ride) waits for it, for at most <see cref="ChooseCap"/>, more than both clicks take.
    /// </summary>
    public static readonly TimeSpan ChooseAfter = TimeSpan.FromMilliseconds(400), ChosenShows = TimeSpan.FromMilliseconds(800),
        ChooseCap = TimeSpan.FromSeconds(4);

    /// <summary>How many screens the history keeps.</summary>
    public const int HistoryLength = 30;

    /// <summary>
    /// A screen the bridge does not know that shows shorter than this is a fade between two screens or a toast over
    /// one: the screen before it, showing again, was not left (its frame stays).
    /// </summary>
    public static readonly TimeSpan UnknownBlip = TimeSpan.FromSeconds(3);

    /// <summary>
    /// A screen the bridge does not know right after a menu is photographed once it has shown for
    /// <see cref="UnknownShotAfter"/> (longer than a <see cref="UnknownBlip"/>); one photo per <see cref="ShotGap"/> at most.
    /// </summary>
    public static readonly TimeSpan UnknownShotAfter = UnknownBlip, ShotGap = TimeSpan.FromSeconds(30);

    /// <summary>Between the repeated OpenBikeControl presses of one press (a scroll item presses an arrow three times).</summary>
    public static readonly TimeSpan ObcTapGap = TimeSpan.FromMilliseconds(150);

    /// <summary>Between the two clicks on a tab (<see cref="MenuTarget.Twice"/>).</summary>
    public static readonly TimeSpan TabClickGap = TimeSpan.FromMilliseconds(120);

    /// <summary>How long dragging a slider's handle takes.</summary>
    public static readonly TimeSpan SliderDrag = TimeSpan.FromMilliseconds(250);
}

/// <summary>
/// The time and the waits of the menu code (navigator, auto setup): the system's, or a test's that moves on only when
/// something waits.
/// </summary>
public class MenuClock
{
    public static readonly MenuClock System = new();

    public virtual DateTime UtcNow => DateTime.UtcNow;

    /// <summary>Blocks for <paramref name="time"/>, or until <paramref name="ct"/> is cancelled.</summary>
    public virtual void Sleep(TimeSpan time, CancellationToken ct = default)
    {
        if (ct.CanBeCanceled) ct.WaitHandle.WaitOne(time);
        else Thread.Sleep(time);
    }

    public virtual Task Delay(TimeSpan time, CancellationToken ct) => Task.Delay(time, ct);
}
