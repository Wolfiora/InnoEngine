---
paths: ["**/*.cs"]
tags: [static-ownership, ownership, csharp-style]
---
# 1. Static types and entry points

## ST-01 Choose one responsibility

A handwritten static class must have one coherent role from this chapter. Check the members that implement the role. A familiar suffix, a private constructor or a method named `Main` never grants permission by itself.

| Role | Allowed contents | Example |
| --- | --- | --- |
| Constant catalog | One or more compile-time constants | `CommandIDs` |
| Pure algorithm | Related operations over explicit inputs | `Percentage` |
| Extensions | Extensions for a cohesive receiver API | `TextExtensions` |
| Live facade | Calls and accessors that resolve their owner on each use | `Clock` |
| Entry point | Startup, exit status and local cleanup | `Program` |
| Interop or runtime hook | Declarations or entry points required by a verified external protocol | `NativeMethods` |

A private helper is allowed only when the role permits methods and the helper serves the same responsibility. A helper must satisfy the same state and dependency rules. Catalogs contain constants only.

```csharp
public static class CommandIDs
{
    public const string OPEN = "file/open";
    public const string SAVE = "file/save";
}
```

**Avoid** combining a protocol name with a live service.

```csharp
public static class CommandIDs
{
    public const string OPEN = "file/open";

    public static void Open(string path) => Workspace.current.Open(path);
}
```

## ST-02 Constant catalogs

Use a catalog when several callers share a named vocabulary. Place it in the assembly that owns the protocol. Keep the existing compile-time strings or numbers stable across discovery, persistence and generated clients. Use `IDs` for identifiers, `Kinds` for category names and a precise noun for other groups. A descriptive name such as `SettingsFileNames` is sufficient.

```csharp
public static class SettingsFileNames
{
    public const string USER = "user.json";
    public const string PROJECT = "project.json";
}
```

Keep an implementation detail with its existing owner. A separate catalog for each constant adds unnecessary work for callers.

```csharp
public sealed class Header
{
    public const int MAX_LENGTH = 256;

    public Header(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(text.Length, MAX_LENGTH);
        this.text = text;
    }

    public string text { get; }
}
```

A catalog must contain at least one explicit `const` field. Never add a computed property, array, `static readonly` field, static constructor, method, nested type, event or registration. A closed choice may be an enum when the protocol is genuinely closed. Preserve an open identifier protocol when external callers can contribute names.

**Avoid** a mutable lookup inside a constant catalog.

```csharp
public static class CommandIDs
{
    public const string OPEN = "file/open";
    public static readonly Dictionary<string, Action> HANDLERS = [];
}
```

Constants can be inlined into consuming assemblies. A move or rename affects source compatibility even if all values remain unchanged. Update consumers, projections and examples together.

## ST-03 Pure algorithms

Prefer a method on a suitable value type. A focused static class is appropriate when a calculation spans values or has no natural receiver. The result must depend only on explicit inputs and stable constants. Do not read a clock, current culture, configuration, current service or mutable cache implicitly. Do not mutate caller-owned data in a pure calculation.

```csharp
public static class Percentage
{
    public static int Clamp(int value) => Math.Clamp(value, 0, 100);

    public static double ToFraction(int value) => Clamp(value) / 100.0;
}
```

A domain algorithm may be internal. Keep it narrow enough to name the operation precisely. Prefer a direct framework call when a wrapper adds no domain rule.

```csharp
internal static class HeaderChecksum
{
    internal static byte Calculate(ReadOnlySpan<byte> header)
    {
        byte checksum = 0;
        foreach (byte value in header)
        {
            checksum ^= value;
        }
        return checksum;
    }
}
```

**Avoid** a general utility class and hidden inputs.

```csharp
internal static class Helpers
{
    internal static int GetYear() => DateTime.Now.Year;

    internal static string ReadTitle() => File.ReadAllText("title.txt");
}
```

## ST-04 Extensions

Use an `Extensions` class for operations that naturally read as part of the receiving API. Prefer the original type when you own it and the operation is fundamental to that type. Every exposed method must be an extension. Keep private helpers local to that responsibility.

```csharp
public static class TextExtensions
{
    public static bool HasContent(this string? text)
        => !string.IsNullOrWhiteSpace(text);
}
```

**Avoid** using an extension to discover and modify an unrelated global service.

```csharp
public static class TextExtensions
{
    public static void Save(this string text) => Services.writer.Write(text);
}
```

An extension may use its receiver and explicit inputs. Its class must never retain the receiver, a subscription or a resolved service.

## ST-05 Live forwarding facades

A facade resolves the current valid owner on every invocation, including every getter and setter. Forward the operation immediately. Require missing, revoked and mismatched contexts to fail. Never substitute the most recent context or another active scope.

```csharp
public static class Clock
{
    public static TimeSpan elapsed => ClockScope.current.elapsed;

    public static bool isPaused
    {
        get => ClockScope.current.isPaused;
        set => ClockScope.current.isPaused = value;
    }

    public static void Reset() => ClockScope.current.Reset();
}
```

A local variable may hold the resolved owner for a single synchronous invocation. Do not retain an owner, binding, delegate, task, subscription or result in the type. Do not put unrelated computations or constant catalogs in a facade.

**Avoid** keeping the owner selected by the first caller.

```csharp
public static class Clock
{
    private static readonly ClockService CLOCK = ClockScope.current;

    public static TimeSpan elapsed => CLOCK.elapsed;
}
```

## ST-06 Entry points and startup hooks

Keep a conventional `Program.cs` when it makes startup easy to find. A real executable entry point may parse arguments, construct an application, run it, report an exit status and release local resources. The application owns the work. No field may retain a host, command collection, cancellation source or configuration.

```csharp
internal static class Program
{
    private static int Main(string[] args)
    {
        using var application = new Application();
        return application.Run(args);
    }
}
```

The selected entry point for the actual target determines eligibility. A library method named `Main` receives no special treatment. A compiler-generated entry point for top-level statements follows the compiler protocol. Do not move `Main` into an unrelated class to make that class appear to have a second purpose.

**Avoid** keeping the application alive in static storage.

```csharp
internal static class Program
{
    private static readonly Application APPLICATION = new();

    private static int Main(string[] args) => APPLICATION.Run(args);
}
```

A runtime-required hook may expose the exact static entry signature. Keep any ongoing measurement, event subscription or cleanup with an explicit owner. The invocation contract must be verifiable from the runtime configuration or deployment.

```csharp
internal sealed class StartupHook
{
    private readonly long m_started = Stopwatch.GetTimestamp();

    public static void Initialize()
    {
        var hook = new StartupHook();
        AppDomain.CurrentDomain.ProcessExit += hook.OnExit;
    }

    private void OnExit(
        object? sender,
        EventArgs args
    ) {
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        Console.WriteLine(Stopwatch.GetElapsedTime(m_started));
    }
}
```

This example assumes a verified, once-per-process startup hook. A reloadable component must detach before its scope ends.

## ST-07 Interop and generated code

Keep native declarations in a narrowly named interop type. Apply the exception to the external contract and its required declarations. Resource ownership, error handling and shutdown belong to the managed owner calling the binding.

```csharp
internal static partial class NativeMethods
{
    [LibraryImport("codec", EntryPoint = "codec_version")]
    internal static partial int ReadVersion();
}
```

**Avoid** allowing an interop class to own an open device.

```csharp
internal static partial class NativeMethods
{
    private static IntPtr s_device;
}
```

Third-party native bindings, including generated bindings, follow their upstream ABI and generation protocol. They do not need to satisfy these internal static or naming rules. A handwritten application wrapper around the binding remains in scope. Keep the wrapper responsible for loading and releasing its own context.

Generated registration methods may use the exact static form required by their consumer. Review the generator and a representative output together. Never edit generated files by hand to satisfy a diagnostic.

```csharp
public static class GeneratedCatalog
{
    public static void Register(IRegistrar registrar)
        => registrar.Add(typeof(Header));
}
```

The generated example assumes an actual registration protocol. An arbitrary handwritten `Register` method does not establish a generator contract.

## ST-08 Reject disguised static types and artificial instances

An ordinary class, abstract class, record or struct whose authored data and behavior are entirely static must adopt a valid static role or move the members to their natural owner. Inspect the whole type. Ignore constructors, finalizers, nested type declarations, compiler-generated members, trivial empty methods and unused placeholders as evidence of ownership.

**Avoid** all three forms.

```csharp
public sealed class MessageIDs
{
    public const string START = "start";

    private MessageIDs() {}
}

internal abstract class ParserBase
{
    protected static int Parse(string text) => int.Parse(text, CultureInfo.InvariantCulture);
}

internal readonly struct ProtocolNames
{
    internal const string HEADER = "header";
}
```

**Avoid** converting an independent function into an instance method solely to satisfy the checker.

```csharp
int count = new CounterHelper().Count(items);
```

Prefer the natural operation.

```csharp
int count = items.Count;
```

A real instance can be stateless. A comparer implementing an interface, a framework-created converter or a provider implementing a contract has a meaningful receiver. An empty marker type with no static members is outside the static-only diagnostic. Inspect inherited contracts and generated partial declarations before deciding that a receiver is artificial.
