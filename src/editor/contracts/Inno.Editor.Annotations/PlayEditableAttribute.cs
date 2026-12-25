using System;
using System.Diagnostics;

namespace Inno.Editor.Annotations;

/// <summary>
/// Allows the Editor to request a write to this serialized member during running and paused Play.
/// </summary>
/// <remarks>
/// Serialization permissions and Inspector visibility and read-only rules still apply.
/// The getter must be free of side effects. The setter must affect only this member, including
/// when it throws, and must accept a previously returned value to restore it after a preview or a failed batch.
/// Do not use this attribute on setters that affect other scene state or perform external operations.
/// </remarks>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = true)]
[Conditional("INNO_EDITOR")]
public sealed class PlayEditableAttribute : Attribute;
