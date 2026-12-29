using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MahApps.Metro.Controls;
using StrataGraph.Controls;
using StrataGraph.Engine.Types;
using StrataGraph.ViewModels;
using StrataGraph.Views;

namespace StrataGraph
{
    /// <summary>
    /// Main window: hosts the engine-driven <see cref="Controls.NodeCanvas"/> as the primary
    /// editing surface. All state and commands live in <see cref="EditorViewModel"/>; this class
    /// only wires the view model into the window.
    /// </summary>
    public partial class MainWindow : MetroWindow
    {
        public EditorViewModel ViewModel { get; }

        // The single full-size preview window (created on demand, then reused — the old system's behavior).
        private ImagePreviewWindow? _imagePreviewWindow;

        // The single full-size string preview window (created on demand, then reused — the old system's behavior).
        private StringPreviewWindow? _stringPreviewWindow;

        private Editor.EditorWindow? _fields;

        private void OpenFieldEditor(object sender, RoutedEventArgs args)
        {
            if (_fields is null)
            {
                _fields = new Editor.EditorWindow(() => ViewModel.Observable.Graph.Clone());
                _fields.Closed += (_, _) => _fields = null;
                _fields.Show();
            }
            if (_fields.WindowState == WindowState.Minimized) _fields.WindowState = WindowState.Normal;
            _fields.Activate();
        }

        public MainWindow()
        {
            ViewModel = new EditorViewModel();
            InitializeComponent();
            DataContext = ViewModel;

            // Image Preview nodes: live thumbnails + click-to-open full-size window.
            canvas.PreviewImageResolver = PreviewImage;
            canvas.PreviewRequested += OnPreviewRequested;
            // String Preview nodes: live text strip + click-to-open full-size window.
            canvas.StringPreviewResolver = PreviewString;
            canvas.StringPreviewRequested += OnStringPreviewRequested;
            ViewModel.RunCompleted += OnRunCompleted;
            // Palette "add node" spawns in the middle of the current view (pan + zoom aware).
            ViewModel.ViewportCenterProvider = () => canvas.ViewportCenter;
        }

        /// <summary>The image on a preview-capable node's image output (null when the node isn't preview-capable).</summary>
        private object? PreviewImage(StrataGraph.Engine.Presentation.ObservableNode node)
            => node.Node.Type is StrataGraph.Engine.Core.IImagePreviewNodeType preview
                ? ViewModel.GetNodeOutput(node, preview.ImageOutput)
                : null;

        /// <summary>The text on a string-preview node's text port (null when the node isn't preview-capable).</summary>
        private object? PreviewString(StrataGraph.Engine.Presentation.ObservableNode node)
            => node.Node.Type is StrataGraph.Engine.Core.IStringPreviewNodeType preview
                ? ViewModel.GetNodeOutput(node, preview.TextOutput)
                : null;

        /// <summary>After a run: refresh every on-canvas preview strip and any open preview window.</summary>
        private void OnRunCompleted(object? sender, EventArgs e)
        {
            canvas.RefreshPreviews();
            RefreshOpenPreview();
            RefreshOpenStringPreview();
        }

        /// <summary>Re-reads the image the open preview window is showing for its node.</summary>
        private void RefreshOpenPreview()
        {
            if (_imagePreviewWindow is { IsVisible: true, Node: { } node })
                _imagePreviewWindow.SetImage(PreviewImage(node) as ImageMap8);
        }

        /// <summary>Opens (or reuses) the full-size preview window for an Image Preview node.</summary>
        private void OnPreviewRequested(object? sender, ImagePreviewEventArgs e)
        {
            if (_imagePreviewWindow is null || !_imagePreviewWindow.IsVisible)
            {
                _imagePreviewWindow = new ImagePreviewWindow
                {
                    Owner = this,
                    Node = e.Node,
                };
                _imagePreviewWindow.RefreshRequested += (s, ev) => RefreshOpenPreview();
                _imagePreviewWindow.Closed += (s, ev) => _imagePreviewWindow = null;
                _imagePreviewWindow.Show(); // non-modal, like the old system
            }
            else
            {
                _imagePreviewWindow.Activate();
            }
            _imagePreviewWindow.SetImage(e.Image);
        }

        /// <summary>Re-reads the text the open string preview window is showing for its node.</summary>
        private void RefreshOpenStringPreview()
        {
            if (_stringPreviewWindow is { IsVisible: true, Node: { } node })
                _stringPreviewWindow.SetText(PreviewString(node) as string);
        }

        /// <summary>Opens (or reuses) the full-size string preview window for a String Preview node.</summary>
        private void OnStringPreviewRequested(object? sender, StringPreviewEventArgs e)
        {
            if (_stringPreviewWindow is null || !_stringPreviewWindow.IsVisible)
            {
                _stringPreviewWindow = new StringPreviewWindow
                {
                    Owner = this,
                    Node = e.Node,
                };
                _stringPreviewWindow.RefreshRequested += (s, ev) => RefreshOpenStringPreview();
                _stringPreviewWindow.Closed += (s, ev) => _stringPreviewWindow = null;
                _stringPreviewWindow.Show(); // non-modal, like the old system
            }
            else
            {
                _stringPreviewWindow.Activate();
            }
            _stringPreviewWindow.SetText(e.Text);
        }

        /// <summary>
        /// A plain-enum value row (a node parameter or a workflow global): commit the selected value.
        /// Deferred so the row isn't rebuilt while the combo is still mid item-generation; the view
        /// model's no-op guard stops any repeat.
        /// </summary>
        private void EnumCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox combo && combo.DataContext is IValueEditorHost host
                && Application.Current is { } app)
                app.Dispatcher.BeginInvoke(() => ViewModel.ApplyValueHost(host));
        }

        /// <summary>
        /// A global row's type combo: commit the selected type (deferred so the row isn't rebuilt while
        /// the combo is still mid item-generation). The view model re-coerces the global's value and
        /// resets its editor; the no-op guard stops any repeat.
        /// </summary>
        private void GlobalTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox combo && combo.DataContext is GlobalEntry entry
                && Application.Current is { } app)
                app.Dispatcher.BeginInvoke(() => ViewModel.ApplyGlobalType(entry));
        }

        /// <summary>A [Flags] value row: the toggle button opens/closes the checkbox dropdown; commit when it closes.</summary>
        private void FlagToggle_Click(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleButton tb && tb.IsChecked == false && tb.DataContext is IValueEditorHost host)
                ViewModel.ApplyValueHost(host);
        }
    }
}