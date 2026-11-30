using FlowORM.Net.Attributes;

namespace FlowORM.Net.SqlServer.Migration;

internal sealed record TBForeignKey(
    string Name, IReadOnlyList<string> Columns, string ReferencedSchemaName,
    string ReferencedTableName, IReadOnlyList<string> ReferencedColumns,
    TBReferentialAction OnDelete, TBReferentialAction OnUpdate, bool CanManage = true);
