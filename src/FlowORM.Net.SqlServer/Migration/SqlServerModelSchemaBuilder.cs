using System.Data;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using FlowORM.Net.Attributes;
using FlowORM.Net.Configuration;
using FlowORM.Net.Metadata;
using FlowORM.Net.SqlServer.Migration;

namespace FlowORM.Net.SqlServer;

public sealed partial class SqlServerSchemaSynchronizer
{
    private static TBEntity BuildModelSchema(
        DBModelMetadata model,
        string schema,
        IReadOnlyDictionary<Type, (DBModelMetadata Model, string Schema)> models)
    {
        var persisted = model.PersistedColumns.ToArray();
        if (model.CodeColumn.Ignore || (model.TenantScoped && model.TenantColumn is null))
        {
            throw new InvalidOperationException($"Model '{model.ModelName}' must persist its FlowORM identity columns.");
        }

        ValidateNames(persisted.Select(column => column.ColumnName));
        var tenant = model.TenantScoped ? model.TenantColumn : null;
        var identity = WithTenant(tenant, [model.CodeColumn.ColumnName]);
        var customKey = model.ModelType.GetCustomAttribute<PrimaryKeyAttribute>();
        var primaryColumns = customKey is null
            ? identity
            : WithTenant(tenant, ResolveColumns(model, customKey.Properties));
        var columns = persisted.Select(column => BuildModelColumn(column, primaryColumns, identity)).ToArray();
        var uniqueKeys = new List<TBUniqueKey>();
        var indexes = new List<TBIndex>();

        if (!SameColumnSet(identity, primaryColumns))
        {
            uniqueKeys.Add(new TBUniqueKey(ManagedName(BuildUniqueIndexName(model.TableName, "FlowOrmIdentity")),
                identity, false));
        }

        var uniqueProperties = persisted.SelectMany(column => column.Property.GetCustomAttributes<UniqueAttribute>(true)
            .Select(attribute => (Column: column, Attribute: attribute))).ToArray();

        foreach (var item in uniqueProperties.Where(item => string.IsNullOrWhiteSpace(item.Attribute.Group)))
        {
            AddUniqueKey(uniqueKeys, primaryColumns, BuildUniqueIndexName(model.TableName, item.Column.ColumnName),
                WithTenant(tenant, [item.Column.ColumnName]));
        }

        foreach (var group in uniqueProperties.Where(item => !string.IsNullOrWhiteSpace(item.Attribute.Group))
            .GroupBy(item => item.Attribute.Group!, StringComparer.OrdinalIgnoreCase))
        {
            AddUniqueKey(uniqueKeys, primaryColumns, BuildCompositeUniqueIndexName(model.TableName, group.Key),
                WithTenant(tenant, group.Select(item => item.Column.ColumnName)));
        }

        var indexProperties = persisted.SelectMany(column => column.Property.GetCustomAttributes<IndexAttribute>(true)
            .Select(attribute => (Column: column, Attribute: attribute)));
        foreach (var group in indexProperties.GroupBy(
            item => item.Attribute.Name ?? item.Column.ColumnName, StringComparer.OrdinalIgnoreCase))
        {
            var indexColumns = new List<TBIndexColumn>();
            if (tenant is not null)
            {
                indexColumns.Add(new TBIndexColumn(tenant.ColumnName));
            }

            foreach (var item in group.OrderBy(item => item.Attribute.Order))
            {
                if (indexColumns.All(column => !SameName(column.Name, item.Column.ColumnName)))
                {
                    indexColumns.Add(new TBIndexColumn(item.Column.ColumnName,
                        item.Attribute.Direction == IndexDirection.Descending));
                }
            }

            indexes.Add(new TBIndex(ManagedName($"{ManagedIndexPrefix}IX_{NormalizeName(model.TableName)}_{NormalizeName(group.Key)}"),
                indexColumns));
        }

        var foreignKeys = new List<TBForeignKey>();
        foreach (var attribute in model.ModelType.GetCustomAttributes<ForeignKeyAttribute>())
        {
            if (!models.TryGetValue(attribute.ReferencedModel, out var target))
            {
                throw new InvalidOperationException($"Foreign-key model '{attribute.ReferencedModel.Name}' must be registered with FlowORM.");
            }

            var sourceColumns = ResolveColumns(model, attribute.Properties);
            var targetColumns = ResolveColumns(target.Model, attribute.ReferencedProperties);
            if (target.Model.TenantColumn is not null)
            {
                if (tenant is null)
                {
                    throw new InvalidOperationException("A global table cannot declare a foreign key to a tenant-scoped model.");
                }

                sourceColumns = PrependTenant(tenant.ColumnName, sourceColumns);
                targetColumns = PrependTenant(target.Model.TenantColumn.ColumnName, targetColumns);
            }

            if (sourceColumns.Length != targetColumns.Length)
            {
                throw new InvalidOperationException($"Foreign key on '{model.TableName}' needs the same number of source and target columns.");
            }

            var name = ManagedName($"{ManagedIndexPrefix}FK_{NormalizeName(model.TableName)}_" +
                $"{NormalizeName(target.Model.TableName)}_{string.Join("_", sourceColumns.Select(NormalizeName))}");
            foreignKeys.Add(new TBForeignKey(name, sourceColumns, target.Schema, target.Model.TableName,
                targetColumns, attribute.OnDelete, attribute.OnUpdate));
        }

        ValidateNames(indexes.Select(index => index.Name).Concat(uniqueKeys.Select(key => key.Name)));
        ValidateNames(foreignKeys.Select(key => key.Name));

        return new TBEntity
        {
            SchemaName = schema,
            TableName = model.TableName,
            IsDB = false,
            Columns = columns,
            PrimaryKey = new TBPrimaryKey(ManagedName(BuildPrimaryKeyName(model.TableName)), primaryColumns),
            UniqueKeys = uniqueKeys,
            Indexes = indexes,
            ForeignKeys = foreignKeys
        };
    }

    private static TBColumn BuildModelColumn(
        DBColumnMetadata column, IReadOnlyList<string> primaryColumns, IReadOnlyList<string> identity)
    {
        var type = GetSqlTypeDefinition(column);
        var sqlType = SqlServerSchemaReader.ParseSqlType(type.TypeName)
            ?? throw new InvalidOperationException($"No SQL mapping for '{type.TypeName}'.");
        int? size = sqlType switch
        {
            SqlDbType.Decimal => type.Precision,
            SqlDbType.NVarChar or SqlDbType.VarBinary => type.Length == -1 ? 0 : type.Length,
            _ => null
        };
        int? digits = sqlType is SqlDbType.Decimal or SqlDbType.Time
            or SqlDbType.DateTime2 or SqlDbType.DateTimeOffset ? type.Scale : null;
        var nullable = IsNullable(column) && !ContainsColumn(primaryColumns, column.ColumnName)
            && !ContainsColumn(identity, column.ColumnName);
        return new TBColumn(column.ColumnName, sqlType, nullable, size, digits);
    }

    private static void AddUniqueKey(
        List<TBUniqueKey> keys, string[] primaryColumns, string name, string[] columns)
    {
        if (!SameColumnSet(primaryColumns, columns) && keys.All(key => !SameColumnSet(key.Columns, columns)))
        {
            keys.Add(new TBUniqueKey(ManagedName(name), columns, false));
        }
    }

    private static string[] ResolveColumns(DBModelMetadata model, IReadOnlyList<string> properties)
    {
        if (properties.Count == 0)
        {
            throw new InvalidOperationException($"A key on '{model.TableName}' must declare at least one column.");
        }

        var columns = model.PersistedColumns.ToDictionary(column => column.PropertyName, StringComparer.Ordinal);
        var result = properties.Select(property => columns.TryGetValue(property, out var column)
            ? column.ColumnName
            : throw new InvalidOperationException($"'{model.ModelName}.{property}' is not a persisted property.")).ToArray();
        ValidateNames(result);
        return result;
    }

    private static string[] WithTenant(DBColumnMetadata? tenant, IEnumerable<string> columns)
    {
        return tenant is null ? columns.ToArray() : PrependTenant(tenant.ColumnName, columns);
    }

    private static string[] PrependTenant(string tenantColumn, IEnumerable<string> columns)
    {
        return columns.Prepend(tenantColumn).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string ManagedName(string name)
    {
        if (name.Length <= 128)
        {
            return name;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16];
        return $"{name[..111]}_{hash}";
    }

    private static void ValidateNames(IEnumerable<string> names)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (!used.Add(name))
            {
                throw new InvalidOperationException($"Duplicate SQL name '{name}' in the migration model.");
            }
        }
    }
}
