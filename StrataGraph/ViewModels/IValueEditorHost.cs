using System.Collections.Generic;
using System.ComponentModel;

namespace StrataGraph.ViewModels;

/// <summary>
/// The shared surface a "value editor row" needs, implemented by both node parameters
/// (<see cref="ParameterEditor"/>) and workflow globals (<see cref="GlobalEntry"/>). The value-editor XAML
/// template (<c>ValueEditorTemplate</c>) binds to this one contract, so parameters and globals render with the
/// exact same text / enum / flags editors — the fix for the old "global enums were plain text boxes" problem.
/// Committing an edit is done by the view model (<see cref="EditorViewModel.ApplyValueHost"/>), not here.
/// </summary>
public interface IValueEditorHost : INotifyPropertyChanged
{
    string TypeName { get; }
    bool IsNotEnum { get; }
    bool IsSingleEnum { get; }
    bool IsFlagsEnum { get; }
    bool IsEditorEnabled { get; }
    string Text { get; set; }
    bool IsValid { get; }
    string ErrorMessage { get; }
    IReadOnlyList<EnumOption> EnumOptions { get; }
    EnumOption? SelectedEnumOption { get; set; }
    string FlagsSummary { get; set; }
}