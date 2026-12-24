using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;

namespace RVDeck;

/// <summary>Volume général de Windows.</summary>
public static class Audio
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(in Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float level, in Guid context);
        void SetMasterVolumeLevelScalar(float level, in Guid context);
        void GetMasterVolumeLevel(out float level);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float level, in Guid context);
        void SetChannelVolumeLevelScalar(uint channel, float level, in Guid context);
        void GetChannelVolumeLevel(uint channel, out float level);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, in Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <returns>Texte décrivant le nouveau réglage.</returns>
    public static string Apply(string command, int amount)
    {
        ((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(0, 1, out var device);
        device.Activate(typeof(IAudioEndpointVolume).GUID, 23, IntPtr.Zero, out var instance);
        var volume = (IAudioEndpointVolume)instance;
        if (command == "mute")
        {
            volume.GetMute(out var muted);
            volume.SetMute(!muted, Guid.Empty);
            return muted ? "Son remis" : "Son coupé";
        }
        volume.GetMasterVolumeLevelScalar(out var current);
        var level = Percent.Next(command, (int)Math.Round(current * 100), amount);
        volume.SetMasterVolumeLevelScalar(level / 100f, Guid.Empty);
        if (command == "up") volume.SetMute(false, Guid.Empty);
        return $"Volume : {level} %";
    }
}

static class Percent
{
    public static int Next(string command, int current, int amount) => Math.Clamp(command switch
    {
        "up" => current + amount,
        "down" => current - amount,
        _ => amount
    }, 0, 100);
}

/// <summary>Luminosité : écran de portable (WMI) et écrans externes (DDC/CI).</summary>
public static class ScreenLight
{
    delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc callback, IntPtr data);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr monitor, uint value);

    static readonly object Gate = new();

    public static Task<string> ApplyAsync(string command, int amount) => Task.Run(() =>
    {
        lock (Gate)
        {
            var levels = Laptop(command, amount).Concat(External(command, amount)).ToList();
            if (levels.Count == 0)
                throw new InvalidOperationException("cet écran ne permet pas de régler sa luminosité depuis Windows. " +
                    "Vérifie que l'option DDC/CI est activée dans le menu de l'écran.");
            return $"Luminosité : {levels[0]} %";
        }
    });

    // Appels directs : le mot-clé « dynamic » de .NET ne sait lire ces objets WMI qu'une seule fois.
    static object? Call(object target, string name, params object[] args) =>
        target.GetType().InvokeMember(name, BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, target, args);

    static List<int> Laptop(string command, int amount)
    {
        var levels = new List<int>();
        try
        {
            var locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)!;
            var service = Call(locator, "ConnectServer", ".", "root\\wmi")!;
            int current = -1;
            foreach (var item in (IEnumerable)Call(service, "ExecQuery", "SELECT * FROM WmiMonitorBrightness WHERE Active=TRUE")!)
                current = Convert.ToInt32(Call(item, "CurrentBrightness"));
            if (current < 0) return levels;
            var level = Percent.Next(command, current, amount);
            foreach (var item in (IEnumerable)Call(service, "ExecQuery", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE")!)
            {
                Call(item, "WmiSetBrightness", 1, level);
                levels.Add(level);
            }
        }
        catch (Exception e) when ((e.InnerException ?? e).HResult == unchecked((int)0x8004100C))
        {
            // « Non pris en charge » : pas d'écran intégré, normal sur un PC fixe.
        }
        catch (TargetInvocationException e) { throw new InvalidOperationException("réglage de l'écran refusé : " + e.InnerException?.Message); }
        return levels;
    }
    // Beaucoup d'écrans ignorent une commande reçue trop vite après la précédente.
    static bool Retry(Func<bool> command)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (command()) return true;
            Thread.Sleep(50);
        }
        return false;
    }

    static List<int> External(string command, int amount)
    {
        var screens = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) => { screens.Add(monitor); return true; }, IntPtr.Zero);
        var levels = new List<int>();
        foreach (var screen in screens)
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(screen, out var count) || count == 0) continue;
            var monitors = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(screen, count, monitors)) continue;
            foreach (var monitor in monitors)
            {
                uint min = 0, current = 0, max = 0;
                if (!Retry(() => GetMonitorBrightness(monitor.Handle, out min, out current, out max)) || max <= min) continue;
                var level = Percent.Next(command, (int)Math.Round((current - min) * 100.0 / (max - min)), amount);
                if (Retry(() => SetMonitorBrightness(monitor.Handle, min + (uint)Math.Round(level * (max - min) / 100.0)))) levels.Add(level);
            }
            DestroyPhysicalMonitors(count, monitors);
        }
        return levels;
    }
}
