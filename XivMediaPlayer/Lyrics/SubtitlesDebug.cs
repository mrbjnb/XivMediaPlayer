#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace XivMediaPlayer.Lyrics
{
    /// <summary>
    /// Subtitles debug log (fork: NhaUwU, Settings → Subtitles → "Debug log"). While ticked, the subtitle/lyrics code
    /// writes what it does into this in-memory list, and "Export subtitles log" saves only these lines. Nothing is
    /// written to dalamud.log, so Advanced → Export error log never contains them. Web requests are logged as
    /// host + path + status only (no query: it can hold song names or text sent for translation; keys sit in headers).
    /// </summary>
    internal static class SubtitlesDebug
    {
        private const int MaxLines = 3000;
        private static readonly object Lock = new();
        private static readonly List<string> Lines = new();

        /// <summary>Set every frame from Configuration.SubtitlesDebugLog.</summary>
        public static volatile bool Enabled;

        public static void Log(string message)
        {
            if (!Enabled) return;
            lock (Lock)
            {
                Lines.Add($"{DateTime.Now:HH:mm:ss.fff} {message}");
                if (Lines.Count > MaxLines) Lines.RemoveRange(0, Lines.Count - MaxLines);
            }
        }

        public static void Error(string message, Exception ex) =>
            Log($"ERROR {message} {ex.GetType().Name}: {ex.Message}");

        public static List<string> Snapshot()
        {
            lock (Lock) return new List<string>(Lines);
        }

        public static int Count
        {
            get { lock (Lock) return Lines.Count; }
        }

        public static void Clear()
        {
            lock (Lock) Lines.Clear();
        }

        /// <summary>Handler for the subtitle code's HttpClients: logs every request while the debug log is on.</summary>
        public static HttpMessageHandler CreateHandler() => new LoggingHandler(new HttpClientHandler());

        private sealed class LoggingHandler : DelegatingHandler
        {
            public LoggingHandler(HttpMessageHandler inner) : base(inner) { }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                if (!Enabled) return await base.SendAsync(request, ct).ConfigureAwait(false);
                string what = $"{request.Method} {request.RequestUri?.Host}{request.RequestUri?.AbsolutePath}";
                var sw = Stopwatch.StartNew();
                try
                {
                    HttpResponseMessage response = await base.SendAsync(request, ct).ConfigureAwait(false);
                    Log($"HTTP {what} → {(int)response.StatusCode} {response.ReasonPhrase} ({sw.ElapsedMilliseconds} ms)");
                    return response;
                }
                catch (OperationCanceledException)
                {
                    Log($"HTTP {what} → cancelled or timed out ({sw.ElapsedMilliseconds} ms)");
                    throw;
                }
                catch (Exception ex)
                {
                    Log($"HTTP {what} → {ex.GetType().Name}: {ex.Message} ({sw.ElapsedMilliseconds} ms)");
                    throw;
                }
            }
        }
    }
}
