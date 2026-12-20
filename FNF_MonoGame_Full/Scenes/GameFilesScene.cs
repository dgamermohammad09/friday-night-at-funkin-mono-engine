using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using FNF_MonoGame.Engine;

namespace FNF_MonoGame.Scenes;

/// <summary>
/// GAME FILES setup screen (first start of an engine-only build, <see cref="GameFiles.NeedsSetup"/>): the player picks a
/// game version and how to get the official Friday Night Funkin' files:
///   1 DOWNLOAD FROM GITHUB  -> download agreement (PreloaderScreen.DrawAgreement) -> GameFiles.Installer (GitHub)
///   2 INSTALL FROM MY COMPUTER -> copies found in Downloads / Desktop / itch, BROWSE (file dialog), drag and drop (PC)
///   3 CUSTOM ASSETS -> ADD ON TOP (Content/_custom/files overlay, FsCI.Overlay, ON/OFF + REMOVE here) / REPLACE EVERYTHING
///     (only the pack's files are used: nothing is downloaded from GitHub)
/// Opened from Options > Game Files too (then BACK returns to Options).
/// The install runs with the FunkinPreloader display (PreloaderScreen); when it's done the game restarts itself so every
/// font and sound loads from the new files. Only shipped art is used here (no FNF pixels): text falls back to the bundled
/// Inconsolata when vcr.ttf isn't installed yet.
/// Dev: FNF_START_SCENE=gamefiles (FNF_GF_PAGE=0|1|2, FNF_GF_FOCUS, FNF_GF_VERSION, FNF_GF_COPY=&lt;path&gt; starts a copy install,
/// FNF_GF_DOWNLOAD=1 starts a GitHub install without the agreement); FNF_DEV_GAMEFILES=1 forces the screen at start.
/// </summary>
public sealed partial class GameFilesScene : Scene
{
    // ------------------------------------------------------------------ versions (official GitHub sources)
    public sealed class GameVersion
    {
        public string Id, Label, Note;
        public bool GitHub;            // false = only "from my computer" (never published on GitHub, e.g. 0.2.8)
        public GameVersion(string id, string label, string note, bool gitHub = true) { Id = id; Label = label; Note = note; GitHub = gitHub; }
        /// <summary>0.5.3 and newer = coming in a later update; 0.4.1 and older (pre-Week 7 builds) = not planned.</summary>
        public bool Planned => new Version(Id) >= new Version(0, 5, 0);
        public string Status => Planned ? "Coming in a later update." : "Not planned.";
    }

    public static readonly GameVersion[] Versions =
    {
        new("0.8.1", "v0.8.1", "RECOMMENDED: the version this engine matches 1:1."),
        new("0.8.7", "v0.8.7", "Newest official version."),
        new("0.8.4", "v0.8.4", null), new("0.8.2", "v0.8.2", null),
        new("0.7.5", "v0.7.5", null), new("0.6.4", "v0.6.4", null), new("0.5.3", "v0.5.3", null),
        new("0.4.1", "v0.4.1", null), new("0.3.3", "v0.3.3", null),
        new("0.2.8", "v0.2.8", "Only on itch.io and Newgrounds.", gitHub: false),
        new("0.2.7.1", "v0.2.7.1", "Classic version (Week 1-6)."), new("0.1.0", "v0.1.0", "The first release (Week 1)."),
    };

    private static readonly (string Title, string Text, string Stamp)[] Options =
    {
        ("DOWNLOAD IN THE GAME", "The game downloads the official game files and installs them for you.", "EASIEST"),
        ("WEB BROWSER IN THE GAME", "A real browser here. Download the game (or a mod) yourself and it installs.", null),
#if XBOX_UWP
        ("INSTALL FROM MY FILES", "Pick a copy you already have (zip) on this device or a USB drive.", null),
#else
        ("INSTALL FROM MY FILES", "Pick a copy you already have (zip or folder) on this device or a USB drive.", null),
#endif
        ("CUSTOM ASSETS", "Art and music from a custom pack, a FNF / Psych build or a reskin.", null),
    };

    private static readonly (string Title, string Text)[] CustomModes =
    {
        ("ADD ON TOP", "Your pack replaces only the files it has. Everything else stays official. You can turn it off any time in Options."),
        ("REPLACE EVERYTHING", "Your pack is used as the whole game. Only its files are used: nothing else is downloaded."),
    };

    private enum Mode { Menu, Custom, Local, Agreement, Installing, Web, Browser, PackPick }

    // ------------------------------------------------------------------ official download page (shown inside the game: GameFilesScene.Web.cs)
#if FNF_CROSSPLATFORM
    private const string OfficialZip = "funkin-linux-64bit.zip";
#else
    private const string OfficialZip = "funkin-windows-64bit.zip";
#endif

    private Mode _mode;
    private int _focus, _version, _custom, _local, _agree;
    private GameFiles.InstallKind _pickFor = GameFiles.InstallKind.Official;   // what the Local page picks a copy for
    private float _time, _sel = 10f, _toastT = -1f;
    private string _toast;
    private readonly Scene _next;
    private List<string> _copies = new();
    private GameFiles.Installer _installer;
    private PreloaderScreen _screen;
    private float _doneAt = -1f;
    private static volatile string _dropped;   // file dropped on the window (PC)

    public GameFilesScene(Scene next = null)
    {
        _next = next;
        if (int.TryParse(Environment.GetEnvironmentVariable("FNF_GF_PAGE"), out int p)) _mode = p == 1 ? Mode.Custom : p == 2 ? Mode.Local : Mode.Menu;
        if (int.TryParse(Environment.GetEnvironmentVariable("FNF_GF_FOCUS"), out int f)) { _focus = Math.Clamp(f, 0, 3); _custom = Math.Clamp(f, 0, 1); _local = Math.Max(0, f); }
        if (int.TryParse(Environment.GetEnvironmentVariable("FNF_GF_VERSION"), out int v)) _version = Math.Clamp(v, 0, Versions.Length - 1);
        if (_focus < 0) _focus = 0;
#if !FNF_CROSSPLATFORM
        PrewarmBrowser();
        if (GameFiles.NeedsSetup && FsCI.Overlay.Installed)
            Toast("Your custom art is saved. Install the game files (option 1 or 2) and it will be used.");
#endif
    }

    public override bool NativeResolution => true;

    public override void Load()
    {
        Console.WriteLine("[GAMEFILES] setup screen" + (GameFiles.IsEngineOnly ? "" : " (full build: preview only)"));
        if (_mode == Mode.Local) RefreshCopies();
        EnableDrop();
        string devCopy = Environment.GetEnvironmentVariable("FNF_GF_COPY");
        string devCustom = Environment.GetEnvironmentVariable("FNF_GF_CUSTOM");   // dev: "top|replace:<path>"
        if (!string.IsNullOrEmpty(devCustom) && devCustom.IndexOf(':') > 0)
        {
            _pickFor = devCustom.StartsWith("replace") ? GameFiles.InstallKind.Replace : GameFiles.InstallKind.Overlay;
            StartCopy(devCustom.Substring(devCustom.IndexOf(':') + 1));
        }
        else if (!string.IsNullOrEmpty(devCopy)) StartCopy(devCopy);
        else if (Environment.GetEnvironmentVariable("FNF_GF_WEB") == "1") OpenWebPage("v0.8.1");   // dev: drawn GitHub page
#if !FNF_CROSSPLATFORM
        else if (Environment.GetEnvironmentVariable("FNF_GF_BROWSER") is string bu && bu.Length > 0) { _pickFor = GameFiles.InstallKind.Official; OpenBrowser(bu); }   // dev: real in-game browser
#endif
        else if (Environment.GetEnvironmentVariable("FNF_GF_DOWNLOAD") == "1") StartOfficialDownload();
    }

    // ------------------------------------------------------------------ actions
    private bool VersionReady()
    {
        if (_version == 0) return true;
        var v = Versions[_version];
        Toast(v.Planned ? $"{v.Label} support comes in a later update. Pick v0.8.1 for now." : $"{v.Label} support is not planned. Pick v0.8.1.");
        return false;
    }

    private void StartCopy(string path)
    {
        bool custom = _pickFor != GameFiles.InstallKind.Official;
        var src = GameFiles.Source.Open(path, out string err, custom);
        if (src == null) { Toast(err); Console.WriteLine("[GAMEFILES] copy rejected: " + path + " (" + err + ")"); return; }
        StartInstall(src, _pickFor);
    }

    private void StartInstall(GameFiles.Source src, GameFiles.InstallKind kind = GameFiles.InstallKind.Official)
    {
        if (!GameFiles.IsEngineOnly) { src?.Dispose(); Toast("This build has no game file list (Content/_store), so files can't be installed here."); return; }
        _screen ??= new PreloaderScreen(Game.GraphicsDevice);
        _screen.LoadFonts(FontDirs());
        _installer = new GameFiles.Installer(src, kind) { FastZip = src == null && Environment.GetEnvironmentVariable("FNF_GF_SINGLEFILES") != "1" };
#if !FNF_CROSSPLATFORM
        if (kind == GameFiles.InstallKind.Overlay) _installer.ExtraDir = _packExtra;
#endif
        _installer.Start();
        _mode = Mode.Installing;
        try { Audio.PlaySound("confirmMenu"); } catch { }
    }

#if XBOX_UWP
    private static IEnumerable<string> FontDirs() => new[] { Path.Combine(GameFiles.ContentDir, "fonts"), Path.Combine(GameFiles.ContentDir, "fonts", "ui"),
        Path.Combine(GameFiles.PackageContentDir, "fonts"), Path.Combine(GameFiles.PackageContentDir, "fonts", "ui") };
#else
    private static IEnumerable<string> FontDirs() => new[] { Path.Combine(GameFiles.ContentDir, "fonts"), Path.Combine(GameFiles.ContentDir, "fonts", "ui") };
#endif
    private static IEnumerable<string> PromptDirs() => new[] { Path.Combine(AssetManager.ContentRoot, "images", "ui", "prompts"), Path.Combine(GameFiles.ContentDir, "images", "ui", "prompts") };

    private void Toast(string s) { _toast = s; _toastT = 0f; }

    /// <summary>The Local page starts with the in-game web page row (official game: GitHub; custom packs: GameBanana,
    /// only where the real in-game browser exists).</summary>
    private int WebRows => _pickFor == GameFiles.InstallKind.Official || BrowserAvailable ? 1 : 0;

#if !FNF_CROSSPLATFORM
    private static readonly bool BrowserAvailable = WebView2Available();
#else
    private const bool BrowserAvailable = false;
#endif

    /// <summary>FunkinCrew's release page in the real in-game browser (Windows), else the drawn page from the GitHub API.</summary>
    private void OpenOfficialPage(string tag)
    {
#if !FNF_CROSSPLATFORM
        if (OpenBrowser(HomePage)) return;   // real browser: starts on Google, FNF DOWNLOAD / GAMEBANANA bookmarks in its toolbar
#endif
        OpenWebPage(tag);
    }

    private void OpenPacksPage()
    {
#if !FNF_CROSSPLATFORM
        if (OpenBrowser(HomePage)) return;
#endif
        Toast("Use BROWSE to pick a pack you downloaded.");
    }

    public override void Unload()
    {
#if !FNF_CROSSPLATFORM
        CloseBrowser();
#endif
    }

    private volatile bool _scanning;
    /// <summary>Looks for copies in Downloads / Desktop / itch off the game thread (big folders took seconds).</summary>
    private void RefreshCopies()
    {
        _copies = new List<string>(); _scanning = true;
        System.Threading.Tasks.Task.Run(() => { var c = GameFiles.FindLocalCopies(); _copies = c; _scanning = false; });
    }

    private void Browse()
    {
        string picked = null;
#if XBOX_UWP
        PickFileUwp();   // system file picker (async): the copy installs from UpdatePicked
#elif !FNF_CROSSPLATFORM
        try
        {
            using var d = new System.Windows.Forms.OpenFileDialog
            {
                Title = "Pick your Friday Night Funkin' copy: its zip, or Funkin.exe (any file) in its folder",
                Filter = "Friday Night Funkin' (*.zip;*.exe)|*.zip;*.exe|All files (*.*)|*.*",
                InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            };
            if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) picked = d.FileName;
        }
        catch (Exception ex) { Console.WriteLine("[GAMEFILES] file dialog: " + ex.Message); }
#else
        foreach (var (exe, args) in new[] { ("zenity", "--file-selection --title=\"Pick your Friday Night Funkin' copy (zip or any file in its folder)\""),
                                             ("kdialog", "--getopenfilename ~") })
        {
            try
            {
                var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args) { RedirectStandardOutput = true, UseShellExecute = false });
                picked = p.StandardOutput.ReadToEnd().Trim(); p.WaitForExit();
                break;
            }
            catch { }
        }
        if (picked == null) Toast("No file picker found. Put the copy in your Downloads folder and come back here.");
#endif
        if (!string.IsNullOrEmpty(picked)) StartCopy(picked);
    }

    private void EnableDrop()
    {
#if !FNF_CROSSPLATFORM && !XBOX_UWP
        try
        {
            var form = System.Windows.Forms.Control.FromHandle(Game.Window.Handle);
            if (form == null || form.AllowDrop) return;
            form.AllowDrop = true;
            form.DragEnter += (s, e) => { if (e.Data.GetDataPresent(System.Windows.Forms.DataFormats.FileDrop)) e.Effect = System.Windows.Forms.DragDropEffects.Copy; };
            form.DragDrop += (s, e) => { if (e.Data.GetData(System.Windows.Forms.DataFormats.FileDrop) is string[] f && f.Length > 0) _dropped = f[0]; };
        }
        catch (Exception ex) { Console.WriteLine("[GAMEFILES] drag and drop: " + ex.Message); }
#endif
    }

    private void Restart()
    {
#if XBOX_UWP
        RestartUwp();
#else
        Console.WriteLine("[GAMEFILES] restarting with the new game files");
        try
        {
            string exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var psi = new System.Diagnostics.ProcessStartInfo(exe) { WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false };
                foreach (var k in new[] { "FNF_GF_COPY", "FNF_GF_CUSTOM", "FNF_GF_DOWNLOAD", "FNF_GF_WEB", "FNF_GF_WEB_FILE", "FNF_GF_BROWSER", "FNF_GF_BROWSER_DL", "FNF_GF_PACK_PICK", "FNF_GF_PAGE", "FNF_DEV_GAMEFILES", "FNF_START_SCENE" }) psi.Environment.Remove(k);   // dev-run install hooks must not repeat
                System.Diagnostics.Process.Start(psi);
            }
        }
        catch (Exception ex) { Console.WriteLine("[GAMEFILES] restart: " + ex.Message); }
        Game.Exit();
#endif
    }

    // ------------------------------------------------------------------ update
    private void Move(ref int v, int n, int dir) { v = (v + n + dir) % n; _sel = 0f; try { Audio.PlaySound("scrollMenu", 0.4f); } catch { } }

    public override void Update(GameTime gameTime)
    {
        float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
        _time += dt; _sel += dt;
        if (_toastT >= 0f) { _toastT += dt; if (_toastT > 4.5f) _toastT = -1f; }
        _screen?.Update(dt);
#if XBOX_UWP
        if (UpdateRestart()) return;
        UpdatePicked();
#endif

        if (_mode == Mode.Web) { UpdateWeb(); return; }
#if !FNF_CROSSPLATFORM
        if (_mode == Mode.Browser) { UpdateBrowser(); return; }
        if (_mode == Mode.PackPick) { UpdatePackPick(); return; }
#endif
        if (_mode == Mode.Installing)
        {
            if (_installer.Error != null)
            {
                if (Input.ConfirmPressed) { _mode = Mode.Menu; Toast("Install stopped: " + _installer.Error.Split('\n')[0]); _installer = null; }
                return;
            }
            if (_installer.Done)
            {
                if (_doneAt < 0f) _doneAt = _screen.Elapsed;
                if (_screen.Elapsed - _doneAt > PreloaderScreen.FadeTime)
                {
                    if (_deleteAfterInstall != null)
                    {
                        try { File.Delete(_deleteAfterInstall); } catch { }
                        string unpacked = Path.Combine(Path.GetDirectoryName(_deleteAfterInstall), Path.GetFileNameWithoutExtension(_deleteAfterInstall) + "_unpacked");
                        foreach (var d in new[] { unpacked, unpacked + "_mapped", unpacked + "_legacy" })
                            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
                    }   // the in-game download isn't needed any more
                    Restart();
                }
            }
            return;
        }

        string drop = _dropped;
        if (drop != null) { _dropped = null; if (VersionReady()) StartCopy(drop); return; }

        switch (_mode)
        {
            case Mode.Menu:
                if (Input.BackPressed && _next != null && !GameFiles.NeedsSetup) { Game.Scenes.ChangeScene(_next); return; }
                if (Input.UpPressed) Move(ref _focus, 4, -1);
                if (Input.DownPressed) Move(ref _focus, 4, 1);
                if (Input.LeftPressed || Input.RightPressed) Move(ref _version, Versions.Length, Input.RightPressed ? 1 : -1);
                if (Input.ConfirmPressed)
                {
                    try { Audio.PlaySound("confirmMenu"); } catch { }
                    if (_focus == 3) { _mode = Mode.Custom; _sel = 0f; }
                    else if (!VersionReady()) { }
                    else if (_focus == 0) { _screen ??= new PreloaderScreen(Game.GraphicsDevice); _screen.LoadFonts(FontDirs()); _screen.LoadGlyphs(PromptDirs()); _agree = 0; _mode = Mode.Agreement; }
                    else if (_focus == 1) { _pickFor = GameFiles.InstallKind.Official; OpenOfficialPage("v" + Versions[_version].Id); }
                    else { _pickFor = GameFiles.InstallKind.Official; RefreshCopies(); _local = 0; _mode = Mode.Local; _sel = 0f; }
                }
                break;

            case Mode.Agreement:
                if (Input.LeftPressed || Input.RightPressed) Move(ref _agree, 2, 1);
                if (Input.BackPressed) _mode = Mode.Menu;
                else if (Input.ConfirmPressed) { if (_agree == 0) StartOfficialDownload(); else _mode = Mode.Menu; }
                break;

            case Mode.Local:
            {
                int web = WebRows, n = _copies.Count + 1 + web;
                if (_local >= n) _local = n - 1;
                if (Input.UpPressed) Move(ref _local, n, -1);
                if (Input.DownPressed) Move(ref _local, n, 1);
                if (Input.BackPressed) { _mode = _pickFor == GameFiles.InstallKind.Official ? Mode.Menu : Mode.Custom; _sel = 0f; }
                else if (Input.ConfirmPressed)
                {
                    if (_local < web) { if (_pickFor == GameFiles.InstallKind.Official) OpenOfficialPage("v0.8.1"); else OpenPacksPage(); }
                    else if (_local - web < _copies.Count) StartCopy(_copies[_local - web]);
                    else Browse();
                }
                break;
            }

            case Mode.Custom:
            {
                int n = FsCI.Overlay.Installed ? 4 : 2;
                if (Input.UpPressed) Move(ref _custom, n, -1);
                if (Input.DownPressed) Move(ref _custom, n, 1);
                if (Input.BackPressed) { _mode = Mode.Menu; _sel = 0f; }
                else if (Input.ConfirmPressed)
                {
                    try { Audio.PlaySound("confirmMenu"); } catch { }
                    if (_custom < 2)
                    {
                        _pickFor = _custom == 0 ? GameFiles.InstallKind.Overlay : GameFiles.InstallKind.Replace;
                        if (_custom == 1) RefreshCopies(); else _copies = new List<string>();
                        _local = 0; _mode = Mode.Local; _sel = 0f;
                    }
                    else if (_custom == 2)
                    {
                        if (FsCI.Overlay.Enabled) File.Delete(FsCI.Overlay.EnabledMarker); else File.WriteAllText(FsCI.Overlay.EnabledMarker, "on\n");
                        FsCI.Overlay.Reload(); SpriteSheetTextureCache.Purge();
                        Toast(FsCI.Overlay.Enabled ? "Custom files are ON." : "Custom files are OFF: the official files are used.");
                    }
                    else
                    {
                        try { Directory.Delete(Path.Combine(GameFiles.ContentDir, "_custom"), true); } catch (Exception ex) { Console.WriteLine("[GAMEFILES] remove custom: " + ex.Message); }
                        FsCI.Overlay.Reload(); SpriteSheetTextureCache.Purge();
                        _custom = 0; Toast("Custom files removed.");
                    }
                }
                break;
            }
        }
    }

    // ------------------------------------------------------------------ draw
    private const float LX = 60f, LW = 700f, RX = 800f, RW = 420f, OptY = 246f, OptH = 84f, OptGap = 16f;

    public override void Draw(SpriteBatch sb)
    {
        var vp = Game.GraphicsDevice.Viewport;
        var dest = new Rectangle(0, 0, vp.Width, vp.Height);
        if (_mode == Mode.Installing) { _screen.Draw(sb, dest, InstallView()); return; }
        if (_mode == Mode.Agreement) { _screen.DrawAgreement(sb, dest, _agree, ButtonPrompts.UseController(Input)); return; }

        FunkUI.Begin(sb);
        FunkTheme.Backdrop(_time);
        TopBar(_mode == Mode.Browser ? "WEB BROWSER" : _mode == Mode.PackPick ? "CUSTOM ART" : _mode == Mode.Web ? "GITHUB PAGE" : _mode == Mode.Custom ? "CUSTOM ASSETS" : _mode == Mode.Local ? (_pickFor == GameFiles.InstallKind.Official ? "FROM MY FILES" : "PICK YOUR PACK") : "GAME FILES",
            _mode == Mode.Menu && GameFiles.NeedsSetup ? "FIRST START" : null);
        if (_mode == Mode.Web) DrawWeb();
#if !FNF_CROSSPLATFORM
        else if (_mode == Mode.Browser) DrawBrowser();
        else if (_mode == Mode.PackPick) DrawPackPick();
#endif
        else if (_mode == Mode.Custom) DrawCustom();
        else if (_mode == Mode.Local) DrawLocal();
        else DrawMain();
        if (_toastT >= 0f && _toast != null)
        {
            float a = Math.Min(1f, Math.Min(_toastT / 0.15f, (4.5f - _toastT) / 0.4f));
            float w = Math.Min(1160f, FunkTheme.TextW(_toast, 18f) + 60f);
            FunkTheme.Panel(640f - w / 2f, 596f, w, 46f, FunkTheme.Orange, a);
            FunkTheme.TxtFit(_toast, 640f, 609f, 18f, FunkTheme.A(FunkTheme.Ink, a), w - 30f, 0.5f);
        }
        if (_mode != Mode.Browser) FunkTheme.BottomBar(Input, _mode == Mode.Web ? (_dlActive ? BarWebDl : BarWeb) : _mode != Mode.Menu ? BarSub : _next != null && !GameFiles.NeedsSetup ? BarMainBack : BarMain,
            _mode == Mode.Menu ? "Files come from you or the official Friday Night Funkin' downloads only." : null);
        sb.End();
    }

    /// <summary>TopBar with a text title when the Funkin bold alphabet isn't installed yet.</summary>
    private void TopBar(string title, string kicker)
    {
        if (AtlasText.Bold != null) { FunkTheme.TopBar(title, _time, kicker); return; }
        FunkTheme.Box(0, 0, FunkUI.W, FunkTheme.TopH, FunkTheme.Ink);
        FunkTheme.Band(-20f, FunkTheme.TopH, 520f, 8f, -8f, FunkTheme.Yellow);
        FunkTheme.Band(500f, FunkTheme.TopH, 140f, 8f, -8f, FunkTheme.Orange);
        float x = FunkTheme.M + FunkTheme.Txt(title, FunkTheme.M, 16f, 32f, FunkTheme.Text) + 18f;
        if (kicker != null) FunkTheme.Stamp(kicker, x, 21f, FunkTheme.Yellow);
    }

    private void Tab(string s, float x, float y, Color c)
    {
        if (AtlasText.Bold != null) { FunkTheme.Tab(s, x, y, c, _time, 40f); return; }
        float w = FunkTheme.TextW(s, 22f) + 40f;
        FunkTheme.BandOutlined(x, y, w, 40f, 14f, c, 3f);
        FunkTheme.Txt(s, x + 20f, y + 9f, 22f, FunkTheme.Ink);
    }

    private PreloaderView InstallView()
    {
        var v = new PreloaderView { Alpha = 1f, Progress = _installer.Progress, Status = _installer.Status };
        if (_installer.Error != null)
        {
            v.Title = "Install failed"; v.StepLine = "Press A / Enter to go back"; v.Status = _installer.Error; return v;
        }
        if (_installer.Done)
        {
            v.Title = "Finishing up"; v.StepLine = $"4/4 {_screen.Ellipsis}"; v.Progress = 1f;
            v.Alpha = 1f - PreloaderScreen.EaseInOutCirc((_screen.Elapsed - Math.Max(0f, _doneAt)) / PreloaderScreen.FadeTime);
            return v;
        }
        string s = _installer.Status ?? "";
        var (t, step) = s.StartsWith("Importing") ? ("Installing assets", 2) : s.StartsWith("Downloading") || s.StartsWith("Connection") ? ("Downloading assets", 2)
            : s.StartsWith("Building") ? ("Building images", 3) : ("Preparing assets", 1);
        v.Title = t; v.StepLine = $"{step}/4 {_screen.Ellipsis}";
        return v;
    }

    private void Option(float x, float y, float w, float h, int i, bool focused, bool disabled, string title, string text, string stamp)
    {
        float pop = focused ? MathF.Max(0f, 1f - _sel / 0.18f) : 0f, s = 1f + (focused ? 0.02f + 0.03f * pop : 0f);
        FunkUI.Push(x + w / 2f, y + h / 2f, 0f, s, s);
        FunkTheme.Panel(x, y, w, h, focused ? FunkTheme.Yellow : disabled ? FunkTheme.NavyLo : FunkTheme.Navy, 1f, FunkTheme.Cut, FunkTheme.Outline, focused ? FunkTheme.Shadow + 2f : FunkTheme.Shadow);
        var tc = focused ? FunkTheme.Ink : disabled ? FunkTheme.Text3 : FunkTheme.Text;
        FunkTheme.TxtFit(title, x + 24f, y + 16f, 22f, tc, w - 48f - (stamp != null ? 140f : 0f));
        if (stamp != null) FunkTheme.Stamp(stamp, x + w - 24f, y + 14f, focused ? FunkTheme.Ink : FunkTheme.Yellow, 1f, 14f, 1f, !focused);
        float ty = y + (h < 90f ? 46f : 50f);
        foreach (var line in FunkUI.Wrap(text, w - 48f, 16f)) { FunkTheme.Txt(line, x + 24f, ty, 16f, focused ? FunkTheme.A(FunkTheme.Ink, 0.85f) : FunkTheme.Text2); ty += 21f; }
        FunkUI.Pop();
    }

    private void DrawMain()
    {
        FunkUI.Paragraph("FNF Mono Engine doesn't include the art, music and songs of Friday Night Funkin'. They belong to The Funkin' Crew. Choose a game version and how to get its files:",
            LX, 92f, LW, 18f, FunkTheme.Text);

        float vy = 170f;
        FunkTheme.Panel(LX, vy, LW, 56f, FunkTheme.NavyHi);
        FunkTheme.Txt("GAME VERSION", LX + 22f, vy + 19f, 18f, FunkTheme.Text2);
        var ver = Versions[_version];
        float cx = LX + LW - 190f;
        FunkTheme.Txt("<", cx - 120f, vy + 16f, 24f, FunkTheme.Yellow, 0.5f);
        FunkTheme.Txt(">", cx + 120f, vy + 16f, 24f, FunkTheme.Yellow, 0.5f);
        FunkTheme.Txt(ver.Label, cx, vy + 16f, 24f, FunkTheme.Text, 0.5f);
        if (_version == 0) FunkTheme.Stamp("RECOMMENDED", LX + 190f, vy + 15f, FunkTheme.Green);

        for (int i = 0; i < 4; i++)
            Option(LX, OptY + i * (OptH + OptGap), LW, OptH, i, i == _focus, false, (i + 1) + "  " + Options[i].Title, Options[i].Text, Options[i].Stamp);

        FunkTheme.Panel(RX, 170f, RW, 442f, FunkTheme.Navy);
        Tab("DETAILS", RX + 20f, 170f - 22f, FunkTheme.Cyan);
        float dy = 200f;
        void Line(string label, string value, Color? c = null)
        {
            FunkTheme.Txt(label, RX + 24f, dy, 15f, FunkTheme.Text3);
            dy += 20f;
            foreach (var l in FunkUI.Wrap(value, RW - 52f, 16f)) { FunkTheme.Txt(l, RX + 24f, dy, 16f, c ?? FunkTheme.Text); dy += 21f; }
            dy += 12f;
        }
        Line("VERSION", ver.Label + (ver.Note != null ? "  -  " + ver.Note : ""), _version == 0 ? FunkTheme.Green : null);
        if (_version != 0) Line("NOTE", ver.Status, ver.Planned ? FunkTheme.Orange : FunkTheme.Red);
        switch (_focus)
        {
            case 0:
                Line("FROM", "The official Friday Night Funkin' downloads (itch.io first). Every file is checked against " + ver.Label + ".");
                Line("SIZE", "One " + OfficialZip.Replace("funkin-", "").Replace(".zip", "") + " zip, about 900 MB. Needs 3 GB free.");
                Line("THEN", "The files are checked and installed. Nothing else is changed on your device.");
                break;
            case 1:
                Line("WHAT", "A real web browser inside the game. It starts on Google; type any address or search.");
                Line("YOU DO", "Download the game (" + OfficialZip + ", about 900 MB, FNF DOWNLOAD or ITCH.IO), or mods and custom art from GameBanana.");
                Line("THEN", "The game catches the download and installs it: the game files, or a mod / custom art into the mods folder.");
                break;
            case 2:
#if XBOX_UWP
                Line("YOU PICK", "The game's zip, on this device or a USB drive.");
#else
                Line("YOU PICK", "A zip, or the folder you unpacked it to.");
#endif
                Line("WORKS WITH", "Official builds from itch.io, Newgrounds and GitHub (Windows, Mac or Linux), and funkin.assets zips.");
                Line("THEN", "The engine copies the files it needs. Your copy is not changed.");
                break;
            default:
                Line("YOU PICK", "A folder or zip with custom files (FNF or Psych Engine layout).");
                Line("NEXT", "Choose ADD ON TOP or REPLACE EVERYTHING.");
                break;
        }
    }

    private void DrawLocal()
    {
        FunkUI.Paragraph(_pickFor == GameFiles.InstallKind.Overlay ? "Pick your custom pack: a zip or folder with files laid out like the game's (images, shared, songs, ...)."
            : _pickFor == GameFiles.InstallKind.Replace ? "Pick the game build to use as the whole game: a zip or folder of a FNF or Psych Engine build. Only its files are used; nothing is downloaded."
            : "Pick your copy of Friday Night Funkin' v0.8.1. Copies found on this device are listed first.", LX, 96f, 1120f, 18f, FunkTheme.Text);
        int wr = WebRows, n = _copies.Count + 1 + wr;
        float y = 150f, h = 74f;
        for (int i = 0; i < n && i < 6; i++)
        {
            bool web = i < wr, browse = i == n - 1;
            bool official = _pickFor == GameFiles.InstallKind.Official;
            string title = web ? (official ? "GITHUB PAGE IN THE GAME" : "GAMEBANANA IN THE GAME") : browse ? "BROWSE..." : Path.GetFileName(_copies[i - wr].TrimEnd('\\', '/'));
            string text = web ? (official ? "Don't have it yet? Open FunkinCrew's download page here and download " + OfficialZip + "."
                                          : "Find a pack on GameBanana right here. Download it and the game adds it.")
#if XBOX_UWP
                : browse ? "Pick the zip on this device or a USB drive."
#else
                : browse ? "Pick the zip, or any file inside its folder."
#endif
#if !FNF_CROSSPLATFORM && !XBOX_UWP
                + " You can also drag it onto this window."
#endif
                : _copies[i - wr];
            Option(LX, y, 1160f, h, i, i == _local, false, title, text, web ? "IN THE GAME" : browse ? null : "FOUND");
            y += h + 14f;
        }
        if (_scanning)
            FunkUI.Paragraph("Looking for copies on this device" + new string('.', 1 + (int)(_time * 2f) % 3), LX, y + 6f, 1160f, 16f, FunkTheme.Text3);
        else if (_copies.Count == 0 && _pickFor == GameFiles.InstallKind.Official)
            FunkUI.Paragraph(
#if XBOX_UWP
                "No copy was found in the game's folder. Use BROWSE to pick the zip (a USB drive works too). Get the game free at ninja-muffin24.itch.io/funkin or github.com/FunkinCrew/Funkin/releases.",
#else
                "No copy was found in Downloads, Desktop or the itch app. Get the game free at ninja-muffin24.itch.io/funkin or github.com/FunkinCrew/Funkin/releases.",
#endif
                LX, y + 6f, 1160f, 16f, FunkTheme.Text3);
    }

    private void DrawCustom()
    {
        FunkUI.Paragraph("How should your custom files be used?", LX, 96f, LW, 18f, FunkTheme.Text);
        bool inst = FsCI.Overlay.Installed;
        float h = inst ? 96f : 120f, step = inst ? 108f : 150f;
        for (int i = 0; i < 2; i++)
            Option(LX, 150f + i * step, 1120f, h, i, i == _custom, false, CustomModes[i].Title, CustomModes[i].Text, null);
        if (inst)
        {
            bool on = FsCI.Overlay.Enabled;
            Option(LX, 150f + 2 * step, 1120f, h, 2, _custom == 2, false, "CUSTOM FILES: " + (on ? "ON" : "OFF"),
                on ? $"{FsCI.Overlay.Count} custom files are used on top of the game files. Select to turn them off." : "The official files are used. Select to turn your custom files back on.", on ? "ON" : "OFF");
            Option(LX, 150f + 3 * step, 1120f, h, 3, _custom == 3, false, "REMOVE CUSTOM FILES", "Deletes the custom pack from the game. The official files stay.", null);
        }
        FunkUI.Paragraph("Only use files you are allowed to use. Custom packs are not checked by the engine.", LX, inst ? 590f : 480f, 1120f, 16f, FunkTheme.Text3);
    }

    private static readonly ButtonPrompts.Prompt[] BarMain =
    {
        ButtonPrompts.UpDown("MOVE"), ButtonPrompts.LeftRight("VERSION"), ButtonPrompts.Confirm("SELECT"),
    };
    private static readonly ButtonPrompts.Prompt[] BarMainBack =
    {
        ButtonPrompts.UpDown("MOVE"), ButtonPrompts.LeftRight("VERSION"), ButtonPrompts.Confirm("SELECT"), ButtonPrompts.Back("BACK"),
    };
    private static readonly ButtonPrompts.Prompt[] BarWeb =
    {
        ButtonPrompts.UpDown("FILES"), ButtonPrompts.Confirm("DOWNLOAD"), ButtonPrompts.Back("BACK"),
    };
    private static readonly ButtonPrompts.Prompt[] BarWebDl =
    {
        ButtonPrompts.Back("STOP DOWNLOAD"),
    };
    private static readonly ButtonPrompts.Prompt[] BarSub =
    {
        ButtonPrompts.UpDown("MOVE"), ButtonPrompts.Confirm("SELECT"), ButtonPrompts.Back("BACK"),
    };
}
