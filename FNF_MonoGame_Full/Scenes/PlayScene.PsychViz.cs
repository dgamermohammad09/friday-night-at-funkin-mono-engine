extern alias IRIS;
using System;
using System.Collections.Generic;

namespace FNF_MonoGame.Scenes;

/// <summary>Psych mods' funkin.vis visualizer (abot-speaker.lua runHaxeCode: new SpectralAnalyzer(FlxG.sound.music._channel.__audioSource, 7, 0.1, 40),
/// fftN = 256, getLevels(levels)[i].value). Reuses the V-Slice ABotVis analyzer (W6VizLevels) fed with the Inst PCM.</summary>
public partial class PlayScene
{
    private string _w6VizInstPath;

    /// <summary>Loads the Inst PCM for a script-created SpectralAnalyzer (W6SetVizSource skips it without the base A-Bot).</summary>
    internal void PsychVizEnsure()
    {
        if (_w6VizPcm != null || _psychVizRequested || string.IsNullOrEmpty(_w6VizInstPath)) return;
        _psychVizRequested = true;
        _psychVizForce = true;
        W6SetVizSource(_w6VizInstPath);
    }
    private bool _psychVizRequested, _psychVizForce;
    internal double PsychMusicTimeMs => (_conductor?.SongPosition ?? 0) * 1000.0;
    internal double PsychMusicLengthMs => Audio.MusicLength * 1000.0;

    /// <summary>getLevels for the script analyzer: 7 values (0 while the song is not running or the PCM is not decoded yet).</summary>
    internal void PsychVizLevels(float[] levels)
    {
        bool songRunning = _conductor != null && _conductor.SongPosition >= 0 && Audio.MusicPlaying;
        if (!songRunning || !W6VizLevels(_conductor.SongPosition * 1000.0, levels))
            System.Array.Clear(levels, 0, levels.Length);
    }
}

/// <summary>funkin.vis.dsp.Bar (value + peak).</summary>
public sealed class HxVisBar
{
    public double value;
    public double peak;
}

/// <summary>funkin.vis.dsp.SpectralAnalyzer stand-in (sys path, 7 bars).</summary>
public sealed class HxSpectralAnalyzer
{
    public int fftN = 256;
    public int barCount;
    public double maxDelta, peakHold, minDb = -65, maxDb = -25, minFreq = 50, maxFreq = 22000;
    private readonly float[] _levels;
    private readonly PlayScene _ps;

    public HxSpectralAnalyzer(object audioSource) : this(audioSource, 7, 0.01, 30) { }
    public HxSpectralAnalyzer(object audioSource, int barCount) : this(audioSource, barCount, 0.01, 30) { }
    public HxSpectralAnalyzer(object audioSource, int barCount, double maxDelta) : this(audioSource, barCount, maxDelta, 30) { }
    public HxSpectralAnalyzer(object audioSource, int barCount, double maxDelta, double peakHold)
    {
        this.barCount = barCount; this.maxDelta = maxDelta; this.peakHold = peakHold;
        _levels = new float[7];
        _ps = Engine.PsychEngine.MusicBeatState.GetTargetInstance() as PlayScene;
        _ps?.PsychVizEnsure();
    }

    public IRIS::Array<object> getLevels() => getLevels(null);
    public IRIS::Array<object> getLevels(object levels)
    {
        _ps?.PsychVizLevels(_levels);
        int n = Math.Min(barCount, 7);
        var arr = levels as IRIS::Array<object>;
        if (arr == null || arr.length != n)
        {
            var bars = new object[n];
            for (int i = 0; i < n; i++) bars[i] = new HxVisBar();
            arr = new IRIS::Array<object>(bars);
        }
        for (int i = 0; i < n; i++)
            if (arr[i] is HxVisBar b) { b.value = _levels[i]; if (b.value > b.peak) b.peak = b.value; }
        return arr;
    }
}

/// <summary>FlxG.sound (music._channel.__audioSource is only passed through to SpectralAnalyzer).</summary>
public sealed class HxSoundFrontEnd
{
    public static readonly HxSoundFrontEnd Instance = new();
    public readonly HxFlxSoundMusic music = new();
    public double volume { get => 1.0; set { } }
    public bool muted { get => false; set { } }
}

public sealed class HxFlxSoundMusic
{
    public readonly HxSoundChannel _channel = new();
    public double time => (Engine.PsychEngine.MusicBeatState.GetTargetInstance() as PlayScene)?.PsychMusicTimeMs ?? 0;
    public double length => (Engine.PsychEngine.MusicBeatState.GetTargetInstance() as PlayScene)?.PsychMusicLengthMs ?? 0;
    public double volume { get => 1.0; set { } }
    public bool playing => true;
}

public sealed class HxSoundChannel
{
    public readonly object __audioSource = new object();
}
