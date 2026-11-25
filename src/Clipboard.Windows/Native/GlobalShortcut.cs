using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Clipboard.Core;

namespace Clipboard.Windows.Native;

internal sealed class GlobalShortcut : IDisposable
{
    private readonly HwndSource? source;
    private readonly Action<bool> onPressed;
    private readonly Action<int, Shortcut> register;
    private readonly Action<int> unregister;
    private readonly Func<Action, IDisposable> createWindowsV;
    private Dictionary<Shortcut, int> registrations = [];
    private Shortcut? main, pinned;
    private IDisposable? windowsV;

    internal GlobalShortcut(nint window, Action<bool> onPressed)
    {
        source = HwndSource.FromHwnd(window) ?? throw new InvalidOperationException("Popup handle is unavailable.");
        this.onPressed = onPressed;
        register = (id, shortcut) =>
        {
            if (!NativeMethods.RegisterHotKey(source.Handle, id, (uint)shortcut.Modifiers | 0x4000, shortcut.Key))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "That shortcut is unavailable. Choose another combination.");
        };
        unregister = id => NativeMethods.UnregisterHotKey(source.Handle, id);
        createWindowsV = action => new WindowsVShortcut(action);
        source.AddHook(HandleMessage);
    }

    // Isolated component checks supply a backend without touching global keyboard state.
    internal GlobalShortcut(Action<bool> onPressed, Action<int, Shortcut> register,
        Action<int> unregister, Func<Action, IDisposable> createWindowsV)
    {
        this.onPressed = onPressed; this.register = register;
        this.unregister = unregister; this.createWindowsV = createWindowsV;
    }

    internal void Apply(AppSettings settings, Action persist)
    {
        settings.Validate();
        Shortcut? nextMain = settings.UseWindowsV ? null : settings.Shortcut;
        Shortcut? nextPinned = settings.PinnedShortcutEnabled ? settings.PinnedShortcut : null;
        var next = new Dictionary<Shortcut, int>();
        var added = new List<int>();
        IDisposable? candidateHook = windowsV;
        try
        {
            foreach (var shortcut in new[] { nextMain, nextPinned }.OfType<Shortcut>())
            {
                if (!registrations.TryGetValue(shortcut, out int id))
                {
                    id = Enumerable.Range(1, 5).First(candidate => !registrations.ContainsValue(candidate) && !added.Contains(candidate));
                    register(id, shortcut); added.Add(id);
                }
                next.Add(shortcut, id);
            }
            if (settings.UseWindowsV && candidateHook is null)
            {
                candidateHook = createWindowsV(() =>
                {
                    void Activate() { if (ReferenceEquals(windowsV, candidateHook)) onPressed(false); }
                    if (source is null) Activate();
                    else
                    {
                        try { if (!source.Dispatcher.HasShutdownStarted) source.Dispatcher.BeginInvoke(Activate); }
                        catch (InvalidOperationException) { /* Dispatcher shutdown raced with this keypress. */ }
                    }
                });
            }
            persist();
        }
        catch
        {
            foreach (int id in added) unregister(id);
            if (!ReferenceEquals(candidateHook, windowsV)) candidateHook?.Dispose();
            throw;
        }

        var previous = registrations;
        registrations = next; main = nextMain; pinned = nextPinned;
        var previousHook = windowsV;
        windowsV = settings.UseWindowsV ? candidateHook : null;
        foreach (int id in previous.Values.Where(id => !next.ContainsValue(id))) unregister(id);
        if (!ReferenceEquals(previousHook, windowsV)) previousHook?.Dispose();
    }

    private nint HandleMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && Dispatch((int)wParam)) handled = true;
        return 0;
    }

    internal bool Dispatch(int id)
    {
        if (pinned is not null && registrations.GetValueOrDefault(pinned) == id) { onPressed(true); return true; }
        if (main is not null && registrations.GetValueOrDefault(main) == id) { onPressed(false); return true; }
        return false;
    }

    public void Dispose()
    {
        var hook = windowsV; windowsV = null; hook?.Dispose();
        foreach (int id in registrations.Values) unregister(id);
        registrations.Clear(); main = pinned = null;
        source?.RemoveHook(HandleMessage);
    }
}
