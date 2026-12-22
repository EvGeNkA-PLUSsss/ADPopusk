using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ADPopusk.Core.Obfuscation;

/// <summary>
/// Applies a rename plan to every reference before renaming the definitions themselves.
/// Resolving references while the original names are still in place is what makes generic
/// method references, member references and custom attribute constructors resolve reliably.
/// </summary>
internal sealed class ReferenceFixer
{
    private readonly RenamePlan _plan;
    private readonly List<(TypeReference Reference, string Name, string Namespace)> _typeUpdates = new();
    private readonly List<(MethodReference Reference, string Name)> _methodUpdates = new();
    private readonly List<(FieldReference Reference, string Name)> _fieldUpdates = new();
    private readonly HashSet<object> _seenTypes = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> _seenMethods = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> _seenFields = new(ReferenceEqualityComparer.Instance);

    private ReferenceFixer(RenamePlan plan)
    {
        _plan = plan;
    }

    public static void Apply(AssemblyDefinition assembly, RenamePlan plan)
    {
        var fixer = new ReferenceFixer(plan);
        foreach (var module in assembly.Modules)
        {
            fixer.TraverseModule(module);
        }

        fixer.ApplyReferenceUpdates();
        plan.ApplyToDefinitions();
    }

    private void ApplyReferenceUpdates()
    {
        foreach (var update in _typeUpdates)
        {
            update.Reference.Name = update.Name;
            update.Reference.Namespace = update.Namespace;
        }

        foreach (var update in _methodUpdates)
        {
            update.Reference.Name = update.Name;
        }

        foreach (var update in _fieldUpdates)
        {
            update.Reference.Name = update.Name;
        }
    }

    private void TraverseModule(ModuleDefinition module)
    {
        if (module.Assembly != null)
        {
            TraverseCustomAttributes(module.Assembly);
        }

        foreach (var type in module.Types)
        {
            TraverseType(type);
        }
    }

    private void TraverseType(TypeDefinition type)
    {
        TraverseCustomAttributes(type);
        TraverseTypeReference(type.BaseType);
        foreach (var iface in type.Interfaces)
        {
            TraverseTypeReference(iface.InterfaceType);
            TraverseCustomAttributes(iface);
        }

        foreach (var genericParameter in type.GenericParameters)
        {
            TraverseGenericParameter(genericParameter);
        }

        foreach (var field in type.Fields)
        {
            TraverseCustomAttributes(field);
            TraverseTypeReference(field.FieldType);
        }

        foreach (var property in type.Properties)
        {
            TraverseCustomAttributes(property);
            TraverseTypeReference(property.PropertyType);
            foreach (var parameter in property.Parameters)
            {
                TraverseParameter(parameter);
            }
        }

        foreach (var evt in type.Events)
        {
            TraverseCustomAttributes(evt);
            TraverseTypeReference(evt.EventType);
        }

        foreach (var method in type.Methods)
        {
            TraverseMethodDefinition(method);
        }

        foreach (var nested in type.NestedTypes)
        {
            TraverseType(nested);
        }
    }

    private void TraverseMethodDefinition(MethodDefinition method)
    {
        TraverseCustomAttributes(method);
        TraverseTypeReference(method.ReturnType);
        TraverseCustomAttributes(method.MethodReturnType);

        foreach (var parameter in method.Parameters)
        {
            TraverseParameter(parameter);
        }

        foreach (var genericParameter in method.GenericParameters)
        {
            TraverseGenericParameter(genericParameter);
        }

        foreach (var over in method.Overrides)
        {
            TraverseMethodReference(over);
        }

        if (!method.HasBody)
        {
            return;
        }

        MethodBody body = method.Body;
        foreach (var variable in body.Variables)
        {
            TraverseTypeReference(variable.VariableType);
        }

        foreach (var instruction in body.Instructions)
        {
            switch (instruction.Operand)
            {
                case TypeReference typeReference:
                    TraverseTypeReference(typeReference);
                    break;
                case MethodReference methodReference:
                    TraverseMethodReference(methodReference);
                    break;
                case FieldReference fieldReference:
                    TraverseFieldReference(fieldReference);
                    break;
                case CallSite callSite:
                    TraverseTypeReference(callSite.ReturnType);
                    foreach (var parameter in callSite.Parameters)
                    {
                        TraverseTypeReference(parameter.ParameterType);
                    }

                    break;
            }
        }

        foreach (var handler in body.ExceptionHandlers)
        {
            TraverseTypeReference(handler.CatchType);
        }
    }

    private void TraverseGenericParameter(GenericParameter genericParameter)
    {
        TraverseCustomAttributes(genericParameter);
        foreach (var constraint in genericParameter.Constraints)
        {
            TraverseTypeReference(constraint.ConstraintType);
            TraverseCustomAttributes(constraint);
        }
    }

    private void TraverseParameter(ParameterDefinition parameter)
    {
        TraverseCustomAttributes(parameter);
        TraverseTypeReference(parameter.ParameterType);
    }

    private void TraverseTypeReference(TypeReference? reference)
    {
        if (reference == null)
        {
            return;
        }

        if (reference is TypeDefinition)
        {
            return;
        }

        if (reference is GenericParameter)
        {
            return;
        }

        if (reference is GenericInstanceType genericInstance)
        {
            TraverseTypeReference(genericInstance.ElementType);
            foreach (var argument in genericInstance.GenericArguments)
            {
                TraverseTypeReference(argument);
            }

            return;
        }

        if (reference is ArrayType arrayType)
        {
            TraverseTypeReference(arrayType.ElementType);
            return;
        }

        if (reference is FunctionPointerType functionPointer)
        {
            TraverseTypeReference(functionPointer.ReturnType);
            foreach (var parameter in functionPointer.Parameters)
            {
                TraverseTypeReference(parameter.ParameterType);
            }

            return;
        }

        if (reference is TypeSpecification specification)
        {
            if (reference is OptionalModifierType optionalModifier)
            {
                TraverseTypeReference(optionalModifier.ModifierType);
            }
            else if (reference is RequiredModifierType requiredModifier)
            {
                TraverseTypeReference(requiredModifier.ModifierType);
            }

            TraverseTypeReference(specification.ElementType);
            return;
        }

        if (reference.DeclaringType != null)
        {
            TraverseTypeReference(reference.DeclaringType);
        }

        if (!_seenTypes.Add(reference))
        {
            return;
        }

        try
        {
            TypeDefinition? definition = reference.Resolve();
            if (definition != null)
            {
                bool hasName = _plan.Types.TryGetValue(definition, out string? newName);
                bool hasNamespace = _plan.TypeNamespaces.TryGetValue(definition, out string? newNamespace);
                if (hasName || hasNamespace)
                {
                    _typeUpdates.Add((reference, newName ?? definition.Name, newNamespace ?? definition.Namespace));
                }
            }
        }
        catch
        {
            // Unresolved external reference: nothing to rename.
        }
    }

    private void TraverseMethodReference(MethodReference? reference)
    {
        if (reference == null)
        {
            return;
        }

        if (reference is GenericInstanceMethod genericInstanceMethod)
        {
            TraverseMethodReference(genericInstanceMethod.ElementMethod);
            foreach (var argument in genericInstanceMethod.GenericArguments)
            {
                TraverseTypeReference(argument);
            }

            return;
        }

        if (reference is MethodDefinition)
        {
            // Definition objects are renamed by the plan itself; only walk their signature types.
            TraverseTypeReference(reference.DeclaringType);
            TraverseTypeReference(reference.ReturnType);
            foreach (var parameter in reference.Parameters)
            {
                TraverseTypeReference(parameter.ParameterType);
            }

            return;
        }

        if (!_seenMethods.Add(reference))
        {
            return;
        }

        try
        {
            MethodDefinition? definition = reference.Resolve();
            if (definition != null && _plan.Methods.TryGetValue(definition, out string? newName))
            {
                _methodUpdates.Add((reference, newName));
            }
        }
        catch
        {
            // Unresolved external reference: nothing to rename.
        }

        TraverseTypeReference(reference.DeclaringType);
        TraverseTypeReference(reference.ReturnType);
        foreach (var parameter in reference.Parameters)
        {
            TraverseTypeReference(parameter.ParameterType);
        }
    }

    private void TraverseFieldReference(FieldReference? reference)
    {
        if (reference == null)
        {
            return;
        }

        if (reference is FieldDefinition)
        {
            TraverseTypeReference(reference.DeclaringType);
            TraverseTypeReference(reference.FieldType);
            return;
        }

        if (!_seenFields.Add(reference))
        {
            return;
        }

        try
        {
            FieldDefinition? definition = reference.Resolve();
            if (definition != null && _plan.Fields.TryGetValue(definition, out string? newName))
            {
                _fieldUpdates.Add((reference, newName));
            }
        }
        catch
        {
            // Unresolved external reference: nothing to rename.
        }

        TraverseTypeReference(reference.DeclaringType);
        TraverseTypeReference(reference.FieldType);
    }

    private void TraverseCustomAttributes(ICustomAttributeProvider provider)
    {
        if (!provider.HasCustomAttributes)
        {
            return;
        }

        foreach (var attribute in provider.CustomAttributes)
        {
            TraverseMethodReference(attribute.Constructor);
            TraverseCustomAttributeArguments(attribute.ConstructorArguments);
            foreach (var field in attribute.Fields)
            {
                TraverseCustomAttributeArgument(field.Argument);
            }

            foreach (var property in attribute.Properties)
            {
                TraverseCustomAttributeArgument(property.Argument);
            }
        }
    }

    private void TraverseCustomAttributeArguments(Mono.Collections.Generic.Collection<CustomAttributeArgument> arguments)
    {
        foreach (var argument in arguments)
        {
            TraverseCustomAttributeArgument(argument);
        }
    }

    private void TraverseCustomAttributeArgument(CustomAttributeArgument argument)
    {
        TraverseTypeReference(argument.Type);
        if (argument.Value is TypeReference typeReference)
        {
            TraverseTypeReference(typeReference);
        }
        else if (argument.Value is CustomAttributeArgument nested)
        {
            TraverseCustomAttributeArgument(nested);
        }
        else if (argument.Value is CustomAttributeArgument[] array)
        {
            foreach (var item in array)
            {
                TraverseCustomAttributeArgument(item);
            }
        }
    }
}
