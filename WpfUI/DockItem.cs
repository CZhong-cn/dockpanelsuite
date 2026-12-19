using System;
using System.ComponentModel;
using System.Windows;

namespace DockPanelSuite.Wpf
{
    /// <summary>A persistent identity and content instance owned by one workspace.</summary>
    public sealed class DockItem : INotifyPropertyChanged
    {
        private string _title;
        private string _headerStatus;
        private DockState _state = DockState.Hidden;
        private bool _canClose = true;
        private bool _showCloseButton = true;
        private bool _isActive;
        private bool _canAutoHide = true;
        private bool _canDockToSides = true;
        private bool _canDockAsDocument = true;

        public DockItem(string id, string title, object content)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("An ID is required.", nameof(id));
            Id = id;
            _title = title ?? throw new ArgumentNullException(nameof(title));
            Content = content ?? throw new ArgumentNullException(nameof(content));
        }

        public string Id { get; }
        public object Content { get; }
        /// <summary>宿主显示的临时状态，与窗格标题、持久化标识分开。</summary>
        public string HeaderStatus
        {
            get => _headerStatus;
            set
            {
                Owner?.Dispatcher.VerifyAccess();
                if (_headerStatus == value) return;
                _headerStatus = value;
                Notify(nameof(HeaderStatus));
            }
        }
        public string Title
        {
            get => _title;
            set { Owner?.Dispatcher.VerifyAccess(); _title = value ?? throw new ArgumentNullException(nameof(value)); Notify(nameof(Title)); }
        }
        public bool CanClose
        {
            get => _canClose;
            set { Owner?.Dispatcher.VerifyAccess(); _canClose = value; Notify(nameof(CanClose)); }
        }
        /// <summary>Controls close chrome; CanClose also guards commands and native closing.</summary>
        public bool ShowCloseButton
        {
            get => _showCloseButton;
            set { Owner?.Dispatcher.VerifyAccess(); _showCloseButton = value; Notify(nameof(ShowCloseButton)); }
        }
        /// <summary>Whether this item may be collapsed into an auto-hide rail.</summary>
        public bool CanAutoHide
        {
            get => _canAutoHide;
            set { Owner?.Dispatcher.VerifyAccess(); _canAutoHide = value; Notify(nameof(CanAutoHide)); }
        }
        /// <summary>Whether this item may dock at workspace edges or split a target on a side.</summary>
        public bool CanDockToSides
        {
            get => _canDockToSides;
            set { Owner?.Dispatcher.VerifyAccess(); _canDockToSides = value; Notify(nameof(CanDockToSides)); }
        }
        /// <summary>是否允许进入中央文档区。仅允许侧边停靠时，需要给初始隐藏或浮动的窗格一个有效返回位置。</summary>
        public bool CanDockAsDocument
        {
            get => _canDockAsDocument;
            set
            {
                Owner?.Dispatcher.VerifyAccess();
                if (!value && LastDockState == DockState.Document)
                {
                    if (Owner != null) throw new InvalidOperationException("Dock the item at an edge first.");
                    LastDockState = DockState.Right;
                }
                _canDockAsDocument = value;
                Notify(nameof(CanDockAsDocument));
            }
        }
        internal DockState DocumentAutoHideEdge { get; set; } = DockState.Bottom;
        public DockState AutoHideEdge => LastDockState == DockState.Document ? DocumentAutoHideEdge : LastDockState;

        /// <summary>Whether this item is the workspace's active pane, independently of its group's selected tab.</summary>
        public bool IsActive => _isActive;
        public DockState State => _state;
        public DockState LastDockState { get; internal set; } = DockState.Document;
        public Rect FloatingBounds { get; internal set; } = new Rect(100, 100, 640, 400);
        internal DockWorkspace Owner { get; set; }

        internal void SetActive(bool value)
        {
            if (_isActive == value) return;
            _isActive = value;
            Notify(nameof(IsActive));
        }

        internal void SetState(DockState state)
        {
            _state = state;
            if (state != DockState.Hidden && state != DockState.Float && state != DockState.AutoHide) LastDockState = state;
            Notify(nameof(State));
        }
        public event PropertyChangedEventHandler PropertyChanged;
        private void Notify(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
