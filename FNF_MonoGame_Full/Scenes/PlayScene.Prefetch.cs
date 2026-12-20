using System;
using System.Collections.Generic;
using System.Linq;
using FNF_MonoGame.Engine;
using FNF_MonoGame.Gameplay;

namespace FNF_MonoGame.Scenes;

/// <summary>
/// First song load speed (h_weekend1 round 9): the atlases this song's stage and characters load (phases 1 and 4) and
/// the V-Slice strumline art are decoded on worker threads from load phase 0 (Engine/TexturePrefetch.cs), so the main
/// thread only builds sheets/composites from ready textures. Same files, same loaders: only base-game data
/// (data/stages, data/characters) is predicted; mods/Psych songs load exactly as before.
/// </summary>
public partial class PlayScene
{
    /// <summary>Song load from a menu (Freeplay, Story): release the menu's idle atlases/composites now, during the load
    /// (Freeplay -> tutorial: ~1 GB that the old MarkReady trim freed right before the first gameplay frames, stalling
    /// Present 0.2-0.3 s). The song shares no atlas with Freeplay (0 cache hits measured); predicted song atlases are kept.
    /// Song -> song (Retry, next story song) keeps the cache as before.</summary>
    /// <summary>Dev: FNF_DEV_FPCHAIN_BOT=1 = every song in bot play (FreeplayScene.DevChain memory runs).</summary>
    internal static readonly bool DevChainBot = Environment.GetEnvironmentVariable("FNF_DEV_FPCHAIN_BOT") == "1";

    private void DropMenuLeftovers()
    {
        if (_retry != null || SceneManager.PreviousSceneName == null || SceneManager.PreviousSceneName == nameof(PlayScene)) return;
        if (Environment.GetEnvironmentVariable("FNF_MENUDROP") == "0") return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long b = SpriteSheetTextureCache.DropIdleExcept(TexturePrefetch.Predicted);
        Console.WriteLine($"[PREFETCH] dropped {b / (1024 * 1024)} MB of idle {SceneManager.PreviousSceneName} atlases in {sw.Elapsed.TotalMilliseconds:F1} ms");
    }

    private void PrefetchSongTextures()
    {
        if (!TexturePrefetch.Enabled || _chart == null || PsychNotes || !string.IsNullOrEmpty(_modPath) || _retry != null) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int n = 0;
        TexturePrefetch.InScope = true;
        try
        {
            // ---- queue in load order: phase 0's note sheets are read right after this call; queued behind the stage and
            // character atlases (2 decoders) phase 0 waited ~0.3 s for decodes phases 1-4 only need later ----
            if (string.IsNullOrEmpty(_chart.NoteStyle) || _chart.NoteStyle == "funkin")
                foreach (var s in new[] { "notes", "receptors", "splashes", "holdCover" })
                    if (Assets.PrefetchSheet($"{_resolvedNoteSkinPath}/{s}") || Assets.PrefetchSheet($"game/skins/default/{s}")) n++;
            // ---- stage props (LoadStageTextures: game/stages/<folder>/<asset>, <directory>/images/<asset>, ...) ----
            string stageFolder = ResolveStageFolder(_chart.Stage);
            StageJsonData sj = null;
            foreach (var cand in GetStageDataNameCandidates(_chart.Stage, stageFolder))
            {
                sj = Assets.LoadJson<StageJsonData>($"data/stages/{cand}");
                if (sj != null) break;
            }
            if (sj?.Props != null)
                foreach (var prop in sj.Props)
                {
                    string ap = prop?.AssetPath;
                    if (string.IsNullOrEmpty(ap) || ap.StartsWith("#")) continue;
                    string rel = ap;
                    string[] parts = ap.Split('/');
                    if (parts.Length > 1)
                    {
                        if (ResolveStageFolder(parts[0]) == stageFolder) rel = string.Join('/', parts[1..]);
                        else if (parts[0] == "erect" && stageFolder.EndsWith("_erect")) rel = string.Join('/', parts[1..]);
                    }
                    if (Assets.PrefetchSheet($"game/stages/{stageFolder}/{rel}")) { n++; continue; }
                    if (!string.IsNullOrEmpty(sj.Directory) && Assets.PrefetchSheet($"{sj.Directory}/images/{ap}")) { n++; continue; }
                    if (parts.Length > 1 && Assets.PrefetchSheet($"game/stages/{ResolveStageFolder(parts[0])}/{parts[^1]}")) { n++; continue; }
                    if (Assets.PrefetchSheet($"images/{ap}")) n++;
                }

            // ---- characters (LoadCharacters: primary atlas + per-animation atlases of multi-atlas characters) ----
            string player = _chart.PlayerCharacter ?? "bf";
            if (_selectedCharacterVariation.Equals("pico", StringComparison.OrdinalIgnoreCase) && SongSupportsAudioVariation(_songName, "pico")
                && !player.Contains("pico", StringComparison.OrdinalIgnoreCase)) player = "pico-playable";
            var icons = new List<string>();
            foreach (var name in new[] { player, _chart.OpponentCharacter ?? "dad", _chart.GirlfriendCharacter ?? "gf" })
            {
                if (string.IsNullOrEmpty(name)) continue;
                var jd = Assets.LoadJson<CharacterJsonData>($"data/characters/{name}");
                if (jd == null || string.IsNullOrEmpty(jd.AssetPath)) continue;
                var atlases = new List<string> { jd.AssetPath };
                if (jd.Animations != null)
                    foreach (var g in jd.Animations.Where(a => !string.IsNullOrEmpty(a.AssetPath)).GroupBy(a => a.AssetPath, StringComparer.OrdinalIgnoreCase))
                    {
                        if (atlases.Contains(g.Key, StringComparer.OrdinalIgnoreCase)) continue;
                        // death-only atlases that load at game over (Character.Memory.cs) are not needed now
                        if (Character.DeferDeathAtlases && g.All(a => a.Name != null && a.Name.IndexOf("death", StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                        atlases.Add(g.Key);
                    }
                icons.Add(jd.VSliceHealthIcon?.Id ?? name);
                foreach (var a in atlases)
                {
                    string r = Character.ResolveCharacterAssetPath(a);
                    if (Assets.PrefetchSheet($"images/{r}") || Assets.PrefetchSheet($"game/{r}")) n++;
                }
            }

            // ---- health icons + the default HUD art every funkin-style song decodes before its first frame (healthBar,
            // countdown, rating/combo popups, note skin): FNF_PREFETCHLOG listed them as main-thread decodes (~0.1 s) ----
            foreach (var ic in icons)
                if (Assets.PrefetchTexture($"images/icons/icon-{ic}.png")) n++;
            if (string.IsNullOrEmpty(_chart.NoteStyle) || _chart.NoteStyle == "funkin")
            {
                var hud = new List<string> { "game/skins/default/notes", "game/skins/default/receptors", "game/skins/default/splashes", "game/ui/healthBar" };
                foreach (var c in new[] { "ready", "set", "go" }) { hud.Add($"game/skins/default/countdown/{c}"); hud.Add($"images/ui/countdown/funkin/{c}"); }
                foreach (var r in new[] { "sick", "good", "bad", "shit" }) { hud.Add($"images/ui/popup/funkin/{r}"); hud.Add($"game/skins/default/ratings/{r}"); }
                for (int d = 0; d < 10; d++) { hud.Add($"images/ui/popup/funkin/num{d}"); hud.Add($"game/skins/default/comboNumbers/num{d}"); }
                foreach (var h in hud) if (Assets.PrefetchSheet(h)) n++;
            }

            // ---- V-Slice strumline art (VsBuildStyle, built before the first drawn frame) ----
            string st = _chart.NoteStyle;
            if (string.IsNullOrEmpty(st) || st == "funkin")
                foreach (var f in new[] { "noteStrumline", "notes", "NOTE_hold_assets", "noteSplashes", "holdCoverPurple", "holdCoverBlue", "holdCoverGreen", "holdCoverRed" })
                    if (Assets.PrefetchTexture($"images/vslice_notes/funkin/{f}.png")) n++;
        }
        catch (Exception e) { Console.WriteLine($"[PREFETCH] song textures: {e.Message}"); }
        if (TexturePrefetch.Log || n > 0) Console.WriteLine($"[PREFETCH] {n} song textures queued in {sw.Elapsed.TotalMilliseconds:F1} ms");
    }
}
