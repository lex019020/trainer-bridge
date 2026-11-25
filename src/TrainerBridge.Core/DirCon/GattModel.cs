namespace TrainerBridge.Core.DirCon;

/// <summary>Result of a write: DirCon response code, plus an optional indication to send back on the same characteristic.</summary>
public readonly record struct WriteResult(DirConRc Rc, byte[]? Indication = null);

/// <summary>A characteristic of the virtual device.</summary>
public sealed class VirtualCharacteristic
{
    public VirtualCharacteristic(Guid uuid, DirConProps props) { Uuid = uuid; Props = props; }

    public Guid Uuid { get; }
    public DirConProps Props { get; }
    /// <summary>Value for reads.</summary>
    public Func<byte[]>? OnRead { get; init; }
    /// <summary>Handler for writes.</summary>
    public Func<byte[], WriteResult>? OnWrite { get; init; }
    /// <summary>Value pushed once right after a client enables notifications (MyWhoosh wants 2AD2 then, not at connect).</summary>
    public Func<byte[]?>? OnSubscribed { get; init; }
    /// <summary>Do not log each notification (periodic data).</summary>
    public bool Quiet { get; init; }
    /// <summary>
    /// Notifications go to every client, subscribed or not: the Control Point. MyWhoosh never enables its indications
    /// but in ERG waits for the reply that grants control (qdomyos-zwift sends it to everyone too).
    /// </summary>
    public bool NotifyAlways { get; init; }

    public bool CanNotify => (Props & (DirConProps.Notify | DirConProps.Indicate)) != 0;
}

public sealed class VirtualService
{
    public VirtualService(Guid uuid, params VirtualCharacteristic[] characteristics) { Uuid = uuid; Characteristics = characteristics; }
    public Guid Uuid { get; }
    public IReadOnlyList<VirtualCharacteristic> Characteristics { get; }
}

public static class UuidNames
{
    public static string Of(Guid g) => Uuids.ToShort(g) is { } s ? s.ToString("X4") : g.ToString();
}
