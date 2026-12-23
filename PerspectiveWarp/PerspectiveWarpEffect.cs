using System;
using PaintDotNet;
using PaintDotNet.Effects;
using PaintDotNet.Imaging;
using PaintDotNet.Rendering;

namespace PerspectiveWarp
{
    /// <summary>The area being transformed: a rectangle, plus a mask when the selection isn't rectangular.</summary>
    public sealed class SourceArea
    {
        public RectInt32 Rect;
        public byte[] Mask;   // one byte per pixel of Rect; null means fully selected
        public Pt[] Corners;  // document pixels; the shape the handles start on
        public bool IsQuad;   // selection is itself four-sided, so its own edges are the outline
    }

    public sealed class WarpToken : EffectConfigToken
    {
        public SourceArea Area;
        public Pt[] Quad;
        public bool Fast;
        public WarpToken() { }
        private WarpToken(WarpToken o) : base(o) { Area = o.Area; Quad = (Pt[])o.Quad?.Clone(); Fast = o.Fast; }
        public override object Clone() => new WarpToken(this);
    }

    public sealed class PluginSupportInfo : IPluginSupportInfo
    {
        public string Author => "Perspective Warp";
        public string Copyright => "";
        public string DisplayName => "Perspective Warp";
        public Version Version => typeof(PluginSupportInfo).Assembly.GetName().Version;
        public Uri WebsiteUri => new Uri("https://www.getpaint.net/");
    }

    [PluginSupportInfo(typeof(PluginSupportInfo))]
    [EffectCategory(EffectCategory.Effect)]
    public sealed class PerspectiveWarpEffect : BitmapEffect<WarpToken>
    {
        private WarpToken token;
        private QuadMap map;
        private Warper warper;
        private SourceArea warperArea;

        public PerspectiveWarpEffect()
            : base("Perspective Warp", (IBitmapSource)null, null, BitmapEffectOptions.Create() with { IsConfigurable = true }) { }

        protected override IEffectConfigForm OnCreateConfigForm() => new WarpOverlayForm();

        internal static unsafe byte[] ReadLayer(IEffectEnvironment env, RectInt32 r)
        {
            var data = new byte[r.Width * r.Height * 4];
            using var bmp = env.Document.Layers[env.SourceLayerIndex].GetBitmap(PixelFormats.Bgra32);
            RectInt32? rect = r;
            fixed (byte* p = data) bmp.CopyPixels(p, r.Width * 4, (uint)data.Length, rect);
            return data;
        }

        protected override void OnSetToken(WarpToken newToken)
        {
            token = newToken;
            map = null;
            if (token?.Area != null && token.Quad != null && QuadMap.IsValid(token.Quad))
            {
                if (warper == null || !ReferenceEquals(warperArea, token.Area))
                {
                    RectInt32 r = token.Area.Rect;
                    SizeInt32 size = Environment.Document.Size;
                    // "Repeat" on a smaller image can leave the remembered area out of bounds.
                    if (r.Left < 0 || r.Top < 0 || r.Right > size.Width || r.Bottom > size.Height) { base.OnSetToken(newToken); return; }
                    warper = new Warper(ReadLayer(Environment, r), token.Area.IsQuad ? null : token.Area.Mask, r.Width, r.Height);
                    warperArea = token.Area;
                }
                var origin = new Pt(token.Area.Rect.Left, token.Area.Rect.Top);
                map = new QuadMap(token.Quad, Array.ConvertAll(token.Area.Corners, p => p - origin));
            }
            base.OnSetToken(newToken);
        }

        protected override unsafe void OnRender(IBitmapEffectOutput output)
        {
            RectInt32 b = output.Bounds;
            byte[] src = ReadLayer(Environment, b);
            using IBitmapLock<ColorBgra32> dst = output.LockBgra32();
            RectInt32 r = token?.Area?.Rect ?? default;
            byte[] mask = token?.Area?.Mask;
            fixed (byte* s = src)
            {
                for (int y = 0; y < b.Height; y++)
                {
                    if (IsCancelRequested) return;
                    byte* row = s + (long)y * b.Width * 4;
                    int dy = b.Top + y;
                    if (map != null)
                    {
                        if (dy >= r.Top && dy < r.Bottom)
                            for (int x = Math.Max(b.Left, r.Left); x < Math.Min(b.Right, r.Right); x++)
                            {
                                byte* p = row + (x - b.Left) * 4;
                                int keep = mask == null ? 0 : 255 - mask[(dy - r.Top) * r.Width + x - r.Left];
                                p[3] = (byte)((p[3] * keep + 127) / 255);
                                if (p[3] == 0) p[0] = p[1] = p[2] = 0;
                            }
                        warper.RenderRow(map, row, b.Left, dy, b.Width, token.Fast);
                    }
                    Buffer.MemoryCopy(row, (byte*)dst.Buffer + (long)y * dst.BufferStride, b.Width * 4, b.Width * 4);
                }
            }
        }
    }

    /// <summary>Only sets the selection. It is an effect because that is the only way a plugin can get on the menu.</summary>
    [PluginSupportInfo(typeof(PluginSupportInfo))]
    [EffectCategory(EffectCategory.Effect)]
    public sealed class QuadSelectEffect : BitmapEffect<WarpToken>
    {
        public QuadSelectEffect()
            : base("Quadrilateral Select", (IBitmapSource)null, null, BitmapEffectOptions.Create() with { IsConfigurable = true }) { }

        protected override IEffectConfigForm OnCreateConfigForm() => new WarpOverlayForm(true);

        protected override unsafe void OnRender(IBitmapEffectOutput output)
        {
            RectInt32 b = output.Bounds;
            byte[] src = PerspectiveWarpEffect.ReadLayer(Environment, b);
            using IBitmapLock<ColorBgra32> dst = output.LockBgra32();
            fixed (byte* s = src)
                for (int y = 0; y < b.Height; y++)
                    Buffer.MemoryCopy(s + (long)y * b.Width * 4, (byte*)dst.Buffer + (long)y * dst.BufferStride, b.Width * 4, b.Width * 4);
        }
    }
}
