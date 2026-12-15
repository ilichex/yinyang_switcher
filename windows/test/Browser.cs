using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YinYang
{
    internal static class Browser
    {
        private static bool Wait(Func<bool> check, int milliseconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds)
            {
                if (check()) return true;
                Thread.Sleep(100);
            }
            return false;
        }

        private static bool Active(Process child, string expected)
        {
            child.Refresh();
            return !child.HasExited && child.MainWindowHandle != IntPtr.Zero &&
                child.MainWindowHandle == Native.GetForegroundWindow() &&
                child.MainWindowTitle.StartsWith("YY-" + expected, StringComparison.Ordinal);
        }

        // Диагностика только принадлежностей тестового поля. Без значения текста.
        private static void Inspect()
        {
            var client = AccessibleText.Client();
            var e = client.GetFocusedElement();
            if (e == null) { Console.WriteLine("No focused element"); return; }
            Console.WriteLine("type={0}, focus={1}, allowed={2}, hwnd={3}", e.CurrentControlType,
                e.CurrentHasKeyboardFocus, AccessibleText.Editable(e), Native.ClassName(new Target().Focus));
        }

        private static void Check(Process child, string id)
        {
            Checks.Assert(Wait(() => Active(child, id + "-ready"), id == "line" ? 18000 : 4000), id + " foreground");
            Thread.Sleep(350);
            var target = new Target();
            Checks.Assert(target.ProcessId == child.Id && target.Valid(), "fixture active");
            if (id == "password" || id == "locked")
            {
                var status = Task.Run(() => Correction.Run(target, false)).GetAwaiter().GetResult();
                Thread.Sleep(150);
                Checks.Assert(status == Outcome.Protected && Active(child, id + "-ready"), id + " protected");
                return;
            }
            SendKeys.SendWait("^% ");
            bool changed = Wait(() => Active(child, id + "-pass"), 5000);
            if (!changed && Active(child, id + "-ready"))
            {
                Task.Run((Action)Inspect).GetAwaiter().GetResult();
                var current = new Target();
                Console.WriteLine("Isolated diagnostic: " + Task.Run(() => Correction.Run(current, false)).Result);
            }
            Checks.Assert(changed, id + " hotkey through shipped EXE");
            if (id == "line" && Active(child, id + "-pass"))
            {
                Thread.Sleep(260);
                var undoTarget = new Target();
                Checks.Assert(undoTarget.ProcessId == child.Id && Active(child, id + "-pass") &&
                    Native.UndoInTest(undoTarget), "Ctrl+Z on focused synthetic input");
                bool restored = Wait(() => Active(child, id + "-restored"), 1800);
                if (!restored)
                {
                    if (Active(child, id + "-pass")) Console.WriteLine("Undo diagnostic: no key event");
                    else if (Active(child, id + "-undo-key")) Console.WriteLine("Undo diagnostic: key only");
                    else if (Active(child, id + "-changed")) Console.WriteLine("Undo diagnostic: partial undo");
                    else Console.WriteLine("Undo diagnostic: changed focus");
                }
                Checks.Assert(restored, "undo in browser");
            }
        }

        internal static int Run(string chrome)
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") throw new Exception("CI-only browser fixture");
            string profile = Path.Combine(Path.GetTempPath(), "yy-test-" + Guid.NewGuid().ToString("N"));
            string document = new Uri(Path.GetFullPath("windows/test/editor.html")).AbsoluteUri;
            string args = "--no-first-run --no-default-browser-check --disable-background-networking " +
                "--disable-sync --disable-default-apps --user-data-dir=\"" + profile + "\" --app=\"" + document + "\"";
            using (var app = Process.Start(Path.GetFullPath("build/windows/YinYang.exe")))
            {
                try
                {
                    Checks.Assert(app.WaitForInputIdle(8000) && !app.HasExited, "release executable started");
                    bool failed = false;
                    using (var child = Process.Start(chrome, args))
                    {
                        try
                        {
                            foreach (var id in new [] { "line", "body", "mail", "password", "locked" })
                            {
                                if (id != "line")
                                {
                                    Checks.Assert(Active(child, ""), "before next field");
                                    SendKeys.SendWait("{F2}");
                                }
                                try { Check(child, id); }
                                catch (Exception ex) { Console.Error.WriteLine(ex.Message); failed = true; }
                            }
                        }
                        finally
                        {
                            if (!child.HasExited) { child.CloseMainWindow(); child.WaitForExit(3000); }
                        }
                    }
                    return failed ? 1 : 0;
                }
                finally { if (!app.HasExited) app.Kill(); }
            }
        }
    }
}
