using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using FNF_MonoGame.Engine;
using FNF_MonoGame.Gameplay;

namespace FNF_MonoGame.Scenes;

/// <summary>
/// Game over retry = PlayState.needsReset (resetSong in place, no state switch / loading screen):
/// the retried PlayScene is swapped in instantly, loads every phase in its first update from the warm caches
/// (no "Loading..." screen, no GPU warm-up), snaps the camera to the pre-death cameraFollowPoint, keeps the strums
/// visible (no fadeInArrows) and holds the countdown for the 0.5 s vwoosh delay before Countdown.performCountdown().
/// </summary>
public partial class PlayScene
{
    /// <summary>Pending retry handoff from the dying scene (set right before the instant swap).</summary>
    private sealed class RetryHandoff
    {
        public float CamTargetX, CamTargetY;
        public float CameraTargetX, CameraTargetY;
        public string Song;
    }
    private static RetryHandoff s_retry;
    private RetryHandoff _retry;          // this scene was created by a game over retry
    private static readonly bool s_loadPhaseLog = Environment.GetEnvironmentVariable("FNF_LOADPHASELOG") == "1";
    public bool IsRetryScene => _retry != null;
    /// <summary>FNF_FRAMEWALL per-frame dev info (load state, week 6 cutscene clock / fade offsets / typed length).</summary>
    internal bool IsPlayLoading => _playLoading; // FNFGame.SlowFrameReset: load phases keep the per-frame reset
    public string DevFrameInfo => $" loading={(_playLoading ? 1 : 0)}" + (_w6SongId != null ? $" w6t={_w6Clock:F3} cut={_w6CutOffset:F0} gOff={_w6GameOffset:F0} txt={_w6Conv?.Box?.TextD?.Text?.Length ?? -1}" : "");
    private static int s_retryCount;
    /// <summary>V-Slice songs reset in place; Psych mod songs keep Psych's MusicBeatState.resetState() (full reload).</summary>
    private bool UseInPlaceRetry => !PsychNotes && string.IsNullOrEmpty(_modPath) && Environment.GetEnvironmentVariable("FNF_RETRY_RELOAD") != "1";

    /// <summary>GameOverSubState.resetPlaying -> PlayState.needsReset: swap to the restarted song without a scene fade.</summary>
    private void RetryInPlace(PlayStateParams p)
    {
        s_retry = new RetryHandoff
        {
            CamTargetX = _camTargetWorldX, CamTargetY = _camTargetWorldY,
            CameraTargetX = _cameraTargetX, CameraTargetY = _cameraTargetY,
            Song = _songName,
        };
        Console.WriteLine($"[RETRY] in place song={_songName} camFollow=({_camTargetWorldX:F1},{_camTargetWorldY:F1}) wall={InputManager.DevShotClock?.Invoke():F3}");
        // resetCharacters (no reload): the restarted scene takes the loaded character sheets back (SpriteSheet retry pool)
        DonateCharacterSheets("restart");
        _keepPreparedAudio = true;
        var ns = new PlayScene(p);
        Game.Scenes.SwitchSceneInstant(ns);       // Load(): chart, conductor, note field (light)
        if (ns._playLoading) ns.ProcessPlayLoadPhase(); // every load phase now: the next drawn frame is the restarted song
    }

    /// <summary>Phased loading. A retried song loads every phase in one frame (all assets are in the warm caches).</summary>
    private void ProcessPlayLoadPhase()
    {
        if (_retry == null && s_retry != null && s_retry.Song == _songName) { _retry = s_retry; }
        if (s_holdFrameNext) { _holdFrame = true; s_holdFrameNext = false; }
        if (s_loadAllNext) { _loadAll = true; s_loadAllNext = false; }
        if (_playLoadPhase == 0) { PrepareSongAudioEarly(); PrefetchSongTextures(); PrefetchGameplaySounds(); DropMenuLeftovers(); }
        s_retry = null;
        do
        {
            var sw = s_loadPhaseLog ? System.Diagnostics.Stopwatch.StartNew() : null;
            int ph = _playLoadPhase;
            ProcessPlayLoadPhaseCore();
            if (sw != null) Console.WriteLine($"[LOADPHASE] {ph} {sw.Elapsed.TotalMilliseconds:F1} ms retry={_retry != null}");
        } while ((_retry != null || _loadAll || (s_mergeLightPhases && _playLoadPhase <= 3)) && _playLoading);
        if (!_playLoading) { TexturePrefetch.EndScope("song load"); DevPhaseShots.Mark("READY"); } // FNF_PHASESHOTS clock: PlayState create() done
        if (!_playLoading && _retry != null) RetryAfterLoad();
    }

    /// <summary>Starts worker-thread decodes of the sounds phase 2 (note style countdown) and phase 5
    /// (PreloadGameplaySounds) load, so those phases take the decoded PCM instead of decoding on the main thread.
    /// FNF_SNDPREFETCH=0 = old synchronous decode.</summary>
    private void PrefetchGameplaySounds()
    {
        if (Environment.GetEnvironmentVariable("FNF_SNDPREFETCH") == "0" || _chart == null) return;
        Audio.AsyncPreloadDepth++;
        string savedSprite = _cachedPlayerSprite;   // set by LoadCharacters (phase 4); game over sounds use it
        try
        {
            _cachedPlayerSprite ??= ResolveCharacterSprite(_chart.PlayerCharacter ?? "bf");
            PreloadGameplaySounds();
            if (VsNoteStylePopups)
                foreach (var a in NsCountdownAssets) { string snd = NsSoundPath(a); if (snd != null) Audio.PreloadSound(snd); }
        }
        catch (Exception ex) { Console.WriteLine($"[SND] prefetch: {ex.Message}"); }
        finally { Audio.AsyncPreloadDepth--; _cachedPlayerSprite = savedSprite; }
    }

    /// <summary>PlayState.update needsReset block, applied to the freshly loaded scene.</summary>
    private void RetryAfterLoad()
    {
        // resetCamera(): follow cameraFollowPoint (unchanged since before the death) and snap to it; zoom = stage zoom.
        _camWorldX = _camTargetWorldX = _retry.CamTargetX;
        _camWorldY = _camTargetWorldY = _retry.CamTargetY;
        _cameraX = _cameraTargetX = _retry.CameraTargetX;
        _cameraY = _cameraTargetY = _retry.CameraTargetY;
        // Strums stay visible: fadeInArrows only runs in PlayState.create (generateSong), not on a reset.
        _vsIntroT = 100f;
        // Conductor.update(-0.5 s - 5 beats); vwooshTimer.start(0.5) -> Countdown.performCountdown() (Conductor = -5 beats,
        // countdown timer from then). The Conductor keeps running in between (isInCountdown is still true), so the
        // song clock is continuous: = the countdown clock starting 0.5 s earlier (original: t=-3325 ms 0.18 s after the
        // reset, -2935 at 0.58 s, -2342 at 1.17 s on bopeebo).
        if (_countdownActive) { _countdownTimer = -0.5f; _countdownStep = 0; }
        RetryFadeTick(0f);  // camGame fade-in starts on the reset frame (game over retry only)
        s_retryCount++;
        MemStats.Log($"retry #{s_retryCount}");
        // dev: FNF_DEV_RETRY_LOOP=1 re-arms FNF_FORCE_DEATH_AT on every retried song (memory / timing over N retries)
        if (Environment.GetEnvironmentVariable("FNF_DEV_RETRY_LOOP") == "1") _devForceDeathAt = ParseEnvF("FNF_FORCE_DEATH_AT");
        Console.WriteLine($"[RETRY] ready{DevPhaseShots.W} cam=({_camWorldX:F1},{_camWorldY:F1}) cdTimer={_countdownTimer:F2} wall={InputManager.DevShotClock?.Invoke():F3}");
        if (Environment.GetEnvironmentVariable("FNF_DEV_RETRY_LOOP") == "1") { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); MemStats.Log($"retry #{s_retryCount} after GC"); }
    }

    // ---- PlayState.zoomIntoResultsScreen (song end -> Results) ----
    private float _resZoomT = -1f;
    private Action _resZoomDone;
    private Character _resZoomTarget;
    public float DevResultsZoomT => _resZoomT;

    /// <summary>zoomIntoResultsScreen: cameraZoomRate = 0, camera follows gf (bf when there is no gf, dad when dad is gf)
    /// with lerp 0.05 and targetOffset (+20, -350), camera.fade(BLACK, 0.6), camHUD alpha -> 0 in 0.6 s, then
    /// moveToResultsScreen (ResultState opened in the same frame; the original's black camera hides the PlayState).</summary>
    private void ResultsZoomBegin(Action done)
    {
        _resZoomT = 0f; _resZoomDone = done;
        bool targetDad = string.Equals(_opponent?.Name, "gf", StringComparison.OrdinalIgnoreCase);
        bool targetBf = _girlfriend == null && !targetDad;
        _resZoomTarget = targetBf ? _boyfriend : targetDad ? _opponent : _girlfriend;
        _camFollowTweening = false;
        Console.WriteLine($"[RESZOOM] start target={_resZoomTarget?.Name} cam=({_camWorldX:F1},{_camWorldY:F1})");
    }

    /// <summary>Per frame while zooming; true = the end-of-song block must not run again.</summary>
    private bool ResultsZoomUpdate(float dt)
    {
        if (_resZoomT < 0f) return false;
        _resZoomT += dt;
        _cameraBopMultiplier = 1f; _hudZoomAdd = 0f;   // cameraZoomRate = 0
        if (_resZoomTarget != null)
        {
            var mid = _resZoomTarget.GetMidpoint();
            float tx = mid.X + 20f, ty = mid.Y - 350f;
            // FlxCamera.follow(target, null, 0.05): undo this frame's default 0.04 step, apply 0.05 instead
            float k4 = 1f - MathF.Pow(1f - 0.04f, dt * 60f), k5 = 1f - MathF.Pow(1f - 0.05f, dt * 60f);
            if (k4 < 1f)
            {
                float bx = (_camWorldX - _camTargetWorldX * k4) / (1f - k4), by = (_camWorldY - _camTargetWorldY * k4) / (1f - k4);
                _camWorldX = bx + (tx - bx) * k5; _camWorldY = by + (ty - by) * k5;
            }
            _camTargetWorldX = tx; _camTargetWorldY = ty;
        }
        _w5HudAlpha = Math.Max(0f, 1f - _resZoomT / 0.6f); _w5HudFadeT = -1f;   // FlxTween camHUD.alpha 0.6 s linear
        if (_resZoomT >= 0.6f && _resZoomDone != null)
        {
            var d = _resZoomDone; _resZoomDone = null;
            Console.WriteLine($"[RESZOOM] done -> results cam=({_camWorldX:F1},{_camWorldY:F1})");
            d();
        }
        return true;
    }

    /// <summary>camera.fade(BLACK, 0.6) over camGame (drawn before the HUD).</summary>
    private void ResultsZoomDraw(SpriteBatch sb)
    {
        if (_resZoomT < 0f) return;
        float a = Math.Clamp(_resZoomT / 0.6f, 0f, 1f);
        sb.Begin(samplerState: SamplerState.PointClamp, blendState: W6StraightKeepAlpha);
        sb.Draw(Assets.Pixel, new Rectangle(0, 0, FNFGame.SCREEN_WIDTH, FNFGame.SCREEN_HEIGHT), new Color(Color.Black, a));
        sb.End();
    }

    // ---- story mode: next song (FlxTransitionableState.skipNextTransIn/Out = true, LoadingState.loadPlayState) ----
    /// <summary>First load: phases 0-3 (note sheets, stage, UI, ratings: ~0.2 s, art prefetched) run in one frame instead of
    /// four; each extra loading frame cost a Present (vsync + queued GPU uploads, 20-40 ms). FNF_LOADMERGE=0 = one phase per frame.</summary>
    private static readonly bool s_mergeLightPhases = Environment.GetEnvironmentVariable("FNF_LOADMERGE") != "0";
    private static bool s_holdFrameNext;
    private static bool s_loadAllNext; private bool _loadAll;
    private bool _keepPreparedAudio;

    /// <summary>Open this song's audio readers on worker threads while the load phases run on the game thread
    /// (PreloadBeforeSongStart collects them; was 0.1-0.2 s of OGG header parsing inside the switch frame).</summary>
    private void PrepareSongAudioEarly()
    {
#if !XBOX_UWP
        if (!UseInPlaceRetry || _chart == null || Environment.GetEnvironmentVariable("FNF_RETRY_NOPOOL") == "1") return;
        try { Audio.PrepareInBackground = true; Audio.BeginPrepare(); StartSongAudio(); }
        catch (Exception e) { Console.WriteLine($"[PRELOAD] early audio: {e.Message}"); }
        finally { Audio.EndPrepare(); Audio.PrepareInBackground = false; }
#endif
    }

    /// <summary>Game over confirm: open the restarted song's audio readers on a worker thread during the 2 s fade
    /// (the original keeps its loaded FlxSounds across resetSong), so the restart frame does not decode OGG headers.</summary>
    private void GoPrepareRetryAudio()
    {
#if !XBOX_UWP
        if (!UseInPlaceRetry || Environment.GetEnvironmentVariable("FNF_RETRY_NOPOOL") == "1") return;
        try { Audio.PrepareInBackground = true; Audio.BeginPrepare(); StartSongAudio(); }
        catch (Exception e) { Console.WriteLine($"[RETRY] audio prepare: {e.Message}"); }
        finally { Audio.EndPrepare(); Audio.PrepareInBackground = false; }
#endif
    }

    /// <summary>Hand the characters' loaded sheets to the SpriteSheet pool; the next PlayScene's LoadCharacters takes back
    /// the ones it needs (same character + sprite + load arguments), the rest is disposed after phase 4.</summary>
    private void DonateCharacterSheets(string why)
    {
        if (Environment.GetEnvironmentVariable("FNF_RETRY_NOPOOL") == "1") return;
#if XBOX_UWP
        if (FNF_MonoGame.XboxGame.LowMemoryLimit) return;   // App-type memory: never keep two songs' characters at once
#endif
        int donated = 0; var seenChars = new System.Collections.Generic.HashSet<Character>();
        foreach (var c in new[] { _boyfriend, _opponent, _girlfriend }) if (c != null && seenChars.Add(c)) donated += c.DonateSheetsToRetryPool();
        Console.WriteLine($"[RETRY] {donated} character sheets kept for the {why}");
    }
    private bool _holdFrame;
    /// <summary>The original switches straight to the next PlayState (no transition, no loading screen): the previous
    /// song's last frame stays on screen while the next one is created. The port keeps that frame while its phased
    /// load runs (FNFGame skips the clear).</summary>
    public override bool KeepPreviousFrame => _playLoading && (_holdFrame || s_holdFrameNext);
    private void NextStorySong(PlayStateParams p)
    {
        // The original creates the next PlayState in one frame from the warm asset cache while the last frame stays up:
        // keep this song's character sheets for the next one (same characters within a week) and load every phase at once.
        DonateCharacterSheets("next song");
        s_loadAllNext = true;
        Console.WriteLine($"[STORYNEXT] {_songName} -> {p.SongName} wall={InputManager.DevShotClock?.Invoke():F3}{DevPhaseShots.W}");
        SwitchToSong(Game.Scenes, p);
        if (Game.Scenes.CurrentScene is PlayScene ns && ns._playLoading) ns.ProcessPlayLoadPhase(); // created in this same frame
        Console.WriteLine($"[STORYNEXT] loaded{DevPhaseShots.W}");
    }

    /// <summary>FlxG.switchState(PlayState) without a port fade or loading screen: the last drawn frame (black after the
    /// story menu's camera.fade, or the previous song) stays on screen until the song is loaded.</summary>
    public static void SwitchToSong(SceneManager scenes, PlayStateParams p)
    {
        s_holdFrameNext = true;
        scenes.SwitchSceneInstant(new PlayScene(p));
    }
}
