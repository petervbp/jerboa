using NAudio.CoreAudioApi;

namespace Jerboa.Audio;

/// <summary>
/// One endpoint, watched from the outside. Windows keeps a running peak for every device
/// whether or not Jerboa has opened it, which is the whole point: it shows where sound is
/// moving right now — including on the device some other program is using.
///
/// A capture endpoint only reports a level while some program holds it open. A microphone
/// nobody is using reads zero, and that is not a fault: it means nothing is listening there.
/// </summary>
public sealed class DeviceMeter : IDisposable
{
    private readonly MMDevice _device;
    private readonly AudioMeterInformation? _meter;

    public string Id { get; }
    public string Name { get; }

    public DeviceMeter(MMDevice device)
    {
        _device = device;
        Id = device.ID;
        Name = device.FriendlyName;

        // Asked for once and kept: fetching it per frame walks COM on every tick.
        try { _meter = device.AudioMeterInformation; } catch { _meter = null; }
    }

    /// <summary>Current peak, 0 to 1. Zero also means "nothing is using this device".</summary>
    public float Peak
    {
        get
        {
            try { return _meter?.MasterPeakValue ?? 0f; }
            catch { return 0f; }   // a device pulled mid-reading is simply quiet
        }
    }

    public void Dispose()
    {
        try { _device.Dispose(); } catch { }
    }
}

/// <summary>
/// Every active endpoint of the machine, in the two directions, with its live level.
/// Built once and kept, because enumerating endpoints is far too expensive to repeat
/// at the rate the bars are drawn.
/// </summary>
public sealed class DeviceMeters : IDisposable
{
    public IReadOnlyList<DeviceMeter> Playback { get; }
    public IReadOnlyList<DeviceMeter> Microphones { get; }

    public DeviceMeters()
    {
        Playback = Collect(DataFlow.Render);
        Microphones = Collect(DataFlow.Capture);
    }

    private static List<DeviceMeter> Collect(DataFlow flow)
    {
        var meters = new List<DeviceMeter>();
        try
        {
            foreach (var device in new MMDeviceEnumerator().EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                try { meters.Add(new DeviceMeter(device)); }
                catch { /* skip an endpoint that will not answer */ }
            }
        }
        catch { /* an empty list still lets the window open */ }
        return meters;
    }

    /// <summary>The loudest playback endpoint other than <paramref name="exceptId"/>, if any is above
    /// <paramref name="threshold"/>. This is how "sound is playing, just not where you are listening"
    /// is told apart from "the machine is quiet", which is the ordinary state of a loopback.</summary>
    public DeviceMeter? LoudestPlaybackOtherThan(string? exceptId, float threshold = 0.004f)
    {
        DeviceMeter? best = null;
        float loudest = threshold;

        foreach (var meter in Playback)
        {
            if (meter.Id == exceptId) continue;
            float peak = meter.Peak;
            if (peak <= loudest) continue;
            loudest = peak;
            best = meter;
        }
        return best;
    }

    public void Dispose()
    {
        foreach (var meter in Playback) meter.Dispose();
        foreach (var meter in Microphones) meter.Dispose();
    }
}
