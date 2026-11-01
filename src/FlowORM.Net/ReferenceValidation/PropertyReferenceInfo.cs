using System.Reflection;
using FlowORM.Net.Models;

namespace FlowORM.Net.ReferenceValidation;

/// <summary>Validated relationship metadata for a source property.</summary>
public sealed record PropertyReferenceInfo(
    PropertyInfo Property,
    Type TargetModel,
    PropertyInfo TargetProperty,
    bool IsRequired,
    IReadOnlyList<DataState> RunOn,
    IReadOnlyList<Type> Rules)
{
    /// <summary>Source property name.</summary>
    public string Name => Property.Name;
    /// <summary>Target key property name.</summary>
    public string TargetKey => TargetProperty.Name;
}
