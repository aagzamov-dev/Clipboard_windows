using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clipboard.Core;
using Clipboard.Windows.Native;
using Board = System.Windows.Clipboard;

internal static class IsolatedClipboardChecks
{
    internal static void Run()
    {
        // Run only at process entry, before WPF creates desktop windows. The process
        // owns these handles until exit. No clipboard calls occur if isolation fails.
        nint station = CreateWindowStation($"ClipboardTest-{Guid.NewGuid():N}", 0, 0x02000000, 0);
        if (station == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create a private clipboard window station.");
        if (!SetProcessWindowStation(station)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not attach to the private clipboard window station.");
        if (GetProcessWindowStation() != station) throw new InvalidOperationException("Test clipboard is not isolated.");
        nint desktop = CreateDesktop("Default", 0, 0, 0, 0x1FF, 0);
        if (desktop == 0 || !SetThreadDesktop(desktop)) throw new Win32Exception();

        using var clipboard = new ClipboardService(() => new(), _ => { }, (_, error) => throw error);
        var text = ClipboardItem.FromText("Isolated clipboard fixture") with { Rtf = @"{\rtf1 Isolated clipboard fixture}" };
        uint generation = clipboard.Write(text, false).GetAwaiter().GetResult();
        Check(generation != 0 && generation == NativeMethods.GetClipboardSequenceNumber() &&
            Board.GetText() == text.Text && Board.ContainsText(TextDataFormat.Rtf), "Text and RTF survive native write verification");
        clipboard.Write(text, true).GetAwaiter().GetResult();
        Check(Board.GetText() == text.Text && !Board.ContainsText(TextDataFormat.Rtf), "Plain copy omits RTF");

        string path = Path.GetTempFileName();
        try
        {
            clipboard.Write(new() { Kind = ItemKind.Files, Files = [path] }, false).GetAwaiter().GetResult();
            Check(Board.GetFileDropList().Count == 1 && Board.GetFileDropList()[0] == path, "File references survive native write verification");
        }
        finally { File.Delete(path); }

        using var png = new MemoryStream();
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 0, 0, 255 }, 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(png);
        clipboard.Write(new() { Kind = ItemKind.Image, Image = png.ToArray(), Width = 1, Height = 1 }, false).GetAwaiter().GetResult();
        Check(Board.ContainsImage() && Board.GetDataObject()?.GetDataPresent("PNG", false) == true, "Images retain bitmap and PNG clipboard formats");

        byte[] marker = Guid.NewGuid().ToByteArray();
        SetMarker(marker);
        generation = ClipboardService.VerifyWrite(marker).GetAwaiter().GetResult();
        SetMarker(Guid.NewGuid().ToByteArray());
        ExpectVerificationFailure(marker, "marker mismatch");
        Check(generation != NativeMethods.GetClipboardSequenceNumber() && Board.GetText() == "replacement",
            "A replacement invalidates the sequence and is left intact");
        Board.SetText("other copy");
        ExpectVerificationFailure(marker, "marker unavailable");
        Check(Board.GetText() == "other copy", "A missing marker does not overwrite the newer clipboard contents");

        var paste = new PasteCoordinator(clipboard);
        string result = paste.Paste(text, true, () => throw new InvalidOperationException("No destination should keep the picker open.")).GetAwaiter().GetResult();
        Check(result.Contains("Item copied") && Board.GetText() == text.Text, "Paste without a destination leaves a verified copy for manual paste");
    }

    private static void SetMarker(byte[] marker)
    {
        var data = new DataObject();
        data.SetText("replacement");
        data.SetData("Clipboard.Windows.WriteToken", new MemoryStream(marker), false);
        Board.SetDataObject(data, copy: true);
    }

    private static void ExpectVerificationFailure(byte[] marker, string reason)
    {
        try { ClipboardService.VerifyWrite(marker).GetAwaiter().GetResult(); }
        catch (ClipboardWriteException error) when (error.Reason.Contains(reason) && error.Reason.Contains("owner PID=")) { return; }
        throw new InvalidOperationException($"Expected verification to report {reason}.");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine($"PASS: {description}");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowStation(string name, uint flags, uint access, nint security);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWindowStation(nint station);
    [DllImport("user32.dll")]
    private static extern nint GetProcessWindowStation();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktop(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadDesktop(nint desktop);
}
