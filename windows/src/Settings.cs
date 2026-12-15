using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using System.Xml;
using Microsoft.Win32;

namespace YinYang
{
    public sealed class Binding
    {
        public int Key { get; set; }
        public int Modifiers { get; set; }
        public int Count { get; set; }

        internal int Id { get { return Key + (Modifiers << 8); } }

        internal static Binding Make(int key, int mods = 3, int count = 1)
        {
            return new Binding { Key = key, Modifiers = mods, Count = count };
        }

        internal bool Allowed()
        {
            if (Key == 0) return Modifiers == 0 && Count == 1;
            if (Modifiers < 0 || Modifiers > 15 || Count < 1 || Count > 3) return false;
            if (Key == 0x7B || Key == 0x73 && (Modifiers & 1) != 0) return false; // F12; Alt+F4.
            if (Key >= 0x70 && Key <= 0x87) return true;
            if ((Modifiers & 11) == 0) return false;
            return Key == 0x20 || Key == 0x2D || Key >= 0x30 && Key <= 0x39 || Key >= 0x41 && Key <= 0x5A;
        }

        public override string ToString()
        {
            if (Key == 0) return "Не назначено";
            var components = new List<string>();
            if ((Modifiers & 2) != 0) components.Add("Ctrl");
            if ((Modifiers & 1) != 0) components.Add("Alt");
            if ((Modifiers & 4) != 0) components.Add("Shift");
            if ((Modifiers & 8) != 0) components.Add("Win");
            components.Add(Key == 0x20 ? "Пробел" : Key == 0x2D ? "Insert" : ((Keys)Key).ToString());
            return String.Join(" + ", components) + (Count == 1 ? "" : " ×" + Count);
        }
    }

    public sealed class Preferences
    {
        public int Format { get; set; }
        public Binding Correct { get; set; }
        public Binding ToggleAuto { get; set; }
        public Binding LayoutKey { get; set; }
        public bool Auto { get; set; }
        public bool FollowLayout { get; set; }
        public bool Learn { get; set; }
        public bool UpdateNotices { get; set; }
        public string[] Excluded { get; set; }
        public string[] AutoApps { get; set; }

        public Preferences()
        {
            Format = 1;
            Correct = Binding.Make(0x20);
            ToggleAuto = Binding.Make(0x59);
            LayoutKey = Binding.Make(0, 0);
            FollowLayout = true;
            Excluded = new string[0];
            AutoApps = new string[0];
        }

        private static string[] Paths(string[] paths)
        {
            var clean = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in (paths ?? new string[0]).Take(200))
            {
                string p = Settings.PathOrNull(raw);
                if (p != null) clean.Add(p);
            }
            return clean.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal bool Validate()
        {
            if (Format != 1 || Correct == null || Correct.Key == 0 || ToggleAuto == null || LayoutKey == null ||
                !Correct.Allowed() || !ToggleAuto.Allowed() || !LayoutKey.Allowed()) return false;
            var bindings = new[] { Correct, ToggleAuto, LayoutKey }.Where(b => b.Key != 0).ToArray();
            if (bindings.Select(b => b.Id).Distinct().Count() != bindings.Length) return false;
            Excluded = Paths(Excluded);
            AutoApps = Paths(AutoApps).Where(p => !Excluded.Contains(p, StringComparer.OrdinalIgnoreCase)).ToArray();
            return true;
        }

        internal bool IsExcluded(string path)
        {
            return path != null && Excluded.Contains(path, StringComparer.OrdinalIgnoreCase);
        }

        internal bool AllowsAuto(string path)
        {
            return Auto && path != null && AutoApps.Contains(path, StringComparer.OrdinalIgnoreCase) && !IsExcluded(path);
        }
    }

    internal sealed class Settings
    {
        internal static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YinYang");
        private const int MaxBytes = 256 * 1024;
        private readonly string file;
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "YinYang.Windows";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal Settings(string filePath = null) { file = filePath ?? Path.Combine(Folder, "settings.json"); }

        private static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaxBytes, RecursionLimit = 12 };
        }

        internal static string PathOrNull(string path)
        {
            // Сопоставляем разрешения по точному локальному пути exe, не по имени.
            if (String.IsNullOrWhiteSpace(path) || path.Length > 1024 || path.Length < 4 ||
                !Char.IsLetter(path[0]) || path[1] != ':' || path[2] != '\\') return null;
            try
            {
                string full = Path.GetFullPath(path);
                if (!String.Equals(Path.GetExtension(full), ".exe", StringComparison.OrdinalIgnoreCase) ||
                    Target.Excluded(Path.GetFileNameWithoutExtension(full))) return null;
                return full;
            }
            catch (Exception) { return null; }
        }

        internal static byte[] ReadBounded(string path, int maxBytes)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long length = stream.Length;
                if (length > maxBytes || length == 0) throw new InvalidDataException("Пустой или слишком большой файл.");
                var data = new byte[(int)length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = stream.Read(data, read, data.Length - read);
                    if (n == 0) throw new InvalidDataException("Файл изменился при чтении.");
                    read += n;
                }
                if (stream.ReadByte() != -1) throw new InvalidDataException("Файл изменился при чтении.");
                return data;
            }
        }

        internal static void AtomicWrite(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static Preferences Parse(string input)
        {
            var json = Json();
            var header = json.Deserialize<Dictionary<string, object>>(input);
            object version;
            if (header == null || !header.TryGetValue("Format", out version) || !(version is int) || (int)version != 1)
                throw new InvalidDataException("Это не файл настроек YinYang для Windows.");
            Preferences p = json.Deserialize<Preferences>(input);
            if (p == null || !p.Validate()) throw new InvalidDataException("Неверные настройки или повторяющиеся клавиши.");
            return p;
        }

        internal static Preferences Copy(Preferences source)
        {
            return Parse(Json().Serialize(source));
        }

        internal Preferences Load(out bool defaults, out bool invalid)
        {
            defaults = !File.Exists(file);
            invalid = false;
            if (!defaults)
            {
                try { return Parse(Utf8.GetString(ReadBounded(file, MaxBytes))); }
                catch (Exception) { invalid = true; return new Preferences(); }
            }
            var p = new Preferences();
            // До версии 0.2 сохранялись только номер клавиши и смена языка.
            string old = Path.Combine(Path.GetDirectoryName(file), "preferences.txt");
            try
            {
                string[] lines = Utf8.GetString(ReadBounded(old, 64)).Split(new[] {'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
                int number;
                if (lines.Length == 2 && Int32.TryParse(lines[0], out number) && number >= 0 && number <= 2)
                {
                    p.Correct = Binding.Make(new[] {0x20, 0x77, 0x78}[number]);
                    p.FollowLayout = lines[1] == "1";
                    defaults = false;
                }
            }
            catch (Exception) { }
            return p;
        }

        internal void Save(Preferences p)
        {
            if (!p.Validate()) throw new InvalidDataException("Проверь сочетания и список приложений.");
            AtomicWrite(file, Utf8.GetBytes(Json().Serialize(p)));
        }

        internal static void Export(string path, Preferences p)
        {
            AtomicWrite(path, Utf8.GetBytes(Json().Serialize(p)));
        }

        internal static Preferences ImportWindows(string path)
        {
            var p = Parse(Utf8.GetString(ReadBounded(path, MaxBytes)));
            // Импорт файла сам по себе не даёт разрешения на автоисправление.
            p.Auto = false;
            return p;
        }

        // XML, экспортированный штатным defaults. Внешние сущности не разрешаем.
        internal static Preferences ImportMac(string path, Preferences baseline, out string report)
        {
            var p = Copy(baseline);
            byte[] data = ReadBounded(path, MaxBytes);
            var xml = new XmlDocument { XmlResolver = null };
            using (var input = new MemoryStream(data))
            using (var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                MaxCharactersInDocument = MaxBytes
            })) xml.Load(reader);
            var dict = xml.SelectSingleNode("/plist/dict");
            if (dict == null || dict.ChildNodes.Count > 250) throw new InvalidDataException("Нужен XML plist YinYang.");
            var values = new Dictionary<string, XmlNode>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < dict.ChildNodes.Count; i += 2)
            {
                var key = dict.ChildNodes[i];
                if (key.Name != "key") throw new InvalidDataException("Неверные поля plist.");
                values[key.InnerText] = dict.ChildNodes[i + 1];
            }
            var expected = new[] {"enabled", "hotkeyKeys", "hotkeyCount", "hotkey", "toggleKey", "toggleModifiers",
                "toggleOff", "disabledApps", "globeSwitch", "autoUpdate", "loginItemConfigured"};
            if (!expected.Any(values.ContainsKey)) throw new InvalidDataException("В файле не найдены настройки YinYang.");
            int count = Integer(values, "hotkeyCount", 1);
            if (count < 1 || count > 3) count = 1;
            bool exact;
            XmlNode keys;
            if (values.TryGetValue("hotkeyKeys", out keys) && keys.Name == "array" && keys.ChildNodes.Count == 1)
            {
                int code;
                exact = Int32.TryParse(keys.FirstChild.InnerText, out code) && MacFunctionKey(code) != 0;
                p.Correct = exact ? Binding.Make(MacFunctionKey(code), 0, count) : Binding.Make(0x20, 3, count);
            }
            else
            {
                exact = false;
                p.Correct = Binding.Make(0x20, 3, count);
            }
            XmlNode off;
            if (values.TryGetValue("toggleOff", out off) && off.Name == "true") p.ToggleAuto = Binding.Make(0, 0);
            else
            {
                int code = MacFunctionKey(Integer(values, "toggleKey", -1));
                if (code == 0) code = MacLetterKey(Integer(values, "toggleKey", -1));
                int flags = Integer(values, "toggleModifiers", 0);
                int mods = ((flags & 0x20000) != 0 ? 4 : 0) | ((flags & 0x140000) != 0 ? 2 : 0) |
                    ((flags & 0x80000) != 0 ? 1 : 0);
                Binding b = Binding.Make(code, mods);
                p.ToggleAuto = code != 0 && b.Allowed() ? b : Binding.Make(0x59);
            }
            if (p.LayoutKey.Id == p.Correct.Id || p.LayoutKey.Id == p.ToggleAuto.Id) p.LayoutKey = Binding.Make(0, 0);
            if (p.ToggleAuto.Id == p.Correct.Id) p.ToggleAuto = Binding.Make(0, 0);
            p.Auto = false;
            int exclusions = values.ContainsKey("disabledApps") && values["disabledApps"].Name == "array" ?
                values["disabledApps"].ChildNodes.Count : 0;
            report = "Ручная команда: " + p.Correct + (exact ? "." : " (замена сочетания macOS).") +
                "\r\nАвтоисправление: " + p.ToggleAuto + ". Режим выключен до разрешения на Windows." +
                "\r\nИсключения macOS: " + exclusions + ". Нужно заново указать пути к exe." +
                "\r\nСловарь, fn, автозапуск и параметры обновлений macOS не импортируются.";
            if (!p.Validate()) throw new InvalidDataException("Сочетания не удалось сопоставить.");
            return p;
        }

        private static int Integer(Dictionary<string, XmlNode> d, string key, int fallback)
        {
            XmlNode v;
            int n;
            return d.TryGetValue(key, out v) && Int32.TryParse(v.InnerText, out n) ? n : fallback;
        }

        private static int MacFunctionKey(int code)
        {
            int[] codes = {122,120,99,118,96,97,98,100,101,109,103,-2,105,107,113,106,64,79,80,90};
            int i = Array.IndexOf(codes, code);
            if (code == 114) return 0x2D;
            return i < 0 ? 0 : 0x70 + i;
        }

        private static int MacLetterKey(int code)
        {
            int[] codes = {0,11,8,2,14,3,5,4,34,38,40,37,46,45,31,35,12,15,1,17,32,9,13,7,16,6};
            int i = Array.IndexOf(codes, code);
            return i >= 0 ? 0x41 + i : code == 49 ? 0x20 : 0;
        }

        internal static bool StartupEnabled(string executable)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && String.Equals(key.GetValue(RunName) as string, Command(executable), StringComparison.OrdinalIgnoreCase);
        }

        internal static string Command(string executable) { return "\"" + executable + "\" --tray"; }

        internal static void Startup(bool enabled, string executable)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(RunName, Command(executable), RegistryValueKind.String);
                else key.DeleteValue(RunName, false);
            }
        }
    }
}
