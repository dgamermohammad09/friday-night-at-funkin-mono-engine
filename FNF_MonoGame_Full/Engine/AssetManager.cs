using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Audio;
using Newtonsoft.Json;
using FontStashSharp;

namespace FNF_MonoGame.Engine;

/// <summary>
/// Manages loading and caching of game assets (textures, sounds, etc.)
/// </summary>
public class AssetManager : IDisposable
{
    private readonly Game _game;
    private readonly Dictionary<string, Texture2D> _textures = new();
    internal static AssetManager Instance;
    // LoadTexture cache generations: a fresh song load starts a generation (PlayScene phase 0); base-game stage textures
    // (game/stages/...) nobody requested in the current one are released when the song is ready (PurgeStaleStageTextures).
    // They used to stay cached for the whole session: +45 MB per distinct song (272 MB after 6 songs through Freeplay).
    public static int Generation;
    private readonly Dictionary<string, int> _texGen = new();
    /// <summary>Dispose game/stages/* textures not requested since the current song load began. Returns bytes freed.</summary>
    public long PurgeStaleStageTextures()
    {
        if (Environment.GetEnvironmentVariable("FNF_STAGEPURGE") == "0") return 0;
        long b = 0; List<string> drop = null;
        foreach (var kv in _textures)
        {
            if (!kv.Key.StartsWith("game/stages/", StringComparison.OrdinalIgnoreCase)) continue;
            if (_texGen.TryGetValue(kv.Key, out int g) && g >= Generation) continue;
            (drop ??= new List<string>()).Add(kv.Key);
        }
        if (drop == null) return 0;
        foreach (var k in drop)
        {
            var t = _textures[k]; _textures.Remove(k); _texGen.Remove(k);
            if (t != null && !t.IsDisposed && t != Pixel) { b += (long)t.Width * t.Height * 4; t.Dispose(); }
        }
        Console.WriteLine($"[ASSETS] released {drop.Count} stale stage textures ({b / (1024 * 1024)} MB)");
        return b;
    }
    /// <summary>[MEM] line: LoadTexture cache size (textures stay cached for the whole session).</summary>
    public static string CacheStats
    {
        get
        {
            var a = Instance; if (a == null) return "-";
            long b = 0; int n = 0;
            foreach (var t in a._textures.Values) if (t != null && !t.IsDisposed) { n++; b += (long)t.Width * t.Height * 4; }
            return $"{n} tex {b / (1024 * 1024)}MB snd {a._sounds.Count}";
        }
    }
    public static string CacheDump(int max = 15)
    {
        var a = Instance; if (a == null) return "";
        var l = new List<KeyValuePair<string, Texture2D>>(a._textures);
        l.RemoveAll(kv => kv.Value == null || kv.Value.IsDisposed);
        l.Sort((x, y) => ((long)y.Value.Width * y.Value.Height).CompareTo((long)x.Value.Width * x.Value.Height));
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < l.Count && i < max; i++) sb.Append($"  [ATEX] {(long)l[i].Value.Width * l[i].Value.Height * 4 / 1048576,4}MB {l[i].Value.Width}x{l[i].Value.Height} {l[i].Key}\n");
        return sb.ToString();
    }
    private readonly Dictionary<string, SoundEffect> _sounds = new();
    private readonly string _contentPath;
    
    /// <summary>
    /// Additional search roots for assets (e.g. funkin.assets directory).
    /// Searched in order after _contentPath.
    /// </summary>
    private readonly HashSet<string> _extraRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Add an extra search root (e.g. mod folder) for asset resolution.
    /// Clears negative cache so previously-missed paths are retried.
    /// </summary>
    public void AddExtraRoot(string path)
    {
        if (!string.IsNullOrEmpty(path) && _extraRoots.Add(path))
        {
            _missingPaths.Clear();
            _missingDirs.Clear();
            Console.WriteLine($"[ASSETS] Added extra root: {path}");
        }
    }

    /// <summary>
    /// Remove an extra search root (e.g. when leaving a mod song).
    /// </summary>
    public void RemoveExtraRoot(string path)
    {
        if (_extraRoots.Remove(path))
        {
            _missingPaths.Clear();
            _missingDirs.Clear();
            Console.WriteLine($"[ASSETS] Removed extra root: {path}");
        }
    }
    
    // Font system
    private FontSystem _fontSystem;
    private Dictionary<int, SpriteFontBase> _fontCache = new();
    // Named font systems (e.g. "5by7" bitmap font used by freeplay CapsuleText).
    private readonly Dictionary<string, FontSystem> _namedFontSystems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SpriteFontBase> _namedFontCache = new(StringComparer.OrdinalIgnoreCase);
    
    // Pixel texture for drawing rectangles
    public Texture2D Pixel { get; private set; }

    // Pre-rendered smooth circle texture for button prompts
    private Texture2D _circleTexture;
    
    /// <summary>Writable game root: Xbox/UWP = ApplicationData.LocalFolder (LocalState), desktop = exe folder.
    /// Mods (mods/), saves and logs live here.</summary>
    public static string GameRoot
    {
        get
        {
#if XBOX_UWP
            try { return Windows.Storage.ApplicationData.Current.LocalFolder.Path; } catch { }
#endif
#if FNF_CROSSPLATFORM
            if (GameRootOverride != null) return GameRootOverride;   // Android: app external files dir
#endif
            return AppDomain.CurrentDomain.BaseDirectory;
        }
    }

    private static string _contentRoot;
    /// <summary>Folder that holds the game Content. Xbox/UWP: LocalState\Content when it was uploaded/downloaded
    /// there (Device Portal / ContentDownloader), otherwise the package's own Content folder. Desktop: exe\Content.
    /// ALL file-based content lookups must go through this (AppDomain.BaseDirectory is the read-only package
    /// folder on UWP and does not contain the uploaded Content).</summary>
    public static string ContentRoot
    {
        get
        {
            if (_contentRoot != null) return _contentRoot;
#if XBOX_UWP
            string local = Path.Combine(GameRoot, "Content");
            string installed = Path.Combine(Windows.ApplicationModel.Package.Current.InstalledLocation.Path, "Content");
            // LocalState wins when it holds real game data (not just an empty folder).
            _contentRoot = global::FNF_MonoGame.Engine.FsCI.DirectoryExists(Path.Combine(local, "data")) || !global::FNF_MonoGame.Engine.FsCI.DirectoryExists(Path.Combine(installed, "data")) ? local : installed;
#elif FNF_CROSSPLATFORM
            _contentRoot = ContentRootOverride ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Content");
#else
            _contentRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Content");
#endif
            return _contentRoot;
        }
    }
#if FNF_CROSSPLATFORM
    /// <summary>Set by the platform entry point before the game starts (Android: external storage folders).</summary>
    public static string GameRootOverride, ContentRootOverride;
    /// <summary>OpenGL shader bytecode folder (mgfxc /Profile:OpenGL builds of Shaders/*.fx; see Platforms/Shared).</summary>
    public static string GlShaderDir = Path.Combine(AppContext.BaseDirectory, "Content-gl", "shaders");
#endif

    /// <summary>Re-evaluate <see cref="ContentRoot"/> (after the Xbox content download finished).</summary>
    public static void ResetContentRoot() { _contentRoot = null; _pkgFallbackDone = false; }
#if XBOX_UWP
    private static string _pkgFallback; private static bool _pkgFallbackDone;
    /// <summary>The package Content folder when <see cref="ContentRoot"/> is somewhere else (LocalState), else null.</summary>
    public static string PackageContentFallback
    {
        get
        {
            if (_pkgFallbackDone) return _pkgFallback;
            _pkgFallbackDone = true; _pkgFallback = null;
            try
            {
                string installed = Path.Combine(Windows.ApplicationModel.Package.Current.InstalledLocation.Path, "Content");
                if (global::FNF_MonoGame.Engine.FsCI.DirectoryExists(installed) && !string.Equals(Path.GetFullPath(installed).TrimEnd('\\'), Path.GetFullPath(ContentRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    _pkgFallback = installed;
            }
            catch { }
            return _pkgFallback;
        }
    }
#else
    private static bool _pkgFallbackDone;
#endif

    /// <summary>Texture2D.FromStream of a file with retries: on a busy console/PC the decode or the GPU texture
    /// allocation can fail transiently ("This image format is not supported" wrapping the real error), which used to
    /// abort a whole song load. Logs the inner error, collects garbage and tries again (3 attempts).</summary>
    public static Texture2D TextureFromFile(GraphicsDevice gd, string path)
    {
        // decoded ahead on a worker thread (song load prefetch, Engine/TexturePrefetch.cs)?
        if (TexturePrefetch.TryTake(path, out var pre)) return pre;
        if (TexturePrefetch.Log && TexturePrefetch.InScope) Console.WriteLine($"[PREFETCH] miss {path}");
        var __fl = FrameLog.Begin();
        var __t = TextureFromFileCore(gd, path);
        if (FrameLog.Enabled) FrameLog.Event("tex " + System.IO.Path.GetFileName(path), FrameLog.Since(__fl));
        return __t;
    }

    /// <summary>The decode itself (any thread).</summary>
    internal static Texture2D TextureFromFileCore(GraphicsDevice gd, string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = global::FNF_MonoGame.Engine.FsCI.OpenRead(path);
                return Texture2D.FromStream(gd, stream);
            }
            catch (Exception ex) when (attempt < 3)
            {
                Console.WriteLine($"[ASSETS] texture load failed ({attempt}/3) {path}: {ex.Message} / {ex.InnerException?.GetType().Name}: {ex.InnerException?.Message}");
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }

    public AssetManager(Game game)
    {
        Instance = this;
        _game = game;
        _contentPath = ContentRoot;
        
        // Create pixel texture
        Pixel = new Texture2D(game.GraphicsDevice, 1, 1);
        Pixel.SetData(new[] { Color.White });

        // Create smooth anti-aliased circle texture (128x128)
        _circleTexture = CreateCircleTexture(game.GraphicsDevice, 128);
        
        // Initialize font system
        _fontSystem = new FontSystem();

        // Store build: the official FNF assets are downloaded next to Content (LocalState\funkin.assets on Xbox);
        // dev/test: FNF_FUNKIN_ASSETS=<folder>. Files missing from Content resolve through MapToFunkinAssets.
        string storeAssets = Environment.GetEnvironmentVariable("FNF_FUNKIN_ASSETS");
        if (string.IsNullOrEmpty(storeAssets)) storeAssets = Path.Combine(GameRoot, "funkin.assets");
        if (global::FNF_MonoGame.Engine.FsCI.DirectoryExists(Path.Combine(storeAssets, "shared")))
        {
            _extraRoots.Add(storeAssets);
            Console.WriteLine($"[STORE] official assets root: {storeAssets}");
        }
#if !XBOX_UWP
        if (Environment.GetEnvironmentVariable("FNF_FUNKIN_ASSETS") == null) {
        // Auto-detect funkin.assets directory (original FNF release assets).
        // Search upward from the executable, then common sibling locations.
        // Skip on Xbox UWP — funkin.assets doesn't exist in the sandboxed package
        // and global::FNF_MonoGame.Engine.FsCI.DirectoryExists() calls are slow on Xbox.
        string funkinAssets = FindFunkinAssets();
        if (funkinAssets != null)
        {
            _extraRoots.Add(funkinAssets);
            Console.WriteLine($"Found funkin.assets: {funkinAssets}");
        }

        // Also support official source checkout layout where assets live under
        // FNF_Official/assets (sibling to this workspace), so week/stage folders
        // like sserafim and weekend1 resolve without manual copying.
        string officialAssets = FindOfficialAssets();
        if (officialAssets != null)
        {
            bool alreadyAdded = false;
            foreach (var root in _extraRoots)
            {
                if (string.Equals(root, officialAssets, StringComparison.OrdinalIgnoreCase))
                {
                    alreadyAdded = true;
                    break;
                }
            }
            if (!alreadyAdded)
            {
                _extraRoots.Add(officialAssets);
                Console.WriteLine($"Found FNF_Official assets: {officialAssets}");
            }
        }
}
#endif
    }
    
    /// <summary>
    /// Try to locate the funkin.assets directory automatically.
    /// Public so FNFGame can share this without duplicating logic.
    /// </summary>
    public static string FindFunkinAssets()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        
        // Walk up from exe directory looking for funkin.assets
        string dir = baseDir;
        for (int i = 0; i < 6; i++)
        {
            string candidate = Path.Combine(dir, "funkin.assets");
            if (global::FNF_MonoGame.Engine.FsCI.DirectoryExists(candidate) && global::FNF_MonoGame.Engine.FsCI.DirectoryExists(Path.Combine(candidate, "shared")))
                return candidate;
            string parent = Path.GetDirectoryName(dir);
            if (parent == null || parent == dir) break;
            dir = parent;
        }
        
        return null;
    }

    /// <summary>
    /// Try to locate the official source checkout asset root (FNF_Official/assets).
    /// </summary>
    public static string FindOfficialAssets()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string dir = baseDir;

        for (int i = 0; i < 7; i++)
        {
            string candidate = Path.Combine(dir, "FNF_Official", "assets");
            if (global::FNF_MonoGame.Engine.FsCI.DirectoryExists(candidate) && global::FNF_MonoGame.Engine.FsCI.DirectoryExists(Path.Combine(candidate, "shared")))
                return candidate;

            string parent = Path.GetDirectoryName(dir);
            if (parent == null || parent == dir) break;
            dir = parent;
        }

        return null;
    }
    
    /// <summary>
    /// Resolve a relative asset path to a full filesystem path.
    /// Tries Content/ first, then maps to funkin.assets structure.
    /// Returns null if not found anywhere.
    /// </summary>
    // Negative cache: paths confirmed not to exist (avoids repeated File.Exists calls)
    private readonly HashSet<string> _missingPaths = new(StringComparer.OrdinalIgnoreCase);
    
    private readonly Dictionary<string, string> _rootModName = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Psych Paths.modFolders / Mods.directoriesWithFile: during a Psych mod song only the current mod, the
    /// runsGlobally mods and mods/ itself supply files. Other enabled mods' folders (added as extra roots for menus or
    /// earlier songs) are skipped: Tabi used VS Impostor's characters/bf.json (position 0,400 instead of Psych's 0,350).</summary>
    private bool IsForeignPsychModRoot(string root)
    {
        string cur = FNF_MonoGame.Engine.PsychEngine.PsychMods.CurrentModDirectory;
        if (string.IsNullOrEmpty(cur)) return false;
        if (!_rootModName.TryGetValue(root, out string name))
        {
            name = "";
            try
            {
                string modsBase = FNF_MonoGame.Engine.PsychEngine.PsychPaths.Mods();
                if (!string.IsNullOrEmpty(modsBase))
                {
                    string r = Path.GetFullPath(root).TrimEnd('\\', '/');
                    string parent = Path.GetDirectoryName(r);
                    if (parent != null && parent.Equals(Path.GetFullPath(modsBase).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                        name = Path.GetFileName(r);
                }
            }
            catch { name = ""; }
            _rootModName[root] = name;
        }
        if (name.Length == 0 || name.Equals(cur, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var g in FNF_MonoGame.Engine.PsychEngine.PsychMods.GetGlobalMods())
            if (string.Equals(g, name, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    public string ResolvePath(string relativePath)
    {
        // V-Slice (Polymod) mods overlay the base assets: a mod file replaces the base file (VSliceMods.cs).
        if (relativePath != null && VSliceMods.Any)
        {
            string vs = VSliceMods.Resolve(relativePath, ResolvePathBase);
            if (vs != null) return vs;
        }
        return ResolvePathBase(relativePath);
    }

    private string ResolvePathBase(string relativePath)
    {
        // Skip paths already known to be missing
        if (_missingPaths.Contains(relativePath))
            return null;
#if FNF_CROSSPLATFORM
        // OpenGL builds: Content/shaders/*.mgfx is DirectX bytecode -> use the GL build of the same shader.
        if (relativePath.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase) && relativePath.EndsWith(".mgfx", StringComparison.OrdinalIgnoreCase))
        {
            string gl = Path.Combine(GlShaderDir, relativePath.Substring(8));
            if (global::FNF_MonoGame.Engine.FsCI.FileExists(gl)) return gl;
        }
#endif
        
        // 1. Content directory (primary)
        string full = Path.Combine(_contentPath, relativePath);
        if (global::FNF_MonoGame.Engine.FsCI.FileExists(full)) return full;
#if XBOX_UWP
        // 1b. Xbox: an older Content uploaded to LocalState wins over the package, but files it lacks (e.g. newer
        // images/ui/prompts controller glyphs) still come from the package's own Content.
        string pkgContent = PackageContentFallback;
        if (pkgContent != null)
        {
            string pk = Path.Combine(pkgContent, relativePath);
            if (global::FNF_MonoGame.Engine.FsCI.FileExists(pk)) return pk;
        }
#endif
#if FNF_CROSSPLATFORM
        // Case-sensitive file systems (Linux/Android): data was authored on Windows.
        string fixedCase = PathCase.Fix(full);
        if (fixedCase != null) return fixedCase;
#endif
        
        // 2. Search PsychMods dynamically
        var activeMods = new List<string>();
        string currentMod = FNF_MonoGame.Engine.PsychEngine.PsychMods.CurrentModDirectory;
        if (!string.IsNullOrEmpty(currentMod))
        {
            string currentModPath = FNF_MonoGame.Engine.PsychEngine.PsychMods.GetModDirectory(currentMod);
            if (currentModPath != null) activeMods.Add(currentModPath);
        }
        
        foreach (var globalMod in FNF_MonoGame.Engine.PsychEngine.PsychMods.GetGlobalMods())
        {
            string globalModPath = FNF_MonoGame.Engine.PsychEngine.PsychMods.GetModDirectory(globalMod);
            if (globalModPath != null) activeMods.Add(globalModPath);
        }
        
        foreach (var modRoot in activeMods)
        {
            string direct = Path.Combine(modRoot, relativePath);
            if (global::FNF_MonoGame.Engine.FsCI.FileExists(direct)) return direct;
            
            string mapped = MapToFunkinAssets(modRoot, relativePath);
            if (mapped != null && global::FNF_MonoGame.Engine.FsCI.FileExists(mapped)) return mapped;
        }

        // 3. Search extra roots with path mapping
        foreach (var root in _extraRoots)
        {
            if (IsForeignPsychModRoot(root)) continue;
            // Direct path under root
            string direct = Path.Combine(root, relativePath);
            if (global::FNF_MonoGame.Engine.FsCI.FileExists(direct)) return direct;
            
            // Map game engine paths ? funkin.assets structure
            string mapped = MapToFunkinAssets(root, relativePath);
            if (mapped != null && global::FNF_MonoGame.Engine.FsCI.FileExists(mapped)) return mapped;
        }
        
        _missingPaths.Add(relativePath);
        return null;
    }
    
    // Negative cache for directories confirmed not to exist
    private readonly HashSet<string> _missingDirs = new(StringComparer.OrdinalIgnoreCase);
    
    /// <summary>
    /// Resolve a relative directory path.
    /// </summary>
    public string ResolveDirectory(string relativePath)
    {
        if (relativePath != null && VSliceMods.Any) { string vd = VSliceMods.ResolveDirectory(relativePath); if (vd != null) return vd; }
        if (_missingDirs.Contains(relativePath))
            return null;
        
        string full = Path.Combine(_contentPath, relativePath);
        if (global::FNF_MonoGame.Engine.FsCI.DirectoryExists(full)) return full;
#if FNF_CROSSPLATFORM
        string fixedDir = PathCase.Fix(full, directory: true);
        if (fixedDir != null) return fixedDir;
#endif
        
        // 2. Search PsychMods dynamically
        var activeMods = new List<string>();
        string currentMod = FNF_MonoGame.Engine.PsychEngine.PsychMods.CurrentModDirectory;
        if (!string.IsNullOrEmpty(currentMod))
        {
            string currentModPath = FNF_MonoGame.Engine.PsychEngine.PsychMods.GetModDirectory(currentMod);
            if (currentModPath != null) activeMods.Add(currentModPath);
        }
        
        foreach (var globalMod in FNF_MonoGame.Engine.PsychEngine.PsychMods.GetGlobalMods())
        {
            string globalModPath = FNF_MonoGame.Engine.PsychEngine.PsychMods.GetModDirectory(globalMod);
            if (globalModPath != null) activeMods.Add(globalModPath);
        }
        
        foreach (var modRoot in activeMods)
        {
            string direct = Path.Combine(modRoot, relativePath);
            if (global::FNF_MonoGame.Engine.FsCI.DirectoryExists(direct)) return direct;
            
            string mapped = MapDirToFunkinAssets(modRoot, relativePath);
            if (mapped != null && global::FNF_MonoGame.Engine.FsCI.DirectoryExists(mapped)) return mapped;
        }

        // 3. Search extra roots
        foreach (var root in _extraRoots)
        {
            if (IsForeignPsychModRoot(root)) continue;
            string direct = Path.Combine(root, relativePath);
            if (global::FNF_MonoGame.Engine.FsCI.DirectoryExists(direct)) return direct;
            
            string mapped = MapDirToFunkinAssets(root, relativePath);
            if (mapped != null && global::FNF_MonoGame.Engine.FsCI.DirectoryExists(mapped)) return mapped;
        }
        
        _missingDirs.Add(relativePath);
        return null;
    }
    
    /// <summary>
    /// Map a game-relative path to the funkin.assets directory structure.
    /// </summary>
    private static string MapToFunkinAssets(string root, string path)
    {
        // Normalize separators
        string norm = path.Replace('\\', '/');
        
        // data/characters/{name}.json ? preload/data/characters/{name}.json
        if (norm.StartsWith("data/"))
            return Path.Combine(root, "preload", norm);
        
        // game/characters/{name}/... ? shared/images/characters/{name}/...
        if (norm.StartsWith("game/characters/"))
        {
            string rest = norm["game/characters/".Length..];
            return Path.Combine(root, "shared", "images", "characters", rest);
        }
        
        // game/stages/{folder}/... ? try weekN/images/... and shared/images/...
        if (norm.StartsWith("game/stages/"))
        {
            string rest = norm["game/stages/".Length..];
            // Try shared first
            string shared = Path.Combine(root, "shared", "images", rest);
            if (global::FNF_MonoGame.Engine.FsCI.FileExists(shared)) return shared;
            // Try each week folder
            for (int w = 1; w <= 7; w++)
            {
                string weekPath = Path.Combine(root, $"week{w}", "images", rest);
                if (global::FNF_MonoGame.Engine.FsCI.FileExists(weekPath)) return weekPath;
            }
            string we1 = Path.Combine(root, "weekend1", "images", rest);
            if (global::FNF_MonoGame.Engine.FsCI.FileExists(we1)) return we1;
        }
        
        // game/skins/... ? shared/images/ui/...
        if (norm.StartsWith("game/skins/"))
        {
            string rest = norm["game/skins/".Length..];
            return Path.Combine(root, "shared", "images", "ui", rest);
        }
        
        // images/... ? shared/images/... or preload/images/...
        if (norm.StartsWith("images/"))
        {
            string shared = Path.Combine(root, "shared", norm);
            if (global::FNF_MonoGame.Engine.FsCI.FileExists(shared)) return shared;
            return Path.Combine(root, "preload", norm);
        }
        
        // songs/... ? songs/... (same path in funkin.assets)
        if (norm.StartsWith("songs/"))
            return Path.Combine(root, norm);
        
        // sounds/... ? shared/sounds/... or preload/sounds/...
        if (norm.StartsWith("sounds/"))
        {
            string shared = Path.Combine(root, "shared", norm);
            if (global::FNF_MonoGame.Engine.FsCI.FileExists(shared)) return shared;
            return Path.Combine(root, "preload", norm);
        }
        
        return null;
    }
    
    /// <summary>
    /// Map a game-relative directory path to the funkin.assets directory structure.
    /// </summary>
    private static string MapDirToFunkinAssets(string root, string path)
    {
        string norm = path.Replace('\\', '/');
        
        if (norm.StartsWith("data/"))
            return Path.Combine(root, "preload", norm);
        
        if (norm.StartsWith("game/characters/"))
        {
            string rest = norm["game/characters/".Length..];
            return Path.Combine(root, "shared", "images", "characters", rest);
        }
        
        if (norm.StartsWith("game/stages/"))
        {
            string rest = norm["game/stages/".Length..];
            string shared = Path.Combine(root, "shared", "images", rest);
            if (global::FNF_MonoGame.Engine.FsCI.DirectoryExists(shared)) return shared;
            for (int w = 1; w <= 7; w++)
            {
                string weekPath = Path.Combine(root, $"week{w}", "images", rest);
                if (global::FNF_MonoGame.Engine.FsCI.DirectoryExists(weekPath)) return weekPath;
            }
            string we1 = Path.Combine(root, "weekend1", "images", rest);
            if (global::FNF_MonoGame.Engine.FsCI.DirectoryExists(we1)) return we1;
        }
        
        if (norm.StartsWith("images/"))
        {
            string shared = Path.Combine(root, "shared", norm);
            if (global::FNF_MonoGame.Engine.FsCI.DirectoryExists(shared)) return shared;
            return Path.Combine(root, "preload", norm);
        }
        
        if (norm.StartsWith("songs/"))
            return Path.Combine(root, norm);
        
        return null;
    }
    
    public void LoadCommonAssets()
    {
        // Load fonts (required for all text rendering)
        LoadFont("fonts/vcr.ttf");
        // engine-only build before the game files are installed (GAME FILES screen): bundled OFL font instead of VCR
        if (!global::FNF_MonoGame.Engine.FsCI.FileExists(Path.Combine(_contentPath, "fonts/vcr.ttf"))) LoadFont("fonts/ui/Inconsolata-Bold.ttf");
        // 5by7 is the bitmap-ish font the original FNF uses for freeplay CapsuleText.
        LoadNamedFont("5by7", "fonts/5by7_b.ttf");
        LoadNamedFont("5by7", "fonts/5by7.ttf");
        // FlxText font "5by7" with bold=false / true resolves to the regular (dotted) / bold TTF separately.
        LoadNamedFont("5by7-regular", "fonts/5by7.ttf");
        LoadNamedFont("5by7-bold", "fonts/5by7_b.ttf");

        // NOTE: Do NOT bulk-load textures from menus/, game/ui/, etc. here.
        // Loading 200+ PNGs synchronously blocks the game loop for several seconds,
        // causing a frozen window on PC and a startup timeout (0x8027025a) on Xbox.
        // All textures are loaded on-demand via LoadTexture() which caches results.
        // Each scene loads its own spritesheets via SpriteSheet.Load() as needed.
    }
    
    public void LoadFont(string path)
    {
        string fullPath = Path.Combine(_contentPath, path);
        if (global::FNF_MonoGame.Engine.FsCI.FileExists(fullPath))
        {
            byte[] fontData = global::FNF_MonoGame.Engine.FsCI.ReadAllBytes(fullPath);
            _fontSystem.AddFont(fontData);
            Console.WriteLine($"Loaded font: {path}");
        }
        else
        {
            Console.WriteLine($"Font not found: {fullPath}");
        }
    }
    
    public SpriteFontBase GetFont(int size)
    {
        if (_fontCache.TryGetValue(size, out var cached))
            return cached;
        
        var font = _fontSystem.GetFont(size);
        _fontCache[size] = font;
        return font;
    }

    /// <summary>
    /// Add a secondary TTF to a named FontSystem so individual screens can use
    /// dedicated fonts (e.g. the freeplay "5by7" bitmap font).
    /// </summary>
    public void LoadNamedFont(string name, string path)
    {
        string fullPath = Path.Combine(_contentPath, path);
        if (!global::FNF_MonoGame.Engine.FsCI.FileExists(fullPath))
        {
            Console.WriteLine($"Named font not found: {fullPath}");
            return;
        }
        if (!_namedFontSystems.TryGetValue(name, out var system))
        {
            system = new FontSystem();
            _namedFontSystems[name] = system;
        }
        system.AddFont(global::FNF_MonoGame.Engine.FsCI.ReadAllBytes(fullPath));
        Console.WriteLine($"Loaded named font '{name}': {path}");
    }

    /// <summary>
    /// Get a SpriteFontBase for a previously registered named font, or null if not loaded.
    /// </summary>
    /// <summary>Named font at a fractional FontStash size (e.g. OpenFL em size * (ascent-descent)/unitsPerEm).</summary>
    public SpriteFontBase GetNamedFontF(string name, float size)
    {
        string key = name + "@f" + size.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (_namedFontCache.TryGetValue(key, out var cached)) return cached;
        if (!_namedFontSystems.TryGetValue(name, out var system)) return null;
        var font = system.GetFont(size);
        _namedFontCache[key] = font;
        return font;
    }

    public SpriteFontBase GetNamedFont(string name, int size)
    {
        string key = name + "@" + size;
        if (_namedFontCache.TryGetValue(key, out var cached))
            return cached;
        if (!_namedFontSystems.TryGetValue(name, out var system))
            return null;
        var font = system.GetFont(size);
        _namedFontCache[key] = font;
        return font;
    }
    
    internal static readonly bool AssetLog = Environment.GetEnvironmentVariable("FNF_ASSETLOG") == "1";
    /// <summary>Song load prefetch: decode this LoadTexture path on a worker thread (no-op when already cached).</summary>
    public bool PrefetchTexture(string path)
    {
        if (!TexturePrefetch.Enabled || string.IsNullOrEmpty(path) || _textures.ContainsKey(path)) return false;
        string fullPath = ResolvePath(path);
        if (fullPath == null && !path.EndsWith(".png")) fullPath = ResolvePath(path + ".png");
        if (fullPath == null) return false;
        TexturePrefetch.Request(_game.GraphicsDevice, fullPath);
        return true;
    }

    /// <summary>Song load prefetch for SpriteSheet.Load(basePath): the same file LoadCore would open
    /// (spritemap folder -> spritemap1.png, else basePath.png). False when nothing matches.</summary>
    public bool PrefetchSheet(string basePath)
    {
        if (!TexturePrefetch.Enabled || string.IsNullOrEmpty(basePath)) return false;
        if (_textures.ContainsKey(basePath + ".png")) return false; // LoadTexture cache already has it
        string png = null;
        string dir = ResolveDirectory(basePath);
        if (dir != null)
        {
            string sp = Path.Combine(dir, "spritemap1.png");
            if (global::FNF_MonoGame.Engine.FsCI.FileExists(sp) && global::FNF_MonoGame.Engine.FsCI.FileExists(Path.Combine(dir, "spritemap1.json"))) png = sp;
        }
        png ??= ResolvePath(basePath + ".png");
        if (png == null) return false;
        TexturePrefetch.Predict(png);
        if (!SpriteSheetTextureCache.Contains(png)) TexturePrefetch.Request(_game.GraphicsDevice, png);
        return true;
    }

    public Texture2D LoadTexture(string path)
    {
        _texGen[path] = Generation;
        if (_textures.TryGetValue(path, out var cached))
            return cached;
        
        // Try resolve with and without .png extension
        string fullPath = ResolvePath(path);
        if (fullPath == null && !path.EndsWith(".png"))
            fullPath = ResolvePath(path + ".png");
        
        if (fullPath == null)
        {
            return Pixel; // Return pixel as fallback
        }
        
        if (AssetLog) Console.WriteLine($"[ASSETLOAD] {fullPath}");
        var texture = TextureFromFile(_game.GraphicsDevice, fullPath);
        // Skip PremultiplyAlpha — GetData/SetData causes multi-second freezes.
        // Use BlendState.NonPremultiplied when drawing instead.
        _textures[path] = texture;
        return texture;
    }
    
    public void LoadTexturesFromFolder(string folder)
    {
        string fullPath = Path.Combine(_contentPath, folder);
        if (!global::FNF_MonoGame.Engine.FsCI.DirectoryExists(fullPath))
        {
            Console.WriteLine($"Folder not found: {fullPath}");
            return;
        }
        
        foreach (var file in global::FNF_MonoGame.Engine.FsCI.GetFiles(fullPath, "*.png", SearchOption.AllDirectories))
        {
            string relativePath = Path.GetRelativePath(_contentPath, file);
            LoadTexture(relativePath);
        }
    }
    
    public T LoadJson<T>(string path)
    {
        string fullPath = ResolvePath(path);
        if (fullPath == null && !path.EndsWith(".json"))
            fullPath = ResolvePath(path + ".json");
        
        if (fullPath == null)
        {
            return default;
        }
        
        try
        {
            string json = global::FNF_MonoGame.Engine.FsCI.ReadAllText(fullPath);
            return JsonConvert.DeserializeObject<T>(json);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"JSON parse error for '{fullPath}': {ex.Message}");
            return default;
        }
    }
    
    /// <summary>
    /// Get the controller button sprite texture for a given gamepad button.
    /// Sprites are loaded on first call and cached. Returns null if not found.
    /// </summary>
    public Texture2D GetButtonSprite(Microsoft.Xna.Framework.Input.Buttons btn)
    {
        string name = btn switch
        {
            Microsoft.Xna.Framework.Input.Buttons.A => "xbox_button_color_a",
            Microsoft.Xna.Framework.Input.Buttons.B => "xbox_button_color_b",
            Microsoft.Xna.Framework.Input.Buttons.X => "xbox_button_color_x",
            Microsoft.Xna.Framework.Input.Buttons.Y => "xbox_button_color_y",
            Microsoft.Xna.Framework.Input.Buttons.DPadUp => "xbox_dpad_up",
            Microsoft.Xna.Framework.Input.Buttons.DPadDown => "xbox_dpad_down",
            Microsoft.Xna.Framework.Input.Buttons.DPadLeft => "xbox_dpad_left",
            Microsoft.Xna.Framework.Input.Buttons.DPadRight => "xbox_dpad_right",
            Microsoft.Xna.Framework.Input.Buttons.LeftShoulder => "xbox_lb",
            Microsoft.Xna.Framework.Input.Buttons.RightShoulder => "xbox_rb",
            Microsoft.Xna.Framework.Input.Buttons.LeftTrigger => "xbox_lt",
            Microsoft.Xna.Framework.Input.Buttons.RightTrigger => "xbox_rt",
            Microsoft.Xna.Framework.Input.Buttons.Start => "xbox_button_start",
            Microsoft.Xna.Framework.Input.Buttons.Back => "xbox_button_back",
            Microsoft.Xna.Framework.Input.Buttons.LeftStick => "xbox_stick_l",
            _ => null
        };
        if (name == null) return null;
        var tex = LoadTexture($"game/ui/controller/{name}.png");
        return tex != Pixel ? tex : null;
    }

    /// <summary>
    /// Create a smooth anti-aliased filled circle texture.
    /// </summary>
    private static Texture2D CreateCircleTexture(GraphicsDevice gd, int diameter)
    {
        var tex = new Texture2D(gd, diameter, diameter);
        var data = new Color[diameter * diameter];
        float center = (diameter - 1) / 2f;
        float radius = diameter / 2f;

        for (int py = 0; py < diameter; py++)
        {
            for (int px = 0; px < diameter; px++)
            {
                float dx = px - center;
                float dy = py - center;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                // Smooth AA edge: 1.2px feather
                float aa = Math.Clamp(radius - dist, 0f, 1.2f) / 1.2f;
                if (aa <= 0) { data[py * diameter + px] = Color.Transparent; continue; }
                // Subtle 3D shading: lighter on top, darker on bottom
                float shade = 1.0f - dy / radius * 0.18f;
                // Slight highlight near top-left
                float highlight = Math.Max(0, 1f - (dist / radius)) * 0.08f;
                float normY = (dy + radius) / (radius * 2f);
                highlight *= (1f - normY);
                byte gray = (byte)Math.Clamp((int)(255 * (shade + highlight)), 180, 255);
                data[py * diameter + px] = new Color(gray, gray, gray, (byte)(aa * 255));
            }
        }
        tex.SetData(data);
        return tex;
    }

    /// <summary>
    /// Draw a high-quality controller button prompt (smooth circle + bold letter).
    /// Uses a pre-rendered anti-aliased circle texture for crisp rendering.
    /// </summary>
    private readonly Dictionary<string, Texture2D> _glyphCache = new();
    public void DrawButtonPrompt(SpriteBatch sb, Microsoft.Xna.Framework.Input.Buttons btn, int x, int y, int size = 28, float alpha = 0.9f)
    {
        // Prefer the readable Xbox glyph art (images/ui/prompts, see ButtonPrompts) when present
        string gname = ButtonPrompts.PadGlyph(btn);   // xbox_* or ps_* (ControllerIcons)
        if (!_glyphCache.TryGetValue(gname, out var glyph))
        {
            glyph = LoadTexture("images/ui/prompts/" + gname + ".png");
            if (glyph == Pixel) glyph = null;
            _glyphCache[gname] = glyph;
        }
        if (glyph != null) { sb.Draw(glyph, new Rectangle(x, y, size, size), new Color(Color.White, alpha)); return; }
        Color bgColor;
        string label;
        switch (btn)
        {
            case Microsoft.Xna.Framework.Input.Buttons.A:
                bgColor = new Color(20, 160, 20); label = "A"; break;
            case Microsoft.Xna.Framework.Input.Buttons.B:
                bgColor = new Color(210, 40, 40); label = "B"; break;
            case Microsoft.Xna.Framework.Input.Buttons.X:
                bgColor = new Color(30, 100, 210); label = "X"; break;
            case Microsoft.Xna.Framework.Input.Buttons.Y:
                bgColor = new Color(210, 190, 20); label = "Y"; break;
            case Microsoft.Xna.Framework.Input.Buttons.Start:
                bgColor = new Color(90, 90, 100); label = "\u2261"; break;
            case Microsoft.Xna.Framework.Input.Buttons.Back:
                bgColor = new Color(90, 90, 100); label = "\u25C1"; break;
            case Microsoft.Xna.Framework.Input.Buttons.LeftShoulder:
                bgColor = new Color(70, 70, 80); label = "LB"; break;
            case Microsoft.Xna.Framework.Input.Buttons.RightShoulder:
                bgColor = new Color(70, 70, 80); label = "RB"; break;
            case Microsoft.Xna.Framework.Input.Buttons.LeftTrigger:
                bgColor = new Color(70, 70, 80); label = "LT"; break;
            case Microsoft.Xna.Framework.Input.Buttons.RightTrigger:
                bgColor = new Color(70, 70, 80); label = "RT"; break;
            case Microsoft.Xna.Framework.Input.Buttons.DPadUp:
                bgColor = new Color(70, 70, 80); label = "\u25B2"; break;
            case Microsoft.Xna.Framework.Input.Buttons.DPadDown:
                bgColor = new Color(70, 70, 80); label = "\u25BC"; break;
            case Microsoft.Xna.Framework.Input.Buttons.DPadLeft:
                bgColor = new Color(70, 70, 80); label = "\u25C0"; break;
            case Microsoft.Xna.Framework.Input.Buttons.DPadRight:
                bgColor = new Color(70, 70, 80); label = "\u25B6"; break;
            default:
                bgColor = new Color(70, 70, 80); label = btn.ToString()[..1]; break;
        }

        // Drop shadow (offset circle in dark)
        if (_circleTexture != null)
        {
            sb.Draw(_circleTexture, new Rectangle(x + 2, y + 2, size, size),
                Color.Black * (alpha * 0.35f));
            // Main circle tinted to button color
            sb.Draw(_circleTexture, new Rectangle(x, y, size, size),
                bgColor * alpha);
        }

        // Centered letter
        int cx = x + size / 2;
        int cy = y + size / 2;
        int fontSize = label.Length <= 1 ? (int)(size * 0.52f) : (int)(size * 0.36f);
        var font = GetFont(Math.Max(10, fontSize));
        if (font != null)
        {
            var textSize = font.MeasureString(label);
            font.DrawText(sb, label,
                new Vector2(cx - textSize.X / 2 + 1, cy - textSize.Y / 2 + 1),
                Color.Black * (alpha * 0.6f));
            font.DrawText(sb, label,
                new Vector2(cx - textSize.X / 2, cy - textSize.Y / 2),
                Color.White * alpha);
        }
    }

    /// <summary>
    /// Draw a controller button receptor using the actual Xbox button PNG sprites.
    /// Renders the pre-made button texture with glow effects on press/confirm.
    /// </summary>
    public void DrawButtonReceptor(SpriteBatch sb, Microsoft.Xna.Framework.Input.Buttons btn,
        int x, int y, int size, bool pressed, bool confirm, float alpha = 1f)
    {
        // Load the matching Xbox button texture
        string texPath = btn switch
        {
            Microsoft.Xna.Framework.Input.Buttons.X => "game/ui/controller/xbox_button_color_x.png",
            Microsoft.Xna.Framework.Input.Buttons.A => "game/ui/controller/xbox_button_color_a.png",
            Microsoft.Xna.Framework.Input.Buttons.Y => "game/ui/controller/xbox_button_color_y.png",
            Microsoft.Xna.Framework.Input.Buttons.B => "game/ui/controller/xbox_button_color_b.png",
            _ => null
        };

        var btnTex = texPath != null ? LoadTexture(texPath) : null;
        if (btnTex != null && btnTex != Pixel)
        {
            if (pressed || confirm)
            {
                // Glow ring behind button when pressed/confirmed
                var (glowColor, _) = GetButtonInfo(btn);
                int glowSize = size + 12;
                int gx = x + size / 2 - glowSize / 2;
                int gy = y + size / 2 - glowSize / 2;
                if (_circleTexture != null)
                {
                    sb.Draw(_circleTexture, new Rectangle(gx, gy, glowSize, glowSize),
                        glowColor * (alpha * 0.6f));
                }
                // Draw button slightly smaller when pressed (squish effect)
                int shrink = pressed ? 6 : 0;
                sb.Draw(btnTex,
                    new Rectangle(x + shrink / 2, y + shrink / 2, size - shrink, size - shrink),
                    Color.White * alpha);
            }
            else
            {
                // Static: draw button texture at normal size
                sb.Draw(btnTex, new Rectangle(x, y, size, size), Color.White * (alpha * 0.9f));
            }
        }
        else
        {
            // Fallback: draw colored circle with BLACK letter text
            var (bgColor, label) = GetButtonInfo(btn);
            if (_circleTexture != null)
            {
                // Black outline
                sb.Draw(_circleTexture, new Rectangle(x - 2, y - 2, size + 4, size + 4),
                    Color.Black * (alpha * 0.9f));
                Color drawColor = (pressed || confirm)
                    ? new Color(Math.Min(255, bgColor.R + 60), Math.Min(255, bgColor.G + 60), Math.Min(255, bgColor.B + 60))
                    : bgColor;
                int shrink = pressed ? 4 : 0;
                sb.Draw(_circleTexture,
                    new Rectangle(x + shrink / 2, y + shrink / 2, size - shrink, size - shrink),
                    drawColor * alpha);
            }
            // Black letter
            int cx = x + size / 2;
            int cy = y + size / 2;
            int fontSize = Math.Max(12, (int)(size * 0.5f));
            var font = GetFont(fontSize);
            if (font != null)
            {
                var textSize = font.MeasureString(label);
                font.DrawText(sb, label,
                    new Vector2(cx - textSize.X / 2, cy - textSize.Y / 2),
                    Color.Black * alpha);
            }
        }
    }

    /// <summary>
    /// Get the Xbox button color and label for a given button.
    /// Used for controller button receptors and hold note coloring.
    /// </summary>
    public static (Color color, string label) GetButtonInfo(Microsoft.Xna.Framework.Input.Buttons btn)
    {
        return btn switch
        {
            Microsoft.Xna.Framework.Input.Buttons.X => (new Color(30, 110, 220), "X"),    // Blue
            Microsoft.Xna.Framework.Input.Buttons.A => (new Color(20, 170, 20), "A"),     // Green
            Microsoft.Xna.Framework.Input.Buttons.Y => (new Color(220, 200, 20), "Y"),    // Yellow
            Microsoft.Xna.Framework.Input.Buttons.B => (new Color(220, 40, 40), "B"),     // Red
            _ => (new Color(90, 90, 100), btn.ToString()[..1])
        };
    }

    public void Dispose()
    {
        Pixel?.Dispose();
        _circleTexture?.Dispose();
        _fontSystem?.Dispose();
        _fontCache.Clear();
        foreach (var tex in _textures.Values)
            tex?.Dispose();
        foreach (var snd in _sounds.Values)
            snd?.Dispose();
        _textures.Clear();
        _sounds.Clear();
    }
}
