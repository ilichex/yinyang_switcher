using System;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YinYang
{
    internal static class Checks
    {
        private static int count;

        internal static void Assert(bool ok, string scenario)
        {
            if (!ok) throw new Exception("FAIL: " + scenario);
            Console.WriteLine("OK " + (++count) + " " + scenario);
        }

        private static void Convert(string original, string expected, string scenario, bool selected = true)
        {
            var c = Converter.Plan(original, selected);
            string actual = original;
            if (c != null)
            {
                Assert(c.Original == original.Substring(c.Start, c.Original.Length), scenario + "-range");
                actual = original.Remove(c.Start, c.Original.Length).Insert(c.Start, c.Replacement);
            }
            Assert(actual == expected, scenario);
        }

        private static void Core()
        {
            Convert("ghbdtn rfr ltkf", "привет как дела", "ru phrase");
            Convert("руддщ цщкдв", "hello world", "en phrase");
            Convert("Hello, ghbdtn!", "Hello, привет!", "mixed phrase");
            Convert("Ghbdtn, Vbh!", "Привет, Мир!", "preserve caps and commas");
            Convert("b ltkf", "и дела", "pending token");
            Convert("GHBDTN", "ПРИВЕТ", "upper");
            Convert("«ghbdtn»", "«привет»", "paired");
            Convert("(руддщ)", "(hello)", "round");
            Convert("\u0060krf", "ёлка", "windows yo");
            Convert("тестж", "тест;", "semicolon");
            Convert("rke,", "клуб", "letter keys on punctuation");
            Convert("вопрос   ghbdtn \t rfr\r\nltkf", "вопрос   привет \t как\r\nдела", "spacing");
            Convert("ghbdtn 🙂", "привет 🙂", "emoji");
            Convert("hello", "руддщ", "explicit inverse");
            Convert("Запись: ghbdtn rfr ltkf", "Запись: привет как дела", "tail", false);
            Convert("я иду в rbyj    ", "я иду в кино    ", "tail spaces", false);
            Convert("Я тут\r\nруддщ", "Я тут\r\nhello", "new line", false);
            Convert("начало hello", "начало руддщ", "last invert", false);
            Convert("привет test@example.org", "привет test@example.org", "email guarded", false);
            Convert("ghbdtn https://example.net test@example.org fooBar snake_case --help 08:15 10,5", "привет https://example.net test@example.org fooBar snake_case --help 08:15 10,5", "technical");
            Convert("C:\\Windows\\System32", "C:\\Windows\\System32", "path");
            Convert("примерExample", "примерExample", "mixed letters");
            Convert("   ", "   ", "empty");
            Convert(new string('s', 8193), new string('s', 8193), "maximum");
            Assert(!Native.SafeKeys("a\tb") && !Native.SafeKeys("a\rb") && !Native.SafeKeys("a\nb"), "no navigation input");
            Assert(Target.Excluded("mstsc") && Target.Excluded("KeePassXC") && Target.Excluded("WindowsTerminal"), "unsupported applications");
            Assert(!Target.Excluded("winword") && !Target.Excluded("chrome") && !Target.Excluded("outlook"), "supported applications");
            Assert(Converter.Flip("ЁёЪъХхЖжЭэБбЮю", Lang.Ru) == "~\u0060}]{[:;\"'<,>.", "windows symbols");
            Assert(Converter.Flip("ёЁ@#%^&", Lang.En) == "ёЁ\"№%:?", "shifted numbers");
            using (var spelling = new Spelling())
            {
                bool en = spelling.Known("language", Lang.En), ru = spelling.Known("проверить", Lang.Ru);
                Console.WriteLine("Optional system dictionaries: EN={0}, RU={1}", en, ru);
                Assert(Converter.Plan("ghbdtn", true, spelling.Known).Replacement == "привет", "system spelling path");
            }
        }

        private static async Task<Outcome> Apply(TextBoxBase box, Reversal previous = null, Reversal output = null)
        {
            box.FindForm().Activate();
            box.Focus();
            await Task.Delay(150);
            var target = new Target();
            Assert(target.Focus == box.Handle && target.Valid(), "fixture focus");
            Outcome result = await Task.Run(() => Correction.Run(target, false, previous, output));
            await Task.Delay(180);
            Console.WriteLine("UI result: " + result);
            return result;
        }

        private static int Desktop()
        {
            int code = 1;
            var form = new Form { Text = "YinYang · isolated fixture", Width = 480, Height = 350 };
            var box = new TextBox { Dock = DockStyle.Top, Width = 450 };
            var other = new TextBox { Dock = DockStyle.Bottom };
            var rich = new RichTextBox { Dock = DockStyle.Fill };
            form.Controls.AddRange(new Control[] { rich, box, other });
            form.Shown += async delegate
            {
                try
                {
                    box.Text = "До ghbdtn после"; box.Select(3, 6);
                    Assert(await Apply(box) == Outcome.Changed && box.Text == "До привет после", "edit selection");
                    box.Undo();
                    Assert(box.Text == "До ghbdtn после", "edit undo");
                    box.Text = "Hello, ghbdtn rfr ltkf"; box.SelectAll();
                    var undo = new Reversal();
                    Assert(await Apply(box, null, undo) == Outcome.Changed && box.Text == "Hello, привет как дела", "phrase selection");
                    Assert(undo.Restore("Hello, привет как мама") == null, "changed text invalidates undo");
                    Assert(await Apply(box, undo) == Outcome.Changed && box.Text == "Hello, ghbdtn rfr ltkf", "repeat hotkey undo");
                    box.Text = "До руддщ"; box.Select(box.TextLength, 0);
                    Assert(await Apply(box) == Outcome.Changed && box.Text == "До hello", "edit caret");
                    box.Text = "До ghbdtn  "; box.Select(box.TextLength, 0);
                    Assert(await Apply(box) == Outcome.Changed && box.Text == "До привет  " &&
                        box.SelectionStart == box.TextLength, "preserve spaces and caret");
                    box.Multiline = true;
                    box.Text = "До ghbdtn\r\nrfr после"; box.Select(3, 11);
                    Assert(await Apply(box) == Outcome.Changed && box.Text == "До привет\r\nкак после", "edit multiline");
                    box.Multiline = false;
                    box.Text = "ghbdtn"; box.ReadOnly = true; box.SelectAll();
                    Assert(await Apply(box) == Outcome.Protected && box.Text == "ghbdtn", "edit readonly");
                    box.ReadOnly = false;
                    box.PasswordChar = '*'; box.SelectAll();
                    Assert(await Apply(box) == Outcome.Protected && box.Text == "ghbdtn", "edit password");
                    box.PasswordChar = '\0'; box.SelectAll(); box.Focus();
                    var old = new Target(); other.Focus();
                    Assert(await Task.Run(() => Correction.Run(old, false)) == Outcome.FocusMoved &&
                        box.Text == "ghbdtn" && other.Text == "", "moved focus");
                    rich.Text = "До ghbdtn после"; rich.Select(3, 6);
                    Assert(await Apply(rich) == Outcome.Changed && rich.Text == "До привет после", "rich editor");
                    code = 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
                finally { form.Close(); }
            };
            Application.Run(form);
            return code;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                if (args.Length != 0 && args[0] == "desktop") return Desktop();
                if (args.Length != 0 && args[0] == "browser") return Browser.Run(args[1]);
                Core();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message);
                return 1;
            }
        }
    }
}
