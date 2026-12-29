using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Paelyx.Revi.Terminal;

internal sealed class WindowsConsole : IDisposable
{
    private const int WindowInput = 0x08;
    private const int ProcessedInput = 0x01;
    private const int VirtualTerminalInput = 0x200;
    private const int ProcessedOutput = 0x01;
    private const int VirtualTerminalProcessing = 0x04;

    private readonly nint _input = GetStdHandle(-10);
    private readonly nint _output = GetStdHandle(-11);
    private readonly int _inputMode;
    private readonly int _outputMode;
    private readonly Encoding _encoding = Console.OutputEncoding;
    private readonly InputHandle _ready;
    private readonly string _title = OperatingSystem.IsWindows() ? Console.Title : "";
    private bool _entered;

    public WindowsConsole()
    {
        if (!GetConsoleMode(_input, out _inputMode) || !GetConsoleMode(_output, out _outputMode))
            throw new Win32Exception();

        _ready = new InputHandle(_input);
        try
        {
            if (!SetConsoleMode(_input, (_inputMode | WindowInput) & ~(ProcessedInput | VirtualTerminalInput))
                || !SetConsoleMode(_output, _outputMode | ProcessedOutput | VirtualTerminalProcessing))
                throw new Win32Exception();

            Console.OutputEncoding = Encoding.Unicode;
            Console.Write("\e[?1049h\e[?25l");
            _entered = true;
            Console.Title = "Revi";
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Wait(IAsyncResult? read)
    {
        // Input (including resizes) and completion both stay signaled until consumed.
        if (read is null)
            _ready.WaitOne();
        else if (!read.IsCompleted)
            WaitHandle.WaitAny([_ready, read.AsyncWaitHandle]);
    }

    public void Dispose()
    {
        try
        {
            if (_entered)
            {
                Console.Write("\e[?2026l\e[0m\e[?1049l\e[?25h");
                Console.Title = _title;
            }
        }
        finally
        {
            SetConsoleMode(_input, _inputMode);
            SetConsoleMode(_output, _outputMode);
            _ready.Dispose();
            Console.OutputEncoding = _encoding;
        }
    }

    private sealed class InputHandle : WaitHandle
    {
        public InputHandle(nint handle) => SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: false);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(nint handle, out int mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(nint handle, int mode);
}
