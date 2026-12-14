using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace NeeView
{
    /// <summary>
    /// AI 超分服务。
    /// 仅使用内置 ncnn 进程内推理，带内存 LRU 与磁盘缓存。
    /// 设置每次读取 Config.Current.Upscale。
    /// </summary>
    public sealed class UpscaleService
    {
        private static readonly Lazy<UpscaleService> _current = new(() => new UpscaleService());

        public static UpscaleService Current => _current.Value;

        private static UpscaleConfig Cfg => Config.Current.Upscale;

        private static readonly object _logLock = new();

        private static void Log(string message)
        {
            if (!Cfg.IsLogEnabled) return;
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "upscale", "upscale.log");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                lock (_logLock)
                {
                    File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}{System.Environment.NewLine}");
                }
            }
            catch
            {
                // ignore
            }
        }

        public static void LogInfo(string message) => Log(message);


        private sealed class CacheItem
        {
            public CacheItem(string key, BitmapSource bitmap)
            {
                Key = key;
                Bitmap = bitmap;
                // 按位图实际像素格式计量：推理结果是 Rgb24(3 字节/像素)，
                // 磁盘缓存读回的也可能是 Bgr24/Bgra32，固定按 4 字节会虚高 33%，
                // 导致内存没用尽就提前淘汰。
                var bytesPerPixel = Math.Max(1, bitmap.Format.BitsPerPixel / 8);
                Bytes = Math.Max(1L, (long)bitmap.PixelWidth * bitmap.PixelHeight * bytesPerPixel);
            }

            public string Key { get; }
            public BitmapSource Bitmap { get; }
            public long Bytes { get; }
        }

        private readonly string _cacheDir;
        private readonly object _cacheLock = new();
        private readonly Dictionary<string, LinkedListNode<CacheItem>> _cacheMap = new();
        private readonly LinkedList<CacheItem> _cacheList = new();
        private long _cacheBytes;
        private readonly object _diskCacheLock = new();
        private long _diskCacheBytes;


        private UpscaleService()
        {
            _cacheDir = Cfg.CacheDirectory;

            try
            {
                if (Directory.Exists(Cfg.TempDirectory))
                {
                    Directory.Delete(Cfg.TempDirectory, true);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Upscale: temp cleanup failed: {ex.Message}");
            }

            CleanupDiskCache();

            Log($"init: enabled={Cfg.IsEnabled} engine={Cfg.Engine} scale={Cfg.Scale} available={IsAvailable}");
            UpscaleModelList.Refresh();
        }


        public bool IsAvailable => Cfg.IsEngineReady;


        /// <summary>
        /// 取得超分后的位图。禁用或失败时返回 null，调用方回退到常规解码。
        /// </summary>
        /// <param name="originalSize">文件原始像素尺寸，判定基于此值。</param>
        public async Task<BitmapSource?> TryCreateAsync(string identity, string entryName, Size originalSize, Stream stream, CancellationToken token)
        {
            var config = Cfg;
            if (!stream.CanSeek) return null;
            if (!IsSupportedExtension(entryName)) return null;
            if (!config.ShouldUpscale(originalSize)) return null;
            if (!UpscaleNcnn.IsRuntimeAvailable) return null;

            var key = string.Join("|", identity, config.Engine, config.Scale, config.NoiseLevel)
                      + $"|{config.NcnnModelDirectory}|{config.NcnnModelName}";

            var cached = GetCached(key);
            if (cached != null)
            {
                return cached;
            }

            var diskCached = TryGetDiskCache(key);
            if (diskCached != null)
            {
                Log($"disk cache hit: {entryName}");
                return diskCached;
            }

            try
            {
                var bytes = ReadAllBytes(stream);
                var result = await Task.Run(() => UpscaleNcnn.Current.Upscale(bytes, config.Scale, config.TileSize, token), token).ConfigureAwait(false);
                if (result == null)
                {
                    Log($"upscale failed: {entryName}");
                    return null;
                }

                AddCached(key, result);
                // 磁盘缓存后台异步写：JPEG 编码+落盘约 125ms，不阻塞图片显示；失败不影响显示。
                _ = Task.Run(() => SaveDiskCache(key, result));
                Log($"upscaled: {entryName} -> {result.PixelWidth}x{result.PixelHeight}");
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log($"upscale error: {ex.Message}");
                return null;
            }
        }


        private static bool IsSupportedExtension(string name)
        {
            var extension = Path.GetExtension(name).ToLowerInvariant();
            return extension is ".jpg" or ".jpeg" or ".png" or ".webp";
        }

        private static byte[] ReadAllBytes(Stream stream)
        {
            if (stream.CanSeek)
            {
                stream.Seek(0, SeekOrigin.Begin);
            }

            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }


        private static BitmapSource? LoadBitmap(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;

                BitmapSource source;
                using (var stream = File.OpenRead(path))
                {
                    var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    if (decoder.Frames.Count == 0) return null;
                    source = decoder.Frames[0];
                }

                // 解码器产出的 BitmapFrame 可能仍绑定在创建它的线程 Dispatcher 上，
                // 因此复制像素重新构造一个完全独立的冻结位图。
                var stride = (source.Format.BitsPerPixel * source.PixelWidth + 7) / 8;
                var buffer = new byte[stride * source.PixelHeight];
                source.CopyPixels(buffer, stride, 0);

                var detached = BitmapSource.Create(
                    source.PixelWidth,
                    source.PixelHeight,
                    source.DpiX > 0 ? source.DpiX : 96.0,
                    source.DpiY > 0 ? source.DpiY : 96.0,
                    source.Format,
                    source.Palette,
                    buffer,
                    stride);
                detached.Freeze();
                return detached;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Upscale: load failed: {ex.Message}");
                return null;
            }
        }


        private string GetDiskCachePath(string key)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            var extension = Cfg.CacheImageFormat == "png" ? ".png" : ".jpg";
            return Path.Combine(_cacheDir, hash + extension);
        }

        private BitmapSource? TryGetDiskCache(string key)
        {
            if (!Cfg.IsDiskCacheEnabled) return null;

            try
            {
                var path = GetDiskCachePath(key);
                if (!File.Exists(path)) return null;

                var bitmap = LoadBitmap(path);
                if (bitmap != null)
                {
                    AddCached(key, bitmap);
                }
                return bitmap;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Upscale: disk cache read failed: {ex.Message}");
                return null;
            }
        }

        private void SaveDiskCache(string key, BitmapSource bitmap)
        {
            var config = Cfg;
            if (!config.IsDiskCacheEnabled) return;

            try
            {
                Directory.CreateDirectory(_cacheDir);
                BitmapEncoder encoder = config.CacheImageFormat == "png"
                    ? new PngBitmapEncoder()
                    : new JpegBitmapEncoder { QualityLevel = Math.Clamp(config.CacheJpegQuality, 1, 100) };

                var path = GetDiskCachePath(key);
                using (var stream = File.Create(path))
                {
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    encoder.Save(stream);
                }

                lock (_diskCacheLock)
                {
                    _diskCacheBytes += new FileInfo(path).Length;

                    var limit = GetDiskCacheLimitBytes();
                    if (limit > 0 && _diskCacheBytes > limit)
                    {
                        TrimDiskCache(limit);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Upscale: disk cache write failed: {ex.Message}");
            }
        }


        private long GetDiskCacheLimitBytes()
        {
            var megabytes = Math.Max(0, Cfg.DiskCacheSizeMB);
            return megabytes == 0 ? 0 : megabytes * 1024L * 1024L;
        }

        /// <summary>
        /// 超过上限的部分按最旧优先删除。使用 File.Delete，不进入回收站。
        /// </summary>
        private void TrimDiskCache(long limit)
        {
            try
            {
                var directory = new DirectoryInfo(_cacheDir);
                if (!directory.Exists)
                {
                    _diskCacheBytes = 0;
                    return;
                }

                var total = _diskCacheBytes;
                var before = total;
                var deleted = 0;
                foreach (var file in directory.GetFiles().OrderBy(f => f.LastWriteTimeUtc))
                {
                    if (total <= limit) break;

                    // 删除后再访问 Length 会抛异常，因此先取值
                    var length = file.Length;
                    try
                    {
                        file.Delete();
                        total -= length;
                        deleted++;
                    }
                    catch
                    {
                        // ignore
                    }
                }

                _diskCacheBytes = Math.Max(0, total);
                Log($"trim disk cache: {before / 1024}KB -> {_diskCacheBytes / 1024}KB (limit {limit / 1024}KB), deleted {deleted}, files {directory.GetFiles().Length}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Upscale: disk cache trim failed: {ex.Message}");
            }
        }


        private void CleanupDiskCache()
        {
            _diskCacheBytes = 0;
            if (!Cfg.IsDiskCacheEnabled) return;

            try
            {
                var directory = new DirectoryInfo(_cacheDir);
                if (!directory.Exists) return;

                var limit = GetDiskCacheLimitBytes();
                long total = 0;
                foreach (var file in directory.GetFiles().OrderByDescending(f => f.LastWriteTimeUtc))
                {
                    var length = file.Length;
                    total += length;
                    if (limit > 0 && total > limit)
                    {
                        try
                        {
                            file.Delete();
                            total -= length;
                        }
                        catch
                        {
                            // ignore
                        }
                    }
                }

                _diskCacheBytes = total;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Upscale: disk cache cleanup failed: {ex.Message}");
            }
        }


        private BitmapSource? GetCached(string key)
        {
            lock (_cacheLock)
            {
                if (_cacheMap.TryGetValue(key, out var node))
                {
                    _cacheList.Remove(node);
                    _cacheList.AddFirst(node);
                    return node.Value.Bitmap;
                }
            }
            return null;
        }

        private void AddCached(string key, BitmapSource bitmap)
        {
            // 与 NeeView 全局页面缓存共用同一个内存上限，避免两个独立数字互相矛盾。
            var limit = Math.Max(64, Config.Current.Performance.CacheMemorySize) * 1024L * 1024L;

            lock (_cacheLock)
            {
                if (_cacheMap.TryGetValue(key, out var existing))
                {
                    _cacheList.Remove(existing);
                    _cacheMap.Remove(key);
                    _cacheBytes -= existing.Value.Bytes;
                }

                var item = new CacheItem(key, bitmap);
                var node = _cacheList.AddFirst(item);
                _cacheMap[key] = node;
                _cacheBytes += item.Bytes;

                while (_cacheBytes > limit && _cacheList.Count > 1)
                {
                    var last = _cacheList.Last;
                    if (last == null) break;
                    _cacheList.RemoveLast();
                    _cacheMap.Remove(last.Value.Key);
                    _cacheBytes -= last.Value.Bytes;
                }
            }
        }


        public void ClearCache()
        {
            lock (_cacheLock)
            {
                _cacheMap.Clear();
                _cacheList.Clear();
                _cacheBytes = 0;
            }
        }


        private static volatile bool _layoutDirty;

        /// <summary>
        /// 记录「影响页面尺寸的设置发生了变化」。
        /// 实际生效放在关闭设置窗口时统一处理（ApplyPendingLayoutChange）。
        /// </summary>
        public static void MarkLayoutDirty()
        {
            if (!_current.IsValueCreated) return;
            _layoutDirty = true;
        }


        /// <summary>
        /// 应用挂起的设置变更。重新加载当前书籍以更新页面尺寸。
        /// </summary>
        public static void ApplyPendingLayoutChange()
        {
            if (!_layoutDirty) return;
            _layoutDirty = false;

            if (!_current.IsValueCreated) return;

            try
            {
                _current.Value.ClearCache();

                var hub = BookHub.Current;
                var book = hub?.GetCurrentBook();
                if (hub == null || book == null) return;

                Log("apply config change: reload book");
                hub.RequestReLoad(hub);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Upscale: layout change failed: {ex.Message}");
            }
        }
    }
}
