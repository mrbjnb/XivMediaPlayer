using Dalamud.Configuration;

using Dalamud.Plugin;

using Newtonsoft.Json;

using System;

using System.Collections.Generic;

using System.IO;

using System.Text;

using System.Threading;

using XivMediaPlayer.Localization;



namespace XivMediaPlayer
{

    public enum ConfigSaveResult
    {

        Saved,

        SkippedInProgress,

        Failed,

    }



    [Serializable]

    public class RoomMediaState
    {

        public string CurrentUrl { get; set; } = "";

        public long TimecodeMs { get; set; } = 0;

        public List<string> Playlist { get; set; } = new List<string>();

    }



    [Serializable]

    public class MediaHistoryEntry
    {

        public string Url { get; set; } = "";

        public string Title { get; set; } = "";

        public long TimecodeMs { get; set; } = 0;

        public DateTime LastPlayed { get; set; } = DateTime.UtcNow;

    }



    [Serializable]

    public class Configuration : IPluginConfiguration
    {

        public event EventHandler OnConfigurationChanged;



        private float _livestreamVolume = 0.5f;

        private int _defaultVideoOpen = 1; // 0 = open, 1 = closed

        private bool _enableOutdoorPublicScreens = false; // Opt-in

        private bool _onlySafeDomainsPublicScreens = true;

        private bool _spatialAudioEnabled = false; // fork: off by default

        private bool _desktopAudioVisualsEnabled = true;



        int IPluginConfiguration.Version { get; set; }



        #region Saved configuration values



        public float LivestreamVolume { get => _livestreamVolume; set => _livestreamVolume = value; }

        public int DefaultVideoOpen { get => _defaultVideoOpen; set => _defaultVideoOpen = value; }



        public bool EnableOutdoorPublicScreens { get => _enableOutdoorPublicScreens; set => _enableOutdoorPublicScreens = value; }

        public bool OnlySafeDomainsPublicScreens { get => _onlySafeDomainsPublicScreens; set => _onlySafeDomainsPublicScreens = value; }

        public bool SpatialAudioEnabled { get => _spatialAudioEnabled; set => _spatialAudioEnabled = value; }

        public string DiscordSessionToken { get; set; } = string.Empty;

        public string DiscordUsername { get; set; } = string.Empty;

        public string DiscordUserId { get; set; } = string.Empty;

        public bool DesktopAudioVisualsEnabled { get => _desktopAudioVisualsEnabled; set => _desktopAudioVisualsEnabled = value; }

        public bool ShowOutdoorGridDebug { get; set; } = false;

        public bool HasAutoDetectedAMD_v2 { get; set; } = false;

        public bool DepthOcclusionEnabled { get; set; } = true;

        public bool TvGlowEnabled { get; set; } = true;

        /// <summary>How far the TV glow (room light) reaches: 1.0 = original range, 0.1-1.5. Fork default 77 %.</summary>
        public float TvGlowRange { get; set; } = 0.77f;

        public bool DisableUIBlockDetection { get; set; } = false;

        public bool AutoResumeMedia { get; set; } = false; // fork: off by default

        public bool VerboseChatLogging { get; set; } = false;

        /// <summary>Debug: write the per-second drawing log (draw-diag-*.log in the plugin config folder). Off by default.</summary>
        public bool DrawDebugLogEnabled { get; set; } = false;

        // ---- Lyrics subtitles (fork: NhaUwU) ----

        /// <summary>Show the lyrics subtitle box while a video plays.</summary>
        public bool LyricsEnabled { get; set; } = false;

        /// <summary>Locked = the box can't be moved/resized and clicks go through it.</summary>
        public bool LyricsLocked { get; set; } = false;

        /// <summary>Lyric line height in pixels in the One line view (before Dalamud's global font scale).</summary>
        public int LyricsFontSizePx { get; set; } = 30;

        /// <summary>Translation line size as a share of the lyric size.</summary>
        public float LyricsTranslationScale { get; set; } = 0.75f;

        /// <summary>Old on/off switch, kept so older settings still load. Replaced by <see cref="LyricsDisplayMode"/>.</summary>
        public bool LyricsShowTranslation { get; set; } = true;

        /// <summary>
        /// 0 = original + translation, 1 = original only, 2 = translation only.
        /// -1 = not set yet (settings from before this option): taken from <see cref="LyricsShowTranslation"/>.
        /// </summary>
        public int LyricsDisplayMode { get; set; } = -1;

        /// <summary>The display mode to use (handles old settings).</summary>
        public int GetLyricsDisplayMode() => LyricsDisplayMode is >= 0 and <= 2 ? LyricsDisplayMode : (LyricsShowTranslation ? 0 : 1);

        /// <summary>0 = Automatic (Unison, then Google; default), 1 = DeepL, 2 = Microsoft Translator, 3 = Google Translate only.</summary>
        public int LyricsTranslationService { get; set; } = 0;

        /// <summary>User's own DeepL API key (stored in this settings file on the PC).</summary>
        public string LyricsDeepLApiKey { get; set; } = string.Empty;

        /// <summary>User's own Microsoft Translator key (stored in this settings file on the PC).</summary>
        public string LyricsMicrosoftApiKey { get; set; } = string.Empty;

        /// <summary>Region of the Microsoft Translator resource (e.g. "southeastasia"); empty for a global resource.</summary>
        public string LyricsMicrosoftRegion { get; set; } = string.Empty;

        /// <summary>Google Translate language code for the translation line (Latin-script languages only: the box font only has Latin/Vietnamese letters).</summary>
        public string LyricsTranslateTo { get; set; } = "en";

        public System.Numerics.Vector4 LyricsTextColor { get; set; } = new System.Numerics.Vector4(1f, 1f, 1f, 1f);

        public System.Numerics.Vector4 LyricsTranslationColor { get; set; } = new System.Numerics.Vector4(1f, 0.85f, 0.45f, 1f);

        /// <summary>Opacity of the dark box behind the text (0 = no box, outline only).</summary>
        public float LyricsBackgroundOpacity { get; set; } = 0.45f;

        /// <summary>Lyrics source chosen on the lyrics box (XivMediaPlayer.Lyrics.LyricsSourceKind): 0 Auto, 1 Unison,
        /// 2 YouTube captions, 3 YouTube Music lyrics, 4 LRCLib. Remembered.</summary>
        public int LyricsSource { get; set; } = 0;

        /// <summary>Lyrics box view: false = One line (synced), true = Full lyrics. Remembered.</summary>
        public bool LyricsFullView { get; set; } = false;

        /// <summary>Settings → Subtitles → "Debug log": the subtitle code logs every step (SubtitlesDebug). Off by default.</summary>
        public bool SubtitlesDebugLog { get; set; } = false;

        /// <summary>Settings → Advanced → "Sync debug log": watch-together steps go to an in-memory list (SyncDebug). Off by default.</summary>
        public bool SyncDebugLog { get; set; } = false;

        /// <summary>Lyrics font size in the Full lyrics view, px. 0 = 80% of <see cref="LyricsFontSizePx"/> (One line).</summary>
        public int LyricsFullFontSizePx { get; set; } = 0;

        /// <summary>Lyrics box size in the One line view. (0, 0) = fits two lines at the One line font size.</summary>
        public System.Numerics.Vector2 LyricsOneLineSize { get; set; } = System.Numerics.Vector2.Zero;

        /// <summary>Lyrics box size in the Full lyrics view. (0, 0) = default (560 × 620).</summary>
        public System.Numerics.Vector2 LyricsFullSize { get; set; } = System.Numerics.Vector2.Zero;

        /// <summary>One line box follows the TV: it sits on the TV's bottom edge, as wide as the TV, and scales with it.</summary>
        public bool LyricsFollowTv { get; set; } = false;

        /// <summary>The box's own place, saved exactly while it follows the TV (null otherwise). Put back when following ends.</summary>
        public System.Numerics.Vector2? LyricsFreePos { get; set; } = null;

        public bool EnableWanderersCampfireFix { get; set; } = false;

        public bool EnableUiCulling { get; set; } = true;

        public float UIBlendThreshold { get; set; } = 0.0f;



        // yt-dlp settings

        public int PreferredQuality { get; set; } = 720;

        public bool EnableSabrProxy { get; set; } = false; // fork: off by default (direct mode starts much faster)






        /// <summary>Show a chat hint when new plugin warnings/errors are detected in dalamud.log.</summary>

        public bool NotifyOnDiagnosticLogs { get; set; } = true;



        public const int CurrentConfigVersion = 7;



        public const string DefaultTranslationServerUrl = "http://ai.hubujubu.com:5681";



        /// <summary>UI language index matching <see cref="LanguageEnum"/>.</summary>

        public int UiLanguage { get; set; } = (int)LanguageEnum.English;



        /// <summary>Dev-only override for the translation proxy. Ignored unless <see cref="DevMode"/> is enabled.</summary>

        public string TranslationServerUrl { get; set; } = DefaultTranslationServerUrl;



        /// <summary>Unlocks developer settings such as the translation server URL override.</summary>

        public bool DevMode { get; set; } = false;



        public string GetEffectiveTranslationServerUrl()

        {

            if (DevMode && !string.IsNullOrWhiteSpace(TranslationServerUrl))

            {

                return TranslationServerUrl.Trim().TrimEnd('/');

            }



            return DefaultTranslationServerUrl;

        }



        // World screen compositing settings (legacy single placement)

        public MediaPlayerCore.Compositing.WorldScreenTransform WorldScreen { get; set; } = new MediaPlayerCore.Compositing.WorldScreenTransform();



        // Per-location screen placements: key = location string, value = transform

        public Dictionary<string, MediaPlayerCore.Compositing.WorldScreenTransform> ScreenPlacements { get; set; }

          = new Dictionary<string, MediaPlayerCore.Compositing.WorldScreenTransform>();



        // Per-TV screen placements: key = "{locationKey}#{tvId}"

        public Dictionary<string, MediaPlayerCore.Compositing.WorldScreenTransform> ScreenPlacementsByTvId { get; set; }

          = new Dictionary<string, MediaPlayerCore.Compositing.WorldScreenTransform>();



        public Dictionary<string, RoomMediaState> RoomMediaStates { get; set; } = new Dictionary<string, RoomMediaState>();

        public Dictionary<string, MediaHistoryEntry> WatchHistory { get; set; } = new Dictionary<string, MediaHistoryEntry>();



        public string ServerUrl
        {
            get
            {
                // The original server's addresses: this fork uses its own server instead.
                if (_serverUrl == "http://24.77.70.65:5000" || _serverUrl == "http://50.70.102.177:5000")
                {
                    _serverUrl = Networking.ServerFeatures.DefaultServerUrl;
                }

                return _serverUrl;
            }
            set { _serverUrl = value; }
        }



        // Unique identity for the local user to establish TV ownership

        public string OwnerId { get; set; } = Guid.NewGuid().ToString();



        // Playback controls

        public int SeekIncrementSeconds { get; set; } = 10;

        public bool LoopEnabled { get; set; } = false;

        public bool ShuffleEnabled { get; set; } = false;



        #endregion



        [NonSerialized]

        private IDalamudPluginInterface? pluginInterface;

        [NonSerialized]

        private Action? deferSave;



        private static readonly JsonSerializerSettings ConfigJsonSettings = new()
        {

            Formatting = Formatting.Indented,

            TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,

            TypeNameHandling = TypeNameHandling.Objects,

        };



        /// <summary>

        /// Parameterless constructor required for Dalamud deserialization.

        /// </summary>

        public Configuration() { }



        /// <summary>

        /// Call after construction or deserialization to wire up the save interface.

        /// </summary>

        public void Initialize(IDalamudPluginInterface pi, Action deferSaveAction)
        {

            this.pluginInterface = pi;

            this.deferSave = deferSaveAction;

            CleanupStaleTempFiles(pi);

        }



        /// <summary>

        /// Queues a config write for the next framework tick. Safe to call from UI draw handlers.

        /// </summary>

        public void Save()
        {

            deferSave?.Invoke();

        }



        /// <summary>

        /// Applies one-time config upgrades for existing installs.

        /// Returns true when the on-disk config should be rewritten (caller should defer Save until after load).

        /// </summary>

        public bool Migrate()
        {

            var versioned = (IPluginConfiguration)this;

            if (versioned.Version >= CurrentConfigVersion)
            {

                return false;

            }



            // v2 (author): SABR for YouTube VOD + automatic live detection became the default path and
            // forced EnableSabrProxy = true. Fork: SABR is off by default, so a new install (which starts at
            // version 0) is no longer switched on here; existing installs keep their own setting.



            if (versioned.Version < 3)
            {

                UiLanguage = (int)LanguageEnum.English;

            }



            if (versioned.Version < 4)
            {

                if (string.IsNullOrWhiteSpace(TranslationServerUrl))
                {

                    TranslationServerUrl = "http://ai.hubujubu.com:5681";

                }

            }



            // v5: revert mistaken localhost default from an earlier v4 build

            if (versioned.Version < 5)
            {

                if (string.Equals(TranslationServerUrl, "http://127.0.0.1:5681", StringComparison.OrdinalIgnoreCase)

                    || string.Equals(TranslationServerUrl, "http://localhost:5681", StringComparison.OrdinalIgnoreCase))
                {

                    TranslationServerUrl = "http://ai.hubujubu.com:5681";

                }

            }



            if (versioned.Version < 6)
            {


                NotifyOnDiagnosticLogs = true;

            }



            versioned.Version = CurrentConfigVersion;

            return true;

        }



        private int _saveInProgress;
        private string _serverUrl = Networking.ServerFeatures.DefaultServerUrl;

        private static void CleanupStaleTempFiles(IDalamudPluginInterface pi)

        {

            try

            {

                var directory = pi.ConfigDirectory.FullName;

                if (!Directory.Exists(directory)) return;



                foreach (var tempFile in Directory.EnumerateFiles(directory, ".XivMediaPlayer.json.*.new"))

                {

                    try

                    {

                        if (File.GetLastWriteTimeUtc(tempFile) < DateTime.UtcNow.AddHours(-1))

                        {

                            File.Delete(tempFile);

                        }

                    }

                    catch

                    {

                        // Best effort.

                    }

                }



                var legacyTemp = Path.Combine(directory, "XivMediaPlayer.json.tmp");

                if (File.Exists(legacyTemp))

                {

                    try { File.Delete(legacyTemp); } catch { }

                }

            }

            catch

            {

                // Best effort.

            }

        }



        /// <summary>

        /// Writes config JSON atomically. Uses a unique temp name so we never fight Dalamud's ".json.tmp" writer.

        /// Dalamud loads plugin config via direct file read, so this stays compatible with GetPluginConfig().

        /// </summary>

        private void WriteConfigFileDirect(IDalamudPluginInterface pi)

        {

            var path = pi.ConfigFile.FullName;

            var directory = Path.GetDirectoryName(path) ?? pi.ConfigDirectory.FullName;

            Directory.CreateDirectory(directory);



            var json = JsonConvert.SerializeObject(this, ConfigJsonSettings);

            var tempPath = Path.Combine(directory, $".XivMediaPlayer.json.{Guid.NewGuid():N}.new");



            File.WriteAllText(tempPath, json, Encoding.UTF8);

            try

            {

                if (File.Exists(path))

                {

                    File.Delete(path);

                }

                File.Move(tempPath, path);

            }

            catch

            {

                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }

                throw;

            }

        }



        /// <summary>

        /// Writes config to disk immediately. Avoid calling from ImGui draw; use on shutdown or after FlushPendingConfigSave.

        /// </summary>

        public ConfigSaveResult SaveImmediate(out Exception? error)
        {

            error = null;

            if (Interlocked.CompareExchange(ref _saveInProgress, 1, 0) != 0)

            {

                return ConfigSaveResult.SkippedInProgress;

            }



            try

            {

                if (this.pluginInterface != null)
                {

                    WriteConfigFileDirect(this.pluginInterface);

                }

                OnConfigurationChanged?.Invoke(this, EventArgs.Empty);

                return ConfigSaveResult.Saved;

            }

            catch (Exception ex)

            {

                error = ex;

                return ConfigSaveResult.Failed;

            }

            finally

            {

                Interlocked.Exchange(ref _saveInProgress, 0);

            }

        }

    }

}


