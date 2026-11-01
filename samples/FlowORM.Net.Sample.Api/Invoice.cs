using FlowORM.Net.Models;
using FlowORM.Net.ReferenceValidation;

namespace FlowORM.Net.Sample.Api;

/// <summary>Demonstrates opt-in validation of a customer reference.</summary>
public sealed class Invoice : DBModel
{
    /// <summary>Customer code; empty values are rejected when validation is requested.</summary>
    [ValidateReference(typeof(Customer), nameof(Customer.Code),
        Required = true,
        Rules = [typeof(ActiveCustomerReferenceRule)])]
    public string CustomerCode { get; set; } = string.Empty;

    /// <summary>Invoice amount.</summary>
    public decimal Amount { get; set; }
}
