using NeeLaboratory.Collection;
using NeeView.Windows.Property;
using System.Collections.Generic;

namespace NeeView
{
    /// <summary>
    /// GPU 设备下拉列表：把 UpscaleNcnn 枚举到的 Vulkan 设备生成 int->名称 映射。
    /// </summary>
    public class GpuDeviceMapGenerator : IKeyValueListGenerator<int>
    {
        public KeyValuePairList<int, string> CreateMap()
        {
            var map = new KeyValuePairList<int, string>();
            foreach (var (index, name) in UpscaleNcnn.GetGpuDevices())
            {
                map.Add(new KeyValuePair<int, string>(index, name));
            }
            if (map.Count == 0)
            {
                map.Add(new KeyValuePair<int, string>(0, "GPU 0"));
            }
            return map;
        }
    }
}
