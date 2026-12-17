---
paths: ["**/*.cs"]
tags: [static-ownership, ownership, naming, architecture]
---
# Static ownership

Use a static member when the operation belongs to a type. Give mutable state and resources an owner with a defined lifetime. Reserve the `Manager` suffix for singletons and require that suffix on every singleton.

## Decision table

| What do you need? | Preferred form | Example | Rule |
| --- | --- | --- | --- |
| Stable names shared by callers | Nonempty static class containing only constants | `CommandIDs.OPEN` | ST-02 |
| One implementation limit | Constant on its existing owner | `Header.MAX_LENGTH` | ST-02 |
| A calculation with no live owner | Type method or cohesive static algorithm | `Percentage.Clamp(value)` | ST-03, SM-01 |
| Syntax on a type you cannot change | Extension method | `value.HasContent()` | ST-04 |
| A short path to a live service | Stateless forwarding facade | `Clock.elapsed` | ST-05 |
| Process startup | Compiler-selected entry point | `Program.Main(args)` | ST-06 |
| An external function | Verified interop declaration | `NativeMethods.ReadVersion()` | ST-07 |
| An independent result | Static parse, conversion, operator or factory | `Port.Parse(text)` | SM-01 |
| One operation with an explicit destination | Parameterized operation | `report.WriteTo(output)` | SM-03 |
| A reusable immutable value | Read-only field or get-only property | `RangeOptions.defaults` | SS-01 |
| A resource with shutdown work | An owned instance | `connection.Close()` | SS-02 |
| One authoritative owner in a declared lifetime | Sealed, privately constructed `XxxManager` | `IdentityDomainManager.instance` | MG-01 |
| One object in a particular composition | Ordinary instance | `new ReportWriter(output)` | MG-02 |

## How to read the rules

- **Must** and **never** are requirements. **Prefer** identifies the usual design. **Review** means that the rule depends on evidence beyond the declaration.
- A type and its members must both qualify. For example, the allowance for a constant on a service does not permit a catalog to contain that service.
- Read the compliant example first. **Avoid** marks a violation. Examples are independent C# excerpts. Project types, imports, unrelated members and API documentation may be omitted. The build and style rules still apply to real declarations.
- The general rules apply to handwritten C# in libraries, applications, tools, tests and benchmarks. Inno-specific requirements appear in the final chapter. Third-party sources and generated native bindings follow their external contracts.
- Review the complete symbol including all partial parts. Check nested types independently. Review the operation, the state it can reach and the owner responsible for releasing that state.

## Chapters

1. [Static types and entry points](01-types.md)
2. [Methods, fields, properties and callbacks](02-members.md)
3. [Singletons and Manager names](03-managers.md)
4. [Naming and R02 verification](04-verification.md)

## A short review

Ask these questions in order.

1. Which object owns the state after this call returns?
2. Can two independent callers use the same code without sharing mutable state accidentally?
3. Does the operation require an existing receiver, or can it work entirely from explicit inputs?
4. Does a contract actually require one authoritative owner? If so, what rejects a second owner?
5. When a scope ends, what prevents stale access and what releases the last reference?

A small, direct declaration is sufficient when these answers are clear. Never add a dummy field, a forwarding instance, a new registry or a singleton solely to satisfy a diagnostic.
