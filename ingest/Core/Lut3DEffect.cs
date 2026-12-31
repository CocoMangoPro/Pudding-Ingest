using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace PuddingIngest.Core
{
    public sealed class Lut3DEffect : ShaderEffect
    {
        private const int AtlasCols = 8;
        private const int AtlasRows = 5;
        private const int TileSize = 35; // 33 LUT samples + 1px clamped gutter on each side
        private const int AtlasWidth = AtlasCols * TileSize;  // 280
        private const int AtlasHeight = AtlasRows * TileSize; // 175

        private static PixelShader _sharedPackShader;
        private static readonly object ShaderLock = new object();

        public static readonly DependencyProperty InputProperty =
            RegisterPixelShaderSamplerProperty("Input", typeof(Lut3DEffect), 0);

        public static readonly DependencyProperty LutTextureProperty =
            RegisterPixelShaderSamplerProperty("LutTexture", typeof(Lut3DEffect), 1, SamplingMode.Bilinear);

        public static readonly DependencyProperty StrengthProperty =
            DependencyProperty.Register("Strength", typeof(double), typeof(Lut3DEffect),
                new UIPropertyMetadata(1.0, PixelShaderConstantCallback(0)));

        public static readonly DependencyProperty SplitPosProperty =
            DependencyProperty.Register("SplitPos", typeof(double), typeof(Lut3DEffect),
                new UIPropertyMetadata(0.0, PixelShaderConstantCallback(1)));

        public Brush Input
        {
            get { return (Brush)GetValue(InputProperty); }
            set { SetValue(InputProperty, value); }
        }

        public Brush LutTexture
        {
            get { return (Brush)GetValue(LutTextureProperty); }
            set { SetValue(LutTextureProperty, value); }
        }

        public double Strength
        {
            get { return (double)GetValue(StrengthProperty); }
            set { SetValue(StrengthProperty, value); }
        }

        public double SplitPos
        {
            get { return (double)GetValue(SplitPosProperty); }
            set { SetValue(SplitPosProperty, value); }
        }

        public Lut3DEffect()
        {
            PixelShader = GetOrLoadPackShader();
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(LutTextureProperty);
            UpdateShaderValue(StrengthProperty);
            UpdateShaderValue(SplitPosProperty);
        }

        public Lut3DEffect(byte[] shaderBytecode)
        {
            PixelShader ps = new PixelShader();
            ps.SetStreamSource(new MemoryStream(shaderBytecode));
            ps.Freeze();
            PixelShader = ps;
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(LutTextureProperty);
            UpdateShaderValue(StrengthProperty);
            UpdateShaderValue(SplitPosProperty);
        }

        private static PixelShader GetOrLoadPackShader()
        {
            lock (ShaderLock)
            {
                if (_sharedPackShader != null)
                    return _sharedPackShader;
                PixelShader ps = new PixelShader();
                ps.UriSource = new Uri("pack://application:,,,/Pudding;component/Assets/Lut3D.ps", UriKind.Absolute);
                ps.Freeze();
                _sharedPackShader = ps;
                return _sharedPackShader;
            }
        }

        public static WriteableBitmap BuildAtlasBitmap(Lut3DData lut)
        {
            if (lut == null || lut.RgbTable == null || lut.Size != Lut3DData.GridSize)
                return null;

            const int n = Lut3DData.GridSize;
            float[] tbl = lut.RgbTable;
            byte[] px = new byte[AtlasWidth * AtlasHeight * 4];

            for (int b = 0; b < n; b++)
            {
                int tx = b % AtlasCols;
                int ty = b / AtlasCols;
                for (int ly = 0; ly < TileSize; ly++)
                {
                    int g = ly - 1;
                    if (g < 0) g = 0;
                    else if (g >= n) g = n - 1;

                    int y = ty * TileSize + ly;
                    int rowBase = y * AtlasWidth;
                    for (int lx = 0; lx < TileSize; lx++)
                    {
                        int r = lx - 1;
                        if (r < 0) r = 0;
                        else if (r >= n) r = n - 1;

                        int srcIdx = ((b * n + g) * n + r) * 3;
                        int dstOff = (rowBase + tx * TileSize + lx) * 4;
                        // BGRA32
                        px[dstOff + 0] = ToByte(tbl[srcIdx + 2]);
                        px[dstOff + 1] = ToByte(tbl[srcIdx + 1]);
                        px[dstOff + 2] = ToByte(tbl[srcIdx + 0]);
                        px[dstOff + 3] = 255;
                    }
                }
            }

            WriteableBitmap wb = new WriteableBitmap(AtlasWidth, AtlasHeight, 96, 96, PixelFormats.Bgra32, null);
            wb.WritePixels(new Int32Rect(0, 0, AtlasWidth, AtlasHeight), px, AtlasWidth * 4, 0);
            wb.Freeze();
            return wb;
        }

        public static ImageBrush CreateAtlasBrush(Lut3DData lut)
        {
            WriteableBitmap wb = BuildAtlasBitmap(lut);
            if (wb == null) return null;
            ImageBrush brush = new ImageBrush(wb);
            brush.Stretch = Stretch.Fill;
            brush.TileMode = TileMode.None;
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear);
            brush.Freeze();
            return brush;
        }

        private static byte ToByte(float v)
        {
            if (float.IsNaN(v) || v <= 0.0f) return 0;
            if (v >= 1.0f) return 255;
            return (byte)Math.Round(v * 255.0f);
        }
    }
}
