using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace FNF_MonoGame.Engine.PsychEngine;

/// <summary>
/// Psych Engine LuaText (makeLuaText) / HScript FlxText. Rendered like flixel 5.6.1 FlxText: the text is laid out by
/// OpenFL rules (2 px gutter, em-sized font, whole-pixel advances, word wrap inside fieldWidth - 4, LEFT/CENTER/RIGHT)
/// into its own bitmap together with the border copies (OUTLINE 8 / OUTLINE_FAST 4 / SHADOW diagonal copies, clipped to
/// the bitmap like FlxText.applyBorderStyle), and that bitmap is drawn as an FlxSprite (x, y, offset, origin = centre,
/// scale, angle, alpha; antialiasing false by default = nearest when transformed).
/// </summary>
public class LuaText
{
    public string Tag { get; set; } = "";
    public string Text { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float FieldWidth { get; set; }
    public float FieldHeight { get; set; }
    public int Size { get; set; } = 16;
    public Color TextColor { get; set; } = Color.White;
    public Color BorderColor { get; set; } = Color.Black;
    public float BorderSize { get; set; } = 2;
    public string BorderStyle { get; set; } = "outline"; // none, outline, outline_fast, shadow
    public string Alignment { get; set; } = "center"; // left, center, right, justify
    public float Alpha { get; set; } = 1f;
    public bool Visible { get; set; } = true;
    public float ScrollFactorX { get; set; } = 0f;
    public float ScrollFactorY { get; set; } = 0f;
    public string Camera { get; set; } = "hud";
    public bool AutoSize { get; set; } = true;
    public bool WordWrap { get; set; } = true;
    public string FontName { get; set; } = "vcr";
    public bool Italic { get; set; }
    public float ScaleX { get; set; } = 1f;
    public float ScaleY { get; set; } = 1f;
    public float Angle { get; set; }
    /// <summary>FlxSprite.defaultAntialiasing = false: FlxText draws its bitmap with nearest sampling.</summary>
    public bool Antialiasing { get; set; }
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }
    public float OffsetX, OffsetY;
    public float? OriginX, OriginY;

    /// <summary>Legacy (unused by the bitmap renderer; kept for callers that set it).</summary>
    public FontStashSharp.SpriteFontBase Font { get; set; }

    // Psych Engine property names are lowercase - aliases so getProperty/setProperty work.
    public float x { get => X; set => X = value; }
    public float y { get => Y; set => Y = value; }
    public float alpha { get => Alpha; set => Alpha = value; }
    public bool visible { get => Visible; set => Visible = value; }
    public float width => Width;
    public float height => Height;
    public int size { get => Size; set => Size = Math.Max(1, value); }
    public string text { get => Text; set => Text = value ?? ""; }
    public object alignment { get => Alignment; set => Alignment = value?.ToString()?.Trim().ToLowerInvariant() ?? "left"; }
    /// <summary>FlxText.camera / cameras: camHUD (default for makeLuaText), camOther, or a camera name.</summary>
    public object camera
    {
        get => Camera;
        set
        {
            if (value is PsychCamera pc) Camera = pc == PsychCamera.HudCam ? "hud" : pc == PsychCamera.OtherCam ? "other" : "game";
            else if (value is string str) Camera = str;
        }
    }
    public object cameras { get => new object[] { camera }; set { var f = value is System.Collections.IList l ? (l.Count > 0 ? l[0] : null) : FNF_MonoGame.Scenes.HxUtil.ArrayFirst(value); if (f != null) camera = f; } }
    public float borderSize { get => BorderSize; set => BorderSize = value; }
    public object borderStyle { get => BorderStyle; set => BorderStyle = BorderStyleName(value); }
    public object borderColor { get => (int)(((uint)BorderColor.A << 24) | ((uint)BorderColor.R << 16) | ((uint)BorderColor.G << 8) | BorderColor.B); set => BorderColor = ToColor(value, true); }
    public float fieldWidth { get => FieldWidth; set => FieldWidth = value; }
    public float fieldHeight { get => FieldHeight; set => FieldHeight = value; }
    public float scrollX { get => ScrollFactorX; set => ScrollFactorX = value; }
    public float scrollY { get => ScrollFactorY; set => ScrollFactorY = value; }
    public float angle { get => Angle; set => Angle = value; }
    public bool antialiasing { get => Antialiasing; set => Antialiasing = value; }
    public bool flipX { get => FlipX; set => FlipX = value; }
    public bool flipY { get => FlipY; set => FlipY = value; }
    public bool italic { get => Italic; set => Italic = value; }
    public bool autoSize { get => AutoSize; set => AutoSize = value; }
    public bool wordWrap { get => WordWrap; set => WordWrap = value; }
    public string font { get => FontName; set => FontName = string.IsNullOrEmpty(value) ? "vcr" : value; }
    /// <summary>FlxText.color = the text fill colour (set_color changes the text format, not a sprite tint).</summary>
    public object color { get => (TextColor.R << 16) | (TextColor.G << 8) | TextColor.B; set => TextColor = ToColor(value, false); }
    private FNF_MonoGame.Scenes.HxPoint _scale, _offset, _origin, _scroll;
    public FNF_MonoGame.Scenes.HxPoint scale => _scale ??= new FNF_MonoGame.Scenes.HxPoint(() => ScaleX, v => ScaleX = v, () => ScaleY, v => ScaleY = v);
    public FNF_MonoGame.Scenes.HxPoint offset => _offset ??= new FNF_MonoGame.Scenes.HxPoint(() => OffsetX, v => OffsetX = v, () => OffsetY, v => OffsetY = v);
    public FNF_MonoGame.Scenes.HxPoint origin => _origin ??= new FNF_MonoGame.Scenes.HxPoint(() => OriginX ?? Width / 2f, v => OriginX = v, () => OriginY ?? Height / 2f, v => OriginY = v);
    public FNF_MonoGame.Scenes.HxPoint scrollFactor => _scroll ??= new FNF_MonoGame.Scenes.HxPoint(() => ScrollFactorX, v => ScrollFactorX = v, () => ScrollFactorY, v => ScrollFactorY = v);

    public LuaText(string tag, string text, float width, float x, float y)
    {
        Tag = tag;
        Text = text ?? "";
        FieldWidth = width;
        X = x;
        Y = y;
    }

    internal static string BorderStyleName(object v)
    {
        string s = v?.ToString()?.Trim().ToLowerInvariant() ?? "none";
        return s switch { "shadow" => "shadow", "outline" => "outline", "outline_fast" or "outlinefast" => "outline_fast", _ => "none" };
    }

    private static Color ToColor(object v, bool keepAlpha)
    {
        if (v is Color c) return c;
        if (v is string s) return CoolUtil.ColorFromString(s);
        long n = Convert.ToInt64(v);
        var col = new Color((int)((n >> 16) & 255), (int)((n >> 8) & 255), (int)(n & 255), keepAlpha ? (int)((n >> 24) & 255) : 255);
        return col;
    }

    // ------------------------------------------------------------------ layout (OpenFL TextField rules)

    /// <summary>A loaded font file: FontStashSharp system + head/hhea metrics (OpenFL sizes text by em).</summary>
    public sealed class Face
    {
        public FontStashSharp.FontSystem Sys;
        public float Upm = 1000, Asc = 800, Desc = -200;
        /// <summary>nokiafc22.ttf (flixel default font): advances from the FreeType autohinted table (NokiaHinting).</summary>
        public bool Nokia;
        private readonly Dictionary<float, FontStashSharp.SpriteFontBase> _fonts = new();
        private readonly Dictionary<char, float> _adv = new();
        private FontStashSharp.SpriteFontBase _measure;
        /// <summary>FontStashSharp sizes by ascent - descent (stb ScaleForPixelHeight); OpenFL by em.</summary>
        public FontStashSharp.SpriteFontBase At(int em)
        {
            float fs = em * (Asc - Desc) / Upm;
            if (!_fonts.TryGetValue(fs, out var f)) { f = Sys.GetFont(fs); _fonts[fs] = f; }
            return f;
        }
        /// <summary>Advance in font units (measured at a big size: FontStash advances are whole pixels).</summary>
        public float AdvanceUnits(char c)
        {
            if (_adv.TryGetValue(c, out var a)) return a;
            const float big = 512f;
            _measure ??= Sys.GetFont(big);
            string s = c.ToString();
            float w = _measure.MeasureString("H" + s + "H").X - _measure.MeasureString("HH").X;
            a = w * (Asc - Desc) / big;
            _adv[c] = a;
            return a;
        }
        public static void ReadMetrics(byte[] b, out float upm, out float asc, out float desc)
        {
            upm = 1000; asc = 800; desc = -200;
            int U16(int o) => (b[o] << 8) | b[o + 1];
            int S16(int o) => (short)((b[o] << 8) | b[o + 1]);
            int n = U16(4), head = -1, hhea = -1;
            for (int i = 0; i < n; i++)
            {
                int r = 12 + 16 * i;
                string tag = System.Text.Encoding.ASCII.GetString(b, r, 4);
                int off = (b[r + 8] << 24) | (b[r + 9] << 16) | (b[r + 10] << 8) | b[r + 11];
                if (tag == "head") head = off; else if (tag == "hhea") hhea = off;
            }
            if (head >= 0) upm = U16(head + 18);
            if (hhea >= 0) { asc = S16(hhea + 4); desc = S16(hhea + 6); }
        }
    }

    /// <summary>Resolves a font name to a loaded face (set by PlayScene).</summary>
    public static Func<string, Face> FaceResolver;

    internal Face CurrentFace => FaceResolver?.Invoke(FontName);

    internal struct Line { public string S; public float W; }

    private float Adv(Face f, char c)
    {
        if (f.Nokia && NokiaHinting.Advance(c, Size) is int h) return h; // native: lime TextLayout autoHint = FreeType hinted advances
        return MathF.Round(f.AdvanceUnits(c) * Size / f.Upm); // whole-pixel advances (16 px VCR -> 9)
    }

    /// <summary>OpenFL TextEngine: each line advances offsetY by ceil(ascent + descent + leading).</summary>
    internal static float LineStep(float lineH) => MathF.Ceiling(lineH);

    private float StrW(Face f, string s) { float w = 0; foreach (char c in s) w += Adv(f, c); return w; }

    internal List<Line> Layout(Face f, out float lineH)
    {
        lineH = (f.Asc - f.Desc) / f.Upm * Size;
        var lines = new List<Line>();
        float avail = FieldWidth - 4f;
        bool wrap = WordWrap && FieldWidth > 0;
        foreach (var para in (Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (!wrap) { lines.Add(new Line { S = para, W = StrW(f, para.TrimEnd(' ')) }); continue; }
            string cur = "";
            foreach (var word in para.Split(' '))
            {
                string cand = cur.Length == 0 ? word : cur + " " + word;
                if (cur.Length > 0 && StrW(f, cand) > avail) { lines.Add(new Line { S = cur, W = StrW(f, cur.TrimEnd(' ')) }); cur = word; }
                else cur = cand;
            }
            lines.Add(new Line { S = cur, W = StrW(f, cur.TrimEnd(' ')) });
        }
        return lines;
    }

    private float TextWidth(Face f) { float m = 0; foreach (var l in Layout(f, out _)) m = Math.Max(m, l.W); return m; }

    /// <summary>FlxText width/height (frame size): fieldWidth (or textWidth + 4) x ceil(textHeight) + 4.</summary>
    public float Width
    {
        get
        {
            if (FieldWidth > 0) return MathF.Ceiling(FieldWidth);
            var f = CurrentFace;
            return f != null ? MathF.Ceiling(TextWidth(f) + 4f) : MaxLineChars() * (float)Math.Round(Size * 1200.0 / 2048.0) + 4f;
        }
    }
    public float Height
    {
        get
        {
            if (FieldHeight > 0 && !AutoSize) return FieldHeight;
            var f = CurrentFace;
            if (f == null) return LineCount() * (float)Math.Ceiling(Size * 0.9) + 4f;
            var lines = Layout(f, out float lh);
            // OpenFL textHeight = ceil(lastLine.offsetY - 2 + ascent + descent), offsetY stepping by ceil(lineHeight)
            return MathF.Ceiling((lines.Count - 1) * LineStep(lh) + lh) + 4f;
        }
    }
    private int LineCount() { if (string.IsNullOrEmpty(Text)) return 1; int n = 1; foreach (char c in Text) if (c == '\n') n++; return n; }
    private int MaxLineChars() { int m = 0; foreach (var l in (Text ?? "").Split('\n')) m = Math.Max(m, l.Length); return m; }

    public float getWidth() => Width;
    public float getHeight() => Height;

    // ------------------------------------------------------------------ bitmap (FlxText.regenGraphic)

    internal RenderTarget2D Bitmap;
    private string _bitmapKey;

    private string Key() => string.Join("\u0001", Text, Size, FontName, FieldWidth, FieldHeight, AutoSize, WordWrap, Alignment,
        BorderStyle, BorderSize, BorderColor.PackedValue, TextColor.PackedValue);

    /// <summary>Re-render the text bitmap when its content changed. Must run outside any SpriteBatch.Begin, with the
    /// current render target PreserveContents (PlayScene calls it at the start of Draw).</summary>
    public void EnsureBitmap(GraphicsDevice gd, SpriteBatch sb)
    {
        string key = Key();
        if (Bitmap != null && !Bitmap.IsDisposed && key == _bitmapKey) return;
        var face = CurrentFace;
        if (face == null) return;
        var lines = Layout(face, out float lineH);
        int w = Math.Max(1, (int)Width), h = Math.Max(1, (int)Height);
        if (Bitmap == null || Bitmap.IsDisposed || Bitmap.Width != w || Bitmap.Height != h)
        {
            Bitmap?.Dispose();
            Bitmap = new RenderTarget2D(gd, w, h, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        }
        _bitmapKey = key;
        var prev = gd.GetRenderTargets();
        gd.SetRenderTarget(Bitmap);
        gd.Clear(Color.Transparent);
        var font = face.At(Size);
        // OpenFL baseline = gutter 2 + em ascent (+ line * (ascent + descent)); FontStash places the baseline its ascent
        // (= the same em ascent at this size) below the draw position -> line top = 2 + line * lineHeight.
        float avail = w - 4f;
        // border copies (flixel applyBorderStyle: iterations = int(borderSize), delta = borderSize / iterations, cumulative)
        var offs = new List<Vector2>();
        string style = BorderSize > 0 ? BorderStyle : "none";
        int iters = Math.Max(1, (int)BorderSize);
        float delta = BorderSize / iters;
        if (style == "outline")
            for (int i = 1; i <= iters; i++) { float d = delta * i; for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) if (dx != 0 || dy != 0) offs.Add(new Vector2(dx * d, dy * d)); }
        else if (style == "outline_fast")
            for (int i = 1; i <= iters; i++) { float d = delta * i; offs.Add(new Vector2(-d, -d)); offs.Add(new Vector2(d, -d)); offs.Add(new Vector2(d, d)); offs.Add(new Vector2(-d, d)); }
        else if (style == "shadow")
            for (int i = 1; i <= iters; i++) offs.Add(new Vector2(delta * i, delta * i));
        sb.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp);
        for (int pass = 0; pass < 2; pass++)
        {
            var col = pass == 0 ? BorderColor : new Color(TextColor, 255);
            if (pass == 0 && offs.Count == 0) continue;
            for (int li = 0; li < lines.Count; li++)
            {
                var ln = lines[li];
                float sx = 2f;
                string al = Alignment ?? "left";
                if (al == "center") sx += MathF.Floor((avail - ln.W) / 2f);
                else if (al == "right") sx += avail - ln.W;
                // OpenFL places the baseline on a whole pixel: floor(gutter 2 + line * lineHeight + em ascent) (native: VCR 28 /
                // pixel 20 glyphs sat 1 px higher than a rounded baseline); FontStash puts the baseline 'ascent' below y.
                float ascPx = Size * face.Asc / face.Upm;
                float top = MathF.Floor(2f + li * LineStep(lineH) + ascPx) - ascPx;
                float gx = sx;
                foreach (char c in ln.S)
                {
                    if (c != ' ')
                    {
                        var p = new Vector2(MathF.Round(gx), top);
                        if (pass == 0) foreach (var o in offs) font.DrawText(sb, c.ToString(), p + o, col);
                        else font.DrawText(sb, c.ToString(), p, col);
                    }
                    gx += Adv(face, c);
                }
            }
        }
        sb.End();
        if (prev != null && prev.Length > 0) gd.SetRenderTargets(prev); else gd.SetRenderTarget(null);
    }

    /// <summary>Draw the text bitmap as a flixel sprite in the current (screen-space) batch.</summary>
    public void Draw(SpriteBatch spriteBatch) => DrawAt(spriteBatch, X - OffsetX, Y - OffsetY);

    /// <summary>Draw with the frame's top-left at (left, top) in the batch's space (camGame: WorldToScreen of x - offset
    /// with the text's scrollFactor, like FlxSprite.getScreenPosition).</summary>
    public void DrawAt(SpriteBatch spriteBatch, float left, float top)
    {
        if (!Visible || Alpha <= 0 || Bitmap == null || Bitmap.IsDisposed || string.IsNullOrEmpty(Text)) return;
        float w = Bitmap.Width, h = Bitmap.Height;
        float ox = OriginX ?? w / 2f, oy = OriginY ?? h / 2f;
        var pos = new Vector2(left + ox, top + oy);
        // nearest only matters when the bitmap is not drawn 1:1 on whole pixels
        var m = FNF_MonoGame.Scenes.PlayScene.SbMatrix(spriteBatch) ?? Matrix.Identity;
        bool oneToOne = ScaleX == 1f && ScaleY == 1f && Angle % 360f == 0f && m.M11 == 1f && m.M22 == 1f && m.M12 == 0f && m.M21 == 0f
                        && left % 1f == 0f && top % 1f == 0f && m.M41 % 1f == 0f && m.M42 % 1f == 0f;
        var smp = Antialiasing ? SamplerState.LinearClamp : (oneToOne ? null : SamplerState.PointClamp);
        var saved = FNF_MonoGame.Scenes.PlayScene.SbSwap(spriteBatch, BlendState.AlphaBlend, smp); // bitmap is premultiplied
        var fx = SpriteEffects.None;
        if (FlipX) fx |= SpriteEffects.FlipHorizontally;
        if (FlipY) fx |= SpriteEffects.FlipVertically;
        spriteBatch.Draw(Bitmap, pos, null, Color.White * Math.Clamp(Alpha, 0f, 1f), MathHelper.ToRadians(Angle), new Vector2(ox, oy), new Vector2(ScaleX, ScaleY), fx, 0f);
        FNF_MonoGame.Scenes.PlayScene.SbRestore(spriteBatch, saved);
    }
}
