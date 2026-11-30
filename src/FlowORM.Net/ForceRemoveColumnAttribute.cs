namespace FlowORM.Net.Attributes;

/// <summary>Authorizes SQL migration to drop a specific retired physical column with data.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class ForceRemoveColumnAttribute(string columnName) : Attribute
{
    /// <summary>Gets the physical SQL column name.</summary>
    public string ColumnName { get; } = columnName;
}
