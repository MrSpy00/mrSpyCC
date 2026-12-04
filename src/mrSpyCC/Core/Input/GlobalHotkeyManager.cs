using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace mrSpyCC.Core.Input;

/// <summary>
/// RegisterHotKey tabanlı sistem geneli kısayol yöneticisi.
/// Her eylem için bir HotkeyId ayrılır; kısayol yeniden atanırken önce kayıt silinir.
/// </summary>
public sealed class GlobalHotkeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint MOD_WIN = 0x0008;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly Dictionary<string, int> _actionIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _idActions = new();
    private readonly Dictionary<string, string> _registeredKeys = new(StringComparer.OrdinalIgnoreCase);

    private HwndSource? _source;
    private IntPtr _hwnd;
    private int _nextId = 0x4D00; // aegisSoft özel aralığı
    private bool _isDisposed;

    /// <summary>Kısayol tetiklendiğinde eylem kimliği ile çağrılır.</summary>
    public event Action<string>? ActionTriggered;

    public bool IsInitialized => _hwnd != IntPtr.Zero;

    public void Initialize(IntPtr hwnd)
    {
        if (_isDisposed || hwnd == IntPtr.Zero) return;

        if (_source != null) _source.RemoveHook(WndProc);
        _hwnd = hwnd;
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);
    }

    /// <summary>Tüm kısayolları temizler.</summary>
    public void UnregisterAll()
    {
        if (_hwnd != IntPtr.Zero)
        {
            foreach (var id in _idActions.Keys)
            {
                UnregisterHotKey(_hwnd, id);
            }
        }
        _idActions.Clear();
        _actionIds.Clear();
        _registeredKeys.Clear();
    }

    /// <summary>
    /// Kayıtlı kısayol haritasını uygular. Başarısız olan eylemlerin listesini döner.
    /// </summary>
    public List<string> Apply(IReadOnlyDictionary<string, string> bindings)
    {
        UnregisterAll();
        var failed = new List<string>();
        if (_hwnd == IntPtr.Zero) return failed;

        foreach (var kv in bindings)
        {
            if (!TryRegister(kv.Key, kv.Value))
            {
                failed.Add(kv.Key);
            }
        }

        return failed;
    }

    /// <summary>Tek bir eylemin kısayolunu (yeniden) kaydeder.</summary>
    public bool TryRegister(string actionId, string? gesture)
    {
        if (_hwnd == IntPtr.Zero) return false;

        if (_actionIds.TryGetValue(actionId, out int existing))
        {
            UnregisterHotKey(_hwnd, existing);
            _idActions.Remove(existing);
            _actionIds.Remove(actionId);
            _registeredKeys.Remove(actionId);
        }

        if (!HotkeyParser.TryParse(gesture, out ModifierKeys modifiers, out Key key))
            return false;

        if (!_actionIds.TryGetValue(actionId, out int id))
        {
            id = _nextId++;
            _actionIds[actionId] = id;
        }

        uint nativeModifiers = ToNative(modifiers) | MOD_NOREPEAT;
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);

        if (!RegisterHotKey(_hwnd, id, nativeModifiers, vk))
        {
            return false;
        }

        _idActions[id] = actionId;
        _registeredKeys[actionId] = gesture ?? string.Empty;
        return true;
    }

    public bool IsRegistered(string actionId) => _registeredKeys.ContainsKey(actionId);

    private static uint ToNative(ModifierKeys modifiers)
    {
        uint value = 0;
        if ((modifiers & ModifierKeys.Alt) != 0) value |= MOD_ALT;
        if ((modifiers & ModifierKeys.Control) != 0) value |= MOD_CONTROL;
        if ((modifiers & ModifierKeys.Shift) != 0) value |= MOD_SHIFT;
        if ((modifiers & ModifierKeys.Windows) != 0) value |= MOD_WIN;
        return value;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _idActions.TryGetValue(wParam.ToInt32(), out string? actionId))
        {
            handled = true;
            try { ActionTriggered?.Invoke(actionId); } catch { }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        UnregisterAll();
        _source?.RemoveHook(WndProc);
        _source = null;
        _hwnd = IntPtr.Zero;
    }
}
