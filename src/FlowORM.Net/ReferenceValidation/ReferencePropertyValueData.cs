namespace FlowORM.Net.ReferenceValidation;

/// <summary>Values collected for a reference property.</summary>
public sealed record ReferencePropertyValueData(PropertyReferenceInfo Reference)
{
    /// <summary>Values to validate.</summary>
    public List<ReferencePropertyValue> Values { get; } = [];
}
