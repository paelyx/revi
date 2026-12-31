using System.Runtime.InteropServices;

namespace Paelyx.Revi.Terminal;

internal sealed class WindowsClipboard : IClipboard
{
    private const uint UnicodeText = 13;

    public bool Copy(string text)
    {
        var memory = GlobalAlloc(2, (nuint)(text.Length + 1) * 2);
        if (memory == 0)
            return false;
        try
        {
            var data = GlobalLock(memory);
            if (data == 0)
                return false;
            Marshal.Copy(text.ToCharArray(), 0, data, text.Length);
            Marshal.WriteInt16(data, text.Length * 2, 0);
            GlobalUnlock(memory);
            if (!OpenClipboard(GetConsoleWindow()))
                return false;
            try
            {
                if (!EmptyClipboard() || SetClipboardData(UnicodeText, memory) == 0)
                    return false;
                memory = 0; // Owned by the clipboard.
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }
        finally
        {
            if (memory != 0)
                GlobalFree(memory);
        }
    }

    public string? Paste()
    {
        if (!OpenClipboard(GetConsoleWindow()))
            return null;
        try
        {
            var memory = GetClipboardData(UnicodeText);
            if (memory == 0)
                return null;
            var data = GlobalLock(memory);
            if (data == 0)
                return null;
            try { return Marshal.PtrToStringUni(data); }
            finally { GlobalUnlock(memory); }
        }
        finally
        {
            CloseClipboard();
        }
    }

    [DllImport("kernel32.dll")] private static extern nint GetConsoleWindow();
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
}
