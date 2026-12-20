#if !FNF_CROSSPLATFORM && !XBOX_UWP
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Xna.Framework;
using FNF_MonoGame.Engine;
using WF = System.Windows.Forms;

namespace FNF_MonoGame.Scenes;

/// <summary>
/// Real web browser inside the game window (Windows): Microsoft Edge WebView2 hosted on the game's own form, between the
/// game's top bar and bottom bar. The player browses the real page (FunkinCrew's GitHub release, GameBanana for custom
/// packs) and clicks Download as usual; the download is caught (no Save dialog), saved to Content/_store/_download with
/// its progress shown in the game's bottom bar, then installed. Address bar, back/forward/reload and CLOSE are drawn by the
/// game above the page. Falls back to the drawn release page (GameFilesScene.Web.cs) when WebView2 isn't available.
/// Dev: FNF_GF_BROWSER=&lt;url&gt; opens it; FNF_GF_BROWSER_DL=&lt;url&gt; navigates there after load (starts a download).
/// </summary>
public sealed partial class GameFilesScene
{
    private WebView2 _wv;
    private WF.TextBox _addr;     // real, editable address bar (Enter = go; words = Google search)
    private const string HomePage = "https://www.google.com/";
    private string _wvUrl = "", _wvTitle = "";
    private bool _wvReady, _wvFailed, _wvShown;
    private static Task<CoreWebView2Environment> _envTask;

    private static string BrowserDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FNF_MonoEngine", "WebView2");

    /// <summary>Starts the browser engine in the background when the GAME FILES screen opens, so the first page
    /// doesn't sit blank for ~20 s the first time (WebView2 sets up its profile folder on first use).</summary>
    private static void PrewarmBrowser()
    {
        if (_envTask != null || !WebView2Available()) return;
        try { _envTask = CoreWebView2Environment.CreateAsync(null, BrowserDataDir); } catch { _envTask = null; }
    }
    private Rectangle _wvRect;
    private CoreWebView2DownloadOperation _wvDl;

    private static bool WebView2Available()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); } catch { return false; }
    }

    /// <summary>Opens <paramref name="url"/> in the in-game browser; false = WebView2 missing (caller falls back).</summary>
    private bool OpenBrowser(string url)
    {
        if (!WebView2Available()) { Console.WriteLine("[GAMEFILES] WebView2 runtime not found: using the built-in page"); return false; }
        var form = WF.Control.FromHandle(Game.Window.Handle) as WF.Form;
        if (form == null) return false;
        CloseBrowser();
        _wvReady = false; _wvFailed = false; _wvUrl = url; _wvTitle = "Loading...";
        _dlName = null; _dlError = null; _dlGot = 0; _dlTotal = 0;
        _wvShown = false;
        _wv = new WebView2 { Visible = false, DefaultBackgroundColor = System.Drawing.Color.White };
        form.Controls.Add(_wv);
        _wv.BringToFront();
        _addr = new WF.TextBox
        {
            BorderStyle = WF.BorderStyle.None, BackColor = System.Drawing.Color.FromArgb(13, 17, 23), ForeColor = System.Drawing.Color.FromArgb(218, 210, 240),
            Font = new System.Drawing.Font("Consolas", 12f), Text = url,
        };
        _addr.KeyDown += (s, e) =>
        {
            if (e.KeyCode != WF.Keys.Enter) return;
            e.Handled = e.SuppressKeyPress = true;
            Go(_addr.Text);
        };
        _wvRect = Rectangle.Empty;   // re-place the new controls (a reopened browser kept the old rect -> address box at 0,0)
        _addr.GotFocus += (s, e) => _addr.BeginInvoke((Action)(() => _addr.SelectAll()));
        form.Controls.Add(_addr);
        _addr.BringToFront();
        LayoutBrowser();
        _mode = Mode.Browser; _sel = 0f;
        _ = InitBrowser(url, BrowserDataDir);
        Console.WriteLine("[GAMEFILES] in-game browser: " + url);
        return true;
    }

    private async Task InitBrowser(string url, string dataDir)
    {
        try
        {
            var env = _envTask != null ? await _envTask : await CoreWebView2Environment.CreateAsync(null, dataDir);
            await _wv.EnsureCoreWebView2Async(env);
            var core = _wv.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NewWindowRequested += (s, e) => { e.Handled = true; if (e.Uri != "about:blank") core.Navigate(e.Uri); };   // target=_blank stays in the game
            await core.AddScriptToExecuteOnDocumentCreatedAsync(WindowOpenShim);   // empty window.open() + later location (itch.io downloads)
            core.SourceChanged += (s, e) => { _wvUrl = core.Source; if (_addr != null && !_addr.Focused) _addr.Text = core.Source; };
            core.DocumentTitleChanged += (s, e) => _wvTitle = core.DocumentTitle;
            core.DownloadStarting += OnDownloadStarting;
            core.NavigationCompleted += (s, e) => { if (!_wvShown) { _wvShown = true; _wv.Visible = true; } };
            core.ContentLoading += (s, e) => { if (!_wvShown) { _wvShown = true; _wv.Visible = true; } };
            core.Navigate(url);
            _wvReady = true;
            string dev = Environment.GetEnvironmentVariable("FNF_GF_BROWSER_DL");
            if (!string.IsNullOrEmpty(dev))
            {   // "url1|url2": one per browser opening (mod first, then the game files)
                int bar = dev.IndexOf('|');
                Environment.SetEnvironmentVariable("FNF_GF_BROWSER_DL", bar >= 0 ? dev.Substring(bar + 1) : null);
                await Task.Delay(4000); core.Navigate(bar >= 0 ? dev.Substring(0, bar) : dev);
            }
        }
        catch (Exception ex) { _wvFailed = true; Console.WriteLine("[GAMEFILES] browser failed: " + ex.Message); }
    }

    private void OnDownloadStarting(object sender, CoreWebView2DownloadStartingEventArgs e)
    {
        string name = Path.GetFileName(e.ResultFilePath);
        if (_dlActive) { e.Cancel = true; Toast("A download is already running."); return; }
        Directory.CreateDirectory(DownloadDir);
        string dest = Path.Combine(DownloadDir, name);
        try { if (File.Exists(dest)) File.Delete(dest); } catch { }
        e.ResultFilePath = dest;
        e.Handled = true;                                   // no Edge download bubble / Save dialog
        _wvDl = e.DownloadOperation;
        _dlName = name; _dlError = null; _dlGot = 0; _dlTotal = (long)(e.DownloadOperation.TotalBytesToReceive ?? 0); _dlActive = true;
        _dlStart = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        Console.WriteLine("[GAMEFILES] browser download: " + e.DownloadOperation.Uri + " -> " + dest);
        e.DownloadOperation.BytesReceivedChanged += (s, a) => { _dlGot = _wvDl.BytesReceived; if (_wvDl.TotalBytesToReceive is ulong t) _dlTotal = (long)t; };
        e.DownloadOperation.StateChanged += (s, a) =>
        {
            var op = (CoreWebView2DownloadOperation)s;
            if (op.State == CoreWebView2DownloadState.Completed) { _dlActive = false; _dlDone = dest; Console.WriteLine("[GAMEFILES] browser download finished: " + dest); }
            else if (op.State == CoreWebView2DownloadState.Interrupted)
            {
                _dlActive = false;
                _dlError = op.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled ? null : op.InterruptReason.ToString();
                Console.WriteLine("[GAMEFILES] browser download stopped: " + op.InterruptReason);
            }
        };
    }

    /// <summary>Address bar: a web address opens; anything else is a Google search.</summary>
    private void Go(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0 || _wv?.CoreWebView2 == null) return;
        string url = text.Contains("://") ? text
            : !text.Contains(' ') && text.Contains('.') ? "https://" + text
            : "https://www.google.com/search?q=" + Uri.EscapeDataString(text);
        try { _wv.CoreWebView2.Navigate(url); _wv.Focus(); } catch (Exception ex) { Console.WriteLine("[GAMEFILES] go: " + ex.Message); }
    }

    private void CloseBrowser()
    {
        try { if (_addr != null) { _addr.Parent?.Controls.Remove(_addr); _addr.Dispose(); } } catch { }
        _addr = null;
        if (_wv == null) return;
        try { if (_dlActive) _wvDl?.Cancel(); } catch { }
        try { _wv.Parent?.Controls.Remove(_wv); _wv.Dispose(); } catch { }
        _wv = null; _wvDl = null; _dlActive = false;
        try { WF.Control.FromHandle(Game.Window.Handle)?.Focus(); } catch { }
    }

    /// <summary>Keeps the page between the game's top bar + address bar and the bottom bar, for any window size.</summary>
    private void LayoutBrowser()
    {
        if (_wv == null) return;
        var cb = Game.Window.ClientBounds;
        float s = Math.Min(cb.Width / 1280f, cb.Height / 720f), ox = (cb.Width - 1280f * s) / 2f, oy = (cb.Height - 720f * s) / 2f;
        var r = new Rectangle((int)(ox + 20f * s), (int)(oy + BrowserTop * s), (int)(1240f * s), (int)((BrowserBottom - BrowserTop) * s));
        if (r == _wvRect) return;
        _wvRect = r;
        _wv.SetBounds(r.X, r.Y, r.Width, r.Height);
        if (_addr != null)
        {
            _addr.Font = new System.Drawing.Font("Consolas", Math.Max(8f, 12f * s));
            _addr.SetBounds((int)(ox + 168f * s), (int)(oy + 87f * s), (int)(528f * s), (int)(22f * s));
        }
    }

    private const float BrowserTop = 124f, BrowserBottom = 612f;

    private (Rectangle Back, Rectangle Fwd, Rectangle Reload, Rectangle Close) BrowserButtons()
        => (new Rectangle(28, 80, 36, 34), new Rectangle(70, 80, 36, 34), new Rectangle(112, 80, 36, 34), new Rectangle(1152, 80, 100, 34));

    // bookmarks next to the address bar
    private static readonly (string Label, string Url)[] Bookmarks =
    {
        ("GOOGLE", HomePage),
        ("FNF DOWNLOAD", "https://github.com/FunkinCrew/Funkin/releases/tag/v0.8.1"),
        ("ITCH.IO", "https://ninja-muffin24.itch.io/funkin"),
        ("GAMEBANANA", "https://gamebanana.com/games/8694"),
    };
    private static readonly int[] BookmarkX = { 712, 788, 896, 970 }, BookmarkW = { 72, 104, 70, 94 };
    private static Rectangle BookmarkRect(int i) => new(BookmarkX[i], 80, BookmarkW[i], 34);

    private void UpdateBrowser()
    {
        LayoutBrowser();
        if (HandleBrowserDownload()) return;
        var b = BrowserButtons();
        var m = MouseVirtual;
        bool click = Input.MouseLeftPressed;
        bool padBack = Input.IsGamePadPressed(Microsoft.Xna.Framework.Input.Buttons.B);
        // keyboard Back (Esc / Backspace) only while the page and the address bar don't have the keyboard:
        // Backspace in a text box must delete text, not close the browser
        bool typing = (_wv?.ContainsFocus ?? false) || (_addr?.Focused ?? false);
        bool keyBack = !typing && Input.IsPressed(Microsoft.Xna.Framework.Input.Keys.Escape);
        if (click && b.Close.Contains((int)m.X, (int)m.Y) || padBack || keyBack)
        {
            CloseBrowser(); _mode = _pickFor == GameFiles.InstallKind.Official ? Mode.Menu : Mode.Custom; _sel = 0f; return;
        }
        var core = _wvReady ? _wv?.CoreWebView2 : null;
        if (core == null || !click) return;
        if (b.Back.Contains((int)m.X, (int)m.Y) && core.CanGoBack) core.GoBack();
        else if (b.Fwd.Contains((int)m.X, (int)m.Y) && core.CanGoForward) core.GoForward();
        else if (b.Reload.Contains((int)m.X, (int)m.Y)) core.Reload();
        else for (int i = 0; i < Bookmarks.Length; i++) if (BookmarkRect(i).Contains((int)m.X, (int)m.Y)) { core.Navigate(Bookmarks[i].Url); break; }
    }

    private void DrawBrowser()
    {
        var b = BrowserButtons();
        var core = _wvReady ? _wv?.CoreWebView2 : null;
        // browser toolbar (drawn by the game, above the real page)
        FunkTheme.Panel(16f, 74f, 1248f, 546f, new Color(22, 27, 34), 1f, 8f);
        void Btn(Rectangle r, string t, bool on) { FunkTheme.Panel(r.X, r.Y, r.Width, r.Height, new Color(33, 38, 45), 1f, 5f, 1.5f, 0f, new Color(48, 54, 61)); FunkTheme.Txt(t, r.X + r.Width / 2f, r.Y + 7f, 18f, on ? FunkTheme.Text : new Color(80, 86, 94), 0.5f); }
        Btn(b.Back, "<", core?.CanGoBack ?? false);
        Btn(b.Fwd, ">", core?.CanGoForward ?? false);
        Btn(b.Reload, "C", core != null);
        FunkTheme.Panel(158f, 80f, 546f, 34f, new Color(13, 17, 23), 1f, 6f, 1.5f, 0f, new Color(48, 54, 61));
        if (_addr == null) FunkTheme.TxtFit(_wvUrl, 172f, 88f, 16f, FunkTheme.Text2, 520f);
        for (int i = 0; i < Bookmarks.Length; i++)
        {
            var r = BookmarkRect(i);
            FunkTheme.Panel(r.X, r.Y, r.Width, r.Height, new Color(33, 38, 45), 1f, 5f, 1.5f, 0f, new Color(48, 54, 61));
            FunkTheme.Txt(Bookmarks[i].Label, r.X + r.Width / 2f, r.Y + 10f, 13f, FunkTheme.Text, 0.5f);
        }
        FunkTheme.Panel(b.Close.X, b.Close.Y, b.Close.Width, b.Close.Height, FunkTheme.Red, 1f, 5f, 2f, 0f);
        FunkTheme.Txt("CLOSE", b.Close.X + b.Close.Width / 2f, b.Close.Y + 8f, 17f, FunkTheme.Text, 0.5f);
        if (!_wvShown && !_wvFailed)
            FunkTheme.Txt("Starting the browser" + new string('.', 1 + (int)(_time * 2f) % 3), 640f, 340f, 24f, FunkTheme.Text2, 0.5f);
        if (_wvFailed) FunkTheme.Txt("The browser couldn't start. Close it and use INSTALL FROM MY FILES.", 40f, 300f, 20f, FunkTheme.Red);

        // download status under the page
        float y = 626f;
        if (_checking != null)
            FunkTheme.TxtFit("Checking " + _dlName + new string('.', 1 + (int)(_time * 2f) % 3), 30f, y, 15f, FunkTheme.Green, 1220f);
        else if (_dlName != null && (_dlActive || _dlError != null))
        {
            float pr = _dlTotal > 0 ? (float)_dlGot / _dlTotal : 0f;
            double el = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency - _dlStart;
            double speed = el > 0.5 ? _dlGot / el : 0;
            string info = _dlError != null ? "Download failed: " + _dlError
                : $"Downloading {_dlName}   {Mb(_dlGot)} / {(_dlTotal > 0 ? Mb(_dlTotal) : "?")}" + (speed > 0 && _dlTotal > 0 ? $"   {Mb((long)speed)}/s   {TimeSpan.FromSeconds((_dlTotal - _dlGot) / speed):m\\:ss} left" : "");
            FunkTheme.TxtFit(info, 30f, y, 15f, _dlError != null ? FunkTheme.Red : FunkTheme.Text, 700f);
            FunkTheme.Progress(760f, y + 2f, 490f, pr, 14f, FunkTheme.Green);
        }
        else if (_modWaiting != null && GameFiles.NeedsSetup)
        {
            FunkTheme.TxtFit(_modWaiting + " is installed. Now download the game files yourself: FNF DOWNLOAD or ITCH.IO (" + OfficialZip + ").", 30f, y - 2f, 15f, FunkTheme.Green, 1220f);
            FunkTheme.TxtFit("The game installs them when the download is done, then starts with your mod.", 30f, y + 18f, 14f, FunkTheme.Text2, 1220f);
        }
        else
            FunkTheme.TxtFit(_pickFor == GameFiles.InstallKind.Official
                ? "Download the game (" + OfficialZip + ") or custom art / a reskin pack (zip, 7z, rar). The game installs it."
                : "Download custom art or a reskin pack (zip, 7z, rar). The game adds it when the download is done.", 30f, y, 15f, FunkTheme.Text2, 1220f);
    }
}
#endif
