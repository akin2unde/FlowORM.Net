using FlowORM.Net.Models;

namespace FlowORM.Net.ReferenceValidation;

/// <summary>Configures opt-in validation of a persisted model reference.</summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ValidateReferenceAttribute : Attribute
{
    /// <summary>Referenced model type, when supplied directly.</summary>
    public Type? TargetModelType { get; }
    /// <summary>Referenced model name, when supplied by name.</summary>
    public string? TargetModelName { get; }
    /// <summary>Referenced property; defaults to Code.</summary>
    public string TargetKey { get; }
    /// <summary>States on which validation runs.</summary>
    public DataState[] RunOn { get; set; } = [DataState.New, DataState.Changed];
    /// <summary>Additional rule classes combined with AND.</summary>
    public Type[] Rules { get; set; } = [];
    /// <summary>Explicit requiredness; otherwise inferred from C# nullability.</summary>
    public bool Required { get; set; }
    /// <summary>Infer requiredness from nullable annotations (default true).</summary>
    public bool InferRequired { get; set; } = true;
    /// <summary>Constructs validation metadata using a model type.</summary>
    public ValidateReferenceAttribute(Type targetModel, string targetKey = nameof(DBModel.Code))
    { TargetModelType = targetModel; TargetKey = targetKey; }
    /// <summary>Constructs validation metadata using a qualified model name.</summary>
    public ValidateReferenceAttribute(string targetModelName, string targetKey = nameof(DBModel.Code))
    { TargetModelName = targetModelName; TargetKey = targetKey; }
}
