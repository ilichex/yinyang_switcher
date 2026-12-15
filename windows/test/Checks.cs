using System;
using System.Threading.Tasks;
using System.IO;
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
            Convert("Ник, ghbdtn как дела", "Ник, привет как дела", "manual whole phrase", false);
            Assert(Converter.Plan("ghbdtn hello ", false, automatic: true) == null, "automatic only on completed token");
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
            var pref = new Preferences();
            Assert(pref.Validate() && !pref.Auto && pref.AutoApps.Length == 0 && !pref.Learn, "auto and learning opt-in");
            string editor = @"C:\Test\Editor.exe";
            pref.Auto = true; pref.AutoApps = new[] { editor };
            Assert(pref.Validate() && pref.AllowsAuto(editor) && !pref.AllowsAuto(@"C:\Other\Editor.exe"), "exact allowlist");
            pref.Excluded = new[] { editor };
            Assert(pref.Validate() && !pref.AllowsAuto(editor) && pref.IsExcluded(editor), "exclusions override");
            Assert(!Binding.Make(0x41, 0).Allowed() && !Binding.Make(0x7B).Allowed() &&
                Binding.Make(0x72, 0, 3).Allowed(), "configurable Windows bindings");
            pref.ToggleAuto = pref.Correct;
            Assert(!pref.Validate(), "no duplicate bindings");
            StateFiles();
            using (var paused = new Automatic(new Lessons()))
            {
                paused.SetPause(TimeSpan.FromMinutes(10));
                Assert(paused.Paused, "scoped monitor pause");
                paused.SetPause(TimeSpan.Zero);
                Assert(!paused.Paused, "scoped monitor resume");
            }
            var boundary = new Boundary();
            Assert(!boundary.Observe("ghbdtn "), "ignore one-step paste with space");
            Assert(!boundary.Observe("ghbdtn") && boundary.Observe("ghbdtn "), "observe same token ending in one space");
            Assert(!boundary.Observe("other") && !boundary.Observe("ghbdtn "), "no previous match");
            Assert(!boundary.Observe("ghbdt") && boundary.Observe("ghbdtn "), "coalesced final letter and delimiter");
            Assert(!boundary.Observe("ghb") && !boundary.Observe("ghbdtn "), "large inserted suffix without a typing trace ignored");
            Assert(!boundary.Observe("ghbdtn") && !boundary.Observe("ghbdtn  "), "ignore repeated space");
            Assert(Converter.Plan("hello ", false, automatic: true) == null, "automatic keeps valid words");
            Assert(Converter.Plan("aquvy ", false, automatic: true) == null, "automatic never flips unknown");
            Assert(Converter.Plan("b ltkf ", false, automatic: true).Replacement == "и дела ", "automatic with context");
            Assert(Converter.Plan("ghbdtn ", false, learned: key => Decision.En, automatic: true) == null, "auto obeys learned word");
            Assert(Converter.Plan("приdtn", true).Replacement == "привет", "mixed-layout word");
            Assert(Converter.Plan("50,5:", true, layout: Lang.Ru).Replacement == "50,5^",
                "explicit punctuation following number");
            using (var spelling = new Spelling())
            {
                bool en = spelling.Known("language", Lang.En), ru = spelling.Known("проверить", Lang.Ru);
                Console.WriteLine("Optional system dictionaries: EN={0}, RU={1}", en, ru);
                Assert(Converter.Plan("ghbdtn", true, spelling.Known).Replacement == "привет", "system spelling path");
            }
        }

        private static void StateFiles()
        {
            string temp = Path.Combine(Path.GetTempPath(), "yy-state-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string appOne = @"C:\Demo\writer.exe", appTwo = @"C:\Demo\mail.exe";
                var settings = new Settings(Path.Combine(temp, "settings.json"));
                File.WriteAllText(Path.Combine(temp, "preferences.txt"), "2\r\n0\r\n");
                bool first, invalid;
                var p = settings.Load(out first, out invalid);
                Assert(!first && !invalid && p.Correct.Key == 0x78 && !p.FollowLayout, "preserve v0.1 settings");
                p.Correct = Binding.Make(0x74, 0, 3);
                p.Auto = true; p.AutoApps = new[] { appOne };
                p.Learn = true;
                settings.Save(p);
                var actual = settings.Load(out first, out invalid);
                Assert(!first && !invalid && actual.Correct.Count == 3 && actual.Correct.Key == 0x74 &&
                    actual.Learn && actual.AllowsAuto(appOne) && !actual.AllowsAuto(appTwo), "settings survive reload");
                string exported = Path.Combine(temp, "shared.json");
                Settings.Export(exported, actual);
                Assert(!Settings.ImportWindows(exported).Auto, "import cannot activate monitoring");
                string mac = Path.Combine(temp, "mac.plist"), summary;
                File.WriteAllText(mac, "<?xml version='1.0'?><!DOCTYPE plist SYSTEM 'https://unused.invalid/never'>" +
                    "<plist><dict><key>hotkeyKeys</key><array><integer>97</integer></array>" +
                    "<key>hotkeyCount</key><integer>2</integer><key>toggleOff</key><true/>" +
                    "<key>disabledApps</key><array><string>com.google.Chrome</string></array></dict></plist>");
                var imported = Settings.ImportMac(mac, actual, out summary);
                Assert(imported.Correct.Id == 0x75 && imported.Correct.Count == 2 && !imported.Auto &&
                    imported.ToggleAuto.Key == 0 && imported.Excluded.Length == 0 && summary.Contains("1"),
                    "bounded MAC plist mapping");
                string dict = Path.Combine(temp, "words.dat");
                var original = new Lessons(dict);
                var rule = Lessons.Candidate("ghbdtn", "привет");
                Assert(rule != null && Lessons.Candidate("id42", "шв42") == null &&
                    Lessons.Candidate("hello there", "руддщ еруку") == null, "learn only single manually corrected word");
                original.Vote(appOne, rule);
                Assert(original.Find(appOne, rule.Key) == Decision.Unknown, "one vote not learned");
                original.Vote(appOne, rule);
                var reload = new Lessons(dict);
                Assert(reload.Find(appOne, rule.Key) == Decision.Ru && reload.Find(appTwo, rule.Key) == Decision.Unknown &&
                    reload.List().Count == 1, "encrypted application-scoped rules");
                reload.Vote(appOne, rule.Opposite()); reload.Vote(appOne, rule.Opposite());
                Assert(reload.Find(appOne, rule.Key) == Decision.Leave, "conflicting votes do not autocorrect");
                reload.Remove(appOne, rule.Key);
                Assert(reload.List().Count == 0 && reload.Find(appOne, rule.Key) == Decision.Unknown, "forget word");
                reload.Clear();
                Assert(!File.Exists(dict), "clear dictionary");
                Assert(Updates.Find("[{\"tag_name\":\"v99.1.0\",\"draft\":false,\"prerelease\":false}," +
                    "{\"tag_name\":\"windows-v1.2.3\",\"draft\":false,\"prerelease\":false}," +
                    "{\"tag_name\":\"windows-v2.0.0\",\"draft\":false,\"prerelease\":true}]") ==
                    new Version(1, 2, 3), "stable windows updates only");
                Assert(Settings.Command(@"C:\My Tools\YinYang.exe") == "\"C:\\My Tools\\YinYang.exe\" --tray",
                    "safe quoted startup command");
            }
            finally { Directory.Delete(temp, true); }
        }

        private static async Task<Outcome> Apply(TextBoxBase box, Reversal previous = null, Reversal output = null,
            Preferences prefs = null, Lessons lessons = null)
        {
            box.FindForm().Activate();
            box.Focus();
            await Task.Delay(150);
            var target = new Target();
            Assert(target.Focus == box.Handle && target.Valid(), "fixture focus");
            Outcome result = await Task.Run(() => Correction.Run(target, false, previous, output, prefs, lessons));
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
                    string own = new Target().Path;
                    var blocked = new Preferences { Excluded = new[] { own } };
                    Assert(blocked.Validate() && await Apply(rich, prefs: blocked) == Outcome.Protected,
                        "user exclusion blocks manual correction");
                    string folder = Path.Combine(Path.GetTempPath(), "yy-learning-fixture-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(folder);
                    try
                    {
                        var learning = new Lessons(Path.Combine(folder, "rules.dat"));
                        var lp = new Preferences { Learn = true };
                        for (int i = 0; i < 2; i++)
                        {
                            box.Text = "ghbdtn"; box.SelectAll();
                            Assert(await Apply(box, prefs: lp, lessons: learning) == Outcome.Changed && box.Text == "привет",
                                "explicit correction is eligible for dictionary");
                        }
                        Assert(learning.Find(own, "ghbdtn") == Decision.Ru, "only correct target learns rule");
                        box.Text = "ghbdtn rfr ltkf"; box.SelectAll();
                        var saved = new Reversal();
                        Assert(await Apply(box, output: saved) == Outcome.Changed && box.Text == "привет как дела", "remember first field");
                        other.Text = "привет как дела"; other.Select(other.TextLength, 0);
                        Assert(await Apply(other, saved) == Outcome.Changed && other.Text == "привет как ltkf" &&
                            box.Text == "привет как дела", "undo never reused for similar text in other control");
                    }
                    finally { Directory.Delete(folder, true); }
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
                if (args.Length != 0 && args[0] == "settings") return SettingsChecks.Run();
                if (args.Length != 0 && args[0] == "native-auto") return NativeChecks.Run();
                if (args.Length != 0 && args[0] == "witness") return NativeChecks.Witness();
                if (args.Length != 0 && args[0] == "browser") return Browser.Run(args[1]);
                if (args.Length != 0 && args[0] == "auto") return AutomaticChecks.Run(args[1], true);
                if (args.Length != 0 && args[0] == "unlisted") return AutomaticChecks.Run(args[1], false);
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
