using Mono.Cecil;

namespace ADPopusk.Core.Obfuscation;

internal sealed class RenamePlan
{
    public Dictionary<TypeDefinition, string> Types { get; } = new();
    public Dictionary<TypeDefinition, string> TypeNamespaces { get; } = new();
    public Dictionary<MethodDefinition, string> Methods { get; } = new();
    public Dictionary<FieldDefinition, string> Fields { get; } = new();
    public Dictionary<PropertyDefinition, string> Properties { get; } = new();
    public Dictionary<EventDefinition, string> Events { get; } = new();
    public Dictionary<ParameterDefinition, string> Parameters { get; } = new();
    public Dictionary<GenericParameter, string> GenericParameters { get; } = new();

    public bool IsEmpty =>
        Types.Count == 0 && TypeNamespaces.Count == 0 && Methods.Count == 0 && Fields.Count == 0 &&
        Properties.Count == 0 && Events.Count == 0 && Parameters.Count == 0 && GenericParameters.Count == 0;

    public void ApplyToDefinitions()
    {
        foreach (var pair in TypeNamespaces)
        {
            pair.Key.Namespace = pair.Value;
        }

        foreach (var pair in Types)
        {
            pair.Key.Name = pair.Value;
        }

        foreach (var pair in Fields)
        {
            pair.Key.Name = pair.Value;
        }

        foreach (var pair in Methods)
        {
            pair.Key.Name = pair.Value;
        }

        foreach (var pair in Properties)
        {
            pair.Key.Name = pair.Value;
        }

        foreach (var pair in Events)
        {
            pair.Key.Name = pair.Value;
        }

        foreach (var pair in Parameters)
        {
            pair.Key.Name = pair.Value;
        }

        foreach (var pair in GenericParameters)
        {
            pair.Key.Name = pair.Value;
        }
    }
}
