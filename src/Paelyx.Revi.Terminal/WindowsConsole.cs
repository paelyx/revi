using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Paelyx.Revi.Application;

namespace Paelyx.Revi.Terminal;

internal sealed class WindowsConsole : IDisposable
{
    private const int WindowInput = 0x08;
    private const int MouseInput = 0x10;
    private const int ProcessedInput = 0x01;
    private const int LineInput = 0x02;
    private const int EchoInput = 0x04;
    private const int VirtualTerminalInput = 0x200;
    private const int ProcessedOutput = 0x01;
    private const int VirtualTerminalProcessing = 0x04;

    private readonly nint _input = GetStdHandle(-10);
    private readonly nint _output = GetStdHandle(-11);
    private readonly int _inputMode;
    private readonly int _outputMode;
    private readonly InputHandle _ready;
    private readonly AutoResetEvent _readReady;
    private readonly WaitHandle[] _signals;
    private Task? _observed;
    private Task? _observedGit;
    private readonly string _title = OperatingSystem.IsWindows() ? Console.Title : "";
    private bool _entered;

    public WindowsConsole()
    {
        if (!GetConsoleMode(_input, out _inputMode) || !GetConsoleMode(_output, out _outputMode))
            throw new Win32Exception();

        _ready = new InputHandle(_input);
        _readReady = new AutoResetEvent(false);
        _signals = [_ready, _readReady];
        try
        {
            if (!SetConsoleMode(_input, (_inputMode | WindowInput) & ~(ProcessedInput | LineInput | EchoInput | MouseInput | VirtualTerminalInput))
                || !SetConsoleMode(_output, _outputMode | ProcessedOutput | VirtualTerminalProcessing))
                throw new Win32Exception();

            Write("\e[?1049h\e[?25l\e[?1004h");
            _entered = true;
            Console.Title = "Revi";
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Write(string frame)
    {
        // Bypass Console.Out's small text buffer. Normally the entire frame fits in one write.
        while (frame.Length > 0)
        {
            if (!WriteConsoleW(_output, frame, frame.Length, out var written, 0))
                throw new Win32Exception();
            if (written == 0)
                throw new IOException("Console write made no progress.");
            frame = frame[written..];
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct InputRecord
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(4)] public int Down;
        [FieldOffset(4)] public short Width;
        [FieldOffset(6)] public short Height;
        [FieldOffset(8)] public ushort Repeat;
        [FieldOffset(10)] public ushort Key;
        [FieldOffset(14)] public ushort Character;
        [FieldOffset(16)] public uint State;
    }

    private readonly InputRecord[] _batch = new InputRecord[64];

    public (bool Changed, int Width, int Height) ReadInput(MainWindow window, ReadingSession session)
    {
        var count = 0;
        if (_ready.WaitOne(0) && !ReadConsoleInputW(_input, _batch, _batch.Length, out count))
            throw new Win32Exception();

        var width = Console.WindowWidth;
        var height = Console.WindowHeight;
        window.ObserveSize(width, height);
        var changed = false;
        for (var i = 0; i < count && !session.ShouldQuit; i++)
        {
            var record = _batch[i];
            if (record.Type == 4)
                window.ObserveSize(record.Width, record.Height);
            if (record.Type == 16 && record.Down == 0)
                session.LostFocus();
            if (record.Type != 1 || record.Down == 0 || record.Key > 255)
                continue;
            var key = new ConsoleKeyInfo((char)record.Character, (ConsoleKey)record.Key,
                (record.State & 16) != 0, (record.State & 3) != 0, (record.State & 12) != 0);
            changed |= record.Repeat == 1 ? window.Handle(key) : window.HandleRepeated(key, record.Repeat);
        }
        return (changed, width, height);
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool ReadConsoleInputW(nint input, [Out] InputRecord[] records, int length, out int count);

    public void Wait(Task? read, Task? gitSignal, int timeout)
    {
        // Use one signal for the session instead of materializing a kernel handle
        // for each Task. Only ReadingSession can apply a result after a wakeup.
        if (read != _observed)
        {
            _observed = read;
            read?.ConfigureAwait(false).GetAwaiter().OnCompleted(Wake);
        }

        if (gitSignal != _observedGit)
        {
            _observedGit = gitSignal;
            gitSignal?.ConfigureAwait(false).GetAwaiter().OnCompleted(Wake);
        }
        WaitHandle.WaitAny(_signals, timeout);
    }

    private void Wake()
    {
        // An abandoned read may complete after the console has been closed.
        lock (_readReady)
        {
            if (_entered)
                _readReady.Set();
        }
    }

    public void Dispose()
    {
        try
        {
            if (_entered)
            {
                Write("\e[?2026l\e[0m\e[?1004l\e[?1049l\e[?25h");
                Console.Title = _title;
            }
        }
        finally
        {
            SetConsoleMode(_input, _inputMode);
            SetConsoleMode(_output, _outputMode);
            _ready.Dispose();
            lock (_readReady)
            {
                _entered = false;
                _readReady.Dispose();
            }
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool WriteConsoleW(nint handle, string text, int length, out int written, nint reserved);
}
