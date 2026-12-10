#nullable enable
using System;
using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using XivMediaPlayer.Lyrics;

namespace XivMediaPlayer.Windows
{
    /// <summary>
    /// Full lyrics of the playing song in a normal, resizable window (fork: NhaUwU).
    /// Opened with the "Full lyrics" button on the lyrics box. For timed lyrics, "Auto-scroll"
    /// highlights the current line and keeps it in view; it starts on, turns off as soon as the
    /// user scrolls by hand, and only comes back when the user ticks it again.
    /// </summary>
    internal sealed class FullLyricsWindow : Window, IDisposable
    {
        private readonly Plugin _plugin;
        private readonly LyricsWindow _lyricsWindow;
        private readonly IDalamudPluginInterface _pluginInterface;

        // Own font with the Vietnamese letters (the default UI font may not have them).
        private IFontHandle? _font;

        private bool _autoScroll = true;
        // Scroll position this window set last frame; a different value now means the user scrolled.
        private float _lastSetScrollY = float.NaN;
        private string _lastTrackKey = string.Empty;

        public FullLyricsWindow(Plugin plugin, LyricsWindow lyricsWindow, IDalamudPluginInterface pluginInterface)
            : base("Lyrics##XivMediaPlayerFullLyrics", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse, false)
        {
            _plugin = plugin;
            _lyricsWindow = lyricsWindow;
            _pluginInterface = pluginInterface;

            Size = new Vector2(420, 560);
            SizeCondition = ImGuiCond.FirstUseEver;
            SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(220, 160), MaximumSize = new Vector2(3840, 2160) };
        }

        public override void OnOpen()
        {
            _autoScroll = true;
            _lastSetScrollY = float.NaN;
        }

        public override void PreDraw()
        {
            if (_font == null)
            {
                float px = _pluginInterface.UiBuilder.FontDefaultSizePx;
                _font = _pluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                    tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkRegular, new SafeFontConfig { SizePx = px, GlyphRanges = LyricsWindow.GlyphRanges })));
            }
        }

        public override void Draw()
        {
            var cfg = _plugin.Config;
            TrackLyrics lyrics = _lyricsWindow.Service.Current;
            bool usable = _font != null && _font.Available;
            using IDisposable? pushed = usable ? _font!.Push() : null;

            if (lyrics.Key != _lastTrackKey)
            {
                // New song: start at the top again (auto-scroll keeps whatever the user chose).
                _lastTrackKey = lyrics.Key;
                _lastSetScrollY = float.NaN;
            }

            // Header: song name (+ the Auto-scroll box for timed lyrics).
            string header = lyrics.Status switch
            {
                LyricsStatus.Found => lyrics.Title,
                LyricsStatus.Idle => "Nothing playing",
                _ => lyrics.Message,
            };
            bool timed = lyrics.Status == LyricsStatus.Found && lyrics.IsTimed;
            if (timed)
            {
                ImGui.Checkbox("Auto-scroll##fulllyr", ref _autoScroll);
                ImGui.SameLine();
            }
            ImGui.TextColored(new Vector4(0.85f, 0.85f, 0.85f, 1f), header);
            ImGui.Separator();

            if (lyrics.Status != LyricsStatus.Found || lyrics.Lines.Count == 0)
                return;

            int mode = cfg.GetLyricsDisplayMode();
            int current = timed ? LrcParser.FindIndex(lyrics.Lines, _lyricsWindow.LyricsTimeMs()) : -1;

            Vector4 normal = cfg.LyricsTextColor;
            Vector4 dim = new(normal.X * 0.8f, normal.Y * 0.8f, normal.Z * 0.8f, normal.W * 0.75f);
            Vector4 transColor = cfg.LyricsTranslationColor;
            Vector4 highlight = new(1f, 0.82f, 0.3f, 1f);

            if (!ImGui.BeginChild("##fulllyrics_text", new Vector2(0, 0), false, ImGuiWindowFlags.None))
            {
                ImGui.EndChild();
                return;
            }

            // Did the user scroll by hand? Mouse wheel over the text, or dragging this list's scrollbar.
            // (Resizing the window can also move the scroll position, so that alone doesn't count.)
            float scrollY = ImGui.GetScrollY();
            bool wheel = ImGui.IsWindowHovered() && ImGui.GetIO().MouseWheel != 0f;
            bool dragged = ImGui.IsWindowFocused() && ImGui.IsMouseDown(ImGuiMouseButton.Left)
                && !float.IsNaN(_lastSetScrollY) && Math.Abs(scrollY - _lastSetScrollY) > 1.5f;
            bool userScrolled = wheel || dragged;
            if (_autoScroll && timed && userScrolled) _autoScroll = false;

            float currentCenterY = float.NaN;
            ImGui.PushTextWrapPos(0f);
            for (int i = 0; i < lyrics.Lines.Count; i++)
            {
                (string main, string? second) = LyricsWindow.LineTexts(lyrics, i, mode);
                if (main.Length == 0 && string.IsNullOrEmpty(second))
                {
                    ImGui.Spacing(); // instrumental gap / verse break
                    continue;
                }

                bool isCurrent = i == current && _autoScroll;
                float startY = ImGui.GetCursorPosY();
                ImGui.TextColored(isCurrent ? highlight : (timed && _autoScroll ? dim : normal), main);
                if (!string.IsNullOrEmpty(second))
                    ImGui.TextColored(transColor, second);
                if (isCurrent) currentCenterY = (startY + ImGui.GetCursorPosY()) / 2f;
                ImGui.Dummy(new Vector2(0, 2f));
            }
            ImGui.PopTextWrapPos();

            if (_autoScroll && timed && !float.IsNaN(currentCenterY))
            {
                // Glide towards keeping the current line in the middle.
                float target = Math.Clamp(currentCenterY - (ImGui.GetWindowHeight() / 2f), 0f, ImGui.GetScrollMaxY());
                float step = Math.Min(1f, ImGui.GetIO().DeltaTime * 8f);
                float next = Math.Abs(target - scrollY) < 1f ? target : scrollY + ((target - scrollY) * step);
                ImGui.SetScrollY(next);
                _lastSetScrollY = next;
            }
            else
            {
                _lastSetScrollY = float.NaN;
            }

            ImGui.EndChild();
        }

        public void Dispose()
        {
            _font?.Dispose();
        }
    }
}
