namespace StrataGraph.Cli;

/// <summary>
/// Parses command-line arguments of the form <c>--name=value</c> (or <c>--name value</c>) into ordered
/// <see cref="Argument"/> pairs. This is the CLI's string-parsing boundary: everything on the command line
/// arrives as text, and the parser's only job is to turn that text into name/value pairs without deciding
/// their types — type coercion to each global's declared type happens later, in <see cref="CliRunner"/>,
/// against the workflow's actual globals.
/// </summary>
public static class GlobalArgumentParser
{
    /// <summary>One <c>--name value</c> pair, in the order it appeared on the command line.</summary>
    public readonly record struct Argument(string Name, string Value);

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
                if (name.Length > 0) result.Add(new Argument(name, value));
            }
            else
            {
                // --name with no '=': take the next token as the value, when it is itself a value (not
                // another --flag). A trailing bare --name with nothing after it binds the empty string.
                var name = body;
                string value = string.Empty;
                if (i + 1 < args.Count && !IsFlag(args[i + 1]))
                    value = Unquote(args[++i]);
                if (name.Length > 0) result.Add(new Argument(name, value));
            }
        }
        return result;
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