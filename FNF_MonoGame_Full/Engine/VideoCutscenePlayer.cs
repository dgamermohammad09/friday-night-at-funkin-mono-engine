// PC (WindowsDX): Media Foundation SourceReader fallback for videos the MonoGame sample-grabber topology cannot decode
#if !XBOX_UWP && !FNF_CROSSPLATFORM
#define FNF_DX_SRCREADER
#endif
using System;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Media;
#if XBOX_UWP
// MonoGame WindowsUniversal VideoPlayer shows no picture (MediaEngine on a device without VideoSupport)
using VideoPlayer = FNF_MonoGame.Engine.UwpVideoPlayer;
#endif

namespace FNF_MonoGame.Engine;

/// <summary>
/// Video cutscene playback for PC (MonoGame WindowsDX: Media Foundation MediaSession + sample grabber) and UWP/Xbox
/// (MonoGame WindowsUniversal: Media Foundation MediaEngine) through MonoGame's own <see cref="VideoPlayer"/>.
/// Videos are H.264 Main + AAC-LC .mp4 files in Content/videos (transcoded from the original HEVC/VP9/.mkv files,
/// see scratch/encode_videos.sh), with a "&lt;id&gt;.mp4.meta" text file "durationMs width height fps".
/// MonoGame only creates <see cref="Video"/> objects through the content pipeline (VideoReader), so a tiny XNB is generated
/// in memory (<see cref="XnbVideoContent"/>) whose RootDirectory is the absolute folder of the .mp4 - works for the app
/// folder and for the Xbox LocalFolder\Content copy alike.
/// </summary>
public sealed class VideoCutscenePlayer : IDisposable
{
    private XnbVideoContent _content;
    private Video _video;
    private Func<(XnbVideoContent, Video)> _reload;
    private VideoPlayer _player;
    private bool _started, _paused;
    private Texture2D _lastTex;
    private string _path;
#if FNF_DX_SRCREADER
    private DxSourceReaderFrames _sr;
    private bool _srTried;
#endif
    public readonly float DurationSeconds;
    public bool Visible = true;
    private static readonly bool _drawLog = System.Environment.GetEnvironmentVariable("FNF_VIDEOLOG") == "1";
    private int _drawLogN;
    public string Id { get; }
    /// <summary>True once the video reached its end (VideoPlayer stopped by itself).</summary>
    public bool Ended { get; private set; }
    public double PositionSeconds { get { try { return _player != null && _player.State != MediaState.Stopped ? _player.PlayPosition.TotalSeconds : 0; } catch { return 0; } } }

    private VideoCutscenePlayer(string id, XnbVideoContent content, Video video, float durSec)
    {
        Id = id; _content = content; _video = video; DurationSeconds = durSec;
    }

    /// <summary>Paths.videos(id): Content/videos/&lt;id&gt;.mp4. Returns null (and logs) when the file is missing.</summary>
    /// <summary>Duration (mvhd) and size (first tkhd with a non-zero size) of an MP4 file.</summary>
    private static void Mp4Info(string path, ref int durMs, ref int w, ref int h)
    {
        try
        {
            var b = global::FNF_MonoGame.Engine.FsCI.ReadAllBytes(path);
            uint U32(int o) => (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]);
            ulong U64(int o) => ((ulong)U32(o) << 32) | U32(o + 4);
            bool gotSize = false;
            for (int i = 4; i + 32 < b.Length; i++)
            {
                if (b[i] == 'm' && b[i + 1] == 'v' && b[i + 2] == 'h' && b[i + 3] == 'd' && durMs == 0)
                {
                    int v = b[i + 4];
                    ulong ts = v == 1 ? U32(i + 24) : U32(i + 16);
                    ulong du = v == 1 ? U64(i + 28) : U32(i + 20);
                    if (ts > 0) durMs = (int)(du * 1000UL / ts);
                }
                else if (!gotSize && b[i] == 't' && b[i + 1] == 'k' && b[i + 2] == 'h' && b[i + 3] == 'd')
                {
                    int v = b[i + 4];
                    int o = i + 4 + (v == 1 ? 88 : 76);
                    if (o + 8 <= b.Length)
                    {
                        int tw = (int)(U32(o) >> 16), th = (int)(U32(o + 4) >> 16);
                        if (tw > 0 && th > 0) { w = tw; h = th; gotSize = true; }
                    }
                }
                if (durMs > 0 && gotSize) break;
            }
        }
        catch { }
    }

    public static VideoCutscenePlayer Create(Game game, AssetManager assets, string id)
    {
        try
        {
            string mp4 = assets?.ResolvePath($"videos/{id}.mp4");
            // Store build: some official cutscenes are Matroska (.mkv) files downloaded as they are.
            if (mp4 == null || !global::FNF_MonoGame.Engine.FsCI.FileExists(mp4)) mp4 = assets?.ResolvePath($"videos/{id}.mkv") ?? mp4;
            if (mp4 == null || !global::FNF_MonoGame.Engine.FsCI.FileExists(mp4)) { Console.WriteLine($"[VIDEO] Video file does not exist: videos/{id}.mp4"); return null; }
            int durMs = 0, w = 1280, h = 720; float fps = 24f;
            string meta = mp4 + ".meta";
            if (!global::FNF_MonoGame.Engine.FsCI.FileExists(meta)) Mp4Info(mp4, ref durMs, ref w, ref h); // mod videos (Psych startVideo) have no .meta
            if (global::FNF_MonoGame.Engine.FsCI.FileExists(meta))
            {
                var p = global::FNF_MonoGame.Engine.FsCI.ReadAllText(meta).Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4)
                {
                    durMs = int.Parse(p[0], CultureInfo.InvariantCulture); w = int.Parse(p[1], CultureInfo.InvariantCulture);
                    h = int.Parse(p[2], CultureInfo.InvariantCulture); fps = float.Parse(p[3], CultureInfo.InvariantCulture);
                }
            }
            Func<(XnbVideoContent, Video)> load = () =>
            {
#if DESKTOPGL || FNF_PORTABLE_VIDEO
                // DesktopGL (Linux/macOS): no content-pipeline VideoReader; Platforms/Shared/PortableVideo.cs (ffmpeg)
                XnbVideoContent c = null;
                var v = new Video(mp4, durMs, w, h, fps);
#else
                var c = new XnbVideoContent(game.Services, Path.GetDirectoryName(mp4), Path.GetFileName(mp4), durMs, w, h, fps);
                var v = c.Load<Video>(Path.GetFileNameWithoutExtension(mp4));
#endif
#if XBOX_UWP
                UwpVideoPlayer.Register(v, mp4);
#endif
                return (c, v);
            };
            var (content, video) = load();
            Console.WriteLine($"[VIDEO] loaded {id}: {w}x{h} {fps} fps {durMs} ms");
            return new VideoCutscenePlayer(id, content, video, durMs / 1000f) { _reload = load, _path = mp4 };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[VIDEO] failed to load '{id}': {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    public bool Play(float volume)
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                DxResetStaticCallback();
                _player = new VideoPlayer();
                _player.Volume = Math.Clamp(volume, 0f, 1f);
                if (!DxStartWithoutWait(_player, _video)) _player.Play(_video);
                _started = true; _paused = false; Ended = false; _seenPlaying = false; _startClock = 0f;
#if DESKTOPGL || FNF_PORTABLE_VIDEO
                // ffmpeg missing (Android / Linux without ffmpeg): end at once = cutscene skipped, the song flow goes on
                if (_player.State == MediaState.Stopped) { Console.WriteLine($"[VIDEO] no decoder: skipped '{Id}'"); Ended = true; }
#endif
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VIDEO] play attempt {attempt} failed '{Id}': {ex.GetType().Name}: {ex.Message}");
                try { _player?.Dispose(); } catch { }
                _player = null;
            }
        }
        return false;
    }

    // ---- MonoGame 3.8.1 WindowsDX VideoPlayer workarounds (reflection; the fields do not exist on UWP, where the
    // public API is used as is) ----
    //  * VideoPlayer.Play() throws "cannot start video" when the Media Foundation clock is not running after ~0.5 s
    //    (busy machine) and then closes the session: start it with PlatformPlay() and let Update() wait instead.
    //  * The session-event callback is static and bound to the first player's MediaSession: reset it so every new
    //    player (one per video - Stop() closes the session for good) gets its events (OnTopologyReady -> volume).
    private static readonly System.Reflection.BindingFlags NP = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    private static readonly System.Reflection.BindingFlags NS = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;

    private static void DxResetStaticCallback()
    {
#if XBOX_UWP
        return;
#endif
        try { typeof(VideoPlayer).GetField("_callback", NS)?.SetValue(null, null); } catch { }
    }

    private static bool DxStartWithoutWait(VideoPlayer p, Video v)
    {
#if XBOX_UWP
        return false;
#endif
        try
        {
            var t = typeof(VideoPlayer);
            var fVideo = t.GetField("_currentVideo", NP);
            var fState = t.GetField("_state", NP);
            var mPlay = t.GetMethod("PlatformPlay", NP);
            if (fVideo == null || fState == null || mPlay == null) return false;
            fVideo.SetValue(p, v);
            mPlay.Invoke(p, null);
            fState.SetValue(p, MediaState.Playing);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[VIDEO] PlatformPlay failed: {ex.InnerException?.Message ?? ex.Message}");
            return false;
        }
    }

    private bool _seenPlaying;
    private float _startClock;

    /// <summary>Per frame: volume follows the game volume (hxvlc autoVolumeHandle), end detection.</summary>
    public void Update(float volume)
    {
        if (_player == null || !_started || Ended) return;
        try
        {
            float v = Math.Clamp(volume, 0f, 1f);
            if (Math.Abs(_player.Volume - v) > 0.001f) _player.Volume = v;
            if (!_paused)
            {
                var st = _player.State;
                if (st == MediaState.Playing) _seenPlaying = true;
                double pos = PositionSeconds;
                _startClock += 1f / 60f;
                // not started yet (clock not running): wait; give up after 10 s of never playing
                if (!_seenPlaying) { if (_startClock > 10f) { Console.WriteLine("[VIDEO] never started"); Ended = true; } return; }
                if (st == MediaState.Stopped || (DurationSeconds > 0 && pos >= DurationSeconds - 0.001)) Ended = true;
            }
        }
        catch (Exception ex) { Console.WriteLine($"[VIDEO] update failed: {ex.Message}"); Ended = true; }
    }

    public void Pause() { if (_player == null || _paused) return; try { _player.Pause(); } catch { } _paused = true; }
    public void Resume() { if (_player == null || !_paused) return; try { _player.Resume(); } catch { } _paused = false; }

    /// <summary>VideoCutscene.restartVideo: bitmap.time = 0; resume(). On WindowsDX a stopped session closes the
    /// Video's media source for good, so the Video is reloaded and played by a new player.</summary>
    public void Restart(float volume)
    {
        try { _player?.Stop(); } catch { }
        try { _player?.Dispose(); } catch { }
        _player = null; _lastTex = null;
        DisposeSr();
        try { _content?.Unload(); _content?.Dispose(); } catch { }
        try { (_content, _video) = _reload(); } catch (Exception ex) { Console.WriteLine($"[VIDEO] reload failed: {ex.Message}"); Ended = true; return; }
        if (!Play(volume)) Ended = true;
    }

    // WindowsDX VideoPlayer.GetTexture() copies the sample-grabber buffer into a Width x Height texture: when the decoder
    // output is padded (H.264 1920x1080 -> 1920x1088 RGB32 buffer; any size that is not a multiple of 16) SetData throws,
    // GetTexture retries 5x with Thread.Sleep (0..200 ms = ~0.5 s per draw) and the video is black (Tabi Last Chance end
    // video). Here the buffer is read directly (Video.SampleGrabber.TextureData), the padded size inferred from its
    // length and the visible Width x Height part drawn. Other platforms (UWP player, ffmpeg Video): GetTexture().
    private static readonly System.Reflection.BindingFlags NPI = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
    private static readonly System.Reflection.PropertyInfo _grabberProp = typeof(Video).GetProperty("SampleGrabber", NPI);
    private static System.Reflection.PropertyInfo _grabDataProp;
    private Texture2D _frameTex;
    private Rectangle _frameSrc;
    private Texture2D GetFrame(VideoPlayer p, GraphicsDevice gd)
    {
        if (_grabberProp == null || gd == null) { var t = p.GetTexture(); if (t != null) _frameSrc = t.Bounds; return t; }
        object grabber = _grabberProp.GetValue(_video);
        if (grabber == null) return null;
        _grabDataProp ??= grabber.GetType().GetProperty("TextureData", NPI);
        if (!(_grabDataProp?.GetValue(grabber) is byte[] data)) return null;
        int w = _video.Width, h = _video.Height, px = data.Length / 4, tw = w, th = h;
        if (px != w * h)
        {
            bool found = false;
            for (int sw = w; sw < w + 64 && !found; sw++)
                for (int sh = h; sh < h + 64; sh++)
                    if (sw * sh == px) { tw = sw; th = sh; found = true; break; }
            if (!found) return null;
        }
        if (_frameTex == null || _frameTex.IsDisposed || _frameTex.Width != tw || _frameTex.Height != th)
        {
            _frameTex?.Dispose();
            _frameTex = new Texture2D(gd, tw, th, false, SurfaceFormat.Bgr32);
        }
        _frameTex.SetData(data, 0, tw * th * 4);
        _frameSrc = new Rectangle(0, 0, w, h);
        return _frameTex;
    }

    private void DisposeSr()
    {
#if FNF_DX_SRCREADER
        try { _sr?.Dispose(); } catch { }
        _sr = null; _srTried = false;
#endif
    }

    /// <summary>FlxVideoSprite drawn on camCutscene: scale = min(W/w, H/h), screenCenter().</summary>
    public void Draw(SpriteBatch sb, int screenW, int screenH)
    {
        if (!Visible || _player == null) return;
        Texture2D tex = null;
        var __gt = System.Diagnostics.Stopwatch.StartNew();
        try { if (_player.State != MediaState.Stopped) tex = GetFrame(_player, sb.GraphicsDevice); } catch { tex = null; }
#if FNF_DX_SRCREADER
        // MonoGame's session topology (H.264 -> RGB32 sample grabber) delivers no frame for some files (Tabi 'tabi has a
        // crashout' 1920x1080: MF_E_ATTRIBUTENOTFOUND on the video branch; audio + clock still run). After 0.25 s of
        // clock without a frame, decode the picture with a SourceReader (video processing on) synced to the clock.
        if (tex == null && !_srTried && _path != null && _player.State == MediaState.Playing && PositionSeconds > 0.25)
        {
            _srTried = true;
            Console.WriteLine($"[VIDEO] no frame from the sample grabber: SourceReader fallback '{Id}'");
            _sr = new DxSourceReaderFrames(_path);
        }
        if (_sr != null && !_sr.Failed)
        {
            var t2 = _sr.Frame(sb.GraphicsDevice, PositionSeconds, ref _frameSrc);
            if (t2 != null) tex = t2;
        }
#endif
        double __gtMs = __gt.Elapsed.TotalMilliseconds;
        if (tex != null) _lastTex = tex; else tex = _lastTex;
        if (_drawLog && ++_drawLogN % 10 == 1) System.Console.WriteLine($"[VIDEO] draw n={_drawLogN} getTex={__gtMs:F1}ms state={_player.State} pos={PositionSeconds:F2} tex={(tex == null ? "null" : tex.Width + "x" + tex.Height + (tex.IsDisposed ? " disposed" : ""))}");
        if (tex == null || tex.IsDisposed) return;
        Rectangle src = _frameSrc.Width > 0 && _frameSrc.Width <= tex.Width && _frameSrc.Height <= tex.Height ? _frameSrc : tex.Bounds;
        float scale = Math.Min(screenW / (float)src.Width, screenH / (float)src.Height);
        float w = src.Width * scale, h = src.Height * scale;
        sb.Draw(tex, new Rectangle((int)Math.Round((screenW - w) / 2f), (int)Math.Round((screenH - h) / 2f), (int)Math.Round(w), (int)Math.Round(h)), src, Color.White);
    }

    public void Dispose()
    {
        try { _player?.Stop(); } catch { }
        try { _player?.Dispose(); } catch { }
        _player = null; _lastTex = null;
        try { _frameTex?.Dispose(); } catch { } _frameTex = null;
        DisposeSr();
        try { _content?.Unload(); _content?.Dispose(); } catch { }
    }
}

/// <summary>ContentManager that serves a generated XNB for one MonoGame Video (VideoReader layout:
/// string relativePath, int durationMs, int width, int height, float fps, int soundtrackType - each via ReadObject).</summary>
internal sealed class XnbVideoContent : ContentManager
{
    private readonly byte[] _xnb;

    public XnbVideoContent(IServiceProvider services, string absDir, string fileName, int durMs, int w, int h, float fps)
        : base(services, absDir)
    {
        _xnb = Build(fileName, durMs, w, h, fps);
    }

    protected override Stream OpenStream(string assetName) => new MemoryStream(_xnb, false);

    private static byte[] Build(string fileName, int durMs, int w, int h, float fps)
    {
        var body = new MemoryStream();
        using (var bw = new BinaryWriter(body, Encoding.UTF8, true))
        {
            string[] readers =
            {
                "Microsoft.Xna.Framework.Content.VideoReader",   // 1
                "Microsoft.Xna.Framework.Content.StringReader",  // 2
                "Microsoft.Xna.Framework.Content.Int32Reader",   // 3
                "Microsoft.Xna.Framework.Content.SingleReader",  // 4
            };
            Write7(bw, readers.Length);
            foreach (var r in readers) { bw.Write(r); bw.Write(0); }
            Write7(bw, 0);                // shared resources
            Write7(bw, 1);                // primary asset: VideoReader
            Write7(bw, 2); bw.Write(fileName);
            Write7(bw, 3); bw.Write(durMs);
            Write7(bw, 3); bw.Write(w);
            Write7(bw, 3); bw.Write(h);
            Write7(bw, 4); bw.Write(fps);
            Write7(bw, 3); bw.Write(0);   // VideoSoundtrackType.Music
        }
        var outS = new MemoryStream();
        using (var bw = new BinaryWriter(outS, Encoding.UTF8, true))
        {
            bw.Write((byte)'X'); bw.Write((byte)'N'); bw.Write((byte)'B');
            bw.Write((byte)'w'); bw.Write((byte)5); bw.Write((byte)0);
            bw.Write((int)(10 + body.Length));
            bw.Write(body.ToArray());
        }
        return outS.ToArray();
    }

    private static void Write7(BinaryWriter bw, int v)
    {
        uint u = (uint)v;
        while (u >= 0x80) { bw.Write((byte)(u | 0x80)); u >>= 7; }
        bw.Write((byte)u);
    }
}

#if FNF_DX_SRCREADER
/// <summary>Decodes the video picture of an .mp4 with a Media Foundation SourceReader on a background thread; the main
/// thread shows the newest frame whose timestamp is at or before the player clock. The decoder's NV12 output is converted
/// to BGRX here (BT.709 for HD, BT.601 below 720 lines, limited range - what VLC/hxvlc assumes for untagged H.264): MF's own
/// RGB32 "video processing" path is ~6x slower (1080p ~12 fps under load), too slow for real time.</summary>
internal sealed class DxSourceReaderFrames : IDisposable
{
    private static readonly Guid NV12 = new Guid("3231564E-0000-0010-8000-00AA00389B71");
    private readonly object _lk = new object();
    private readonly System.Collections.Generic.Queue<(long ts, byte[] data)> _q = new System.Collections.Generic.Queue<(long, byte[])>();
    private readonly System.Collections.Concurrent.ConcurrentBag<byte[]> _pool = new System.Collections.Concurrent.ConcurrentBag<byte[]>();
    private readonly System.Threading.Thread _thread;
    private volatile bool _stop;
    public volatile bool Failed, Eos;
    private int _w, _h, _stride;
    private bool _nv12;
    private Texture2D _tex;
    private double _decMs, _cvtMs; private int _decN, _frameN, _dropN; private long _shownTs;
    private long _clockTicks; // player clock (100 ns), written by Frame() on the main thread
    private static readonly bool _log = Environment.GetEnvironmentVariable("FNF_VIDEOLOG") == "1";

    public DxSourceReaderFrames(string path)
    {
        _thread = new System.Threading.Thread(() => Run(path)) { IsBackground = true, Name = "VideoSourceReader" };
        _thread.Start();
    }

    private static SharpDX.MediaFoundation.SourceReader Open(string path, bool nv12)
    {
        var attr = new SharpDX.MediaFoundation.MediaAttributes(2);
        if (!nv12) attr.Set(SharpDX.MediaFoundation.SourceReaderAttributeKeys.EnableVideoProcessing, 1);
        var reader = new SharpDX.MediaFoundation.SourceReader(path, attr);
        attr.Dispose();
        try
        {
            using var t = new SharpDX.MediaFoundation.MediaType();
            t.Set(SharpDX.MediaFoundation.MediaTypeAttributeKeys.MajorType, SharpDX.MediaFoundation.MediaTypeGuids.Video);
            t.Set(SharpDX.MediaFoundation.MediaTypeAttributeKeys.Subtype, nv12 ? NV12 : SharpDX.MediaFoundation.VideoFormatGuids.Rgb32);
            reader.SetCurrentMediaType(SharpDX.MediaFoundation.SourceReaderIndex.FirstVideoStream, t);
            return reader;
        }
        catch { reader.Dispose(); throw; }
    }

    private void Run(string path)
    {
        try
        {
            SharpDX.MediaFoundation.MediaManager.Startup();
            SharpDX.MediaFoundation.SourceReader reader;
            try { reader = Open(path, true); _nv12 = true; }
            catch { reader = Open(path, false); _nv12 = false; }
            using var _r = reader;
            reader.SetStreamSelection(SharpDX.MediaFoundation.SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(SharpDX.MediaFoundation.SourceReaderIndex.FirstVideoStream, true);
            using (var cur = reader.GetCurrentMediaType(SharpDX.MediaFoundation.SourceReaderIndex.FirstVideoStream))
            {
                long fs = cur.Get(SharpDX.MediaFoundation.MediaTypeAttributeKeys.FrameSize);
                _w = (int)(fs >> 32); _h = (int)(fs & 0xffffffff);
                int bpp = _nv12 ? 1 : 4;
                try { _stride = Math.Abs(cur.Get(SharpDX.MediaFoundation.MediaTypeAttributeKeys.DefaultStride)); } catch { _stride = _w * bpp; }
                if (_stride < _w * bpp) _stride = _w * bpp;
            }
            bool bt709 = _h >= 720;
            Console.WriteLine($"[VIDEO] SourceReader {(_nv12 ? "NV12" : "RGB32")} {_w}x{_h} stride {_stride}");
            byte[] raw = null;
            while (!_stop)
            {
                lock (_lk) { while (_q.Count >= 4 && !_stop) System.Threading.Monitor.Wait(_lk, 50); }
                if (_stop) break;
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                var sample = reader.ReadSample(SharpDX.MediaFoundation.SourceReaderIndex.FirstVideoStream, SharpDX.MediaFoundation.SourceReaderControlFlags.None,
                    out int _, out var flags, out long ts);
                long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                if ((flags & SharpDX.MediaFoundation.SourceReaderFlags.Endofstream) != 0) { sample?.Dispose(); Eos = true; break; }
                if (sample == null) continue;
                // late frame (conversion slower than real time under load): drop it instead of showing the video behind the audio
                if (ts + 1000000 < System.Threading.Interlocked.Read(ref _clockTicks)) { sample.Dispose(); _dropN++; continue; }
                int outLen = _w * _h * 4;
                if (!_pool.TryTake(out byte[] data) || data.Length != outLen) data = new byte[outLen];
                using (var buf = sample.ConvertToContiguousBuffer())
                {
                    IntPtr ptr = buf.Lock(out int _, out int len);
                    try
                    {
                        if (_nv12)
                        {
                            if (raw == null || raw.Length < len) raw = new byte[len];
                            System.Runtime.InteropServices.Marshal.Copy(ptr, raw, 0, len);
                            int planeRows = (int)(len / (_stride * 1.5));
                            if (planeRows < _h) planeRows = _h;
                            Nv12ToBgrx(raw, len, _stride, planeRows, _w, _h, data, bt709);
                        }
                        else
                        {
                            for (int y = 0; y < _h && (y + 1) * _stride <= len; y++)
                                System.Runtime.InteropServices.Marshal.Copy(ptr + y * _stride, data, y * _w * 4, _w * 4);
                        }
                    }
                    finally { buf.Unlock(); }
                }
                sample.Dispose();
                long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
                _decMs += (t1 - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; _cvtMs += (t2 - t1) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; _decN++;
                lock (_lk) _q.Enqueue((ts, data));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[VIDEO] SourceReader failed: {ex.GetType().Name}: {ex.Message}");
            Failed = true;
        }
    }

    private static void Nv12ToBgrx(byte[] src, int len, int stride, int planeRows, int w, int h, byte[] dst, bool bt709)
    {
        // limited-range YCbCr -> RGB, 10-bit fixed point
        int cy = 1192, crv = bt709 ? 1836 : 1634, cgu = bt709 ? 218 : 401, cgv = bt709 ? 546 : 833, cbu = bt709 ? 2163 : 2066;
        int uvBase = stride * planeRows;
        System.Threading.Tasks.Parallel.For(0, (h + 1) / 2, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, yy =>
        {
            int uvRow = uvBase + yy * stride;
            if (uvRow + w > len) return;
            for (int y = yy * 2; y < Math.Min(h, yy * 2 + 2); y++)
            {
                int yRow = y * stride, d = y * w * 4;
                for (int x = 0; x < w; x += 2)
                {
                    int u = src[uvRow + x] - 128, v = src[uvRow + x + 1] - 128;
                    int rr = crv * v + 512, gg = -cgu * u - cgv * v + 512, bb = cbu * u + 512;
                    for (int k = 0; k < 2 && x + k < w; k++)
                    {
                        int Y = (src[yRow + x + k] - 16) * cy;
                        int r = (Y + rr) >> 10, g = (Y + gg) >> 10, b = (Y + bb) >> 10;
                        dst[d] = (byte)(b < 0 ? 0 : b > 255 ? 255 : b);
                        dst[d + 1] = (byte)(g < 0 ? 0 : g > 255 ? 255 : g);
                        dst[d + 2] = (byte)(r < 0 ? 0 : r > 255 ? 255 : r);
                        dst[d + 3] = 255;
                        d += 4;
                    }
                }
            }
        });
    }

    /// <summary>Newest decoded frame at or before the clock position (null until the first one).</summary>
    public Texture2D Frame(GraphicsDevice gd, double posSec, ref Rectangle src)
    {
        byte[] pick = null;
        long now = (long)(posSec * 10000000.0) + 1;
        System.Threading.Interlocked.Exchange(ref _clockTicks, now);
        lock (_lk)
        {
            while (_q.Count > 0 && _q.Peek().ts <= now)
            {
                if (pick != null) _pool.Add(pick);
                var f = _q.Dequeue(); pick = f.data; _shownTs = f.ts;
            }
            if (pick != null) System.Threading.Monitor.PulseAll(_lk);
        }
        if (pick != null && _w > 0)
        {
            if (_tex == null || _tex.IsDisposed || _tex.Width != _w || _tex.Height != _h)
            {
                _tex?.Dispose();
                _tex = new Texture2D(gd, _w, _h, false, SurfaceFormat.Bgr32);
            }
            _tex.SetData(pick, 0, _w * _h * 4);
            _pool.Add(pick);
        }
        if (_tex != null) src = new Rectangle(0, 0, _w, _h);
        if (_log && ++_frameN % 60 == 0)
            Console.WriteLine($"[VIDEO] SR pos={posSec:F2} shown={_shownTs / 1e7:F2} q={_q.Count} decoded={_decN} dropped={_dropN} dec={(_decN > 0 ? _decMs / _decN : 0):F1}ms cvt={(_decN > 0 ? _cvtMs / _decN : 0):F1}ms");
        return _tex;
    }

    public void Dispose()
    {
        _stop = true;
        lock (_lk) System.Threading.Monitor.PulseAll(_lk);
        try { _thread.Join(2000); } catch { }
        try { _tex?.Dispose(); } catch { }
        _tex = null;
    }
}
#endif
