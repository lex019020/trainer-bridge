// Small FTMS diagnostic for a BLE smart trainer.
//   info            read features, ranges and training status (read-only)
//   watch <sec>     subscribe to bike data, machine status and control point responses (no commands sent)
//   test            take control and set 100 W, then 250 W, then release (only with no other app connected)
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

var mode = args.Length > 0 ? args[0] : "info";
var seconds = args.Length > 1 ? int.Parse(args[1]) : 60;
ulong address = args.Length > 2 ? Convert.ToUInt64(args[2], 16) : 0xF8E4E9000001UL;

static void Log(string s) => Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {s}");
static Guid U16(ushort v) => new($"0000{v:x4}-0000-1000-8000-00805f9b34fb");
static string Hex(byte[] b) => BitConverter.ToString(b).Replace("-", " ");

var dev = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
if (dev is null) { Log("device not found"); return 1; }
Log($"device: {dev.Name} status={dev.ConnectionStatus}");
var sr = await dev.GetGattServicesForUuidAsync(U16(0x1826), BluetoothCacheMode.Uncached);
Log($"FTMS service: {sr.Status} count={sr.Services.Count}");
if (sr.Status != GattCommunicationStatus.Success || sr.Services.Count == 0) return 2;
var svc = sr.Services[0];
Log($"open shared: {await svc.OpenAsync(GattSharingMode.SharedReadAndWrite)}");
var acc = await svc.RequestAccessAsync();
Log($"access: {acc}");
var cr = await svc.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
Log($"characteristics: {cr.Status}");
var ch = cr.Characteristics.ToDictionary(c => c.Uuid);
foreach (var c in cr.Characteristics) Log($"  {c.Uuid.ToString().Substring(4, 4)} {c.CharacteristicProperties}");
GattCharacteristic? Get(ushort id) => ch.TryGetValue(U16(id), out var c) ? c : null;

async Task<byte[]?> Read(ushort id)
{
    var c = Get(id); if (c is null) return null;
    var r = await c.ReadValueAsync(BluetoothCacheMode.Uncached);
    if (r.Status != GattCommunicationStatus.Success) { Log($"read {id:x4}: {r.Status}"); return null; }
    return r.Value.ToArray();
}

string[] targetNames = ["SpeedTarget", "InclineTarget", "ResistanceTarget", "PowerTarget", "HRTarget", "ExpEnergy", "Steps", "Strides", "Distance", "TrainingTime", "2Zones", "3Zones", "5Zones", "IndoorBikeSimulation", "WheelCircumference", "SpinDown", "TargetedCadence"];
if (await Read(0x2ACC) is { Length: >= 8 } f)
{
    uint tf = BitConverter.ToUInt32(f, 4);
    Log($"features machine=0x{BitConverter.ToUInt32(f, 0):X8} target=0x{tf:X8}: " + string.Join(", ", Enumerable.Range(0, 17).Where(i => (tf & (1u << i)) != 0).Select(i => targetNames[i])));
}
if (await Read(0x2AD6) is { Length: >= 6 } rr) Log($"resistance range: {BitConverter.ToInt16(rr, 0) / 10.0}..{BitConverter.ToInt16(rr, 2) / 10.0} step {BitConverter.ToUInt16(rr, 4) / 10.0}");
if (await Read(0x2AD8) is { Length: >= 6 } pr) Log($"power range: {BitConverter.ToInt16(pr, 0)}..{BitConverter.ToInt16(pr, 2)} W step {BitConverter.ToUInt16(pr, 4)}");
if (await Read(0x2AD3) is { } ts) Log($"training status: {Hex(ts)}");
if (mode == "info") return 0;

DateTime lastData = DateTime.MinValue;
string Status(byte[] b) => b.Length == 0 ? "" : b[0] switch
{
    0x01 => "reset", 0x02 => "stopped/paused by user", 0x04 => "started by user",
    0x07 => $"target resistance -> {b[1] / 10.0}",
    0x08 => $"target power -> {BitConverter.ToInt16(b, 1)} W",
    0x12 => $"simulation -> wind {BitConverter.ToInt16(b, 1) / 1000.0} m/s grade {BitConverter.ToInt16(b, 3) / 100.0} % crr {b[5] / 10000.0} cw {b[6] / 100.0}",
    0x14 => $"spin down status {b[1]}",
    0xFF => "CONTROL PERMISSION LOST",
    _ => Hex(b)
};
string[] ops = ["RequestControl", "Reset", "SetSpeed", "SetIncline", "SetResistance", "SetPower", "SetHR", "Start", "Stop", "SetEnergy", "SetSteps", "SetStrides", "SetDistance", "SetTime", "Set2Zones", "Set3Zones", "Set5Zones", "SetSimulation", "SetWheel", "SpinDown", "SetCadence"];
string[] results = ["?", "success", "op not supported", "invalid parameter", "operation failed", "CONTROL NOT PERMITTED"];
string Bike(byte[] b)
{
    int flags = BitConverter.ToUInt16(b, 0), p = 2; var parts = new List<string>();
    if ((flags & 0x01) == 0) { parts.Add($"speed {BitConverter.ToUInt16(b, p) / 100.0} km/h"); p += 2; }
    if ((flags & 0x02) != 0) p += 2;
    if ((flags & 0x04) != 0) { parts.Add($"cadence {BitConverter.ToUInt16(b, p) / 2.0}"); p += 2; }
    if ((flags & 0x08) != 0) p += 2;
    if ((flags & 0x10) != 0) p += 3;
    if ((flags & 0x20) != 0) { parts.Add($"resistance {BitConverter.ToInt16(b, p)}"); p += 2; }
    if ((flags & 0x40) != 0) { parts.Add($"power {BitConverter.ToInt16(b, p)} W"); p += 2; }
    return string.Join(", ", parts);
}

async Task Sub(ushort id, string label, Func<byte[], string> decode, bool throttle = false)
{
    var c = Get(id); if (c is null) { Log($"{label}: absent"); return; }
    c.ValueChanged += (_, e) =>
    {
        var b = e.CharacteristicValue.ToArray();
        if (throttle) { if ((DateTime.Now - lastData).TotalSeconds < 2) return; lastData = DateTime.Now; }
        Log($"{label}: {decode(b)}");
    };
    var kind = c.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Indicate)
        ? GattClientCharacteristicConfigurationDescriptorValue.Indicate
        : GattClientCharacteristicConfigurationDescriptorValue.Notify;
    Log($"subscribe {label}: {await c.WriteClientCharacteristicConfigurationDescriptorAsync(kind)}");
}
await Sub(0x2AD2, "bike", Bike, throttle: true);
await Sub(0x2ADA, "status", Status);
await Sub(0x2AD9, "control", b => b.Length >= 3 && b[0] == 0x80 ? $"{(b[1] < ops.Length ? ops[b[1]] : b[1].ToString("x2"))}: {(b[2] < results.Length ? results[b[2]] : b[2].ToString())}" : Hex(b));
await Sub(0x2AD3, "training", Hex);

if (mode == "watch") { Log($"watching {seconds} s"); await Task.Delay(seconds * 1000); return 0; }

var cp = Get(0x2AD9)!;
async Task Send(string label, params byte[] b)
{
    var r = await cp.WriteValueWithResultAsync(b.AsBuffer(), GattWriteOption.WriteWithResponse);
    Log($"send {label} [{Hex(b)}]: {r.Status}{(r.ProtocolError is { } pe ? $" protocol error {pe}" : "")}");
    await Task.Delay(800);
}
byte[] Power(short w) => [0x05, (byte)(w & 0xFF), (byte)(w >> 8)];
await Send("request control", 0x00);
await Send("start", 0x07);
await Send("target 100 W", Power(100)); await Task.Delay(20000);
await Send("target 250 W", Power(250)); await Task.Delay(20000);
await Send("simulation flat", 0x11, 0, 0, 0, 0, 40, 51); await Task.Delay(3000);
await Send("reset (release)", 0x01);
return 0;
