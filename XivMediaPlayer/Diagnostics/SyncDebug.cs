#nullable enable
using System;
using System.Collections.Generic;

namespace XivMediaPlayer.Diagnostics
{
    /// <summary>
    /// Sync debug log (Settings → Advanced → "Sync debug log"). While ticked, the watch-together code and the
    /// YouTube link wait write what they do into this in-memory list (at most 3000 lines), and "Export sync log"
    /// saves only these lines. Nothing is written to dalamud.log. Never log links, names, player hashes, OwnerIds,
    /// room IDs, headers or cookies here.
    /// </summary>
    internal static class SyncDebug
    {
        private const int MaxLines = 3000;
        private static readonly object Lock = new();
        private static readonly List<string> Lines = new();

        /// <summary>Set from Configuration.SyncDebugLog.</summary>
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

        public static List<string> Snapshot()
        {
            lock (Lock) return new List<string>(Lines);
        }

        public static void Clear()
        {
            lock (Lock) Lines.Clear();
        }
    }
}
