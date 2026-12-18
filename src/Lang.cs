using System;
using System.Globalization;
using Microsoft.Win32;

namespace RarEritici
{
    /// <summary>Arayüz dili. Kullanıcı seçmediyse Windows'un görüntü dili: Türkçe ise Türkçe, değilse İngilizce.</summary>
    internal static class Lang
    {
        const string Key = @"HKEY_CURRENT_USER\Software\RarEritici", Value = "Language";

        public static bool English { get; private set; }

        public static string T(string turkish, string english) => English ? english : turkish;

        /// <summary>Sayı biçimi: 1,5 / 1.5</summary>
        public static CultureInfo Culture => CultureInfo.GetCultureInfo(English ? "en-US" : "tr-TR");

        public static void Load() => English = Choose(Saved(), CultureInfo.CurrentUICulture);

        internal static bool Choose(string saved, CultureInfo system) =>
            saved == "en" || (saved != "tr" && system.TwoLetterISOLanguageName != "tr");

        /// <summary>Dili yalnızca bu çalışma için değiştirir.</summary>
        internal static void Use(bool english) => English = english;

        public static void Save(bool english)
        {
            English = english;
            try { Registry.SetValue(Key, Value, english ? "en" : "tr"); }
            catch (Exception) { } // Kaydedilemezse seçim bu çalışma için geçerli kalır
        }

        static string Saved()
        {
            try { return Registry.GetValue(Key, Value, null) as string; }
            catch (Exception) { return null; }
        }
    }
}
