using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Presentation;
using StrataGraph.Engine.Workflow;
using Microsoft.Win32;

namespace StrataGraph.ViewModels;

/// <summary>
/// Main-window view model: owns the engine <see cref="Graph"/>, its observable view, the node
/// registry (palette), the evaluator (Run), and workflow file I/O (New/Open/Save). All structural
/// edits go through the <see cref="ObservableGraph"/> so the canvas stays in sync; the engine graph
/// is the single source of truth for content.
/// </summary>
public class EditorViewModel : INotifyPropertyChanged
{
    private readonly NodeRegistry _registry = StandardNodes.Create();
    private Graph _graph;
    private ObservableGraph _observable;
    private GraphEvaluator _evaluator;
    private string? _filePath;
    private string _status = "Ready. Add nodes from the palette, wire them together, then press Run.";
    private string _selectionTitle = "";
    private string _selection = "No selection.";
    private string _selectionDescription = "";
    private List<ParameterEditor> _parameterEditors = new();
    private int _addCounter;
    private string _deleteLabel = "Remove node";
    private readonly ObservableCollection<GlobalEntry> _globals = new();
    private readonly ObservableCollection<RegisteredWorkflow> _savedWorkflows = new();
    private RegisteredWorkflow? _selectedSavedWorkflow;
    private readonly WorkflowNodeTemplateRegistry _workflowTemplates = new();

    public EditorViewModel()
    {
        _graph = new Graph();
        _observable = new ObservableGraph(_graph);
        _evaluator = new GraphEvaluator(_graph);
        _observable.PropertyChanged += OnObservablePropertyChanged;
        _observable.Nodes.CollectionChanged += OnObservableNodesChanged;
        // No automatic evaluation: connecting, rewiring, or committing a parameter never runs the
        // graph. The workflow only evaluates when the user explicitly runs it (Run / F5).

        NewCommand = new RelayCommand(_ => New());
        OpenCommand = new RelayCommand(_ => Open());
        SaveCommand = new RelayCommand(_ => Save(), _ => _graph.Nodes.Count > 0);
        SaveAsCommand = new RelayCommand(_ => SaveAs(), _ => _graph.Nodes.Count > 0);
        RunCommand = new RelayCommand(_ => { _ = RunAsync(); }, _ => _graph.Nodes.Count > 0);
        AddNodeCommand = new RelayCommand(p => AddNode(p as NodeType), p => p is NodeType);
        DeleteSelectedCommand = new RelayCommand(_ => DeleteSelected(), _ => CanDelete);
        ApplyParametersCommand = new RelayCommand(_ => ApplyParameters(),
                                               _ => _observable.SelectedNode is not null && _parameterEditors.Count > 0);
        AddGlobalCommand = new RelayCommand(_ => AddGlobal());
        RemoveGlobalCommand = new RelayCommand(p => RemoveGlobal(p as GlobalEntry), p => p is GlobalEntry);
        MoveGlobalUpCommand = new RelayCommand(p => MoveGlobal(p as GlobalEntry, -1), p => p is GlobalEntry);
        MoveGlobalDownCommand = new RelayCommand(p => MoveGlobal(p as GlobalEntry, +1), p => p is GlobalEntry);
        SetGlobalTypeCommand = new RelayCommand(p => SetGlobalType(p as GlobalEntry, p is GlobalEntryTypeOption opt ? opt.Type : null),
                                               p => p is GlobalEntryTypeOption);
        CommitGlobalNameCommand = new RelayCommand(p => CommitGlobalName(p as GlobalEntry), p => p is GlobalEntry);
        TogglePinCommand = new RelayCommand(p => TogglePinParameter(p as ParameterEditor), p => p is ParameterEditor);
        BrowsePathCommand = new RelayCommand(BrowsePath, p => p is ParameterEditor or GlobalEntry);
        ApplyOneCommand = new RelayCommand(p => ApplyOne(p as ParameterEditor), p => p is ParameterEditor);
        ApplyValueHostCommand = new RelayCommand(p => ApplyValueHost(p as IValueEditorHost), p => p is IValueEditorHost);
        RefreshRegistryCommand = new RelayCommand(_ => RefreshRegistry());
        SaveToRegistryCommand = new RelayCommand(_ => SaveToRegistry(), _ => _graph.Nodes.Count > 0);
        LoadFromRegistryCommand = new RelayCommand(_ => LoadFromRegistry(), _ => SelectedSavedWorkflow is not null);
        DeleteFromRegistryCommand = new RelayCommand(_ => DeleteFromRegistry(), _ => SelectedSavedWorkflow is not null);
        OpenRegistryFolderCommand = new RelayCommand(_ => OpenRegistryFolder());
        BoxSelectedWorkflowAsNodeCommand = new RelayCommand(p => BoxWorkflowAsNode(p as RegisteredWorkflow), p => p is RegisteredWorkflow);
        RefreshRegistry();

        BuildPalette();
    }

    // -- Palette filtering --------------------------------------------------

    private string _paletteFilter = "";

    /// <summary>
    /// The node palette filter text. Matching is case-insensitive and split into three tiers:
    /// a node whose category or name matches is shown at full strength; a node whose only match
    /// is its description is shown at reduced strength; a node that matches nothing is removed
    /// from the palette entirely (and categories left empty hide their header). An empty filter
    /// shows everything at full strength.
    /// </summary>
    public string PaletteFilter
    {
        get => _paletteFilter;
        set
        {
            var next = value ?? "";
            if (string.Equals(_paletteFilter, next, StringComparison.Ordinal)) return;
            _paletteFilter = next;
            BuildPalette();
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// (Re)builds the palette from the registry, applying the current <see cref="PaletteFilter"/>:
    /// groups are ordered by name, each node entry keeps its order within its group, and groups left
    /// empty by the filter are dropped (so their header disappears with them).
    /// </summary>
    private void BuildPalette()
    {
        var filter = _paletteFilter.Trim();
        var groups = _registry.All
            .GroupBy(t => t.Group)
            .Select(g => new NodeGroup(g.Key,
                g.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                 .Select(t => new NodeGroupEntry(t, PaletteMatch.Filter(t, filter)))
                 .ToList()))
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase);

        if (filter.Length == 0)
        {
            // No filter: every node is a full-strength match, and empty categories cannot occur.
            NodeGroups = groups.ToList();
            return;
        }

        // A category survives only when at least one of its nodes matches; its header vanishes with it.
        NodeGroups = groups.Where(g => g.NodeTypes.Any(e => e.Match != NodeMatch.None)).ToList();
    }

    // -- Commands -----------------------------------------------------------
    public ICommand NewCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand AddNodeCommand { get; }

    /// <summary>
    /// Returns the world-space centre of the currently visible canvas (pan + zoom aware), so palette
    /// nodes appear where you are looking. The hosting window wires this to the <see cref="StrataGraph.Controls.NodeCanvas"/>.
    /// </summary>
    public Func<Point>? ViewportCenterProvider { get; set; }
    public ICommand DeleteSelectedCommand { get; }
    public ICommand ApplyParametersCommand { get; }
    public ICommand AddGlobalCommand { get; }
    public ICommand RemoveGlobalCommand { get; }
    public ICommand MoveGlobalUpCommand { get; }
    public ICommand MoveGlobalDownCommand { get; }
    /// <summary>Changes a global's data type (its value is re-coerced and its editor reset).</summary>
    public ICommand SetGlobalTypeCommand { get; }
    /// <summary>Commits a global's name box (Enter / focus-loss): renames it through the owning graph, re-pointing every pin that binds to it.</summary>
    public ICommand CommitGlobalNameCommand { get; }
    public ICommand TogglePinCommand { get; }
    public ICommand BrowsePathCommand { get; }
    public ICommand ApplyOneCommand { get; }

    /// <summary>Commits one value-editor row's edit (a node parameter or a global) — the shared Enter/commit path.</summary>
    public ICommand ApplyValueHostCommand { get; }

    // -- Workflow registry commands -----------------------------------------
    /// <summary>Re-lists the shared registry folder into <see cref="SavedWorkflows"/>.</summary>
    public ICommand RefreshRegistryCommand { get; }
    /// <summary>Stores the current graph into the registry under its name (prompted when unsaved/untitled).</summary>
    public ICommand SaveToRegistryCommand { get; }
    /// <summary>Loads the selected registry workflow into the editor.</summary>
    public ICommand LoadFromRegistryCommand { get; }
    /// <summary>Deletes the selected registry workflow from the registry folder.</summary>
    public ICommand DeleteFromRegistryCommand { get; }
    /// <summary>Opens the registry folder in Explorer, so files can be managed outside the editor too.</summary>
    public ICommand OpenRegistryFolderCommand { get; }
    /// <summary>Boxes the selected registry workflow as a reusable node in the current graph.</summary>
    public ICommand BoxSelectedWorkflowAsNodeCommand { get; }

    /// <summary>The workflows available in the shared registry folder (name-keyed, no file dialogs needed).</summary>
    public ObservableCollection<RegisteredWorkflow> SavedWorkflows => _savedWorkflows;

    /// <summary>The registry workflow selected in the Workflows tab list.</summary>
    public RegisteredWorkflow? SelectedSavedWorkflow
    {
        get => _selectedSavedWorkflow;
        set { _selectedSavedWorkflow = value; OnPropertyChanged(); CommandManager.InvalidateRequerySuggested(); }
    }

    // -- Live image previews ------------------------------------------------
    /// <summary>Raised after a run has finished (whether fully or partially), on the UI thread. Lets live views (image thumbnails, an open preview window) refresh.</summary>
    public event EventHandler? RunCompleted;

    /// <summary>The last computed value of an output port on a node (null when the node has not been computed yet).</summary>
    public object? GetNodeOutput(StrataGraph.Engine.Presentation.ObservableNode node, string outputName)
        => _evaluator.TryGetOutput(node.Node, outputName);

    // -- Bindable state -----------------------------------------------------
    /// <summary>The node palette grouped by family (the "Nodes" tab): one header per node type family.</summary>
    public IReadOnlyList<NodeGroup> NodeGroups
    {
        get => _nodeGroups;
        private set { _nodeGroups = value; OnPropertyChanged(); }
    }
    private IReadOnlyList<NodeGroup> _nodeGroups = Array.Empty<NodeGroup>();
    public ObservableGraph Observable => _observable;

    /// <summary>
    /// Binding target for the Selected tab's per-node controls: a user-supplied display name
    /// (TextBox) and a hide-unconnected-plugs toggle (CheckBox). Null when nothing is selected,
    /// which collapses the two controls via the style triggers in the tab.
    /// </summary>
    public NodeEditInfo? SelectedEditInfo => _observable.SelectedEditInfo;
    public string Status { get => _status; private set { _status = value; OnPropertyChanged(); } }
    public string SelectionTitle { get => _selectionTitle; private set { _selectionTitle = value; OnPropertyChanged(); } }
    public string Selection { get => _selection; private set { _selection = value; OnPropertyChanged(); } }
    public string SelectionDescription { get => _selectionDescription; private set { _selectionDescription = value; OnPropertyChanged(); } }
    public IReadOnlyList<ParameterEditor> ParameterEditors
    {
        get => _parameterEditors;
        private set { _parameterEditors = value.ToList(); OnPropertyChanged(); }
    }
    public string? FilePath { get => _filePath; private set { _filePath = value; OnPropertyChanged(); } }
    public bool CanDelete => _observable.SelectedNode is not null || _observable.SelectedConnection is not null;
    public ObservableCollection<GlobalEntry> Globals => _globals;
    public string DeleteLabel { get => _deleteLabel; private set { _deleteLabel = value; OnPropertyChanged(); } }

    // -- Workflow lifecycle -------------------------------------------------
    public void New()
    {
        SetGraph(new Graph { Name = "Untitled" });
        _filePath = null;
        OnPropertyChanged(nameof(FilePath));
        Status = "New workflow. Add nodes from the palette.";
    }

    private void SetGraph(Graph graph)
    {
        _observable.PropertyChanged -= OnObservablePropertyChanged;
        _observable.Nodes.CollectionChanged -= OnObservableNodesChanged;
        _graph = graph;
        OnPropertyChanged(nameof(Category));
        _observable = new ObservableGraph(graph);
        _observable.PropertyChanged += OnObservablePropertyChanged;
        _observable.Nodes.CollectionChanged += OnObservableNodesChanged;
        _evaluator = new GraphEvaluator(graph);
        _addCounter = 0;
        ReloadGlobals();
        RefreshGlobalTypeOptions();
        OnPropertyChanged(nameof(Observable));
        UpdateSelection();
        CommandManager.InvalidateRequerySuggested();
    }

    public void Open()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open workflow",
            Filter = "Workflow (*.sgwf, *.json)|*.sgwf;*.json|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var issues = new List<string>();
            var graph = WorkflowSerializer.Load(dlg.FileName, _registry, issues.Add);
            SetGraph(graph);
            _filePath = dlg.FileName;
            OnPropertyChanged(nameof(FilePath));
            Status = issues.Count == 0
                ? $"Opened {Path.GetFileName(dlg.FileName)} ({graph.Nodes.Count} node(s))."
                : $"Opened {Path.GetFileName(dlg.FileName)} with {issues.Count} skipped item(s): {string.Join(" ", issues)}";
        }
        catch (Exception ex)
        {
            Status = "Open failed: " + ex.GetBaseException().Message;
        }
    }

    public void Save()
    {
        if (string.IsNullOrEmpty(_filePath)) { SaveAs(); return; }
        DoSave(_filePath);
    }

    public void SaveAs()
    {
        var dlg = new SaveFileDialog
        {
            Title = "Save workflow",
            Filter = "Workflow (*.sgwf, *.json)|*.sgwf;*.json|All files (*.*)|*.*",
            DefaultExt = "sgwf",
            FileName = string.IsNullOrEmpty(_filePath) ? "workflow.sgwf" : Path.GetFileName(_filePath),
        };
        if (dlg.ShowDialog() != true) return;
        DoSave(dlg.FileName);
    }

    private void DoSave(string path)
    {
        try
        {
            WorkflowSerializer.Save(_graph, path);
            _filePath = path;
            OnPropertyChanged(nameof(FilePath));
            Status = $"Saved {Path.GetFileName(path)}.";
        }
        catch (Exception ex)
        {
            Status = "Save failed: " + ex.GetBaseException().Message;
        }
    }

    // -- Workflow registry (name-keyed pool, no file dialogs) --------------

    /// <summary>Re-lists the registry folder into <see cref="SavedWorkflows"/>.</summary>
    public IEnumerable<WorkflowCategory> Categories => Enum.GetValues<WorkflowCategory>();
    public WorkflowCategory Category
    {
        get => _graph.Category;
        set { _graph.Category = value; OnPropertyChanged(); }
    }
    public void RefreshRegistry()
    {
        try
        {
            _savedWorkflows.Clear();
            foreach (var workflow in WorkflowRegistryStore.List().OrderBy(w => w.Category))
                _savedWorkflows.Add(workflow);
        }
        catch (Exception ex)
        {
            Status = "Registry unavailable: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>Stores the current graph into the registry under a name (prompted; defaults to the file name or graph name).</summary>
    public void SaveToRegistry()
    {
        string suggested;
        if (_graph.Name is { Length: > 0 } graphName && graphName != "Untitled")
            suggested = graphName;
        else if (_filePath is { Length: > 0 } path)
            suggested = Path.GetFileNameWithoutExtension(path);
        else
            suggested = "";
        var name = PromptForRegistryName(suggested);
        if (string.IsNullOrWhiteSpace(name)) return;   // cancelled
        try
        {
            var existing = _savedWorkflows.FirstOrDefault(w => string.Equals(w.Key, WorkflowRegistryStore.KeyFor(name),StringComparison.OrdinalIgnoreCase));
            if (existing != null && MessageBox.Show($"Replace {existing.Category} workflow '{existing.Name}'?",
                "Save workflow",MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _graph.Name = name;
            WorkflowRegistryStore.Save(name, _graph, existing?.Description);
            RefreshRegistry();
            SelectedSavedWorkflow = _savedWorkflows.FirstOrDefault(w =>
                string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
            Status = $"Saved '{name}' to the workflow registry ({WorkflowRegistryStore.GetRegistryDirectory()}).";
        }
        catch (Exception ex)
        {
            Status = "Registry save failed: " + ex.GetBaseException().Message;
        }
    }

    private static string PromptForRegistryName(string suggested)
    {
        var dialog = new Window
        {
            Title = "Save workflow to registry",
            Width = 360,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
        };
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = "Registry name:", Margin = new Thickness(0, 0, 0, 4) });
        var box = new TextBox { Text = suggested };
        panel.Children.Add(box);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };
        var ok = new Button { Content = "Save", Width = 80, Margin = new Thickness(0, 0, 6, 0), IsDefault = true };
        var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        box.Loaded += (_, _) => { box.SelectAll(); box.Focus(); };
        ok.Click += (_, _) => dialog.DialogResult = true;
        return dialog.ShowDialog() == true ? box.Text.Trim() : "";
    }

    /// <summary>Loads the selected registry workflow into the editor (replacing the current graph).</summary>
    public void LoadFromRegistry()
    {
        var entry = SelectedSavedWorkflow;
        if (entry is null) return;
        try
        {
            var issues = new List<string>();
            var graph = WorkflowSerializer.Load(entry.FilePath, _registry, issues.Add);
            SetGraph(graph);
            _filePath = null;
            OnPropertyChanged(nameof(FilePath));
            Status = issues.Count == 0
                ? $"Loaded registry workflow '{entry.Name}' ({graph.Nodes.Count} node(s))."
                : $"Loaded registry workflow '{entry.Name}' with {issues.Count} skipped item(s): {string.Join(" ", issues)}";
        }
        catch (Exception ex)
        {
            Status = "Registry load failed: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>Deletes the selected registry workflow from the registry folder.</summary>
    public void DeleteFromRegistry()
    {
        var entry = SelectedSavedWorkflow;
        if (entry is null) return;
        try
        {
            if (MessageBox.Show($"Delete '{entry.Name}' from the local registry?", "Delete workflow", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            if (WorkflowRegistryStore.Delete(entry.Name))
            {
                RefreshRegistry();
                Status = $"Deleted registry workflow '{entry.Name}'.";
            }
            else
            {
                Status = $"Registry workflow '{entry.Name}' was not found (refreshed the list).";
                RefreshRegistry();
            }
        }
        catch (Exception ex)
        {
            Status = "Registry delete failed: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>Opens the registry folder in Explorer.</summary>
    public void OpenRegistryFolder()
    {
        try
        {
            var dir = WorkflowRegistryStore.GetRegistryDirectory();
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Status = "Could not open the registry folder: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>
    /// Boxes a registered workflow as a reusable node in the current graph: its globals become the node's
    /// input pins and its named outputs become output plugs. The node's type is materialized once per
    /// workflow (a per-instance <see cref="WorkflowNodeType"/>), so adding the same workflow twice reuses
    /// the shape. A reference cycle — boxing a workflow that (transitively) contains itself — is rejected.
    /// </summary>
    public void BoxWorkflowAsNode(RegisteredWorkflow? entry)
    {
        if (entry is null) return;
        try
        {
            // Load the boxed workflow's shape: its globals are the node's inputs, its named outputs its outputs.
            var template = EnsureWorkflowTemplate(entry, out var graph);
            if (_workflowTemplates.HasCycle(template.Id, _graph))
            {
                Status = $"'{entry.Name}' would create a reference cycle (it references itself); not boxed.";
                return;
            }

            var type = new WorkflowNodeType(template);
            // Place the node in the middle of the current view (pan + zoom aware) so it is always visible.
            Point c = ViewportCenterProvider is not null ? ViewportCenterProvider() : new Point(640, 360);
            int step = (_addCounter++ % 6) * 34;
            _observable.AddNode(type, c.X - 120 + step, c.Y - 80 + step);
            Status = $"Boxed '{entry.Name}' as a node ({template.Inputs.Count} input(s), {template.Outputs.Count} output(s)).";
            CommandManager.InvalidateRequerySuggested();
        }
        catch (Exception ex)
        {
            Status = "Box workflow failed: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>
    /// Loads the registered workflow <paramref name="entry"/> and returns (or creates) its boxed-workflow
    /// template — the node's port shape (one input per global, one output per named output). The template's
    /// graph factory re-loads the workflow from disk on each instantiation, so the boxed node always runs
    /// the workflow's current on-disk content. The loaded <paramref name="graph"/> is returned for the
    /// caller's inspection (it is not retained).
    /// </summary>
    private WorkflowNodeTemplate EnsureWorkflowTemplate(RegisteredWorkflow entry, out Graph graph)
    {
        graph = WorkflowSerializer.Load(entry.FilePath, _registry, _ => { })
            ?? throw new InvalidOperationException($"Registry workflow '{entry.Name}' could not be loaded.");

        if (_workflowTemplates.Contains(entry.Name))
            return _workflowTemplates[entry.Name];

        var template = new WorkflowNodeTemplate(entry.Name, entry.Name, entry.Description,
            MaterializeInputSpecs(graph), MaterializeOutputSpecs(graph))
        {
            // Each boxed node instance re-loads the workflow from disk, so it always reflects current content.
            Template = () => WorkflowSerializer.Load(entry.FilePath, _registry, _ => { }) ?? new Graph(),
        };
        _workflowTemplates.Add(template);
        return template;
    }

    /// <summary>The node's input port specs: one per global of the boxed workflow (its named inputs).</summary>
    private static IReadOnlyList<PortSpec> MaterializeInputSpecs(Graph graph) => graph.Globals
        .Select(g => new PortSpec(g.Name, g.DataType, g.Value, g.Editor, $"Global input '{g.Name}' of the boxed workflow."))
        .ToList();

    /// <summary>
    /// The node's output port specs: one per named output of the boxed workflow. Each is an Any-typed plug
    /// (the workflow's <see cref="OutputNode"/> exposes any value), named after the output.
    /// </summary>
    private static IReadOnlyList<PortSpec> MaterializeOutputSpecs(Graph graph)
    {
        var specs = new List<PortSpec>();
        foreach (var node in graph.Nodes)
        {
            if (node.Type is not INamedOutputNodeType output) continue;
            var name = node.GetRawValue(output.NameParameter) as string;
            if (string.IsNullOrWhiteSpace(name)) continue;
            specs.Add(PortSpec.Any(name, $"Named output '{name}' of the boxed workflow."));
        }
        return specs;
    }

    // -- Editing ------------------------------------------------------------
    public void AddNode(NodeType? type)
    {
        if (type is null) return;
        // Place the node in the middle of the current view (pan + zoom aware) so it is always visible.
        Point c = ViewportCenterProvider is not null ? ViewportCenterProvider() : new Point(640, 360);
        int step = (_addCounter++ % 6) * 34;                 // cascade successive nodes a little
        _observable.AddNode(type, c.X - 120 + step, c.Y - 80 + step);
        Status = $"Added '{type.Name}'.";
        CommandManager.InvalidateRequerySuggested();
    }

    public void DeleteSelected()
    {
        if (_observable.SelectedNode is { } node)
        {
            _observable.RemoveNode(node);
            Status = $"Deleted '{node.Title}'.";
        }
        else if (_observable.SelectedConnection is { } conn)
        {
            _observable.Disconnect(conn.Target);
            Status = "Disconnected.";
        }
        CommandManager.InvalidateRequerySuggested();
    }

    public void ApplyParameters()
    {
        if (_observable.SelectedNode is not { } node) return;
        int applied = 0;
        string? firstProblem = null;
        foreach (var pe in _parameterEditors)
        {
            if (pe.IsPinned) continue; // already bound to a global; leave it
            try
            {
                if (pe.IsEnum)
                {
                    var value = EnumEditors.BuildEnumValue(pe.EnumType!, pe.EnumOptions, pe.SelectedEnumOption, pe.IsFlags);
                    if (value is null) continue; // nothing selected (e.g. an empty [Flags] choice)
                    node.Node.SetValue(pe.ParamName, value);
                }
                else
                {
                    string text = pe.Text ?? "";
                    if (text.StartsWith('$'))
                        PinParameterTo(node.Node, pe.ParamName, text.Substring(1));
                    else
                        node.Node.SetValue(pe.ParamName, text);
                }
                applied++;
            }
            catch (Exception ex)
            {
                // One bad slot must not silently stop the rest: previously a failing min/max used
                // to abort the loop before colorMode was ever applied.
                firstProblem ??= $"'{pe.ParamName}': {ex.GetBaseException().Message}";
            }
        }
        Status = firstProblem is null
            ? $"Applied {applied} parameter(s) to '{node.Title}'."
            : $"Applied {applied} parameter(s) to '{node.Title}'; problem: {firstProblem}";
        UpdateSelection();
    }

    /// <summary>Applies a single slot's edited text to the node (pressing Enter in a field).</summary>
    private void ApplyOne(ParameterEditor? pe)
    {
        if (pe is null || pe.Node is not Node node) return;
        // A pinned slot normally refuses a literal edit — but a "$name" entry renames the pin itself
        // (re-pointing every GlobalReference that binds the old name), so that path stays open.
        var text = (pe.Text ?? string.Empty).Trim();
        if (pe.IsPinned && !text.StartsWith('$'))
        {
            Status = $"'{pe.ParamName}' is pinned to '{pe.PinnedTo}'; unpin it to edit the value.";
            return;
        }

        if (pe.IsEnum)
        {
            var value = EnumEditors.BuildEnumValue(pe.EnumType!, pe.EnumOptions, pe.SelectedEnumOption, pe.IsFlags);
            if (value is null)
            {
                Status = $"'{pe.ParamName}': no value selected.";
                return;
            }
            if (Equals(node.GetRawValue(pe.ParamName), value))
                return; // unchanged (e.g. the initial selection bind) - skip a needless rebuild
            try
            {
                node.SetValue(pe.ParamName, value);
                Status = $"'{pe.ParamName}' applied.";
            }
            catch (Exception ex)
            {
                Status = $"'{pe.ParamName}': {ex.GetBaseException().Message}";
                return;
            }
            UpdateSelection();
            CommandManager.InvalidateRequerySuggested();
            return;
        }

        if (!pe.IsValid)
        {
            Status = $"'{pe.ParamName}': {pe.ErrorMessage}";
            return;
        }

        try
        {
            if (text.StartsWith('$'))
            {
                PinParameterTo(node, pe.ParamName, text.Substring(1));
            }
            else if (text.Length > 0)
            {
                node.SetValue(pe.ParamName, text);
            }
            else
            {
                var spec = node.Type.Inputs.FirstOrDefault(p => p.Name == pe.ParamName);
                if (spec is { DefaultValue: not null })
                {
                    node.SetValue(pe.ParamName, spec.DefaultValue);
                }
                else
                {
                    Status = $"'{pe.ParamName}' is empty.";
                    return;
                }
            }
            Status = $"'{pe.ParamName}' applied.";
        }
        catch (Exception ex)
        {
            Status = $"'{pe.ParamName}': {ex.GetBaseException().Message}";
            return;
        }
        UpdateSelection();
        CommandManager.InvalidateRequerySuggested();
    }

    // -- Run ----------------------------------------------------------------
    /// <summary>
    /// Runs the workflow through the engine's single headless path (<see cref="WorkflowRunner"/>), so the
    /// editor, a CLI host, and a sub-workflow node all share one execution. Per-node problems are reported
    /// in the status; a partially-wired workflow still evaluates the parts that are ready.
    /// </summary>
    public async Task RunAsync()
    {
        Status = "Running…";
        var sw = Stopwatch.StartNew();
        if (_graph.Nodes.Count == 0)
        {
            Status = "Nothing to run (no nodes).";
            return;
        }

        // Pass our own evaluator so results land in the same instance the live previews read through
        // (GetNodeOutput); a fresh evaluator would leave those previews empty.
        var result = await WorkflowRunner.RunAsync(_graph, _evaluator);
        Status = result.Errors.Count == 0
            ? $"Ran {result.RanNodes}/{result.TotalNodes} node(s) in {sw.ElapsedMilliseconds} ms."
            : $"Ran {result.RanNodes}/{result.TotalNodes} node(s); first problem: {result.Errors[0]}";
        RunCompleted?.Invoke(this, EventArgs.Empty);
    }

    // -- Selection ----------------------------------------------------------
    private void OnObservablePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ObservableGraph.SelectedNode) ||
            e.PropertyName == nameof(ObservableGraph.SelectedConnection))
        {
            UpdateSelection();
        }
        else if (e.PropertyName == nameof(ObservableNode.CustomName) &&
                 ReferenceEquals(sender, _observable.SelectedNode))
        {
            // The Selected tab's title mirrors the selected node's display name (its custom name
            // when set, otherwise the type name) — keep it in sync as the user renames the node.
            if (_observable.SelectedNode is { } node)
                SelectionTitle = string.IsNullOrEmpty(node.CustomName) ? node.Title : node.CustomName;
        }
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// Rebuilds the global type combo whenever the graph's node set changes: a node added or removed
    /// may introduce (or retire) an input-plug type the combo should offer. Kept in sync with the
    /// current <see cref="_observable"/> in <see cref="SetGraph"/>.
    /// </summary>
    private void OnObservableNodesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        => RefreshGlobalTypeOptions();

    private void UpdateSelection()
    {
        if (_observable.SelectedNode is { } node)
        {
            SelectionTitle = string.IsNullOrEmpty(node.CustomName) ? node.Title : node.CustomName;
            SelectionDescription = node.Node.Type.Description ?? "";
            Selection = $"Node '{node.Id}' — {node.Node.Type.Id}";
            _parameterEditors = node.Node.Type.Inputs
                .Where(spec => spec.IsSettable)
                .Select(spec => BuildParameterEditor(node.Node, spec))
                .ToList();
            DeleteLabel = "Remove node";
        }
        else if (_observable.SelectedConnection is { } conn)
        {
            SelectionTitle = "Connection";
            SelectionDescription = "";
            Selection = $"{conn.SourceNode.Title} · {conn.Source.Name}  →  {conn.TargetNode.Title} · {conn.Target.Name}";
            _parameterEditors = new List<ParameterEditor>();
            DeleteLabel = "Disconnect";
        }
        else
        {
            SelectionTitle = "";
            SelectionDescription = "";
            Selection = "No selection.";
            _parameterEditors = new List<ParameterEditor>();
            DeleteLabel = "Remove node";
        }
        OnPropertyChanged(nameof(ParameterEditors));
        OnPropertyChanged(nameof(SelectedEditInfo));
        CommandManager.InvalidateRequerySuggested();
    }

    private static ParameterEditor BuildParameterEditor(Node node, PortSpec spec)
    {
        var raw = node.GetRawValue(spec.Name);
        var reference = raw as GlobalReference;
        bool pinned = reference is not null;
        string text = pinned ? "$" + reference.Name : DisplayValue(raw, spec);
        var filePath = spec.Editor as FilePathEditor;
        var pe = new ParameterEditor
        {
            Name = spec.Name,
            ParamName = spec.Name,
            TypeName = spec.TypeName,
            Description = spec.Description ?? string.Empty,
            Editor = spec.Editor,
            Node = node,
            Text = text,
            IsPinned = pinned,
            PinnedTo = pinned ? reference.Name : string.Empty,
            CanBrowse = filePath is not null,
            IsSave = filePath?.IsSave ?? false,
            IsDirectory = filePath?.IsDirectory ?? false,
        };

        // Enum slots render as a combo (single-select) or a checkbox multi-select ([Flags]); the
        // options are discovered generically from the slot's enum type at edit time.
        if (spec.Editor is EnumEditor && spec.DataType.IsEnum)
        {
            pe.IsEnum = true;
            pe.EnumType = spec.DataType;
            (pe.EnumOptions, pe.SelectedEnumOption, pe.IsFlags) =
                EnumEditors.BuildEnumOptions(spec.DataType, ResolveEnumCurrent(node, spec, raw, pinned));
            if (pe.IsFlags)
            {
                pe.FlagsSummary = EnumEditors.ComputeFlagsSummary(pe.EnumOptions);
                foreach (var opt in pe.EnumOptions)
                    opt.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(EnumOption.IsChecked))
                            pe.FlagsSummary = EnumEditors.ComputeFlagsSummary(pe.EnumOptions);
                    };
            }
        }
        return pe;
    }

    /// <summary>Resolves the slot's current value to the enum type (a pin reads through to its global; best effort).</summary>
    private static object? ResolveEnumCurrent(Node node, PortSpec spec, object? raw, bool pinned)
    {
        try
        {
            object? value = pinned ? node.GetValue(spec.Name) : raw;
            if (value is not null && value.GetType() != spec.DataType)
                value = ValueConvert.Change(value, spec.DataType);
            return value;
        }
        catch { return null; }
    }

    /// <summary>Public entry point for committing one parameter (Enter, combo selection, [Flags] toggle-close).</summary>
    public void ApplyParameter(ParameterEditor? pe) => ApplyOne(pe);

    /// <summary>
    /// Commits one value-editor row's edit, whether it is a node parameter or a workflow global — the single
    /// entry point the shared value-editor XAML routes to (Enter key, combo selection, [Flags] toggle-close).
    /// </summary>
    public void ApplyValueHost(IValueEditorHost? host)
    {
        switch (host)
        {
            case ParameterEditor pe: ApplyParameter(pe); break;
            case GlobalEntry ge: ApplyGlobal(ge); break;
        }
    }

    /// <summary>Commits a global's edited value (its enum selection, [Flags] choice, or text) back to the engine variable.</summary>
    private void ApplyGlobal(GlobalEntry? ge)
    {
        if (ge is null) return;
        try
        {
            if (ge.IsEnum)
            {
                var value = EnumEditors.BuildEnumValue(ge.EnumType!, ge.EnumOptions, ge.SelectedEnumOption, ge.IsFlagsEnum);
                if (value is not null)
                {
                    ge.Variable.Value = value;
                    if (ge.IsFlagsEnum)
                        ge.FlagsSummary = EnumEditors.ComputeFlagsSummary(ge.EnumOptions);
                }
            }
        }
        catch (Exception ex)
        {
            Status = ex.GetBaseException().Message;
        }
        finally
        {
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Public entry point for the global row's type combo (see <c>MainWindow.GlobalTypeCombo_SelectionChanged</c>):
    /// applies the row's currently selected type option.
    /// </summary>
    public void ApplyGlobalType(GlobalEntry? entry) => SetGlobalType(entry, entry?.SelectedTypeOption?.Type);

    private static string DisplayValue(object? raw, PortSpec spec)
    {
        if (raw is not null)
        {
            try { return raw.ToString() ?? string.Empty; } catch { return string.Empty; }
        }
        return spec.DefaultValue?.ToString() ?? string.Empty;
    }


    // -- INotifyPropertyChanged ---------------------------------------------
    // -- Globals (work panel) -----------------------------------------------
    private void ReloadGlobals()
    {
        _globals.Clear();
        foreach (var g in _graph.Globals)
        {
            // Older graphs may have kept the editor only on the file pin.
            if (g.DataType == typeof(string) && g.Editor == null)
            {
                var pickers = (from node in _graph.Nodes
                               from slot in node.Type.Inputs
                               where slot.Editor is FilePathEditor &&
                                   node.GetRawValue(slot.Name) is GlobalReference pin &&
                                   string.Equals(pin.Name,g.Name,StringComparison.OrdinalIgnoreCase)
                               select (FilePathEditor)slot.Editor!)
                    .DistinctBy(e=>(e.IsDirectory,e.IsSave,e.Filter)).ToArray();
                if (pickers.Length == 1) g.Editor = pickers[0];
            }
            _globals.Add(new GlobalEntry(g, GlobalTypeOptions));
        }
        CommandManager.InvalidateRequerySuggested();
    }

    private void AddGlobal()
    {
        var variable = new GlobalVariable
        {
            Name = "",   // an empty name makes Graph.AddGlobal assign a unique "global_N" that avoids collisions
            DataType = typeof(string),
            Value = string.Empty,
        };
        try
        {
            _graph.AddGlobal(variable);
        }
        catch (Exception ex)
        {
            Status = "Add global failed: " + ex.GetBaseException().Message;
            return;
        }
        _globals.Add(new GlobalEntry(variable, GlobalTypeOptions));
        Status = $"Added global '{variable.Name}' — pin a node input to it from the Selected tab.";
        CommandManager.InvalidateRequerySuggested();
    }

    private void RemoveGlobal(GlobalEntry? entry)
    {
        if (entry is null) return;
        var name = entry.Variable.Name;
        // Unpin any node inputs bound to this global so we don't leave dangling references
        // (a pinned input whose global is missing would otherwise fail at run time).
        foreach (var node in _graph.Nodes)
        {
            foreach (var spec in node.Type.Inputs)
            {
                if (node.GetRawValue(spec.Name) is GlobalReference { Name: var rn }
                    && string.Equals(rn, name, StringComparison.OrdinalIgnoreCase))
                {
                    node.SetValue(spec.Name, spec.DefaultValue ?? "");
                }
            }
        }
        entry.Variable.Owner = null; // detach: the variable no longer routes edits through the graph
        _graph.Globals.Remove(entry.Variable);
        _globals.Remove(entry);
        if (_observable.SelectedNode is not null) UpdateSelection();
        Status = $"Removed global '{name}' (unpinned any inputs that used it).";
        CommandManager.InvalidateRequerySuggested();
    }

    private void MoveGlobal(GlobalEntry? entry, int delta)
    {
        if (entry is null) return;
        int i = _globals.IndexOf(entry);
        int j = i + delta;
        if (i < 0 || j < 0 || j >= _globals.Count) return;
        _globals.Move(i, j);
        SyncGlobalsOrder();
    }

    private void SyncGlobalsOrder()
    {
        var ordered = _globals.Select(g => g.Variable).ToList();
        _graph.Globals.Clear();
        foreach (var g in ordered) _graph.Globals.Add(g);
    }

    /// <summary>
    /// The data types a global can be switched between from the work panel's type combo. Built the same
    /// way the Value-node family is: the types in use on the current graph's <b>input</b> plugs
    /// (<see cref="Graph.InputPlugTypes"/>) that support inline editing
    /// (<see cref="ValueNodeRegistration.CanProvideEditor"/> — the same editor-support list
    /// <see cref="ValueEditors.EditorFor"/> covers), de-duplicated, with the core primitives (text,
    /// Int32, Float64, Bool) always pinned at the top and enums sorted last by name. Recomputed when
    /// the graph is swapped (<see cref="SetGraph"/>) or nodes are added/removed, so a global can always
    /// be switched to any type its graph's nodes consume. Shared by every global row.
    /// </summary>
    public IReadOnlyList<GlobalEntryTypeOption> GlobalTypeOptions => _globalTypeOptions;
    private IReadOnlyList<GlobalEntryTypeOption> _globalTypeOptions = BuildGlobalTypeOptions(Array.Empty<Type>());

    private static IReadOnlyList<GlobalEntryTypeOption> BuildGlobalTypeOptions(IEnumerable<Type> inputPlugTypes)
    {
        // The editor-supporting subset of the graph's input-plug types, de-duplicated by Type;
        // enums sort last (by name) so the combo stays stable as the graph grows.
        var scanned = inputPlugTypes
            .Where(ValueNodeRegistration.CanProvideEditor)
            .Distinct()
            .Select(t => new GlobalEntryTypeOption("plug." + TypeDisplay.Name(t), t, TypeDisplay.Name(t)))
            .OrderByDescending(o => o.Type.IsEnum)
            .ThenBy(o => o.Label, StringComparer.Ordinal)
            .ToArray();

        // Core primitives first (they are what a workflow input realistically is), then any
        // editor-supporting type the graph's nodes introduce that is not already covered.
        var result = new List<GlobalEntryTypeOption>(CoreGlobalTypes.Length + scanned.Length);
        foreach (var (id, type, label) in CoreGlobalTypes)
            result.Add(new GlobalEntryTypeOption(id, type, label));
        foreach (var option in scanned)
            if (!result.Any(o => o.Type == option.Type))
                result.Add(option);
        return result;
    }

    private static readonly (string Id, Type Type, string Label)[] CoreGlobalTypes =
    {
        ("string", typeof(string), "Text"),
        ("int", typeof(int), "Int32"),
        ("float64", typeof(double), "Float64"),
        ("bool", typeof(bool), "Bool"),
    };

    /// <summary>
    /// Rebuilds <see cref="GlobalTypeOptions"/> from the current graph's input-plug types and notifies
    /// the view. Called when the graph is swapped (<see cref="SetGraph"/>) and whenever the node set
    /// changes (<see cref="OnObservableNodesChanged"/>), so the combo always offers the types the
    /// graph's nodes actually consume.
    /// </summary>
    private void RefreshGlobalTypeOptions()
    {
        var next = BuildGlobalTypeOptions(_graph.InputPlugTypes());
        if (ReferenceEquals(_globalTypeOptions, next)) return;
        _globalTypeOptions = next;
        foreach (var entry in _globals)
            entry.UpdateTypeOptions(next);
        OnPropertyChanged(nameof(GlobalTypeOptions));
    }

    /// <summary>Changes a global's data type: its value is re-coerced and its editor reset to the new type's default.</summary>
    private void SetGlobalType(GlobalEntry? entry, Type? type)
    {
        if (entry is null || type is null) return;
        try
        {
            entry.Variable.DataType = type; // routes through Graph.ChangeGlobalType → GlobalVariable.Retype
            entry.RebuildFromVariable();
            Status = $"'{entry.Name}' is now {TypeDisplay.Name(type)}.";
        }
        catch (Exception ex)
        {
            Status = $"Type change failed: {ex.GetBaseException().Message}";
        }
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// Commits a global's name box (Enter or focus-loss): renames it through the owning graph, which
    /// re-points every <see cref="GlobalReference"/> pin across the graph's nodes. An empty or
    /// duplicate name is reported in the status bar and the box reverts to the committed name.
    /// </summary>
    private void CommitGlobalName(GlobalEntry? entry)
    {
        if (entry is null) return;
        var typed = entry.Name?.Trim() ?? "";
        if (string.Equals(typed, entry.Variable.Name, StringComparison.Ordinal)) return;
        try
        {
            entry.Variable.Name = typed; // routes through Graph.RenameGlobal (re-points pins); throws on empty/duplicate
            entry.Name = entry.Variable.Name;
            Status = $"'{typed}' renamed; its pins follow automatically.";
        }
        catch (Exception ex)
        {
            Status = $"Rename failed: {ex.GetBaseException().Message}";
            entry.Name = entry.Variable.Name; // revert the box to the committed name
        }
        CommandManager.InvalidateRequerySuggested();
    }

    // -- Pin / unpin / browse (per node parameter) --------------------------
    private void TogglePinParameter(ParameterEditor? pe)
    {
        if (pe is null) return;
        try
        {
            if (pe.IsPinned) UnpinParameter(pe);
            else PinParameter(pe);
        }
        catch (Exception ex)
        {
            Status = $"Pin/unpin failed: {ex.Message}";
            UpdateSelection();
        }
        finally
        {
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void PinParameter(ParameterEditor? pe)
    {
        if (pe?.Node is not Node node) return;
        if (pe.IsPinned) { Status = $"'{pe.ParamName}' is already pinned."; return; }

        var spec = node.Type.Inputs.FirstOrDefault(p => p.Name == pe.ParamName);
        string globalName = $"global_{pe.ParamName}";
        GlobalVariable g = _graph.Globals.FirstOrDefault(x => string.Equals(x.Name, globalName, StringComparison.OrdinalIgnoreCase))
            ?? new GlobalVariable
            {
                Name = globalName,
                DataType = spec?.DataType ?? typeof(string),
                Value = spec?.DefaultValue,
                Editor = spec?.Editor,   // a pinned enum / number / file-path slot keeps its editor on the global
            };
        if (_graph.Globals.All(x => !string.Equals(x.Name, g.Name, StringComparison.OrdinalIgnoreCase)))
        {
            _graph.AddGlobal(g);
            _globals.Add(new GlobalEntry(g, GlobalTypeOptions));
        }
        node.SetValue(pe.ParamName, new GlobalReference(g.Name));
        Status = $"'{pe.ParamName}' pinned to global '{g.Name}'.";
        UpdateSelection();
    }


    private void PinParameterTo(Node node, string paramName, string globalName)
    {
        var trimmed = (globalName ?? "").Trim();
        if (trimmed.Length == 0) { Status = "Global name cannot be empty."; return; }

        var spec = node.Type.Inputs.FirstOrDefault(p => p.Name == paramName);
        var type = spec?.DataType ?? typeof(string);
        object? initial;
        try { initial = node.GetValue(paramName); } catch { initial = null; }

        var existing = _graph.Globals.FirstOrDefault(g => string.Equals(g.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            existing = new GlobalVariable { Name = trimmed, DataType = type, Value = initial, Editor = spec?.Editor };
            _graph.AddGlobal(existing);
            _globals.Add(new GlobalEntry(existing, GlobalTypeOptions));
        }
        node.SetValue(paramName, new GlobalReference(existing.Name));
        Status = $"'{paramName}' pinned to global '{existing.Name}'.";
        UpdateSelection();
        CommandManager.InvalidateRequerySuggested();
    }

    private void UnpinParameter(ParameterEditor? pe)
    {
        if (pe?.Node is not Node node) return;
        if (!pe.IsPinned) { Status = $"'{pe.ParamName}' is not pinned."; return; }

        var spec = node.Type.Inputs.FirstOrDefault(p => p.Name == pe.ParamName);
        object? literal = node.GetRawValue(pe.ParamName) is GlobalReference { } gr
            ? _graph.Globals.FirstOrDefault(g => string.Equals(g.Name, gr.Name, StringComparison.OrdinalIgnoreCase))?.Value
            : null;
        if (literal is null) literal = spec?.DefaultValue;
        if (literal is null) literal = SafeDefault(spec?.DataType ?? typeof(string));

        node.SetValue(pe.ParamName, literal);
        Status = $"'{pe.ParamName}' unpinned (set to a literal value).";
        UpdateSelection();
    }

    private static object SafeDefault(Type t)
    {
        if (t == typeof(string)) return string.Empty;
        if (t.IsEnum && Enum.GetValues(t) is { Length: > 0 } values) return values.GetValue(0);
        if (t == typeof(double)) return 0.0;
        if (t == typeof(float)) return 0f;
        if (t == typeof(bool)) return false;
        if (t == typeof(int)) return 0;
        if (t == typeof(long)) return 0L;
        if (t.IsValueType) return Activator.CreateInstance(t)!;
        return string.Empty;
    }

    private void BrowsePath(object? item)
    {
        var editor = item switch
        {
            GlobalEntry global => global.Variable.EffectiveEditor as FilePathEditor,
            ParameterEditor parameter => parameter.Editor as FilePathEditor,
            _ => null
        };
        if (editor == null) return;
        string path;
        if (editor.IsDirectory)
        {
            var folder = new OpenFolderDialog();
            if (folder.ShowDialog() != true) return;
            path = folder.FolderName;
        }
        else
        {
            FileDialog picker = editor.IsSave ? new SaveFileDialog() : new OpenFileDialog();
            picker.Filter = string.IsNullOrWhiteSpace(editor.Filter) ? "All files|*.*" : editor.Filter;
            if (picker.ShowDialog() != true) return;
            path = picker.FileName;
        }

        if (item is GlobalEntry selected)
        {
            selected.Text = path;
            Status = $"'{selected.Name}' set to {path}.";
            UpdateSelection();
            CommandManager.InvalidateRequerySuggested();
            return;
        }
        if (item is not ParameterEditor pe || _observable.SelectedNode is not { } sel) return;
        var node = sel.Node;
        var raw = node.GetRawValue(pe.ParamName);
        if (raw is GlobalReference { } gr)
        {
            var entry = _globals.FirstOrDefault(g => g.Variable.Name == gr.Name);
            if (entry is not null) entry.Text = path;
        }
        else
        {
            node.SetValue(pe.ParamName, path);
        }
        Status = $"'{pe.ParamName}' set to {path}.";
        UpdateSelection();
        CommandManager.InvalidateRequerySuggested();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A single editable parameter row in the "Selected" tab (value + pin-to-global + file browse).</summary>
public sealed class ParameterEditor : IValueEditorHost
{
    private string _text = "";
    private bool _isValid = true;
    private string _errorMessage = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; set; } = "";
    public string ParamName { get; set; } = "";
    public string TypeName { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsPinned { get; set; }
    public string PinnedTo { get; set; } = "";
    public bool CanBrowse { get; set; }
    public bool IsSave { get; set; }
    public bool IsDirectory { get; set; }
    public IValueEditor? Editor { get; set; }
    public Node? Node { get; set; }

    // Enum editing: a single-select combo for plain enums, a checkbox multi-select for [Flags].
    public bool IsEnum { get; set; }
    public bool IsFlags { get; set; }
    public IReadOnlyList<EnumOption> EnumOptions { get; set; } = Array.Empty<EnumOption>();
    public EnumOption? SelectedEnumOption { get; set; }
    private string _flagsSummary = "(none)";

    /// <summary>True for a plain (non-enum) field - drives the text box's visibility.</summary>
    public bool IsNotEnum => !IsEnum;
    /// <summary>True for a plain enum (single-select combo).</summary>
    public bool IsSingleEnum => IsEnum && !IsFlags;
    /// <summary>True for a [Flags] enum (checkbox multi-select combo).</summary>
    public bool IsFlagsEnum => IsFlags;
    /// <summary>Whether the value selector is interactive (disabled while the slot is pinned to a global).</summary>
    public bool IsEditorEnabled => !IsPinned;

    /// <summary>Live "Read, Write" (or "(none)") summary shown on the closed [Flags] combo.</summary>
    public string FlagsSummary
    {
        get => _flagsSummary;
        set { if (_flagsSummary == (value ?? "")) return; _flagsSummary = value ?? ""; OnPropertyChanged(nameof(FlagsSummary)); }
    }

    /// <summary>True when this slot expects a number (its editor is a <see cref="NumberEditor"/>).</summary>
    public bool IsNumeric => Editor is NumberEditor;

    /// <summary>The enum type when this slot is an enum editor (so the shared <see cref="EnumEditors"/> can build the value back).</summary>
    public Type? EnumType { get; set; }

    /// <summary>
    /// The field text. Validated as it changes (numeric slots must hold a well-formed number); raises
    /// <see cref="IsValid"/> and <see cref="ErrorMessage"/>.
    /// </summary>
    public string Text
    {
        get => _text;
        set
        {
            _text = value ?? "";
            UpdateValidation();
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged(nameof(IsValid));
            OnPropertyChanged(nameof(ErrorMessage));
        }
    }

    public bool IsValid => _isValid;
    public string ErrorMessage => _errorMessage;

    private void UpdateValidation()
    {
        var t = _text.Trim();
        if (t.Length == 0 || t.StartsWith('$'))
        {
            _isValid = true;
            _errorMessage = "";
            return;
        }
        if (IsNumeric && !double.TryParse(t, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
        {
            _isValid = false;
            _errorMessage = "Enter a valid number.";
            return;
        }
        _isValid = true;
        _errorMessage = "";
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One selectable entry in an enum editor: a defined value (plain enums) or a single flag ([Flags]
/// enums), with its display name and - for flags - its checked state.
/// </summary>
public sealed class EnumOption : INotifyPropertyChanged
{
    private bool _isChecked;

    /// <summary>The member name shown in the UI (e.g. <c>Hue</c>, or a single flag name for a [Flags] enum).</summary>
    public string Display { get; set; } = string.Empty;

    /// <summary>The boxed enum value this option represents.</summary>
    public object? Value { get; set; }

    /// <summary>For [Flags] editors, whether this flag is part of the current selection.</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set { if (_isChecked == value) return; _isChecked = value; OnPropertyChanged(); }
    }

    /// <summary>Rendered when shown as text (e.g. the closed combo button): the option's display name.</summary>
    public override string ToString() => Display;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One selectable data type in a global's type combo (its label and the Type it stands for).</summary>
public sealed record GlobalEntryTypeOption(string Id, Type Type, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// UI wrapper for an engine <see cref="GlobalVariable"/> in the "Globals" work panel. Implements the same
/// <see cref="IValueEditorHost"/> surface as <see cref="ParameterEditor"/>, so the shared value-editor XAML
/// template renders a global's value with the exact same text / enum / flags editors as a node parameter —
/// the fix for enum (and number/bool/file) globals having been plain, free-typed text.
/// </summary>
public sealed class GlobalEntry : IValueEditorHost
{
    private string _name;
    private string _text = "";
    private bool _isValid = true;
    private string _errorMessage = "";
    private string _flagsSummary = "(none)";
    private IReadOnlyList<EnumOption> _enumOptions = Array.Empty<EnumOption>();
    private EnumOption? _selectedEnumOption;
    private Type? _enumType;
    private bool _isFlags;
    private bool _canBrowse;
    private bool _isSave;
    private bool _isDirectory;
    private GlobalEntryTypeOption? _selectedTypeOption;
    private IReadOnlyList<GlobalEntryTypeOption> _typeOptions;

    public GlobalEntry(GlobalVariable variable, IReadOnlyList<GlobalEntryTypeOption> typeOptions)
    {
        Variable = variable ?? throw new ArgumentNullException(nameof(variable));
        _typeOptions = typeOptions ?? throw new ArgumentNullException(nameof(typeOptions));
        _name = variable.Name;
        RebuildFromVariable();
    }

    /// <summary>
    /// Re-reads the variable's current type/value into this row's cached editor state (the enum
    /// options, the text box, the browse flags). Called after the variable's type changes, so the row
    /// switches to the right control (text box ↔ enum combo) with the value re-coerced to the new type.
    /// </summary>
    public void RebuildFromVariable()
    {
        var editor = Variable.EffectiveEditor;
        _canBrowse = editor is FilePathEditor;
        _isSave = (editor as FilePathEditor)?.IsSave ?? false;
        _isDirectory = (editor as FilePathEditor)?.IsDirectory ?? false;
        _selectedTypeOption = _typeOptions.FirstOrDefault(o => o.Type == Variable.DataType);
        OnPropertyChanged(nameof(SelectedTypeOption));

        if (Variable.DataType.IsEnum && editor is EnumEditor)
        {
            _enumType = Variable.DataType;
            (_enumOptions, _selectedEnumOption, _isFlags) =
                EnumEditors.BuildEnumOptions(Variable.DataType, Variable.Value);
            _flagsSummary = _isFlags ? EnumEditors.ComputeFlagsSummary(_enumOptions) : "(none)";
            OnPropertyChanged(nameof(IsEnum));
            OnPropertyChanged(nameof(IsSingleEnum));
            OnPropertyChanged(nameof(IsFlagsEnum));
            OnPropertyChanged(nameof(IsNotEnum));
            OnPropertyChanged(nameof(EnumOptions));
            OnPropertyChanged(nameof(EnumType));
            OnPropertyChanged(nameof(SelectedEnumOption));
            OnPropertyChanged(nameof(FlagsSummary));
        }
        else
        {
            _enumType = null;
            _enumOptions = Array.Empty<EnumOption>();
            _selectedEnumOption = null;
            _isFlags = false;
            _text = Variable.Value?.ToString() ?? "";
            OnPropertyChanged(nameof(IsEnum));
            OnPropertyChanged(nameof(IsSingleEnum));
            OnPropertyChanged(nameof(IsFlagsEnum));
            OnPropertyChanged(nameof(IsNotEnum));
            OnPropertyChanged(nameof(Text));
        }
        OnPropertyChanged(nameof(CanBrowse));
        OnPropertyChanged(nameof(IsSave));
        OnPropertyChanged(nameof(IsDirectory));
        OnPropertyChanged(nameof(TypeName));
    }

    /// <summary>
    /// Points this row's type combo at a freshly rebuilt options list (the editor's
    /// <see cref="EditorViewModel.GlobalTypeOptions"/> is rebuilt when the graph's node set changes),
    /// then re-resolves the selected option against the new list. Called for every row on refresh, so a
    /// row never keeps a stale list whose options no longer match its variable's type.
    /// </summary>
    public void UpdateTypeOptions(IReadOnlyList<GlobalEntryTypeOption> typeOptions)
    {
        if (ReferenceEquals(_typeOptions, typeOptions)) return;
        _typeOptions = typeOptions;
        _selectedTypeOption = _typeOptions.FirstOrDefault(o => o.Type == Variable.DataType);
        OnPropertyChanged(nameof(SelectedTypeOption));
    }

    public GlobalVariable Variable { get; }
    public string TypeName => TypeDisplay.Name(Variable.DataType);

    /// <summary>
    /// The type-combo selection for this row (set by the view through <see cref="GlobalEntryTypeOption"/>'s
    /// record equality); <see cref="EditorViewModel.SetGlobalType"/> reads it when the combo's command fires.
    /// </summary>
    public GlobalEntryTypeOption? SelectedTypeOption
    {
        get => _selectedTypeOption;
        set { if (!ReferenceEquals(_selectedTypeOption, value)) { _selectedTypeOption = value; OnPropertyChanged(); } }
    }

    /// <summary>True when this global is rendered as an enum editor (single-select or [Flags]).</summary>
    public bool IsEnum => _enumType is not null;
    public bool IsSingleEnum => IsEnum && !_isFlags;
    public bool IsFlagsEnum => IsEnum && _isFlags;
    public bool IsNotEnum => !IsEnum;
    public bool IsEditorEnabled => true;
    public bool CanBrowse => _canBrowse;
    public bool IsSave => _isSave;
    public bool IsDirectory => _isDirectory;
    public Type? EnumType => _enumType;

    /// <summary>
    /// The global's name. Setting it renames the underlying variable through its owning graph, which
    /// re-points every <see cref="GlobalReference"/> pin across all of the graph's nodes — the engine
    /// resolves pins by an ordinal name comparison, so a rename that skipped this step would leave
    /// every pin dangling (the global would read as missing at run time).
    /// </summary>
    public string Name
    {
        get => _name;
        set
        {
            var next = value ?? "";
            if (string.Equals(_name, next, StringComparison.Ordinal)) return;
            Variable.Name = next; // routes through Graph.RenameGlobal (re-points pins); throws on empty/duplicate
            _name = Variable.Name;
            OnPropertyChanged();
        }
    }

    public string Text
    {
        get => _text;
        set
        {
            _text = value ?? "";
            try
            {
                Variable.Value = Parse(_text);
                _isValid = true; _errorMessage = "";
            }
            catch (Exception ex)
            {
                _isValid = false; _errorMessage = ex.GetBaseException().Message;
            }
            OnPropertyChanged(); OnPropertyChanged(nameof(IsValid)); OnPropertyChanged(nameof(ErrorMessage));
        }
    }

    public bool IsValid => _isValid;
    public string ErrorMessage => _errorMessage;
    public IReadOnlyList<EnumOption> EnumOptions => _enumOptions;
    public EnumOption? SelectedEnumOption
    {
        get => _selectedEnumOption;
        set { _selectedEnumOption = value; OnPropertyChanged(); }
    }
    public string FlagsSummary
    {
        get => _flagsSummary;
        set { _flagsSummary = value; OnPropertyChanged(); }
    }

    private object? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var type = Variable.DataType;
        if (type == typeof(string)) return text;
        if (type.IsEnum) return Enum.Parse(type, text, ignoreCase: true);
        return ValueConvert.Change(text, type);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Minimal <see cref="ICommand"/> (WPF ships none); requeries via <see cref="CommandManager"/>.</summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Predicate<object?>? _canExecute;

    public RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
}

/// <summary>A named family of node types shown as one cluster in the node palette (e.g. "Extents").</summary>
public sealed class NodeGroup
{
    public NodeGroup(string name, IReadOnlyList<NodeGroupEntry> nodeTypes)
    {
        Name = name;
        NodeTypes = nodeTypes ?? throw new ArgumentNullException(nameof(nodeTypes));
    }

    public string Name { get; }
    public IReadOnlyList<NodeGroupEntry> NodeTypes { get; }
}

/// <summary>One node type within a palette family.</summary>
public sealed class NodeGroupEntry
{
    /// <summary>The opacity a palette entry drops to when it matches only on its description (a weak match).</summary>
    public const double PaletteDimOpacity = 0.75;

    public NodeGroupEntry(NodeType type, NodeMatch match = NodeMatch.Strong)
    {
        Type = type ?? throw new ArgumentNullException(nameof(type));
        // The palette label matches the node's graph name (the node type's name) so the palette and the graph agree;
        // a node type whose palette label should differ overrides NodeType.PaletteName (the rare case).
        Display = type.PaletteName;
        Match = match;
    }

    /// <summary>The node type this entry adds to the graph when clicked.</summary>
    public NodeType Type { get; }

    /// <summary>The name shown under the family header (matches the graph name by default).</summary>
    public string Display { get; }

    public string Description => Type.PaletteDescription ?? string.Empty;

    /// <summary>How strongly this node matched the current palette filter (drives its opacity in the palette).</summary>
    public NodeMatch Match { get; }

    /// <summary>The entry's opacity in the palette: full for a strong match, dimmed for a weak (description-only) one.</summary>
    public double Opacity => Match == NodeMatch.Weak ? PaletteDimOpacity : 1.0;
}

/// <summary>
/// Maps a palette entry's <see cref="NodeMatch"/> to a <see cref="Visibility"/>: a node that matches
/// nothing (None) is hidden from the palette; a weak (description-only) or strong match is shown (the
/// weak tier is additionally dimmed via the entry's <see cref="NodeGroupEntry.Opacity"/>).
/// </summary>
public sealed class NodeMatchToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is NodeMatch match && match == NodeMatch.None ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Maps <c>null</c> to <see cref="Visibility.Collapsed"/> and anything else to
/// <see cref="Visibility.Visible"/> — used to show/hide a block of controls bound to an
/// object that only exists while something (a node) is selected.
/// </summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}