using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// A console program for the terminal's tests: it asks for the given DEC modes and writes down all input it gets, as VT
/// text or as Win32 console records. The letter q ends it at once, and nothing is put back, as after a crash.
/// </summary>
internal static class TerminalProgram
{
    private const uint ProcessedOutputAndVt = 0x0001 | 0x0002 | 0x0004;
    private const uint VtInput = 0x0200;
    private const uint MouseAndWindowInput = 0x0010 | 0x0008 | 0x0080; // extended flags without quick edit

    public static int Run(string kind, string log, string modes)
    {
        nint input = GetStdHandle(-10);
        nint output = GetStdHandle(-11);
        _ = SetConsoleMode(output, ProcessedOutputAndVt);
        _ = SetConsoleMode(input, kind == "vt" ? VtInput : MouseAndWindowInput);
        _ = SetConsoleCP(65001);
        using var file = new StreamWriter(new FileStream(log, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        using Stream screen = Console.OpenStandardOutput();
        var start = new StringBuilder();
        foreach (string mode in modes.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            start.Append("\x1b[").Append(mode.StartsWith('>') ? mode : $"?{mode}h");
        }

        screen.Write(Encoding.UTF8.GetBytes(start + "\x1b[2;1HREADY"));
        return kind == "vt" ? ReadText(input, file) : ReadRecords(input, file);
    }

    private static int ReadText(nint input, StreamWriter file)
    {
        var bytes = new byte[4096];
        while (ReadFile(input, bytes, bytes.Length, out int count, 0) && count > 0)
        {
            string text = Encoding.UTF8.GetString(bytes, 0, count);
            file.WriteLine(text.Replace("\x1b", "<ESC>").Replace("\r", "<CR>").Replace("\n", "<LF>").Replace("\t", "<TAB>").Replace("\x7f", "<DEL>").Replace("\b", "<BS>"));
            if (text == "q")
            {
                return 3;
            }
        }

        return 0;
    }

    private static int ReadRecords(nint input, StreamWriter file)
    {
        var records = new InputRecord[1];
        while (ReadConsoleInputW(input, records, 1, out int count) && count > 0)
        {
            InputRecord r = records[0];
            switch (r.EventType)
            {
                case 1 when r.KeyDown != 0:
                    file.WriteLine($"key vk={r.VirtualKey} char={(int)r.Char} state={r.KeyState & 0x1F}");
                    if (r.Char == 'q')
                    {
                        return 3;
                    }

                    break;
                case 2:
                    file.WriteLine($"mouse x={r.MouseX} y={r.MouseY} buttons={r.MouseButtons & 0xFFFF} wheel={(short)(r.MouseButtons >> 16)} state={r.MouseKeyState & 0x1F} flags={r.MouseFlags}");
                    break;
                case 4:
                    file.WriteLine($"size {r.MouseX}x{r.MouseY}");
                    break;
                case 16:
                    file.WriteLine($"focus {r.KeyDown}");
                    break;
            }
        }

        return 0;
    }

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct InputRecord
    {
        [FieldOffset(0)] public ushort EventType;
        [FieldOffset(4)] public int KeyDown;
        [FieldOffset(10)] public ushort VirtualKey;
        [FieldOffset(14)] public ushort Char;
        [FieldOffset(16)] public uint KeyState;
        [FieldOffset(4)] public short MouseX;
        [FieldOffset(6)] public short MouseY;
        [FieldOffset(8)] public uint MouseButtons;
        [FieldOffset(12)] public uint MouseKeyState;
        [FieldOffset(16)] public uint MouseFlags;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetStdHandle(int which);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int SetConsoleMode(nint console, uint mode);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int SetConsoleCP(uint codePage);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(nint file, byte[] bytes, int length, out int read, nint overlapped);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadConsoleInputW(nint input, [Out] InputRecord[] records, int length, out int read);
}
