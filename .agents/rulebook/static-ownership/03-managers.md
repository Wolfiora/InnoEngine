---
paths: ["**/*.cs"]
tags: [static-ownership, ownership, naming, architecture]
---
# 3. Singletons and Manager names

## MG-01 Reserve the suffix in both directions

**Every type named `XxxManager` must implement a singleton. Every singleton must be a sealed class named `XxxManager`.**

A singleton is the unique authoritative instance for a capability within one explicitly declared lifetime. Its creation and publication paths enforce that contract. Before activation and after retirement there may be no active instance. While the capability is active there must be exactly one authoritative instance in the declared scope.

| Declaration or behavior | Decision | Reason |
| --- | --- | --- |
| `sealed class RegistryManager` with private construction, enforced uniqueness and evidence | Allow | The name and contract agree |
| `static class RegistryManager` | Reject | A static type has no instance |
| `abstract class RegistryManager` | Reject | A base type cannot be the unique concrete owner |
| `interface IRegistryManager` | Reject | The suffix is reserved for the concrete owner. Prefer `IRegistry` |
| `record RegistryManager` | Reject | Value equality and copying do not represent unique ownership |
| `struct RegistryManager` | Reject | A value can be copied |
| `sealed class RegistryManager<T>` | Reject | Each closed construction can acquire different static storage |
| `sealed class RegistryManager` with unrestricted construction | Reject | Independent instances can be created |
| `sealed class Registry` that enforces a unique shared service | Reject | The singleton contract requires the suffix |
| `RegistryManagerTests` or `RegistryManagerOptions` | Allow when descriptive | The final word names a test or a configuration type |
| `sealed class ReportWriter` used once by the application | Allow | Ordinary composition permits independent writers |

Apply the rule to every authored type name at every accessibility, including nested and partial declarations. The final PascalCase word `Manager` is reserved. A bare `Manager` omits the capability name. Incorrect casing is a naming violation. A namespace, folder, property or method called `Manager` cannot legitimize a singleton under another type name.

## MG-02 Identify what is unique

Ask what would break if a second instance existed **in the same scope**. If the only answer is that a caller currently creates one object, use an ordinary type. A unique identifier, a maximum of one active transaction, an exclusive lease or a shared immutable value does not by itself constitute a singleton.

```csharp
using var writer = new ReportWriter(output);
writer.Write(report);
```

The application may create a second writer with another destination. The first writer can own resources without becoming a singleton.

```csharp
public static FormatOptions defaults { get; } = new("en-US");
```

The default is a reusable immutable value. Callers can create independent options. No unique service is established.

**Avoid** granting a single shared service a less obvious name or hiding its concrete type.

```csharp
public sealed class Registry
{
    private Registry() {}

    public static Registry shared { get; } = new();
}
```

```csharp
private static readonly Lazy<IRegistry> DEFAULT_REGISTRY = new(CreateRegistry);

public static IRegistry current => DEFAULT_REGISTRY.Value;
```

Inspect the concrete object and its creation paths through factories, properties, closures, generic holders, interfaces and registration tables. A central factory that always returns the same live owner must identify the actual singleton. A reference borrowed from a valid manager does not make the borrower another manager. Never add a second static slot to republish a manager.

## MG-03 Restrict creation and publish one owner

A manager must be a non-static, sealed, non-record, non-generic class. It must have private instance construction. It cannot be nested in an open generic type. Prevent copying, deserialization, unconstrained factories and additional allocation paths that would create another active instance. Keep the service operations and mutable fields on the instance.

Use one documented access model.

| Access model | Suitable lifetime | Requirement |
| --- | --- | --- |
| Get-only `instance` or one readonly self slot | Process | One controlled construction. Bind the authoritative assembly or guard process access |
| Guarded `Acquire()` | Process | Enforce exclusive publication. Reject a competing owner and validate release |
| Lookup through an existing owner | Declared narrower lifetime | Enforce one active registration per scope and reject stale lookups |

A managed static initializer publishes one instance per loaded type. That guarantee alone is insufficient if the assembly may load independently more than once.

### A process owner available through instance

This excerpt uses the public shape and load-context guard of an existing Core owner. The allocator's working methods are omitted.

```csharp
/// <summary>
/// Issues identity domains for the process lifetime.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Core.Identity.Tests.IdentityAllocatorTests"/>
/// </remarks>
public sealed class IdentityDomainManager
{
    private readonly Lock m_sync = new();
    private int m_lastDomainID;

    private IdentityDomainManager()
    {
        if (AssemblyLoadContext.GetLoadContext(typeof(IdentityDomainManager).Assembly) != AssemblyLoadContext.Default)
        {
            throw new InvalidOperationException("The identity domain owner must be shared from the default load context.");
        }
    }

    public static IdentityDomainManager instance { get; } = new();
}
```

Access the authoritative owner directly.

```csharp
IdentityDomainID domain = IdentityDomainManager.instance.Allocate();
```

**Avoid** exposing construction in addition to the shared instance.

```csharp
public sealed class IdentityDomainManager
{
    public IdentityDomainManager() {}

    public static IdentityDomainManager instance { get; } = new();
}
```

### A process owner available by exclusive acquisition

A manager may reject a second acquisition instead of returning the existing owner. This schematic call site belongs inside the `Inno.Shell` assembly. External callers use the public shell lifecycle.

```csharp
ShellManager manager = ShellManager.Acquire();
try
{
    RunApplication();
}
finally
{
    manager.Release();
}
```

This pattern assumes that application shutdown has already drained its resources. If retirement fails while resources remain active, retain the exclusion guard until safe recovery. Never let a stale release remove a newer owner's registration. A process capability may be reacquired only after its previous registration has been fully retired.

### A scoped owner

A narrower singleton must be resolved through the live owner of that scope. The scope controls creation, duplicate rejection, retirement and disposal. These schematic calls express required behavior rather than a new public API.

```csharp
Assert.Same(firstProject.index, firstProject.index);
Assert.NotSame(firstProject.index, secondProject.index);
```

Here `index` qualifies as a manager only if it represents an explicitly unique project capability and its owner enforces the lifecycle. A field that happens to cache a per-project helper is insufficient.

**Avoid** sharing a scoped owner through the process.

```csharp
public static ProjectIndexManager instance { get; } = new();
```

## MG-04 Protect process uniqueness across assembly load contexts

Use the application's existing shared assembly boundary or a verified process-wide registration. An independently loaded copy must resolve the original owner or fail before it publishes a competing owner. Synchronize admission and release against the same authority.

A registration may keep a neutral token or framework-owned state in the process. Never pin a collectible component, service, assembly, type or callback through that registration. Keep the owning manager distinct from per-context clients. If several independently constructed client objects share one authoritative registration, only the actual singleton owner may use the `Manager` suffix.

| Question | Required evidence |
| --- | --- |
| Who can construct the owner? | Review every accessible allocation, factory, initializer and publication site |
| What prevents two concurrent owners? | Prove atomic admission and reject or converge duplicate attempts |
| What happens after initialization fails? | Roll back incomplete publication and release partial resources |
| Can another load context own the same capability? | Show that it shares the authoritative instance or fails before admission |
| Can an old release affect a new registration? | Check owner identity before revoking or releasing it |
| What survives retirement? | Keep only deliberate process data. Drop callbacks, services and scoped references |

A process-wide gate that coordinates a set of independently constructed clients does not automatically prove that those clients are themselves singletons. A per-context client must use a role name such as `Client` or `Adapter` unless it independently satisfies the singleton contract.

## MG-05 Declare the lifetime and verify it

Declare exactly one lifetime on the complete manager type. Use the existing XML protocol. Give the fully qualified test class that exercises the actual capability.

```csharp
/// <remarks>
/// <lifetime scope="process" tests="Inno.Core.Execution.Tests.ExecutionSlotTests"/>
/// </remarks>
```

The supported scopes are `process`, `shell`, `project`, `session` and `world`. Only `process` permits a static owner slot. A type may choose exactly one scope. An ordinary service in a composition can remain an ordinary service.

| Lifetime | Unique within | Location of the authoritative reference |
| --- | --- | --- |
| `process` | All participating load contexts in the process | Shared assembly or guarded process registration |
| `shell` | One active shell | That shell's lifetime owner |
| `project` | One open project | That project's lifetime owner |
| `session` | One session | That session's lifetime owner |
| `world` | One world | That world's lifetime owner |

A declaration records the contract. Tests must exercise actual admission and isolation. Cover duplicate attempts, independent scopes where applicable, revocation, failure rollback and release according to the owner's behavior. A process-lifetime object that has no restart contract must never gain a production reset method solely for testing.

## MG-06 Resolve naming conflicts by preserving behavior

Choose the type name after classifying its actual responsibility. Use `Reader`, `Writer`, `Store`, `Index`, `Provider`, `Factory`, `Scheduler` or a precise domain noun for ordinary types when appropriate. A suffix change cannot repair hidden shared ownership.

```csharp
public interface IRegistry
{
    bool Contains(string key);
}
```

```csharp
public sealed class RegistrySnapshot
{
    public int count { get; init; }
}
```

An interface may describe the capability exposed by a manager. The interface does not own its lifetime. A facade should name what the caller accesses. Never create a singleton merely to preserve a misleading name.
