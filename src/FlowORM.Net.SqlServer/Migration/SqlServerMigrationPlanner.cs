using System.Reflection;
using FlowORM.Net.Attributes;
using FlowORM.Net.Metadata;
using FlowORM.Net.SqlServer.Migration;

namespace FlowORM.Net.SqlServer;

public sealed partial class SqlServerSchemaSynchronizer
{
    private sealed record ColumnChange(TBColumn? Current, TBColumn? Desired, DBColumnMetadata? Metadata);

    private sealed record TablePlan(
        TBEntity? Current, TBEntity Desired, DBModelMetadata Model,
        List<ColumnChange> Columns, bool ReplacePrimaryKey,
        List<TBUniqueKey> DropUniqueKeys, List<TBUniqueKey> AddUniqueKeys,
        List<TBIndex> DropIndexes, List<TBIndex> AddIndexes)
    {
        internal bool HasChanges => Current is null || Columns.Count > 0 || ReplacePrimaryKey
            || DropUniqueKeys.Count > 0 || AddUniqueKeys.Count > 0
            || DropIndexes.Count > 0 || AddIndexes.Count > 0;
    }

    private static TablePlan BuildPlan(TBEntity? current, TBEntity desired, DBModelMetadata model)
    {
        if (current is not null && current.UnsupportedColumns.Count > 0)
        {
            throw new NotSupportedException($"Unsupported SQL columns: {string.Join(", ", current.UnsupportedColumns)}.");
        }

        var existingColumns = (current?.Columns ?? []).ToDictionary(column => column.Name, StringComparer.OrdinalIgnoreCase);
        var metadata = model.PersistedColumns.ToDictionary(column => column.ColumnName, StringComparer.OrdinalIgnoreCase);
        var columns = new List<ColumnChange>();

        foreach (var column in desired.Columns)
        {
            var property = metadata[column.Name];
            if (!existingColumns.Remove(column.Name, out var existing))
            {
                var rename = property.Property.GetCustomAttribute<RenameColumnFromAttribute>();
                if (rename is not null && !desired.Columns.Any(item => SameName(item.Name, rename.ColumnName)))
                {
                    existingColumns.Remove(rename.ColumnName, out existing);
                }

                columns.Add(new ColumnChange(existing, column, property));
                continue;
            }

            var oldName = property.Property.GetCustomAttribute<RenameColumnFromAttribute>()?.ColumnName;
            if (oldName is not null && existingColumns.ContainsKey(oldName)
                && !desired.Columns.Any(item => SameName(item.Name, oldName)))
            {
                throw new InvalidOperationException($"Cannot rename '{oldName}' to '{column.Name}' because both columns exist.");
            }

            if ((existing with { Name = column.Name }) != column)
            {
                columns.Add(new ColumnChange(existing, column, property));
            }
        }

        foreach (var existing in existingColumns.Values)
        {
            columns.Add(new ColumnChange(existing, null, null));
        }

        var rebuiltColumns = columns.Where(RequiresColumnRebuild)
            .Select(change => change.Current!.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var replacePrimary = current?.PrimaryKey is null
            || !SameColumns(current.PrimaryKey.Columns, desired.PrimaryKey!.Columns)
            || current.PrimaryKey.Columns.Any(rebuiltColumns.Contains);

        if (replacePrimary && current?.PrimaryKey is { CanManage: false } unsupportedKey)
        {
            throw new NotSupportedException($"Primary key '{unsupportedKey.Name}' has unsupported options.");
        }

        var dropUnique = (current?.UniqueKeys ?? []).Where(key => key.CanManage && IsManaged(key.Name)
            && (key.Columns.Any(rebuiltColumns.Contains)
                || !desired.UniqueKeys.Any(wanted => SameName(wanted.Name, key.Name)
                    && SameColumns(wanted.Columns, key.Columns)))).ToList();
        var addUnique = desired.UniqueKeys.Where(wanted => !(current?.UniqueKeys ?? []).Any(key =>
            key.CanManage && !dropUnique.Contains(key) && SameColumns(key.Columns, wanted.Columns))).ToList();

        var dropIndexes = (current?.Indexes ?? []).Where(index => index.CanManage && IsManaged(index.Name)
            && (index.Columns.Any(column => rebuiltColumns.Contains(column.Name))
                || !desired.Indexes.Any(wanted => SameName(wanted.Name, index.Name)
                    && SameIndexColumns(wanted.Columns, index.Columns)))).ToList();
        var addIndexes = desired.Indexes.Where(wanted => !(current?.Indexes ?? []).Any(index =>
            index.CanManage && !dropIndexes.Contains(index) && SameIndexColumns(index.Columns, wanted.Columns))).ToList();

        return new TablePlan(current, desired, model, columns, replacePrimary,
            dropUnique, addUnique, dropIndexes, addIndexes);
    }

    private static bool RequiresColumnRebuild(ColumnChange change)
    {
        return change.Current is not null
            && (change.Desired is null || (change.Current with { Name = change.Desired.Name }) != change.Desired);
    }

    private static bool ForeignKeyAffected(TBEntity source, TBForeignKey key, TablePlan plan)
    {
        if (plan.Current is null)
        {
            return false;
        }

        var retireManagedKey = IsManaged(key.Name) && SameTable(plan.Current, source)
            && !plan.Desired.ForeignKeys.Any(desired => SameName(desired.Name, key.Name) || SameForeignKey(desired, key));
        var changedColumns = plan.Columns.Where(RequiresColumnRebuild)
            .Where(change => change.Desired is not null || retireManagedKey)
            .Select(change => change.Current!.Name);
        if (SameTable(plan.Current, source) && changedColumns.Any(column => ContainsColumn(key.Columns, column)))
        {
            return true;
        }

        return SameName(plan.Current.SchemaName, key.ReferencedSchemaName)
            && SameName(plan.Current.TableName, key.ReferencedTableName)
            && (changedColumns.Any(column => ContainsColumn(key.ReferencedColumns, column))
                || (plan.ReplacePrimaryKey && plan.Current.PrimaryKey is not null
                    && SameColumnSet(key.ReferencedColumns, plan.Current.PrimaryKey.Columns))
                || plan.DropUniqueKeys.Any(unique => SameColumnSet(key.ReferencedColumns, unique.Columns)));
    }

    private static IReadOnlyList<TBEntity> OrderTablesForPreparation(IReadOnlyList<TBEntity> tables)
    {
        var byName = tables.ToDictionary(TableKey, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<TBEntity>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in tables)
        {
            VisitTable(table, byName, visited, ordered);
        }

        return ordered;
    }

    private static void VisitTable(TBEntity table, Dictionary<string, TBEntity> byName,
        HashSet<string> visited, List<TBEntity> ordered)
    {
        if (!visited.Add(TableKey(table)))
        {
            return;
        }

        foreach (var key in table.ForeignKeys)
        {
            if (byName.TryGetValue(TableKey(key.ReferencedSchemaName, key.ReferencedTableName), out var parent))
            {
                VisitTable(parent, byName, visited, ordered);
            }
        }

        ordered.Add(table);
    }

    private static bool SameForeignKey(TBForeignKey left, TBForeignKey right)
    {
        return SameName(left.ReferencedSchemaName, right.ReferencedSchemaName)
            && SameName(left.ReferencedTableName, right.ReferencedTableName)
            && SameColumns(left.Columns, right.Columns)
            && SameColumns(left.ReferencedColumns, right.ReferencedColumns)
            && left.OnDelete == right.OnDelete && left.OnUpdate == right.OnUpdate;
    }

    private static bool SameIndexColumns(IReadOnlyList<TBIndexColumn> left, IReadOnlyList<TBIndexColumn> right)
    {
        return left.Count == right.Count && left.Zip(right).All(pair =>
            SameName(pair.First.Name, pair.Second.Name) && pair.First.IsDescending == pair.Second.IsDescending);
    }

    private static bool SameColumns(IEnumerable<string> left, IEnumerable<string> right)
        => left.SequenceEqual(right, StringComparer.OrdinalIgnoreCase);

    private static bool SameColumnSet(IEnumerable<string> left, IEnumerable<string> right)
        => left.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(right);

    private static bool ContainsColumn(IEnumerable<string> columns, string name)
        => columns.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static bool SameName(string left, string right)
        => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool IsManaged(string name)
        => name.StartsWith(ManagedIndexPrefix, StringComparison.OrdinalIgnoreCase);

    private static bool SameTable(TBEntity left, TBEntity right)
        => SameName(left.SchemaName, right.SchemaName) && SameName(left.TableName, right.TableName);

    private static string TableKey(TBEntity table) => TableKey(table.SchemaName, table.TableName);

    private static string TableKey(string schema, string table) => $"{schema.Length}:{schema}{table}";
}
