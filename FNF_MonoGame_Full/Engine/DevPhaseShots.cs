using System;
using System.Collections.Generic;
using System.Globalization;

namespace FNF_MonoGame.Engine;

/// <summary>
/// Dev hook FNF_PHASESHOTS="Type#n:t;..." : screenshot t seconds (game time) after the n-th scene of class Type became
/// current (e.g. "StoryModeScene#1:1.6;PlayScene#2:0.5;ResultsScene#1:3"), or after the n-th sticker transition started
/// ("Sticker#1:0.4"). Matches the original harness Flow.hxc.tpl (state/substate class + n-th occurrence). PC only.
/// </summary>
public static class DevPhaseShots
{
    private sealed class Job { public string Key; public float T; public bool Done; public string Name; }
    private static List<Job> _jobs;
    private static object _cur;
    private static readonly Dictionary<string, int> _counts = new();
    private static string _curKey; private static double _phaseStart;
    private static int _stickerN; private static bool _stickerOn; private static string _stickerKey;

    private static void Parse()
    {
        _jobs = new List<Job>();
        var spec = Environment.GetEnvironmentVariable("FNF_PHASESHOTS");
        if (string.IsNullOrEmpty(spec)) return;
        int i = 0;
        foreach (var e in spec.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int c = e.LastIndexOf(':'); if (c <= 0) continue;
            if (!float.TryParse(e.Substring(c + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float t)) continue;
            string key = e.Substring(0, c).Trim();
            _jobs.Add(new Job { Key = key, T = t, Name = $"ph_{i++:D2}_{key.Replace('#', '_')}_{t.ToString("0.000", CultureInfo.InvariantCulture)}" });
        }
    }

    /// <summary>Real wall clock since launch (dev logs: compare transition timing with the original's Lib.getTimer()).</summary>
    public static readonly System.Diagnostics.Stopwatch Wall = System.Diagnostics.Stopwatch.StartNew();
    public static string W => $" wall={Wall.Elapsed.TotalSeconds:F3}";
    private static readonly Dictionary<string, double> _marks = new();
    /// <summary>Virtual phase "Name#n" started now (e.g. Mark("END") when a song ends); always alive afterwards.</summary>
    public static void Mark(string name)
    {
        if (_jobs == null) Parse();
        if (_jobs.Count == 0) return;
        _counts.TryGetValue(name, out int n); n++; _counts[name] = n;
        _marks[name + "#" + n] = SceneManager.DevSceneGameTime;
        Console.WriteLine($"[PHASE] {name}#{n} at game={SceneManager.DevSceneGameTime:F3}{W}");
    }

    public static bool AllDone => _jobs != null && _jobs.Count > 0 && _jobs.TrueForAll(j => j.Done);

    /// <summary>Returns the file name (no extension) of a due shot, or null. Call once per drawn frame.</summary>
    public static string Due(Scene cur)
    {
        if (_jobs == null) Parse();
        if (_jobs.Count == 0) return null;
        double now = SceneManager.DevSceneGameTime;
        if (cur != null && !ReferenceEquals(cur, _cur))
        {
            _cur = cur;
            string type = cur.GetType().Name;
            _counts.TryGetValue(type, out int n); n++; _counts[type] = n;
            _curKey = type + "#" + n; _phaseStart = now;
            Console.WriteLine($"[PHASE] {_curKey} at game={now:F3}{W}");
        }
        bool on = StickerTransition.DevClock >= 0;
        if (on && !_stickerOn) { _stickerN++; _stickerKey = "Sticker#" + _stickerN; Console.WriteLine($"[PHASE] {_stickerKey} at game={now:F3}{W}"); }
        _stickerOn = on;
        foreach (var j in _jobs)
        {
            if (j.Done) continue;
            bool due = (j.Key == _curKey && now - _phaseStart >= j.T)
                    || (_marks.TryGetValue(j.Key, out double m0) && now - m0 >= j.T)
                    || (on && j.Key == _stickerKey && StickerTransition.DevClock >= j.T);
            if (!due) continue;
            j.Done = true;
            Console.WriteLine($"[PHASESHOT] {j.Name} key={j.Key} t={(j.Key == _stickerKey ? StickerTransition.DevClock : now - _phaseStart):F3} game={now:F3} scene={cur?.GetType().Name}");
            return j.Name;
        }
        return null;
    }
}
