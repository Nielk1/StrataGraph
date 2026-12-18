namespace StrataGraph.Cli;

/// <summary>
/// Parses command-line arguments of the form <c>--[prefix:]name=value</c> (or <c>--[prefix:]name value</c>)
/// into ordered <see cref="Argument"/> pairs. This is the CLI's string-parsing boundary: everything on the
/// command line arrives as text, and the parser's only job is to turn that text into (direction, name, value)
/// triples without deciding their types — type coercion to each global's declared type happens later, in
/// <see cref="CliRunner"/>, against the workflow's actual globals.
/// </summary>
/// <remarks>
/// Direction prefixes keep the CLI compact while still allowing the verbose spelling:
/// <list type="bullet">
///   <item>no prefix, <c>in:</c> or <c>i:</c> → an <see cref="ArgumentDirection.Input"/> (bind a global). A bare <c>--name</c> is an input, so existing invocations keep working.</item>
///   <item><c>out:</c> or <c>o:</c> → an <see cref="ArgumentDirection.Output"/> (request an output).</item>
/// </list>
/// The prefix is matched case-insensitively and stripped before the name is compared downstream.
/// </remarks>
public static class GlobalArgumentParser
{
    /// <summary>One <c>--[prefix:]name value</c> pair, in the order it appeared on the command line.</summary>
    public readonly record struct Argument(ArgumentDirection Direction, string Name, string Value);

    /// <summary>
    /// Parses <paramref name="args"/> into ordered name/value pairs. A token is an argument when it starts
    /// with <c>--</c>; the name is the part before the first <c>=</c> and the value the part after. A
    /// <c>--name</c> with no <c>=</c> takes the next token as its value (or the empty string when none
    /// follows). Surrounding double quotes are stripped from values so a value containing spaces or an
    /// <c>=</c> can be passed as <c>--name="a=b"</c>. Names are compared case-insensitively downstream.
    /// </summary>
    public static IReadOnlyList<Argument> Parse(IReadOnlyList<string> args)
    {
        if (args is null) throw new ArgumentNullException(nameof(args));
        var result = new List<Argument>();
        for (int i = 0; i < args.Count; i++)
        {
            var token = args[i];
            if (string.IsNullOrEmpty(token) || token.Length < 3 || token[0] != '-' || token[1] != '-')
                continue; // not a --name argument (positional/unknown): ignore for global binding

            var body = token[2..];
            var equals = body.IndexOf('=');
            if (equals >= 0)
            {
                var name = body[..equals];
                var value = Unquote(body[(equals + 1)..]);
                if (name.Length > 0) result.Add(MakeArgument(name, value));
            }
            else
            {
                // --name with no '=': take the next token as the value, when it is itself a value (not
                // another --flag). A trailing bare --name with nothing after it binds the empty string.
                var name = body;
                string value = string.Empty;
                if (i + 1 < args.Count && !IsFlag(args[i + 1]))
                    value = Unquote(args[++i]);
                if (name.Length > 0) result.Add(MakeArgument(name, value));
            }
        }
        return result;
    }

    /// <summary>
    /// Splits a <c>[prefix:]name</c> into its direction and (prefix-stripped) name. The prefix is one of
    /// <c>in:</c>, <c>i:</c> (input), <c>out:</c>, <c>o:</c> (output) — matched case-insensitively. A token
    /// with no recognised prefix is an input (backward compatible with a bare <c>--name</c>).
    /// </summary>
    private static Argument MakeArgument(string name, string value)
    {
        var (direction, stripped) = SplitDirection(name);
        return new Argument(direction, stripped, value);
    }

    private static (ArgumentDirection Direction, string Name) SplitDirection(string name)
    {
        var colon = name.IndexOf(':');
        if (colon <= 0)
            return (ArgumentDirection.Input, name); // no prefix, or a leading ':' (not a prefix) — treat the whole thing as the name

        var prefix = name[..colon];
        var rest = name[(colon + 1)..];
        return prefix.ToLowerInvariant() switch
        {
            "in" or "i" => (ArgumentDirection.Input, rest),
            "out" or "o" => (ArgumentDirection.Output, rest),
            _ => (ArgumentDirection.Input, name), // unrecognised prefix: keep the name verbatim (defensive)
        };
    }

    private static bool IsFlag(string token) =>
        token.Length >= 2 && token[0] == '-' && token[1] == '-';

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            return value[1..^1];
        return value;
    }
}

/// <summary>Whether a parsed argument binds a workflow input (a global) or requests an output.</summary>
public enum ArgumentDirection
{
    /// <summary>Binds the workflow's global of that name (a bare <c>--name</c>, or <c>--in:</c>/<c>--i:</c>).</summary>
    Input,
    /// <summary>Requests an output of that name (an <c>--out:</c>/<c>--o:</c> argument).</summary>
    Output,
}