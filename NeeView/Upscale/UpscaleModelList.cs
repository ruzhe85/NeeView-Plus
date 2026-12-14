using NeeLaboratory.Collection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NeeView
{
    /// <summary>
    /// 为设置界面生成 AI 超分模型下拉列表。
    /// 启动时与进入 AI 设置时扫描应用目录下的 models 文件夹：凡同时含 .param 与 .bin 的
    /// 目录即视为候选模型，并按 .param 的 Input 层输出名自动识别引擎。
    /// </summary>
    public static class UpscaleModelList
    {
        private static readonly string[] ModelRoots =
        {
            "upscale",
            @"upscale\models",
        };
        /// <summary>
        /// 根据引擎返回其默认模型目录（相对应用目录），优先使用已内置的模型。
        /// </summary>
        public static string GetDefaultModelDirectory(string engine)
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "upscale", "models");
            var folder = engine switch
            {
                "realcugan" => "models-se",
                "realesrgan" => "realesrgan",
                _ => "models-cunet",
            };

            // 内置目录存在时返回相对路径；否则退回旧约定名，由扫描结果兜底。
            if (Directory.Exists(Path.Combine(bundled, folder)))
            {
                return Path.Combine("upscale", "models", folder);
            }
            return engine switch
            {
                "realcugan" => "models-se",
                "realesrgan" => "models",
                _ => "models-cunet",
            };
        }

        /// <summary>
        /// 启动时扫描可用模型目录并写入日志。结果不缓存，进入设置页时会再次实时扫描。
        /// </summary>
        public static void Refresh()
        {
            try
            {
                var dirs = EnumerateAllModelDirectories().ToList();
                var counts = dirs.Select(d => $"{Path.GetFileName(d)}({DetectEngine(d)})");
                UpscaleService.LogInfo($"model scan: {dirs.Count} dir(s): {string.Join(", ", counts)}");
            }
            catch (Exception ex)
            {
                UpscaleService.LogInfo($"model scan failed: {ex.Message}");
            }
        }

        /// <summary>
        /// 给简化设置页使用的模型下拉：一个选项决定 引擎 + 模型目录 + 模型名 + 倍率。
        /// ID 格式：engine|modelDirectory|modelName
        /// </summary>
        public static KeyValuePairList<string, string> CreateModelIdMap()
        {
            var map = new KeyValuePairList<string, string>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(string engine, string dir, string name, string display)
            {
                var id = CreateModelId(engine, dir, name);
                if (keys.Add(id))
                {
                    map.Add(new KeyValuePair<string, string>(id, display));
                }
            }

            var current = GetCurrentModelId();
            if (!string.IsNullOrWhiteSpace(current))
            {
                map.Add(new KeyValuePair<string, string>(current, GetCurrentModelDisplay()));
                keys.Add(current);
            }

            foreach (var dir in EnumerateAllModelDirectories())
            {
                foreach (var file in EnumerateParamFiles(dir))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    // 引擎以该模型自己的 .param 为准，不用目录或文件名推断
                    var engine = GetEngineFromParamFile(file);
                    if (string.IsNullOrEmpty(engine)) engine = DetectEngine(dir);
                    if (string.IsNullOrEmpty(engine)) continue;

                    var scale = GetScaleFromModelName(engine, name);
                    var noise = GetNoiseFromModelName(engine, name);
                    var label = GetModelChoiceDisplay(engine, dir, name, scale, noise);
                    Add(engine, dir, name, label);
                }
            }

            return map;
        }

        public static string GetCurrentModelId()
        {
            var config = Config.Current.Upscale;
            var dir = ResolveNcnnModelDirectory(config);
            if (string.IsNullOrWhiteSpace(dir)) return "";

            var name = GetCurrentModelName(config);
            var detected = GetEngineFromModelName(name);
            var engine = string.IsNullOrEmpty(detected) ? config.Engine : detected;
            return CreateModelId(engine, dir, name);
        }

        /// <summary>
        /// 当前推理实际使用的模型文件名：由引擎+倍率+降噪推导，保证与下拉选项一致。
        /// </summary>
        public static string GetCurrentModelName(UpscaleConfig config)
        {
            if (config.Engine == "realesrgan") return config.NcnnModelName;

            var noise = Math.Clamp(config.NoiseLevel, -1, 3);
            if (config.Engine == "realcugan")
            {
                var suffix = noise switch
                {
                    -1 => "conservative",
                    0 => "no-denoise",
                    _ => $"denoise{noise}x",
                };
                return $"up{Math.Max(2, config.Scale)}x-{suffix}";
            }

            // waifu2x
            return config.Scale >= 2
                ? $"noise{Math.Clamp(noise, 0, 3)}_scale2.0x_model"
                : $"noise{Math.Clamp(noise, 0, 3)}_model";
        }

        public static string GetCurrentModelDisplay()
        {
            var config = Config.Current.Upscale;
            var dir = ResolveNcnnModelDirectory(config);
            var name = GetCurrentModelName(config);
            var detected = GetEngineFromModelName(name);
            var engine = string.IsNullOrEmpty(detected) ? config.Engine : detected;
            return GetModelChoiceDisplay(engine, dir, name,
                GetScaleFromModelName(engine, name), GetNoiseFromModelName(engine, name));
        }

        /// <summary>
        /// 单个模型选项的显示名：引擎 / 模型目录 / 倍率+降噪（来自模型文件本身）。
        /// </summary>
        private static string GetModelChoiceDisplay(string engine, string dir, string name, int scale, int noise)
        {
            var engineName = engine switch
            {
                "realcugan" => "Real-CUGAN",
                "realesrgan" => "Real-ESRGAN",
                _ => "waifu2x",
            };
            var detail = engine switch
            {
                "realcugan" => $"{scale}x {GetCuganNoiseLabel(noise)}",
                "waifu2x" => $"{scale}x {GetWaifuNoiseLabel(noise)}",
                _ => GetModelDisplayName(name),
            };
            return $"{engineName} / {GetShortName(dir)} / {detail}";
        }

        private static string GetCuganNoiseLabel(int noise)
        {
            return noise switch
            {
                -1 => "conservative",
                0 => "no-denoise",
                _ => $"denoise{noise}x",
            };
        }

        private static string GetWaifuNoiseLabel(int noise)
        {
            return noise < 0 ? "no-denoise" : $"noise{noise}";
        }

        /// <summary>
        /// 列出目录中的模型文件：Real-ESRGAN 列出全部 .param；其他引擎列出推理实际用到的 .param。
        /// waifu2x/realcugan 的同目录多个模型即为不同降噪/倍率，各自成为一个选项。
        /// </summary>
        private static IEnumerable<string> EnumerateParamFiles(string dir)
        {
            try
            {
                // 逐文件判断引擎，兼容同一目录混放不同架构模型
                return Directory.EnumerateFiles(dir, "*.param")
                    .Where(f =>
                    {
                        var engine = GetEngineFromParamFile(f);
                        var name = Path.GetFileNameWithoutExtension(f);
                        if (engine == "waifu2x")
                        {
                            // 仅列出推理会加载的 2x 模型，排除 1x 纯降噪与中间层
                            return System.Text.RegularExpressions.Regex.IsMatch(name, @"^noise[0-3]_scale2\.0x_model$") ||
                                   name.StartsWith("upconv_7", StringComparison.OrdinalIgnoreCase);
                        }
                        if (engine == "realcugan")
                        {
                            return System.Text.RegularExpressions.Regex.IsMatch(name, @"^up[234]x-");
                        }
                        // Real-ESRGAN（含 W2xEX/W4xEX 等 EX 系列）全部列出
                        return engine == "realesrgan";
                    })
                    .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        /// <summary>
        /// 读取单个 .param 的 Input 层输出名判断引擎：in0=Real-CUGAN，Input1=waifu2x，
        /// data/input=Real-ESRGAN。文件名不可作为引擎依据（例如 W2xEX/W4xEX 其实是 RE 架构）。
        /// </summary>
        public static string GetEngineFromParamFile(string paramPath)
        {
            try
            {
                foreach (var line in File.ReadLines(paramPath).Take(8))
                {
                    if (!line.StartsWith("Input", StringComparison.Ordinal)) continue;
                    if (line.Contains(" in0", StringComparison.Ordinal)) return "realcugan";
                    if (line.Contains(" Input1", StringComparison.Ordinal)) return "waifu2x";
                    if (line.Contains(" data", StringComparison.Ordinal) || line.Contains(" input", StringComparison.Ordinal)) return "realesrgan";
                }
            }
            catch
            {
                // ignore
            }
            return "";
        }

        /// <summary>
        /// 读取当前模型目录下指定模型的 .param 判断引擎。
        /// </summary>
        public static string GetEngineFromModel(string modelDir, string name)
        {
            if (string.IsNullOrWhiteSpace(modelDir) || string.IsNullOrWhiteSpace(name)) return "";
            return GetEngineFromParamFile(Path.Combine(modelDir, name + ".param"));
        }

        /// <summary>
        /// 兼容旧调用：仅凭名字猜测，只有在拿不到 .param 时才用，结果仅供参考。
        /// </summary>
        public static string GetEngineFromModelName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            var lower = name.ToLowerInvariant();
            if (lower.StartsWith("noise") || lower.StartsWith("scale2.0x") || lower.StartsWith("upconv_7")) return "waifu2x";
            if (lower.StartsWith("up2x") || lower.StartsWith("up3x") || lower.StartsWith("up4x")) return "realcugan";
            return "";
        }

        /// <summary>
        /// 从模型文件名推导放大倍率。模型即倍率来源，不再由用户单独设置。
        /// </summary>
        public static int GetScaleFromModelName(string engine, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            var lower = name.ToLowerInvariant();

            if (engine == "realcugan")
            {
                // 倍率只看 up{N}x- 前缀，避免把 denoise3x 的降噪号误当成倍率
                var m = System.Text.RegularExpressions.Regex.Match(lower, @"^up([234])x-");
                return m.Success ? int.Parse(m.Groups[1].Value) : 2;
            }

            if (engine == "waifu2x")
            {
                // noiseN_model.param 是 1x 纯降噪；noiseN_scale2.0x_model.param 是 2x
                if (lower.Contains("scale2.0x") || lower.Contains("up2x")) return 2;
                if (lower.Contains("up3x")) return 3;
                if (lower.Contains("up4x")) return 4;
                return 1;
            }

            return GetScaleFromName(name);
        }

        /// <summary>
        /// 从模型文件名推导降噪等级（waifu2x 的 noiseN / Real-CUGAN 的 denoiseNx）。
        /// 无法识别时返回 0（Real-ESRGAN 不使用降噪）。
        /// </summary>
        public static int GetNoiseFromModelName(string engine, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            var lower = name.ToLowerInvariant();

            if (engine == "waifu2x")
            {
                var m = System.Text.RegularExpressions.Regex.Match(lower, @"noise([0-3])");
                return m.Success ? int.Parse(m.Groups[1].Value) : 0;
            }

            if (engine == "realcugan")
            {
                if (lower.Contains("conservative")) return -1;
                if (lower.Contains("no-denoise") || lower.Contains("nodenose")) return 0;
                var m = System.Text.RegularExpressions.Regex.Match(lower, @"denoise([0-3])x");
                return m.Success ? int.Parse(m.Groups[1].Value) : 0;
            }

            return 0;
        }

        /// <summary>
        /// ID を engine / モデルディレクトリ / モデル名 に分解する。
        /// </summary>
        public static bool TryParseModelId(string id, out string engine, out string modelDir, out string modelName)
        {
            engine = "";
            modelDir = "";
            modelName = "";

            if (string.IsNullOrWhiteSpace(id)) return false;
            var parts = id.Split('|');
            if (parts.Length < 2) return false;

            engine = parts[0];
            modelDir = parts[1];
            modelName = parts.Length > 2 ? parts[2] : "";
            return engine is "waifu2x" or "realcugan" or "realesrgan";
        }

        private static string CreateModelId(string engine, string dir, string name)
        {
            return string.Join("|", engine, dir, name);
        }

        private static string GetShortName(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "默认";
            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return name switch
            {
                "models-cunet" => "cunet",
                "models-upconv_7_anime_style_art_rgb" => "upconv_7 动漫",
                "models-upconv_7_photo" => "upconv_7 照片",
                _ => name,
            };
        }

        private static IEnumerable<string> EnumerateAllModelDirectories()
        {
            var roots = new List<string>();
            void AddRoot(string? path)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                try
                {
                    var full = Path.GetFullPath(path);
                    if (Directory.Exists(full) && !roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                    {
                        roots.Add(full);
                    }
                }
                catch
                {
                    // ignore
                }
            }

            // 应用目录及内置 upscale\models 为固定扫描根
            AddRoot(AppContext.BaseDirectory);
            foreach (var relative in ModelRoots)
            {
                AddRoot(Path.Combine(AppContext.BaseDirectory, relative));
            }

            // 当前配置的模型目录父级，兼容用户自定义目录
            var config = Config.Current.Upscale;
            var current = ResolveNcnnModelDirectory(config);
            if (!string.IsNullOrWhiteSpace(current))
            {
                AddRoot(current);
                AddRoot(Path.GetDirectoryName(current));
            }

            var result = new List<string>();
            foreach (var root in roots)
            {
                foreach (var dir in FindModelDirectories(root))
                {
                    if (!result.Contains(dir, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(dir);
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// 识别模型目录使用的引擎：读取 .param 的 Input 层输出名。
        /// in0=Real-CUGAN，Input1=waifu2x，data/input=Real-ESRGAN。
        /// 无法识别时按目录名猜测，均不满足时返回空串。
        /// </summary>
        private static string DetectEngine(string dir)
        {
            try
            {
                var param = Directory.EnumerateFiles(dir, "*.param").FirstOrDefault();
                if (param != null)
                {
                    var detected = GetEngineFromParamFile(param);
                    if (!string.IsNullOrEmpty(detected)) return detected;
                }
            }
            catch
            {
                // ignore
            }

            var name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (name.Contains("cugan", StringComparison.OrdinalIgnoreCase) || name == "models-se" || name == "models-pro" || name == "models-nose") return "realcugan";
            if (name.Contains("esrgan", StringComparison.OrdinalIgnoreCase)) return "realesrgan";
            if (name.Contains("waifu", StringComparison.OrdinalIgnoreCase) || name.Contains("cunet", StringComparison.OrdinalIgnoreCase) || name.Contains("upconv", StringComparison.OrdinalIgnoreCase)) return "waifu2x";
            return "";
        }

        /// <summary>
        /// 从模型名推断放大倍率（Real-ESRGAN 等）。无法推断时返回 0。
        /// </summary>
        public static int GetScaleFromName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            var lower = name.ToLowerInvariant();
            if (lower.Contains("w4x") || lower.Contains("xsx4") || lower.EndsWith("-x4")) return 4;
            if (lower.Contains("-x3") || lower.Contains("xsx3")) return 3;
            if (lower.Contains("w2x") || lower.Contains("xsx2") || lower.EndsWith("-x2")) return 2;
            // 兼容 realesrgan-x4plus、Photo-Conservative-x4 等中间带倍率的名字
            if (lower.Contains("-x4")) return 4;
            if (lower.Contains("-x2")) return 2;
            return 0;
        }

        private static string ResolveNcnnModelDirectory(UpscaleConfig config)
        {
            var dir = config.NcnnModelDirectory;
            if (string.IsNullOrWhiteSpace(dir)) return "";
            return Path.IsPathRooted(dir) ? dir : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, dir));
        }

        /// <summary>
        /// 模型名转简短显示名（不含引擎前缀，调用方自行加 "Real-ESRGAN / "）。
        /// </summary>
        private static string GetModelDisplayName(string name)
        {
            if (name.Equals("realesr-animevideov3", StringComparison.OrdinalIgnoreCase)) return "animevideov3";
            if (name.StartsWith("realesr-animevideov3-", StringComparison.OrdinalIgnoreCase)) return "animevideov3 " + name.Substring("realesr-animevideov3-".Length);
            if (name.StartsWith("RealESRGANv2-", StringComparison.OrdinalIgnoreCase)) return "v2 " + name.Substring("RealESRGANv2-".Length);
            if (name.StartsWith("realesrgan-", StringComparison.OrdinalIgnoreCase)) return name.Substring("realesrgan-".Length);
            return name;
        }


        private static IEnumerable<string> FindModelDirectories(string root)
        {
            var result = new List<string>();

            // 根本身即为模型目录
            if (IsModelDirectory(root))
            {
                result.Add(root);
                return result;
            }

            // 直接子目录：凡符合条件的模型目录都纳入（不再依赖固定命名）
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(root))
                {
                    if (IsModelDirectory(sub) && !result.Contains(sub, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(sub);
                    }
                }
            }
            catch
            {
                // ignore
            }

            // 常见工具目录：再向其内部找一层 models* 目录（兼容旧的外部目录布局）
            AddModelDirs(root, result);
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(root))
                {
                    var name = Path.GetFileName(sub);
                    if (name.EndsWith("-ncnn-vulkan", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("waifu2x", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("real", StringComparison.OrdinalIgnoreCase))
                    {
                        AddModelDirs(sub, result);
                    }
                }
            }
            catch
            {
                // ignore
            }

            return result;
        }

        private static void AddModelDirs(string parent, List<string> result)
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(parent))
                {
                    var name = Path.GetFileName(dir);
                    if (!name.StartsWith("models", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!IsModelDirectory(dir)) continue;
                    if (!result.Contains(dir, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(dir);
                    }
                }
            }
            catch
            {
                // ignore
            }
        }

        private static bool IsModelDirectory(string path)
        {
            try
            {
                return Directory.EnumerateFiles(path, "*.param").Any() &&
                       Directory.EnumerateFiles(path, "*.bin").Any();
            }
            catch
            {
                return false;
            }
        }

    }
}
