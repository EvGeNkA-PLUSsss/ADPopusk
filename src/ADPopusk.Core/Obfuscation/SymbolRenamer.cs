using ADPopusk.Core.Models;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ADPopusk.Core.Obfuscation;

public sealed class RenameResult
{
    public int TypesRenamed { get; set; }
    public int MethodsRenamed { get; set; }
    public int FieldsRenamed { get; set; }
    public int PropertiesRenamed { get; set; }
    public int EventsRenamed { get; set; }
    public int ParametersRenamed { get; set; }
    public int GenericParametersRenamed { get; set; }
    public int NamespacesRenamed { get; set; }

    public int Total =>
        TypesRenamed + MethodsRenamed + FieldsRenamed + PropertiesRenamed +
        EventsRenamed + ParametersRenamed + GenericParametersRenamed;
}

public static class SymbolRenamer
{
    public static RenameResult Rename(
        AssemblyDefinition assembly,
        ProtectionOptions options,
        AnalysisReport? report = null,
        int seed = 0)
    {
        var engine = new RenamerEngine(assembly, options, report, seed);
        return engine.Run();
    }
}

internal sealed class RenamerEngine
{
    private static readonly HashSet<string> SerializableTypeAttributes = new(StringComparer.Ordinal)
    {
        "System.SerializableAttribute",
        "System.Runtime.Serialization.DataContractAttribute",
        "System.Xml.Serialization.XmlTypeAttribute",
        "System.Xml.Serialization.XmlRootAttribute",
        "ProtoBuf.ProtoContractAttribute",
        "MessagePack.MessagePackObjectAttribute",
        "Newtonsoft.Json.JsonObjectAttribute",
        "System.Text.Json.Serialization.JsonSerializableAttribute"
    };

    private static readonly HashSet<string> SerializedMemberAttributes = new(StringComparer.Ordinal)
    {
        "System.Runtime.Serialization.DataMemberAttribute",
        "System.Text.Json.Serialization.JsonPropertyNameAttribute",
        "System.Text.Json.Serialization.JsonIncludeAttribute",
        "Newtonsoft.Json.JsonPropertyAttribute",
        "Newtonsoft.Json.JsonIncludeAttribute",
        "System.Xml.Serialization.XmlElementAttribute",
        "System.Xml.Serialization.XmlAttributeAttribute",
        "System.Xml.Serialization.XmlArrayAttribute",
        "System.Xml.Serialization.XmlArrayItemAttribute",
        "ProtoBuf.ProtoMemberAttribute",
        "MessagePack.KeyAttribute"
    };

    private static readonly HashSet<string> SkipMethodAttributes = new(StringComparer.Ordinal)
    {
        "System.Runtime.InteropServices.DllImportAttribute",
        "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute",
        "System.Runtime.InteropServices.PreserveSigAttribute"
    };

    private static readonly HashSet<string> SkipTypeAttributes = new(StringComparer.Ordinal)
    {
        "System.Runtime.InteropServices.ComImportAttribute",
        "System.Runtime.InteropServices.GuidAttribute",
        "System.Runtime.InteropServices.UnmanagedFunctionPointerAttribute",
        "System.Runtime.CompilerServices.TypeForwardedFromAttribute",
        "System.Runtime.CompilerServices.CompilerGeneratedAttribute"
    };

    private readonly AssemblyDefinition _assembly;
    private readonly ModuleDefinition _module;
    private readonly ProtectionOptions _options;
    private readonly AnalysisReport? _report;
    private readonly NameGenerator _names;
    private readonly bool _renamePublic;
    private readonly bool _hasIvt;
    private readonly bool _serializationAware;
    private readonly bool _wpfAware;
    private readonly HashSet<string> _literalTokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _namespaceMap = new(StringComparer.Ordinal);
    private readonly Dictionary<TypeDefinition, bool> _serializableCache = new();
    private readonly Dictionary<TypeDefinition, bool> _attributeCache = new();
    private readonly Dictionary<TypeDefinition, bool> _wpfCache = new();
    private readonly Dictionary<TypeDefinition, bool> _delegateCache = new();
    private readonly Dictionary<TypeDefinition, bool> _structLayoutCache = new();
    private readonly Dictionary<TypeDefinition, bool> _comCache = new();

    public RenamerEngine(
        AssemblyDefinition assembly,
        ProtectionOptions options,
        AnalysisReport? report,
        int seed)
    {
        _assembly = assembly;
        _module = assembly.MainModule;
        _options = options;
        _report = report;
        _names = new NameGenerator(seed, options.UnreadableNames);
        _renamePublic = options.RenamePublic;
        _hasIvt = report?.HasInternalsVisibleTo ?? assembly.CustomAttributes.Any(a =>
            string.Equals(a.AttributeType.FullName, "System.Runtime.CompilerServices.InternalsVisibleToAttribute", StringComparison.Ordinal));
        _serializationAware = report?.UsesSerialization ?? false;
        _wpfAware = (report?.ReferencesWpf ?? false) || (report?.HasXamlResources ?? false);
    }

    public RenameResult Run()
    {
        var result = new RenameResult();
        if (!_options.RenameSymbols)
        {
            return result;
        }

        _names.ReserveAssembly(_assembly);
        CollectLiteralTokens();

        var plan = new RenamePlan();
        PlanTypes(plan);

        if (plan.IsEmpty)
        {
            return result;
        }

        ReferenceFixer.Apply(_assembly, plan);

        result.TypesRenamed = plan.Types.Count;
        result.MethodsRenamed = plan.Methods.Count;
        result.FieldsRenamed = plan.Fields.Count;
        result.PropertiesRenamed = plan.Properties.Count;
        result.EventsRenamed = plan.Events.Count;
        result.ParametersRenamed = plan.Parameters.Count;
        result.GenericParametersRenamed = plan.GenericParameters.Count;
        result.NamespacesRenamed = plan.TypeNamespaces.Count;
        return result;
    }

    private void PlanTypes(RenamePlan plan)
    {
        foreach (var type in _module.Types)
        {
            PlanType(type, plan);
        }
    }

    private void PlanType(TypeDefinition type, RenamePlan plan)
    {
        if (CanRenameType(type))
        {
            plan.Types[type] = _names.Next();

            if (type.DeclaringType == null && ShouldRenameNamespace(type.Namespace))
            {
                string originalNamespace = type.Namespace ?? string.Empty;
                if (!_namespaceMap.TryGetValue(originalNamespace, out string? randomizedNamespace))
                {
                    randomizedNamespace = _names.Next();
                    _namespaceMap[originalNamespace] = randomizedNamespace;
                }

                plan.TypeNamespaces[type] = randomizedNamespace;
            }
        }

        PlanMembers(type, plan);
        PlanGenericParameters(type, plan);

        foreach (var nested in type.NestedTypes)
        {
            PlanType(nested, plan);
        }
    }

    private void PlanGenericParameters(TypeDefinition type, RenamePlan plan)
    {
        if (plan.Types.ContainsKey(type))
        {
            foreach (GenericParameter genericParameter in type.GenericParameters)
            {
                if (!IsLiteralReferenced(genericParameter.Name))
                {
                    plan.GenericParameters[genericParameter] = _names.Next();
                }
            }
        }

        foreach (MethodDefinition method in type.Methods)
        {
            if (!plan.Methods.ContainsKey(method))
            {
                continue;
            }

            foreach (GenericParameter genericParameter in method.GenericParameters)
            {
                if (!IsLiteralReferenced(genericParameter.Name))
                {
                    plan.GenericParameters[genericParameter] = _names.Next();
                }
            }
        }
    }

    private bool ShouldRenameNamespace(string? namespaceName)
    {
        if (string.IsNullOrEmpty(namespaceName))
        {
            return true;
        }

        foreach (string segment in namespaceName.Split('.'))
        {
            if (_literalTokens.Contains(segment))
            {
                return false;
            }
        }

        return true;
    }

    private void PlanMembers(TypeDefinition type, RenamePlan plan)
    {
        if (type.FullName == "<Module>")
        {
            return;
        }

        var plannedAccessors = new HashSet<MethodDefinition>();

        foreach (var property in type.Properties)
        {
            if (!CanRenameProperty(property))
            {
                continue;
            }

            plan.Properties[property] = _names.Next();
            foreach (var accessor in GetAccessors(property))
            {
                plan.Methods[accessor] = _names.Next();
                plannedAccessors.Add(accessor);
            }
        }

        foreach (var evt in type.Events)
        {
            if (!CanRenameEvent(evt))
            {
                continue;
            }

            plan.Events[evt] = _names.Next();
            foreach (var accessor in GetAccessors(evt))
            {
                plan.Methods[accessor] = _names.Next();
                plannedAccessors.Add(accessor);
            }
        }

        foreach (var method in type.Methods)
        {
            if (plannedAccessors.Contains(method))
            {
                continue;
            }

            if (CanRenameMethod(method, isAccessor: false))
            {
                plan.Methods[method] = _names.Next();
            }
        }

        foreach (var field in type.Fields)
        {
            if (CanRenameField(field))
            {
                plan.Fields[field] = _names.Next();
            }
        }

        foreach (var method in type.Methods)
        {
            if (!CanRenameParameters(method))
            {
                continue;
            }

            foreach (var parameter in method.Parameters)
            {
                if (!IsLiteralReferenced(parameter.Name))
                {
                    plan.Parameters[parameter] = _names.Next();
                }
            }
        }
    }

    private bool CanRenameType(TypeDefinition type)
    {
        if (!_options.RenameSymbols || type.FullName == "<Module>")
        {
            return false;
        }

        if (IsLiteralReferenced(type.Name))
        {
            return false;
        }

        bool publiclyVisible = IsPubliclyVisible(type);
        if (!_renamePublic && publiclyVisible)
        {
            return false;
        }

        if (_hasIvt && !publiclyVisible)
        {
            return false;
        }

        if (IsInDataProtectedContext(type))
        {
            return false;
        }

        if (HasAnyAttribute(type, SkipTypeAttributes))
        {
            return false;
        }

        return true;
    }

    private bool CanRenameMethod(MethodDefinition method, bool isAccessor)
    {
        if (method.DeclaringType == null || method.DeclaringType.FullName == "<Module>")
        {
            return false;
        }

        if (!CanRenameMemberCommon(method))
        {
            return false;
        }

        if (!isAccessor && method.IsSpecialName)
        {
            return false;
        }

        if (method.IsConstructor || method.IsVirtual || method.IsAbstract)
        {
            return false;
        }

        if (method.IsPInvokeImpl || (method.ImplAttributes & (MethodImplAttributes.InternalCall | MethodImplAttributes.Native | MethodImplAttributes.Runtime)) != 0)
        {
            return false;
        }

        if (HasAnyAttribute(method, SkipMethodAttributes))
        {
            return false;
        }

        if (IsLiteralReferenced(method.Name))
        {
            return false;
        }

        TypeDefinition type = method.DeclaringType;
        if (IsMethodOwnerProtected(type))
        {
            return false;
        }

        if (IsInterfaceOrDelegate(type))
        {
            return false;
        }

        return true;
    }

    private bool CanRenameField(FieldDefinition field)
    {
        if (field.DeclaringType == null)
        {
            return false;
        }

        if (!CanRenameMemberCommon(field))
        {
            return false;
        }

        if (field.IsSpecialName || field.Name == "value__")
        {
            return false;
        }

        if (IsLiteralReferenced(field.Name))
        {
            return false;
        }

        TypeDefinition type = field.DeclaringType;
        if (type.IsEnum || IsInDataProtectedContext(type))
        {
            return false;
        }

        if (HasAnyAttribute(field, SerializedMemberAttributes))
        {
            return false;
        }

        if (_serializationAware && _renamePublic && IsExternallyVisible(field))
        {
            return false;
        }

        return true;
    }

    private bool CanRenameProperty(PropertyDefinition property)
    {
        TypeDefinition type = property.DeclaringType;
        if (type == null || type.IsInterface || property.HasParameters || IsInterfaceOrDelegate(type))
        {
            return false;
        }

        if (IsInDataProtectedContext(type) || IsMethodOwnerProtected(type))
        {
            return false;
        }

        if (HasAnyAttribute(property, SerializedMemberAttributes))
        {
            return false;
        }

        List<MethodDefinition> accessors = GetAccessors(property).ToList();
        if (accessors.Count == 0)
        {
            return false;
        }

        if (accessors.Any(a => HasAnyAttribute(a, SerializedMemberAttributes)))
        {
            return false;
        }

        if (IsLiteralReferenced(property.Name))
        {
            return false;
        }

        if (_serializationAware && _renamePublic && accessors.Any(IsExternallyVisible))
        {
            return false;
        }

        foreach (var accessor in accessors)
        {
            if (accessor.DeclaringType == null)
            {
                return false;
            }

            if (!CanRenameMemberCommon(accessor))
            {
                return false;
            }

            if (accessor.IsConstructor || accessor.IsVirtual || accessor.IsAbstract)
            {
                return false;
            }

            if (accessor.IsPInvokeImpl || (accessor.ImplAttributes & (MethodImplAttributes.InternalCall | MethodImplAttributes.Native | MethodImplAttributes.Runtime)) != 0)
            {
                return false;
            }

            if (HasAnyAttribute(accessor, SkipMethodAttributes))
            {
                return false;
            }

            if (IsLiteralReferenced(accessor.Name))
            {
                return false;
            }
        }

        return true;
    }

    private bool CanRenameEvent(EventDefinition evt)
    {
        TypeDefinition type = evt.DeclaringType;
        if (type == null || type.IsInterface || IsInterfaceOrDelegate(type))
        {
            return false;
        }

        if (IsInDataProtectedContext(type) || IsMethodOwnerProtected(type))
        {
            return false;
        }

        List<MethodDefinition> accessors = GetAccessors(evt).ToList();
        if (accessors.Count == 0)
        {
            return false;
        }

        if (IsLiteralReferenced(evt.Name))
        {
            return false;
        }

        foreach (var accessor in accessors)
        {
            if (accessor.DeclaringType == null)
            {
                return false;
            }

            if (!CanRenameMemberCommon(accessor))
            {
                return false;
            }

            if (accessor.IsConstructor || accessor.IsVirtual || accessor.IsAbstract)
            {
                return false;
            }

            if (accessor.IsPInvokeImpl || (accessor.ImplAttributes & (MethodImplAttributes.InternalCall | MethodImplAttributes.Native | MethodImplAttributes.Runtime)) != 0)
            {
                return false;
            }

            if (HasAnyAttribute(accessor, SkipMethodAttributes))
            {
                return false;
            }

            if (IsLiteralReferenced(accessor.Name))
            {
                return false;
            }
        }

        return true;
    }

    private bool CanRenameMemberCommon(MethodDefinition definition)
    {
        return CanRenameMemberCommon(definition.DeclaringType, IsExternallyVisible(definition), IsInternalApiVisibility(definition));
    }

    private bool CanRenameMemberCommon(FieldDefinition definition)
    {
        return CanRenameMemberCommon(definition.DeclaringType, IsExternallyVisible(definition), IsInternalApiVisibility(definition));
    }

    private bool CanRenameMemberCommon(TypeDefinition? declaringType, bool externallyVisible, bool internalApi)
    {
        if (!_options.RenameSymbols)
        {
            return false;
        }

        if (declaringType == null || declaringType.FullName == "<Module>")
        {
            return false;
        }

        if (!_renamePublic && externallyVisible)
        {
            return false;
        }

        if (_hasIvt)
        {
            if (!IsPubliclyVisible(declaringType))
            {
                return false;
            }

            if (internalApi)
            {
                return false;
            }
        }

        return true;
    }

    private bool CanRenameParameters(MethodDefinition method)
    {
        if (method.DeclaringType == null || method.DeclaringType.FullName == "<Module>")
        {
            return false;
        }

        if (!CanRenameMemberCommon(method))
        {
            return false;
        }

        if (method.IsSpecialName || method.IsConstructor || method.IsVirtual || method.IsAbstract)
        {
            return false;
        }

        if (method.IsPInvokeImpl || (method.ImplAttributes & (MethodImplAttributes.InternalCall | MethodImplAttributes.Native | MethodImplAttributes.Runtime)) != 0)
        {
            return false;
        }

        if (HasAnyAttribute(method, SkipMethodAttributes))
        {
            return false;
        }

        if (IsMethodOwnerProtected(method.DeclaringType) || IsInterfaceOrDelegate(method.DeclaringType))
        {
            return false;
        }

        return true;
    }

    private bool IsMethodOwnerProtected(TypeDefinition type)
    {
        TypeDefinition? current = type;
        while (current != null)
        {
            if (current.FullName == "<Module>")
            {
                return true;
            }

            if (IsWpfType(current) || IsAttributeType(current) || IsStructLayoutType(current) || IsComType(current))
            {
                return true;
            }

            current = current.DeclaringType;
        }

        return false;
    }

    private bool IsInDataProtectedContext(TypeDefinition type)
    {
        TypeDefinition? current = type;
        while (current != null)
        {
            if (current.FullName == "<Module>")
            {
                return true;
            }

            if (IsSerializableType(current) || IsWpfType(current) || IsAttributeType(current) ||
                IsStructLayoutType(current) || IsComType(current))
            {
                return true;
            }

            current = current.DeclaringType;
        }

        return false;
    }

    private bool IsInterfaceOrDelegate(TypeDefinition type)
    {
        if (type.IsInterface)
        {
            return true;
        }

        if (!_delegateCache.TryGetValue(type, out bool isDelegate))
        {
            isDelegate = DerivesFrom(type, "System.MulticastDelegate") || DerivesFrom(type, "System.Delegate");
            _delegateCache[type] = isDelegate;
        }

        return isDelegate;
    }

    private bool IsAttributeType(TypeDefinition type)
    {
        if (!_attributeCache.TryGetValue(type, out bool value))
        {
            value = DerivesFrom(type, "System.Attribute");
            _attributeCache[type] = value;
        }

        return value;
    }

    private bool IsWpfType(TypeDefinition type)
    {
        if (!_wpfAware)
        {
            return false;
        }

        if (!_wpfCache.TryGetValue(type, out bool value))
        {
            value = DerivesFromPrefix(type, "System.Windows.") ||
                    HasMethod(type, "InitializeComponent");
            _wpfCache[type] = value;
        }

        return value;
    }

    private bool IsStructLayoutType(TypeDefinition type)
    {
        if (!_structLayoutCache.TryGetValue(type, out bool value))
        {
            value = HasAnyAttribute(type, "System.Runtime.InteropServices.StructLayoutAttribute");
            _structLayoutCache[type] = value;
        }

        return value;
    }

    private bool IsComType(TypeDefinition type)
    {
        if (!_comCache.TryGetValue(type, out bool value))
        {
            value = HasAnyAttribute(type, "System.Runtime.InteropServices.ComImportAttribute", "System.Runtime.InteropServices.GuidAttribute");
            _comCache[type] = value;
        }

        return value;
    }

    private bool IsSerializableType(TypeDefinition type)
    {
        if (!_serializableCache.TryGetValue(type, out bool value))
        {
            value = HasAnyAttribute(type, SerializableTypeAttributes) ||
                    type.Interfaces.Any(i => string.Equals(i.InterfaceType.FullName, "System.Runtime.Serialization.ISerializable", StringComparison.Ordinal)) ||
                    type.Fields.Any(f => HasAnyAttribute(f, SerializedMemberAttributes)) ||
                    type.Properties.Any(p => HasAnyAttribute(p, SerializedMemberAttributes));
            _serializableCache[type] = value;
        }

        return value;
    }

    private bool DerivesFrom(TypeDefinition type, string fullName)
    {
        return DerivesFrom(type, reference => string.Equals(reference.FullName, fullName, StringComparison.Ordinal));
    }

    private bool DerivesFromPrefix(TypeDefinition type, string prefix)
    {
        return DerivesFrom(type, reference => reference.FullName.StartsWith(prefix, StringComparison.Ordinal));
    }

    private bool DerivesFrom(TypeDefinition type, Func<TypeReference, bool> predicate)
    {
        var visited = new HashSet<TypeDefinition>();
        TypeDefinition? current = type;
        while (current != null && visited.Add(current))
        {
            TypeReference? baseType = current.BaseType;
            if (baseType == null)
            {
                return false;
            }

            if (predicate(baseType))
            {
                return true;
            }

            TypeDefinition? baseDefinition = TryResolve(baseType);
            if (baseDefinition == null || ReferenceEquals(baseDefinition, current))
            {
                return false;
            }

            current = baseDefinition;
        }

        return false;
    }

    private static TypeDefinition? TryResolve(TypeReference? reference)
    {
        if (reference == null)
        {
            return null;
        }

        try
        {
            return reference.Resolve();
        }
        catch
        {
            return null;
        }
    }

    private static bool HasMethod(TypeDefinition type, string name)
    {
        if (type.Methods.Any(m => string.Equals(m.Name, name, StringComparison.Ordinal)))
        {
            return true;
        }

        foreach (var nested in type.NestedTypes)
        {
            if (HasMethod(nested, name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAnyAttribute(ICustomAttributeProvider provider, params string[] fullNames)
    {
        if (!provider.HasCustomAttributes)
        {
            return false;
        }

        foreach (var attribute in provider.CustomAttributes)
        {
            string name = attribute.AttributeType.FullName;
            foreach (string fullName in fullNames)
            {
                if (string.Equals(name, fullName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasAnyAttribute(ICustomAttributeProvider provider, HashSet<string> fullNames)
    {
        if (!provider.HasCustomAttributes)
        {
            return false;
        }

        foreach (var attribute in provider.CustomAttributes)
        {
            if (fullNames.Contains(attribute.AttributeType.FullName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPubliclyVisible(TypeDefinition type)
    {
        if (type.IsNested)
        {
            if (!type.IsNestedPublic || type.DeclaringType == null)
            {
                return false;
            }

            return IsPubliclyVisible(type.DeclaringType);
        }

        return type.IsPublic;
    }

    private static bool IsInternalApiVisibility(MethodDefinition method)
    {
        return method.IsAssembly || method.IsFamilyAndAssembly;
    }

    private static bool IsInternalApiVisibility(FieldDefinition field)
    {
        return field.IsAssembly || field.IsFamilyAndAssembly;
    }

    private static bool IsExternallyVisible(MethodDefinition? method)
    {
        return method != null && method.DeclaringType != null && IsPubliclyVisible(method.DeclaringType) &&
               (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly);
    }

    private static bool IsExternallyVisible(FieldDefinition? field)
    {
        return field != null && field.DeclaringType != null && IsPubliclyVisible(field.DeclaringType) &&
               (field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly);
    }

    private static IEnumerable<MethodDefinition> GetAccessors(PropertyDefinition property)
    {
        if (property.GetMethod != null)
        {
            yield return property.GetMethod;
        }

        if (property.SetMethod != null)
        {
            yield return property.SetMethod;
        }

        foreach (var other in property.OtherMethods)
        {
            yield return other;
        }
    }

    private static IEnumerable<MethodDefinition> GetAccessors(EventDefinition evt)
    {
        if (evt.AddMethod != null)
        {
            yield return evt.AddMethod;
        }

        if (evt.RemoveMethod != null)
        {
            yield return evt.RemoveMethod;
        }

        if (evt.InvokeMethod != null)
        {
            yield return evt.InvokeMethod;
        }

        foreach (var other in evt.OtherMethods)
        {
            yield return other;
        }
    }

    private void CollectLiteralTokens()
    {
        foreach (var type in _module.Types)
        {
            CollectTypeLiterals(type);
        }
    }

    private void CollectTypeLiterals(TypeDefinition type)
    {
        foreach (var method in type.Methods)
        {
            if (!method.HasBody)
            {
                continue;
            }

            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.OpCode.Code == Code.Ldstr && instruction.Operand is string literal)
                {
                    AddTokens(literal);
                }
            }
        }

        foreach (var nested in type.NestedTypes)
        {
            CollectTypeLiterals(nested);
        }
    }

    private void AddTokens(string literal)
    {
        int start = -1;
        for (int i = 0; i <= literal.Length; i++)
        {
            bool isIdentifier = i < literal.Length && (char.IsLetterOrDigit(literal[i]) || literal[i] == '_');
            if (isIdentifier)
            {
                if (start < 0)
                {
                    start = i;
                }
            }
            else if (start >= 0)
            {
                _literalTokens.Add(literal.Substring(start, i - start));
                start = -1;
            }
        }
    }

    private bool IsLiteralReferenced(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (_literalTokens.Contains(name))
        {
            return true;
        }

        int tick = name.IndexOf('`');
        if (tick > 0)
        {
            string baseName = name.Substring(0, tick);
            if (_literalTokens.Contains(baseName))
            {
                return true;
            }
        }

        return false;
    }

}
