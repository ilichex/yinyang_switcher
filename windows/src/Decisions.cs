using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace YinYang
{
    internal enum Decision { Unknown, En, Ru, Leave }

    public sealed class VoteStats
    {
        public double En { get; set; }
        public double Ru { get; set; }
        public long Ticks { get; set; }

        internal VoteStats At(DateTime now)
        {
            double elapsed = Math.Max(0, now.Ticks - Ticks) / (double)TimeSpan.TicksPerDay;
            double multiplier = Math.Pow(0.5, elapsed / 180);
            return new VoteStats { En = En * multiplier, Ru = Ru * multiplier, Ticks = now.Ticks };
        }

        internal Decision Choice
        {
            get
            {
                const double threshold = 1.99;
                if (En >= threshold && Ru >= threshold && Math.Abs(En - Ru) < threshold) return Decision.Leave;
                if (En - Ru >= threshold) return Decision.En;
                if (Ru - En >= threshold) return Decision.Ru;
                return Decision.Unknown;
            }
        }
    }

    internal sealed class Lesson
    {
        internal readonly string Key;
        internal readonly Lang Choice;
        internal Lesson(string key, Lang choice) { Key = key; Choice = choice; }
        internal Lesson Opposite() { return new Lesson(Key, Converter.Other(Choice)); }
    }

    internal sealed class Lessons
    {
        private readonly object gate = new object();
        private readonly Func<DateTime> now;
        private readonly string file;
        private static readonly byte[] entropy = Encoding.ASCII.GetBytes("YinYang.Windows.Dictionary.v1");
        private static readonly Regex keyForm = new Regex(@"^[a-z\[\];'\.,\u0060]{1,48}$", RegexOptions.CultureInvariant);
        private const int Bytes = 1024 * 1024;
        private Dictionary<string, Dictionary<string, VoteStats>> table =
            new Dictionary<string, Dictionary<string, VoteStats>>(StringComparer.OrdinalIgnoreCase);
        private bool loaded, broken;

        internal sealed class Row
        {
            internal string Path, Key;
            internal Decision Choice;
            internal string DisplayWord()
            {
                return Choice == Decision.Ru ? Converter.Flip(Key, Lang.En) : Choice == Decision.Leave ?
                    Key + " / " + Converter.Flip(Key, Lang.En) : Key;
            }
        }

        internal Lessons(string file = null, Func<DateTime> now = null)
        {
            this.file = file ?? Path.Combine(Settings.Folder, "words.dat");
            this.now = now ?? (() => DateTime.UtcNow);
        }

        private static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = Bytes, RecursionLimit = 12 };
        }

        private void Load()
        {
            if (loaded) return;
            loaded = true;
            if (!File.Exists(file)) return;
            byte[] plain = null;
            try
            {
                plain = ProtectedData.Unprotect(Settings.ReadBounded(file, Bytes), entropy, DataProtectionScope.CurrentUser);
                var records = Json().Deserialize<Dictionary<string, Dictionary<string, VoteStats>>>(Encoding.UTF8.GetString(plain));
                foreach (var group in records.Take(200))
                {
                    if (Settings.PathOrNull(group.Key) == null || group.Value == null) continue;
                    var words = new Dictionary<string, VoteStats>(StringComparer.Ordinal);
                    foreach (var row in group.Value.Take(2000))
                    {
                        var v = row.Value;
                        if (keyForm.IsMatch(row.Key) && v != null && !Double.IsNaN(v.En) && !Double.IsNaN(v.Ru) &&
                            v.En >= 0 && v.En <= 30 && v.Ru >= 0 && v.Ru <= 30 && v.Ticks > 0) words[row.Key] = v;
                    }
                    table[group.Key] = words;
                }
            }
            catch (Exception) { broken = true; }
            finally { if (plain != null) Array.Clear(plain, 0, plain.Length); }
        }

        internal bool Unreadable { get { lock (gate) { Load(); return broken; } } }

        private void Save()
        {
            if (broken) throw new InvalidDataException("Словарь не читается. Не заменяем его без команды «Очистить словарь».");
            var plain = Encoding.UTF8.GetBytes(Json().Serialize(table));
            try { Settings.AtomicWrite(file, ProtectedData.Protect(plain, entropy, DataProtectionScope.CurrentUser)); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        internal Decision Find(string path, string key)
        {
            if (path == null || String.IsNullOrEmpty(key)) return Decision.Unknown;
            lock (gate)
            {
                Load();
                Dictionary<string, VoteStats> words;
                VoteStats votes;
                return table.TryGetValue(path, out words) && words.TryGetValue(key, out votes)
                    ? votes.At(now()).Choice : Decision.Unknown;
            }
        }

        internal static Lesson Candidate(string original, string replacement)
        {
            string from = original.Trim(), to = replacement.Trim();
            Lang lang = Converter.Detect(to);
            Lang source = Converter.Detect(from);
            if (lang == Lang.None || source != Converter.Other(lang) || from.Length > 48 || !from.All(Char.IsLetter) ||
                !to.All(Char.IsLetter) || Converter.Flip(from, source) != to) return null;
            string key = source == Lang.En ? from.ToLowerInvariant() : to.ToLowerInvariant();
            return keyForm.IsMatch(key) ? new Lesson(key, lang) : null;
        }

        internal void Vote(string path, Lesson rule)
        {
            if (Settings.PathOrNull(path) == null || rule == null || !keyForm.IsMatch(rule.Key) || rule.Choice == Lang.None) return;
            lock (gate)
            {
                Load();
                if (broken) return;
                Dictionary<string, VoteStats> words;
                if (!table.TryGetValue(path, out words))
                {
                    if (table.Count >= 100) return;
                    table[path] = words = new Dictionary<string, VoteStats>(StringComparer.Ordinal);
                }
                VoteStats votes;
                DateTime instant = now();
                if (!words.TryGetValue(rule.Key, out votes) && words.Count >= 600) return;
                votes = votes == null ? new VoteStats { Ticks = instant.Ticks } : votes.At(instant);
                if (rule.Choice == Lang.Ru) votes.Ru = Math.Min(30, votes.Ru + 1);
                else votes.En = Math.Min(30, votes.En + 1);
                words[rule.Key] = votes;
                Save();
            }
        }

        internal List<Row> List()
        {
            lock (gate)
            {
                Load();
                DateTime stamp = now();
                return table.SelectMany(app => app.Value.Select(w =>
                    new Row { Path = app.Key, Key = w.Key, Choice = w.Value.At(stamp).Choice }))
                    .Where(w => w.Choice != Decision.Unknown).OrderBy(w => Path.GetFileName(w.Path)).ThenBy(w => w.Key).ToList();
            }
        }

        internal void Remove(string path, string key)
        {
            lock (gate)
            {
                Load();
                Dictionary<string, VoteStats> words;
                if (table.TryGetValue(path, out words) && words.Remove(key))
                {
                    if (words.Count == 0) table.Remove(path);
                    Save();
                }
            }
        }

        internal void Clear()
        {
            lock (gate)
            {
                if (File.Exists(file)) File.Delete(file);
                table.Clear();
                broken = false;
                loaded = true;
            }
        }
    }
}
