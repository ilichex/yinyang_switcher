using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NativeUIA;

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

        // Диагностика только принадлежностей тестового поля. Без значения текста.
        private static void Inspect()
        {
            var client = AccessibleText.Client();
            var e = client.GetFocusedElement();
            if (e == null) { Console.WriteLine("No focused element"); return; }
            Console.WriteLine("type={0}, focus={1}, allowed={2}, hwnd={3}", e.CurrentControlType,
                e.CurrentHasKeyboardFocus, AccessibleText.Editable(e), Native.ClassName(new Target().Focus));
        }

        private static void Check(string chrome, string id)
        {
            string profile = Path.Combine(Path.GetTempPath(), "yy-test-" + Guid.NewGuid().ToString("N"));
            string document = new Uri(Path.GetFullPath("windows/test/editor.html")).AbsoluteUri + "#" + id;
            string args = "--no-first-run --no-default-browser-check --disable-background-networking " +
                "--disable-sync --disable-default-apps --force-renderer-accessibility --user-data-dir=\"" + profile +
                "\" --app=\"" + document + "\"";
            using (var child = Process.Start(chrome, args))
            {
                try
                {
                    string prefix = "YY-" + id + "-";
                    Checks.Assert(Wait(() =>
                    {
                        child.Refresh();
                        return child.MainWindowHandle != IntPtr.Zero && child.MainWindowHandle == Native.GetForegroundWindow() &&
                            child.MainWindowTitle.StartsWith(prefix + "ready", StringComparison.Ordinal);
                    }, 18000), id + " isolated browser foreground");
                    Thread.Sleep(450);
                    Task.Run((Action)Inspect).GetAwaiter().GetResult();
                    var t = new Target();
                    Checks.Assert(t.ProcessId == child.Id && t.Valid(), "fixture active");
                    if (id == "password" || id == "locked")
                    {
                        var status = Task.Run(() => Correction.Run(t, false)).GetAwaiter().GetResult();
                        Thread.Sleep(150);
                        child.Refresh();
                        Checks.Assert(status == Outcome.Protected && child.MainWindowTitle.StartsWith(prefix + "ready"),
                            id + " protected");
                    }
                    else
                    {
                        SendKeys.SendWait("^% ");
                        bool changed = Wait(() =>
                        {
                            child.Refresh();
                            return child.MainWindowTitle.StartsWith(prefix + "pass", StringComparison.Ordinal);
                        }, 5000);
                        if (!changed && t.Window == Native.GetForegroundWindow())
                        {
                            child.Refresh();
                            Console.WriteLine("Title unchanged: " + child.MainWindowTitle.StartsWith(prefix + "ready"));
                            if (child.MainWindowTitle.StartsWith(prefix + "ready"))
                            {
                                var target = new Target();
                                Console.WriteLine("Isolated diagnostic: " + Task.Run(() => Correction.Run(target, false)).Result);
                            }
                        }
                        Checks.Assert(changed, id + " hotkey through shipped EXE");
                    }
                }
                finally
                {
                    if (!child.HasExited) { child.CloseMainWindow(); child.WaitForExit(3000); }
                }
            }
        }

        internal static int Run(string chrome)
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") throw new Exception("CI-only browser fixture");
            using (var app = Process.Start(Path.GetFullPath("build/windows/YinYang.exe")))
            {
                try
                {
                    Checks.Assert(app.WaitForInputIdle(8000) && !app.HasExited, "release executable started");
                    bool failed = false;
                    foreach (var id in new [] { "line", "body", "mail", "password", "locked" })
                    {
                        try { Check(chrome, id); }
                        catch (Exception ex) { Console.Error.WriteLine(ex.Message); failed = true; }
                    }
                    return failed ? 1 : 0;
                }
                finally { if (!app.HasExited) app.Kill(); }
            }
        }
    }
}
