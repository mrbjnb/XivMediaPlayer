#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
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

        // Glyphs always loaded into the subtitle fonts: Latin, Latin-1, Latin Extended A/B, modifier letters,
        // combining marks, Russian, Latin Extended Additional (all Vietnamese letters), punctuation.
        // Japanese / Korean / Chinese (≈32k characters) are NOT loaded whole: only the characters the current
        // song or video uses are added (see CollectExtraChars), so the fonts stay small.
        internal static readonly ushort[] GlyphRanges =
        {
            0x0020, 0x024F,
            0x02B0, 0x02FF, // modifier letters (e.g. Uzbek ʻ)
            0x0300, 0x036F,
            0x0400, 0x045F, // Russian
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

        // Characters outside GlyphRanges used by the current track (Japanese, Korean, Chinese …).
        private readonly SortedSet<int> _extraChars = new();
        private string _extraCharsFor = string.Empty;
        private object? _scannedLyrics;
        private string _scannedTitle = string.Empty;
        private int _extraVersion;
        private int _builtExtraVersion = -1;
        private ushort[] _currentRanges = GlyphRanges;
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

        // Subtitle box (normal links): the video's caption tracks and the one picked (per video).
        private bool _isYouTubeMusic;
        private string _captionsBuiltFor = string.Empty;
        private string _captionsTrackKey = string.Empty;
        private List<CaptionOption> _captionOptions = new();
        private int _captionIndex = -1;

        // Box size per view: the size last set by the code (view switch / settings) or by dragging the corner.
        private int _appliedView = -1;
        // Follow the TV (One line view only): decided in PreDraw, used in Draw.
        private bool _following;
        private Vector2 _followMin;
        private Vector2 _followMax;
        // Following: width and text size are kept until the TV's width changes by more than 2% (no flicker).
        private bool _followKept;
        private (Vector2 Box, int Font, float Translation) _followSettings;
        private float _followTvWidth;
        private float _followScale = 1f;
        private Vector2 _followSize;
        private Vector2 _followAnchor; // middle of the TV's bottom edge
        private static readonly Vector2 NormalMinimumSize = new(240, 60);
        private static readonly Vector2 FollowMinimumSize = new(40, 20);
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
            SubtitlesDebug.Enabled = cfg.SubtitlesDebugLog;
            if (!cfg.LyricsEnabled)
            {
                _service.CancelTranslation();
                return;
            }

            string key = TrackKey;
            if (SubtitlesDebug.Enabled && key != _debugLoggedKey)
            {
                _debugLoggedKey = key;
                if (key.Length > 0)
                    SubtitlesDebug.Log($"Video: link {LinkForLog(_plugin.LastStreamURL)}, SABR {(cfg.EnableSabrProxy ? "ON (no captions)" : "off")}, "
                        + $"show {cfg.GetLyricsDisplayMode()} (0 both, 1 original, 2 translation), translate to {DebugTargetLanguage(cfg)}, "
                        + $"view {(cfg.LyricsFullView ? "Full transcript" : "One line")}.");
            }
            string target = string.IsNullOrWhiteSpace(cfg.LyricsTranslateTo) ? "en" : cfg.LyricsTranslateTo.Trim();
            _isYouTubeMusic = LyricsSources.IsYouTubeMusicLink(_plugin.LastStreamURL);
            // Also on YouTube Music links: their uploaded caption track is a lyrics source.
            RefreshCaptionOptions(key, target);

            long durationMs = key.Length > 0 ? _plugin.GetPlaybackDurationMs() : 0;
            var track = new TrackInfo(
                key,
                _plugin.CurrentMediaTitle,
                _plugin.CurrentStreamer,
                durationMs > 0 ? durationMs / 1000.0 : null,
                _plugin.IsCurrentStreamLive,
                LyricsSources.YouTubeVideoId(_plugin.LastStreamURL),
                _isYouTubeMusic,
                _isYouTubeMusic && _captionIndex >= 0 && _captionIndex < _captionOptions.Count
                    && _captionOptions[_captionIndex].Kind == CaptionKind.Uploaded
                        ? _captionOptions[_captionIndex]
                        : null);
            CaptionOption? caption = !_isYouTubeMusic && _captionIndex >= 0 && _captionIndex < _captionOptions.Count
                ? _captionOptions[_captionIndex]
                : null;
            _service.Update(
                track,
                LyricsSources.FromConfig(cfg.LyricsSource),
                caption,
                cfg.GetLyricsDisplayMode() != DisplayOriginalOnly,
                target,
                GetTranslationSettings(cfg));
        }

        /// <summary>
        /// Rebuilds the caption dropdown when the video or the "Translate to" language changes. A new video starts
        /// at the default track; a new language keeps the picked track if it is still there.
        /// </summary>
        private void RefreshCaptionOptions(string trackKey, string target)
        {
            string builtFor = trackKey + "\n" + target;
            if (builtFor == _captionsBuiltFor) return;
            _captionsBuiltFor = builtFor;

            string? previousUrl = _captionIndex >= 0 && _captionIndex < _captionOptions.Count ? _captionOptions[_captionIndex].Url : null;
            var lists = trackKey.Length > 0 ? _plugin.CurrentCaptions : null;
            _captionOptions = YouTubeCaptions.BuildOptions(lists?.Uploaded, lists?.Automatic, target, out int defaultIndex);

            bool sameVideo = trackKey == _captionsTrackKey;
            _captionsTrackKey = trackKey;
            int kept = sameVideo && previousUrl != null ? _captionOptions.FindIndex(o => o.Url == previousUrl) : -1;
            _captionIndex = kept >= 0 ? kept : defaultIndex;

            if (trackKey.Length > 0 && SubtitlesDebug.Enabled)
            {
                SubtitlesDebug.Log(lists == null
                    ? "Captions: no caption list for this video (SABR on, not a yt-dlp video, or video info not read yet)."
                    : $"Captions: uploaded [{string.Join(", ", lists.Uploaded?.Keys ?? Enumerable.Empty<string>())}], "
                      + $"auto-generated {lists.Automatic?.Count ?? 0} languages; dropdown {_captionOptions.Count} entries "
                      + $"[{string.Join(" | ", _captionOptions.Select(o => o.Label))}], picked "
                      + (_captionIndex >= 0 && _captionIndex < _captionOptions.Count ? $"\"{_captionOptions[_captionIndex].Label}\"" : "none") + ".");
            }
        }

        private string _debugLoggedKey = string.Empty;

        /// <summary>Debug log just ticked: start a fresh log and look up the playing video again, so every step is logged.</summary>
        internal void RestartDebugLog()
        {
            SubtitlesDebug.Clear();
            _debugLoggedKey = string.Empty;
            _captionsBuiltFor = string.Empty;
            _service.Reload();
        }

        private static string DebugTargetLanguage(XivMediaPlayer.Configuration cfg) =>
            string.IsNullOrWhiteSpace(cfg.LyricsTranslateTo) ? "en" : cfg.LyricsTranslateTo.Trim();

        /// <summary>Link for the debug log: site + path + only the v= part (no tokens or other query values).</summary>
        private static string LinkForLog(string? url)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri)) return "(none)";
            string? id = LyricsSources.YouTubeVideoId(url);
            return uri.Host + uri.AbsolutePath + (id != null && uri.Query.Contains("v=") ? "?v=" + id : string.Empty);
        }

        // Values of Configuration.LyricsDisplayMode.
        internal const int DisplayBoth = 0;
        internal const int DisplayOriginalOnly = 1;
        internal const int DisplayTranslationOnly = 2;

        internal static TranslationSettings GetTranslationSettings(XivMediaPlayer.Configuration cfg) => cfg.LyricsTranslationService switch
        {
            (int)TranslationService.DeepL => new TranslationSettings(TranslationService.DeepL, cfg.LyricsDeepLApiKey ?? string.Empty, string.Empty),
            (int)TranslationService.Microsoft => new TranslationSettings(TranslationService.Microsoft, cfg.LyricsMicrosoftApiKey ?? string.Empty, cfg.LyricsMicrosoftRegion ?? string.Empty),
            (int)TranslationService.GoogleOnly => TranslationSettings.GoogleOnly,
            _ => TranslationSettings.Automatic, // also unknown numbers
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
            bool visible = cfg.LyricsEnabled && (PreviewActive || TrackKey.Length > 0);
            if (!visible) _followKept = false;
            return visible;
        }

        public override void PreDraw()
        {
            Flags = _plugin.Config.LyricsLocked && !PreviewActive ? BaseFlags | LockedFlags : BaseFlags;
            // Following starts only once the One line view is already applied (see ApplyBoxSize).
            var cfgFollow = _plugin.Config;
            _following = cfgFollow.LyricsFollowTv && !cfgFollow.LyricsFullView && !PreviewActive && _appliedView == 0
                && _plugin.TryGetCurrentTvScreenRect(out _followMin, out _followMax);
            if (_following) Flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
            else _followKept = false;
            // A narrow TV needs a smaller minimum than the normal 240 x 60.
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = _following ? FollowMinimumSize : NormalMinimumSize,
                MaximumSize = new Vector2(3840, 2160),
            };
            CollectExtraChars();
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

            // The window font scale stays between frames: back to 1 before anything is measured.
            ImGui.SetWindowFontScale(1f);

            // One restore rule on every draw: the box has a saved free place but does not follow (unticked, Full view,
            // TV off screen, plugin reloaded): put it back. ImGui applies the size one frame later, so skip ApplyBoxSize now.
            bool restoredNow = false;
            if (cfg.LyricsFreePos is { } freePos && !_following)
            {
                Vector2 oneLine = BoxSize(false);
                ImGui.SetWindowPos(freePos);
                ImGui.SetWindowSize(oneLine);
                cfg.LyricsFreePos = null;
                cfg.Save();
                _appliedView = 0;
                _appliedSize = oneLine;
                restoredNow = true;
            }

            Vector2 followPos = default, followSize = default;
            float followScale = 1f;
            if (_following)
            {
                (followPos, followSize) = FollowBox(cfg);
                followScale = _followScale;
                if (cfg.LyricsFreePos == null)
                {
                    cfg.LyricsFreePos = ImGui.GetWindowPos(); // where the box was before it started to follow
                    cfg.Save();
                }
                ImGui.SetWindowPos(followPos);
                ImGui.SetWindowSize(followSize);
            }

            if (!restoredNow) ApplyBoxSize(cfg, _following);

            Vector2 winPos = _following ? followPos : ImGui.GetWindowPos();
            Vector2 winSize = _following ? followSize : ImGui.GetWindowSize();
            var drawList = ImGui.GetWindowDrawList();

            if (!locked && showControls)
            {
                uint border = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.35f));
                drawList.AddRect(winPos, winPos + winSize, border, 6f, ImDrawFlags.None, 1.5f);
            }

            if (cfg.LyricsFullView)
                DrawFullView(drawList, winPos, winSize, lyrics, cfg, hovered && !locked, showControls);
            else
            {
                if (_following)
                {
                    ImGui.SetWindowFontScale(followScale);
                    // ImGui cuts the text at the box's place from the last frame: cut at this frame's place instead.
                    drawList.PushClipRect(followPos, followPos + followSize, false);
                }
                DrawOneLine(drawList, winPos, winSize, lyrics, cfg);
                if (_following) drawList.PopClipRect();
                ImGui.SetWindowFontScale(1f);
            }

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

        /// <summary>
        /// Place and size of the box while it follows the TV: centred on the TV's bottom edge, on whole pixels,
        /// inside the game window. Also sets <see cref="_followScale"/>.
        /// </summary>
        private (Vector2 Pos, Vector2 Size) FollowBox(XivMediaPlayer.Configuration cfg)
        {
            Vector2 oneLine = BoxSize(false);
            float tvWidth = _followMax.X - _followMin.X;
            var settings = (oneLine, cfg.LyricsFontSizePx, cfg.LyricsTranslationScale);
            bool fresh = !_followKept || settings != _followSettings;
            if (fresh || Math.Abs(tvWidth - _followTvWidth) > _followTvWidth * 0.02f)
            {
                _followTvWidth = tvWidth;
                _followScale = Math.Clamp(tvWidth / Math.Max(1f, oneLine.X), 0.4f, 2f);
                _followSize = new Vector2(MathF.Round(tvWidth), MathF.Round(oneLine.Y * _followScale));
            }
            var anchor = new Vector2((_followMin.X + _followMax.X) / 2f, _followMax.Y);
            if (fresh || Vector2.Distance(anchor, _followAnchor) >= 1f) _followAnchor = anchor;
            _followKept = true;
            _followSettings = settings;

            // Inside the game window: move the box first, shrink it only when it is larger than the window.
            var viewport = ImGui.GetMainViewport();
            Vector2 size = Vector2.Min(_followSize, viewport.Size);
            var pos = new Vector2(MathF.Round(_followAnchor.X - (size.X / 2f)), MathF.Round(_followAnchor.Y - size.Y));
            pos = Vector2.Clamp(pos, viewport.Pos, viewport.Pos + viewport.Size - size);
            return (pos, size);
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
                // Row 2 wraps onto more lines in a narrow box: use the height the controls really took last frame.
                if (_controlsHeight > controlsHeight) controlsHeight = _controlsHeight;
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
            if (lyrics.Status == LyricsStatus.Found)
            {
                IReadOnlyList<CreditPart> credits = lyrics.Credits;
                if (lyrics.TranslationCredit != null && cfg.GetLyricsDisplayMode() != DisplayOriginalOnly)
                    credits = credits.Append(lyrics.TranslationCredit).ToList();
                if (credits.Count > 0) DrawCredits(credits, left, grey);
            }

            // Row 2: [Source or captions ▾] [One line | Full transcript] [Show ▾] [Translate to ▾] [Auto-scroll] [Retry] [Lock] [Settings]
            // Each item moves to the next line when the box is too narrow for it (fork: NhaUwU).
            _rowLeft = left;
            ImGui.SetCursorPosX(left);
            _comboOpen = false;
            if (_isYouTubeMusic) DrawSourceCombo(lyrics);
            else DrawCaptionCombo();

            NextItem(SmallButtonWidth("One line") + 2f + SmallButtonWidth("Full transcript"));
            if (ViewButton("One line##lyrview", !cfg.LyricsFullView)) SetFullView(false);
            ImGui.SameLine(0f, 2f);
            if (ViewButton("Full transcript##lyrview", cfg.LyricsFullView)) SetFullView(true);

            DrawTranslationControls();
            DrawControlsTail(lyrics);

            _sourceComboOpen = _comboOpen;
            _controlsHeight = ImGui.GetCursorPosY() + 2f;
        }

        // Show modes, same order and names as Settings → Subtitles → Show.
        private static readonly string[] ShowModeNames = { "Original + translation", "Original only", "Translation only" };

        /// <summary>[Show ▾] [Translate to ▾] on the hover row: the same settings as Settings → Subtitles.</summary>
        private void DrawTranslationControls()
        {
            var cfg = _plugin.Config;
            float spacing = ImGui.GetStyle().ItemSpacing.X;
            float arrow = ImGui.GetFrameHeight() + 16f;

            float showWidth = 0f;
            foreach (string n in ShowModeNames) showWidth = Math.Max(showWidth, ImGui.CalcTextSize(n).X);
            showWidth += arrow;
            NextItem(ImGui.CalcTextSize("Show").X + spacing + showWidth);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Show");
            ImGui.SameLine();
            int mode = cfg.GetLyricsDisplayMode();
            ImGui.SetNextItemWidth(showWidth);
            if (ImGui.BeginCombo("##lyrshow", ShowModeNames[Math.Clamp(mode, 0, ShowModeNames.Length - 1)]))
            {
                _comboOpen = true;
                for (int i = 0; i < ShowModeNames.Length; i++)
                {
                    if (ImGui.Selectable(ShowModeNames[i] + "##lyrshow" + i, i == mode))
                    {
                        cfg.LyricsDisplayMode = i;
                        cfg.Save();
                    }
                }
                ImGui.EndCombo();
            }

            string code = string.IsNullOrWhiteSpace(cfg.LyricsTranslateTo) ? "en" : cfg.LyricsTranslateTo.Trim();
            float langWidth = Math.Max(150f, ImGui.CalcTextSize(LyricsLanguages.NameOf(code)).X + arrow);
            NextItem(ImGui.CalcTextSize("Translate to").X + spacing + langWidth);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Translate to");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(langWidth);
            if (LanguagePicker.Draw("##lyrlang", ref code, out bool langOpen))
            {
                cfg.LyricsTranslateTo = code;
                cfg.Save();
            }
            if (langOpen) _comboOpen = true;
        }

        private float _rowLeft = 8f;
        private bool _comboOpen;
        private float _controlsHeight;

        /// <summary>Instead of SameLine before an item of this width: same line if it fits, else the next line.</summary>
        private void NextItem(float width, float spacing = -1f)
        {
            if (spacing < 0f) spacing = ImGui.GetStyle().ItemSpacing.X;
            float lastRight = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X;
            float rowRight = ImGui.GetWindowWidth() - _rowLeft;
            if (lastRight + spacing + width <= rowRight) ImGui.SameLine(0f, spacing);
            else ImGui.SetCursorPosX(_rowLeft);
        }

        private static float SmallButtonWidth(string label) =>
            ImGui.CalcTextSize(label).X + (ImGui.GetStyle().FramePadding.X * 2f);

        /// <summary>YouTube Music links: the lyrics Source dropdown (remembered).</summary>
        private void DrawSourceCombo(TrackLyrics lyrics)
        {
            var cfg = _plugin.Config;
            var selected = LyricsSources.FromConfig(cfg.LyricsSource);
            string comboLabel = selected == LyricsSourceKind.Auto && lyrics.Status == LyricsStatus.Found
                ? "Auto: " + LyricsSources.Name(lyrics.UsedSource)
                : LyricsSources.Name(selected);
            ImGui.SetNextItemWidth(Math.Max(150f, ImGui.CalcTextSize(comboLabel).X + ImGui.GetFrameHeight() + 16f));
            if (ImGui.BeginCombo("##lyrsource", comboLabel))
            {
                _comboOpen = true;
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
        }

        /// <summary>Other links: the video's caption tracks (picked per video).</summary>
        private void DrawCaptionCombo()
        {
            string label = _captionIndex >= 0 && _captionIndex < _captionOptions.Count ? _captionOptions[_captionIndex].Label : "No subtitles";
            ImGui.SetNextItemWidth(Math.Max(150f, ImGui.CalcTextSize(label).X + ImGui.GetFrameHeight() + 16f));
            if (_captionOptions.Count == 0) ImGui.BeginDisabled();
            if (ImGui.BeginCombo("##lyrcaptions", label))
            {
                _comboOpen = true;
                for (int i = 0; i < _captionOptions.Count; i++)
                {
                    if (ImGui.Selectable(_captionOptions[i].Label + "##lyrcap" + i, i == _captionIndex))
                        _captionIndex = i;
                }
                ImGui.EndCombo();
            }
            if (_captionOptions.Count == 0) ImGui.EndDisabled();
        }

        /// <summary>Rest of the second hover row: [Auto-scroll] [Retry] [Lock] [Settings].</summary>
        private void DrawControlsTail(TrackLyrics lyrics)
        {
            var cfg = _plugin.Config;
            if (cfg.LyricsFullView && lyrics.Status == LyricsStatus.Found && lyrics.IsTimed)
            {
                NextItem(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize("Auto-scroll").X);
                ImGui.Checkbox("Auto-scroll##lyr", ref _autoScroll);
            }

            DrawRetryButton();
            NextItem(SmallButtonWidth("Lock"));
            if (ImGui.SmallButton("Lock##lyr"))
            {
                cfg.LyricsLocked = true;
                _previewOn = false;
                cfg.Save();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Lock the box in place and let clicks go through it.\nUnlock in /media → Subtitles.");
            NextItem(SmallButtonWidth("Settings"));
            if (ImGui.SmallButton("Settings##lyr")) _plugin.OpenSettingsWindow();
        }

        private const int RetryWaitMs = 15000;
        private long _retryReadyAt; // Environment.TickCount64; kept when the song changes

        /// <summary>Search and translate again; grey for 15 s after a click, and when nothing is playing.</summary>
        private void DrawRetryButton()
        {
            long left = _retryReadyAt - Environment.TickCount64;
            string label = left > 0 ? $"Retry ({(left + 999) / 1000})" : "Retry";
            // Same width with and without the countdown: the text is centred by the side padding.
            float width = SmallButtonWidth("Retry (88)");
            NextItem(width);
            bool disabled = left > 0 || TrackKey.Length == 0;
            var padding = new Vector2((width - ImGui.CalcTextSize(label).X) / 2f, ImGui.GetStyle().FramePadding.Y);
            if (disabled) ImGui.BeginDisabled();
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, padding);
            if (ImGui.SmallButton(label + "###lyrretry"))
            {
                _retryReadyAt = Environment.TickCount64 + RetryWaitMs;
                LyricsTranslator.EndGooglePause();
                _service.Reload();
            }
            ImGui.PopStyleVar();
            if (disabled) ImGui.EndDisabled();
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
        private void ApplyBoxSize(XivMediaPlayer.Configuration cfg, bool following)
        {
            // One line default height: controls on top + lyric line + translation line + padding.
            float controls, lyricH, transH;
            using (PushFont(_uiFont)) controls = 6f + ImGui.GetTextLineHeightWithSpacing() + ImGui.GetFrameHeightWithSpacing() + 4f;
            using (PushFont(_lyricFont)) lyricH = ImGui.GetTextLineHeight();
            using (PushFont(_translationFont)) transH = ImGui.GetTextLineHeight();
            _oneLineDefaultHeight = controls + (lyricH * 1.15f) + transH + 26f;

            // Following: the code sets the place and size every frame. Moving or saving here would store the followed
            // size as if the user had dragged the corner.
            if (following) return;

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
            long raw = _plugin.GetDisplayTimeMs();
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

        /// <summary>
        /// Word wrap with the current font. A "word" wider than the box (Japanese / Chinese lines have no spaces)
        /// is broken between characters.
        /// </summary>
        private static List<string> Wrap(string text, float maxWidth)
        {
            var rows = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return rows;
            string row = string.Empty;
            foreach (string word in SplitLongWords(text.Split(' ', StringSplitOptions.RemoveEmptyEntries), maxWidth))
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

        /// <summary>Words wider than <paramref name="maxWidth"/> cut into pieces that fit (never inside a surrogate pair).</summary>
        private static IEnumerable<string> SplitLongWords(IEnumerable<string> words, float maxWidth)
        {
            foreach (string word in words)
            {
                if (ImGui.CalcTextSize(word).X <= maxWidth)
                {
                    yield return word;
                    continue;
                }
                int start = 0;
                for (int i = 1; i <= word.Length; i++)
                {
                    if (i < word.Length && char.IsLowSurrogate(word[i])) continue;
                    if (i == word.Length)
                    {
                        yield return word.Substring(start);
                        break;
                    }
                    if (ImGui.CalcTextSize(word.Substring(start, i - start + 1)).X > maxWidth && i > start)
                    {
                        yield return word.Substring(start, i - start);
                        start = i;
                    }
                }
            }
        }

        /// <summary>
        /// Adds every character of the current track's text (lyrics, translations, titles, credits) that the base
        /// glyph ranges don't cover. A new track starts a new set, so the fonts only ever hold one track's extras.
        /// </summary>
        private void CollectExtraChars()
        {
            TrackLyrics lyrics = _service.Current;
            string title = _plugin.CurrentMediaTitle ?? string.Empty;
            if (ReferenceEquals(lyrics, _scannedLyrics) && title == _scannedTitle) return;
            _scannedLyrics = lyrics;
            _scannedTitle = title;

            if (lyrics.Key != _extraCharsFor)
            {
                _extraCharsFor = lyrics.Key;
                if (_extraChars.Count > 0)
                {
                    _extraChars.Clear();
                    _extraVersion++;
                }
            }

            bool added = false;
            void Scan(string? text)
            {
                if (string.IsNullOrEmpty(text)) return;
                foreach (char ch in text)
                {
                    int c = ch;
                    if (char.IsSurrogate(ch) || c < 0x20 || InBaseRanges(c)) continue; // ImGui ranges are 16-bit
                    if (_extraChars.Add(c)) added = true;
                }
            }
            Scan(title);
            Scan(lyrics.Title);
            Scan(lyrics.Message);
            foreach (LyricLine line in lyrics.Lines) Scan(line.Text);
            if (lyrics.Translations != null) foreach (string? t in lyrics.Translations) Scan(t);
            foreach (CreditPart part in lyrics.Credits) Scan(part.Text);
            if (added) _extraVersion++;
        }

        private static bool InBaseRanges(int c)
        {
            for (int i = 0; i + 1 < GlyphRanges.Length && GlyphRanges[i] != 0; i += 2)
                if (c >= GlyphRanges[i] && c <= GlyphRanges[i + 1]) return true;
            return false;
        }

        /// <summary>Base ranges + the extra characters (neighbours merged into one range), 0-terminated.</summary>
        internal static ushort[] BuildRanges(IEnumerable<int> extra)
        {
            var list = new List<ushort>();
            for (int i = 0; i + 1 < GlyphRanges.Length && GlyphRanges[i] != 0; i += 2)
            {
                list.Add(GlyphRanges[i]);
                list.Add(GlyphRanges[i + 1]);
            }
            int start = -1, prev = -1;
            foreach (int c in extra)
            {
                if (start >= 0 && c == prev + 1)
                {
                    prev = c;
                    continue;
                }
                if (start >= 0)
                {
                    list.Add((ushort)start);
                    list.Add((ushort)prev);
                }
                start = prev = c;
            }
            if (start >= 0)
            {
                list.Add((ushort)start);
                list.Add((ushort)prev);
            }
            list.Add(0);
            return list.ToArray();
        }

        /// <summary>
        /// (Re)builds the fonts when a size setting changes (after it stays still for 0.4 s) or when the track
        /// needs characters the fonts don't have yet (right away).
        /// </summary>
        private void EnsureFonts()
        {
            var cfg = _plugin.Config;
            int size = Math.Clamp(cfg.LyricsFontSizePx, 12, 96);
            float scale = Math.Clamp(cfg.LyricsTranslationScale, 0.4f, 1.2f);
            long now = Environment.TickCount64;

            int fullSize = FullFontSize(cfg);
            bool sizesSame = size == _builtFontSize && fullSize == _builtFullFontSize && Math.Abs(scale - _builtTranslationScale) < 0.001f;
            bool glyphsSame = _extraVersion == _builtExtraVersion;
            if (_lyricFont != null && sizesSame && glyphsSame) return;

            if (_lyricFont != null && !sizesSame)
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
            if (!glyphsSame || _uiFont == null)
            {
                _builtExtraVersion = _extraVersion;
                _currentRanges = BuildRanges(_extraChars);
                _uiFont?.Dispose();
                ushort[] uiRanges = _currentRanges;
                float uiPx = _pluginInterface.UiBuilder.FontDefaultSizePx;
                _uiFont = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                    tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkRegular, new SafeFontConfig { SizePx = uiPx, GlyphRanges = uiRanges })));
            }
            ushort[] ranges = _currentRanges;
            float lyricPx = size;
            float transPx = MathF.Max(10f, size * scale);
            _lyricFont = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkMedium, new SafeFontConfig { SizePx = lyricPx, GlyphRanges = ranges })));
            _translationFont = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkRegular, new SafeFontConfig { SizePx = transPx, GlyphRanges = ranges })));
            float fullPx = fullSize;
            float fullTransPx = MathF.Max(10f, fullSize * scale);
            _fullLyricFont = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkMedium, new SafeFontConfig { SizePx = fullPx, GlyphRanges = ranges })));
            _fullTranslationFont = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkRegular, new SafeFontConfig { SizePx = fullTransPx, GlyphRanges = ranges })));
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
