using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Clipboard.Windows.Native;

// Installed only for the explicit Windows+V option. Its own message loop keeps
// the hook independent of UI work; activation is posted and never waits.
internal sealed class WindowsVShortcut : IDisposable
{
    private readonly Thread thread;
    private readonly HookProc callback;
    private readonly Action onPressed;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private uint threadId;
    private nint hook;
    private bool held;

    internal WindowsVShortcut(Action onPressed)
    {
        this.onPressed = onPressed; callback = OnKeyboard;
        thread = new Thread(Run) { IsBackground = true, Name = "Clipboard Windows+V" };
        thread.Start();
        ready.Task.GetAwaiter().GetResult();
    }

    private void Run()
    {
        try
        {
            threadId = GetCurrentThreadId();
            PeekMessage(out _, 0, 0, 0, 0); // Create the queue before signaling readiness.
            hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
            if (hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows+V could not be enabled. Your current shortcuts were kept.");
            ready.SetResult();
            while (GetMessage(out _, 0, 0, 0) > 0) { }
        }
        catch (Exception error) { ready.TrySetException(error); }
        finally { if (hook != 0) UnhookWindowsHookEx(hook); hook = 0; }
    }

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code >= 0)
        {
            var key = Marshal.PtrToStructure<KeyboardEvent>(data);
            bool down = message == 0x100 || message == 0x104;
            bool up = message == 0x101 || message == 0x105;
            // Injected input remains available to Windows and other apps.
            if (key.Key == 0x56 && (key.Flags & 0x10) == 0)
            {
                if (up && held) { held = false; return 1; }
                if (down && held) return 1;
                if (down && Matches(IsDown(0x5B) || IsDown(0x5C), IsDown(0x11), IsDown(0x12), IsDown(0x10)))
                {
                    held = true;
                    // An unassigned key masks the Start menu on Win release without
                    // releasing physical modifiers or changing clipboard contents.
                    var mask = new[] { MaskKey(false), MaskKey(true) };
                    NativeMethods.SendInput(2, mask, Marshal.SizeOf<NativeMethods.Input>());
                    onPressed();
                    return 1;
                }
            }
        }
        return CallNextHookEx(hook, code, message, data);
    }

    internal static bool Matches(bool windows, bool control, bool alt, bool shift) => windows && !control && !alt && !shift;
    private static bool IsDown(int key) => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0;
    private static NativeMethods.Input MaskKey(bool up) => new()
    { Type = 1, Data = new() { Keyboard = new() { Key = 0xE8, Flags = up ? 2u : 0u } } };

    public void Dispose()
    {
        if (!thread.IsAlive) return;
        PostThreadMessage(threadId, 0x12, 0, 0);
        thread.Join();
    }

    private delegate nint HookProc(int code, nint message, nint data);
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardEvent { internal uint Key, Scan, Flags, Time; internal nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message { internal nint Window; internal uint Id; internal nuint WParam; internal nint LParam; internal uint Time; internal NativeMethods.Point Point; internal uint Private; }
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, HookProc callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, nint window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint message, nuint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
