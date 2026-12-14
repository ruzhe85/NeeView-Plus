using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NeeView
{
    /// <summary>
    /// waifu2x (cunet) 进程内推理，直接调用官方 ncnn 的 C API。
    /// 分块与前后处理与 waifu2x-ncnn-vulkan 一致。
    /// </summary>
    public sealed class UpscaleNcnn : IDisposable
    {
        private const string InputBlob = "Input1";
        private const string OutputBlob = "Eltwise4";

        /// <summary>
        /// 近灰度像素判定阈值（通道最大差，/255）。容忍 JPEG 色噪 ±2~3。
        /// 参考 komiho 经验：只钳位近灰度像素，彩色像素原样保留。
        /// </summary>
        private const int GrayChromaThreshold = 8;

        private static readonly Lazy<UpscaleNcnn> _current = new(() => new UpscaleNcnn());

        public static UpscaleNcnn Current => _current.Value;

        private static readonly object _logLock = new();

        private static void Log(string message)
        {
            if (!Config.Current.Upscale.IsLogEnabled) return;
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "upscale", "upscale.log");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                lock (_logLock)
                {
                    File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} [ncnn] {message}{System.Environment.NewLine}");
                }
            }
            catch
            {
                // ignore
            }
        }


        private readonly object _lock = new();
        private IntPtr _net;
        private string _loadedKey = "";
        private bool _disposed;

        static UpscaleNcnn()
        {
            NativeLibrary.SetDllImportResolver(typeof(UpscaleNcnn).Assembly, ResolveNcnn);
        }

        private UpscaleNcnn()
        {
        }


        private static IntPtr ResolveNcnn(string name, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (!string.Equals(name, "ncnn.dll", StringComparison.OrdinalIgnoreCase))
            {
                return IntPtr.Zero;
            }

            foreach (var candidate in GetRuntimeCandidates())
            {
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                {
                    return handle;
                }
            }

            return IntPtr.Zero;
        }

        private static IEnumerable<string> GetRuntimeCandidates()
        {
            var baseDir = AppContext.BaseDirectory;
            yield return Path.Combine(baseDir, "Libraries", "x64", "ncnn.dll");
            yield return Path.Combine(baseDir, "ncnn.dll");
        }


        /// <summary>
        /// 显式加载 ncnn.dll，确保枚举 GPU 前 resolver 已生效。
        /// </summary>
        private static bool EnsureNcnnLoaded()
        {
            foreach (var candidate in GetRuntimeCandidates())
            {
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out _)) return true;
            }
            return false;
        }

        /// <summary>
        /// 枚举可用 Vulkan GPU，返回 "设备索引 -> 显示名"。名称取自 ncnn 的 GpuInfo。
        /// </summary>
        private static readonly Lazy<List<(int Index, string Name)>> _gpuDevices = new(() =>
        {
            var result = new List<(int, string)>();
            EnsureNcnnLoaded();

            try
            {
                var count = NativeMethods.get_gpu_count();
                for (var i = 0; i < count; i++)
                {
                    string? name = null;
                    try
                    {
                        var info = NativeMethods.get_gpu_info(i);
                        if (info != IntPtr.Zero)
                        {
                            var p = NativeMethods.gpu_device_name(info);
                            if (p != IntPtr.Zero) name = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(p);
                        }
                    }
                    catch { /* 名称不可用时退回索引名 */ }

                    if (string.IsNullOrWhiteSpace(name)) name = $"GPU {i}";
                    result.Add((i, name));
                }
            }
            catch
            {
                // get_gpu_count 不可用：按索引探测前 8 个
                for (var i = 0; i < 8; i++)
                {
                    try
                    {
                        var cache = NativeMethods.ncnn_pipelinecache_create(i);
                        if (cache == IntPtr.Zero) continue;
                        NativeMethods.ncnn_pipelinecache_destroy(cache);
                        result.Add((i, $"GPU {i}"));
                    }
                    catch { break; }
                }
            }
            return result;
        });

        /// <summary>
        /// 供设置页下拉使用的 GPU 设备列表（索引 + 显示名）。
        /// </summary>
        public static IReadOnlyList<(int Index, string Name)> GetGpuDevices() => _gpuDevices.Value;

        private static readonly Lazy<bool> _vulkanAvailable = new(() =>
        {
            try
            {
                // 至少有一个可用 Vulkan 设备即可（具体设备索引在推理时按配置设置）。
                if (_gpuDevices.Value.Count > 0) return true;
                var cache = NativeMethods.ncnn_pipelinecache_create(0);
                if (cache == IntPtr.Zero) return false;
                NativeMethods.ncnn_pipelinecache_destroy(cache);
                return true;
            }
            catch
            {
                return false;
            }
        });

        /// <summary>
        /// ncnn 运行时与 Vulkan 设备是否都可用。CPU 推理太慢不作为后备，
        /// 因此不支持 Vulkan 时直接视为不可用，AI 超分不会启用。
        /// </summary>
        public static bool IsRuntimeAvailable
        {
            get
            {
                if (!_vulkanAvailable.Value) return false;
                foreach (var candidate in GetRuntimeCandidates())
                {
                    if (File.Exists(candidate)) return true;
                }
                return false;
            }
        }

        public bool IsAvailable
        {
            get
            {
                var config = Config.Current.Upscale;
                return IsRuntimeAvailable && GetModelPaths(config, out _, out _) != false;
            }
        }


        /// <summary>
        /// 引擎以模型文件为准：先按模型名识别，无法识别时回退到配置里的 Engine。
        /// 这样即使配置字段与模型不一致，也按实际模型推理。
        /// </summary>
        private static string ResolveEngine(UpscaleConfig config)
        {
            // 首选读取该模型 .param 的 Input blob（权威依据），文件名仅作兜底。
            var modelDir = ResolveModelDirectory(config);
            if (!string.IsNullOrWhiteSpace(modelDir) && !string.IsNullOrWhiteSpace(config.NcnnModelName))
            {
                var param = Path.Combine(modelDir, config.NcnnModelName + ".param");
                if (File.Exists(param))
                {
                    var detected = UpscaleModelList.GetEngineFromParamFile(param);
                    if (!string.IsNullOrEmpty(detected)) return detected;
                }
            }
            var byName = UpscaleModelList.GetEngineFromModelName(config.NcnnModelName);
            return string.IsNullOrEmpty(byName) ? config.Engine : byName;
        }

        private static string GetInputBlob(UpscaleConfig config)
        {
            return ResolveEngine(config) switch
            {
                "realcugan" => "in0",
                "realesrgan" => "data",
                _ => "Input1",
            };
        }

        private static string GetOutputBlob(UpscaleConfig config)
        {
            return ResolveEngine(config) switch
            {
                "realcugan" => "out0",
                "realesrgan" => "output",
                _ => "Eltwise4",
            };
        }

        private static bool GetModelPaths(UpscaleConfig config, out string paramPath, out string binPath)
        {
            paramPath = "";
            binPath = "";

            var modelDir = ResolveModelDirectory(config);
            if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir)) return false;

            var engine = ResolveEngine(config);
            var scale = Math.Max(1, config.Scale);

            // 优先使用配置里记录的具体模型文件名（模型即来源）。
            // 旧配置没有具体名或指向 animevideov3 别名时，再按引擎拼文件名。
            var name = config.NcnnModelName;
            var useExplicit = !string.IsNullOrWhiteSpace(name) &&
                              name != "realesr-animevideov3" &&
                              File.Exists(Path.Combine(modelDir, name + ".param"));

            if (useExplicit)
            {
                paramPath = Path.Combine(modelDir, name + ".param");
            }
            else if (engine == "realcugan")
            {
                var noise = config.NoiseLevel;
                var suffix = noise == -1 ? "conservative" : noise == 0 ? "no-denoise" : $"denoise{noise}x";
                paramPath = Path.Combine(modelDir, $"up{scale}x-{suffix}.param");
            }
            else if (engine == "realesrgan")
            {
                name = string.IsNullOrWhiteSpace(name) ? "realesr-animevideov3" : name;
                if (name.Equals("realesr-animevideov3", StringComparison.OrdinalIgnoreCase))
                {
                    name = $"realesr-animevideov3-x{scale}";
                }
                paramPath = Path.Combine(modelDir, name + ".param");
            }
            else
            {
                var noise = Math.Clamp(config.NoiseLevel, 0, 3);
                paramPath = scale >= 2
                    ? Path.Combine(modelDir, $"noise{noise}_scale2.0x_model.param")
                    : Path.Combine(modelDir, $"noise{noise}_model.param");
            }

            binPath = Path.ChangeExtension(paramPath, ".bin");
            return File.Exists(paramPath) && File.Exists(binPath);
        }

        private static string ResolveModelDirectory(UpscaleConfig config)
        {
            var modelDir = config.NcnnModelDirectory;
            if (string.IsNullOrWhiteSpace(modelDir))
            {
                modelDir = config.Engine switch
                {
                    "realcugan" => "models-se",
                    "realesrgan" => "models",
                    _ => "models-cunet",
                };
            }
            return Path.IsPathRooted(modelDir) ? modelDir : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, modelDir));
        }

        private static int GetPrepadding(UpscaleConfig config)
        {
            var engine = ResolveEngine(config);
            if (engine == "realcugan")
            {
                return config.Scale switch
                {
                    2 => 18,
                    3 => 14,
                    4 => 19,
                    _ => 18,
                };
            }

            if (engine == "realesrgan")
            {
                return 10;
            }

            if (config.NcnnModelDirectory.Contains("upconv_7", StringComparison.OrdinalIgnoreCase) ||
                config.NcnnModelName.Contains("upconv_7", StringComparison.OrdinalIgnoreCase))
            {
                return 7;
            }

            return config.Scale >= 2 ? 18 : 28;
        }

        private static int GetOutputOffset(UpscaleConfig config)
        {
            return ResolveEngine(config) == "realesrgan" ? GetPrepadding(config) * Math.Max(1, config.Scale) : 0;
        }

        private static bool UseReflectPadding(UpscaleConfig config)
        {
            return ResolveEngine(config) is "realcugan" or "realesrgan";
        }


        /// <summary>
        /// 对原图字节做超分。失败时返回 null。
        /// </summary>
        public BitmapSource? Upscale(byte[] sourceBytes, int scale, int tile, CancellationToken token)
        {
            lock (_lock)
            {
                if (_disposed) return null;

                try
                {
                    // 推理中に設定が変わっても破綻しないよう、この1回の処理では設定を固定する。
                    var config = Config.Current.Upscale;
                    scale = Math.Max(1, config.Scale);
                    tile = Math.Max(32, config.TileSize);

                    if (!EnsureLoaded(config)) return null;

                    var swTotal = Stopwatch.StartNew();
                    var (srcW, srcH, srcRgb) = Decode(sourceBytes);
                    var decodeMs = swTotal.ElapsedMilliseconds;
                    if (srcW <= 0 || srcH <= 0) return null;

                    // 近灰度像素钳位为中性灰，避免超分后网点边缘出现彩色色块
                    var grayMask = new byte[srcW * srcH];
                    var swGray = Stopwatch.StartNew();
                    var grayPixels = ClampGrayForAi(srcRgb, srcW, srcH, grayMask);
                    var grayMs = swGray.ElapsedMilliseconds;

                    var outW = srcW * scale;
                    var outH = srcH * scale;
                    var dstRgb = new byte[outW * outH * 3];

                    var swInfer = Stopwatch.StartNew();
                    long gpuMs = 0;
                    long copyMs = 0;
                    var prepadding = GetPrepadding(config);
                    var outputOffset = GetOutputOffset(config);
                    var reflect = UseReflectPadding(config);
                    var tileSize = tile;
                    var xtiles = (srcW + tileSize - 1) / tileSize;
                    var ytiles = (srcH + tileSize - 1) / tileSize;
                    var paddedW = tileSize + prepadding * 2;
                    var paddedH = tileSize + prepadding * 2;

                    for (var yi = 0; yi < ytiles; yi++)
                    {
                        token.ThrowIfCancellationRequested();

                        for (var xi = 0; xi < xtiles; xi++)
                        {
                            var tileW = Math.Min(tileSize, srcW - xi * tileSize);
                            var tileH = Math.Min(tileSize, srcH - yi * tileSize);

                            var planes = MakePaddedPlanes(srcRgb, srcW, srcH, xi * tileSize - prepadding, yi * tileSize - prepadding, paddedW, paddedH, reflect);

                            if (!RunTile(config, planes, paddedW, paddedH, dstRgb, outW, outH, xi * tileSize * scale, yi * tileSize * scale, tileW * scale, tileH * scale, outputOffset, grayMask, srcW, scale, ref gpuMs, ref copyMs))
                            {
                                return null;
                            }
                        }
                    }
                    var inferMs = swInfer.ElapsedMilliseconds;
                    var padMs = inferMs - gpuMs - copyMs;

                    var swBitmap = Stopwatch.StartNew();
                    var bitmap = CreateBitmap(dstRgb, outW, outH);
                    var bitmapMs = swBitmap.ElapsedMilliseconds;
                    Log($"timing: {srcW}x{srcH}->{outW}x{outH} tiles={xtiles}x{ytiles}({xtiles * ytiles}) decode={decodeMs}ms gray={grayMs}ms({grayPixels}px) gpu={gpuMs}ms copy={copyMs}ms pad={padMs}ms bitmap={bitmapMs}ms total={swTotal.ElapsedMilliseconds}ms");
                    return bitmap;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Log($"upscale failed: {ex.Message}");
                    return null;
                }
            }
        }


        private bool EnsureLoaded(UpscaleConfig config)
        {
            if (!GetModelPaths(config, out var paramPath, out var binPath))
            {
                Log("model not found");
                return false;
            }

            var gpuIndex = config.GpuDeviceIndex;
            var key = string.Join("|", config.Engine, paramPath, binPath, "gpu", gpuIndex);
            if (_net != IntPtr.Zero && _loadedKey == key) return true;

            DestroyNet();

            var stopwatch = Stopwatch.StartNew();
            var net = NativeMethods.ncnn_net_create();
            if (net == IntPtr.Zero)
            {
                Log("net create failed");
                return false;
            }

            var opt = NativeMethods.ncnn_net_get_option(net);
            // 推理强制走 Vulkan；不支持 Vulkan 时 IsRuntimeAvailable 已为 false，不会走到这里。
            NativeMethods.ncnn_option_set_use_vulkan_compute(opt, 1);
            NativeMethods.ncnn_net_set_vulkan_device(net, gpuIndex);
            NativeMethods.ncnn_option_set_num_threads(opt, Math.Max(1, System.Environment.ProcessorCount));
            var vulkanOn = NativeMethods.ncnn_option_get_use_vulkan_compute(opt) != 0;

            if (NativeMethods.ncnn_net_load_param(net, paramPath) != 0)
            {
                Log("load param failed: " + paramPath);
                NativeMethods.ncnn_net_destroy(net);
                return false;
            }
            if (NativeMethods.ncnn_net_load_model(net, binPath) != 0)
            {
                Log("load model failed: " + binPath);
                NativeMethods.ncnn_net_destroy(net);
                return false;
            }

            _net = net;
            _loadedKey = key;
            Log($"model loaded in {stopwatch.ElapsedMilliseconds} ms (vulkan={vulkanOn}, device={gpuIndex}, threads={Math.Max(1, System.Environment.ProcessorCount)}): {Path.GetFileName(paramPath)}");
            return true;
        }


        private unsafe bool RunTile(UpscaleConfig config, float[] planes, int paddedW, int paddedH, byte[] dst, int dstW, int dstH, int dstX, int dstY, int copyW, int copyH, int outputOffset, byte[] grayMask, int srcW, int scale, ref long gpuMs, ref long copyMs)
        {
            var pin = GCHandle.Alloc(planes, GCHandleType.Pinned);
            try
            {
                var inMat = NativeMethods.ncnn_mat_create_external_3d(paddedW, paddedH, 3, pin.AddrOfPinnedObject(), IntPtr.Zero);
                if (inMat == IntPtr.Zero) return false;

                var ex = NativeMethods.ncnn_extractor_create(_net);
                try
                {
                    var swGpu = Stopwatch.StartNew();
                    var okInput = NativeMethods.ncnn_extractor_input(ex, GetInputBlob(config), inMat) == 0;
                    IntPtr outMatTmp = IntPtr.Zero;
                    var okExtract = okInput && NativeMethods.ncnn_extractor_extract(ex, GetOutputBlob(config), out outMatTmp) == 0;
                    gpuMs += swGpu.ElapsedMilliseconds;
                    if (!okInput) return false;
                    if (!okExtract) return false;
                    var outMat = outMatTmp;

                    try
                    {
                        var ow = NativeMethods.ncnn_mat_get_w(outMat);
                        var oh = NativeMethods.ncnn_mat_get_h(outMat);
                        var pack = NativeMethods.ncnn_mat_get_elempack(outMat);
                        var data = NativeMethods.ncnn_mat_get_data(outMat);
                        if (data == IntPtr.Zero || ow <= 0 || oh <= 0) return false;

                        copyW = Math.Min(copyW, Math.Max(0, ow - outputOffset));
                        copyH = Math.Min(copyH, Math.Max(0, oh - outputOffset));

                        var plane = ow * oh * pack;
                        var srcBase = data;
                        var outputOff = outputOffset;
                        var cw = copyW;
                        var ch = copyH;

                        var swCopy = Stopwatch.StartNew();
                        fixed (byte* dstPtr = dst, maskPtr = grayMask)
                        {
                            var dstBase = (IntPtr)dstPtr;
                            var maskBase = (IntPtr)maskPtr;
                            var mw = srcW;
                            var sc = scale;
                            var hasGray = grayMask.Length > 0;
                            // 行并行：每行写独立内存，安全且能摊到多核。小分块用单线程省去调度开销。
                            if (ch >= 8 && cw >= 64)
                            {
                                Parallel.For(0, ch, y =>
                                    CopyOutputRow(srcBase, dstBase, maskBase, mw, sc, hasGray, plane, ow, outputOff, dstW, dstX, dstY, y, cw));
                            }
                            else
                            {
                                for (var y = 0; y < ch; y++)
                                {
                                    CopyOutputRow(srcBase, dstBase, maskBase, mw, sc, hasGray, plane, ow, outputOff, dstW, dstX, dstY, y, cw);
                                }
                            }
                        }
                        copyMs += swCopy.ElapsedMilliseconds;

                        return true;
                    }
                    finally
                    {
                        NativeMethods.ncnn_mat_destroy(outMat);
                    }
                }
                finally
                {
                    if (ex != IntPtr.Zero)
                    {
                        NativeMethods.ncnn_extractor_destroy(ex);
                    }
                    NativeMethods.ncnn_mat_destroy(inMat);
                }
            }
            finally
            {
                pin.Free();
            }
        }


        private static byte ToByte(float v)
        {
            var b = v + 0.5f;
            if (b <= 0f) return 0;
            if (b >= 255f) return 255;
            return (byte)b;
        }

        /// <summary>
        /// 拷贝输出的一行：平面浮点转交错字节。用指针和内联钳位避免逐像素边界检查与方法调用。
        /// srcBase/dstBase 用 IntPtr 传递以便在并行 lambda 中重建指针。
        /// </summary>
        private static unsafe void CopyOutputRow(IntPtr srcBase, IntPtr dstBase, IntPtr maskBase, int maskW, int scale, bool hasGray, int plane, int ow, int outputOffset, int dstW, int dstX, int dstY, int y, int copyW)
        {
            var src = (float*)srcBase;
            var dst = (byte*)dstBase;
            var mask = (byte*)maskBase;
            var srcRow = (y + outputOffset) * ow + outputOffset;
            var dstRow = ((dstY + y) * dstW + dstX) * 3;
            var r = src + srcRow;
            var g = src + plane + srcRow;
            var b = src + plane * 2 + srcRow;
            var d = dst + dstRow;

            // 掩膜按源图坐标，输出按 scale 放大；先算出该输出行对应的源行基址
            var maskRow = hasGray ? mask + ((dstY + y) / scale) * maskW : null;

            for (var x = 0; x < copyW; x++)
            {
                var fv = r[x] * 255f + 0.5f;
                var rr = fv <= 0f ? (byte)0 : fv >= 255f ? (byte)255 : (byte)fv;
                fv = g[x] * 255f + 0.5f;
                var gg = fv <= 0f ? (byte)0 : fv >= 255f ? (byte)255 : (byte)fv;
                fv = b[x] * 255f + 0.5f;
                var bb = fv <= 0f ? (byte)0 : fv >= 255f ? (byte)255 : (byte)fv;

                // 近灰度像素就地中和：省掉推理后单独再扫一遍整张输出图
                if (maskRow != null && maskRow[(dstX + x) / scale] != 0)
                {
                    var luma = (rr * 299 + gg * 587 + bb * 114) / 1000;
                    rr = gg = bb = (byte)luma;
                }

                d[x * 3] = rr;
                d[x * 3 + 1] = gg;
                d[x * 3 + 2] = bb;
            }
        }

        private static float[] MakePaddedPlanes(byte[] src, int srcW, int srcH, int x0, int y0, int paddedW, int paddedH, bool reflect)
        {
            var plane = paddedW * paddedH;
            var buffer = new float[plane * 3];

            for (var y = 0; y < paddedH; y++)
            {
                var sy = y0 + y;
                sy = reflect ? Reflect(sy, srcH) : Clamp(sy, srcH - 1);

                for (var x = 0; x < paddedW; x++)
                {
                    var sx = x0 + x;
                    sx = reflect ? Reflect(sx, srcW) : Clamp(sx, srcW - 1);

                    var si = (sy * srcW + sx) * 3;
                    var di = y * paddedW + x;
                    buffer[di] = src[si] / 255f;
                    buffer[plane + di] = src[si + 1] / 255f;
                    buffer[plane * 2 + di] = src[si + 2] / 255f;
                }
            }

            return buffer;
        }


        private static int Clamp(int value, int max)
        {
            if (value < 0) return 0;
            if (value > max) return max;
            return value;
        }

        private static int Reflect(int value, int size)
        {
            value = Math.Abs(value);
            return (size - 1) - Math.Abs(value - (size - 1));
        }


        /// <summary>
        /// 把近灰度像素钳位为中性灰 R=G=B=亮度（Rec.601），并记录掩膜（1=已钳位）。
        /// 色块来自模型对三通道独立卷积时在灰度输入上产生通道发散；输入钳位后
        /// 三通道一致，输出再按掩膜中和，即可从根上消除网点边缘的彩色色块。
        /// 彩色像素（发散度大于阈值）原样保留，不影响彩色页。
        /// </summary>
        private static unsafe int ClampGrayForAi(byte[] rgb, int width, int height, byte[] mask)
        {
            var grayCount = 0;
            fixed (byte* src = rgb, m = mask)
            {
                for (var y = 0; y < height; y++)
                {
                    var row = src + (long)y * width * 3;
                    var maskRow = m + (long)y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var i = x * 3;
                        var r = row[i];
                        var g = row[i + 1];
                        var b = row[i + 2];
                        var divergence = Math.Max(Math.Abs(r - g), Math.Max(Math.Abs(g - b), Math.Abs(r - b)));
                        if (divergence <= GrayChromaThreshold)
                        {
                            var luma = (r * 299 + g * 587 + b * 114) / 1000;
                            row[i] = row[i + 1] = row[i + 2] = (byte)luma;
                            maskRow[x] = 1;
                            grayCount++;
                        }
                    }
                }
            }
            return grayCount;
        }

        /// <summary>
        /// 推理后按掩膜把近灰度像素的输出中和为中性灰。mask 下标按 scale 回缩。
        /// </summary>
        private static (int Width, int Height, byte[] Rgb) Decode(byte[] sourceBytes)
        {
            using var stream = new MemoryStream(sourceBytes, false);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];

            var converted = new FormatConvertedBitmap(frame, PixelFormats.Rgb24, null, 0);
            var width = converted.PixelWidth;
            var height = converted.PixelHeight;
            var stride = width * 3;
            var buffer = new byte[stride * height];
            converted.CopyPixels(buffer, stride, 0);
            return (width, height, buffer);
        }

        private static BitmapSource CreateBitmap(byte[] rgb, int width, int height)
        {
            var stride = width * 3;
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Rgb24, null, rgb, stride);
            bitmap.Freeze();
            return bitmap;
        }


        private void DestroyNet()
        {
            if (_net != IntPtr.Zero)
            {
                NativeMethods.ncnn_net_destroy(_net);
                _net = IntPtr.Zero;
            }
            _loadedKey = "";
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                DestroyNet();
            }
        }


        private static class NativeMethods
        {
            private const string Dll = "ncnn.dll";

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr ncnn_version();

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr ncnn_pipelinecache_create(int deviceIndex);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void ncnn_pipelinecache_destroy(IntPtr pipelinecache);

            // ncnn 的 GPU 枚举是 C++ 导出（mangled name），用 EntryPoint 直接绑定。
            [DllImport(Dll, EntryPoint = "?get_gpu_count@ncnn@@YAHXZ", CallingConvention = CallingConvention.Cdecl)]
            public static extern int get_gpu_count();

            [DllImport(Dll, EntryPoint = "?get_gpu_info@ncnn@@YAAEBVGpuInfo@1@H@Z", CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr get_gpu_info(int deviceIndex);

            [DllImport(Dll, EntryPoint = "?device_name@GpuInfo@ncnn@@QEBAPEBDXZ", CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr gpu_device_name(IntPtr gpuInfo);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr ncnn_net_create();

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void ncnn_net_destroy(IntPtr net);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr ncnn_net_get_option(IntPtr net);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void ncnn_net_set_vulkan_device(IntPtr net, int deviceIndex);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int ncnn_net_load_param(IntPtr net, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int ncnn_net_load_model(IntPtr net, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void ncnn_option_set_use_vulkan_compute(IntPtr opt, int enable);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int ncnn_option_get_use_vulkan_compute(IntPtr opt);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void ncnn_option_set_num_threads(IntPtr opt, int numThreads);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr ncnn_mat_create_external_3d(int w, int h, int c, IntPtr data, IntPtr allocator);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void ncnn_mat_destroy(IntPtr mat);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int ncnn_mat_get_w(IntPtr mat);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int ncnn_mat_get_h(IntPtr mat);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int ncnn_mat_get_elempack(IntPtr mat);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr ncnn_mat_get_data(IntPtr mat);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern IntPtr ncnn_extractor_create(IntPtr net);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern void ncnn_extractor_destroy(IntPtr ex);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int ncnn_extractor_input(IntPtr ex, string name, IntPtr mat);

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            public static extern int ncnn_extractor_extract(IntPtr ex, string name, out IntPtr mat);
        }
    }
}
