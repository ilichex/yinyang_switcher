using System;
using System.Runtime.InteropServices;

namespace YinYang
{
    // Локальные словари Windows необязательны. Не вызываем ни Add, ни Ignore.
    // Интерфейсы и порядок методов: Windows SDK, um/spellcheck.h.
    internal sealed class Spelling : IDisposable
    {
        [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFactory
        {
            void GetLanguages(out IntPtr languages);
            void IsSupported([MarshalAs(UnmanagedType.LPWStr)] string language, out int supported);
            void Create([MarshalAs(UnmanagedType.LPWStr)] string language, out IChecker checker);
        }

        [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IChecker
        {
            void GetTag(out IntPtr tag);
            void Check([MarshalAs(UnmanagedType.LPWStr)] string text, out IErrors errors);
        }

        [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IErrors
        {
            [PreserveSig] int Next(out IntPtr error);
        }

        private IChecker en, ru;
        private int remaining = 48;
        private bool loaded;

        private static IChecker Make(IFactory factory, string lang)
        {
            try
            {
                int supported;
                factory.IsSupported(lang, out supported);
                if (supported == 0) return null;
                IChecker checker;
                factory.Create(lang, out checker);
                return checker;
            }
            catch (COMException) { return null; }
        }

        private void Load()
        {
            loaded = true;
            IFactory factory = null;
            try
            {
                var type = Type.GetTypeFromCLSID(new Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC"));
                factory = (IFactory)Activator.CreateInstance(type);
                en = Make(factory, "en-US");
                ru = Make(factory, "ru-RU");
            }
            catch (COMException) { }
            finally { if (factory != null) Marshal.ReleaseComObject(factory); }
        }

        public bool Known(string word, Lang lang)
        {
            if (remaining-- <= 0) return false;
            if (!loaded) Load();
            var checker = lang == Lang.En ? en : ru;
            if (checker == null) return false;
            IErrors errors = null;
            IntPtr error = IntPtr.Zero;
            try
            {
                checker.Check(word, out errors);
                // S_FALSE: перечисление закончилось, ошибок в слове нет.
                return errors != null && errors.Next(out error) == 1;
            }
            catch (COMException) { return false; }
            finally
            {
                if (error != IntPtr.Zero) Marshal.Release(error);
                if (errors != null) Marshal.ReleaseComObject(errors);
            }
        }

        public void Dispose()
        {
            if (en != null) Marshal.ReleaseComObject(en);
            if (ru != null) Marshal.ReleaseComObject(ru);
        }
    }
}
