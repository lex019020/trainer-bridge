namespace TrainerBridge.Core;

/// <summary>One puck's link as the hints and the gear window need it (Available: connected, or back soon from a planned RESET).</summary>
public readonly record struct PuckLink(bool Configured, bool Connected, bool Available)
{
    public LinkDot Dot => Connected ? LinkDot.On : Available ? LinkDot.Reconnecting : LinkDot.Off;
}

/// <summary>
/// "Click reconnecting…" while a puck comes back from its keep-alive RESET (a few seconds without presses): shown in
/// MyWhoosh menus, where the gear window with its dots is hidden. With both pucks they are named Right and Left.
/// </summary>
public static class ClickNotices
{
    public static IReadOnlyList<string> Reconnecting(PuckLink right, PuckLink left)
    {
        var list = new List<string>();
        bool both = right.Configured && left.Configured;
        if (right.Configured && right.Dot == LinkDot.Reconnecting) list.Add(both ? "Right Click reconnecting…" : "Click reconnecting…");
        if (left.Configured && left.Dot == LinkDot.Reconnecting) list.Add("Left Click reconnecting…");
        return list;
    }
}

/// <summary>What a button of the left Click v2 does.</summary>
public enum LeftAction { None, MenuUp, MenuDown, MenuLeft, MenuRight, MenuBack, SteerLeft, SteerRight, Straight, GearDown }

/// <summary>
/// The left Click v2 (four arrows and "−") next to the right one: in a MyWhoosh menu the arrows move the frame and
/// "−" goes back; in a ride ← and → steer, at a junction ←, ↑ and → pick the tile that way (with the left Click in use
/// only they do: the right one's letters keep their ride actions), and "−" shifts down like B (the gear, the ERG
/// intensity or the own ERG power); ↓ is free.
/// </summary>
public static class LeftClick
{
    /// <summary>The left puck's buttons, in the order presses are handled.</summary>
    public static readonly ClickButtons[] Buttons = [ClickButtons.Up, ClickButtons.Down, ClickButtons.Left, ClickButtons.Right, ClickButtons.Minus];

    public static LeftAction For(ClickButtons button, bool inMenu) => (button, inMenu) switch
    {
        (ClickButtons.Up, true) => LeftAction.MenuUp,
        (ClickButtons.Down, true) => LeftAction.MenuDown,
        (ClickButtons.Left, true) => LeftAction.MenuLeft,
        (ClickButtons.Right, true) => LeftAction.MenuRight,
        (ClickButtons.Minus, true) => LeftAction.MenuBack,
        (ClickButtons.Left, false) => LeftAction.SteerLeft,
        (ClickButtons.Right, false) => LeftAction.SteerRight,
        (ClickButtons.Up, false) => LeftAction.Straight,
        (ClickButtons.Minus, false) => LeftAction.GearDown,
        _ => LeftAction.None,
    };

    /// <summary>
    /// How a letter of the right Click moves the frame in a menu (Y up, Z left, A right, B down). With the left Click in
    /// use it does not: the left's arrows move the frame, and the letters only do their holds. Except while a held letter
    /// asks first (<paramref name="confirming"/>: closing MyWhoosh, save and exit): then the letters answer it (A confirms,
    /// the others cancel), with or without the left Click.
    /// </summary>
    public static Menus.MenuKey? RightLetterMove(ClickButtons letter, bool leftInUse, bool confirming = false) =>
        leftInUse && !confirming ? null : letter switch
    {
        ClickButtons.Y => Menus.MenuKey.Up,
        ClickButtons.Z => Menus.MenuKey.Left,
        ClickButtons.A => Menus.MenuKey.Right,
        ClickButtons.B => Menus.MenuKey.Down,
        _ => null,
    };

    /// <summary>
    /// The menu key of a left button in a menu (null for the ride's actions). While a held letter asks first
    /// (<paramref name="confirming"/>) every left button cancels: only the right Click's A confirms, as the hints say
    /// (its → would be the same key as A otherwise).
    /// </summary>
    public static Menus.MenuKey? MenuKeyOf(LeftAction action, bool confirming = false) => action switch
    {
        LeftAction.MenuUp or LeftAction.MenuDown or LeftAction.MenuLeft or LeftAction.MenuRight or LeftAction.MenuBack when confirming
            => Menus.MenuKey.Cancel,
        LeftAction.MenuUp => Menus.MenuKey.Up,
        LeftAction.MenuDown => Menus.MenuKey.Down,
        LeftAction.MenuLeft => Menus.MenuKey.Left,
        LeftAction.MenuRight => Menus.MenuKey.Right,
        LeftAction.MenuBack => Menus.MenuKey.Back,
        _ => null,
    };

    /// <summary>The name a ride button of the left puck has among the letter buttons (ClickJunction, ClickObcButtons keys).</summary>
    public static string? SteerName(LeftAction action) => action switch
    {
        LeftAction.SteerLeft => "Left",
        LeftAction.SteerRight => "Right",
        LeftAction.Straight => "Up",
        _ => null,
    };

    /// <summary>The left puck's ride buttons by their names among the letter buttons, with their arrows on the hints.</summary>
    public static readonly (string Name, string Arrow)[] RideArrows = [("Left", "←"), ("Up", "↑"), ("Right", "→")];

    /// <summary>A name among the letter buttons that is one of the left puck's arrows (not a letter of the right one).</summary>
    public static bool IsArrow(string name) => name is "Left" or "Up" or "Right";

    /// <summary>Built-in junction direction of the left puck's ←, ↑ and → (config can override).</summary>
    public static string? DefaultJunction(string name) => name switch { "Left" => "Left", "Up" => "Straight", "Right" => "Right", _ => null };

    /// <summary>Built-in OpenBikeControl button of the left puck's ← and → in a ride: steering (config can override).</summary>
    public static string? DefaultObc(string name) => name switch { "Left" => "0x18", "Right" => "0x19", _ => null };
}
