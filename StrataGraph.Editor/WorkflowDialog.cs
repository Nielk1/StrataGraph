using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using StrataGraph.Documents;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Workflow;

namespace StrataGraph.Editor;

/// <summary>One dialog for registry and ad-hoc graphs. Rebinding a group never changes the document.</summary>
internal sealed class WorkflowDialog : Window
{
    private readonly FieldDocument _doc;
    private readonly Field? _active;
    private readonly WorkflowCategory _category;
    private readonly StackPanel _form = new();
    private readonly ComboBox _jobs = new();
    private readonly TextBox _title = new();
    private readonly CheckBox _reference = new() { Content="Add as read-only reference",Margin=new Thickness(0,8,0,0),Foreground=Brushes.White };
    private readonly TextBlock _error = new() { Foreground=Brushes.Salmon,TextWrapping=TextWrapping.Wrap };
    private readonly Button _accept = new() { IsDefault=true,MinWidth=105 };
    private readonly List<Action> _apply = [];
    private Graph? _graph;
    public WorkflowPlan Plan { get; private set; } = null!;
    public string GroupTitle => _title.Text;
    public bool Reference => _reference.IsChecked == true;

    private static TextBlock Label(string text) => new() { Text=text,Foreground=Brushes.LightSeaGreen,
        FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,12,0,3),TextWrapping=TextWrapping.Wrap };
    private static ComboBox Combo() => new() { Padding=new Thickness(6,5,6,5),MaxDropDownHeight=310 };
    private static Button ActionButton(string name) => new() { Content=name,MinWidth=74,Margin=new Thickness(4,0,0,0) };

    public WorkflowDialog(Window owner,FieldDocument doc,Field? active,WorkflowCategory category,Graph? supplied = null)
    {
        Owner = owner;
        _doc=doc;
        _active=active;
        _category=category;
        string action = category switch { WorkflowCategory.Exporter => "Export", WorkflowCategory.Importer => "Import",
            WorkflowCategory.Tool => "Use brush", _ => "Create fields" };
        Title = "StrataGraph  ·  "+action;
        Width=580;
        Height=Math.Min(730,SystemParameters.WorkArea.Height*.9);
        MinHeight=380;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(27,36,48));
        Foreground = Brushes.White;
        FontSize=13;
        Resources[typeof(Button)]=FindResource("StrataButton");
        Resources[typeof(TextBox)]=owner.FindResource(typeof(TextBox));
        var root = new DockPanel { Margin=new Thickness(20,6,20,16) };
        Content=root;
        var footer = new StackPanel();
        DockPanel.SetDock(footer,Dock.Bottom);
        root.Children.Add(footer);
        footer.Children.Add(_error);
        var buttons=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0) };
        var cancel=ActionButton("Cancel");
        cancel.IsCancel=true;
        _accept.Content=action;
        _accept.Margin=new Thickness(8,0,0,0);
        _accept.Background=new SolidColorBrush(Color.FromRgb(17,102,96));
        _accept.Click+=(_,_) =>
        {
            try
            {
                foreach (var write in _apply) write();
                DialogResult=true;
            }
            catch (Exception e) { _error.Text=e.Message; }
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(_accept);
        footer.Children.Add(buttons);
        var header = new StackPanel();
        DockPanel.SetDock(header,Dock.Top);
        root.Children.Add(header);
        var picker=Combo();
        if (supplied == null)
        {
            header.Children.Add(Label(category+" workflow"));
            header.Children.Add(picker);
            picker.DisplayMemberPath="Name";
            var entries=WorkflowRegistryStore.List(category);
            if (entries.Count == 0) throw new InvalidOperationException($"No {category} workflows found in {WorkflowRegistryStore.GetRegistryDirectory()}.");
            picker.ItemsSource=entries;
        }
        else header.Children.Add(Label(supplied.Name ?? action));

        if (category == WorkflowCategory.Exporter && doc.Runs.Count > 0)
        {
            header.Children.Add(Label("Auto-fill from group"));
            header.Children.Add(_jobs);
            _jobs.ItemsSource=doc.Runs.OrderByDescending(j=>j.Terrain);
            var activeJob = active == null ? null : doc.RunOf(active);
            _jobs.SelectedItem=activeJob is { Terrain:true } ? activeJob :
                doc.Runs.FirstOrDefault(j=>j.Terrain) ?? activeJob ?? doc.Runs[0];
            _jobs.SelectionChanged+=(_,_)=>Rebuild();
        }
        if (category is WorkflowCategory.Importer or WorkflowCategory.Derived)
        {
            header.Children.Add(Label("New group"));
            _title.Padding=new Thickness(6);
            header.Children.Add(_title);
            if (category==WorkflowCategory.Importer) header.Children.Add(_reference);
        }
        if (category == WorkflowCategory.Exporter)
            header.Children.Add(new TextBlock { Foreground=Brushes.LightSteelBlue, Margin=new Thickness(0,10,0,0),
                TextWrapping=TextWrapping.Wrap,Text="Check the field assignments and values. Leave unused inputs unassigned. Choose the output file next." });
        root.Children.Add(new ScrollViewer { Content=_form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(0,6,0,10) });
        if (supplied != null)
        {
            _graph=supplied;
            _title.Text=doc.UniqueRun(_graph.Name ?? "Results");
            Rebuild();
        }
        else
        {
            picker.SelectionChanged+=(_,_) =>
            {
                if (picker.SelectedItem is not RegisteredWorkflow entry) return;
                try
                {
                    _graph=FieldWorkflows.Load(entry.FilePath);
                    _title.Text=doc.UniqueRun(entry.Name);
                    Rebuild();
                }
                catch (Exception ex) { _form.Children.Clear(); _accept.IsEnabled=false; _error.Text=ex.Message; }
            };
            picker.SelectedIndex=0;
        }
    }

    private void Rebuild()
    {
        if (_graph==null) return;
        _accept.IsEnabled=false;
        _error.Text="";
        _apply.Clear();
        _form.Children.Clear();
        try
        {
            Plan=new WorkflowPlan(_doc,_active,_graph,_jobs.SelectedItem as DocumentRun);
            foreach (var global in Plan.Graph.Globals)
            {
                _form.Children.Add(Label($"{global.Name}  ·  {global.DataType.Name}"));
                var row=new DockPanel();
                _form.Children.Add(row);
                var box=new TextBox { Text=Convert.ToString(global.Value,CultureInfo.InvariantCulture) ?? "",Padding=new Thickness(6,5,6,5) };
                if (global.Editor is FilePathEditor file)
                {
                    var choose=ActionButton("Browse…");
                    DockPanel.SetDock(choose,Dock.Right);
                    row.Children.Add(choose);
                    choose.Click+=(_,_) =>
                    {
                        try
                        {
                            if (file.IsDirectory)
                            {
                                var folder=new OpenFolderDialog();
                                if (folder.ShowDialog(this)==true) box.Text=folder.FolderName;
                                return;
                            }
                            FileDialog dialog=file.IsSave ? new SaveFileDialog() : new OpenFileDialog();
                            dialog.Filter=file.Filter ?? "All files|*.*";
                            if (dialog.ShowDialog(this)==true) box.Text=dialog.FileName;
                        }
                        catch (Exception ex) { _error.Text=ex.Message; }
                    };
                }
                row.Children.Add(box);
                _apply.Add(() =>
                {
                    try
                    {
                        if (global.Value == null && box.Text.Length==0) return;
                        global.Value=WorkflowPlan.Parse(global.DataType,box.Text);
                    }
                    catch (Exception ex) { throw new ArgumentException($"{global.Name} • {ex.Message}"); }
                });
            }
            foreach (var key in Plan.Inputs.Keys)
            {
                if (_category==WorkflowCategory.Tool && key=="@active") continue;
                var choice=Combo();
                choice.Items.Add("— Unassigned —");
                foreach (var field in _doc.Fields.Where(f => Plan.Accepts(key,f))) choice.Items.Add(field);
                choice.SelectedIndex=0;
                if (Plan.Inputs[key] is { } selected) choice.SelectedItem=selected;
                _form.Children.Add(Label(key));
                _form.Children.Add(choice);
                _apply.Add(() => Plan.Inputs[key]=choice.SelectedItem as Field);
            }
            _accept.IsEnabled=true;
        }
        catch (Exception ex) { _error.Text=ex.Message; }
    }
}
