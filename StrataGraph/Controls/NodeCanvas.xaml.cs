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

    // Every rendered pin (hit target), keyed by its port. Wire endpoints and drop hit-testing
    // measure against these live elements, so they can never drift from the visual tree.
    private readonly Dictionary<ObservablePort, Ellipse> _pinElements = new();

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

    private void OnNodesChanged(object sender, NotifyCollectionChangedEventArgs e)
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

    private void OnConnectionsChanged(object sender, NotifyCollectionChangedEventArgs e)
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
        // Drop this node's grips from the engagement list (they're tagged with their node).
        _grips.RemoveAll(g => ReferenceEquals(g.Tag, node));
        foreach (var port in node.Inputs) _pinElements.Remove(port);
        foreach (var port in node.Outputs) _pinElements.Remove(port);
    }

    private void RemoveConnectionVisual(ObservableConnection connection)
    {
        if (!_connectionVisuals.TryGetValue(connection, out var path)) return;
        connectionsLayer.Children.Remove(path);
        _connectionVisuals.Remove(connection);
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
        return border;
    }

    private Border BuildNodeBorder(ObservableNode node)
    {
        int maxRows = Math.Max(node.Inputs.Count, node.Outputs.Count);
        bool hasSplit = node.Inputs.Count > 0 && node.Outputs.Count > 0;
        bool showImage = IsImagePreview(node); // Image Preview nodes get a thumbnail strip under the header
        bool showString = IsStringPreview(node); // String Preview nodes get a read-only text strip under the header
        bool showText = IsTextNote(node);      // Text Notes get an editable comment strip under the header
        // A strip-only node (no ports, e.g. a Text note) needs no port rows at all.
        int portRows = maxRows > 0 || (!showImage && !showString && !showText) ? Math.Max(1, maxRows) : 0;
        int firstPortRow = 1 + (showImage ? 1 : 0) + (showString ? 1 : 0) + (showText ? 1 : 0);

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
        Grid.SetColumn(header, 0);
        Grid.SetColumnSpan(header, content.ColumnDefinitions.Count);
        content.Children.Add(header);

        if (showImage)
        {
            var thumb = BuildImageThumb(node);
            Grid.SetRow(thumb, 1);
            Grid.SetColumn(thumb, 0);
            Grid.SetColumnSpan(thumb, content.ColumnDefinitions.Count);
            content.Children.Add(thumb);
        }

        if (showString)
        {
            var strip = BuildStringStrip(node);
            Grid.SetRow(strip, 1 + (showImage ? 1 : 0));
            Grid.SetColumn(strip, 0);
            Grid.SetColumnSpan(strip, content.ColumnDefinitions.Count);
            content.Children.Add(strip);
        }

        if (showText)
        {
            var box = BuildTextStrip(node);
            Grid.SetRow(box, 1 + (showImage ? 1 : 0) + (showString ? 1 : 0));
            Grid.SetColumn(box, 0);
            Grid.SetColumnSpan(box, content.ColumnDefinitions.Count);
            content.Children.Add(box);
        }

        foreach (var port in node.Inputs)
        {
            int row = firstPortRow + port.Index;
            var pin = BuildPinPanel(port, InputPinBrush);
            Grid.SetRow(pin, row);
            Grid.SetColumn(pin, 0);
            content.Children.Add(pin);

            var label = BuildPortLabel(port, HorizontalAlignment.Left, new Thickness(8, 0, 0, 0));
            Grid.SetRow(label, row);
            Grid.SetColumn(label, 1);
            content.Children.Add(label);
        }

        foreach (var port in node.Outputs)
        {
            int row = firstPortRow + port.Index;
            var label = BuildPortLabel(port, HorizontalAlignment.Right, new Thickness(0, 0, 8, 0));
            Grid.SetRow(label, row);
            Grid.SetColumn(label, outputLabelCol);
            content.Children.Add(label);

            var pin = BuildPinPanel(port, OutputPinBrush);
            Grid.SetRow(pin, row);
            Grid.SetColumn(pin, outputPinCol);
            content.Children.Add(pin);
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
        return path;
    }

    private void UpdateConnectionPath(Path path, ObservableConnection connection)
    {
        var s = Anchor(connection.Source);
        var t = Anchor(connection.Target);
        var dx = Math.Max(40, Math.Abs(t.X - s.X) * 0.5);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(s, isFilled: false, isClosed: false);
            ctx.BezierTo(new Point(s.X + dx, s.Y), new Point(t.X - dx, t.Y), t, isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        path.Data = geo;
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



