using System;
using System.Linq;
using FNF_MonoGame.Engine;
using FNF_MonoGame.Engine.PsychEngine;

namespace FNF_MonoGame.Scenes;

// Psych Online 0.14.9 room Game Modifiers in the online song (states/PlayState.hx preloadTasks 664-683, generateSong
// 2715-2753, generateStaticArrows 3039, objects/StrumNote.hx 260-303, backend/ClientPrefs.getGameplaySetting 480):
//  - songspeed (Playback Rate): room value for everyone (PsoApplyRoomStage -> _practiceRate);
//  - scrolltype / scrollspeed: own setting; multiplicative = SONG.speed * scrollspeed, constant = scrollspeed
//    ("Change Scroll Speed" events are skipped in constant mode); with Scroll Speed By Mania on, the values are read from
//    scrollspeed_<keys>k / scrolltype_<keys>k (default 1 / multiplicative) - this engine only plays 4-key charts, so _4k;
//  - healthgain / healthloss: set on PlayState, but while connected `health` always returns the room state's health
//    (server noteHit +-0.023 / noteMiss +-0.0475), so they change nothing on the bar (same here: _health = room health);
//  - botplay: cpuControlled -> the game plays our side, sends "botplay" once (score marked invalid / [BOT]);
//  - nobadnotes: notes with hitCausesMiss or hitHealth < 0 (built-in 'Hurt Note') are never created; invalid score;
//  - nomodchart: Lua/HScript still run; the player strums (all strums when Opponent Notes is on) ignore script changes
//    to x / y / direction / visible and keep alpha within 0.75-1 (StrumNote.noModchart).
public partial class PlayScene
{
    private bool _psoBotSetting, _psoNoBadNotes, _psoNoModchart, _psoSpeedConstant;

    /// <summary>Our side is played by the bot (room Botplay modifier, or the dev FNF_MP_BOT=1).</summary>
    private bool PsoBot => MpBotDev || (_mpPso && _psoBotSetting);

    private static object PsoSetting(string key)
    {
        var o = PsychOnline.GameplayOptions.FirstOrDefault(x => x.Key == key);
        return o == null ? null : PsychOnline.GameplayValue(o);
    }

    /// <summary>PsoOverrideChart, after the room chart is loaded (before the NoteField is built).</summary>
    private void PsoApplyModifiers()
    {
        _psoBotSetting = PsoSetting("botplay") is bool b && b;
        _psoNoBadNotes = PsoSetting("nobadnotes") is bool nb && nb;
        _psoNoModchart = PsoSetting("nomodchart") is bool nm && nm;
        string type = PsoSetting("scrolltype") as string ?? "multiplicative";
        double ss = PsoSetting("scrollspeed") is double d ? d : 1.0;
        _psoSpeedConstant = type == "constant";
        double chartSpeed = _chart.Speed;
        _chart.Speed = _psoSpeedConstant ? (float)ss : (float)(chartSpeed * ss);
        PsychHealthGain = PsoSetting("healthgain") is double hg ? (float)hg : 1f;
        PsychHealthLoss = PsoSetting("healthloss") is double hl ? (float)hl : 1f;
        int removed = 0;
        if (_psoNoBadNotes)
            removed = _chart.Notes.RemoveAll(n => n.NoteType == "Hurt Note" || n.HitCausesMiss || n.HitHealth < 0f);
        Console.WriteLine($"[PSO] modifiers: scrolltype={type} scrollspeed={ss} byMania={ClientPrefs.Data.ScrollSpeedByMania} speed {chartSpeed} -> {_chart.Speed}"
            + $" | songspeed={PsychOnline.RoomSongSpeed} healthgain={PsychHealthGain} healthloss={PsychHealthLoss} (room health bar)"
            + $" | botplay={_psoBotSetting} nobadnotes={_psoNoBadNotes} (removed {removed} hurt notes) nomodchart={_psoNoModchart}");
    }

    /// <summary>StrumNote.noModchart (set after generateStaticArrows): x / y / direction / visible locked, alpha 0.75-1.</summary>
    private void PsoApplyNoModchart()
    {
        if (!_mpPso || !_psoNoModchart || !PsychNotes) return;
        bool bf = PsychOnline.PlaysAsBF;
        for (int i = 0; i < 8; i++)
        {
            bool playerStrums = (i >= 4) == bf;   // getPlayerStrums(): the side we play
            if (!(ClientPrefs.Data.OpponentStrums || playerStrums)) continue;
            var m = StrumMods[i]; var s = _strumLock[i];
            m.OffsetX = s.x; m.OffsetY = s.y; m.Direction = s.dir; m.Visible = s.vis;
            if (_psoStarted) m.Alpha = Math.Clamp(m.Alpha, 0.75f, 1f);
        }
    }
}
