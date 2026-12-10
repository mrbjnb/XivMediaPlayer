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
        /// <summary>e.g. "Hoàng Dũng – Nàng Thơ (LRCLib)".</summary>
        public string Source { get; init; } = string.Empty;
        /// <summary>e.g. "Hoàng Dũng – Nàng Thơ" (for the full lyrics window).</summary>
        public string Title { get; init; } = string.Empty;
        /// <summary>False = untimed lyrics (LRCLib only had plain text): nothing to sync, full lyrics window only.</summary>
        public bool IsTimed { get; init; } = true;
        /// <summary>Lyrics length minus video length in seconds (NaN = unknown).</summary>
        public double DurationDiffSeconds { get; init; } = double.NaN;
        public string? TranslationLanguage { get; init; }
        public IReadOnlyList<string?>? Translations { get; init; }
        public string TranslationMessage { get; init; } = string.Empty;
    }

    /// <summary>
    /// Finds synced lyrics for the playing video (LRCLib; untimed lyrics as a fallback) and translates
    /// them (Google gtx by default, or DeepL / Microsoft Translator with the user's own key).
    /// Call <see cref="Update"/> every frame; work runs on background tasks.
    /// </summary>
    internal sealed class LyricsService : IDisposable
    {
        private readonly Action<string> _logInfo;
        private readonly Action<Exception, string> _logWarning;
        private CancellationTokenSource? _cts;
        private CancellationTokenSource? _translateCts;
        private volatile TrackLyrics _current = TrackLyrics.Empty;
        private volatile string _requestedKey = string.Empty;
        private string _translationRequestedFor = string.Empty;

        public LyricsService(Action<string> logInfo, Action<Exception, string> logWarning)
        {
            _logInfo = logInfo;
            _logWarning = logWarning;
        }

        public TrackLyrics Current => _current;

        /// <param name="trackKey">Changes when a different video starts (URL + title).</param>
        public void Update(string trackKey, string? title, string? uploader, double? durationSeconds, bool isLive,
            bool wantTranslation, string targetLanguage, TranslationSettings translation)
        {
            if (trackKey != _requestedKey)
            {
                _requestedKey = trackKey;
                _translationRequestedFor = string.Empty;
                CancelAll();

                if (trackKey.Length == 0)
                {
                    _current = TrackLyrics.Empty;
                    return;
                }
                if (isLive)
                {
                    _current = new TrackLyrics(trackKey, LyricsStatus.Live, "Live stream: no synced lyrics.");
                    return;
                }

                _current = new TrackLyrics(trackKey, LyricsStatus.Searching, "Searching lyrics…");
                var cts = new CancellationTokenSource();
                _cts = cts;
                _ = Task.Run(() => FindAsync(trackKey, title, uploader, durationSeconds, cts.Token));
                return;
            }

            TrackLyrics cur = _current;
            string wantedTranslationKey = wantTranslation ? trackKey + "|" + targetLanguage + "|" + translation.Fingerprint : string.Empty;
            if (wantTranslation && cur.Status == LyricsStatus.Found && cur.Key == trackKey
                && _translationRequestedFor != wantedTranslationKey)
            {
                _translationRequestedFor = wantedTranslationKey;
                _translateCts?.Cancel();
                var tcts = new CancellationTokenSource();
                _translateCts = tcts;
                _ = Task.Run(() => TranslateAsync(cur, targetLanguage, translation, tcts.Token));
            }
        }

        /// <summary>Search again for the current track (the "Retry" button).</summary>
        public void Reload()
        {
            _requestedKey = "\u0000reload";
        }

        private async Task FindAsync(string key, string? title, string? uploader, double? durationSeconds, CancellationToken ct)
        {
            try
            {
                string cleaned = LyricsMatcher.CleanTitle(title);
                string cleanUploader = LyricsMatcher.CleanUploader(uploader);
                if (cleaned.Length == 0)
                {
                    Publish(key, new TrackLyrics(key, LyricsStatus.NotFound, "No title to search for."));
                    return;
                }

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
                string matchTitle = (title ?? string.Empty) + " " + cleaned;
                LyricsMatch? best = null;
                LyricsMatch? bestPlain = null; // untimed lyrics, only used when no timed lyrics fit
                foreach (var query in queries)
                {
                    ct.ThrowIfCancellationRequested();
                    List<LrcLibRecord> records = await query().ConfigureAwait(false);
                    LyricsMatch? m = LyricsMatcher.PickBest(records, matchTitle, uploader, durationSeconds);
                    if (m != null && (best == null || m.Score > best.Score)) best = m;
                    LyricsMatch? p = LyricsMatcher.PickBest(records, matchTitle, uploader, durationSeconds, plainOnly: true);
                    if (p != null && (bestPlain == null || p.Score > bestPlain.Score)) bestPlain = p;
                    if (best != null && best.Score >= 85) break; // good enough, don't ask LRCLib again
                    await Task.Delay(300, ct).ConfigureAwait(false); // LRCLib asks for a pause between requests
                }

                if (best == null && bestPlain != null)
                {
                    List<LyricLine> plain = LrcParser.ParsePlain(bestPlain.Record.PlainLyrics);
                    if (plain.Count > 0)
                    {
                        string plainTitle = $"{bestPlain.Record.ArtistName} – {bestPlain.Record.TrackName}";
                        _logInfo($"[Lyrics] Only untimed lyrics: {plainTitle}, {plain.Count} lines, score {bestPlain.Score:0}.");
                        Publish(key, new TrackLyrics(key, LyricsStatus.Found, string.Empty)
                        {
                            Lines = plain,
                            Source = plainTitle + " (LRCLib, not timed)",
                            Title = plainTitle,
                            IsTimed = false,
                            DurationDiffSeconds = bestPlain.DurationDiffSeconds,
                        });
                        return;
                    }
                }

                if (best == null)
                {
                    _logInfo($"[Lyrics] No synced lyrics on LRCLib for \"{cleaned}\".");
                    Publish(key, new TrackLyrics(key, LyricsStatus.NotFound, "No synced lyrics found on LRCLib."));
                    return;
                }

                List<LyricLine> lines = LrcParser.Parse(best.Record.SyncedLyrics);
                if (lines.Count == 0)
                {
                    Publish(key, new TrackLyrics(key, LyricsStatus.NotFound, "Lyrics found, but they have no timing."));
                    return;
                }

                string songTitle = $"{best.Record.ArtistName} – {best.Record.TrackName}";
                string source = songTitle + " (LRCLib)";
                _logInfo($"[Lyrics] Using {source}, {lines.Count} lines, score {best.Score:0}, length diff {best.DurationDiffSeconds:0.#} s.");
                Publish(key, new TrackLyrics(key, LyricsStatus.Found, string.Empty)
                {
                    Lines = lines,
                    Source = source,
                    Title = songTitle,
                    DurationDiffSeconds = best.DurationDiffSeconds,
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logWarning(ex, "[Lyrics] Lyrics search failed.");
                Publish(key, new TrackLyrics(key, LyricsStatus.Error, "Lyrics search failed: " + ex.Message));
            }
        }

        private async Task TranslateAsync(TrackLyrics found, string targetLanguage, TranslationSettings translation, CancellationToken ct)
        {
            try
            {
                var texts = found.Lines.Select(l => l.Text).ToList();
                string?[] translated = await LyricsTranslator.TranslateAsync(texts, targetLanguage, translation, ct).ConfigureAwait(false);
                Publish(found.Key, Copy(found, targetLanguage, translated, string.Empty));
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logWarning(ex, "[Lyrics] Translation failed.");
                Publish(found.Key, Copy(found, null, null, "Translation failed: " + ex.Message));
            }
        }

        private static TrackLyrics Copy(TrackLyrics f, string? lang, IReadOnlyList<string?>? translations, string message) =>
            new(f.Key, f.Status, f.Message)
            {
                Lines = f.Lines,
                Source = f.Source,
                Title = f.Title,
                IsTimed = f.IsTimed,
                DurationDiffSeconds = f.DurationDiffSeconds,
                TranslationLanguage = lang,
                Translations = translations,
                TranslationMessage = message,
            };

        /// <summary>Only publish if that track is still the one playing.</summary>
        private void Publish(string key, TrackLyrics value)
        {
            if (key == _requestedKey) _current = value;
        }

        private void CancelAll()
        {
            _cts?.Cancel();
            _cts = null;
            _translateCts?.Cancel();
            _translateCts = null;
        }

        public void Dispose() => CancelAll();
    }
}
