using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Echobox;

/// <summary>
/// Raccourcis clavier globaux, actifs même quand l'application est réduite ou en arrière-plan.
///
/// Depuis la v0.7.1, ils passent par un hook clavier bas niveau (WH_KEYBOARD_LL) au lieu de
/// RegisterHotKey. Raison : sous Windows, AltGr est envoyé comme « Ctrl gauche + Alt droit ».
/// RegisterHotKey ne fait pas la différence, si bien qu'un raccourci Ctrl+Alt+3 se déclenchait
/// (et avalait la touche) quand on tapait AltGr+3 pour écrire « # » sur un clavier AZERTY.
/// Le hook voit les touches gauche/droite et repère le faux Ctrl gauche généré par AltGr :
/// tant qu'AltGr est enfoncée, aucun raccourci ne se déclenche et le caractère s'écrit normalement.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    // ---------- Win32 ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd; public uint message; public IntPtr wParam, lParam;
        public uint time; public int x, y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo;
    }

    // Taille de l'union INPUT = celle de MOUSEINPUT (la plus grande) : on la complète.
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type; public KEYBDINPUT ki; public uint pad1, pad2;
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private const uint WM_QUIT = 0x0012;
    private const uint LLKHF_INJECTED = 0x10;
    private const int VK_SHIFT = 0x10, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private const int VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5;
    private const int VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_CONTROL = 0x11, VK_MENU = 0x12;
    /// <summary>Code de touche non attribué, envoyé pour éviter l'ouverture du menu Démarrer ou de la barre de menus.</summary>
    private const ushort VK_DUMMY = 0xE8;
    /// <summary>Code de scan du faux Ctrl gauche que Windows insère avant AltGr.</summary>
    private const uint SC_ALTGR_LCTRL = 0x21D;
    private const uint MOD_NOREPEAT = 0x4000;

    // ---------- État ----------

    private sealed record Binding(uint Vk, ModifierKeys Mods, Action Action);

    private readonly IntPtr _hwnd;
    private readonly Dispatcher _ui;
    private volatile Binding[] _bindings = Array.Empty<Binding>();
    private readonly List<Binding> _pending = new();

    // Utilisés uniquement par le fil du hook.
    private readonly HashSet<uint> _swallowed = new(); // touches dont on a avalé l'appui (répétitions et relâchement)
    private bool _altGrCtrl;      // le Ctrl gauche enfoncé est celui d'AltGr
    private uint _lastLCtrlTime;  // horodatage du dernier appui sur Ctrl gauche

    private readonly Thread _thread;
    private uint _threadId;
    private IntPtr _hook;
    private readonly LowLevelKeyboardProc _proc; // garde le délégué en vie
    private readonly ManualResetEventSlim _ready = new();

    public HotkeyManager(Window window)
    {
        _hwnd = new WindowInteropHelper(window).EnsureHandle();
        _ui = window.Dispatcher;
        _proc = HookProc;
        // Fil dédié : le hook doit répondre vite, même si l'interface est occupée,
        // sinon Windows le retire sans prévenir.
        _thread = new Thread(HookThread) { IsBackground = true, Name = "Echobox hotkeys" };
        _thread.Start();
        _ready.Wait(2000);
    }

    private void HookThread()
    {
        _threadId = GetCurrentThreadId();
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            Debug.WriteLine($"SetWindowsHookEx a échoué : {Marshal.GetLastWin32Error()}");
        _ready.Set();
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
    }

    /// <summary>Renvoie false si la combinaison est déjà prise par une autre application.</summary>
    public bool Register(HotkeyDef hotkey, Action action)
    {
        var vk = (uint)KeyInterop.VirtualKeyFromKey(hotkey.Key);
        if (vk == 0) return false;

        // Sonde : si une autre application a réservé la combinaison, on la lui laisse.
        // Les valeurs de ModifierKeys (Alt=1, Ctrl=2, Maj=4, Win=8) sont celles de MOD_*.
        const int probeId = 0xB0B;
        if (!RegisterHotKey(_hwnd, probeId, (uint)hotkey.Modifiers | MOD_NOREPEAT, vk)) return false;
        UnregisterHotKey(_hwnd, probeId);

        lock (_pending)
        {
            _pending.RemoveAll(b => b.Vk == vk && b.Mods == hotkey.Modifiers);
            _pending.Add(new Binding(vk, hotkey.Modifiers, action));
            _bindings = _pending.ToArray();
        }
        return true;
    }

    public void UnregisterAll()
    {
        lock (_pending)
        {
            _pending.Clear();
            _bindings = Array.Empty<Binding>();
        }
    }

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0) return CallNextHookEx(_hook, nCode, wParam, lParam);
        try
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = wParam.ToInt32();
            bool isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            bool isUp = msg is WM_KEYUP or WM_SYSKEYUP;
            uint vk = k.vkCode;

            // Repérage d'AltGr : Windows envoie un faux Ctrl gauche (code de scan 0x21D,
            // même horodatage) juste avant Alt droit.
            if (vk == VK_LCONTROL)
            {
                if (isDown)
                {
                    _lastLCtrlTime = k.time;
                    if ((k.scanCode & 0xFFF) == SC_ALTGR_LCTRL) _altGrCtrl = true;
                }
                else if (isUp) _altGrCtrl = false;
            }
            else if (vk == VK_RMENU && isDown && Down(VK_LCONTROL) && k.time == _lastLCtrlTime)
            {
                _altGrCtrl = true;
            }

            if (IsModifier(vk) || vk == VK_DUMMY) return CallNextHookEx(_hook, nCode, wParam, lParam);

            if (isUp && _swallowed.Remove(vk)) return (IntPtr)1;
            if (!isDown) return CallNextHookEx(_hook, nCode, wParam, lParam);
            if (_swallowed.Contains(vk)) return (IntPtr)1; // répétition automatique : rien à rejouer

            var bindings = _bindings;
            if (bindings.Length == 0) return CallNextHookEx(_hook, nCode, wParam, lParam);

            // AltGr enfoncée : c'est un caractère (#, @, {, €…), jamais un raccourci.
            if (_altGrCtrl && !Down(VK_LCONTROL)) _altGrCtrl = false; // relâchement manqué
            if (_altGrCtrl && Down(VK_RMENU)) return CallNextHookEx(_hook, nCode, wParam, lParam);

            var mods = CurrentModifiers();
            foreach (var b in bindings)
            {
                if (b.Vk != vk || b.Mods != mods) continue;
                _swallowed.Add(vk);
                // Sans ça, relâcher Alt ouvrirait la barre de menus et relâcher Win le menu Démarrer.
                if ((mods & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0) SendDummyKey();
                _ui.InvokeAsync(b.Action);
                return (IntPtr)1;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private ModifierKeys CurrentModifiers()
    {
        var m = ModifierKeys.None;
        // Ctrl gauche ne compte pas s'il vient d'AltGr.
        if ((Down(VK_LCONTROL) && !_altGrCtrl) || Down(VK_RCONTROL)) m |= ModifierKeys.Control;
        if (Down(VK_LMENU) || Down(VK_RMENU)) m |= ModifierKeys.Alt;
        if (Down(VK_SHIFT)) m |= ModifierKeys.Shift;
        if (Down(VK_LWIN) || Down(VK_RWIN)) m |= ModifierKeys.Windows;
        return m;
    }

    private static bool IsModifier(uint vk) => vk is VK_SHIFT or VK_CONTROL or VK_MENU
        or VK_LSHIFT or VK_RSHIFT or VK_LCONTROL or VK_RCONTROL or VK_LMENU or VK_RMENU
        or VK_LWIN or VK_RWIN;

    private static void SendDummyKey()
    {
        var inputs = new[]
        {
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_DUMMY } },
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_DUMMY, dwFlags = 2 /* KEYEVENTF_KEYUP */ } },
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public void Dispose()
    {
        UnregisterAll();
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(1000);
        _ready.Dispose();
    }
}
