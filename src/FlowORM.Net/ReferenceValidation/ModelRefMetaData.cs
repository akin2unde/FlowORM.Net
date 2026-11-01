namespace FlowORM.Net.ReferenceValidation;

/// <summary>Cached reference metadata for one source model.</summary>
public sealed record ModelRefMetaData(Type Model, IReadOnlyList<PropertyReferenceInfo> References);
