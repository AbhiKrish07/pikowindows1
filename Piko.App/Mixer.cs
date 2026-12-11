using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Piko.App;

/// The volume of the speakers and of each app that is making sound, through Windows' own mixer.
static class Mixer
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

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IOutput
    {
        // Placeholders keep the two used methods in their places.
        [PreserveSig] int A(); [PreserveSig] int B(); [PreserveSig] int C(); [PreserveSig] int D();
        [PreserveSig] int SetLevel(float level, nint context);
        [PreserveSig] int F();
        [PreserveSig] int GetLevel(out float level);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessions
    {
        [PreserveSig] int A(); [PreserveSig] int B();
        [PreserveSig] int GetSessionEnumerator(out ISessionList list);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessionList
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISession
    {
        [PreserveSig] int A(); [PreserveSig] int B(); [PreserveSig] int C(); [PreserveSig] int D(); [PreserveSig] int E(); [PreserveSig] int F();
        [PreserveSig] int G(); [PreserveSig] int H(); [PreserveSig] int I(); [PreserveSig] int J(); [PreserveSig] int K();
        [PreserveSig] int GetProcessId(out uint id);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ILevel
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMeter
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    static IMeter? microphone;

    /// How loud the microphone is right now, 0 to 1. It only moves while something is recording.
    public static float Heard()
    {
        try
        {
            microphone ??= Activate(typeof(IMeter).GUID, flow: 1) as IMeter;
            return microphone is not null && microphone.GetPeakValue(out var peak) == 0 ? peak : 0;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { microphone = null; return 0; }
    }

    static object? Activate(Guid iid, int flow = 0)
    {
        var devices = (IDevices)new Enumerator();
        if (devices.GetDefaultAudioEndpoint(flow, 1, out var device) != 0) return null;
        return device.Activate(ref iid, 23, 0, out var made) == 0 ? made : null;
    }

    /// Speakers first, then up to four apps.
    public static List<(string Name, float Level, Action<float> Set)> Read()
    {
        var found = new List<(string, float, Action<float>)>();
        try
        {
            if (Activate(typeof(IOutput).GUID) is IOutput output && output.GetLevel(out var level) == 0)
                found.Add(("Speakers", level, v => output.SetLevel(v, 0)));
            if (Activate(typeof(ISessions).GUID) is not ISessions sessions || sessions.GetSessionEnumerator(out var list) != 0 || list.GetCount(out var count) != 0) return found;
            for (var i = 0; i < count && found.Count < 5; i++)
            {
                if (list.GetSession(i, out var made) != 0 || made is not ISession session || made is not ILevel volume) continue;
                if (session.GetProcessId(out var id) < 0 || id == 0 || id == Environment.ProcessId || volume.GetMasterVolume(out var own) != 0) continue;
                string name;
                try { name = Process.GetProcessById((int)id).ProcessName; }
                catch (ArgumentException) { continue; }
                found.Add((name, own, v => { var none = Guid.Empty; volume.SetMasterVolume(v, ref none); }));
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { Debug.WriteLine(e); }
        return found;
    }
}
