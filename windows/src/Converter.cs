using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace YinYang
{
    internal enum Lang { None, En, Ru }

    internal sealed class Change
    {
        public int Start;
        public string Original, Replacement;
        public Lang Language;
        public bool IsReversal, SkipLesson;
    }

    // Индексы UTF-16, как в Win32. Ни текст, ни историю исправлений не сохраняем.
    internal static class Converter
    {
        public const int Limit = 8192;
        public const int Context = 180;

        // Клавиатуры Windows: «США» и «Русская» (не фонетическая и не Apple).
        private const string En = "\u0060qwertyuiop[]asdfghjkl;'zxcvbnm,./~QWERTYUIOP{}ASDFGHJKL:\"ZXCVBNM<>?@#$^&|";
        private const string Ru = "ёйцукенгшщзхъфывапролджэячсмитьбю.ЁЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭЯЧСМИТЬБЮ,\"№;:?/";
        private static readonly HashSet<string> russian = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> english = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex words = new Regex(@"\S+", RegexOptions.CultureInvariant);

        static Converter()
        {
            if (En.Length != Ru.Length) throw new InvalidDataException("Проверьте таблицу клавиатуры");
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Words"))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                Add(russian, reader.ReadLine());
                Add(english, reader.ReadLine());
                Add(english, reader.ReadLine());
            }
            Add(russian, "тест тесты кино мир клуб письмо почта доброе утро вечер всем здравствуйте приветствую добрый приветик новый текст русский раскладка пример проверка встреча встречу отправил документ браузер договорились связь почту ответ спасибо пожалуйста здравствуй созвон сегодня дом кот ёлка люблю ждём будем почему вопрос обещаю файл пароль сайт");
            Add(english, "world windows test tests testing mail example message email russian english meeting morning evening friend dear yes language keyboard layout welcome address today tomorrow browser text document file project password team thanks");
        }

        private static void Add(HashSet<string> list, string line)
        {
            if (String.IsNullOrWhiteSpace(line)) throw new InvalidDataException("Пустой словарь");
            foreach (string value in Regex.Split(line.Trim(), @"\s+")) list.Add(value);
        }

        internal static Lang Detect(string s)
        {
            bool ru = false, en = false;
            foreach (char c in s)
            {
                if (c >= 'а' && c <= 'я' || c >= 'А' && c <= 'Я' || c == 'ё' || c == 'Ё') ru = true;
                else if (c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z') en = true;
                else if (Char.IsLetter(c)) return Lang.None;
            }
            return ru == en ? Lang.None : ru ? Lang.Ru : Lang.En;
        }

        internal static Lang Other(Lang lang)
        {
            return lang == Lang.En ? Lang.Ru : lang == Lang.Ru ? Lang.En : Lang.None;
        }

        internal static char FlipChar(char value, Lang from)
        {
            if (from == Lang.None) return value;
            int i = (from == Lang.En ? En : Ru).IndexOf(value);
            return i < 0 ? value : (from == Lang.En ? Ru : En)[i];
        }

        internal static string Flip(string source, Lang from)
        {
            var result = source.ToCharArray();
            for (int n = 0; n < result.Length; n++) result[n] = FlipChar(result[n], from);
            return new string(result);
        }

        private static bool Guarded(string word)
        {
            if (word.Length > 90 || word.StartsWith("-", StringComparison.Ordinal)) return true;
            bool lower = false;
            for (int i = 0; i < word.Length; i++)
            {
                char c = word[i];
                if ("_/@=$\\+".IndexOf(c) >= 0 || Char.IsDigit(c) || (lower && Char.IsUpper(c))) return true;
                if (c == '.' && i > 0 && i < word.Length - 1 && Char.IsLetter(word[i - 1]) &&
                    Char.IsLetter(word[i + 1])) return true;
                lower = Char.IsLower(c);
            }
            return false;
        }

        private static int Score(string word, Lang lang, Func<string, Lang, bool> spell)
        {
            int a = 0, b = word.Length;
            while (a < b && !Char.IsLetter(word[a])) a++;
            while (b > a && !Char.IsLetter(word[b-1])) b--;
            if (a == b) return 0;
            string text = word.Substring(a, b-a);
            if ((lang == Lang.Ru ? russian : english).Contains(text)) return 2;
            if (text.Length < 3 || spell == null || Detect(text) != lang) return 0;
            foreach (char c in text) if (!Char.IsLetter(c)) return 0;
            return spell(text.ToLowerInvariant(), lang) ? 1 : 0;
        }

        private sealed class Token
        {
            public int Index;
            public string Original, Manual, Smart;
            public bool Pending;
            public Lang From, Result;
        }

        private static bool Paired(char first, char last)
        {
            const string open = "\"'«“„‘([{";
            const string close = "\"'»””’)]}";
            int i = open.IndexOf(first);
            return i >= 0 && close[i] == last;
        }

        private static string Symbols(string token, Lang source)
        {
            if (source == Lang.None || token.AnyLetter()) return token;
            int boundary = 0;
            if (token.IndexOfAny("0123456789".ToCharArray()) >= 0)
            {
                while (boundary < token.Length && (Char.IsNumber(token[boundary]) || ".,+-−".IndexOf(token[boundary]) >= 0)) boundary++;
                if (boundary == 0) return token;
                for (int i = boundary; i < token.Length; i++) if (Char.IsNumber(token[i])) return token;
            }
            return token.Substring(0, boundary) + Flip(token.Substring(boundary), source);
        }

        private static bool AnyLetter(this string s)
        {
            foreach (char c in s) if (Char.IsLetter(c)) return true;
            return false;
        }

        private static string Key(string body, Lang source)
        {
            var lower = body.ToLowerInvariant();
            return source == Lang.Ru ? Flip(lower, Lang.Ru) : lower;
        }

        private static Token Examine(Match match, Func<string, Lang, bool> spell, Func<string, Decision> learned,
            Lang layout, bool automatic)
        {
            string s = match.Value;
            var t = new Token { Index = match.Index, Original = s, Manual = s, Smart = s };
            Lang from = t.From = Detect(s);
            if (from == Lang.None)
            {
                if (!s.AnyLetter())
                {
                    if (!automatic) t.Manual = Symbols(s, layout);
                    t.From = layout;
                    return t;
                }
                if (Guarded(s)) return t;
                bool hasRu = false, hasEn = false;
                foreach (char c in s)
                {
                    if (!Char.IsLetter(c)) continue;
                    Lang letter = Detect(c.ToString());
                    if (letter == Lang.None) return t;
                    hasRu |= letter == Lang.Ru;
                    hasEn |= letter == Lang.En;
                }
                if (!hasRu || !hasEn) return t;
                string en = Flip(s, Lang.Ru), ru = Flip(s, Lang.En);
                int a = Score(en, Lang.En, spell), b = Score(ru, Lang.Ru, spell);
                if (a == b) return t;
                t.Result = a > b ? Lang.En : Lang.Ru;
                t.From = Other(t.Result);
                t.Smart = t.Manual = a > b ? en : ru;
                return t;
            }
            if (Guarded(s)) return t;
            Lang to = Other(from);
            int start = 0, end = s.Length;
            // Парные кавычки и скобки и завершающее оформление оставляем на месте.
            while (end > start + 1 && "!?…»”)]}".IndexOf(s[end - 1]) >= 0 && !Paired(s[start], s[end - 1])) end--;
            while (end > start + 2 && Paired(s[start], s[end - 1])) { start++; end--; }
            string body = s.Substring(start, end - start);
            string prefix = s.Substring(0, start), suffix = s.Substring(end);
            string flipped = Flip(body, from);
            int keep = Score(body, from, spell), change = Score(flipped, to, spell);
            if (keep > 0) t.Result = from;
            Decision preference = learned == null ? Decision.Unknown : learned(Key(body, from));
            if (automatic && (keep > 0 || preference == Decision.Leave ||
                preference == (from == Lang.En ? Decision.En : Decision.Ru))) return t;
            if (preference == (to == Lang.En ? Decision.En : Decision.Ru) && keep == 0) change = 3;
            if (change == 0)
            {
                // «ghbdtn,» → «привет,», но «rke,» → «клуб».
                for (int n = 1; n <= 3 && body.Length > n; n++)
                {
                    if (Char.IsLetterOrDigit(body[body.Length - n])) break;
                    string head = body.Substring(0, body.Length - n);
                    string corrected = Flip(head, from);
                    int candidate = Score(corrected, to, spell);
                    if (candidate == 0 && n < 3 && !Char.IsLetterOrDigit(head[head.Length - 1])) continue;
                    if (candidate > 0 || keep > 0 || ".,;:".IndexOf(body[body.Length-1]) >= 0)
                    {
                        flipped = corrected + body.Substring(body.Length - n);
                        change = candidate;
                        break;
                    }
                }
            }
            t.Manual = prefix + flipped + suffix;
            if (change > keep)
            {
                t.Smart = t.Manual;
                t.Result = to;
                t.Pending = body.Length == 1;
            }
            else if (keep == 0 && change == 0 && body.Length > 2)
            {
                string last = Flip(body.Substring(body.Length - 1), from);
                string head = body.Substring(0, body.Length - 1);
                if (Char.IsLetter(body[body.Length-1]) && Char.IsPunctuation(last[0]) && Score(head, from, spell) > 0)
                {
                    t.Smart = prefix + head + last + suffix;
                    t.Result = from;
                }
            }
            return t;
        }

        // Для выделения — умная замена или инверсия целиком. Без выделения меняем
        // только ошибочный хвост текущей строки, не затрагивая начало документа.
        internal static Change Plan(string text, bool selected, Func<string, Lang, bool> spell = null,
            Lang layout = Lang.None, Func<string, Decision> learned = null, bool automatic = false)
        {
            if (String.IsNullOrWhiteSpace(text) || text.Length > Limit || text.IndexOf('\0') >= 0 ||
                automatic && (selected || !Boundary.IsSpace(text[text.Length - 1]))) return null;
            int offset = 0;
            if (!selected)
            {
                offset = Math.Max(text.LastIndexOf('\n'), text.LastIndexOf('\r')) + 1;
                if (offset == 0 && text.Length >= Context)
                {
                    offset = text.Length - Context;
                    while (offset < text.Length && !Char.IsWhiteSpace(text[offset])) offset++;
                }
                text = text.Substring(offset);
            }
            var tokens = new List<Token>();
            var matches = words.Matches(text);
            int first = selected ? 0 : Math.Max(0, matches.Count - 4);
            for (int i = first; i < matches.Count; i++) tokens.Add(Examine(matches[i], spell, learned, layout, automatic));
            if (tokens.Count == 0) return null;
            Token last = tokens[tokens.Count - 1];
            if (automatic && last.Manual == last.Original && last.Smart == last.Original) return null;
            foreach (var t in tokens)
            {
                if (!t.Pending) continue;
                int index = tokens.IndexOf(t);
                Token next = index + 1 < tokens.Count ? tokens[index + 1] : null;
                Token previous = index > 0 ? tokens[index - 1] : null;
                bool aligns = (next != null && !next.Pending && next.Result == t.Result)
                    || (next == null && previous != null && !previous.Pending && previous.Result == t.Result);
                if (!aligns) { t.Smart = t.Original; t.Result = t.From; }
            }
            bool smart = automatic ? last.Smart != last.Original : tokens.Exists(t => t.Smart != t.Original);
            if (automatic && !smart) return null;
            int begin = 0;
            if (!selected)
            {
                // Пробелы уже введены: заменяем вместе с ними, чтобы курсор
                // остался после слова И пробела, а не между ними.
                int i = tokens.Count - 1;
                if (smart && !automatic) i = tokens.FindIndex(t => t.Smart != t.Original);
                else if (smart) while (i > 0 && tokens[i - 1].Smart != tokens[i - 1].Original) i--;
                begin = tokens[i].Index;
            }
            var result = new StringBuilder();
            int pos = begin;
            Lang target = Lang.None;
            foreach (Token t in tokens)
            {
                if (t.Index < begin) continue;
                string output = smart ? t.Smart : t.Manual;
                result.Append(text, pos, t.Index - pos).Append(output);
                pos = t.Index + t.Original.Length;
                if (smart && t.Result != Lang.None) target = t.Result;
                else if (output != t.Original) target = Other(t.From);
            }
            result.Append(text, pos, text.Length - pos);
            string original = text.Substring(begin), replacement = result.ToString();
            if (original == replacement) return null;
            return new Change { Start = offset + begin, Original = original, Replacement = replacement, Language = target };
        }
    }
}
