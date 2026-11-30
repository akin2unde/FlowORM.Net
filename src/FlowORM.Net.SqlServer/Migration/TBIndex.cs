using System.Data;
using FlowORM.Net.Attributes;

namespace FlowORM.Net.SqlServer.Migration;

internal sealed record TBIndex(
    string Name, IReadOnlyList<TBIndexColumn> Columns, bool CanManage = true);
