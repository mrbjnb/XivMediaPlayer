using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using XivMediaPlayer.Localization;

namespace XivMediaPlayer.Windows
{
    internal class SettingsWindow : Window
    {
        private Plugin _plugin;
        private Action _onVolumeFix;
        // Save window for "Export error log" (fork: NhaUwU).
        private readonly Dalamud.Interface.ImGuiFileDialog.FileDialogManager _fileDialog = new();

        public SettingsWindow(Plugin plugin, Action onVolumeFix = null) :
          base("Media Player Settings", ImGuiWindowFlags.NoCollapse, false)
        {
            _plugin = plugin;
            _onVolumeFix = onVolumeFix;
            Size = new Vector2(440, 520);
            SizeCondition = ImGuiCond.FirstUseEver;
        }

        private string Localize(string text) => _plugin.Translate(text);

        public override void Draw()
        {
            WindowName = Localize("Media Player Settings");
            _ = _plugin.TranslationRevision;
            _fileDialog.Draw();

            if (ImGui.BeginTabBar("MediaPlayerSettingsTabs"))
            {
                if (ImGui.BeginTabItem(Localize("General")))
                {
                    DrawGeneralTab();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem(Localize("Display")))
                {
                    DrawDisplayTab();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem(Localize("Outdoor")))
                {
                    DrawOutdoorTab();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem(Localize("Sources")))
                {
                    DrawSourcesTab();
                    ImGui.EndTabItem();
                }
                if (Networking.ServerFeatures.DiscordLogin && ImGui.BeginTabItem(Localize("Discord")))
                {
                    DrawDiscordTab();
                    ImGui.EndTabItem();
                }
                if (Networking.ServerFeatures.WatchPartyEvents && ImGui.BeginTabItem(Localize("Watch Parties")))
                {
                    ImGui.TextUnformatted("Open the Watch Party community directory to browse or host events:");
                    if (ImGui.Button(Localize("Open Watch Party Directory")))
                    {
                        _plugin.ToggleWatchPartyWindow();
                    }
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem(Localize("Subtitles")))
                {
                    DrawLyricsTab();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem(Localize("Advanced")))
                {
                    DrawAdvancedTab();
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }

            ImGui.Spacing();
            ImGui.Separator();
            DrawAboutSection();
            DrawSafeModePopup();
        }

        private void DrawTranslationStatus(int langIdx)
        {
            if (langIdx == (int)LanguageEnum.English)
            {
                ImGui.TextColored(new Vector4(0.6f, 0.6f, 0.6f, 1f), Localize("English selected — no online translation needed."));
                return;
            }

            int cached = Translator.GetCachedCount((LanguageEnum)langIdx);
            if (!string.IsNullOrWhiteSpace(Translator.LastErrorMessage))
            {
                ImGui.TextColored(new Vector4(1f, 0.35f, 0.35f, 1f),
                  _plugin.Config.DevMode
                    ? string.Format(Localize("Translation server unreachable. UI stays in English until {0} responds."), Translator.ServerUrlDisplay)
                    : Localize("Translation server unreachable. UI stays in English until the translation service responds."));
                ImGui.TextWrapped(Translator.LastErrorMessage);
            }
            else if (Translator.ServerRespondedSuccessfully || cached > 0)
            {
                ImGui.TextColored(new Vector4(0.4f, 1f, 0.5f, 1f),
                  string.Format(Localize("{0} strings cached. New text appears as it is translated."), cached));
                if (Translator.PendingRequestCount > 0)
                {
                    ImGui.TextColored(new Vector4(1f, 0.85f, 0.3f, 1f),
                      string.Format(Localize("Fetching translations... ({0} in progress)"), Translator.PendingRequestCount));
                }
            }
            else
            {
                ImGui.TextColored(new Vector4(1f, 0.85f, 0.3f, 1f), Localize("Contacting translation server..."));
            }
        }

        private void DrawGeneralTab()
        {
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Language"));
            ImGui.Separator();

            int langIdx = Math.Clamp(_plugin.Config.UiLanguage, 0, Translator.LanguageStringsDisplay.Length - 1);
            if (ImGui.Combo(Localize("Interface Language"), ref langIdx, Translator.LanguageStringsDisplay, Translator.LanguageStringsDisplay.Length))
            {
                _plugin.Config.UiLanguage = langIdx;
                _plugin.Config.Save();
                _plugin.ApplyUiLanguageFromConfig();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("Choose the language for plugin menus and controls. Translations are fetched online and cached locally."));
            }

            DrawTranslationStatus(langIdx);

            if (_plugin.Config.DevMode)
            {
                ImGui.Spacing();
                ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Developer"));
                ImGui.Separator();

                string translationServerUrl = _plugin.Config.TranslationServerUrl ?? Configuration.DefaultTranslationServerUrl;
                if (ImGui.InputText(Localize("Translation Server URL"), ref translationServerUrl, 256))
                {
                    _plugin.Config.TranslationServerUrl = translationServerUrl;
                    _plugin.Config.Save();
                    _plugin.ApplyUiLanguageFromConfig();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(Localize("Override the RoleplayingQuestCore-compatible translation proxy (e.g. local loopback or LAN IP)."));
                }
            }

            ImGui.Spacing();
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Audio"));
            ImGui.Separator();

            float volume = _plugin.Config.LivestreamVolume;
            if (ImGui.SliderFloat(Localize("Stream Volume"), ref volume, 0f, 3f))
            {
                _plugin.Config.LivestreamVolume = volume;
                if (_plugin.MediaManager != null)
                {
                    _plugin.MediaManager.LiveStreamVolume = volume;
                }
                _plugin.Config.Save();
            }

            if (_onVolumeFix != null && ImGui.Button(Localize("Fix Game Volume")))
            {
                _onVolumeFix.Invoke();
            }

            bool spatialAudio = _plugin.Config.SpatialAudioEnabled;
            if (ImGui.Checkbox(Localize("Enable 3D Spatial Audio"), ref spatialAudio))
            {
                _plugin.Config.SpatialAudioEnabled = spatialAudio;
                _plugin.Config.Save();
                _plugin.DoRefreshCurrentMedia();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("Dynamically pans audio to simulate physical TV locations. If you experience A/V sync issues, disable this."));
            }

            bool desktopAudioVisuals = _plugin.Config.DesktopAudioVisualsEnabled;
            if (ImGui.Checkbox(Localize("Desktop audio for visual effects"), ref desktopAudioVisuals))
            {
                _plugin.Config.DesktopAudioVisualsEnabled = desktopAudioVisuals;
                _plugin.Config.Save();
                _plugin.MediaManager?.SetDesktopAudioVisualsEnabled(desktopAudioVisuals);
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("Listen to your default Windows playback device so Audio Pulse/Spectrum effects react to whatever is playing on your PC, even when spatial audio is off."));
            }

            ImGui.Spacing();
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Playback"));
            ImGui.Separator();

            bool defaultOpen = _plugin.Config.DefaultVideoOpen == 0;
            if (ImGui.Checkbox(Localize("Open video window by default when stream starts"), ref defaultOpen))
            {
                _plugin.Config.DefaultVideoOpen = defaultOpen ? 0 : 1;
                _plugin.Config.Save();
            }

            bool autoResume = _plugin.Config.AutoResumeMedia;
            if (ImGui.Checkbox(Localize("Auto-resume media when entering locations"), ref autoResume))
            {
                _plugin.Config.AutoResumeMedia = autoResume;
                _plugin.Config.Save();
            }

            int seekIncrement = _plugin.Config.SeekIncrementSeconds;
            if (ImGui.SliderInt(Localize("Seek Increment (seconds)"), ref seekIncrement, 1, 60))
            {
                _plugin.Config.SeekIncrementSeconds = seekIncrement;
                _plugin.Config.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("How many seconds the << and >> buttons skip."));
            }

            ImGui.Spacing();
            if (ImGui.Button(Localize("Clear Watch History")))
            {
                _plugin.Config.WatchHistory.Clear();
                _plugin.Config.Save();
                _plugin.PrintChat("[Media Player] Watch history cleared.");
            }
        }

        private void DrawDisplayTab()
        {
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Rendering"));
            ImGui.Separator();

            bool tvGlow = _plugin.Config.TvGlowEnabled;
            if (ImGui.Checkbox(Localize("Enable TV Glow (Ambient Lighting)"), ref tvGlow))
            {
                _plugin.Config.TvGlowEnabled = tvGlow;
                _plugin.Config.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("Enables the realistic ambient light that shines on the walls around the TV."));
            }

            int glowRangePercent = (int)MathF.Round(Math.Clamp(_plugin.Config.TvGlowRange, 0.1f, 1.5f) * 100f);
            if (ImGui.SliderInt(Localize("TV Glow Range"), ref glowRangePercent, 10, 150, "%d%%"))
            {
                _plugin.Config.TvGlowRange = Math.Clamp(glowRangePercent / 100f, 0.1f, 1.5f);
                _plugin.Config.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("How far the TV glow reaches around the screen (walls and floor). 100% = original size."));
            }

            bool uiCulling = _plugin.Config.EnableUiCulling;
            if (ImGui.Checkbox(Localize("Enable UI Culling"), ref uiCulling))
            {
                _plugin.Config.EnableUiCulling = uiCulling;
                _plugin.Config.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("When enabled, the TV will render underneath the games user interface. Disable as a last resort to Reshade ruining the UI buffer."));
            }

            bool strictMasking = _plugin.Config.UIBlendThreshold > 0.5f;
            if (ImGui.Checkbox(Localize("Strict UI Masking (AMD Fix / Invisible Drop Shadows)"), ref strictMasking))
            {
                _plugin.Config.UIBlendThreshold = strictMasking ? (171.0f / 255.0f) : 0.0f;
                _plugin.Config.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("Enable this if you have an AMD card and notice that the TV does not render. UI dropshadows are lost."));
            }

            bool disableUiBlock = _plugin.Config.DisableUIBlockDetection;
            if (ImGui.Checkbox(Localize("Disable UI Block Detection"), ref disableUiBlock))
            {
                _plugin.Config.DisableUIBlockDetection = disableUiBlock;
                _plugin.Config.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("Allows clicking the TV even if the game UI overlaps it. Useful if your visual mods heavily interfere with UI mask detection."));
            }

            bool enableWanderersCampfireFix = _plugin.Config.EnableWanderersCampfireFix;
            if (ImGui.Checkbox(Localize("Enable Wanderer's Campfire Fix (For Modded Campfires)"), ref enableWanderersCampfireFix))
            {
                _plugin.Config.EnableWanderersCampfireFix = enableWanderersCampfireFix;
                _plugin.Config.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("Enable this if you use modded skybox mods that replace Wanderer's Campfire."));
            }
        }

        private void DrawOutdoorTab()
        {
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Public Screens"));
            ImGui.Separator();

            bool enableOutdoor = _plugin.Config.EnableOutdoorPublicScreens;
            if (ImGui.Checkbox(Localize("Enable Public Outdoor Screens"), ref enableOutdoor))
            {
                _plugin.Config.EnableOutdoorPublicScreens = enableOutdoor;
                _plugin.Config.Save();
                _plugin.HandleOutdoorSettingToggled();
            }

            bool safeMode = _plugin.Config.OnlySafeDomainsPublicScreens;
            if (ImGui.Checkbox(Localize("Safe Mode (Only allow safe domains outside)"), ref safeMode))
            {
                if (!safeMode)
                {
                    ImGui.OpenPopup("DisableSafeModeWarning");
                }
                else
                {
                    _plugin.Config.OnlySafeDomainsPublicScreens = true;
                    _plugin.Config.Save();
                }
            }
            ImGui.TextColored(new Vector4(0.5f, 0.5f, 0.5f, 1f),
              Localize("Blocks unverified URLs on outdoor screens to prevent abuse."));

            ImGui.Spacing();
            bool showGrid = _plugin.Config.ShowOutdoorGridDebug;
            if (ImGui.Checkbox(Localize("Show Outdoor Grid Overlay (Debug)"), ref showGrid))
            {
                _plugin.Config.ShowOutdoorGridDebug = showGrid;
                _plugin.Config.Save();
            }
        }

        private void DrawSourcesTab()
        {
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("yt-dlp"));
            ImGui.Separator();

            string[] qualityLabels = new string[] { "360p", "480p", "720p", "1080p", Localize("Best") };
            int[] qualityValues = new int[] { 360, 480, 720, 1080, 0 };
            int currentQualityIdx = Array.IndexOf(qualityValues, _plugin.Config.PreferredQuality);
            if (currentQualityIdx < 0) currentQualityIdx = 2;
            if (ImGui.Combo(Localize("Preferred Quality"), ref currentQualityIdx, qualityLabels, qualityLabels.Length))
            {
                _plugin.Config.PreferredQuality = qualityValues[currentQualityIdx];
                _plugin.Config.Save();
            }

            bool sabrProxy = _plugin.Config.EnableSabrProxy;
            if (ImGui.Checkbox(Localize("YouTube SABR mode"), ref sabrProxy))
            {
                _plugin.Config.EnableSabrProxy = sabrProxy;
                if (_plugin.YtDlpManager != null)
                {
                    _plugin.YtDlpManager.EnableSabrProxy = sabrProxy;
                    if (sabrProxy)
                    {
                        _ = Task.Run(async () => await _plugin.YtDlpManager.EnsureAvailableAsync());
                    }
                }
                _plugin.Config.Save();
            }
            ImGui.TextWrapped(
              Localize("Videos: buffered local download for reliable playback and seeking. Live streams are detected automatically and play via HLS instead. SABR mode may not work without an account."));

            DrawYouTubeHelperSection();

            ImGui.Spacing();
            ImGui.TextColored(new Vector4(0.5f, 0.5f, 0.5f, 1f),
              Localize("yt-dlp is automatically downloaded and updated."));
        }

        private void DrawYouTubeHelperSection()
        {
            if (!_plugin.Config.EnableSabrProxy || _plugin.YtDlpManager == null)
            {
                return;
            }

            ImGui.Spacing();
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("YouTube helper"));
            ImGui.Separator();

            var yt = _plugin.YtDlpManager;
            if (yt.IsPoTokenServerReady)
            {
                ImGui.TextColored(new Vector4(0.4f, 1f, 0.4f, 1f), Localize("Status: Ready"));
            }
            else
            {
                ImGui.TextColored(new Vector4(1f, 0.7f, 0.3f, 1f), Localize("Status: Setup needed"));
                ImGui.TextWrapped(
                  Localize("If a Windows popup asked about internet access and you clicked Block or No, use the button below. No game restart required."));
            }

            if (yt.IsYouTubeSetupRunning)
            {
                ImGui.Spacing();
                ImGui.TextWrapped(Localize("Setting up... This can take 1–2 minutes. If Windows asks to allow internet access, click Allow."));
            }
            else if (ImGui.Button(Localize("Fix YouTube setup")))
            {
                _plugin.RetryYouTubeSetup();
            }
        }

        // Subtitles / lyrics (fork: NhaUwU). Translation targets: XivMediaPlayer.Lyrics.LyricsLanguages (Latin letters only).
        // In list order; the saved number of each entry is in LyricsServiceValues.
        private static readonly string[] LyricsServiceNames = { "Automatic (Unison, then Google)", "Google Translate only", "DeepL", "Microsoft Translator" };
        private static readonly XivMediaPlayer.Lyrics.TranslationService[] LyricsServiceValues =
        {
            XivMediaPlayer.Lyrics.TranslationService.Automatic,
            XivMediaPlayer.Lyrics.TranslationService.GoogleOnly,
            XivMediaPlayer.Lyrics.TranslationService.DeepL,
            XivMediaPlayer.Lyrics.TranslationService.Microsoft,
        };

        private static void OpenUrl(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch { }
        }


        /// <summary>Box width/height sliders for one view of the lyrics box (same values as dragging its corner).</summary>
        private void DrawLyricsBoxSize(bool full)
        {
            var cfg = _plugin.Config;
            Vector2 size = _plugin.LyricsWindow.BoxSize(full);
            int w = (int)MathF.Round(size.X);
            int h = (int)MathF.Round(size.Y);
            string id = full ? "##lyrfull" : "##lyroneline";
            bool changed = ImGui.SliderInt(Localize("Box width (px)") + id, ref w, 240, 3840);
            changed |= ImGui.SliderInt(Localize("Box height (px)") + id, ref h, 60, 2160);
            if (changed)
            {
                if (full) cfg.LyricsFullSize = new Vector2(w, h);
                else cfg.LyricsOneLineSize = new Vector2(w, h);
                cfg.Save();
            }
        }

        private void DrawLyricsTab()
        {
            var cfg = _plugin.Config;

            bool enabled = cfg.LyricsEnabled;
            if (ImGui.Checkbox(Localize("Show subtitles"), ref enabled))
            {
                cfg.LyricsEnabled = enabled;
                cfg.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("YouTube Music: lyrics. YouTube: captions."));
            }

            bool locked = cfg.LyricsLocked;
            if (ImGui.Checkbox(Localize("Lock the box (click-through)"), ref locked))
            {
                cfg.LyricsLocked = locked;
                cfg.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("Locked: the box can't be moved or resized and mouse clicks go through it. Unlock it to move it again."));
            }

            bool previewOn = _plugin.LyricsWindow.PreviewOn;
            if (ImGui.Checkbox(Localize("Show box to move it"), ref previewOn))
            {
                _plugin.LyricsWindow.PreviewOn = previewOn;
                if (previewOn && !cfg.LyricsEnabled)
                {
                    cfg.LyricsEnabled = true;
                    cfg.Save();
                }
            }

            bool followTv = cfg.LyricsFollowTv;
            if (ImGui.Checkbox(Localize("Follow the TV"), ref followTv))
            {
                cfg.LyricsFollowTv = followTv;
                cfg.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("One line view only: the box sits on the bottom edge of the TV, as wide as the TV, and grows and shrinks with it. It can't be moved while it follows. Untick to move it yourself."));
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.TextUnformatted(Localize("Look"));

            ImGui.TextDisabled(Localize("One line"));
            int fontSize = cfg.LyricsFontSizePx;
            if (ImGui.SliderInt(Localize("Font size (px)") + "##lyroneline", ref fontSize, 12, 96))
            {
                cfg.LyricsFontSizePx = fontSize;
                cfg.Save();
            }
            DrawLyricsBoxSize(full: false);

            ImGui.TextDisabled(Localize("Full transcript"));
            int fullFont = XivMediaPlayer.Windows.LyricsWindow.FullFontSize(cfg);
            if (ImGui.SliderInt(Localize("Font size (px)") + "##lyrfull", ref fullFont, 12, 96))
            {
                cfg.LyricsFullFontSizePx = fullFont;
                cfg.Save();
            }
            DrawLyricsBoxSize(full: true);
            ImGui.Spacing();

            float transScale = cfg.LyricsTranslationScale * 100f;
            if (ImGui.SliderFloat(Localize("Translation size (%)"), ref transScale, 40f, 120f, "%.0f"))
            {
                cfg.LyricsTranslationScale = transScale / 100f;
                cfg.Save();
            }

            Vector4 textColor = cfg.LyricsTextColor;
            if (ImGui.ColorEdit4(Localize("Lyrics color"), ref textColor, ImGuiColorEditFlags.NoInputs))
            {
                cfg.LyricsTextColor = textColor;
                cfg.Save();
            }

            Vector4 transColor = cfg.LyricsTranslationColor;
            if (ImGui.ColorEdit4(Localize("Translation color"), ref transColor, ImGuiColorEditFlags.NoInputs))
            {
                cfg.LyricsTranslationColor = transColor;
                cfg.Save();
            }

            float bgOpacity = cfg.LyricsBackgroundOpacity;
            if (ImGui.SliderFloat(Localize("Background box opacity"), ref bgOpacity, 0f, 1f, "%.2f"))
            {
                cfg.LyricsBackgroundOpacity = bgOpacity;
                cfg.Save();
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.TextUnformatted(Localize("Translation"));

            string[] showModes = { Localize("Original + translation"), Localize("Original only"), Localize("Translation only") };
            int showMode = cfg.GetLyricsDisplayMode();
            if (ImGui.Combo(Localize("Show"), ref showMode, showModes, showModes.Length))
            {
                cfg.LyricsDisplayMode = showMode;
                cfg.Save();
            }

            string langCode = string.IsNullOrWhiteSpace(cfg.LyricsTranslateTo) ? "en" : cfg.LyricsTranslateTo;
            if (LanguagePicker.Draw(Localize("Translate to"), ref langCode))
            {
                cfg.LyricsTranslateTo = langCode;
                cfg.Save();
            }

            // Unknown saved numbers count as Automatic (first in the list).
            int service = cfg.LyricsTranslationService;
            int selected = Math.Max(0, Array.FindIndex(LyricsServiceValues, v => (int)v == service));
            if (ImGui.BeginCombo(Localize("Translation service"), LyricsServiceNames[selected]))
            {
                for (int i = 0; i < LyricsServiceNames.Length; i++)
                {
                    if (ImGui.Selectable(LyricsServiceNames[i] + "##lyrservice" + i, i == selected))
                    {
                        service = (int)LyricsServiceValues[i];
                        cfg.LyricsTranslationService = service;
                        cfg.Save();
                    }
                    if (LyricsServiceValues[i] == XivMediaPlayer.Lyrics.TranslationService.Automatic && ImGui.IsItemHovered())
                        ImGui.SetTooltip(Localize("YouTube Music songs: Unison first, then Google. Subtitles of other videos: Google only."));
                }
                ImGui.EndCombo();
            }

            if (service == 1) // DeepL
            {
                string key = cfg.LyricsDeepLApiKey ?? string.Empty;
                if (ImGui.InputText(Localize("API key") + "##deeplkey", ref key, 200, ImGuiInputTextFlags.Password))
                {
                    cfg.LyricsDeepLApiKey = key.Trim();
                    cfg.Save();
                }
                ImGui.SameLine();
                if (ImGui.Button(Localize("Get key") + "##deepl")) OpenUrl("https://www.deepl.com/your-account/keys");
            }
            else if (service == 2) // Microsoft Translator
            {
                string key = cfg.LyricsMicrosoftApiKey ?? string.Empty;
                if (ImGui.InputText(Localize("API key") + "##mskey", ref key, 200, ImGuiInputTextFlags.Password))
                {
                    cfg.LyricsMicrosoftApiKey = key.Trim();
                    cfg.Save();
                }
                ImGui.SameLine();
                if (ImGui.Button(Localize("Get key") + "##ms")) OpenUrl("https://portal.azure.com/#create/Microsoft.CognitiveServicesTextTranslation");

                string region = cfg.LyricsMicrosoftRegion ?? string.Empty;
                if (ImGui.InputText(Localize("Region") + "##msregion", ref region, 64))
                {
                    cfg.LyricsMicrosoftRegion = region.Trim();
                    cfg.Save();
                }
            }

            // Subtitles debug log (fork: NhaUwU): only subtitle lines, separate from Advanced → Export error log.
            ImGui.Spacing();
            ImGui.Separator();
            bool debugLog = cfg.SubtitlesDebugLog;
            if (ImGui.Checkbox(Localize("Debug log") + "##subsdebug", ref debugLog))
            {
                cfg.SubtitlesDebugLog = debugLog;
                cfg.Save();
                XivMediaPlayer.Lyrics.SubtitlesDebug.Enabled = debugLog;
                if (debugLog) _plugin.LyricsWindow.RestartDebugLog();
            }
            if (debugLog)
            {
                ImGui.SameLine();
                if (ImGui.Button(Localize("Export subtitles log")))
                {
                    _fileDialog.SaveFileDialog(Localize("Export subtitles log"), ".txt", $"XIVMediaPlayer-subtitles-{DateTime.Now:yyyy-MM-dd}", ".txt",
                        (ok, path) =>
                        {
                            if (!ok) return;
                            var (saved, message) = _plugin.ExportSubtitlesLog(path);
                            if (saved) _plugin.PrintChat("[Media Player] Subtitles log saved: " + message);
                            else _plugin.PrintErrorChat("[Media Player] Could not save the subtitles log: " + message);
                        });
                }
            }
        }

        private void DrawAdvancedTab()
        {
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Debug"));
            ImGui.Separator();

            unsafe
            {
                var housingMgr = FFXIVClientStructs.FFXIV.Client.Game.HousingManager.Instance();
                if (housingMgr != null && !housingMgr->IsInside() && housingMgr->GetCurrentPlot() >= 0 && housingMgr->GetCurrentWard() >= 0)
                {
                    ImGui.TextColored(new Vector4(0.4f, 1f, 0.4f, 1f), string.Format(Localize("You are standing in Plot {0}"), housingMgr->GetCurrentPlot() + 1));
                }
            }

            string locationKey = _plugin.LocationKey;
            ImGui.TextColored(new Vector4(0.7f, 0.7f, 0.7f, 1f), Localize("Placement Key:"));
            ImGui.SameLine();
            ImGui.Text(locationKey ?? Localize("Unknown"));
            if (locationKey != null)
            {
                ImGui.SameLine();
                if (ImGui.Button(Localize("Copy##copyloc")))
                {
                    ImGui.SetClipboardText(locationKey);
                }
            }

            if (_plugin.CurrentTvPlacement != null)
            {
                ImGui.TextColored(new Vector4(0.4f, 1f, 0.4f, 1f), Localize("Synced TV Key:"));
                ImGui.SameLine();
                ImGui.Text(_plugin.CurrentTvPlacement.LocationKey);
                ImGui.SameLine();
                if (ImGui.Button(Localize("Copy##copysyncloc")))
                {
                    ImGui.SetClipboardText(_plugin.CurrentTvPlacement.LocationKey);
                }
            }

            bool verboseChat = _plugin.Config.VerboseChatLogging;
            if (ImGui.Checkbox(Localize("Enable Verbose Chat Logging"), ref verboseChat))
            {
                _plugin.Config.VerboseChatLogging = verboseChat;
                _plugin.Config.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("Shows playback progress in chat (now playing, loading, queue, etc.). Normally the TV screen shows this instead."));
            }

            bool drawDebugLog = _plugin.Config.DrawDebugLogEnabled;
            if (ImGui.Checkbox(Localize("Write drawing debug log"), ref drawDebugLog))
            {
                _plugin.Config.DrawDebugLogEnabled = drawDebugLog;
                _plugin.Config.Save();
                _plugin.ApplyDrawDebugLog();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("For troubleshooting only. Writes a draw-diag log file (one line per second, up to 50 MB per file) into the plugin's config folder and enables /media mark and /media uisnap. Leave it off normally."));
            }

            bool syncDebugLog = _plugin.Config.SyncDebugLog;
            if (ImGui.Checkbox(Localize("Sync debug log"), ref syncDebugLog))
            {
                _plugin.Config.SyncDebugLog = syncDebugLog;
                _plugin.Config.Save();
                _plugin.ApplySyncDebugLog(fresh: true);
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("For troubleshooting only. Keeps what watch-together does in memory (no links, names or IDs); nothing goes to /xllog. Leave it off normally."));
            }
            if (syncDebugLog)
            {
                ImGui.SameLine();
                if (ImGui.Button(Localize("Export sync log")))
                {
                    _fileDialog.SaveFileDialog(Localize("Export sync log"), ".txt", $"XIVMediaPlayer-sync-{DateTime.Now:yyyy-MM-dd}", ".txt",
                        (ok, path) =>
                        {
                            if (!ok) return;
                            var (saved, message) = _plugin.ExportSyncLog(path);
                            if (saved) _plugin.PrintChat("[Media Player] Sync log saved: " + message);
                            else _plugin.PrintErrorChat("[Media Player] Could not save the sync log: " + message);
                        });
                }
            }

            bool devMode = _plugin.Config.DevMode;
            if (ImGui.Checkbox(Localize("Developer Mode"), ref devMode))
            {
                _plugin.Config.DevMode = devMode;
                _plugin.Config.Save();
                _plugin.ApplyUiLanguageFromConfig();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("Shows developer-only settings such as the translation server URL override."));
            }

            ImGui.Spacing();
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Server Sync"));
            ImGui.Separator();

            string serverUrl = _plugin.Config.ServerUrl;
            if (ImGui.InputText(Localize("Server URL"), ref serverUrl, 256))
            {
                _plugin.Config.ServerUrl = serverUrl;
                _plugin.Config.Save();
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(Localize("URL of the backend server used to sync TVs."));
            }
        }

        private void DrawAboutSection()
        {
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Help & Support"));
            ImGui.Separator();

            if (ImGui.Button(Localize("Tutorial Video (How to Place TVs)")))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "https://youtu.be/RyvphbJxf5s",
                        UseShellExecute = true
                    });
                }
                catch { }
            }

            ImGui.SameLine();

            if (ImGui.Button(Localize("Join Support Discord")))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "https://discord.gg/rtGXwMn7pX",
                        UseShellExecute = true
                    });
                }
                catch { }
            }

            ImGui.Spacing();

            if (ImGui.Button(Localize("Support the Developer on Ko-fi")))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "https://ko-fi.com/sebastina",
                        UseShellExecute = true
                    });
                }
                catch { }
            }

            DrawDiagnosticReportSection();
        }

        private void DrawDiagnosticReportSection()
        {
            ImGui.Spacing();
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Error log"));
            ImGui.Separator();

            if (_plugin.HasPendingDiagnosticReports)
            {
                ImGui.TextColored(new Vector4(1f, 0.7f, 0.3f, 1f),
                  string.Format(Localize("Detected {0} recent issue(s)."), _plugin.DiagnosticPendingCount));
            }
            else
            {
                ImGui.TextColored(new Vector4(0.5f, 0.8f, 0.5f, 1f), Localize("No recent plugin errors detected."));
            }

            // Saves the XivMediaPlayer warnings/errors to a file the user picks (fork: nothing is uploaded).
            if (ImGui.Button(Localize("Export error log")))
            {
                _fileDialog.SaveFileDialog(Localize("Export error log"), ".txt", $"XIVMediaPlayer-errors-{DateTime.Now:yyyy-MM-dd}", ".txt",
                    (ok, path) =>
                    {
                        if (!ok) return;
                        var (saved, message) = _plugin.ExportDiagnosticLog(path);
                        if (saved) _plugin.PrintChat("[Media Player] Error log saved: " + message);
                        else _plugin.PrintErrorChat("[Media Player] Could not save the error log: " + message);
                    });
            }
        }

        private void DrawSafeModePopup()
        {
            var viewportCenter = ImGui.GetMainViewport().GetCenter();
            ImGui.SetNextWindowPos(viewportCenter, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
            if (ImGui.BeginPopupModal("DisableSafeModeWarning", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
            {
                ImGui.Text(Localize("Disable Safe Mode Warning"));
                ImGui.Spacing();
                ImGui.Text(Localize("WARNING: Disabling Safe Mode will allow almost any domain to play on outdoor screens (unless otherwise blacklisted by your current server)."));
                ImGui.Text(Localize("You may be exposed to content that you may not wish to see from unmoderated domains."));
                ImGui.Spacing();
                ImGui.TextColored(new Vector4(1f, 0.3f, 0.3f, 1f), Localize("By clicking 'I Agree', you accept full responsibility for your own screen,"));
                ImGui.TextColored(new Vector4(1f, 0.3f, 0.3f, 1f), Localize("and you explicitly agree that you WILL NOT play illegal content."));
                ImGui.Separator();
                ImGui.Spacing();

                if (ImGui.Button(Localize("I Agree, Disable Safe Mode"), new Vector2(250, 0)))
                {
                    _plugin.Config.OnlySafeDomainsPublicScreens = false;
                    _plugin.Config.Save();
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.Button(Localize("Cancel"), new Vector2(120, 0)))
                {
                    ImGui.CloseCurrentPopup();
                }
            }
        }

        private string _discordAuthStatus = string.Empty;
        private string _newBotKeyLabel = "Discord Bot";
        private string _generatedBotKeyPopup = string.Empty;
        private List<XivMediaPlayer.Networking.ServerClient.BotApiKeyDto> _userBotKeys = new();
        private bool _isLoadingBotKeys = false;

        private void DrawDiscordTab()
        {
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Discord Integration & Bot Keys"));
            ImGui.Separator();
            ImGui.Spacing();

            if (_plugin.DiscordAuthClient != null && _plugin.DiscordAuthClient.IsLoggedIn)
            {
                ImGui.TextColored(new Vector4(0.4f, 1.0f, 0.5f, 1.0f), string.Format(Localize("Authenticated as: {0}"), _plugin.Config.DiscordUsername));
                ImGui.SameLine();
                if (ImGui.Button(Localize("Unlink Discord Account")))
                {
                    _ = Task.Run(async () =>
                    {
                        await _plugin.DiscordAuthClient.LogoutAsync();
                        _discordAuthStatus = "Logged out from Discord.";
                    });
                }

                ImGui.Spacing();
                ImGui.Separator();
                ImGui.Spacing();

                ImGui.TextColored(new Vector4(0.7f, 0.9f, 1.0f, 1.0f), Localize("Bot API Keys"));
                ImGui.TextWrapped(Localize("Generate API keys for your Discord bots to manage venue screens or post watch parties under your account identity."));
                ImGui.Spacing();

                ImGui.InputText("##NewBotKeyLabel", ref _newBotKeyLabel, 50);
                ImGui.SameLine();
                if (ImGui.Button(Localize("Generate Bot Key")))
                {
                    string labelToUse = _newBotKeyLabel;
                    string? token = _plugin.Config.DiscordSessionToken;
                    _discordAuthStatus = "Generating bot key...";
                    Task.Run(async () =>
                    {
                        var (res, err) = await _plugin.ServerClient.GenerateBotApiKeyAsync(labelToUse, token);
                        if (res != null)
                        {
                            _generatedBotKeyPopup = res.ApiKey;
                            _discordAuthStatus = "Bot API key generated!";
                            RefreshBotKeysList();
                        }
                        else
                        {
                            _discordAuthStatus = $"Failed to generate bot key: {err}";
                        }
                    });
                }

                if (!string.IsNullOrEmpty(_generatedBotKeyPopup))
                {
                    ImGui.Spacing();
                    ImGui.TextColored(new Vector4(0.9f, 0.8f, 0.3f, 1.0f), Localize("NEW BOT KEY GENERATED (Copy now; won't be shown again):"));
                    ImGui.InputText("##GenKeyVal", ref _generatedBotKeyPopup, 200, ImGuiInputTextFlags.ReadOnly);
                    ImGui.SameLine();
                    if (ImGui.Button(Localize("Copy Key")))
                    {
                        ImGui.SetClipboardText(_generatedBotKeyPopup);
                    }
                }

                ImGui.Spacing();
                if (ImGui.Button(Localize("Refresh Key List")) && !_isLoadingBotKeys)
                {
                    RefreshBotKeysList();
                }

                if (_userBotKeys.Count > 0)
                {
                    ImGui.BeginChild("BotKeysListChild", new Vector2(0, 100), true);
                    foreach (var key in _userBotKeys)
                    {
                        ImGui.PushID(key.KeyHashPrefix);
                        ImGui.TextColored(new Vector4(0.95f, 0.82f, 0.35f, 1.0f), $"{key.Label} ({key.KeyHashPrefix}...)");
                        ImGui.SameLine();
                        ImGui.TextColored(new Vector4(0.6f, 0.6f, 0.6f, 1.0f), $"Created: {key.CreatedAtUtc.ToLocalTime():d}");
                        ImGui.SameLine();
                        if (ImGui.Button(Localize("Revoke")))
                        {
                            string prefixToRevoke = key.KeyHashPrefix;
                            string? token = _plugin.Config.DiscordSessionToken;
                            Task.Run(async () =>
                            {
                                bool ok = await _plugin.ServerClient.RevokeBotApiKeyAsync(prefixToRevoke, token);
                                if (ok) RefreshBotKeysList();
                            });
                        }
                        ImGui.PopID();
                    }
                    ImGui.EndChild();
                }
            }
            else
            {
                ImGui.TextWrapped(Localize("Link your Discord account to claim screen ownership. Discord-authenticated screen claims stay protected under your account until 45 days of inactivity."));
                if (ImGui.Button(Localize("Link Discord Account")))
                {
                    _ = Task.Run(async () =>
                    {
                        await _plugin.DiscordAuthClient.StartLoginFlowAsync(status =>
              {
                          _discordAuthStatus = status;
                      });
                    });
                }
            }

            if (!string.IsNullOrEmpty(_discordAuthStatus))
            {
                ImGui.TextColored(new Vector4(1.0f, 0.85f, 0.3f, 1.0f), _discordAuthStatus);
                ImGui.SameLine();
                if (ImGui.Button(Localize("Copy##copyloc")))
                {
                    ImGui.SetClipboardText(_discordAuthStatus);
                }
            }
        }

        private void RefreshBotKeysList()
        {
            _isLoadingBotKeys = true;
            string? token = _plugin.Config.DiscordSessionToken;
            Task.Run(async () =>
            {
                var list = await _plugin.ServerClient.ListBotApiKeysAsync(token);
                _userBotKeys = list ?? new();
                _isLoadingBotKeys = false;
            });
        }
    }
}
