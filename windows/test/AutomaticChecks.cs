using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace YinYang
{
    internal static class AutomaticChecks
    {
        private static bool Wait(Func<bool> check, int milliseconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds)
            {
                if (check()) return true;
                Thread.Sleep(80);
            }
            return false;
        }

        private static bool Is(Process child, string expected)
        {
            child.Refresh();
            return !child.HasExited && child.MainWindowHandle != IntPtr.Zero &&
                child.MainWindowHandle == Native.GetForegroundWindow() &&
                child.MainWindowTitle.StartsWith("YY-" + expected, StringComparison.Ordinal);
        }

        private static void WaitFor(Process child, string state, int timeout, string scenario)
        {
            bool found = Wait(() => Is(child, state), timeout);
            if (!found)
            {
                child.Refresh();
                string title = child.MainWindowTitle;
                int id;
                Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out id);
                Console.WriteLine("Fixture state: " + (title.StartsWith("YY-") ? title.Split(' ')[0] : "not on test page") +
                    ", foreground match: " + (id == child.Id));
            }
            Checks.Assert(found, scenario);
        }

        private static void Type(Process child, string text)
        {
            foreach (char c in text)
            {
                if (!Is(child, "")) throw new InvalidOperationException("Fixture lost focus.");
                SendKeys.SendWait(c.ToString());
                Thread.Sleep(c == ' ' ? 290 : 95);
            }
        }

        private static void Next(Process child, string id, string state = "ready")
        {
            if (!Is(child, "")) throw new InvalidOperationException("Fixture lost focus.");
            SendKeys.SendWait("{F2}");
            WaitFor(child, id + "-" + state, 3500, id + " focused");
            Thread.Sleep(610);
        }

        private static bool Remains(Process child, string expected)
        {
            for (int i = 0; i < 10; i++)
            {
                Thread.Sleep(75);
                if (!Is(child, expected)) return false;
            }
            return true;
        }

        private static int BrowserPass(string exe, bool allow)
        {
            string profile = Path.Combine(Path.GetTempPath(), "yy-auto-" + Guid.NewGuid().ToString("N"));
            string document = new Uri(Path.GetFullPath("windows/test/auto.html")).AbsoluteUri;
            string args = "--no-first-run --no-default-browser-check --disable-background-networking " +
                "--disable-sync --disable-default-apps --user-data-dir=\"" + profile + "\" --app=\"" + document + "\"";
            using (var app = Process.Start(Path.GetFullPath("build/windows/YinYang.exe"), "--tray"))
            {
                try
                {
                    Checks.Assert(app.WaitForInputIdle(8000) && !app.HasExited, "release exe with opted-in fixture settings");
                    using (var child = Process.Start(exe, args))
                    {
                        try
                        {
                            WaitFor(child, "space-ready", 19000, "automatic fixture ready");
                            Thread.Sleep(1100);
                            Type(child, "ghbdtn");
                            Checks.Assert(Remains(child, "space-typing"), "no automatic change before delimiter");
                            Type(child, " ");
                            if (!allow)
                            {
                                Checks.Assert(Remains(child, "space-unchanged"), "not in allowed list does not auto-correct");
                                return 0;
                            }
                            WaitFor(child, "space-corrected", 3800, "automatic correction after space");
                            SendKeys.SendWait("^% ");
                            WaitFor(child, "space-unchanged", 3500, "quick undo of automatic correction");
                            Next(child, "paste");
                            WaitFor(child, "paste-unchanged", 3700, "scripted insertion stays unchanged");
                            Checks.Assert(Remains(child, "paste-unchanged"), "one-step insertion not autocorrected");
                            Next(child, "phrase");
                            Type(child, "b ");
                            Checks.Assert(Remains(child, "phrase-typing"), "ambiguous single-letter token left alone");
                            Type(child, "ltkf");
                            Thread.Sleep(260);
                            Type(child, " ");
                            if (!Wait(() => Is(child, "phrase-corrected"), 3400))
                            {
                                var target = new Target();
                                if (target.Valid() && target.ProcessId == child.Id)
                                {
                                    var api = AccessibleText.Client();
                                    var field = api.GetFocusedElement();
                                    var pattern = field.GetCurrentPattern(AccessibleText.TextPatternId) as NativeUIA.IUIAutomationTextPattern;
                                    var sel = pattern == null ? null : AccessibleText.Selection(pattern);
                                    if (sel != null)
                                    {
                                        var range = AccessibleText.Before(api, field, sel, 50);
                                        string original = AccessibleText.Within(api, field, range) ? range.GetText(100) : "";
                                        Console.WriteLine("Phrase fixture state length={0}, end={1}, sameSeed={2}, plan={3}",
                                            original.Length, original.Length == 0 ? 0 : (int)original[original.Length - 1],
                                            original.Replace('\u00A0', ' ') == "b ltkf ", Converter.Plan(original, false, automatic: true) != null);
                                        Console.WriteLine("Phrase fixture bounds and read access: caret={0}, scope={1}, readable={2}",
                                            AccessibleText.Within(api, field, sel), AccessibleText.Within(api, field, range),
                                            AccessibleText.Readable(api, range, field));
                                    }
                                }
                            }
                            Checks.Assert(Is(child, "phrase-corrected"), "automatic multiword context in contenteditable");
                            Next(child, "protected");
                            Type(child, "ghbdtn ");
                            Checks.Assert(Remains(child, "protected-unchanged"), "password skipped in automatic mode");
                            Next(child, "off");
                            SendKeys.SendWait("^%y");
                            Thread.Sleep(600);
                            Type(child, "ghbdtn ");
                            Checks.Assert(Remains(child, "off-unchanged"), "auto shortcut disables mode");
                            SendKeys.SendWait("^%y");
                            Thread.Sleep(850);
                            Next(child, "scope");
                            Type(child, "ghbdtn");
                            Checks.Assert(Remains(child, "scope-typing"), "monitor reactivated");
                            Next(child, "field", "primed");
                            Type(child, " ");
                            Checks.Assert(Remains(child, "field-unchanged"), "previous field token never changes the next field");
                            return 0;
                        }
                        finally
                        {
                            if (!child.HasExited) { child.CloseMainWindow(); child.WaitForExit(3000); }
                        }
                    }
                }
                finally
                {
                    if (!app.HasExited) { app.Kill(); app.WaitForExit(3000); }
                }
            }
        }

        internal static int Run(string browser, bool allow)
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
                throw new Exception("CI-only browser fixture");
            string file = Path.Combine(Settings.Folder, "settings.json");
            if (File.Exists(file)) throw new IOException("Fixture requires a clean CI profile");
            var p = new Preferences { Auto = true, FollowLayout = false, AutoApps = new[] {
                allow ? browser : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe") } };
            new Settings().Save(p);
            try { return BrowserPass(browser, allow); }
            finally { File.Delete(file); }
        }
    }
}
