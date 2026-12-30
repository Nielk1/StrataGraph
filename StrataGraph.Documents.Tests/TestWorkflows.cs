using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;

namespace StrataGraph.Documents.Tests;

internal static class TestWorkflows
{
    // Load only this project's fixtures. Application workflows and registry contents can change independently.
    public static Graph Load(string name) => WorkflowSerializer.Load(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".sgwf"),
        StandardNodes.Create(), issue => throw new InvalidDataException(issue));
}
