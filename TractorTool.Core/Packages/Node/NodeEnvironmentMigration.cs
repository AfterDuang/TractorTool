using TractorTool.Contracts;
using TractorTool.Contracts.Processes;
using TractorTool.Core.Packages.Environments;

namespace TractorTool.Core.Packages.Node;

public sealed partial class NodeEnvironmentService
{
    public static IReadOnlyList<NodeMigrationEnvironment> ReadMigrationEnvironments(string packageRoot, bool validatePayload = false,
        CancellationToken token = default) =>
        new ManagedEnvironmentMigration<NodeEnvironmentDefinition, NodeEnvironmentPolicy>(packageRoot)
            .ReadEnvironments(validatePayload, token)
            .Select(item => new NodeMigrationEnvironment(item.RelativeDirectory, item.Definition)).ToArray();
    public static Task RebuildCopiedEnvironmentAsync(string targetPackageRoot, NodeMigrationEnvironment environment,
        HttpClient http, IProcessRunner processes, IAppLog log, Func<string, bool> sourceAllowed, CancellationToken token) =>
        new ManagedEnvironmentMigration<NodeEnvironmentDefinition, NodeEnvironmentPolicy>(targetPackageRoot)
            .RebuildAsync(new(environment.RelativeDirectory, environment.Definition),
                () => new NodeEnvironmentService(targetPackageRoot, environment.Definition.Rid, http, processes, log, sourceAllowed)._service, token);
    public static Task ValidateMigratedEnvironmentAsync(string targetPackageRoot, NodeMigrationEnvironment environment, CancellationToken token) =>
        new ManagedEnvironmentMigration<NodeEnvironmentDefinition, NodeEnvironmentPolicy>(targetPackageRoot)
            .ValidateTargetAsync(new(environment.RelativeDirectory, environment.Definition), token);
}
