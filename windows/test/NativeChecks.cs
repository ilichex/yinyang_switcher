using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace YinYang
{
    internal static class NativeChecks
    {
        internal static int Witness()
        {
            var form = new Form { Width = 480, Height = 165, Text = "YY-native-ready" };
            var box = new TextBox { Dock = DockStyle.Top, Width = 445 };
            form.Controls.Add(box);
            form.Shown += (s, e) => { form.Activate(); box.Focus(); };
            box.TextChanged += (s, e) =>
            {
                form.Text = "YY-native-" + (box.Text == "привет " ? "corrected" :
                    box.Text == "ghbdtn " ? "unchanged" : box.Text.Length == 0 ? "ready" : "typing");
            };
            Application.Run(form);
            return 0;
        }

        private static bool Active(Process child, string expected)
        {
            child.Refresh();
            return !child.HasExited && child.MainWindowHandle != IntPtr.Zero &&
                child.MainWindowHandle == Native.GetForegroundWindow() && child.MainWindowTitle == "YY-native-" + expected;
        }

        private static bool Until(Process child, string expected, int milliseconds = 6000)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < milliseconds)
            {
                if (Active(child, expected)) return true;
                Thread.Sleep(70);
            }
            return false;
        }

        internal static int Run()
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
                throw new Exception("CI-only native UI fixture");
            string file = Path.Combine(Settings.Folder, "settings.json");
            if (File.Exists(file)) throw new IOException("Fixture requires a clean CI profile");
            string exe = Path.GetFullPath("build/windows/Checks.exe");
            var p = new Preferences { Correct = Binding.Make(0x20, 3, 2), Auto = true, FollowLayout = false, AutoApps = new[] { exe } };
            new Settings().Save(p);
            try
            {
                using (var app = Process.Start(Path.GetFullPath("build/windows/YinYang.exe"), "--tray"))
                {
                    try
                    {
                        Checks.Assert(app.WaitForInputIdle(8000), "release app ready for native UI checks");
                        using (var witness = Process.Start(exe, "witness"))
                        {
                            try
                            {
                                Checks.Assert(Until(witness, "ready"), "second process edit field focused");
                                Thread.Sleep(900);
                                foreach (char c in "ghbdtn")
                                {
                                    SendKeys.SendWait(c.ToString());
                                    Thread.Sleep(125);
                                }
                                Checks.Assert(Until(witness, "typing"), "native unfinished text unchanged");
                                SendKeys.SendWait(" ");
                                bool corrected = Until(witness, "corrected", 3800);
                                if (!corrected)
                                {
                                    witness.Refresh();
                                    Console.WriteLine("Native fixture state: " + witness.MainWindowTitle);
                                }
                                Checks.Assert(corrected, "native edit automatic change through release EXE");
                                SendKeys.SendWait("^% ");
                                Thread.Sleep(550);
                                Checks.Assert(Active(witness, "corrected"), "single tap ignored for double-tap setting");
                                SendKeys.SendWait("^% ");
                                Thread.Sleep(105);
                                SendKeys.SendWait("^% ");
                                Checks.Assert(Until(witness, "unchanged", 2400), "two hotkey taps undo in different process");
                            }
                            finally
                            {
                                if (!witness.HasExited) { witness.CloseMainWindow(); witness.WaitForExit(3000); }
                            }
                        }
                    }
                    finally { if (!app.HasExited) { app.Kill(); app.WaitForExit(3000); } }
                }
                return 0;
            }
            finally { File.Delete(file); }
        }
    }
}
