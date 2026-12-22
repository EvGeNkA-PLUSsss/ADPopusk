using System.Text;
using Mono.Cecil;

namespace ADPopusk.Core.Obfuscation;

internal sealed class NameGenerator
{
    private const string Letters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string AlphaNumeric = Letters + "0123456789";
    private static readonly char[] InvisibleChars = { '\u200B', '\u200C', '\u200D', '\u2060' };

    private readonly Random _random;
    private readonly bool _unreadableNames;
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);

    public NameGenerator(int seed, bool unreadableNames = false)
    {
        _random = new Random(seed);
        _unreadableNames = unreadableNames;
    }

    public void Reserve(string? name)
    {
        if (!string.IsNullOrEmpty(name))
        {
            _used.Add(name);
        }
    }

    public void ReserveAssembly(AssemblyDefinition assembly)
    {
        foreach (var module in assembly.Modules)
        {
            foreach (var type in module.Types)
            {
                ReserveType(type);
            }
        }
    }

    private void ReserveType(TypeDefinition type)
    {
        Reserve(type.Name);
        foreach (var genericParameter in type.GenericParameters)
        {
            Reserve(genericParameter.Name);
        }

        foreach (var field in type.Fields)
        {
            Reserve(field.Name);
        }

        foreach (var method in type.Methods)
        {
            Reserve(method.Name);
            foreach (var genericParameter in method.GenericParameters)
            {
                Reserve(genericParameter.Name);
            }

            foreach (var parameter in method.Parameters)
            {
                Reserve(parameter.Name);
            }
        }

        foreach (var property in type.Properties)
        {
            Reserve(property.Name);
        }

        foreach (var evt in type.Events)
        {
            Reserve(evt.Name);
        }

        foreach (var nested in type.NestedTypes)
        {
            ReserveType(nested);
        }
    }

    public string Next()
    {
        while (true)
        {
            int length = _random.Next(7, 13);
            var builder = new StringBuilder(length);
            if (_unreadableNames)
            {
                for (int i = 0; i < length; i++)
                {
                    builder.Append(InvisibleChars[_random.Next(InvisibleChars.Length)]);
                }
            }
            else
            {
                builder.Append(Letters[_random.Next(Letters.Length)]);
                for (int i = 1; i < length; i++)
                {
                    builder.Append(AlphaNumeric[_random.Next(AlphaNumeric.Length)]);
                }
            }

            string candidate = builder.ToString();
            if (_used.Add(candidate))
            {
                return candidate;
            }
        }
    }
}
