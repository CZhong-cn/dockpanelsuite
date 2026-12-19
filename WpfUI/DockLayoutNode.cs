using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Xml.Serialization;

namespace DockPanelSuite.Wpf
{
    public enum DockPosition { Center, Left, Right, Top, Bottom }
    public enum DockSplitOrientation { Horizontal, Vertical }

    [XmlInclude(typeof(DockTabGroup)), XmlInclude(typeof(DockSplit))]
    [DataContract, KnownType(typeof(DockTabGroup)), KnownType(typeof(DockSplit))]
    public abstract class DockLayoutNode { }

    [DataContract(Name = "Tabs", Namespace = "")]
    public sealed class DockTabGroup : DockLayoutNode
    {
        [DataMember] public string Id { get; set; } = Guid.NewGuid().ToString("N");
        [DataMember] public List<string> ItemIds { get; set; } = new List<string>();
        [DataMember] public string SelectedId { get; set; }
    }

    [DataContract(Name = "Split", Namespace = "")]
    public sealed class DockSplit : DockLayoutNode
    {
        [DataMember] public DockSplitOrientation Orientation { get; set; }
        [DataMember] public double Ratio { get; set; } = .5;
        [DataMember] public DockLayoutNode First { get; set; }
        [DataMember] public DockLayoutNode Second { get; set; }
    }

    public sealed class DockRegionLayout
    {
        public DockState State { get; set; }
        public DockLayoutNode Root { get; set; }
    }
}
