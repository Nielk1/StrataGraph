using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Presentation;
using StrataGraph.Engine.Types;
using StrataGraph.Util;

namespace StrataGraph.Controls;

/// <summary>
/// A self-contained, dependency-free node editor surface: renders an <see cref="ObservableGraph"/>
/// (nodes + typed connections) with pan, zoom, node dragging and drag-to-connect. It is driven
/// entirely by the engine's observable model, so it can render any workflow.
/// </summary>
public partial class NodeCanvas : UserControl
{
    // --- node geometry (kept deterministic so connection anchors line up with the rendered pins) ---
    private const double MinNodeWidth = 200;  // a node's default size is its minimum (it can only widen)
    private const double GripWidth = 12;      // width of the right-edge resize handle (pure hit zone; no visual cost)
    private const double PinColumnWidth = 16; // column holding a pin; its centre is the connection anchor
    private const double HeaderHeight = 30;
    private const double RowHeight = 24;
    private const double PinDiameter = 12;
    private const double PinHitDiameter = 28; // generous invisible hit target (easier to grab than the 12px pin)
    private const double NodeSelBorder = 2;   // reserved selection ring — constant thickness, so it never shifts layout
    private const double NodeBodyBorder = 1;  // the visible node-body border
    private const double BodyInset = NodeSelBorder + NodeBodyBorder; // inset from a node's edge to its content
    private const double SplitGripWidth = 10; // width of the input/output divider handle
    private const double MinSplit = 0.15;     // a half's minimum share of the label space
    private const double ImageThumbRow = 96;   // the image thumbnail strip in an Image Preview node
    private const double StringThumbRow = 72;  // the read-only text strip in a String Preview node
    private const double CustomNameRow = 22;   // the user's custom-name line (above the node's type name)
    private const double WaypointDiameter = 12; // a wire's waypoint circle (double-click a wire to add one)

    // A Text Note's height is explicit and user-resizable via a bottom grip; these bound the drag.
    private const double MinNodeHeight = 96;   // header + a ~3-line comment strip (a note's default is its minimum)
    private const double MaxNodeHeight = 480;  // beyond this the comment scrolls instead of the note growing
    private const double GripHeight = 8;       // height of the bottom-edge resize handle (Text Notes)

    private static readonly Brush NormalBrush = new SolidColorBrush(Color.FromRgb(0x44, 0x52, 0x67));
    private static readonly Brush SelectedBrush = new SolidColorBrush(Color.FromRgb(0x57, 0xC9, 0xBF));
    private static readonly Brush NodeBackground = new SolidColorBrush(Color.FromRgb(0x1B, 0x24, 0x30));
    private static readonly Brush HeaderBrush = new SolidColorBrush(Color.FromRgb(0x82, 0xD4, 0xD1));
    private static readonly Brush InputPinBrush = new SolidColorBrush(Color.FromRgb(0x63, 0xD3, 0xAF));
    private static readonly Brush OutputPinBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0x9A, 0x30));
    private static readonly Brush ConnectionBrush = new SolidColorBrush(Color.FromRgb(0x93, 0xA9, 0xBF));
    private static readonly Brush WaypointBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD1, 0x66));
    private static readonly Brush CustomNameBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD1, 0x66));
    private static readonly Brush ConnectionDraggingBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x3D));
    private static readonly Brush ConnectPreviewBrush = new SolidColorBrush(Color.FromRgb(0x40, 0xC0, 0x40));
    private static readonly Brush DottedDividerBrush = new SolidColorBrush(Color.FromRgb(0x86, 0x86, 0x96));

    // Last-run status colours: a *tame* tint of the node body plus a small header dot. The node's
    // selection ring is a separate element (the outer shell's border), so the two never conflict.
    private static readonly Brush SuccessBackground = new SolidColorBrush(Color.FromRgb(0x1C, 0x39, 0x3B));
    private static readonly Brush NulledBackground = new SolidColorBrush(Color.FromRgb(0x2E, 0x3A, 0x52));
    private static readonly Brush FailedBackground = new SolidColorBrush(Color.FromRgb(0x52, 0x31, 0x31));
    private static readonly Brush SuccessDot = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
    private static readonly Brush NulledDot = new SolidColorBrush(Color.FromRgb(0x4A, 0x90, 0xD9));
    private static readonly Brush FailedDot = new SolidColorBrush(Color.FromRgb(0xE0, 0x52, 0x52));
    private static readonly Brush StatusDotIdle = new SolidColorBrush(Color.FromRgb(0x5A, 0x5A, 0x63));

    private ObservableGraph? _graph;
    private readonly Dictionary<ObservableNode, Border> _nodeVisuals = new();
    private readonly Dictionary<ObservableConnection, Path> _connectionVisuals = new();
    // The draggable circles on each wire's waypoints (double-click a wire to add one, double-click
    // a circle to remove it). The routing data lives on the engine connection; these are pure editor visuals.
    private readonly Dictionary<ObservableConnection, List<Ellipse>> _waypointDots = new();

    // pan state
    private bool _isPanning;
    private Point _panStart;
    private double _panStartX, _panStartY;

    // node drag state
    private bool _isDraggingNode;
    private ObservableNode? _dragNode;
    private Point _dragStartCanvas;
    private double _dragStartNodeX, _dragStartNodeY;

    // connect state
    private bool _isConnecting;
    private Ellipse? _connectPin;
    private ObservablePort? _connectSource;
    private ObservablePort? _connectTarget;
    private ObservableConnection? _dragConnection;
    private Path? _connectPreview;

    // Image Preview nodes: their live thumbnail <see cref="Image"/> controls, keyed by node view.
    private readonly Dictionary<ObservableNode, Image> _previewThumbs = new();

    // String Preview nodes: their read-only text strip <see cref="TextBox"/> controls, keyed by node view.
    private readonly Dictionary<ObservableNode, TextBox> _stringPreviews = new();

    // Each node's status chrome (the tintable body + its header status dot), updated on run-status changes.
    private readonly Dictionary<ObservableNode, (Border Body, Ellipse Dot)> _statusChrome = new();

    // The custom-name TextBlock per node view. Its Grid row is permanent (see BuildNodeBorder);
    // ApplyCustomName toggles the row's height between CustomNameRow and 0 as the name is
    // typed/cleared, so no row indices ever shift and the title header stays visible either way.
    private readonly Dictionary<ObservableNode, TextBlock> _customNameBlocks = new();

    // Every rendered pin (hit target), keyed by its port. Wire endpoints and drop hit-testing
    // measure against these live elements, so they can never drift from the visual tree.
    private readonly Dictionary<ObservablePort, Ellipse> _pinElements = new();

    // The VISIBLE pin circle (the coloured dot) per port, keyed by port. This is the element the user
    // actually sees; hiding an unconnected plug collapses THIS (Visibility.Collapsed removes it from
    // both layout and paint), which is what makes the circle disappear. Unlike the hit target it is
    // never detached from the tree, so the wire anchor measurement keeps working for hidden pins too.
    private readonly Dictionary<ObservablePort, Ellipse> _pinDots = new();

    // The pin-panel Canvas (the host of each pin's hit target) per port, so a hidden pin can be
    // re-attached when its node's HideUnconnectedPorts option is turned off.
    private readonly Dictionary<ObservablePort, Canvas> _pinPanels = new();

    // The hit-target ellipses of *hidden* pins (detached from the visual tree while the owning
    // node has HideUnconnectedPorts on and the pin is unconnected — see ApplyPortVisibility).
    // Kept so the wire's anchor measurement does not depend on the element being laid out:
    // Anchor() falls back to the node origin for detached pins. Covers input AND output pins.
    private readonly Dictionary<ObservablePort, Ellipse> _hiddenHits = new();

    // The Grid row a port's pin panel + label live in, keyed by port. Hiding an unconnected pin
    // collapses this row to zero height so the node actually shrinks (see ApplyPortVisibility).
    private readonly Dictionary<ObservablePort, int> _portRows = new();

    // The set of Grid row indices a node's port pins occupy (the node's own rows). ApplyPortVisibility
    // recomputes EVERY row in this set on each call from the combined visibility of all the node's
    // ports, so a row is never left collapsed by stale or partial bookkeeping (see ApplyPortVisibility).
    private readonly Dictionary<ObservableNode, HashSet<int>> _nodePortRows = new();

    // Every rendered port label, keyed by its port (needed to toggle visibility when the
    // per-node "hide unconnected plugs" option is on; see ApplyPortVisibility).
    private readonly Dictionary<ObservablePort, FrameworkElement> _portLabelElements = new();

    // Every resize grip (right-edge width handle, bottom height handle, centre divider) currently
    // in the visual tree. Whether they engage at the current zoom is checked live on each press —
    // see GripEngagement and OnResizeGripDragDelta.
    private readonly List<Thumb> _grips = new();

    /// <summary>
    /// Resolves the current image (its "image" output) for an Image Preview node. Set by the host
    /// (e.g. backed by a <c>GraphEvaluator</c> cache); null means "no images available yet".
    /// </summary>
    public Func<ObservableNode, object?>? PreviewImageResolver { get; set; }

    /// <summary>Raised when the user clicks an Image Preview node's thumbnail, asking to open the full-size view.</summary>
    public event EventHandler<ImagePreviewEventArgs>? PreviewRequested;

    /// <summary>Maps a node to the text to show in its strip (null when the node isn't string-preview-capable).</summary>
    public Func<ObservableNode, object?>? StringPreviewResolver { get; set; }

    /// <summary>Raised when the user clicks a String Preview node's text strip, asking to open the full-size view.</summary>
    public event EventHandler<StringPreviewEventArgs>? StringPreviewRequested;

    public NodeCanvas()
    {
        InitializeComponent();
        // Wires are anchored against the *rendered* pin elements, so re-anchor after each layout
        // pass (first show, window resize, any visual change) — this is what keeps the geometry honest.
        Loaded += (s, e) => ScheduleAnchorRefresh();
        SizeChanged += (s, e) => ScheduleAnchorRefresh();
        // Grip engagement is zoom-dependent; the zoom transform changes without any layout event,
        // so re-check the grip hit-targets whenever the canvas is clicked (cheap: only on press).
        PreviewMouseLeftButtonDown += (s, e) => UpdateAllGripEngagement();
    }

    /// <summary>The workflow to render. Setting it rebinds all visuals and change subscriptions.</summary>
    public static readonly DependencyProperty GraphProperty =
        DependencyProperty.Register(
            nameof(Graph), typeof(ObservableGraph), typeof(NodeCanvas),
            new PropertyMetadata(null, OnGraphChanged));

    public ObservableGraph? Graph
    {
        get => (ObservableGraph?)GetValue(GraphProperty);
        set => SetValue(GraphProperty, value);
    }

    private static void OnGraphChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var canvas = (NodeCanvas)d;
        if (e.OldValue is ObservableGraph old)
        {
            old.Nodes.CollectionChanged -= canvas.OnNodesChanged;
            old.Connections.CollectionChanged -= canvas.OnConnectionsChanged;
        }
        canvas._graph = e.NewValue as ObservableGraph;
        if (canvas._graph is not null)
        {
            canvas._graph.Nodes.CollectionChanged += canvas.OnNodesChanged;
            canvas._graph.Connections.CollectionChanged += canvas.OnConnectionsChanged;
        }
        canvas.ClearVisuals();
        if (canvas._graph is not null)
        {
            foreach (var node in canvas._graph.Nodes) canvas.AddNodeVisual(node);
            foreach (var connection in canvas._graph.Connections) canvas.AddConnectionVisual(connection);
            canvas.ScheduleAnchorRefresh();
        }
    }

    private void OnNodesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                foreach (ObservableNode node in e.NewItems!) AddNodeVisual(node);
                break;
            case NotifyCollectionChangedAction.Remove:
                foreach (ObservableNode node in e.OldItems!) RemoveNodeVisual(node);
                break;
            case NotifyCollectionChangedAction.Replace:
                if (e.OldItems is not null) foreach (ObservableNode node in e.OldItems) RemoveNodeVisual(node);
                if (e.NewItems is not null) foreach (ObservableNode node in e.NewItems) AddNodeVisual(node);
                break;
            case NotifyCollectionChangedAction.Reset:
                ClearNodeVisuals();
                if (_graph is not null) foreach (var node in _graph.Nodes) AddNodeVisual(node);
                break;
        }
        RefreshConnections();
    }

    private void OnConnectionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                foreach (ObservableConnection connection in e.NewItems!) AddConnectionVisual(connection);
                break;
            case NotifyCollectionChangedAction.Remove:
                foreach (ObservableConnection connection in e.OldItems!) RemoveConnectionVisual(connection);
                break;
            case NotifyCollectionChangedAction.Reset:
                ClearConnectionVisuals();
                if (_graph is not null) foreach (var connection in _graph.Connections) AddConnectionVisual(connection);
                break;
        }
        // A wire appearing/disappearing can change which input plugs are "unconnected" while a
        // node has HideUnconnectedPorts on — refresh every node's pin visibility (cheap).
        if (_graph is not null) foreach (var node in _graph.Nodes) ApplyPortVisibility(node);
    }

    private void ClearVisuals()
    {
        ClearNodeVisuals();
        ClearConnectionVisuals();
    }

    private void ClearNodeVisuals()
    {
        foreach (var node in _nodeVisuals.Keys) RemoveNodeVisual(node);
        nodesLayer.Children.Clear();
    }

    private void ClearConnectionVisuals()
    {
        foreach (var connection in _connectionVisuals.Keys) RemoveConnectionVisual(connection);
        connectionsLayer.Children.Clear();
    }

    private void RemoveNodeVisual(ObservableNode node)
    {
        if (!_nodeVisuals.TryGetValue(node, out var border)) return;
        node.PropertyChanged -= OnNodePropertyChanged;
        nodesLayer.Children.Remove(border);
        _nodeVisuals.Remove(node);
        _previewThumbs.Remove(node);
        _statusChrome.Remove(node);
        _customNameBlocks.Remove(node);
        // Drop this node's grips from the engagement list (they're tagged with their node).
        _grips.RemoveAll(g => ReferenceEquals(g.Tag, node));
        foreach (var port in node.Inputs) { _pinElements.Remove(port); _pinDots.Remove(port); _pinPanels.Remove(port); _hiddenHits.Remove(port); _portRows.Remove(port); }
        foreach (var port in node.Outputs) { _pinElements.Remove(port); _pinDots.Remove(port); _pinPanels.Remove(port); _hiddenHits.Remove(port); _portRows.Remove(port); }
        foreach (var port in node.Inputs.Concat(node.Outputs)) _portLabelElements.Remove(port);
        _nodePortRows.Remove(node); // the node's owned-row set goes with its visual
    }



    /// <summary>
    /// Applies a node's HideUnconnectedPorts option to its pins: when the option is on, every
    /// UNCONNECTED pin (input or output) is hidden and — only when NO pin in a given Grid row
    /// remains visible — that row is collapsed to zero height, so the node visibly shrinks (the
    /// whole plug row disappears, not just its label). A row is kept whenever at least one pin in
    /// it is connected (or the toggle is off), so a wire that still lands on a pin never dangles.
    /// Turning the option off restores every row's height and re-attaches the detached hit targets.
    /// Wire geometry follows automatically because Anchor() measures the live (or detached, via the
    /// fallback) pin elements.
    /// </summary>
    private void ApplyPortVisibility(ObservableNode node)
    {
        bool hide = node.HideUnconnectedPorts;

        // Decide each port's hidden state, then collapse a Grid row only when every port sharing it
        // is hidden. On a node with both input and output plugs the two sides SHARE a row (see
        // BuildNodeBorder), so the row must survive while any one of them is still visible.
        //
        // The row state is recomputed FROM SCRATCH every call: each of the node's own rows is set to
        // collapsed only when ALL the ports that live in it are hidden, and to full height otherwise.
        // Deriving the height from the node's complete port set (rather than folding into a dictionary
        // that is only partially updated) makes the result independent of iteration order and immune
        // to stale bookkeeping — which is what made connected pins vanish "randomly" before.
        var hiddenByRow = new Dictionary<int, bool>();
        foreach (var port in node.Inputs.Concat(node.Outputs))
        {
            bool hidden = hide && !port.IsConnected;
            SetPinHidden(port, hidden); // hides/shows the pin + label; row height set below
            if (_portRows.TryGetValue(port, out int row))
            {
                // A row stays open (height > 0) if ANY port in it is NOT hidden. Start from the first
                // port's state and AND in the rest, so the row collapses only when every port is hidden.
                hiddenByRow[row] = hiddenByRow.TryGetValue(row, out bool any) ? any && hidden : hidden;
            }
        }

        // Set EVERY row the node owns — not just the rows the loop above happened to visit. A row whose
        // ports were all hidden collapses; a row with at least one visible pin is restored to full
        // height. Recomputing the whole owned set guarantees no row is left stuck collapsed by a
        // previous, partially-updated state (the source of the "connected pin hidden" anomaly).
        foreach (int row in OwningRows(node))
        {
            hiddenByRow.TryGetValue(row, out bool allHidden);
            SetRowHeight(node, row, allHidden ? 0 : RowHeight);
        }

        // Collapsing a row shifts the connected pins below it (and the node's height), so the wire
        // geometry must be re-measured AFTER the layout pass — schedule it, don't measure stale rects.
        ScheduleAnchorRefresh();
    }

    /// <summary>
    /// The set of Grid row indices a node's port pins occupy, created on first use. Tracked per node so
    /// <see cref="ApplyPortVisibility"/> can recompute every owned row's height from scratch each call
    /// (instead of trusting a partially-updated dictionary), which is what keeps a row holding a
    /// connected pin from ever being left collapsed.
    /// </summary>
    private HashSet<int> OwningRows(ObservableNode node)
    {
        if (!_nodePortRows.TryGetValue(node, out var rows))
            _nodePortRows[node] = rows = new HashSet<int>();
        return rows;
    }

    /// <summary>
    /// Sets the height of a node content Grid's row index <paramref name="row"/> (0 collapses it).
    /// The content Grid is found deterministically via the node's pin panels: each pin-panel
    /// <see cref="Canvas"/> is a DIRECT child of the content Grid (see BuildNodeBorder), so its
    /// <see cref="FrameworkElement.Parent"/> IS the content Grid — no fragile tree walk needed.
    /// The panels (not the hit ellipses) are used for the lookup because <see cref="SetPinHidden"/>
    /// detaches a hidden pin's hit ellipse from the visual tree (its Parent becomes null), which
    /// would otherwise make the content Grid unfindable exactly when rows need collapsing.
    /// </summary>
    private void SetRowHeight(ObservableNode node, int row, double height)
    {
        Grid? content = null;
        foreach (var port in node.Inputs.Concat(node.Outputs))
            if (_pinPanels.TryGetValue(port, out var panel) && panel.Parent is Grid g) { content = g; break; }
        if (content is not null && row < content.RowDefinitions.Count)
            content.RowDefinitions[row].Height = new GridLength(height);
    }

    /// <summary>
    /// Shows or hides a single port's pin: collapses the VISIBLE pin dot (the coloured circle — the
    /// part the user actually sees), hides the hit-target ellipse (detached from the visual tree,
    /// kept in <see cref="_hiddenHits"/> for the wire-anchor fallback) and the label. The Grid row
    /// height is managed separately by <see cref="ApplyPortVisibility"/> (a row may be shared by an
    /// input and an output pin, so it only collapses when every pin in it is hidden).
    /// </summary>
    private void SetPinHidden(ObservablePort port, bool hidden)
    {
        // The visible circle: collapsing it removes it from layout AND paint (Visibility.Collapsed),
        // which is what makes an unconnected plug disappear. The hit target below is detached so it
        // can't intercept mouse input while hidden.
        if (_pinDots.TryGetValue(port, out var dot))
            dot.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;

        if (_pinElements.TryGetValue(port, out var hit))
        {
            if (hidden)
            {
                // Detach the hit target from the visual tree (kept for the anchor fallback).
                if (hit.Parent is Panel parent) parent.Children.Remove(hit);
                _hiddenHits[port] = hit;
            }
            else if (_hiddenHits.Remove(port))
            {
                // Re-attach the hit target to its pin panel Canvas.
                if (hit.Parent is null && _pinPanels.TryGetValue(port, out var panel))
                    panel.Children.Add(hit);
            }
        }

        if (_portLabelElements.TryGetValue(port, out var label))
            label.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Keeps a node's custom-name line in sync with the model: refreshes the text and toggles the
    /// row's height between CustomNameRow and 0. The row definition is permanent (see BuildNodeBorder),
    /// so this never shifts any other row index — the title header above and the port rows below stay
    /// put, and no visual rebuild is needed when the name changes.
    /// </summary>
    private void ApplyCustomName(ObservableNode node)
    {
        if (!_customNameBlocks.TryGetValue(node, out var block)) return;
        block.Text = node.CustomName ?? "";
        if (block.Parent is Grid content && content.RowDefinitions.Count > 1)
        {
            content.RowDefinitions[1].Height = new GridLength(string.IsNullOrEmpty(node.CustomName) ? 0 : CustomNameRow);
            // The row toggle shifts the port rows below it (and the node's height), so the wire geometry
            // must be re-measured AFTER the layout pass — schedule it, don't measure stale rects.
            ScheduleAnchorRefresh();
        }
    }

    private void RemoveConnectionVisual(ObservableConnection connection)
    {
        if (!_connectionVisuals.TryGetValue(connection, out var path)) return;
        connectionsLayer.Children.Remove(path);
        _connectionVisuals.Remove(connection);
        RemoveWaypointDots(connection);
    }

    /// <summary>
    /// The centre of a port, in <b>world</b> (viewport-local) coordinates — the same space the wire
    /// paths live in — measured from the actual rendered pin element when it has been laid out.
    /// Measuring against the viewport (not the control) is what keeps the wires from being pan/zoomed
    /// twice: the wire layer sits inside the transformed viewport, so anchors must be in its local space.
    /// Before first layout (fall back to the raw node origin) so early geometry stays finite.
    /// </summary>
    private Point Anchor(ObservablePort port)
    {
        if (_pinElements.TryGetValue(port, out var pin)
            && pin.ActualWidth > 0 && pin.ActualHeight > 0)
        {
            var topLeft = pin.TranslatePoint(new Point(0, 0), viewport);
            if (topLeft is { } origin)
                return new Point(origin.X + pin.ActualWidth / 2.0, origin.Y + pin.ActualHeight / 2.0);
        }
        return new Point(port.Node.X, port.Node.Y);
    }

    /// <summary>Re-anchors every rendered wire once, after the visual tree has measured and arranged.</summary>
    private void ScheduleAnchorRefresh()
    {
        Dispatcher.BeginInvoke(new Action(RefreshConnections), DispatcherPriority.Loaded);
    }

    /// <summary>Converts a point in the (untransformed) clip grid space to world/canvas space.</summary>
    private Point ToCanvas(Point p) =>
        new Point((p.X - translate.X) / scale.ScaleX, (p.Y - translate.Y) / scale.ScaleY);

    /// <summary>World-space centre of the currently visible viewport (accounts for pan + zoom).</summary>
    public Point ViewportCenter
    {
        get
        {
            if (clip is null || clip.ActualWidth <= 0 || clip.ActualHeight <= 0)
                return new Point(640, 360);   // sensible default before the first layout pass
            return ToCanvas(new Point(clip.ActualWidth / 2.0, clip.ActualHeight / 2.0));
        }
    }

    /// <summary>Resets pan/zoom to the default (scale 1, offset 0).</summary>
    public void ResetView()
    {
        scale.ScaleX = scale.ScaleY = 1;
        scale.CenterX = scale.CenterY = 0;
        translate.X = translate.Y = 0;
        RefreshConnections();
    }

    private Border AddNodeVisual(ObservableNode node)
    {
        var border = BuildNodeBorder(node);
        border.Tag = node;
        border.BorderBrush = node.IsSelected ? SelectedBrush : Brushes.Transparent;
        border.MouseLeftButtonDown += OnNodeMouseLeftButtonDown;
        border.MouseMove += OnNodeMouseMove;
        border.MouseLeftButtonUp += OnNodeMouseLeftButtonUp;
        Canvas.SetLeft(border, node.X);
        Canvas.SetTop(border, node.Y);
        node.PropertyChanged += OnNodePropertyChanged;
        _nodeVisuals[node] = border;
        nodesLayer.Children.Add(border);
        ApplyStatus(node);
        ApplyPortVisibility(node);
        ApplyCustomName(node); // collapses the custom-name row to 0 when the name is empty
        return border;
    }

    private Border BuildNodeBorder(ObservableNode node)
    {
        int maxRows = Math.Max(node.Inputs.Count, node.Outputs.Count);
        bool hasSplit = node.Inputs.Count > 0 && node.Outputs.Count > 0;
        bool showImage = IsImagePreview(node); // Image Preview nodes get a thumbnail strip under the header
        bool showString = IsStringPreview(node); // String Preview nodes get a read-only text strip under the header
        bool showText = IsTextNote(node);      // Text Notes get an editable comment strip under the header
        // The custom-name line is a FIXED row (row 1): its height is toggled between CustomNameRow and
        // 0 as the name is typed/cleared (see ApplyCustomName). Keeping the row definition always
        // present means no row-index arithmetic shifts when the name changes — and the title in the
        // header row above is therefore ALWAYS visible, whether or not a custom name is set.
        // A strip-only node (no ports, e.g. a Text note) needs no port rows at all.
        int portRows = maxRows > 0 || (!showImage && !showString && !showText) ? Math.Max(1, maxRows) : 0;
        int firstPortRow = 2 + (showImage ? 1 : 0) + (showString ? 1 : 0) + (showText ? 1 : 0);

        // Content: fixed pin columns hug the left/right edges while the star columns hold the labels
        // and absorb width changes. When a node has both inputs and outputs we insert a draggable
        // divider between the two label halves; dragging it rebalances them (star weights) without
        // changing the node's total width. The pin panels inside these columns are given a negative
        // margin (see BuildPinPanel) so each plug straddles the node's edge and the wire visibly
        // lands on it instead of disappearing behind the node body.
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PinColumnWidth) });         // input pins
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });   // input labels
        int outputLabelCol, outputPinCol;
        if (hasSplit)
        {
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SplitGripWidth) });      // divider
            outputLabelCol = 3;
            outputPinCol = 4;
        }
        else
        {
            outputLabelCol = 2;
            outputPinCol = 3;
        }
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });   // output labels
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PinColumnWidth) });         // output pins

        if (hasSplit)
        {
            double split = node.SplitRatio;
            content.ColumnDefinitions[1].Width = new GridLength(split, GridUnitType.Star);
            content.ColumnDefinitions[outputLabelCol].Width = new GridLength(1 - split, GridUnitType.Star);
        }
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        // The custom-name line is a FIXED row (row 1) that is ALWAYS present; its height is toggled
        // between CustomNameRow and 0 as the name is typed/cleared (see ApplyCustomName). Keeping
        // the row definition constant means no row-index arithmetic shifts when the name changes, and
        // the title in the header row above stays visible whether or not a custom name is set.
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CustomNameRow) });
        if (showImage)
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ImageThumbRow) });
        if (showString)
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(StringThumbRow) });
        // The comment strip is a star row: it fills whatever height the note is set to (bottom grip).
        if (showText)
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < portRows; i++)
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowHeight) });

        // The status dot shows the node's last run outcome (green / blue / red; grey until it has run).
        var statusDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = StatusDotIdle,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        var title = new TextBlock
        {
            Text = node.Title,
            Foreground = HeaderBrush,
            FontWeight = FontWeights.Bold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = node.Title
        };
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0),
            Children = { statusDot, title }
        };
        content.Children.Add(header);
        // The header (status dot + the node's type-name title) ALWAYS spans the full width, whether or
        // not a custom name is set. Without this span the header is confined to column 0 — the narrow
        // pin column — and the title gets trimmed to nothing, which is what made the title vanish when
        // no custom name was present.
        Grid.SetRow(header, 0);
        Grid.SetColumn(header, 0);
        Grid.SetColumnSpan(header, content.ColumnDefinitions.Count);

        // The custom-name line: its own row (row 1) directly above the type-name header's siblings.
        // The row definition is ALWAYS present (see above); its height is toggled between CustomNameRow
        // and 0 by ApplyCustomName as the name is typed/cleared, so no row indices ever shift.
        var customName = new TextBlock
        {
            Text = node.CustomName,
            Foreground = CustomNameBrush,
            FontWeight = FontWeights.SemiBold,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0),
            ToolTip = "Custom name (visual only — edit it in the Selected panel)"
        };
        Grid.SetRow(customName, 1);
        Grid.SetColumn(customName, 0);
        Grid.SetColumnSpan(customName, content.ColumnDefinitions.Count);
        content.Children.Add(customName);
        _customNameBlocks[node] = customName; // remembered so ApplyCustomName can toggle it live

        if (showImage)
        {
            var thumb = BuildImageThumb(node);
            Grid.SetRow(thumb, 2); // rows: header=0, custom-name=1, image thumb=2
            Grid.SetColumn(thumb, 0);
            Grid.SetColumnSpan(thumb, content.ColumnDefinitions.Count);
            content.Children.Add(thumb);
        }

        if (showString)
        {
            var strip = BuildStringStrip(node);
            Grid.SetRow(strip, 2 + (showImage ? 1 : 0));
            Grid.SetColumn(strip, 0);
            Grid.SetColumnSpan(strip, content.ColumnDefinitions.Count);
            content.Children.Add(strip);
        }

        if (showText)
        {
            var box = BuildTextStrip(node);
            Grid.SetRow(box, 2 + (showImage ? 1 : 0) + (showString ? 1 : 0));
            Grid.SetColumn(box, 0);
            Grid.SetColumnSpan(box, content.ColumnDefinitions.Count);
            content.Children.Add(box);
        }

        foreach (var port in node.Inputs)
        {
            int row = firstPortRow + port.Index;
            _portRows[port] = row; // remembered so hiding the pin can collapse this row
            OwningRows(node).Add(row); // the node's own row set — fully recomputed on every ApplyPortVisibility
            var pin = BuildPinPanel(port, InputPinBrush);
            Grid.SetRow(pin, row);
            Grid.SetColumn(pin, 0);
            content.Children.Add(pin);

            var label = BuildPortLabel(port, HorizontalAlignment.Left, new Thickness(8, 0, 0, 0));
            Grid.SetRow(label, row);
            Grid.SetColumn(label, 1);
            content.Children.Add(label);
            _portLabelElements[port] = label;
        }

        foreach (var port in node.Outputs)
        {
            int row = firstPortRow + port.Index;
            _portRows[port] = row; // remembered so hiding the pin can collapse this row
            OwningRows(node).Add(row); // the node's own row set — fully recomputed on every ApplyPortVisibility
            var label = BuildPortLabel(port, HorizontalAlignment.Right, new Thickness(0, 0, 8, 0));
            Grid.SetRow(label, row);
            Grid.SetColumn(label, outputLabelCol);
            content.Children.Add(label);

            var pin = BuildPinPanel(port, OutputPinBrush);
            Grid.SetRow(pin, row);
            Grid.SetColumn(pin, outputPinCol);
            content.Children.Add(pin);
            _portLabelElements[port] = label;
        }

        // The centre divider (only when the node has both halves): a draggable grip that rebalances
        // the input/output label columns without changing the node's total width.
        if (hasSplit)
        {
            var divider = new Thumb
            {
                Width = SplitGripWidth,
                Cursor = Cursors.SizeWE,
                Tag = node,
                ToolTip = "Drag to rebalance the input / output halves",
                Template = DottedDividerTemplate(),
            };
            divider.DragDelta += (s, ev) => OnSplitDragDelta(node, content, ev);
            UpdateGripEngagement(divider, Cursors.SizeWE);
            _grips.Add(divider);
            Grid.SetColumn(divider, 2);
            Grid.SetRow(divider, firstPortRow);
            Grid.SetRowSpan(divider, portRows);
            content.Children.Add(divider);
        }

        // Outer: the content plus the right-edge resize grip. The grip's COLUMN is zero-width so the
        // content layout stays symmetric (input and output pins straddle their edges identically); the
        // grip element itself is GripWidth wide and overflows that cell to the LEFT (negative left
        // margin) so it lies exactly on the node's edge as a pure hit zone. A zero-width cell would
        // otherwise collapse the grip to a 0×0 arrange rect and make it un-hit-testable, so its width is
        // fixed and only the margin pulls it onto the edge. It is added BEFORE the content, so the pin
        // panels render on top of it and always win a press — the grip only catches presses on the bare
        // edge between pins.
        var outer = new Grid();
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });

        var grip = new Thumb
        {
            Width = GripWidth,
            Margin = new Thickness(-GripWidth, 0, 0, 0), // overflow the zero-width cell onto the node's edge
            Cursor = Cursors.SizeWE,
            Background = Brushes.Transparent, // hit-testable even if the theme strips the template
            Tag = node,
            ToolTip = "Drag to resize width",
            Template = InvisibleGripTemplate(),
        };
        grip.DragDelta += OnResizeGripDragDelta;
        UpdateGripEngagement(grip, Cursors.SizeWE);
        _grips.Add(grip);
        Grid.SetColumn(grip, 1);
        outer.Children.Add(grip);

        Grid.SetColumn(content, 0);
        outer.Children.Add(content);

        // Content-box selection: the outer "shell" reserves a constant-thickness ring (so the node's
        // content never shifts when selected — only the ring's colour changes); the inner "body"
        // carries the node's background and a fixed thin border.
        var body = new Border
        {
            Background = NodeBackground,
            BorderBrush = NormalBrush,
            BorderThickness = new Thickness(NodeBodyBorder),
            CornerRadius = new CornerRadius(5),
        };
        // The grip lives inside the body, so the body's corner radius would clip it away. A transparent
        // host frame between the two keeps the grip hit-testable and lets it overflow the rounded corner
        // (hit-testing ignores the corner clipping). The body still carries all the node-drag handlers
        // and paints its border on top of the grip, so nothing visible is affected.
        var nodeHost = new Border
        {
            Background = Brushes.Transparent,
            Child = outer,
        };
        body.Child = nodeHost;
        _statusChrome[node] = (body, statusDot);

        // Text Notes are height-resizable: a thin bottom-edge grip below the body, with the comment
        // strip (a star row) filling whatever height the note is set to.
        UIElement shellChild = body;
        if (showText)
        {
            var heightOuter = new Grid();
            heightOuter.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            heightOuter.RowDefinitions.Add(new RowDefinition { Height = new GridLength(GripHeight) });
            Grid.SetRow(body, 0);
            heightOuter.Children.Add(body);

            var hGrip = new Thumb
            {
                Height = GripHeight,
                Cursor = Cursors.SizeNS,
                Tag = node,
                ToolTip = "Drag to resize height",
                Template = DottedDividerTemplate(),
            };
            hGrip.DragDelta += OnHeightGripDragDelta;
            UpdateGripEngagement(hGrip, Cursors.SizeNS);
            _grips.Add(hGrip);
            Grid.SetRow(hGrip, 1);
            heightOuter.Children.Add(hGrip);
            shellChild = heightOuter;
        }

        var shell = new Border
        {
            Width = node.Width,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,  // becomes SelectedBrush when selected (thickness stays constant)
            BorderThickness = new Thickness(NodeSelBorder),
            CornerRadius = new CornerRadius(7),
            Child = shellChild,
            Cursor = Cursors.Hand
        };
        if (showText)
            shell.Height = node.Height;   // only Text Notes use the height (their comment strip fills it)
        return shell;
    }

    // ── Image preview (the "image.preview" node) ───────────────────────────

    /// <summary>True when this node type opts into an on-canvas image preview (it carries the thumbnail).</summary>
    private static bool IsImagePreview(ObservableNode node) => node.Node.Type is IImagePreviewNodeType;

    /// <summary>True when this node is a Text note: a passive comment box with no ports, never coloured by a run.</summary>
    private static bool IsTextNote(ObservableNode node) => node.Node is TextNode;

    /// <summary>True when this node type opts into an on-canvas string preview (it carries the text strip).</summary>
    private static bool IsStringPreview(ObservableNode node) => node.Node.Type is IStringPreviewNodeType;

    /// <summary>The thumbnail strip of an Image Preview node: click it to open the full-size preview.</summary>
    private Border BuildImageThumb(ObservableNode node)
    {
        var image = new Image
        {
            Stretch = Stretch.Uniform,
            Margin = new Thickness(2),
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor); // inspect true pixels

        var box = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x11, 0x1A, 0x25)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x44, 0x52, 0x67)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(8, 4, 8, 4),
            Height = ImageThumbRow - 10,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = "Click to open the full-size preview",
            Child = image,
        };
        box.PreviewMouseLeftButtonDown += (s, e) =>
        {
            e.Handled = true; // a click on the strip is a button press, not a node drag/select
            RequestImagePreview(node);
        };
        _previewThumbs[node] = image;
        return box;
    }

    /// <summary>The read-only text strip of a String Preview node: the current text; click it to open the full-size view.</summary>
    private Border BuildStringStrip(ObservableNode node)
    {
        var text = new TextBox
        {
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = new SolidColorBrush(Color.FromRgb(0x11, 0x1A, 0x25)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Padding = new Thickness(6, 4, 6, 4),
        };

        var box = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x11, 0x1A, 0x25)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x44, 0x52, 0x67)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(8, 4, 8, 4),
            Height = StringThumbRow - 10,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = "Click to open the full-size preview",
            Child = text,
        };
        box.PreviewMouseLeftButtonDown += (s, e) =>
        {
            e.Handled = true; // a click on the strip is a button press, not a node drag/select
            RequestStringPreview(node);
        };
        _stringPreviews[node] = text;
        return box;
    }

    /// <summary>The editable comment strip of a Text Note: a multi-line box, saved with the workflow.</summary>
    private TextBox BuildTextStrip(ObservableNode node)
    {
        var textNode = (TextNode)node.Node;
        var box = new TextBox
        {
            Text = textNode.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Color.FromRgb(0x11, 0x1A, 0x25)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x44, 0x52, 0x67)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(8, 4, 8, 4),
            IsReadOnlyCaretVisible = true,
            ToolTip = "Comment text — saved with the workflow",
        };
        box.TextChanged += (s, e) => textNode.Text = ((TextBox)s).Text;
        // A wheel over the (non-scrolling) padding must not bubble up and zoom the canvas.
        box.MouseWheel += (s, e) => e.Handled = true;
        return box;
    }

    /// <summary>Applies a node's last-run outcome to its chrome: a tame background tint plus the header dot.</summary>
    private void ApplyStatus(ObservableNode node)
    {
        if (!_statusChrome.TryGetValue(node, out var chrome)) return;
        chrome.Body.Background = node.Status switch
        {
            NodeStatus.Success => SuccessBackground,
            NodeStatus.Nulled => NulledBackground,
            NodeStatus.Failed => FailedBackground,
            _ => NodeBackground,
        };
        chrome.Dot.Fill = node.Status switch
        {
            NodeStatus.Success => SuccessDot,
            NodeStatus.Nulled => NulledDot,
            NodeStatus.Failed => FailedDot,
            _ => StatusDotIdle,
        };
    }

    /// <summary>Re-reads each preview node's current value into its on-canvas strip (call after a run).</summary>
    public void RefreshPreviews()
    {
        foreach (var pair in _previewThumbs)
            UpdateThumb(pair.Key, pair.Value);
        foreach (var pair in _stringPreviews)
            UpdateString(pair.Key, pair.Value);
    }

    private void UpdateThumb(ObservableNode node, Image image)
    {
        var map = PreviewImageResolver?.Invoke(node) as ImageMap8;
        image.Source = map is null ? null : Imaging.ToBitmapSource(map);
    }

    private void UpdateString(ObservableNode node, TextBox box)
    {
        box.Text = StringPreviewResolver?.Invoke(node) as string ?? string.Empty;
    }

    private void RequestImagePreview(ObservableNode node)
    {
        var map = PreviewImageResolver?.Invoke(node) as ImageMap8;
        PreviewRequested?.Invoke(this, new ImagePreviewEventArgs(node, map));
    }

    private void RequestStringPreview(ObservableNode node)
    {
        var text = StringPreviewResolver?.Invoke(node) as string;
        StringPreviewRequested?.Invoke(this, new StringPreviewEventArgs(node, text));
    }

    private Canvas BuildPinPanel(ObservablePort port, Brush brush)
    {
        // A generous invisible hit target (easy to grab) with the visible pin centred on top.
        // The hit ellipse carries the mouse interactions; the visible pin does not intercept hit-testing.
        var content = new Canvas { Width = PinHitDiameter, Height = PinHitDiameter };

        var hit = new Ellipse
        {
            Width = PinHitDiameter,
            Height = PinHitDiameter,
            Fill = new SolidColorBrush(Colors.Transparent),
            Tag = port,
            Cursor = Cursors.Hand
        };
        hit.MouseLeftButtonDown += OnPinMouseDown;
        hit.MouseMove += OnPinMouseMove;
        hit.MouseLeftButtonUp += OnPinMouseUp;
        content.Children.Add(hit);
        _pinElements[port] = hit;
        _pinPanels[port] = content;

        var pin = new Ellipse
        {
            Width = PinDiameter,
            Height = PinDiameter,
            Fill = brush,
            Stroke = Brushes.Black,
            StrokeThickness = 1,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(pin, (PinHitDiameter - PinDiameter) / 2.0);
        Canvas.SetTop(pin, (PinHitDiameter - PinDiameter) / 2.0);
        content.Children.Add(pin);
        _pinDots[port] = pin; // tracked so HideUnconnectedPorts can collapse the visible circle

        // Straddle the node edge: the pin's centre sits exactly on the node's boundary, so the circle
        // sticks halfway out and the wire (whose endpoint is the pin's centre) visibly meets the plug
        // instead of disappearing behind the node body. The shift is derived from the same constants
        // that place the content grid, and because Anchor() measures these real elements, the wire
        // endpoints / drop hit-tests / drag preview all follow automatically. The grip's column is
        // zero-width (see BuildNodeChrome), so inputs and outputs straddle symmetrically.
        double edgeShift = -(BodyInset + PinHitDiameter / 2.0);
        content.HorizontalAlignment = port.IsInput ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        content.VerticalAlignment = VerticalAlignment.Center;
        content.Margin = port.IsInput
            ? new Thickness(edgeShift, 0, 0, 0)
            : new Thickness(0, 0, edgeShift, 0);
        return content;
    }

    private static FrameworkElement BuildPortLabel(ObservablePort port, HorizontalAlignment alignment, Thickness margin)
    {
        var muted = new SolidColorBrush(Color.FromRgb(0x93, 0xA9, 0xBF));
        var tip = $"{port.Name} : {port.DisplayType}";
        var name = new TextBlock
        {
            Text = port.Name,
            Foreground = Brushes.White,
            MaxWidth = 140,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = tip
        };
        var type = new TextBlock
        {
            Text = port.DisplayType,
            Foreground = muted,
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            ToolTip = tip
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = margin,
            Children = { name, type }
        };
    }

    /// <summary>
    /// A completely invisible grip: a transparent hit target so the strip is still grabbable
    /// (and shows the SizeWE cursor) without painting anything. The app merges MahApps.Metro theme
    /// dictionaries app-wide, which restyle the default Thumb — so an explicit template is REQUIRED
    /// for the grip to be hit-testable at all. Used for the node's right-edge resize handle, which
    /// lives exactly on the node's border where the output pins straddle the edge.
    /// </summary>
    private static ControlTemplate InvisibleGripTemplate()
    {
        var hit = new FrameworkElementFactory(typeof(Rectangle));
        hit.SetValue(Rectangle.FillProperty, Brushes.Transparent);
        hit.SetValue(Rectangle.StretchProperty, Stretch.Fill);
        return new ControlTemplate(typeof(Thumb)) { VisualTree = hit };
    }

    /// <summary>A dotted vertical line used as the node's input/output divider handle.</summary>
    private static ControlTemplate DottedDividerTemplate()
    {
        var grid = new FrameworkElementFactory(typeof(Grid));

        // A full-width, transparent hit target so the whole grip strip is grabbable and shows the
        // SizeWE cursor. The dotted line itself is only ~1px wide, which on its own would be nearly
        // impossible to click — a control is only hit-testable where it actually renders something.
        var hit = new FrameworkElementFactory(typeof(Rectangle));
        hit.SetValue(Rectangle.FillProperty, Brushes.Transparent);
        hit.SetValue(Rectangle.StretchProperty, Stretch.Fill);
        grid.AppendChild(hit);

        // The visible dotted line, centred in the strip (visual only).
        var line = new FrameworkElementFactory(typeof(Rectangle));
        line.SetValue(Rectangle.WidthProperty, 1.0);
        line.SetValue(Rectangle.StrokeProperty, DottedDividerBrush);
        line.SetValue(Rectangle.StrokeThicknessProperty, 1.5);
        line.SetValue(Rectangle.StrokeDashArrayProperty, new DoubleCollection { 0.5, 4 }); // near-zero dash + round caps = dots
        line.SetValue(Rectangle.StrokeStartLineCapProperty, PenLineCap.Round);
        line.SetValue(Rectangle.StrokeEndLineCapProperty, PenLineCap.Round);
        line.SetValue(Rectangle.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        line.SetValue(Rectangle.VerticalAlignmentProperty, VerticalAlignment.Stretch);
        line.SetValue(Rectangle.MarginProperty, new Thickness(0, 4, 0, 4));
        line.SetValue(Rectangle.FillProperty, Brushes.Transparent);
        grid.AppendChild(line);

        return new ControlTemplate(typeof(Thumb)) { VisualTree = grid };
    }

    private Path AddConnectionVisual(ObservableConnection connection)
    {
        var path = new Path
        {
            Stroke = ConnectionBrush,
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Tag = connection
        };
        path.MouseLeftButtonDown += OnConnectionMouseDown;
        UpdateConnectionPath(path, connection);
        _connectionVisuals[connection] = path;
        connectionsLayer.Children.Add(path);
        EnsureWaypointDots(connection);
        return path;
    }

    /// <summary>
    /// The bezier handle length for one wire leg: half of that leg's own horizontal span (floored),
    /// so each leg's curviness is localised to its own length instead of the whole wire's end-to-end
    /// distance. A short leg between two close waypoints gets a tight curve; a long leg gets a wide one.
    /// </summary>
    private static double LegHandleDx(Point a, Point b) => Math.Max(40, Math.Abs(b.X - a.X) * 0.5);

    private void UpdateConnectionPath(Path path, ObservableConnection connection)
    {
        var s = Anchor(connection.Source);
        var t = Anchor(connection.Target);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(s, isFilled: false, isClosed: false);
            var pts = connection.Waypoints;
            if (pts.Count == 0)
            {
                // The plain two-plug curve.
                double dx = LegHandleDx(s, t);
                ctx.BezierTo(new Point(s.X + dx, s.Y), new Point(t.X - dx, t.Y), t, isStroked: true, isSmoothJoin: false);
            }
            else
            {
                // Route through the wire's waypoints: a cubic curve per leg, control handles aimed
                // at the neighbouring point. Each leg's handle length is localised to that leg's
                // own end-to-end span (LegHandleDx), so short legs between close waypoints stay
                // tight instead of inheriting the whole wire's overshoot. The first/last legs keep
                // the plug's horizontal exit.
                var prev = s;
                foreach (var (x, y) in pts)
                {
                    var target = new Point(x, y);
                    // This leg's own handle length, from its two endpoints.
                    double dx = LegHandleDx(prev, target);
                    ctx.BezierTo(new Point(prev.X + dx, prev.Y), new Point(target.X - dx, target.Y), target, isStroked: true, isSmoothJoin: false);
                    prev = target;
                }
                // Final leg into the target plug.
                double dxEnd = LegHandleDx(prev, t);
                ctx.BezierTo(new Point(prev.X + dxEnd, prev.Y), new Point(t.X - dxEnd, t.Y), t, isStroked: true, isSmoothJoin: false);
            }
        }
        geo.Freeze();
        path.Data = geo;
        EnsureWaypointDots(connection);
    }

    // ---------- wire waypoints (double-click a wire to add, double-click a circle to remove) ----------

    /// <summary>
    /// Keeps the wire's waypoint circles in sync with its routing points: one draggable circle per
    /// waypoint. Double-clicking a wire adds a waypoint (and thus a circle); double-clicking a circle
    /// removes it. The circles are pure editor visuals — the routing data lives on the engine
    /// <see cref="Connection"/> itself, so a workflow saved without waypoint support still loads.
    /// </summary>
    private void EnsureWaypointDots(ObservableConnection connection)
    {
        if (!_connectionVisuals.ContainsKey(connection)) return;
        if (!_waypointDots.TryGetValue(connection, out var dots))
        {
            dots = new List<Ellipse>();
            _waypointDots[connection] = dots;
        }

        // Add the missing circles (one per waypoint).
        while (dots.Count < connection.Waypoints.Count)
        {
            var dot = new Ellipse
            {
                Width = WaypointDiameter,
                Height = WaypointDiameter,
                Fill = WaypointBrush,
                Stroke = Brushes.Black,
                StrokeThickness = 1,
                Cursor = Cursors.SizeAll,
                Tag = connection,
            };
            dot.MouseLeftButtonDown += OnWaypointMouseDown;
            dots.Add(dot);
            connectionsLayer.Children.Add(dot);
        }

        // Remove the surplus circles (a waypoint was removed from the MIDDLE of the list — drop one
        // circle; the insertions/removals that change the count keep the two lists index-synced,
        // so dot i always sits on Waypoints[i]).
        while (dots.Count > connection.Waypoints.Count)
        {
            var last = dots[^1];
            dots.RemoveAt(dots.Count - 1);
            connectionsLayer.Children.Remove(last);
        }

        // Position each circle at its waypoint (the connections layer is in world/canvas space).
        for (int i = 0; i < dots.Count; i++)
        {
            var (x, y) = connection.Waypoints[i];
            Canvas.SetLeft(dots[i], x - WaypointDiameter / 2.0);
            Canvas.SetTop(dots[i], y - WaypointDiameter / 2.0);
        }
    }

    /// <summary>Drops a wire's waypoint circles (when its connection is removed).</summary>
    private void RemoveWaypointDots(ObservableConnection connection)
    {
        if (!_waypointDots.Remove(connection, out var dots)) return;
        foreach (var dot in dots) connectionsLayer.Children.Remove(dot);
    }

    /// <summary>
    /// Inserts a new routing point at the wire's spatially correct position: between the two chain
    /// points the double-click is nearest. The chain is source-anchor → waypoints → target-anchor,
    /// so the wire's far ends (the two plug anchors) bound the end segments even though they aren't
    /// "real" mid-pins — a click near either end lands the new pin on that end segment instead of
    /// jamming it beside whichever mid-pin happens to be closest in a straight line.
    /// </summary>
    private void InsertWaypoint(ObservableConnection connection, Point world)
    {
        var pts = connection.Waypoints;

        // The routing chain: the source anchor, the waypoints in order, then the target anchor.
        var chain = new List<Point>(pts.Count + 2) { Anchor(connection.Source) };
        foreach (var (x, y) in pts) chain.Add(new Point(x, y));
        chain.Add(Anchor(connection.Target));

        // Find the chain segment nearest the click (plain 2D point-to-segment distance). Segment i
        // runs between chain[i] and chain[i+1], and the new waypoint belongs between them — i.e.
        // at Waypoints index i (chain[i+1] is Waypoints[i]; the last segment appends at the end).
        int bestSeg = 0;
        double bestDistSq = double.MaxValue;
        for (int i = 0; i + 1 < chain.Count; i++)
        {
            double d = DistanceToSegmentSq(world, chain[i], chain[i + 1]);
            if (d < bestDistSq) { bestDistSq = d; bestSeg = i; }
        }

        pts.Insert(bestSeg, (world.X, world.Y));

        // Keep the circle list index-synced with the routing data (dot i sits on Waypoints[i]).
        if (_waypointDots.TryGetValue(connection, out var dots))
        {
            var dot = new Ellipse
            {
                Width = WaypointDiameter,
                Height = WaypointDiameter,
                Fill = WaypointBrush,
                Stroke = Brushes.Black,
                StrokeThickness = 1,
                Cursor = Cursors.SizeAll,
                Tag = connection,
            };
            dot.MouseLeftButtonDown += OnWaypointMouseDown;
            dots.Insert(bestSeg, dot);
            connectionsLayer.Children.Add(dot);
        }
        // RefreshConnections (via EnsureWaypointDots) then positions every circle on its waypoint.
    }

    /// <summary>Squared distance from a point to the segment a–b (plain 2D, canvas space).</summary>
    private static double DistanceToSegmentSq(Point p, Point a, Point b)
    {
        double vx = b.X - a.X, vy = b.Y - a.Y;   // segment direction
        double wx = p.X - a.X, wy = p.Y - a.Y;   // a → p
        double lenSq = vx * vx + vy * vy;
        // Project p onto the segment, clamped to its ends (a degenerate segment returns distance to a).
        double t = lenSq > 0 ? Math.Clamp((wx * vx + wy * vy) / lenSq, 0, 1) : 0;
        double cx = a.X + t * vx, cy = a.Y + t * vy;
        double dx = p.X - cx, dy = p.Y - cy;
        return dx * dx + dy * dy;
    }

    /// <summary>
    /// A wire's waypoint circle: draggable (moves the wire's routing point), double-click removes it.
    /// The circle is a pure editor affordance — the routing data lives on the engine connection itself.
    /// </summary>
    private void OnWaypointMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Ellipse dot || dot.Tag is not ObservableConnection connection || _graph is null) return;
        e.Handled = true;
        _graph.SelectedConnection = connection;
        _graph.SelectedNode = null;

        // Double-click the circle removes that waypoint (the wire re-routes without it).
        if (e.ClickCount == 2)
        {
            RemoveWaypoint(connection, dot);
            return;
        }

        // The circle being dragged moves the routing point it sits on. The dot list is kept
        // index-synced with the waypoint list (dot i sits on Waypoints[i] — see InsertWaypoint /
        // EnsureWaypointDots), so dragging a middle circle moves that middle waypoint. The index is
        // re-resolved on every move so a concurrent removal (double-click) can't leave it stale.
        var capture = sender as UIElement;
        capture?.CaptureMouse();
        void OnMove(object s, MouseEventArgs me)
        {
            var world = ToCanvas(e.GetPosition(clip));
            int index = _waypointDots.TryGetValue(connection, out var dots) ? dots.IndexOf(dot) : -1;
            if (index >= 0 && index < connection.Waypoints.Count)
            {
                connection.Waypoints[index] = (world.X, world.Y);
                RefreshConnections();
            }
        }
        void OnUp(object s, MouseButtonEventArgs me)
        {
            capture!.ReleaseMouseCapture();
            capture.MouseMove -= OnMove;
            capture.MouseLeftButtonUp -= OnUp;
        }
        capture!.MouseMove += OnMove;
        capture.MouseLeftButtonUp += OnUp;
    }

    /// <summary>Removes a waypoint circle's routing point (double-click on the circle); re-routes the wire.</summary>
    private void RemoveWaypoint(ObservableConnection connection, Ellipse dot)
    {
        // The dot list is index-synced with the waypoint list — remove the point under the
        // clicked circle and its circle together.
        int index = _waypointDots.TryGetValue(connection, out var dots) ? dots.IndexOf(dot) : -1;
        if (index < 0 || index >= connection.Waypoints.Count) return;
        connection.Waypoints.RemoveAt(index);
        dots.RemoveAt(index);
        connectionsLayer.Children.Remove(dot);
        RefreshConnections(); // re-route the wire immediately (the drag closure re-resolves its index on the next move)
    }

    private void RefreshConnections()
    {
        foreach (var kv in _connectionVisuals)
            UpdateConnectionPath(kv.Value, kv.Key);
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ObservableNode node || !_nodeVisuals.TryGetValue(node, out var border)) return;
        if (!Dispatcher.CheckAccess())
        {
            // Run-status changes can arrive on a worker thread (node computation runs via Task.Run).
            Dispatcher.BeginInvoke(new Action(() => OnNodePropertyChanged(sender, e)));
            return;
        }
        if (e.PropertyName is nameof(ObservableNode.X) or nameof(ObservableNode.Y))
        {
            Canvas.SetLeft(border, node.X);
            Canvas.SetTop(border, node.Y);
            RefreshConnections();
        }
        else if (e.PropertyName == nameof(ObservableNode.IsSelected))
        {
            // Colour only — the shell ring keeps a constant thickness, so the node's content never shifts.
            border.BorderBrush = node.IsSelected ? SelectedBrush : Brushes.Transparent;
        }
        else if (e.PropertyName == nameof(ObservableNode.Width))
        {
            border.Width = node.Width;
            RefreshConnections();
        }
        else if (e.PropertyName == nameof(ObservableNode.Height))
        {
            border.Height = node.Height;
        }
        else if (e.PropertyName is nameof(ObservableNode.Status) or nameof(ObservableNode.StatusMessage))
        {
            // Colour only — the selection ring (the shell's border) is a separate element, so they never conflict.
            ApplyStatus(node);
            border.ToolTip = node.StatusMessage; // surface the failure / soft-failure detail, if any
        }
        else if (e.PropertyName == nameof(ObservableNode.HideUnconnectedPorts))
        {
            ApplyPortVisibility(node);
        }
        else if (e.PropertyName == nameof(ObservableNode.CustomName))
        {
            // The custom-name row is permanent (its height toggles 0 <-> CustomNameRow), so no rebuild
            // is needed: refresh the text and collapse/expand the row in place.
            ApplyCustomName(node);
        }
    }

    // ---------- pan & zoom ----------

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        double factor = e.Delta > 0 ? 1.1 : 1.0 / 1.1;
        double newScale = Math.Clamp(scale.ScaleX * factor, 0.1, 4.0);
        double actual = newScale / scale.ScaleX;
        var mouse = e.GetPosition(clip);
        translate.X = mouse.X - (mouse.X - translate.X) * actual;
        translate.Y = mouse.Y - (mouse.Y - translate.Y) * actual;
        scale.ScaleX = scale.ScaleY = newScale;
        scale.CenterX = scale.CenterY = 0;
        RefreshConnections();
    }

    private void OnBackgroundMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_graph is not null) _graph.SelectedNode = null;
        _isPanning = true;
        _panStart = e.GetPosition(clip);
        _panStartX = translate.X;
        _panStartY = translate.Y;
        clip.CaptureMouse();
    }

    private void OnBackgroundMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;
        var p = e.GetPosition(clip);
        translate.X = _panStartX + (p.X - _panStart.X);
        translate.Y = _panStartY + (p.Y - _panStart.Y);
        RefreshConnections();
    }

    private void OnBackgroundMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        try { clip.ReleaseMouseCapture(); } catch { /* ignore */ }
    }

    // ---------- node dragging ----------

    private void OnNodeMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border border || border.Tag is not ObservableNode node) return;
        if (IsNodeGrip(e.OriginalSource)) return;   // pressing a node grip (resize or divider); don't move the node
        e.Handled = true;
        if (_graph is not null) _graph.SelectedNode = node;
        _isDraggingNode = true;
        _dragNode = node;
        _dragStartCanvas = ToCanvas(e.GetPosition(clip));
        _dragStartNodeX = node.X;
        _dragStartNodeY = node.Y;
        border.CaptureMouse();
    }

    private void OnNodeMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingNode || _dragNode is null || sender is not Border) return;
        var c = ToCanvas(e.GetPosition(clip));
        _dragNode.X = _dragStartNodeX + (c.X - _dragStartCanvas.X);
        _dragNode.Y = _dragStartNodeY + (c.Y - _dragStartCanvas.Y);
    }

    private void OnNodeMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border border)
        {
            try { border.ReleaseMouseCapture(); } catch { /* ignore */ }
        }
        _isDraggingNode = false;
        _dragNode = null;
        e.Handled = true;
    }

    // ---------- node resizing ----------

    /// <summary>
    /// Whether a resize grip should engage at the current zoom: always at/above the policy's zoom
    /// floor, or when the grip's on-screen area is big enough to see and aim at. The grip's own
    /// hit-target width/height is the "area being resized" for this check (it scales with the canvas
    /// transform, so it also carries the system DPI).
    /// </summary>
    private bool IsGripEngaged(Thumb grip)
    {
        double s = scale.ScaleX; // uniform: both axes scale together (see OnMouseWheel)
        double screenPx = GripEngagement.GripScreenPixels(s, Math.Max(grip.Width, grip.Height));
        return GripEngagement.AllowsResize(s, screenPx);
    }

    /// <summary>
    /// Engages or disengages a single grip's hit target: when disengaged the grip stops accepting
    /// presses entirely (IsHitTestVisible=false) and reverts to the node's drag cursor, so the
    /// press falls through to the node body and drags the node instead.
    /// </summary>
    private void UpdateGripEngagement(Thumb grip, Cursor engagedCursor)
    {
        bool engaged = IsGripEngaged(grip);
        grip.IsHitTestVisible = engaged;
        grip.Cursor = engaged ? engagedCursor : Cursors.Hand; // Hand matches the node-body drag cursor
    }

    /// <summary>Re-checks every grip's hit target (after a zoom change).</summary>
    private void UpdateAllGripEngagement()
    {
        foreach (var grip in _grips) UpdateGripEngagement(grip, Cursors.SizeWE);
    }

    /// <summary>Widens/narrows a node via its right-edge grip, floored at its default (minimum) width.</summary>
    private void OnResizeGripDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb grip || grip.Tag is not ObservableNode node) return;
        if (!IsGripEngaged(grip)) return; // zoomed out too far: this press should drag the node, not resize
        double delta = e.HorizontalChange / scale.ScaleX;
        node.Width = Math.Max(MinNodeWidth, node.Width + delta);
    }

    /// <summary>Grows/shrinks a Text Note via its bottom grip; its comment strip fills the new height.</summary>
    private void OnHeightGripDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb grip || grip.Tag is not ObservableNode node) return;
        if (!IsGripEngaged(grip)) return;
        double delta = e.VerticalChange / scale.ScaleY;
        node.Height = Math.Clamp(node.Height + delta, MinNodeHeight, MaxNodeHeight);
    }

    /// <summary>Rebalances a node's input/output halves via its centre divider, keeping total width fixed.</summary>
    private void OnSplitDragDelta(ObservableNode node, Grid content, DragDeltaEventArgs e)
    {
        // The two star (label) columns share the node width minus the fixed columns and the insets.
        double flexWidth = node.Width - 2 * BodyInset - 2 * PinColumnWidth - SplitGripWidth;
        if (flexWidth <= 0) return;
        double delta = e.HorizontalChange / scale.ScaleX;
        double newSplit = Math.Clamp(node.SplitRatio + delta / flexWidth, MinSplit, 1 - MinSplit);
        node.SplitRatio = newSplit;
        content.ColumnDefinitions[1].Width = new GridLength(newSplit, GridUnitType.Star);
        content.ColumnDefinitions[3].Width = new GridLength(1 - newSplit, GridUnitType.Star);
    }

    /// <summary>True when the mouse press started on a node grip — the resize handle or the input/output divider.</summary>
    private static bool IsNodeGrip(object? source)
    {
        var el = source as DependencyObject;
        while (el is not null)
        {
            if (el is Thumb thumb && thumb.Tag is ObservableNode) return true;
            el = VisualTreeHelper.GetParent(el);
        }
        return false;
    }

    // ---------- drag to connect ----------

    private void OnPinMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Ellipse pin || pin.Tag is not ObservablePort port) return;
        e.Handled = true;

        if (port.IsInput)
        {
            if (_graph is not null) _graph.SelectedNode = port.Node;
            ObservableConnection? conn = null;
            if (_graph is not null)
                foreach (var c in _graph.Connections)
                    if (ReferenceEquals(c.Target, port)) { conn = c; break; }
            _connectTarget = port;                       // the input this drag is aimed at
            if (conn is not null)
            {
                // Moving an existing wire from its input end: re-attach it onto another input (or erase it).
                _connectSource = conn.Source;            // its source output — the anchor and re-attach point
                _dragConnection = conn;
                if (_connectionVisuals.TryGetValue(conn, out var dragVisual))
                    dragVisual.Stroke = ConnectionDraggingBrush;   // flag the existing wire we're moving
            }
            // else: a fresh connection from an (unconnected) input end — the source output is chosen by where
            // the drag is dropped, so a wire can be drawn in either direction.
        }
        else
        {
            _connectSource = port;                    // dragging an output makes a new connection
        }

        _isConnecting = true;
        _connectPin = pin;
        _connectPreview = new Path
        {
            Stroke = ConnectPreviewBrush,
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        connectionsLayer.Children.Add(_connectPreview);
        pin.CaptureMouse();
        UpdateConnectPreview(e.GetPosition(clip));
    }

    private void OnPinMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isConnecting || sender is not Ellipse pin || !ReferenceEquals(pin, _connectPin)) return;
        UpdateConnectPreview(e.GetPosition(clip));
    }

    private void OnPinMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isConnecting || sender is not Ellipse pin || !ReferenceEquals(pin, _connectPin)) return;
        try { pin.ReleaseMouseCapture(); } catch { /* ignore */ }

        if (_graph is not null)
        {
            if (_dragConnection is not null && _connectSource is not null && _connectTarget is not null)
            {
                // Moving an existing wire (from either end): re-attach it onto a different input, or drop it on
                // empty space to erase the link. The source output stays put.
                var target = FindInputPortNear(ToCanvas(e.GetPosition(clip)));
                if (target is null)
                {
                    _graph.Disconnect(_connectTarget);                       // empty drop erases the wire
                }
                else if (!ReferenceEquals(target, _connectTarget))
                {
                    try
                    {
                        _graph.Connect(_connectSource, target);              // attach the output to the new input
                        _graph.Disconnect(_connectTarget);                   // then release the old one (a move)
                    }
                    catch { /* type mismatch or cycle: keep the input's existing connection */ }
                }
            }
            else if (_connectSource is not null)
            {
                // Output-originated: drop on an input to create the connection; otherwise discard.
                var target = FindInputPortNear(ToCanvas(e.GetPosition(clip)));
                if (target is not null)
                {
                    try { _graph.Connect(_connectSource, target); }
                    catch { /* type mismatch or cycle: the engine rejected it; discard the preview */ }
                }
            }
            else if (_connectTarget is not null)
            {
                // Input-originated (from an unconnected input): drop on an output to create the connection;
                // otherwise discard. This lets a wire be drawn from the input end as well as the output end.
                var source = FindOutputPortNear(ToCanvas(e.GetPosition(clip)));
                if (source is not null && source.IsOutput)
                {
                    try { _graph.Connect(source, _connectTarget); }
                    catch { /* type mismatch or cycle: the engine rejected it; discard the preview */ }
                }
            }
        }

        if (_dragConnection is not null)
        {
            // If the wire still exists it was not moved/erased (kept or dropped back) — restore its colour.
            if (_connectionVisuals.TryGetValue(_dragConnection, out var v))
                v.Stroke = ConnectionBrush;
            _dragConnection = null;
        }
        _isConnecting = false;
        if (_connectPreview is not null) connectionsLayer.Children.Remove(_connectPreview);
        _connectPreview = null;
        _connectPin = null;
        _connectSource = null;
        _connectTarget = null;
    }

    private void UpdateConnectPreview(Point clipPoint)
    {
        if (_connectPreview is null) return;
        var anchor = _connectSource is not null ? _connectSource : _connectTarget;
        if (anchor is null) return;
        var s = Anchor(anchor);
        var t = ToCanvas(clipPoint);
        var dx = Math.Max(40, Math.Abs(t.X - s.X) * 0.5);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(s, isFilled: false, isClosed: false);
            ctx.BezierTo(new Point(s.X + dx, s.Y), new Point(t.X - dx, t.Y), t, isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        _connectPreview.Data = geo;
    }

    private ObservablePort? FindInputPortNear(Point canvasPoint)
    {
        if (_graph is null) return null;
        ObservablePort? best = null;
        double bestDistance = double.MaxValue;
        foreach (var node in _graph.Nodes)
        {
            foreach (var port in node.Inputs)
            {
                var a = Anchor(port);
                double distance = (a.X - canvasPoint.X) * (a.X - canvasPoint.X)
                                + (a.Y - canvasPoint.Y) * (a.Y - canvasPoint.Y);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = port;
                }
            }
        }
        const double hitRadius = 14;
        return bestDistance <= hitRadius * hitRadius ? best : null;
    }

    /// <summary>The nearest output port within the drop radius (so a wire can be drawn from an input end).</summary>
    private ObservablePort? FindOutputPortNear(Point canvasPoint)
    {
        if (_graph is null) return null;
        ObservablePort? best = null;
        double bestDistance = double.MaxValue;
        foreach (var node in _graph.Nodes)
        {
            foreach (var port in node.Outputs)
            {
                var a = Anchor(port);
                double distance = (a.X - canvasPoint.X) * (a.X - canvasPoint.X)
                                + (a.Y - canvasPoint.Y) * (a.Y - canvasPoint.Y);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = port;
                }
            }
        }
        const double hitRadius = 14;
        return bestDistance <= hitRadius * hitRadius ? best : null;
    }

    // ---------- connection selection ----------

    private void OnConnectionMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Path path || path.Tag is not ObservableConnection connection || _graph is null) return;
        e.Handled = true;
        _graph.SelectedConnection = connection;
        _graph.SelectedNode = null;
        // Double-click a wire to add a routing waypoint (circle) at the click point; double-click
        // the circle again to remove it (see OnWaypointMouseDown). A plain click just selects.
        if (e.ClickCount == 2)
        {
            var world = e.GetPosition(clip);
            var point = ToCanvas(world);
            InsertWaypoint(connection, point);
            RefreshConnections();
        }
    }
}

/// <summary>
/// An Image Preview node the user asked to open full-size, plus the node's current image
/// (null when it has not been computed yet — the host then shows a "run first" state).
/// </summary>
public sealed class ImagePreviewEventArgs : EventArgs
{
    public ImagePreviewEventArgs(ObservableNode node, ImageMap8? image)
    {
        Node = node ?? throw new ArgumentNullException(nameof(node));
        Image = image;
    }

    /// <summary>The Image Preview node that was clicked.</summary>
    public ObservableNode Node { get; }

    /// <summary>The node's current image, if it has one.</summary>
    public ImageMap8? Image { get; }
}

/// <summary>Carries a <see cref="ObservableNode"/> and the string its preview is showing when the user asks for a full-size view.</summary>
public sealed class StringPreviewEventArgs : EventArgs
{
    public StringPreviewEventArgs(ObservableNode node, string? text)
    {
        Node = node ?? throw new ArgumentNullException(nameof(node));
        Text = text;
    }

    /// <summary>The String Preview node that was clicked.</summary>
    public ObservableNode Node { get; }

    /// <summary>The node's current text, if it has any.</summary>
    public string? Text { get; }
}



