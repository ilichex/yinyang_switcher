using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace YinYang
{
    internal enum Outcome { Changed, Unchanged, Unsupported, Protected, TooLong, FocusMoved, InputFailed, MultiLine }

    internal static class Correction
    {
        internal static Outcome Run(Target target, bool switchLayout)
        {
            try
            {
                if (!target.Ready()) return Outcome.FocusMoved;
                if (!target.Allowed()) return Outcome.Protected;
                string cls = Native.ClassName(target.Focus);
                Lang next;
                Outcome status;
                using (var spelling = new Spelling())
                {
                    if (cls == "Edit" || cls.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase))
                        status = PlainEdit.Correct(target, spelling.Known, out next);
                    else
                        status = AccessibleText.Correct(target, spelling.Known, out next);
                }
                if (status == Outcome.Changed && switchLayout && target.Valid())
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

        private static bool Editable(IntPtr hwnd)
        {
            int style = Native.GetWindowLong(hwnd, -16);
            return style != 0 && (style & (0x20 | 0x800)) == 0 &&
                Native.Message(hwnd, GetPasswordChar, 0, IntPtr.Zero) == 0;
        }

        // Не считываем весь документ. Только строки выделения или одна строка курсора.
        private static string Read(IntPtr hwnd, int start, int end)
        {
            if (start < 0 || end < start || end - start > Converter.Limit) return null;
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
                    if (offset < 0 || length < 0 || length > Converter.Limit) return null;
                    Marshal.WriteInt16(buf, Converter.Limit + 1);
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
            finally { Marshal.FreeHGlobal(buf); }
            return selected && text.Length != end - start ? null : text.ToString();
        }

        internal static Outcome Correct(Target target, Func<string, Lang, bool> spell, out Lang next)
        {
            next = Lang.None;
            IntPtr hwnd = target.Focus;
            if (!Editable(hwnd)) return Outcome.Protected;
            int start, end, a, b;
            Native.GetSelection(hwnd, out start, out end);
            string original = Read(hwnd, start, end);
            if (original == null) return Outcome.TooLong;
            Change plan = Converter.Plan(original, start != end, spell);
            if (plan == null) return Outcome.Unchanged;
            if (!target.Valid() || !Editable(hwnd)) return Outcome.FocusMoved;
            Native.GetSelection(hwnd, out a, out b);
            if (start != a || end != b || Read(hwnd, a, b) != original || !target.Valid()) return Outcome.FocusMoved;
            int from = end - original.Length + plan.Start;
            int to = from + plan.Original.Length;
            if (start != from || end != to) Native.Message(hwnd, SetSelection, from, new IntPtr(to));
            Native.GetSelection(hwnd, out a, out b);
            if (a != from || b != to || !target.Valid() || !Editable(hwnd)) return Outcome.FocusMoved;
            IntPtr replacement = Marshal.StringToHGlobalUni(plan.Replacement);
            try { Native.Message(hwnd, ReplaceSelection, 1, replacement); }
            finally { Marshal.ZeroFreeGlobalAllocUnicode(replacement); }
            next = plan.Language;
            return Outcome.Changed;
        }
    }

    // Chromium, Edge, богатые редакторы и приложения с Windows UI Automation.
    // Нет подтверждения, что поле открыто для редактирования — ничего не посылаем.
    internal static class AccessibleText
    {
        private static bool Editable(AutomationElement element)
        {
            if (element == null || !element.Current.IsEnabled || !element.Current.HasKeyboardFocus) return false;
            ControlType type = element.Current.ControlType;
            if (type != ControlType.Edit && type != ControlType.Document) return false;
            object secret = element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true);
            return secret is bool && !(bool)secret;
        }

        private static bool Readable(TextPatternRange range, AutomationElement field)
        {
            object readOnly = range.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
            if (readOnly is bool && (bool)readOnly) return false;
            object value;
            if (field.TryGetCurrentPattern(ValuePattern.Pattern, out value))
                return !((ValuePattern)value).Current.IsReadOnly;
            return readOnly is bool && !(bool)readOnly;
        }

        private static TextPatternRange Selection(TextPattern pattern)
        {
            var ranges = pattern.GetSelection();
            return ranges != null && ranges.Length == 1 ? ranges[0] : null;
        }

        private static bool SameField(AutomationElement field, Target target)
        {
            if (!target.Valid()) return false;
            var now = AutomationElement.FocusedElement;
            return Editable(now) && Automation.Compare(field, now);
        }

        private static bool SameRange(TextPatternRange a, TextPatternRange b)
        {
            if (a == null || b == null) return false;
            return a.CompareEndpoints(TextPatternRangeEndpoint.Start, b, TextPatternRangeEndpoint.Start) == 0 &&
                   a.CompareEndpoints(TextPatternRangeEndpoint.End, b, TextPatternRangeEndpoint.End) == 0;
        }

        internal static Outcome Correct(Target target, Func<string, Lang, bool> spell, out Lang next)
        {
            next = Lang.None;
            var field = AutomationElement.FocusedElement;
            if (!Editable(field)) return Outcome.Protected;
            object raw;
            if (!field.TryGetCurrentPattern(TextPattern.Pattern, out raw)) return Outcome.Unsupported;
            var pattern = (TextPattern)raw;
            var initial = Selection(pattern);
            if (initial == null) return Outcome.Unsupported;
            if (!Readable(initial, field) || !SameField(field, target)) return Outcome.Protected;
            bool selected = initial.CompareEndpoints(TextPatternRangeEndpoint.Start, initial, TextPatternRangeEndpoint.End) != 0;
            var range = selected ? initial : Selection(pattern);
            if (range == null) return Outcome.Unsupported;
            if (!selected)
                range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -Converter.Context);
            string original = range.GetText(Converter.Limit + 1);
            if (original.Length > Converter.Limit) return Outcome.TooLong;
            var plan = Converter.Plan(original, selected, spell);
            if (plan == null) return Outcome.Unchanged;
            if (!Native.SafeKeys(plan.Replacement)) return Outcome.MultiLine;

            if (!selected)
            {
                int tail = original.Length - plan.Start - plan.Original.Length;
                // Браузер может считать один символ emoji как один UIA-символ, а .NET — как два.
                // Двигаемся от конца и обязательно перепроверяем фактический текст.
                range = Selection(pattern);
                if (range == null) return Outcome.Unsupported;
                range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -tail - plan.Original.Length);
                if (tail > 0) range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, -tail);
            }
            if (!SameField(field, target) || !SameRange(initial, Selection(pattern)) ||
                range.GetText(Converter.Limit + 1) != plan.Original || !Readable(range, field)) return Outcome.FocusMoved;
            if (!selected) range.Select();
            for (int i = 0; i < 10; i++)
            {
                if (!SameField(field, target)) return Outcome.FocusMoved;
                var check = Selection(pattern);
                if (SameRange(check, range) && check.GetText(Converter.Limit + 1) == plan.Original &&
                    Readable(check, field) && SameField(field, target))
                {
                    if (!Native.ReplaceByInput(target, plan.Replacement)) return Outcome.InputFailed;
                    next = plan.Language;
                    return Outcome.Changed;
                }
                Thread.Sleep(15);
            }
            return Outcome.FocusMoved;
        }
    }
}
