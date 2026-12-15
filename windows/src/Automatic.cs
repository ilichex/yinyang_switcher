using System;
using System.Runtime.InteropServices;
using System.Threading;
using NativeUIA;

namespace YinYang
{
    // Два источника событий доступности: изменение текста текущего UIA-поля и
    // Win32 VALUECHANGE только у подтверждённого активного EDIT. Клавиатурных hook нет.
    internal sealed class Automatic : IDisposable
    {
        private const int TextChanged = 20015;
        private const uint ValueChange = 0x800E;
        private readonly AutoResetEvent ready = new AutoResetEvent(false);
        private readonly Thread worker;
        private readonly Lessons lessons;
        private volatile Preferences prefs = new Preferences();
        private long paused, inhibited;
        private int revision, nativePending;
        private volatile bool closed;
        private IntPtr watch;
        private Target nativeTarget;
        private NativeEvent callback;
        internal Action<Reversal> DidReplace;

        private delegate void NativeEvent(IntPtr hook, uint type, IntPtr hwnd, int objectId, int childId, uint thread, uint time);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, NativeEvent callback, uint process,
            uint thread, uint flags);
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        private sealed class TextSignals : IUIAutomationEventHandler
        {
            private readonly AutoResetEvent ready;
            private int pending;
            internal TextSignals(AutoResetEvent ready) { this.ready = ready; }
            public void HandleAutomationEvent(IUIAutomationElement sender, int id)
            {
                if (id != TextChanged) return;
                Interlocked.Exchange(ref pending, 1);
                try { ready.Set(); } catch (ObjectDisposedException) { }
            }
            internal bool Take() { return Interlocked.Exchange(ref pending, 0) != 0; }
        }

        internal Automatic(Lessons lessons)
        {
            this.lessons = lessons;
            callback = NativeNotice;
            worker = new Thread(Observe) { IsBackground = true, Name = "YinYang scoped UIA" };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        internal bool Paused { get { return DateTime.UtcNow.Ticks < Interlocked.Read(ref paused); } }

        internal void Configure(Preferences preferences)
        {
            prefs = preferences;
            Interrupt(0);
            MaintainNative();
        }

        internal void SetPause(TimeSpan duration)
        {
            Interlocked.Exchange(ref paused, DateTime.UtcNow.Add(duration).Ticks);
            Interrupt(0);
            MaintainNative();
        }

        internal void Interrupt(int milliseconds = 520)
        {
            Interlocked.Exchange(ref inhibited, DateTime.UtcNow.AddMilliseconds(milliseconds).Ticks);
            Interlocked.Increment(ref revision);
            if (!closed) ready.Set();
        }

        private bool On()
        {
            long now = DateTime.UtcNow.Ticks;
            return !closed && prefs.Auto && prefs.AutoApps.Length > 0 &&
                now >= Interlocked.Read(ref paused) && now >= Interlocked.Read(ref inhibited);
        }

        private void NativeNotice(IntPtr hook, uint type, IntPtr hwnd, int objectId, int childId, uint thread, uint time)
        {
            var target = nativeTarget;
            if (watch != hook || type != ValueChange || target == null || hwnd != target.Focus || childId != 0 ||
                objectId != -4 && objectId != 0 || !On() || !target.SameTarget(new Target())) return;
            Interlocked.Exchange(ref nativePending, 1);
            if (!closed) ready.Set();
        }

        // Вызывается только потоком окна. Наблюдатель WinEvent подписан на один процесс.
        internal void MaintainNative()
        {
            Target target = null;
            if (On())
            {
                var foreground = new Target();
                if (foreground.SameWindow() && PlainEdit.Matches(Native.ClassName(foreground.Focus)) &&
                    prefs.AllowsAuto(foreground.Path) && foreground.Allowed() && PlainEdit.Editable(foreground.Focus))
                    target = foreground;
            }
            bool changed = nativeTarget != null ? !nativeTarget.SameTarget(target) : target != null;
            if (!changed) return;
            if (watch != IntPtr.Zero) { UnhookWinEvent(watch); watch = IntPtr.Zero; }
            nativeTarget = target;
            Interlocked.Exchange(ref nativePending, 0);
            if (target != null) watch = SetWinEventHook(ValueChange, ValueChange, IntPtr.Zero, callback,
                (uint)target.ProcessId, 0, 0);
            if (!closed) ready.Set();
        }

        private static bool Eligible(IUIAutomation client, IUIAutomationElement e)
        {
            if (!AccessibleText.Editable(e) || e.CurrentIsOffscreen != 0) return false;
            var text = e.GetCurrentPattern(AccessibleText.TextPatternId) as IUIAutomationTextPattern;
            if (text == null) return false;
            var selection = AccessibleText.Selection(text);
            return selection != null && AccessibleText.Within(client, e, selection) &&
                AccessibleText.Readable(client, selection, e);
        }

        private static void Unsubscribe(IUIAutomation client, IUIAutomationElement bound, TextSignals sig)
        {
            if (bound == null) return;
            try { client.RemoveAutomationEventHandler(TextChanged, bound, sig); }
            catch (Exception) { }
        }

        private void Observe()
        {
            IUIAutomation client = null;
            IUIAutomationElement bound = null;
            TextSignals events = null;
            Target previous = null;
            Boundary boundary = new Boundary();
            int previousRevision = -1;
            while (!closed)
            {
                ready.WaitOne(On() ? 200 : 3000);
                if (closed) break;
                try
                {
                    var p = prefs;
                    int generation = Volatile.Read(ref revision);
                    var target = new Target();
                    string path = On() && target.SameWindow() ? target.Path : null;
                    if (path == null || !p.AllowsAuto(path) || !target.Allowed())
                    {
                        Unsubscribe(client, bound, events);
                        bound = null; events = null; previous = null;
                        boundary.Reset();
                        Interlocked.Exchange(ref nativePending, 0);
                        continue;
                    }
                    bool native = PlainEdit.Matches(Native.ClassName(target.Focus));
                    IUIAutomationElement current = null;
                    if (!native)
                    {
                        if (client == null) client = AccessibleText.Client();
                        var focus = client.GetFocusedElement();
                        if (focus == null || focus.CurrentProcessId != target.ProcessId || !Eligible(client, focus))
                        {
                            Unsubscribe(client, bound, events);
                            bound = null; events = null; previous = null;
                            boundary.Reset();
                            continue;
                        }
                        current = focus;
                    }
                    if (generation != previousRevision || !target.SameTarget(previous) ||
                        (current == null ? bound != null : bound == null || client.CompareElements(current, bound) == 0))
                    {
                        Unsubscribe(client, bound, events);
                        bound = current;
                        events = bound == null ? null : new TextSignals(ready);
                        boundary.Reset();
                        previous = target;
                        previousRevision = generation;
                        Interlocked.Exchange(ref nativePending, 0);
                        if (events != null)
                            client.AddAutomationEventHandler(TextChanged, bound, (TreeScope)1, null, events);
                        continue;
                    }
                    if (events == null ? Interlocked.Exchange(ref nativePending, 0) == 0 : !events.Take()) continue;
                    // Поставщик может послать событие раньше, чем сообщит новую позицию каретки.
                    Thread.Sleep(28);
                    Func<bool> stillCurrent = () =>
                    {
                        if (!On() || generation != Volatile.Read(ref revision) || !target.Valid()) return false;
                        if (current == null) return PlainEdit.Editable(target.Focus);
                        var now = client.GetFocusedElement();
                        return now != null && client.CompareElements(current, now) != 0 && Eligible(client, now);
                    };
                    if (!stillCurrent()) { boundary.Reset(); continue; }
                    var reversal = new Reversal();
                    var result = Correction.Run(target, p.FollowLayout, null, reversal, p, lessons, boundary, stillCurrent);
                    if (result == Outcome.Changed)
                    {
                        boundary.Reset();
                        if (DidReplace != null && reversal.Length > 0 && On() && generation == Volatile.Read(ref revision))
                            DidReplace(reversal);
                    }
                    else if (result != Outcome.Unchanged) boundary.Reset();
                }
                catch (Exception)
                {
                    Unsubscribe(client, bound, events);
                    bound = null; events = null; previous = null;
                    boundary.Reset();
                }
            }
            Unsubscribe(client, bound, events);
            ready.Dispose();
        }

        public void Dispose()
        {
            if (watch != IntPtr.Zero) { UnhookWinEvent(watch); watch = IntPtr.Zero; }
            closed = true;
            try { ready.Set(); } catch (ObjectDisposedException) { }
        }
    }
}
