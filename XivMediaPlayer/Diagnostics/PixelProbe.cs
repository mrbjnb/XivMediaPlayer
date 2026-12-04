using System;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace XivMediaPlayer.Diagnostics
{
    /// <summary>
    /// DIAGNOSTIC BUILD ONLY. Reads one pixel of a GPU texture a few frames late without
    /// stalling (ring of 1x1 staging textures, Map DoNotWait) and keeps simple per-second stats:
    /// samples, fully transparent, partly transparent, brightness min/max and big brightness jumps.
    /// Only 8-bit RGBA/BGRA formats are read; other formats are counted as "unsupported".
    /// </summary>
    internal sealed class PixelProbe : IDisposable
    {
        private const int RingSize = 4;
        private readonly ID3D11Texture2D?[] _ring = new ID3D11Texture2D?[RingSize];
        private readonly bool[] _pending = new bool[RingSize];
        private readonly Format[] _ringFormat = new Format[RingSize];
        private int _writeIndex;
        private float _lastLum = -1f;

        public int Samples, Transparent, Partial, Jumps, Unsupported, Busy;
        public float LumMin = float.MaxValue, LumMax = float.MinValue;

        /// <summary>Collect finished reads, then queue a copy of pixel (x, y) of <paramref name="source"/>.</summary>
        public void Probe(ID3D11Device device, ID3D11DeviceContext context, ID3D11Texture2D source, int x, int y)
        {
            try
            {
                for (int i = 0; i < RingSize; i++)
                {
                    int slot = (_writeIndex + i) % RingSize;
                    if (!_pending[slot]) continue;
                    if (!TryRead(context, slot)) { Busy++; break; }
                }

                var desc = source.Description;
                if (x < 0 || y < 0 || x >= desc.Width || y >= desc.Height || desc.SampleDescription.Count > 1) return;
                if (desc.Format != Format.R8G8B8A8_UNorm && desc.Format != Format.B8G8R8A8_UNorm
                    && desc.Format != Format.R8G8B8A8_UNorm_SRgb && desc.Format != Format.B8G8R8A8_UNorm_SRgb
                    && desc.Format != Format.R8G8B8A8_Typeless && desc.Format != Format.B8G8R8A8_Typeless)
                {
                    Unsupported++;
                    return;
                }

                int w = _writeIndex;
                if (_pending[w]) return;
                if (_ring[w] == null || _ringFormat[w] != desc.Format)
                {
                    _ring[w]?.Dispose();
                    _ring[w] = device.CreateTexture2D(new Texture2DDescription
                    {
                        Width = 1, Height = 1, MipLevels = 1, ArraySize = 1,
                        Format = desc.Format, SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Staging, BindFlags = BindFlags.None, CPUAccessFlags = CpuAccessFlags.Read,
                    });
                    _ringFormat[w] = desc.Format;
                }

                context.CopySubresourceRegion(_ring[w]!, 0, 0, 0, 0, source, 0, new Vortice.Mathematics.Box(x, y, 0, x + 1, y + 1, 1));
                _pending[w] = true;
                _writeIndex = (w + 1) % RingSize;
            }
            catch
            {
                Unsupported++;
            }
        }

        private unsafe bool TryRead(ID3D11DeviceContext context, int slot)
        {
            var tex = _ring[slot];
            if (tex == null) { _pending[slot] = false; return true; }
            var hr = context.Map(tex, 0, Vortice.Direct3D11.MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out MappedSubresource mapped);
            if (hr.Failure) return false;
            byte c0, c1, c2, a;
            try
            {
                byte* p = (byte*)mapped.DataPointer;
                c0 = p[0]; c1 = p[1]; c2 = p[2]; a = p[3];
            }
            finally
            {
                context.Unmap(tex, 0);
            }
            _pending[slot] = false;

            // Brightness ignores channel order (equal weights), so RGBA and BGRA give the same number.
            float lum = (c0 + c1 + c2) / (3f * 255f);
            Samples++;
            if (a == 0) Transparent++;
            else if (a < 250) Partial++;
            if (lum < LumMin) LumMin = lum;
            if (lum > LumMax) LumMax = lum;
            if (_lastLum >= 0f && Math.Abs(lum - _lastLum) > 0.25f) Jumps++;
            _lastLum = lum;
            return true;
        }

        public string TakeSecond()
        {
            string text = Samples == 0
                ? $"n=0 busy={Busy} unsup={Unsupported}"
                : string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"n={Samples} a0={Transparent} aPart={Partial} lum={LumMin:F2}..{LumMax:F2} jump={Jumps} busy={Busy} unsup={Unsupported}");
            Samples = Transparent = Partial = Jumps = Unsupported = Busy = 0;
            LumMin = float.MaxValue;
            LumMax = float.MinValue;
            return text;
        }

        public void Dispose()
        {
            for (int i = 0; i < RingSize; i++)
            {
                _ring[i]?.Dispose();
                _ring[i] = null;
                _pending[i] = false;
            }
        }
    }
}
