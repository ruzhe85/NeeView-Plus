using PhotoSauce.MagicScaler;
using System;
using System.Windows.Media.Imaging;
using WpfPixelFormats = System.Windows.Media.PixelFormats;

namespace NeeView
{
    /// <summary>
    /// 把 WPF BitmapSource 适配成 MagicScaler 的 IPixelSource。
    /// 用于让超分后的位图也能走缩放滤镜（Lanczos 等）。
    /// </summary>
    internal sealed class BitmapSourcePixelSource : IPixelSource, IDisposable
    {
        private readonly byte[] _pixels;
        private readonly int _stride;

        public BitmapSourcePixelSource(BitmapSource bitmap)
        {
            Width = bitmap.PixelWidth;
            Height = bitmap.PixelHeight;
            _stride = Width * 3;
            _pixels = new byte[_stride * Height];

            BitmapSource source = bitmap;
            if (bitmap.Format != WpfPixelFormats.Bgr24)
            {
                source = new FormatConvertedBitmap(bitmap, WpfPixelFormats.Bgr24, null, 0);
            }
            source.CopyPixels(_pixels, _stride, 0);
        }

        public Guid Format => PhotoSauce.MagicScaler.PixelFormats.Bgr24bpp;

        public int Width { get; }

        public int Height { get; }

        public void CopyPixels(System.Drawing.Rectangle sourceArea, int cbStride, Span<byte> buffer)
        {
            var x = Math.Max(0, sourceArea.X);
            var y = Math.Max(0, sourceArea.Y);
            var right = Math.Min(Width, sourceArea.X + sourceArea.Width);
            var bottom = Math.Min(Height, sourceArea.Y + sourceArea.Height);
            var w = Math.Max(0, right - x);
            var h = Math.Max(0, bottom - y);

            for (var row = 0; row < h; row++)
            {
                var srcOffset = (y + row) * _stride + x * 3;
                var dstOffset = row * cbStride;
                _pixels.AsSpan(srcOffset, w * 3).CopyTo(buffer.Slice(dstOffset, w * 3));
            }
        }

        public void Dispose()
        {
        }
    }
}
