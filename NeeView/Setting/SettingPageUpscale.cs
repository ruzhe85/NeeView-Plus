using NeeLaboratory.Collection;
using NeeView.Properties;
using NeeView.Windows.Property;
using System.Collections.Generic;

namespace NeeView.Setting
{
    /// <summary>
    /// Setting: AI Upscale
    /// </summary>
    public class SettingPageUpscale : SettingPage
    {
        public SettingPageUpscale() : base(TextResources.GetString("SettingPage.Upscale"))
        {
            this.Items = new List<SettingItem>();

            var section = new SettingItemSection(TextResources.GetString("SettingPage.Upscale"));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.IsEnabled))));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.ModelId),
                new PropertyMemberElementOptions
                {
                    GetStringMapFunc = UpscaleModelList.CreateModelIdMap,
                })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.GpuDeviceIndex))));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.TileSize))));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.UpscaleBelowWidth))));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.MaxSourcePixels))));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.IsDiskCacheEnabled))));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.DiskCacheSizeMB))));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.CacheImageFormat),
                new PropertyMemberElementOptions
                {
                    StringMap = new KeyValuePairList<string, string>
                    {
                        new("jpeg", "JPEG"),
                        new("png", "PNG"),
                    },
                })));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.CacheJpegQuality))));
            section.Children.Add(new SettingItemProperty(PropertyMemberElement.Create(
                Config.Current.Upscale,
                nameof(UpscaleConfig.IsLogEnabled))));
            this.Items.Add(section);
        }
    }
}
