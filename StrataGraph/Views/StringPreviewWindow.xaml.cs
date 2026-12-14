using System.Windows;
using StrataGraph.Engine.Presentation;

namespace StrataGraph.Views;

/// <summary>
/// A full-size, non-modal text inspection window (mirrors the image preview window). The host reuses one
/// instance per app: it is created when first requested, then activated and refreshed with the node's
/// latest text (e.g. after each Run).
/// </summary>
public partial class StringPreviewWindow : Window
{
    /// <summary>The String Preview node this window is currently showing (host-assigned).</summary>
    public ObservableNode? Node { get; set; }

    /// <summary>The text currently displayed.</summary>
    public string? Text { get; private set; }

    /// <summary>Raised when the user clicks Refresh (the host re-reads the node's output).</summary>
    public event EventHandler? RefreshRequested;

    public StringPreviewWindow()
    {
        InitializeComponent();
        SetText(null);
    }

    /// <summary>Updates the displayed text (or the "no text yet" state when null/empty).</summary>
    public void SetText(string? text)
    {
        Text = text;
        if (string.IsNullOrEmpty(text))
        {
            body.Text = "No text yet — run the workflow, then press Refresh.";
            return;
        }
        body.Text = text;
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(this, EventArgs.Empty);

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}