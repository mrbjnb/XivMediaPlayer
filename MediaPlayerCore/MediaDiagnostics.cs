using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace MediaPlayerCore {
  /// <summary>
  /// DIAGNOSTIC BUILD ONLY. Tracks every video source (one per MediaObject) that delivers pictures,
  /// and their lifecycle (create / play / change / stop / dispose). The XivMediaPlayer draw-diag log
  /// reads this once per second. Written from VLC threads, so everything is locked or Interlocked.
  /// </summary>
  public static class MediaDiagnostics {
    private static int _nextId;
    private static readonly object Lock = new object();
    private static readonly Dictionary<int, SourceStats> Sources = new Dictionary<int, SourceStats>();
    private static readonly ConcurrentQueue<string> Events = new ConcurrentQueue<string>();
    private const int MaxQueuedEvents = 500;

    private sealed class SourceStats {
      public int Id;
      public WeakReference<MediaObject>? Owner;
      public int Accepted;
      public int Blocked;
      public string BlockReason = "";
      public int W, H;
      public bool Retired;
    }

    /// <summary>Set by the plugin while its drawing debug log is on; when off nothing is collected.</summary>
    public static volatile bool Enabled;

    public static int NewSourceId() => Interlocked.Increment(ref _nextId);

    public static void Register(int id, MediaObject owner, string what) {
      if (!Enabled) return;
      lock (Lock) {
        Sources[id] = new SourceStats { Id = id, Owner = new WeakReference<MediaObject>(owner) };
      }
      Event($"#{id} created ({what})");
    }

    public static void Frame(int id, bool accepted, string blockReason, int w, int h) {
      if (!Enabled) return;
      lock (Lock) {
        if (!Sources.TryGetValue(id, out var s)) return;
        if (accepted) s.Accepted++; else { s.Blocked++; s.BlockReason = blockReason; }
        s.W = w;
        s.H = h;
      }
    }

    public static void Retire(int id) {
      lock (Lock) {
        if (Sources.TryGetValue(id, out var s)) s.Retired = true;
      }
    }

    public static void Event(string text) {
      if (!Enabled || Events.Count >= MaxQueuedEvents) return;
      Events.Enqueue($"{DateTime.Now:HH:mm:ss.fff} MEDIA {text}");
    }

    /// <summary>Drain queued lifecycle events (draw thread, once per second).</summary>
    public static List<string> TakeEvents() {
      var list = new List<string>();
      while (list.Count < 200 && Events.TryDequeue(out var e)) list.Add(e);
      return list;
    }

    /// <summary>
    /// One-second summary of every source that delivered or was refused pictures:
    /// "#id ok=N blocked=N(reason) WxH state". Sources that are retired and silent are forgotten.
    /// </summary>
    public static string TakeSecond() {
      var parts = new List<string>();
      lock (Lock) {
        foreach (var s in Sources.Values.OrderBy(v => v.Id)) {
          if (s.Accepted == 0 && s.Blocked == 0) continue;
          string state = "gone";
          if (s.Owner != null && s.Owner.TryGetTarget(out var owner)) {
            try { state = owner.DiagStateText; } catch { state = "?"; }
          }
          string text = $"#{s.Id} ok={s.Accepted}";
          if (s.Blocked > 0) text += $" blocked={s.Blocked}({s.BlockReason})";
          text += $" {s.W}x{s.H} {state}";
          parts.Add(text);
          s.Accepted = 0;
          s.Blocked = 0;
        }
        foreach (var id in Sources.Values.Where(v => v.Retired && v.Accepted == 0 && v.Blocked == 0
                     && (v.Owner == null || !v.Owner.TryGetTarget(out _))).Select(v => v.Id).ToList()) {
          Sources.Remove(id);
        }
      }
      return parts.Count == 0 ? "-" : string.Join(" ; ", parts);
    }
  }
}
