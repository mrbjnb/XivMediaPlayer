using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace XivMediaPlayer.Diagnostics
{
    /// <summary>
    /// DIAGNOSTIC BUILD ONLY (ReShade + UI culling hunt).
    /// Once per second, copies the TV's screen area of the three pictures the UI-culling shader uses
    /// (back buffer copy, pre-UI scene RTM+0x68 copy, extrapolated vignette) into staging textures and
    /// reads them a few frames later without stalling (Map DoNotWait). On a grid of points inside the TV
    /// it redoes the shader's UI rule (DepthTestedRenderer PS, "insideUI && isInside && occlusion" block)
    /// and writes the numbers into the draw-diag log ("| uiTv:" field). "/media uisnap [text]" writes a
    /// character map of the TV plus raw example pixels.
    /// TV visibility uses the CPU depth (1/4 res, a few frames old) → approximate at character edges.
    /// </summary>
    internal static class UiCullProbe
    {
        private const int GridCols = 96;
        private const int GridRows = 54;
        private const float GlowMargin = 0.75f; // box grows by this share of the TV size on each side (glow area)
        private const int MaxShaderRects = 64; // shader only gets the first 64 addon rects
        private const float FullScreenShare = 0.9f;
        // Same values as the shader: below this alpha a name-only pixel is the glow and fades out.
        private const float NameGlowLow = 0.35f;
        private const float NameGlowHigh = 0.55f;

        private sealed class Source
        {
            public ID3D11Texture2D? Staging;
            public int StagingW, StagingH;
            public Format Format;
            public int TexW, TexH;
            public int BoxX, BoxY, BoxW, BoxH;
            public bool Queued;
        }

        private static readonly Source Bb = new Source();
        private static readonly Source Pre = new Source();
        private static readonly Source Vig = new Source();
        private static readonly Source Comp = new Source(); // finished TV composite (drawn by ImGui over the game)
        private static bool _uiCulling, _glow;

        private static bool _pending;
        private static int _pendingFrames;
        private static long _lastQueueTicks;
        private static string _lastFormats = "";
        private static string _lastRectNames = "";

        // Snapshot of the inputs at queue time.
        private static int _screenW, _screenH;
        private static float _bbMinX, _bbMinY, _bbMaxX, _bbMaxY;
        private static Vector3 _camPos, _camFwd, _camRight, _camUp, _c3TL, _c3TR, _c3BL;
        private static float _fovY, _aspect, _near, _far, _renderW, _renderH;
        private static bool _useDiffFallback;
        private static List<(int X, int Y, int W, int H, string Name)> _rects = new();
        private static XivMediaPlayer.Compositing.DepthBufferCapture? _depth;

        // Snapshot request from "/media uisnap".
        private static string? _snapRequest;

        // Per-second result text (last resolved probe in this second).
        private static string _secondText = "-";
        public static int Queued, Busy, Errors, NoInputs;

        public static void RequestSnapshot(string text) => _snapRequest = text ?? "";

        /// <summary>Called once per drawn screen (composite pass) after the shader ran.</summary>
        public static void Probe(
            ID3D11Device device, ID3D11DeviceContext context,
            ID3D11ShaderResourceView? backBufferSrv, ID3D11ShaderResourceView? preUiSrv, ID3D11ShaderResourceView? vignetteSrv,
            ID3D11ShaderResourceView? compositeSrv, bool uiCulling, bool glow,
            List<(int X, int Y, int W, int H, string Name)>? rects,
            XivMediaPlayer.Compositing.DepthBufferCapture depth,
            Vector2 lTL, Vector2 lTR, Vector2 lBR, Vector2 lBL,
            Vector3 c3TL, Vector3 c3TR, Vector3 c3BL,
            Vector3 camPos, Vector3 camFwd, Vector3 camRight, Vector3 camUp, float fovY, float aspect,
            float nearPlane, float farPlane, int screenW, int screenH, bool useDifferenceFallback)
        {
            try
            {
                if (_pending)
                {
                    if (TryResolve(context)) _pending = false;
                    else if (++_pendingFrames > 240) { _pending = false; Errors++; } // give up after ~4 s
                    return;
                }

                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (now - _lastQueueTicks < System.Diagnostics.Stopwatch.Frequency && _snapRequest == null) return;

                if (backBufferSrv == null) { NoInputs++; return; }

                float minX = MathF.Min(MathF.Min(lTL.X, lTR.X), MathF.Min(lBR.X, lBL.X));
                float maxX = MathF.Max(MathF.Max(lTL.X, lTR.X), MathF.Max(lBR.X, lBL.X));
                float minY = MathF.Min(MathF.Min(lTL.Y, lTR.Y), MathF.Min(lBR.Y, lBL.Y));
                float maxY = MathF.Max(MathF.Max(lTL.Y, lTR.Y), MathF.Max(lBR.Y, lBL.Y));
                // Grow the box so the room light (glow) around the TV is measured too.
                float growX = (maxX - minX) * GlowMargin, growY = (maxY - minY) * GlowMargin;
                minX -= growX; maxX += growX; minY -= growY; maxY += growY;
                minX = MathF.Max(0, minX); minY = MathF.Max(0, minY);
                maxX = MathF.Min(screenW, maxX); maxY = MathF.Min(screenH, maxY);
                if (maxX - minX < 2 || maxY - minY < 2) { NoInputs++; return; }

                _screenW = screenW; _screenH = screenH;
                _bbMinX = minX; _bbMinY = minY; _bbMaxX = maxX; _bbMaxY = maxY;

                bool ok = Queue(device, context, Bb, backBufferSrv, minX, minY, maxX, maxY);
                Queue(device, context, Pre, preUiSrv, minX, minY, maxX, maxY);
                Queue(device, context, Vig, vignetteSrv, minX, minY, maxX, maxY);
                Queue(device, context, Comp, compositeSrv, minX, minY, maxX, maxY);
                if (!ok) { NoInputs++; return; }
                _uiCulling = uiCulling;
                _glow = glow;

                string formats = $"bb={Bb.Format} {Bb.TexW}x{Bb.TexH}, preUI={(Pre.Queued ? $"{Pre.Format} {Pre.TexW}x{Pre.TexH}" : "none")}, vignette={(Vig.Queued ? $"{Vig.Format} {Vig.TexW}x{Vig.TexH}" : "none")}, composite={(Comp.Queued ? $"{Comp.Format} {Comp.TexW}x{Comp.TexH}" : "none")}, screen {screenW}x{screenH}, depth {depth.DepthWidth}x{depth.DepthHeight} render {depth.RenderWidth:F0}x{depth.RenderHeight:F0}";
                if (formats != _lastFormats)
                {
                    _lastFormats = formats;
                    DrawDiagnostics.Event("uiTv textures: " + formats);
                }

                _camPos = camPos; _camFwd = camFwd; _camRight = camRight; _camUp = camUp;
                _c3TL = c3TL; _c3TR = c3TR; _c3BL = c3BL;
                _fovY = fovY; _aspect = aspect; _near = nearPlane; _far = farPlane;
                _renderW = depth.RenderWidth; _renderH = depth.RenderHeight;
                _useDiffFallback = useDifferenceFallback;
                _depth = depth;
                _rects = rects != null ? new List<(int X, int Y, int W, int H, string Name)>(rects) : new();

                _pending = true;
                _pendingFrames = 0;
                _lastQueueTicks = now;
                Queued++;
            }
            catch (Exception ex)
            {
                Errors++;
                _pending = false;
                DrawDiagnostics.Event("uiTv probe error: " + ex.Message);
            }
        }

        private static bool Queue(ID3D11Device device, ID3D11DeviceContext context, Source s,
            ID3D11ShaderResourceView? srv, float minX, float minY, float maxX, float maxY)
        {
            s.Queued = false;
            if (srv == null) return false;
            using var res = srv.Resource;
            using var tex = res.QueryInterface<ID3D11Texture2D>();
            var d = tex.Description;
            if (d.SampleDescription.Count > 1) return false;
            s.TexW = (int)d.Width; s.TexH = (int)d.Height; s.Format = d.Format;

            // The shader samples every texture at screenUV = pixel / screen size → map the box per texture.
            int x0 = Math.Clamp((int)MathF.Floor(minX / _screenW * s.TexW), 0, s.TexW - 1);
            int y0 = Math.Clamp((int)MathF.Floor(minY / _screenH * s.TexH), 0, s.TexH - 1);
            int x1 = Math.Clamp((int)MathF.Ceiling(maxX / _screenW * s.TexW), x0 + 1, s.TexW);
            int y1 = Math.Clamp((int)MathF.Ceiling(maxY / _screenH * s.TexH), y0 + 1, s.TexH);
            int w = x1 - x0, h = y1 - y0;

            if (s.Staging == null || s.StagingW < w || s.StagingH < h || s.Staging.Description.Format != d.Format)
            {
                s.Staging?.Dispose();
                s.StagingW = Math.Max(w, (w + 255) / 256 * 256);
                s.StagingH = Math.Max(h, (h + 255) / 256 * 256);
                s.StagingW = Math.Min(s.StagingW, s.TexW);
                s.StagingH = Math.Min(s.StagingH, s.TexH);
                s.Staging = device.CreateTexture2D(new Texture2DDescription
                {
                    Width = s.StagingW, Height = s.StagingH, MipLevels = 1, ArraySize = 1,
                    Format = d.Format, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Staging, BindFlags = BindFlags.None, CPUAccessFlags = CpuAccessFlags.Read,
                });
            }

            context.CopySubresourceRegion(s.Staging, 0, 0, 0, 0, tex, 0, new Vortice.Mathematics.Box(x0, y0, 0, x1, y1, 1));
            s.BoxX = x0; s.BoxY = y0; s.BoxW = w; s.BoxH = h;
            s.Queued = true;
            return true;
        }

        private struct Mapped
        {
            public bool Ok;
            public IntPtr Data;
            public int Pitch;
        }

        private static bool TryMap(ID3D11DeviceContext context, Source s, out Mapped m)
        {
            m = default;
            if (!s.Queued || s.Staging == null) { m.Ok = false; return true; }
            var hr = context.Map(s.Staging, 0, Vortice.Direct3D11.MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out MappedSubresource mapped);
            if (hr.Failure) return false;
            m.Ok = true;
            m.Data = mapped.DataPointer;
            m.Pitch = (int)mapped.RowPitch;
            return true;
        }

        private static bool TryResolve(ID3D11DeviceContext context)
        {
            // Map all three or none (DoNotWait; retry next frame while the GPU is still busy).
            if (!TryMap(context, Bb, out var mBb)) { Busy++; return false; }
            if (!TryMap(context, Pre, out var mPre))
            {
                if (mBb.Ok) context.Unmap(Bb.Staging!, 0);
                Busy++; return false;
            }
            if (!TryMap(context, Vig, out var mVig))
            {
                if (mBb.Ok) context.Unmap(Bb.Staging!, 0);
                if (mPre.Ok) context.Unmap(Pre.Staging!, 0);
                Busy++; return false;
            }
            if (!TryMap(context, Comp, out var mComp))
            {
                if (mBb.Ok) context.Unmap(Bb.Staging!, 0);
                if (mPre.Ok) context.Unmap(Pre.Staging!, 0);
                if (mVig.Ok) context.Unmap(Vig.Staging!, 0);
                Busy++; return false;
            }

            try
            {
                if (mBb.Ok) Analyse(mBb, mPre, mVig, mComp);
            }
            catch (Exception ex)
            {
                Errors++;
                DrawDiagnostics.Event("uiTv analyse error: " + ex.Message);
            }
            finally
            {
                if (mBb.Ok) context.Unmap(Bb.Staging!, 0);
                if (mPre.Ok) context.Unmap(Pre.Staging!, 0);
                if (mVig.Ok) context.Unmap(Vig.Staging!, 0);
                if (mComp.Ok) context.Unmap(Comp.Staging!, 0);
            }
            return true;
        }

        // ---------- pixel reading ----------

        private static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

        /// <summary>Reads the texel of <paramref name="s"/> that the shader would sample at screen pixel (px, py).</summary>
        private static unsafe bool Read(Source s, in Mapped m, float px, float py, out Vector4 v)
        {
            v = default;
            if (!m.Ok) return false;
            int tx = Math.Clamp((int)(px / _screenW * s.TexW), 0, s.TexW - 1) - s.BoxX;
            int ty = Math.Clamp((int)(py / _screenH * s.TexH), 0, s.TexH - 1) - s.BoxY;
            if (tx < 0 || ty < 0 || tx >= s.BoxW || ty >= s.BoxH) return false;
            byte* row = (byte*)m.Data + (long)ty * m.Pitch;
            switch (s.Format)
            {
                case Format.B8G8R8A8_UNorm:
                case Format.B8G8R8A8_UNorm_SRgb:
                case Format.B8G8R8A8_Typeless:
                {
                    byte* p = row + tx * 4;
                    v = new Vector4(p[2] / 255f, p[1] / 255f, p[0] / 255f, p[3] / 255f);
                    break;
                }
                case Format.R8G8B8A8_UNorm:
                case Format.R8G8B8A8_UNorm_SRgb:
                case Format.R8G8B8A8_Typeless:
                {
                    byte* p = row + tx * 4;
                    v = new Vector4(p[0] / 255f, p[1] / 255f, p[2] / 255f, p[3] / 255f);
                    break;
                }
                case Format.R16G16B16A16_Float:
                {
                    ushort* p = (ushort*)(row + tx * 8);
                    v = new Vector4(
                        (float)BitConverter.Int16BitsToHalf((short)p[0]), (float)BitConverter.Int16BitsToHalf((short)p[1]),
                        (float)BitConverter.Int16BitsToHalf((short)p[2]), (float)BitConverter.Int16BitsToHalf((short)p[3]));
                    break;
                }
                case Format.R10G10B10A2_UNorm:
                {
                    uint u = *(uint*)(row + tx * 4);
                    v = new Vector4((u & 1023) / 1023f, ((u >> 10) & 1023) / 1023f, ((u >> 20) & 1023) / 1023f, (u >> 30) / 3f);
                    break;
                }
                default:
                    return false;
            }
            if (s.Format == Format.B8G8R8A8_UNorm_SRgb || s.Format == Format.R8G8B8A8_UNorm_SRgb)
            {
                // Shader reads through an sRGB view → linear values.
                v = new Vector4(SrgbToLinear(v.X), SrgbToLinear(v.Y), SrgbToLinear(v.Z), v.W);
            }
            return true;
        }

        private static float Sat(float x) => Math.Clamp(x, 0f, 1f);
        private static float MaxAbs3(Vector4 a, Vector3 b) => MathF.Max(MathF.Max(MathF.Abs(a.X - b.X), MathF.Abs(a.Y - b.Y)), MathF.Abs(a.Z - b.Z));

        // ---------- stats ----------

        private sealed class Stats
        {
            public int N, A0, ALo, AMid, AHi, D02, D10, D2_10, Ad10, Ui, UiCol, UiAlpha, UiSky, Pict;
            public double ASum, PreASum, DSum, D2Sum, AdSum, TSum, LeakOld, LeakNew;
            public int LeakOld02, LeakNew02;

            /// <summary>Colour the UI step adds onto the TV picture: old rule (gate 0.01) vs new rule (weight).</summary>
            public void AddLeak(float leakOld, float leakNew)
            {
                LeakOld += leakOld; LeakNew += leakNew;
                if (leakOld > 0.02f) LeakOld02++;
                if (leakNew > 0.02f) LeakNew02++;
            }

            public void Add(float bbA, float preA, float d, float d2, float ad, float trueAlpha, char cause, float pict)
            {
                N++;
                if (bbA <= 0.01f) A0++; else if (bbA < 0.1f) ALo++; else if (bbA < 0.9f) AMid++; else AHi++;
                ASum += bbA; PreASum += preA; DSum += d; D2Sum += d2; AdSum += ad; TSum += trueAlpha;
                if (d > 0.02f) D02++;
                if (d > 0.1f) D10++;
                if (d2 > 0.1f) D2_10++;
                if (ad > 0.1f) Ad10++;
                if (trueAlpha > 0.1f)
                {
                    Ui++;
                    if (cause == 'c') UiCol++; else if (cause == 'a') UiAlpha++; else UiSky++;
                }
                if (pict > 0.1f) Pict++;
            }

            public string Text()
            {
                if (N == 0) return "n=0";
                double n = N;
                return string.Create(CultureInfo.InvariantCulture,
                    $"n={N} a<=.01={A0} a<.1={ALo} a<.9={AMid} a>=.9={AHi} aAvg={ASum / n:F3} preA={PreASum / n:F3} col={DSum / n:F3}(>.02:{D02} >.1:{D10}) colVig>.1={D2_10} aDiff={AdSum / n:F3}(>.1:{Ad10}) UI={Ui}(col{UiCol}/alpha{UiAlpha}/sky{UiSky}) tAvg={TSum / n:F3} alphaOnly={Pict} leakOld={LeakOld / n:F3}(>.02:{LeakOld02}) leakNew={LeakNew / n:F3}(>.02:{LeakNew02})");
            }
        }

        private static float Lum(Vector3 c) => 0.299f * c.X + 0.587f * c.Y + 0.114f * c.Z;

        private static unsafe void Analyse(Mapped mBb, Mapped mPre, Mapped mVig, Mapped mComp)
        {
            // Room light (glow) around the TV: final pixel = back buffer blended with the composite
            // (ImGui alpha blend), gain = brightness added over the back buffer.
            int gN = 0, gLit = 0, gOver02 = 0, gOver05 = 0, gNoComp = 0;
            double gSum = 0, gBbLum = 0; float gMax = 0;
            bool hasPre = mPre.Ok;
            var scenery = new Stats();
            var window = new Stats();
            int inside = 0, hidden = 0, outsideRects = 0, depthMissing = 0;

            float bw = _bbMaxX - _bbMinX, bh = _bbMaxY - _bbMinY;
            int cols = Math.Max(1, (int)MathF.Min(GridCols, bw));
            int rows = Math.Max(1, (int)MathF.Min(GridRows, bh));
            bool snap = _snapRequest != null;
            char[,]? map = snap ? new char[rows, cols] : null;
            var examples = snap ? new List<string>() : null;
            int exCol = 0, exAlpha = 0, exClean = 0;

            int rectCount = Math.Min(MaxShaderRects, _rects.Count);
            float screenArea = (float)_screenW * _screenH;

            // Shader ray set-up (DepthTestedRenderer PS).
            float fovDist = 1f / MathF.Tan(_fovY * 0.5f);
            Vector3 tvRight = _c3TR - _c3TL;
            Vector3 tvDown = _c3BL - _c3TL;
            Vector3 tvNormal = Vector3.Normalize(Vector3.Cross(tvDown, tvRight));

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    char ch = ' ';
                    float px = _bbMinX + (c + 0.5f) * bw / cols;
                    float py = _bbMinY + (r + 0.5f) * bh / rows;
                    float u = px / _screenW, v = py / _screenH;

                    // isInside: ray from the camera through this pixel hits the TV rectangle.
                    float ndcX = u * 2f - 1f, ndcY = -(v * 2f - 1f);
                    Vector3 rayDir = Vector3.Normalize(ndcX * _aspect * _camRight + ndcY * _camUp - fovDist * _camFwd);
                    float denom = Vector3.Dot(tvNormal, rayDir);
                    bool isInside = false;
                    float t = -1f;
                    if (MathF.Abs(denom) > 1e-6f)
                    {
                        t = Vector3.Dot(_c3TL - _camPos, tvNormal) / denom;
                        Vector3 hit = _camPos + rayDir * t - _c3TL;
                        float tu = Vector3.Dot(hit, tvRight) / Vector3.Dot(tvRight, tvRight);
                        float tv = Vector3.Dot(hit, tvDown) / Vector3.Dot(tvDown, tvDown);
                        isInside = t > 0f && tu >= 0f && tu <= 1f && tv >= 0f && tv <= 1f;
                    }
                    if (!isInside)
                    {
                        char gch = GlowSample(mBb, mComp, px, py, ref gN, ref gLit, ref gOver02, ref gOver05, ref gNoComp, ref gSum, ref gBbLum, ref gMax);
                        if (map != null) map[r, c] = gch;
                        continue;
                    }
                    inside++;

                    // Depth (CPU copy, 1/4 res). Same UV maths as the shader's depthUV.
                    float scaleX = _renderW > 0 ? _renderW / _screenW : 1f;
                    float scaleY = _renderH > 0 ? _renderH / _screenH : 1f;
                    var depth = _depth!;
                    int dx = (int)(u * scaleX * depth.DepthWidth);
                    int dy = (int)(v * scaleY * depth.DepthHeight);
                    float gameDepth = depth.GetDepthAt(dx, dy);
                    if (gameDepth == 0f) depthMissing++; // 0 = sky or no data
                    float viewZ = Vector3.Dot(rayDir * t, -_camFwd);
                    float exactDepth = viewZ > 0f ? Sat(_near * (_far - viewZ) / (viewZ * (_far - _near))) : 0f;
                    if (gameDepth > exactDepth + 0.0001f)
                    {
                        hidden++;
                        GlowSample(mBb, mComp, px, py, ref gN, ref gLit, ref gOver02, ref gOver05, ref gNoComp, ref gSum, ref gBbLum, ref gMax);
                        if (map != null) map[r, c] = '#';
                        continue;
                    }

                    // Addon rectangles (shader: first 64, pixel centre).
                    bool insideUi = rectCount == 0;
                    bool inWindow = false;
                    for (int i = 0; i < rectCount; i++)
                    {
                        var rc = _rects[i];
                        if (px >= rc.X && px <= rc.X + rc.W && py >= rc.Y && py <= rc.Y + rc.H)
                        {
                            insideUi = true;
                            if ((float)rc.W * rc.H < FullScreenShare * screenArea) inWindow = true;
                        }
                    }
                    if (!insideUi) outsideRects++;

                    if (!Read(Bb, mBb, px, py, out var bb)) continue;
                    Vector4 pre = default, vig = default;
                    bool gotPre = hasPre && Read(Pre, mPre, px, py, out pre);
                    if (mVig.Ok) Read(Vig, mVig, px, py, out vig);

                    float bbA = bb.W;
                    float d = gotPre ? MaxAbs3(bb, new Vector3(pre.X, pre.Y, pre.Z)) : 0f;
                    var trueBg = new Vector3(Sat(pre.X - vig.X), Sat(pre.Y - vig.Y), Sat(pre.Z - vig.Z));
                    float d2 = gotPre ? MaxAbs3(bb, trueBg) : 0f;
                    float ad = gotPre ? MathF.Abs(bbA - pre.W) : 0f;
                    bool sky = gameDepth < 0.00001f;

                    // Shader rule.
                    float trueAlpha = 0f;
                    char cause = ' ';
                    float leakOld = 0f, leakNew = 0f;
                    float wt = Sat((bbA - 0.05f) / (0.12f - 0.05f));
                    float uiWeight = wt * wt * (3f - 2f * wt); // HLSL smoothstep(0.05, 0.12, bbA)
                    // Covered only by name tags or other full-screen rects (shader: !inWindow, with rects): the soft glow fades.
                    if (insideUi && !inWindow && rectCount != 0)
                    {
                        float nt = Sat((bbA - NameGlowLow) / (NameGlowHigh - NameGlowLow));
                        uiWeight *= nt * nt * (3f - 2f * nt); // HLSL smoothstep(NameGlowLow, NameGlowHigh, bbA)
                    }
                    if (insideUi)
                    {
                        if (gotPre)
                        {
                            trueAlpha = bbA;
                            if (sky && d < 0.02f) trueAlpha = 0f;
                            if (trueAlpha > 0.01f)
                            {
                                float est = Sat(d2 * 1.5f);
                                if (sky)
                                {
                                    trueAlpha = _useDiffFallback ? (d2 > 0.02f ? est : 0f) : bbA;
                                    cause = 's';
                                }
                                else
                                {
                                    trueAlpha = Sat(MathF.Max(est, ad));
                                    cause = est >= ad ? 'c' : 'a';
                                }
                                // Part of (back buffer - background) that lands on the TV: (1 - t) of it.
                                leakOld = d2 * (1f - trueAlpha);
                                leakNew = leakOld * uiWeight;
                            }
                            else trueAlpha = 0f;
                        }
                        else
                        {
                            trueAlpha = bbA; // old alpha-only fallback path (no pre-UI picture)
                            cause = 'a';
                        }
                    }

                    // Pictomancy-style alpha-only mask: UI share = 1 - (1 - a)^2.
                    float pict = 1f - (1f - bbA) * (1f - bbA);

                    (inWindow ? window : scenery).Add(bbA, pre.W, d, d2, ad, trueAlpha, cause, pict);
                    (inWindow ? window : scenery).AddLeak(leakOld, leakNew);

                    if (map != null)
                    {
                        // New rule: UI only where the weight lets it through.
                        ch = trueAlpha * uiWeight > 0.1f ? cause : '.';
                        if (ch == ' ') ch = '?';
                        map[r, c] = inWindow ? char.ToUpperInvariant(ch) : ch;
                        bool want = (ch == 'c' && exCol < 4) || (ch == 'a' && exAlpha < 4) || (ch == '.' && exClean < 2);
                        if (want)
                        {
                            if (ch == 'c') exCol++; else if (ch == 'a') exAlpha++; else exClean++;
                            examples!.Add(string.Create(CultureInfo.InvariantCulture,
                                $"  '{ch}' at {px:F0},{py:F0}{(inWindow ? " (window)" : "")}: bb=({bb.X:F3},{bb.Y:F3},{bb.Z:F3},a{bb.W:F3}) preUI=({pre.X:F3},{pre.Y:F3},{pre.Z:F3},a{pre.W:F3}) vig=({vig.X:F3},{vig.Y:F3},{vig.Z:F3}) depth={gameDepth:F6} tv={exactDepth:F6} col={d:F3} colVig={d2:F3} aDiff={ad:F3} -> UI {trueAlpha:F2} weight {uiWeight:F2} leakOld {leakOld:F3} leakNew {leakNew:F3}"));
                        }
                    }
                }
            }

            // Addon rectangles that overlap the TV box.
            var names = new StringBuilder();
            int overlapping = 0;
            for (int i = 0; i < _rects.Count; i++)
            {
                var rc = _rects[i];
                if (rc.X > _bbMaxX || rc.X + rc.W < _bbMinX || rc.Y > _bbMaxY || rc.Y + rc.H < _bbMinY) continue;
                overlapping++;
                if (overlapping <= 12)
                {
                    bool full = (float)rc.W * rc.H >= FullScreenShare * screenArea;
                    names.Append(names.Length > 0 ? ", " : "").Append(rc.Name).Append(' ').Append(rc.W).Append('x').Append(rc.H)
                         .Append(full ? " FULL" : "").Append(i >= MaxShaderRects ? " (not passed to shader)" : "");
                }
            }
            if (overlapping > 12) names.Append($", +{overlapping - 12} more");
            string rectText = names.Length > 0 ? names.ToString() : "none";
            if (rectText != _lastRectNames)
            {
                _lastRectNames = rectText;
                DrawDiagnostics.Event($"uiTv windows over the TV ({overlapping} of {_rects.Count}, shader gets {rectCount}): {rectText}");
            }

            string glowText = gN == 0 ? "glow[n=0]" : string.Create(CultureInfo.InvariantCulture,
                $"glow[setting={(_glow ? "on" : "off")} n={gN} lit={gLit} gainAvg={gSum / gN:F3} gainMax={gMax:F3} >.02={gOver02} >.05={gOver05} wallLum={gBbLum / gN:F3} noComposite={gNoComp}]");
            _secondText = string.Create(CultureInfo.InvariantCulture,
                $"cull={(_uiCulling ? "on" : "off")} {glowText} box={_bbMinX:F0},{_bbMinY:F0} {bw:F0}x{bh:F0} pts={inside} hidden={hidden} noRect={outsideRects} sky/noDepth={depthMissing} preUI={(hasPre ? "yes" : "NO")} scenery[{scenery.Text()}] window[{window.Text()}]");

            if (snap)
            {
                string note = _snapRequest ?? "";
                _snapRequest = null;
                var sb = new StringBuilder();
                sb.AppendLine($"{DateTime.Now:HH:mm:ss.fff} UISNAP {note}");
                sb.AppendLine("  legend: outside TV ' ' no room light, '1'-'9' room light added (1 = +0.01..0.05, 2 = +0.05..0.10, ... 9 = +0.40 or more); '#' something in front of TV, '.' TV shows, 'c' UI by colour difference, 'a' UI by alpha, 's' sky rule (with the new alpha weight); UPPER CASE = inside a real game window (not full-screen)");
                sb.AppendLine($"  grid {cols}x{rows} over box {_bbMinX:F0},{_bbMinY:F0} {bw:F0}x{bh:F0} (screen {_screenW}x{_screenH}); {_lastFormats}");
                sb.AppendLine("  windows over the TV: " + rectText);
                for (int r = 0; r < rows; r++)
                {
                    sb.Append("  |");
                    for (int c = 0; c < cols; c++) sb.Append(map![r, c] == '\0' ? ' ' : map[r, c]);
                    sb.AppendLine("|");
                }
                sb.AppendLine("  " + _secondText);
                foreach (var e in examples!) sb.AppendLine(e);
                try
                {
                    FineSnapshot(sb, map!, rows, cols, bw, bh, rectCount, screenArea, mBb, mPre, mVig, mComp);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("  UISNAP fine: error " + ex.Message);
                }
                DrawDiagnostics.RawBlock(sb.ToString().TrimEnd('\r', '\n'));
            }
        }

        // ---------- fine snapshot (/media uisnap) ----------

        private const int FineCells = 3;      // edge cells measured
        private const int FineSize = 64;      // pixels per side of each area
        private const int FineStep = 2;       // pixels between two points
        private const int FineSampleEvery = 4; // raw numbers for every 4th point of the middle row and column

        /// <summary>A map character for TV pixels (not outside the TV, not room light, not "in front of the TV").</summary>
        private static bool IsTvChar(char ch) => ch != '\0' && ch != ' ' && ch != '#' && !(ch >= '0' && ch <= '9');

        /// <summary>
        /// Second block of "/media uisnap": up to 3 edge cells (a '#' next to a TV cell) nearest the box centre, each as a
        /// 64x64 px area sampled every 2 px (32x32 characters) with the legend above plus 'o' = in front of the TV but the
        /// composite alpha is over 0.02. For every 4th point of the middle row and column the raw numbers.
        /// Uses the same textures and the same UI rule as the grid; the depth copy is 1/4 resolution, so a depth edge
        /// is blocky (one depth texel covers 4+ px). Diagnostic only, the shader is not touched.
        /// </summary>
        private static unsafe void FineSnapshot(StringBuilder sb, char[,] map, int rows, int cols, float bw, float bh,
            int rectCount, float screenArea, in Mapped mBb, in Mapped mPre, in Mapped mVig, in Mapped mComp)
        {
            float centreX = (_bbMinX + _bbMaxX) * 0.5f, centreY = (_bbMinY + _bbMaxY) * 0.5f;
            var edges = new List<(float Dist, int R, int C)>();
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    if (map[r, c] != '#') continue;
                    bool next = false;
                    for (int dr = -1; dr <= 1 && !next; dr++)
                        for (int dc = -1; dc <= 1 && !next; dc++)
                        {
                            int rr = r + dr, cc = c + dc;
                            if ((dr == 0 && dc == 0) || rr < 0 || cc < 0 || rr >= rows || cc >= cols) continue;
                            next = IsTvChar(map[rr, cc]);
                        }
                    if (!next) continue;
                    float px = _bbMinX + (c + 0.5f) * bw / cols, py = _bbMinY + (r + 0.5f) * bh / rows;
                    edges.Add(((px - centreX) * (px - centreX) + (py - centreY) * (py - centreY), r, c));
                }
            }
            edges.Sort((a, b) => a.Dist.CompareTo(b.Dist));

            int points = FineSize / FineStep;
            sb.AppendLine($"  UISNAP fine: {Math.Min(FineCells, edges.Count)} edge cell(s) of {edges.Count}; each {FineSize}x{FineSize} px, one character per {FineStep} px; legend as above plus 'o' = in front of the TV but composite alpha > 0.02; the depth picture is 1/4 resolution ({_depth!.DepthWidth}x{_depth!.DepthHeight}), so a depth edge is blocky");
            if (edges.Count == 0) { sb.AppendLine("  (no cell with something in front of the TV next to the TV picture)"); return; }

            for (int k = 0; k < Math.Min(FineCells, edges.Count); k++)
            {
                var (_, er, ec) = edges[k];
                float cx = _bbMinX + (ec + 0.5f) * bw / cols, cy = _bbMinY + (er + 0.5f) * bh / rows;
                float x0 = cx - FineSize * 0.5f, y0 = cy - FineSize * 0.5f;
                sb.AppendLine($"  fine {k + 1}: edge cell {ec},{er} centre {cx:F0},{cy:F0}, area from {x0:F0},{y0:F0}");
                var raw = new List<string>();
                for (int j = 0; j < points; j++)
                {
                    sb.Append("  |");
                    for (int i = 0; i < points; i++)
                    {
                        float px = x0 + i * FineStep + FineStep * 0.5f, py = y0 + j * FineStep + FineStep * 0.5f;
                        char ch = FinePoint(px, py, rectCount, screenArea, mBb, mPre, mVig, mComp, out string? line);
                        sb.Append(ch);
                        bool onMiddle = (j == points / 2 && i % FineSampleEvery == 0) || (i == points / 2 && j % FineSampleEvery == 0);
                        if (onMiddle && line != null)
                            raw.Add($"    '{ch}' at {px:F0},{py:F0}: {line}");
                    }
                    sb.AppendLine("|");
                }
                foreach (string line in raw) sb.AppendLine(line);
            }
        }

        /// <summary>One point of the fine snapshot: map character and (when the point is on or in front of the TV) the raw numbers.</summary>
        private static char FinePoint(float px, float py, int rectCount, float screenArea,
            in Mapped mBb, in Mapped mPre, in Mapped mVig, in Mapped mComp, out string? line)
        {
            line = null;
            float u = px / _screenW, v = py / _screenH;
            float fovDist = 1f / MathF.Tan(_fovY * 0.5f);
            Vector3 tvRight = _c3TR - _c3TL;
            Vector3 tvDown = _c3BL - _c3TL;
            Vector3 tvNormal = Vector3.Normalize(Vector3.Cross(tvDown, tvRight));

            float ndcX = u * 2f - 1f, ndcY = -(v * 2f - 1f);
            Vector3 rayDir = Vector3.Normalize(ndcX * _aspect * _camRight + ndcY * _camUp - fovDist * _camFwd);
            float denom = Vector3.Dot(tvNormal, rayDir);
            float t = -1f;
            bool isInside = false;
            if (MathF.Abs(denom) > 1e-6f)
            {
                t = Vector3.Dot(_c3TL - _camPos, tvNormal) / denom;
                Vector3 hit = _camPos + rayDir * t - _c3TL;
                float tu = Vector3.Dot(hit, tvRight) / Vector3.Dot(tvRight, tvRight);
                float tv = Vector3.Dot(hit, tvDown) / Vector3.Dot(tvDown, tvDown);
                isInside = t > 0f && tu >= 0f && tu <= 1f && tv >= 0f && tv <= 1f;
            }
            if (!isInside)
            {
                int n = 0, lit = 0, o2 = 0, o5 = 0, nc = 0; double s = 0, l = 0; float m = 0;
                return GlowSample(mBb, mComp, px, py, ref n, ref lit, ref o2, ref o5, ref nc, ref s, ref l, ref m);
            }

            float scaleX = _renderW > 0 ? _renderW / _screenW : 1f;
            float scaleY = _renderH > 0 ? _renderH / _screenH : 1f;
            var depth = _depth!;
            float gameDepth = depth.GetDepthAt((int)(u * scaleX * depth.DepthWidth), (int)(v * scaleY * depth.DepthHeight));
            float viewZ = Vector3.Dot(rayDir * t, -_camFwd);
            float exactDepth = viewZ > 0f ? Sat(_near * (_far - viewZ) / (viewZ * (_far - _near))) : 0f;

            Read(Bb, mBb, px, py, out var bb);
            bool gotComp = Read(Comp, mComp, px, py, out var comp);
            Vector4 pre = default, vig = default;
            bool gotPre = mPre.Ok && Read(Pre, mPre, px, py, out pre);
            if (mVig.Ok) Read(Vig, mVig, px, py, out vig);

            bool hidden = gameDepth > exactDepth + 0.0001f;

            // Same rule as the grid.
            bool insideUi = rectCount == 0;
            bool inWindow = false;
            for (int i = 0; i < rectCount; i++)
            {
                var rc = _rects[i];
                if (px >= rc.X && px <= rc.X + rc.W && py >= rc.Y && py <= rc.Y + rc.H)
                {
                    insideUi = true;
                    if ((float)rc.W * rc.H < FullScreenShare * screenArea) inWindow = true;
                }
            }
            float bbA = bb.W;
            float d = gotPre ? MaxAbs3(bb, new Vector3(pre.X, pre.Y, pre.Z)) : 0f;
            var trueBg = new Vector3(Sat(pre.X - vig.X), Sat(pre.Y - vig.Y), Sat(pre.Z - vig.Z));
            float d2 = gotPre ? MaxAbs3(bb, trueBg) : 0f;
            float ad = gotPre ? MathF.Abs(bbA - pre.W) : 0f;
            bool sky = gameDepth < 0.00001f;
            float wt = Sat((bbA - 0.05f) / (0.12f - 0.05f));
            float uiWeight = wt * wt * (3f - 2f * wt);
            if (insideUi && !inWindow && rectCount != 0)
            {
                float nt = Sat((bbA - NameGlowLow) / (NameGlowHigh - NameGlowLow));
                uiWeight *= nt * nt * (3f - 2f * nt);
            }
            float trueAlpha = 0f;
            char cause = ' ';
            if (insideUi)
            {
                if (gotPre)
                {
                    trueAlpha = bbA;
                    if (sky && d < 0.02f) trueAlpha = 0f;
                    if (trueAlpha > 0.01f)
                    {
                        float est = Sat(d2 * 1.5f);
                        if (sky) { trueAlpha = _useDiffFallback ? (d2 > 0.02f ? est : 0f) : bbA; cause = 's'; }
                        else { trueAlpha = Sat(MathF.Max(est, ad)); cause = est >= ad ? 'c' : 'a'; }
                    }
                    else trueAlpha = 0f;
                }
                else { trueAlpha = bbA; cause = 'a'; }
            }

            line = string.Create(CultureInfo.InvariantCulture,
                $"bb=({bb.X:F3},{bb.Y:F3},{bb.Z:F3},a{bb.W:F3}) preUI=({pre.X:F3},{pre.Y:F3},{pre.Z:F3},a{pre.W:F3}) comp=({comp.X:F3},{comp.Y:F3},{comp.Z:F3},a{comp.W:F3}){(gotComp ? "" : " (none)")} depth={gameDepth:F6} tv={exactDepth:F6} -> UI {trueAlpha:F2} weight {uiWeight:F2}{(hidden ? " (in front of the TV)" : "")}");

            if (hidden) return gotComp && comp.W > 0.02f ? 'o' : '#';
            char ch = trueAlpha * uiWeight > 0.1f ? cause : '.';
            if (ch == ' ') ch = '?';
            return inWindow ? char.ToUpperInvariant(ch) : ch;
        }

        private static char GlowSample(in Mapped mBb, in Mapped mComp, float px, float py,
            ref int n, ref int lit, ref int over02, ref int over05, ref int noComp, ref double sum, ref double bbLum, ref float max)
        {
            if (!Read(Bb, mBb, px, py, out var bb)) return ' ';
            if (!Read(Comp, mComp, px, py, out var comp)) { noComp++; return ' '; }
            n++;
            var bbRgb = new Vector3(bb.X, bb.Y, bb.Z);
            float a = Sat(comp.W);
            var final = bbRgb * (1f - a) + new Vector3(comp.X, comp.Y, comp.Z) * a;
            float gain = Lum(final) - Lum(bbRgb);
            bbLum += Lum(bbRgb);
            sum += gain;
            if (gain > max) max = gain;
            if (a > 0.01f) lit++;
            if (gain > 0.02f) over02++;
            if (gain > 0.05f) over05++;
            if (gain < 0.01f) return ' ';
            int d = Math.Clamp((int)(gain / 0.05f) + 1, 1, 9);
            return (char)('0' + d);
        }

        public static string TakeSecond()
        {
            string text = $"{_secondText} q={Queued} busy={Busy} err={Errors} noInput={NoInputs}";
            _secondText = "-";
            Queued = Busy = Errors = NoInputs = 0;
            return text;
        }

        public static void Dispose()
        {
            Bb.Staging?.Dispose(); Bb.Staging = null;
            Pre.Staging?.Dispose(); Pre.Staging = null;
            Vig.Staging?.Dispose(); Vig.Staging = null;
            Comp.Staging?.Dispose(); Comp.Staging = null;
            _pending = false;
            _depth = null;
        }
    }
}
