#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XivMediaPlayer.Lyrics
{
    internal enum LyricsStatus
    {
        Idle,
        Searching,
        Found,
        NotFound,
        Live,
        Error,
    }

    /// <summary>What the lyrics code needs to know about the playing video.</summary>
    /// <param name="IsYouTubeMusic">music.youtube.com link → lyrics sources; otherwise the subtitle box (captions).</param>
    /// <param name="UploadedCaption">YouTube Music links: the video's default uploaded caption track (a lyrics source), or null.</param>
    internal sealed record TrackInfo(
        string Key,
        string? Title,
        string? Uploader,
        double? DurationSeconds,
        bool IsLive,
        string? VideoId,
        bool IsYouTubeMusic,
        CaptionOption? UploadedCaption = null);

    /// <summary>
    /// Everything the lyrics box needs for one track. Replaced as a whole (never changed in place),
    /// so the draw thread always reads a consistent copy.
    /// </summary>
    internal sealed class TrackLyrics
    {
        public static readonly TrackLyrics Empty = new(string.Empty, LyricsStatus.Idle, string.Empty);

        public TrackLyrics(string key, LyricsStatus status, string message)
        {
            Key = key;
            Status = status;
            Message = message;
        }

        public string Key { get; }
        public LyricsStatus Status { get; }
        public string Message { get; }
        public IReadOnlyList<LyricLine> Lines { get; init; } = Array.Empty<LyricLine>();
        /// <summary>Source the lines came from (for Auto: the one Auto picked).</summary>
        public LyricsSourceKind UsedSource { get; init; } = LyricsSourceKind.Auto;
        /// <summary>"Artist – Song" when the source knows it; empty = show the video title.</summary>
        public string Title { get; init; } = string.Empty;
        /// <summary>Credit shown on the right of the hover row (see <see cref="SourceLyrics.Credits"/>).</summary>
        public IReadOnlyList<CreditPart> Credits { get; init; } = Array.Empty<CreditPart>();
        /// <summary>False = text only: One line view shows "Cannot find proper sync for this video".</summary>
        public bool IsTimed { get; init; } = true;
        public string? TranslationLanguage { get; init; }
        public IReadOnlyList<string?>? Translations { get; init; }
        public string TranslationMessage { get; init; } = string.Empty;
        /// <summary>Who translated, when it is to be credited ("Translation: Unison"), or null.</summary>
        public CreditPart? TranslationCredit { get; init; }
    }

    /// <summary>
    /// Finds lyrics for the playing video from the chosen source (Auto = first source with timed lyrics in the
    /// order Better Lyrics → Unison → YouTube captions → YouTube Music lyrics → LRCLib, else the first with any) and translates them.
    /// Results of each source are kept for the playing video, so switching the Source dropdown back and
    /// forth doesn't ask again. Call <see cref="Update"/> every frame; work runs on background tasks.
    /// </summary>
    internal sealed class LyricsService : IDisposable
    {
        private readonly Action<string> _logInfo;
        private readonly Action<Exception, string> _logWarning;

        private readonly object _lock = new();
        // Per video: "src:<kind>" for lyrics sources, "cap:<url>" for caption tracks.
        private readonly Dictionary<string, Task<SourceLyrics?>> _sourceTasks = new();
        private CancellationTokenSource? _trackCts;
        private CancellationTokenSource? _translateCts;

        private volatile TrackLyrics _current = TrackLyrics.Empty;
        private string _requestedKey = string.Empty;
        private string _requestedSelection = string.Empty;
        private bool _reloadRequested;
        private int _generation; // changes with every new request; guarded by _lock
        private string _translationRequestedFor = string.Empty;

        public LyricsService(Action<string> logInfo, Action<Exception, string> logWarning)
        {
            _logInfo = logInfo;
            // Subtitle errors also go to the subtitles debug log (only while it's ticked).
            _logWarning = (ex, msg) =>
            {
                logWarning(ex, msg);
                SubtitlesDebug.Error(msg, ex);
            };
        }

        public TrackLyrics Current => _current;

        /// <param name="source">Lyrics source (YouTube Music links).</param>
        /// <param name="caption">Caption track picked in the dropdown (other links); null = none.</param>
        public void Update(TrackInfo track, LyricsSourceKind source, CaptionOption? caption,
            bool wantTranslation, string targetLanguage, TranslationSettings translation)
        {
            bool trackChanged = track.Key != _requestedKey;
            string selection = track.IsYouTubeMusic ? "src:" + (int)source : "cap:" + (caption?.Url ?? string.Empty);
            if (trackChanged || selection != _requestedSelection || _reloadRequested)
            {
                bool reload = _reloadRequested;
                _reloadRequested = false;
                _requestedKey = track.Key;
                _requestedSelection = selection;
                _translationRequestedFor = string.Empty;
                _translateCts?.Cancel();
                _translateCts = null;
                // Under the lock, so a background result for the old request can't land after this.
                lock (_lock)
                {
                    int generation = ++_generation;

                    if (trackChanged || reload)
                    {
                        _trackCts?.Cancel();
                        _trackCts = null;
                        _sourceTasks.Clear();
                    }

                    if (track.Key.Length == 0)
                    {
                        SubtitlesDebug.Log("No video playing (or its title isn't known yet): nothing to look up.");
                        _current = TrackLyrics.Empty;
                        return;
                    }
                    SubtitlesDebug.Log(
                        $"New lookup{(reload ? " (Retry)" : string.Empty)}: {(track.IsYouTubeMusic ? "YouTube Music link → lyrics sources" : "other link → captions")}, "
                        + $"video id {track.VideoId ?? "(none)"}, title \"{track.Title}\", channel \"{track.Uploader}\", "
                        + $"length {(track.DurationSeconds.HasValue ? track.DurationSeconds.Value.ToString("0.0") + " s" : "unknown")}, live {track.IsLive}, "
                        + (track.IsYouTubeMusic ? $"source {LyricsSources.Name(source)}" : $"caption track {(caption == null ? "(none)" : "\"" + caption.Label + "\"")}"));
                    if (track.IsLive)
                    {
                        SubtitlesDebug.Log("Live stream: no lookup.");
                        _current = new TrackLyrics(track.Key, LyricsStatus.Live, "Live stream: no subtitles.");
                        return;
                    }
                    if (!track.IsYouTubeMusic && caption == null)
                    {
                        SubtitlesDebug.Log("Result: No subtitles (this video has no caption tracks).");
                        _current = new TrackLyrics(track.Key, LyricsStatus.NotFound, "No subtitles");
                        return;
                    }

                    _trackCts ??= new CancellationTokenSource();
                    CancellationToken ct = _trackCts.Token;
                    _current = new TrackLyrics(track.Key, LyricsStatus.Searching, track.IsYouTubeMusic ? "Searching lyrics…" : "Loading subtitles…");
                    _ = track.IsYouTubeMusic
                        ? Task.Run(() => ResolveAsync(track, source, generation, ct))
                        : Task.Run(() => LoadCaptionAsync(track, caption!, generation, ct));
                }
                return;
            }

            TrackLyrics cur = _current;
            string wantedTranslationKey = wantTranslation
                ? _generation + "|" + targetLanguage + "|" + translation.Fingerprint
                : string.Empty;
            if (wantTranslation && cur.Status == LyricsStatus.Found && cur.Key == track.Key
                && _translationRequestedFor != wantedTranslationKey)
            {
                _translationRequestedFor = wantedTranslationKey;
                _translateCts?.Cancel();
                var tcts = new CancellationTokenSource();
                _translateCts = tcts;
                int generation = _generation;
                bool useUnison = track.IsYouTubeMusic && translation.Service == TranslationService.Automatic;
                _ = Task.Run(() => TranslateAsync(cur, generation, targetLanguage, translation, useUnison, tcts.Token));
            }
            else if (!wantTranslation)
            {
                CancelTranslation();
            }
        }

        /// <summary>Translation switched off: stop the running request and the waiting retry.</summary>
        public void CancelTranslation()
        {
            _translationRequestedFor = string.Empty;
            _translateCts?.Cancel();
            _translateCts = null;
        }

        /// <summary>Search again for the current track (the "Retry" button).</summary>
        public void Reload() => _reloadRequested = true;

        private async Task ResolveAsync(TrackInfo track, LyricsSourceKind selection, int generation, CancellationToken ct)
        {
            try
            {
                LyricsSourceKind[] kinds = selection == LyricsSourceKind.Auto ? LyricsSources.AutoOrder : new[] { selection };
                SourceLyrics? firstAny = null;
                SourceLyrics? chosen = null;
                Exception? lastError = null;

                foreach (LyricsSourceKind kind in kinds)
                {
                    ct.ThrowIfCancellationRequested();
                    SourceLyrics? result;
                    try
                    {
                        result = await GetSource(kind, track, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logWarning(ex, $"[Lyrics] {LyricsSources.Name(kind)} failed.");
                        lastError = ex;
                        continue;
                    }
                    if (result == null)
                    {
                        SubtitlesDebug.Log($"{LyricsSources.Name(kind)}: nothing.");
                        continue;
                    }
                    SubtitlesDebug.Log($"{LyricsSources.Name(kind)}: {result.Lines.Count} lines, {(result.IsTimed ? "timed" : "not timed")}.");
                    firstAny ??= result;
                    if (result.IsTimed)
                    {
                        chosen = result;
                        break;
                    }
                }
                chosen ??= firstAny;

                if (chosen == null)
                {
                    SubtitlesDebug.Log(lastError != null ? "Result: Lyrics search failed (see ERROR above)." : "Result: No lyrics found (no source had lyrics).");
                    Publish(generation, lastError != null
                        ? new TrackLyrics(track.Key, LyricsStatus.Error, "Lyrics search failed: " + lastError.Message)
                        : new TrackLyrics(track.Key, LyricsStatus.NotFound, "No lyrics found"));
                    return;
                }

                _logInfo($"[Lyrics] Using {LyricsSources.Name(chosen.Source)}: {chosen.Lines.Count} lines, {(chosen.IsTimed ? "timed" : "not timed")}.");
                SubtitlesDebug.Log($"Result: using {LyricsSources.Name(chosen.Source)}.");
                Publish(generation, new TrackLyrics(track.Key, LyricsStatus.Found, string.Empty)
                {
                    Lines = chosen.Lines,
                    UsedSource = chosen.Source,
                    Title = chosen.Title,
                    Credits = chosen.Credits,
                    IsTimed = chosen.IsTimed,
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logWarning(ex, "[Lyrics] Lyrics search failed.");
                Publish(generation, new TrackLyrics(track.Key, LyricsStatus.Error, "Lyrics search failed: " + ex.Message));
            }
        }

        /// <summary>One request per source per video: later calls get the same task (and its result or error).</summary>
        private Task<SourceLyrics?> GetSource(LyricsSourceKind kind, TrackInfo track, CancellationToken ct) =>
            GetCached("src:" + (int)kind, () => FetchAsync(kind, track, ct));

        private Task<SourceLyrics?> GetCached(string id, Func<Task<SourceLyrics?>> start)
        {
            lock (_lock)
            {
                if (!_sourceTasks.TryGetValue(id, out Task<SourceLyrics?>? task))
                {
                    task = start();
                    _sourceTasks[id] = task;
                }
                return task;
            }
        }

        /// <summary>Subtitle box (normal links): the picked caption track, timed to the video.</summary>
        private async Task LoadCaptionAsync(TrackInfo track, CaptionOption caption, int generation, CancellationToken ct)
        {
            try
            {
                SourceLyrics? result = await GetCached("cap:" + caption.Url,
                    () => YouTubeCaptions.GetAsync(caption.Url, ct)).ConfigureAwait(false);
                if (result == null)
                {
                    SubtitlesDebug.Log($"Captions \"{caption.Label}\": downloaded but no text lines. Result: No subtitles.");
                    Publish(generation, new TrackLyrics(track.Key, LyricsStatus.NotFound, "No subtitles"));
                    return;
                }
                _logInfo($"[Lyrics] Using captions \"{caption.Label}\": {result.Lines.Count} lines.");
                SubtitlesDebug.Log($"Result: captions \"{caption.Label}\", {result.Lines.Count} lines.");
                Publish(generation, new TrackLyrics(track.Key, LyricsStatus.Found, string.Empty)
                {
                    Lines = result.Lines,
                    UsedSource = LyricsSourceKind.YouTubeCaptions,
                    IsTimed = true,
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logWarning(ex, "[Lyrics] Captions failed.");
                Publish(generation, new TrackLyrics(track.Key, LyricsStatus.Error, "Subtitles failed: " + ex.Message));
            }
        }

        private async Task<SourceLyrics?> FetchAsync(LyricsSourceKind kind, TrackInfo track, CancellationToken ct)
        {
            await Task.Yield();
            if (track.VideoId == null && kind != LyricsSourceKind.LrcLib && kind != LyricsSourceKind.YouTubeCaptions)
                SubtitlesDebug.Log($"{LyricsSources.Name(kind)}: no YouTube video id in the link, skipped.");
            switch (kind)
            {
                case LyricsSourceKind.BetterLyrics:
                    if (track.VideoId == null) return null;
                    return await BetterLyricsClient.GetAsync(track.VideoId, ct).ConfigureAwait(false);
                case LyricsSourceKind.BetterLyricsQq:
                    if (track.VideoId == null) return null;
                    return await BetterLyricsClient.GetQqAsync(track.VideoId, ct).ConfigureAwait(false);
                case LyricsSourceKind.Unison:
                    if (track.VideoId == null) return null;
                    return await UnisonClient.GetAsync(track.VideoId, ct).ConfigureAwait(false);
                case LyricsSourceKind.YouTubeMusic:
                    if (track.VideoId == null) return null;
                    return await YouTubeMusicLyricsClient.GetAsync(track.VideoId, ct).ConfigureAwait(false);
                case LyricsSourceKind.BiniLyrics:
                    if (track.VideoId == null) return null;
                    return await BiniLyricsClient.GetAsync(track.VideoId, ct).ConfigureAwait(false);
                case LyricsSourceKind.YouTubeCaptions:
                    // Uploaded tracks only (no auto-generated or auto-translated), timed to this exact video.
                    if (track.UploadedCaption == null)
                    {
                        SubtitlesDebug.Log("YouTube captions: this video has no uploaded caption track (or the caption lists are empty), skipped.");
                        return null;
                    }
                    return await YouTubeCaptions.GetAsync(track.UploadedCaption.Url, ct).ConfigureAwait(false);
                case LyricsSourceKind.LrcLib:
                    return await FindOnLrcLibAsync(track, ct).ConfigureAwait(false);
                default:
                    return null;
            }
        }

        /// <summary>LRCLib by title (+ channel name), best match by name and length. Always returned without timing.</summary>
        private async Task<SourceLyrics?> FindOnLrcLibAsync(TrackInfo track, CancellationToken ct)
        {
            string cleaned = LyricsMatcher.CleanTitle(track.Title);
            string cleanUploader = LyricsMatcher.CleanUploader(track.Uploader);
            SubtitlesDebug.Log($"LRCLib: cleaned title \"{cleaned}\", channel \"{cleanUploader}\".");
            if (cleaned.Length == 0) return null;

            var queries = new List<Func<Task<List<LrcLibRecord>>>>();
            var split = LyricsMatcher.SplitArtistTrack(cleaned);
            string plainQuery = split.HasValue ? split.Value.Left + " " + split.Value.Right : cleaned;
            queries.Add(() => LrcLibClient.SearchAsync(plainQuery, ct));
            if (split.HasValue)
            {
                var s = split.Value;
                queries.Add(() => LrcLibClient.SearchAsync(s.Right, s.Left, ct));
                queries.Add(() => LrcLibClient.SearchAsync(s.Left, s.Right, ct));
            }
            else if (cleanUploader.Length > 0
                     && !LyricsMatcher.Normalize(cleaned).Contains(LyricsMatcher.Normalize(cleanUploader)))
            {
                queries.Add(() => LrcLibClient.SearchAsync(cleaned, cleanUploader, ct));
            }

            // Match against the title + channel name, so "Song" uploaded by "Artist" still matches.
            string matchTitle = (track.Title ?? string.Empty) + " " + cleaned;
            LyricsMatch? best = null;
            for (int i = 0; i < queries.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (i > 0) await Task.Delay(300, ct).ConfigureAwait(false); // LRCLib asks for a pause between requests
                List<LrcLibRecord> records = await queries[i]().ConfigureAwait(false);
                LyricsMatch? m = LyricsMatcher.PickBest(records, matchTitle, track.Uploader, track.DurationSeconds);
                SubtitlesDebug.Log($"LRCLib: search {i + 1}/{queries.Count}: {records.Count} results, best match "
                    + (m == null ? "none" : $"\"{m.Record.ArtistName} – {m.Record.TrackName}\" (score {m.Score})"));
                if (m != null && (best == null || m.Score > best.Score)) best = m;
                if (best != null && best.Score >= 85) break; // good enough, don't ask LRCLib again
            }
            if (best == null) return null;

            List<LyricLine> lines = !string.IsNullOrWhiteSpace(best.Record.PlainLyrics)
                ? LrcParser.ParsePlain(best.Record.PlainLyrics)
                : LyricsSources.Untimed(LrcParser.Parse(best.Record.SyncedLyrics));
            if (lines.Count == 0) return null;
            return new SourceLyrics(LyricsSourceKind.LrcLib, lines, false)
            {
                Title = $"{best.Record.ArtistName} – {best.Record.TrackName}",
            };
        }

        private async Task TranslateAsync(TrackLyrics found, int generation, string targetLanguage, TranslationSettings translation,
            bool useUnison, CancellationToken ct)
        {
            try
            {
                var texts = found.Lines.Select(l => l.Text).ToList();
                SubtitlesDebug.Log($"Translation: {translation.Service} → {targetLanguage}, {texts.Count(x => x.Trim().Length > 0)} lines, "
                    + $"key {(translation.Service is TranslationService.Automatic or TranslationService.GoogleOnly ? "not needed" : translation.ApiKey.Length > 0 ? "set" : "MISSING")}.");
                bool refused = await TranslateOnceAsync(found, texts, generation, targetLanguage, translation, useUnison, ct)
                    .ConfigureAwait(false);
                if (!refused) return;

                // One more try after the pause. Another song or setting cancels ct; there is no second retry.
                // The extra second keeps a timer that fires slightly early from landing inside the pause.
                await Task.Delay(LyricsTranslator.GooglePauseLeft + TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                SubtitlesDebug.Log("Translation: trying again after Google's pause.");
                await TranslateOnceAsync(found, texts, generation, targetLanguage, translation, useUnison, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            // A Google error at the moment of a cancel is not a failure to show.
            catch (Exception) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _logWarning(ex, "[Lyrics] Translation failed.");
                Publish(generation, Copy(found, null, null, "Translation failed: " + ex.Message));
            }
        }

        /// <summary>Translates and publishes. True = Google refused or is paused.</summary>
        private async Task<bool> TranslateOnceAsync(TrackLyrics found, IReadOnlyList<string> texts, int generation,
            string targetLanguage, TranslationSettings translation, bool useUnison, CancellationToken ct)
        {
            TranslationResult result = await LyricsTranslator
                .TranslateAsync(texts, targetLanguage, translation, useUnison, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (result.Error != null) _logWarning(result.Error, "[Lyrics] Translation failed.");
            SubtitlesDebug.Log($"Translation: done, {result.Lines.Count(x => !string.IsNullOrEmpty(x))} lines translated "
                + "(lines already in that language stay untranslated)"
                + (result.GoogleRefused ? ", Google is refusing or paused." : "."));
            string message = result.GoogleRefused ? "Google is refusing translations for now"
                : result.Error != null ? "Translation failed: " + result.Error.Message
                : string.Empty;
            Publish(generation, Copy(found, targetLanguage, result.Lines, message,
                result.UsedUnison ? new CreditPart("Translation: Unison", "https://unison.betterlyrics.org") : null));
            return result.GoogleRefused;
        }

        private static TrackLyrics Copy(TrackLyrics f, string? lang, IReadOnlyList<string?>? translations, string message,
            CreditPart? credit = null) =>
            new(f.Key, f.Status, f.Message)
            {
                Lines = f.Lines,
                UsedSource = f.UsedSource,
                Title = f.Title,
                Credits = f.Credits,
                IsTimed = f.IsTimed,
                TranslationLanguage = lang,
                Translations = translations,
                TranslationMessage = message,
                TranslationCredit = credit,
            };

        /// <summary>Only publish if nothing changed since the request (same track, same source, no retry).</summary>
        private void Publish(int generation, TrackLyrics value)
        {
            lock (_lock)
            {
                if (generation == _generation) _current = value;
            }
        }

        public void Dispose()
        {
            _trackCts?.Cancel();
            _translateCts?.Cancel();
        }
    }
}
