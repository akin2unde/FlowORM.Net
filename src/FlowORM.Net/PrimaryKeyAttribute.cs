namespace FlowORM.Net.Attributes;

/// <summary>Declares the ordered CLR properties of a custom SQL Server primary key.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class PrimaryKeyAttribute(params string[] properties) : Attribute
{
    /// <summary>Gets the CLR property names in key order.</summary>
    public IReadOnlyList<string> Properties { get; } = properties;
}
