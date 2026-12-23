using TrainerBridge.Core;
using TrainerBridge.Core.Platform;
using TrainerBridge.Mac.Ble;
using TrainerBridge.Mac.Net;

namespace TrainerBridge.Mac.Platform;

/// <summary>
/// macOS implementation of <see cref="IPlatform"/>: CoreBluetooth BLE devices, in-process <c>DNSServiceRegister</c> mDNS,
/// and NSWorkspace MyWhoosh detection. Milestone 1 leaves screen capture, pointer, OCR, and Zwift launcher off.
/// </summary>
sealed class MacPlatform : IPlatform
{
    readonly List<MacClickDevice> _clicks = new();
    MacMdnsAdvertiser? _mdns;

    public MacBleCentral Ble { get; }

    public MacPlatform(MacBleCentral ble)
    {
        Ble = ble;
    }

    public ITrainerDevice CreateTrainer(string address) => new MacTrainerDevice(Ble, address);

    public IClickDevice CreateClick(string address, ClickKeepAlive keepAlive, int keepAliveSeconds, ClickSide side = ClickSide.Right)
    {
        var click = new MacClickDevice(Ble, address, keepAlive, keepAliveSeconds, side);
        _clicks.Add(click);
        return click;
    }

    public void ReconnectClicks()
    {
        foreach (var c in _clicks) c.ResetOrReconnect();
    }

    public IPowerMeterDevice CreatePowerMeter(string address, string label = "meter") => new MacPowerMeterDevice(Ble, address, label);

    public ICadenceDevice CreateCadenceSensor(string address) => new MacCadenceDevice(Ble, address);

    public IMdnsAdvertiser CreateMdns() => _mdns = new MacMdnsAdvertiser();

    public void DisposeMdns()
    {
        _mdns?.Dispose();
        _mdns = null;
    }

    public IScreen Screen { get; } = new NullScreen();
    public IPointer Pointer { get; } = new NullPointer();
    public IKeyboard Keyboard { get; } = new NullKeyboard();
    public IForegroundApp Foreground { get; } = new NullForegroundApp();
    public IAppLauncher MyWhoosh { get; } = new MacMyWhooshApp();
    public ITextReader? Text => null;
    public IZwiftApp? Zwift => null;
}
