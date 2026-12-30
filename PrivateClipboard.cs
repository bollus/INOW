using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Inow;

internal static class PrivateClipboard
{
    const uint UnicodeText = 13, MovableZeroed = 0x0042;
    const string Exclusion = "ExcludeClipboardContentFromMonitorProcessing";
    static int latest;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr memory);

    // All copy commands run on the UI dispatcher. An older retry must never
    // overwrite a newer copy from a different card or the notification center.
    internal static async Task<bool> CopyAsync(Visual source, string value)
    {
        int request = ++latest;
        uint marker = RegisterClipboardFormat(Exclusion);
        if (marker == 0 || value.Contains('\0')) return false;
        for (int attempt = 0; attempt < 6; attempt++) {
            if (attempt > 0) await Task.Delay(15 * attempt);
            if (request != latest || PresentationSource.FromVisual(source) is not HwndSource owner ||
                owner.Handle == IntPtr.Zero) return false;
            if (!OpenClipboard(owner.Handle)) continue;
            try { return Write(marker, value); }
            finally { CloseClipboard(); }
        }
        return false;
    }

    // Publish both formats under one lock. WPF's SetDataObject(..., true)
    // flushes OLE in a second pass which can fail after a reader got the code.
    static bool Write(uint marker, string value)
    {
        IntPtr exclusion = IntPtr.Zero, text = IntPtr.Zero;
        try {
            exclusion = Allocate([1, 0, 0, 0]);
            text = Allocate(Encoding.Unicode.GetBytes(value + "\0"));
            if (exclusion == IntPtr.Zero || text == IntPtr.Zero || !EmptyClipboard()) return false;
            if (SetClipboardData(marker, exclusion) == IntPtr.Zero) return false;
            exclusion = IntPtr.Zero; // Windows owns the block after a successful transfer.
            if (SetClipboardData(UnicodeText, text) == IntPtr.Zero) return false;
            text = IntPtr.Zero;
            return true;
        } finally {
            if (text != IntPtr.Zero) GlobalFree(text);
            if (exclusion != IntPtr.Zero) GlobalFree(exclusion);
        }
    }

    static IntPtr Allocate(byte[] bytes)
    {
        var memory = GlobalAlloc(MovableZeroed, (nuint)bytes.Length);
        if (memory == IntPtr.Zero) return IntPtr.Zero;
        var pointer = GlobalLock(memory);
        if (pointer == IntPtr.Zero) {
            GlobalFree(memory);
            return IntPtr.Zero;
        }
        Marshal.Copy(bytes, 0, pointer, bytes.Length);
        GlobalUnlock(memory);
        return memory;
    }
}
