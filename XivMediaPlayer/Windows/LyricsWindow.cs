#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using XivMediaPlayer.Lyrics;

namespace XivMediaPlayer.Windows
{
    /// <summary>
    /// Subtitle-style lyrics box (fork: NhaUwU). Shows the current lyric line and its translation,
    /// synced to the playing video. Drag to move, drag the corner to resize, lock to make it click-through.
    /// </summary>
    internal sealed class LyricsWindow : Window, IDisposable
    {
        private const ImGuiWindowFlags BaseFlags =
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse
            | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus
            | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoCollapse;

        private const ImGuiWindowFlags LockedFlags = ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoInputs;

        // Glyphs loaded into the lyrics font: Latin, Latin-1, Latin Extended A/B, combining marks,
        // Latin Extended Additional (all Vietnamese letters with tone marks), punctuation.
        internal static readonly ushort[] GlyphRanges =
        {
            0x0020, 0x024F,
            0x0300, 0x036F,
            0x1E00, 0x1EFF,
            0x2000, 0x206F,
            0x20AB, 0x20AC,
            0x266A, 0x266B,
            0,
        };

        private readonly Plugin _plugin;
        private readonly IDalamudPluginInterface _pluginInterface;
        private readonly LyricsService _service;

        private IFontHandle? _lyricFont;
        private IFontHandle? _translationFont;
        // Normal-size font for the status line, so Vietnamese artist/song names show correctly there too.
        private IFontHandle? _uiFont;
        private int _builtFontSize;
        private float _builtTranslationScale;
        private int _pendingFontSize;
        private long _pendingFontSince;

        // Clock smoothing: VLC's time only moves in steps, so add the real time passed since it last changed.
        private long _lastRawTimeMs = -1;
        private long _lastRawTick;

        private bool _previewOn;

        public LyricsWindow(Plugin plugin, IDalamudPluginInterface pluginInterface, IPluginLog log)
            : base("Lyrics##XivMediaPlayerLyrics", BaseFlags, false)
        {
            _plugin = plugin;
            _pluginInterface = pluginInterface;
            _service = new LyricsService(msg => log.Information(msg), (ex, msg) => log.Warning(ex, msg));

            Size = new Vector2(900, 170);
            SizeCondition = ImGuiCond.FirstUseEver;
            SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(240, 60), MaximumSize = new Vector2(3840, 1200) };
            RespectCloseHotkey = false;
            DisableWindowSounds = true;
            DisableFadeInFadeOut = true;
            ShowCloseButton = false;
            AllowPinning = false;
            AllowClickthrough = false;
            IsOpen = true; // visibility is decided by DrawConditions()
        }

        public LyricsService Service => _service;

        /// <summary>"Show box to move it" (Settings → Lyrics): box stays visible and unlocked until turned off. Not saved.</summary>
        public bool PreviewOn
        {
            get => _previewOn;
            set => _previewOn = value;
        }

        private bool PreviewActive => _previewOn;

        private string TrackKey
        {
            get
            {
                string title = _plugin.CurrentMediaTitle;
                if (_plugin.MediaManager?.ActiveStream == null || string.IsNullOrEmpty(title) || title == "Loading...")
                    return string.Empty;
                return (_plugin.LastStreamURL ?? string.Empty) + "\n" + title;
            }
        }

        /// <summary>Runs every frame (also while hidden) so lyrics are ready when the box opens.</summary>
        public override void Update()
        {
            var cfg = _plugin.Config;
            if (!cfg.LyricsEnabled) return;

            string key = TrackKey;
            long durationMs = key.Length > 0 ? _plugin.GetPlaybackDurationMs() : 0;
            _service.Update(
                key,
                _plugin.CurrentMediaTitle,
                _plugin.CurrentStreamer,
                durationMs > 0 ? durationMs / 1000.0 : null,
                _plugin.IsCurrentStreamLive,
                cfg.GetLyricsDisplayMode() != DisplayOriginalOnly,
                string.IsNullOrWhiteSpace(cfg.LyricsTranslateTo) ? "en" : cfg.LyricsTranslateTo.Trim(),
                GetTranslationSettings(cfg));
        }

        // Values of Configuration.LyricsDisplayMode.
        internal const int DisplayBoth = 0;
        internal const int DisplayOriginalOnly = 1;
        internal const int DisplayTranslationOnly = 2;

        internal static TranslationSettings GetTranslationSettings(XivMediaPlayer.Configuration cfg) => cfg.LyricsTranslationService switch
        {
            (int)TranslationService.DeepL => new TranslationSettings(TranslationService.DeepL, cfg.LyricsDeepLApiKey ?? string.Empty, string.Empty),
            (int)TranslationService.Microsoft => new TranslationSettings(TranslationService.Microsoft, cfg.LyricsMicrosoftApiKey ?? string.Empty, cfg.LyricsMicrosoftRegion ?? string.Empty),
            _ => TranslationSettings.Google,
        };

        /// <summary>
        /// The text to show for one line in the chosen display mode: (main line, translation line).
        /// "Translation only" falls back to the original when a line has no translation
        /// (not translated yet, already in the target language, or translation failed).
        /// </summary>
        internal static (string Main, string? Second) LineTexts(TrackLyrics lyrics, int index, int mode)
        {
            string original = lyrics.Lines[index].Text;
            string? translation = lyrics.Translations != null && index < lyrics.Translations.Count ? lyrics.Translations[index] : null;
            return mode switch
            {
                DisplayOriginalOnly => (original, null),
                DisplayTranslationOnly => (string.IsNullOrEmpty(translation) ? original : translation!, null),
                _ => (original, translation),
            };
        }

        /// <summary>Playback time for the lyrics (with this video's timing shift applied).</summary>
        internal long LyricsTimeMs()
        {
            string urlKey = _plugin.LastStreamURL ?? string.Empty;
            int offsetMs = urlKey.Length > 0 && _plugin.Config.LyricsOffsetsMs.TryGetValue(urlKey, out int o) ? o : 0;
            return CurrentTimeMs() - offsetMs;
        }

        public override bool DrawConditions()
        {
            var cfg = _plugin.Config;
            if (!cfg.LyricsEnabled) return false;
            return PreviewActive || TrackKey.Length > 0;
        }

        public override void PreDraw()
        {
            Flags = _plugin.Config.LyricsLocked && !PreviewActive ? BaseFlags | LockedFlags : BaseFlags;
            EnsureFonts();
        }

        public override void Draw()
        {
            var cfg = _plugin.Config;
            TrackLyrics lyrics = _service.Current;
            bool locked = cfg.LyricsLocked && !PreviewActive;
            // AllowWhenBlockedByActiveItem: while a button is being pressed ImGui otherwise reports "not hovered",
            // the buttons would vanish mid-click and the click would never finish.
            bool showControls = !locked && (ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) || PreviewActive);

            string urlKey = _plugin.LastStreamURL ?? string.Empty;
            int offsetMs = urlKey.Length > 0 && cfg.LyricsOffsetsMs.TryGetValue(urlKey, out int o) ? o : 0;

            // Pick the line to show.
            string lyricText = string.Empty;
            string? translationText = null;
            if (lyrics.Status == LyricsStatus.Found && lyrics.IsTimed && lyrics.Lines.Count > 0)
            {
                long t = CurrentTimeMs() - offsetMs;
                int index = LrcParser.FindIndex(lyrics.Lines, t);
                if (index >= 0)
                    (lyricText, translationText) = LineTexts(lyrics, index, cfg.GetLyricsDisplayMode());
            }
            else if (PreviewActive && TrackKey.Length == 0)
            {
                lyricText = "Em, ngày em đánh rơi nụ cười vào anh";
                translationText = "(preview) Drag this box to move it, drag its corner to resize";
            }

            Vector2 winPos = ImGui.GetWindowPos();
            Vector2 winSize = ImGui.GetWindowSize();
            var drawList = ImGui.GetWindowDrawList();

            if (!locked && (showControls || PreviewActive))
            {
                uint border = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.35f));
                drawList.AddRect(winPos, winPos + winSize, border, 6f, ImDrawFlags.None, 1.5f);
            }

            DrawSubtitle(drawList, winPos, winSize, lyricText, translationText, cfg);

            if (showControls)
            {
                using (PushFont(_uiFont))
                    DrawControls(lyrics, urlKey, offsetMs);
            }
        }

        private void DrawSubtitle(ImDrawListPtr drawList, Vector2 winPos, Vector2 winSize, string lyricText, string? translationText, XivMediaPlayer.Configuration cfg)
        {
            float padding = 10f;
            float maxWidth = Math.Max(50f, winSize.X - (padding * 4));

            List<string> lyricRows;
            float lyricLineHeight;
            using (PushFont(_lyricFont))
            {
                lyricRows = Wrap(lyricText, maxWidth);
                lyricLineHeight = ImGui.GetTextLineHeight();
            }

            List<string> transRows = new();
            float transLineHeight = 0f;
            if (!string.IsNullOrEmpty(translationText))
            {
                using (PushFont(_translationFont))
                {
                    transRows = Wrap(translationText!, maxWidth);
                    transLineHeight = ImGui.GetTextLineHeight();
                }
            }

            if (lyricRows.Count == 0 && transRows.Count == 0) return;

            float gap = transRows.Count > 0 && lyricRows.Count > 0 ? lyricLineHeight * 0.15f : 0f;
            float blockHeight = (lyricRows.Count * lyricLineHeight) + gap + (transRows.Count * transLineHeight);

            // Width of the widest row, for the background box.
            float blockWidth = 0f;
            using (PushFont(_lyricFont))
                foreach (string r in lyricRows) blockWidth = Math.Max(blockWidth, ImGui.CalcTextSize(r).X);
            using (PushFont(_translationFont))
                foreach (string r in transRows) blockWidth = Math.Max(blockWidth, ImGui.CalcTextSize(r).X);

            // Subtitles sit at the bottom of the box and grow upwards.
            float top = winPos.Y + winSize.Y - padding - blockHeight;
            float centerX = winPos.X + (winSize.X / 2f);

            if (cfg.LyricsBackgroundOpacity > 0.01f)
            {
                uint bg = ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, Math.Clamp(cfg.LyricsBackgroundOpacity, 0f, 1f)));
                var bgMin = new Vector2(centerX - (blockWidth / 2f) - padding, top - (padding * 0.6f));
                var bgMax = new Vector2(centerX + (blockWidth / 2f) + padding, top + blockHeight + (padding * 0.6f));
                drawList.AddRectFilled(bgMin, bgMax, bg, 8f);
            }

            uint lyricColor = ImGui.ColorConvertFloat4ToU32(cfg.LyricsTextColor);
            uint transColor = ImGui.ColorConvertFloat4ToU32(cfg.LyricsTranslationColor);
            uint outline = ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.85f));

            float y = top;
            using (PushFont(_lyricFont))
            {
                foreach (string row in lyricRows)
                {
                    DrawOutlinedCentered(drawList, row, centerX, y, lyricColor, outline);
                    y += lyricLineHeight;
                }
            }
            y += gap;
            using (PushFont(_translationFont))
            {
                foreach (string row in transRows)
                {
                    DrawOutlinedCentered(drawList, row, centerX, y, transColor, outline);
                    y += transLineHeight;
                }
            }
        }

        private void DrawControls(TrackLyrics lyrics, string urlKey, int offsetMs)
        {
            var cfg = _plugin.Config;
            ImGui.SetCursorPos(new Vector2(8f, 6f));

            string status = lyrics.Status switch
            {
                LyricsStatus.Found => lyrics.Source,
                LyricsStatus.Idle => PreviewActive ? "Preview — nothing playing" : string.Empty,
                _ => lyrics.Message,
            };
            if (!string.IsNullOrEmpty(lyrics.TranslationMessage)) status += "  |  " + lyrics.TranslationMessage;
            if (lyrics.Status == LyricsStatus.Found && lyrics.IsTimed && !double.IsNaN(lyrics.DurationDiffSeconds) && Math.Abs(lyrics.DurationDiffSeconds) > 4)
                status += $"  |  lyrics are {Math.Abs(lyrics.DurationDiffSeconds):0} s {(lyrics.DurationDiffSeconds < 0 ? "shorter" : "longer")} than the video: timing may need a shift";
            ImGui.TextColored(new Vector4(0.85f, 0.85f, 0.85f, 1f), status);

            bool canShift = urlKey.Length > 0 && lyrics.Status == LyricsStatus.Found && lyrics.IsTimed;
            if (!canShift) ImGui.BeginDisabled();
            if (ImGui.SmallButton("-0.5 s##lyr")) SetOffset(urlKey, offsetMs - 500);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Lyrics earlier");
            ImGui.SameLine();
            if (ImGui.SmallButton("+0.5 s##lyr")) SetOffset(urlKey, offsetMs + 500);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Lyrics later");
            ImGui.SameLine();
            ImGui.TextUnformatted(offsetMs == 0 ? "shift 0 s" : $"shift {(offsetMs > 0 ? "+" : "")}{offsetMs / 1000.0:0.0} s");
            ImGui.SameLine();
            if (ImGui.SmallButton("Reset##lyrshift")) SetOffset(urlKey, 0);
            if (!canShift) ImGui.EndDisabled();

            ImGui.SameLine();
            if (ImGui.SmallButton("Full lyrics##lyr")) _plugin.FullLyricsWindow.Toggle();
            ImGui.SameLine();
            if (lyrics.Status == LyricsStatus.Error || lyrics.Status == LyricsStatus.NotFound)
            {
                if (ImGui.SmallButton("Retry##lyr")) _service.Reload();
                ImGui.SameLine();
            }
            if (ImGui.SmallButton("Lock##lyr"))
            {
                cfg.LyricsLocked = true;
                _previewOn = false;
                cfg.Save();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Lock the box in place and let clicks go through it.\nUnlock in /media → Lyrics.");
            ImGui.SameLine();
            if (ImGui.SmallButton("Settings##lyr")) _plugin.OpenSettingsWindow();
        }

        private void SetOffset(string urlKey, int value)
        {
            var cfg = _plugin.Config;
            if (urlKey.Length == 0) return;
            if (value == 0) cfg.LyricsOffsetsMs.Remove(urlKey);
            else cfg.LyricsOffsetsMs[urlKey] = Math.Clamp(value, -120_000, 120_000);
            cfg.Save();
        }

        /// <summary>Playback time in ms, smoothed between VLC's clock steps.</summary>
        internal long CurrentTimeMs()
        {
            var stream = _plugin.MediaManager?.ActiveStream;
            if (stream == null) return 0;
            long raw = stream.Time;
            long now = Environment.TickCount64;
            if (raw != _lastRawTimeMs)
            {
                _lastRawTimeMs = raw;
                _lastRawTick = now;
            }
            bool playing = stream.VlcState == LibVLCSharp.Shared.VLCState.Playing && !_plugin.IsIntentionallyPaused;
            return playing ? raw + Math.Min(now - _lastRawTick, 1000) : raw;
        }

        private static IDisposable PushFont(IFontHandle? handle)
        {
            if (handle != null && handle.Available) return handle.Push();
            return NoopDisposable.Instance;
        }

        private static void DrawOutlinedCentered(ImDrawListPtr drawList, string text, float centerX, float y, uint color, uint outline)
        {
            float w = ImGui.CalcTextSize(text).X;
            var pos = new Vector2(MathF.Round(centerX - (w / 2f)), MathF.Round(y));
            float o = Math.Max(1f, ImGui.GetTextLineHeight() / 22f);
            drawList.AddText(pos + new Vector2(-o, 0), outline, text);
            drawList.AddText(pos + new Vector2(o, 0), outline, text);
            drawList.AddText(pos + new Vector2(0, -o), outline, text);
            drawList.AddText(pos + new Vector2(0, o), outline, text);
            drawList.AddText(pos, color, text);
        }

        /// <summary>Word wrap with the current font.</summary>
        private static List<string> Wrap(string text, float maxWidth)
        {
            var rows = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return rows;
            string row = string.Empty;
            foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = row.Length == 0 ? word : row + " " + word;
                if (row.Length > 0 && ImGui.CalcTextSize(candidate).X > maxWidth)
                {
                    rows.Add(row);
                    row = word;
                }
                else
                {
                    row = candidate;
                }
            }
            if (row.Length > 0) rows.Add(row);
            return rows;
        }

        /// <summary>(Re)builds the two fonts when the size setting changes (after it stays still for 0.4 s).</summary>
        private void EnsureFonts()
        {
            var cfg = _plugin.Config;
            int size = Math.Clamp(cfg.LyricsFontSizePx, 12, 96);
            float scale = Math.Clamp(cfg.LyricsTranslationScale, 0.4f, 1.2f);
            long now = Environment.TickCount64;

            if (_lyricFont != null && size == _builtFontSize && Math.Abs(scale - _builtTranslationScale) < 0.001f) return;

            if (_lyricFont != null)
            {
                if (size != _pendingFontSize)
                {
                    _pendingFontSize = size;
                    _pendingFontSince = now;
                    return;
                }
                if (now - _pendingFontSince < 400) return;
            }

            _lyricFont?.Dispose();
            _translationFont?.Dispose();
            _builtFontSize = size;
            _builtTranslationScale = scale;
            _pendingFontSize = size;

            var atlas = _pluginInterface.UiBuilder.FontAtlas;
            if (_uiFont == null)
            {
                float uiPx = _pluginInterface.UiBuilder.FontDefaultSizePx;
                _uiFont = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                    tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkRegular, new SafeFontConfig { SizePx = uiPx, GlyphRanges = GlyphRanges })));
            }
            float lyricPx = size;
            float transPx = MathF.Max(10f, size * scale);
            _lyricFont = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkMedium, new SafeFontConfig { SizePx = lyricPx, GlyphRanges = GlyphRanges })));
            _translationFont = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkRegular, new SafeFontConfig { SizePx = transPx, GlyphRanges = GlyphRanges })));
        }

        public void Dispose()
        {
            _service.Dispose();
            _lyricFont?.Dispose();
            _translationFont?.Dispose();
            _uiFont?.Dispose();
        }

        private sealed class NoopDisposable : IDisposable
        {
            public static readonly NoopDisposable Instance = new();
            public void Dispose() { }
        }
    }
}
