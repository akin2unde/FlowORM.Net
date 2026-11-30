using System.Data;
using FlowORM.Net.Configuration;
using FlowORM.Net.Metadata;
using FlowORM.Net.SqlServer.Migration;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace FlowORM.Net.SqlServer;

public sealed partial class SqlServerSchemaSynchronizer
{
    /// <inheritdoc />
    public async Task Synchronize(CancellationToken cancellationToken = default)
    {
        if (!_options.AutoMigration)
        {
            return;
        }

        await using var connection = CreateConnection();
        try
        {
            if (await SqlServerDatabaseBootstrapper.OpenAsync(connection, cancellationToken))
            {
                _logger.LogInformation("Created SQL Server database {Database}.", connection.Database);
            }
        }
        catch (SqlException exception)
        {
            _logger.LogError(exception, "SQL migration stopped because database {Database} could not be opened or created.",
                connection.Database);
            if (_options.Migrations.FailureMode == MigrationFailureMode.StopApplication)
            {
                throw;
            }

            return;
        }

        await SetMigrationLockAsync(connection, acquire: true, cancellationToken);
        try
        {
            await RunMigrationAsync(connection, cancellationToken);
        }
        finally
        {
            try
            {
                if (connection.State == ConnectionState.Open)
                {
                    await SetMigrationLockAsync(connection, acquire: false, CancellationToken.None);
                }
            }
            catch (SqlException exception)
            {
                SqlConnection.ClearPool(connection);
                _logger.LogWarning(exception, "Could not release the SQL migration lock explicitly.");
            }
        }
    }

    private async Task RunMigrationAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await EnsureMigrationLogTable(connection, cancellationToken);
        var database = await SqlServerSchemaReader.ReadAsync(connection, cancellationToken);
        var databaseByName = database.ToDictionary(TableKey, StringComparer.OrdinalIgnoreCase);
        await using var schemaCommand = connection.CreateCommand();
        schemaCommand.CommandText = "SELECT SCHEMA_NAME();";
        var defaultSchema = await schemaCommand.ExecuteScalarAsync(cancellationToken) as string ?? "dbo";

        var models = _metadata.GetRegisteredModels().ToDictionary(model => model.ModelType, model =>
        {
            var fallback = databaseByName.ContainsKey(TableKey("dbo", model.TableName)) ? "dbo" : defaultSchema;
            var schema = databaseByName.ContainsKey(TableKey(defaultSchema, model.TableName)) ? defaultSchema : fallback;
            return (Model: model, Schema: schema);
        });

        ValidateNames(models.Values.Select(item => TableKey(item.Schema, item.Model.TableName)));

        var plans = new Dictionary<string, TablePlan>(StringComparer.OrdinalIgnoreCase);
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var updated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var dropped = 0;

        try
        {
            foreach (var (model, schema) in models.Values.OrderBy(item => item.Model.TableName, StringComparer.Ordinal))
            {
                var name = TableKey(schema, model.TableName);
                try
                {
                    var desired = BuildModelSchema(model, schema, models);
                    databaseByName.TryGetValue(name, out var current);
                    plans.Add(name, BuildPlan(current, desired, model));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failed.Add(name);
                    await ReportFailureAsync(connection, $"{schema}.{model.TableName}", "PlanTable", exception, cancellationToken);
                    if (_options.Migrations.FailureMode == MigrationFailureMode.StopApplication)
                    {
                        throw;
                    }
                }
            }

            var ordered = OrderTablesForPreparation(plans.Values.Select(plan => plan.Desired).ToArray())
                .Select(table => plans[TableKey(table)]).ToArray();
            foreach (var group in GroupTableChanges(ordered, database))
            {
                var names = string.Join(", ", group.Select(plan => FullName(plan.Desired)));
                var applied = await ExecuteTransactionAsync(connection, names, "PrepareTables",
                    async execution =>
                    {
                        var dependencies = FindDependentKeys(group, database);
                        foreach (var (source, key) in dependencies)
                        {
                            if (!key.CanManage)
                            {
                                throw new NotSupportedException($"Cannot temporarily rebuild foreign key '{key.Name}' on {FullName(source)}.");
                            }

                            await execution.RunAsync(DropConstraintSql(source, key.Name));
                        }

                        foreach (var plan in group)
                        {
                            await ApplyTableAsync(execution, plan);
                        }

                        foreach (var (source, key) in dependencies)
                        {
                            var replacement = FindReplacementKey(source, key, plans, group);
                            if (replacement is not null)
                            {
                                await execution.RunAsync(AddForeignKeySql(source, replacement));
                            }
                        }
                    }, warnings, cancellationToken);

                if (applied is null)
                {
                    foreach (var plan in group)
                    {
                        failed.Add(TableKey(plan.Desired));
                    }
                }
                else if (applied.Value)
                {
                    foreach (var plan in group)
                    {
                        updated.Add(TableKey(plan.Desired));
                    }
                }
            }

            var prepared = (await SqlServerSchemaReader.ReadAsync(connection, cancellationToken))
                .ToDictionary(TableKey, StringComparer.OrdinalIgnoreCase);
            UpdateEnumStorage(models.Values, prepared, warnings);
            foreach (var plan in ordered)
            {
                var name = TableKey(plan.Desired);
                if (failed.Contains(name))
                {
                    continue;
                }

                if (!prepared.TryGetValue(name, out var table))
                {
                    continue;
                }

                var changes = PlanForeignKeyChanges(table, plan.Desired, prepared, failed, warnings);
                if (changes.Count == 0)
                {
                    continue;
                }

                var applied = await ExecuteTransactionAsync(connection, FullName(table), "SynchronizeForeignKeys",
                    async execution =>
                    {
                        foreach (var sql in changes)
                        {
                            await execution.RunAsync(sql);
                        }
                    }, warnings, cancellationToken);
                if (applied is null)
                {
                    failed.Add(name);
                }
                else if (applied.Value)
                {
                    updated.Add(name);
                }
            }

            dropped = await DropAuthorizedTablesAsync(connection, models.Values.Select(item =>
                TableKey(item.Schema, item.Model.TableName)).ToHashSet(StringComparer.OrdinalIgnoreCase),
                prepared.Values.ToList(), failed, warnings, cancellationToken);
        }
        finally
        {
            var created = plans.Values.Count(plan => plan.Current is null && updated.Contains(TableKey(plan.Desired)));
            var changed = updated.Count - created;
            var unchanged = plans.Keys.Count(name => !updated.Contains(name) && !failed.Contains(name));
            var summary = $"Checked {models.Count} models. Created {created}, updated {changed}, dropped {dropped}, "
                + $"unchanged {unchanged}, failed {failed.Count}, skipped changes {warnings.Count}.";
            foreach (var warning in warnings)
            {
                _logger.LogWarning("{MigrationWarning}", warning);
            }

            _logger.LogInformation("SQL migration for {Database}. {Summary}", connection.Database, summary);
            var details = warnings.Count == 0 ? summary : $"{summary}{Environment.NewLine}{string.Join(Environment.NewLine, warnings)}";
            if (!cancellationToken.IsCancellationRequested)
            {
                await TryWriteLogAsync(connection, connection.Database, "Summary", "",
                    failed.Count == 0 ? "Completed" : "CompletedWithErrors", details, cancellationToken);
            }
        }
    }

    private static void UpdateEnumStorage(
        IEnumerable<(DBModelMetadata Model, string Schema)> models,
        Dictionary<string, TBEntity> prepared, List<string> warnings)
    {
        foreach (var (model, schema) in models)
        {
            prepared.TryGetValue(TableKey(schema, model.TableName), out var table);
            foreach (var column in model.PersistedColumns.Where(column => column.IsEnum))
            {
                var actual = table?.Columns.FirstOrDefault(item => SameName(item.Name, column.ColumnName));
                var storage = actual?.SqlType switch
                {
                    SqlDbType.Int or SqlDbType.SmallInt or SqlDbType.TinyInt or SqlDbType.BigInt => EnumStorage.Number,
                    SqlDbType.Char or SqlDbType.NChar or SqlDbType.VarChar or SqlDbType.NVarChar => EnumStorage.String,
                    _ => (EnumStorage?)null
                };
                column.ActualSqlEnumStorage = storage;
                if (storage is not null && storage != column.EnumStorage)
                {
                    warnings.Add($"Using existing {storage} enum storage for {schema}.{model.TableName}.{column.ColumnName}.");
                }
            }
        }
    }

    private static List<List<TablePlan>> GroupTableChanges(IReadOnlyList<TablePlan> ordered, List<TBEntity> database)
    {
        var groups = ordered.Where(plan => plan.HasChanges).Select(plan => new List<TablePlan> { plan }).ToList();
        foreach (var source in database)
        {
            foreach (var key in source.ForeignKeys)
            {
                var sourceGroup = groups.FirstOrDefault(group => group.Any(plan => SameTable(plan.Desired, source)));
                var targetGroup = groups.FirstOrDefault(group => group.Any(plan =>
                    SameName(plan.Desired.SchemaName, key.ReferencedSchemaName)
                    && SameName(plan.Desired.TableName, key.ReferencedTableName)));
                if (sourceGroup is null || targetGroup is null || sourceGroup == targetGroup
                    || !sourceGroup.Concat(targetGroup).Any(plan => ForeignKeyAffected(source, key, plan)))
                {
                    continue;
                }

                sourceGroup.AddRange(targetGroup);
                groups.Remove(targetGroup);
            }
        }

        return ordered.Select(plan => groups.FirstOrDefault(group => group.Contains(plan)))
            .OfType<List<TablePlan>>().Distinct()
            .Select(group => ordered.Where(group.Contains).ToList()).ToList();
    }

    private static IEnumerable<(TBEntity Source, TBForeignKey Key)> FindDependentKeys(
        List<TablePlan> group, List<TBEntity> database)
    {
        return database.SelectMany(source => source.ForeignKeys
            .Where(key => group.Any(plan => ForeignKeyAffected(source, key, plan)))
            .Select(key => (source, key))).ToArray();
    }

    private static TBForeignKey? FindReplacementKey(
        TBEntity source, TBForeignKey existing, Dictionary<string, TablePlan> plans, List<TablePlan> group)
    {
        var sourceChange = group.FirstOrDefault(plan => SameTable(source, plan.Desired));
        var targetChange = group.FirstOrDefault(plan => SameName(plan.Desired.SchemaName, existing.ReferencedSchemaName)
            && SameName(plan.Desired.TableName, existing.ReferencedTableName));
        var projected = existing with
        {
            Columns = ProjectColumnNames(existing.Columns, sourceChange),
            ReferencedColumns = ProjectColumnNames(existing.ReferencedColumns, targetChange)
        };
        if (!plans.TryGetValue(TableKey(source), out var sourcePlan))
        {
            return projected;
        }

        var desired = sourcePlan.Desired.ForeignKeys.FirstOrDefault(key =>
            SameName(key.Name, existing.Name) || SameForeignKey(key, projected));
        if (desired is not null)
        {
            return desired with { Name = existing.Name };
        }

        return IsManaged(existing.Name) ? null : projected;
    }

    private static IReadOnlyList<string> ProjectColumnNames(IReadOnlyList<string> original, TablePlan? plan)
    {
        return original.Select(name => plan?.Columns.FirstOrDefault(change =>
            change.Current is not null && SameName(change.Current.Name, name))?.Desired?.Name ?? name).ToArray();
    }

    private static async Task SetMigrationLockAsync(
        SqlConnection connection, bool acquire, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = acquire
            ? """
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource = N'FlowORM.SqlServer.Migration',
                    @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 25000;
                IF @result < 0 THROW 50000, 'Could not acquire the FlowORM SQL migration lock.', 1;
                """
            : "EXEC sys.sp_releaseapplock @Resource = N'FlowORM.SqlServer.Migration', @LockOwner = 'Session';";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
