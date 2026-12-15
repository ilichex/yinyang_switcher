using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using NativeUIA;

namespace YinYang
{
    internal static class SettingsChecks
    {
        private const int Name = 30005, Pid = 30002, Invocation = 10000, SelectItem = 10010;
        private const TreeScope Children = (TreeScope)2, Descendants = (TreeScope)4;

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect bounds);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attr, out Rect bounds, int length);

        private static bool Wait(Func<bool> test, int milliseconds = 6000)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds)
            {
                try { if (test()) return true; } catch (COMException) { }
                Thread.Sleep(100);
            }
            return false;
        }

        private static IUIAutomationElement Child(IUIAutomation api, IUIAutomationElement root, string name, TreeScope scope = Descendants)
        {
            return root.FindFirst(scope, api.CreatePropertyCondition(Name, name));
        }

        private static IUIAutomationElement Window(IUIAutomation api, int pid, string title)
        {
            var root = api.GetRootElement();
            return root.FindFirst(Children, api.CreateAndCondition(api.CreatePropertyCondition(Pid, pid), api.CreatePropertyCondition(Name, title)));
        }

        private static void Button(IUIAutomation api, IUIAutomationElement root, string name)
        {
            var e = Child(api, root, name);
            Checks.Assert(e != null, "button exists");
            var click = e.GetCurrentPattern(Invocation) as IUIAutomationInvokePattern;
            Checks.Assert(click != null, "button accessibility invoke pattern");
            click.Invoke();
        }

        private static void Capture(Process app, string path)
        {
            int id;
            IntPtr hwnd = Native.GetForegroundWindow();
            Rect bounds;
            if (Native.GetWindowThreadProcessId(hwnd, out id) == 0 || id != app.Id || !GetWindowRect(hwnd, out bounds))
                throw new InvalidOperationException("Only the isolated app window may be captured.");
            Rect frameBounds;
            if (DwmGetWindowAttribute(hwnd, 9, out frameBounds, Marshal.SizeOf(typeof(Rect))) == 0) bounds = frameBounds;
            int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
            if (width <= 0 || height <= 0 || width > 2000 || height > 1700)
                throw new InvalidOperationException("Unexpected fixture bounds.");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var frame = new Bitmap(width, height))
            {
                using (var context = Graphics.FromImage(frame))
                    context.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, new Size(width, height));
                frame.Save(path, ImageFormat.Png);
            }
        }

        internal static int Run()
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
                throw new Exception("CI-only settings fixture");
            string repoExe = Path.GetFullPath("build/windows/YinYang.exe");
            string file = Path.Combine(Settings.Folder, "settings.json");
            if (File.Exists(file) || Settings.StartupEnabled(repoExe)) throw new IOException("Fixture requires a clean CI profile");
            using (var app = Process.Start(repoExe))
            {
                try
                {
                    var api = AccessibleText.Client();
                    IUIAutomationElement panel = null;
                    Checks.Assert(Wait(() => (panel = Window(api, app.Id, "YinYang  ·  RU ↔ EN")) != null), "main window from real executable");
                    Button(api, panel, "Настройки");
                    IUIAutomationElement prefs = null;
                    Checks.Assert(Wait(() => (prefs = Window(api, app.Id, "Настройки YinYang")) != null), "settings window from real executable");
                    var key = Child(api, prefs, "Исправить / отменить — число нажатий");
                    Checks.Assert(key != null, "manual tap count editor");
                    key.SetFocus();
                    Thread.Sleep(160);
                    var current = new Target();
                    Checks.Assert(current.ProcessId == app.Id && current.Valid(), "settings fixture has focus");
                    SendKeys.SendWait("{HOME}{DOWN}");
                    Thread.Sleep(230);
                    Button(api, prefs, "Сохранить");
                    bool first, invalid;
                    Checks.Assert(Wait(() => File.Exists(file) && new Settings().Load(out first, out invalid).Correct.Count == 2),
                        "changed hotkey count is persisted by settings window");
                    Capture(app, "build/qa/settings.png");

                    var appTab = Child(api, prefs, "Приложения");
                    Checks.Assert(appTab != null, "apps tab available");
                    var item = appTab.GetCurrentPattern(SelectItem) as IUIAutomationSelectionItemPattern;
                    Checks.Assert(item != null, "app tab keyboard-accessible");
                    item.Select();
                    Checks.Assert(Wait(() => Child(api, prefs, "Для автоисправления") != null), "application allowlist visible");
                    Capture(app, "build/qa/apps.png");
                    return 0;
                }
                finally
                {
                    if (!app.HasExited) { app.Kill(); app.WaitForExit(3000); }
                    if (File.Exists(file)) File.Delete(file);
                }
            }
        }
    }
}
