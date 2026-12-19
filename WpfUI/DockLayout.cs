using System.Collections.Generic;
using System.Runtime.Serialization;

namespace DockPanelSuite.Wpf
{
    // Only identities and geometry are serialized; arbitrary WPF content is never deserialized.
    [DataContract]
    public sealed class DockLayout
    {
        internal const int CurrentVersion = 5;
        [DataMember(IsRequired = true)] public int Version { get; set; } = CurrentVersion;
        [DataMember] public List<DockState> RegionOrder { get; set; } = new List<DockState>();
        [DataMember] public List<DockRegionLayout> Regions { get; set; } = new List<DockRegionLayout>();
        [DataMember] public string ActiveId { get; set; }
        [DataMember] public List<DockPlacement> Items { get; set; } = new List<DockPlacement>();
        [DataMember] public List<string> SelectedIds { get; set; } = new List<string>();
        [DataMember] public double LeftWidth { get; set; } = 220;
        [DataMember] public double RightWidth { get; set; } = 220;
        [DataMember] public double TopHeight { get; set; } = 160;
        [DataMember] public double BottomHeight { get; set; } = 160;
    }

    public sealed class DockPlacement
    {
        public string Id { get; set; }
        public DockState State { get; set; }
        public DockState LastDockState { get; set; }
        public DockState AutoHideEdge { get; set; } = DockState.Bottom;
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
    }
}
