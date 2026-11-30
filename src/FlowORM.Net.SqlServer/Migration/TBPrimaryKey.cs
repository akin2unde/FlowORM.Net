using System.Data;
using FlowORM.Net.Attributes;

namespace FlowORM.Net.SqlServer.Migration;

internal sealed record TBPrimaryKey(string Name, IReadOnlyList<string> Columns, bool CanManage = true);
