using System.Data;
using FlowORM.Net.Attributes;

namespace FlowORM.Net.SqlServer.Migration;

internal sealed class TBEntity
{
    public required string SchemaName { get; init; }
    public required string TableName { get; init; }
    public required bool IsDB { get; init; }
    public IReadOnlyList<TBColumn> Columns { get; init; } = [];
    public TBPrimaryKey? PrimaryKey { get; init; }
    public IReadOnlyList<TBUniqueKey> UniqueKeys { get; init; } = [];
    public IReadOnlyList<TBIndex> Indexes { get; init; } = [];
    public IReadOnlyList<TBForeignKey> ForeignKeys { get; init; } = [];
    public IReadOnlyList<string> UnsupportedColumns { get; init; } = [];
}

internal sealed record TBColumn(
    string Name, SqlDbType SqlType, bool IsNullable, int? Size = null, int? FractionalDigits = null);

internal sealed record TBPrimaryKey(string Name, IReadOnlyList<string> Columns, bool CanManage = true);

internal sealed record TBUniqueKey(
    string Name, IReadOnlyList<string> Columns, bool IsConstraint, bool CanManage = true);

internal sealed record TBIndex(
    string Name, IReadOnlyList<TBIndexColumn> Columns, bool CanManage = true);

internal sealed record TBIndexColumn(string Name, bool IsDescending = false);

internal sealed record TBForeignKey(
    string Name, IReadOnlyList<string> Columns, string ReferencedSchemaName,
    string ReferencedTableName, IReadOnlyList<string> ReferencedColumns,
    TBReferentialAction OnDelete, TBReferentialAction OnUpdate, bool CanManage = true);
