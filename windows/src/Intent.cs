using System;
using System.Security.Cryptography;
using System.Text;

namespace YinYang
{
    internal sealed class Boundary
    {
        private readonly byte[] salt = NewSalt();
        private byte[] prior;
        private DateTime time;
        internal const int Length = 125;
        internal static bool IsSpace(char c) { return c == ' ' || c == '\u00A0'; }

        private static byte[] NewSalt()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return bytes;
        }

        private byte[] LastToken(string context, bool completed, int omitEnd = 0)
        {
            if (String.IsNullOrEmpty(context)) return null;
            int n = context.Length - (completed ? 1 : 0);
            if (n <= 0 || Char.IsWhiteSpace(context[n - 1])) return null;
            int i = n - 1;
            while (i > 0 && !Char.IsWhiteSpace(context[i - 1]) && n - i <= 56) i--;
            if (n - i > 56 || i == 0 && context.Length >= Length) return null;
            int count = n - i - omitEnd;
            if (count < 1 || omitEnd != 0 && (count < 3 || !Char.IsLetter(context[n - 1]))) return null;
            using (var hmac = new HMACSHA256(salt))
                return hmac.ComputeHash(Encoding.Unicode.GetBytes(context.Substring(i, count)));
        }

        // Для автозамены нужно увидеть слово до пробела, затем тот же текст и один пробел.
        // В буфере между уведомлениями хранится только случайно ключованный отпечаток.
        internal bool Observe(string context)
        {
            if (String.IsNullOrEmpty(context)) { Reset(); return false; }
            if (IsSpace(context[context.Length - 1]))
            {
                byte[] candidate = LastToken(context, true);
                var age = DateTime.UtcNow - time;
                bool same = prior != null && candidate != null && age.TotalSeconds <= 5 && Equal(prior, candidate);
                // Веб-редактор может объединить уведомления о последней букве и о пробеле.
                // Допускаем одну добавленную букву лишь к виденному префиксу из трёх и более букв.
                if (!same && prior != null && age.TotalMilliseconds <= 520)
                {
                    byte[] prefix = LastToken(context, true, 1);
                    same = prefix != null && Equal(prior, prefix);
                }
                Reset();
                return same;
            }
            prior = LastToken(context, false);
            time = DateTime.UtcNow;
            return false;
        }

        private static bool Equal(byte[] a, byte[] b)
        {
            int diff = 0;
            for (int n = 0; n < a.Length; n++) diff |= a[n] ^ b[n];
            return diff == 0;
        }

        internal void Reset() { prior = null; time = default(DateTime); }
    }

    internal sealed class Intent : IDisposable
    {
        private readonly Reversal previous, output;
        private readonly Spelling spelling;
        private readonly Lessons lessons;
        private readonly Preferences prefs;
        private readonly string path;
        private readonly Boundary boundary;
        private readonly Func<bool> proceed;
        private readonly Lang layout;

        internal bool IsAutomatic { get { return boundary != null; } }
        internal Reversal Previous { get { return previous; } }

        internal Intent(Target target, string path, Preferences preferences, Lessons lessons, Reversal previous,
            Reversal output, Boundary boundary, Func<bool> proceed)
        {
            this.path = path;
            this.prefs = preferences;
            this.lessons = lessons;
            this.previous = previous;
            this.output = output;
            this.boundary = boundary;
            this.proceed = proceed;
            layout = Native.CurrentLanguage(target.Focus);
            spelling = new Spelling();
        }

        internal bool Current() { return proceed == null || proceed(); }

        internal Change Plan(string text, bool selected)
        {
            if (IsAutomatic && (selected || !boundary.Observe(text))) return null;
            if (IsAutomatic && layout == Lang.None) return null;
            Func<string, Decision> known = prefs != null && prefs.Learn && lessons != null ?
                (Func<string, Decision>)(key => lessons.Find(path, key)) : null;
            return Converter.Plan(text, selected, spelling.Known, layout, known, IsAutomatic);
        }

        internal void Mark(Target target, int[] id, int position, Change plan)
        {
            if (output != null) output.Save(target, id, position, plan);
        }

        internal void Succeeded(Change plan)
        {
            if (IsAutomatic || prefs == null || !prefs.Learn || lessons == null || plan.SkipLesson) return;
            try { lessons.Vote(path, Lessons.Candidate(plan.Original, plan.Replacement)); }
            catch (Exception) { /* Уже исправили текст. Ошибка словаря не повод повторять ввод. */ }
        }

        public void Dispose() { spelling.Dispose(); }
    }
}
