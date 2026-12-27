using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using StrataGraph.Documents;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;

namespace StrataGraph.Editor;

public partial class EditorWindow
{
    private readonly HashSet<string> _collapsed = [];
    private void BuildTree()
    {
        Layers.Items.Clear();
        var folders = new Dictionary<string,TreeViewItem>();
        TreeViewItem Folder(string path)
        {
            if (folders.TryGetValue(path,out var found)) return found;
            int slash = path.LastIndexOf('/');
            var branch = new TreeViewItem { Header = path[(slash+1)..], Tag=path, Foreground = Brushes.LightSeaGreen,
                IsExpanded = !_collapsed.Contains(path) };
            branch.Collapsed += (_,e) => { if (e.Source == branch) _collapsed.Add(path); };
            branch.Expanded += (_,e) => { if (e.Source == branch) _collapsed.Remove(path); };
            (slash < 0 ? Layers.Items : Folder(path[..slash]).Items).Add(branch);
            folders[path] = branch;
            return branch;
        }
        foreach (var job in _doc.Runs)
        {
            Folder(job.Title);
            foreach (var scalar in job.Scalars)
            {
                var item = new TreeViewItem { Header=scalar.ToString(),Tag=new ValueRow(job.Id,scalar),ToolTip=scalar.Type,Foreground=Brushes.LightSteelBlue };
                Folder(job.Title+"/"+scalar.Folder).Items.Add(item);
            }
        }
        foreach (var f in _doc.Fields)
        {
            string path = f.Spec.Group;
            if (_doc.RunOf(f) is { } job && path != job.Title && !path.StartsWith(job.Title+"/",StringComparison.Ordinal))
                path = job.Title+"/"+path;
            string suffix = f.Live ? "   [live]" : f.Spec.Reference ? "   [ref]" : "";
            var node = new TreeViewItem { Header=f.Spec.Name+suffix,Tag=f,ToolTip=$"{f.Path}   ·   {f.Spec.Format}   {f.Width} × {f.Height}",
                Foreground=Brushes.AliceBlue };
            Folder(path).Items.Add(node);
            if (f == _active) node.IsSelected = true;
        }
    }

    private void ImportClick(object sender,RoutedEventArgs e) => Choose(WorkflowCategory.Importer);
    private void DerivedClick(object sender,RoutedEventArgs e) => Choose(WorkflowCategory.Derived);
    private void ExportClick(object sender,RoutedEventArgs e) => Choose(WorkflowCategory.Exporter);
    private void ToolClick(object sender,RoutedEventArgs e) => Choose(WorkflowCategory.Tool);
    private void ResultsClick(object sender,RoutedEventArgs e)
    {
        if (_graph == null) { Status.Text="Load a workflow first."; return; }
        try { ReadParameters(); }
        catch (Exception ex) { Report(ex); return; }
        Choose(_graph.Category is WorkflowCategory.Importer or WorkflowCategory.Exporter ? _graph.Category : WorkflowCategory.Derived,_graph);
    }

    private void Choose(WorkflowCategory kind,Graph? graph=null) => Run(() =>
    {
        var dialog = new WorkflowDialog(this,_doc,_active,kind,graph);
        if (dialog.ShowDialog() != true) return;
        var plan = dialog.Plan;
        if (kind == WorkflowCategory.Tool)
        {
            foreach (var n in plan.Graph.Nodes.OfType<DocumentFieldNode>())
            {
                string key=n.GetValue<string>("field");
                if (key != "@active" && plan.Inputs.TryGetValue(key,out var f) && f != null)
                    n.SetValue("field",f.Spec.Id.ToString());
            }
            Configure(plan.Graph);
            Tool.SelectedItem=BrushMode.Workflow;
            Status.Text="Click a sample to stamp the selected workflow.";
            return;
        }
        RunJob(async token =>
        {
            if (kind == WorkflowCategory.Exporter)
            {
                var output = await plan.ExportAsync(token);
                token.ThrowIfCancellationRequested();
                string ext = output.Extension.All(char.IsAsciiLetterOrDigit) ? output.Extension : "bin";
                var save = new SaveFileDialog { FileName=$"Output.{ext}",DefaultExt="."+ext,Filter=$"Workflow output|*.{ext}" };
                if (save.ShowDialog(this) != true) { Status.Text="Export canceled."; return; }
                var temp = save.FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    await File.WriteAllBytesAsync(temp,output.Data,token);
                    File.Move(temp,save.FileName,true);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                Status.Text="Exported "+save.FileName;
                return;
            }
            var run = await plan.CreateAsync(dialog.GroupTitle,dialog.Reference,token);
            var members=_doc.Fields.Where(f => f.Spec.RunId == run.Id).ToArray();
            var first = members.FirstOrDefault(f => f.Spec.Semantic == "core.elevation") ?? members.FirstOrDefault();
            if (first is { Live:true })
            {
                ViewMode.SelectedIndex=1;
                Material.SelectedIndex=1;
                Refresh(first.Root,first);
            }
            else
            {
                if (kind == WorkflowCategory.Importer && !dialog.Reference) { Map.Fit(); Surface.Fit(); }
                var preview = members.FirstOrDefault(f=>f.Live && f.Spec.Semantic=="core.elevation");
                if (preview != null)
                {
                    ViewMode.SelectedIndex=1;
                    Material.SelectedIndex=1;
                }
                Refresh(dialog.Reference ? _active : first,dialog.Reference ? null : preview ?? first);
            }
            Status.Text=$"{run.Title}   ·   {members.Length} fields   ·   {run.Scalars.Length} scalar values";
        });
    });

    private async void RunJob(Func<CancellationToken,Task> action)
    {
        if (_cancel != null) return;
        using var cts = new CancellationTokenSource();
        _cancel = cts;
        try
        {
            Bar.IsEnabled=Workspace.IsEnabled=false;
            CancelRun.Visibility=Visibility.Visible;
            Status.Text="Running workflow…";
            await action(cts.Token);
        }
        catch (OperationCanceledException) { Status.Text="Workflow canceled."; }
        catch (Exception ex) { Report(ex); }
        finally
        {
            Bar.IsEnabled=Workspace.IsEnabled=true;
            CancelRun.Visibility=Visibility.Collapsed;
            _cancel=null;
        }
    }

    private void ReplaceClick(object sender,RoutedEventArgs e) => Run(() =>
    {
        var source=Active;
        var targets=_doc.Fields.Where(f => _doc.CanReplace(source,f)).ToArray();
        if (targets.Length==0) return;
        var form = new StackPanel { Margin=new Thickness(20) };
        var target = new ComboBox { ItemsSource=targets,SelectedIndex=0,Margin=new Thickness(0,10,0,10),Padding=new Thickness(6) };
        var dialog = new Window { Owner=this,Title="Replace field",Content=form,Width=480,
            SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=Background,Foreground=Foreground };
        form.Children.Add(new TextBlock { Text=$"Copy samples from {source.Path} into",TextWrapping=TextWrapping.Wrap });
        form.Children.Add(target);
        var note = new TextBlock { TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,14) };
        void Describe()
        {
            if (target.SelectedItem is not Field f) return;
            note.Text=$"{source.Spec.Format} → {f.Spec.Format}   ·   {f.Width} × {f.Height}\nThe target keeps its ID, scale and export bindings. "+
                (f.ElementType != source.ElementType ? "Values will be converted, rounded and clamped where necessary. " : "")+
                "This change can be undone.";
        }
        Describe();
        target.SelectionChanged+=(_,_)=>Describe();
        form.Children.Add(note);
        var ok = new Button { Content="Replace selected field",Style=(Style)FindResource("StrataButton") };
        ok.Click+=(_,_)=>dialog.DialogResult=true;
        form.Children.Add(ok);
        if (dialog.ShowDialog()!=true || target.SelectedItem is not Field selected) return;
        _doc.ReplaceFrom(source,selected);
        Refresh(selected);
        Status.Text=$"Replaced {selected.Path} with samples from {source.Path}.";
    });

    private void ScaleClick(object sender,RoutedEventArgs e) => Run(() =>
    {
        using var edit = _doc.Begin("World scale");
        edit.SetScale(Active,double.Parse(Spacing.Text,CultureInfo.InvariantCulture),double.Parse(Granularity.Text,CultureInfo.InvariantCulture));
        edit.Commit();
        Refresh();
        Status.Text="Updated the group scale. Raw sample values are unchanged.";
    });

    private void NavigationClick(object sender,RoutedEventArgs e)
    {
        if (Navigation.IsChecked == true) Surface.Focus();
    }
    private bool CanNavigate => Navigation.IsChecked == true && IsActive && _cancel == null &&
        ViewMode.SelectedIndex != 0 && Keyboard.Modifiers == ModifierKeys.None &&
        (Map.IsKeyboardFocusWithin || Surface.IsKeyboardFocusWithin);

    private void Navigate()
    {
        if (!CanNavigate) return;
        static int Held(Key key) => Keyboard.IsKeyDown(key) ? 1 : 0;
        int x=Held(Key.D)-Held(Key.A),z=Held(Key.W)-Held(Key.S);
        int yaw=Held(Key.Right)-Held(Key.Left),pitch=Held(Key.Up)-Held(Key.Down);
        if ((x|z|yaw|pitch)!=0) Surface.Navigate(x*.008,z*.008,yaw*.024,pitch*.019);
    }
}
