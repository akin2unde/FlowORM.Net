using System.Data;
using System.Globalization;
using System.Reflection;
using FlowORM.Net.Attributes;
using FlowORM.Net.Configuration;
using FlowORM.Net.Models;
using FlowORM.Net.SqlServer.Migration;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace FlowORM.Net.SqlServer;

public sealed partial class SqlServerSchemaSynchronizer
{
    private async Task<bool?> ExecuteTransactionAsync(SqlConnection connection, string target, string operation,
        Func<MigrationExecution, Task> apply, List<string> warnings, CancellationToken cancellationToken)
    {
        var execution = await ApplyTransactionAsync(connection, target, operation, apply, cancellationToken);
        if (execution is null)
        {
            return null;
        }

        warnings.AddRange(execution.Warnings);
        if (execution.Statements.Count == 0)
        {
            return false;
        }

        await TryWriteLogAsync(connection, target, operation, string.Join(Environment.NewLine, execution.Statements),
            "Completed", null, cancellationToken);
        return true;
    }

    private async Task<MigrationExecution?> ApplyTransactionAsync(SqlConnection connection, string target,
        string operation, Func<MigrationExecution, Task> apply, CancellationToken cancellationToken)
    {
        var statements = new List<string>();
        try
        {
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
            var execution = new MigrationExecution(connection, transaction, cancellationToken, statements);
            await apply(execution);
            await transaction.CommitAsync(cancellationToken);
            return execution;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await ReportFailureAsync(connection, target, operation, exception, cancellationToken,
                string.Join(Environment.NewLine, statements));
            if (_options.Migrations.FailureMode == MigrationFailureMode.StopApplication)
            {
                throw;
            }

            return null;
        }
    }

    private async Task ReportFailureAsync(SqlConnection connection, string target, string operation,
        Exception exception, CancellationToken cancellationToken, string sql = "")
    {
        _logger.LogError(exception, "SQL migration operation {Operation} failed for {Target}.", operation, target);
        await TryWriteLogAsync(connection, target, operation, sql, "Failed", exception.Message, cancellationToken);
    }

    private async Task TryWriteLogAsync(SqlConnection connection, string target, string operation,
        string sql, string status, string? message, CancellationToken cancellationToken)
    {
        try
        {
            await WriteMigrationLog(connection, Guid.NewGuid(), target[..Math.Min(target.Length, 250)],
                operation, target[..Math.Min(target.Length, 500)], sql, status, message, DateTime.UtcNow, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Could not persist SQL migration operation {Operation} for {Target}.", operation, target);
        }
    }

    private async Task ApplyTableAsync(MigrationExecution execution, TablePlan plan)
    {
        var table = plan.Desired;
        var name = QualifiedName(table);
        if (plan.Current is null)
        {
            var definitions = table.Columns.Select(column => $"{Quote(column.Name)} {ColumnDefinition(column)}");
            var fields = string.Join(", ", definitions.Append(PrimaryKeyDefinition(table.PrimaryKey!)));
            await execution.RunAsync($"CREATE TABLE {name} ({fields});");
        }
        else
        {
            if (plan.ReplacePrimaryKey && plan.Current.PrimaryKey is not null)
            {
                await execution.RunAsync(DropConstraintSql(table, plan.Current.PrimaryKey.Name));
            }

            foreach (var key in plan.DropUniqueKeys)
            {
                var sql = key.IsConstraint ? DropConstraintSql(table, key.Name) : DropIndexSql(table, key.Name);
                await execution.RunAsync(sql);
            }

            foreach (var index in plan.DropIndexes)
            {
                await execution.RunAsync(DropIndexSql(table, index.Name));
            }

            foreach (var column in plan.Columns)
            {
                await ApplyColumnAsync(execution, plan, column);
            }

            if (plan.ReplacePrimaryKey)
            {
                await execution.RunAsync($"ALTER TABLE {name} ADD {PrimaryKeyDefinition(table.PrimaryKey!)};");
            }
        }

        foreach (var key in plan.AddUniqueKeys)
        {
            await execution.RunAsync($"CREATE UNIQUE INDEX {Quote(key.Name)} ON {name} ({QuoteColumns(key.Columns)});");
        }

        foreach (var index in plan.AddIndexes)
        {
            var columns = string.Join(", ", index.Columns.Select(column =>
                $"{Quote(column.Name)} {(column.IsDescending ? "DESC" : "ASC")}"));
            await execution.RunAsync($"CREATE INDEX {Quote(index.Name)} ON {name} ({columns});");
        }
    }

    private async Task ApplyColumnAsync(MigrationExecution execution, TablePlan plan, ColumnChange change)
    {
        var table = plan.Desired;
        var tableName = QualifiedName(table);
        if (change.Desired is null)
        {
            var column = change.Current!;
            var force = plan.Model.ModelType.GetCustomAttributes<ForceRemoveColumnAttribute>()
                .Any(attribute => SameName(attribute.ColumnName, column.Name));
            if (!force && await ColumnHasValuesAsync(execution, table, column.Name))
            {
                execution.Warnings.Add($"Preserved {FullName(table)}.{column.Name} because it contains data. " +
                    $"Use [ForceRemoveColumn(\"{column.Name}\")] to authorize the drop.");
                return;
            }

            await DropColumnAsync(execution, table, column.Name);
            return;
        }

        var desired = change.Desired;
        if (change.Current is null)
        {
            var defaultValue = change.Metadata?.PropertyName == nameof(DBModel.Version) ? " DEFAULT (1)" : "";
            await execution.RunAsync($"ALTER TABLE {tableName} ADD {Quote(desired.Name)} {ColumnDefinition(desired)}{defaultValue};");
            return;
        }

        var current = change.Current;
        if (!SameName(current.Name, desired.Name))
        {
            var objectName = $"{tableName}.{Quote(current.Name)}";
            await execution.RunAsync("EXEC sys.sp_rename @oldName, @newName, N'COLUMN';",
                new SqlParameter("@oldName", objectName), new SqlParameter("@newName", desired.Name));
            current = current with { Name = desired.Name };
        }

        if ((current with { Name = desired.Name }) == desired)
        {
            return;
        }

        if (change.Metadata?.IsEnum == true && IsText(current.SqlType) != IsText(desired.SqlType))
        {
            await ConvertEnumAsync(execution, table, current, desired, change.Metadata);
            return;
        }

        if (IsRiskyAlter(current, desired) && !_options.Migrations.AllowDestructiveChanges
            && await ColumnHasValuesAsync(execution, table, current.Name))
        {
            throw new InvalidOperationException($"Changing {FullName(table)}.{current.Name} can alter stored values. " +
                "Enable Migrations.AllowDestructiveChanges after reviewing the change.");
        }

        await execution.RunAsync(AlterColumnSql(table, desired));
    }

    private static bool IsRiskyAlter(TBColumn current, TBColumn desired)
    {
        return current.SqlType != desired.SqlType
            || (desired.Size is > 0 && (current.Size == 0 || current.Size > desired.Size))
            || current.FractionalDigits > desired.FractionalDigits
            || (desired.SqlType == SqlDbType.Decimal
                && (current.Size - current.FractionalDigits) > (desired.Size - desired.FractionalDigits));
    }

    private static bool IsText(SqlDbType type)
        => type is SqlDbType.Char or SqlDbType.NChar or SqlDbType.VarChar or SqlDbType.NVarChar;

    private static string AlterColumnSql(TBEntity table, TBColumn column)
        => $"ALTER TABLE {QualifiedName(table)} ALTER COLUMN {Quote(column.Name)} {ColumnDefinition(column)};";

    private static Task<bool> ColumnHasValuesAsync(MigrationExecution execution, TBEntity table, string column)
    {
        return execution.ExistsAsync($"SELECT TOP (1) 1 FROM {QualifiedName(table)} WITH (TABLOCKX, HOLDLOCK) " +
            $"WHERE {Quote(column)} IS NOT NULL;");
    }

    private static async Task DropColumnAsync(MigrationExecution execution, TBEntity table, string column)
    {
        var defaultName = await execution.ScalarAsync("""
            SELECT dc.name FROM sys.default_constraints AS dc
            JOIN sys.columns AS c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
            WHERE dc.parent_object_id = OBJECT_ID(@tableName, N'U') AND c.name = @columnName;
            """, new SqlParameter("@tableName", QualifiedName(table)), new SqlParameter("@columnName", column));
        if (defaultName is string constraint)
        {
            await execution.RunAsync(DropConstraintSql(table, constraint));
        }

        await execution.RunAsync($"ALTER TABLE {QualifiedName(table)} DROP COLUMN {Quote(column)};");
    }

    private static async Task ConvertEnumAsync(MigrationExecution execution, TBEntity table, TBColumn current,
        TBColumn desired, FlowORM.Net.Metadata.DBColumnMetadata metadata)
    {
        if (!await ColumnHasValuesAsync(execution, table, current.Name))
        {
            await execution.RunAsync(AlterColumnSql(table, desired));
            return;
        }

        if (!metadata.Property.IsDefined(typeof(ConvertEnumStorageAttribute), true))
        {
            throw new InvalidOperationException($"Populated enum column {FullName(table)}.{current.Name} needs [ConvertEnumStorage].");
        }

        var fromText = IsText(current.SqlType);
        var enumType = metadata.UnderlyingType;
        var field = Quote(current.Name);
        var tableName = QualifiedName(table);
        var values = await execution.ReadStringsAsync(
            $"SELECT DISTINCT CONVERT(nvarchar(max), {field}) COLLATE Latin1_General_100_BIN2 " +
            $"FROM {tableName} WHERE {field} IS NOT NULL;");
        var mappings = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var value in values)
        {
            mappings.Add(value, GetConvertedEnumValue(enumType, value, fromText));
        }

        var temporary = current with { SqlType = SqlDbType.NVarChar, Size = 0, FractionalDigits = null };
        await execution.RunAsync(AlterColumnSql(table, temporary));
        foreach (var (original, replacement) in mappings)
        {
            await execution.RunAsync($"UPDATE {tableName} SET {field} = @replacement " +
                $"WHERE {field} COLLATE Latin1_General_100_BIN2 = @original;",
                new SqlParameter("@original", original), new SqlParameter("@replacement", replacement));
        }

        await execution.RunAsync(AlterColumnSql(table, desired));
    }

    private static string GetConvertedEnumValue(Type enumType, string value, bool fromText)
    {
        if (Enum.TryParse(enumType, value, ignoreCase: false, out var parsed) && parsed is not null)
        {
            var name = parsed.ToString()!;
            var named = name.Split(", ").All(part => Enum.GetNames(enumType).Contains(part, StringComparer.Ordinal));
            if (named && (!fromText || string.Equals(value, name, StringComparison.Ordinal)))
            {
                return fromText ? Convert.ToInt32(parsed, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) : name;
            }
        }

        throw new InvalidOperationException($"Value '{value}' cannot be converted for enum '{enumType.Name}'.");
    }

    private static string ColumnDefinition(TBColumn column)
    {
        var type = column.SqlType switch
        {
            SqlDbType.NVarChar or SqlDbType.VarBinary =>
                $"{column.SqlType}({(column.Size == 0 ? "MAX" : column.Size?.ToString(CultureInfo.InvariantCulture))})",
            SqlDbType.Decimal => $"DECIMAL({column.Size}, {column.FractionalDigits})",
            SqlDbType.DateTime2 or SqlDbType.DateTimeOffset or SqlDbType.Time =>
                $"{column.SqlType}({column.FractionalDigits})",
            _ => column.SqlType.ToString()
        };
        return $"{type} {(column.IsNullable ? "NULL" : "NOT NULL")}";
    }

    private static string PrimaryKeyDefinition(TBPrimaryKey key)
        => $"CONSTRAINT {Quote(key.Name)} PRIMARY KEY ({QuoteColumns(key.Columns)})";

    private static string DropConstraintSql(TBEntity table, string name)
        => $"ALTER TABLE {QualifiedName(table)} DROP CONSTRAINT {Quote(name)};";

    private static string DropIndexSql(TBEntity table, string name)
        => $"DROP INDEX {Quote(name)} ON {QualifiedName(table)};";

    private static string Quote(string name) => $"[{EscapeIdentifier(name)}]";
    private static string QuoteColumns(IEnumerable<string> columns) => string.Join(", ", columns.Select(Quote));
    private static string QualifiedName(TBEntity table) => QualifiedName(table.SchemaName, table.TableName);
    private static string QualifiedName(string schema, string table) => $"{Quote(schema)}.{Quote(table)}";
    private static string FullName(TBEntity table) => $"{table.SchemaName}.{table.TableName}";

    private sealed class MigrationExecution(SqlConnection connection, SqlTransaction transaction,
        CancellationToken cancellationToken, List<string> statements)
    {
        internal List<string> Warnings { get; } = [];
        internal List<string> Statements => statements;

        internal async Task RunAsync(string sql, params SqlParameter[] parameters)
        {
            Statements.Add(sql);
            await using var command = CreateCommand(sql, parameters);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        internal async Task<object?> ScalarAsync(string sql, params SqlParameter[] parameters)
        {
            await using var command = CreateCommand(sql, parameters);
            return await command.ExecuteScalarAsync(cancellationToken);
        }

        internal async Task<bool> ExistsAsync(string sql)
            => await ScalarAsync(sql) is not null and not DBNull;

        internal async Task<List<string>> ReadStringsAsync(string sql)
        {
            await using var command = CreateCommand(sql, []);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var values = new List<string>();
            while (await reader.ReadAsync(cancellationToken))
            {
                values.Add(reader.GetString(0));
            }

            return values;
        }

        private SqlCommand CreateCommand(string sql, SqlParameter[] parameters)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.Parameters.AddRange(parameters);
            return command;
        }
    }
}
