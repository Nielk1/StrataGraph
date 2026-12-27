namespace StrataGraph.Engine.Core;

/// <summary>Optional instructions for a document host. The named value, plug type and CLI contract stay unchanged.</summary>
public sealed record OutputMetadata(string Folder = "", string Semantic = "", string Binding = "",
    string Sampling = "", string Topology = "", string Material = "");

/// <summary>Implemented by output types that can describe a value without wrapping it.</summary>
public interface IDescribedOutput
{
    OutputMetadata Describe(Func<string,string> input);
}

/// <summary>An original file supplied to a serializer. Only its format adapter interprets the bytes.</summary>
public sealed class SourceFile(byte[] data) : ISavable
{
    public byte[] ToBytes() => (byte[])data.Clone();
    public string? SuggestedExtension => null;
}
