namespace FlowORM.Net.Attributes;

/// <summary>SQL Server foreign-key action.</summary>
public enum TBReferentialAction
{
    /// <summary>Reject the change if it would break the relationship.</summary>
    NoAction,
    /// <summary>Apply the change to child rows.</summary>
    Cascade,
    /// <summary>Set the child key columns to NULL.</summary>
    SetNull,
    /// <summary>Set the child key columns to their defaults.</summary>
    SetDefault
}
