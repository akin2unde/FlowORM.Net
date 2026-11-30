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



