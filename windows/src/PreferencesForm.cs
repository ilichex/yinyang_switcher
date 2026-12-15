using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace YinYang
{
    internal sealed class PreferencesForm : Form
    {
        private readonly Tray tray;
        private Preferences draft;
        private readonly TabControl tabs = new TabControl();
        private readonly KeyEditor correct, toggle, translate;
        private readonly CheckBox follow, automatic, learn, startup, notices;
        private readonly ListBox yesApps, noApps;
        private readonly ListView words;
        private readonly Label current, notice, lessonStatus;

        internal PreferencesForm(Tray tray, Icon icon)
        {
            this.tray = tray;
            draft = tray.Snapshot();
            Text = "Настройки YinYang";
            AccessibleName = "Настройки YinYang";
            Icon = icon;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(682, 488);
            MinimumSize = new Size(680, 526);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 10);
            BackColor = SystemColors.Window;

            var title = TextLabel("YinYang  ·  Настройки", 22, 14, 640, 32);
            title.Font = new Font("Segoe UI", 16, FontStyle.Bold);
            var subtitle = TextLabel("Раскладка RU ↔ EN  ·  Windows " + Tray.Version.ToString(3), 24, 49, 620, 25);
            subtitle.ForeColor = SystemColors.GrayText;
            tabs.SetBounds(18, 83, 646, 339);
            tabs.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            var keys = Page("Клавиши");
            var apps = Page("Приложения");
            var learned = Page("Словарь");
            var system = Page("Система и перенос");

            correct = new KeyEditor(keys, "Исправить / отменить", 16, false, "Модификаторы ручной команды");
            toggle = new KeyEditor(keys, "Включить / выключить автоисправление", 91, true, "Модификаторы авто");
            translate = new KeyEditor(keys, "Переключить раскладку без правки текста", 166, true, "Модификаторы смены языка");
            follow = Check(keys, "После исправления переключать раскладку клавиатуры", 16, 246, 596);
            keys.Controls.Add(TextLabel("Выбери одно, два или три быстрых нажатия. F12 и отдельные модификаторы Windows не регистрирует.",
                16, 279, 590, 45));

            automatic = Check(apps, "Автоисправление при пробеле в разрешённых приложениях", 16, 12, 598);
            apps.Controls.Add(TextLabel("Только активное редактируемое поле. Пароли, закрытые поля и исключения не обрабатываются.",
                16, 45, 600, 41));
            yesApps = AppList(apps, "Для автоисправления", 16, 91);
            noApps = AppList(apps, "Не исправлять даже вручную", 317, 91);
            AddAppButtons(apps, yesApps, 16, "Читать только после пробела");
            AddAppButtons(apps, noApps, 317, "Не трогать это приложение");
            current = TextLabel("", 16, 277, 598, 40);
            apps.Controls.Add(current);

            learn = Check(learned, "Запоминать только слова, которые я исправляю вручную", 16, 12, 610);
            learned.Controls.Add(TextLabel("После двух одинаковых исправлений правило действует в этой программе. Словарь хранится локально и зашифрован Windows.",
                16, 47, 600, 43));
            words = new ListView
            {
                Location = new Point(16, 93), Size = new Size(596, 143),
                View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false,
                AccessibleName = "Выученные слова",
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top | AnchorStyles.Bottom
            };
            words.Columns.Add("Слово", 240);
            words.Columns.Add("Приложение / правило", 330);
            learned.Controls.Add(words);
            var forget = Button(learned, "Забыть слово", 16, 245, 139, BottomLeft);
            var clear = Button(learned, "Очистить словарь…", 164, 245, 171, BottomLeft);
            forget.Click += (s, e) =>
            {
                if (words.SelectedItems.Count == 0) return;
                var row = (Lessons.Row)words.SelectedItems[0].Tag;
                Try(() => { tray.Lessons.Remove(row.Path, row.Key); RefreshWords(); }, "Не удалось удалить слово.");
            };
            clear.Click += (s, e) =>
            {
                if (MessageBox.Show(this, "Удалить все выученные слова с этого Windows-компьютера?", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    Try(() => { tray.Lessons.Clear(); RefreshWords(); }, "Не удалось очистить словарь.");
            };
            lessonStatus = TextLabel("", 16, 281, 596, 37);
            lessonStatus.Anchor = BottomLeft | AnchorStyles.Right;
            learned.Controls.Add(lessonStatus);
            tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedTab == learned) RefreshWords(); };

            startup = Check(system, "Запускать YinYang при входе в Windows", 16, 12, 600);
            notices = Check(system, "Уведомлять о новых Windows-версиях (проверка GitHub)", 16, 48, 600);
            var check = Button(system, "Проверить обновления", 16, 85, 188);
            check.Click += (s, e) => { tray.CheckUpdates(true); SetNotice("Проверяю GitHub. Результат появится у часов.", false); };
            var lang = Button(system, "Раскладки Windows", 214, 85, 177);
            lang.Click += (s, e) => Tray.OpenUrl("ms-settings:regionlanguage");
            system.Controls.Add(TextLabel("Перенос между компьютерами", 16, 140, 591, 29));
            system.Controls.Add(TextLabel("Настройки не синхронизируются. Экспорт Windows содержит локальные пути, но не слова. Из Mac можно импортировать файл настроек (.plist).",
                16, 170, 590, 49));
            var import = Button(system, "Импортировать…", 16, 227, 151);
            var export = Button(system, "Экспорт Windows…", 177, 227, 165);
            import.Click += (s, e) => Import();
            export.Click += (s, e) => Export();
            system.Controls.Add(TextLabel("Новый exe не устанавливается без твоего действия.", 17, 269, 587, 35));

            notice = TextLabel("", 22, 429, 440, 48);
            notice.Anchor = BottomLeft | AnchorStyles.Right;
            var save = Button(this, "Сохранить", 438, 436, 107, AnchorStyles.Bottom | AnchorStyles.Right);
            var close = Button(this, "Закрыть", 555, 436, 107, AnchorStyles.Bottom | AnchorStyles.Right);
            save.Click += (s, e) => Save();
            close.Click += (s, e) => Close();
            CancelButton = close;
            Controls.AddRange(new Control[] { title, subtitle, tabs, notice });
            try { startup.Checked = Settings.StartupEnabled(Application.ExecutablePath); }
            catch (Exception) { startup.Enabled = false; }
            DisplayDraft();
        }

        private const AnchorStyles BottomLeft = AnchorStyles.Bottom | AnchorStyles.Left;
        internal void ShowTab(int tab) { tabs.SelectedIndex = tab; UpdateCurrent(); }

        private TabPage Page(string title)
        {
            var page = new TabPage(title) { BackColor = SystemColors.Window, Padding = new Padding(6), AutoScroll = true };
            tabs.TabPages.Add(page);
            return page;
        }

        private static Label TextLabel(string caption, int x, int y, int width, int height)
        {
            return new Label { Text = caption, Location = new Point(x, y), Size = new Size(width, height), UseMnemonic = false };
        }

        private static Button Button(Control parent, string caption, int x, int y, int w,
            AnchorStyles anchor = AnchorStyles.Left | AnchorStyles.Top)
        {
            var item = new Button { Text = caption, Location = new Point(x, y), Size = new Size(w, 33),
                AutoEllipsis = true, Anchor = anchor };
            parent.Controls.Add(item);
            return item;
        }

        private static CheckBox Check(Control parent, string caption, int x, int y, int w)
        {
            var item = new CheckBox { Text = caption, Location = new Point(x, y), Size = new Size(w, 30) };
            parent.Controls.Add(item);
            return item;
        }

        private static ListBox AppList(Control parent, string text, int x, int y)
        {
            parent.Controls.Add(TextLabel(text, x, y, 287, 27));
            var box = new ListBox
            {
                Location = new Point(x, y + 28), Size = new Size(286, 104), HorizontalScrollbar = true,
                AccessibleName = text
            };
            parent.Controls.Add(box);
            return box;
        }

        private void AddAppButtons(Control parent, ListBox list, int x, string permission)
        {
            var active = Button(parent, "+ Активное", x, 232, 95);
            var file = Button(parent, "+ Файл…", x + 101, 232, 89);
            var remove = Button(parent, "Убрать", x + 196, 232, 90);
            active.AccessibleName = permission + " — последнее активное";
            file.AccessibleName = permission + " — выбрать exe";
            remove.AccessibleName = permission + " — убрать";
            active.Click += (s, e) =>
            {
                var app = tray.LastApplication;
                if (app == null) { SetNotice("Открой нужное приложение, затем вернись сюда.", true); return; }
                Add(list, app);
            };
            file.Click += (s, e) =>
            {
                using (var dialog = new OpenFileDialog { Filter = "Приложение Windows (*.exe)|*.exe", CheckFileExists = true })
                    if (dialog.ShowDialog(this) == DialogResult.OK) Add(list, dialog.FileName);
            };
            remove.Click += (s, e) => { if (list.SelectedIndex >= 0) list.Items.RemoveAt(list.SelectedIndex); };
        }

        private void Add(ListBox to, string path)
        {
            path = Settings.PathOrNull(path);
            if (path == null || String.Equals(Application.ExecutablePath, path, StringComparison.OrdinalIgnoreCase))
            {
                SetNotice("YinYang не исправляет текст в этом приложении.", true);
                return;
            }
            ListBox other = to == yesApps ? noApps : yesApps;
            foreach (string item in other.Items)
                if (String.Equals(item, path, StringComparison.OrdinalIgnoreCase))
                {
                    if (MessageBox.Show(this, "Перенести «" + Path.GetFileName(path) + "» в другой список?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    other.Items.Remove(item);
                    break;
                }
            if (!to.Items.Cast<string>().Contains(path, StringComparer.OrdinalIgnoreCase)) to.Items.Add(path);
            SetNotice("Изменения вступят в силу после сохранения.", false);
        }

        internal void UpdateCurrent()
        {
            current.Text = tray.LastApplication == null ? "Открой нужное приложение, чтобы добавить его быстро."
                : "Последнее активное приложение: " + Path.GetFileName(tray.LastApplication);
        }

        private void DisplayDraft()
        {
            correct.ShowBinding(draft.Correct);
            toggle.ShowBinding(draft.ToggleAuto);
            translate.ShowBinding(draft.LayoutKey);
            follow.Checked = draft.FollowLayout;
            automatic.Checked = draft.Auto;
            learn.Checked = draft.Learn;
            notices.Checked = draft.UpdateNotices;
            yesApps.Items.Clear(); yesApps.Items.AddRange(draft.AutoApps);
            noApps.Items.Clear(); noApps.Items.AddRange(draft.Excluded);
            UpdateCurrent();
        }

        private Preferences Collect()
        {
            return new Preferences
            {
                Correct = correct.Read(), ToggleAuto = toggle.Read(), LayoutKey = translate.Read(), FollowLayout = follow.Checked,
                Auto = automatic.Checked, Learn = learn.Checked, UpdateNotices = notices.Checked,
                AutoApps = yesApps.Items.Cast<string>().ToArray(), Excluded = noApps.Items.Cast<string>().ToArray()
            };
        }

        private void Save()
        {
            var p = Collect();
            if (p.Auto && p.AutoApps.Length == 0)
            {
                tabs.SelectedIndex = 1;
                SetNotice("Добавь хотя бы одно приложение или выключи автоисправление.", true);
                return;
            }
            string error;
            if (!tray.Apply(p, out error)) { SetNotice(error, true); return; }
            Try(() =>
            {
                if (startup.Enabled && Settings.StartupEnabled(Application.ExecutablePath) != startup.Checked)
                    Settings.Startup(startup.Checked, Application.ExecutablePath);
                draft = tray.Snapshot();
                SetNotice("Настройки сохранены.", false);
            }, "Настройки сохранены, но Windows не изменила автозапуск.");
        }

        private void SetNotice(string text, bool error)
        {
            notice.Text = text;
            notice.ForeColor = error && !SystemInformation.HighContrast ? Color.FromArgb(153, 43, 54) : SystemColors.WindowText;
        }

        private void Try(Action action, string error)
        {
            try { action(); } catch (Exception) { SetNotice(error, true); }
        }

        private void Import()
        {
            using (var dialog = new OpenFileDialog
            {
                Filter = "Настройки YinYang (*.json;*.plist)|*.json;*.plist|Настройки Windows (*.json)|*.json|Настройки Mac (*.plist)|*.plist",
                CheckFileExists = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                Try(() =>
                {
                    string report = null;
                    bool mac = String.Equals(Path.GetExtension(dialog.FileName), ".plist", StringComparison.OrdinalIgnoreCase);
                    var imported = mac ? Settings.ImportMac(dialog.FileName, tray.Snapshot(), out report)
                        : Settings.ImportWindows(dialog.FileName);
                    if (!mac) report = "Горячие клавиши и локальные пути будут подставлены в форму.\r\n" +
                        "Перед включением автоисправления проверь список приложений.";
                    if (MessageBox.Show(this, report + "\r\n\r\nПодставить настройки? Они применятся после сохранения.", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    draft = imported;
                    DisplayDraft();
                    SetNotice("Проверь импортированные настройки и нажми «Сохранить».", false);
                }, "Файл настроек не удалось прочитать. Ничего не изменилось.");
            }
        }

        private void Export()
        {
            var p = Collect();
            if (!p.Validate()) { SetNotice("Перед экспортом проверь сочетания.", true); return; }
            using (var dialog = new SaveFileDialog { Filter = "Настройки Windows (*.json)|*.json", FileName = "YinYang-Windows.json" })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    Try(() => { Settings.Export(dialog.FileName, p); SetNotice("Файл настроек сохранён. Словарь не включён.", false); },
                        "Файл настроек не удалось сохранить.");
        }

        private void RefreshWords()
        {
            Try(() =>
            {
                words.Items.Clear();
                foreach (var row in tray.Lessons.List())
                {
                    var item = new ListViewItem(row.DisplayWord()) { Tag = row };
                    item.SubItems.Add(Path.GetFileName(row.Path) + (row.Choice == Decision.Leave ? "  ·  Не трогать" : ""));
                    words.Items.Add(item);
                }
                lessonStatus.Text = tray.Lessons.Unreadable ? "Словарь не читается. Мы его не перезаписываем." :
                    words.Items.Count == 0 ? "Выученных слов пока нет." : "Правил: " + words.Items.Count;
            }, "Не удалось открыть список выученных слов.");
        }

        private sealed class KeyEditor
        {
            private sealed class Choice
            {
                internal int Value;
                internal string Title;
                public override string ToString() { return Title; }
            }

            private readonly ComboBox mods, keys, count;
            private readonly bool optional;

            internal KeyEditor(Control parent, string text, int y, bool optional, string name)
            {
                this.optional = optional;
                parent.Controls.Add(TextLabel(text, 16, y, 590, 24));
                mods = Box(parent, 16, y + 28, 186, name);
                keys = Box(parent, 213, y + 28, 180, text + " — клавиша");
                count = Box(parent, 404, y + 28, 210, text + " — число нажатий");
                var modifiers = new[] { "Без модификаторов", "Alt", "Ctrl", "Ctrl + Alt", "Shift", "Alt + Shift",
                    "Ctrl + Shift", "Ctrl + Alt + Shift", "Win", "Win + Alt", "Win + Ctrl", "Win + Ctrl + Alt",
                    "Win + Shift", "Win + Alt + Shift", "Win + Ctrl + Shift", "Win + Ctrl + Alt + Shift" };
                for (int i = 0; i < modifiers.Length; i++) Add(mods, i, modifiers[i]);
                if (optional) Add(keys, 0, "Не назначена");
                Add(keys, 0x20, "Пробел"); Add(keys, 0x2D, "Insert");
                for (int i = 0x70; i <= 0x87; i++) if (i != 0x7B) Add(keys, i, "F" + (i - 0x6F));
                for (int i = 0x41; i <= 0x5A; i++) Add(keys, i, ((char)i).ToString());
                for (int i = 0x30; i <= 0x39; i++) Add(keys, i, ((char)i).ToString());
                Add(count, 1, "Одно нажатие"); Add(count, 2, "Два нажатия"); Add(count, 3, "Три нажатия");
                keys.SelectedIndexChanged += (s, e) =>
                {
                    bool enabled = Selected(keys) != 0;
                    mods.Enabled = enabled; count.Enabled = enabled;
                };
            }

            internal Binding Read()
            {
                int key = Selected(keys);
                if (key == 0 && optional) return Binding.Make(0, 0);
                return Binding.Make(key, Selected(mods), Selected(count));
            }

            internal void ShowBinding(Binding b)
            {
                Select(mods, b.Modifiers); Select(keys, b.Key); Select(count, b.Count);
            }

            private static void Add(ComboBox box, int value, string title) { box.Items.Add(new Choice { Value = value, Title = title }); }
            private static int Selected(ComboBox box) { return ((Choice)box.SelectedItem).Value; }

            private static void Select(ComboBox box, int value)
            {
                for (int i = 0; i < box.Items.Count; i++)
                    if (((Choice)box.Items[i]).Value == value) { box.SelectedIndex = i; return; }
                box.SelectedIndex = 0;
            }

            private static ComboBox Box(Control parent, int x, int y, int width, string name)
            {
                var box = new ComboBox
                {
                    Location = new Point(x, y), Size = new Size(width, 31), DropDownStyle = ComboBoxStyle.DropDownList,
                    AccessibleName = name
                };
                parent.Controls.Add(box);
                return box;
            }
        }
    }
}
