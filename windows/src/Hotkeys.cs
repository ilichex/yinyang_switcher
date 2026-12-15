using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;

namespace YinYang
{
    internal enum Command { Correct, ToggleAuto, Layout }

    internal sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private sealed class Entry
        {
            internal Binding Binding;
            internal Command Action;
        }

        private Dictionary<int, Entry> active = new Dictionary<int, Entry>();
        private Target previous;
        private int key, pressed;
        private readonly Stopwatch series = new Stopwatch();
        internal Action<Command, Target> Triggered { get; set; }
        internal const int Gap = 480;

        internal HotkeyWindow()
        {
            CreateHandle(new CreateParams { Caption = "YinYang", Parent = new IntPtr(-3) });
        }

        internal bool Bind(Preferences p, out string error)
        {
            error = null;
            if (!p.Validate()) { error = "Проверь сочетания: значения или комбинации повторяются."; return false; }
            var next = new Dictionary<int, Entry>();
            var additions = new List<int>();
            var bindings = new[] { p.Correct, p.ToggleAuto, p.LayoutKey };
            for (int i = 0; i < bindings.Length; i++)
            {
                var b = bindings[i];
                if (b.Key == 0) continue;
                if (!active.ContainsKey(b.Id))
                {
                    if (!Native.RegisterHotKey(Handle, b.Id, (uint)(0x4000 | b.Modifiers), (uint)b.Key))
                    {
                        foreach (int id in additions) Native.UnregisterHotKey(Handle, id);
                        error = "Сочетание «" + b + "» недоступно. Выбери другое.";
                        return false;
                    }
                    additions.Add(b.Id);
                }
                next[b.Id] = new Entry { Binding = b, Action = (Command)i };
            }
            foreach (int id in active.Keys) if (!next.ContainsKey(id)) Native.UnregisterHotKey(Handle, id);
            active = next;
            ResetSeries();
            return true;
        }

        private void ResetSeries() { series.Reset(); pressed = 0; previous = null; key = 0; }

        protected override void WndProc(ref Message message)
        {
            Entry entry;
            if (message.Msg == 0x312 && active.TryGetValue(message.WParam.ToInt32(), out entry))
            {
                var target = new Target();
                if (key != entry.Binding.Id || !target.SameTarget(previous) || series.ElapsedMilliseconds > Gap) ResetSeries();
                pressed++;
                if (pressed >= entry.Binding.Count)
                {
                    ResetSeries();
                    var handler = Triggered;
                    if (handler != null) handler(entry.Action, target);
                }
                else
                {
                    key = entry.Binding.Id;
                    previous = target;
                    series.Restart();
                }
                return;
            }
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            foreach (int id in active.Keys) Native.UnregisterHotKey(Handle, id);
            active.Clear();
            DestroyHandle();
        }
    }
}
