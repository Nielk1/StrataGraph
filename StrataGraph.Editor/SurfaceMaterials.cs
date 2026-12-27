using StrataGraph.Documents;

namespace StrataGraph.Editor;

/// <summary>Supplies a world-space RGB sampler independently of mesh generation and project storage.</summary>
public interface ISurfaceMaterial
{
    string Id { get; }
    Func<double,double,int>? CreateSampler(FieldDocument document,Guid run);
}

public interface ITextureFolder
{
    string FolderPrompt { get; }
    int Load(string directory);
}

public sealed class SurfaceMaterials
{
    private readonly Dictionary<string,ISurfaceMaterial> _providers = new(StringComparer.Ordinal);
    public void Register(ISurfaceMaterial provider) => _providers.Add(provider.Id,provider);
    public ISurfaceMaterial? Resolve(Field height) => _providers.GetValueOrDefault(height.Spec.Material);
}
