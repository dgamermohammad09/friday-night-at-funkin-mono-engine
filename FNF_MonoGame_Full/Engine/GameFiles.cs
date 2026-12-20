using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace FNF_MonoGame.Engine;

/// <summary>
/// Engine-only builds (PC / Linux, no Friday Night Funkin' art or music in the download): Content/_store/manifest.txt lists
/// every official file the port needs (same manifest as the Microsoft Store build, which uses this installer too).
/// The GAME FILES screen (Scenes/GameFilesScene.cs) installs them into Content from one of two sources:
///   - The Funkin' Crew's GitHub (raw.githubusercontent.com, pinned funkin.assets commit), or
///   - a copy on this computer: an official game build (zip or folder, itch.io / Newgrounds / GitHub release, its
///     assets/ folder) or a funkin.assets zip / folder. Files the copy doesn't have (a few files from other commits)
///     are downloaded from GitHub.
/// Then the port's repacked sprite sheets are rebuilt from the official images (Content/_store/recipes).
/// </summary>
public static class GameFiles
{
#if XBOX_UWP
    /// <summary>UWP / Xbox (Microsoft Store build): the package folder is read-only, so the game files are installed into
    /// LocalState\Content (AssetManager.ContentRoot once it has data); the file list (_store) ships inside the package.</summary>
    public static string ContentDir => Path.Combine(AssetManager.GameRoot, "Content");
    public static string PackageContentDir => Path.Combine(Windows.ApplicationModel.Package.Current.InstalledLocation.Path, "Content");
    public static string StoreDir => Path.Combine(PackageContentDir, "_store");
#else
    public static string ContentDir => Path.Combine(AppContext.BaseDirectory, "Content");
    public static string StoreDir => Path.Combine(ContentDir, "_store");
#endif
    public static string ManifestPath => Path.Combine(StoreDir, "manifest.txt");
    private static string MarkerPath => Path.Combine(ContentDir, "_store", "installed.txt");

    /// <summary>This download ships without the FNF game files (engine-only build; UWP: the Microsoft Store build).</summary>
    public static bool IsEngineOnly => File.Exists(ManifestPath);

    public static string ManifestVersion
    {
        get { try { foreach (var l in File.ReadLines(ManifestPath)) if (l.StartsWith("V\t")) return l.Substring(2).Trim(); } catch { } return null; }
    }

    /// <summary>Engine-only build whose game files are not installed yet (or were installed for an older manifest).</summary>
    public static bool NeedsSetup
    {
        get
        {
            if (Environment.GetEnvironmentVariable("FNF_DEV_GAMEFILES") == "1") return true;
            if (!IsEngineOnly) return false;
            try
            {
#if XBOX_UWP
                // installed by the older Store installer (one file at a time from GitHub): same files, keep them
                string old = Path.Combine(AssetManager.GameRoot, "store_content_version.txt");
                if (!File.Exists(MarkerPath) && File.Exists(old) && File.ReadAllText(old).Trim() == ManifestVersion && Directory.Exists(Path.Combine(ContentDir, "data"))) return false;
#endif
                return !File.Exists(MarkerPath) || File.ReadAllLines(MarkerPath)[0].Trim() != ManifestVersion;   // line 1 = version, line 2 = source
            }
            catch { return true; }
        }
    }

    public static void MarkInstalled(string how)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(MarkerPath));
        File.WriteAllText(MarkerPath, ManifestVersion + "\n" + how + "\n");
    }

    /// <summary>Lower-case hex (Convert.ToHexString is missing on UWP / .NET Native).</summary>
    internal static string Hex(byte[] b)
    {
        var c = new char[b.Length * 2];
        for (int i = 0; i < b.Length; i++) { c[i * 2] = "0123456789abcdef"[b[i] >> 4]; c[i * 2 + 1] = "0123456789abcdef"[b[i] & 15]; }
        return new string(c);
    }

    // ------------------------------------------------------------------ local copies
    /// <summary>A copy of the official files on this computer: a folder (or a file inside it, like Funkin.exe) or an archive.
    /// Paths are funkin.assets paths ("preload/images/x.png").</summary>
    public abstract class Source : IDisposable
    {
        public string Description;
        public abstract bool Has(string repoPath);
        public abstract void CopyTo(string repoPath, string dest);
        public virtual void Dispose() { }

        /// <summary>Opens <paramref name="path"/> as a game copy, or returns null with <paramref name="error"/> set.</summary>
        public static Source Open(string path, out string error) => Open(path, out error, false);

        /// <summary><paramref name="loose"/> (custom packs): a folder with any of the game's library folders (images,
        /// shared, songs, music, data, ...) is accepted, even without the rest of the game.</summary>
        public static Source Open(string path, out string error, bool loose)
        {
            error = null;
            try
            {
                if (string.IsNullOrWhiteSpace(path)) { error = "Nothing was picked."; return null; }
                path = path.Trim().Trim('"');
                if (File.Exists(path))
                {
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    if (ext == ".zip")
                    {
                        var z = ZipSource.TryOpen(path, loose);
                        if (z != null) return z;
                        error = "That zip doesn't contain Friday Night Funkin's game files."; return null;
                    }
                    if (ext is ".7z" or ".rar" or ".tar" or ".gz" or ".tgz" or ".xz")
                    {
                        // GameBanana packs are often .7z / .rar: unpack next to the archive, then read the folder
                        string dir = Unpack(path, out error);
                        if (dir == null) return null;
                        path = dir;
                    }
                    else
                        path = Path.GetDirectoryName(path);   // Funkin.exe / any file inside the copy -> its folder
                }
                if (Directory.Exists(path))
                {
                    string root = FindRoot(path, 0) ?? FindRootUp(path) ?? (loose ? FindLooseRoot(path, 0) : null);
                    if (root != null) return new FolderSource(root);
                    error = "No Friday Night Funkin' game files were found in that folder."; return null;
                }
                error = "That file or folder doesn't exist."; return null;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        /// <summary>File names of every official game file (manifest), to tell a reskin (same names) from a mod (new files).</summary>
        public static HashSet<string> GameFileNames()
        {
            var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { foreach (var l in File.ReadLines(ManifestPath)) { var f = l.Split('\t'); if (f.Length >= 3 && f[0] == "Z") s.Add(Path.GetFileName(f[2])); } } catch { }
            return s;
        }

        /// <summary>Unpacks any archive (zip / 7z / rar / tar) to "&lt;name&gt;_unpacked" next to it (once); null + error on failure.</summary>
        public static string Unpack(string archive, out string error)
        {
            error = null;
            string dir = Path.Combine(Path.GetDirectoryName(archive), Path.GetFileNameWithoutExtension(archive) + "_unpacked");
            try
            {
                if (Directory.Exists(dir)) return dir;
                string tmp = dir + ".tmp";
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);
                using (var a = SharpCompress.Archives.ArchiveFactory.OpenArchive(archive))
                    foreach (var e in a.Entries)
                        if (!e.IsDirectory)
                            SharpCompress.Archives.IArchiveEntryExtensions.WriteToDirectory(e, tmp, new SharpCompress.Common.ExtractionOptions { ExtractFullPath = true, Overwrite = true });
                Directory.Move(tmp, dir);
                Console.WriteLine("[GAMEFILES] unpacked " + archive + " -> " + dir);
                return dir;
            }
            catch (Exception ex) { error = "Couldn't unpack that archive (" + ex.Message + ")."; return null; }
        }

        /// <summary>
        /// Old-style reskin packs are just loose files (BOYFRIEND.png, iconGrid.png, ...) that players used to copy over the game's
        /// files by name. Each file is matched by name to the game's files (manifest) and put at that path in "&lt;dir&gt;_mapped"
        /// (preload/... shared/... like funkin.assets) so ADD ON TOP can use it. An image only replaces one with the same size,
        /// unless its .xml / .txt frame list comes with it: an old sprite sheet in a new layout would show the wrong frames.
        /// </summary>
        public static string MapLoosePack(string dir, out int matched)
        {
            matched = 0;
            var byName = new Dictionary<string, List<(string Content, string Repo)>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var l in File.ReadLines(ManifestPath))
                {
                    var f = l.Split('\t');
                    if (f.Length < 3 || f[0] != "Z") continue;
                    string n = Path.GetFileName(f[2]);
                    if (!byName.TryGetValue(n, out var list)) byName[n] = list = new();
                    list.Add((f[1], f[2]));
                }
            }
            catch { return null; }
            string outDir = dir.TrimEnd('\\', '/') + "_mapped";
            try { if (Directory.Exists(outDir)) Directory.Delete(outDir, true); } catch { }
            var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
            var names = new HashSet<string>(files.Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                string n = Path.GetFileName(file);
                if (!byName.TryGetValue(n, out var targets)) continue;
                bool img = n.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
                bool withFrames = names.Contains(Path.ChangeExtension(n, ".xml")) || names.Contains(Path.ChangeExtension(n, ".txt"));
                foreach (var t in targets)
                {
                    if (img && !withFrames && !SameLayout(File.ReadAllBytes(file), Path.Combine(ContentDir, t.Content.Replace('/', Path.DirectorySeparatorChar)))) continue;
                    string to = Path.Combine(outDir, t.Repo.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    File.Copy(file, to, true);
                    matched++;
                }
            }
            if (matched == 0) return null;
            Directory.CreateDirectory(Path.Combine(outDir, "preload")); Directory.CreateDirectory(Path.Combine(outDir, "shared"));
            Console.WriteLine($"[GAMEFILES] loose pack {dir}: {matched} files matched the game's files");
            return outDir;
        }

        /// <summary>Same canvas size and mostly the same drawn areas (alpha mask overlap >= 60 %): a reskin of the same
        /// sprite sheet layout, so the original frame list (.xml) still fits it.</summary>
        internal static bool SameLayout(byte[] png, string otherPath)
        {
            try { return File.Exists(otherPath) && SameLayout(png, File.ReadAllBytes(otherPath)); } catch { return false; }
        }

        internal static bool SameLayout(byte[] a, byte[] b)
        {
            try
            {
                var sa = PngSize(a); var sb = PngSize(b);
                if (sa == null || sa != sb) return false;
                bool[] ma = Mask(a), mb = Mask(b);
                int both = 0, any = 0;
                for (int i = 0; i < ma.Length; i++) { if (ma[i] && mb[i]) both++; if (ma[i] || mb[i]) any++; }
                return any == 0 || both / (double)any >= 0.6;
            }
            catch { return false; }
        }

        private static bool[] Mask(byte[] png)
        {
            const int W = 256, H = 128;
            var im = StbImageSharp.ImageResult.FromMemory(png, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            var m = new bool[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    // any opaque pixel in this cell
                    int x0 = x * im.Width / W, x1 = Math.Max(x0 + 1, (x + 1) * im.Width / W), y0 = y * im.Height / H, y1 = Math.Max(y0 + 1, (y + 1) * im.Height / H);
                    bool on = false;
                    for (int yy = y0; yy < y1 && !on; yy += 2)
                        for (int xx = x0; xx < x1; xx += 2)
                            if (im.Data[(yy * im.Width + xx) * 4 + 3] > 20) { on = true; break; }
                    m[y * W + x] = on;
                }
            return m;
        }

        private static (int, int)? PngSize(byte[] h)
        {
            if (h.Length < 24 || h[1] != (byte)'P' || h[2] != (byte)'N' || h[3] != (byte)'G') return null;
            return ((h[16] << 24) | (h[17] << 16) | (h[18] << 8) | h[19], (h[20] << 24) | (h[21] << 16) | (h[22] << 8) | h[23]);
        }

        // ---------------------------------------------------------------- old (pre-0.5) reskins
        /// <summary>Sprite sheets characters used before V-Slice moved them to Animate atlases (funkin.assets for 0.4.1),
        /// and the character ids that used them.</summary>
        private static readonly Dictionary<string, string[]> LegacySheets = new(StringComparer.OrdinalIgnoreCase)
        {
            ["BOYFRIEND"] = new[] { "bf" }, ["GF_assets"] = new[] { "gf" }, ["daddyDearest"] = new[] { "dad" }, ["DADDY_DEAREST"] = new[] { "dad" },
            ["Monster_Assets"] = new[] { "monster" }, ["momCar"] = new[] { "mom-car" }, ["mom_dad_christmas_assets"] = new[] { "parents-christmas" },
            ["gfChristmas"] = new[] { "gf-christmas" }, ["monsterChristmas"] = new[] { "monster-christmas" }, ["gfCar"] = new[] { "gf-car" },
            ["bfCar"] = new[] { "bf-car" }, ["Nene"] = new[] { "nene" }, ["picoSpeaker"] = new[] { "pico-speaker" }, ["tankmanCaptain"] = new[] { "tankman" },
        };
        private const string LegacyCommit = "2e1594ee4c04c7148628bae471bdd061c9deb6b7";   // funkin.assets for 0.4.1 (last version with these sheets)

        /// <summary>
        /// Old reskins replace a character's sprite sheet (BOYFRIEND.png + .xml), but 0.8 draws most characters from Animate atlases,
        /// so the new sheet would never be used. For each such sheet in the pack this writes (content paths, into
        /// <paramref name="outDir"/>) the sheet + its frame list (the pack's own .xml, else the official one when the layout matches)
        /// and the character's sprite-sheet definition from that version (data/characters/&lt;id&gt;.json), so the reskin shows.
        /// </summary>
        public static int LegacyReskin(string packDir, string outDir)
        {
            int n = 0;
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.Add("User-Agent", "FNF-MonoGame-Engine");
            byte[] Raw(string p) { try { return http.GetByteArrayAsync($"https://raw.githubusercontent.com/FunkinCrew/funkin.assets/{LegacyCommit}/{p}").GetAwaiter().GetResult(); } catch { return null; } }
            string[] files;
            try { files = Directory.GetFiles(packDir, "*.png", SearchOption.AllDirectories); } catch { return 0; }
            foreach (var png in files)
            {
                string name = Path.GetFileNameWithoutExtension(png);
                if (!LegacySheets.TryGetValue(name, out var ids)) continue;
                string official = name.Equals("DADDY_DEAREST", StringComparison.OrdinalIgnoreCase) ? "daddyDearest" : name;
                byte[] img = File.ReadAllBytes(png), xml = null;
                string xmlPath = Directory.GetFiles(Path.GetDirectoryName(png), "*.xml").FirstOrDefault(x => Path.GetFileNameWithoutExtension(x).Equals(name, StringComparison.OrdinalIgnoreCase));
                if (xmlPath != null) xml = File.ReadAllBytes(xmlPath);
                else
                {
                    var off = Raw($"shared/images/characters/{official}.png");
                    if (off == null || !SameLayout(img, off)) { Console.WriteLine($"[GAMEFILES] old reskin {name}.png: no frame list and a different layout, skipped"); continue; }
                    xml = Raw($"shared/images/characters/{official}.xml");
                    if (xml == null) continue;
                }
                foreach (var id in ids)
                {
                    var js = Raw($"preload/data/characters/{id}.json");
                    if (js == null) continue;
                    var o = Newtonsoft.Json.Linq.JObject.Parse(System.Text.Encoding.UTF8.GetString(js));
                    string oldAsset = (string)o["assetPath"];
                    o["assetPath"] = "characters/" + official;
                    if (o["animations"] is Newtonsoft.Json.Linq.JArray anims)
                        foreach (var a in anims.ToList())
                        {
                            string ap = (string)a["assetPath"];
                            if (ap == null) continue;
                            if (ap.Equals(oldAsset, StringComparison.OrdinalIgnoreCase)) { a["assetPath"] = "characters/" + official; continue; }
                            string sheet = Path.GetFileName(ap.IndexOf(':') >= 0 ? ap.Substring(ap.IndexOf(':') + 1) : ap);
                            if (!File.Exists(Path.Combine(ContentDir, "game", "characters", sheet + ".png"))) a.Remove();   // e.g. BFCheer: not in 0.8
                        }
                    string jp = Path.Combine(outDir, "data", "characters", id + ".json");
                    Directory.CreateDirectory(Path.GetDirectoryName(jp));
                    File.WriteAllText(jp, o.ToString());
                    n++;
                }
                foreach (var lib in new[] { "game", "images" })
                {
                    string d = Path.Combine(outDir, lib, "characters");
                    Directory.CreateDirectory(d);
                    File.WriteAllBytes(Path.Combine(d, official + ".png"), img);
                    File.WriteAllBytes(Path.Combine(d, official + ".xml"), xml);
                }
                n++;
                Console.WriteLine($"[GAMEFILES] old reskin {name}.png -> characters {string.Join(", ", ids)} use the sprite sheet");
            }
            return n;
        }

        private static (int, int)? PngSize(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                var h = new byte[24];
                if (fs.Read(h, 0, 24) < 24 || h[1] != (byte)'P' || h[2] != (byte)'N' || h[3] != (byte)'G') return null;
                return ((h[16] << 24) | (h[17] << 16) | (h[18] << 8) | h[19], (h[20] << 24) | (h[21] << 16) | (h[22] << 8) | h[23]);
            }
            catch { return null; }
        }

        /// <summary>Folder that has "shared" plus "preload" (funkin.assets repo) or the preload library's own folders
        /// (an exported game's assets/ folder: preload is flattened into it).</summary>
        private static string FindRoot(string dir, int depth)
        {
            if (IsRoot(dir)) return dir;
            if (depth >= 5) return null;
            string[] subs;
            try { subs = Directory.GetDirectories(dir); } catch { return null; }
            // likely places first: assets/, Contents/Resources/assets (Mac .app), then everything else
            foreach (var s in subs.OrderBy(s => Path.GetFileName(s).ToLowerInvariant() switch { "assets" => 0, "contents" => 1, "resources" => 1, _ => 2 }))
            {
                string name = Path.GetFileName(s).ToLowerInvariant();
                if (name is "mods" or "manifest" or "lib" or "plugins" or "logs") continue;
                var r = FindRoot(s, depth + 1);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>Picked a file deep inside the assets folder: walk up until the root is found.</summary>
        private static string FindRootUp(string dir)
        {
            for (var d = new DirectoryInfo(dir); d != null; d = d.Parent) if (IsRoot(d.FullName)) return d.FullName;
            return null;
        }

        private static readonly string[] LibraryDirs = { "preload", "shared", "images", "songs", "music", "sounds", "data", "fonts", "videos",
            "week1", "week2", "week3", "week4", "week5", "week6", "week7", "weekend1" };

        /// <summary>Custom pack: the first folder (breadth-first, 4 levels) that has one of the game's library folders.</summary>
        private static string FindLooseRoot(string dir, int depth)
        {
            foreach (var l in LibraryDirs) if (FsCI.DirectoryExists(Path.Combine(dir, l))) return dir;
            if (depth >= 4) return null;
            try { foreach (var s in Directory.GetDirectories(dir)) { var r = FindLooseRoot(s, depth + 1); if (r != null) return r; } } catch { }
            return null;
        }

        internal static bool IsLooseName(string seg) => System.Array.IndexOf(LibraryDirs, seg.ToLowerInvariant()) >= 0;

        internal static bool IsRoot(string d) => FsCI.DirectoryExists(Path.Combine(d, "shared"))
            && (FsCI.DirectoryExists(Path.Combine(d, "preload")) || (FsCI.DirectoryExists(Path.Combine(d, "data")) && FsCI.DirectoryExists(Path.Combine(d, "images"))));

        /// <summary>funkin.assets path -> path in a copy: exported builds keep the preload library at the assets root.</summary>
        internal static string Map(string repoPath, bool flat) =>
            flat && repoPath.StartsWith("preload/", StringComparison.OrdinalIgnoreCase) ? repoPath.Substring(8) : repoPath;
    }

    private sealed class FolderSource : Source
    {
        private readonly string _root;
        private readonly bool _flat;
        public FolderSource(string root) { _root = root; Description = root; _flat = !FsCI.DirectoryExists(Path.Combine(root, "preload")); }
        private string P(string repoPath) => Path.Combine(_root, Map(repoPath, _flat).Replace('/', Path.DirectorySeparatorChar));
        public override bool Has(string repoPath) => FsCI.FileExists(P(repoPath));
        public override void CopyTo(string repoPath, string dest)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Copy(FsCI.Fix(P(repoPath)), dest, true);
        }
    }

    private sealed class ZipSource : Source
    {
        private readonly ZipArchive _zip;
        private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly bool _flat;
        private ZipSource(ZipArchive z, string prefix, string path, bool flat)
        {
            _zip = z; Description = path; _flat = flat;
            foreach (var e in z.Entries)
                if (e.FullName.Replace('\\', '/').StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    _entries[e.FullName.Replace('\\', '/').Substring(prefix.Length)] = e;
        }

        public static ZipSource TryOpen(string path, bool loose = false)
        {
            var z = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read);   // (ZipFile isn't on every platform: UWP)
            var names = new HashSet<string>(z.Entries.Select(e => e.FullName.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase);
            // funkin.assets zip: <prefix>preload/ + <prefix>shared/; exported game: <prefix>shared/ + <prefix>data/ + <prefix>images/
            foreach (var n in names)
            {
                int i = n.IndexOf("shared/", StringComparison.OrdinalIgnoreCase);
                if (i < 0 || (i > 0 && n[i - 1] != '/')) continue;
                string prefix = n.Substring(0, i);
                bool Has(string d) => names.Any(x => x.StartsWith(prefix + d, StringComparison.OrdinalIgnoreCase));
                if (Has("preload/")) return new ZipSource(z, prefix, path, false);
                if (Has("data/") && Has("images/")) return new ZipSource(z, prefix, path, true);
            }
            if (loose)   // custom pack: the shortest prefix in front of any library folder
            {
                string best = null;
                foreach (var n in names)
                {
                    var parts = n.Split('/');
                    for (int i = 0; i < parts.Length - 1; i++)
                        if (Source.IsLooseName(parts[i]))
                        {
                            string prefix = string.Join("/", parts, 0, i) + (i > 0 ? "/" : "");
                            if (best == null || prefix.Length < best.Length) best = prefix;
                            break;
                        }
                }
                if (best != null) return new ZipSource(z, best, path, !names.Any(x => x.StartsWith(best + "preload/", StringComparison.OrdinalIgnoreCase)));
            }
            z.Dispose();
            return null;
        }

        public override bool Has(string repoPath) => _entries.ContainsKey(Map(repoPath, _flat));
        public override void CopyTo(string repoPath, string dest)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            using var s = _entries[Map(repoPath, _flat)].Open();
            using var d = File.Create(dest);
            s.CopyTo(d);
        }
        public override void Dispose() => _zip.Dispose();
    }

    /// <summary>Official game copies in the usual places (Downloads, Desktop, the itch app folder), newest first.</summary>
    public static List<string> FindLocalCopies()
    {
        var found = new List<(string Path, DateTime Time)>();
        var dirs = new List<string>();
#if XBOX_UWP
        dirs.Add(AssetManager.GameRoot);   // the app's own folder (a zip uploaded with the Xbox Device Portal / a picked copy)
#else
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        dirs.Add(Path.Combine(home, "Downloads"));
        dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "itch", "apps"));
#endif
        foreach (var d in dirs.Distinct())
        {
            try
            {
                if (!Directory.Exists(d)) continue;
                foreach (var f in Directory.GetFiles(d, "*.zip"))
                {
                    string n = Path.GetFileName(f).ToLowerInvariant();
                    if (n.Contains("funkin") || n.StartsWith("fnf")) found.Add((f, File.GetLastWriteTime(f)));
                }
                foreach (var sub in Directory.GetDirectories(d))
                {
                    string n = Path.GetFileName(sub).ToLowerInvariant();
                    if (!(n.Contains("funkin") || n.StartsWith("fnf"))) continue;
                    if (Path.GetFullPath(sub).TrimEnd('\\', '/').Equals(Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var c in new[] { Path.Combine(sub, "assets"), sub })
                        if (Source.IsRoot(c)) { found.Add((sub, Directory.GetLastWriteTime(sub))); break; }
                }
            }
            catch { }
        }
        return found.OrderByDescending(f => f.Time).Select(f => f.Path).ToList();
    }

    // ------------------------------------------------------------------ installer
    public enum InstallKind { Official, Replace, Overlay }

    public sealed class Installer
    {
        public volatile string Status = "Preparing...";
        public volatile float Progress;
        public volatile string Error;
        public volatile bool Done;
        public int FromCopy, FromGitHub, Mismatch;

        private Source _source;            // null = everything from GitHub (or the official zip when FastZip)
        private readonly Dictionary<string, string> _md5 = new(StringComparer.Ordinal);   // repo path -> v0.8.1 md5 (H lines)
        private string _fetchedZip;

        /// <summary>Option 1: first download the official game zip in one piece (itch.io, then the GitHub release) and
        /// install from it; only files that differ from v0.8.1 (hash check) or are missing come from GitHub one by one.</summary>
        public bool FastZip;
        private readonly InstallKind _kind;
        private readonly string _content = ContentDir, _work;
        private readonly CancellationTokenSource _cancel = new();
        private string _version, _commit;
        private readonly List<string[]> _zip = new(), _raw = new(), _recipes = new(), _meta = new(), _grey = new();

        /// <summary>Overlay only: extra files (content paths) added with the pack, e.g. old reskins' character definitions.</summary>
        public string ExtraDir;

        public Installer(Source source, InstallKind kind = InstallKind.Official)
        {
            _source = source; _kind = kind;
            _work = Path.Combine(_content, "_store", "_work");
            foreach (var line in File.ReadAllLines(ManifestPath))
            {
                var f = line.Split('\t');
                if (f.Length < 2) continue;
                switch (f[0])
                {
                    case "V": _version = f[1]; break;
                    case "X": _commit = f[1].Substring(f[1].IndexOf('-') + 1).TrimEnd('/'); break;
                    case "Z": _zip.Add(f); break;
                    case "R": _raw.Add(f); break;
                    case "P": _recipes.Add(f); break;
                    case "M": _meta.Add(f); break;
                    case "G": _grey.Add(f); break;
                    case "H": if (f.Length > 2) _md5[f[1]] = f[2]; break;
                }
            }
        }

        /// <summary>md5 like add_hashes.py: text files with CRLF counted as LF (builds differ only in line endings there).</summary>
        private static string Md5(string path)
        {
            using var md = System.Security.Cryptography.MD5.Create();
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".json" or ".xml" or ".txt" or ".srt" or ".hxc" or ".hx" or ".frag" or ".csv")
            {
                var b = File.ReadAllBytes(path);
                var o = new MemoryStream(b.Length);
                for (int i = 0; i < b.Length; i++) if (!(b[i] == 13 && i + 1 < b.Length && b[i + 1] == 10)) o.WriteByte(b[i]);
                return Hex(md.ComputeHash(o.ToArray()));
            }
            using var s = File.OpenRead(path);
            return Hex(md.ComputeHash(s));
        }

        // ---------------------------------------------------------------- official zip (one big download, fast CDNs)
#if FNF_CROSSPLATFORM
        private const string ItchUpload = "Linux", GitHubZip = "funkin-linux-64bit.zip";
#else
        private const string ItchUpload = "Windows", GitHubZip = "funkin-windows-64bit.zip";
#endif

        /// <summary>Signed download link of the official build on itch.io (ninja-muffin24.itch.io/funkin, free download).</summary>
        private static async Task<string> ItchUrlAsync(CancellationToken ct)
        {
            var jar = new System.Net.CookieContainer();
            using var h = new HttpClient(new HttpClientHandler { CookieContainer = jar }) { Timeout = TimeSpan.FromSeconds(30) };
            h.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (FNF-MonoGame-Engine)");
            const string game = "https://ninja-muffin24.itch.io/funkin";
            string page = await GetString(h, game, ct);
            string Csrf(string html) => System.Text.RegularExpressions.Regex.Match(html, "name=\"csrf_token\" value=\"([^\"]+)\"").Groups[1].Value;
            string csrf = Csrf(page);
            var r1 = await h.PostAsync(game + "/download_url", new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf_token"] = csrf }), ct);
            string dlPage = (string)Newtonsoft.Json.Linq.JObject.Parse(await r1.Content.ReadAsStringAsync())["url"];
            string html = await GetString(h, dlPage, ct);
            // <div class="upload"> ... data-upload_id="123" ... title="Funkin (Windows x64 Build)"
            string id = null;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(html, "data-upload_id=\"(\\d+)\"[\\s\\S]*?class=\"name\"[^>]*>([^<]*)<"))
                if (m.Groups[2].Value.IndexOf(ItchUpload, StringComparison.OrdinalIgnoreCase) >= 0) { id = m.Groups[1].Value; break; }
            if (id == null) throw new IOException("no " + ItchUpload + " build on itch.io");
            var r2 = await h.PostAsync($"{game}/file/{id}?source=view_game&as_props=1&after_download_lightbox=true",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf_token"] = csrf }), ct);
            return (string)Newtonsoft.Json.Linq.JObject.Parse(await r2.Content.ReadAsStringAsync())["url"];
        }

        private static async Task<string> GetString(HttpClient h, string url, CancellationToken ct)
        {   // (GetStringAsync(url, ct) doesn't exist on UWP)
            using var r = await h.GetAsync(url, ct);
            r.EnsureSuccessStatusCode();
            return await r.Content.ReadAsStringAsync();
        }

        /// <summary>Downloads the official zip (itch.io first: Cloudflare, fast everywhere; then the GitHub release).
        /// Null = both failed (the installer then takes every file from GitHub one by one).</summary>
        private async Task<string> FetchOfficialZipAsync(HttpClient http)
        {
            string dir = Path.Combine(_content, "_store", "_download"), dest = Path.Combine(dir, "official.zip");
            Directory.CreateDirectory(dir);
            foreach (var (name, get) in new (string, Func<Task<string>>)[]
            {
                ("itch.io", () => ItchUrlAsync(_cancel.Token)),
                ("GitHub", () => Task.FromResult($"https://github.com/FunkinCrew/Funkin/releases/download/v0.8.1/{GitHubZip}")),
            })
            {
                try
                {
                    string url = await get();
                    Console.WriteLine($"[GAMEFILES] official zip from {name}");
                    using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, _cancel.Token);
                    if (!resp.IsSuccessStatusCode) throw new HttpRequestException("HTTP " + (int)resp.StatusCode);
                    long total = resp.Content.Headers.ContentLength ?? 0, got = 0;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    using (var s = await resp.Content.ReadAsStreamAsync())
                    using (var d = new FileStream(dest + ".part", FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                    {
                        var buf = new byte[1 << 16]; int n; long lastMs = 0;
                        while ((n = await s.ReadAsync(buf, 0, buf.Length, _cancel.Token)) > 0)
                        {
                            await d.WriteAsync(buf, 0, n, _cancel.Token); got += n;
                            if (sw.ElapsedMilliseconds - lastMs > 250)
                            {
                                lastMs = sw.ElapsedMilliseconds;
                                double mbs = got / 1048576.0 / Math.Max(0.1, sw.Elapsed.TotalSeconds);
                                Report($"Downloading Friday Night Funkin'... {got / 1048576} / {total / 1048576} MB  ({mbs:0.0} MB/s)",
                                       total > 0 ? 0.6f * got / total : 0.02f);
                            }
                        }
                    }
                    if (total > 0 && got < total) throw new IOException("the download stopped early");
                    if (File.Exists(dest)) File.Delete(dest);
                    File.Move(dest + ".part", dest);
                    Console.WriteLine($"[GAMEFILES] official zip from {name}: {got / 1048576} MB in {sw.Elapsed.TotalSeconds:0} s");
                    return dest;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Console.WriteLine($"[GAMEFILES] official zip from {name} failed: {ex.Message}"); try { File.Delete(dest + ".part"); } catch { } }
            }
            return null;
        }

        public void Start() => Task.Run(async () =>
        {
#if XBOX_UWP
            // keep installing when the player presses Home / another window comes to the front (else the app is suspended
            // and the download stops after the first file)
            var keepRunning = new Windows.ApplicationModel.ExtendedExecution.ExtendedExecutionSession
            {
                Reason = Windows.ApplicationModel.ExtendedExecution.ExtendedExecutionReason.Unspecified,
                Description = "Installing the game files",
            };
            keepRunning.Revoked += (_, e) => Console.WriteLine("[GAMEFILES] background install revoked: " + e.Reason);
            try { Console.WriteLine("[GAMEFILES] background install: " + await keepRunning.RequestExtensionAsync()); }
            catch (Exception ex) { Console.WriteLine("[GAMEFILES] background install request failed: " + ex.Message); }
#endif
            try { await RunAsync(); Done = true; }
            catch (Exception ex) { Error = ex.Message; Console.WriteLine("[GAMEFILES] install failed: " + ex); }
            finally
            {
                _source?.Dispose();
#if XBOX_UWP
                keepRunning.Dispose();
#endif
            }
        });

#if XBOX_UWP
        /// <summary>UWP: the engine / Psych / UI files that ship in the (read-only) package go to LocalState\Content too, so
        /// that folder is the complete game once the official files are in.</summary>
        private void CopyPackageContent()
        {
            string from = PackageContentDir;
            if (!Directory.Exists(from) || string.Equals(Path.GetFullPath(from).TrimEnd('\\'), Path.GetFullPath(_content).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
            int n = 0;
            foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                string rel = f.Substring(from.Length).TrimStart('\\', '/');
                if (rel.StartsWith("_store", StringComparison.OrdinalIgnoreCase)) continue;
                string to = Path.Combine(_content, rel);
                var fi = new FileInfo(to);
                if (fi.Exists && fi.Length == new FileInfo(f).Length) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(f, to, true); n++;
            }
            Console.WriteLine($"[GAMEFILES] {n} package files copied to {_content}");
        }
#endif

        public void Cancel() => _cancel.Cancel();

        private void Report(string s, float p) { Status = s; Progress = p; }

        private async Task RunAsync()
        {
            if (_kind == InstallKind.Overlay) { RunOverlay(); return; }
#if XBOX_UWP
            Report("Preparing...", 0f);
            CopyPackageContent();
#endif
            if (_source == null && FastZip && _kind == InstallKind.Official)
            {
                using (var zh = new HttpClient { Timeout = TimeSpan.FromMinutes(60) })
                {
                    zh.DefaultRequestHeaders.Add("User-Agent", "FNF-MonoGame-Engine");
                    _fetchedZip = await FetchOfficialZipAsync(zh);
                }
                if (_fetchedZip != null) _source = Source.Open(_fetchedZip, out _);
            }
            Console.WriteLine($"[GAMEFILES] install {_version} from {(_source != null ? "copy " + _source.Description : "GitHub")}: {_zip.Count} files, {_raw.Count} extra, {_recipes.Count} rebuilt images");
            Directory.CreateDirectory(_work);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.Add("User-Agent", "FNF-MonoGame-Engine");
            string rawBase = $"https://raw.githubusercontent.com/FunkinCrew/funkin.assets/{_commit}/";

            var recipeLines = new Dictionary<string, string[]>();
            var srcFile = new Dictionary<string, string>();
            foreach (var r in _recipes)
            {
                var lines = File.ReadAllLines(Path.Combine(StoreDir, "recipes", r[2]));
                recipeLines[r[1]] = lines;
                foreach (var l in lines)
                {
                    if (!l.StartsWith("op\t")) continue;
                    string src = l.Split('\t')[1];
                    if (!srcFile.ContainsKey(src)) srcFile[src] = Path.Combine(_work, "src", srcFile.Count + ".png");
                }
            }

            // (repo path or null, url, destination)
            var jobs = new List<(string Repo, string Url, string Dest)>();
            foreach (var z in _zip) jobs.Add((z[2], rawBase + Uri.EscapeUriString(z[2]), Dest(z[1])));
            foreach (var g in _grey) jobs.Add((g[2], rawBase + Uri.EscapeUriString(g[2]), Path.Combine(_work, "grey", g[1].Replace('/', '_'))));
            foreach (var kv in srcFile)
                jobs.Add(kv.Key.StartsWith("zip:") ? (kv.Key.Substring(4), rawBase + Uri.EscapeUriString(kv.Key.Substring(4)), kv.Value) : (null, kv.Key.Substring(4), kv.Value));
            foreach (var r in _raw) jobs.Add((null, r[2], Dest(r[1])));

            int total = jobs.Count, done = 0;
            var download = new List<(string Url, string Dest)>();
            // 1. copy what the local copy has (sequential: one archive stream)
            foreach (var j in jobs)
            {
                _cancel.Token.ThrowIfCancellationRequested();
                if (_source != null && j.Repo != null && _source.Has(j.Repo))
                {
                    _source.CopyTo(j.Repo, j.Dest);
                    // another game version (e.g. itch.io 0.8.6) has different files: those come from GitHub (exact v0.8.1)
                    if (_kind == InstallKind.Official && _md5.TryGetValue(j.Repo, out var want) && Md5(j.Dest) != want)
                    { File.Delete(j.Dest); download.Add((j.Url, j.Dest)); Mismatch++; continue; }
                    FromCopy++; done++;
                    if (done % 8 == 0) Report(_fetchedZip != null ? $"Installing game files... {done} / {total} files" : $"Importing game files from your copy... {done} / {total} files", (_fetchedZip != null ? 0.6f : 0.02f) + (_fetchedZip != null ? 0.32f : 0.90f) * done / total);
                }
                else download.Add((j.Url, j.Dest));
            }
            if (_kind == InstallKind.Replace)
            {   // REPLACE EVERYTHING = only the custom pack's files, never the official ones from GitHub
                Console.WriteLine($"[GAMEFILES] replace: {FromCopy} files from the pack, {download.Count} the pack doesn't have (not downloaded)");
                download.Clear();
            }
            else if (_source != null) Console.WriteLine($"[GAMEFILES] copied {FromCopy} files from the copy, {download.Count} from GitHub ({Mismatch} differ from v0.8.1)");

            // 2. the rest from GitHub, 6 at a time
            using (var gate = new SemaphoreSlim(6))
            {
                var tasks = new List<Task>();
                foreach (var j in download)
                {
                    await gate.WaitAsync(_cancel.Token);
                    tasks.Add(Task.Run(async () =>
                    {
                        try { await DownloadAsync(http, j.Url, j.Dest); Interlocked.Increment(ref FromGitHub); }
                        finally
                        {
                            int n = Interlocked.Increment(ref done);
                            Report(_fetchedZip != null ? $"Downloading the last v0.8.1 files... {n} / {total}" : $"Downloading the official game files... {n} / {total} files", (_fetchedZip != null ? 0.6f : 0.02f) + (_fetchedZip != null ? 0.32f : 0.90f) * n / total);
                            gate.Release();
                        }
                    }));
                }
                await Task.WhenAll(tasks);
            }

            // 3. greyscale crops + rebuilt sprite sheets
            foreach (var g in _grey)
            {
                if (!File.Exists(Path.Combine(_work, "grey", g[1].Replace('/', '_')))) continue;   // REPLACE: the pack didn't have it
                var im = Img.Load(Path.Combine(_work, "grey", g[1].Replace('/', '_')));
                int x0 = int.Parse(g[3]), y0 = int.Parse(g[4]), x1 = int.Parse(g[5]), y1 = int.Parse(g[6]);
                var c = im.Crop(x0, y0, x1 - x0, y1 - y0);
                for (int i = 0; i < c.P.Length; i += 4)
                {
                    byte l = (byte)((c.P[i] * 299 + c.P[i + 1] * 587 + c.P[i + 2] * 114) / 1000);
                    c.P[i] = l; c.P[i + 1] = l; c.P[i + 2] = l;
                }
                c.Save(Dest(g[1]));
            }
            var cache = new Dictionary<string, Img>();
            int k = 0;
            foreach (var kv in recipeLines)
            {
                _cancel.Token.ThrowIfCancellationRequested();
                Report($"Building images... {++k}/{recipeLines.Count}", 0.92f + 0.07f * k / Math.Max(1, recipeLines.Count));
                if (kv.Value.Where(l => l.StartsWith("op\t")).Any(l => !File.Exists(srcFile[l.Split('\t')[1]]))) continue;   // REPLACE: a source missing
                Build(kv.Value, Dest(kv.Key), src => srcFile[src], cache);
                if (cache.Count > 12) cache.Clear();
            }
            foreach (var m in _meta) { string p = Dest(m[1]); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, m[2]); }

            try { Directory.Delete(_work, true); } catch { }
            if (_kind == InstallKind.Replace)
            {
                try { Directory.Delete(Path.Combine(_content, "_custom"), true); } catch { }
                FsCI.Overlay.Reload();
            }
            if (_fetchedZip != null) { _source?.Dispose(); try { File.Delete(_fetchedZip); } catch { } }
            MarkInstalled(_kind == InstallKind.Replace ? "custom-replace" : _fetchedZip != null ? "download" : _source != null ? "copy" : "github");
            Console.WriteLine($"[GAMEFILES] installed ({FromCopy} from the copy, {FromGitHub} from GitHub)");
            Report("Game files ready!", 1f);
        }

        /// <summary>ADD ON TOP: only files the pack has go to Content/_custom/files (official files stay); repacked sheets
        /// are rebuilt when the pack has every image they are made from. Offline, nothing is downloaded.</summary>
        private void RunOverlay()
        {
            string root = FsCI.Overlay.Root;
            Report("Preparing...", 0f);
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
            Directory.CreateDirectory(root);
            string O(string rel) => Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            int total = _zip.Count + _grey.Count + _recipes.Count, done = 0;
            foreach (var z in _zip)
            {
                _cancel.Token.ThrowIfCancellationRequested();
                if (_source.Has(z[2])) { _source.CopyTo(z[2], O(z[1])); FromCopy++; }
                if (++done % 16 == 0) Report($"Importing custom files... {done} / {total}", 0.9f * done / total);
            }
            if (ExtraDir != null && Directory.Exists(ExtraDir))
                foreach (var f in Directory.GetFiles(ExtraDir, "*", SearchOption.AllDirectories))
                {
                    string to = O(f.Substring(ExtraDir.Length).TrimStart('\\', '/'));
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    File.Copy(f, to, true); FromCopy++;
                }
            foreach (var g in _grey)
            {
                done++;
                if (!_source.Has(g[2])) continue;
                string tmp = Path.Combine(_work, "grey.png"); Directory.CreateDirectory(_work);
                _source.CopyTo(g[2], tmp);
                var im = Img.Load(tmp);
                var c = im.Crop(int.Parse(g[3]), int.Parse(g[4]), int.Parse(g[5]) - int.Parse(g[3]), int.Parse(g[6]) - int.Parse(g[4]));
                for (int i = 0; i < c.P.Length; i += 4) { byte l = (byte)((c.P[i] * 299 + c.P[i + 1] * 587 + c.P[i + 2] * 114) / 1000); c.P[i] = l; c.P[i + 1] = l; c.P[i + 2] = l; }
                c.Save(O(g[1])); FromCopy++;
            }
            var cache = new Dictionary<string, Img>();
            foreach (var r in _recipes)
            {
                done++;
                var lines = File.ReadAllLines(Path.Combine(StoreDir, "recipes", r[2]));
                var srcs = lines.Where(l => l.StartsWith("op\t")).Select(l => l.Split('\t')[1]).Distinct().ToList();
                if (srcs.Count == 0 || !srcs.All(s => s.StartsWith("zip:") && _source.Has(s.Substring(4)))) continue;
                var local = new Dictionary<string, string>();
                foreach (var s in srcs) { string t = Path.Combine(_work, "src", local.Count + ".png"); _source.CopyTo(s.Substring(4), t); local[s] = t; }
                Report($"Building images... {done} / {total}", 0.9f * done / total);
                Build(lines, O(r[1]), s => local[s], cache);
                cache.Clear(); FromCopy++;
            }
            try { Directory.Delete(_work, true); } catch { }
            if (FromCopy == 0)
            {
                try { Directory.Delete(Path.Combine(_content, "_custom"), true); } catch { }
                throw new IOException("None of the files in that pack match the game's files.");
            }
            File.WriteAllText(FsCI.Overlay.EnabledMarker, _source.Description + "\n");
            FsCI.Overlay.Reload();
            Console.WriteLine($"[GAMEFILES] custom pack added on top: {FromCopy} files from {_source.Description}");
            Report($"{FromCopy} custom files added!", 1f);
        }

        private string Dest(string rel) => Path.Combine(_content, rel.Replace('/', Path.DirectorySeparatorChar));

        private async Task DownloadAsync(HttpClient http, string url, string dest)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, _cancel.Token);
                    if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)resp.StatusCode} for {url}");
                    using (var s = await resp.Content.ReadAsStreamAsync())
                    using (var d = new FileStream(dest + ".part", FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                        await s.CopyToAsync(d, 1 << 16, _cancel.Token);
                    if (File.Exists(dest)) File.Delete(dest);
                    File.Move(dest + ".part", dest);
                    return;
                }
                catch (Exception ex) when (attempt < 12 && !_cancel.IsCancellationRequested)
                {
                    Console.WriteLine($"[GAMEFILES] retry {attempt}: {url} ({ex.Message})");
                    Report($"Connection problem, trying again... ({attempt})", Progress);
                    await Task.Delay(Math.Min(15000, 1500 * attempt), _cancel.Token);
                }
                catch (HttpRequestException ex) when (!_cancel.IsCancellationRequested)
                {
                    throw new IOException("Couldn't download the game files. Check your internet connection and try again.\n(" + ex.Message + ")");
                }
            }
        }

        private static void Build(string[] recipe, string dest, Func<string, string> resolve, Dictionary<string, Img> cache)
        {
            Img outImg = null;
            foreach (var line in recipe)
            {
                var f = line.Split('\t');
                if (f[0] == "size") { outImg = new Img(int.Parse(f[1]), int.Parse(f[2])); continue; }
                if (f[0] != "op" || outImg == null) continue;
                int[] v = new int[f.Length - 2];
                for (int i = 2; i < f.Length; i++) v[i - 2] = int.Parse(f[i]);
                // v: sx sy sw sh srot sb0 sb1 sb2 sb3 dx dy dw dh drot db0 db1 db2 db3
                if (!cache.TryGetValue(f[1], out var src)) cache[f[1]] = src = Img.Load(resolve(f[1]));
                var up = src.Crop(v[0], v[1], v[2], v[3]).Rotate(v[4]);
                up.Clean();
                var piece = up.Crop(v[5], v[6], v[7] - v[5], v[8] - v[6]);
                int dw = v[11], dh = v[12], drot = v[13];
                var frame = drot != 0 ? new Img(dh, dw) : new Img(dw, dh);
                frame.Paste(piece, v[14], v[15]);
                outImg.Paste(frame.Rotate(-drot), v[9], v[10]);
            }
            outImg?.Save(dest);
        }
    }

    // ------------------------------------------------------------------ image ops (straight-alpha RGBA, same maths as the Store installer)
    private sealed class Img
    {
        public int W, H; public byte[] P;
        public Img(int w, int h) { W = w; H = h; P = new byte[w * h * 4]; }

        public static Img Load(string path)
        {
            using var s = File.OpenRead(path);
            var r = StbImageSharp.ImageResult.FromStream(s, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            return new Img(r.Width, r.Height) { P = r.Data };
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using var s = File.Create(path);
            new StbImageWriteSharp.ImageWriter().WritePng(P, W, H, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, s);
        }

        public Img Crop(int x, int y, int w, int h)
        {
            var o = new Img(w, h);
            for (int j = 0; j < h; j++)
            {
                int sy = y + j; if (sy < 0 || sy >= H) continue;
                for (int i = 0; i < w; i++)
                {
                    int sx = x + i; if (sx < 0 || sx >= W) continue;
                    Buffer.BlockCopy(P, (sy * W + sx) * 4, o.P, (j * w + i) * 4, 4);
                }
            }
            return o;
        }

        /// <summary>PIL Image.rotate(angle, expand=True) for angle = +90 (counter-clockwise) / -90 (clockwise).</summary>
        public Img Rotate(int angle)
        {
            if (angle == 0) return this;
            var o = new Img(H, W);
            for (int ny = 0; ny < o.H; ny++)
                for (int nx = 0; nx < o.W; nx++)
                {
                    int x, y;
                    if (angle == 90) { x = W - 1 - ny; y = nx; } else { x = ny; y = H - 1 - nx; }
                    Buffer.BlockCopy(P, (y * W + x) * 4, o.P, (ny * o.W + nx) * 4, 4);
                }
            return o;
        }

        public void Clean() { for (int i = 0; i < P.Length; i += 4) if (P[i + 3] == 0) { P[i] = 0; P[i + 1] = 0; P[i + 2] = 0; } }

        public void Paste(Img s, int dx, int dy)
        {
            for (int j = 0; j < s.H; j++)
            {
                int y = dy + j; if (y < 0 || y >= H) continue;
                for (int i = 0; i < s.W; i++)
                {
                    int x = dx + i; if (x < 0 || x >= W) continue;
                    Buffer.BlockCopy(s.P, (j * s.W + i) * 4, P, (y * W + x) * 4, 4);
                }
            }
        }
    }
}
