using System.Text.Json;
using TrainerBridge.Core;

namespace TrainerBridge.Tests;

/// <summary>
/// The left Click's Zwift unlock from its frames, with the timings logged on the laptop (firmware 1.0.1): not enabled,
/// the challenge comes at about +3.5 s and again at about +20 s; enabled (after the Zwift app), only the first one by
/// 30 s, and now and then a late one that changes nothing.
/// </summary>
public class ClickUnlockTests
{
    static readonly DateTime T0 = new(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
    static DateTime At(double s) => T0.AddSeconds(s);

    static LeftUnlockCheck Started()
    {
        var c = new LeftUnlockCheck();
        c.Start(T0);
        return c;
    }

    [Fact]
    public void OneEarlyChallengeAndNoRepeatIsEnabledBeforeTheReset()
    {
        var c = Started();
        c.Challenge(At(4.0));
        Assert.Equal(ClickUnlock.Unknown, c.Verdict(At(20)));
        Assert.Equal(ClickUnlock.Unknown, c.Verdict(At(29.9)));
        Assert.Equal(ClickUnlock.Enabled, c.Verdict(At(30)));
        // decided before the left's RESET (LeftClickKeepAliveSeconds 40, at most 44)
        Assert.True(LeftUnlockCheck.DecideAt < TimeSpan.FromSeconds(40));
        Assert.Equal(ClickUnlock.Enabled, c.Verdict(At(160)));
    }

    [Fact]
    public void ARepeatedChallengeIsNotEnabled()
    {
        var c = Started();
        c.Challenge(At(3.5));
        Assert.Equal(ClickUnlock.Unknown, c.Verdict(At(10)));
        c.Challenge(At(20.1));
        Assert.Equal(ClickUnlock.NotEnabled, c.Verdict(At(20.2)));
        Assert.Equal(ClickUnlock.NotEnabled, c.Verdict(At(60)));
    }

    [Fact]
    public void AChallengeInTheRepeatWindowAloneIsNotEnabled()
    {
        // 2026-11-29: one session logged only the +17.8 s challenge (the first one was missed while connecting)
        var c = Started();
        c.Challenge(At(17.8));
        Assert.Equal(ClickUnlock.NotEnabled, c.Verdict(At(18)));
    }

    [Fact]
    public void TwoEarlyChallengesAreNotEnabledEither()
    {
        var c = Started();
        c.Challenge(At(3));
        c.Challenge(At(9));
        Assert.Equal(ClickUnlock.NotEnabled, c.Verdict(At(30)));
    }

    [Fact]
    public void NoChallengeStaysUnknown()
    {
        var c = Started();
        Assert.Equal(ClickUnlock.Unknown, c.Verdict(At(30)));
        Assert.Equal(ClickUnlock.Unknown, c.Verdict(At(120)));
        // before any handshake nothing counts
        var none = new LeftUnlockCheck();
        none.Challenge(At(4));
        Assert.Equal(ClickUnlock.Unknown, none.Verdict(At(60)));
        Assert.Equal(TimeSpan.Zero, none.Up(At(60)));
    }

    [Fact]
    public void NoChallengeIsEnabledWhenTheZwiftAppsPairingVouches()
    {
        // 2026-12-06, laptop: the bridge's Zwift step paired the left Click at 12:08:46, the bridge connected it at
        // 12:08:56 and no challenge came in 30 s (a reconnect without a reboot); its RESET then was needless
        var c = Started();
        Assert.Equal(ClickUnlock.Unknown, c.Verdict(At(29.9), vouched: true));
        Assert.Equal(ClickUnlock.Enabled, c.Verdict(At(30), vouched: true));
        Assert.True(c.NoChallenge);
        // without the pairing it stays unknown (the RESET keep-alive as before)
        Assert.Equal(ClickUnlock.Unknown, c.Verdict(At(30)));
    }

    [Fact]
    public void ThePuckItselfSaysMoreThanThePairing()
    {
        // a repeated challenge, or one in the repeat window alone: not enabled, whatever the pairing says
        var repeat = Started();
        repeat.Challenge(At(3.5));
        repeat.Challenge(At(20.1));
        Assert.Equal(ClickUnlock.NotEnabled, repeat.Verdict(At(30), vouched: true));
        var late = Started();
        late.Challenge(At(17.8));
        Assert.Equal(ClickUnlock.NotEnabled, late.Verdict(At(30), vouched: true));
        Assert.False(late.NoChallenge);
        // one early challenge and no repeat: enabled by the puck's own word, as without the pairing
        var early = Started();
        early.Challenge(At(4));
        Assert.Equal(ClickUnlock.Enabled, early.Verdict(At(30), vouched: true));
        Assert.False(early.NoChallenge);
        // a lock frame (other firmware) too
        var locked = Started();
        locked.Lock();
        Assert.Equal(ClickUnlock.NotEnabled, locked.Verdict(At(30), vouched: true));
    }

    [Fact]
    public void ButtonFramesPastTheLockTimeProveItEnabled()
    {
        var c = Started();
        c.ButtonFrame(At(50));     // before the lock time: proves nothing
        Assert.Equal(ClickUnlock.Unknown, c.Verdict(At(54)));
        c.ButtonFrame(At(58.8));
        Assert.Equal(ClickUnlock.Enabled, c.Verdict(At(59)));
    }

    [Fact]
    public void ALateChallengeDoesNotTurnAnEnabledPuckNotEnabled()
    {
        // 2026-12-04 16:27, laptop: challenges at +5.2 s and +92.7 s after a reboot, presses until the RESET that the
        // late one caused; in another session presses went on 190 s after such a late challenge
        var c = Started();
        c.Challenge(At(5.2));
        Assert.Equal(ClickUnlock.Enabled, c.Verdict(At(30)));
        c.Challenge(At(92.7));
        Assert.Equal(ClickUnlock.Enabled, c.Verdict(At(92.8)));
        c.ButtonFrame(At(150));
        Assert.Equal(ClickUnlock.Enabled, c.Verdict(At(200)));
    }

    [Fact]
    public void AReconnectWithoutARebootBringsNoEarlyChallenge()
    {
        // 2026-12-04 16:34: no challenge by 30 s, then one at +37.3 s, presses all along
        var c = Started();
        Assert.Equal(ClickUnlock.Unknown, c.Verdict(At(30)));
        c.Challenge(At(37.3));
        Assert.Equal(ClickUnlock.Unknown, c.Verdict(At(40)));
        c.ButtonFrame(At(56.4));
        Assert.Equal(ClickUnlock.Enabled, c.Verdict(At(57)));
    }

    [Fact]
    public void PressesPastTheLockTimeOutweighARepeatButNotALockFrame()
    {
        var c = Started();
        c.Challenge(At(3.5));
        c.Challenge(At(20));
        Assert.Equal(ClickUnlock.NotEnabled, c.Verdict(At(25)));
        c.ButtonFrame(At(58));
        Assert.Equal(ClickUnlock.Enabled, c.Verdict(At(58.1)));
        c.Lock();
        Assert.Equal(ClickUnlock.NotEnabled, c.Verdict(At(60)));
    }

    [Fact]
    public void ALockFrameIsNotEnabled()
    {
        var c = Started();
        c.Challenge(At(4));
        c.Lock();
        Assert.Equal(ClickUnlock.NotEnabled, c.Verdict(At(40)));
    }

    [Fact]
    public void EachConnectionIsLookedAtAnew()
    {
        var c = Started();
        c.Challenge(At(3.5));
        c.Challenge(At(20));
        Assert.Equal(ClickUnlock.NotEnabled, c.Verdict(At(25)));
        // a RESET, the handshake again: enabled meanwhile (the Zwift app paired it)
        c.Start(At(47));
        Assert.Equal(ClickUnlock.Unknown, c.Verdict(At(48)));
        Assert.Equal(TimeSpan.FromSeconds(3), c.Up(At(50)));
        c.Challenge(At(51));
        Assert.Equal(ClickUnlock.Enabled, c.Verdict(At(77)));
    }

    [Fact]
    public void TheLeftKeepAliveIsAutoUnlessSetToResetOrNone()
    {
        Assert.Equal(ClickKeepAlive.Auto, new BridgeConfig().LeftClickKeepAlive);
        foreach (var (set, expected) in new[]
        {
            (ClickKeepAlive.Reset, ClickKeepAlive.Reset), (ClickKeepAlive.None, ClickKeepAlive.None),
            (ClickKeepAlive.Auto, ClickKeepAlive.Auto), (ClickKeepAlive.Handshake, ClickKeepAlive.Auto),
            (ClickKeepAlive.Get, ClickKeepAlive.Auto), (ClickKeepAlive.BatteryRead, ClickKeepAlive.Auto),
        })
        {
            var cfg = new BridgeConfig { LeftClickKeepAlive = set };
            cfg.Validate();
            Assert.Equal(expected, cfg.LeftClickKeepAlive);
        }
        // written and read as a word in config.json
        Assert.Contains("\"LeftClickKeepAlive\": \"Auto\"", new BridgeConfig().ToJson());
        var read = JsonSerializer.Deserialize<BridgeConfig>("{\"LeftClickKeepAlive\": \"Reset\"}", BridgeConfig.Json)!;
        Assert.Equal(ClickKeepAlive.Reset, read.LeftClickKeepAlive);
    }
}
