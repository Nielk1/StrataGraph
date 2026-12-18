using StrataGraph.Cli;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Cli.Tests;

/// <summary>
/// The CLI's string-parsing boundary: turning <c>--name=value</c> / <c>--name value</c> command-line tokens
/// into ordered name/value pairs, without deciding their types (that is the runner's job, against the
/// workflow's globals).
/// </summary>
public class GlobalArgumentParserTests
{
    [Fact]
    public void Parse_EqualsForm_ExtractsNameAndValue()
    {
        var args = GlobalArgumentParser.Parse(new[] { "--input=C:\\data\\dem.tif", "--threshold=42" });

        Assert.Equal(2, args.Count);
        Assert.Equal("input", args[0].Name);
        Assert.Equal(@"C:\data\dem.tif", args[0].Value);
        Assert.Equal("threshold", args[1].Name);
        Assert.Equal("42", args[1].Value);
    }

    [Fact]
    public void Parse_SpaceSeparatedForm_TakesNextTokenAsValue()
    {
        var args = GlobalArgumentParser.Parse(new[] { "--input", "C:\\data\\dem.tif", "--threshold", "42" });

        Assert.Equal(2, args.Count);
        Assert.Equal("input", args[0].Name);
        Assert.Equal(@"C:\data\dem.tif", args[0].Value);
        Assert.Equal("threshold", args[1].Name);
        Assert.Equal("42", args[1].Value);
    }

    [Fact]
    public void Parse_ValueContainingEquals_KeepsEverythingAfterFirstEquals()
    {
        // A value that itself contains '=' must survive: only the first '=' splits name from value.
        var args = GlobalArgumentParser.Parse(new[] { "--expr=a=b=c" });

        Assert.Single(args);
        Assert.Equal("expr", args[0].Name);
        Assert.Equal("a=b=c", args[0].Value);
    }

    [Fact]
    public void Parse_QuotedValue_StripsSurroundingQuotes()
    {
        var args = GlobalArgumentParser.Parse(new[] { "--name=\"hello world\"" });

        Assert.Single(args);
        Assert.Equal("name", args[0].Name);
        Assert.Equal("hello world", args[0].Value);
    }

    [Fact]
    public void Parse_TrailingBareName_BindsEmptyString()
    {
        // A trailing --name with nothing after it binds the empty string (so a flag-style global still binds).
        var args = GlobalArgumentParser.Parse(new[] { "--verbose" });

        Assert.Single(args);
        Assert.Equal("verbose", args[0].Name);
        Assert.Equal("", args[0].Value);
    }

    [Fact]
    public void Parse_IgnoresNonFlagTokens()
    {
        // Positional / non-flag tokens are not global bindings.
        var args = GlobalArgumentParser.Parse(new[] { "process-dem", "--threshold=42" });

        Assert.Single(args);
        Assert.Equal("threshold", args[0].Name);
        Assert.Equal("42", args[0].Value);
    }

    [Fact]
    public void Parse_PreservesOrder()
    {
        var args = GlobalArgumentParser.Parse(new[] { "--b=2", "--a=1", "--c=3" });

        Assert.Equal(new[] { "b", "a", "c" }, args.Select(a => a.Name));
    }

    [Fact]
    public void Parse_EmptyArgs_ReturnsEmpty()
    {
        Assert.Empty(GlobalArgumentParser.Parse(Array.Empty<string>()));
    }

    [Fact]
    public void Parse_BareName_IsAnInput()
    {
        // A bare --name is an input binding (backward compatible).
        var args = GlobalArgumentParser.Parse(new[] { "--threshold=42" });
        Assert.Single(args);
        Assert.Equal(ArgumentDirection.Input, args[0].Direction);
        Assert.Equal("threshold", args[0].Name);
    }

    [Fact]
    public void Parse_InAndIPrefixes_AreInputs()
    {
        var args = GlobalArgumentParser.Parse(new[] { "--in:name=1", "--i:other=2" });
        Assert.Equal(2, args.Count);
        Assert.All(args, a => Assert.Equal(ArgumentDirection.Input, a.Direction));
        Assert.Equal("name", args[0].Name);
        Assert.Equal("other", args[1].Name);
    }

    [Fact]
    public void Parse_OutAndOPrefixes_AreOutputs()
    {
        var args = GlobalArgumentParser.Parse(new[] { "--out:result=ignored", "--o:other=ignored" });
        Assert.Equal(2, args.Count);
        Assert.All(args, a => Assert.Equal(ArgumentDirection.Output, a.Direction));
        Assert.Equal("result", args[0].Name);
        Assert.Equal("other", args[1].Name);
    }

    [Fact]
    public void Parse_PrefixIsCaseInsensitive()
    {
        var args = GlobalArgumentParser.Parse(new[] { "--IN:name=1", "--Out:result=2", "--I:x=3", "--O:y=4" });
        Assert.Equal(4, args.Count);
        Assert.Equal(ArgumentDirection.Input, args[0].Direction);
        Assert.Equal(ArgumentDirection.Output, args[1].Direction);
        Assert.Equal(ArgumentDirection.Input, args[2].Direction);
        Assert.Equal(ArgumentDirection.Output, args[3].Direction);
    }

    [Fact]
    public void Parse_UnrecognisedPrefix_KeepsNameVerbatim()
    {
        // An unrecognised prefix is not stripped — the whole token (minus --) is the name (defensive).
        var args = GlobalArgumentParser.Parse(new[] { "--xyz:name=1" });
        Assert.Single(args);
        Assert.Equal(ArgumentDirection.Input, args[0].Direction);
        Assert.Equal("xyz:name", args[0].Name);
    }
}