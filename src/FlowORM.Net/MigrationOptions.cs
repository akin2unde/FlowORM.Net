namespace FlowORM.Net.Configuration;

/// <summary>SQL migration configuration.</summary>
public sealed class MigrationOptions
{

    /// <summary>Allow destructive SQL changes.</summary>
    public bool AllowDestructiveChanges
    {
        get;

        set;

    }

    /// <summary>Physical dbo table names explicitly authorized for removal after model retirement.</summary>
    public ICollection<string> TablesToDrop { get; } = new List<string>();

    /// <summary>Failure behavior.</summary>
    public MigrationFailureMode FailureMode
    {
        get;

        set;

    }
    =MigrationFailureMode.LogAndContinue;

}
