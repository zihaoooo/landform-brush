using System.Runtime.InteropServices;

namespace LandformBrush.RhinoPlugin;

/// <summary>
/// Single keys while brushing. Rhino sends every key to its command line, so on Windows a hook on Rhino's own thread
/// takes the few keys the brush uses before the command line sees them. On a Mac the bar and the command options do
/// the same work.
/// </summary>
sealed class BrushKeys : IDisposable
{
    delegate nint HookProc(int code, nint key, nint state);
    readonly HookProc? _proc;               // kept alive for as long as Windows may call it
    readonly nint _hook;

    int _held;                              // the Enter that set a number, until it is let go, so that it does not end the command too
    bool _escaped;
    /// <summary>Whether the user pressed Esc to end the command. Otherwise a command that is cancelled made way for another one.</summary>
    public bool Left { get; private set; }
    int _typed;                             // characters now on the command line: once an option is being typed, as in Size=42, every key belongs to it

    /// <summary>How every prompt of the brush begins. At others, such as the one for an exact size, digits are typed as usual.</summary>
    public const string Prompt = "Landform:";
    /// <summary>The prompt is new and its line is empty.</summary>
    public void Fresh() => _typed = 0;
    static bool AtOurPrompt => Rhino.RhinoApp.CommandPrompt.StartsWith(Prompt);

    public BrushKeys(Action<int> stepSize, Action<int> stepStrength, Action<int> stepFeather, Func<bool> delete, Func<bool> escape, Action<int> pick, Action undo, Action redo, Func<int, bool, bool> field)
    {
        if (!OperatingSystem.IsWindows()) return;
        _proc = (code, key, state) =>
        {
            if (code != 0) return CallNextHookEx(0, code, key, state);
            bool ctrl = GetKeyState(0x11) < 0, shift = GetKeyState(0x10) < 0, alt = GetKeyState(0x12) < 0, down = (state >> 31 & 1) == 0;
            if ((int)key == _held) { if (!down) _held = 0; return 1; }
            if (down && !ctrl && !alt && (int)key is not (0x1B or >= 0x10 and <= 0x14 or 0x5B or 0x5C) && AtOurPrompt && field((int)key, shift))
            {
                if ((int)key is 0x0D or 0x20) _held = (int)key;
                return 1;
            }
            Action? act = (int)key switch
            {
                not 0x1B when _typed > 0 && !ctrl => null,
                0xDB when shift && !ctrl && !alt => () => stepFeather(-1),
                0xDD when shift && !ctrl && !alt => () => stepFeather(1),
                0xDB when !ctrl && !alt => () => stepSize(-1),      // [
                0xDD when !ctrl && !alt => () => stepSize(1),       // ]
                0xBD when !ctrl && !alt => () => stepStrength(-1),  // -
                0xBB when !ctrl && !alt => () => stepStrength(1),   // =
                >= '1' and <= '5' when !ctrl && !alt && !shift && AtOurPrompt => () => pick((int)key - '1'),
                'Z' when ctrl && !alt => shift ? redo : undo,
                'Y' when ctrl && !alt => redo,
                _ => null,
            };
            if ((int)key == 0x2E && _typed == 0 && !ctrl && !alt && !shift) { bool used = !down || delete(); if (used) return 1; }      // Delete
            if ((int)key == 0x1B) { if (down ? escape() : _escaped) { _escaped = down; return 1; } if (down) Left = true; }        // Esc, which ends the command when there is nothing to let go
            if (down && act == null && !ctrl && !alt)
                _typed = (int)key switch { 0x0D or 0x20 or 0x1B => 0, 0x08 => Math.Max(0, _typed - 1), >= '0' and <= 'Z' or >= 0x60 and <= 0x6F or >= 0xBA and <= 0xDF => _typed + 1, _ => _typed };
            if (act == null) return CallNextHookEx(0, code, key, state);
            if (down) try { act(); } catch (Exception x) { Rhino.RhinoApp.WriteLine(x.Message); }
            return 1;
        };
        _hook = SetWindowsHookExW(2, _proc, 0, GetCurrentThreadId());
    }

    public void Dispose() { if (_hook != 0) UnhookWindowsHookEx(_hook); }

    [DllImport("user32.dll")] static extern nint SetWindowsHookExW(int type, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint key, nint state);
    [DllImport("user32.dll")] static extern short GetKeyState(int key);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
}
