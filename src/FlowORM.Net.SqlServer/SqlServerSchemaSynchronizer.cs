using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Data.SqlClient;
using FlowORM.Net.Abstractions;
using FlowORM.Net.Configuration;
using FlowORM.Net.Metadata;

namespace FlowORM.Net.SqlServer;

/// <summary>
/// Synchronizes SQL Server tables, columns, primary keys and ORM-managed unique indexes
/// with the cached <see cref="DBModelMetadata"/> definitions.
/// </summary>
public sealed partial class SqlServerSchemaSynchronizer : IDBSchemaSynchronizer
{
    private const string MigrationLogTable = "__DBMigrationLog";
    private const string ManagedIndexPrefix = "SORM_";

    private readonly IDBMetadataProvider _metadata;
    private readonly FlowOrmOptions _options;
    private readonly ILogger<SqlServerSchemaSynchronizer> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqlServerSchemaSynchronizer"/> class.
    /// </summary>
    /// <param name="metadata">The cached model metadata provider.</param>
    /// <param name="options">The FlowORM options.</param>
    public SqlServerSchemaSynchronizer(IDBMetadataProvider metadata, FlowOrmOptions options)
        : this(metadata, options, null)
    {
    }

    /// <summary>Initializes SQL schema synchronization with an application logger.</summary>
    /// <param name="metadata">The cached model metadata provider.</param>
    /// <param name="options">The FlowORM options.</param>
    /// <param name="logger">The startup and migration logger.</param>
    public SqlServerSchemaSynchronizer(
        IDBMetadataProvider metadata,
        FlowOrmOptions options,
        ILogger<SqlServerSchemaSynchronizer>? logger)
    {
        _metadata = metadata;
        _options = options;
        _logger = logger ?? NullLogger<SqlServerSchemaSynchronizer>.Instance;
    }

    private async Task EnsureMigrationLogTable(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        const string sql = """
                           IF OBJECT_ID(N'__DBMigrationLog', N'U') IS NULL
                           BEGIN
                               CREATE TABLE [__DBMigrationLog]
                               (
                                   [Id] UNIQUEIDENTIFIER NOT NULL,
                                   [Provider] NVARCHAR(50) NOT NULL,
                                   [DatabaseName] NVARCHAR(250) NOT NULL,
                                   [ModelName] NVARCHAR(250) NOT NULL,
                                   [Operation] NVARCHAR(100) NOT NULL,
                                   [Target] NVARCHAR(500) NULL,
                                   [Command] NVARCHAR(MAX) NULL,
                                   [Status] NVARCHAR(50) NOT NULL,
                                   [Error] NVARCHAR(MAX) NULL,
                                   [StartedAt] DATETIME2 NOT NULL,
                                   [CompletedAt] DATETIME2 NULL,
                                   CONSTRAINT [PK___DBMigrationLog]
                                       PRIMARY KEY ([Id])
                               );
                           END;
                           """;

        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        await command.ExecuteNonQueryAsync(
            cancellationToken);
    }

    private async Task WriteMigrationLog(
        SqlConnection connection,
        Guid id,
        string modelName,
        string operation,
        string target,
        string commandText,
        string status,
        string? error,
        DateTime? completedAt,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();

        command.CommandText = $"""
                               IF EXISTS
                               (
                                   SELECT 1
                                   FROM [{MigrationLogTable}]
                                   WHERE [Id] = @id
                               )
                               BEGIN
                                   UPDATE [{MigrationLogTable}]
                                   SET
                                       [Status] = @status,
                                       [Error] = @error,
                                       [CompletedAt] = @completedAt
                                   WHERE [Id] = @id;
                               END
                               ELSE
                               BEGIN
                                   INSERT INTO [{MigrationLogTable}]
                                   (
                                       [Id],
                                       [Provider],
                                       [DatabaseName],
                                       [ModelName],
                                       [Operation],
                                       [Target],
                                       [Command],
                                       [Status],
                                       [Error],
                                       [StartedAt],
                                       [CompletedAt]
                                   )
                                   VALUES
                                   (
                                       @id,
                                       @provider,
                                       @databaseName,
                                       @modelName,
                                       @operation,
                                       @target,
                                       @command,
                                       @status,
                                       @error,
                                       @startedAt,
                                       @completedAt
                                   );
                               END;
                               """;

        command.Parameters.AddWithValue(
            "@id",
            id);

        command.Parameters.AddWithValue(
            "@provider",
            "SqlServer");

        command.Parameters.AddWithValue(
            "@databaseName",
            connection.Database);

        command.Parameters.AddWithValue(
            "@modelName",
            modelName);

        command.Parameters.AddWithValue(
            "@operation",
            operation);

        command.Parameters.AddWithValue(
            "@target",
            target);

        command.Parameters.AddWithValue(
            "@command",
            commandText);

        command.Parameters.AddWithValue(
            "@status",
            status);

        command.Parameters.AddWithValue(
            "@error",
            (object?)error ?? DBNull.Value);

        command.Parameters.AddWithValue(
            "@startedAt",
            DateTime.UtcNow);

        command.Parameters.AddWithValue(
            "@completedAt",
            (object?)completedAt ?? DBNull.Value);

        await command.ExecuteNonQueryAsync(
            cancellationToken);
    }

    private SqlConnection CreateConnection()
    {

        var connection = _options.Connection;
        if (!string.IsNullOrWhiteSpace(connection.ConnectionString))
        {
            var configured = new SqlConnectionStringBuilder(connection.ConnectionString);
            if (string.IsNullOrWhiteSpace(configured.InitialCatalog))
            {
                if (string.IsNullOrWhiteSpace(connection.DatabaseName))
                {
                    throw new InvalidOperationException(
                        "FlowORM SQL Server requires a DatabaseName. Set Connection.DatabaseName or include Initial Catalog/Database in Connection.ConnectionString.");
                }

                configured.InitialCatalog = connection.DatabaseName;
            }

            configured.Pooling = false;
            return new SqlConnection(configured.ConnectionString);
        }

        if (string.IsNullOrWhiteSpace(connection.DatabaseName))
        {
            throw new InvalidOperationException(
                "FlowORM SQL Server requires Connection.DatabaseName when ConnectionString is not supplied.");
        }
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = connection.Port > 0
                ? $"{connection.Host},{connection.Port}"
                : connection.Host,
            InitialCatalog = connection.DatabaseName,
            Encrypt = connection.UseSsl,
            TrustServerCertificate = !connection.UseSsl
        };

        if (string.IsNullOrWhiteSpace(connection.Username))
        {
            builder.IntegratedSecurity = true;
        }
        else
        {
            builder.UserID = connection.Username;
            builder.Password = connection.Password ?? string.Empty;
        }

        foreach (var option in connection.Options)
        {
            builder[option.Key] = option.Value;
        }

        builder.Pooling = false;
        return new SqlConnection(builder.ConnectionString);
    }

    private static (string TypeName, int Length, byte Precision, byte Scale) GetSqlTypeDefinition(
        DBColumnMetadata column)
    {
        var type = column.UnderlyingType;

        if (column.IsEnum)
        {
            return column.EnumStorage == EnumStorage.Number
                ? ("int", 4, (byte)10, (byte)0)
                : ("nvarchar", NormalizeStringLength(column.Size), (byte)0, (byte)0);
        }

        if (type == typeof(string))
        {
            return ("nvarchar", NormalizeStringLength(column.Size), (byte)0, (byte)0);
        }

        if (type == typeof(int))
        {
            return ("int", 4, (byte)10, (byte)0);
        }

        if (type == typeof(long))
        {
            return ("bigint", 8, (byte)19, (byte)0);
        }

        if (type == typeof(short))
        {
            return ("smallint", 2, (byte)5, (byte)0);
        }

        if (type == typeof(byte))
        {
            return ("tinyint", 1, (byte)3, (byte)0);
        }

        if (type == typeof(bool))
        {
            return ("bit", 1, (byte)1, (byte)0);
        }

        if (type == typeof(decimal))
        {
            return ("decimal", 17, (byte)18, (byte)4);
        }

        if (type == typeof(double))
        {
            return ("float", 8, (byte)53, (byte)0);
        }

        if (type == typeof(float))
        {
            return ("real", 4, (byte)24, (byte)0);
        }

        if (type == typeof(Guid))
        {
            return ("uniqueidentifier", 16, (byte)0, (byte)0);
        }

        if (type == typeof(DateOnly))
        {
            return ("date", 3, (byte)10, (byte)0);
        }

        if (type == typeof(DateTime))
        {
            return ("datetime2", 8, (byte)27, (byte)7);
        }

        if (type == typeof(DateTimeOffset))
        {
            return ("datetimeoffset", 10, (byte)34, (byte)7);
        }

        if (type == typeof(TimeOnly) || type == typeof(TimeSpan))
        {
            return ("time", 5, (byte)16, (byte)7);
        }

        if (type == typeof(byte[]))
        {
            return ("varbinary", -1, (byte)0, (byte)0);
        }

        throw new NotSupportedException(
            $"CLR type '{type.FullName}' is not supported by the SQL Server schema synchronizer.");
    }

    private static bool IsNullable(
        DBColumnMetadata column)
    {
        // Code is the universal record identifier and primary key.
        return !column.IsCode && column.Nullable;
    }

    private static int NormalizeStringLength(
        int? size)
    {
        if (size == -1)
        {
            return -1;
        }

        return size is > 0
            ? size.Value
            : 50;
    }

    private static string BuildPrimaryKeyName(
        string tableName)
    {
        return $"PK_{NormalizeName(tableName)}_Code";
    }

    private static string BuildUniqueIndexName(
        string tableName,
        string columnName)
    {
        return $"{ManagedIndexPrefix}UQ_{NormalizeName(tableName)}_{NormalizeName(columnName)}";
    }

    private static string BuildCompositeUniqueIndexName(
        string tableName,
        string groupName)
    {
        return $"{ManagedIndexPrefix}UQ_{NormalizeName(tableName)}_{NormalizeName(groupName)}";
    }

    private static string NormalizeName(
        string value)
    {
        var invalid = value
            .Where(character => !char.IsLetterOrDigit(character) && character != '_')
            .Distinct()
            .ToArray();

        var result = value;

        foreach (var character in invalid)
        {
            result = result.Replace(
                character,
                '_');
        }

        return result;
    }

    private static string EscapeIdentifier(
        string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            throw new ArgumentException(
                "A SQL identifier cannot be empty.",
                nameof(identifier));
        }

        return identifier.Replace(
            "]",
            "]]",
            StringComparison.Ordinal);
    }

}
