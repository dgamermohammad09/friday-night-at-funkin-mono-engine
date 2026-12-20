using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Newtonsoft.Json.Linq;
namespace FNF_MonoGame.Engine;

/// <summary>
/// A filtered Animate MovieClip instance (BlurFilter "BLF" / AdjustColorFilter "ACF") baked into one bitmap, like
/// flixel-animate's MovieClipInstance._bakeFilters -> FilterRenderer.bakeFilters (desktop GPU path,
/// FilterQuality.MEDIUM = FunkinSprite default): frame 0 of the clip (swfMode false) is drawn unsmoothed at 1/scale,
/// blurred with openfl's 7-tap BlurShader passes using the reduced radius pow(blur, 0.85) / (scale * 1.75), colour
/// matrix filters applied, then the bitmap is drawn back scaled by `scale`. Parts are kept in the clip's local space;
/// the texture is made on the main thread right before the composite that uses it is rendered.
/// </summary>
public sealed class FilterBake
{
    private static int _nextId;
    public readonly int Id = Interlocked.Increment(ref _nextId);
    public List<(SpriteFrame Frame, float A, float B, float C, float D, float TX, float TY)> Parts;
    public float CX, CY, SX = 1f, SY = 1f;
    public int OX, OY, W, H;
    public List<(bool Blur, float BX, float BY, int Q, float[] M)> Filters;
    public Texture2D Tex;
    public bool Failed;
}

public static class AtlasFilters
{
    private static readonly string _dumpDir = Environment.GetEnvironmentVariable("FNF_FILTERDUMP");
    public static readonly bool Disabled = Environment.GetEnvironmentVariable("FNF_NOFILTERS") == "1";
    private static readonly ConditionalWeakTable<object, Dictionary<string, List<(SpriteFrame, float, float, float, float, float, float)>>> _cache = new();

    /// <summary>Parts to draw for symbol instance <paramref name="si"/> whose resolved nested frame is
    /// <paramref name="local"/>: unchanged, or (filtered MovieClip) a single baked part in the same local space.</summary>
    public static List<(SpriteFrame Frame, float A, float B, float C, float D, float TX, float TY)> InstanceParts(JToken si,
        List<(SpriteFrame Frame, float A, float B, float C, float D, float TX, float TY)> local)
    {
        if (Disabled || si == null || local == null || local.Count == 0) return local;
        string st = (si["ST"] ?? si["symbolType"])?.ToString();
        if (st != "MC" && st != "movieclip") return local;
        if ((si["F"] ?? si["filters"]) is not JObject fo || fo.Count == 0) return local;
        string key = fo.ToString(Newtonsoft.Json.Formatting.None);
        var byKey = _cache.GetValue(local, _ => new Dictionary<string, List<(SpriteFrame, float, float, float, float, float, float)>>());
        lock (byKey)
        {
            if (byKey.TryGetValue(key, out var hit)) return hit;
            var made = Make(fo, local) ?? local;
            byKey[key] = made;
            return made;
        }
    }

    private static List<(SpriteFrame, float, float, float, float, float, float)> Make(JObject fo,
        List<(SpriteFrame Frame, float A, float B, float C, float D, float TX, float TY)> local)
    {
        var filters = new List<(bool, float, float, int, float[])>();
        float sx = 1f, sy = 1f;
        foreach (var kv in HxcppFieldOrder(fo))
        {
            var v = kv.Value;
            if (kv.Key == "BLF" || kv.Key == "blurFilter" || kv.Key == "BlurFilter")
            {
                float bx = (v["BLX"] ?? v["blurX"])?.Value<float>() ?? 4f;
                float by = (v["BLY"] ?? v["blurY"])?.Value<float>() ?? 4f;
                int q = (v["Q"] ?? v["quality"])?.Value<int>() ?? 1;
                // MovieClipInstance._bakeFilters (MEDIUM): qualityMult = remap(q, 0..3 -> 1..3) * 1.75, pixel factor 16
                float qm = (1f + q * 2f / 3f) * 1.75f;
                sx *= MathF.Max(bx / 16f * qm, 1f);
                sy *= MathF.Max(by / 16f * qm, 1f);
                filters.Add((true, bx, by, q, null));
            }
            else if (kv.Key == "ACF" || kv.Key == "adjustColorFilter" || kv.Key == "AdjustColorFilter")
            {
                float brt = (v["BRT"] ?? v["brightness"])?.Value<float>() ?? 0f;
                float hue = (v["H"] ?? v["hue"])?.Value<float>() ?? 0f;
                float ct = (v["CT"] ?? v["contrast"])?.Value<float>() ?? 0f;
                float sat = (v["SAT"] ?? v["saturation"])?.Value<float>() ?? 0f;
                filters.Add((false, 0, 0, 0, AdjustColorMatrix(brt, hue, ct, sat)));
            }
            // GF / DSF / bevels: not used by the base game's MovieClips
        }
        if (filters.Count == 0) return null;
        float mnx = float.MaxValue, mny = float.MaxValue, mxx = float.MinValue, mxy = float.MinValue;
        foreach (var (f, a, b, c, d, tx, ty) in local)
        {
            float w = f.Rotated ? f.SourceRect.Height : f.SourceRect.Width, h = f.Rotated ? f.SourceRect.Width : f.SourceRect.Height;
            float x1 = a * w + tx, y1 = b * w + ty, x2 = c * h + tx, y2 = d * h + ty, x3 = a * w + c * h + tx, y3 = b * w + d * h + ty;
            mnx = MathF.Min(mnx, MathF.Min(MathF.Min(tx, x1), MathF.Min(x2, x3))); mny = MathF.Min(mny, MathF.Min(MathF.Min(ty, y1), MathF.Min(y2, y3)));
            mxx = MathF.Max(mxx, MathF.Max(MathF.Max(tx, x1), MathF.Max(x2, x3))); mxy = MathF.Max(mxy, MathF.Max(MathF.Max(ty, y1), MathF.Max(y2, y3)));
        }
        if (mnx == float.MaxValue || mxx <= mnx || mxy <= mny) return null;
        // padding: bakeFilters draws the clip at 1/scale into a bitmap padded by expandFilterBounds(blur / scale);
        // filterFrame then filters into a bitmap of the SAME size (applyFilter with a target: no extra padding/offset)
        int p1x = 0, p1y = 0;
        foreach (var fl in filters)
        {
            if (!fl.Item1) continue;
            if (fl.Item2 > 0) p1x += (int)MathF.Ceiling(fl.Item2 / sx);
            if (fl.Item3 > 0) p1y += (int)MathF.Ceiling(fl.Item3 / sy);
        }
        int W = (int)MathF.Ceiling((mxx - mnx) / sx + 2 * p1x), H = (int)MathF.Ceiling((mxy - mny) / sy + 2 * p1y);
        if (W <= 0 || H <= 0 || W > 4096 || H > 4096) return null;
        var bake = new FilterBake
        {
            Parts = local, CX = mnx, CY = mny, SX = sx, SY = sy, OX = p1x, OY = p1y, W = W, H = H, Filters = filters
        };
        var frame = new SpriteFrame { Name = "__filtered_" + bake.Id, SourceRect = new Rectangle(0, 0, W, H), Bake = bake };
        // bakeFilters: element matrix = scale(sx, sy) + translate(filteredBounds - (resultBounds * scale - filteredBounds) / 2)
        //            = content bounds - p1 * scale
        return new List<(SpriteFrame, float, float, float, float, float, float)> { (frame, sx, 0f, 0f, sy, mnx - p1x * sx, mny - p1y * sy) };
    }

    /// <summary>Order in which flixel-animate sees the filter fields: FilterJson.resolve iterates Reflect.fields of the
    /// parsed JSON object, which on hxcpp is the anon object's string hash map (hash = h * 223 + c, bucket = hash &amp;
    /// (buckets - 1), buckets in ascending order, newest entry first inside a bucket) -> e.g. {"BLF", "ACF"} runs
    /// the colour filter BEFORE the blur.</summary>
    private static List<KeyValuePair<string, JToken>> HxcppFieldOrder(JObject fo)
    {
        var list = new List<KeyValuePair<string, JToken>>();
        foreach (var kv in fo) list.Add(new KeyValuePair<string, JToken>(kv.Key, kv.Value));
        int buckets = 2;
        while (list.Count > buckets * 2) buckets <<= 1;
        static uint Hash(string s) { uint h = 0; foreach (char c in s) h = unchecked(h * 223 + c); return h; }
        var ordered = new List<KeyValuePair<string, JToken>>(list.Count);
        for (int b = 0; b < buckets; b++)
            for (int i = list.Count - 1; i >= 0; i--)
                if ((Hash(list[i].Key) & (uint)(buckets - 1)) == b) ordered.Add(list[i]);
        return ordered;
    }

    private static float ReducedBlur(float b, float s) => MathF.Pow(b, 0.85f) / (s * 1.75f);

    /// <summary>animate.internal.filters.AdjustColorFilter.getColorMatrix (4x5, offsets in 0..255).</summary>
    private static float[] AdjustColorMatrix(float brightness, float hue, float contrast, float saturation)
    {
        double b = brightness, h = hue * Math.PI / 180.0, c = contrast / 100.0 + 1, s = saturation / 100.0 + 1;
        double lumR = 0.3086, lumG = 0.6094, lumB = 0.0820, cosH = Math.Cos(h), sinH = Math.Sin(h);
        double[] hMat = {
            lumR + cosH * (1 - lumR) + sinH * (-lumR), lumG + cosH * (-lumG) + sinH * (-lumG), lumB + cosH * (-lumB) + sinH * (1 - lumB), 0, 0,
            lumR + cosH * (-lumR) + sinH * (0.143), lumG + cosH * (1 - lumG) + sinH * (0.140), lumB + cosH * (-lumB) + sinH * (-0.283), 0, 0,
            lumR + cosH * (-lumR) + sinH * (-(1 - lumR)), lumG + cosH * (-lumG) + sinH * (lumG), lumB + cosH * (1 - lumB) + sinH * (lumB), 0, 0,
            0, 0, 0, 1, 0 };
        double[] sMat = {
            lumR * (1 - s) + s, lumG * (1 - s), lumB * (1 - s), 0, 0,
            lumR * (1 - s), lumG * (1 - s) + s, lumB * (1 - s), 0, 0,
            lumR * (1 - s), lumG * (1 - s), lumB * (1 - s) + s, 0, 0,
            0, 0, 0, 1, 0 };
        double[] cMat = { c, 0, 0, 0, 128 * (1 - c), 0, c, 0, 0, 128 * (1 - c), 0, 0, c, 0, 128 * (1 - c), 0, 0, 0, 1, 0 };
        double[] bMat = { 1, 0, 0, 0, b, 0, 1, 0, 0, b, 0, 0, 1, 0, b, 0, 0, 0, 1, 0 };
        static double[] Mul(double[] x, double[] y)
        {
            var r = new double[20];
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 5; j++)
                    r[i * 5 + j] = x[i * 5] * y[j] + x[i * 5 + 1] * y[j + 5] + x[i * 5 + 2] * y[j + 10] + x[i * 5 + 3] * y[j + 15] + (j == 4 ? x[i * 5 + 4] : 0);
            return r;
        }
        var m = Mul(Mul(Mul(bMat, cMat), sMat), hMat);
        var o = new float[20];
        for (int i = 0; i < 20; i++) o[i] = (float)m[i];
        return o;
    }

    /// <summary>Disposes the baked filter bitmaps referenced by these ticks (and nested bakes). Called when the owning
    /// sheet / results atlas is disposed; the bakes are per load, never shared between sheets.</summary>
    public static int DisposeBakes(IEnumerable<List<(SpriteFrame Frame, float A, float B, float C, float D, float TX, float TY)>> tickParts)
    {
        int n = 0;
        if (tickParts == null) return 0;
        foreach (var parts in tickParts)
            if (parts != null)
                foreach (var p in parts)
                    if (p.Frame?.Bake is { } b && b.Tex != null)
                    {
                        n += DisposeBakes(new[] { b.Parts });
                        if (!b.Tex.IsDisposed) { b.Tex.Dispose(); n++; }
                        b.Tex = null; b.Failed = true;   // never re-bake a disposed sheet's clip
                    }
        return n;
    }

    /// <summary>Bakes every not-yet-baked filtered part of these ticks. Switches render targets: call before binding
    /// the composite target.</summary>
    public static void EnsureBaked(GraphicsDevice gd, Texture2D atlas,
        List<List<(SpriteFrame Frame, float A, float B, float C, float D, float TX, float TY)>> tickParts)
    {
        if (tickParts == null) return;
        List<FilterBake> pending = null; HashSet<FilterBake> seen = null;
        foreach (var parts in tickParts)
            foreach (var p in parts)
                if (p.Frame.Bake is { } fb && fb.Tex == null && !fb.Failed)
                    Collect(fb, pending ??= new List<FilterBake>(), seen ??= new HashSet<FilterBake>());
        if (pending == null) return;
        var sw = System.Diagnostics.Stopwatch.StartNew(); _readbackMs = 0;
        if (_batch) BakeBatched(gd, atlas, pending);
        else foreach (var fb in pending) Bake(gd, atlas, fb);   // old path: one GPU readback (full pipeline sync) per bake
        if (_bakeLog || sw.ElapsedMilliseconds > 250)
            Console.WriteLine($"[FILTERBAKE] {pending.Count} bakes in {sw.Elapsed.TotalMilliseconds:F0} ms (readback {_readbackMs:F0} ms, batch={_batch})");
    }

    // GPU readbacks (RenderTarget2D.GetData) wait for the whole GPU queue. One per bake made a filtered atlas load cost
    // hundreds of full syncs: on this VM GPU under load blazin's character load took 148 s (dotnet-stack: main thread in
    // MapSubresource <- AtlasFilters.Bake). Batched: render a level's bakes first, then read them back (the first
    // GetData waits once, the rest are already finished). Same draws, same CPU filters -> identical pixels.
    // FNF_BAKEBATCH=0 = old one-sync-per-bake path, FNF_BAKELOG=1 logs every EnsureBaked.
    private static readonly bool _batch = Environment.GetEnvironmentVariable("FNF_BAKEBATCH") != "0";
    private static readonly bool _bakeLog = Environment.GetEnvironmentVariable("FNF_BAKELOG") == "1";
    private static double _readbackMs;
    private const long BatchPixelBudget = 16L * 1024 * 1024; // render targets alive at once per readback batch (64 MB)

    /// <summary>Post-order: inner (nested filtered) bakes before the bakes that draw them.</summary>
    private static void Collect(FilterBake fb, List<FilterBake> list, HashSet<FilterBake> seen)
    {
        if (!seen.Add(fb)) return;
        foreach (var p in fb.Parts)
            if (p.Frame.Bake is { } inner && inner.Tex == null && !inner.Failed) Collect(inner, list, seen);
        list.Add(fb);
    }

    private static void BakeBatched(GraphicsDevice gd, Texture2D atlas, List<FilterBake> pending)
    {
        // level = nesting depth among the pending bakes (an outer bake draws its inner bakes' finished textures)
        var level = new Dictionary<FilterBake, int>();
        foreach (var fb in pending) // post-order: inner levels are known
        {
            int lv = 0;
            foreach (var p in fb.Parts)
                if (p.Frame.Bake is { } inner && level.TryGetValue(inner, out int il)) lv = Math.Max(lv, il + 1);
            level[fb] = lv;
        }
        int maxLv = 0; foreach (var v in level.Values) maxLv = Math.Max(maxLv, v);
        for (int lv = 0; lv <= maxLv; lv++)
        {
            var batch = new List<(FilterBake Fb, RenderTarget2D Rt)>(); long pixels = 0;
            foreach (var fb in pending)
            {
                if (level[fb] != lv) continue;
                if (pixels > 0 && pixels + (long)fb.W * fb.H > BatchPixelBudget) { FinishBatch(gd, batch); batch.Clear(); pixels = 0; }
                var prev = gd.GetRenderTargets();
                RenderTarget2D rt = null;
                try { rt = RenderParts(gd, atlas, fb); }
                catch (Exception ex) { rt?.Dispose(); rt = null; fb.Failed = true; Console.WriteLine($"[FILTERBAKE] failed: {ex.Message}"); }
                gd.SetRenderTargets(prev);
                if (rt != null) { batch.Add((fb, rt)); pixels += (long)fb.W * fb.H; }
            }
            FinishBatch(gd, batch);
        }
    }

    private static void FinishBatch(GraphicsDevice gd, List<(FilterBake Fb, RenderTarget2D Rt)> batch)
    {
        foreach (var (fb, rt) in batch)
        {
            try { FinishBake(gd, fb, rt); }
            catch (Exception ex) { fb.Failed = true; Console.WriteLine($"[FILTERBAKE] failed: {ex.Message}"); }
            finally { rt.Dispose(); }
        }
    }

    private static readonly BlendState _straightOver = new BlendState
    {
        ColorSourceBlend = Blend.SourceAlpha, ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend = Blend.One, AlphaDestinationBlend = Blend.InverseSourceAlpha,
    };
    private static readonly BlendState _straightAdd = new BlendState
    {
        ColorSourceBlend = Blend.SourceAlpha, ColorDestinationBlend = Blend.One,
        AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One,
    };
    private static readonly BlendState _pmAdd = new BlendState
    {
        ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.One,
        AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One,
    };

    private static void Bake(GraphicsDevice gd, Texture2D atlas, FilterBake fb)
    {
        try
        {
            foreach (var p in fb.Parts)
                if (p.Frame.Bake is { } inner && inner.Tex == null && !inner.Failed) Bake(gd, atlas, inner);
            var prevTargets = gd.GetRenderTargets();
            using (var rt = RenderParts(gd, atlas, fb))
            {
                gd.SetRenderTargets(prevTargets);
                FinishBake(gd, fb, rt);
            }
        }
        catch (Exception ex)
        {
            fb.Failed = true;
            Console.WriteLine($"[FILTERBAKE] failed: {ex.Message}");
        }
    }

    /// <summary>Draws the bake's parts into a new render target (left bound; the caller restores its targets).</summary>
    private static RenderTarget2D RenderParts(GraphicsDevice gd, Texture2D atlas, FilterBake fb)
    {
        var rt = new RenderTarget2D(gd, fb.W, fb.H);
        gd.SetRenderTarget(rt);
        gd.Clear(Color.Transparent);
        using (var sb = new SpriteBatch(gd))
        {
            float isx = 1f / fb.SX, isy = 1f / fb.SY;
            foreach (var (f, a, b, c, d, tx, ty) in fb.Parts)
            {
                if (f.ElemAlpha <= 0f) continue;
                // local -> bitmap: (p - content min) / scale + padding; drawn without smoothing (antialiasing false)
                float ma = a * isx, mb = b * isy, mc = c * isx, md = d * isy;
                float mtx = (tx - fb.CX) * isx + fb.OX, mty = (ty - fb.CY) * isy + fb.OY;
                Matrix m = f.Rotated
                    ? new Matrix(-mc, -md, 0, 0, ma, mb, 0, 0, 0, 0, 1, 0, mc * f.SourceRect.Width + mtx, md * f.SourceRect.Width + mty, 0, 1)
                    : new Matrix(ma, mb, 0, 0, mc, md, 0, 0, 0, 0, 1, 0, mtx, mty, 0, 1);
                float al = Math.Min(1f, f.ElemAlpha);
                if (f.Bake != null)
                {
                    if (f.Bake.Tex == null) continue;
                    sb.Begin(SpriteSortMode.Deferred, f.ElemBlend == 0 ? _pmAdd : BlendState.AlphaBlend, SamplerState.PointClamp, null, RasterizerState.CullNone, null, m);
                    sb.Draw(f.Bake.Tex, Vector2.Zero, f.SourceRect, new Color(al, al, al, al));
                }
                else
                {
                    sb.Begin(SpriteSortMode.Deferred, f.ElemBlend == 0 ? _straightAdd : _straightOver, SamplerState.PointClamp, null, RasterizerState.CullNone, null, m);
                    sb.Draw(f.Texture ?? atlas, Vector2.Zero, f.SourceRect, new Color(1f, 1f, 1f, al));
                }
                sb.End();
            }
        }
        return rt;
    }

    /// <summary>Reads the rendered parts back, applies the filters on the CPU and uploads the baked texture.</summary>
    private static void FinishBake(GraphicsDevice gd, FilterBake fb, RenderTarget2D rt)
    {
        byte[] px = new byte[fb.W * fb.H * 4];
        var rsw = System.Diagnostics.Stopwatch.StartNew();
        rt.GetData(px);
        _readbackMs += rsw.Elapsed.TotalMilliseconds;
        foreach (var fl in fb.Filters)
        {
            if (fl.Blur)
            {
                // openfl BlurFilter: passes fixed at construction from the ORIGINAL blur (round(b * q / 4) + 1),
                // radius = reduced blur * 0.5^(pass >> 1)
                if (fl.BX > 0)
                {
                    int n = (int)Math.Floor(fl.BX * (fl.Q / 4.0) + 0.5) + 1;
                    float r = ReducedBlur(fl.BX, fb.SX);
                    for (int k = 0; k < n; k++) BlurPass(px, fb.W, fb.H, r * MathF.Pow(0.5f, k >> 1), true);
                }
                if (fl.BY > 0)
                {
                    int n = (int)Math.Floor(fl.BY * (fl.Q / 4.0) + 0.5) + 1;
                    float r = ReducedBlur(fl.BY, fb.SY);
                    for (int k = 0; k < n; k++) BlurPass(px, fb.W, fb.H, r * MathF.Pow(0.5f, k >> 1), false);
                }
            }
            else ColorMatrix(px, fl.M);
        }
        var tex = new Texture2D(gd, fb.W, fb.H, false, SurfaceFormat.Color);
        tex.SetData(px);
        fb.Tex = tex;
#if !XBOX_UWP
        if (_dumpDir != null)
        {
            Console.WriteLine($"[FILTERBAKE] #{fb.Id} {fb.W}x{fb.H} content=({fb.CX:0.##},{fb.CY:0.##}) scale=({fb.SX:0.###},{fb.SY:0.###}) pad=({fb.OX},{fb.OY}) parts={fb.Parts.Count} filters={fb.Filters.Count}");
            using var fs = System.IO.File.Create(System.IO.Path.Combine(_dumpDir, $"bake_{fb.Id}.png"));
            tex.SaveAsPng(fs, fb.W, fb.H);
        }
#endif
    }

    private static readonly float[] _tapOff = { -1f, -0.75f, -0.5f, 0f, 0.5f, 0.75f, 1f };
    private static readonly float[] _tapW = { 0.00443f, 0.05399f, 0.24197f, 0.39894f, 0.24197f, 0.05399f, 0.00443f };

    /// <summary>One openfl BlurShader pass (7 bilinear taps at +-r, +-0.75r, +-0.5r, 0; clamp to edge), 8-bit result.</summary>
    private static void BlurPass(byte[] px, int w, int h, float r, bool horizontal)
    {
        int len = horizontal ? w : h, lines = horizontal ? h : w;
        int step = horizontal ? 4 : w * 4, lineStep = horizontal ? w * 4 : 4;
        var src = new float[len * 4];
        var i0 = new int[7]; var fr = new float[7];
        for (int line = 0; line < lines; line++)
        {
            int baseIdx = line * lineStep;
            bool any = false;
            for (int i = 0; i < len; i++)
            {
                int o = baseIdx + i * step;
                src[i * 4] = px[o]; src[i * 4 + 1] = px[o + 1]; src[i * 4 + 2] = px[o + 2]; src[i * 4 + 3] = px[o + 3];
                if (px[o + 3] != 0 || px[o] != 0) any = true;
            }
            if (!any) continue;
            for (int i = 0; i < len; i++)
            {
                float s0 = 0, s1 = 0, s2 = 0, s3 = 0;
                for (int t = 0; t < 7; t++)
                {
                    float x = i + _tapOff[t] * r;
                    int xi = (int)MathF.Floor(x); float f = x - xi;
                    int xa = Math.Clamp(xi, 0, len - 1) * 4, xb = Math.Clamp(xi + 1, 0, len - 1) * 4;
                    float wt = _tapW[t], wa = wt * (1f - f), wb = wt * f;
                    s0 += src[xa] * wa + src[xb] * wb; s1 += src[xa + 1] * wa + src[xb + 1] * wb;
                    s2 += src[xa + 2] * wa + src[xb + 2] * wb; s3 += src[xa + 3] * wa + src[xb + 3] * wb;
                }
                int o = baseIdx + i * step;
                px[o] = (byte)Math.Clamp((int)(s0 + 0.5f), 0, 255); px[o + 1] = (byte)Math.Clamp((int)(s1 + 0.5f), 0, 255);
                px[o + 2] = (byte)Math.Clamp((int)(s2 + 0.5f), 0, 255); px[o + 3] = (byte)Math.Clamp((int)(s3 + 0.5f), 0, 255);
            }
        }
    }

    /// <summary>openfl ColorMatrixFilter shader on premultiplied pixels (unmultiply, matrix, remultiply).</summary>
    private static void ColorMatrix(byte[] px, float[] m)
    {
        for (int o = 0; o < px.Length; o += 4)
        {
            int a8 = px[o + 3];
            if (a8 == 0) { px[o] = px[o + 1] = px[o + 2] = 0; continue; }
            float a = a8 / 255f, r = px[o] / 255f / a, g = px[o + 1] / 255f / a, b = px[o + 2] / 255f / a;
            float nr = m[0] * r + m[1] * g + m[2] * b + m[3] * a + m[4] / 255f;
            float ng = m[5] * r + m[6] * g + m[7] * b + m[8] * a + m[9] / 255f;
            float nb = m[10] * r + m[11] * g + m[12] * b + m[13] * a + m[14] / 255f;
            float na = m[15] * r + m[16] * g + m[17] * b + m[18] * a + m[19] / 255f;
            static byte B(float v) => (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);
            px[o] = B(nr * na); px[o + 1] = B(ng * na); px[o + 2] = B(nb * na); px[o + 3] = B(na);
        }
    }
}
