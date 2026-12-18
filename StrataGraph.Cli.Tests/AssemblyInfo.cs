using Xunit;

// The CLI tests share one global registry override (WorkflowRegistryStore.UseRegistryDirectoryForTests) across
// their test classes, so they must not run in parallel — two classes setting/clearing the override at once
// would clobber each other. Disabling parallelization makes the suite deterministic.
[assembly: CollectionBehavior(DisableTestParallelization = true)]