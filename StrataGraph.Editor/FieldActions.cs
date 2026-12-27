using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StrataGraph.Documents;

namespace StrataGraph.Editor;

public partial class EditorWindow
{
    private sealed record ValueRow(Guid RunId,Scalar Value);

    private void PropertiesClick(object sender,RoutedEventArgs e) => Run(() =>
    {
        if (Layers.SelectedItem is not TreeViewItem { Tag: Field { Live:true } field }) return;
        var body = new StackPanel { Margin=new Thickness(20) };
        var dialog = new Window { Title="Live field settings", Owner=this, Background=Background,
            Foreground=Foreground, Width=430, SizeToContent=SizeToContent.Height,
            MaxHeight=SystemParameters.WorkArea.Height*.85, WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Content=new ScrollViewer { Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto } };
        dialog.Resources[typeof(TextBox)] = FindResource(typeof(TextBox));
        dialog.Resources[typeof(Button)] = FindResource("StrataButton");
        body.Children.Add(new TextBlock { Text=field.Path,FontSize=17,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text="Uses "+string.Join(", ",field.Sources.Select(f=>f.Path)),
            TextWrapping=TextWrapping.Wrap, Foreground=Brushes.LightSteelBlue,Margin=new Thickness(0,6,0,10) });
        var controls = new Dictionary<string,TextBox>();
        foreach (var property in field.Parameters)
        {
            body.Children.Add(new TextBlock { Text=property.Name+"  ·  "+property.Type, Margin=new Thickness(0,8,0,2) });
            var box = new TextBox { Text=property.Text };
            controls.Add(property.Name,box);
            body.Children.Add(box);
        }
        var error = new TextBlock { Foreground=Brushes.Salmon, TextWrapping=TextWrapping.Wrap };
        body.Children.Add(error);
        var row = new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right,
            Margin=new Thickness(0,12,0,0) };
        row.Children.Add(new Button { Content="Cancel",IsCancel=true });
        var apply = new Button { Content="Apply",IsDefault=true };
        row.Children.Add(apply);
        body.Children.Add(row);
        apply.Click+=(_,_) =>
        {
            try
            {
                _doc.UpdateParameters(field,controls.ToDictionary(p=>p.Key,p=>p.Value.Text));
                dialog.DialogResult=true;
            }
            catch (Exception ex) { error.Text=ex.Message; }
        };
        if (dialog.ShowDialog()!=true) return;
        Refresh(field);
        Status.Text="Updated "+field.Path;
    });

    private void DeleteClick(object sender,RoutedEventArgs e) => Run(() =>
    {
        if (Layers.SelectedItem is not TreeViewItem selected) return;
        var fields = new List<Field>();
        var values = new List<ValueRow>();
        void Gather(TreeViewItem item)
        {
            if (item.Tag is Field f) fields.Add(f);
            if (item.Tag is ValueRow value) values.Add(value);
            foreach (TreeViewItem child in item.Items) Gather(child);
        }
        Gather(selected);
        var run = _doc.Runs.FirstOrDefault(r=>r.Title==selected.Tag as string);
        var extra = _doc.IncludingDependents(fields).Except(fields).ToList();
        var question = $"Delete {selected.Header}?\n\n{fields.Count} fields and {values.Count} values.";
        if (extra.Count>0)
            question += $"\n\nThis also deletes {extra.Count} dependent live fields.\n"+
                string.Join("\n",extra.Take(8).Select(f=>f.Path))+(extra.Count>8 ? "\n…" : "");
        if (run?.HasTemplate==true) question+="\nThe group's original file template will also be removed.";
        if (MessageBox.Show(this,question+"\n\nYou can undo this change.","Delete selection",
            MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        _doc.Delete(fields,run?.Id ?? values.FirstOrDefault()?.RunId,values.Select(v=>v.Value.Name),run!=null);
        Refresh();
        Status.Text="Selection deleted. Ctrl+Z restores it.";
    });
}
