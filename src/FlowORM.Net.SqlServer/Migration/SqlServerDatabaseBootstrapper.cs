using System.Data;
using Microsoft.Data.SqlClient;

namespace FlowORM.Net.SqlServer.Migration;

internal static class SqlServerDatabaseBootstrapper
{
    internal static async Task<bool> OpenAsync(SqlConnection target, CancellationToken cancellationToken)
    {
        var connectionString = target.ConnectionString;
        try
        {
            await target.OpenAsync(cancellationToken);
            return false;
        }
        catch (SqlException exception) when (exception.Number == 4060)
        {
            // Check master before attempting to create the configured database.
        }

        var builder = new SqlConnectionStringBuilder(connectionString);
        var database = builder.InitialCatalog;
        builder.InitialCatalog = "master";
        builder.AttachDBFilename = string.Empty;
        await using var master = new SqlConnection(builder.ConnectionString);
        await master.OpenAsync(cancellationToken);

        await using var command = master.CreateCommand();
        command.CommandText = "SELECT DB_ID(@name);";
        command.Parameters.Add("@name", SqlDbType.NVarChar, 128).Value = database;
        var created = false;
        if (await command.ExecuteScalarAsync(cancellationToken) is null or DBNull)
        {
            await using var create = master.CreateCommand();
            var quotedName = new SqlCommandBuilder().QuoteIdentifier(database);
            create.CommandText = $"CREATE DATABASE {quotedName};";

            try
            {
                await create.ExecuteNonQueryAsync(cancellationToken);
                created = true;
            }
            catch (SqlException exception) when (exception.Number == 1801)
            {
                // Another process may have created it during startup.
            }
        }

        // Reuse the original credentials after the failed database login.
        target.ConnectionString = connectionString;
        await target.OpenAsync(cancellationToken);
        return created;
    }
}
