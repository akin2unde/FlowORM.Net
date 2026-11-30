using FlowORM.Net.Abstractions;
using FlowORM.Net.Configuration;
using FlowORM.Net.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FlowORM.Net.SqlServer.Migration;

internal sealed class SqlServerMigrationStartup(
    FlowOrmOptions options,
    IServiceScopeFactory scopeFactory) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        return options.AutoMigration ? FlowMigrateDB(cancellationToken) : Task.CompletedTask;
    }

    private async Task FlowMigrateDB(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var metadata = services.GetRequiredService<IDBMetadataProvider>();
        var registry = services.GetRequiredService<ModelAssemblyRegistry>();

        foreach (var modelType in ModelDiscovery.Discover(registry.Assemblies))
        {
            metadata.RegisterModel(modelType);
        }

        var synchronizer = services.GetRequiredService<IDBSchemaSynchronizer>();
        await synchronizer.Synchronize(cancellationToken);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
