using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework.Graphics;
using MoonSharp.Interpreter;

namespace FNF_MonoGame.Engine.PsychEngine;

/// <summary>
/// Psych Engine FlxAnimate Lua functions.
/// Direct port of psychlua/FlxAnimateFunctions.hx — creates and manipulates
/// FlxAnimate-style sprites from Lua scripts. On Xbox, this uses the same
/// MonoGame SpriteSheet/AnimatedSprite path as the rest of the engine.
/// </summary>
public static class FlxAnimateFunctions
{
    private static readonly Dictionary<string, ModchartSprite> _animateSprites = new(StringComparer.OrdinalIgnoreCase);

    public static void Implement(FunkinLua funk)
    {
        var lua = funk.LuaScript;
        var game = funk.GameScene;

        // FlxAnimateFunctions.hx: makeFlxAnimateSprite(tag, ?x, ?y, ?loadFolder) -> ModchartAnimateSprite in variables;
        // addLuaSprite adds it like any Lua sprite (PlayScene.PsychAnimateProp, drawn with the stage props).
        lua.Globals["makeFlxAnimateSprite"] = (Action<string, double, double, DynValue>)((tag, x, y, loadFolder) =>
        {
            if (string.IsNullOrEmpty(tag) || game == null) return;
            tag = tag.Replace(".", "");
            game.PsychDestroyLuaObject(tag); // lastSprite.kill(); remove(lastSprite); destroy()
            var p = new FNF_MonoGame.Scenes.PsychAnimateProp
            {
                Name = tag, X = (float)x, Y = (float)y, ScaleX = 1f, ScaleY = 1f, Alpha = 1f, ScrollX = 1f, ScrollY = 1f,
                PsychOffsetX = 0f, PsychOffsetY = 0f, PsychAntialiasing = ClientPrefs.Data.Antialiasing
            };
            if (loadFolder != null && loadFolder.Type == DataType.String) p.LoadAtlas(FNFGame.Instance, loadFolder.String);
            game.ModchartSprites[tag] = p;
            MusicBeatState.Variables[tag] = p;
        });

        lua.Globals["loadAnimateAtlas"] = (Func<string, string, DynValue, DynValue, bool>)((tag, atlas, spriteJson, animationJson) =>
        {
            if (game == null || !game.ModchartSprites.TryGetValue(tag ?? "", out var o) || o is not FNF_MonoGame.Scenes.PsychAnimateProp p) return false;
            try { p.LoadAtlas(FNFGame.Instance, atlas); return p.Spr != null; }
            catch (Exception ex) { Console.WriteLine($"[LUA] loadAnimateAtlas error: {ex.Message}"); return false; }
        });

        // addAnimationBySymbol(tag, name, symbol, ?framerate = 24, ?loop = false, ?matX, ?matY)
        lua.Globals["addAnimationBySymbol"] = (Func<string, string, string, double, bool, bool>)((tag, name, symbol, framerate, loop) =>
        {
            if (game == null || !game.ModchartSprites.TryGetValue(tag ?? "", out var o) || o is not FNF_MonoGame.Scenes.PsychAnimateProp p || p.Sheet == null) return false;
            string key = p.Sheet.Animations.ContainsKey(symbol ?? "") ? symbol : null;
            if (key == null) foreach (var k in p.Sheet.Animations.Keys) if (k.StartsWith(symbol ?? "\0", StringComparison.Ordinal)) { key = k; break; }
            if (key == null) return false;
            p.Symbols[name] = (key, loop, framerate > 0 ? (float)framerate : 24f, null);
            return true;
        });

        lua.Globals["addAnimationBySymbolIndices"] = (Func<string, string, string, DynValue, double, bool, bool>)((tag, name, symbol, indices, framerate, loop) =>
        {
            if (game == null || !game.ModchartSprites.TryGetValue(tag ?? "", out var o) || o is not FNF_MonoGame.Scenes.PsychAnimateProp p || p.Sheet == null) return false;
            string key = p.Sheet.Animations.ContainsKey(symbol ?? "") ? symbol : null;
            if (key == null) foreach (var k in p.Sheet.Animations.Keys) if (k.StartsWith(symbol ?? "\0", StringComparison.Ordinal)) { key = k; break; }
            if (key == null) return false;
            p.Symbols[name] = (key, loop, framerate > 0 ? (float)framerate : 24f, null);
            return true;
        });

        lua.Globals["playAnimateAnim"] = (Action<string, string, bool>)((tag, name, forced) =>
        {
            if (_animateSprites.TryGetValue(tag, out var sprite))
                sprite.PlayAnim(name, forced);
        });

        lua.Globals["addAnimateSprite"] = (Action<string, bool>)((tag, front) =>
        {
            if (_animateSprites.TryGetValue(tag, out var sprite))
            {
                var prop = sprite.ToStageProp();
                if (front) prop.ZIndex = 1000;
                game?.AddStageObject(prop);
            }
        });

        lua.Globals["removeAnimateSprite"] = (Action<string>)((tag) =>
        {
            _animateSprites.Remove(tag);
        });
    }

    public static ModchartSprite GetSprite(string tag)
        => tag != null && _animateSprites.TryGetValue(tag, out var s) ? s : null;

    public static void ClearAll() => _animateSprites.Clear();
}
