namespace FlowORM.Net.ReferenceValidation;

/// <summary>Reference value and its one-based record position.</summary>
public sealed record ReferencePropertyValue(int RecordNumber, object Value, string? Tenant);
