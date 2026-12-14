using NeeLaboratory.Collection;
using NeeView.Windows.Property;
using System.Collections.Generic;

namespace NeeView.Setting
{
    /// <summary>
    /// Setting: AI 超分
    /// </summary>
    public class SettingPageUpscale : SettingPage
    {
        public SettingPageUpscale() : base("AI 超分")
        {
            this.Items = new List<SettingItem>();

            var section = new SettingItemSection("AI 超分");
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.IsEnabled),
                new PropertyMemberElementOptions { Name = "启用 AI 超分" })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.ModelId),
                new PropertyMemberElementOptions
                {
                    Name = "模型",
                    GetStringMapFunc = UpscaleModelList.CreateModelIdMap,
                })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.GpuDeviceIndex),
                new PropertyMemberElementOptions { Name = "GPU 设备" })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.TileSize),
                new PropertyMemberElementOptions { Name = "推理分块大小" })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.UpscaleBelowWidth),
                new PropertyMemberElementOptions { Name = "宽度不超过此值时超分" })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.MaxSourcePixels),
                new PropertyMemberElementOptions { Name = "超过此像素数则跳过" })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.IsDiskCacheEnabled),
                new PropertyMemberElementOptions { Name = "启用磁盘缓存" })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.DiskCacheSizeMB),
                new PropertyMemberElementOptions { Name = "磁盘缓存上限 (MB)" })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.CacheImageFormat),
                new PropertyMemberElementOptions
                {
                    Name = "缓存图片格式",
                    StringMap = new KeyValuePairList<string, string>
                    {
                        new("jpeg", "JPEG"),
                        new("png", "PNG"),
                    },
                })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.CacheJpegQuality),
                new PropertyMemberElementOptions { Name = "JPEG 质量" })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.IsLogEnabled),
                new PropertyMemberElementOptions { Name = "输出诊断日志（调试用）" })));
            this.Items.Add(section);
        }
    }
}
