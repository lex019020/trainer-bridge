using System.Text.Json;
using TrainerBridge.Core;

namespace TrainerBridge.Tests;

/// <summary>
/// Connecting to a Click as the official app does (from an HCI capture of it): the handshake "RideOn 02 04", and one init
/// GET <c>00 08 80 08</c> after it behind its own switch (off by default). Their effect on the puck is checked by hand
/// (click-test --init-get).
/// </summary>
public class ClickConnectTests
{
    [Fact]
    public void TheHandshakeIsRideOn0204()
    {
        Assert.Equal(8, ZwiftClick.Handshake.Length);
        Assert.Equal([0x52, 0x69, 0x64, 0x65, 0x4F, 0x6E, 0x02, 0x04], ZwiftClick.Handshake);
        // the pucks indicate back "RideOn 02 03" (their state byte, not an echo): still read as the handshake reply
        Assert.True(ZwiftClick.IsHandshakeReply([0x52, 0x69, 0x64, 0x65, 0x4F, 0x6E, 0x02, 0x03]));
    }

    [Fact]
    public void TheInitGetIs00088008()
    {
        Assert.Equal(4, ZwiftClick.InitGet.Length);
        Assert.Equal([0x00, 0x08, 0x80, 0x08], ZwiftClick.InitGet);
    }

    [Fact]
    public void InitGetForSendsNothingWhenOffAndTheInitGetWhenOn()
    {
        Assert.Null(ZwiftClick.InitGetFor(false));
        Assert.Equal([0x00, 0x08, 0x80, 0x08], ZwiftClick.InitGetFor(true));
    }

    [Fact]
    public void TheSwitchIsOffByDefaultAndValidateLeavesItSo()
    {
        var cfg = new BridgeConfig();
        Assert.False(cfg.ClickSendInitGet);
        cfg.Validate();
        Assert.False(cfg.ClickSendInitGet);

        var on = new BridgeConfig { ClickSendInitGet = true };
        on.Validate();
        Assert.True(on.ClickSendInitGet);
    }

    [Fact]
    public void ConfigJsonTurnsItOnAndListsItInTheDefaults()
    {
        Assert.True(JsonSerializer.Deserialize<BridgeConfig>("""{ "ClickSendInitGet": true }""", BridgeConfig.Json)!.ClickSendInitGet);

        // config.defaults.json lists every key: this one as well, and no pairing switch any more
        var defaults = new BridgeConfig().ToJson();
        Assert.Contains("\"ClickSendInitGet\": false", defaults);
        Assert.DoesNotContain("ClickPairOnConnect", defaults);
    }

    [Fact]
    public void TheInitGetIsNoneOfTheFramesThePuckSends()
    {
        // a request to the puck: nothing reads it as buttons, a handshake reply, a challenge or a reset
        var g = ZwiftClick.InitGet;
        Assert.Null(ZwiftClick.ButtonMap(g));
        Assert.False(ZwiftClick.IsHandshakeReply(g));
        Assert.False(ZwiftClick.IsChallenge(g));
        Assert.NotEqual(ZwiftClick.OpReset, g[0]);
    }
}
