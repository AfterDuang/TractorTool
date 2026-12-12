namespace TractorTool.Core.Packages.Environments;

// Language installers validate their inputs before allocating a generation. Only this
// transaction publishes it after the language-specific checks and the file inventory.
internal abstract class EnvironmentInstaller<TDefinition, TPolicy> : EnvironmentStorage<TDefinition, TPolicy>
    where TDefinition : class, IEnvironmentDefinition
    where TPolicy : EnvironmentPolicy<TDefinition>, new()
{
    internal abstract Task<EnvironmentRecord> InstallAsync(string directory, TDefinition definition,
        Action<string> phase, CancellationToken token);

    protected static async Task<EnvironmentRecord> InstallGenerationAsync(string directory, TDefinition definition,
        Action<string> phase, CancellationToken token, Func<string, Task> populate)
    {
        var generation = NewGeneration(directory, definition.Identity);
        EnvironmentRecord installed;
        try
        {
            await populate(generation).ConfigureAwait(false);
            phase("正在校验环境文件…");
            var (hash, bytes) = await WriteManifestAsync(generation, token).ConfigureAwait(false);
            // The manifest write registered the hash without changing the active generation.
            var prepared = Read(directory);
            var name = Path.GetFileName(generation);
            installed = prepared with
            {
                Definition = definition,
                Generation = name,
                InstalledRoot = generation,
                ManifestHash = hash,
                InstalledBytes = bytes,
                PreparingGenerations = prepared.PreparingGenerations.Where(g => g != name).ToList()
            };
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            // Only remove our marked, unpublished generation. Keep the previous installation intact.
            try
            {
                CheckGeneration(generation, definition.Identity);
                Policy.PrepareGenerationRemoval(generation, definition);
                PackageFiles.DeleteOwnedTree(directory, generation, OwnerFile);
                DeleteGenerationManifest(generation);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }

        // Publication may have committed even if Save fails. Recovery owns the files from here on.
        Store(directory).Save(installed);
        return installed;
    }
}
