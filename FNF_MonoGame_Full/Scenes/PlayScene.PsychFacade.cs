using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using FNF_MonoGame.Gameplay;
using FNF_MonoGame.Engine.PsychEngine;

namespace FNF_MonoGame.Scenes;

/// <summary>Psych FlxPoint stand-in bound to engine fields (camFollow.x / camFollow.y).</summary>
public sealed class PsychPointRef
{
    private readonly Func<float> _gx, _gy; private readonly Action<float> _sx, _sy;
    public PsychPointRef(Func<float> gx, Action<float> sx, Func<float> gy, Action<float> sy) { _gx = gx; _sx = sx; _gy = gy; _sy = sy; }
    public float x { get => _gx(); set => _sx(value); }
    public float y { get => _gy(); set => _sy(value); }
    public void set(float x, float y) { _sx(x); _sy(y); }
    public void setPosition(float x, float y) { _sx(x); _sy(y); }
}

/// <summary>
/// Psych HUD object stand-in (healthBar, iconP1/P2, scoreTxt, timeBar, timeTxt). The port draws the
/// V-Slice HUD itself; these carry Psych 1.0.4 default layout values so Lua reads (healthBar.x/y/alpha)
/// return real numbers, and alpha/visible written by scripts are honoured by the HUD draw.
/// </summary>
public sealed class PsychAnimFacade
{
    private readonly Func<string> _name; private readonly Func<int> _frame; private readonly Func<bool> _fin; private readonly Action<string, bool> _play;
    public PsychAnimFacade(Func<string> name, Func<int> frame, Func<bool> fin, Action<string, bool> play) { _name = name; _frame = frame; _fin = fin; _play = play; }
    public PsychAnimFacade curAnim => _name() == null ? null : this;
    public string name => _name();
    public int curFrame { get => _frame(); set => SetFrame?.Invoke(value); }
    public bool finished => _fin();
    // FlxAnimation members used by HScript (abot-speaker.lua: curAnim.numFrames, curAnim.curFrame = n, curAnim.finish())
    public Func<int> NumFrames; public Action<int> SetFrame; public Action FinishFn; public Action<bool> PauseFn;
    public int numFrames => NumFrames?.Invoke() ?? 1;
    public void finish() => FinishFn?.Invoke();
    public void pause() => PauseFn?.Invoke(true);
    public void resume() => PauseFn?.Invoke(false);
    public void stop() => PauseFn?.Invoke(true);
    public void play(string anim, bool force = false, bool reversed = false, int frame = 0) => _play?.Invoke(anim, force);
    public bool exists(string anim) => true;
    /// <summary>FlxAnimationController.frameName / frameIndex (current frame's atlas name / index in the frame collection).</summary>
    public Func<string> FrameNameFn; public Func<int> FrameIndexFn;
    public string frameName => FrameNameFn?.Invoke();
    public int frameIndex => FrameIndexFn?.Invoke() ?? curFrame;
    // FlxAnimationController.add / addByPrefix / addByIndices for HScript-made sprites (new FlxSprite().loadGraphic(img, true, w, h))
    public Action<string, int[], float, bool> AddFn; public Action<string, string, float, bool> AddPrefixFn; public Action<string, string, int[], float, bool> AddIndicesFn;
    public void add(string name, object frames) => add(name, frames, 30, true, false, false);
    public void add(string name, object frames, double frameRate) => add(name, frames, frameRate, true, false, false);
    public void add(string name, object frames, double frameRate, bool looped) => add(name, frames, frameRate, looped, false, false);
    public void add(string name, object frames, double frameRate, bool looped, bool flipX) => add(name, frames, frameRate, looped, flipX, false);
    public void add(string name, object frames, double frameRate, bool looped, bool flipX, bool flipY) => AddFn?.Invoke(name, PlayScene.HxIntArr(frames), (float)frameRate, looped);
    public void addByPrefix(string name, string prefix) => addByPrefix(name, prefix, 30, true, false, false);
    public void addByPrefix(string name, string prefix, double frameRate) => addByPrefix(name, prefix, frameRate, true, false, false);
    public void addByPrefix(string name, string prefix, double frameRate, bool looped) => addByPrefix(name, prefix, frameRate, looped, false, false);
    public void addByPrefix(string name, string prefix, double frameRate, bool looped, bool flipX, bool flipY) => AddPrefixFn?.Invoke(name, prefix, (float)frameRate, looped);
    public void addByIndices(string name, string prefix, object indices, string postfix) => addByIndices(name, prefix, indices, postfix, 30, true, false, false);
    public void addByIndices(string name, string prefix, object indices, string postfix, double frameRate) => addByIndices(name, prefix, indices, postfix, frameRate, true, false, false);
    public void addByIndices(string name, string prefix, object indices, string postfix, double frameRate, bool looped) => addByIndices(name, prefix, indices, postfix, frameRate, looped, false, false);
    public void addByIndices(string name, string prefix, object indices, string postfix, double frameRate, bool looped, bool flipX, bool flipY) => AddIndicesFn?.Invoke(name, prefix, PlayScene.HxIntArr(indices), (float)frameRate, looped);
}

/// <summary>Psych 1.0.4 ModchartAnimateSprite (makeFlxAnimateSprite + loadAnimateAtlas; flxanimate lib): an Adobe Animate
/// atlas Lua sprite. flxanimate draws the timeline in symbol space at (x, y) - offset + AN.STI translation (no timeline-bounds
/// translation), so the drawn bounds' top-left = (x, y) + STI + timelineBounds.min. 'anim' = FlxAnim (curFrame, length,
/// framerate, play/pause/resume); anim '' = the main timeline. Drawn by PlayScene.DrawPsychAnimateProp.</summary>
public class PsychAnimateProp : PlayScene.StaticStageProp
{
    public FNF_MonoGame.Engine.AnimatedSprite Spr;
    public string MainKey;
    /// <summary>The current anim was added by addBySymbol: flxanimate plays it through a new FlxElement (own X/Y matrix),
    /// not through anim.stageInstance, so the AN.STI stage placement does not apply.</summary>
    public bool CurViaSymbol;
    /// <summary>Load(deferComposites) left the composites unrendered: PlayScene.PreparePsychAnimateSheets renders them
    /// at the start of Draw (render-target work is only safe there).</summary>
    public bool NeedsRender;

    internal static readonly bool PapLog = Environment.GetEnvironmentVariable("FNF_PAPLOG") == "1";
    internal void PLog(string what) { if (PapLog) Console.WriteLine($"[PAP] {Name} {what} anim={Spr?.CurrentAnimation} f={Spr?.FrameIndex} n={Spr?.FrameCount} fin={Spr?.Finished} paused={anim.Paused} pos={(PlayScene.Current?.GetSongPosition() ?? 0f) * 1000f:F0}"); }
    public void RenderDeferred(GraphicsDevice gd)
    {
        PLog("render-before");
        NeedsRender = false;
        if (Sheet == null || Spr == null) return;
        Sheet.FinalizeComposites(gd);
        Sheet.RenderRawComposites(gd);
        string cur = Spr.CurrentAnimation; int fi = Spr.FrameIndex; bool loop = Spr.Looping, fin = Spr.Finished;
        if (cur != null) Spr.PlayAnimationFromFrame(cur, fi, loop: loop, loopFrame: 0);
        if (anim.FrameRateSet > 0) Spr.FrameRate = anim.FrameRateSet;
        PLog("render-after");
    }
    public readonly Dictionary<string, (string key, bool loop, float fps, int[] idx)> Symbols = new(StringComparer.Ordinal);
    /// <summary>flxanimate anim.play('') on a labelled main timeline plays the WHOLE timeline (all labels back to back,
    /// curFrame/length in main-timeline frames, stage instance loop type). The port's sheet splits it per label, so the
    /// labels are chained here (WeekEnd 1 spraycanAtlas: 'Can Start' 0-18, 'Hit Pico' 19-25, 'Can Shot' 26-42).</summary>
    public List<(string key, int start, int count)> Chain;
    public bool ChainActive; public int ChainIdx; public bool ChainLoop;
    public int ChainTotal => Chain == null || Chain.Count == 0 ? 0 : Chain[Chain.Count - 1].start + Chain[Chain.Count - 1].count;
    public int ChainFrame => ChainActive && Spr != null ? Chain[ChainIdx].start + Spr.FrameIndex : (Spr?.FrameIndex ?? 0);
    /// <summary>Show main-timeline frame f (clamped / wrapped like FlxAnim.set_curFrame); keeps the paused state.</summary>
    public void ChainSeek(int f, bool paused)
    {
        int total = ChainTotal; if (total <= 0 || Spr == null) return;
        f = ChainLoop ? (f < 0 ? total - 1 : f % total) : Math.Clamp(f, 0, total - 1);
        int ci = 0; while (ci + 1 < Chain.Count && f >= Chain[ci + 1].start) ci++;
        ChainIdx = ci; ChainActive = true; CurViaSymbol = false;
        if (paused) Spr.FreezeOnFrame(Chain[ci].key, f - Chain[ci].start);
        else Spr.PlayAnimationFromFrame(Chain[ci].key, f - Chain[ci].start, loop: false, loopFrame: 0);
        if (anim.FrameRateSet > 0) Spr.FrameRate = anim.FrameRateSet;
    }
    private void BuildChain()
    {
        Chain = null; ChainActive = false;
        var sh = Sheet; if (sh == null || sh.TimelineLabelStarts.Count < 2 || sh.MainTimelineLength <= 0) return;
        var l = new List<(string key, int start, int count)>();
        foreach (var kv in sh.TimelineLabelStarts) l.Add((kv.Key, kv.Value, 0));
        l.Sort((a, b) => a.start.CompareTo(b.start));
        if (l[0].start != 0) return;
        for (int i = 0; i < l.Count; i++)
        {
            int end = i + 1 < l.Count ? l[i + 1].start : sh.MainTimelineLength;
            int c = end - l[i].start;
            if (c <= 0 || !sh.Animations.TryGetValue(l[i].key, out var fr) || fr.Count != c) return; // gaps/overlaps: keep per-label playback
            l[i] = (l[i].key, l[i].start, c);
        }
        Chain = l;
        ChainLoop = false;
        try
        {
            // AN.STI.SI.LP ('LP' loop / 'PO' play once / 'SF' single frame); FlxElement default = loop
            string mod = FNF_MonoGame.Engine.PsychEngine.PsychMods.ModFolders(_atlasRel + "/Animation.json");
            string path = mod ?? FNF_MonoGame.Engine.AssetManager.Instance?.ResolvePath(_atlasRel + "/Animation.json");
            if (path != null && System.IO.File.Exists(path))
            {
                var m = System.Text.RegularExpressions.Regex.Match(System.IO.File.ReadAllText(path), "\"(?:LP|loop)\"\\s*:\\s*\"([A-Za-z_]+)\"");
                ChainLoop = !m.Success || m.Groups[1].Value == "LP" || m.Groups[1].Value.Equals("loop", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }
        Console.WriteLine($"[LUA] {Name}: main timeline = {l.Count} labels chained, {ChainTotal} frames, loop={ChainLoop}");
    }
    private string _atlasRel;
    private PsychFlxAnim _anim;
    public PsychFlxAnim anim => _anim ??= new PsychFlxAnim(this);

    public void LoadAtlas(Game game, string folder)
    {
        string rel = "images/" + folder;
        string mod = FNF_MonoGame.Engine.PsychEngine.PsychMods.ModFolders(rel + "/Animation.json");
        FNF_MonoGame.Engine.SpriteSheet sheet = null;
        if (mod != null) sheet = FNF_MonoGame.Engine.SpriteSheet.Load(game, mod.Substring(0, mod.Length - "/Animation.json".Length), preRenderComposites: true, deferComposites: true);
        sheet ??= FNF_MonoGame.Engine.SpriteSheet.Load(game, rel, preRenderComposites: true, deferComposites: true);
        if (sheet == null) { Console.WriteLine($"[LUA] loadAnimateAtlas: atlas not found: {folder}"); return; }
        Sheet = sheet; Texture = sheet.Texture;
        Spr = new FNF_MonoGame.Engine.AnimatedSprite { Sheet = sheet, UseTimelineAnchoring = true };
        MainKey = null;
        // flxanimate anim '' = the whole main timeline: label-less atlases name it after AN.SN (a TimelineLabelName);
        // symbol twins with the same name (systemEyes 'abot eyes', 1 frame) must not win.
        int best = -1;
        foreach (var k in sheet.TimelineLabelNames)
            if (sheet.Animations.TryGetValue(k, out var fl) && fl.Count > best) { best = fl.Count; MainKey = k; }
        if (MainKey == null)
            foreach (var k in sheet.Animations.Keys) if (!sheet.SymbolAnimKeys.Contains(k)) { MainKey = k; break; }
        NeedsRender = true;
        MainKey ??= System.Linq.Enumerable.FirstOrDefault(sheet.Animations.Keys);
        _atlasRel = rel; BuildChain();
        if (Chain != null) ChainSeek(0, false); // FlxAnim._loadAtlas: curFrame = firstFrame, main timeline plays
        else if (MainKey != null) Spr.PlayAnimationFromFrame(MainKey, 0, loop: true);   // FlxAnim: the main timeline plays on load
        Console.WriteLine($"[LUA] loadAnimateAtlas {Name}: {folder} main='{MainKey}' frames={Spr.FrameCount}");
    }

    public string KeyFor(string name)
    {
        if (string.IsNullOrEmpty(name)) return MainKey;
        if (Symbols.TryGetValue(name, out var s)) return s.key;
        return Sheet != null && Sheet.Animations.ContainsKey(name) ? name : MainKey;
    }

    public void Play(string name, bool force, bool reverse, int frame)
    {
        if (Spr == null) return;
        if (Chain != null && string.IsNullOrEmpty(name))
        {
            // FlxAnim.play('', Force): Force |= finished; curFrame = Frame only when forced, then resume
            bool fin = !ChainLoop && ChainActive && ChainFrame >= ChainTotal - 1;
            int f = (force || fin || !ChainActive) ? frame : ChainFrame;
            anim.Paused = false;
            PLog($"play('',{force},{frame}) chain f={f}");
            ChainSeek(f, false);
            return;
        }
        ChainActive = false;
        string key = KeyFor(name);
        if (key == null) return;
        bool loop = !string.IsNullOrEmpty(name) && Symbols.TryGetValue(name, out var s) ? s.loop : true;
        if (!force && Spr.CurrentAnimation == key && !Spr.Finished && !anim.Paused) return;
        anim.Paused = false;
        CurViaSymbol = !string.IsNullOrEmpty(name) && Symbols.ContainsKey(name);
        PLog($"play('{name}',{force},{frame})");
        Spr.PlayAnimationFromFrame(key, Math.Max(0, frame), loop: loop, loopFrame: 0);
        if (anim.FrameRateSet > 0) Spr.FrameRate = anim.FrameRateSet;
    }

    public override void UpdateAnimation(float dt)
    {
        if (Spr == null || anim.Paused) return;
        Spr.Update(dt);
        if (ChainActive && Spr.Finished)
        {
            if (ChainIdx + 1 < Chain.Count) ChainSeek(Chain[ChainIdx + 1].start, false);   // next label = next main-timeline frame
            else if (ChainLoop) ChainSeek(0, false);
        }
    }
}

/// <summary>flxanimate FlxAnim subset used by Lua (getProperty/setProperty/callMethod on 'tag.anim.*').</summary>
public sealed class PsychFlxAnim
{
    private readonly PsychAnimateProp _p;
    internal bool Paused; internal float FrameRateSet;
    public PsychFlxAnim(PsychAnimateProp p) { _p = p; }
    public int curFrame
    {
        get => _p.ChainFrame;
        set
        {
            if (_p.Spr == null) return;
            if (_p.ChainActive) { _p.ChainSeek(value, Paused); _p.PLog($"curFrame={value}"); return; }
            string key = _p.Spr.CurrentAnimation ?? _p.MainKey; if (key == null) return;
            int f = Math.Clamp(value, 0, Math.Max(0, length - 1));
            if (Paused) _p.Spr.FreezeOnFrame(key, f);
            else _p.Spr.PlayAnimationFromFrame(key, f, loop: _p.Spr.Looping, loopFrame: 0);
            _p.PLog($"curFrame={value}");
        }
    }
    public int length => _p.ChainActive ? _p.ChainTotal : (_p.Spr?.FrameCount ?? 0);
    public bool finished => _p.ChainActive ? !_p.ChainLoop && _p.ChainFrame >= _p.ChainTotal - 1 : (_p.Spr?.Finished ?? true);
    public bool isPlaying => _p.Spr != null && !Paused && !_p.Spr.Finished;
    public float framerate { get => FrameRateSet > 0 ? FrameRateSet : 24f; set { FrameRateSet = value; if (_p.Spr != null) _p.Spr.FrameRate = value; } }
    public void pause() { if (_p.Spr == null) return; Paused = true; _p.Spr.FreezeOnFrame(_p.Spr.CurrentAnimation ?? _p.MainKey, _p.Spr.FrameIndex); _p.PLog("pause"); }
    public void resume() { if (_p.Spr == null || !Paused) return; Paused = false; if (_p.ChainActive) { _p.ChainSeek(_p.ChainFrame, false); return; } _p.Spr.PlayAnimationFromFrame(_p.Spr.CurrentAnimation ?? _p.MainKey, _p.Spr.FrameIndex, loop: true); }
    public void play() => _p.Play("", false, false, 0);
    public void play(string name) => _p.Play(name, false, false, 0);
    public void play(string name, bool force) => _p.Play(name, force, false, 0);
    public void play(string name, bool force, bool reverse) => _p.Play(name, force, reverse, 0);
    public void play(string name, bool force, bool reverse, int frame) => _p.Play(name, force, reverse, frame);
    public void stop() => pause();
    /// <summary>flxanimate FlxAnim.addBySymbol(Name, SymbolName, FrameRate = 0, Looped = true, X = 0, Y = 0) (HScript FlxAnimate).
    /// X/Y (symbol matrix translation) are not applied.</summary>
    public void addBySymbol(string name, string symbol) => addBySymbol(name, symbol, 0, null, 0, 0);
    public void addBySymbol(string name, string symbol, double frameRate) => addBySymbol(name, symbol, frameRate, null, 0, 0);
    public void addBySymbol(string name, string symbol, double frameRate, object looped) => addBySymbol(name, symbol, frameRate, looped, 0, 0);
    public void addBySymbol(string name, string symbol, double frameRate, object looped, double x) => addBySymbol(name, symbol, frameRate, looped, x, 0);
    public void addBySymbol(string name, string symbol, double frameRate, object looped, double x, double y)
    {
        if (_p.Sheet == null || name == null) return;
        string key = _p.Sheet.Animations.ContainsKey(symbol ?? "") ? symbol : null;
        if (key == null) foreach (var k in _p.Sheet.Animations.Keys) if (k.StartsWith(symbol ?? "\0", StringComparison.Ordinal)) { key = k; break; }
        // the main timeline's symbol (AN.SN, e.g. YOURSELF lyric 'story_of_yourtalebilly') is in flxanimate's symbol dictionary too
        if (key == null && _p.MainKey != null) { Console.WriteLine($"[HSCRIPT] FlxAnimate addBySymbol: '{symbol}' -> main timeline '{_p.MainKey}'"); key = _p.MainKey; }
        if (key == null) { Console.WriteLine($"[HSCRIPT] FlxAnimate addBySymbol: symbol not found: {symbol}"); return; }
        bool loop = looped == null || (looped is bool b ? b : looped is IConvertible c && Convert.ToDouble(c) != 0);
        _p.Symbols[name] = (key, loop, frameRate > 0 ? (float)frameRate : 24f, null);
    }
}

public sealed class PsychRect { public float x, y, width, height; }
public sealed class PsychFrameRef { public PsychRect frame = new PsychRect(); }
/// <summary>Bar.leftBar / Bar.rightBar (Psych objects/Bar.hx): makeGraphic(bg.width-6, bg.height-6) at +3,+3.</summary>
public sealed class PsychBarPart
{
    public float x, y, alpha = 1f; public bool visible = true;
    public PsychRect graphic = new PsychRect();
    public PsychFrameRef _frame = new PsychFrameRef();
    public float width => graphic.width; public float height => graphic.height;
}

/// <summary>Live view of a Lua sprite's graphic (FlxGraphic.width/height = texture size).</summary>
public sealed class PsychPropGraphicView
{
    private readonly PlayScene.StaticStageProp _p; public PsychPropGraphicView(PlayScene.StaticStageProp p) { _p = p; }
    public float width => _p.Texture?.Width ?? 0; public float height => _p.Texture?.Height ?? 0;
}
/// <summary>Live view of FlxSprite._frame.frame (source rect); writing width/height crops the drawn frame (health bar fills).</summary>
public sealed class PsychPropFrameRectView
{
    private readonly PlayScene.StaticStageProp _p; public PsychPropFrameRectView(PlayScene.StaticStageProp p) { _p = p; }
    private Rectangle R => _p.SourceRect ?? new Rectangle(0, 0, _p.Texture?.Width ?? 0, _p.Texture?.Height ?? 0);
    public float x { get => R.X; set { var r = R; r.X = (int)value; _p.SourceRect = r; } }
    public float y { get => R.Y; set { var r = R; r.Y = (int)value; _p.SourceRect = r; } }
    public float width { get => R.Width; set { var r = R; r.Width = Math.Max(0, (int)Math.Round(value)); _p.SourceRect = r; } }
    public float height { get => R.Height; set { var r = R; r.Height = Math.Max(0, (int)Math.Round(value)); _p.SourceRect = r; } }
}
public sealed class PsychPropFrameView
{
    public PsychPropFrameRectView frame { get; }
    public PsychPropFrameView(PlayScene.StaticStageProp p) { frame = new PsychPropFrameRectView(p); }
}

/// <summary>boyfriendGroup / dadGroup / gfGroup: FlxSpriteGroup at the stage slot holding the character
/// (char.x = group.x + positionArray[0]). Moving the group moves the current character.</summary>
public sealed class PsychCharGroup
{
    private readonly Func<Character> _c;
    public PsychCharGroup(Func<Character> c) { _c = c; }
    private float PA(int i) { var c = _c(); return c?.PsychCharacterOffset != null && c.PsychCharacterOffset.Length > i ? c.PsychCharacterOffset[i] : 0f; }
    public float x { get => (_c()?.X ?? 0f) - PA(0); set { var c = _c(); if (c != null) c.X = value + PA(0); } }
    public float y { get => (_c()?.Y ?? 0f) - PA(1); set { var c = _c(); if (c != null) c.Y = value + PA(1); } }
    public float alpha { get => _c()?.Alpha ?? 1f; set { var c = _c(); if (c != null) c.Alpha = value; } }
    public bool visible { get => (_c()?.Alpha ?? 0f) > 0f; set { var c = _c(); if (c != null && !value) c.Alpha = 0f; } }
    public void setPosition(float nx, float ny) { x = nx; y = ny; }
}

public sealed class PsychHudObject
{
    public string Name;
    public float x, y, width, height, angle;
    public float alpha = 1f;
    public bool visible = true;
    public string text = "";
    public float scaleX = 1f, scaleY = 1f;
    /// <summary>FlxSprite.scale (iconP1.scale.x/y; startTween('iconP1.scale', {x=..})).</summary>
    public HxPoint scale => new HxPoint(() => scaleX, v => scaleX = v, () => scaleY, v => scaleY = v);
    public PsychHudObject(string name, float x, float y, float w, float h) { Name = name; this.x = x; this.y = y; width = w; height = h; }
    public float Opacity => visible ? Math.Clamp(alpha, 0f, 1f) : 0f;
    public PsychHudObject setPosition(double x = 0, double y = 0) { this.x = (float)x; this.y = (float)y; return this; } // FlxObject.setPosition
    /// <summary>FlxSprite.flipX (a Bar group passes it to leftBar/rightBar/bg: each mirrors inside its own frame).</summary>
    public bool flipX;
    /// <summary>FlxSprite.blend as set by setBlendMode / setProperty ("add", "multiply", ...); null = normal.</summary>
    public object blend;
    /// <summary>FlxBasic.camera (camHUD by default; YARARARA moves the bars to camOther).</summary>
    public object camera;
    /// <summary>FlxSprite.offset / origin. null origin = the frame centre (flixel centerOrigin of each Bar child).</summary>
    public float offsetX, offsetY;
    public float? originX, originY;
    /// <summary>objects/Bar.hx is an FlxSpriteGroup: FlxSprite.updateHitbox on the group sets width/height (no-op on a
    /// group), offset = -0.5 * (group span - 0) and centerOrigin() = (0,0) (group frameWidth 0); FlxSpriteGroup passes
    /// offset and origin to every child. Plain HUD sprites keep their own hitbox (not modelled here).</summary>
    public void updateHitbox()
    {
        if (Name != "healthBar" && Name != "timeBar") return;
        offsetX = -0.5f * width; offsetY = -0.5f * height;
        originX = 0f; originY = 0f;
    }
}

public partial class PlayScene
{
    // PlayState.hx 1.0.4 HUD layout (non-downscroll): healthBar = Bar(0, FlxG.height*0.89) screenCenter(X), 601x19
    private PsychHudObject _pHealthBar, _pIconP1, _pIconP2, _pScoreTxt, _pTimeBar, _pTimeTxt;
    private void EnsurePsychHud()
    {
        if (_pHealthBar != null) return;
        float hbY = _downscroll ? 720f * 0.11f : 720f * 0.89f;
        _pHealthBar = new PsychHudObject("healthBar", (1280f - 601f) / 2f, hbY, 601f, 19f);
        // new HealthIcon(..): x = 0 until PlayState.update -> updateIconsPosition (scripts read 0 in onCreatePost)
        _pIconP1 = new PsychHudObject("iconP1", 0f, hbY - 75f, 150f, 150f);
        _pIconP2 = new PsychHudObject("iconP2", 0f, hbY - 75f, 150f, 150f);
        _pScoreTxt = new PsychHudObject("scoreTxt", 0f, hbY + 40f, 1280f, 20f);
        float ttY = _downscroll ? 720f - 44f : 19f;
        _pTimeTxt = new PsychHudObject("timeTxt", 42f + 640f - 248f, ttY, 400f, 32f);
        _pTimeBar = new PsychHudObject("timeBar", (1280f - 400f) / 2f, ttY + 33f / 4f, 400f, 19f); ApplyPsychHudPrefs(); // timeTxt.y + timeTxt.height/4 (33 px)
    }
    private PsychBarPart _pLeftBar, _pRightBar;
    public PsychBarPart leftBar => _pLeftBar ??= MakeBarPart();
    public PsychBarPart rightBar => _pRightBar ??= MakeBarPart();
    private PsychBarPart MakeBarPart()
    {
        EnsurePsychHud();
        var b = new PsychBarPart { x = _pHealthBar.x + 3f, y = _pHealthBar.y + 3f };
        b.graphic.width = b._frame.frame.width = 595f; b.graphic.height = b._frame.frame.height = 13f;
        return b;
    }
    private PsychCharGroup _pBfGroup, _pDadGroup, _pGfGroup;
    public PsychCharGroup boyfriendGroup => _pBfGroup ??= new PsychCharGroup(() => _boyfriend);
    public PsychCharGroup dadGroup => _pDadGroup ??= new PsychCharGroup(() => _opponent);
    public PsychCharGroup gfGroup => _pGfGroup ??= new PsychCharGroup(() => _girlfriend);
    public string[] singAnimations { get; } = { "singLEFT", "singDOWN", "singUP", "singRIGHT" };
    public PsychHudObject healthBar { get { EnsurePsychHud(); return _pHealthBar; } }
    public PsychHudObject iconP1 { get { EnsurePsychHud(); return _pIconP1; } }
    public PsychHudObject iconP2 { get { EnsurePsychHud(); return _pIconP2; } }
    public PsychHudObject scoreTxt { get { EnsurePsychHud(); return _pScoreTxt; } }
    public PsychHudObject timeBar { get { EnsurePsychHud(); return _pTimeBar; } }
    public PsychHudObject timeTxt { get { EnsurePsychHud(); return _pTimeTxt; } }
    /// <summary>Health bar + icons opacity requested by Psych scripts (1 when untouched).</summary>
    internal float PsychHealthBarOpacity => _pHealthBar == null ? Math.Clamp(FNF_MonoGame.Engine.PsychEngine.ClientPrefs.Data.HealthBarAlpha, 0f, 1f) : _pHealthBar.Opacity;
    internal float PsychIconOpacity(int p) => p == 1 ? (_pIconP1 == null ? Math.Clamp(FNF_MonoGame.Engine.PsychEngine.ClientPrefs.Data.HealthBarAlpha, 0f, 1f) : _pIconP1.Opacity) : (_pIconP2 == null ? Math.Clamp(FNF_MonoGame.Engine.PsychEngine.ClientPrefs.Data.HealthBarAlpha, 0f, 1f) : _pIconP2.Opacity);
    internal float PsychScoreOpacity => _pScoreTxt == null ? 1f : _pScoreTxt.Opacity;

    private PsychPointRef _pCamFollow;
    public PsychPointRef camFollow => _pCamFollow ??= new PsychPointRef(
        () => _camTargetWorldX, v => _camTargetWorldX = v, () => _camTargetWorldY, v => _camTargetWorldY = v);

    public float defaultCamZoom { get => _defaultCamZoom; set { _stageZoom = value; _defaultCamZoom = value; } }
    public float cameraSpeed { get; set; } = 1f;
    public bool isCameraOnForcedPos { get => _isCameraOnForcedPos; set => _isCameraOnForcedPos = value; }
    public int songScore { get => PsychNotes ? _psScore : _score; set { if (PsychNotes) _psScore = value; else _score = value; } }
    public int songMisses { get => PsychNotes ? _psMisses : _misses; set { if (PsychNotes) _psMisses = value; else _misses = value; } }
    public int combo { get => PsychNotes ? _psCombo : _combo; set { if (PsychNotes) _psCombo = value; else _combo = value; } }
    public bool cpuControlled { get => _botplay; set => _botplay = value; }
    public float[] boyfriendCameraOffset { get => _pendingBfCamOffsets ??= new float[2]; set => _pendingBfCamOffsets = value; }
    public float[] opponentCameraOffset { get => _pendingDadCamOffsets ??= new float[2]; set => _pendingDadCamOffsets = value; }
    public float[] girlfriendCameraOffset { get => _pendingGfCamOffsets ??= new float[2]; set => _pendingGfCamOffsets = value; }
    public Character boyfriend => _boyfriend;
    public Character dad => _opponent;
    public Character gf => _girlfriend;

    // FlxCamera.scroll of camGame (port keeps the camera centre in _camWorldX/Y)
    public float PsychCamScrollX { get => _camWorldX - 640f; set => _camWorldX = value + 640f; }
    public float PsychCamScrollY { get => _camWorldY - 360f; set => _camWorldY = value + 360f; }
    public void SetPsychRating(float? percent, string name, string fc)
    {
        if (percent.HasValue) _ratingPercent = percent;
        if (name != null) _ratingName = name;
        if (fc != null) _ratingFC = fc;
    }
    /// <summary>HScript `game.variables` (MusicBeatState.variables Map): Lua sprites/texts are stored there natively,
    /// so get() also finds the port's tagged Lua objects (abot-speaker.lua: game.variables.get('AbotSpeaker').shader).</summary>
    public PsychVariablesMap variables => _psychVarMap ??= new PsychVariablesMap(this);
    private PsychVariablesMap _psychVarMap;
    /// <summary>PlayState.getLuaObject(tag) = variables.get(tag) (Lua sprites/texts/anything stored by tag).</summary>
    public object getLuaObject(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return null;
        if (MusicBeatState.Variables.TryGetValue(tag, out var v) && v != null) return v;
        if (ModchartSprites.TryGetValue(tag, out var spr)) return spr;
        return _luaTexts.TryGetValue(tag, out var lt) ? lt : null;
    }

    public LuaText GetLuaTextObject(string tag) => tag != null && _luaTexts.TryGetValue(tag, out var t) ? t : null;

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<StaticStageProp, PsychAnimFacade> _propAnims = new();
    public PsychAnimFacade PropAnimation(StaticStageProp p) => _propAnims.GetValue(p, q => new PsychAnimFacade(
        () => q.CurrentAnimation, () => q.CurrentFrame, () => !q.AnimPlaying, null)
    {
        NumFrames = () => q.Animations != null && q.Animations.TryGetValue(q.CurrentAnimation ?? "", out var a) && a.FrameRects.Count > 0 ? a.FrameRects.Count : 1,
        SetFrame = f => PropSetFrame(q, f, null),
        FinishFn = () => PropSetFrame(q, int.MaxValue, false),
        PauseFn = paused => q.AnimPlaying = !paused,
        AddFn = (n, fr, fps, loop) => PsychAddAnimationFrames(q, n, fr, fps, loop),
        AddPrefixFn = (n, pre, fps, loop) => { if (q is FNF_MonoGame.Engine.PsychEngine.ModchartSprite ms) ms.AddAnimationByPrefix(n, pre, (int)Math.Round(fps), loop); },
        AddIndicesFn = (n, pre, idx, fps, loop) => { if (q is FNF_MonoGame.Engine.PsychEngine.ModchartSprite ms) ms.AddAnimationByIndices(n, pre, idx, (int)Math.Round(fps), loop); },
    });
    internal static int[] HxIntArr(object v) => VsArr(v);

    /// <summary>FlxAnimation.curFrame setter / finish(): the frame shows immediately even while paused.</summary>
    private static void PropSetFrame(StaticStageProp q, int f, bool? playing)
    {
        if (q.Animations == null || !q.Animations.TryGetValue(q.CurrentAnimation ?? "", out var a) || a.FrameRects.Count == 0) return;
        f = Math.Clamp(f, 0, a.FrameRects.Count - 1);
        q.CurrentFrame = f; q.AnimTimer = 0f;
        q.SourceRect = a.FrameRects[f];
        if (q.Sheet != null) q.Texture = q.Sheet.Texture;
        if (playing.HasValue) q.AnimPlaying = playing.Value;
    }

    /// <summary>Stage-list entry that draws a Psych extra character (createInstance('x', 'objects.Character', ...)).</summary>
    public sealed class PsychCharacterProp : StaticStageProp { public Character Char; }
    private readonly List<Character> _psychExtraChars = new();

    /// <summary>objects.Character(x, y, character, isPlayer): top-left at (x, y), no stage/position offset.</summary>
    public Character CreatePsychExtraCharacter(float x, float y, string name, bool isPlayer)
    {
        var c = new Character(ResolveCharacterSprite(name), x, y);
        c.LoadJsonData(Assets, name);
        c.SetFlipForRole(isPlayer);
        c.StepCrochet = (float)_conductor.StepCrochet;
        c.LoadSprites(Game);
        c.PlayAnimation("idle", force: true);
        c.Position = new Vector2(x, y);
        return c;
    }

    /// <summary>addInstance(): inFront = on top of everything, otherwise behind the character groups.</summary>
    public void AddPsychCharacter(Character c, string tag, bool inFront)
    {
        if (c == null || _psychExtraChars.Contains(c)) return;
        _psychExtraChars.Add(c);
        var cprop = new PsychCharacterProp { Char = c, Name = tag, Visible = true, Alpha = 1f, ScaleX = 1f, ScaleY = 1f, ScrollX = 1f, ScrollY = 1f, ZIndex = inFront ? 1000 : 0 };
        AddStageObject(cprop);
        if (PsychOrderActive) PsychOrderAdd(cprop, inFront); // FunkinLua addInstance: add(obj) / insert(lowest character group)
    }

    private bool _psychShaking;
    internal void UpdatePsychExtraCharacters(float elapsed)
    {
        foreach (var c in _psychExtraChars) c.Update(elapsed);
        // cameraShake('game', i, d) -> FlxCamera.shake: offset = random(-1,1) * intensity * width * zoom (Blazin's shake path)
        var g = PsychCamera.GameCam;
        if (!_bzActive && g.ShakeDuration > 0f)
        {
            float z = _defaultCamZoom * _cameraBopMultiplier;
            _bzShakeOffset = g.ShakeDuration > 0f
                ? new Vector2(((float)_bzRng.NextDouble() * 2f - 1f) * g.ShakeIntensity * FNFGame.SCREEN_WIDTH * z,
                              ((float)_bzRng.NextDouble() * 2f - 1f) * g.ShakeIntensity * FNFGame.SCREEN_HEIGHT * z)
                : Vector2.Zero;
            _psychShaking = true;
        }
        else if (_psychShaking && !_bzActive) { _bzShakeOffset = Vector2.Zero; _psychShaking = false; }
    }

    /// <summary>Psych FlxAnimate Lua sprite: draw bounds' top-left at (x, y) - offset + timelineBounds.min.</summary>
    private void PreparePsychAnimateSheets(GraphicsDevice gd)
    {
        foreach (var o in ModchartSprites.Values)
            if (o is PsychAnimateProp ap && ap.NeedsRender) ap.RenderDeferred(gd);
        foreach (var o in _staticProps)   // HScript new FlxAnimate(...) + add()
            if (o is PsychAnimateProp ap2 && ap2.NeedsRender) ap2.RenderDeferred(gd);
    }

    private bool DrawPsychAnimateProp(SpriteBatch sb, StaticStageProp prop)
    {
        if (prop is not PsychAnimateProp ap) return false;
        if (!ap.Visible || ap.Alpha <= 0f || ap.Spr?.CurrentAnimation == null) return true;
        var tb = ap.Sheet?.GetTimelineBounds(ap.Spr.CurrentAnimation);
        float bx = tb?.X ?? 0f, by = tb?.Y ?? 0f;
        // Psych 1.0.4 flxanimate (Dot-Stuff): anim.curInstance = anim.stageInstance = FlxElement.fromJSON(AN.STI) for the main
        // timeline, and parseElement concatenates that instance matrix, so the Animate stage placement (systemEyes STI
        // 562.9,731.2 = A-Bot pupils; spraycanAtlas 960.25,540.1) is part of the drawn position.
        if (!ap.CurViaSymbol && ap.Sheet != null) { bx += ap.Sheet.StageOffset.X; by += ap.Sheet.StageOffset.Y; }
        var spr = ap.Spr;
        spr.Position = WorldToScreen(ap.X - (ap.PsychOffsetX ?? 0f) + bx * ap.ScaleX, ap.Y - (ap.PsychOffsetY ?? 0f) + by * ap.ScaleY, ap.ScrollX, ap.ScrollY);
        spr.Scale = new Vector2(ap.ScaleX, ap.ScaleY);
        spr.Tint = (ap.OverlayColor ?? Color.White) * Math.Clamp(ap.Alpha, 0f, 1f);
        spr.Effects = (ap.FlipX ? SpriteEffects.FlipHorizontally : SpriteEffects.None) | (ap.FlipY ? SpriteEffects.FlipVertically : SpriteEffects.None);
        spr.Rotation = MathHelper.ToRadians(ap.Angle);
        spr.EnsureCurrentFrameRendered(Game.GraphicsDevice);
        spr.Draw(sb);
        return true;
    }

    /// <summary>Returns true when the prop was a Psych extra character (drawn here).</summary>
    private bool DrawPsychCharacterProp(SpriteBatch sb, StaticStageProp prop)
    {
        if (prop is not PsychCharacterProp cp) return false;
        if (cp.Visible && cp.Char != null && cp.Char.Alpha > 0f)
            DrawStageCharacter(sb, 1, cp.Char, WorldToScreen(cp.Char.Position.X, cp.Char.Position.Y));
        return true;
    }

    /// <summary>Resolve a Psych object tag (Lua sprite/text, game field path like "dad" or "boyfriend").</summary>
    public object ResolvePsychObject(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return null;
        if (ModchartSprites.TryGetValue(tag, out var spr)) return spr;
        if (MusicBeatState.Variables.TryGetValue(tag, out var v) && v != null) return v;
        if (_luaTexts.TryGetValue(tag, out var lt)) return lt;
        var split = tag.Split('.');
        object cur = this;
        foreach (var part in split)
        {
            cur = FNF_MonoGame.Engine.PsychEngine.LuaUtils.GetVarInArray(cur, part);
            if (cur == null) return null;
        }
        return cur;
    }

    /// <summary>FlxObject.getMidpoint for any Psych-visible object.</summary>
    public Vector2? PsychMidpoint(string tag, bool graphic = false)
    {
        var o = ResolvePsychObject(tag);
        switch (o)
        {
            case Character c: return graphic ? c.GetGraphicMidpoint() : c.GetMidpoint();
            case StaticStageProp p:
            {
                var (w, h) = PsychPropSize(p);
                return new Vector2(p.X + w / 2f, p.Y + h / 2f);
            }
            case PsychHudObject hud: return new Vector2(hud.x + hud.width / 2f, hud.y + hud.height / 2f);
        }
        return null;
    }

    /// <summary>Untrimmed size + trim offset of the frame currently shown (flixel frameWidth/frame.offset).</summary>
    private static (float W, float H, float OX, float OY) PsychFrameInfo(StaticStageProp p)
    {
        if (p.CurrentAnimation != null && p.Animations != null && p.Animations.TryGetValue(p.CurrentAnimation, out var a)
            && a.FrameSizes.Count > 0 && a.FrameOffsets.Count == a.FrameSizes.Count)
        {
            int i = Math.Clamp(p.CurrentFrame, 0, a.FrameSizes.Count - 1);
            return (a.FrameSizes[i].X, a.FrameSizes[i].Y, a.FrameOffsets[i].X, a.FrameOffsets[i].Y);
        }
        if (p.SourceRect is Rectangle r) return (r.Width, r.Height, 0, 0);
        if (p.Texture != null) return (p.Texture.Width, p.Texture.Height, 0, 0);
        return (0, 0, 0, 0);
    }

    /// <summary>FlxSprite.updateHitbox(): width = frameWidth*scale; offset = -0.5*(width - frameWidth).</summary>
    public static void PsychUpdateHitbox(StaticStageProp p)
    {
        if (!p.PsychOffsetX.HasValue) return;
        var f = PsychFrameInfo(p);
        p.PsychHitW = f.W * Math.Abs(p.ScaleX); p.PsychHitH = f.H * Math.Abs(p.ScaleY);
        p.PsychOriginX = p.PsychOriginY = null; // updateHitbox -> centerOrigin()
        p.PsychOffsetX = -0.5f * (p.PsychHitW.Value - f.W); p.PsychOffsetY = -0.5f * (p.PsychHitH.Value - f.H);
    }

    /// <summary>World-space shift from (X,Y) to where the trimmed source rect is drawn (flixel draw rules).</summary>
    internal static float PsychScaleShift(StaticStageProp p, bool xAxis)
    {
        float? off = xAxis ? p.PsychOffsetX : p.PsychOffsetY;
        if (!off.HasValue) return 0f;
        var f = PsychFrameInfo(p);
        float s = xAxis ? p.ScaleX : p.ScaleY;
        float full = xAxis ? f.W : f.H, trim = xAxis ? f.OX : f.OY;
        // flixel flipX mirrors the trimmed rect inside the untrimmed frame: left = frameWidth - frame.offset.x - rectWidth
        if (xAxis && p.FlipX && p.SourceRect is Rectangle sr) trim = full - trim - sr.Width;
        return -off.Value + full / 2f * (1f - s) + trim * s;
    }

    /// <summary>flixel drawComplex pivot: world point (x - offset + origin) and the origin inside the drawn (trimmed, flip-mirrored)
    /// rect, origin = (frameWidth/2, frameHeight/2) (centerOrigin/updateHitbox); scale then angle are applied about it.</summary>
    internal static (float X, float Y, Vector2 Z) PsychPivot(StaticStageProp p)
    {
        var f = PsychFrameInfo(p);
        float rw = p.SourceRect?.Width ?? p.Texture?.Width ?? 0, rh = p.SourceRect?.Height ?? p.Texture?.Height ?? 0;
        float trimX = p.FlipX ? f.W - f.OX - rw : f.OX, trimY = p.FlipY ? f.H - f.OY - rh : f.OY;
        float ox = p.PsychOriginX ?? f.W / 2f, oy = p.PsychOriginY ?? f.H / 2f; // script-set origin (setProperty('spr.origin.x'))
        return (p.X - (p.PsychOffsetX ?? 0f) + ox, p.Y - (p.PsychOffsetY ?? 0f) + oy, new Vector2(ox - trimX, oy - trimY));
    }

    internal static Vector2 PsychFrameCenter(StaticStageProp p) { var f = PsychFrameInfo(p); return new Vector2(f.W / 2f, f.H / 2f); }

    internal static (float W, float H) PsychPropSize(StaticStageProp p)
    {
        var f = PsychFrameInfo(p);
        if (p.PsychOffsetX.HasValue) return (p.PsychHitW ?? f.W, p.PsychHitH ?? f.H);
        return (f.W * Math.Abs(p.ScaleX), f.H * Math.Abs(p.ScaleY));
    }
}

/// <summary>Haxe Map facade for PlayState.variables (get/set/exists/remove/keys/clear).</summary>
public sealed class PsychVariablesMap
{
    private readonly PlayScene _ps;
    public PsychVariablesMap(PlayScene ps) { _ps = ps; }
    public object get(string key) => _ps.getLuaObject(key);
    public void set(string key, object value) { if (key != null) MusicBeatState.Variables[key] = value; }
    public bool exists(string key) => key != null && (MusicBeatState.Variables.ContainsKey(key) || _ps.getLuaObject(key) != null);
    public bool remove(string key) => key != null && MusicBeatState.Variables.Remove(key);
    public System.Collections.Generic.IEnumerable<string> keys() => new System.Collections.Generic.List<string>(MusicBeatState.Variables.Keys);
    public void clear() => MusicBeatState.Variables.Clear();
}
