using System;

namespace FNF_MonoGame.Scenes;

// The original (PlayState.create / LoadingState) has every asset of the song loaded before the countdown starts.
// The port opened the OGG readers (and scanned the Inst length for the HUD) only when the song started, and loaded
// some sprites lazily (speaker muzzle flash) on the first note -> a 0.5-3 s freeze right at song start; in bot play the
// notes due during the freeze were flagged missed (stress_pico: 3 misses in the first 4 s).
public partial class PlayScene
{
    private void PreloadBeforeSongStart()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (string.Equals(_chart?.Stage, "sserafim", StringComparison.OrdinalIgnoreCase)) SsfInit(); // sserafim.hxc buildStage(): load the extra girls + cutscene atlases with the stage
        try
        {
            Audio.BeginPrepare();
            StartSongAudio();          // same path resolution as StartSong, but only pre-opens the readers
        }
        catch (Exception e) { Console.WriteLine($"[PRELOAD] audio: {e.Message}"); }
        finally { Audio.EndPrepare(); }
        // SetHealthIcon events (Spaghetti: one per girl) decoded their icon PNG mid-song (0.2-0.7 s hitch on a busy
        // machine); the original's icons come from the preloaded asset cache -> decode them now.
        try
        {
            if (_chart?.Events != null)
                foreach (var ev in _chart.Events)
                    if (string.Equals(ev.Name, "SetHealthIcon", StringComparison.OrdinalIgnoreCase) && ev.Value is Newtonsoft.Json.Linq.JObject hi && (string)hi["id"] is string hid && hid.Length > 0)
                        Assets.LoadTexture($"images/icons/icon-{hid}.png");
        }
        catch (Exception e) { Console.WriteLine($"[PRELOAD] icons: {e.Message}"); }
        try { UpdateSpeakerShoot(0f, preloadOnly: true); } catch (Exception e) { Console.WriteLine($"[PRELOAD] speaker: {e.Message}"); }
        try { PreloadLuaAnimatedImages(); } catch (Exception e) { Console.WriteLine($"[PRELOAD] lua images: {e.Message}"); }
        // V-Slice strumline art: built here (not by the first Draw), so it is decoded/warmed before the first frame
        try { _ = VsStrumActive; } catch (Exception e) { Console.WriteLine($"[PRELOAD] strumline: {e.Message}"); }
        // phillyStreets.hxc buildStage(): the scrolling sky was decoded on the first gameplay update (0.15-0.3 s hitch)
        try { Preload2hotCans(); } catch (Exception e) { Console.WriteLine($"[PRELOAD] 2hot cans: {e.Message}"); }
        if (!_psInit) try { PhillyStreetsInit(); } catch (Exception e) { Console.WriteLine($"[PRELOAD] philly streets: {e.Message}"); }
        // drop the previous scene's idle atlases/composites now (MarkReady used to): ~1 GB released after Freeplay made the
        // driver stall Present 0.2-0.3 s on the third gameplay frame; the warm-up readback below flushes the release here
        // the previous songs' stage textures this song did not request (LoadTexture cache, game/stages/*)
        if (_retry == null) try { Assets.PurgeStaleStageTextures(); } catch (Exception e) { Console.WriteLine($"[PRELOAD] stage purge: {e.Message}"); }
        try { FNF_MonoGame.Engine.SpriteSheetTextureCache.TrimToBudget(); } catch (Exception e) { Console.WriteLine($"[PRELOAD] trim: {e.Message}"); }
        if (_retry == null) try { GpuWarmup(); } catch (Exception e) { Console.WriteLine($"[PRELOAD] gpu warmup: {e.Message}"); }
        Console.WriteLine($"[PRELOAD] done in {sw.ElapsedMilliseconds} ms"); FNF_MonoGame.Engine.SceneManager.MarkReady("song assets");
    }

    /// <summary>
    /// Touch every live texture once (1x1 draw into a private 4x4 target, then read it back) so the driver uploads /
    /// makes resident the pre-rendered composite pages now instead of on their first on-screen draw. Spaghetti keeps
    /// ~4 GB of character composites; the first wide shot of all girls (38.75 s: zoom 0.8 + every girl singing) stalled
    /// Present for 0.2-0.45 s per run (FNF_FRAMELOG). Lime/OpenFL only has the small atlases to upload. Nothing is
    /// drawn on screen. FNF_GPUWARM=0 disables.
    /// Xbox (Game type, 5 GB): same first-wide-shot freeze reported on the console, so the warm-up runs there too. It
    /// allocates nothing (every texture already exists; UWP uses tight composites, ~1.8 GB for Spaghetti); skipped only
    /// in the App-type low-memory mode, where unused composites are JIT-rendered anyway.
    /// </summary>
    private void GpuWarmup()
    {
        if (Environment.GetEnvironmentVariable("FNF_GPUWARM") == "0") return;
#if XBOX_UWP
        if (FNF_MonoGame.XboxGame.LowMemoryLimit && Environment.GetEnvironmentVariable("FNF_GPUWARM") != "1") return;
#endif
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var gd = Game.GraphicsDevice;
        var f = typeof(Microsoft.Xna.Framework.Graphics.GraphicsDevice).GetField("_resources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var list = f?.GetValue(gd) as System.Collections.IList;
        if (list == null) { Console.WriteLine("[PRELOAD] gpu warmup: no resource list"); return; }
        var texs = new System.Collections.Generic.List<Microsoft.Xna.Framework.Graphics.Texture2D>();
        lock (list) foreach (var o in list) if (o is WeakReference w && w.Target is Microsoft.Xna.Framework.Graphics.Texture2D t && !t.IsDisposed) texs.Add(t);
        long bytes = 0;
        var prev = gd.GetRenderTargets();
        using var rt = new Microsoft.Xna.Framework.Graphics.RenderTarget2D(gd, 4, 4);
        using var sb = new Microsoft.Xna.Framework.Graphics.SpriteBatch(gd);
        gd.SetRenderTarget(rt);
        sb.Begin();
        foreach (var t in texs) { if (t == rt) continue; sb.Draw(t, new Microsoft.Xna.Framework.Rectangle(0, 0, 1, 1), Microsoft.Xna.Framework.Color.White); bytes += (long)t.Width * t.Height * 4; }
        sb.End();
        var px = new Microsoft.Xna.Framework.Color[16]; rt.GetData(px);
        gd.SetRenderTargets(prev);
        Console.WriteLine($"[PRELOAD] gpu warmup: {texs.Count} textures {bytes / 1048576} MB in {sw.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// Golden Apple applecore: the stage script's first makeAnimatedLuaSprite('minion..', 'bg/main/applecore/minion')
    /// runs on the section hit right after the 'phace2'/Light event and decoded a 3316x3263 PNG mid-song (145-400 ms
    /// freeze; the Light flash tween then jumped). Lime decodes it in a frame natively. Decode the literal image paths
    /// of every running Lua script's makeAnimatedLuaSprite calls now (the texture cache makes the later call cheap).
    /// </summary>
    private void PreloadLuaAnimatedImages()
    {
        if (!PsychNotes || Environment.GetEnvironmentVariable("FNF_LUAPRELOAD") == "0") return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rx = new System.Text.RegularExpressions.Regex(@"makeAnimatedLuaSprite\s*\(\s*[^,()]+,\s*(['""])([^'""]+)\1"); // tag may be an expression ('minion'..minions)
        foreach (var s in FNF_MonoGame.Engine.PsychEngine.FunkinLua.RunningScripts.ToArray())
        {
            string path = s?.ScriptName;
            if (string.IsNullOrEmpty(path) || !global::FNF_MonoGame.Engine.FsCI.FileExists(path)) continue;
            foreach (System.Text.RegularExpressions.Match m in rx.Matches(global::FNF_MonoGame.Engine.FsCI.ReadAllText(path)))
            {
                string img = m.Groups[2].Value;
                if (!seen.Add(img)) continue;
                // released at once: the texture stays resident in SpriteSheetTextureCache (LRU) for the script's own Load
                var sh = FNF_MonoGame.Engine.SpriteSheet.Load(Game, "images/" + img) ?? FNF_MonoGame.Engine.SpriteSheet.Load(Game, "images/psych/" + img);
                sh?.Dispose();
            }
        }
        Console.WriteLine($"[PRELOAD] lua animated images: {seen.Count} in {sw.ElapsedMilliseconds} ms");
        PreloadLuaStaticImages();
    }

    /// <summary>
    /// Literal makeLuaSprite / loadGraphic / precacheImage images of every running Lua script: decoded once into the
    /// song's LuaImageCache (Psych keeps a Paths.image graphic per file; the port decoded per call, so sprites made
    /// mid-song - Golden Apple bambi_rip/bandu_rip at the 'expungecomer' timer, ShowImage events - froze the song).
    /// Also the characters of literal triggerEvent('Change Character', who, name) calls (runtime events Psych loads on
    /// the call; built here so the swap costs nothing mid-song). FNF_LUAPRELOAD=0 disables.
    /// </summary>
    private void PreloadLuaStaticImages()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rxImg = new System.Text.RegularExpressions.Regex(@"\b(?:makeLuaSprite|loadGraphic)\s*\(\s*[^,()]+,\s*(['""])([^'""]+)\1|\bprecacheImage\s*\(\s*(['""])([^'""]+)\3");
        var rxChar = new System.Text.RegularExpressions.Regex(@"triggerEvent\s*\(\s*(['""])Change Character\1\s*,\s*(['""])([^'""]*)\2\s*,\s*(['""])([^'""]+)\4", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        int chars = 0;
        foreach (var s in FNF_MonoGame.Engine.PsychEngine.FunkinLua.RunningScripts.ToArray())
        {
            string path = s?.ScriptName;
            if (string.IsNullOrEmpty(path) || !global::FNF_MonoGame.Engine.FsCI.FileExists(path)) continue;
            string src = global::FNF_MonoGame.Engine.FsCI.ReadAllText(path);
            foreach (System.Text.RegularExpressions.Match m in rxImg.Matches(src))
            {
                string img = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[4].Value;
                if (img.Length == 0 || !seen.Add(img)) continue;
                string resolved = Assets?.ResolvePath("images/" + img + ".png") ?? Assets?.ResolvePath("images/psych/" + img + ".png");
                if (resolved == null) continue;
                try { FNF_MonoGame.Engine.PsychEngine.LuaImageCache.Get(global::FNF_MonoGame.Engine.FsCI.Fix(resolved)); }
                catch (Exception e) { Console.WriteLine($"[PRELOAD] lua image {img}: {e.Message}"); }
            }
            // runtime swaps only from song-specific scripts (custom_events/, data/<song>/, stages/): global scripts/ often
            // hold mod-option swaps for every song (Golden Apple grace.lua) that would load unused characters
            bool globalScript = string.Equals(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path)), "scripts", StringComparison.OrdinalIgnoreCase);
            if (!globalScript)
            foreach (System.Text.RegularExpressions.Match m in rxChar.Matches(src))
                if (PreloadPsychChangeCharacter(m.Groups[3].Value, m.Groups[5].Value)) chars++;
        }
        // chart events whose custom_events script makes a sprite from its value (BorderBlue 'ShowImage' value1 = image):
        // the value is an image path only when such a file exists
        int evImgs = 0;
        try
        {
            var evScripts = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in FNF_MonoGame.Engine.PsychEngine.FunkinLua.RunningScripts.ToArray())
            {
                string path = s?.ScriptName;
                if (string.IsNullOrEmpty(path) || !global::FNF_MonoGame.Engine.FsCI.FileExists(path)) continue;
                string src = global::FNF_MonoGame.Engine.FsCI.ReadAllText(path);
                if (src.Contains("makeLuaSprite") || src.Contains("loadGraphic") || src.Contains("makeAnimatedLuaSprite"))
                    evScripts.Add(System.IO.Path.GetFileNameWithoutExtension(path));
            }
            if (_chart?.Events != null && evScripts.Count > 0)
                foreach (var ev in _chart.Events)
                {
                    if (string.IsNullOrEmpty(ev.Name) || !evScripts.Contains(ev.Name)) continue;
                    var (v1, v2) = GetPsychEventValues(ev.Value);
                    foreach (var v in new[] { v1, v2 })
                    {
                        if (string.IsNullOrWhiteSpace(v) || v.Length > 200 || !seen.Add(v.Trim())) continue;
                        string resolved = Assets?.ResolvePath("images/" + v.Trim() + ".png");
                        if (resolved == null) continue;
                        FNF_MonoGame.Engine.PsychEngine.LuaImageCache.Get(global::FNF_MonoGame.Engine.FsCI.Fix(resolved)); evImgs++;
                    }
                }
        }
        catch (Exception e) { Console.WriteLine($"[PRELOAD] event images: {e.Message}"); }
        Console.WriteLine($"[PRELOAD] lua static images: {seen.Count}, event images: {evImgs}, change-character targets: {chars} in {sw.ElapsedMilliseconds} ms");
    }
}
