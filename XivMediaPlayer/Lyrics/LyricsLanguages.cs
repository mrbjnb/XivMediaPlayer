#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>
    /// "Translate to" languages (fork: NhaUwU): only languages whose letters are ALL in Dalamud's Noto Sans CJK font
    /// (checked letter by letter 2026-12-10 against the user's NotoSansCJK-Regular.ttc, face 0: e.g. Polish, Czech,
    /// Turkish, Romanian, Greek, Ukrainian, Thai and Arabic are missing letters). Codes are Google Translate's;
    /// YouTube / DeepL / Microsoft codes are mapped where they differ.
    /// </summary>
    internal static class LyricsLanguages
    {
        public static readonly IReadOnlyList<(string Code, string Name)> All = new (string, string)[]
        {
            ("af", "Afrikaans"),
            ("sq", "Albanian"),
            ("eu", "Basque"),
            ("ca", "Catalan"),
            ("da", "Danish"),
            ("nl", "Dutch"),
            ("en", "English"),
            ("fi", "Finnish"),
            ("fr", "French"),
            ("gl", "Galician"),
            ("de", "German"),
            ("ht", "Haitian Creole"),
            ("is", "Icelandic"),
            ("id", "Indonesian"),
            ("ga", "Irish"),
            ("it", "Italian"),
            ("lb", "Luxembourgish"),
            ("ms", "Malay"),
            ("mi", "Maori"),
            ("no", "Norwegian"),
            ("pt", "Portuguese"),
            ("gd", "Scottish Gaelic"),
            ("so", "Somali"),
            ("es", "Spanish"),
            ("sw", "Swahili"),
            ("sv", "Swedish"),
            ("uz", "Uzbek"),
            ("vi", "Vietnamese"),
            ("xh", "Xhosa"),
            ("zu", "Zulu"),
            ("ru", "Russian"),
            ("ja", "Japanese"),
            ("ko", "Korean"),
            ("zh-CN", "Chinese (Simplified)"),
            ("zh-TW", "Chinese (Traditional)"),
        };

        /// <summary>YouTube's caption code for a language (auto-translate keys in yt-dlp).</summary>
        public static string YouTubeCode(string code) => code switch
        {
            "zh-CN" => "zh-Hans",
            "zh-TW" => "zh-Hant",
            _ => code,
        };

        public static string NameOf(string? code)
        {
            string c = (code ?? string.Empty).Trim();
            foreach (var l in All)
                if (string.Equals(l.Code, c, StringComparison.OrdinalIgnoreCase)) return l.Name;
            return c.Length > 0 ? c : "English";
        }

        /// <summary>Languages whose name contains the search text, or whose code is the search text.</summary>
        public static IEnumerable<(string Code, string Name)> Search(string? text)
        {
            string q = (text ?? string.Empty).Trim();
            if (q.Length == 0) return All;
            return All.Where(l => l.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                                  || string.Equals(l.Code, q, StringComparison.OrdinalIgnoreCase));
        }
    }
}
