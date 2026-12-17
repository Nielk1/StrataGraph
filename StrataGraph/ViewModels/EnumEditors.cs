using System;
using System.Globalization;

namespace StrataGraph.ViewModels;

/// <summary>
/// The single implementation of "present an enum as a list of options / build a value from the selection",
/// shared by node parameters (<see cref="ParameterEditor"/>) and workflow globals (<see cref="GlobalEntry"/>),
/// so the two UIs can never drift. It operates on plain data (<see cref="Type"/> + <see cref="EnumOption"/>s),
/// not on any specific row type.
/// </summary>
internal static class EnumEditors
{
    /// <summary>
    /// Builds the selectable options for an enum type from its current value:
    /// <para>single-select enum &rarr; every defined member, with the current one selected;</para>
    /// <para>[Flags] enum &rarr; the single-bit members (skipping combined values), each checked when its bit is set.</para>
    /// </summary>
    public static (IReadOnlyList<EnumOption> Options, EnumOption? Selected, bool IsFlags) BuildEnumOptions(Type enumType, object? current)
    {
        bool isFlags = enumType.GetCustomAttributes(typeof(FlagsAttribute), inherit: false).Length > 0;
        var defined = new List<object>();
        foreach (var item in Enum.GetValues(enumType))
            defined.Add(item!);

        if (!isFlags)
        {
            var options = new List<EnumOption>();
            EnumOption? selected = null;
            foreach (var v in defined)
            {
                var option = new EnumOption { Display = Enum.GetName(enumType, v) ?? v.ToString()!, Value = v };
                options.Add(option);
                if (current is not null && v.Equals(current))
                    selected = option;
            }
            return (options.AsReadOnly(), selected, false);
        }

        long currentBits = 0;
        if (current is not null)
        {
            try { currentBits = Convert.ToInt64(current, CultureInfo.InvariantCulture); } catch { currentBits = 0; }
        }
        var flags = new List<EnumOption>();
        foreach (var v in defined)
        {
            long bit;
            try { bit = Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { continue; }
            if (bit == 0) continue;                    // skip "None"
            if ((bit & (bit - 1)) != 0) continue;     // skip combined values (not a single flag)
            flags.Add(new EnumOption { Display = Enum.GetName(enumType, v) ?? v.ToString()!, Value = v, IsChecked = (currentBits & bit) == bit });
        }
        return (flags.AsReadOnly(), null, true);
    }

    /// <summary>A human summary of a [Flags] selection for the closed combo button (e.g. "Read, Write").</summary>
    public static string ComputeFlagsSummary(IReadOnlyList<EnumOption> options)
    {
        var names = options.Where(o => o.IsChecked).Select(o => o.Display).ToList();
        return names.Count == 0 ? "(none)" : string.Join(", ", names);
    }

    /// <summary>Builds the enum value from the UI selection: a [Flags] OR of the checked options, or the single selected option.</summary>
    public static object? BuildEnumValue(Type enumType, IReadOnlyList<EnumOption> options, EnumOption? selected, bool isFlags)
    {
        if (isFlags)
        {
            long bits = 0;
            foreach (var opt in options)
                if (opt.IsChecked)
                {
                    try { bits |= Convert.ToInt64(opt.Value, CultureInfo.InvariantCulture); } catch { }
                }
            return Enum.ToObject(enumType, bits);
        }
        return selected?.Value;
    }
}