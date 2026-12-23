using TrainerBridge.Core;

namespace TrainerBridge.Mac.Ble;

/// <summary>
/// Runs BLE device events (<c>Pressed</c>, <c>Released</c>, <c>ReadyChanged</c>) off the serial CoreBluetooth queue
/// onto the thread pool while preserving strict FIFO order per device.
/// </summary>
sealed class SerialEventDispatcher
{
    readonly object _gate = new();
    readonly Queue<Action> _queue = new();
    bool _draining;

    public void Post(Action action)
    {
        bool start = false;
        lock (_gate)
        {
            _queue.Enqueue(action);
            if (!_draining)
            {
                _draining = true;
                start = true;
            }
        }
        if (start) ThreadPool.UnsafeQueueUserWorkItem(_ => Drain(), null);
    }

    void Drain()
    {
        while (true)
        {
            Action next;
            lock (_gate)
            {
                if (_queue.Count == 0)
                {
                    _draining = false;
                    return;
                }
                next = _queue.Dequeue();
            }
            try { next(); }
            catch (Exception ex) { Log.Warn($"ble-event: {ex.Message}"); }
        }
    }
}
