using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("YinYang для Windows")]
[assembly: AssemblyProduct("YinYang")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace YinYang
{
    internal sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private int current;
        public Action Pressed;
        public HotkeyWindow()
        {
            CreateHandle(new CreateParams { Caption = "YinYang", Parent = new IntPtr(-3) });
        }

        public bool Bind(int id, Keys key)
        {
            if (id == current) return true;
            if (!Native.RegisterHotKey(Handle, id, 0x4000 | 1 | 2, (uint)key)) return false;
            if (current != 0) Native.UnregisterHotKey(Handle, current);
            current = id;
            return true;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x312 && message.WParam.ToInt32() == current)
            {
                if (Pressed != null) Pressed();
                return;
            }
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            if (current != 0) Native.UnregisterHotKey(Handle, current);
            DestroyHandle();
        }
    }

    internal sealed class Tray : ApplicationContext
    {
        private readonly HotkeyWindow window = new HotkeyWindow();
        private readonly Control ui = new Control();
        private readonly NotifyIcon icon = new NotifyIcon();
        private readonly ToolStripMenuItem[] items = new ToolStripMenuItem[3];
        private readonly Keys[] keys = { Keys.Space, Keys.F8, Keys.F9 };
        private readonly string[] labels = { "Ctrl + Alt + Пробел", "Ctrl + Alt + F8", "Ctrl + Alt + F9" };
        private readonly string location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "YinYang", "preferences.txt");
        private readonly ToolStripMenuItem follow = new ToolStripMenuItem("Переключать раскладку после исправления");
        private int active = -1;
        private bool busy;
        private Reversal previous;
        private readonly System.Windows.Forms.Timer expiry = new System.Windows.Forms.Timer { Interval = Reversal.Lifetime };
        private Form panel;
        private Label guide;

        internal Tray()
        {
            var handle = ui.Handle;
            icon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            icon.ContextMenuStrip = new ContextMenuStrip();
            var menu = icon.ContextMenuStrip.Items;
            menu.Add("Открыть YinYang", null, (s, e) => Open());
            var bindings = new ToolStripMenuItem("Сочетание клавиш");
            for (int i = 0; i < items.Length; i++)
            {
                int index = i;
                items[i] = new ToolStripMenuItem(labels[i], null, (s, e) =>
                {
                    if (Bind(index)) Save();
                    else Notify("Сочетание занято. Выбери другое в меню значка.");
                });
                bindings.DropDownItems.Add(items[i]);
            }
            menu.Add(bindings);
            follow.Checked = true;
            follow.CheckOnClick = true;
            follow.Click += (s, e) => Save();
            menu.Add(follow);
            menu.Add(new ToolStripSeparator());
            menu.Add("Выйти", null, (s, e) => ExitThread());
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Open(); };
            icon.BalloonTipClicked += (s, e) => Open();
            icon.Text = "YinYang";
            icon.Visible = true;
            window.Pressed = Start;
            expiry.Tick += (s, e) => { expiry.Stop(); previous = null; };
            bool first = true;
            int preferred = 0;
            try
            {
                var lines = File.ReadAllLines(location);
                int number;
                if (lines.Length == 2 && Int32.TryParse(lines[0], out number) && number >= 0 && number < keys.Length)
                {
                    preferred = number;
                    follow.Checked = lines[1] == "1";
                    first = false;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (!Bind(preferred))
            {
                for (int i = 0; i < keys.Length && active < 0; i++) Bind(i);
                first = true;
            }
            if (first) { Save(); Open(); }
            else Notify("Выдели текст или поставь курсор после слова. Нажми " + labels[active] + ".");
        }

        private bool Bind(int index)
        {
            if (!window.Bind(index + 1, keys[index])) return false;
            active = index;
            for (int n = 0; n < items.Length; n++) items[n].Checked = n == index;
            icon.Text = "YinYang  ·  " + labels[index];
            UpdateGuide();
            return true;
        }

        private void Save()
        {
            if (active < 0) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(location));
                File.WriteAllLines(location, new[] { active.ToString(), follow.Checked ? "1" : "0" });
            }
            catch (IOException) { Notify("Не удалось сохранить настройки."); }
            catch (UnauthorizedAccessException) { Notify("Нет прав на сохранение настроек."); }
        }

        private void Start()
        {
            if (busy) return;
            var target = new Target();
            bool layout = follow.Checked;
            expiry.Stop();
            Reversal last = previous;
            previous = null;
            var latest = new Reversal();
            busy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Outcome outcome = Correction.Run(target, layout, last, latest);
                try
                {
                    ui.BeginInvoke((Action)delegate
                    {
                        busy = false;
                        switch (outcome)
                        {
                            case Outcome.Changed:
                                if (latest.Length > 0) { previous = latest; expiry.Start(); }
                                break;
                            case Outcome.Unchanged: Notify("Нет слова для исправления. Выдели текст и повтори."); break;
                            case Outcome.Protected: Notify("Это поле защищено или недоступно для редактирования."); break;
                            case Outcome.FocusMoved: Notify("Изменился фокус или выделение. Повтори команду и отпусти клавиши."); break;
                            case Outcome.TooLong: Notify("Выдели более короткий фрагмент или открой окно YinYang."); break;
                            case Outcome.MultiLine: Notify("В этом редакторе выбери одну строку. Для абзацев открой окно YinYang."); break;
                            case Outcome.InputFailed: Notify("Windows не приняла весь ввод. Проверь текст перед повторной попыткой."); break;
                            default: Notify("Редактор не дал доступ к выделению. Нажми здесь и вставь текст вручную."); break;
                        }
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        private void Notify(string message)
        {
            icon.ShowBalloonTip(4500, "YinYang", message, ToolTipIcon.Info);
        }

        private void UpdateGuide()
        {
            if (guide == null || guide.IsDisposed) return;
            guide.Text = active < 0 ? "Клавиши заняты. Выбери сочетание через меню значка у часов."
                : "В редакторе выдели текст или поставь курсор после слова.\r\nНажми и отпусти " +
                    labels[active] + ". Повтори для отмены.";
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
                Text = "YinYang  ·  RU ↔ EN", Icon = icon.Icon, StartPosition = FormStartPosition.CenterScreen,
                ClientSize = new Size(540, 365), MinimumSize = new Size(510, 390),
                AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                Font = new Font("Segoe UI", 10), BackColor = SystemColors.Window
            };
            var intro = new Label
            {
                Text = "Исправление раскладки", Font = new Font("Segoe UI", 16, FontStyle.Bold),
                Location = new Point(22, 18), Size = new Size(480, 38)
            };
            guide = new Label { Location = new Point(24, 62), Size = new Size(492, 52),
                Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right };
            UpdateGuide();
            var caption = new Label { Text = "Или вставь текст сюда:", Location = new Point(24, 117), AutoSize = true };
            var input = new TextBox
            {
                Location = new Point(24, 145), Size = new Size(492, 113), Multiline = true,
                AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Segoe UI", 11),
                Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom
            };
            var apply = new Button { Text = "Исправить", Location = new Point(24, 270), Size = new Size(123, 34),
                Anchor = AnchorStyles.Left | AnchorStyles.Bottom };
            var copy = new Button { Text = "Скопировать", Location = new Point(154, 270), Size = new Size(126, 34),
                Anchor = AnchorStyles.Left | AnchorStyles.Bottom };
            var close = new Button { Text = "Свернуть в трей", Location = new Point(358, 270), Size = new Size(158, 34),
                Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
            var status = new Label { Text = "Настройки и выход — правой кнопкой по значку у часов.",
                Location = new Point(24, 318), Size = new Size(492, 42), ForeColor = SystemColors.GrayText,
                Anchor = AnchorStyles.Left | AnchorStyles.Bottom | AnchorStyles.Right };
            apply.Click += (s, e) =>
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
            panel.Controls.AddRange(new Control[] { intro, guide, caption, input, apply, copy, close, status });
            panel.Show();
            input.Focus();
        }

        protected override void ExitThreadCore()
        {
            if (panel != null) panel.Dispose();
            expiry.Dispose();
            window.Dispose();
            icon.Visible = false;
            icon.Dispose();
            ui.Dispose();
            base.ExitThreadCore();
        }
    }

    internal static class Program
    {
        [STAThread]
        internal static void Main()
        {
            bool first;
            using (var single = new Mutex(true, @"Local\YinYang.Windows.1", out first))
            {
                if (!first)
                {
                    MessageBox.Show("YinYang уже запущен. Нажми на его значок рядом с часами.", "YinYang");
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new Tray());
                GC.KeepAlive(single);
            }
        }
    }
}
