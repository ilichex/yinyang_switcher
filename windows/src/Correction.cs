using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using NativeUIA;

namespace YinYang
{
    internal enum Outcome { Changed, Unchanged, Unsupported, Protected, TooLong, FocusMoved, InputFailed, MultiLine }

    internal static class Correction
    {
        internal static Outcome Run(Target target, bool switchLayout, Reversal previous = null, Reversal output = null,
            Preferences prefs = null, Lessons lessons = null, Boundary boundary = null, Func<bool> proceed = null)
        {
            try
            {
                if (boundary == null ? !target.Ready() : !target.Valid()) return Outcome.FocusMoved;
                if (!target.Allowed()) return Outcome.Protected;
                string path = target.Path;
                if (path == null || prefs != null && prefs.IsExcluded(path) || boundary != null &&
                    (prefs == null || !prefs.AllowsAuto(path) || proceed == null || !proceed()))
                    return Outcome.Protected;
                string cls = Native.ClassName(target.Focus);
                Lang next;
                Outcome status;
                using (var intent = new Intent(target, path, prefs, lessons, previous, output, boundary, proceed))
                {
                    if (PlainEdit.Matches(cls))
                        status = PlainEdit.Correct(target, intent, out next);
                    else
                        status = AccessibleText.Correct(target, intent, out next);
                }
                if (status == Outcome.Changed && switchLayout && target.Valid() && (proceed == null || proceed()))
                    Native.ChangeLayout(target.Focus, next);
                return status;
            }
            // Окно закрылось, приложение не отвечает или отказало в доступе.
            // Не пытаемся обращаться по другому каналу после ошибки.
#if YY_TEST
            catch (Exception ex)
            {
                Console.WriteLine("Isolated diagnostic: " + ex.GetType().Name + Environment.NewLine + ex.StackTrace);
                return Outcome.Unsupported;
            }
#else
            catch (Exception) { return Outcome.Unsupported; }
#endif
        }
    }

    internal static class PlainEdit
    {
        private const uint GetLine = 0xC4, LineFromChar = 0xC9, LineIndex = 0xBB, LineLength = 0xC1;
        private const uint SetSelection = 0xB1, ReplaceSelection = 0xC2, GetPasswordChar = 0xD2;

        internal static bool Matches(string cls)
        {
            return cls == "Edit" || cls.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool Editable(IntPtr hwnd)
        {
            int style = Native.GetWindowLong(hwnd, -16);
            return style != 0 && (style & (0x20 | 0x800)) == 0 &&
                Native.Message(hwnd, GetPasswordChar, 0, IntPtr.Zero) == 0;
        }

        // Не считываем весь документ. Только строки выделения или одна строка курсора.
        private static string Read(IntPtr hwnd, int start, int end, bool automatic = false)
        {
            if (start < 0 || end < start || end - start > Converter.Limit || automatic && start != end) return null;
            bool selected = start != end;
            int first = Native.Message(hwnd, LineFromChar, start, IntPtr.Zero);
            int last = Native.Message(hwnd, LineFromChar, end, IntPtr.Zero);
            if (first < 0 || last < first || last - first > 256) return null;
            var text = new StringBuilder();
            IntPtr buf = Marshal.AllocHGlobal((Converter.Limit + 2) * 2);
            try
            {
                for (int line = first; line <= last; line++)
                {
                    int offset = Native.Message(hwnd, LineIndex, line, IntPtr.Zero);
                    int length = Native.Message(hwnd, LineLength, offset, IntPtr.Zero);
                    if (offset < 0 || length < 0 || length > (automatic ? Boundary.Length : Converter.Limit)) return null;
                    Marshal.WriteInt16(buf, (short)((automatic ? Boundary.Length : Converter.Limit) + 1));
                    if (Native.Message(hwnd, GetLine, line, buf) != length) return null;
                    int from = selected ? Math.Max(0, start - offset) : Math.Max(0, end - offset - Converter.Context);
                    int to = Math.Min(end - offset, length);
                    if (to < from) return null;
                    text.Append(Marshal.PtrToStringUni(IntPtr.Add(buf, from * 2), to - from));
                    if (line < last)
                    {
                        int gap = Native.Message(hwnd, LineIndex, line + 1, IntPtr.Zero) - offset - length;
                        if (gap == 2) text.Append("\r\n");
                        else if (gap != 0) return null;
                    }
                }
            }
            finally
            {
                for (int i = 0; i < (Converter.Limit + 2) * 2; i += 4) Marshal.WriteInt32(buf, i, 0);
                Marshal.FreeHGlobal(buf);
            }
            return selected && text.Length != end - start ? null : text.ToString();
        }

        internal static Outcome Correct(Target target, Intent intent, out Lang next)
        {
            next = Lang.None;
            IntPtr hwnd = target.Focus;
            if (!Editable(hwnd) || !intent.Current()) return Outcome.Protected;
            int start, end, a, b;
            Native.GetSelection(hwnd, out start, out end);
            int readFrom = start;
            Change plan = null;
            var previous = intent.Previous;
            if (intent.IsAutomatic && start != end) return Outcome.Unchanged;
            if (start == end && previous != null && previous.Matches(target, null, end))
            {
                int priorStart = end - previous.Length;
                plan = previous.Restore(Read(hwnd, priorStart, end));
                if (plan != null) readFrom = priorStart;
            }
            string original = plan == null ? Read(hwnd, start, end, intent.IsAutomatic) : plan.Original;
            if (original == null) return Outcome.TooLong;
            if (plan == null) plan = intent.Plan(original, start != end);
            if (plan == null) return Outcome.Unchanged;
            if (!target.Valid() || !Editable(hwnd) || !intent.Current()) return Outcome.FocusMoved;
            Native.GetSelection(hwnd, out a, out b);
            if (start != a || end != b || Read(hwnd, readFrom, b, intent.IsAutomatic) != original || !target.Valid() || !intent.Current()) return Outcome.FocusMoved;
            int from = end - original.Length + plan.Start;
            int to = from + plan.Original.Length;
            if (start != from || end != to) Native.Message(hwnd, SetSelection, from, new IntPtr(to));
            Native.GetSelection(hwnd, out a, out b);
            if (a != from || b != to || !target.Valid() || !Editable(hwnd) || !intent.Current()) return Outcome.FocusMoved;
            intent.Mark(target, null, from + plan.Replacement.Length, plan);
            IntPtr replacement = Marshal.StringToHGlobalUni(plan.Replacement);
            try { Native.Message(hwnd, ReplaceSelection, 1, replacement); }
            finally { Marshal.ZeroFreeGlobalAllocUnicode(replacement); }
            next = plan.Language;
            intent.Succeeded(plan);
            return Outcome.Changed;
        }
    }

    // Chromium, Edge, богатые редакторы и приложения с Windows UI Automation.
    // Нет подтверждения, что поле открыто для редактирования — ничего не посылаем.
    internal static class AccessibleText
    {
        private const int ControlEdit = 50004, ControlDocument = 50030;
        internal const int TextPatternId = 10014, ValuePatternId = 10002;
        private const int Secret = 30019, ReadOnly = 40015;
        private const TextPatternRangeEndpoint Start = (TextPatternRangeEndpoint)0;
        private const TextPatternRangeEndpoint End = (TextPatternRangeEndpoint)1;
        private const TextUnit Character = (TextUnit)0;

        internal static IUIAutomation Client()
        {
            var clsid = new Guid("E22AD333-B25F-460C-83D0-0581107395C9");
            return (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid));
        }

        internal static bool Editable(IUIAutomationElement element)
        {
            if (element == null || element.CurrentIsEnabled == 0 || element.CurrentHasKeyboardFocus == 0) return false;
            if (element.CurrentControlType != ControlEdit && element.CurrentControlType != ControlDocument) return false;
            object secret = element.GetCurrentPropertyValueEx(Secret, 1);
            return secret is bool && !(bool)secret;
        }

        internal static bool Readable(IUIAutomation client, IUIAutomationTextRange range, IUIAutomationElement field)
        {
            object readOnly = range.GetAttributeValue(ReadOnly);
            if (readOnly is bool && (bool)readOnly) return false;
            if (!(readOnly is bool) && (readOnly == null || client.CheckNotSupported(readOnly) == 0)) return false;
            var value = field.GetCurrentPattern(ValuePatternId) as IUIAutomationValuePattern;
            if (value != null) return value.CurrentIsReadOnly == 0;
            return readOnly is bool && !(bool)readOnly;
        }

        // Некоторые веб-провайдеры дают диапазон всего документа даже на текстовом поле.
        // Сначала проверяем ТОЛЬКО идентичность диапазона и ограничиваем его точным полем.
        // Вне поля не читаем даже пробный символ.
        internal static bool Within(IUIAutomation client, IUIAutomationElement field, IUIAutomationTextRange range)
        {
            var enclosing = range.GetEnclosingElement();
            IUIAutomationTreeWalker tree = null;
            for (int level = 0; enclosing != null && level < 9; level++)
            {
                if (enclosing.CurrentIsPassword != 0) return false;
                if (client.CompareElements(enclosing, field) != 0) return true;
                if (tree == null) tree = client.RawViewWalker;
                enclosing = tree.GetParentElement(enclosing);
            }
            return false;
        }

        internal static IUIAutomationTextRange Before(IUIAutomation client, IUIAutomationElement field,
            IUIAutomationTextRange caret, int characters)
        {
            var full = caret.Clone();
            int moved = Math.Abs(full.MoveEndpointByUnit(Start, Character, -characters));
            if (Within(client, field, full)) return full;
            int lo = 1, hi = moved - 1;
            var best = caret;
            while (lo <= hi)
            {
                int midpoint = (lo + hi) / 2;
                var slice = caret.Clone();
                slice.MoveEndpointByUnit(Start, Character, -midpoint);
                if (Within(client, field, slice)) { lo = midpoint + 1; best = slice; }
                else hi = midpoint - 1;
            }
            return best;
        }

        internal static IUIAutomationTextRange Selection(IUIAutomationTextPattern pattern)
        {
            var ranges = pattern.GetSelection();
            return ranges != null && ranges.Length == 1 ? ranges.GetElement(0) : null;
        }

        private static bool SameField(IUIAutomation client, IUIAutomationElement field, Target target)
        {
            if (!target.Valid()) return false;
            var now = client.GetFocusedElement();
            return Editable(now) && client.CompareElements(field, now) != 0;
        }

        private static bool SameRange(IUIAutomationTextRange a, IUIAutomationTextRange b)
        {
            return a != null && b != null && a.CompareEndpoints(Start, b, Start) == 0 &&
                a.CompareEndpoints(End, b, End) == 0;
        }

        internal static Outcome Correct(Target target, Intent intent, out Lang next)
        {
            next = Lang.None;
            var client = Client();
            // Chromium создаёт дерево доступности по первому запросу. До готовности
            // дерево может вернуть саму страницу вместо поля ввода. Проверяем
            // только метаданные, не читаем содержимое и не повторяем замену.
            if (!intent.IsAutomatic && Native.ClassName(target.Focus).StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal))
            {
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    if (!target.Valid()) return Outcome.FocusMoved;
                    try
                    {
                        var probe = client.GetFocusedElement();
                        if (probe != null && probe.CurrentIsPassword != 0) return Outcome.Protected;
                        if (attempt > 0 && Editable(probe) && probe.CurrentControlType == ControlEdit &&
                            probe.GetCurrentPattern(TextPatternId) != null) break;
                    }
                    catch (COMException) { }
                    Thread.Sleep(55);
                }
            }
            if (!target.Valid() || !intent.Current()) return Outcome.FocusMoved;
            var field = client.GetFocusedElement();
            if (!Editable(field)) return Outcome.Protected;
            var pattern = field.GetCurrentPattern(TextPatternId) as IUIAutomationTextPattern;
            if (pattern == null) return Outcome.Unsupported;
            var initial = Selection(pattern);
            if (initial == null) return Outcome.Unsupported;
            if (!Within(client, field, initial) || !Readable(client, initial, field) ||
                !SameField(client, field, target)) return Outcome.Protected;
            bool selected = initial.CompareEndpoints(Start, initial, End) != 0;
            int[] id = null;
            try { id = (object)field.GetRuntimeId() as int[]; }
            catch (COMException) { }
            var range = initial;
            Change plan = null;
            var previous = intent.Previous;
            if (intent.IsAutomatic && selected) return Outcome.Unchanged;
            if (!selected && previous != null && previous.Matches(target, id, -1))
            {
                var prior = Before(client, field, initial, previous.Length);
                if (Within(client, field, prior) && Readable(client, prior, field) && SameField(client, field, target) &&
                    intent.Current()) plan = previous.Restore(prior.GetText(Converter.Limit + 1));
                if (plan != null) range = prior;
            }
            if (!selected && plan == null) range = Before(client, field, initial,
                intent.IsAutomatic ? Boundary.Length : Converter.Context);
            if (!Within(client, field, range) || !Readable(client, range, field) ||
                !SameField(client, field, target) || !intent.Current()) return Outcome.Protected;
            string original = plan == null ? range.GetText(intent.IsAutomatic ? Boundary.Length + 1 : Converter.Limit + 1) : plan.Original;
            if (original == null) return Outcome.Unchanged;
            if (original.Length > (intent.IsAutomatic ? Boundary.Length : Converter.Limit)) return Outcome.TooLong;
            if (plan == null) plan = intent.Plan(original, selected);
            if (plan == null) return Outcome.Unchanged;
            if (!Native.SafeKeys(plan.Replacement)) return Outcome.MultiLine;

            if (!selected)
            {
                int tail = original.Length - plan.Start - plan.Original.Length;
                // Браузер может считать один символ emoji как один UIA-символ, а .NET — как два.
                // Двигаемся от конца и обязательно перепроверяем фактический текст.
                range = Before(client, field, initial, tail + plan.Original.Length);
                if (tail > 0) range.MoveEndpointByUnit(End, Character, -tail);
            }
            if (!intent.Current() || !SameField(client, field, target) || !SameRange(initial, Selection(pattern)) ||
                !Within(client, field, range) || !Readable(client, range, field) ||
                range.GetText(Converter.Limit + 1) != plan.Original) return Outcome.FocusMoved;
            if (!selected) range.Select();
            for (int i = 0; i < 10; i++)
            {
                if (!intent.Current() || !SameField(client, field, target)) return Outcome.FocusMoved;
                var check = Selection(pattern);
                if (SameRange(check, range) && Within(client, field, check) && Readable(client, check, field) &&
                    check.GetText(Converter.Limit + 1) == plan.Original && SameField(client, field, target) && intent.Current())
                {
                    intent.Mark(target, id, -1, plan);
                    if (!Native.ReplaceByInput(target, plan.Replacement)) return Outcome.InputFailed;
                    next = plan.Language;
                    intent.Succeeded(plan);
                    return Outcome.Changed;
                }
                Thread.Sleep(15);
            }
            return Outcome.FocusMoved;
        }
    }
}
