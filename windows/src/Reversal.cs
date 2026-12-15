using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace YinYang
{
    // Одна отмена, 15 секунд и только то же поле. Держим направления
    // обратной замены и контрольную сумму, но не введённую строку.
    internal sealed class Reversal
    {
        internal const int Lifetime = 15000;
        private readonly Stopwatch age = new Stopwatch();
        private int pid, position;
        private IntPtr window, focus;
        private int[] element;
        private byte[] directions, fingerprint;
        private Lang originalLanguage;
        private bool repeated;

        internal int Length { get { return directions == null ? 0 : directions.Length; } }

        private static byte[] Hash(string text)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(Encoding.Unicode.GetBytes(text));
        }

        internal void Save(Target target, int[] id, int caret, Change change)
        {
            string from = change.Original, to = change.Replacement;
            if (from.Length != to.Length || (caret < 0 && (id == null || id.Length == 0))) return;
            var mask = new byte[to.Length];
            for (int i = 0; i < to.Length; i++)
            {
                if (to[i] == from[i]) continue;
                if (Converter.FlipChar(to[i], Lang.En) == from[i]) mask[i] = (byte)Lang.En;
                else if (Converter.FlipChar(to[i], Lang.Ru) == from[i]) mask[i] = (byte)Lang.Ru;
                else return;
            }
            fingerprint = Hash(to);
            originalLanguage = Converter.Other(change.Language);
            repeated = change.IsReversal;
            directions = mask;
            element = id;
            pid = target.ProcessId;
            window = target.Window;
            focus = target.Focus;
            position = caret;
            age.Restart();
        }

        internal bool Matches(Target target, int[] id, int caret)
        {
            if (directions == null || age.ElapsedMilliseconds >= Lifetime || pid != target.ProcessId ||
                window != target.Window || focus != target.Focus || position != caret) return false;
            return element == null ? id == null : id != null && id.SequenceEqual(element);
        }

        internal Change Restore(string current)
        {
            if (current == null || current.Length != Length || age.ElapsedMilliseconds >= Lifetime ||
                !Hash(current).SequenceEqual(fingerprint)) return null;
            var chars = current.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (directions[i] != 0) chars[i] = Converter.FlipChar(chars[i], (Lang)directions[i]);
            return new Change
            {
                Original = current, Replacement = new string(chars), Language = originalLanguage,
                IsReversal = true, SkipLesson = repeated
            };
        }
    }
}
