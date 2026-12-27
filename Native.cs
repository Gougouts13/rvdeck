using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace RVDeck;

/// <summary>Appels Windows : clavier simulé, fenêtre active, icônes des programmes.</summary>
public static class Native
{
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct INPUT
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Vk;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }

    const uint Extended = 1, KeyUp = 2, Unicode = 4;

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    static IntPtr lastExternal;

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    delegate bool EnumProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);

    /// <summary>Barre de titre sombre pour les fenêtres secondaires.</summary>
    public static void DarkTitle(Window window) => window.SourceInitialized += (_, _) =>
    {
        int on = 1;
        DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20, ref on, sizeof(int));
    };

    static string ClassOf(IntPtr window)
    {
        var name = new StringBuilder(128);
        GetClassName(window, name, 128);
        return name.ToString();
    }

    static bool IsDesktop(IntPtr window) =>
        ClassOf(window) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    /// <summary>Fenêtres d'applications ouvertes, avec le nom de leur programme.</summary>
    public static List<(IntPtr Window, uint Pid, string Name)> AppWindows()
    {
        var names = new Dictionary<uint, string>();
        foreach (var process in System.Diagnostics.Process.GetProcesses())
            using (process) names[(uint)process.Id] = process.ProcessName;
        var result = new List<(IntPtr, uint, string)>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero || GetWindowTextLength(window) == 0
                || IsDesktop(window) || IsOurs(window)) return true;
            var owner = window;
            // Les applis du Store sont hébergées dans une fenêtre commune : on cherche la vraie à l'intérieur.
            if (ClassOf(window) == "ApplicationFrameWindow")
            {
                owner = FindWindowEx(window, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                if (owner == IntPtr.Zero) return true;
            }
            GetWindowThreadProcessId(owner, out var pid);
            if (names.TryGetValue(pid, out var name)) result.Add((window, pid, name));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>Fenêtres d'applications visibles, sans chercher leur programme.</summary>
    public static List<IntPtr> TopWindows()
    {
        var result = new List<IntPtr>();
        EnumWindows((window, _) =>
        {
            if (IsWindowVisible(window) && GetWindow(window, 4) == IntPtr.Zero && !IsDesktop(window) && !IsOurs(window)) result.Add(window);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>Application au premier plan, ou zéro si c'est RV Deck ou le bureau.</summary>
    public static IntPtr ForegroundApp()
    {
        var window = GetForegroundWindow();
        return window == IntPtr.Zero || IsOurs(window) || IsDesktop(window) ? IntPtr.Zero : window;
    }

    /// <summary>Vrai si la fenêtre a un bouton Agrandir : les messages et écrans de démarrage n'en ont pas.</summary>
    public static bool CanMaximize(IntPtr window) => ((long)GetWindowLongPtr(window, -16) & 0x00010000) != 0;

    public static bool IsBrowser(IntPtr window) => ClassOf(window) is "MozillaWindowClass" || ClassOf(window).StartsWith("Chrome_WidgetWin");

    public static void CloseWindow(IntPtr window) => PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);

    /// <summary>Ferme la dernière application utilisée, comme un clic sur sa croix.</summary>
    public static void CloseActiveWindow()
    {
        TrackForeground();
        if (lastExternal == IntPtr.Zero || !IsWindowVisible(lastExternal) || IsDesktop(lastExternal))
            throw new InvalidOperationException("Aucune application active à fermer.");
        CloseWindow(lastExternal);
    }

    /// <summary>Un clic sur le deck ne doit pas voler le focus à l'application en cours.</summary>
    public static void MakeNonActivating(Window window)
    {
        const int exStyle = -20;
        const long noActivate = 0x08000000, appWindow = 0x00040000;
        var handle = new WindowInteropHelper(window).Handle;
        SetWindowLongPtr(handle, exStyle, (IntPtr)((long)GetWindowLongPtr(handle, exStyle) | noActivate | appWindow));
        HwndSource.FromHwnd(handle)!.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool handled) =>
        {
            if (message != 0x0021) return IntPtr.Zero; // WM_MOUSEACTIVATE
            handled = true;
            return (IntPtr)3; // MA_NOACTIVATE
        });
    }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);

    /// <summary>Faux quand une fenêtre de RV Deck attend une réponse sur le PC.</summary>
    public static bool IsAvailable(Window window) => IsWindowEnabled(new WindowInteropHelper(window).Handle);

    /// <summary>
    /// Appui venu de la tablette : Windows ne laisse passer devant que les programmes qui viennent de recevoir une touche ou un clic.
    /// On s'envoie donc une touche qui n'existe sur aucun clavier, réservée le temps de la recevoir.
    /// </summary>
    public static async Task EarnForegroundAsync(Window window)
    {
        const int id = 0x5256;
        const uint noRepeat = 0x4000, unusedKey = 0xE8;
        var handle = new WindowInteropHelper(window).Handle;
        if (HwndSource.FromHwnd(handle) is not { } source || !RegisterHotKey(handle, id, noRepeat, unusedKey)) return;
        var received = new TaskCompletionSource();
        IntPtr Hook(IntPtr _, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            if (message == 0x0312 && w == id) { handled = true; received.TrySetResult(); }
            return IntPtr.Zero;
        }
        source.AddHook(Hook);
        try
        {
            TapKey((int)unusedKey);
            await Task.WhenAny(received.Task, Task.Delay(120));
        }
        catch (InvalidOperationException) { } // une fenêtre protégée est devant : l'action se fera quand même
        finally
        {
            source.RemoveHook(Hook);
            UnregisterHotKey(handle, id);
        }
    }

    static bool IsOurs(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var pid);
        return pid == Environment.ProcessId;
    }

    public static void TrackForeground()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || IsOurs(window)) return;
        var name = new StringBuilder(64);
        GetClassName(window, name, 64);
        if (name.ToString() is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) lastExternal = window;
    }

    /// <summary>Rend la main à la dernière application utilisée avant d'envoyer des touches.</summary>
    static async Task FocusTargetAsync()
    {
        if (!IsOurs(GetForegroundWindow())) return;
        if (lastExternal == IntPtr.Zero || !SetForegroundWindow(lastExternal))
            throw new InvalidOperationException("Clique d'abord dans l'application qui doit recevoir les touches.");
        await Task.Delay(120);
    }

    static bool IsExtended(int vk) =>
        vk is >= 0x21 and <= 0x28 or 0x2C or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0x6F or 0x90 or >= 0xA6 and <= 0xB7;

    static INPUT KeyInput(int vk, bool up) => new()
    {
        Type = 1,
        Vk = (ushort)vk,
        Scan = (ushort)MapVirtualKey((uint)vk, 0),
        Flags = (IsExtended(vk) ? Extended : 0) | (up ? KeyUp : 0)
    };

    static void Send(IEnumerable<INPUT> inputs)
    {
        var array = inputs.ToArray();
        if (array.Length > 0 && SendInput((uint)array.Length, array, Marshal.SizeOf<INPUT>()) != array.Length)
            throw new InvalidOperationException("Windows a bloqué l'envoi des touches.");
    }

    public static void TapKey(int vk) => Send(new[] { KeyInput(vk, false), KeyInput(vk, true) });

    public static async Task SendHotkeyAsync(DeckAction b)
    {
        await FocusTargetAsync();
        var keys = new List<int>();
        if (b.Ctrl) keys.Add(0x11);
        if (b.Alt) keys.Add(0x12);
        if (b.Shift) keys.Add(0x10);
        if (b.Win) keys.Add(0x5B);
        if (b.Key != 0) keys.Add(b.Key);
        Send(keys.Select(k => KeyInput(k, false)));
        await Task.Delay(30);
        Send(Enumerable.Reverse(keys).Select(k => KeyInput(k, true)));
    }

    public static async Task TypeTextAsync(string text)
    {
        await FocusTargetAsync();
        foreach (var c in text.Replace("\r\n", "\n"))
        {
            if (c == '\n') TapKey(0x0D);
            else if (c == '\t') TapKey(0x09);
            else Send(new[]
            {
                new INPUT { Type = 1, Scan = c, Flags = Unicode },
                new INPUT { Type = 1, Scan = c, Flags = Unicode | KeyUp }
            });
            await Task.Delay(1);
        }
    }

    // ---- Plein écran ----

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    /// <summary>Étend la fenêtre sur tout l'écran où elle se trouve, barre des tâches comprise.</summary>
    public static bool CoverScreen(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(handle, 2), ref info)) return false;
        var area = info.Monitor;
        return SetWindowPos(handle, IntPtr.Zero, area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top, 0x0020);
    }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out RECT rect);

    /// <summary>Remonte une fenêtre qui s'ouvrirait en partie hors de l'écran ou sous la barre des tâches.</summary>
    public static void KeepOnScreen(Window window) => window.Loaded += (_, _) =>
    {
        var handle = new WindowInteropHelper(window).Handle;
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(handle, 2), ref info) || !GetWindowRect(handle, out var r)) return;
        var x = Math.Max(info.Work.Left, Math.Min(r.Left, info.Work.Right - (r.Right - r.Left)));
        var y = Math.Max(info.Work.Top, Math.Min(r.Top, info.Work.Bottom - (r.Bottom - r.Top)));
        if (x != r.Left || y != r.Top) SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
    };

    // ---- Souris ----

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    public static (int X, int Y) CursorPosition() => GetCursorPos(out var point) ? (point.X, point.Y) : (0, 0);

    public static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public static async Task MouseAsync(DeckAction a)
    {
        var before = CursorPosition();
        if (!SetCursorPos(a.X, a.Y)) throw new InvalidOperationException("Windows a refusé de déplacer la souris.");
        await Task.Delay(40);
        var (down, up) = a.Target == "right" ? (0x08u, 0x10u) : (0x02u, 0x04u);
        for (int i = 0; i < (a.Target switch { "move" => 0, "double" => 2, _ => 1 }); i++)
        {
            mouse_event(down, 0, 0, 0, IntPtr.Zero);
            await Task.Delay(30);
            mouse_event(up, 0, 0, 0, IntPtr.Zero);
            await Task.Delay(40);
        }
        if (a.Return) SetCursorPos(before.X, before.Y);
    }

    static readonly Dictionary<int, string> KeyNames = new()
    {
        [0x08] = "Retour arrière", [0x09] = "Tab", [0x0D] = "Entrée", [0x13] = "Pause", [0x14] = "Verr. maj",
        [0x1B] = "Échap", [0x20] = "Espace", [0x21] = "Page préc.", [0x22] = "Page suiv.", [0x23] = "Fin",
        [0x24] = "Début", [0x25] = "Gauche", [0x26] = "Haut", [0x27] = "Droite", [0x28] = "Bas",
        [0x2C] = "Impr. écran", [0x2D] = "Inser", [0x2E] = "Suppr", [0x5D] = "Menu", [0x90] = "Verr. num",
        [0x6A] = "Num *", [0x6B] = "Num +", [0x6D] = "Num -", [0x6E] = "Num .", [0x6F] = "Num /"
    };

    public static string KeyName(int vk)
    {
        if (KeyNames.TryGetValue(vk, out var name)) return name;
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x6F);
        if (vk is >= 0x60 and <= 0x69) return "Num " + (vk - 0x60);
        var c = (char)(MapVirtualKey((uint)vk, 2) & 0x7FFF);
        return c > ' ' ? char.ToUpperInvariant(c).ToString() : "Touche " + vk;
    }

    // ---- Icône haute définition d'un programme, raccourci ou dossier ----

    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);

    public static BitmapSource? FileIcon(string path)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, iid, out var item) != 0 || item == null) return null;
        try
        {
            if (item.GetImage(new SIZE { W = 128, H = 128 }, 4 /* icône seule */, out var bitmap) != 0) return null;
            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally { DeleteObject(bitmap); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }
}
