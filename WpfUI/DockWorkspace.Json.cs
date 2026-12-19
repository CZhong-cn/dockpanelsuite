using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace DockPanelSuite.Wpf
{
    public sealed partial class DockWorkspace
    {
        private const int MaxLayoutBytes = 1000000;

        /// <summary>导出窗格标识和几何信息。可排除只在当前会话存在的文档。</summary>
        public string SaveLayoutJson(Func<DockItem, bool> include = null)
        {
            Dispatcher.VerifyAccess();
            var layout = CaptureLayout();
            if (include != null)
            {
                var ids = new HashSet<string>(_items.Where(include).Select(item => item.Id), StringComparer.Ordinal);
                FilterLayout(layout, ids.Contains);
            }
            ValidateLayout(layout);
            using var stream = new MemoryStream();
            new DataContractJsonSerializer(typeof(DockLayout)).WriteObject(stream, layout);
            if (stream.Length > MaxLayoutBytes) throw new InvalidDataException("Dock layout exceeds the size limit.");
            return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
        }

        /// <summary>先校验再应用。preserve 选中的窗格沿用当前状态。required 可指定快照中必须出现的注册项。</summary>
        public void LoadLayoutJson(string json, Func<DockItem, bool> preserve = null, Func<DockItem, bool> required = null)
        {
            Dispatcher.VerifyAccess();
            if (json == null) throw new ArgumentNullException(nameof(json));
            if (Encoding.UTF8.GetByteCount(json) > MaxLayoutBytes)
                throw new InvalidDataException("Dock layout exceeds the size limit.");
            DockLayout layout;
            try
            {
                // 使用限定的布局契约，树节点只接受 Tabs 和 Split，不反序列化控件或业务类型。
                using var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(json),
                    new XmlDictionaryReaderQuotas { MaxDepth = 48, MaxArrayLength = 16384 });
                layout = (DockLayout)new DataContractJsonSerializer(typeof(DockLayout)).ReadObject(reader);
                if (layout?.Version != DockLayout.CurrentVersion)
                    throw new InvalidDataException("Unsupported dock JSON version.");
                ValidateLayout(layout);
                if (required != null)
                {
                    var saved = new HashSet<string>(layout.Items.Select(item => item.Id), StringComparer.Ordinal);
                    foreach (var item in _items.Where(required))
                        if (!saved.Contains(item.Id)) throw new InvalidDataException("Missing required pane: " + item.Id);
                }
                if (preserve != null)
                {
                    var ids = new HashSet<string>(_items.Where(preserve).Select(item => item.Id), StringComparer.Ordinal);
                    if (ids.Count > 0)
                    {
                        var current = CaptureLayout();
                        FilterLayout(current, ids.Contains);
                        FilterLayout(layout, id => !ids.Contains(id));
                        MergePreservedItems(layout, current);
                        ValidateLayout(layout);
                    }
                }
            }
            catch (Exception error) when (error is SerializationException || error is XmlException ||
                                          error is ArgumentOutOfRangeException || error is OverflowException)
            {
                throw new InvalidDataException("Invalid dock JSON.", error);
            }
            ApplyLayout(layout);
        }

        private static void FilterLayout(DockLayout layout, Func<string, bool> include)
        {
            layout.Items.RemoveAll(item => !include(item.Id));
            if (layout.ActiveId != null && !include(layout.ActiveId)) layout.ActiveId = null;
            layout.SelectedIds.RemoveAll(id => !include(id));
            foreach (var region in layout.Regions) region.Root = CopyNode(region.Root, include);
            layout.Regions.RemoveAll(region => region.Root == null);
        }

        private static void MergePreservedItems(DockLayout layout, DockLayout current)
        {
            // 保留侧栏时同时保留其实际尺寸和包围顺序，恢复临时文档不能重置刚编辑的分区。
            if (current.Regions.Any(region => IsEdge(region.State)))
            {
                layout.RegionOrder = current.RegionOrder.Union(layout.RegionOrder).ToList();
                foreach (var region in current.Regions)
                {
                    if (region.State == DockState.Left) layout.LeftWidth = current.LeftWidth;
                    if (region.State == DockState.Right) layout.RightWidth = current.RightWidth;
                    if (region.State == DockState.Top) layout.TopHeight = current.TopHeight;
                    if (region.State == DockState.Bottom) layout.BottomHeight = current.BottomHeight;
                }
            }
            layout.Items.AddRange(current.Items);
            layout.ActiveId = current.ActiveId ?? layout.ActiveId;
            layout.SelectedIds.AddRange(current.SelectedIds);
            var groups = layout.Regions.SelectMany(region => Groups(region.Root)).ToDictionary(group => group.Id);
            foreach (var source in current.Regions)
            {
                var target = layout.Regions.FirstOrDefault(region => region.State == source.State);
                if (target == null)
                {
                    foreach (var group in Groups(source.Root))
                        if (groups.ContainsKey(group.Id)) group.Id = Guid.NewGuid().ToString("N");
                    layout.Regions.Add(source);
                    continue;
                }
                // 同一标签组中有临时文档和持久窗格时合并回原组，其余独立分屏保留内部比例。
                var merged = new HashSet<string>(StringComparer.Ordinal);
                foreach (var group in Groups(source.Root))
                {
                    if (!groups.TryGetValue(group.Id, out var original)) continue;
                    if (!Groups(target.Root).Contains(original))
                    {
                        group.Id = Guid.NewGuid().ToString("N");
                        continue;
                    }
                    original.ItemIds.AddRange(group.ItemIds);
                    original.SelectedId = group.SelectedId ?? original.SelectedId;
                    merged.UnionWith(group.ItemIds);
                }
                var remaining = CopyNode(source.Root, id => !merged.Contains(id));
                if (remaining != null)
                    target.Root = new DockSplit { First = remaining, Second = target.Root };
            }
        }
    }
}
