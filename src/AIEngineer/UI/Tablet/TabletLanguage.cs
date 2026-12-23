using System;
using System.Collections.Generic;
using System.IO;
using DV.Localization;
using Newtonsoft.Json;
using UnityEngine;

namespace AIEngineer.UI.Tablet
{
    // Translate at presentation time only. Orders, save data and diagnostics stay in English.
    internal static class TabletLanguage
    {
        private static string active;
        private static Dictionary<string, string> labels;
        private static Font fallback;
        internal static Font Font { get; private set; }

#if !PUBLIC_RELEASE
        internal static string TestLanguage;
#endif

        internal static void Refresh()
        {
            var code = LocalizationAPI.CC?.TwoLetterISOLanguageName ?? "en";
#if !PUBLIC_RELEASE
            code = TestLanguage ?? code;
#endif
            if (code == active && Font != null)
                return;
            active = code;
            Font = TabletSkin.Font;
            labels = null;
            try
            {
                using (var stream = typeof(TabletLanguage).Assembly.GetManifestResourceStream($"Tablet.{code}.json"))
                {
                    if (stream == null)
                        return;
                    using (var reader = new StreamReader(stream))
                    {
                        var table = JsonConvert.DeserializeObject<Dictionary<string, string>>(reader.ReadToEnd());
                        if (!Supports(Font, table))
                        {
                            if (fallback == null)
                                fallback = UnityEngine.Font.CreateDynamicFontFromOSFont(new[]
                                {
                                    "Arial", "DejaVu Sans", "Microsoft YaHei", "Yu Gothic", "Malgun Gothic",
                                    "Noto Sans CJK SC", "Noto Sans CJK JP", "Noto Sans CJK KR", "WenQuanYi Zen Hei"
                                }, 27);
                            if (!Supports(fallback, table))
                            {
                                Main.Warn($"Tablet font lacks glyphs for {code}. Using English.");
                                return;
                            }
                            Font = fallback;
                        }
                        labels = table;
                    }
                }
            }
            catch (Exception e)
            {
                Main.Warn($"Tablet language {code} unavailable ({e.GetType().Name}). Using English.");
            }
        }

        private static bool Supports(Font font, Dictionary<string, string> table)
        {
            if (font == null)
                return false;
            foreach (var label in table.Values)
                foreach (var c in label)
                    if (c > 127 && !font.HasCharacter(c))
                        return false;
            return true;
        }

        internal static string Text(string key) =>
            labels != null && key != null && labels.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : key;

        internal static string Format(string key, int count) => string.Format(Text(key), count);
    }
}
