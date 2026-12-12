using TractorTool.Core.Storage;

namespace TractorTool.Core.Packages.Environments;

internal sealed record MigrationEnvironment<TDefinition>(string RelativeDirectory, TDefinition Definition);

internal sealed class ManagedEnvironmentMigration<TDefinition, TPolicy>(string packageRoot)
    : EnvironmentStorage<TDefinition, TPolicy>
    where TDefinition : class, IEnvironmentDefinition
    where TPolicy : EnvironmentPolicy<TDefinition>, new()
{
    /// <summary>Exact owned identity directories; unknown/corrupt contents stop maintenance instead of broadening the scope.</summary>
    internal IReadOnlyList<MigrationEnvironment<TDefinition>> ReadEnvironments(bool validatePayload, CancellationToken token)
    {
        var packages = AppPaths.Absolute(packageRoot);
        List<MigrationEnvironment<TDefinition>> result = [];
        foreach (var identity in ReadIdentityDirectories(Path.Combine(packages, Policy.Folder), token))
        {
            token.ThrowIfCancellationRequested();
            var record = Read(identity);
            if (validatePayload)
            {
                RequireNoUnknownFiles(identity, record);
                foreach (var generation in Directory.EnumerateDirectories(identity))
                {
                    if (!record.GenerationHashes.TryGetValue(Path.GetFileName(generation), out var hash))
                        throw new InvalidDataException("依赖环境存在未完成的准备代次，请先重试准备或备份处理后迁移。");
                    ValidateGenerationAsync(generation, hash, token,
                        allowMissing: Path.GetFileName(generation) != record.Generation).GetAwaiter().GetResult();
                }
                // A consented preparation can fail before creating any generation. Its input record remains ordinary copy data.
                if (record.Generation is null) continue;
            }
            result.Add(new(Path.GetRelativePath(packages, identity), record.Definition!));
        }
        return result;
    }

    internal async Task RebuildAsync(MigrationEnvironment<TDefinition> environment,
        Func<ManagedEnvironmentService<TDefinition, TPolicy>> createService, CancellationToken token)
    {
        var directory = MigrationDirectory(environment);
        var original = Read(directory);
        if (!EqualityComparer<TDefinition>.Default.Equals(original.Definition, environment.Definition))
            throw new InvalidDataException("依赖迁移输入与原快照不一致。");
        // Verify copied bytes before either recovery or reinstallation can clean a prior generation.
        await ValidateMigrationPayloadAsync(directory, original, token, allowPreparing: true).ConfigureAwait(false);
        if (original.IsInstalledAt(directory))
        {
            // Publication can complete before preparation cleanup. Verify every recorded
            // payload first, then resume only that explicitly registered cleanup.
            var recovered = RecoverPreparingGenerations(directory, original, token);
            await ValidateMigrationPayloadAsync(directory, recovered, token).ConfigureAwait(false);
            return;
        }
        await using var service = createService();
        await service.InstallAsync(environment.Definition.Identity, token).ConfigureAwait(false);
        await ValidateTargetAsync(environment, token).ConfigureAwait(false);
    }

    internal async Task ValidateTargetAsync(MigrationEnvironment<TDefinition> environment, CancellationToken token)
    {
        var directory = MigrationDirectory(environment);
        var record = Read(directory);
        if (!EqualityComparer<TDefinition>.Default.Equals(record.Definition, environment.Definition))
            throw new InvalidDataException("目标依赖环境身份已变化。");
        // Retired generations are included in the migration inventory too. Never adopt
        // unrecorded payload merely because the newly installed generation is valid.
        await ValidateMigrationPayloadAsync(directory, record, token).ConfigureAwait(false);
    }

    private string MigrationDirectory(MigrationEnvironment<TDefinition> environment)
    {
        Policy.Validate(environment.Definition);
        var packages = AppPaths.Absolute(packageRoot);
        var root = Path.Combine(packages, Policy.Folder);
        if (!IsOwnedRoot(root)) throw new InvalidDataException("依赖迁移目标分类归属丢失。");
        var expected = IdentityDirectory(root, environment.Definition);
        var actual = PackageFiles.SafePath(packages, environment.RelativeDirectory);
        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("依赖迁移路径不属于记录的环境。");
        return actual;
    }
}
