using LibVLCSharp.Shared;
using MediaPlayerCore.YtDlp;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NAudio.CoreAudioApi;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.PixelFormats;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Runtime.InteropServices;

namespace MediaPlayerCore {
  public class MediaObject : IDisposable {
    private IMediaGameObject _playerObject;
    private IMediaGameObject _camera;
    private SoundType _soundType;
    private bool _spatialAllowed;
    private LibVLC libVLC;
    private MediaPlayer _vlcPlayer;
    private MediaManager _parent;

    private MemoryMappedFile _vlcMappedFile;
    private MemoryMappedViewAccessor _vlcMappedViewAccessor;
    private byte[] _audioCopyBuffer = Array.Empty<byte>();
    private IntPtr _vlcBuffer = IntPtr.Zero;

    private IWavePlayer _waveOut;
    private WaveFormat _waveFormat;
    private BufferedWaveProvider _bufferedWaveProvider;
    private PanningSampleProvider _panningProvider;
    private VolumeSampleProvider _volumeProvider;
    private bool _isPlayingAudio = false;
    private bool _isLiveStream;

    public float Pan {
      get => _panningProvider?.Pan ?? 0;
      set {
        if (_panningProvider != null) {
          _panningProvider.Pan = Math.Clamp(value, -1f, 1f);
        }
      }
    }

    public event EventHandler<MediaError> OnErrorReceived;
    public event EventHandler<string> PlaybackStopped;
    public event EventHandler<string> PlaybackFinished;

    private string _soundPath;
    private string _libVLCPath;

    private uint _width = 1280;
    private uint _height = 720;

    /// <summary>
    /// RGBA is used, so 4 byte per pixel, or 32 bits.
    /// </summary>
    private const uint _bytePerPixel = 4;

    /// <summary>
    /// the number of bytes per "line"
    /// For performance reasons inside the core of VLC, it must be aligned to multiples of 32.
    /// </summary>
    private uint _pitch;

    /// <summary>
    /// The number of lines in the buffer.
    /// For performance reasons inside the core of VLC, it must be aligned to multiples of 32.
    /// </summary>
    private uint _lines;
    private float volumePercentage = 1;
    private float _baseVolume = 1;
    private bool _vlcWasAbleToStart;
    private bool _disposed;
    private bool _isDisposing;
    private readonly object _disposeLock = new object();

    private bool _audioOnly;
    private long _pendingResumeSeekMs;

    // Set once MediaManager stops/replaces this stream. A retired stream may never write pictures again,
    // even while VLC is still shutting it down (paused/stalled VLC players re-send their last picture
    // every 80 ms, which mixed a frozen picture into the next video = the world-screen flicker).
    private volatile bool _retired;

    // >0 while VLC is stopping or switching media on this player. VLC holds its input lock for the whole
    // stop, and Time/Length/Position/IsSeekable/SetPause wait on that lock, so calling them from the game
    // thread then froze the game (25-54 s seen). While busy, getters return the last known value and
    // pause/seek calls are skipped.
    private int _vlcBusy;
    private long _cachedTimeMs;
    private long _cachedLengthMs;
    private float _cachedPosition;
    private bool _cachedSeekable;
    private bool _cachedCanPause;

    // Last playback time from VLC's TimeChanged event (or the start position). A plain field read, so it is
    // safe where asking VLC for the time is not (the end event). Used to resume after an early end.
    private long _lastKnownTimeMs;
    // VLC sends no time while it refills after a seek, so for 10 s after one the seek target counts too
    // (a time event from before the seek can still arrive and overwrite the field).
    private long _seekTargetMs;
    private long _seekTick;
    public long LastKnownTimeMs {
      get {
        long last = Interlocked.Read(ref _lastKnownTimeMs);
        long tick = Interlocked.Read(ref _seekTick);
        if (tick != 0 && Environment.TickCount64 - tick < 10000) {
          return Math.Max(Interlocked.Read(ref _seekTargetMs), last);
        }
        return last;
      }
    }

    // Time actually played since the last Play/ChangeVideoStream: steps between time events of up to 2 s,
    // so seeks do not count.
    private long _playedMs;
    private long _prevTimeEventMs = -1;
    public long PlayedMs => Interlocked.Read(ref _playedMs);

    // The running buffering (TickCount64 at its start, 0 = none) and how long the last one took. A room jump
    // waits for the first and uses the second to know how far ahead to jump.
    private long _bufferingSince;
    private long _lastBufferingMs;
    public bool IsBuffering => Interlocked.Read(ref _bufferingSince) != 0;
    /// <summary>0 = nothing measured yet.</summary>
    public long LastBufferingMs => Interlocked.Read(ref _lastBufferingMs);

    // Signs of life from VLC (TickCount64), for the end safety net. VLC sends no time event while it buffers
    // or is paused, and keeps sending the same time while it waits to empty its output after the real end.
    private long _lastTimeEventTick;
    private long _lastNewTimeTick;
    private long _lastLifeTick;
    private long _steadyRunStartTick;
    /// <summary>Since the last time event with a new value.</summary>
    public long StandingStillMs => Environment.TickCount64 - Interlocked.Read(ref _lastNewTimeTick);
    /// <summary>How long the same time has been repeating without a break (0 = the last event is over 1.5 s old).</summary>
    public long SteadyStillMs {
      get {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastTimeEventTick) > SteadyGapMs) return 0;
        return now - Interlocked.Read(ref _steadyRunStartTick);
      }
    }
    /// <summary>Since the last time or buffering event.</summary>
    public long SilentMs => Environment.TickCount64 - Interlocked.Read(ref _lastLifeTick);
    private const long SteadyGapMs = 1500;

    // Where a seek really landed. While paused after a seek VLC reports the requested time, so a jump plays on and
    // reads the first time events: two forward steps of 1-1000 ms, far enough from where the seek started.
    private int _landCount;
    private long _landPrevMs = -1;
    private long _landFromMs;

    /// <summary>True once the time after the last seek is known; nowMs is the last time event plus its age.</summary>
    public bool TryGetLandedTime(out long nowMs) {
      nowMs = 0;
      if (Interlocked.Read(ref _seekTick) == 0 || Volatile.Read(ref _landCount) < 2) return false;
      nowMs = Interlocked.Read(ref _lastKnownTimeMs) + Math.Max(0, Environment.TickCount64 - Interlocked.Read(ref _lastTimeEventTick));
      return true;
    }

    private void OnLandingTimeEvent(long timeMs) {
      long previous = Interlocked.Exchange(ref _landPrevMs, timeMs);
      long step = timeMs - previous;
      if (previous >= 0 && step >= 1 && step <= 1000 && Math.Abs(timeMs - Interlocked.Read(ref _landFromMs)) > 1000) {
        Interlocked.Increment(ref _landCount);
      } else {
        Interlocked.Exchange(ref _landCount, 0);
      }
    }

    private void MarkAlive() {
      long now = Environment.TickCount64;
      Interlocked.Exchange(ref _lastTimeEventTick, now);
      Interlocked.Exchange(ref _lastNewTimeTick, now);
      Interlocked.Exchange(ref _lastLifeTick, now);
      Interlocked.Exchange(ref _steadyRunStartTick, now);
    }

    // One claim per video: VLC's end event and the safety net both have to claim it, so the end is handled once.
    private int _endClaimed;
    private bool TryClaimEnd() => Interlocked.CompareExchange(ref _endClaimed, 1, 0) == 0;
    private void ClearEndClaim() => Interlocked.Exchange(ref _endClaimed, 0);
    public bool EndClaimed => Volatile.Read(ref _endClaimed) != 0;

    private void SyncLogLine(string text) => _parent?.SyncLog?.Invoke(text);

    /// <summary>The safety net noticed an end that VLC did not report. Handled like VLC's own end event.</summary>
    public bool ReportMissedEnd(string rule, long stillMs) {
      if (_retired || _disposed || _isDisposing) return false;
      long position = Interlocked.Read(ref _lastKnownTimeMs);
      if (!TryClaimEnd()) {
        SyncLogLine($"[End] Safety net {rule} ignored: already handled (position {position} ms).");
        return false;
      }
      SyncLogLine($"[End] Noticed by safety net {rule}: position {position} ms, length {_cachedLengthMs} ms, time stood still for {stillMs} ms.");
      PlaybackFinished?.Invoke(this, "OK");
      return true;
    }

    private void OnBufferingEvent(float cache) {
      Interlocked.Exchange(ref _lastLifeTick, Environment.TickCount64);
      Interlocked.Exchange(ref _steadyRunStartTick, Environment.TickCount64);
      if (cache < 100f) {
        Interlocked.CompareExchange(ref _bufferingSince, Math.Max(1, Environment.TickCount64), 0);
        return;
      }
      long since = Interlocked.Exchange(ref _bufferingSince, 0);
      if (since != 0) Interlocked.Exchange(ref _lastBufferingMs, Environment.TickCount64 - since);
    }

    // Goes up right after every place that sets the player's time, so the display clock starts again from it.
    private int _timeSetCount;
    public int TimeSetCount => Volatile.Read(ref _timeSetCount);

    private void ResetTimeTracking(long startTimeMs) {
      Interlocked.Increment(ref _timeSetCount);
      Interlocked.Exchange(ref _bufferingSince, 0);
      Interlocked.Exchange(ref _lastBufferingMs, 0);
      Interlocked.Exchange(ref _lastKnownTimeMs, Math.Max(0, startTimeMs));
      Interlocked.Exchange(ref _seekTick, 0);
      Interlocked.Exchange(ref _seekTargetMs, 0);
      Interlocked.Exchange(ref _playedMs, 0);
      Interlocked.Exchange(ref _prevTimeEventMs, -1);
      Interlocked.Exchange(ref _landCount, 0);
      Interlocked.Exchange(ref _landPrevMs, -1);
      MarkAlive();
    }

    private void OnTimeEvent(long timeMs) {
      Interlocked.Exchange(ref _lastKnownTimeMs, timeMs);
      long prev = Interlocked.Exchange(ref _prevTimeEventMs, timeMs);
      OnLandingTimeEvent(timeMs);
      long now = Environment.TickCount64;
      long previousEventTick = Interlocked.Exchange(ref _lastTimeEventTick, now);
      Interlocked.Exchange(ref _lastLifeTick, now);
      if (prev != timeMs) Interlocked.Exchange(ref _lastNewTimeTick, now);
      if (prev != timeMs || now - previousEventTick > SteadyGapMs) Interlocked.Exchange(ref _steadyRunStartTick, now);
      long step = timeMs - prev;
      if (prev >= 0 && step > 0 && step <= 2000) Interlocked.Add(ref _playedMs, step);
    }
    public bool IsVlcBusy => Volatile.Read(ref _vlcBusy) > 0;

    private void RunVlcBlocking(string what, Action action) {
      Interlocked.Increment(ref _vlcBusy);
      var watch = Stopwatch.StartNew();
      try {
        action();
      } finally {
        Interlocked.Decrement(ref _vlcBusy);
        if (watch.ElapsedMilliseconds >= 500) {
          MediaDiagnostics.Event($"#{_diagId} VLC {what} took {watch.ElapsedMilliseconds} ms");
        }
      }
    }

    // DIAGNOSTIC BUILD: source id for the draw-diag log, last VLC event seen.
    private readonly int _diagId = MediaDiagnostics.NewSourceId();
    private volatile string _diagVlc = "new";
    public int DiagId => _diagId;
    public string DiagStateText =>
      _diagVlc + (_disposed ? ",disposed" : _isDisposing ? ",disposing" : "") + (_retired ? ",retired" : "")
      + (ReferenceEquals(_parent.CurrentVideoWriter, this) ? ",current" : "");

    private static string DiagPath(string? path) {
      if (string.IsNullOrEmpty(path)) return "(none)";
      string p = path;
      int q = p.IndexOf('?');
      if (q > 0) p = p.Substring(0, q);
      if (p.Length > 60) p = "..." + p.Substring(p.Length - 57);
      return p;
    }
    private int _audioVisualSampleBytes;

    public bool IsPendingResumeSeek => _pendingResumeSeekMs > 0;

    private volatile bool _startSeekPending;
    /// <summary>The seek to the start position, done 2 s after playback begins, is still to come.</summary>
    public bool IsStartSeekPending => _startSeekPending;

    public MediaObject(MediaManager parent, IMediaGameObject playerObject, IMediaGameObject camera,
      SoundType soundType, string soundPath, string libVLCPath, bool spatialAllowed, bool audioOnly = false) {
      _playerObject = playerObject;
      _audioOnly = audioOnly;
      _soundPath = soundPath;
      _camera = camera;
      _libVLCPath = libVLCPath;
      _parent = parent;
      this._soundType = soundType;
      _spatialAllowed = spatialAllowed;
      _pitch = Align(_width * _bytePerPixel);
      _lines = Align(_height);
      _vlcMappedFile = MemoryMappedFile.CreateNew(null, _pitch * _lines);
      _vlcMappedViewAccessor = _vlcMappedFile.CreateViewAccessor();
      _vlcBuffer = _vlcMappedViewAccessor.SafeMemoryMappedViewHandle.DangerousGetHandle();
      _parent.OnCleanupTime += _parent_OnCleanupTime;
      MediaDiagnostics.Register(_diagId, this, $"{(audioOnly ? "audio only, " : "")}{DiagPath(soundPath)}");
    }

    /// <summary>Called by MediaManager when this stream is stopped or replaced. Blocks all further pictures.</summary>
    internal void Retire() {
      if (_retired) return;
      _retired = true;
      try { _waveOut?.Stop(); } catch { }
      MediaDiagnostics.Retire(_diagId);
      MediaDiagnostics.Event($"#{_diagId} retired (VLC last event: {_diagVlc})");
    }

    private void _parent_OnCleanupTime(object? sender, EventArgs e) {
      Invalidated = true;
    }

    private static uint Align(uint size) {
      if (size % 32 == 0) {
        return size;
      }
      return ((size / 32) + 1) * 32;
    }

    public IMediaGameObject CharacterObject { get => _playerObject; set => _playerObject = value; }
    public float Volume {
      get {
        try {
          if (_vlcPlayer != null) {
            return _vlcPlayer.Volume;
          }
        } catch { }
        return 0;
      }
      set {
        if (_vlcPlayer != null) {
          try {
            float clampedValue = Math.Max(0f, value);
            float scale = clampedValue;
            if (clampedValue <= 1.0f) {
                // Apply a cubic curve below 100% to simulate logarithmic human hearing perception
                scale = (float)Math.Pow(clampedValue, 3);
            } else {
                // Keep linear scaling above 100% (volume boost) to prevent exponential speaker blowouts
                scale = 1.0f + (clampedValue - 1.0f);
            }

            int newValue = (int)(scale * 100f);
            if (newValue != _vlcPlayer.Volume) {
              _baseVolume = newValue;
              _vlcPlayer.Volume = (int)((float)newValue * volumePercentage);
              if (_volumeProvider != null) {
                  _volumeProvider.Volume = ((float)newValue / 100f * volumePercentage) * 2.0f; // Boost spatial audio to match native VLC output
              }
            }
          } catch (Exception e) { OnErrorReceived?.Invoke(this, new MediaError() { Exception = e }); }
        }
      }
    }
    public PlaybackState PlaybackState {
      get {
        if (_vlcPlayer != null) {
          try {
            var state = _vlcPlayer.State;
            if (state == LibVLCSharp.Shared.VLCState.Playing
                || state == LibVLCSharp.Shared.VLCState.Buffering
                || state == LibVLCSharp.Shared.VLCState.Opening) {
              return PlaybackState.Playing;
            }
            if (state == LibVLCSharp.Shared.VLCState.Paused) return PlaybackState.Paused;
            return PlaybackState.Stopped;
          } catch {
            return PlaybackState.Stopped;
          }
        } else {
          return PlaybackState.Stopped;
        }
      }
    }
    
    public LibVLCSharp.Shared.VLCState VlcState => _vlcPlayer?.State ?? LibVLCSharp.Shared.VLCState.Stopped;

    /// <summary>Whether VLC supports timecode seeks for the current source.</summary>
    public bool IsTimecodeSeekable {
      get {
        if (_vlcPlayer == null || _isLiveStream) return false;
        if (IsVlcBusy) return _cachedSeekable;
        try { return _cachedSeekable = _vlcPlayer.IsSeekable; } catch { return false; }
      }
    }

    public bool IsLiveStream => _isLiveStream;

    /// <summary>Whether VLC can pause the current source. VLC 3.0 stops one that cannot when paused.</summary>
    public bool CanPause {
      get {
        if (_vlcPlayer == null) return false;
        if (IsVlcBusy) return _cachedCanPause;
        try { return _cachedCanPause = _vlcPlayer.CanPause; } catch { return false; }
      }
    }

    private int PrepareSabrResumeSeek(string mediaPath, int startTimeMs)
    {
      if (startTimeMs > 0 && YtDlpManager.IsSabrLocalFile(mediaPath))
      {
        _pendingResumeSeekMs = startTimeMs;
        return 0;
      }

      _pendingResumeSeekMs = 0;
      return startTimeMs;
    }

    private void TryApplyPendingSabrResumeSeek()
    {
      if (_pendingResumeSeekMs <= 0 || _vlcPlayer == null || _disposed || _isLiveStream)
      {
        return;
      }

      long targetMs = _pendingResumeSeekMs;
      long availableMs = Length;
      const long safetyMs = 3000;

      bool stillDownloading = YtDlpManager.IsSabrLocalFile(_soundPath)
        && (_parent.IsSabrDownloadActive?.Invoke(_soundPath) ?? false);

      if (stillDownloading && availableMs > 0 && availableMs < targetMs - safetyMs)
      {
        return;
      }

      long seekMs = targetMs;
      if (_parent.SeekTimeClamper != null)
      {
        seekMs = _parent.SeekTimeClamper(seekMs);
      }
      else if (availableMs > safetyMs)
      {
        seekMs = Math.Min(seekMs, availableMs - safetyMs);
      }

      _pendingResumeSeekMs = 0;

      try
      {
        SeekLog("resume seek (SABR)", Interlocked.Read(ref _lastKnownTimeMs), seekMs, "sent");
        _vlcPlayer.Time = seekMs;
        Interlocked.Increment(ref _timeSetCount);
        _bufferedWaveProvider?.ClearBuffer();
        if (_vlcPlayer.State == LibVLCSharp.Shared.VLCState.Paused
          && !(_parent.ShouldStayPaused?.Invoke() ?? false))
        {
          _vlcPlayer.SetPause(false);
        }
      }
      catch (Exception ex)
      {
        Debug.WriteLine($"[MediaObject] Pending SABR resume seek failed: {ex}");
      }
    }

    private static bool IsBenignVlcLogMessage(string message)
      => message.Contains("DEMUX_GET_TIME", StringComparison.OrdinalIgnoreCase)
        || message.Contains("DEMUX_GET_LENGTH", StringComparison.OrdinalIgnoreCase)
        || message.Contains("DEMUX_GET_PTS", StringComparison.OrdinalIgnoreCase)
        || message.Contains("ES_OUT_SET_(GROUP_)PCR", StringComparison.OrdinalIgnoreCase)
        // These are produced by VLC's FFmpeg bridge when a non-seekable HTTP
        // source has no reference clock. They are not decode failures.
        || message.Contains("Timestamp conversion failed", StringComparison.OrdinalIgnoreCase)
        || message.Contains("Could not convert timestamp", StringComparison.OrdinalIgnoreCase)
        // VLC's prefetch module can emit this while input is deliberately
        // paused at a progressive cache frontier. It is not a decoder failure.
        || message.Contains("reading while paused (buggy demux?)", StringComparison.OrdinalIgnoreCase)
        || message.Contains("dav1d", StringComparison.OrdinalIgnoreCase)
        || message.Contains("Decoder feed error", StringComparison.OrdinalIgnoreCase)
        || message.Contains("Failed to set on top", StringComparison.OrdinalIgnoreCase);

    public long Time {
      get {
        if (_vlcPlayer == null || _isLiveStream) {
          return 0;
        }

        try {
          // Some HTTP VOD demuxers report non-seekable even though VLC still
          // provides a valid playback clock.  Progress display and room sync
          // need that clock; seekability is enforced by the setter instead.
          if (IsVlcBusy) return _cachedTimeMs;
          return _cachedTimeMs = _vlcPlayer.Time;
        } catch {
          return 0;
        }
      }
      set => SeekTo(value, "other");
    }

    /// <summary>Seeks to a time. The reason and the result go to the sync log.</summary>
    public void SeekTo(long value, string reason) {
        long fromMs = Interlocked.Read(ref _lastKnownTimeMs);
        // The clamp is for a growing YouTube SABR file.  Applying it to every
        // MediaObject makes unrelated sources inherit SABR's temporary buffer
        // frontier (and can turn a normal sync seek into a zero-time seek).
        if (YtDlpManager.IsSabrLocalFile(_soundPath) && _parent?.SeekTimeClamper != null)
        {
          value = _parent.SeekTimeClamper(value);
        }

        if (_vlcPlayer != null && IsVlcBusy) {
          MediaDiagnostics.Event($"#{_diagId} seek to {value} ms skipped: VLC busy stopping/switching");
          SeekLog(reason, fromMs, value, "skipped (VLC busy)");
          return;
        }
        if (_vlcPlayer != null) {
          try {
            if (_isLiveStream || (!_vlcPlayer.IsSeekable && _vlcPlayer.State == LibVLCSharp.Shared.VLCState.Playing))
            {
              if (!_isLiveStream && YtDlpManager.IsSabrLocalFile(_soundPath))
              {
                SeekLog(reason, fromMs, value, "video loaded again (SABR file)");
                ChangeVideoStream(_soundPath, _width, (int)value);
                return;
              }

              SeekLog(reason, fromMs, value, "skipped (cannot seek)");
              return; // Cannot seek live/non-seekable streams
            }
          } catch {}

          if (_vlcPlayer.State == LibVLCSharp.Shared.VLCState.Ended || _vlcPlayer.State == LibVLCSharp.Shared.VLCState.Stopped) {
            SeekLog(reason, fromMs, value, "video loaded again");
            ChangeVideoStream(_soundPath, _width, (int)value);
          } else {
            Interlocked.Exchange(ref _seekTargetMs, value);
            Interlocked.Exchange(ref _seekTick, Math.Max(1, Environment.TickCount64));
            // Keep the last known time in step with the seek, so it is not the old position right after a skip.
            Interlocked.Exchange(ref _lastKnownTimeMs, value);
            // A seek always buffers again: count it from here, before VLC's first event arrives.
            Interlocked.Exchange(ref _bufferingSince, Math.Max(1, Environment.TickCount64));
            MarkAlive();
            Interlocked.Exchange(ref _landCount, 0);
            Interlocked.Exchange(ref _landPrevMs, -1);
            Interlocked.Exchange(ref _landFromMs, fromMs);
            SeekLog(reason, fromMs, value, "sent");
            _vlcPlayer.Time = value;
            Interlocked.Increment(ref _timeSetCount);
            _bufferedWaveProvider?.ClearBuffer();
          }
        }
    }

    private void SeekLog(string reason, long fromMs, long to, string result) {
      string state;
      try { state = _vlcPlayer == null ? "none" : IsVlcBusy ? "busy" : _vlcPlayer.State.ToString(); } catch { state = "unknown"; }
      SyncLogLine($"[Seek] {reason}: from {fromMs} ms to {to} ms, VLC {state}, {result}.");
    }

    /// <summary>Milliseconds since VLC's last time event.</summary>
    public long TimeEventAgeMs => Environment.TickCount64 - Interlocked.Read(ref _lastTimeEventTick);

    public long Length {
      get {
        if (_vlcPlayer == null || _isLiveStream) {
          return 0;
        }

        try {
          // Duration can be known for a non-seekable VOD, so do not hide it
          // from the progress UI merely because seeking is unavailable.
          if (IsVlcBusy) return _cachedLengthMs;
          long length = _vlcPlayer.Length;
          return _cachedLengthMs = (length > 0 ? length : 0);
        } catch {
          return 0;
        }
      }
    }

    /// <summary>
    /// VLC's normalized playback position. Unlike Length, this is often
    /// available for HTTP VODs whose total duration is not exposed yet.
    /// </summary>
    public float Position {
      get {
        if (_vlcPlayer == null || _isLiveStream) {
          return 0f;
        }

        try {
          if (IsVlcBusy) return _cachedPosition;
          return _cachedPosition = Math.Clamp(_vlcPlayer.Position, 0f, 1f);
        } catch {
          return 0f;
        }
      }
    }

    public void Pause() {
      if (IsVlcBusy) { MediaDiagnostics.Event($"#{_diagId} Pause skipped: VLC busy"); return; }
      _vlcPlayer?.SetPause(true);
    }
    public void Resume() {
      if (IsVlcBusy) { MediaDiagnostics.Event($"#{_diagId} Resume skipped: VLC busy"); return; }
      _vlcPlayer?.SetPause(false);
    }

    /// <summary>
    /// Ensures VLC is playing when media is loaded. Safe to call repeatedly.
    /// </summary>
    public bool EnsurePlaying() {
      if (_disposed || _vlcPlayer == null || IsVlcBusy || _retired) {
        return false;
      }

      try {
        var state = _vlcPlayer.State;
        if (state == LibVLCSharp.Shared.VLCState.Playing) {
          return true;
        }

        if (state == LibVLCSharp.Shared.VLCState.Paused) {
          SyncLogLine("[Play] EnsurePlaying: a paused video is started again.");
          _vlcPlayer.SetPause(false);
          state = _vlcPlayer.State;
          return state == LibVLCSharp.Shared.VLCState.Playing
            || state == LibVLCSharp.Shared.VLCState.Buffering
            || state == LibVLCSharp.Shared.VLCState.Opening;
        }

        if (state == LibVLCSharp.Shared.VLCState.Stopped
            || state == LibVLCSharp.Shared.VLCState.Ended
            || state == LibVLCSharp.Shared.VLCState.Error) {
          SyncLogLine($"[Play] EnsurePlaying: a video in state {state} is started again.");
          ClearEndClaim(); // an ended video that starts again can end once more
          bool playResult = _vlcPlayer.Play();
          state = _vlcPlayer.State;
          return playResult && (state == LibVLCSharp.Shared.VLCState.Playing
            || state == LibVLCSharp.Shared.VLCState.Buffering
            || state == LibVLCSharp.Shared.VLCState.Opening);
        }

        return state == LibVLCSharp.Shared.VLCState.Opening
          || state == LibVLCSharp.Shared.VLCState.Buffering;
      } catch {
        return false;
      }
    }

    public SoundType SoundType { get => _soundType; set => _soundType = value; }
    public string SoundPath { get => _soundPath; set => _soundPath = value; }
    public IMediaGameObject Camera { get => _camera; set => _camera = value; }
    public bool Invalidated { get; internal set; }
    public bool SpatialAllowed { get => _spatialAllowed; set => _spatialAllowed = value; }
    public MediaManager Parent { get => _parent; set => _parent = value; }
    public bool IsDisposed => _disposed || _isDisposing;

    public void Stop() {
      Retire();
      var stopWatch = Stopwatch.StartNew();
      MediaDiagnostics.Event($"#{_diagId} Stop() start (VLC last event: {_diagVlc})");
      try {
        StopCore();
      } finally {
        MediaDiagnostics.Event($"#{_diagId} Stop() done in {stopWatch.ElapsedMilliseconds} ms");
      }
    }

    private void StopCore() {
      PlaybackStopped?.Invoke(this, "OK");
      if (_waveOut != null) {
        try { _waveOut.Stop(); } catch { }
      }
      if (_vlcPlayer != null) {
        try {
          var player = _vlcPlayer;
          RunVlcBlocking("Stop", () => player?.Stop());
        } catch (Exception e) { OnErrorReceived?.Invoke(this, new MediaError() { Exception = e }); }
      }
      Invalidated = true;
    }

    private static bool NeedsVideoCallbacks(string mediaPath, bool audioOnly)
    {
      return !audioOnly;
    }

    private static bool IsNetworkMediaPath(string mediaPath)
      => mediaPath.StartsWith("http", StringComparison.OrdinalIgnoreCase)
        || mediaPath.StartsWith("rtmp", StringComparison.OrdinalIgnoreCase)
        || mediaPath.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase)
        || mediaPath.StartsWith("srt:", StringComparison.OrdinalIgnoreCase);

    private bool TryResolvePlaybackPath(ref string mediaPath)
    {
      mediaPath = _parent.ResolvePlaybackPath(mediaPath);
      if (!YtDlpManager.IsSabrLocalFile(mediaPath) || File.Exists(mediaPath))
      {
        return true;
      }

      OnErrorReceived?.Invoke(this, new MediaError()
      {
        Exception = new FileNotFoundException($"SABR file not ready: {mediaPath}"),
      });
      return false;
    }

    private static bool IsHlsMediaPath(string mediaPath)
      => YtDlpManager.IsHlsStreamUrl(mediaPath)
        || mediaPath.Contains("/stream.m3u8", StringComparison.OrdinalIgnoreCase);

    private static void ApplyHttpHeadersToMedia(Media media, Dictionary<string, string>? httpHeaders, string defaultUserAgent)
    {
      string userAgent = defaultUserAgent;
      if (httpHeaders != null)
      {
        if (httpHeaders.TryGetValue("User-Agent", out string headerUserAgent) && !string.IsNullOrWhiteSpace(headerUserAgent))
        {
          userAgent = headerUserAgent;
        }

        if (httpHeaders.TryGetValue("Referer", out string referer) && !string.IsNullOrWhiteSpace(referer))
        {
          media.AddOption($":http-referrer={referer}");
        }

        if (httpHeaders.TryGetValue("Cookie", out string cookie) && !string.IsNullOrWhiteSpace(cookie))
        {
          media.AddOption($":http-cookie={cookie.Replace("#", "%23", StringComparison.Ordinal)}");
        }
      }

      media.AddOption($":http-user-agent={userAgent}");
    }

    public void Play(string mediaPath, float volume, int startTimeMs, Dictionary<string, string>? httpHeaders, string? slaveAudioPath = null, bool isLiveStream = false) {
      Task.Run(async delegate {
        try {
          MediaDiagnostics.Event($"#{_diagId} Play({DiagPath(mediaPath)}, start {startTimeMs} ms) state={PlaybackState} retired={_retired}");
          if (!string.IsNullOrEmpty(mediaPath) && PlaybackState == PlaybackState.Stopped) {
            try {
              _soundPath = mediaPath;
              _isLiveStream = isLiveStream;
              if (_isLiveStream) {
                startTimeMs = 0;
                slaveAudioPath = null;
              } else {
                startTimeMs = PrepareSabrResumeSeek(mediaPath, startTimeMs);
              }
              if (!TryResolvePlaybackPath(ref mediaPath))
              {
                return;
              }
              _soundPath = mediaPath;
              if (_retired || !ReferenceEquals(_parent.CurrentVideoWriter, this)) {
                MediaDiagnostics.Event($"#{_diagId} Play() skipped: stream already retired/replaced");
                return;
              }
              lock (_parent.FrameLock) {
                _parent.LastFrame = Array.Empty<byte>();
                _parent.LastFrameWidth = 0;
                _parent.LastFrameHeight = 0;
                _parent.LastFrameTrueWidth = 0;
                _parent.LastFrameTrueHeight = 0;
                _parent.LastFrameCount++;
              }
              string location = _libVLCPath + @"\libvlc\win-x64";
              Debug.WriteLine($"[MediaObject] Initializing VLC from: {location}");
              Debug.WriteLine($"[MediaObject] Media path: {mediaPath.Substring(0, Math.Min(100, mediaPath.Length))}...");

              Core.Initialize(location);
              string userAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

              var vlcArgs = new List<string> {
                "--vout=none", 
                "--http-reconnect"
              };

              libVLC = new LibVLC(vlcArgs.ToArray());

              // Hook VLC's internal log to catch errors
              libVLC.Log += (s, e) => {
                if (IsBenignVlcLogMessage(e.Message)) {
                  return;
                }

                if (e.Level >= LogLevel.Error) {
                  Debug.WriteLine($"[VLC-{e.Level}] {e.Module}: {e.Message}");
                  OnErrorReceived?.Invoke(this, new MediaError() { Exception = new Exception($"VLC [{e.Level}] {e.Module}: {e.Message}") });
                } else if (e.Level >= LogLevel.Warning) {
                  Debug.WriteLine($"[VLC-{e.Level}] {e.Module}: {e.Message}");
                }
              };

              var media = new Media(libVLC, mediaPath, IsNetworkMediaPath(mediaPath)
                ? FromType.FromLocation : FromType.FromPath);
              
              if (_audioOnly) {
                  media.AddOption(":no-video");
              }
              if (!string.IsNullOrEmpty(slaveAudioPath)) {
                  media.AddOption($":input-slave={slaveAudioPath}");
              }

              if (mediaPath.StartsWith("rtsp")) {
                  if (_audioOnly) {
                      media.AddOption(":network-caching=300");
                  } else {
                      media.AddOption(":network-caching=30");
                      media.AddOption(":clock-jitter=0");
                      media.AddOption(":drop-late-frames");
                      media.AddOption(":skip-frames");
                  }
              } else if (_isLiveStream) {
                  media.AddOption(":network-caching=3000");
                  media.AddOption(":live-caching=3000");
                  media.AddOption(":clock-jitter=0");
              } else if (YtDlpManager.IsSabrLocalFile(mediaPath)) {
                  media.AddOption(":file-caching=3000");
              } else if (YtDlpManager.IsSabrProxyUrl(mediaPath)) {
                  media.AddOption(":network-caching=5000");
              } else {
                  media.AddOption(":network-caching=2000");
              }
              
              if (!_isLiveStream && startTimeMs > 0) {
                  media.AddOption($":start-time={(startTimeMs / 1000.0).ToString(System.Globalization.CultureInfo.InvariantCulture)}");
              }

              ApplyHttpHeadersToMedia(media, httpHeaders, userAgent);
              
              lock (_disposeLock) {
                if (_disposed || _isDisposing) {
                   media.Dispose();
                   return;
                }

                _vlcPlayer = new MediaPlayer(media);
                ResetTimeTracking(_isLiveStream ? 0 : startTimeMs);
                _vlcPlayer.TimeChanged += (s, e) => OnTimeEvent(e.Time);
                MediaDiagnostics.Event($"#{_diagId} VLC player created");
                _vlcPlayer.Playing += (s, e) => { _diagVlc = "Playing"; MediaDiagnostics.Event($"#{_diagId} VLC Playing"); };
                _vlcPlayer.Paused += (s, e) => { _diagVlc = "Paused"; MediaDiagnostics.Event($"#{_diagId} VLC Paused"); };
                _vlcPlayer.Stopped += (s, e) => { _diagVlc = "Stopped"; MediaDiagnostics.Event($"#{_diagId} VLC Stopped"); };
                _vlcPlayer.EndReached += (s, e) => { _diagVlc = "Ended"; MediaDiagnostics.Event($"#{_diagId} VLC EndReached"); };
                _vlcPlayer.EncounteredError += (s, e) => { _diagVlc = "Error"; MediaDiagnostics.Event($"#{_diagId} VLC Error"); };
                _vlcPlayer.Buffering += (s, e) => { OnBufferingEvent(e.Cache); _diagVlc = e.Cache < 100f ? "Buffering" : (_diagVlc == "Buffering" ? "Playing" : _diagVlc); };
                
                if (_spatialAllowed) {
                    _vlcPlayer.SetAudioFormat("s16l", 48000, 1);
                    _vlcPlayer.SetAudioCallbacks(PlayAudio, PauseAudio, ResumeAudio, FlushAudio, DrainAudio);
                    
                    _waveFormat = new WaveFormat(48000, 16, 1);
                    _bufferedWaveProvider = new BufferedWaveProvider(_waveFormat);
                    _bufferedWaveProvider.BufferDuration = TimeSpan.FromSeconds(10);
                    _bufferedWaveProvider.DiscardOnBufferOverflow = true;
                    
                    _panningProvider = new PanningSampleProvider(_bufferedWaveProvider.ToSampleProvider());
                    _panningProvider.Pan = 0;
                    
                    _volumeProvider = new VolumeSampleProvider(_panningProvider);
                    _volumeProvider.Volume = (_baseVolume / 100f) * 2.0f; // Scale 0-100 to 0-1, boosted for spatial compensation
                    
                    TryInitSpatialAudioOutput(_volumeProvider, latencyMs: 150);
                }

                _vlcPlayer.Stopped += delegate {
                  // A replaced stream that stops late must not wipe the new video's picture.
                  if (_retired || !ReferenceEquals(_parent.CurrentVideoWriter, this)) return;
                  lock (_parent.FrameLock) {
                    _parent.LastFrame = Array.Empty<byte>();
                    _parent.LastFrameWidth = 0;
                _parent.LastFrameHeight = 0;
                _parent.LastFrameTrueWidth = 0;
                _parent.LastFrameTrueHeight = 0;
                    _parent.LastFrameCount++;
                  }
                };
                _vlcPlayer.EndReached += delegate {
                  // The position comes from the last time event: asking VLC from inside its own event can freeze it.
                  long position = Interlocked.Read(ref _lastKnownTimeMs);
                  if (_retired) { // replaced or stopped: not the current video
                    SyncLogLine($"[End] VLC end event ignored: old video (position {position} ms).");
                    return;
                  }
                  if (!TryClaimEnd()) {
                    SyncLogLine($"[End] VLC end event ignored: already handled (position {position} ms).");
                    return;
                  }
                  SyncLogLine($"[End] Reported by VLC: position {position} ms, length {_cachedLengthMs} ms.");
                  PlaybackFinished?.Invoke(this, "OK");
                };
                _vlcPlayer.EncounteredError += (s, e) => {
                  Debug.WriteLine("[MediaObject] VLC EncounteredError event fired!");
                  OnErrorReceived?.Invoke(this, new MediaError() { Exception = new Exception("VLC player encountered an error during playback.") });
                };
                if (NeedsVideoCallbacks(mediaPath, _audioOnly)) {
                    _vlcPlayer.SetVideoFormatCallbacks(VideoFormatSetup, null);
                    _vlcPlayer.SetVideoCallbacks(Lock, null, Display);
                }
              }

              _baseVolume = volume;
              Volume = volume;
              
              long exactSeekMs = _isLiveStream ? 0 : startTimeMs;
              _startSeekPending = exactSeekMs > 0;
              if (!_isLiveStream) {
                _vlcPlayer.Playing += (s, e) => {
                    if (exactSeekMs > 0) {
                        // Fire exact seek to correct keyframe snapping margin of error
                        Task.Run(async () => {
                          await Task.Delay(2000); // Bypass plugin load lag spike
                              if (_vlcPlayer != null) {
                                  SeekLog("start seek", Interlocked.Read(ref _lastKnownTimeMs), exactSeekMs, "sent");
                                  _vlcPlayer.Time = exactSeekMs;
                                  Interlocked.Increment(ref _timeSetCount);
                                  _bufferedWaveProvider?.ClearBuffer();
                              }
                          exactSeekMs = 0;
                          _startSeekPending = false;
                      });
                    }
                };
              }

              bool playResult = _vlcPlayer.Play();
              if (!playResult) {
                await Task.Delay(750);
                if (_vlcPlayer != null && !_disposed) {
                  playResult = _vlcPlayer.Play();
                }
              }
              Debug.WriteLine($"[MediaObject] VLC Play() returned: {playResult}");
              _vlcWasAbleToStart = playResult;

              if (!playResult) {
                OnErrorReceived?.Invoke(this, new MediaError() { Exception = new Exception("VLC Play() returned false — playback failed to start.") });
              } else if (_pendingResumeSeekMs > 0) {
                try { _vlcPlayer.SetPause(true); } catch { }
              }
            } catch (Exception e) {
              Debug.WriteLine($"[MediaObject] Play exception: {e}");
              OnErrorReceived?.Invoke(this, new MediaError() { Exception = e });
              PlaybackStopped?.Invoke(this, "OK");
            }
          } else {
            Debug.WriteLine($"[MediaObject] Play skipped. mediaPath empty={string.IsNullOrEmpty(mediaPath)}, state={PlaybackState}");
          }
        } catch (Exception e) {
          Debug.WriteLine($"[MediaObject] Outer play exception: {e}");
          OnErrorReceived?.Invoke(this, new MediaError() { Exception = e });
          PlaybackStopped?.Invoke(this, "ERR");
        }
      });
    }

    public void ChangeVideoStream(string soundPath, float width, int startTimeMs = 0, Dictionary<string, string>? httpHeaders = null, string? slaveAudioPath = null, bool isLiveStream = false) {
      MediaDiagnostics.Event($"#{_diagId} ChangeVideoStream({DiagPath(soundPath)}, start {startTimeMs} ms) player={(_vlcPlayer != null)} retired={_retired}");
      Task.Run(async delegate {
        try {
          if (_vlcPlayer != null) {
            _soundPath = soundPath;
            _isLiveStream = isLiveStream;
            if (_isLiveStream) {
              startTimeMs = 0;
              slaveAudioPath = null;
            } else {
              startTimeMs = PrepareSabrResumeSeek(soundPath, startTimeMs);
            }
            ResetTimeTracking(_isLiveStream ? 0 : startTimeMs);
            if (!TryResolvePlaybackPath(ref soundPath))
            {
              return;
            }
            _soundPath = soundPath;
            var media = new Media(libVLC, soundPath, IsNetworkMediaPath(soundPath)
                     ? FromType.FromLocation : FromType.FromPath);
            
            if (_audioOnly) {
                  media.AddOption(":no-video");
              }
              if (!string.IsNullOrEmpty(slaveAudioPath)) {
                  media.AddOption($":input-slave={slaveAudioPath}");
              }

            if (soundPath.StartsWith("rtsp")) {
                media.AddOption(":network-caching=30");
                media.AddOption(":clock-jitter=0");
                media.AddOption(":drop-late-frames");
                media.AddOption(":skip-frames");
            } else if (_isLiveStream) {
                media.AddOption(":network-caching=3000");
                media.AddOption(":live-caching=3000");
                media.AddOption(":clock-jitter=0");
            } else if (YtDlpManager.IsSabrLocalFile(soundPath)) {
                media.AddOption(":file-caching=3000");
            } else if (YtDlpManager.IsSabrProxyUrl(soundPath)) {
                media.AddOption(":network-caching=5000");
            } else {
                media.AddOption(":network-caching=2000");
            }
            
            if (!_isLiveStream && startTimeMs > 0) {
                media.AddOption($":start-time={(startTimeMs / 1000.0).ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            }

            string userAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";
            ApplyHttpHeadersToMedia(media, httpHeaders, userAgent);

            // Pre-parsing omitted to avoid blocking or premature audio leakage
            
            MediaPlayer playerToStop = null;
            lock (_disposeLock) {
                if (_disposed || _isDisposing) {
                    media.Dispose();
                    return;
                }
                playerToStop = _vlcPlayer;
            }

            // Explicitly stop the previous media before assigning the new one to prevent VLC from deadlocking
            // Do NOT hold _disposeLock while stopping!
            if (playerToStop != null) {
                try { RunVlcBlocking("Stop (change stream)", () => playerToStop.Stop()); } catch { }
                _bufferedWaveProvider?.ClearBuffer();
                await Task.Delay(250); // Allow LibVLC background thread to complete teardown
            }

            lock (_disposeLock) {
                if (_disposed || _isDisposing) {
                    media.Dispose();
                    return;
                }
                if (_vlcPlayer != null) {
                    var playerToChange = _vlcPlayer;
                    RunVlcBlocking("set media", () => playerToChange.Media = media);
                    if (NeedsVideoCallbacks(soundPath, _audioOnly)) {
                        _vlcPlayer.SetVideoFormatCallbacks(VideoFormatSetup, null);
                        _vlcPlayer.SetVideoCallbacks(Lock, null, Display);
                    }
                }
            }

            long exactSeekMs = _isLiveStream ? 0 : startTimeMs;
            _startSeekPending = exactSeekMs > 0;
            EventHandler<EventArgs> playingHandler = null;
            if (!_isLiveStream) {
              playingHandler = (s, e) => {
                  if (exactSeekMs > 0) {
                      Task.Run(async () => {
                          await Task.Delay(2000); // Bypass plugin load lag spike
                            if (_vlcPlayer != null && !_disposed) {
                                SeekLog("start seek", Interlocked.Read(ref _lastKnownTimeMs), exactSeekMs, "sent");
                                _vlcPlayer.Time = exactSeekMs;
                                Interlocked.Increment(ref _timeSetCount);
                                _bufferedWaveProvider?.ClearBuffer();
                            }
                          exactSeekMs = 0;
                          _startSeekPending = false;
                      });
                  }
                  if (_vlcPlayer != null) {
                      _vlcPlayer.Playing -= playingHandler;
                  }
              };
              _vlcPlayer.Playing += playingHandler;
            }

            ClearEndClaim(); // a new video (or the same one again) can end once more
            bool playResult = _vlcPlayer.Play();
            if (!playResult) {
              await Task.Delay(750);
              if (!_disposed && _vlcPlayer != null) {
                playResult = _vlcPlayer.Play();
              }
            }
            if (!playResult) {
              OnErrorReceived?.Invoke(this, new MediaError() { Exception = new Exception("VLC Play() returned false after stream change.") });
            } else if (_pendingResumeSeekMs > 0) {
              try { _vlcPlayer.SetPause(true); } catch { }
            }
          }
        } catch (Exception e) { OnErrorReceived?.Invoke(this, new MediaError() { Exception = e }); }
      });
    }

    public static float AngleDir(Vector3 fwd, Vector3 targetDir, Vector3 up) {
      Vector3 perp = Vector3.Cross(fwd, targetDir);
      float dir = Vector3.Dot(perp, up);
      return dir;
    }

    private IntPtr Lock(IntPtr opaque, IntPtr planes) {
      try {
        if (_vlcBuffer != IntPtr.Zero) {
            Marshal.WriteIntPtr(planes, _vlcBuffer);
        }
        return IntPtr.Zero;
      } catch {
        return IntPtr.Zero;
      }
    }

    public void ResetVolume() {
      // No-op for VLC-only path; volume is managed through the VLC player directly.
    }

      private void DrainAudio(IntPtr data) {
      }

      private void FlushAudio(IntPtr data, long pts) {
          // Explicitly clear the buffer on flush so that stale audio from before a seek isn't played.
          _bufferedWaveProvider?.ClearBuffer();
      }

      private void ResumeAudio(IntPtr data, long pts) {
          _waveOut?.Play();
      }

      private void PauseAudio(IntPtr data, long pts) {
          _waveOut?.Pause();
      }

        private void PlayAudio(IntPtr data, IntPtr samples, uint count, long pts) {
            if (_bufferedWaveProvider != null && _waveFormat != null) {
                int bytes = (int)count * _waveFormat.BlockAlign;
                if (_audioCopyBuffer.Length < bytes) {
                    _audioCopyBuffer = new byte[bytes];
                }
                Marshal.Copy(samples, _audioCopyBuffer, 0, bytes);
                _bufferedWaveProvider.AddSamples(_audioCopyBuffer, 0, bytes);

                _audioVisualSampleBytes += bytes;
                if (_audioVisualSampleBytes >= 4096)
                {
                    _audioVisualSampleBytes = 0;
                    _parent.UpdateAudioVisuals(_audioCopyBuffer.AsSpan(0, bytes));
                }

                if (_waveOut != null) {
                    if (_waveOut.PlaybackState != PlaybackState.Playing) {
                        // Wait until we have a healthy 300ms cushion before starting audio playback
                        if (_bufferedWaveProvider.BufferedDuration.TotalMilliseconds > 300) {
                            _waveOut.Play();
                        }
                    }
                }
            }
        }

      private void Display(IntPtr opaque, IntPtr picture) {
        lock (_disposeLock) {
            if (_disposed) return;
            if (_retired || _isDisposing || !ReferenceEquals(_parent.CurrentVideoWriter, this)) {
                // Old/replaced stream: refuse the picture (see _retired).
                MediaDiagnostics.Frame(_diagId, false,
                  _isDisposing ? "disposing" : _retired ? "retired" : "not current",
                  (int)_width, (int)_height);
                return;
            }
            try {
              lock (_parent.FrameLock) {
                int totalBytes = (int)(_pitch * _lines);
                if (_parent.LastFrame.Length != totalBytes) {
                    _parent.LastFrame = new byte[totalBytes];
                }
                Marshal.Copy(_vlcBuffer, _parent.LastFrame, 0, totalBytes);
                
                unsafe {
                    fixed (byte* ptr = _parent.LastFrame) {
                        for (int i = 3; i < totalBytes; i += 4) {
                            ptr[i] = 255;
                        }
                    }
                }
                
                _parent.LastFrameWidth = (int)(_pitch / _bytePerPixel);
                _parent.LastFrameHeight = (int)_lines;
                // Use VLC's decoded frame size, not track metadata. Metadata can be
                // slightly smaller and incorrectly crop the bottom via UV scaling.
                _parent.LastFrameTrueWidth = (int)_width;
                _parent.LastFrameTrueHeight = (int)_height;
                _parent.LastFrameCount++;
              }
              MediaDiagnostics.Frame(_diagId, true, "", (int)_width, (int)_height);

              TryApplyPendingSabrResumeSeek();
            } catch (Exception ex) {
                Debug.WriteLine($"[MediaObject] Display error: {ex}");
            }
        }
      }

      /// <summary>
      /// The visible picture size from VLC, if it is within 127 of the buffer size (VLC rounds some sizes up,
      /// e.g. AV1 to a multiple of 128). Falls back to the buffer size. 
      /// </summary>
      private void TryGetVisibleVideoSize(uint bufferWidth, uint bufferHeight, out uint width, out uint height) {
        width = bufferWidth;
        height = bufferHeight;
        try {
          MediaPlayer? player = _vlcPlayer;
          if (player == null) return;

          uint sizeW = 0, sizeH = 0;
          // Direct call: Size() only takes the media item's lock for a short copy, and stopping the player
          // waits for this callback, so the player cannot be freed under it.
          bool ok = player.Size(0, ref sizeW, ref sizeH);
          if (!ok || sizeW == 0 || sizeH == 0) {
            MediaDiagnostics.Event($"#{_diagId} visible size unavailable (buffer {bufferWidth}x{bufferHeight})");
            return;
          }

          // A rotated video may report its size swapped.
          foreach (var (w, h) in new[] { (sizeW, sizeH), (sizeH, sizeW) }) {
            if (w > 0 && h > 0 && w <= bufferWidth && h <= bufferHeight
                && bufferWidth - w <= 127 && bufferHeight - h <= 127) {
              width = w;
              height = h;
              break;
            }
          }
          MediaDiagnostics.Event($"#{_diagId} video size: buffer {bufferWidth}x{bufferHeight}, visible {sizeW}x{sizeH}, using {width}x{height}");
        } catch (Exception e) {
          Debug.WriteLine($"[MediaObject] Visible size lookup failed: {e.Message}");
        }
      }

      private uint VideoFormatSetup(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines) {
        byte[] rv32 = System.Text.Encoding.ASCII.GetBytes("RV32");
        Marshal.Copy(rv32, 0, chroma, 4);
        
        // VLC 3.0 passes the decoder's buffer size here (1090 rows for a 1080p video), not the visible size.
        // Using it makes VLC rescale the picture. Ask for the visible size and use it when it is plausible.
        TryGetVisibleVideoSize(width, height, out uint visibleWidth, out uint visibleHeight);
        width = visibleWidth;
        height = visibleHeight;

        _width = width;
        _height = height;
        _pitch = Align(_width * _bytePerPixel);
        _lines = Align(_height);
        
        pitches = _pitch;
        lines = _lines;

        if (_parent != null) {
            lock (_parent.FrameLock) {
                _parent.LastFrameTrueWidth = (int)_width;
                _parent.LastFrameTrueHeight = (int)_height;
            }
        }
        
        lock (_disposeLock) {
          if (!_disposed) {
            if (_vlcMappedViewAccessor != null) {
              _vlcMappedViewAccessor.Dispose();
            }
            if (_vlcMappedFile != null) {
              _vlcMappedFile.Dispose();
            }
            _vlcMappedFile = MemoryMappedFile.CreateNew(null, _pitch * _lines);
            _vlcMappedViewAccessor = _vlcMappedFile.CreateViewAccessor();
            _vlcBuffer = _vlcMappedViewAccessor.SafeMemoryMappedViewHandle.DangerousGetHandle();
          }
        }
        
        return 1;
      }

    public void Dispose() {
      MediaPlayer playerToStop = null;
      LibVLC libVlcToDispose = null;

      lock (_disposeLock) {
          if (_disposed || _isDisposing) {
            return;
          }
          _isDisposing = true;
          
          playerToStop = _vlcPlayer;
          libVlcToDispose = libVLC;
      }
      Retire();
      var disposeWatch = Stopwatch.StartNew();
      MediaDiagnostics.Event($"#{_diagId} Dispose() start (VLC last event: {_diagVlc}, player={(playerToStop != null)})");

      if (_waveOut != null) {
          try { _waveOut.Stop(); } catch { }
      }

      if (playerToStop != null) {
          PlaybackStopped?.Invoke(this, "OK");
          try { RunVlcBlocking("Stop (dispose)", () => playerToStop.Stop()); } catch { }
          try { RunVlcBlocking("Dispose", () => playerToStop.Dispose()); } catch { }
      }
      if (libVlcToDispose != null) {
          try { libVlcToDispose.Dispose(); } catch { }
      }

      lock (_disposeLock) {
          if (_disposed) return;
          _disposed = true;
          _pendingResumeSeekMs = 0;
          _parent.OnCleanupTime -= _parent_OnCleanupTime;
          
          _vlcPlayer = null;
          libVLC = null;
          MediaDiagnostics.Event($"#{_diagId} Dispose() done in {disposeWatch.ElapsedMilliseconds} ms");

          if (_vlcMappedViewAccessor != null) {
              _vlcMappedViewAccessor.Dispose();
              _vlcMappedViewAccessor = null;
          }
          if (_vlcMappedFile != null) {
              _vlcMappedFile.Dispose();
              _vlcMappedFile = null;
          }
          _vlcBuffer = IntPtr.Zero;

          if (_waveOut != null) {
              _waveOut.Stop();
              _waveOut.Dispose();
              _waveOut = null;
          }
      }
    }

    private void TryInitSpatialAudioOutput(ISampleProvider sampleProvider, int latencyMs)
    {
        try
        {
            var wasapi = new WasapiOut(AudioClientShareMode.Shared, latencyMs);
            wasapi.Init(sampleProvider);
            _waveOut = wasapi;
        }
        catch (Exception ex) when (ex is InvalidCastException or System.Runtime.InteropServices.COMException)
        {
            Debug.WriteLine($"[MediaObject] WasapiOut unavailable ({ex.GetType().Name}), using WaveOutEvent.");
            var waveOut = new WaveOutEvent();
            waveOut.Init(sampleProvider);
            _waveOut = waveOut;
        }
    }
  }
}





