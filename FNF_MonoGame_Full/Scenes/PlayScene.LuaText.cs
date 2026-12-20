using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FontStashSharp;
using Microsoft.Xna.Framework.Graphics;
using MoonSharp.Interpreter;
using FNF_MonoGame.Engine.PsychEngine;

namespace FNF_MonoGame.Scenes;

public partial class PlayScene
{
    private readonly Dictionary<string, LuaText> _luaTexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _luaTextDrawOrder = new();

    public void MakeLuaText(string tag, string text, float width, float x, float y)
    {
        if (string.IsNullOrEmpty(tag)) return;
        LuaText.FaceResolver = LoadLuaFace;
        var luaText = new LuaText(tag, text, width, x, y);
        _luaTexts[tag] = luaText;
        // TextFunctions makeLuaText only creates the FlxText (camHUD); it is drawn once addLuaText adds it to the state
        // (Majin's "ILLEGAL INSTRUCTION" text showed from the start; it is added at step 2083).
        _luaTextDrawOrder.Remove(tag);
        MusicBeatState.Variables[tag] = luaText;
    }

    /// <summary>Stand-in member of _staticProps for a Lua/HScript text, so a text on camGame is drawn in the world pass
    /// (scrollFactor, camera zoom/shake, PlayState.members order) instead of in screen space with the HUD.</summary>
    public sealed class LuaTextProp : StaticStageProp { public LuaText Text; }
    private readonly Dictionary<LuaText, LuaTextProp> _luaTextProps = new();
    private int _luaTextPropSeq;

    private void EnsureLuaTextProp(LuaText t)
    {
        if (t == null || _luaTextProps.ContainsKey(t)) return;
        var p = new LuaTextProp
        {
            Text = t, Name = "__luatext:" + t.Tag, Visible = true, Alpha = 1f, ScaleX = 1f, ScaleY = 1f, ScrollX = 1f, ScrollY = 1f,
            Camera = "game", ZIndex = 100000 + (++_luaTextPropSeq), // non-Psych-order songs: added last = in front
        };
        _luaTextProps[t] = p;
        _staticProps.Add(p);
        SortStaticProps();
    }

    private void RemoveLuaTextProp(LuaText t)
    {
        if (t != null && _luaTextProps.TryGetValue(t, out var p)) { _staticProps.Remove(p); _luaTextProps.Remove(t); }
    }

    /// <summary>True when the text belongs to camGame (FlxText added with the default camera, or setObjectCamera 'game').</summary>
    internal static bool LuaTextOnGame(LuaText t) => t != null && !IsHudCamera(t.Camera);

    /// <summary>camGame pass: FlxSprite.getScreenPosition = (x - scroll * scrollFactor) - offset; zoom by the batch matrix.</summary>
    private bool DrawLuaTextProp(SpriteBatch sb, StaticStageProp prop)
    {
        if (prop is not LuaTextProp tp) return false;
        var t = tp.Text;
        if (LuaTextOnGame(t) && _luaTexts.TryGetValue(t.Tag ?? "", out var cur) && ReferenceEquals(cur, t))
        {
            var tl = WorldToScreen(t.X - t.OffsetX, t.Y - t.OffsetY, t.ScrollFactorX, t.ScrollFactorY);
            t.DrawAt(sb, tl.X, tl.Y);
        }
        return true;
    }

    public void AddLuaText(string tag, bool front = false)
    {
        if (!string.IsNullOrEmpty(tag) && _luaTexts.TryGetValue(tag, out var lt0)) EnsureLuaTextProp(lt0);
        if (PsychOrderActive && !string.IsNullOrEmpty(tag) && _luaTexts.TryGetValue(tag, out var pt)) PsychOrderAdd(pt, true); // TextFunctions addLuaText: getTargetInstance().add(text)
        if (string.IsNullOrEmpty(tag) || !_luaTexts.ContainsKey(tag)) return;
        if (!_luaTextDrawOrder.Contains(tag))
            _luaTextDrawOrder.Add(tag);
        if (front)
        {
            _luaTextDrawOrder.Remove(tag);
            _luaTextDrawOrder.Insert(0, tag);
        }
    }

    public void RemoveLuaText(string tag)
    {
        if (_luaTexts.TryGetValue(tag, out var old)) { PsychOrderRemove(old); RemoveLuaTextProp(old); }
        _luaTexts.Remove(tag);
        _luaTextDrawOrder.Remove(tag);
        MusicBeatState.Variables.Remove(tag);
    }

    public LuaText GetLuaText(string tag)
    {
        _luaTexts.TryGetValue(tag, out var t);
        return t;
    }

    public void SetTextString(string tag, string text)
    {
        if (_luaTexts.TryGetValue(tag, out var t)) { t.Text = text ?? ""; return; }
        // TextFunctions setTextString: LuaUtils.getObjectDirectly(tag) -> any FlxText (scoreTxt, botplayTxt, timeTxt)
        if (FNF_MonoGame.Engine.PsychEngine.LuaUtils.GetVarInArray(FNF_MonoGame.Engine.PsychEngine.MusicBeatState.GetTargetInstance(), tag, false) is PsychHudObject h) h.text = text ?? "";
    }

    public bool LuaTextItalic(string tag, bool italic)
    {
        if (_luaTexts.TryGetValue(tag, out var t)) { t.Italic = italic; return true; }
        return FNF_MonoGame.Engine.PsychEngine.LuaUtils.GetVarInArray(FNF_MonoGame.Engine.PsychEngine.MusicBeatState.GetTargetInstance(), tag, false) is PsychHudObject;
    }

    public void SetTextSize(string tag, int size)
    {
        if (_luaTexts.TryGetValue(tag, out var t))
            t.Size = Math.Max(1, size);
    }

    public void SetTextFont(string tag, string font)
    {
        if (_luaTexts.TryGetValue(tag, out var t))
            t.FontName = string.IsNullOrEmpty(font) ? "vcr" : font;
    }

    public void SetTextColor(string tag, string color)
    {
        if (_luaTexts.TryGetValue(tag, out var t))
            t.TextColor = CoolUtil.ColorFromString(color); // CoolUtil.colorFromString
    }

    /// <summary>TextFunctions setTextBorder(tag, size, color, style = 'outline'): style only when size > 0 (else NONE),
    /// borderSize only when size > 0, borderColor = CoolUtil.colorFromString(color).</summary>
    public void SetTextBorder(string tag, double size, DynValue color, DynValue style = null)
    {
        if (_luaTexts.TryGetValue(tag, out var t))
        {
            string st = style != null && !style.IsNil() ? style.CastToString() : "outline";
            t.BorderStyle = size > 0 ? LuaText.BorderStyleName(st) : "none";
            if (size > 0) t.BorderSize = (float)size;
            string c = color != null && !color.IsNil() ? color.CastToString() : null;
            t.BorderColor = CoolUtil.ColorFromString(c);
        }
    }

    public void SetTextAlignment(string tag, string alignment)
    {
        if (_luaTexts.TryGetValue(tag, out var t))
            t.Alignment = (alignment ?? "left").Trim().ToLowerInvariant() switch { "right" => "right", "center" => "center", "justify" => "justify", _ => "left" };
    }

    public void SetTextWidth(string tag, float width)
    {
        if (_luaTexts.TryGetValue(tag, out var t))
            t.FieldWidth = width;
    }

    public float GetTextWidth(string tag)
    {
        if (_luaTexts.TryGetValue(tag, out var t))
            return t.Width;
        return 0f;
    }

    public float GetTextHeight(string tag)
    {
        if (_luaTexts.TryGetValue(tag, out var t))
            return t.Height;
        return 0f;
    }

    public void SetTextCamera(string tag, string camera)
    {
        if (_luaTexts.TryGetValue(tag, out var t))
            t.Camera = camera?.ToLowerInvariant() ?? "hud";
    }

    public void SetTextOrder(string tag, int order)
    {
        if (string.IsNullOrEmpty(tag) || !_luaTexts.ContainsKey(tag)) return;
        if (!_luaTextDrawOrder.Contains(tag))
            _luaTextDrawOrder.Add(tag);
        _luaTextDrawOrder.Remove(tag);
        int idx = Math.Clamp(order, 0, _luaTextDrawOrder.Count);
        _luaTextDrawOrder.Insert(idx, tag);
    }

    public int GetTextOrder(string tag)
    {
        return _luaTextDrawOrder.IndexOf(tag);
    }

    private readonly Dictionary<string, LuaText.Face> _luaFaces = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Paths.font(key): mods/&lt;mod&gt;/fonts/key, then assets/fonts/key. Psych 1.0.4's pixel-latin.ttf has the same
    /// glyphs/metrics as pixel.otf (fallback when Content lacks it); unknown fonts fall back to VCR.</summary>
    private LuaText.Face LoadLuaFace(string fontName)
    {
        if (string.IsNullOrEmpty(fontName)) fontName = "vcr";
        if (_luaFaces.TryGetValue(fontName, out var cached)) return cached;
        string Find(string n)
        {
            foreach (var c in new[] { "fonts/" + n, n, "fonts/" + n + ".ttf", "fonts/" + n + ".otf" })
            {
                string r = Assets.ResolvePath(c);
                if (r != null && global::FNF_MonoGame.Engine.FsCI.FileExists(r)) return r;
            }
            return null;
        }
        string key = fontName.Replace('\\', '/');
        int slash = key.LastIndexOf('/'); if (slash >= 0) key = key.Substring(slash + 1);
        string path = Find(key)
            ?? (key.StartsWith("pixel", StringComparison.OrdinalIgnoreCase) ? Find("pixel.otf") : null)
            ?? (key.StartsWith("nokia", StringComparison.OrdinalIgnoreCase) ? Find("nokiafc22.ttf") : null)
            ?? Find("vcr.ttf");
        LuaText.Face face = null;
        if (path != null)
        {
            try
            {
                var bytes = global::FNF_MonoGame.Engine.FsCI.ReadAllBytes(path);
                face = new LuaText.Face { Sys = new FontSystem() };
                LuaText.Face.ReadMetrics(bytes, out face.Upm, out face.Asc, out face.Desc);
                face.Sys.AddFont(bytes);
                face.Nokia = Path.GetFileName(path).StartsWith("nokiafc22", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) { Console.WriteLine($"[PSYCH] font {fontName}: {e.Message}"); face = null; }
        }
        _luaFaces[fontName] = face;
        return face;
    }

    /// <summary>FlxText.regenGraphic for every Lua/HScript text before the frame's batches (render-target switches are
    /// only safe here: the scene target is PreserveContents, camera layers are not).</summary>
    private void PrepareLuaTextBitmaps(SpriteBatch sb)
    {
        if (_luaTexts.Count == 0) return;
        LuaText.FaceResolver = LoadLuaFace;
        foreach (var t in _luaTexts.Values)
            if (t.Visible && t.Alpha > 0f && !string.IsNullOrEmpty(t.Text)) t.EnsureBitmap(sb.GraphicsDevice, sb);
    }

    public void DrawLuaTexts(SpriteBatch spriteBatch)
    {
        if (PsychOrderActive && _psychMembers != null) return; // drawn in PlayState.members order (PsychDrawHudMembers)
        foreach (var tag in _luaTextDrawOrder)
        {
            if (_luaTexts.TryGetValue(tag, out var t) && !LuaTextOnGame(t) && !IsOtherCamera(t.Camera))   // camOther: PsychDrawOtherCamera
                t.Draw(spriteBatch);
        }
    }

    public void ClearLuaTexts()
    {
        foreach (var t in _luaTexts.Values) { t.Bitmap?.Dispose(); RemoveLuaTextProp(t); }
        _luaTextProps.Clear();
        foreach (var tag in _luaTexts.Keys.ToArray())
            MusicBeatState.Variables.Remove(tag);
        _luaTexts.Clear();
        _luaTextDrawOrder.Clear();
        _luaFaces.Clear();
    }

    // Draw Lua-created stage props assigned to the HUD camera (setObjectCamera('hud')).
    public void DrawHudStageProps(SpriteBatch spriteBatch)
    {
        if (PsychOrderActive && _psychMembers != null) { PsychDrawHudMembers(spriteBatch, false); return; }
        foreach (var prop in _staticProps)
        {
            if (IsHudCamera(prop.Camera) && prop.CameraObj == null && !IsOtherCamera(prop.Camera))   // camOther: PsychDrawOtherCamera
                DrawStaticProp(spriteBatch, prop);
        }
    }

    private static bool IsHudCamera(string camera) =>
        string.Equals(camera, "hud", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(camera, "camhud", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(camera, "other", StringComparison.OrdinalIgnoreCase) || string.Equals(camera, "camother", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(camera, "hxcam", StringComparison.Ordinal);
}
