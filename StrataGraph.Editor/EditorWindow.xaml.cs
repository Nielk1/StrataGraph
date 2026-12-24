using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using StrataGraph.Documents;
using StrataGraph.Engine.Core;
using RGB = StrataGraph.Engine.Types.Vector3D<byte>;

namespace StrataGraph.Editor;

public partial class EditorWindow : Window
{
    private const string Projects = "StrataGraph field project (*.sgproj)|*.sgproj";
    private readonly Func<Graph>? _current;
    private FieldDocument _doc = new();
    private string? _path;
    private Field? _active;
    private Field Active => _active ?? throw new InvalidOperationException("Select a field first.");
    private Graph? _graph;
    private readonly Dictionary<GlobalVariable,TextBox> _parameters = [];
    private CancellationTokenSource? _cancel;
    private BrushStroke? _stroke;
    private (int X,int Y)? _start, _last;
    private bool _updating;
    private bool _ready;
    private BrushMode Mode => (BrushMode)Tool.SelectedItem;
    private int Size => (int)Radius.Value;

    public EditorWindow() : this(null) { }
    public EditorWindow(Func<Graph>? current)
    {
        _current = current;
        InitializeComponent();
        Tool.ItemsSource = Enum.GetValues<BrushMode>();
        Tool.SelectedIndex = 0;
        UseGraph.IsEnabled = _current != null;
        foreach (FrameworkElement view in new FrameworkElement[] { Map,Surface })
        {
            view.MouseLeftButtonDown += Down;
            view.MouseMove += Move;
            view.MouseLeftButtonUp += Up;
            view.LostMouseCapture += (_,_) => { if (_start != null) CancelStroke(); };
            view.MouseLeave += (_,_) => { Map.CursorCell = null; Map.InvalidateVisual(); };
        }
        _ready = true;
        var navigationTimer = new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromMilliseconds(16) };
        navigationTimer.Tick += (_,_) => Navigate();
        navigationTimer.Start();
        Closed += (_,_) => navigationTimer.Stop();
        LayoutChanged(this,null!);
        LoadDocument(_doc,null);
    }

    private void Report(Exception ex)
    {
        Status.Text = ex.Message;
        MessageBox.Show(this,ex.Message,"StrataGraph · Field editor",MessageBoxButton.OK,MessageBoxImage.Warning);
    }
    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { Report(ex); }
    }
    private void LoadDocument(FieldDocument doc,string? path)
    {
        _doc = doc;
        _collapsed.Clear();
        _path = path;
        Map.Selection = null;
        Map.Fit();
        Surface.Fit();
        _updating = true;
        Material.SelectedIndex = 0;
        Refresh(doc.Fields.FirstOrDefault(),doc.Fields.FirstOrDefault());
        Status.Text = doc.Fields.Count == 0 ? "Import a map, open a project or create a height field." : "Choose a field and paint in either view.";
    }
    private void Refresh(Field? active = null, Field? surface = null)
    {
        _updating = true;
        var old = _active;
        active ??= old;
        surface ??= HeightField.SelectedItem as Field;
        var fields = _doc.Fields.ToArray();
        _active = active != null && fields.Contains(active) ? active : fields.FirstOrDefault();
        BuildTree();
        var candidates = fields.Where(f => f.Numeric && f.Width > 1 && f.Height > 1).ToArray();
        HeightField.ItemsSource = candidates;
        HeightField.SelectedItem = surface != null && candidates.Contains(surface) ? surface : candidates.FirstOrDefault();
        _updating = false;
        Duplicate.IsEnabled = ScaleButton.IsEnabled = _active != null;
        EmptyState.Visibility = _active == null ? Visibility.Visible : Visibility.Collapsed;
        Map.Visibility = _active != null ? Visibility.Visible : Visibility.Hidden;
        if (_active != null) UpdateField(old != Active);
        else
        {
            Surface.Clear();
            Replace.IsEnabled = false;
            DescriptorText.Text = "Use Import or New to add fields.";
            Probe.Text = "";
            Map.Selection = null;
        }
        Title = $"{(_doc.Dirty ? "* " : "")}{Path.GetFileName(_path) ?? "Untitled"}   ·   StrataGraph Field Editor";
        Undo.IsEnabled = _doc.CanUndo;
        Redo.IsEnabled = _doc.CanRedo;
        Export.IsEnabled = fields.Length > 0 || _doc.Runs.Count > 0;
    }
    private void UpdateField(bool changed)
    {
        var f = Active;
        var spec = f.Spec;
        if (changed)
        {
            Map.Selection = null;
            Probe.Text = "";
            Map.CursorCell = null;
            var type = f.ElementType;
            bool discrete = type.IsEnum || type == typeof(bool);
            Value.Visibility = discrete ? Visibility.Collapsed : Visibility.Visible;
            Choices.Visibility = discrete ? Visibility.Visible : Visibility.Collapsed;
            Choices.ItemsSource = type.IsEnum ? Enum.GetValues(type) : new bool[] { false,true };
            Choices.SelectedIndex = type == typeof(bool) ? 1 : 0;
            Value.Text = type == typeof(RGB) ? "#FFFFFF" : spec.Format == "u8" ? "255" : spec.Format == "u4" ? "1" : "20";
            if (spec.Domain.Name == "Clusters" || discrete) { Radius.Value = 0; GridLines.IsChecked = true; }
            if (!f.Editable) Tool.SelectedItem = BrushMode.Sample;
            else if (Mode == BrushMode.Sample || !f.Numeric) Tool.SelectedItem = BrushMode.Paint;
        }
        ValueHelp.Text = !f.Editable ? "Read-only. Duplicate to edit." : spec.Format switch {
            "rgb24" => "Enter #RRGGBB.", "u4" => "Material index 0–15.", "u8" => "Byte range 0–255.",
            _ => "Raise and Lower use the absolute amount."
        };
        DescriptorText.Text = $"{f.Width} × {f.Height}   ·   {spec.Format}   ·   {spec.Domain.Name}\n{spec.Semantic}" +
            (spec.Derived is { } q ? $"\n{q.Levels} levels from {q.Minimum}, step {q.Step}" : "");
        Replace.IsEnabled = _doc.Fields.Any(t => _doc.CanReplace(f,t));
        var scaleField = f;
        while (scaleField.Spec.Derived is { } dep)
            scaleField = _doc.Fields.First(t => t.Spec.Id == dep.Source);
        var anchor = _doc.Fields.FirstOrDefault(t => scaleField.Spec.RunId != null &&
            t.Spec.RunId == scaleField.Spec.RunId && t.Spec.Semantic == "core.elevation") ?? scaleField;
        Spacing.Text = Math.Abs(anchor.Spec.Domain.Dx).ToString("G",CultureInfo.InvariantCulture);
        Granularity.Text = anchor.Spec.Domain.Granularity.ToString("G",CultureInfo.InvariantCulture);
        Map.Lines = GridLines.IsChecked == true;
        Map.Display(f);
        DrawSurface();
    }
    private void DrawSurface()
    {
        if (!_ready || _updating || ViewMode.SelectedIndex == 0 || _active == null) return;
        if (HeightField.SelectedItem is Field height)
            Surface.Display(_doc,height,Active,Material.SelectedIndex,Relief.Value,Map.Selection);
        else Surface.Clear();
    }
    private void LayerChanged(object sender,RoutedPropertyChangedEventArgs<object> e)
    {
        if (!_ready || _updating || e.NewValue is not TreeViewItem item) return;
        if (item.Tag is Field f)
        {
            _active = f;
            Run(() => UpdateField(true));
        }
        else if (item.Tag is Scalar scalar)
            Status.Text = $"{scalar.Name} = {scalar.Text}   ·   {scalar.Type}   ·   scalar";
    }
    private void LayoutChanged(object sender,SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        int mode = ViewMode.SelectedIndex;
        MapRow.Height = mode == 2 ? new GridLength(0) : new GridLength(1,GridUnitType.Star);
        MeshRow.Height = mode == 0 ? new GridLength(0) : new GridLength(1,GridUnitType.Star);
        Gap.Height = new GridLength(mode == 1 ? 6 : 0);
        DrawSurface();
    }
    private void SurfaceChanged(object sender,SelectionChangedEventArgs e) => Run(DrawSurface);
    private void ReliefChanged(object sender,RoutedPropertyChangedEventArgs<double> e) => DrawSurface();
    private void GridClick(object sender,RoutedEventArgs e) { Map.Lines = GridLines.IsChecked == true; Map.InvalidateVisual(); }
    private void FitClick(object sender,RoutedEventArgs e) { Map.Fit(); Surface.Fit(); }
    private void UndoClick(object sender,RoutedEventArgs e) => Run(() => { _doc.Undo(); Refresh(); });
    private void RedoClick(object sender,RoutedEventArgs e) => Run(() => { _doc.Redo(); Refresh(); });
    private void ClearClick(object sender,RoutedEventArgs e) { Map.Selection = null; Map.InvalidateVisual(); DrawSurface(); }

    private bool MayLeave()
    {
        if (!_doc.Dirty) return true;
        var choice = MessageBox.Show(this,"Save changes to the field project?","StrataGraph",MessageBoxButton.YesNoCancel);
        return choice == MessageBoxResult.No || choice == MessageBoxResult.Yes && Save(false);
    }
    private void WindowClosing(object? sender,CancelEventArgs e)
    {
        if (_cancel != null) { _cancel.Cancel(); e.Cancel = true; return; }
        CancelStroke();
        try { e.Cancel = !MayLeave(); }
        catch (Exception ex) { e.Cancel = true; Report(ex); }
    }
    private void NewClick(object sender,RoutedEventArgs e) => Run(() =>
    {
        var width = new TextBox { Text = "256" };
        var height = new TextBox { Text = "256" };
        var panel = new StackPanel { Margin = new Thickness(18) };
        var ok = new Button { Content = "Create", IsDefault = true, Margin = new Thickness(0,12,0,0) };
        panel.Children.Add(new TextBlock { Text = "Width in samples" });
        panel.Children.Add(width);
        panel.Children.Add(new TextBlock { Text = "Height in samples" });
        panel.Children.Add(height);
        panel.Children.Add(ok);
        var dialog = new Window { Owner = this, Title = "New float height field", Width = 290, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
        ok.Click += (_,_) => dialog.DialogResult = true;
        if (dialog.ShowDialog() != true) return;
        int w = int.Parse(width.Text), h = int.Parse(height.Text);
        if (w < 2 || h < 2 || (long)w*h > 16777216) throw new ArgumentException("Use at least 2 × 2 and up to 16 million samples.");
        if (MayLeave()) LoadDocument(FieldDocument.NewHeight(w,h),null);
    });
    private void OpenClick(object sender,RoutedEventArgs e) => Run(() =>
    {
        var dlg = new OpenFileDialog { Filter = Projects };
        if (dlg.ShowDialog(this) != true || !MayLeave()) return;
        var doc = ProjectStore.Load(dlg.FileName);
        LoadDocument(doc,dlg.FileName);
    });
    private void ReferenceClick(object sender,RoutedEventArgs e) => Run(() =>
    {
        var dlg = new OpenFileDialog { Filter = Projects };
        if (dlg.ShowDialog(this) != true) return;
        var source = ProjectStore.Load(dlg.FileName);
        using var edit = _doc.Begin("Import reference");
        foreach (var f in source.Fields)
        {
            var group = "Ref " + Path.GetFileNameWithoutExtension(dlg.FileName) + "/" + f.Spec.Group;
            edit.Add(group,_doc.Unique(group,f.Spec.Name),f.Snapshot(),f.Spec.Domain,f.Spec.Semantic,true);
        }
        edit.Commit();
        Refresh();
        Status.Text = "Read-only reference added. Select its height for a linked 3D comparison.";
    });
    private bool Save(bool choose)
    {
        string? path = _path;
        if (choose || path == null)
        {
            var dlg = new SaveFileDialog { Filter = Projects, DefaultExt = ".sgproj", FileName = Path.GetFileName(path) ?? "Terrain.sgproj" };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        ProjectStore.Save(_doc,path);
        _path = path;
        Refresh();
        Status.Text = "Saved " + path;
        return true;
    }
    private void SaveClick(object sender,RoutedEventArgs e) => Run(() => Save(false));
    private void SaveAsClick(object sender,RoutedEventArgs e) => Run(() => Save(true));
    private void TexturesClick(object sender,RoutedEventArgs e) => Run(() =>
    {
        if (!_doc.HasTerrain) throw new InvalidOperationException("Import a TER map first.");
        var dlg = new OpenFolderDialog { Title = "Choose the folder with 0.png through 15.png" };
        if (dlg.ShowDialog(this) != true) return;
        int count = Surface.Textures.Load(dlg.FolderName);
        Material.SelectedIndex = 2;
        DrawSurface();
        Status.Text = $"{count} textures loaded. Missing indices use the ID palette.";
    });
    private void DuplicateClick(object sender,RoutedEventArgs e) => Run(() =>
    {
        using var edit = _doc.Begin("Duplicate");
        var f = edit.Add("Working",_doc.Unique("Working",Active.Spec.Name),Active.Snapshot(),Active.Spec.Domain,Active.Spec.Semantic);
        edit.Commit();
        Refresh(f);
    });
    private (int X,int Y)? Pick(object sender,MouseEventArgs e) => sender == Map
        ? Map.Pick(e.GetPosition(Map)) : Surface.Pick(e.GetPosition(Surface),Active);
    private void Down(object sender,MouseButtonEventArgs e)
    {
        if (_active == null || e.MiddleButton == MouseButtonState.Pressed) return;
        ((FrameworkElement)sender).Focus();
        if (e.RightButton == MouseButtonState.Pressed || _start != null || Pick(sender,e) is not { } p) return;
        try
        {
            if (Mode == BrushMode.Sample || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                object value = Active[p.X,p.Y];
                Value.Text = Samples.Format(value);
                Choices.SelectedItem = value;
                Status.Text = $"Sampled {Value.Text}";
                return;
            }
            if (Mode == BrushMode.Workflow) { Stamp(p); return; }
            if (Mode != BrushMode.Select)
            {
                object value = Mode switch {
                    BrushMode.Smooth => 0,
                    BrushMode.Raise or BrushMode.Lower => double.Parse(Value.Text,CultureInfo.InvariantCulture),
                    _ => Choices.Visibility == Visibility.Visible ? Choices.SelectedItem : Samples.Parse(Active.ElementType,Value.Text)
                };
                _stroke = new BrushStroke(_doc,Active,Mode,Size,value,Map.Selection);
            }
            _start = _last = p;
            if (!((FrameworkElement)sender).CaptureMouse()) { CancelStroke(); return; }
            Drag(p);
        }
        catch (Exception ex) { CancelStroke(); Report(ex); }
    }
    private void Move(object sender,MouseEventArgs e)
    {
        if (_active == null || Pick(sender,e) is not { } p) return;
        var (wx,wz) = Active.Spec.Domain.World(p.X,p.Y);
        Map.CursorCell = (p.X,p.Y,Size);
        Map.InvalidateVisual();
        Probe.Text = $"[{p.X}, {p.Y}]  {Samples.Format(Active[p.X,p.Y])}    X {wx:G5}  Z {wz:G5}";
        if (_start == null || _last == p) return;
        try { Drag(p); }
        catch (Exception ex) { CancelStroke(); Report(ex); }
    }
    private void Drag((int X,int Y) p)
    {
        var prev = _last!.Value;
        var a = _start!.Value;
        if (_stroke != null)
        {
            _stroke.Move(p.X,p.Y);
            int x = Math.Max(0,Math.Min(prev.X,p.X)-Size), y = Math.Max(0,Math.Min(prev.Y,p.Y)-Size);
            Map.Update(new Area(x,y,Math.Min(Active.Width,Math.Max(prev.X,p.X)+Size+1)-x,
                Math.Min(Active.Height,Math.Max(prev.Y,p.Y)+Size+1)-y));
        }
        else
        {
            Map.Selection = new Area(Math.Min(a.X,p.X),Math.Min(a.Y,p.Y),Math.Abs(a.X-p.X)+1,Math.Abs(a.Y-p.Y)+1);
            Map.InvalidateVisual();
        }
        _last = p;
    }
    private void Up(object sender,MouseButtonEventArgs e)
    {
        if (_start == null) return;
        try
        {
            if (Pick(sender,e) is { } p && p != _last) Drag(p);
            _start = _last = null;
            ((FrameworkElement)sender).ReleaseMouseCapture();
            _stroke?.Commit();
            _stroke?.Dispose();
            _stroke = null;
            Refresh();
            Status.Text = Map.Selection is { } r ? $"Selection {r.Width} × {r.Height}" : $"Updated {Active.Path}";
        }
        catch (Exception ex) { CancelStroke(); Report(ex); }
    }
    private void CancelStroke()
    {
        if (_start == null && _stroke == null) return;
        _start = _last = null;
        if (_stroke == null) Map.Selection = null;
        _stroke?.Dispose();
        _stroke = null;
        Mouse.Capture(null);
        Refresh();
    }
    private void KeyPressed(object sender,KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CancelStroke(); _cancel?.Cancel(); e.Handled = true; return; }
        if (Keyboard.Modifiers != ModifierKeys.Control || _cancel != null || _start != null) return;
        if (Keyboard.FocusedElement is TextBox && e.Key is Key.Z or Key.Y) return;
        switch (e.Key)
        {
            case Key.Z: UndoClick(this,e); break;
            case Key.Y: RedoClick(this,e); break;
            case Key.O: OpenClick(this,e); break;
            case Key.S: SaveClick(this,e); break;
            default: return;
        }
        e.Handled = true;
    }
    private void LoadGraphClick(object sender,RoutedEventArgs e) => Run(() =>
    {
        var dlg = new OpenFileDialog { Filter = "StrataGraph workflow|*.sgwf|JSON|*.json" };
        if (dlg.ShowDialog(this) == true) Configure(FieldWorkflows.Load(dlg.FileName));
    });
    private void GraphClick(object sender,RoutedEventArgs e) => Run(() => Configure(_current!()));
    private void Configure(Graph graph)
    {
        _graph = graph;
        GraphName.Text = graph.Name ?? "Graph snapshot";
        _parameters.Clear();
        Parameters.Children.Clear();
        foreach (var global in graph.Globals)
        {
            var box = new TextBox { Text = Convert.ToString(global.Value,CultureInfo.InvariantCulture) ?? "" };
            _parameters.Add(global,box);
            Parameters.Children.Add(new TextBlock { Text = $"{global.Name} · {global.DataType.Name}", Margin = new Thickness(4) });
            Parameters.Children.Add(box);
        }
        Status.Text = "Workflow loaded. Review its inputs before running.";
    }
    private void CancelClick(object sender,RoutedEventArgs e) => _cancel?.Cancel();
    private void ReadParameters()
    {
        foreach (var (variable,box) in _parameters)
            if (variable.Value != null || box.Text.Length != 0)
                variable.Value = WorkflowPlan.Parse(variable.DataType,box.Text);
    }
    private void Stamp((int X,int Y) p)
    {
        RunJob(async token =>
        {
            if (_graph == null || _graph.Category is not (WorkflowCategory.Tool or WorkflowCategory.General))
                throw new InvalidOperationException("Select a Tool or General workflow for stamping.");
            ReadParameters();
            int halo = int.Parse(Halo.Text);
            if (halo is < 0 or > 4096) throw new ArgumentException("Use padding from 0 to 4096.");
            var region=Area.Around(p.X,p.Y,Size+halo,Active);
            var result=await FieldWorkflows.EvaluateAsync(_doc,Active,_graph,region,token);
            token.ThrowIfCancellationRequested();
            result.Apply(false,Map.Selection,(p.X,p.Y,Size));
            Refresh();
            Status.Text="Applied workflow brush.";
        });
    }
}
