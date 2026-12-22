using Mono.Cecil;

namespace ADPopusk.Core.Obfuscation;

internal static class MetadataStripper
{
    private static readonly HashSet<string> DebugAttributes = new(StringComparer.Ordinal)
    {
        "System.Diagnostics.DebuggableAttribute",
        "System.Diagnostics.DebuggerStepThroughAttribute",
        "System.Diagnostics.DebuggerHiddenAttribute",
        "System.Diagnostics.DebuggerNonUserCodeAttribute"
    };

    public static int Strip(AssemblyDefinition assembly, bool removePdbResources)
    {
        int removed = RemoveAttributes(assembly);

        foreach (var module in assembly.Modules)
        {
            removed += RemoveAttributes(module);

            if (removePdbResources)
            {
                var pdbResources = module.Resources
                    .Where(r => r.Name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ||
                                r.Name.EndsWith(".ppdb", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                foreach (var resource in pdbResources)
                {
                    module.Resources.Remove(resource);
                    removed++;
                }
            }

            foreach (var type in module.Types)
            {
                removed += StripType(type);
            }
        }

        return removed;
    }

    private static int StripType(TypeDefinition type)
    {
        int removed = RemoveAttributes(type);
        foreach (var method in type.Methods)
        {
            removed += RemoveAttributes(method);
        }

        foreach (var field in type.Fields)
        {
            removed += RemoveAttributes(field);
        }

        foreach (var property in type.Properties)
        {
            removed += RemoveAttributes(property);
        }

        foreach (var nested in type.NestedTypes)
        {
            removed += StripType(nested);
        }

        return removed;
    }

    private static int RemoveAttributes(ICustomAttributeProvider provider)
    {
        if (!provider.HasCustomAttributes)
        {
            return 0;
        }

        var toRemove = provider.CustomAttributes
            .Where(a => DebugAttributes.Contains(a.AttributeType.FullName))
            .ToList();
        foreach (var attribute in toRemove)
        {
            provider.CustomAttributes.Remove(attribute);
        }

        return toRemove.Count;
    }
}
