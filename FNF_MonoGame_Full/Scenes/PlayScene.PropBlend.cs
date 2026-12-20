using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System.Reflection;

namespace FNF_MonoGame.Scenes;

/// <summary>Animated (Sparrow/atlas) stage props honour the stage JSON "blend" like static props
/// (Stage.hx: propSprite.blend = BlendMode.fromString(dataProp.blend)). Base stages have no blended animated
/// props; mod stages do (QT qtStageKiller lightOverlay / tvLights = ADD).</summary>
public partial class PlayScene
{
    private BlendState AnimPropBlendBegin(SpriteBatch sb, string blend)
    {
        if (string.IsNullOrWhiteSpace(blend)) return null;
        var bs = GetStageBlendState(blend);
        if (bs == null) return null;
        sb.End();
        sb.Begin(samplerState: _worldSampler, blendState: bs, transformMatrix: _worldZoomMatrix, rasterizerState: _worldClipRaster);
        return bs;
    }

    private void AnimPropBlendEnd(SpriteBatch sb, BlendState begun)
    {
        if (begun == null) return;
        sb.End();
        sb.Begin(samplerState: _worldSampler, blendState: _worldBlendState, transformMatrix: _worldZoomMatrix, rasterizerState: _worldClipRaster);
    }

    // ---- Per-sprite sampler (FlxSprite.antialiasing) ----
    // Psych Lua/HScript sprites (ModchartSprite) carry their own antialiasing flag (makeLuaSprite: ClientPrefs
    // antialiasing; setProperty('spr.antialiasing', false); HScript new FlxSprite(): flixel default false).
    // flixel draws antialiasing=false with nearest sampling. The batch is only restarted when the sprite's
    // sampler differs from the batch's current one, so songs without such sprites keep the same draw calls.
    private static FieldInfo _sbSort, _sbBlend, _sbSampler, _sbDepth, _sbRaster, _sbEffect, _sbSpriteFx, _sbBegun;
    private static PropertyInfo _sbMatrix;
    private static int _sbReflect; // 0 = not tried, 1 = ok, -1 = unavailable

    private static bool SbReflect()
    {
        if (_sbReflect != 0) return _sbReflect > 0;
        try
        {
            const BindingFlags F = BindingFlags.NonPublic | BindingFlags.Instance;
            var t = typeof(SpriteBatch);
            _sbSort = t.GetField("_sortMode", F); _sbBlend = t.GetField("_blendState", F); _sbSampler = t.GetField("_samplerState", F);
            _sbDepth = t.GetField("_depthStencilState", F); _sbRaster = t.GetField("_rasterizerState", F); _sbEffect = t.GetField("_effect", F);
            _sbSpriteFx = t.GetField("_spriteEffect", F); _sbBegun = t.GetField("_beginCalled", F);
            _sbMatrix = _sbSpriteFx?.FieldType.GetProperty("TransformMatrix", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _sbReflect = (_sbSort != null && _sbBlend != null && _sbSampler != null && _sbDepth != null && _sbRaster != null
                          && _sbEffect != null && _sbSpriteFx != null && _sbBegun != null && _sbMatrix != null) ? 1 : -1;
        }
        catch { _sbReflect = -1; }
        if (_sbReflect < 0) System.Console.WriteLine("[PSYCH] per-sprite antialiasing unavailable (SpriteBatch reflection failed)");
        return _sbReflect > 0;
    }

    /// <summary>Saved batch state of an <see cref="SbSwap"/> (Sampler/Blend null = unchanged).</summary>
    internal readonly struct SbSaved { public readonly SamplerState Sampler; public readonly BlendState Blend; public SbSaved(SamplerState s, BlendState b) { Sampler = s; Blend = b; } public bool Any => Sampler != null || Blend != null; }

    /// <summary>Restart the running batch with the same state (sort mode, depth, rasterizer, effect, matrix) but another
    /// sampler and/or blend state. Nothing happens (no extra draw call) when both already match.</summary>
    internal static SbSaved SbSwap(SpriteBatch sb, BlendState wantBlend, SamplerState wantSampler)
    {
        if ((wantSampler == null && wantBlend == null) || !SbReflect()) return default;
        try
        {
            if (!(bool)_sbBegun.GetValue(sb)) return default;
            var cur = (SamplerState)_sbSampler.GetValue(sb);
            var blend = (BlendState)_sbBlend.GetValue(sb);
            bool sw = wantSampler != null && !ReferenceEquals(cur, wantSampler), bw = wantBlend != null && !ReferenceEquals(blend, wantBlend);
            if (!sw && !bw) return default;
            var sort = (SpriteSortMode)_sbSort.GetValue(sb);
            var depth = (DepthStencilState)_sbDepth.GetValue(sb);
            var raster = (RasterizerState)_sbRaster.GetValue(sb);
            var fx = (Effect)_sbEffect.GetValue(sb);
            var m = (Matrix?)_sbMatrix.GetValue(_sbSpriteFx.GetValue(sb));
            sb.End();
            sb.Begin(sort, bw ? wantBlend : blend, sw ? wantSampler : cur, depth, raster, fx, m);
            FNF_MonoGame.Engine.FrameLog.BatchRestarts++;
            return new SbSaved(sw ? cur : null, bw ? blend : null);
        }
        catch { return default; }
    }

    internal static void SbRestore(SpriteBatch sb, SbSaved saved) { if (saved.Any) SbSwap(sb, saved.Blend, saved.Sampler); }

    /// <summary>Current batch transform (null = not begun / unknown).</summary>
    internal static Matrix? SbMatrix(SpriteBatch sb)
    {
        if (!SbReflect()) return null;
        try { return (bool)_sbBegun.GetValue(sb) ? (Matrix?)_sbMatrix.GetValue(_sbSpriteFx.GetValue(sb)) ?? Matrix.Identity : null; } catch { return null; }
    }

    /// <summary>Sampler a Psych sprite needs (null = not a Psych sprite: keep the batch sampler).</summary>
    internal static SamplerState PropSampler(StaticStageProp prop) =>
        prop is FNF_MonoGame.Engine.PsychEngine.ModchartSprite || (prop.PsychOffsetX.HasValue && !prop.PsychAntialiasing)
            ? (prop.PsychAntialiasing ? SamplerState.LinearClamp : SamplerState.PointClamp) : null;
}
