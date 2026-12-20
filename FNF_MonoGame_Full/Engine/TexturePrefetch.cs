using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework.Graphics;

namespace FNF_MonoGame.Engine;

/// <summary>
/// Song load speed: PNG decode + GPU upload of atlases the song will load (characters, stage props) runs on worker
/// threads while the main thread is busy with the earlier load phases (and, on desktop, during the Freeplay confirm
/// wait). <see cref="AssetManager.TextureFromFile"/> takes a finished (or waits for a running) prefetch of the same
/// file instead of decoding it again, so the loaders and the resulting textures are unchanged - only the decode moves
/// off the main thread. Texture2D.FromStream on another thread is safe on MonoGame DirectX (WindowsDX + UWP): the
/// texture is created on the free-threaded D3D11 device and SetData locks the immediate context like every draw.
/// Unclaimed prefetches (a guess that the loader did not use) are disposed by <see cref="EndScope"/>.
/// FNF_PREFETCH=0 disables (A/B), FNF_PREFETCHLOG=1 logs hits/misses.
/// </summary>
public static class TexturePrefetch
{
    private static readonly object _lock = new();
    private static readonly Dictionary<string, Task<Texture2D>> _pending = new(StringComparer.OrdinalIgnoreCase);
    // two decoders at once: enough to hide the decode behind the main thread, small transient memory (RGBA buffers)
    private static readonly SemaphoreSlim _slots = new(2);
    private static readonly bool _envOff = Environment.GetEnvironmentVariable("FNF_PREFETCH") == "0";
    public static readonly bool Log = Environment.GetEnvironmentVariable("FNF_PREFETCHLOG") == "1";
    private static int _hits, _requested;
    /// <summary>Between a song's PrefetchSongTextures and EndScope (FNF_PREFETCHLOG lists the decodes it missed).</summary>
    public static bool InScope;
    /// <summary>Full paths of the atlases the current song load is predicted to use (cached or not).</summary>
    public static readonly HashSet<string> Predicted = new(StringComparer.OrdinalIgnoreCase);
    public static void Predict(string fullPath) { if (!string.IsNullOrEmpty(fullPath)) lock (_lock) Predicted.Add(Key(fullPath)); }

    public static bool Enabled
    {
        get
        {
            if (_envOff) return false;
#if XBOX_UWP
            // App-type (~1 GB) consoles: no overlapping decode buffers
            if (FNF_MonoGame.XboxGame.LowMemoryLimit) return false;
#endif
            return true;
        }
    }

    private static string Key(string path)
    {
        try { return Path.GetFullPath(path); } catch { return path; }
    }

    /// <summary>Start decoding <paramref name="fullPath"/> (an already resolved file path) on a worker thread.</summary>
    public static void Request(GraphicsDevice gd, string fullPath)
    {
        if (!Enabled || gd == null || string.IsNullOrEmpty(fullPath)) return;
        string k = Key(fullPath);
        lock (_lock)
        {
            if (_pending.ContainsKey(k)) return;
            _requested++;
            _pending[k] = Task.Run(() =>
            {
                _slots.Wait();
                try { return AssetManager.TextureFromFileCore(gd, fullPath); }
                catch (Exception ex) { if (Log) Console.WriteLine($"[PREFETCH] failed {fullPath}: {ex.Message}"); return null; }
                finally { _slots.Release(); }
            });
        }
        if (Log) Console.WriteLine($"[PREFETCH] request {fullPath}");
    }

    /// <summary>Loader side: the prefetched texture for this file (waits if its decode is still running).</summary>
    public static bool TryTake(string fullPath, out Texture2D tex)
    {
        tex = null;
        if (string.IsNullOrEmpty(fullPath)) return false;
        Task<Texture2D> t;
        lock (_lock)
        {
            if (_pending.Count == 0) return false;
            string k = Key(fullPath);
            if (!_pending.TryGetValue(k, out t)) return false;
            _pending.Remove(k);
        }
        var sw = Log ? System.Diagnostics.Stopwatch.StartNew() : null;
        try { tex = t.Result; } catch { tex = null; }
        if (tex == null || tex.IsDisposed) { tex = null; return false; }
        _hits++;
        if (sw != null) Console.WriteLine($"[PREFETCH] hit {Path.GetFileName(fullPath)} waited {sw.Elapsed.TotalMilliseconds:F1} ms");
        return true;
    }

    /// <summary>Song loaded: dispose prefetches nobody took (wrong guesses) and log the hit rate.</summary>
    public static void EndScope(string why)
    {
        List<Task<Texture2D>> left;
        lock (_lock) { left = new List<Task<Texture2D>>(_pending.Values); _pending.Clear(); }
        int unused = 0;
        foreach (var t in left)
        {
            try { var tex = t.Result; if (tex != null && !tex.IsDisposed) { tex.Dispose(); unused++; } } catch { }
        }
        if (_requested > 0 || unused > 0) Console.WriteLine($"[PREFETCH] {why}: {_hits}/{_requested} used, {unused} unused disposed");
        _hits = 0; _requested = 0;
        lock (_lock) Predicted.Clear();
        InScope = false;
    }
}
