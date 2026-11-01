using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;
using FlowORM.Net.Models;
using FlowORM.Net.Services;

namespace FlowORM.Net.ReferenceValidation;

/// <summary>Opt-in reference validation. It never runs automatically during Save.</summary>
public static class ReferenceValidator
{
    private static readonly MethodInfo LookupMethod = typeof(ReferenceValidator)
        .GetMethod(nameof(LookupAsync), BindingFlags.Static | BindingFlags.NonPublic)!;

    /// <summary>Validates one model using its configured reference rules.</summary>
    public static Task ValidateReference<T>(T model, IDataRepository repo,
        CancellationToken cancellationToken = default) where T : DBModel =>
        ValidateReference(new List<T> { model }, repo, cancellationToken);

    /// <summary>Validates a batch; checks every New/Changed reference, including unchanged values.</summary>
    public static async Task ValidateReference<T>(IReadOnlyList<T> data, IDataRepository repo,
        CancellationToken cancellationToken = default) where T : DBModel
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(repo);
        if (data.Count == 0) return;
        var metadata = ModelReferenceCache.Get(typeof(T));
        foreach (var reference in metadata.References)
        {
            var values = new List<ReferencePropertyValue>();
            for (var i = 0; i < data.Count; i++)
            {
                var model = data[i] ?? throw new InvalidOperationException($"Record {i + 1} is null.");
                if (!reference.RunOn.Contains(model.DataState)) continue;
                var value = reference.Property.GetValue(model);
                if (value is null || value is string s && string.IsNullOrWhiteSpace(s))
                {
                    if (reference.IsRequired)
                        throw new ReferenceValidationException($"{typeof(T).Name}.{reference.Name} is required on record {i + 1}.");
                    continue;
                }
                values.Add(new(i + 1, value, model.Tenant));
            }
            if (values.Count == 0) continue;
            var method = LookupMethod.MakeGenericMethod(reference.TargetModel);
            foreach (var tenantGroup in values.GroupBy(v => v.Tenant))
            {
                var keys = tenantGroup.Select(v => v.Value).Distinct().ToArray();
                HashSet<object> existing;
                try
                {
                    var task = (Task<HashSet<object>>)method.Invoke(null,
                        [reference, keys, tenantGroup.Key, repo, cancellationToken])!;
                    existing = await task.ConfigureAwait(false);
                }
                catch (TargetInvocationException ex) when (ex.InnerException is not null)
                {
                    ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                    throw;
                }
                foreach (var item in tenantGroup)
                    if (!existing.Contains(item.Value))
                        throw new ReferenceValidationException(
                            $"{typeof(T).Name}.{reference.Name} has invalid reference '{item.Value}' on record {item.RecordNumber}.");
            }
        }
    }

    private static async Task<HashSet<object>> LookupAsync<TTarget>(
        PropertyReferenceInfo reference, object[] keys, string? tenant,
        IDataRepository repo, CancellationToken cancellationToken) where TTarget : DBModel
    {
        var parameter = Expression.Parameter(typeof(TTarget), "target");
        var property = Expression.Property(parameter, reference.TargetProperty);
        Expression match = Expression.Constant(false);
        foreach (var key in keys)
        {
            var constant = Expression.Constant(key, property.Type);
            match = Expression.OrElse(match, Expression.Equal(property, constant));
        }
        // Never allow a target from another tenant to satisfy a reference.
        // Global models are not tenant-bound.
        var isGlobal = typeof(TTarget).GetCustomAttributes(true)
            .Any(a => a.GetType().Name == "GlobalAttribute");
        if (!isGlobal && tenant is not null)
        {
            var tenantProperty = Expression.Property(parameter, nameof(DBModel.Tenant));
            match = Expression.AndAlso(match, Expression.Equal(tenantProperty,
                Expression.Constant(tenant, typeof(string))));
        }
        foreach (var ruleType in reference.Rules)
        {
            var rule = (IReferenceRule<TTarget>)Activator.CreateInstance(ruleType)!;
            var predicate = rule.GetPredicate() ?? throw new InvalidOperationException($"Rule {ruleType.Name} returned null.");
            var body = new ParameterReplacer(predicate.Parameters[0], parameter).Visit(predicate.Body)!;
            match = Expression.AndAlso(match, body);
        }
        var predicateExpression = Expression.Lambda<Func<TTarget, bool>>(match, parameter);
        var result = await repo.Select(predicateExpression, skip: 0, limit: 0,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.Data.Select(x => reference.TargetProperty.GetValue(x))
            .Where(x => x is not null).Select(x => x!).ToHashSet();
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == from ? to : base.VisitParameter(node);
    }
}

/// <summary>Raised when a referenced value does not exist or fails configured rules.</summary>
public sealed class ReferenceValidationException(string message) : Exception(message);
