namespace FlowORM.Net.Attributes;

/// <summary>Specifies a retired SQL column name to rename to the property's current mapped name.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class RenameColumnFromAttribute(string columnName) : Attribute
{
    /// <summary>Gets the old physical SQL column name.</summary>
    public string ColumnName { get; } = columnName;
}
