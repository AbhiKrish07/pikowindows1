using System.Runtime.InteropServices;
using Piko.Core;

namespace Piko.App;

/// How loud the PC is playing right now, from Windows' own level meter. Nothing is recorded.
sealed class Ears
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Enumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int state, out nint list);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object made);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMeter
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    readonly BeatMeter meter = new();
    IMeter? source;
    Beat last;
    DateTime heard, read, tried;

    /// The live reading, or `fallback` when nothing can be heard.
    public Beat Beat(Beat fallback)
    {
        var now = DateTime.UtcNow;
        if ((now - read).TotalMilliseconds >= 40)
        {
            read = now;
            var loud = Loudness(now);
            last = meter.Hear(loud);
            if (loud > 0.0005) heard = now;
        }
        return (now - heard).TotalSeconds < 1 ? last : fallback;
    }

    float Loudness(DateTime now)
    {
        try
        {
            if (source is null)
            {
                if ((now - tried).TotalSeconds < 3) return 0;
                tried = now;
                var devices = (IDevices)new Enumerator();
                if (devices.GetDefaultAudioEndpoint(0, 1, out var device) != 0) return 0;
                var iid = typeof(IMeter).GUID;
                if (device.Activate(ref iid, 23, 0, out var made) != 0) return 0;
                source = (IMeter)made;
            }
            if (source.GetPeakValue(out var peak) == 0) return peak;
            source = null; // the output device changed
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { source = null; }
        return 0;
    }
}
