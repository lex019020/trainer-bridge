using System.Text;
using TrainerBridge.Core;

namespace TrainerBridge.Tests;

public class ClickLeftTests
{
    static byte[] Varint(ulong v)
    {
        var b = new List<byte>();
        do { byte x = (byte)(v & 0x7F); v >>= 7; b.Add(v != 0 ? (byte)(x | 0x80) : x); } while (v != 0);
        return b.ToArray();
    }

    /// <summary>A button frame with these bits pressed (0) and every other bit 1.</summary>
    static byte[] Buttons(uint pressedBits) => [ZwiftClick.OpControllerNotification, 0x08, .. Varint(~pressedBits)];

    /// <summary>FF 05 00, then field 93 or 95 holding { 1: MAC as text, 2: mode }.</summary>
    static byte[] Status(int field, int mode)
    {
        byte[] inner = [0x0A, 12, .. Encoding.ASCII.GetBytes("CC0ADF000002"), 0x10, (byte)mode];
        return [0xFF, 0x05, 0x00, .. Varint((ulong)(field << 3 | 2)), (byte)inner.Length, .. inner];
    }

    /// <summary>2026-12-28: the right puck was reset at 50 s, 1.1 s before the left one turned out enabled.</summary>
    [Fact]
    public void TheRightPucksResetWaitsForTheLeftOnesVerdict()
    {
        static TimeSpan S(double s) => TimeSpan.FromSeconds(s);
        Assert.True(LeftUnlockCheck.RightWaits(S(50), true, ClickUnlock.Unknown));
        Assert.False(LeftUnlockCheck.RightWaits(S(50), true, ClickUnlock.NotEnabled));   // it needs its RESET
        Assert.False(LeftUnlockCheck.RightWaits(S(50), false, ClickUnlock.Unknown));     // no left puck connected
        Assert.False(LeftUnlockCheck.RightWaits(S(60), true, ClickUnlock.Unknown));      // it would fall asleep at 66 s
    }

    [Fact]
    public void LeftButtonsHaveTheirOwnBits()
    {
        Assert.Equal(ClickButtons.Left, ZwiftClick.Pressed(ZwiftClick.ButtonMap(Buttons(0x1))!.Value, ClickSide.Left));
        Assert.Equal(ClickButtons.Up, ZwiftClick.Pressed(ZwiftClick.ButtonMap(Buttons(0x2))!.Value, ClickSide.Left));
        Assert.Equal(ClickButtons.Right, ZwiftClick.Pressed(ZwiftClick.ButtonMap(Buttons(0x4))!.Value, ClickSide.Left));
        Assert.Equal(ClickButtons.Down, ZwiftClick.Pressed(ZwiftClick.ButtonMap(Buttons(0x8))!.Value, ClickSide.Left));
        Assert.Equal(ClickButtons.Minus, ZwiftClick.Pressed(ZwiftClick.ButtonMap(Buttons(0x100))!.Value, ClickSide.Left));
        Assert.Equal(ClickButtons.Minus, ZwiftClick.Pressed(ZwiftClick.ButtonMap(Buttons(0x200))!.Value, ClickSide.Left));
        Assert.Equal(ClickButtons.None, ZwiftClick.Pressed(ZwiftClick.ButtonMap(Buttons(0))!.Value, ClickSide.Left));
        // the right puck's mask would read the left's "−" (0x100) as Z: each side is read with its own
        Assert.Equal(ClickButtons.Z, ZwiftClick.Pressed(ZwiftClick.ButtonMap(Buttons(0x100))!.Value, ClickSide.Right));
        Assert.Equal(ClickButtons.Up | ClickButtons.Minus, ZwiftClick.PressedLeft(~(0x2u | 0x100u)));
    }

    [Fact]
    public void TheLockIsField93Mode1AndField95IsNot()
    {
        Assert.Equal((93, 1), ZwiftClick.Status(Status(93, 1)));
        Assert.True(ZwiftClick.IsLock(Status(93, 1)));
        Assert.False(ZwiftClick.IsLock(Status(93, 0)));
        // the frame both pucks send about 2 s after connecting: resetting on it loops forever
        Assert.Equal((95, 0), ZwiftClick.Status(Status(95, 0)));
        Assert.False(ZwiftClick.IsLock(Status(95, 1)));
        Assert.Equal([0xFF, 0x05, 0x00, 0xEA, 0x05], Status(93, 1)[..5]);
        Assert.Equal([0xFF, 0x05, 0x00, 0xFA, 0x05], Status(95, 0)[..5]);
        Assert.Null(ZwiftClick.Status(Buttons(0x1)));
        Assert.Null(ZwiftClick.Status([0xFF, 0x05, 0x00, 0xEA]));     // cut short
        Assert.True(ZwiftClick.IsChallenge([0xFF, 0x03, 0x00, 0x0A, 0x21]));
        Assert.False(ZwiftClick.IsChallenge(Status(93, 1)));
    }

    [Fact]
    public void InMenusTheArrowsMoveTheFrameAndMinusGoesBack()
    {
        Assert.Equal(LeftAction.MenuUp, LeftClick.For(ClickButtons.Up, inMenu: true));
        Assert.Equal(LeftAction.MenuDown, LeftClick.For(ClickButtons.Down, inMenu: true));
        Assert.Equal(LeftAction.MenuLeft, LeftClick.For(ClickButtons.Left, inMenu: true));
        Assert.Equal(LeftAction.MenuRight, LeftClick.For(ClickButtons.Right, inMenu: true));
        Assert.Equal(LeftAction.MenuBack, LeftClick.For(ClickButtons.Minus, inMenu: true));
    }

    [Fact]
    public void WithTheLeftClickInUseTheRightLettersDoNotMoveTheFrame()
    {
        Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Up, LeftClick.RightLetterMove(ClickButtons.Y, leftInUse: false));
        Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Left, LeftClick.RightLetterMove(ClickButtons.Z, leftInUse: false));
        Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Right, LeftClick.RightLetterMove(ClickButtons.A, leftInUse: false));
        Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Down, LeftClick.RightLetterMove(ClickButtons.B, leftInUse: false));
        // the left's arrows move it then; the letters keep only their holds
        foreach (var letter in new[] { ClickButtons.Y, ClickButtons.Z, ClickButtons.A, ClickButtons.B })
            Assert.Null(LeftClick.RightLetterMove(letter, leftInUse: true));
        // "+" is no move either way: it presses the item
        Assert.Null(LeftClick.RightLetterMove(ClickButtons.Plus, leftInUse: false));
        // Z held asked "close MyWhoosh?": A answers it even with the left Click in use (2026-12-04: it did nothing)
        Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Right, LeftClick.RightLetterMove(ClickButtons.A, leftInUse: true, confirming: true));
        Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Left, LeftClick.RightLetterMove(ClickButtons.Z, leftInUse: true, confirming: true));
    }

    [Fact]
    public void TheLeftButtonsMoveTheFrameButOnlyCancelAQuestion()
    {
        Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Up, LeftClick.MenuKeyOf(LeftAction.MenuUp));
        Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Down, LeftClick.MenuKeyOf(LeftAction.MenuDown));
        Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Left, LeftClick.MenuKeyOf(LeftAction.MenuLeft));
        Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Right, LeftClick.MenuKeyOf(LeftAction.MenuRight));
        Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Back, LeftClick.MenuKeyOf(LeftAction.MenuBack));
        // its → is the same key as the right's A: while "close MyWhoosh?" waits it must not confirm
        foreach (var a in new[] { LeftAction.MenuUp, LeftAction.MenuDown, LeftAction.MenuLeft, LeftAction.MenuRight, LeftAction.MenuBack })
            Assert.Equal(TrainerBridge.Core.Menus.MenuKey.Cancel, LeftClick.MenuKeyOf(a, confirming: true));
        // the ride's actions are no menu keys
        Assert.Null(LeftClick.MenuKeyOf(LeftAction.SteerRight, confirming: true));
        Assert.Null(LeftClick.MenuKeyOf(LeftAction.GearDown));
    }

    [Fact]
    public void InARideLeftAndRightSteerUpGoesStraightAtAJunctionMinusShiftsDown()
    {
        Assert.Equal(LeftAction.SteerLeft, LeftClick.For(ClickButtons.Left, inMenu: false));
        Assert.Equal(LeftAction.SteerRight, LeftClick.For(ClickButtons.Right, inMenu: false));
        Assert.Equal(LeftAction.Straight, LeftClick.For(ClickButtons.Up, inMenu: false));
        Assert.Equal(LeftAction.GearDown, LeftClick.For(ClickButtons.Minus, inMenu: false));
        Assert.Equal(LeftAction.None, LeftClick.For(ClickButtons.Down, inMenu: false));
        // the right puck's buttons are not the left's business
        Assert.Equal(LeftAction.None, LeftClick.For(ClickButtons.B, inMenu: false));
        Assert.Equal(LeftAction.None, LeftClick.For(ClickButtons.Plus, inMenu: true));
        // steering goes through the letter buttons' junction / OpenBikeControl handling under its own names
        Assert.Equal("Left", LeftClick.SteerName(LeftAction.SteerLeft));
        Assert.Equal("Right", LeftClick.SteerName(LeftAction.SteerRight));
        Assert.Equal("Up", LeftClick.SteerName(LeftAction.Straight));
        Assert.Null(LeftClick.SteerName(LeftAction.GearDown));
        // at a junction ←, ↑ and → pick the tile that way
        Assert.Equal("Left", LeftClick.DefaultJunction("Left"));
        Assert.Equal("Straight", LeftClick.DefaultJunction("Up"));
        Assert.Equal("Right", LeftClick.DefaultJunction("Right"));
        Assert.Null(LeftClick.DefaultJunction("Y"));     // the right puck's letters: their config (ClickJunction)
        Assert.Equal(["Left", "Up", "Right"], LeftClick.RideArrows.Select(a => a.Name));
        Assert.All(LeftClick.RideArrows, a => Assert.True(LeftClick.IsArrow(a.Name)));
        Assert.False(LeftClick.IsArrow("Y"));
        // without a junction ← and → steer; ↑ has nothing of its own there
        Assert.Equal("0x18", LeftClick.DefaultObc("Left"));
        Assert.Equal("0x19", LeftClick.DefaultObc("Right"));
        Assert.Null(LeftClick.DefaultObc("Up"));
        Assert.Null(LeftClick.DefaultObc("Z"));         // the right puck's letters keep their config
    }

    [Fact]
    public void TheLeftPuckIsOptional()
    {
        var cfg = new BridgeConfig();
        Assert.Equal("", cfg.LeftClickAddress);
        Assert.Equal(40, cfg.LeftClickKeepAliveSeconds);
        // a RESET later than the lock (about 50 s) would come too late
        cfg.LeftClickKeepAliveSeconds = 90;
        cfg.Validate();
        Assert.True(cfg.LeftClickKeepAliveSeconds + 5 < 50);
    }

    [Fact]
    public void APuckBackFromItsResetSaysSoInMenus()
    {
        var on = new PuckLink(true, Connected: true, Available: true);
        var back = new PuckLink(true, Connected: false, Available: true);   // a planned RESET, a few seconds
        var asleep = new PuckLink(true, Connected: false, Available: false);
        PuckLink none = default;
        Assert.Empty(ClickNotices.Reconnecting(on, on));
        Assert.Empty(ClickNotices.Reconnecting(asleep, none));
        // the right one alone is just "Click"
        Assert.Equal(["Click reconnecting…"], ClickNotices.Reconnecting(back, none));
        Assert.Equal(["Right Click reconnecting…", "Left Click reconnecting…"], ClickNotices.Reconnecting(back, back));
        Assert.Equal(["Left Click reconnecting…"], ClickNotices.Reconnecting(on, back));
        Assert.Equal(LinkDot.On, on.Dot);
        Assert.Equal(LinkDot.Reconnecting, back.Dot);
        Assert.Equal(LinkDot.Off, asleep.Dot);
    }

    [Fact]
    public void FramesInWords()
    {
        Assert.Equal("status field 93 mode 1: LOCKED", ZwiftClick.Describe(Status(93, 1)));
        Assert.Equal("status field 95 mode 0", ZwiftClick.Describe(Status(95, 0)));
        Assert.StartsWith("buttons 0xFFFFFFF7 [Down]", ZwiftClick.Describe(Buttons(0x8), ClickSide.Left));
        Assert.Equal("battery 80 %", ZwiftClick.Describe([0x19, 0x10, 0x50]));
        Assert.Equal("unlock challenge", ZwiftClick.Describe([0xFF, 0x03, 0x00]));
        Assert.Equal("?", ZwiftClick.Describe([0x42]));
    }
}
