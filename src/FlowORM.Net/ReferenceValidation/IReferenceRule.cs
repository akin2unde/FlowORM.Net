using System.Linq.Expressions;
using FlowORM.Net.Models;

namespace FlowORM.Net.ReferenceValidation;

/// <summary>Returns a database-translatable condition for a referenced model.</summary>
public interface IReferenceRule<T> where T : DBModel
{
    /// <summary>Condition that a referenced record must satisfy.</summary>
    Expression<Func<T, bool>> GetPredicate();
}
