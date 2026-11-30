namespace FlowORM.Net.Attributes;

/// <summary>Declares a SQL Server foreign key. The target defaults to the referenced model's Code.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class ForeignKeyAttribute(Type referencedModel, params string[] properties) : Attribute
{
    /// <summary>Gets the referenced model type.</summary>
    public Type ReferencedModel { get; } = referencedModel;

    /// <summary>Gets the ordered CLR properties on the referencing model.</summary>
    public IReadOnlyList<string> Properties { get; } = properties;

    /// <summary>Gets or sets the ordered CLR properties on the referenced model.</summary>
    public string[] ReferencedProperties { get; set; } = ["Code"];

    /// <summary>Gets or sets the action applied when a referenced row is deleted.</summary>
    public TBReferentialAction OnDelete { get; set; }

    /// <summary>Gets or sets the action applied when a referenced key changes.</summary>
    public TBReferentialAction OnUpdate { get; set; }
}
