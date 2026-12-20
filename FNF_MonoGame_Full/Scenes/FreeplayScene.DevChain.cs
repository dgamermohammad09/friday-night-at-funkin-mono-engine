using System;
using System.Collections.Generic;
using FNF_MonoGame.Engine;

namespace FNF_MonoGame.Scenes;

/// <summary>
/// Dev hook FNF_DEV_FPCHAIN="bopeebo,2hot,stress,senpai,eggnog:erect,darnell" (song[:difficulty]): long-session test
/// through the real Freeplay flow. Every time Freeplay is idle (first open and every return from Results / the song)
/// it logs memory after a full GC ([MEM] fpchain ...), selects the next song (+ difficulty) and confirms it like a
/// player; after the last song it logs once more and exits. Combine with FNF_DEV_AUTOPRESS=1, FNF_END_SONG_AT,
/// FNF_RES_EXIT_AT.
/// </summary>
public partial class FreeplayScene
{
    private static Queue<(string Song, string Diff)> s_devChain;
    private static bool s_devChainInit;
    private static int s_devChainN;
    private int _devChainWait;

    private void DevChainTick()
    {
        if (!s_devChainInit)
        {
            s_devChainInit = true;
            string v = Environment.GetEnvironmentVariable("FNF_DEV_FPCHAIN");
            if (!string.IsNullOrEmpty(v))
            {
                s_devChain = new Queue<(string, string)>();
                foreach (var it in v.Split(','))
                {
                    var p = it.Split(':');
                    if (p[0].Trim().Length > 0) s_devChain.Enqueue((p[0].Trim(), p.Length > 1 ? p[1].Trim() : null));
                }
            }
        }
        if (s_devChain == null || _diffTransitioning || _songs == null || _songs.Count == 0) return;
        if (++_devChainWait < 90) return;   // let the menu settle (intro / rank animation)
        if (s_devChain.Count == 0)
        {
            if (_devChainWait != 90) return;
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            MemStats.Log($"fpchain end after {s_devChainN} songs (after GC)");
            Console.WriteLine("[FPCHAIN] done -> exit");
            Game.Exit();
            return;
        }
        var (song, diff) = s_devChain.Peek();
        if (diff != null)
        {
            int want = System.Array.FindIndex(Difficulties, d => string.Equals(d, diff, StringComparison.OrdinalIgnoreCase));
            if (want >= 0 && want != _difficultyIndex) { ChangeDifficulty(want > _difficultyIndex ? 1 : -1); _devChainWait = 60; return; }
        }
        int i = _songs.FindIndex(s => !s.IsRandom && string.Equals(s.Name, song, StringComparison.OrdinalIgnoreCase));
        s_devChain.Dequeue();
        if (i < 0) { Console.WriteLine($"[FPCHAIN] {song} not in the list (diff {Difficulties[_difficultyIndex]})"); _devChainWait = 60; return; }
        s_devChainN++;
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        MemStats.Log($"fpchain before #{s_devChainN} {song} (after GC)");
        _selectedIndex = i;
        UpdateSelection();
        _instForceConfirm = true;   // confirm this frame (no instrumental menu)
    }
}
