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
    /// Lyrics box (fork: NhaUwU). Two views, remembered: One line (the current line + translation, synced to
    /// the video) and Full lyrics (the whole song, scrolls; for timed lyrics Auto-scroll follows the song).
    /// Hover shows the song name, the Source dropdown and the buttons. Drag to move, drag the corner to
    /// resize, lock to make it click-through.
    /// </summary>
    internal sealed class LyricsWindow : Window, IDisposable
    {
        private const ImGuiWindowFlags BaseFlags =
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse
            | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus
            | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoCollapse;

        private const ImGuiWindowFlags LockedFlags = ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoInputs;

        private const string NoSyncText = "Cannot find proper sync for this video";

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
        // Full lyrics view has its own font size (Settings → Lyrics → Full lyrics).
        private IFontHandle? _fullLyricFont;
        private IFontHandle? _fullTranslationFont;
        private int _builtFullFontSize;
        // Normal-size font for the controls, so Vietnamese artist/song names show correctly there too.
        private IFontHandle? _uiFont;
        private int _builtFontSize;
        private float _builtTranslationScale;
        private int _pendingFontSize;
        private long _pendingFontSince;

        // Clock smoothing: VLC's time only moves in steps, so add the real time passed since it last changed.
        private long _lastRawTimeMs = -1;
        private long _lastRawTick;

        private bool _previewOn;

        // Box size per view: the size last set by the code (view switch / settings) or by dragging the corner.
        private int _appliedView = -1;
        private Vector2 _appliedSize;
        private bool _sizeNeedsSave;
        // Line heights from the last frame, for the One line default size (fits lyric + translation).
        private float _oneLineDefaultHeight = 140f;
        // The Source dropdown's list is its own popup window: keep the controls up while it is open.
        private bool _sourceComboOpen;

        // Full lyrics view. Auto-scroll: on when the view is switched on, off when the user scrolls,
        // back on only when ticked. Not saved.
        private bool _autoScroll = true;
        private float _fullScroll;
        private string _fullScrollFor = string.Empty;

        public LyricsWindow(Plugin plugin, IDalamudPluginInterface pluginInterface, IPluginLog log)
            : base("Lyrics##XivMediaPlayerLyrics", BaseFlags, false)
        {
            _plugin = plugin;
            _pluginInterface = pluginInterface;
            _service = new LyricsService(msg => log.Information(msg), (ex, msg) => log.Warning(ex, msg));

            Size = new Vector2(900, 170);
            SizeCondition = ImGuiCond.FirstUseEver;
            SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(240, 60), MaximumSize = new Vector2(3840, 2160) };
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
            var track = new TrackInfo(
                key,
                _plugin.CurrentMediaTitle,
                _plugin.CurrentStreamer,
                durationMs > 0 ? durationMs / 1000.0 : null,
                _plugin.IsCurrentStreamLive,
                LyricsSources.YouTubeVideoId(_plugin.LastStreamURL),
                _plugin.CurrentCaptionTrack);
            _service.Update(
                track,
                LyricsSources.FromConfig(cfg.LyricsSource),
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
            bool hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
            bool showControls = !locked && (hovered || PreviewActive || _sourceComboOpen);
            if (locked) _sourceComboOpen = false;

            ApplyBoxSize(cfg);

            Vector2 winPos = ImGui.GetWindowPos();
            Vector2 winSize = ImGui.GetWindowSize();
            var drawList = ImGui.GetWindowDrawList();

            if (!locked && showControls)
            {
                uint border = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.35f));
                drawList.AddRect(winPos, winPos + winSize, border, 6f, ImDrawFlags.None, 1.5f);
            }

            if (cfg.LyricsFullView)
                DrawFullView(drawList, winPos, winSize, lyrics, cfg, hovered && !locked, showControls);
            else
                DrawOneLine(drawList, winPos, winSize, lyrics, cfg);

            if (showControls)
            {
                using (PushFont(_uiFont))
                    DrawControls(lyrics);
            }
            else
            {
                _sourceComboOpen = false;
            }
        }

        // ---------------- One line ----------------

        private void DrawOneLine(ImDrawListPtr drawList, Vector2 winPos, Vector2 winSize, TrackLyrics lyrics, XivMediaPlayer.Configuration cfg)
        {
            string lyricText = string.Empty;
            string? translationText = null;
            if (lyrics.Status == LyricsStatus.Found && lyrics.Lines.Count > 0)
            {
                if (lyrics.IsTimed)
                {
                    int index = LrcParser.FindIndex(lyrics.Lines, CurrentTimeMs());
                    if (index >= 0)
                        (lyricText, translationText) = LineTexts(lyrics, index, cfg.GetLyricsDisplayMode());
                }
                else
                {
                    translationText = NoSyncText; // small text: it's a note, not a lyric line
                }
            }
            else if (PreviewActive && TrackKey.Length == 0)
            {
                lyricText = "Em, ngày em đánh rơi nụ cười vào anh";
                translationText = "(preview) Drag this box to move it, drag its corner to resize";
            }

            DrawSubtitle(drawList, winPos, winSize, lyricText, translationText, cfg);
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

        // ---------------- Full lyrics ----------------

        /// <summary>One lyric line laid out for the full view (rows already wrapped).</summary>
        private readonly struct FullBlock
        {
            public FullBlock(List<string> main, List<string> second, float top, float height)
            {
                Main = main;
                Second = second;
                Top = top;
                Height = height;
            }

            public List<string> Main { get; }
            public List<string> Second { get; }
            public float Top { get; }
            public float Height { get; }
        }

        private void DrawFullView(ImDrawListPtr drawList, Vector2 winPos, Vector2 winSize, TrackLyrics lyrics, XivMediaPlayer.Configuration cfg,
            bool canScroll, bool showControls)
        {
            float padding = 10f;

            if (cfg.LyricsBackgroundOpacity > 0.01f)
            {
                uint bg = ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, Math.Clamp(cfg.LyricsBackgroundOpacity, 0f, 1f)));
                drawList.AddRectFilled(winPos, winPos + winSize, bg, 8f);
            }

            // Leave room for the controls at the top while they are shown.
            float controlsHeight = 0f;
            if (showControls)
            {
                using (PushFont(_uiFont))
                    controlsHeight = 6f + ImGui.GetTextLineHeightWithSpacing() + ImGui.GetFrameHeightWithSpacing() + 4f;
            }
            float viewTop = winPos.Y + padding + controlsHeight;
            float viewBottom = winPos.Y + winSize.Y - padding;
            float viewHeight = Math.Max(1f, viewBottom - viewTop);

            string scrollKey = lyrics.Key + "|" + (int)lyrics.UsedSource + "|" + lyrics.Lines.Count;
            if (scrollKey != _fullScrollFor)
            {
                // Another song or source: start at the top (Auto-scroll keeps whatever the user chose).
                _fullScrollFor = scrollKey;
                _fullScroll = 0f;
            }

            if (lyrics.Status != LyricsStatus.Found || lyrics.Lines.Count == 0)
            {
                string msg = PreviewActive && TrackKey.Length == 0 ? "(preview) Drag this box to move it, drag its corner to resize" : string.Empty;
                if (msg.Length > 0)
                    using (PushFont(_fullTranslationFont))
                        DrawOutlined(drawList, msg, winPos.X + (padding * 2f), viewTop,
                            ImGui.ColorConvertFloat4ToU32(cfg.LyricsTranslationColor), ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.85f)));
                return;
            }

            bool timed = lyrics.IsTimed;
            int mode = cfg.GetLyricsDisplayMode();
            int current = timed ? LrcParser.FindIndex(lyrics.Lines, CurrentTimeMs()) : -1;
            float maxWidth = Math.Max(50f, winSize.X - (padding * 4));

            // Lay out every line (wrapped rows + translation rows).
            float lyricLineHeight, transLineHeight;
            using (PushFont(_fullLyricFont)) lyricLineHeight = ImGui.GetTextLineHeight();
            using (PushFont(_fullTranslationFont)) transLineHeight = ImGui.GetTextLineHeight();
            float lineGap = lyricLineHeight * 0.35f;

            var blocks = new FullBlock[lyrics.Lines.Count];
            float y = 0f;
            float currentCenter = float.NaN;
            for (int i = 0; i < lyrics.Lines.Count; i++)
            {
                (string main, string? second) = LineTexts(lyrics, i, mode);
                List<string> mainRows, secondRows;
                using (PushFont(_fullLyricFont)) mainRows = Wrap(main, maxWidth);
                using (PushFont(_fullTranslationFont)) secondRows = string.IsNullOrEmpty(second) ? new List<string>() : Wrap(second!, maxWidth);
                float h = mainRows.Count == 0 && secondRows.Count == 0
                    ? lyricLineHeight * 0.5f // instrumental gap / verse break
                    : (mainRows.Count * lyricLineHeight) + (secondRows.Count * transLineHeight);
                blocks[i] = new FullBlock(mainRows, secondRows, y, h);
                if (i == current) currentCenter = y + (h / 2f);
                y += h + lineGap;
            }
            float contentHeight = Math.Max(0f, y - lineGap);
            float maxScroll = Math.Max(0f, contentHeight - viewHeight);

            // Mouse wheel over the box = the user scrolls by hand: Auto-scroll turns off.
            float wheel = canScroll ? ImGui.GetIO().MouseWheel : 0f;
            if (wheel != 0f)
            {
                _fullScroll -= wheel * lyricLineHeight * 2f;
                if (timed) _autoScroll = false;
            }
            else if (timed && _autoScroll && !float.IsNaN(currentCenter))
            {
                // Glide towards keeping the current line in the middle.
                float target = currentCenter - (viewHeight / 2f);
                float step = Math.Min(1f, ImGui.GetIO().DeltaTime * 8f);
                _fullScroll = Math.Abs(target - _fullScroll) < 1f ? target : _fullScroll + ((target - _fullScroll) * step);
            }
            _fullScroll = Math.Clamp(_fullScroll, 0f, maxScroll);

            Vector4 normal = cfg.LyricsTextColor;
            Vector4 dim = new(normal.X, normal.Y, normal.Z, normal.W * 0.5f);
            Vector4 transNormal = cfg.LyricsTranslationColor;
            Vector4 transDim = new(transNormal.X, transNormal.Y, transNormal.Z, transNormal.W * 0.5f);
            uint outline = ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.85f));
            float leftX = winPos.X + (padding * 2f); // Full lyrics: left-aligned (15:35)

            drawList.PushClipRect(new Vector2(winPos.X, viewTop), new Vector2(winPos.X + winSize.X, viewBottom), true);
            for (int i = 0; i < blocks.Length; i++)
            {
                FullBlock b = blocks[i];
                float top = viewTop + b.Top - _fullScroll;
                if (top + b.Height < viewTop || top > viewBottom) continue;

                // Timed + Auto-scroll: the current line stands out, the rest is dimmed.
                bool dimmed = timed && _autoScroll && current >= 0 && i != current;
                uint mainColor = ImGui.ColorConvertFloat4ToU32(dimmed ? dim : normal);
                uint secondColor = ImGui.ColorConvertFloat4ToU32(dimmed ? transDim : transNormal);
                float rowY = top;
                using (PushFont(_fullLyricFont))
                {
                    foreach (string row in b.Main)
                    {
                        DrawOutlined(drawList, row, leftX, rowY, mainColor, outline);
                        rowY += lyricLineHeight;
                    }
                }
                using (PushFont(_fullTranslationFont))
                {
                    foreach (string row in b.Second)
                    {
                        DrawOutlined(drawList, row, leftX, rowY, secondColor, outline);
                        rowY += transLineHeight;
                    }
                }
            }
            drawList.PopClipRect();
        }

        // ---------------- Controls (on hover) ----------------

        private void DrawControls(TrackLyrics lyrics)
        {
            var cfg = _plugin.Config;
            float left = 8f;
            ImGui.SetCursorPos(new Vector2(left, 6f));

            // Row 1: song name on the left, the source's credit on the right.
            string status = lyrics.Status switch
            {
                LyricsStatus.Found => lyrics.Title.Length > 0 ? lyrics.Title : _plugin.CurrentMediaTitle,
                LyricsStatus.Idle => PreviewActive ? "Preview — nothing playing" : string.Empty,
                _ => lyrics.Message,
            };
            if (!string.IsNullOrEmpty(lyrics.TranslationMessage)) status += "  |  " + lyrics.TranslationMessage;
            var grey = new Vector4(0.85f, 0.85f, 0.85f, 1f);
            ImGui.TextColored(grey, status);
            if (lyrics.Status == LyricsStatus.Found && lyrics.Credits.Count > 0)
                DrawCredits(lyrics.Credits, left, grey);

            // Row 2: [Source ▾] [One line | Full lyrics] [Auto-scroll] [Retry] [Lock] [Settings]
            ImGui.SetCursorPosX(left);
            var selected = LyricsSources.FromConfig(cfg.LyricsSource);
            string comboLabel = selected == LyricsSourceKind.Auto && lyrics.Status == LyricsStatus.Found
                ? "Auto: " + LyricsSources.Name(lyrics.UsedSource)
                : LyricsSources.Name(selected);
            ImGui.SetNextItemWidth(Math.Max(150f, ImGui.CalcTextSize(comboLabel).X + ImGui.GetFrameHeight() + 16f));
            if (ImGui.BeginCombo("##lyrsource", comboLabel))
            {
                _sourceComboOpen = true;
                foreach (LyricsSourceKind kind in LyricsSources.DropdownOrder)
                {
                    if (ImGui.Selectable(LyricsSources.Name(kind) + "##lyrsrc" + (int)kind, kind == selected))
                    {
                        cfg.LyricsSource = (int)kind;
                        cfg.Save();
                    }
                }
                ImGui.EndCombo();
            }
            else
            {
                _sourceComboOpen = false;
            }

            ImGui.SameLine();
            if (ViewButton("One line##lyrview", !cfg.LyricsFullView)) SetFullView(false);
            ImGui.SameLine(0f, 2f);
            if (ViewButton("Full lyrics##lyrview", cfg.LyricsFullView)) SetFullView(true);

            if (cfg.LyricsFullView && lyrics.Status == LyricsStatus.Found && lyrics.IsTimed)
            {
                ImGui.SameLine();
                ImGui.Checkbox("Auto-scroll##lyr", ref _autoScroll);
            }

            if (lyrics.Status == LyricsStatus.Error || lyrics.Status == LyricsStatus.NotFound)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Retry##lyr")) _service.Reload();
            }
            ImGui.SameLine();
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

        /// <summary>One half of the One line | Full lyrics switch; the active half is highlighted.</summary>
        private static bool ViewButton(string label, bool active)
        {
            if (active) ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            bool clicked = ImGui.SmallButton(label);
            if (active) ImGui.PopStyleColor();
            return clicked && !active;
        }

        /// <summary>Credit parts right-aligned on the first hover row, " · " between them; parts with a link open it on click.</summary>
        private static void DrawCredits(IReadOnlyList<CreditPart> credits, float margin, Vector4 grey)
        {
            const string sep = "  ·  ";
            float total = 0f;
            for (int i = 0; i < credits.Count; i++)
                total += ImGui.CalcTextSize(credits[i].Text).X + (i > 0 ? ImGui.CalcTextSize(sep).X : 0f);
            float x = ImGui.GetWindowWidth() - total - margin;
            ImGui.SameLine(Math.Max(x, ImGui.GetCursorPosX() + 12f), 0f);
            var link = new Vector4(0.55f, 0.78f, 1f, 1f);
            for (int i = 0; i < credits.Count; i++)
            {
                if (i > 0)
                {
                    ImGui.SameLine(0f, 0f);
                    ImGui.TextColored(grey, sep);
                    ImGui.SameLine(0f, 0f);
                }
                CreditPart part = credits[i];
                if (part.Url == null)
                {
                    ImGui.TextColored(grey, part.Text);
                    continue;
                }
                ImGui.TextColored(link, part.Text);
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    Vector2 min = ImGui.GetItemRectMin();
                    Vector2 max = ImGui.GetItemRectMax();
                    ImGui.GetWindowDrawList().AddLine(new Vector2(min.X, max.Y), max, ImGui.ColorConvertFloat4ToU32(link), 1f);
                    ImGui.SetTooltip(part.Url);
                }
                if (ImGui.IsItemClicked()) OpenUrl(part.Url);
            }
        }

        private static void OpenUrl(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch
            {
                // Same as SettingsWindow.OpenUrl: nothing to do if no browser opens.
            }
        }

        /// <summary>Full lyrics font size: the setting, or 80% of the One line size when not set.</summary>
        internal static int FullFontSize(XivMediaPlayer.Configuration cfg) =>
            Math.Clamp(cfg.LyricsFullFontSizePx > 0 ? cfg.LyricsFullFontSizePx : (int)MathF.Round(cfg.LyricsFontSizePx * 0.8f), 12, 96);

        private static readonly Vector2 DefaultFullSize = new(560f, 620f);
        private const float DefaultOneLineWidth = 900f;

        /// <summary>The box size for a view: the saved one, or the default (One line: fits lyric + translation).</summary>
        internal Vector2 BoxSize(bool full)
        {
            var cfg = _plugin.Config;
            Vector2 saved = full ? cfg.LyricsFullSize : cfg.LyricsOneLineSize;
            if (saved.X >= 1f && saved.Y >= 1f) return saved;
            return full ? DefaultFullSize : new Vector2(DefaultOneLineWidth, MathF.Round(_oneLineDefaultHeight));
        }

        /// <summary>
        /// Switching view (or changing the size in Settings) sets the box to that view's size, keeping its bottom
        /// edge and its middle where they were. Dragging the corner saves the new size for the current view.
        /// </summary>
        private void ApplyBoxSize(XivMediaPlayer.Configuration cfg)
        {
            // One line default height: controls on top + lyric line + translation line + padding.
            float controls, lyricH, transH;
            using (PushFont(_uiFont)) controls = 6f + ImGui.GetTextLineHeightWithSpacing() + ImGui.GetFrameHeightWithSpacing() + 4f;
            using (PushFont(_lyricFont)) lyricH = ImGui.GetTextLineHeight();
            using (PushFont(_translationFont)) transH = ImGui.GetTextLineHeight();
            _oneLineDefaultHeight = controls + (lyricH * 1.15f) + transH + 26f;

            bool full = cfg.LyricsFullView;
            int view = full ? 1 : 0;
            Vector2 want = BoxSize(full);
            Vector2 cur = ImGui.GetWindowSize();
            if (view != _appliedView || Vector2.Distance(want, _appliedSize) > 0.5f)
            {
                if (_appliedView >= 0)
                {
                    Vector2 pos = ImGui.GetWindowPos();
                    ImGui.SetWindowPos(new Vector2(MathF.Round(pos.X + ((cur.X - want.X) / 2f)), MathF.Round(pos.Y + cur.Y - want.Y)));
                }
                ImGui.SetWindowSize(want);
                _appliedView = view;
                _appliedSize = want;
            }
            else if (Vector2.Distance(cur, _appliedSize) > 0.5f)
            {
                // The user dragged the corner (or the size limits changed it): remember it for this view.
                if (full) cfg.LyricsFullSize = cur;
                else cfg.LyricsOneLineSize = cur;
                _appliedSize = cur;
                _sizeNeedsSave = true;
            }
            if (_sizeNeedsSave && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                _sizeNeedsSave = false;
                cfg.Save();
            }
        }

        private void SetFullView(bool full)
        {
            var cfg = _plugin.Config;
            cfg.LyricsFullView = full;
            cfg.Save();
            if (full)
            {
                _autoScroll = true;
                _fullScrollFor = string.Empty;
            }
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
            DrawOutlined(drawList, text, centerX - (w / 2f), y, color, outline);
        }

        private static void DrawOutlined(ImDrawListPtr drawList, string text, float x, float y, uint color, uint outline)
        {
            var pos = new Vector2(MathF.Round(x), MathF.Round(y));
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

        /// <summary>(Re)builds the fonts when a size setting changes (after it stays still for 0.4 s).</summary>
        private void EnsureFonts()
        {
            var cfg = _plugin.Config;
            int size = Math.Clamp(cfg.LyricsFontSizePx, 12, 96);
            float scale = Math.Clamp(cfg.LyricsTranslationScale, 0.4f, 1.2f);
            long now = Environment.TickCount64;

            int fullSize = FullFontSize(cfg);
            if (_lyricFont != null && size == _builtFontSize && fullSize == _builtFullFontSize
                && Math.Abs(scale - _builtTranslationScale) < 0.001f) return;

            if (_lyricFont != null)
            {
                int pendingKey = (size * 1000) + fullSize;
                if (pendingKey != _pendingFontSize)
                {
                    _pendingFontSize = pendingKey;
                    _pendingFontSince = now;
                    return;
                }
                if (now - _pendingFontSince < 400) return;
            }

            _lyricFont?.Dispose();
            _translationFont?.Dispose();
            _fullLyricFont?.Dispose();
            _fullTranslationFont?.Dispose();
            _builtFontSize = size;
            _builtFullFontSize = fullSize;
            _builtTranslationScale = scale;
            _pendingFontSize = (size * 1000) + fullSize;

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
            float fullPx = fullSize;
            float fullTransPx = MathF.Max(10f, fullSize * scale);
            _fullLyricFont = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkMedium, new SafeFontConfig { SizePx = fullPx, GlyphRanges = GlyphRanges })));
            _fullTranslationFont = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkRegular, new SafeFontConfig { SizePx = fullTransPx, GlyphRanges = GlyphRanges })));
        }

        public void Dispose()
        {
            _service.Dispose();
            _lyricFont?.Dispose();
            _translationFont?.Dispose();
            _fullLyricFont?.Dispose();
            _fullTranslationFont?.Dispose();
            _uiFont?.Dispose();
        }

        private sealed class NoopDisposable : IDisposable
        {
            public static readonly NoopDisposable Instance = new();
            public void Dispose() { }
        }
    }
}
