using System.Reflection;
using System.Text.Json;

namespace SampleApp;

internal static class Program
{
    private static readonly List<string> Failures = new();

    private static int Main(string[] args)
    {
        if (args.Contains("--hello", StringComparer.Ordinal))
        {
            Console.WriteLine("Hello from SampleApp");
            return 0;
        }

        Console.WriteLine("SampleApp self-test starting");
        Run("reflection", CheckReflection);
        Run("generic-type", CheckGenericType);
        Run("generic-method", CheckGenericMethod);
        Run("linq-and-method-groups", CheckLinq);
        Run("async", CheckAsync);
        Run("try-catch-finally", CheckTryCatch);
        Run("property-event", CheckPropertyEvent);
        Run("static-constructor", CheckStaticConstructor);
        Run("interface", CheckInterface);
        Run("json-serialization", CheckJson);
        Run("custom-attribute", CheckAttribute);
        Run("nested-types", CheckNested);
        Run("aux-namespace", CheckAuxNamespace);
        Run("strings", CheckStrings);

        if (Failures.Count == 0)
        {
            Console.WriteLine("SELFTEST PASS");
            return 0;
        }

        foreach (string failure in Failures)
        {
            Console.WriteLine("FAIL: " + failure);
        }

        Console.WriteLine("SELFTEST FAIL");
        return 1;
    }

    private static void Run(string name, Func<bool> test)
    {
        try
        {
            if (!test())
            {
                Failures.Add(name);
            }
        }
        catch (Exception ex)
        {
            Failures.Add(name + " (" + ex.GetType().Name + ": " + ex.Message + ")");
        }
    }

    private static bool CheckReflection()
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        Type? type = assembly.GetType("SampleApp.SecretBox", throwOnError: false);
        MethodInfo? method = type?.GetMethod("HiddenMessage", BindingFlags.NonPublic | BindingFlags.Static);
        object? value = method?.Invoke(null, null);
        return Equals(value, "hidden-message");
    }

    private static bool CheckGenericType()
    {
        var box = new Box<int>(21);
        return box.Get() == 21 && box.Echo() == 21;
    }

    private static bool CheckGenericMethod()
    {
        return GenericMethods.Choose("alpha", "beta") == "alpha"
            && GenericMethods.Choose(7, 9) == 7;
    }

    private static bool CheckLinq()
    {
        int sum = Enumerable.Range(1, 6)
            .Where(IsEven)
            .Select(Square)
            .Sum();
        int withLambda = Enumerable.Range(1, 4).Select(x => x * 10).Sum();
        return sum == 56 && withLambda == 100;
    }

    private static bool CheckAsync()
    {
        int value = AsyncWork.ComputeAsync(6).GetAwaiter().GetResult();
        return value == 21;
    }

    private static bool CheckTryCatch()
    {
        var flow = new Flow();
        string caught = flow.TryCatch(true);
        string normal = flow.TryCatch(false);
        return caught == "caught" && normal == "ok" && flow.FinallyCount == 2;
    }

    private static bool CheckPropertyEvent()
    {
        var counter = new Counter(10);
        int first = counter.Bump();
        int second = counter.Bump();
        return first == 11 && second == 12 && counter.Notifications == 2;
    }

    private static bool CheckStaticConstructor()
    {
        return Config.Name == "static-value" && Config.Other == 123;
    }

    private static bool CheckInterface()
    {
        IGreeter greeter = new Greeter();
        return greeter.Greet("world") == "Hello, world";
    }

    private static bool CheckJson()
    {
        var dto = new Dto { Name = "widget", Count = 3 };
        string json = JsonSerializer.Serialize(dto);
        Dto? copy = JsonSerializer.Deserialize<Dto>(json);
        return copy != null && copy.Name == "widget" && copy.Count == 3 && json.Contains("\"Name\"");
    }

    private static bool CheckAttribute()
    {
        object[] attributes = typeof(TaggedThing).GetCustomAttributes(typeof(TagAttribute), false);
        TagAttribute? tag = attributes.OfType<TagAttribute>().FirstOrDefault();
        return tag != null && tag.Value == "keep-me";
    }

    private static bool CheckNested()
    {
        return Nested.Deep.Value() == "deep-value";
    }

    private static bool CheckAuxNamespace()
    {
        return Aux.HiddenWorker.Get() == "aux-value";
    }

    private static bool CheckStrings()
    {
        return "plain string" == "plain " + "string"
            && "quote \" and unicode: привет" == "quote \" and unicode: привет";
    }

    private static bool IsEven(int value) => value % 2 == 0;

    private static int Square(int value) => value * value;
}

internal static class SecretBox
{
    private static string HiddenMessage()
    {
        return "hidden-message";
    }
}

public sealed class Box<T>
{
    private T _value;

    public Box(T value)
    {
        _value = value;
    }

    private T Unwrap()
    {
        return _value;
    }

    public T Get()
    {
        return Unwrap();
    }

    public T Echo()
    {
        return Get();
    }
}

public static class GenericMethods
{
    public static T Choose<T>(T first, T second)
    {
        return first;
    }
}

internal static class AsyncWork
{
    public static async Task<int> ComputeAsync(int count)
    {
        await Task.Delay(5);
        int total = 0;
        for (int i = 1; i <= count; i++)
        {
            total += i;
        }

        await Task.Yield();
        return total;
    }
}

internal sealed class Flow
{
    public int FinallyCount { get; private set; }

    public string TryCatch(bool fail)
    {
        try
        {
            if (fail)
            {
                throw new InvalidOperationException("expected");
            }

            return "ok";
        }
        catch (InvalidOperationException)
        {
            return "caught";
        }
        finally
        {
            FinallyCount++;
        }
    }
}

internal sealed class Counter
{
    private int Value { get; set; }
    private event Action? Changed;
    public int Notifications { get; private set; }

    public Counter(int value)
    {
        Value = value;
        Changed += OnChanged;
    }

    private void OnChanged()
    {
        Notifications++;
    }

    public int Bump()
    {
        Value++;
        Changed?.Invoke();
        return Value;
    }
}

internal static class Config
{
    public static string Name { get; }
    public static int Other { get; }

    static Config()
    {
        Name = "static-" + "value";
        Other = 120 + 3;
    }
}

internal interface IGreeter
{
    string Greet(string name);
}

internal sealed class Greeter : IGreeter
{
    public string Greet(string name)
    {
        return "Hello, " + name;
    }
}

[Serializable]
internal sealed class Dto
{
    public string Name { get; set; } = string.Empty;
    public int Count { get; set; }
}

[AttributeUsage(AttributeTargets.Class)]
internal sealed class TagAttribute : Attribute
{
    public TagAttribute(string value)
    {
        Value = value;
    }

    public string Value { get; }
}

[Tag("keep-me")]
internal sealed class TaggedThing
{
}

internal static class Nested
{
    internal static class Deep
    {
        public static string Value()
        {
            return "deep-" + "value";
        }
    }
}


