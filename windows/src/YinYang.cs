using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("YinYang для Windows")]
[assembly: AssemblyProduct("YinYang")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]

namespace YinYang
{
    internal sealed class Tray : ApplicationContext
    {
        internal static readonly Version Version = new Version(0, 2, 0);
        private readonly HotkeyWindow window = new HotkeyWindow();
        private readonly Control ui = new Control();
        private readonly NotifyIcon icon = new NotifyIcon();
        private readonly Settings settings = new Settings();
        internal readonly Lessons Lessons = new Lessons();
        private readonly Automatic observer;
        private readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 260 };
        private readonly System.Windows.Forms.Timer expiry = new System.Windows.Forms.Timer { Interval = Reversal.Lifetime };
        private Preferences prefs;
        private readonly Icon brand;
        private bool hotkeyReady, busy, closing, checking, updateOpen;
        private Reversal previous;
        private Form panel;
        private PreferencesForm options;
        private Label guide;
        private readonly ToolStripMenuItem automatic = new ToolStripMenuItem("Автоисправление");
        private readonly ToolStripMenuItem pause = new ToolStripMenuItem("Приостановить на 10 минут");
        private readonly ToolStripMenuItem exclude = new ToolStripMenuItem("Не исправлять в текущем приложении");
        private readonly ToolStripMenuItem update = new ToolStripMenuItem("Проверить обновления");
        private string outside;
        private int ownPid;
        private Version available;
        private DateTime nextCheck = DateTime.UtcNow.AddSeconds(35);
        private bool lastPaused;

        internal Tray(bool trayOnly)
        {
            var handle = ui.Handle;
            using (var proc = Process.GetCurrentProcess()) ownPid = proc.Id;
            brand = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            icon.Icon = brand;
            observer = new Automatic(Lessons);
            observer.DidReplace = reversal => Back(() => { if (!busy) Remember(reversal); });
            expiry.Tick += (s, e) => { expiry.Stop(); previous = null; };
            window.Triggered = Dispatch;
            bool first, invalid;
            prefs = settings.Load(out first, out invalid);
            string error;
            hotkeyReady = window.Bind(prefs, out error);
            bool fallbackUsed = !hotkeyReady;
            if (!hotkeyReady)
            {
                // Мы не уничтожаем сохранённое сочетание из-за чужого временного захвата.
                var fallback = Settings.Copy(prefs);
                fallback.ToggleAuto = Binding.Make(0, 0);
                fallback.LayoutKey = Binding.Make(0, 0);
                foreach (int key in new[] { prefs.Correct.Key, 0x20, 0x77, 0x78 })
                {
                    fallback.Correct = key == prefs.Correct.Key ? prefs.Correct : Binding.Make(key);
                    if (window.Bind(fallback, out error)) { prefs = fallback; hotkeyReady = true; break; }
                }
            }

            var menu = new ContextMenuStrip();
            menu.Items.Add("Открыть YinYang", null, (s, e) => Open());
            menu.Items.Add("Настройки…", null, (s, e) => OpenSettings());
            menu.Items.Add(new ToolStripSeparator());
            automatic.Click += (s, e) => Toggle();
            menu.Items.Add(automatic);
            pause.Click += (s, e) =>
            {
                observer.SetPause(observer.Paused ? TimeSpan.Zero : TimeSpan.FromMinutes(10));
                UpdateStatus();
            };
            menu.Items.Add(pause);
            exclude.Click += (s, e) => ToggleExclude();
            menu.Items.Add(exclude);
            menu.Items.Add(new ToolStripSeparator());
            update.Click += (s, e) =>
            {
                if (available != null) OpenUpdate();
                else CheckUpdates(true);
            };
            menu.Items.Add(update);
            menu.Items.Add("Выйти", null, (s, e) => ExitThread());
            menu.Opening += (s, e) => UpdateStatus();
            icon.ContextMenuStrip = menu;
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Open(); };
            icon.BalloonTipClicked += (s, e) => { if (updateOpen && available != null) OpenUpdate(); else Open(); };
            icon.Visible = true;
            observer.Configure(prefs);
            UpdateStatus();
            tick.Tick += (s, e) => Tick();
            tick.Start();
            if (first && !trayOnly) Open();
            if (invalid) Notify("Настройки не прочитались. Работаю с безопасными значениями, файл не изменён.");
            else if (!hotkeyReady) Notify("Не удалось назначить горячую клавишу. Открой настройки.");
            else if (fallbackUsed) Notify("Сохранённое сочетание занято. Сейчас: " + prefs.Correct + ".");
        }

        private void Tick()
        {
            var active = new Target();
            if (active.SameWindow() && active.ProcessId != ownPid)
            {
                string path = active.Path;
                if (path != null && !String.Equals(outside, path, StringComparison.OrdinalIgnoreCase))
                {
                    outside = path;
                    if (options != null && !options.IsDisposed) options.UpdateCurrent();
                }
            }
            observer.MaintainNative();
            if (lastPaused != observer.Paused) UpdateStatus();
            if (prefs.UpdateNotices && DateTime.UtcNow >= nextCheck && !checking) CheckUpdates(false);
        }

        internal string LastApplication { get { return outside; } }

        internal Preferences Snapshot() { return Settings.Copy(prefs); }

        internal bool Apply(Preferences p, out string error)
        {
            observer.Interrupt();
            if (!window.Bind(p, out error)) return false;
            try { settings.Save(p); }
            catch (Exception)
            {
                string oldError;
                hotkeyReady = window.Bind(prefs, out oldError);
                error = "Не удалось записать настройки. Проверь доступ к папке пользователя.";
                return false;
            }
            hotkeyReady = true;
            prefs = Settings.Copy(p);
            previous = null;
            expiry.Stop();
            observer.Configure(prefs);
            UpdateStatus();
            return true;
        }

        private void Toggle()
        {
            if (observer.Paused)
            {
                observer.SetPause(TimeSpan.Zero);
                UpdateStatus();
                Notify("Автоисправление возобновлено.");
                return;
            }
            if (!prefs.Auto && prefs.AutoApps.Length == 0)
            {
                OpenSettings(1);
                Notify("Сначала выбери приложения для автоисправления.");
                return;
            }
            var updated = Snapshot();
            updated.Auto = !prefs.Auto;
            string error;
            if (!Apply(updated, out error)) Notify(error);
            else Notify(updated.Auto ? "Автоисправление включено для выбранных приложений." : "Автоисправление выключено. Ручная команда работает.");
        }

        private void ToggleExclude()
        {
            string target = outside;
            if (target == null) return;
            var p = Snapshot();
            var items = new System.Collections.Generic.HashSet<string>(p.Excluded, StringComparer.OrdinalIgnoreCase);
            if (!items.Remove(target)) items.Add(target);
            p.Excluded = new System.Collections.Generic.List<string>(items).ToArray();
            string error;
            if (!Apply(p, out error)) Notify(error);
            if (options != null && !options.IsDisposed) options.UpdateCurrent();
        }

        private void Dispatch(Command command, Target target)
        {
            if (closing || busy) return;
            if (command == Command.ToggleAuto) { Toggle(); return; }
            if (target.ProcessId == ownPid)
            {
                if (converterBox != null && converterBox.Focused && command == Command.Correct)
                    BeginInvokeOwnConversion();
                return;
            }
            observer.Interrupt(1100);
            var p = prefs;
            if (command == Command.Layout)
            {
                if (!target.Allowed() || p.IsExcluded(target.Path)) return;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    if (target.Ready() && target.Allowed())
                    {
                        Lang current = Native.CurrentLanguage(target.Focus);
                        Native.ChangeLayout(target.Focus, current == Lang.En ? Lang.Ru : Lang.En);
                    }
                });
                return;
            }
            expiry.Stop();
            Reversal last = previous;
            previous = null;
            var latest = new Reversal();
            busy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Outcome outcome = Correction.Run(target, p.FollowLayout, last, latest, p, Lessons);
                Back(() =>
                {
                    busy = false;
                    switch (outcome)
                    {
                        case Outcome.Changed: Remember(latest); break;
                        case Outcome.Unchanged: Notify("Нет текста для исправления. Выдели нужный фрагмент."); break;
                        case Outcome.Protected: Notify("Это поле защищено, не редактируется или отключено для YinYang."); break;
                        case Outcome.FocusMoved: Notify("Изменился фокус или выделение. При необходимости повтори команду."); break;
                        case Outcome.TooLong: Notify("Выдели более короткий фрагмент или открой окно YinYang."); break;
                        case Outcome.MultiLine: Notify("В этом редакторе выбери одну строку. Для абзацев открой окно YinYang."); break;
                        case Outcome.InputFailed: Notify("Windows не приняла весь ввод. Проверь текст перед повторной попыткой."); break;
                        default: Notify("Редактор не дал доступ к выделению. Нажми здесь и вставь текст вручную."); break;
                    }
                });
            });
        }

        private void Back(Action action)
        {
            if (closing) return;
            try { ui.BeginInvoke((Action)delegate { if (!closing) action(); }); }
            catch (InvalidOperationException) { }
        }

        private void Remember(Reversal reversal)
        {
            if (reversal.Length == 0) return;
            previous = reversal;
            expiry.Stop();
            expiry.Start();
        }

        private void UpdateStatus()
        {
            lastPaused = observer.Paused;
            automatic.Checked = prefs.Auto && !lastPaused;
            automatic.Text = prefs.Auto && lastPaused ? "Автоисправление на паузе" : "Автоисправление";
            pause.Enabled = prefs.Auto;
            pause.Text = lastPaused ? "Возобновить автоисправление" : "Приостановить на 10 минут";
            exclude.Enabled = outside != null;
            exclude.Checked = prefs.IsExcluded(outside);
            exclude.Text = outside == null ? "Не исправлять в текущем приложении" :
                "Не исправлять в " + Path.GetFileName(outside);
            string state = !prefs.Auto || prefs.AutoApps.Length == 0 ? "ручной режим" : lastPaused ? "на паузе" : "авто в выбранных приложениях";
            icon.Text = "YinYang · " + state;
            update.Text = available == null ? "Проверить обновления" : "Открыть страницу версии " + available.ToString(3);
            if (guide != null && !guide.IsDisposed)
                guide.Text = hotkeyReady ? "В редакторе выдели текст или поставь курсор после слова.\r\n" +
                    prefs.Correct + " · повтори для отмены" : "Сочетание не удалось назначить. Открой настройки.";
        }

        internal void CheckUpdates(bool manual)
        {
            if (checking) return;
            checking = true;
            nextCheck = DateTime.UtcNow.AddDays(1);
            Task.Run(() =>
            {
                Version found = null;
                bool ok = false;
                try { found = Updates.Fetch(); ok = found != null; } catch (Exception) { }
                Back(() =>
                {
                    checking = false;
                    if (ok && found > Version)
                    {
                        available = found;
                        Notify("YinYang " + found.ToString(3) + " доступен. Нажми, чтобы открыть страницу релиза.", true);
                    }
                    else if (manual) Notify(ok ? "У тебя последняя версия YinYang для Windows." : "Не удалось проверить обновления на GitHub.");
                    UpdateStatus();
                });
            });
        }

        private void OpenUpdate()
        {
            if (available != null) OpenUrl(Updates.Page(available));
        }

        internal static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception) { }
        }

        private void Notify(string message, bool opensUpdate = false)
        {
            updateOpen = opensUpdate;
            icon.ShowBalloonTip(4500, "YinYang", message, ToolTipIcon.Info);
        }

        internal void Reopen() { Back(Open); }

        private void OpenSettings(int tab = 0)
        {
            if (options == null || options.IsDisposed) options = new PreferencesForm(this, brand);
            options.ShowTab(tab);
            options.Show();
            options.Activate();
        }

        private TextBox converterBox;
        private Button converterButton;

        private void BeginInvokeOwnConversion()
        {
            Back(() => { if (converterBox != null && converterBox.Focused) converterButton.PerformClick(); });
        }

        // Для поля, не предоставляющего Windows UI Automation. Только ручная вставка.
        private void Open()
        {
            if (panel != null && !panel.IsDisposed)
            {
                if (panel.WindowState == FormWindowState.Minimized) panel.WindowState = FormWindowState.Normal;
                panel.Activate();
                return;
            }
            panel = new Form
            {
                Text = "YinYang  ·  RU ↔ EN", Icon = brand, StartPosition = FormStartPosition.CenterScreen,
                ClientSize = new Size(550, 385), MinimumSize = new Size(525, 424),
                AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                Font = new Font("Segoe UI", 10), BackColor = SystemColors.Window
            };
            var intro = new Label
            {
                Text = "Исправление раскладки", Font = new Font("Segoe UI", 16, FontStyle.Bold),
                Location = new Point(22, 18), Size = new Size(390, 38)
            };
            var config = new Button { Text = "Настройки", Location = new Point(408, 18), Size = new Size(118, 34),
                Anchor = AnchorStyles.Top | AnchorStyles.Right };
            config.Click += (s, e) => OpenSettings();
            guide = new Label { Location = new Point(24, 62), Size = new Size(502, 60),
                Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right };
            var caption = new Label { Text = "Или вставь текст сюда:", Location = new Point(24, 125), AutoSize = true };
            converterBox = new TextBox
            {
                Location = new Point(24, 153), Size = new Size(502, 122), Multiline = true,
                AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Segoe UI", 11),
                Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom
            };
            var input = converterBox;
            converterButton = new Button { Text = "Исправить", Location = new Point(24, 287), Size = new Size(123, 34),
                Anchor = AnchorStyles.Left | AnchorStyles.Bottom };
            var copy = new Button { Text = "Скопировать", Location = new Point(154, 287), Size = new Size(125, 34),
                Anchor = AnchorStyles.Left | AnchorStyles.Bottom };
            var close = new Button { Text = "Свернуть в трей", Location = new Point(368, 287), Size = new Size(158, 34),
                Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
            var status = new Label { Text = "Закрытие окна не выключает YinYang. Значок остаётся у часов.",
                Location = new Point(24, 335), Size = new Size(502, 42), ForeColor = SystemColors.GrayText,
                Anchor = AnchorStyles.Left | AnchorStyles.Bottom | AnchorStyles.Right };
            converterButton.Click += (s, e) =>
            {
                bool selected = input.SelectionLength > 0;
                string original = selected ? input.SelectedText : input.Text;
                if (original.Length > Converter.Limit) { status.Text = "Выдели фрагмент до 8192 символов."; return; }
                var change = Converter.Plan(original, true);
                if (change == null) { status.Text = "Нет текста для исправления."; return; }
                if (!selected) input.SelectAll();
                input.SelectedText = change.Replacement;
                input.Focus();
                status.Text = "Исправлено. Ctrl + Z — отменить.";
            };
            copy.Click += (s, e) =>
            {
                if (input.TextLength == 0) return;
                try { Clipboard.SetText(input.Text); status.Text = "Текст скопирован."; }
                catch (System.Runtime.InteropServices.ExternalException) { status.Text = "Буфер обмена занят. Повтори попытку."; }
            };
            close.Click += (s, e) => panel.Close();
            panel.FormClosed += (s, e) => { converterBox = null; converterButton = null; };
            panel.Controls.AddRange(new Control[] { intro, config, guide, caption, input, converterButton, copy, close, status });
            UpdateStatus();
            panel.Show();
            input.Focus();
        }

        protected override void ExitThreadCore()
        {
            closing = true;
            tick.Dispose();
            observer.Dispose();
            if (options != null) options.Dispose();
            if (panel != null) panel.Dispose();
            expiry.Dispose();
            window.Dispose();
            icon.Visible = false;
            icon.Dispose();
            brand.Dispose();
            ui.Dispose();
            base.ExitThreadCore();
        }
    }

    internal static class Program
    {
        [STAThread]
        internal static void Main(string[] args)
        {
            bool first;
            const string signal = @"Local\YinYang.Windows.Reopen";
            bool trayOnly = args.Length == 1 && args[0] == "--tray";
            using (var single = new Mutex(true, @"Local\YinYang.Windows.1", out first))
            {
                if (!first)
                {
                    if (!trayOnly)
                    {
                        try { using (var existing = EventWaitHandle.OpenExisting(signal)) existing.Set(); }
                        catch (WaitHandleCannotBeOpenedException)
                        {
                            MessageBox.Show("Сначала выйди из старой версии через значок YinYang у часов, затем запусти этот файл.",
                                "YinYang уже запущен", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                    }
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var reopen = new EventWaitHandle(false, EventResetMode.AutoReset, signal))
                using (var tray = new Tray(trayOnly))
                {
                    var registration = ThreadPool.RegisterWaitForSingleObject(reopen,
                        (o, timeout) => { if (!timeout) tray.Reopen(); }, null, Timeout.Infinite, false);
                    try { Application.Run(tray); }
                    finally { registration.Unregister(null); }
                }
                GC.KeepAlive(single);
            }
        }
    }
}
