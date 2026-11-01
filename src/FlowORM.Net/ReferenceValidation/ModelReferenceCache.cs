using System.Collections.Concurrent;
using System.Reflection;
using FlowORM.Net.Models;

namespace FlowORM.Net.ReferenceValidation;

/// <summary>Static, lazily populated metadata cache; no application initialization is required.</summary>
public static class ModelReferenceCache
{
    private static readonly ConcurrentDictionary<Type, Lazy<ModelRefMetaData>> Cache = new();

    /// <summary>Returns cached metadata, building it once per model type.</summary>
    public static ModelRefMetaData Get(Type modelType) => Cache.GetOrAdd(
        modelType, type => new Lazy<ModelRefMetaData>(() => Build(type),
            LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private static ModelRefMetaData Build(Type modelType)
    {
        if (!typeof(DBModel).IsAssignableFrom(modelType))
            throw new InvalidOperationException($"{modelType.Name} must inherit DBModel.");
        var nullability = new NullabilityInfoContext();
        var references = new List<PropertyReferenceInfo>();
        foreach (var property in modelType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var attr = property.GetCustomAttribute<ValidateReferenceAttribute>(true);
            if (attr is null) continue;
            if (property.GetMethod is null || property.GetIndexParameters().Length != 0)
                throw new InvalidOperationException($"Invalid reference property {modelType.Name}.{property.Name}.");
            var target = attr.TargetModelType ?? ResolveType(attr.TargetModelName);
            if (!typeof(DBModel).IsAssignableFrom(target) || target.IsAbstract || target.ContainsGenericParameters)
                throw new InvalidOperationException($"Invalid reference target {target.Name}.");
            var key = target.GetProperty(attr.TargetKey, BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"Unknown target key {target.Name}.{attr.TargetKey}.");
            if (key.GetMethod is null || key.GetIndexParameters().Length != 0)
                throw new InvalidOperationException($"Invalid target key {target.Name}.{key.Name}.");
            var sourceType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var targetType = Nullable.GetUnderlyingType(key.PropertyType) ?? key.PropertyType;
            if (sourceType != targetType)
                throw new InvalidOperationException($"Reference key type mismatch: {modelType.Name}.{property.Name} and {target.Name}.{key.Name}.");
            var inferredRequired = property.PropertyType.IsValueType
                ? Nullable.GetUnderlyingType(property.PropertyType) is null
                : nullability.Create(property).ReadState == NullabilityState.NotNull;
            var required = attr.Required || (attr.InferRequired && inferredRequired);
            foreach (var rule in attr.Rules)
            {
                var contract = typeof(IReferenceRule<>).MakeGenericType(target);
                if (!contract.IsAssignableFrom(rule) || rule.IsAbstract || rule.GetConstructor(Type.EmptyTypes) is null)
                    throw new InvalidOperationException($"Rule {rule.Name} must implement {contract.Name} and have a public parameterless constructor.");
            }
            references.Add(new(property, target, key, required,
                Array.AsReadOnly(attr.RunOn.Distinct().ToArray()),
                Array.AsReadOnly(attr.Rules.Distinct().ToArray())));
        }
        return new(modelType, references.AsReadOnly());
    }

    private static Type ResolveType(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Reference target model is required.");
        var resolved = Type.GetType(name, false);
        if (resolved is not null) return resolved;
        var matches = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType(name, false)).Where(t => t is not null).Distinct().ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException($"Reference model '{name}' is missing or ambiguous; use its assembly-qualified name.");
        return matches[0]!;
    }
}
