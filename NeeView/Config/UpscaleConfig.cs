using CommunityToolkit.Mvvm.ComponentModel;
using Generator.Equals;
using NeeView.Windows.Property;
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace NeeView
{
    /// <summary>
    /// AI 超分设置。
    /// 首次启动时若应用目录存在 upscale.json，则以其作为初始值（仅作预设，之后由本配置持久化）。
    /// 推理统一使用内置 ncnn，不调用外部 exe。
    /// </summary>
    [Equatable(Explicit = true, IgnoreInheritedMembers = true)]
    public partial class UpscaleConfig : ObservableObject
    {
        [DefaultEquality] private bool _isEnabled;
        [DefaultEquality] private string _ncnnModelDirectory = "";
        [DefaultEquality] private string _ncnnModelName = "realesr-animevideov3";
        [DefaultEquality] private int _tileSize = 200;
        [DefaultEquality] private int _gpuDeviceIndex;
        [DefaultEquality] private string _engine = "waifu2x";
        [DefaultEquality] private int _scale = 2;
        [DefaultEquality] private int _noiseLevel;
        [DefaultEquality] private int _upscaleBelowWidth = 1600;
        [DefaultEquality] private int _maxSourcePixels = 4000000;
        [DefaultEquality] private bool _isDiskCacheEnabled = true;
        [DefaultEquality] private int _diskCacheSizeMB = 4096;
        [DefaultEquality] private string _cacheImageFormat = "jpeg";
        [DefaultEquality] private int _cacheJpegQuality = 90;
        [DefaultEquality] private bool _isLogEnabled;


        public UpscaleConfig()
        {
            LoadPreset();
        }


        /// <summary>
        /// 启用 AI 超分
        /// </summary>
        [PropertyMember]
        public bool IsEnabled
        {
            get { return _isEnabled; }
            set { if (SetProperty(ref _isEnabled, value)) NotifyLayoutChanged(); }
        }

        /// <summary>
        /// Vulkan GPU 设备索引。0 表示默认第一张卡。
        /// </summary>
        [PropertyIntegers(MapGenerator = typeof(GpuDeviceMapGenerator))]
        public int GpuDeviceIndex
        {
            get { return _gpuDeviceIndex; }
            set { if (SetProperty(ref _gpuDeviceIndex, Math.Max(0, value))) NotifyLayoutChanged(); }
        }

        /// <summary>
        /// ncnn 模型目录（models-cunet 等）。为空时使用应用目录下的 models-cunet
        /// </summary>
        [PropertyStrings]
        public string NcnnModelDirectory
        {
            get { return _ncnnModelDirectory; }
            set { if (SetProperty(ref _ncnnModelDirectory, value ?? "")) NotifyLayoutChanged(); }
        }

        /// <summary>
        /// ncnn 模型名称（Real-ESRGAN 用，不含扩展名）
        /// </summary>
        [PropertyStrings]
        public string NcnnModelName
        {
            get { return _ncnnModelName; }
            set
            {
                if (!SetProperty(ref _ncnnModelName, string.IsNullOrWhiteSpace(value) ? "realesr-animevideov3" : value.Trim())) return;
                var scale = UpscaleModelList.GetScaleFromName(_ncnnModelName);
                if (scale > 0 && scale != _scale)
                {
                    SetProperty(ref _scale, scale);
                }
                NotifyLayoutChanged();
            }
        }

        /// <summary>
        /// 简化设置用：一个选项决定引擎、模型目录、模型名和倍率。
        /// </summary>
        [PropertyStrings]
        [JsonIgnore]
        public string ModelId
        {
            get { return UpscaleModelList.GetCurrentModelId(); }
            set
            {
                if (!UpscaleModelList.TryParseModelId(value, out var engine, out var modelDir, out var modelName)) return;

                var changed = false;
                if (_engine != engine)
                {
                    SetProperty(ref _engine, engine);
                    OnPropertyChanged(nameof(Engine));
                    changed = true;
                }
                if (_ncnnModelDirectory != modelDir)
                {
                    SetProperty(ref _ncnnModelDirectory, modelDir);
                    OnPropertyChanged(nameof(NcnnModelDirectory));
                    changed = true;
                }
                if (_ncnnModelName != modelName)
                {
                    SetProperty(ref _ncnnModelName, modelName);
                    OnPropertyChanged(nameof(NcnnModelName));
                    changed = true;
                }

                // 倍率与降噪由所选模型文件本身决定，不作为独立可调参数
                var scale = UpscaleModelList.GetScaleFromModelName(engine, modelName);
                if (scale <= 0) scale = 2;
                if (_scale != scale)
                {
                    SetProperty(ref _scale, scale);
                    OnPropertyChanged(nameof(Scale));
                    changed = true;
                }

                var noise = UpscaleModelList.GetNoiseFromModelName(engine, modelName);
                if (_noiseLevel != noise)
                {
                    SetProperty(ref _noiseLevel, noise);
                    OnPropertyChanged(nameof(NoiseLevel));
                    changed = true;
                }

                OnPropertyChanged(nameof(ModelId));
                if (changed) NotifyLayoutChanged();
            }
        }

        /// <summary>
        /// 推理分块大小
        /// </summary>
        [PropertyMember]
        public int TileSize
        {
            get { return _tileSize; }
            set { SetProperty(ref _tileSize, Math.Clamp(value, 32, 2048)); }
        }

        /// <summary>
        /// 引擎 (waifu2x / realcugan / realesrgan)
        /// </summary>
        [PropertyStrings]
        public string Engine
        {
            get { return _engine; }
            set
            {
                var newValue = string.IsNullOrWhiteSpace(value) ? "waifu2x" : value.Trim().ToLowerInvariant();
                if (!SetProperty(ref _engine, newValue)) return;

                var defaultDir = UpscaleModelList.GetDefaultModelDirectory(newValue);
                if (!string.IsNullOrWhiteSpace(defaultDir))
                {
                    SetProperty(ref _ncnnModelDirectory, defaultDir);
                }

                if (newValue == "realesrgan")
                {
                    var scale = UpscaleModelList.GetScaleFromName(_ncnnModelName);
                    if (scale > 0) SetProperty(ref _scale, scale);
                }

                NotifyLayoutChanged();
            }
        }

        /// <summary>
        /// 放大倍率
        /// </summary>
        [PropertyMember]
        public int Scale
        {
            get { return _scale; }
            set { if (SetProperty(ref _scale, Math.Clamp(value, 1, 4))) NotifyLayoutChanged(); }
        }

        /// <summary>
        /// 降噪等级
        /// </summary>
        [PropertyMember]
        public int NoiseLevel
        {
            get { return _noiseLevel; }
            set { SetProperty(ref _noiseLevel, Math.Clamp(value, -1, 3)); }
        }

        /// <summary>
        /// 宽度不超过此值的图片才参与超分
        /// </summary>
        [PropertyMember]
        public int UpscaleBelowWidth
        {
            get { return _upscaleBelowWidth; }
            set { if (SetProperty(ref _upscaleBelowWidth, Math.Max(0, value))) NotifyLayoutChanged(); }
        }

        /// <summary>
        /// 超过此像素数的图片不处理
        /// </summary>
        [PropertyMember]
        public int MaxSourcePixels
        {
            get { return _maxSourcePixels; }
            set { SetProperty(ref _maxSourcePixels, Math.Max(0, value)); }
        }

        /// <summary>
        /// 启用磁盘缓存
        /// </summary>
        [PropertyMember]
        public bool IsDiskCacheEnabled
        {
            get { return _isDiskCacheEnabled; }
            set { SetProperty(ref _isDiskCacheEnabled, value); }
        }

        /// <summary>
        /// 磁盘缓存上限 (MB)，0 表示不限制
        /// </summary>
        [PropertyMember]
        public int DiskCacheSizeMB
        {
            get { return _diskCacheSizeMB; }
            set { SetProperty(ref _diskCacheSizeMB, Math.Max(0, value)); }
        }

        /// <summary>
        /// 磁盘缓存的图片格式 (jpeg / png)
        /// </summary>
        [PropertyStrings]
        public string CacheImageFormat
        {
            get { return _cacheImageFormat; }
            set { SetProperty(ref _cacheImageFormat, string.IsNullOrWhiteSpace(value) ? "jpeg" : value.Trim().ToLowerInvariant()); }
        }

        /// <summary>
        /// JPEG 质量 (1-100)
        /// </summary>
        [PropertyMember]
        public int CacheJpegQuality
        {
            get { return _cacheJpegQuality; }
            set { SetProperty(ref _cacheJpegQuality, Math.Clamp(value, 1, 100)); }
        }

        /// <summary>
        /// 输出诊断日志到 upscale\upscale.log（默认关闭）。
        /// </summary>
        [PropertyMember]
        public bool IsLogEnabled
        {
            get { return _isLogEnabled; }
            set { SetProperty(ref _isLogEnabled, value); }
        }

        [JsonIgnore]
        public string TempDirectory => Path.Combine(AppContext.BaseDirectory, "upscale", "tmp");

        [JsonIgnore]
        public string CacheDirectory => Path.Combine(AppContext.BaseDirectory, "upscale", "cache");

        /// <summary>
        /// 是否具备超分能力：启用、运行时可用，且当前模型文件确实存在。
        /// 模型缺失时不声明可超分，避免页面按倍率放大却拉伸原图。
        /// </summary>
        [JsonIgnore]
        public bool IsEngineReady => IsEnabled && UpscaleNcnn.IsRuntimeAvailable && UpscaleNcnn.Current.IsAvailable;


        /// <summary>
        /// 影响页面尺寸的设置发生了变化。
        /// 实际生效放在关闭设置窗口时统一处理（避免输入过程中反复重载）。
        /// </summary>
        private void NotifyLayoutChanged()
        {
            UpscaleService.MarkLayoutDirty();
        }


        /// <summary>
        /// 该图片是否参与超分。判定使用原始像素尺寸。
        /// </summary>
        public bool ShouldUpscale(Size originalSize)
        {
            if (!IsEngineReady) return false;
            if (originalSize.IsEmpty || originalSize.Width <= 0 || originalSize.Height <= 0) return false;
            if (Scale <= 1) return false;
            if (UpscaleBelowWidth > 0 && originalSize.Width > UpscaleBelowWidth) return false;
            if (MaxSourcePixels > 0 && originalSize.Width * originalSize.Height > MaxSourcePixels) return false;
            return true;
        }

        /// <summary>
        /// 超分后的尺寸
        /// </summary>
        public Size GetUpscaledSize(Size originalSize)
        {
            var factor = Math.Max(1, Scale);
            return new Size(originalSize.Width * factor, originalSize.Height * factor);
        }


        /// <summary>
        /// 读取应用目录的 upscale.json 作为初始值
        /// </summary>
        private void LoadPreset()
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "upscale.json");
                if (!File.Exists(path)) return;

                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                };
                var preset = JsonSerializer.Deserialize<Preset>(File.ReadAllText(path), options);
                if (preset == null) return;

                _isEnabled = preset.IsEnabled;
                _ncnnModelDirectory = preset.NcnnModelDirectory;
                _ncnnModelName = preset.NcnnModelName;
                _tileSize = preset.TileSize;
                _engine = preset.Engine;
                _scale = preset.Scale;
                _noiseLevel = preset.NoiseLevel;
                _upscaleBelowWidth = preset.UpscaleBelowWidth;
                _maxSourcePixels = preset.MaxSourcePixels;
                _isDiskCacheEnabled = preset.IsDiskCacheEnabled;
                _diskCacheSizeMB = preset.DiskCacheSizeMB;
                _cacheImageFormat = preset.CacheImageFormat;
                _cacheJpegQuality = preset.CacheJpegQuality;
                _isLogEnabled = preset.IsLogEnabled;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"UpscaleConfig preset load failed: {ex.Message}");
            }
        }


        /// <summary>
        /// upscale.json 的接收载体。直接反序列化 UpscaleConfig 会因构造函数
        /// 反复调用 LoadPreset 而无限递归，因此使用独立 DTO。
        /// </summary>
        private sealed class Preset
        {
            public bool IsEnabled { get; set; }
            public string NcnnModelDirectory { get; set; } = "";
            public string NcnnModelName { get; set; } = "realesr-animevideov3";
            public int TileSize { get; set; } = 200;
            public string Engine { get; set; } = "waifu2x";
            public int Scale { get; set; } = 2;
            public int NoiseLevel { get; set; }
            public int UpscaleBelowWidth { get; set; } = 1600;
            public int MaxSourcePixels { get; set; } = 4000000;
            public bool IsDiskCacheEnabled { get; set; } = true;
            public int DiskCacheSizeMB { get; set; } = 4096;
            public string CacheImageFormat { get; set; } = "jpeg";
            public int CacheJpegQuality { get; set; } = 90;
            public bool IsLogEnabled { get; set; }
        }
    }
}
