using System.Text.Json.Nodes;
using TrainerBridge.Core;
using TrainerBridge.Core.Setup;

namespace TrainerBridge.Tests;

public class SetupTests
{
    [Fact]
    public void ConfigKeepsOtherKeysAndOnlyWhatDiffersFromTheDefaults()
    {
        const string existing = """
            {
              // the user's own
              "TrainerAddress": "11:22:33:44:55:66",
              "GradeScale": 0.5,
              "OverlayCorner": "TopRight",
            }
            """;
        var text = ConfigFile.Update(existing, new Dictionary<string, object?>
        {
            ["TrainerAddress"] = "F8:E4:E9:01:02:03",
            ["ClickAddress"] = "",                 // the default: left out
            ["OverlayCorner"] = "BottomLeft",      // back to the default: removed
            ["RiderMassKg"] = 80.0,
            ["AutoConnect"] = true,
        });
        var o = JsonNode.Parse(text)!.AsObject();
        Assert.Equal("F8:E4:E9:01:02:03", (string?)o["TrainerAddress"]);
        Assert.Equal(0.5, (double)o["GradeScale"]!);
        Assert.False(o.ContainsKey("OverlayCorner"));
        Assert.False(o.ContainsKey("ClickAddress"));
        Assert.Equal(80.0, (double)o["RiderMassKg"]!);
        Assert.True((bool)o["AutoConnect"]!);

        // and the bridge reads it back
        var path = Path.Combine(Path.GetTempPath(), $"tb-config-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, text);
            var cfg = BridgeConfig.Load(path);
            Assert.Equal("F8:E4:E9:01:02:03", cfg.TrainerAddress);
            Assert.Equal(80, cfg.RiderMassKg);
            Assert.Equal("BottomLeft", cfg.OverlayCorner);
        }
        finally
        {
            File.Delete(path);
            File.Delete(Path.Combine(Path.GetDirectoryName(path)!, "config.defaults.json"));
        }
    }

    [Fact]
    public void ConfigFromNothingAndUnknownKeys()
    {
        var text = ConfigFile.Update(null, new Dictionary<string, object?> { ["ClickAddress"] = "CC:0A:DF:00:00:01" });
        Assert.Equal("CC:0A:DF:00:00:01", (string?)JsonNode.Parse(text)!["ClickAddress"]);
        Assert.Throws<ArgumentException>(() => ConfigFile.Update(null, new Dictionary<string, object?> { ["NoSuchKey"] = 1 }));
    }

    [Fact]
    public void AdvertisementsTellTheDeviceAndTheStrongestIsSuggested()
    {
        Assert.Equal(DeviceKind.ClickRight, DeviceScan.Classify([(0x094A, [0x0A, 0x01])], ftms: false, power: false));
        Assert.Equal(DeviceKind.ClickLeft, DeviceScan.Classify([(0x094A, [0x0B])], ftms: false, power: false));
        Assert.Equal(DeviceKind.Trainer, DeviceScan.Classify([(0x0059, [0x01])], ftms: true, power: true));
        Assert.Equal(DeviceKind.PowerMeter, DeviceScan.Classify([], ftms: false, power: true));
        Assert.Equal(DeviceKind.CadenceSensor, DeviceScan.Classify([], ftms: false, power: false, csc: true));
        Assert.Equal(DeviceKind.PowerMeter, DeviceScan.Classify([], ftms: false, power: true, csc: true));
        Assert.Equal(DeviceKind.Trainer, DeviceScan.Classify([], ftms: true, power: true, csc: true));
        Assert.Equal(DeviceKind.Other, DeviceScan.Classify([], ftms: false, power: false));

        var scan = new DeviceScan();
        var t0 = DateTime.UtcNow;
        scan.Seen(0xF8E4E9000001, "D500", DeviceKind.Trainer, -80, t0);
        scan.Seen(0xF8E4E9000002, "Neighbour's", DeviceKind.Trainer, -95, t0);
        // a scan response: no services, so no kind, but the name stays and the kind is kept
        scan.Seen(0xF8E4E9000001, null, DeviceKind.Other, -60, t0.AddSeconds(1));
        scan.Seen(0xCC0ADF000001, "Zwift Click", DeviceKind.ClickRight, -70, t0);
        scan.Seen(0x112233445566, "TV", DeviceKind.Other, -40, t0);

        var best = scan.Best(DeviceKind.Trainer)!;
        Assert.Equal("F8:E4:E9:00:00:01", best.AddressText);
        Assert.Equal("D500", best.Name);
        Assert.Equal(DeviceKind.Trainer, best.Kind);
        Assert.Equal(2, best.Count);
        Assert.Equal(DeviceKind.Other, scan.Devices[^1].Kind);
        Assert.Equal("CC:0A:DF:00:00:01", scan.Best(DeviceKind.ClickRight)!.AddressText);
        Assert.Null(scan.Best(DeviceKind.PowerMeter));
    }

    [Fact]
    public void OneStrongAdvertisementDoesNotMakeAFarDeviceTheSuggestion()
    {
        var scan = new DeviceScan();
        var t0 = DateTime.UtcNow;
        for (int i = 0; i < 5; i++)
        {
            scan.Seen(0xF8E4E9000001, "near", DeviceKind.Trainer, -70, t0.AddSeconds(i));
            scan.Seen(0xF8E4E9000002, "far", DeviceKind.Trainer, -85, t0.AddSeconds(i));
        }
        scan.Seen(0xF8E4E9000002, null, DeviceKind.Trainer, -50, t0.AddSeconds(5));   // one lucky packet
        Assert.Equal("near", scan.Best(DeviceKind.Trainer)!.Name);
        Assert.InRange(scan.OfKind(DeviceKind.Trainer).Single(d => d.Name == "far").Rssi, -80, -70);
        // ...while one that stays strong takes over after a few
        for (int i = 0; i < 5; i++) scan.Seen(0xF8E4E9000002, null, DeviceKind.Trainer, -50, t0.AddSeconds(6 + i));
        Assert.Equal("far", scan.Best(DeviceKind.Trainer)!.Name);
    }

    [Theory]
    [InlineData("F8:E4:E9:01:02:03", 0xF8E4E9010203UL)]
    [InlineData("f8-e4-e9-01-02-03", 0xF8E4E9010203UL)]
    [InlineData(" F8E4E9010203 ", 0xF8E4E9010203UL)]
    [InlineData("F8:E4:E9:01:02", null)]
    [InlineData("hello", null)]
    [InlineData("", null)]
    public void Addresses(string text, ulong? expected) => Assert.Equal(expected, DeviceScan.Parse(text));

    [Fact]
    public void SameAddressMatchesMacAndCoreBluetoothUuids()
    {
        Assert.True(DeviceScan.SameAddress("F8:E4:E9:01:02:03", "f8-e4-e9-01-02-03"));
        Assert.True(DeviceScan.SameAddress("12345678-90AB-CDEF-1234-567890ABCDEF", "12345678-90ab-cdef-1234-567890abcdef"));
        Assert.False(DeviceScan.SameAddress("12345678-90AB-CDEF-1234-567890ABCDEF", "00000000-0000-0000-0000-000000000001"));
        Assert.False(DeviceScan.SameAddress("", ""));
    }
}
