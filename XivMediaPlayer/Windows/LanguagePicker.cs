#nullable enable
using Dalamud.Bindings.ImGui;
using XivMediaPlayer.Lyrics;

namespace XivMediaPlayer.Windows
{
    /// <summary>"Translate to" dropdown with a search box at the top of its list (fork: NhaUwU).</summary>
    internal static class LanguagePicker
    {
        private static string _search = string.Empty;

        /// <summary>Returns true when a language was picked (written to <paramref name="code"/>).</summary>
        public static bool Draw(string label, ref string code) => Draw(label, ref code, out _);

        /// <param name="open">True while the language list is open (the subtitle box keeps its controls shown).</param>
        public static bool Draw(string label, ref string code, out bool open)
        {
            bool picked = false;
            open = false;
            if (ImGui.BeginCombo(label, LyricsLanguages.NameOf(code)))
            {
                open = true;
                if (ImGui.IsWindowAppearing())
                {
                    _search = string.Empty;
                    ImGui.SetKeyboardFocusHere();
                }
                ImGui.SetNextItemWidth(-1f);
                ImGui.InputTextWithHint("##langsearch", "Search", ref _search, 64);

                foreach (var (langCode, name) in LyricsLanguages.Search(_search))
                {
                    if (ImGui.Selectable(name + "##lang_" + langCode, langCode == code))
                    {
                        code = langCode;
                        picked = true;
                    }
                }
                ImGui.EndCombo();
            }
            return picked;
        }
    }
}
