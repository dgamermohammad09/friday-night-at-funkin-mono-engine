using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using FNF_MonoGame.Engine;

namespace FNF_MonoGame.Scenes;

/// <summary>
/// In-game GitHub page (no system browser): the official FunkinCrew/Funkin release page for the chosen version, read from
/// the GitHub API (title, date, notes, the release's files with sizes) and drawn like a web page inside the game. DOWNLOAD
/// on a file downloads it inside the engine (progress bar, resumable) and installs it like INSTALL FROM MY COMPUTER.
/// Controls: Up/Down = files (and scroll the notes with the right stick / PgUp-PgDn / mouse wheel), A = download, B = back.
/// Dev: FNF_GF_WEB=1 opens it; FNF_GF_WEB_FILE=&lt;name&gt; starts that file's download.
/// </summary>
public sealed partial class GameFilesScene
{
    private sealed class WebAsset { public string Name, Url; public long Size; public bool Usable; }
    private sealed class WebPage
    {
        public string Title, Date, Url, Error;
        public List<string> Notes = new();
        public List<WebAsset> Assets = new();
    }

    private WebPage _page;
    private volatile bool _pageLoading;
    private int _webFocus;
    private float _webScroll;
    private string _webTag = "v0.8.1";
    // in-game download
    private volatile string _dlName, _dlError;
    private long _dlGot, _dlTotal;
    private volatile bool _dlActive;
    private double _dlStart;
    private CancellationTokenSource _dlCancel;

    private static string DownloadDir => Path.Combine(GameFiles.ContentDir, "_store", "_download");

    private void OpenWebPage(string tag)
    {
        _webTag = tag; _page = null; _pageLoading = true; _webFocus = 0; _webScroll = 0f;
        _mode = Mode.Web; _sel = 0f;
        Task.Run(async () =>
        {
            var page = new WebPage { Url = $"github.com/FunkinCrew/Funkin/releases/tag/{tag}" };
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                http.DefaultRequestHeaders.Add("User-Agent", "FNF-MonoGame-Engine");
                http.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
                string json = await http.GetStringAsync($"https://api.github.com/repos/FunkinCrew/Funkin/releases/tags/{tag}");
                var o = Newtonsoft.Json.Linq.JObject.Parse(json);
                page.Title = (string)o["name"] ?? tag;
                page.Date = DateTime.TryParse((string)o["published_at"], out var d) ? d.ToString("MMMM d, yyyy") : "";
                page.Notes = Markdown((string)o["body"] ?? "");
                foreach (var a in o["assets"] ?? new Newtonsoft.Json.Linq.JArray())
                {
                    string n = (string)a["name"];
                    page.Assets.Add(new WebAsset { Name = n, Url = (string)a["browser_download_url"], Size = (long)a["size"],
                        Usable = n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) });
                }
                // the file for this PC first
                page.Assets = page.Assets.OrderByDescending(a => a.Name.Equals(OfficialZip, StringComparison.OrdinalIgnoreCase)).ThenByDescending(a => a.Usable).ToList();
                if (page.Assets.Count == 0) page.Error = "This release has no files to download. Pick another version.";
            }
            catch (Exception ex) { page.Error = "Couldn't load the page. Check your internet connection.\n(" + ex.Message + ")"; Console.WriteLine("[GAMEFILES] web page: " + ex.Message); }
            _page = page; _pageLoading = false;
            Console.WriteLine($"[GAMEFILES] web page {page.Url}: {page.Assets.Count} files" + (page.Error != null ? " (" + page.Error.Split('\n')[0] + ")" : ""));
            string devFile = _autoFile ?? Environment.GetEnvironmentVariable("FNF_GF_WEB_FILE");
            _autoFile = null;
            if (!string.IsNullOrEmpty(devFile)) { int i = page.Assets.FindIndex(a => a.Name == devFile); if (i >= 0) { _webFocus = i; _devStartDownload = true; } }
        });
    }
    private volatile bool _devStartDownload;
    private string _autoFile;   // option 1: start this release file's download as soon as the page is loaded

    /// <summary>Option 1: downloads the official release zip in one piece (fast CDN, ~1-2 min) instead of ~2000 single files
    /// from raw.githubusercontent (~16 min); installed like a local copy. Falls back to single files if the page can't load.</summary>
    private void StartOfficialDownload()
    {
        _pickFor = GameFiles.InstallKind.Official;
        StartInstall(null);   // Installer.FastZip: official zip from itch.io / GitHub, hash-checked, rest file by file
    }

    /// <summary>GitHub release notes (markdown) -> plain lines: headings in caps, links -> their text, list bullets kept.</summary>
    private static List<string> Markdown(string md)
    {
        var lines = new List<string>();
        foreach (var raw in md.Replace("\r", "").Split('\n'))
        {
            string l = raw.TrimEnd();
            l = Regex.Replace(l, @"!\[[^\]]*\]\([^)]*\)", "");          // images
            l = Regex.Replace(l, @"\[([^\]]*)\]\([^)]*\)", "$1");        // links
            l = Regex.Replace(l, @"(\*\*|__|`)", "");
            l = Regex.Replace(l, @"(?<!\w)_(.+?)_(?!\w)", "$1");
            if (l.StartsWith("#")) l = "#" + l.TrimStart('#').Trim().ToUpperInvariant();
            else if (l.TrimStart().StartsWith("- ") || l.TrimStart().StartsWith("* ")) l = "  •  " + l.TrimStart().Substring(2);
            if (l.Length == 0 && (lines.Count == 0 || lines[lines.Count - 1].Length == 0)) continue;
            lines.Add(l);
        }
        return lines;
    }

    private void StartWebDownload(WebAsset a)
    {
        if (_dlActive || a == null) return;
        if (!a.Usable) { Toast("That's a Mac disk image. Pick a .zip file."); return; }
        _dlName = a.Name; _dlError = null; _dlGot = 0; _dlTotal = a.Size; _dlActive = true;
        _dlStart = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        _dlCancel = new CancellationTokenSource();
        string dest = Path.Combine(DownloadDir, a.Name);
        try { Audio.PlaySound("confirmMenu"); } catch { }
        Console.WriteLine("[GAMEFILES] in-game download " + a.Url);
        Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(DownloadDir);
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
                http.DefaultRequestHeaders.Add("User-Agent", "FNF-MonoGame-Engine");
                string part = dest + ".part";
                for (int attempt = 1; ; attempt++)
                {
                    long have = File.Exists(part) ? new FileInfo(part).Length : 0;
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, a.Url);
                        if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);   // resume
                        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, _dlCancel.Token);
                        if (!resp.IsSuccessStatusCode) throw new HttpRequestException("HTTP " + (int)resp.StatusCode);
                        bool partial = have > 0 && resp.StatusCode == System.Net.HttpStatusCode.PartialContent;
                        if (!partial) have = 0;
                        using var s = await resp.Content.ReadAsStreamAsync();
                        using var d = new FileStream(part, partial ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
                        var buf = new byte[1 << 16]; int r; _dlGot = have;
                        while ((r = await s.ReadAsync(buf, 0, buf.Length, _dlCancel.Token)) > 0) { await d.WriteAsync(buf, 0, r, _dlCancel.Token); Interlocked.Add(ref _dlGot, r); }
                        break;
                    }
                    catch (Exception ex) when (attempt < 20 && !_dlCancel.IsCancellationRequested)
                    {
                        Console.WriteLine($"[GAMEFILES] download retry {attempt}: {ex.Message}");
                        await Task.Delay(Math.Min(15000, 2000 * attempt), _dlCancel.Token);
                    }
                }
                if (new FileInfo(part).Length < a.Size) throw new IOException("The download stopped early. Try again.");
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(part, dest);
                Console.WriteLine("[GAMEFILES] in-game download finished: " + dest);
                _dlDone = dest;
            }
            catch (OperationCanceledException) { _dlError = null; Console.WriteLine("[GAMEFILES] download cancelled"); }
            catch (Exception ex) { _dlError = ex.Message; Console.WriteLine("[GAMEFILES] download failed: " + ex.Message); }
            finally { _dlActive = false; }
        });
    }
    private volatile string _dlDone;

    private void UpdateWeb()
    {
        if (_devStartDownload) { _devStartDownload = false; StartWebDownload(_page?.Assets.ElementAtOrDefault(_webFocus)); }
        if (_dlDone != null)
        {
            string z = _dlDone; _dlDone = null;
            _pickFor = GameFiles.InstallKind.Official;
            _deleteAfterInstall = z;
            StartCopy(z);
            return;
        }
        if (_dlActive)
        {
            if (Input.BackPressed) { _dlCancel?.Cancel(); Toast("Download stopped. DOWNLOAD again to continue where it stopped."); }
            return;
        }
        if (Input.BackPressed) { _mode = Mode.Menu; _sel = 0f; return; }
        var p = _page;
        if (p == null) return;
        if (p.Error != null) { if (Input.ConfirmPressed) StartInstall(null); return; }   // page/zip failed: single files instead
        if (Input.UpPressed && p.Assets.Count > 0) Move(ref _webFocus, p.Assets.Count, -1);
        if (Input.DownPressed && p.Assets.Count > 0) Move(ref _webFocus, p.Assets.Count, 1);
        float scroll = 0f;
        try { scroll = -Microsoft.Xna.Framework.Input.GamePad.GetState(PlayerIndex.One).ThumbSticks.Right.Y * 14f; } catch { }
        var kb = Microsoft.Xna.Framework.Input.Keyboard.GetState();
        if (kb.IsKeyDown(Microsoft.Xna.Framework.Input.Keys.PageDown)) scroll += 12f;
        if (kb.IsKeyDown(Microsoft.Xna.Framework.Input.Keys.PageUp)) scroll -= 12f;
        _webScroll = Math.Max(0f, _webScroll + scroll);
        if (Input.ConfirmPressed && p.Assets.Count > 0) StartWebDownload(p.Assets[_webFocus]);
    }
    private string _deleteAfterInstall;

    private static string Mb(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.00} GB" : $"{b / (double)(1 << 20):0.0} MB";

    // ------------------------------------------------------------------ draw: a browser window inside the game
    private void DrawWeb()
    {
        const float X = 40f, Y = 84f, W = 1200f, H = 576f;
        // window chrome
        FunkTheme.Panel(X, Y, W, H, new Color(13, 17, 23), 1f, 10f);
        FunkTheme.Box(X, Y, W, 46f, new Color(22, 27, 34));
        FunkTheme.Box(X, Y + 46f, W, 1f, new Color(48, 54, 61));
        FunkTheme.Txt("<", X + 18f, Y + 12f, 20f, FunkTheme.Text3);
        FunkTheme.Txt(">", X + 44f, Y + 12f, 20f, new Color(70, 76, 84));
        FunkTheme.Txt("C", X + 72f, Y + 12f, 20f, FunkTheme.Text3);
        FunkTheme.Panel(X + 104f, Y + 9f, W - 124f, 28f, new Color(13, 17, 23), 1f, 6f, 1.5f, 0f, new Color(48, 54, 61));
        FunkTheme.Txt("https://" + (_page?.Url ?? $"github.com/FunkinCrew/Funkin/releases/tag/{_webTag}"), X + 120f, Y + 15f, 16f, FunkTheme.Text2);
        FunkTheme.Txt("SECURE", X + W - 30f, Y + 16f, 13f, FunkTheme.Green, 1f);

        float cx = X + 36f, cy = Y + 66f;
        var p = _page;
        if (p == null || _pageLoading)
        {
            FunkTheme.Txt("Loading" + new string('.', 1 + (int)(_time * 2f) % 3), cx, cy + 20f, 22f, FunkTheme.Text2);
            return;
        }
        if (p.Error != null)
        {
            float ey = cy + 20f;
            foreach (var l in p.Error.Split('\n')) { FunkTheme.Txt(l, cx, ey, 18f, FunkTheme.Red); ey += 28f; }
            FunkTheme.Txt("Press A / Enter to download the files one by one instead (slower).", cx, ey + 10f, 18f, FunkTheme.Text2);
            return;
        }
        // page header
        FunkTheme.Txt("FunkinCrew / Funkin", cx, cy, 16f, new Color(88, 166, 255));
        FunkTheme.Txt(p.Title, cx, cy + 24f, 30f, Color.White);
        if (_webTag == "v0.8.1") FunkTheme.Stamp("RECOMMENDED", cx + FunkTheme.TextW(p.Title, 30f) + 18f, cy + 30f, FunkTheme.Green);
        FunkTheme.Txt("Released " + p.Date, cx, cy + 64f, 15f, FunkTheme.Text3);

        // assets column (right) - the part the player uses
        float ax = X + W - 470f, ay = cy;
        FunkTheme.Txt("ASSETS", ax, ay, 18f, Color.White);
        FunkTheme.Txt(p.Assets.Count.ToString(), ax + 80f, ay, 18f, FunkTheme.Text3);
        ay += 34f;
        for (int i = 0; i < p.Assets.Count; i++)
        {
            var a = p.Assets[i];
            bool f = i == _webFocus, mine = a.Name.Equals(OfficialZip, StringComparison.OrdinalIgnoreCase);
            float rowH = 74f;
            FunkTheme.Panel(ax, ay, 440f, rowH, f ? new Color(33, 38, 45) : new Color(22, 27, 34), 1f, 6f, f ? 2.5f : 1.5f, 0f, f ? FunkTheme.Yellow : new Color(48, 54, 61));
            FunkTheme.TxtFit(a.Name, ax + 16f, ay + 12f, 17f, a.Usable ? new Color(88, 166, 255) : FunkTheme.Text3, 300f);
            FunkTheme.Txt(Mb(a.Size) + (mine ? "  -  for this device" : !a.Usable ? "  -  Mac only" : ""), ax + 16f, ay + 40f, 14f, mine ? FunkTheme.Green : FunkTheme.Text3);
            bool downloadingThis = (_dlActive || _dlGot > 0) && _dlName == a.Name;
            if (!downloadingThis)
                FunkTheme.Button(ax + 440f - 128f, ay + 18f, 112f, 38f, "DOWNLOAD", f, a.Usable);
            ay += rowH + 10f;
        }

        // download progress (under the files)
        if (_dlName != null && (_dlActive || _dlError != null))
        {
            ay += 6f;
            float pr = _dlTotal > 0 ? (float)Interlocked.Read(ref _dlGot) / _dlTotal : 0f;
            double el = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency - _dlStart;
            double speed = el > 0.5 ? Interlocked.Read(ref _dlGot) / el : 0;
            FunkTheme.Txt(_dlError != null ? "Download failed: " + _dlError : $"Downloading {_dlName}...", ax, ay, 15f, _dlError != null ? FunkTheme.Red : FunkTheme.Text);
            FunkTheme.Progress(ax, ay + 26f, 440f, pr, 14f, FunkTheme.Green);
            if (_dlError == null)
            {
                string eta = speed > 0 ? $"  -  {Mb((long)speed)}/s  -  {TimeSpan.FromSeconds((_dlTotal - _dlGot) / speed):m\\:ss} left" : "";
                FunkTheme.Txt($"{Mb(Interlocked.Read(ref _dlGot))} / {Mb(_dlTotal)}{eta}", ax, ay + 48f, 14f, FunkTheme.Text3);
            }
        }

        // release notes (left, scrollable), clipped to the page area
        float nx = cx, ny = cy + 100f, nw = ax - cx - 40f, bottom = Y + H - 16f;
        float y = ny - _webScroll;
        int shown = 0;
        foreach (var raw in p.Notes)
        {
            bool head = raw.StartsWith("#");
            string text = head ? raw.Substring(1) : raw;
            float size = head ? 19f : 15f, lh = head ? 30f : 21f;
            if (text.Length == 0) { y += 10f; continue; }
            foreach (var l in FunkUI.Wrap(text, nw, size))
            {
                if (y >= ny - 2f && y + lh <= bottom) { FunkTheme.Txt(l, nx, y, size, head ? Color.White : FunkTheme.Text2); shown++; }
                y += lh;
            }
            if (head) y += 4f;
        }
        float maxScroll = Math.Max(0f, (y + _webScroll) - bottom + 10f);
        if (_webScroll > maxScroll) _webScroll = maxScroll;
        if (maxScroll > 0f)
        {
            float trackH = bottom - ny, thumb = Math.Max(30f, trackH * trackH / (trackH + maxScroll));
            FunkTheme.Box(ax - 20f, ny, 4f, trackH, new Color(33, 38, 45));
            FunkTheme.Box(ax - 20f, ny + (trackH - thumb) * (_webScroll / maxScroll), 4f, thumb, FunkTheme.Text3);
        }
    }
}
