#nullable enable
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>Values of Configuration.LyricsSource (the Source dropdown on the lyrics box). Saved as int.</summary>
    internal enum LyricsSourceKind
    {
        Auto = 0,
        Unison = 1,
        YouTubeCaptions = 2,
        YouTubeMusic = 3,
        LrcLib = 4,
        BetterLyrics = 5, // added after the others, so saved choices keep their meaning
        BetterLyricsQq = 6, // QQ Music through Better Lyrics' /qq/getLyrics (2026-12-11)
        BiniLyrics = 7, // lrc.red (appended: saved values keep their meaning)
    }

    /// <summary>One piece of a credit line: text, optionally a link opened on click.</summary>
    internal sealed record CreditPart(string Text, string? Url = null);

    /// <summary>Lyrics from one source for one video.</summary>
    internal sealed class SourceLyrics
    {
        public SourceLyrics(LyricsSourceKind source, IReadOnlyList<LyricLine> lines, bool isTimed)
        {
            Source = source;
            Lines = lines;
            IsTimed = isTimed;
        }

        public LyricsSourceKind Source { get; }
        public IReadOnlyList<LyricLine> Lines { get; }
        /// <summary>False = text only (no timing): the One line view can't follow the video.</summary>
        public bool IsTimed { get; }
        /// <summary>"Artist – Song" when the source knows it; empty = use the video title.</summary>
        public string Title { get; init; } = string.Empty;
        /// <summary>Credit shown on the right of the hover row, e.g. YouTube Music's "Source: LyricFind",
        /// "Lyrics from Unison · &lt;submitter&gt;" (both linked, required by Unison's docs). Empty = none.</summary>
        public IReadOnlyList<CreditPart> Credits { get; init; } = Array.Empty<CreditPart>();
    }

    internal static class LyricsSources
    {
        /// <summary>
        /// Order Auto tries the lyrics sources in (YouTube Music links only): Better Lyrics first (15:32), then Unison,
        /// BiniLyrics, YouTube Music's own lyrics, LRCLib, and last the video's uploaded YouTube captions (timed to this
        /// exact video). Auto takes the first timed result, else the first with any text, so timed captions win over
        /// lyrics without timing. On normal YouTube links captions also have their own dropdown (16:12–16:21).
        /// </summary>
        public static readonly LyricsSourceKind[] AutoOrder =
        {
            LyricsSourceKind.BetterLyrics,
            LyricsSourceKind.BetterLyricsQq,
            LyricsSourceKind.Unison,
            LyricsSourceKind.BiniLyrics,
            LyricsSourceKind.YouTubeMusic,
            LyricsSourceKind.LrcLib,
            LyricsSourceKind.YouTubeCaptions,
        };

        /// <summary>Labels, indexed by <see cref="LyricsSourceKind"/>.</summary>
        public static readonly string[] Names = { "Auto", "Unison", "YouTube captions", "YouTube Music lyrics", "LRCLib", "Better Lyrics", "QQ Music (Better Lyrics)", "BiniLyrics" };

        /// <summary>Order of the Source dropdown (YouTube Music links): Auto, then the same order Auto tries.</summary>
        public static readonly LyricsSourceKind[] DropdownOrder =
        {
            LyricsSourceKind.Auto,
            LyricsSourceKind.BetterLyrics,
            LyricsSourceKind.BetterLyricsQq,
            LyricsSourceKind.Unison,
            LyricsSourceKind.BiniLyrics,
            LyricsSourceKind.YouTubeMusic,
            LyricsSourceKind.LrcLib,
            LyricsSourceKind.YouTubeCaptions,
        };

        /// <summary>Saved choice → source; unknown values → Auto.</summary>
        public static LyricsSourceKind FromConfig(int value) =>
            value >= 0 && value < Names.Length ? (LyricsSourceKind)value : LyricsSourceKind.Auto;

        /// <summary>True for music.youtube.com links: those get the lyrics box, every other link the subtitle box.</summary>
        public static bool IsYouTubeMusicLink(string? url) =>
            !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri)
            && uri.Host.Equals("music.youtube.com", StringComparison.OrdinalIgnoreCase);

        public static string Name(LyricsSourceKind kind) => Names[(int)kind];

        /// <summary>One HttpClient for the lyrics sources, naming the plugin in the User-Agent.</summary>
        public static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient(SubtitlesDebug.CreateHandler()) { Timeout = TimeSpan.FromSeconds(15) };
            string version = typeof(LyricsSources).Assembly.GetName().Version?.ToString() ?? "0";
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                $"XivMediaPlayer-NhaUwU/{version} (https://github.com/mrbjnb/XivMediaPlayer)");
            return client;
        }

        private static readonly Regex VideoIdPattern = new(@"^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled);

        /// <summary>
        /// The 11-character YouTube video id from a youtube.com / music.youtube.com / youtu.be link
        /// (watch?v=, /shorts/, /embed/, /live/, /v/), or null for anything else.
        /// </summary>
        public static string? YouTubeVideoId(string? url)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri)) return null;
            string host = uri.Host.ToLowerInvariant();
            string? id = null;
            if (host == "youtu.be")
            {
                id = uri.AbsolutePath.Trim('/').Split('/')[0];
            }
            else if (host == "youtube.com" || host.EndsWith(".youtube.com", StringComparison.Ordinal)
                     || host == "youtube-nocookie.com" || host.EndsWith(".youtube-nocookie.com", StringComparison.Ordinal))
            {
                foreach (string part in uri.Query.TrimStart('?').Split('&'))
                {
                    if (part.StartsWith("v=", StringComparison.Ordinal))
                    {
                        id = Uri.UnescapeDataString(part.Substring(2));
                        break;
                    }
                }
                if (id == null)
                {
                    string[] segs = uri.AbsolutePath.Trim('/').Split('/');
                    if (segs.Length >= 2 && (segs[0] == "shorts" || segs[0] == "embed" || segs[0] == "live" || segs[0] == "v"))
                        id = segs[1];
                }
            }
            return id != null && VideoIdPattern.IsMatch(id) ? id : null;
        }

        /// <summary>
        /// Adds an empty line (the box shows nothing) after each line whose end is more than 5 s before
        /// the next line starts, like Better Lyrics' instrumental gaps (@braccato/parsers, 5000 ms).
        /// <paramref name="ends"/>[i] is the end time of line i in ms (or -1 when unknown).
        /// </summary>
        public static List<LyricLine> AddGaps(IReadOnlyList<LyricLine> lines, IReadOnlyList<long> ends, long gapMs = 5000)
        {
            var result = new List<LyricLine>(lines.Count + 8);
            for (int i = 0; i < lines.Count; i++)
            {
                result.Add(lines[i]);
                long end = ends[i];
                if (end <= lines[i].StartMs) continue;
                long nextStart = i + 1 < lines.Count ? lines[i + 1].StartMs : long.MaxValue;
                if (nextStart - end > gapMs) result.Add(new LyricLine(end, string.Empty));
            }
            return result;
        }

        /// <summary>Same lines without timing (for sources that are never used for sync, like LRCLib).</summary>
        public static List<LyricLine> Untimed(IEnumerable<LyricLine> lines)
        {
            var result = new List<LyricLine>();
            foreach (var l in lines)
            {
                if (l.Text.Length == 0 && (result.Count == 0 || result[^1].Text.Length == 0)) continue;
                result.Add(new LyricLine(-1, l.Text));
            }
            while (result.Count > 0 && result[^1].Text.Length == 0) result.RemoveAt(result.Count - 1);
            return result;
        }
    }
}
