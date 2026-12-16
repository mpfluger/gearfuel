using System.Runtime.InteropServices;

namespace Gearfuel;

// UI Automation, which Narrator reads by: the card as a list, each device an item of it that opens and closes its chart.
// WinForms passes only real controls on to UI Automation, so the card, which draws its tiles itself, answers it
// itself; its accessible objects above still answer screen readers that read the older way.
sealed partial class Flyout
{
    protected override AccessibleObject CreateAccessibilityInstance() => new CardAccessible(this);

    // Screen readers read each tile as an item of the card, with its chart's summary once open.
    sealed class CardAccessible(Flyout card) : ControlAccessibleObject(card)
    {
        // A list of devices, as Windows' own flyouts are read.
        public override AccessibleRole Role => AccessibleRole.List;

        public override int GetChildCount() => card._devices.Count;

        public override AccessibleObject? GetChild(int index) => index >= 0 && index < card._devices.Count ? new TileAccessible(card, index) : null;

        public override AccessibleObject? GetFocused() => card.Index(card._focused) is >= 0 and var index ? GetChild(index) : this;
    }

    /// <summary>What screen readers are told of a tile, whichever way they read: the tile may be gone, as the card changes.</summary>
    readonly struct TileFacts(Flyout card, int index)
    {
        public bool Valid => index < card._devices.Count;
        public bool Expandable => Valid && index < card._timelines.Length && card._timelines[index] is not null;
        public bool Expanded => Valid && card._layout.Expanded == index;
        public bool Focused => Valid && card.Index(card._focused) == index;
        public string? Name => Valid ? DeviceLine(card._devices[index]) : null;

        /// <summary>What its chart shows, once open.</summary>
        public string? Summary => Expanded && card._timelines[index] is { } timeline
            ? HistoryChart.Summary(timeline, HistoryChart.Start(timeline, card._now), card._now)
            : null;

        public Rectangle Bounds => Valid ? card.RectangleToScreen(Boxes(card._layout, card._devices.Count, card.Scale).ElementAt(index)) : Rectangle.Empty;

        /// <summary>Opens or closes its chart.</summary>
        public void Toggle()
        {
            if (Expandable) card.Expand(card._devices[index].Id);
        }
    }

    sealed class TileAccessible(Flyout card, int index) : AccessibleObject
    {
        readonly TileFacts _tile = new(card, index);

        public override string? Name => _tile.Name;
        public override AccessibleRole Role => AccessibleRole.ListItem;
        public override AccessibleObject? Parent => card.AccessibilityObject;
        public override Rectangle Bounds => _tile.Bounds;

        public override AccessibleStates State =>
            AccessibleStates.Focusable
            | (_tile.Focused ? AccessibleStates.Focused : 0)
            | (_tile.Expandable ? _tile.Expanded ? AccessibleStates.Expanded : AccessibleStates.Collapsed : 0);

        public override string? DefaultAction => _tile.Expandable ? _tile.Expanded ? "Collapse" : "Expand" : null;
        public override string? Description => _tile.Summary;
        public override void DoDefaultAction() => _tile.Toggle();
    }

    const int WmGetObject = 0x003D;
    const int UiaRootObjectId = -25;

    CardProvider? _automation;
    readonly List<TileProvider> _tileProviders = [];

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmGetObject && (int)m.LParam == UiaRootObjectId)
        {
            _automation ??= new CardProvider(this);
            var provider = Marshal.GetComInterfaceForObject<CardProvider, IRawElementProviderSimple>(_automation);
            try
            {
                m.Result = UiaReturnRawElementProvider(Handle, m.WParam, m.LParam, provider);
            }
            finally
            {
                Marshal.Release(provider);
            }
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        // Lets UI Automation let go of the card.
        if (_automation is not null) UiaReturnRawElementProvider(Handle, 0, 0, 0);
        base.OnHandleDestroyed(e);
    }

    TileProvider TileProviderAt(int index)
    {
        while (_tileProviders.Count <= index) _tileProviders.Add(new TileProvider(this, _tileProviders.Count));
        return _tileProviders[index];
    }

    // Tells Narrator the focus moved to a tile.
    void AutomationFocusChanged(int index)
    {
        if (_automation is null || index < 0 || !UiaClientsAreListening()) return;
        Raise(TileProviderAt(index), provider => _ = UiaRaiseAutomationEvent(provider, AutomationFocusChangedEventId));
    }

    // Tells Narrator a tile's chart opened or closed.
    void AutomationExpandedChanged(int index, bool expanded)
    {
        if (_automation is null || index < 0 || !UiaClientsAreListening()) return;
        Raise(TileProviderAt(index), provider => _ = UiaRaiseAutomationPropertyChangedEvent(provider, ExpandCollapseStatePropertyId,
            Variant.Int(expanded ? StateCollapsed : StateExpanded), Variant.Int(expanded ? StateExpanded : StateCollapsed)));
    }

    static void Raise(TileProvider tile, Action<nint> raise)
    {
        var provider = Marshal.GetComInterfaceForObject<TileProvider, IRawElementProviderSimple>(tile);
        try
        {
            raise(provider);
        }
        finally
        {
            Marshal.Release(provider);
        }
    }

    [ComVisible(true)]
    sealed class CardProvider(Flyout card) : IRawElementProviderSimple, IRawElementProviderFragment, IRawElementProviderFragmentRoot
    {
        public ProviderOptions ProviderOptions => ProviderOptions.ServerSideProvider | ProviderOptions.UseComThreading;

        public object? GetPatternProvider(int patternId) => null;

        public object? GetPropertyValue(int propertyId) => propertyId switch
        {
            ControlTypePropertyId => ListControlType,
            NamePropertyId => card.Text,
            _ => null,
        };

        public IRawElementProviderSimple? HostRawElementProvider =>
            UiaHostProviderFromHwnd(card.Handle, out var host) >= 0 && host != 0 ? Host(host) : null;

        public IRawElementProviderFragment? Navigate(NavigateDirection direction) => direction switch
        {
            NavigateDirection.FirstChild when card._devices.Count > 0 => card.TileProviderAt(0),
            NavigateDirection.LastChild when card._devices.Count > 0 => card.TileProviderAt(card._devices.Count - 1),
            _ => null,
        };

        public int[]? GetRuntimeId() => null;

        public UiaRect BoundingRectangle => UiaRect.From(card.Bounds);

        public IRawElementProviderSimple[]? GetEmbeddedFragmentRoots() => null;

        public void SetFocus() => card.Activate();

        public IRawElementProviderFragmentRoot FragmentRoot => this;

        public IRawElementProviderFragment? ElementProviderFromPoint(double x, double y) =>
            card.TileAt(card.PointToClient(new Point((int)x, (int)y))) is >= 0 and var index ? card.TileProviderAt(index) : null;

        public IRawElementProviderFragment? GetFocus() =>
            card.Index(card._focused) is >= 0 and var index ? card.TileProviderAt(index) : null;

        static IRawElementProviderSimple Host(nint pointer)
        {
            try
            {
                return (IRawElementProviderSimple)Marshal.GetObjectForIUnknown(pointer);
            }
            finally
            {
                Marshal.Release(pointer);
            }
        }
    }

    [ComVisible(true)]
    sealed class TileProvider(Flyout card, int index) : IRawElementProviderSimple, IRawElementProviderFragment, IExpandCollapseProvider
    {
        readonly TileFacts _tile = new(card, index);

        public ProviderOptions ProviderOptions => ProviderOptions.ServerSideProvider | ProviderOptions.UseComThreading;

        public object? GetPatternProvider(int patternId) => patternId == ExpandCollapsePatternId && _tile.Expandable ? this : null;

        public object? GetPropertyValue(int propertyId) => !_tile.Valid ? null : propertyId switch
        {
            ControlTypePropertyId => ListItemControlType,
            NamePropertyId => _tile.Name,
            HelpTextPropertyId => _tile.Summary,
            IsKeyboardFocusablePropertyId => true,
            HasKeyboardFocusPropertyId => ActiveForm == card && _tile.Focused,
            IsEnabledPropertyId => true,
            AutomationIdPropertyId => $"Device{index + 1}",
            _ => null,
        };

        public IRawElementProviderSimple? HostRawElementProvider => null;

        public IRawElementProviderFragment? Navigate(NavigateDirection direction) => direction switch
        {
            NavigateDirection.Parent => card._automation,
            NavigateDirection.NextSibling when index + 1 < card._devices.Count => card.TileProviderAt(index + 1),
            NavigateDirection.PreviousSibling when index > 0 && index - 1 < card._devices.Count => card.TileProviderAt(index - 1),
            _ => null,
        };

        public int[] GetRuntimeId() => [AppendRuntimeId, index + 1];

        public UiaRect BoundingRectangle => UiaRect.From(_tile.Bounds);

        public IRawElementProviderSimple[]? GetEmbeddedFragmentRoots() => null;

        public void SetFocus()
        {
            if (!_tile.Valid) return;
            card._focused = card._devices[index].Id;
            card._keyboard = true;
            card.Redraw(Enumerable.Range(0, card._devices.Count).ToArray());
        }

        public IRawElementProviderFragmentRoot? FragmentRoot => card._automation;

        public void Expand()
        {
            if (!_tile.Expanded) _tile.Toggle();
        }

        public void Collapse()
        {
            if (_tile.Expanded) _tile.Toggle();
        }

        public int ExpandCollapseState => !_tile.Expandable ? StateLeaf : _tile.Expanded ? StateExpanded : StateCollapsed;
    }

    const int StateCollapsed = 0, StateExpanded = 1, StateLeaf = 3;
    const int AppendRuntimeId = 3;
    const int AutomationFocusChangedEventId = 20005;
    const int ExpandCollapsePatternId = 10005;
    const int ControlTypePropertyId = 30003, NamePropertyId = 30005, HasKeyboardFocusPropertyId = 30008,
        IsKeyboardFocusablePropertyId = 30009, IsEnabledPropertyId = 30010, AutomationIdPropertyId = 30011,
        HelpTextPropertyId = 30013, ExpandCollapseStatePropertyId = 30070;
    const int ListItemControlType = 50007, ListControlType = 50008;

    [Flags]
    internal enum ProviderOptions
    {
        ServerSideProvider = 0x2,
        UseComThreading = 0x20,
    }

    internal enum NavigateDirection
    {
        Parent,
        NextSibling,
        PreviousSibling,
        FirstChild,
        LastChild,
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UiaRect
    {
        public double Left, Top, Width, Height;

        public static UiaRect From(Rectangle r) => new() { Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height };
    }

    // A VARIANT holding an int, as the property-changed event takes them.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct Variant
    {
        [FieldOffset(0)] ushort _type;
        [FieldOffset(8)] int _value;

        public static Variant Int(int value) => new() { _type = 3, _value = value }; // VT_I4
    }

    [ComImport, Guid("d6dd68d1-86fd-4332-8666-9abedea2d24c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IRawElementProviderSimple
    {
        ProviderOptions ProviderOptions { get; }

        [return: MarshalAs(UnmanagedType.IUnknown)]
        object? GetPatternProvider(int patternId);

        [return: MarshalAs(UnmanagedType.Struct)]
        object? GetPropertyValue(int propertyId);

        IRawElementProviderSimple? HostRawElementProvider { get; }
    }

    [ComImport, Guid("f7063da8-8359-439c-9297-bbc5299a7d87"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IRawElementProviderFragment
    {
        IRawElementProviderFragment? Navigate(NavigateDirection direction);

        [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)]
        int[]? GetRuntimeId();

        UiaRect BoundingRectangle { get; }

        [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)]
        IRawElementProviderSimple[]? GetEmbeddedFragmentRoots();

        void SetFocus();

        IRawElementProviderFragmentRoot? FragmentRoot { get; }
    }

    [ComImport, Guid("620ce2a5-ab8f-40a9-86cb-de3c75599b58"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IRawElementProviderFragmentRoot
    {
        IRawElementProviderFragment? ElementProviderFromPoint(double x, double y);

        IRawElementProviderFragment? GetFocus();
    }

    [ComImport, Guid("d847d3a5-cab0-4a98-8c32-ecb45c59ad24"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IExpandCollapseProvider
    {
        void Expand();

        void Collapse();

        int ExpandCollapseState { get; }
    }

    [LibraryImport("uiautomationcore.dll")]
    private static partial nint UiaReturnRawElementProvider(nint window, nint wParam, nint lParam, nint provider);

    [LibraryImport("uiautomationcore.dll")]
    private static partial int UiaHostProviderFromHwnd(nint window, out nint provider);

    [LibraryImport("uiautomationcore.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UiaClientsAreListening();

    [LibraryImport("uiautomationcore.dll")]
    private static partial int UiaRaiseAutomationEvent(nint provider, int eventId);

    [LibraryImport("uiautomationcore.dll")]
    private static partial int UiaRaiseAutomationPropertyChangedEvent(nint provider, int propertyId, Variant oldValue, Variant newValue);
}
