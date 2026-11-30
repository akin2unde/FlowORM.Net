using System.Data;
using Microsoft.Data.SqlClient;

namespace FlowORM.Net.SqlServer.Migration;

internal static class SqlServerSchemaReader
{
    private const string ColumnsSql = """
        SELECT t.object_id, s.name, t.name, c.name, ty.name, c.is_nullable,
               c.max_length, c.precision, c.scale,
               CONVERT(bit, CASE WHEN c.is_computed = 1 OR c.is_identity = 1
                   OR c.generated_always_type <> 0 OR ty.is_user_defined = 1 THEN 1 ELSE 0 END)
        FROM sys.tables AS t
        JOIN sys.schemas AS s ON s.schema_id = t.schema_id
        JOIN sys.columns AS c ON c.object_id = t.object_id
        JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
        WHERE t.is_ms_shipped = 0
        ORDER BY t.object_id, c.column_id;
        """;

    private const string IndexesSql = """
        SELECT i.object_id, i.index_id, i.name, i.is_primary_key, i.is_unique,
               i.is_unique_constraint, ic.key_ordinal, c.name, ic.is_descending_key,
               CONVERT(bit, CASE WHEN i.is_disabled = 1 OR i.has_filter = 1
                   OR i.type NOT IN (1, 2) OR i.ignore_dup_key = 1 OR EXISTS
                   (
                       SELECT 1 FROM sys.index_columns AS included
                       WHERE included.object_id = i.object_id AND included.index_id = i.index_id
                           AND included.is_included_column = 1
                   ) THEN 0 ELSE 1 END)
        FROM sys.indexes AS i
        JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
        JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        JOIN sys.tables AS t ON t.object_id = i.object_id
        WHERE t.is_ms_shipped = 0 AND i.is_hypothetical = 0 AND ic.key_ordinal > 0;
        """;

    private const string ForeignKeysSql = """
        SELECT fk.parent_object_id, fk.object_id, fk.name, fkc.constraint_column_id,
               sourceColumn.name, targetSchema.name, targetTable.name, targetColumn.name,
               fk.delete_referential_action, fk.update_referential_action,
               CONVERT(bit, CASE WHEN fk.is_disabled = 1 OR fk.is_not_trusted = 1
                   OR fk.is_not_for_replication = 1 THEN 0 ELSE 1 END)
        FROM sys.foreign_keys AS fk
        JOIN sys.foreign_key_columns AS fkc ON fkc.constraint_object_id = fk.object_id
        JOIN sys.columns AS sourceColumn ON sourceColumn.object_id = fkc.parent_object_id
            AND sourceColumn.column_id = fkc.parent_column_id
        JOIN sys.tables AS targetTable ON targetTable.object_id = fkc.referenced_object_id
        JOIN sys.schemas AS targetSchema ON targetSchema.schema_id = targetTable.schema_id
        JOIN sys.columns AS targetColumn ON targetColumn.object_id = fkc.referenced_object_id
            AND targetColumn.column_id = fkc.referenced_column_id;
        """;

    internal static async Task<List<TBEntity>> ReadAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"{ColumnsSql}\n{IndexesSql}\n{ForeignKeysSql}";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var columns = await ReadColumnsAsync(reader, cancellationToken);
        if (!await reader.NextResultAsync(cancellationToken))
        {
            throw new InvalidOperationException("The catalog returned no index result set.");
        }

        var indexes = await ReadIndexesAsync(reader, cancellationToken);
        if (!await reader.NextResultAsync(cancellationToken))
        {
            throw new InvalidOperationException("The catalog returned no foreign-key result set.");
        }

        var foreignKeys = await ReadForeignKeysAsync(reader, cancellationToken);
        return BuildTables(columns, indexes, foreignKeys);
    }

    private static async Task<List<ColumnRow>> ReadColumnsAsync(
        SqlDataReader reader, CancellationToken cancellationToken)
    {
        var rows = new List<ColumnRow>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var name = reader.GetString(3);
            var typeName = reader.GetString(4);
            var type = ParseSqlType(typeName);
            var special = reader.GetBoolean(9);
            TBColumn? column = null;
            if (type is SqlDbType sqlType && !special)
            {
                var length = reader.GetInt16(6);
                int? size = sqlType switch
                {
                    SqlDbType.NVarChar or SqlDbType.NChar => length == -1 ? 0 : length / 2,
                    SqlDbType.VarChar or SqlDbType.Char or SqlDbType.VarBinary or SqlDbType.Binary =>
                        length == -1 ? 0 : length,
                    SqlDbType.Decimal => reader.GetByte(7),
                    _ => null
                };
                int? fractionalDigits = sqlType is SqlDbType.Decimal or SqlDbType.Time
                    or SqlDbType.DateTime2 or SqlDbType.DateTimeOffset ? reader.GetByte(8) : null;
                column = new TBColumn(name, sqlType, reader.GetBoolean(5), size, fractionalDigits);
            }

            rows.Add(new ColumnRow(reader.GetInt32(0), reader.GetString(1), reader.GetString(2),
                column, $"{name} ({typeName})"));
        }

        return rows;
    }

    private static async Task<List<IndexRow>> ReadIndexesAsync(
        SqlDataReader reader, CancellationToken cancellationToken)
    {
        var rows = new List<IndexRow>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new IndexRow(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2),
                reader.GetBoolean(3), reader.GetBoolean(4), reader.GetBoolean(5),
                reader.GetByte(6), new TBIndexColumn(reader.GetString(7), reader.GetBoolean(8)),
                reader.GetBoolean(9)));
        }

        return rows;
    }

    private static async Task<List<ForeignKeyRow>> ReadForeignKeysAsync(
        SqlDataReader reader, CancellationToken cancellationToken)
    {
        var rows = new List<ForeignKeyRow>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new ForeignKeyRow(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2),
                reader.GetInt32(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.GetString(7), reader.GetByte(8), reader.GetByte(9), reader.GetBoolean(10)));
        }

        return rows;
    }

    private static List<TBEntity> BuildTables(
        List<ColumnRow> columns, List<IndexRow> indexes, List<ForeignKeyRow> foreignKeys)
    {
        var indexesByTable = indexes.ToLookup(row => row.TableId);
        var foreignKeysByTable = foreignKeys.ToLookup(row => row.TableId);
        var tables = new List<TBEntity>();

        foreach (var table in columns.GroupBy(row => (row.TableId, row.Schema, row.Table)))
        {
            TBPrimaryKey? primaryKey = null;
            var uniqueKeys = new List<TBUniqueKey>();
            var regularIndexes = new List<TBIndex>();

            foreach (var index in indexesByTable[table.Key.TableId].GroupBy(row => row.IndexId))
            {
                var definition = index.First();
                var key = index.OrderBy(row => row.Order).Select(row => row.Column).ToArray();
                if (definition.IsPrimaryKey)
                {
                    primaryKey = new TBPrimaryKey(definition.Name, key.Select(column => column.Name).ToArray(),
                        definition.CanManage);
                }
                else if (definition.IsUnique)
                {
                    uniqueKeys.Add(new TBUniqueKey(definition.Name, key.Select(column => column.Name).ToArray(),
                        definition.IsConstraint, definition.CanManage));
                }
                else
                {
                    regularIndexes.Add(new TBIndex(definition.Name, key, definition.CanManage));
                }
            }

            tables.Add(new TBEntity
            {
                SchemaName = table.Key.Schema,
                TableName = table.Key.Table,
                IsDB = true,
                Columns = table.Where(row => row.Column is not null).Select(row => row.Column!).ToArray(),
                UnsupportedColumns = table.Where(row => row.Column is null).Select(row => row.Description).ToArray(),
                PrimaryKey = primaryKey,
                UniqueKeys = uniqueKeys,
                Indexes = regularIndexes,
                ForeignKeys = foreignKeysByTable[table.Key.TableId].GroupBy(row => row.ForeignKeyId)
                    .Select(BuildForeignKey).ToArray()
            });
        }

        return tables;
    }

    private static TBForeignKey BuildForeignKey(IEnumerable<ForeignKeyRow> rows)
    {
        var ordered = rows.OrderBy(row => row.Order).ToArray();
        var first = ordered[0];
        return new TBForeignKey(first.Name, ordered.Select(row => row.SourceColumn).ToArray(),
            first.TargetSchema, first.TargetTable, ordered.Select(row => row.TargetColumn).ToArray(),
            (FlowORM.Net.Attributes.TBReferentialAction)first.OnDelete,
            (FlowORM.Net.Attributes.TBReferentialAction)first.OnUpdate, first.CanManage);
    }

    internal static SqlDbType? ParseSqlType(string name)
    {
        return name switch
        {
            "numeric" => SqlDbType.Decimal,
            "sql_variant" => SqlDbType.Variant,
            "rowversion" => SqlDbType.Timestamp,
            _ when Enum.TryParse<SqlDbType>(name, true, out var type) && Enum.IsDefined(type) => type,
            _ => null
        };
    }

    private sealed record ColumnRow(int TableId, string Schema, string Table, TBColumn? Column, string Description);

    private sealed record IndexRow(int TableId, int IndexId, string Name, bool IsPrimaryKey,
        bool IsUnique, bool IsConstraint, byte Order, TBIndexColumn Column, bool CanManage);

    private sealed record ForeignKeyRow(int TableId, int ForeignKeyId, string Name, int Order,
        string SourceColumn, string TargetSchema, string TargetTable, string TargetColumn,
        byte OnDelete, byte OnUpdate, bool CanManage);
}
