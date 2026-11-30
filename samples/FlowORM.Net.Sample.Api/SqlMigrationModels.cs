using FlowORM.Net.Attributes;
using FlowORM.Net.Configuration;
using FlowORM.Net.Models;

namespace FlowORM.Net.Sample.Api;

/// <summary>Parent model for the SQL Server migration sample.</summary>
[PrimaryKey(nameof(AccountNumber))]
public sealed class MigrationAccount : DBModel
{
    /// <summary>Gets or sets the account's business identifier within its tenant.</summary>
    [DBColumn(Size = 40, Nullable = false)]
    public string AccountNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the account's owner username.</summary>
    [Unique("OwnerFullName")]
    [DBColumn(Size = 60, Nullable = false)]
    public string Username { get; set; } = string.Empty;

    /// <summary>Gets or sets the account owner's display name.</summary>
    [Unique("OwnerFullName")]
    [DBColumn(Size = 100, Nullable = false)]
    public string FullName { get; set; } = string.Empty;

    /// <summary>Gets or sets the status used to test switching enum storage.</summary>
    [DBColumn(EnumStorage = EnumStorage.Number)]
    public MigrationAccountStatus Status { get; set; }

    /// <summary>Gets or sets an optional legacy field used to test protected column removal.</summary>
    [DBColumn(Size = 100)]
    public string? LegacyNote { get; set; }
}

/// <summary>Child model for the SQL Server migration sample.</summary>
[ForeignKey(typeof(MigrationAccount), nameof(AccountCode))]
[ForeignKey(typeof(MigrationAccount), nameof(BillingAccountCode))]
public sealed class MigrationAccountEntry : DBModel
{
    /// <summary>Gets or sets the FlowORM Code of the account that owns this entry.</summary>
    [Index("AccountPostedAt", Order = 1)]
    [DBColumn(Size = 50, Nullable = false)]
    public string AccountCode { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional Code of a different account used for billing.</summary>
    [DBColumn(Size = 50)]
    public string? BillingAccountCode { get; set; }

    /// <summary>Gets or sets the entry timestamp.</summary>
    [Index("AccountPostedAt", Order = 2, Direction = IndexDirection.Descending)]
    public DateTime PostedAt { get; set; }
}

/// <summary>Sample values for numeric and text enum storage.</summary>
public enum MigrationAccountStatus
{
    /// <summary>Account has been created.</summary>
    Pending = 0,
    /// <summary>Account is active.</summary>
    Active = 1
}
