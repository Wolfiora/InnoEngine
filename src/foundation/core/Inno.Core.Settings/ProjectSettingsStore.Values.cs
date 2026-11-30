using System;
using System.IO;
using Inno.Core.Serialization;
using Inno.Scripting.Api;

namespace Inno.Core.Settings;

public sealed partial class ProjectSettingsStore
{
    /// <summary>
    /// Copies one detached exact-type value through this owner's complete reference context without changing effective settings.
    /// </summary>
    /// <param name="id">
    /// The current setting protocol identity.
    /// </param>
    /// <param name="value">
    /// A detached value of the active definition's exact type; it remains owned by the caller.
    /// </param>
    /// <returns>
    /// Caller-owned complete property bytes. Pair them with ownerID and revision when staging an update.
    /// </returns>
    [ScriptingApiIgnore]
    public byte[] CaptureValue(
        ProjectSettingID id,
        ISerializable value
    ) {
        ArgumentNullException.ThrowIfNull(value);
        lock (m_sync)
        {
            ISerializable current = CloneValue(id);
            if (current.GetType() != value.GetType())
            {
                throw new ArgumentException("The staged value does not match the current setting definition.", nameof(value));
            }
            return m_serialization.CapturePropertiesData(value, m_serializationContext);
        }
    }

    /// <summary>
    /// Restores captured properties into a detached current-generation setting using this owner's complete reference context.
    /// </summary>
    /// <param name="id">
    /// The active setting protocol whose exact value type is required.
    /// </param>
    /// <param name="data">
    /// Borrowed property bytes from CaptureValue; malformed, incompatible and unknown properties are rejected.
    /// </param>
    /// <returns>
    /// A caller-owned candidate. No override is published, no file is written and the effective revision does not change.
    /// </returns>
    [ScriptingApiIgnore]
    public ISerializable RestoreValue(
        ProjectSettingID id,
        ReadOnlySpan<byte> data
    ) {
        lock (m_sync)
        {
            ISerializable value = CloneValue(id);
            SerializationPropertyRestoreResult restored = m_serialization.RestorePropertiesData(
                value,
                data,
                context: m_serializationContext
            );
            if (!restored.success || restored.ignoredCount != 0)
            {
                throw new InvalidDataException("The staged setting contains unavailable or incompatible properties.");
            }
            return value;
        }
    }

    private ISerializable CloneValue(ProjectSettingID id)
        => RequireCurrent().TryClone(id, out ISerializable? value) && value is not null
           ? value
           : throw new InvalidOperationException($"Setting '{id}' has no active value definition.");
}
