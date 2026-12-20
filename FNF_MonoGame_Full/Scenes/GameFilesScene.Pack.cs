#if !FNF_CROSSPLATFORM
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using FNF_MonoGame.Engine;

namespace FNF_MonoGame.Scenes;

/// <summary>What a file downloaded in the in-game browser is (the official game, a mod, custom art) and the mod install
/// that follows. Shared by the Windows browser (GameFilesScene.Browser.cs, WebView2) and the UWP / Xbox one
/// (GameFilesScene.Uwp.cs, XAML WebView).</summary>
public sealed partial class GameFilesScene
{
    /// <summary>Injected into every page of the in-game browser. Pages that open a download in a new window first open
    /// an EMPTY window and set its location later (itch.io "No thanks, just take me to the downloads": window.open(),
    /// then w.location = url after an XHR). The browser keeps everything in one page, so window.open returns a stand-in
    /// window whose location navigates this page (before: the page went to about:blank / the script threw).</summary>
    private const string WindowOpenShim =
        "(function(){if(window.__fnfOpen)return;window.__fnfOpen=1;" +
        "var go=function(u){try{if(u&&String(u)!=='about:blank')window.location.href=String(u);}catch(e){}};" +
        "window.open=function(u){if(u&&String(u)!=='about:blank'){go(u);return window;}" +
        "var loc={assign:go,replace:go,reload:function(){},toString:function(){return 'about:blank';}};" +
        "Object.defineProperty(loc,'href',{get:function(){return 'about:blank';},set:go});" +
        "var w={closed:false,opener:window,close:function(){},focus:function(){},blur:function(){},postMessage:function(){}," +
        "document:{write:function(){},writeln:function(){},open:function(){},close:function(){},title:''}};" +
        "Object.defineProperty(w,'location',{get:function(){return loc;},set:go});return w;};})();";

    /// <summary>A finished browser download (_dlDone): checked off the game thread, then the official game installs,
    /// anything else installs as a mod. True while this is busy (the browser waits).</summary>
    private bool HandleBrowserDownload()
    {
        if (_dlDone != null)
        {
            string z = _dlDone; _dlDone = null;
            // what is it? (unpacking + checking old reskins can take a few seconds: not on the game thread)
            _checking = Task.Run(() => CheckDownload(z));
            _dlName = Path.GetFileName(z);
        }
        if (_checking == null) return false;
        if (!_checking.IsCompleted) return true;
        var (file, kind) = (_checking.Result.File, _checking.Result.Kind);
        _checking = null;
        if (kind == 1) { CloseBrowser(); _deleteAfterInstall = file; _pickFor = GameFiles.InstallKind.Official; StartCopy(file); return true; }
        if (kind == 0)
        {
            _dlError = Path.GetFileName(file) + " isn't a mod or FNF art. Try another download.";
            CleanPack(file);
            return true;
        }
        // anything that isn't the game installs as a mod (mods folder, turned on) - no other choice
        CloseBrowser();
        _packFile = file; _mode = Mode.PackPick; _sel = 0f;
        _packJob = GameBanana.InstallLocalArchive(file, _packPage, Path.GetFileNameWithoutExtension(file));
        return true;
    }

    // ------------------------------------------------------------------ custom art / mod downloaded: how to use it
    private string _packFile, _packArt, _packPage;   // archive, folder ADD ON TOP / REPLACE read from, page it came from
    private int _packPick, _packMapped;
    private bool _packIsMod;
    private GameBanana.Job _packJob;
    private string _packExtra;
    private string _modWaiting;   // mod installed, game files not yet: the browser tells the player to download them                      // old reskins: character definitions + sheets (content paths)
    private Task<(string File, int Kind)> _checking; // Kind: 0 = unusable, 1 = the official game, 2 = mod / custom art

    /// <summary>What a downloaded archive is: the official game, a mod (V-Slice _polymod_meta.json / Psych pack.json / scripts),
    /// art in the game's layout (images/, shared/, ...), or an old reskin (loose BOYFRIEND.png ...: matched by name, and old
    /// sprite sheets get their character definitions back so they really show).</summary>
    private (string, int) CheckDownload(string z)
    {
        try
        {
            using (var official = GameFiles.Source.Open(z, out _, false)) if (official != null) return (z, 1);
        }
        catch { }
        _packPage = _wvUrl; _packArt = null; _packMapped = 0; _packIsMod = false; _packExtra = null;
        string dir = GameFiles.Source.Unpack(z, out string err);
        if (dir == null) { Console.WriteLine("[GAMEFILES] " + err); return (z, 0); }
        string[] all;
        try { all = Directory.GetFiles(dir, "*", SearchOption.AllDirectories); } catch { return (z, 0); }
        // a mod adds things (songs, scripts, new characters); a reskin only swaps files the game already has
        bool scripted = all.Any(f => Path.GetFileName(f).Equals("_polymod_meta.json", StringComparison.OrdinalIgnoreCase)
                               || Path.GetFileName(f).Equals("pack.json", StringComparison.OrdinalIgnoreCase)
                               || f.EndsWith(".hxc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".hx", StringComparison.OrdinalIgnoreCase)
                               || f.EndsWith(".hscript", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)
                               || f.Replace('\\', '/').IndexOf("/songs/", StringComparison.OrdinalIgnoreCase) >= 0
                               || f.Replace('\\', '/').IndexOf("/weeks/", StringComparison.OrdinalIgnoreCase) >= 0);
        var known = GameFiles.Source.GameFileNames();
        var art = all.Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                              || f.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).ToList();
        int same = art.Count(f => known.Contains(Path.GetFileName(f)));
        _packIsMod = scripted || (art.Count > 0 && same * 2 < art.Count);
        Console.WriteLine($"[GAMEFILES] pack files: {art.Count} art/data, {same} replace game files, scripted={scripted}");
        using (var src = GameFiles.Source.Open(dir, out _, true))
            if (src != null) _packArt = dir;
        string extra = dir + "_legacy";
        try { if (Directory.Exists(extra)) Directory.Delete(extra, true); } catch { }
        int legacy = 0;   // browser downloads install as mods only
        if (legacy > 0) _packExtra = extra;
        if (_packArt == null) _packArt = GameFiles.Source.MapLoosePack(dir, out _packMapped);
        if (_packArt == null && legacy > 0)
        {   // only old sheets: an empty game layout + the extra files
            _packArt = dir + "_mapped";
            Directory.CreateDirectory(Path.Combine(_packArt, "preload")); Directory.CreateDirectory(Path.Combine(_packArt, "shared"));
        }
        Console.WriteLine($"[GAMEFILES] downloaded {Path.GetFileName(z)}: mod={_packIsMod} art={_packArt != null} loose={_packMapped} oldReskin={legacy}");
        // a Psych-style pack that only swaps old sprite sheets is a reskin: ADD ON TOP is what makes it show in the normal game
        bool polymod = all.Any(f => Path.GetFileName(f).Equals("_polymod_meta.json", StringComparison.OrdinalIgnoreCase));
        if (legacy > 0 && !polymod && !all.Any(f => f.Replace('\\', '/').IndexOf("/songs/", StringComparison.OrdinalIgnoreCase) >= 0)) _packIsMod = false;
        _packPick = _packIsMod || _packArt == null ? 0 : 1;
        return (z, _packIsMod || _packArt != null ? 2 : 0);
    }

    /// <summary>Mod install from the browser (anything that isn't the game files goes into the mods folder).</summary>
    private void UpdatePackPick()
    {
        if (_packJob == null || !_packJob.Done) return;
        var j = _packJob; _packJob = null;
        CleanPackFiles();
        if (j.Error != null) { _mode = Mode.Menu; _sel = 0f; Toast("Couldn't install the mod: " + j.Error); return; }
        Console.WriteLine("[GAMEFILES] mod " + j.Result + " installed from the browser");
        if (!GameFiles.NeedsSetup) { Restart(); return; }   // game files already there: straight into the game with the mod
        // a mod only changes parts of the game: the original files download automatically (like option 1), then the game
        // restarts with the mod on
        Console.WriteLine("[GAMEFILES] mod installed, downloading the original game files from GitHub");
        StartOfficialDownload();
    }

    private void CleanPackFiles() { if (_packFile != null) CleanPack(_packFile); _packFile = null; }

    /// <summary>Deletes a downloaded archive and everything unpacked / built from it.</summary>
    internal static void CleanPack(string z)
    {
        string unpacked = Path.Combine(Path.GetDirectoryName(z), Path.GetFileNameWithoutExtension(z) + "_unpacked");
        try { File.Delete(z); } catch { }
        foreach (var d in new[] { unpacked, unpacked + "_mapped", unpacked + "_legacy" })
            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
    }

    private void DrawPackPick()
    {
        FunkTheme.Panel(LX, 130f, 1160f, 170f, FunkTheme.Navy);
        Tab("INSTALLING THE MOD", LX + 24f, 108f, FunkTheme.Yellow);
        FunkTheme.TxtFit(Path.GetFileName(_packFile ?? ""), LX + 30f, 152f, 24f, FunkTheme.Text, 1100f);
        FunkTheme.Txt((_packJob?.Status ?? "Installing") + (_packJob != null && _packJob.Progress < 0f ? new string('.', 1 + (int)(_time * 2f) % 3) : ""), LX + 30f, 196f, 18f, FunkTheme.Green);
        FunkTheme.Progress(LX + 30f, 246f, 1100f, _packJob != null && _packJob.Progress >= 0f ? _packJob.Progress : (_time * 0.5f) % 1f, 16f, FunkTheme.Green);
    }

}
#endif
