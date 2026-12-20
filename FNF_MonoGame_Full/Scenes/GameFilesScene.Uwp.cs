#if XBOX_UWP
using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using FNF_MonoGame.Engine;
using Windows.UI.Core;
using Windows.UI.Xaml;
using XC = Windows.UI.Xaml.Controls;

namespace FNF_MonoGame.Scenes;

/// <summary>
/// GAME FILES screen on UWP / Xbox (Microsoft Store build):
///   - WEB BROWSER IN THE GAME = the system XAML WebView over the game's SwapChainPanel, between the drawn toolbar and the
///     status line. Controller: the page gets the console's pointer (left stick + A); LB / RB = back / forward,
///     X = next bookmark, Y = address or search (system keyboard), VIEW = close (B is the page cursor's own back). Mouse clicks on the drawn
///     toolbar work too (PC). A file the page can't show (zip / 7z / rar) is caught (UnviewableContentIdentified),
///     downloaded by the game into LocalState\Content\_store\_download and installed like on Windows.
///   - INSTALL FROM MY FILES / custom packs: the system file picker (this device or a USB drive); the picked file is
///     copied into the app's folder (System.IO can't read picker files elsewhere), installed, then deleted.
///   - Restart after an install: CoreApplication.RequestRestartAsync (fallback: the loading scene runs again).
/// </summary>
public sealed partial class GameFilesScene
{
    private const string HomePage = "https://www.google.com/";
    private static readonly (string Label, string Url)[] Bookmarks =
    {
        ("GOOGLE", HomePage),
        ("FNF DOWNLOAD", "https://github.com/FunkinCrew/Funkin/releases/tag/v0.8.1"),
        ("ITCH.IO", "https://ninja-muffin24.itch.io/funkin"),
        ("GAMEBANANA", "https://gamebanana.com/games/8694"),
    };
    private static readonly int[] BookmarkX = { 712, 788, 896, 970 }, BookmarkW = { 72, 104, 70, 94 };
    private static Rectangle BookmarkRect(int i) => new(BookmarkX[i], 80, BookmarkW[i], 34);
    private (Rectangle Back, Rectangle Fwd, Rectangle Reload, Rectangle Close) BrowserButtons()
        => (new Rectangle(28, 80, 36, 34), new Rectangle(70, 80, 36, 34), new Rectangle(112, 80, 36, 34), new Rectangle(1152, 80, 100, 34));
    private const float BrowserTop = 124f, BrowserBottom = 612f;

    private XC.WebView _wv;
    private volatile string _wvUrl = "", _wvTitle = "";
    private volatile bool _wvShown, _wvFailed, _wvBack, _wvFwd;
    private int _bookmark;
    private Task<string> _addrTask;
    private CancellationTokenSource _wvDlCancel;

    private static CoreDispatcher Dispatcher => XboxSystemKeyboard.HostPanel?.Dispatcher;
    private static void Ui(DispatchedHandler a)
    {
        var d = Dispatcher;
        if (d == null) return;
        _ = d.RunAsync(CoreDispatcherPriority.Normal, () => { try { a(); } catch (Exception ex) { Console.WriteLine("[GAMEFILES] ui: " + ex.Message); } });
    }

    private static void PrewarmBrowser() { }
    private static bool WebView2Available() => XboxSystemKeyboard.HostPanel != null;   // the system WebView is always there on UWP

    private bool OpenBrowser(string url)
    {
        var host = XboxSystemKeyboard.HostPanel;
        if (host == null) { Console.WriteLine("[GAMEFILES] no XAML host: using the built-in page"); return false; }
        CloseBrowser();
        _wvShown = false; _wvFailed = false; _wvUrl = url; _wvTitle = "Loading..."; _wvBack = _wvFwd = false;
        _dlName = null; _dlError = null; _dlGot = 0; _dlTotal = 0;
        _mode = Mode.Browser; _sel = 0f;
        Ui(() =>
        {
            var wv = new XC.WebView(XC.WebViewExecutionMode.SeparateThread)
            {
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Visibility = Visibility.Collapsed,
            };
            wv.NavigationStarting += (s, e) =>
            {
                if (PageCommand(e.Uri)) { e.Cancel = true; return; }
                if (e.Uri != null) _wvUrl = e.Uri.ToString();
            };
            wv.FrameNavigationStarting += (s, e) => { if (PageCommand(e.Uri)) e.Cancel = true; };
            wv.UnsupportedUriSchemeIdentified += (s, e) => { if (PageCommand(e.Uri)) e.Handled = true; };
            wv.DOMContentLoaded += (s, e) => Inject(s);
            wv.ContentLoading += (s, e) => Show(s);
            wv.NavigationCompleted += (s, e) =>
            {
                Show(s);
                _wvUrl = s.Source?.ToString() ?? _wvUrl; _wvTitle = s.DocumentTitle ?? ""; _wvBack = s.CanGoBack; _wvFwd = s.CanGoForward;
                if (!e.IsSuccess) Console.WriteLine("[GAMEFILES] page failed: " + e.WebErrorStatus + " " + e.Uri);
            };
            wv.NewWindowRequested += (s, e) =>
            {   // target=_blank stays in the game (an empty window.open() is handled by WindowOpenShim)
                e.Handled = true;
                if (e.Uri != null && e.Uri.AbsoluteUri != "about:blank") s.Navigate(e.Uri);
            };
            wv.UnviewableContentIdentified += (s, e) => StartBrowserDownload(e.Uri, e.MediaType);
            host.Children.Add(wv);
            _wv = wv;
            if (_keyPoll == null) { _keyPoll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) }; _keyPoll.Tick += PollPageKey; }
            _keyPoll.Start();
            host.SizeChanged += OnHostSize;
            LayoutBrowser();
            try { Window.Current.CoreWindow.PointerCursor = new CoreCursor(CoreCursorType.Arrow, 0); } catch { }   // the game hides it
            wv.Navigate(new Uri(url));
            string dev = Environment.GetEnvironmentVariable("FNF_GF_BROWSER_DL");
            if (!string.IsNullOrEmpty(dev))
            {
                Environment.SetEnvironmentVariable("FNF_GF_BROWSER_DL", null);
                _ = Task.Delay(4000).ContinueWith(_ => Ui(() => _wv?.Navigate(new Uri(dev))));
            }
        });
        Console.WriteLine("[GAMEFILES] in-game browser (XAML WebView): " + url);
        return true;
    }

    /// <summary>Injected into every page: WindowOpenShim (itch.io downloads), the controller cursor in the page on Xbox
    /// (EdgeHTML gamepadInputEmulation), and the browser keys. While the page has the keyboard focus the game gets no
    /// key events (EdgeHTML WebView swallows them, CoreWindow.KeyDown included), so the page forwards F1-F5 / Esc to the
    /// game: the page stores the key in window.__fnfKey and the game polls it (PollPageKey, every 150 ms).</summary>
    private const string PageKeysShim =
        "(function(){if(window.__fnfKeys)return;window.__fnfKeys=1;" +
        "try{navigator.gamepadInputEmulation='mouse';}catch(e){}" +
        "document.addEventListener('keydown',function(e){var k=e.keyCode,c=null;window.__fnfSeen=(window.__fnfSeen||'')+k+' ';" +
        "if(k>=112&&k<=116)c='f'+(k-111);" +
        "else if(k===27){var a=document.activeElement,t=a&&a.tagName;if(t!=='INPUT'&&t!=='TEXTAREA'&&t!=='SELECT'&&!(a&&a.isContentEditable))c='esc';}" +
        "if(!c)return;e.preventDefault();e.stopPropagation();window.__fnfKey=c;},true);})();";
    private const string PageKeyPoll = "(function(){try{var k=(window.__fnfKey||'')+'|'+(window.__fnfSeen||'');window.__fnfKey='';window.__fnfSeen='';return k;}catch(e){return '|';}})()";

    private static void Inject(XC.WebView wv)
    {
        try { _ = wv.InvokeScriptAsync("eval", new[] { WindowOpenShim + PageKeysShim }); }
        catch (Exception ex) { Console.WriteLine("[GAMEFILES] page script: " + ex.Message); }
    }

    private volatile string _pageKey;   // a browser key pressed while the page had the keyboard (UI thread -> game thread)

    private bool PageCommand(Uri u)
    {
        if (u == null || u.Scheme != "fnfgame") return false;
        _pageKey = u.Host;
        Console.WriteLine("[GAMEFILES] page key: " + u.Host);
        return true;
    }

    private DispatcherTimer _keyPoll;
    private bool _pollBusy, _pollLogged;

    /// <summary>(UI thread) reads the key the page caught (PageKeysShim).</summary>
    private async void PollPageKey(object sender, object e)
    {
        var wv = _wv;
        if (wv == null || !_wvShown || _pollBusy) return;
        _pollBusy = true;
        try
        {
            string r = await wv.InvokeScriptAsync("eval", new[] { PageKeyPoll }) ?? "|";
            if (!_pollLogged) { _pollLogged = true; Console.WriteLine("[GAMEFILES] page key poll ok"); }
            int bar = r.IndexOf('|');
            string k = bar >= 0 ? r.Substring(0, bar) : r, seen = bar >= 0 ? r.Substring(bar + 1).Trim() : "";
            if (seen.Length > 0) Console.WriteLine("[GAMEFILES] page keys seen: " + seen);   // key codes the page got (diagnostics)
            if (k.Length > 0) { _pageKey = k; Console.WriteLine("[GAMEFILES] page key: " + k); }
        }
        catch { }   // page still loading / navigating
        finally { _pollBusy = false; }
    }

    private void Show(XC.WebView wv)
    {
        if (_wvShown) return;
        _wvShown = true; wv.Visibility = Visibility.Visible;
        wv.Focus(FocusState.Programmatic);   // Xbox: the page gets the controller pointer
    }

    private void OnHostSize(object sender, SizeChangedEventArgs e) => LayoutBrowser();

    /// <summary>(UI thread) page rect = the 1280x720 layout's 20..1260 x BrowserTop..BrowserBottom, letterboxed like the game.</summary>
    private void LayoutBrowser()
    {
        var host = XboxSystemKeyboard.HostPanel;
        if (_wv == null || host == null) return;
        double w = host.ActualWidth, h = host.ActualHeight;
        if (w <= 0 || h <= 0) { w = Window.Current.Bounds.Width; h = Window.Current.Bounds.Height; }
        double s = Math.Min(w / 1280.0, h / 720.0), ox = (w - 1280.0 * s) / 2.0, oy = (h - 720.0 * s) / 2.0;
        _wv.Margin = new Thickness(ox + 20.0 * s, oy + BrowserTop * s, 0, 0);
        _wv.Width = 1240.0 * s; _wv.Height = (BrowserBottom - BrowserTop) * s;
    }

    private void CloseBrowser()
    {
        try { _wvDlCancel?.Cancel(); } catch { }
        _wvDlCancel = null; _dlActive = false;
        var wv = _wv; _wv = null;
        if (wv == null) return;
        Ui(() =>
        {
            var host = XboxSystemKeyboard.HostPanel;
            _keyPoll?.Stop();
            if (host != null) { host.SizeChanged -= OnHostSize; host.Children.Remove(wv); }
            try { wv.NavigateToString(""); } catch { }
            try { Window.Current.CoreWindow.PointerCursor = null; } catch { }
        });
    }

    private void Go(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return;
        string url = text.Contains("://") ? text
            : !text.Contains(" ") && text.Contains(".") ? "https://" + text
            : "https://www.google.com/search?q=" + Uri.EscapeDataString(text);
        Ui(() => { _wv?.Navigate(new Uri(url)); _wv?.Focus(FocusState.Programmatic); });
    }

    /// <summary>The page started a download (a file it can't show): the game downloads it itself.</summary>
    private void StartBrowserDownload(Uri uri, string mediaType)
    {
        if (uri == null) return;
        if (_dlActive) { Toast("A download is already running."); return; }
        string name = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        _dlName = string.IsNullOrEmpty(name) ? "download" : name; _dlError = null; _dlGot = 0; _dlTotal = 0; _dlActive = true;
        _dlStart = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        var cancel = _wvDlCancel = new CancellationTokenSource();
        string referrer = _wvUrl;
        Console.WriteLine($"[GAMEFILES] browser download: {uri} ({mediaType})");
        Task.Run(async () =>
        {
            string dest = null;
            try
            {
                Directory.CreateDirectory(DownloadDir);
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(60) };
                http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (FNF-MonoGame-Engine)");
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                if (Uri.TryCreate(referrer, UriKind.Absolute, out var r)) req.Headers.Referrer = r;
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
                if (!resp.IsSuccessStatusCode) throw new HttpRequestException("HTTP " + (int)resp.StatusCode);
                string cd = resp.Content.Headers.ContentDisposition?.FileNameStar ?? resp.Content.Headers.ContentDisposition?.FileName;
                if (!string.IsNullOrEmpty(cd)) _dlName = Path.GetFileName(cd.Trim('"'));
                foreach (var c in Path.GetInvalidFileNameChars()) _dlName = _dlName.Replace(c, '_');
                dest = Path.Combine(DownloadDir, _dlName);
                _dlTotal = resp.Content.Headers.ContentLength ?? 0;
                using (var s = await resp.Content.ReadAsStreamAsync())
                using (var d = new FileStream(dest + ".part", FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                {
                    var buf = new byte[1 << 16]; int n;
                    while ((n = await s.ReadAsync(buf, 0, buf.Length, cancel.Token)) > 0) { await d.WriteAsync(buf, 0, n, cancel.Token); Interlocked.Add(ref _dlGot, n); }
                }
                if (_dlTotal > 0 && _dlGot < _dlTotal) throw new IOException("The download stopped early. Try again.");
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(dest + ".part", dest);
                Console.WriteLine($"[GAMEFILES] browser download finished: {dest} ({_dlGot / 1048576} MB)");
                _dlDone = dest;
            }
            catch (OperationCanceledException) { _dlError = null; Console.WriteLine("[GAMEFILES] browser download cancelled"); }
            catch (Exception ex) { _dlError = ex.Message; Console.WriteLine("[GAMEFILES] browser download failed: " + ex.Message); }
            finally
            {
                _dlActive = false;
                if (dest != null) try { if (File.Exists(dest + ".part")) File.Delete(dest + ".part"); } catch { }
            }
        });
    }

    private static readonly ButtonPrompts.Prompt[] BarBrowser =
    {
        new(Buttons.LeftShoulder, "F1", "BACK"), new(Buttons.RightShoulder, "F2", "FORWARD"), new(Buttons.X, "F3", "BOOKMARK"),
        new(Buttons.Y, "F4", "ADDRESS"), new(Buttons.Back, "ESC", "CLOSE"),
    };

    private void UpdateBrowser()
    {
        if (HandleBrowserDownload()) return;
        if (_addrTask != null)
        {
            if (!_addrTask.IsCompleted) return;
            string t = _addrTask.Status == TaskStatus.RanToCompletion ? _addrTask.Result : null;
            _addrTask = null;
            if (t != null) Go(t);
            return;
        }
        var b = BrowserButtons();
        var m = MouseVirtual;
        bool click = Input.MouseLeftPressed;
        bool Hit(Rectangle r) => click && r.Contains((int)m.X, (int)m.Y);
        string pk = _pageKey; _pageKey = null;   // key pressed inside the page
        bool Key(Keys k, string page) => Input.IsPressed(k) || pk == page;
        // B is not mapped: on Xbox the page's controller cursor uses B itself (EdgeHTML gamepad emulation).
        if (Hit(b.Close) || Input.IsGamePadPressed(Buttons.Back) || Key(Keys.Escape, "esc"))
        {
            CloseBrowser(); _mode = _pickFor == GameFiles.InstallKind.Official ? Mode.Menu : Mode.Custom; _sel = 0f; return;
        }
        if (Hit(b.Back) || Input.IsGamePadPressed(Buttons.LeftShoulder) || Key(Keys.F1, "f1"))
            Ui(() => { if (_wv != null && _wv.CanGoBack) _wv.GoBack(); });
        else if (Hit(b.Fwd) || Input.IsGamePadPressed(Buttons.RightShoulder) || Key(Keys.F2, "f2"))
            Ui(() => { if (_wv != null && _wv.CanGoForward) _wv.GoForward(); });
        else if (Hit(b.Reload) || Key(Keys.F5, "f5")) Ui(() => _wv?.Refresh());
        else if (Input.IsGamePadPressed(Buttons.X) || Key(Keys.F3, "f3"))
        {
            _bookmark = (_bookmark + 1) % Bookmarks.Length;
            string u = Bookmarks[_bookmark].Url; Ui(() => _wv?.Navigate(new Uri(u)));
        }
        else if (Input.IsGamePadPressed(Buttons.Y) || Key(Keys.F4, "f4") || Hit(new Rectangle(158, 80, 546, 34)))
        {
            if (SystemKeyboard.Provider != null) _addrTask = SystemKeyboard.Provider("Web address or search", _wvUrl, 500);
        }
        else
            for (int i = 0; i < Bookmarks.Length; i++)
                if (Hit(BookmarkRect(i))) { _bookmark = i; string u = Bookmarks[i].Url; Ui(() => _wv?.Navigate(new Uri(u))); break; }
    }

    private void DrawBrowser()
    {
        var b = BrowserButtons();
        FunkTheme.Panel(16f, 74f, 1248f, 546f, new Color(22, 27, 34), 1f, 8f);
        void Btn(Rectangle r, string t, bool on) { FunkTheme.Panel(r.X, r.Y, r.Width, r.Height, new Color(33, 38, 45), 1f, 5f, 1.5f, 0f, new Color(48, 54, 61)); FunkTheme.Txt(t, r.X + r.Width / 2f, r.Y + 7f, 18f, on ? FunkTheme.Text : new Color(80, 86, 94), 0.5f); }
        Btn(b.Back, "<", _wvBack);
        Btn(b.Fwd, ">", _wvFwd);
        Btn(b.Reload, "C", _wvShown);
        FunkTheme.Panel(158f, 80f, 546f, 34f, new Color(13, 17, 23), 1f, 6f, 1.5f, 0f, new Color(48, 54, 61));
        FunkTheme.TxtFit(_wvUrl, 172f, 88f, 16f, FunkTheme.Text2, 520f);
        for (int i = 0; i < Bookmarks.Length; i++)
        {
            var r = BookmarkRect(i);
            FunkTheme.Panel(r.X, r.Y, r.Width, r.Height, i == _bookmark ? new Color(48, 54, 61) : new Color(33, 38, 45), 1f, 5f, 1.5f, 0f, new Color(48, 54, 61));
            FunkTheme.Txt(Bookmarks[i].Label, r.X + r.Width / 2f, r.Y + 10f, 13f, FunkTheme.Text, 0.5f);
        }
        FunkTheme.Panel(b.Close.X, b.Close.Y, b.Close.Width, b.Close.Height, FunkTheme.Red, 1f, 5f, 2f, 0f);
        FunkTheme.Txt("CLOSE", b.Close.X + b.Close.Width / 2f, b.Close.Y + 8f, 17f, FunkTheme.Text, 0.5f);
        if (!_wvShown && !_wvFailed)
            FunkTheme.Txt("Starting the browser" + new string('.', 1 + (int)(_time * 2f) % 3), 640f, 340f, 24f, FunkTheme.Text2, 0.5f);

        float y = 626f;
        if (_checking != null)
            FunkTheme.TxtFit("Checking " + _dlName + new string('.', 1 + (int)(_time * 2f) % 3), 30f, y, 15f, FunkTheme.Green, 1220f);
        else if (_dlName != null && (_dlActive || _dlError != null))
        {
            long got = Interlocked.Read(ref _dlGot);
            float pr = _dlTotal > 0 ? (float)got / _dlTotal : 0f;
            double el = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency - _dlStart;
            double speed = el > 0.5 ? got / el : 0;
            string info = _dlError != null ? "Download failed: " + _dlError
                : $"Downloading {_dlName}   {Mb(got)} / {(_dlTotal > 0 ? Mb(_dlTotal) : "?")}" + (speed > 0 && _dlTotal > 0 ? $"   {Mb((long)speed)}/s   {TimeSpan.FromSeconds((_dlTotal - got) / speed):m\\:ss} left" : "");
            FunkTheme.TxtFit(info, 30f, y, 15f, _dlError != null ? FunkTheme.Red : FunkTheme.Text, 700f);
            FunkTheme.Progress(760f, y + 2f, 490f, pr, 14f, FunkTheme.Green);
        }
        else
            FunkTheme.TxtFit(_pickFor == GameFiles.InstallKind.Official
                ? "Download the game (" + OfficialZip + ") or a mod / custom art (zip, 7z, rar). The game installs it."
                : "Download custom art or a reskin pack (zip, 7z, rar). The game adds it when the download is done.", 30f, y, 15f, FunkTheme.Text2, 1220f);
        FunkTheme.BottomBar(Input, BarBrowser, null);
    }

    // ------------------------------------------------------------------ INSTALL FROM MY FILES: system file picker
    private volatile string _picked;
    private volatile bool _pickBusy;

    private void PickFileUwp()
    {
        if (_pickBusy) return;
        _pickBusy = true;
        bool custom = _pickFor != GameFiles.InstallKind.Official;
        Ui(async () =>
        {
            try
            {
                var p = new Windows.Storage.Pickers.FileOpenPicker
                {
                    SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads,
                    ViewMode = Windows.Storage.Pickers.PickerViewMode.List,
                };
                p.FileTypeFilter.Add(".zip");
                if (custom) { p.FileTypeFilter.Add(".7z"); p.FileTypeFilter.Add(".rar"); }
                var f = await p.PickSingleFileAsync();
                if (f == null) { _pickBusy = false; return; }
                Toast("Copying " + f.Name + "...");
                Console.WriteLine("[GAMEFILES] picked " + f.Path);
                Directory.CreateDirectory(DownloadDir);
                var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(DownloadDir);
                var copy = await f.CopyAsync(folder, f.Name, Windows.Storage.NameCollisionOption.ReplaceExisting);
                _picked = copy.Path;
            }
            catch (Exception ex) { Console.WriteLine("[GAMEFILES] file picker: " + ex.Message); Toast("Couldn't open that file: " + ex.Message); _pickBusy = false; }
        });
    }

    /// <summary>Game thread: a picked file was copied into the app's folder -> install it (and delete the copy after).</summary>
    private void UpdatePicked()
    {
        string p = _picked;
        if (p == null) return;
        _picked = null; _pickBusy = false;
        _deleteAfterInstall = p;
        StartCopy(p);
        if (_mode != Mode.Installing) { try { File.Delete(p); } catch { } _deleteAfterInstall = null; }
    }

    // ------------------------------------------------------------------ restart with the new files
    private void RestartUwp()
    {
        Console.WriteLine("[GAMEFILES] restarting with the new game files (UWP)");
        AssetManager.ResetContentRoot();
        FsCI.Overlay.Reload();
        Ui(async () =>
        {
            try
            {
                var r = await Windows.ApplicationModel.Core.CoreApplication.RequestRestartAsync("");
                Console.WriteLine("[GAMEFILES] restart request: " + r);
            }
            catch (Exception ex) { Console.WriteLine("[GAMEFILES] restart request failed: " + ex.Message); }
            _restartFailed = true;   // still running: the restart was refused
        });
        _restartPending = true;
    }
    private volatile bool _restartFailed;
    private bool _restartPending;

    /// <summary>Restart refused (e.g. not in the foreground): load the game again in this process.</summary>
    private bool UpdateRestart()
    {
        if (!_restartPending) return false;
        if (_restartFailed) { _restartPending = false; Game.Scenes.ChangeScene(new FNF_MonoGame.LoadingScene()); }
        return true;
    }
}
#endif
