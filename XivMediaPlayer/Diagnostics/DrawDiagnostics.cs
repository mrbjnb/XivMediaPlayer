using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace XivMediaPlayer.Diagnostics
{
    /// <summary>
    /// DIAGNOSTIC BUILD ONLY. Writes per-second drawing numbers for the world-screen flicker hunt
    /// to pluginConfigs/XivMediaPlayer/draw-diag-*.log. All counters are touched on the draw
    /// thread except VlcFrames (VLC thread, Interlocked).
    /// Use "/media mark [text]" in game to put a marker line into the file.
    /// </summary>
    internal static class DrawDiagnostics
    {
        private const long MaxFileBytes = 50L * 1024 * 1024;
        private const int MaxEventsPerSecond = 20;

        private static readonly object WriterLock = new object();
        private static StreamWriter? _writer;
        private static string _path = string.Empty;
        private static long _bytesWritten;
        private static bool _stopped;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static long _secondStartTicks;
        private static long _lastFrameTicks;
        private static int _eventsThisSecond;

        public static string FilePath => _path;

        // Non-blocking 1-pixel reads: composite output at the screen centre, and the video texture centre.
        public static readonly PixelProbe CompositeProbe = new PixelProbe();
        public static readonly PixelProbe VideoProbe = new PixelProbe();

        // --- frame ---
        public static int OnDraw, NotReady, World, NoWorld, VideoSrvZero, EarlyReturnClick, MultiQuad;
        public static double DtMaxMs;
        public static int LastTvs = -1, LastBanners = -1, TvCountChanges;

        // --- camera ---
        public static int CamNull, CamError, CamMissing;

        // --- video texture (VideoWindow) ---
        public static int Uploads, TexRecreate, BlackFrame, SrvChanges, TrueSizeChanges;
        public static long VlcFrames; // Interlocked
        public static ulong VlcFrameSkips; // VLC frames never uploaded (count jumped by > 1)
        public static string VideoSize = "-";
        private static IntPtr _lastSrv;
        private static int _lastTrueW, _lastTrueH;
        private static int _lastTexW = -1, _lastTexH = -1, _lastSizeTrueW = -1, _lastSizeTrueH = -1;

        // --- WorldVideoRenderer.Render paths ---
        public static int RenderCalls, RenderEarly, RenderCulled, OcclOk, OcclNothing, ScreenSpace,
            SsInitFail, SsNoDepthSrv, SsRenderFalse, SsSnapNull, SsException, RtResize;

        // --- captures ---
        public static int DepthOk, DepthNoPtr, DepthError, DepthRecreate, RbQueued, RbRead, RbStill, RbSkip, DepthDataNull;
        public static string DepthInfo = "-";
        public static int UiOk, UiFail, UiRectMin = int.MaxValue, UiRectMax = -1;

        // --- state ---
        public static int Hover, HoverOccluded, Playing, Paused, Screensaver, Loading, Resolving;
        public static string Viewport = "-";

        /// <summary>True while the debug log is being written (Settings → Advanced → drawing debug log).</summary>
        public static bool IsActive
        {
            get { lock (WriterLock) { return _writer != null && !_stopped; } }
        }

        public static void Start(string configDir, string pluginVersion, string configSummary)
        {
            if (IsActive) return;
            lock (WriterLock)
            {
                _stopped = false;
                _bytesWritten = 0;
                _lastFrameTicks = 0;
            }
            global::MediaPlayerCore.MediaDiagnostics.Enabled = true;
            try
            {
                Directory.CreateDirectory(configDir);
                _path = Path.Combine(configDir, $"draw-diag-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = false };
                WriteLine($"# XivMediaPlayer draw diagnostics, plugin {pluginVersion}, started {DateTime.Now:yyyy-MM-dd HH:mm:ss}, UTC offset {TimeZoneInfo.Local.GetUtcOffset(DateTime.Now)}");
                WriteLine($"# config: {configSummary}");
                WriteLine("# One line per second. Keys: see 'Video flickering on world screens' in the fix notes.");
                Flush();
                _secondStartTicks = Clock.ElapsedTicks;
            }
            catch
            {
                _writer = null;
                _stopped = true;
                global::MediaPlayerCore.MediaDiagnostics.Enabled = false;
            }
        }

        /// <summary>Call once at the very start of every OnDraw.</summary>
        public static void BeginDraw()
        {
            if (_stopped || _writer == null) return;
            long now = Clock.ElapsedTicks;
            if (_lastFrameTicks != 0)
            {
                double dt = (now - _lastFrameTicks) * 1000.0 / Stopwatch.Frequency;
                if (dt > DtMaxMs) DtMaxMs = dt;
            }
            _lastFrameTicks = now;

            if (now - _secondStartTicks >= Stopwatch.Frequency)
            {
                double seconds = (now - _secondStartTicks) / (double)Stopwatch.Frequency;
                FlushSecond(seconds);
                _secondStartTicks = now;
            }
            OnDraw++;
        }

        public static void NoteTvCounts(int tvs, int banners)
        {
            if (LastTvs >= 0 && (tvs != LastTvs || banners != LastBanners))
            {
                TvCountChanges++;
                Event($"screens {LastTvs}+{LastBanners} -> {tvs}+{banners} (tvs+banners)");
            }
            LastTvs = tvs;
            LastBanners = banners;
        }

        public static void NoteVideoTexture(IntPtr srv, int w, int h, int trueW, int trueH, bool isBlack)
        {
            if (isBlack) BlackFrame++;
            if (srv != _lastSrv)
            {
                if (_lastSrv != IntPtr.Zero) SrvChanges++;
                Event($"video texture handle changed ({(isBlack ? "black placeholder" : "video")}, {w}x{h}, true {trueW}x{trueH})");
                _lastSrv = srv;
            }
            if (trueW != _lastTrueW || trueH != _lastTrueH)
            {
                if (_lastTrueW != 0 || _lastTrueH != 0) TrueSizeChanges++;
                Event($"video true size {_lastTrueW}x{_lastTrueH} -> {trueW}x{trueH} (texture {w}x{h})");
                _lastTrueW = trueW;
                _lastTrueH = trueH;
            }
            if (w != _lastTexW || h != _lastTexH || trueW != _lastSizeTrueW || trueH != _lastSizeTrueH)
            {
                _lastTexW = w; _lastTexH = h; _lastSizeTrueW = trueW; _lastSizeTrueH = trueH;
                VideoSize = $"{w}x{h}/{trueW}x{trueH}";
            }
        }

        private static int _vpW = -1, _vpH = -1;
        public static void NoteViewport(int w, int h)
        {
            if (w == _vpW && h == _vpH) return;
            string text = $"{w}x{h}";
            Event($"viewport {Viewport} -> {text}");
            Viewport = text;
            _vpW = w;
            _vpH = h;
        }

        public static void NoteUiRects(int count)
        {
            if (count < UiRectMin) UiRectMin = count;
            if (count > UiRectMax) UiRectMax = count;
        }

        /// <summary>One-off event line (rate limited).</summary>
        public static void Event(string text)
        {
            if (_stopped || _writer == null) return;
            if (++_eventsThisSecond > MaxEventsPerSecond) return;
            WriteLine($"{DateTime.Now:HH:mm:ss.fff} EVENT {text}");
        }

        /// <summary>Multi-line block (e.g. "/media uisnap"), written as is.</summary>
        public static void RawBlock(string text)
        {
            if (_writer == null) return;
            WriteLine(text);
            Flush();
        }

        public static void Mark(string text)
        {
            if (_writer == null) return;
            WriteLine($"{DateTime.Now:HH:mm:ss.fff} MARK {text}");
            Flush();
        }

        private static void FlushSecond(double seconds)
        {
            // Lifecycle lines from MediaPlayerCore (create / play / change / stop / dispose / writer changes).
            try
            {
                foreach (var mediaEvent in global::MediaPlayerCore.MediaDiagnostics.TakeEvents())
                {
                    WriteLine(mediaEvent);
                }
            }
            catch { }

            var sb = new StringBuilder(512);
            sb.Append(DateTime.Now.ToString("HH:mm:ss"));
            sb.Append(" f=").Append(OnDraw);
            sb.Append(" fps=").Append((OnDraw / Math.Max(0.001, seconds)).ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append(" dtMax=").Append(DtMaxMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append(" notReady=").Append(NotReady);
            sb.Append(" world=").Append(World).Append(" noWorld=").Append(NoWorld);
            sb.Append(" scr=").Append(LastTvs).Append('+').Append(LastBanners).Append(" scrChg=").Append(TvCountChanges);
            sb.Append(" multi=").Append(MultiQuad);
            sb.Append(" clickRet=").Append(EarlyReturnClick);
            sb.Append(" | cam: null=").Append(CamNull).Append(" err=").Append(CamError).Append(" missing=").Append(CamMissing);
            sb.Append(" | vid: vlc=").Append(Interlocked.Exchange(ref VlcFrames, 0));
            sb.Append(" up=").Append(Uploads).Append(" skip=").Append(VlcFrameSkips);
            sb.Append(" recreate=").Append(TexRecreate).Append(" srvZero=").Append(VideoSrvZero);
            sb.Append(" black=").Append(BlackFrame).Append(" srvChg=").Append(SrvChanges);
            sb.Append(" sizeChg=").Append(TrueSizeChanges).Append(" size=").Append(VideoSize);
            sb.Append(" | draw: calls=").Append(RenderCalls).Append(" early=").Append(RenderEarly);
            sb.Append(" culled=").Append(RenderCulled).Append(" ok=").Append(OcclOk);
            sb.Append(" nothing=").Append(OcclNothing).Append(" ss=").Append(ScreenSpace);
            sb.Append(" ssWhy=init").Append(SsInitFail).Append("/srv").Append(SsNoDepthSrv)
              .Append("/fail").Append(SsRenderFalse).Append("/snap").Append(SsSnapNull).Append("/ex").Append(SsException);
            sb.Append(" rtResize=").Append(RtResize);
            sb.Append(" | depth: ok=").Append(DepthOk).Append(" noPtr=").Append(DepthNoPtr).Append(" err=").Append(DepthError);
            sb.Append(" recreate=").Append(DepthRecreate);
            sb.Append(" rb=q").Append(RbQueued).Append("/read").Append(RbRead).Append("/busy").Append(RbStill).Append("/skip").Append(RbSkip);
            sb.Append(" noData=").Append(DepthDataNull).Append(' ').Append(DepthInfo);
            sb.Append(" | ui: ok=").Append(UiOk).Append(" fail=").Append(UiFail);
            sb.Append(" rects=").Append(UiRectMax < 0 ? "-" : $"{UiRectMin}..{UiRectMax}");
            sb.Append(" | hover=").Append(Hover).Append(" hoverOccl=").Append(HoverOccluded);
            sb.Append(" play=").Append(Playing).Append(" pause=").Append(Paused);
            sb.Append(" saver=").Append(Screensaver).Append(" load=").Append(Loading).Append(" resolving=").Append(Resolving);
            sb.Append(" vp=").Append(Viewport);
            sb.Append(" | pxTv: ").Append(CompositeProbe.TakeSecond());
            sb.Append(" | pxVid: ").Append(VideoProbe.TakeSecond());
            string sources;
            try { sources = global::MediaPlayerCore.MediaDiagnostics.TakeSecond(); } catch (Exception ex) { sources = "err " + ex.Message; }
            sb.Append(" | src: ").Append(sources);
            string uiTv;
            try { uiTv = UiCullProbe.TakeSecond(); } catch (Exception ex) { uiTv = "err " + ex.Message; }
            sb.Append(" | uiTv: ").Append(uiTv);
            WriteLine(sb.ToString());
            Flush();
            Reset();
        }

        private static void Reset()
        {
            OnDraw = NotReady = World = NoWorld = VideoSrvZero = EarlyReturnClick = MultiQuad = 0;
            DtMaxMs = 0;
            TvCountChanges = 0;
            CamNull = CamError = CamMissing = 0;
            Uploads = TexRecreate = BlackFrame = SrvChanges = TrueSizeChanges = 0;
            VlcFrameSkips = 0;
            RenderCalls = RenderEarly = RenderCulled = OcclOk = OcclNothing = ScreenSpace = 0;
            SsInitFail = SsNoDepthSrv = SsRenderFalse = SsSnapNull = SsException = RtResize = 0;
            DepthOk = DepthNoPtr = DepthError = DepthRecreate = RbQueued = RbRead = RbStill = RbSkip = DepthDataNull = 0;
            UiOk = UiFail = 0;
            UiRectMin = int.MaxValue;
            UiRectMax = -1;
            Hover = HoverOccluded = Playing = Paused = Screensaver = Loading = Resolving = 0;
            _eventsThisSecond = 0;
        }

        private static void WriteLine(string line)
        {
            lock (WriterLock)
            {
                if (_writer == null || _stopped) return;
                try
                {
                    _writer.WriteLine(line);
                    _bytesWritten += line.Length + 1;
                    if (_bytesWritten > MaxFileBytes)
                    {
                        _writer.WriteLine("# stopped: file size limit reached");
                        _writer.Flush();
                        _stopped = true;
                    }
                }
                catch
                {
                    _stopped = true;
                }
            }
        }

        private static void Flush()
        {
            lock (WriterLock)
            {
                try { _writer?.Flush(); } catch { _stopped = true; }
            }
        }

        public static void Stop()
        {
            lock (WriterLock)
            {
                try
                {
                    _writer?.WriteLine($"# stopped {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                    _writer?.Flush();
                    _writer?.Dispose();
                }
                catch { }
                CompositeProbe.Dispose();
                VideoProbe.Dispose();
                UiCullProbe.Dispose();
                _writer = null;
                _stopped = true;
                global::MediaPlayerCore.MediaDiagnostics.Enabled = false;
            }
        }
    }
}
