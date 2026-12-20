using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using FNF_MonoGame.Engine;

namespace FNF_MonoGame.Scenes;

/// <summary>
/// Background mod downloads (Psych Online room mods + the in-room GameBanana browser): the install runs on its
/// GameBanana.Job task while the player keeps using the game; a small FunkTheme card per download is drawn on top of
/// EVERY scene (top-right; bottom-left during a song) with the mod name, %, MB/s and done / failed. Cards stack, finished
/// ones fade after a few seconds, failed ones stay until retried (F6 / click on the card; in a room the mod card's A too).
/// While a download runs and the current scene does not poll the Psych Online room itself, KeepAlive() answers the
/// server pings so the room connection survives.
/// Updated + drawn by FNFGame / XboxGame after the scene.
/// </summary>
public static class DownloadToasts
{
    public sealed class Entry
    {
        public string Key, Name;
        public GameBanana.Job Job;
        public Func<GameBanana.Job> Restart;          // retry: start a new job (null = no retry)
        public Action<Entry> OnFinished;              // main thread, once per job
        public float Age, DoneAge = -1f;
        public double Speed;                          // bytes / s
        internal long LastBytes; internal float SpeedT;
        public bool Running => Job != null && !Job.Done;
        public bool Ok => Job != null && Job.Done && Job.Error == null;
        public bool Failed => Job != null && Job.Done && Job.Error != null;
        internal Rectangle Hit;
    }

    private static readonly List<Entry> _list = new();
    public static IReadOnlyList<Entry> Entries => _list;
    public static bool AnyRunning => _list.Any(e => e.Running);
    public const float CardW = 390f, CardH = 66f;

    /// <summary>Show a running job. Same key = the previous card is reused (retry / restart of the same download).</summary>
    public static Entry Track(string key, string name, GameBanana.Job job, Func<GameBanana.Job> restart = null, Action<Entry> onFinished = null)
    {
        var e = _list.FirstOrDefault(x => x.Key == key);
        if (e == null) { e = new Entry { Key = key }; _list.Add(e); }
        e.Name = string.IsNullOrEmpty(name) ? "Mod" : name; e.Job = job; e.Restart = restart ?? e.Restart; e.OnFinished = onFinished ?? e.OnFinished;
        e.Age = 0f; e.DoneAge = -1f; e.Speed = 0; e.LastBytes = 0; e.SpeedT = 0f;
        Console.WriteLine($"[DLTOAST] start {e.Name} ({key})");
        return e;
    }

    public static bool Retry(Entry e)
    {
        if (e?.Restart == null || e.Running) return false;
        Console.WriteLine($"[DLTOAST] retry {e.Name}");
        var j = e.Restart();   // may re-register the card itself (room mods: StartModDownload) and return null
        if (j != null) Track(e.Key, e.Name, j);
        return true;
    }

    /// <summary>Per frame after the scene update. mouse = virtual 1280x720 position (-1,-1 outside).</summary>
    public static void Update(float dt, Scene scene, InputManager input, Vector2 mouse)
    {
        if (_list.Count == 0) return;
        foreach (var e in _list.ToArray())
        {
            e.Age += dt;
            if (e.Job == null) continue;
            if (!e.Job.Done)
            {
                e.SpeedT += dt;
                if (e.SpeedT >= 0.5f)
                {
                    long b = e.Job.Bytes;
                    double inst = Math.Max(0, b - e.LastBytes) / e.SpeedT;
                    e.Speed = e.Speed <= 0 ? inst : e.Speed * 0.5 + inst * 0.5;
                    e.LastBytes = b; e.SpeedT = 0f;
                }
            }
            else if (e.DoneAge < 0f)
            {
                e.DoneAge = 0f;
                Console.WriteLine($"[DLTOAST] {(e.Ok ? "installed" : "failed")} {e.Name}: {(e.Ok ? e.Job.Result : e.Job.Error)}");
                try { if (e.Ok) PsychOnline.InvalidateSongs(); e.OnFinished?.Invoke(e); } catch (Exception ex) { Console.WriteLine("[DLTOAST] onFinished: " + ex.Message); }
            }
            else e.DoneAge += dt;
            bool cancelled = e.Failed && e.Job.Error == "Cancelled";
            if ((e.Ok && e.DoneAge > 6f) || (cancelled && e.DoneAge > 3f) || (e.Failed && e.DoneAge > 45f)) _list.Remove(e);
        }
        // retry: F6, or a click on a failed card
        var failed = _list.LastOrDefault(e => e.Failed && e.Restart != null);
        if (failed != null && input != null)
        {
            if (input.IsPressed(Keys.F6)) Retry(failed);
            else if (input.MouseLeftPressed) { var hit = _list.FirstOrDefault(e => e.Failed && e.Hit.Contains((int)mouse.X, (int)mouse.Y)); if (hit != null) Retry(hit); }
        }
        // keep the Psych Online room alive while a download runs in a scene that doesn't poll it
        if (AnyRunning && PsychOnline.Room != null && !(scene is PsychOnlineScene) && !(scene is PlayScene) && !(scene is ModBrowserScene) && !(scene is PsoResultsScene))
            PsychOnline.KeepAlive();
    }

    private static string Mb(double b) => (b / 1048576.0).ToString(b >= 104857600 ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Drawn into the scene target after the scene (FunkUI scales 1280x720 units to the target).</summary>
    public static void Draw(SpriteBatch sb, Scene scene)
    {
        if (_list.Count == 0 || sb == null) return;
        FunkUI.Begin(sb);
        bool song = scene is PlayScene;
        float x0 = song ? 18f : FunkUI.W - CardW - 18f;
        float y = song ? FunkUI.H - 150f - CardH : 74f;
        int shown = 0;
        foreach (var e in _list.AsEnumerable().Reverse())
        {
            if (shown++ >= 4) break;
            float slide = 1f - Math.Min(1f, e.Age * 5f); slide *= slide;
            float fade = e.Ok ? Math.Clamp(1f - (e.DoneAge - 5f), 0f, 1f) : 1f;
            float x = x0 + (song ? -1f : 1f) * slide * (CardW + 40f);
            Color accent = e.Failed ? FunkTheme.Red : e.Ok ? FunkTheme.Green : FunkTheme.Yellow;
            FunkTheme.Panel(x, y, CardW, CardH, FunkTheme.Navy, 0.95f * fade, 10f, 3f, 4f);
            FunkTheme.Box(x + 3f, y + 3f, 8f, CardH - 6f, FunkTheme.A(accent, fade));
            string tag = e.Failed ? (e.Restart != null ? "FAILED - F6 RETRY" : "FAILED") : e.Ok ? "INSTALLED" : "DOWNLOADING";
            float tw = FunkTheme.Stamp(tag, x + CardW - 12f, y + 8f, accent, 1f, 13f, fade);
            FunkTheme.TxtFit(e.Name.ToUpperInvariant(), x + 20f, y + 9f, 16f, FunkTheme.A(FunkTheme.Text, fade), Math.Max(40f, CardW - 32f - tw));
            var j = e.Job;
            string line;
            if (e.Failed) line = j.Error;
            else if (e.Ok) line = "Installed - " + (j.Result ?? e.Name) + (j.Layout != null ? " (" + j.Layout + ")" : "");
            else if (j.Progress >= 0f && j.Bytes > 0 && j.Status != null && j.Status.StartsWith("Downloading"))
                line = $"{(int)(j.Progress * 100f)}%   {Mb(j.Bytes)} / {Mb(j.TotalBytes)} MB   {Mb(e.Speed)} MB/s";
            else if (j.Bytes > 0 && j.Status != null && j.Status.StartsWith("Downloading")) line = $"{Mb(j.Bytes)} MB   {Mb(e.Speed)} MB/s";
            else line = j.Status ?? "Starting ...";
            FunkTheme.TxtFit(line, x + 20f, y + 32f, 14f, FunkTheme.A(e.Failed ? new Color(255, 170, 170) : FunkTheme.Text2, fade), CardW - 34f);
            float p = e.Ok ? 1f : j.Progress >= 0f ? j.Progress : (float)((e.Age * 0.6) % 1.0);
            if (!e.Failed) FunkTheme.Progress(x + 20f, y + CardH - 16f, CardW - 34f, p, 7f, FunkTheme.A(accent, fade));
            e.Hit = new Rectangle((int)x, (int)y, (int)CardW, (int)CardH);
            y += song ? -(CardH + 10f) : CardH + 10f;
        }
        sb.End();
    }
}
