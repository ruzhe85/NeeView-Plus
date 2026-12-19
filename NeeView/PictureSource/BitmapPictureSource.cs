using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace NeeView
{
    /// <summary>
    /// Picture 用のリソース
    /// </summary>
    public class BitmapPictureSource : IPictureSource<IStreamSource>
    {
        private static readonly BitmapFactory _bitmapFactory = new();


        public BitmapPictureSource(ArchiveEntry archiveEntry, PictureInfo? pictureInfo)
        {
            ArchiveEntry = archiveEntry;
            PictureInfo = pictureInfo;
        }


        public ArchiveEntry ArchiveEntry { get; }

        public PictureInfo? PictureInfo { get; }


        /// <summary>
        /// ImageSource作成
        /// </summary>
        /// <remarks>
        /// 元データは _pageContent からではなく引数で渡す
        /// </remarks>
        /// <param name="streamSource">元データ</param>
        /// <param name="size">作成する画像サイズ。Size.Emptyの場合は元データサイズで作成</param>
        /// <param name="setting">生成オプション</param>
        /// <param name="token">キャンセルトークン</param>
        /// <returns>ImageSource</returns>
        public async Task<ImageSource> CreateImageSourceAsync(IStreamSource streamSource, Size size, BitmapCreateSetting setting, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            //Debug.WriteLine($"{ArchiveEntry}, {size:f0}", "CreateImageSource()");

            using var stream = await streamSource.OpenStreamAsync(token);

            if (setting.IsKeepAspectRatio && !size.IsEmpty)
            {
                size = new Size(size.Width, 0);
            }

            // AI 超分。禁用或失败时返回 null，回退到常规解码。
            // 这里若让异常外泄会导致整页显示失败，因此必须全部吞掉。
            try
            {
                var upscaleIdentity = string.Join("|",
                    ArchiveEntry.Archive.Ident,
                    ArchiveEntry.EntryName,
                    ArchiveEntry.Length,
                    ArchiveEntry.LastWriteTime.Ticks);
                var upscaled = await UpscaleService.Current.TryCreateAsync(upscaleIdentity, ArchiveEntry.EntryName, PictureInfo?.OriginalSize ?? Size.Empty, stream, token);
                if (upscaled != null)
                {
                    UpscaleService.LogInfo($"applied: {ArchiveEntry.EntryName} original={PictureInfo?.OriginalSize.Width:f0}x{PictureInfo?.OriginalSize.Height:f0} -> {upscaled.PixelWidth}x{upscaled.PixelHeight}");

                    // 缩放滤镜を有効にしている場合は、超分後の 2x 画像も同じフィルター（Lanczos 等）で
                    // 表示要求サイズへ縮小する。そのまま返すと WPF 側の Fant 拡縮に回り、脚質が落ちる。
                    var result = _bitmapFactory.CreateBitmapSource(upscaled, size, setting, token);
                    if (!ReferenceEquals(result, upscaled))
                    {
                        UpscaleService.LogInfo($"filtered: {upscaled.PixelWidth}x{upscaled.PixelHeight} -> {result.PixelWidth}x{result.PixelHeight}");
                    }
                    PictureInfo?.SetPixelInfo(result);
                    return result;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Upscale failed: {ex.Message}");
            }

            if (stream.CanSeek)
            {
                stream.Seek(0, SeekOrigin.Begin);
            }

            var bitmapSource = _bitmapFactory.CreateBitmapSource(stream, PictureInfo?.BitmapInfo, size, setting, token);

            // 色情報とBPP設定。
            PictureInfo?.SetPixelInfo(bitmapSource);

            return bitmapSource;
        }

        public async Task<byte[]> CreateImageAsync(IStreamSource streamSource, Size size, BitmapCreateSetting setting, BitmapImageFormat format, int quality, CancellationToken token)
        {
            using var stream = await streamSource.OpenStreamAsync(token);
            return CreateImage(stream, size, setting, format, quality, token);
        }

        public byte[] CreateImage(Stream stream, Size size, BitmapCreateSetting setting, BitmapImageFormat format, int quality, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            using var outStream = new MemoryStream();
            _bitmapFactory.CreateImage(stream, PictureInfo?.BitmapInfo, outStream, size, format, quality, setting, token);
            return outStream.ToArray();
        }

        public async Task<byte[]> CreateThumbnailAsync(IStreamSource streamSource, ThumbnailProfile profile, CancellationToken token)
        {
            using var stream = await streamSource.OpenStreamAsync(token);
            return CreateThumbnail(stream, profile, token);
        }

        public byte[] CreateThumbnail(Stream stream, ThumbnailProfile profile, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            Size size;
            BitmapInfo? bitmapInfo;
            if (PictureInfo != null)
            {
                size = PictureInfo.Size;
                bitmapInfo = PictureInfo.BitmapInfo;
            }
            else
            {
                bitmapInfo = BitmapInfo.Create(stream);
                size = bitmapInfo.IsTranspose ? bitmapInfo.GetPixelSize().Transpose() : bitmapInfo.GetPixelSize();
            }

            size = ThumbnailProfile.GetThumbnailSize(size);
            var setting = profile.CreateBitmapCreateSetting(bitmapInfo?.Metadata?.IsOrientationEnabled == true);
            stream.Seek(0, SeekOrigin.Begin);
            return CreateImage(stream, size, setting, Config.Current.Thumbnail.Format, Config.Current.Thumbnail.Quality, token);
        }


        public Size FixedSize(Size size)
        {
            Debug.Assert(PictureInfo != null);

            var maxWidth = Math.Max(PictureInfo.Size.Width, Config.Current.Performance.MaximumSize.Width);
            var maxHeight = Math.Max(PictureInfo.Size.Height, Config.Current.Performance.MaximumSize.Height);
            var maxSize = new Size(maxWidth, maxHeight);
            return size.Limit(maxSize);
        }
    }
}
