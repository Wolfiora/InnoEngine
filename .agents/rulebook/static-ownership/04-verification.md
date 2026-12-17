---
paths: ["**/*.cs"]
tags: [static-ownership, ownership, naming, architecture, validation]
---
# 4. Naming and R02 verification

## SN-01 Apply the existing naming rules throughout the repository

The C# naming chapter owns spelling and casing. Static ownership adds constraints on the meaning of names. Apply both to all handwritten code, including foundational libraries, private nested types, partial files, tools, tests and benchmarks. A matching name is evidence of intent only.

| Element | Compliant | Avoid | Authority |
| --- | --- | --- | --- |
| Identifier catalog | `CommandIDs` | `CommandIds`, `CommandIDS` | NM-01, NM-13, ST-02 |
| Category catalog | `MessageKinds` | `Constants` containing unrelated domains | ST-02 |
| Constant field or local constant | `MAX_COUNT` | `C_MAX_COUNT`, `maxCount` | NM-07 |
| Static readonly field | `DEFAULT_FORMAT` | `s_defaultFormat`, `DefaultFormat` | NM-08 |
| Private static mutable field | `s_nextID` | `m_nextID`, `nextId` | NM-09, NM-13 |
| Private instance field | `m_generation` | `s_generation`, `_generation` | NM-06 |
| Static property | `defaults`, `instance`, `isReady` | `DefaultInstance`, `IsReady` | NM-05 |
| Event | `valueChanged` | `OnValueChanged` | NM-10 |
| Factory | `CreateReader` | `GetReader` when it allocates an owned reader | NM-03 |
| Asynchronous operation | `WriteAsync` | `Write` returning `ValueTask` | NM-04 |
| Type identifier | `DocumentID` | `DocumentId` | NM-13 |
| Multiple identifiers | `documentIDs` | `documentIds` | NM-13 |
| Extension class | `TextExtensions` | `TextHelpers` | NM-01, ST-04 |
| Singleton type | `IndexManager` | `IndexService` publishing a singleton | MG-01 |
| Ordinary type | `IndexReader` | `IndexManager` with a public constructor | MG-01 |
| Service interface | `IIndexReader` | `IIndexManager` | NM-02, MG-01 |

Use the established naming rules for namespaces, generic parameters, enum members, arguments, locals, tuples, keywords, tests and file placement. Respect contract-bound spellings for overrides, interface implementations, serialization keys, MSBuild parameters and native declarations. A framework registration such as `TitleProperty` preserves its required name. Limit the exception to the member bound by the contract.

```csharp
public sealed class Message
{
    public const int MAX_SIZE = 4096;

    private readonly string m_text;

    public Message(string text)
    {
        m_text = text;
    }

    public int length => m_text.Length;

    public static Message FromText(string text) => new(text.Trim());
}
```

**Avoid** renaming wire keys or public symbols as an incidental formatting change. A public rename requires a deliberate migration of all owned consumers and an explicit compatibility note.

## RV-01 Check the complete C# symbol

R02 must evaluate a type once per applicable compilation. Analyze all its declarations and nested types regardless of accessibility or which file was edited. Inspect source definitions, generated contributions to partial declarations, backing storage and allocation sites. Use actual symbol identities for external APIs and attributes. Name matching alone cannot establish a trusted binding, a real entry point or an interop declaration.

1. Identify authored sources and actual project, target, compilation symbols and external contracts. Classify generated declarations separately.
2. Check the `Manager` suffix on **every named type before any static facade or other role can return early**. Also check singleton ownership on types without that suffix.
3. For each ordinary class or struct, verify a genuine instance role. Resolve inherited and required contracts before reporting a static-only declaration. A dummy member cannot satisfy the rule.
4. For each static type, identify its permitted role and check every member. Confirm a catalog has only constants and a startup type has the selected entry point. Treat mixed responsibilities as violations.
5. Trace stored values and writes, including static property accessors, event accessors, aliases, `Lazy<T>` and known ambient storage. Check method bodies and visible helper calls for hidden dependencies and escaped references.
6. Resolve lifetime declarations and their evidence projects. Keep build, source, metadata and lifecycle outcomes separate. A missing compilation input or unresolved contract is incomplete evidence.
7. Run the naming rules over the full handwritten source inventory. A changed-file formatting pass cannot certify the naming of unchanged files.

```csharp
internal sealed partial class HeaderReader
{
    internal const int MAX_LENGTH = 256;
}
```

```csharp
internal sealed partial class HeaderReader
{
    private readonly Stream m_source;

    internal HeaderReader(Stream source)
    {
        m_source = source;
    }

    internal int ReadByte() => m_source.ReadByte();
}
```

The two declarations form one instance type. Examining only the first file would report a false positive.

## RV-02 Distinguish enforceable failures from review obligations

| Check | Block on established evidence | Review or verify separately |
| --- | --- | --- |
| Static type | Static-only ordinary class or struct, invalid catalog, empty shell, mixed roles | Inherited authority, generated parts and nontrivial placeholder members |
| Static method | Proven hidden writes, direct capture of a scoped owner or forbidden service lookup | Purity across indirect calls, ownership transfer, semantic cohesion |
| Entry point | Type claims entry privileges while the compiler selects another method | Target-specific startup and external runtime hook configuration |
| Facade | Stored owner, retained delegate, stale fallback or accessor bypassing live resolution | Cancellation, revocation, thread affinity and isolation at runtime |
| Static storage | Achievable direct writes to business state, field-like events, exposed shared writable data | Aliases, nested references, immutable values and cache retention |
| Manager name | Static, open, generic, interface, value or publicly constructible manager | A shared coordination record accessed by several independent clients |
| Singleton owner | Proven unique service stored outside a manager, duplicate self slots or unauthorized allocation | Indirect factories, container registration, reflection and multiple assembly load contexts |
| Lifecycle | Missing or conflicting scope, unresolved evidence class, static storage for a narrower owner | Actual registration, rollback, independent scopes, stale clients and retirement |
| Names | Confirmed casing, prefix, suffix and signature errors outside contract exceptions | Semantic verbs, external spelling and serialized names |

A definite violation fails validation. When analysis cannot resolve a required fact, report the unknown with the affected symbol and missing evidence. A review item needs a reasoned disposition. Never label an unverified ownership path as proven safe. Never treat the existence of a `static` keyword, a type suffix or a collection interface as proof of an error.

R02 must report the symbol, path, line, relevant rule ID, offending member or allocation and the reason. Keep existing naming IDs for spelling failures. Do not apply a naming suppression to ownership checks. These examples show diagnostic examples without the location prefix.

```text
R02 MG-01  Example.ClockManager  A static facade cannot own a singleton.
R02 ST-02  Example.CommandIDs.CACHE  A constant catalog cannot retain a dictionary.
R02 SS-02  Example.Dispatcher.current  A static property retains a request.
NM-13      Example.CommandIds  Use CommandIDs for the plural of ID.
```

## RV-03 Keep acceptance proportional to the contract

Extend existing fixtures when one additional assertion proves the behavior. Prefer a paired compliant and violating example for each materially different analyzer decision. Do not multiply cases for every namespace, accessibility or spelling. Verify an actual exit path for entry-point changes and an actual ownership boundary for singleton changes. Use real consumption paths for externally visible names. Keep a record of exclusions, unresolved decisions and tests that were not run.

A minimal check can show that a partial type has an owner and that a static facade named `XxxManager` is rejected. A lifecycle test needs a real second acquisition or a cross-scope operation. An XML reference by itself cannot prove either.

```csharp
var catalog = new TestCatalog();
using var first = new TestShell(catalog, suspendWhenHidden: false);
using var other = new OtherShell(new TestCatalog());

await first.RunAsync(new PollingShellFrameDriver(), smokeFrameLimit: 1);
Assert.Equal(ShellState.Stopped, first.state);
Assert.Throws<InvalidOperationException>(other.Initialize);

first.Dispose();
other.Initialize();
Assert.Equal(ShellState.Ready, other.state);
```

This excerpt uses the existing ShellLifecycleTests fixtures. A stopped shell retains its registration until disposal. The test checks the public behavior without accessing the internal manager. Test failed retirement and stale release separately when those behaviors can affect the next owner.

## RV-04 Apply the general rules to InnoEngine

Keep project-specific policy here. The preceding chapters can be read without engine concepts.

| Area | Required behavior |
| --- | --- |
| Core | Apply the same names and ownership rules to all Core libraries. Execution infrastructure owns live binding and revocation. IO, Jobs and Events retain their existing resource responsibilities |
| Runtime and Editor modules | Resolve dependencies through the module's existing startup context. Release module-held references when the owner stops. A module must never publish a static self slot |
| Live APIs | `Time`, `Input`, `Log` and the scene access facade forward on each call. Their state remains on the current owner |
| Scene access | Use `World` for the public static facade. `GameScene` represents a single scene. `SceneWorld` owns operations on the active and loaded scenes |
| Scripts and plugins | Check actual exported types, compiler and IDE references. Do not root a collectible type, instance, subscription or callback in longer-lived storage |
| Player and command-line programs | Keep a thin `Program` when the target selects its entry point. Compose services in the existing composition type |
| Native backends | The third-party binding exception stops at the binding. The handwritten module owns its context and cleanup |
| Generated registrations | Keep the source generator, template and consumer consistent. Verify the required registration method in generated output |

Use the singular noun `World` to access the current scene world. Existing operation names stay intact.

```csharp
World.LoadScene(destination);
GameScene? active = World.activeScene;
```

The forwarding implementation must resolve the current world at each access.

```csharp
public static class World
{
    public static GameScene? activeScene => SceneWorld.current.activeScene;

    public static void LoadScene(GameScene scene) => SceneWorld.current.LoadScene(scene);
}
```

The change affects exported C# source. Preserve the logical namespace `InnoEngine.Scene`. Update the scripting manifest, generated references, callers and examples. Do not introduce a new manager, second world or compatibility facade to retain the former name.

Use the original compile-time identifier when applying an attribute.

```csharp
[Icon(IconIDs.FILE)]
public sealed class DocumentBehavior : GameBehavior
{
}
```

Preserve the original ID values, visibility and export scopes. Verify both authoring and runtime exposure. A catalog containing only `const` fields is valid regardless of whether it has one caller or many.
