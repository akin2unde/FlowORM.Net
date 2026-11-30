namespace FlowORM.Net.SqlServer.Migration;

internal sealed record TBUniqueKey(
    string Name, IReadOnlyList<string> Columns, bool IsConstraint, bool CanManage = true);
