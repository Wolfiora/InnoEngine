---
paths: ["**/*.cs"]
tags: [static-ownership, ownership, csharp-style]
---
# 2. Methods, fields, properties and callbacks

## SM-01 Put independent operations on the type that defines their meaning

Use a static factory, parse method, conversion or operator when a result can be created from explicit inputs without borrowing a live owner. Preserve validation and failure semantics. Keep an operation on an existing instance when that instance determines whether the operation is valid.

| Operation | Appropriate declaration | Example call |
| --- | --- | --- |
| Construct an independent value | `public static Color FromBytes(...)` | `Color.FromBytes(255, 0, 0)` |
| Parse with a fixed format | `public static Port Parse(string text)` | `Port.Parse("443")` |
| Convert units | `public static Duration FromSeconds(double value)` | `Duration.FromSeconds(2)` |
| Combine values | `public static Offset operator +(...)` | `origin + delta` |
| Read handle components | `protected static HandleID GetIdentity(Handle handle)` | `GetIdentity(handle)` |
| Create a resource using a live connection | `public Handle CreateBuffer(int length)` | `connection.CreateBuffer(256)` |

```csharp
public readonly record struct Duration(long ticks)
{
    public static Duration FromSeconds(double value)
        => new(TimeSpan.FromSeconds(value).Ticks);

    public static Duration operator +(
        Duration left,
        Duration right
    ) => new(checked(left.ticks + right.ticks));
}
```

A method can be static in a type that otherwise has substantial instance behavior. A static factory may create a resource if each call creates an independent result, its dependencies are explicit, partial failures release resources and the caller receives clear disposal responsibility.

## SM-02 Separate value construction from resource operations

Constructing a value from a supplied identifier and generation can be static. Allocating a resource or interpreting a handle against the current connection belongs to that connection. An instance method remains appropriate where the receiver expresses authority, an interface contract or a lifecycle check, even if an implementation currently reads no fields.

```csharp
public sealed class Connection
{
    private readonly Transport m_transport;
    private readonly uint m_generation;

    public Connection(
        Transport transport,
        uint generation
    ) {
        m_transport = transport;
        m_generation = generation;
    }

    public Handle CreateBuffer(int length)
    {
        ulong value = m_transport.Allocate(length);
        return CreateHandle(value, m_generation);
    }

    private static Handle CreateHandle(
        ulong value,
        uint generation
    ) => new(value, generation);
}
```

**Avoid** passing the receiver back into an otherwise static method solely to hide the instance operation.

```csharp
public static Handle CreateBuffer(
    Connection connection,
    int length
) => connection.m_transport.CreateBuffer(length);
```

When a protected factory is the only content of a base class, check whether the base provides a real type contract. Keep protected construction protected. Moving a method onto a public handle must never allow arbitrary callers to forge a valid resource. A base class used only as a holder for static functions fails ST-08. Preserve a genuine inherited or external contract and review its accessibility before changing the design.

## SM-03 Keep dependencies visible

An effectful operation may be static on a suitable owner if all dependencies are explicit, work is bounded by the call or returned task, and no input is retained beyond that contract. Prefer lending the work to an existing owner when its state or shutdown rules matter. Never introduce a service locator, a global configuration lookup or an implicit current session in a helper.

```csharp
internal static ValueTask WriteHeaderAsync(
    Stream destination,
    ReadOnlyMemory<byte> header,
    CancellationToken cancellationToken
) => destination.WriteAsync(header, cancellationToken);
```

Here the caller keeps the stream and buffer valid until the write completes. The operation never closes the borrowed stream. Use the direct call when this wrapper adds no meaningful contract.

**Avoid** hidden dependencies.

```csharp
internal static void Save(string text)
    => GlobalServices.current.writer.Write(text);
```

The dedicated live facade in ST-05 is the limited case for resolving a current owner. The code that creates a binding or checks its validity belongs to the execution infrastructure.

## SM-04 Keep small computations local

A private static helper belongs with the implementation that needs it. A local function is usually enough for one caller. Prefer a static lambda when no capture is required. The `static` keyword prevents capture of local variables and `this`. It cannot prevent reads of hidden global state.

```csharp
private static string NormalizeName(string name)
    => name.Trim().ToUpperInvariant();
```

```csharp
public int GetTotal()
{
    static int Clamp(int value) => Math.Max(value, 0);

    return m_counts.Sum(Clamp);
}
```

```csharp
string[] names = records.Select(static record => record.name).ToArray();
```

**Avoid** reading a mutable global through a capture-free lambda.

```csharp
int[] prices = items.Select(static item => item.price * GlobalSettings.rate).ToArray();
```

R02 must never require a percentage of static or instance methods. A compiler suggestion to make a method static is a prompt to examine responsibility. It does not decide the design.

## SS-01 Constants, immutable values and defaults

Use `const` for compile-time values. Use a static readonly field or a get-only static property for a genuinely immutable value that callers can safely share. Read-only access to a mutable object does not establish immutability. Inspect the objects reachable through the value as well.

```csharp
public readonly record struct RangeOptions(int limit)
{
    public const int DEFAULT_LIMIT = 128;

    public static readonly RangeOptions UNBOUNDED = new(int.MaxValue);

    public static RangeOptions defaults { get; } = new(DEFAULT_LIMIT);
}
```

Use an immutable collection with immutable elements when sharing lookup data. Keep the comparer explicit when it affects a protocol.

```csharp
private static readonly FrozenSet<string> EXTENSIONS =
    new[] { ".csv", ".tsv" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

public static IReadOnlyDictionary<string, string> empty
    => ReadOnlyDictionary<string, string>.Empty;
```

**Avoid** exposing a writable collection through a read-only interface. Callers can recover the original array by casting. A wrapper can also change when the original writer retains an alias.

```csharp
private static readonly string[] EXTENSIONS = [".csv", ".tsv"];

public IReadOnlyList<string> extensions => EXTENSIONS;
```

A private lookup array built once can be retained after review when it never escapes, no later write is possible through an alias and it contains no scoped objects. Prefer immutable storage when possible.

## SS-02 Mutable state and instance ownership

Store request, project, device, operation and session state on the object that controls its validity. This includes references hidden behind `readonly`, `Lazy<T>`, auto-properties, tuples, collections, tasks, delegates and generic types.

```csharp
internal sealed class RequestLog
{
    private readonly List<string> m_messages = [];

    internal int count => m_messages.Count;

    internal void Append(string message) => m_messages.Add(message);
}
```

**Avoid** shared business state, even if only the declaring class can change it.

```csharp
private static readonly List<string> MESSAGES = [];
private static readonly Lazy<Connection> CONNECTION = new(OpenConnection);
private static Stream? s_output;

public static int count { get; private set; }
public static RequestContext current { get; } = RequestScope.current;
```

Static get-only properties must be classified by the value they return. `=> new(...)` can return an independent value. `{ get; } = new(...)` retains one object. `=> s_value ??= Create()` adds hidden mutable storage. A static setter is allowed only for immediate live forwarding under ST-05 or an externally required protocol with verified ownership.

## SS-03 Counters and synchronization

A private atomic counter may issue transient identifiers across independent instances when the uniqueness boundary actually matches the storage boundary. Document concurrency, exhaustion, restart and assembly-loading assumptions. A static field is local to each loaded type and each closed generic construction.

```csharp
private static long s_nextID;

private static long AllocateID()
{
    long value = Interlocked.Increment(ref s_nextID);
    if (value <= 0)
    {
        throw new InvalidOperationException("The identifier range is exhausted.");
    }
    return value;
}
```

This excerpt assumes the owner treats exhaustion as terminal. When uniqueness must span independently loaded copies of a type, use the shared owner described in MG-04. Never persist a transient allocation counter as a durable identifier.

Prefer an instance lock for instance data.

```csharp
private readonly Lock m_gate = new();
```

A static lock requires a shared invariant with the same scope as the lock. A lock gives mutual exclusion only. It cannot isolate two callers that should have separate state.

**Avoid** making a shared current request appear safe by serializing access to it.

```csharp
private static readonly Lock GATE = new();
private static Request? s_current;
```

## SS-04 Caches and generic storage

A static cache requires a clear key lifetime, retention policy and invalidation strategy. Prefer an owner-local cache. Use weak keys when metadata should disappear with the key. A weak-key cache can still retain plugin objects through other reachable paths. Check callbacks, values, external roots and long-lived keys.

```csharp
private static readonly ConditionalWeakTable<Type, Metadata> METADATA = new();

private static Metadata GetMetadata(Type type)
    => METADATA.GetValue(type, static key => new Metadata(key));
```

**Avoid** a process-rooted dictionary that holds collectible types indefinitely.

```csharp
private static readonly Dictionary<Type, Metadata> METADATA = [];
```

Consider the number of closed generic types. In a genuine `Serializer<T>`, a constant description of `T` may be appropriate. Per-type storage must never become a service registry.

```csharp
private static readonly Type VALUE_TYPE = typeof(T);
```

**Avoid** one implicit service instance per type argument.

```csharp
private static readonly Lazy<TService> SERVICE = new();
```

## SS-05 Static initialization and framework metadata

Use a static constructor for initialization required by a framework or for immutable type data. Bind framework conventions to the exact member that requires them. Do not open files, start threads, resolve scoped services or subscribe to a long-lived publisher from a static initializer.

```csharp
public static readonly StyledProperty<string> TitleProperty =
    AvaloniaProperty.Register<NoticeControl, string>(nameof(Title));

static NoticeControl()
{
    AffectsRender<NoticeControl>(TitleProperty);
}
```

**Avoid** startup work hidden in first use.

```csharp
static Connection()
{
    OpenDefaultDevice();
    StartWorker();
}
```

## SS-06 Events, delegates and callbacks

Keep subscription storage on the publisher instance. Give each subscription an owner responsible for releasing it. Prefer a subscription token bound to the original publisher when scopes may change. Never rely on a new lookup during removal to select the original owner.

```csharp
public IDisposable Subscribe(Action observer)
    => m_publisher.Subscribe(observer);
```

**Avoid** retained application callbacks and asymmetric event forwarding.

```csharp
public static event Action? changed;
private static Action? s_callback;
```

```csharp
public static event Action changed
{
    add => RequestScope.current.changed += value;
    remove => RequestScope.current.changed -= value;
}
```

A forwarded static event requires an external contract and proof that addition and removal use the same authoritative owner. Otherwise reject it. A fixed, noncapturing delegate may be shared if both the target code and every retained reference have an appropriate lifetime.

```csharp
private static readonly Func<int, int> CLAMP = static value => Math.Max(value, 0);
```

## SS-07 Thread and asynchronous flow state

Only execution infrastructure may control ambient state. Prefer an instance-owned slot. Limit each binding to its declared scope. Restore the previous binding on exit, including error paths, and reject stale copies. Track whether execution may move between threads.

```csharp
private readonly AsyncLocal<Binding?> m_current = new();
```

**Avoid** letting pooled threads or asynchronous continuations keep user state alive.

```csharp
[ThreadStatic]
private static Request? s_current;

private static readonly AsyncLocal<Connection?> CURRENT = new();
```

Thread-local or flow-local storage cannot establish process uniqueness. An external threading contract needs explicit teardown and proof that later work cannot observe a previous caller's state.

## SS-08 Test and benchmark state

Use a fixture instance for observations, counters, injected failures and disposable resources. Prefer a fresh fixture for each independent test.

```csharp
private int m_callCount;

private void RecordCall() => m_callCount++;
```

Only a test exercising a real static lifetime, a deliberate retention path, or a verified framework callback may require static state. Keep the scope minimal, isolate the test, and release the reference in cleanup even when an assertion fails.

```csharp
try
{
    s_retainedCallback = callback;
    Assert.True(probe.IsRetained());
}
finally
{
    s_retainedCallback = null;
}
```

Do not use this exception for routine test coordination. Serializing test runs does not justify a global fixture. Code embedded in a negative analyzer fixture is data. The surrounding test harness remains subject to every applicable rule.
