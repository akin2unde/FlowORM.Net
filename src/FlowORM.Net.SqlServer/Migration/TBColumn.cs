using System.Data;
using FlowORM.Net.Attributes;

namespace FlowORM.Net.SqlServer.Migration;

internal sealed record TBColumn(
    string Name, SqlDbType SqlType, bool IsNullable, int? Size = null, int? FractionalDigits = null);

