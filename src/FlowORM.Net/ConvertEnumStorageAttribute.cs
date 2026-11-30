namespace FlowORM.Net.Attributes;

/// <summary>Authorizes conversion of existing SQL values when changing a property's enum storage.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ConvertEnumStorageAttribute : Attribute
{
}
