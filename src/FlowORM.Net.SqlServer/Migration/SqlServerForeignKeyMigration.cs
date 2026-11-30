using FlowORM.Net.Attributes;
using FlowORM.Net.SqlServer.Migration;
using Microsoft.Data.SqlClient;

namespace FlowORM.Net.SqlServer;

public sealed partial class SqlServerSchemaSynchronizer
{
    private static List<string> PlanForeignKeyChanges(TBEntity current, TBEntity desired,
        Dictionary<string, TBEntity> prepared, HashSet<string> failed, List<string> warnings)
    {
        var changes = new List<string>();
        foreach (var key in desired.ForeignKeys)
        {
            if (current.ForeignKeys.Any(existing => existing.CanManage && SameForeignKey(existing, key)))
            {
                continue;
            }

            var parentName = TableKey(key.ReferencedSchemaName, key.ReferencedTableName);
            if (!prepared.TryGetValue(parentName, out var parent) || failed.Contains(parentName)
                || !HasReferencedKey(parent, key.ReferencedColumns))
            {
                warnings.Add($"Skipped foreign key {key.Name} on {FullName(current)}. " +
                    $"Referenced key {key.ReferencedSchemaName}.{key.ReferencedTableName} " +
                    $"({string.Join(", ", key.ReferencedColumns)}) is unavailable.");
                continue;
            }

            var replaced = current.ForeignKeys.FirstOrDefault(existing => SameName(existing.Name, key.Name));
            if (replaced is not null)
            {
                if (!replaced.CanManage)
                {
                    warnings.Add($"Preserved foreign key {replaced.Name} on {FullName(current)} because it has unsupported options.");
                    continue;
                }

                changes.Add(DropConstraintSql(current, replaced.Name));
            }

            changes.Add(AddForeignKeySql(current, key));
        }

        foreach (var key in current.ForeignKeys.Where(key => key.CanManage && IsManaged(key.Name)))
        {
            if (!desired.ForeignKeys.Any(wanted => SameName(wanted.Name, key.Name) || SameForeignKey(wanted, key)))
            {
                changes.Add(DropConstraintSql(current, key.Name));
            }
        }

        return changes;
    }

    private static bool HasReferencedKey(TBEntity parent, IReadOnlyList<string> columns)
    {
        return (parent.PrimaryKey is { CanManage: true } && SameColumnSet(parent.PrimaryKey.Columns, columns))
            || parent.UniqueKeys.Any(key => key.CanManage && SameColumnSet(key.Columns, columns));
    }

    private static string AddForeignKeySql(TBEntity source, TBForeignKey key)
    {
        var target = QualifiedName(key.ReferencedSchemaName, key.ReferencedTableName);
        return $"ALTER TABLE {QualifiedName(source)} WITH CHECK ADD CONSTRAINT {Quote(key.Name)} " +
            $"FOREIGN KEY ({QuoteColumns(key.Columns)}) REFERENCES {target} ({QuoteColumns(key.ReferencedColumns)}) " +
            $"ON DELETE {ReferentialActionSql(key.OnDelete)} ON UPDATE {ReferentialActionSql(key.OnUpdate)};";
    }

    private static string ReferentialActionSql(TBReferentialAction action)
    {
        return action switch
        {
            TBReferentialAction.NoAction => "NO ACTION",
            TBReferentialAction.Cascade => "CASCADE",
            TBReferentialAction.SetNull => "SET NULL",
            TBReferentialAction.SetDefault => "SET DEFAULT",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
    }

    private async Task<int> DropAuthorizedTablesAsync(SqlConnection connection, HashSet<string> modelNames,
        List<TBEntity> database, HashSet<string> failed, List<string> warnings, CancellationToken cancellationToken)
    {
        var retired = new List<TBEntity>();
        foreach (var table in database.Where(table => SameName(table.SchemaName, "dbo")
                     && _options.Migrations.TablesToDrop.Contains(table.TableName, StringComparer.OrdinalIgnoreCase)))
        {
            if (modelNames.Contains(TableKey(table)) || table.TableName.StartsWith("__", StringComparison.Ordinal))
            {
                warnings.Add($"Preserved registered or reserved table {FullName(table)}.");
                continue;
            }

            retired.Add(table);
        }

        var groups = GroupRetiredTables(retired);
        var dropped = 0;
        foreach (var group in groups)
        {
            var names = string.Join(", ", group.Select(FullName));
            var groupNames = group.Select(TableKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var applied = await ExecuteTransactionAsync(connection, names, "DropTable",
                async execution =>
                {
                    foreach (var table in group)
                    {
                        foreach (var key in table.ForeignKeys.Where(key =>
                            groupNames.Contains(TableKey(key.ReferencedSchemaName, key.ReferencedTableName))))
                        {
                            await execution.RunAsync(DropConstraintSql(table, key.Name));
                        }
                    }

                    foreach (var table in OrderTablesForPreparation(group).Reverse())
                    {
                        await execution.RunAsync($"DROP TABLE {QualifiedName(table)};");
                    }
                }, warnings, cancellationToken);

            if (applied is true)
            {
                dropped += group.Count;
            }
            else if (applied is null)
            {
                foreach (var table in group)
                {
                    failed.Add(TableKey(table));
                }
            }
        }

        return dropped;
    }

    private static List<List<TBEntity>> GroupRetiredTables(List<TBEntity> retired)
    {
        var groups = retired.Select(table => new List<TBEntity> { table }).ToList();
        foreach (var table in retired)
        {
            foreach (var key in table.ForeignKeys)
            {
                var source = groups.First(group => group.Contains(table));
                var target = groups.FirstOrDefault(group => group.Any(candidate =>
                    SameName(candidate.SchemaName, key.ReferencedSchemaName)
                    && SameName(candidate.TableName, key.ReferencedTableName)));
                if (target is not null && source != target)
                {
                    source.AddRange(target);
                    groups.Remove(target);
                }
            }
        }

        return groups;
    }
}
