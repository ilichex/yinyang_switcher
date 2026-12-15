using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace YinYang
{
    internal static class Native
    {
        private const uint AbortIfHung = 0x02 | 0x20;
        private const int Timeout = 250;

        [StructLayout(LayoutKind.Sequential)]
        private struct GuiInfo
        {
            public int size, flags;
            public IntPtr active, focus, capture, menu, move, caret;
            public int left, top, right, bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Keyboard
        {
            public ushort key, code;
            public uint flags, time;
            public UIntPtr extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Mouse
        {
            public int x, y, data, flags, time;
            public UIntPtr extra;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct Data
        {
            [FieldOffset(0)] public Keyboard keyboard;
            [FieldOffset(0)] public Mouse mouse;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint kind;
            public Data data;
        }

        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo info);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool RegisterHotKey(IntPtr window, int id, uint flags, uint key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int count);
        [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr window, int message, IntPtr a, IntPtr b);
        [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int n, [Out] IntPtr[] layouts);
        [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] input, int size);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr a, IntPtr b,
            uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW", ExactSpelling = true)]
        private static extern IntPtr SelectionMessage(IntPtr window, uint message, out int start, out int end,
            uint flags, uint timeout, out IntPtr result);

        internal static int Message(IntPtr window, uint id, int value, IntPtr ptr)
        {
            IntPtr result;
            if (SendMessageTimeout(window, id, new IntPtr(value), ptr, AbortIfHung, Timeout, out result) == IntPtr.Zero)
                throw new InvalidOperationException();
            return unchecked((int)result.ToInt64());
        }

        internal static void GetSelection(IntPtr window, out int start, out int end)
        {
            IntPtr unused;
            if (SelectionMessage(window, 0xB0, out start, out end, AbortIfHung, Timeout, out unused) == IntPtr.Zero)
                throw new InvalidOperationException();
        }

        internal static string ClassName(IntPtr window)
        {
            var name = new StringBuilder(256);
            return GetClassName(window, name, name.Capacity) == 0 ? "" : name.ToString();
        }

        internal static IntPtr Focus(uint thread)
        {
            GuiInfo info = new GuiInfo { size = Marshal.SizeOf(typeof(GuiInfo)) };
            return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.focus : IntPtr.Zero;
        }

        // Узнаём состояние только модификаторов после явной команды WM_HOTKEY.
        internal static bool ModifiersUp()
        {
            foreach (int key in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C })
                if ((GetAsyncKeyState(key) & 0x8000) != 0) return false;
            return true;
        }

        internal static void ChangeLayout(IntPtr focus, Lang lang)
        {
            if (lang == Lang.None) return;
            int process;
            uint thread = GetWindowThreadProcessId(focus, out process);
            int id = lang == Lang.Ru ? 0x0419 : 0x0409;
            if (thread == 0 || (GetKeyboardLayout(thread).ToInt64() & 65535) == id) return;
            var layouts = new IntPtr[64];
            int count = GetKeyboardLayoutList(layouts.Length, layouts);
            for (int i = 0; i < count; i++)
            {
                if ((layouts[i].ToInt64() & 65535) != id) continue;
                PostMessage(focus, 0x0050, IntPtr.Zero, layouts[i]);
                return;
            }
        }

#if YY_TEST
        internal static bool UndoInTest(Target target)
        {
            var keys = new Input[4];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i].kind = 1;
                keys[i].data.keyboard.key = (ushort)((i == 0 || i == 3) ? 0x11 : 0x5A);
                keys[i].data.keyboard.flags = i > 1 ? 2u : 0u;
            }
            return target.Valid() && SendInput(4, keys, Marshal.SizeOf(typeof(Input))) == 4;
        }
#endif

        internal static bool SafeKeys(string text)
        {
            if (String.IsNullOrEmpty(text) || text.Length > Converter.Limit) return false;
            foreach (char c in text) if (Char.IsControl(c) || c == '\u2028' || c == '\u2029') return false;
            return true;
        }

        // Одна операция ввода Unicode. Не нажимаем Enter/Tab и не меняем буфер обмена.
        internal static bool ReplaceByInput(Target target, string text)
        {
            if (!SafeKeys(text)) return false;
            var keys = new Input[text.Length * 2];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i].kind = 1;
                keys[i].data.keyboard.code = text[i / 2];
                keys[i].data.keyboard.flags = (uint)(4 | ((i % 2) * 2));
            }
            return target.Valid() && SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(Input))) == keys.Length;
        }
    }

    internal sealed class Target
    {
        internal readonly IntPtr Window, Focus;
        internal readonly int ProcessId;
        private readonly uint thread;
        private readonly Stopwatch clock = Stopwatch.StartNew();

        internal Target()
        {
            Window = Native.GetForegroundWindow();
            thread = Native.GetWindowThreadProcessId(Window, out ProcessId);
            Focus = Native.Focus(thread);
        }

        internal bool SameWindow()
        {
            return Window != IntPtr.Zero && Focus != IntPtr.Zero && clock.ElapsedMilliseconds < 4000 &&
                Native.GetForegroundWindow() == Window && Native.Focus(thread) == Focus &&
                Native.IsWindowEnabled(Focus);
        }

        internal bool Ready()
        {
            while (clock.ElapsedMilliseconds < 1500 && SameWindow())
            {
                if (Native.ModifiersUp()) return true;
                Thread.Sleep(10);
            }
            return false;
        }

        internal bool Valid() { return SameWindow() && Native.ModifiersUp(); }

        internal static bool Excluded(string process)
        {
            switch (process.ToLowerInvariant())
            {
                case "mstsc": case "msrdc": case "rdclient": case "vmconnect":
                case "windowsterminal": case "openconsole": case "conhost":
                case "cmd": case "powershell": case "pwsh": case "putty": case "mintty":
                case "credentialuibroker": case "consent": case "logonui":
                case "keepass": case "keepassxc": case "1password": case "bitwarden":
                case "dashlane": case "lastpass": case "enpass": case "keeper": return true;
                default: return false;
            }
        }

        internal bool Allowed()
        {
            if (!SameWindow()) return false;
            using (var app = Process.GetProcessById(ProcessId)) if (Excluded(app.ProcessName)) return false;
            int pid;
            if (Native.GetWindowThreadProcessId(Focus, out pid) == 0) return false;
            if (pid != ProcessId)
                using (var child = Process.GetProcessById(pid)) if (Excluded(child.ProcessName)) return false;
            string cls = Native.ClassName(Focus);
            return cls.Length != 0 && cls != "ConsoleWindowClass" && cls != "TscShellContainerClass";
        }
    }
}
