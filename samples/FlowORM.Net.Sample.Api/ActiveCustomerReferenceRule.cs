using System.Linq.Expressions;
using FlowORM.Net.Models;
using FlowORM.Net.ReferenceValidation;

namespace FlowORM.Net.Sample.Api;

/// <summary>Requires referenced customers to be active.</summary>
public sealed class ActiveCustomerReferenceRule : IReferenceRule<Customer>
{
    /// <inheritdoc />
    public Expression<Func<Customer, bool>> GetPredicate() =>
        customer => customer.Status == CustomerStatus.Active;
}
