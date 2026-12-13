using System;
using Inno.Core.Serialization;

namespace Inno.Core.Settings;

/// <summary>
/// Provides script-facing project settings queries through the current runtime execution context.
/// </summary>
/// <remarks>
/// This façade owns no settings state. Engine and Editor infrastructure should depend on an explicit
/// <see cref="IProjectSettingsLookup"/> instance.
/// </remarks>
public static class Settings
{
    /// <summary>
    /// Gets the current project namespace used to qualify project-authored logical names.
    /// </summary>
    public static ProjectID projectID => Get<ProjectIdentitySettings>(new ProjectSettingID(ProjectIdentitySettings.SETTING_PROTOCOL_ID)).id;

    /// <summary>
    /// Gets the revision of the settings snapshot active in the current execution context.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no project settings lookup is active for the caller.
    /// </exception>
    public static long revision => ProjectSettingsExecutionContext.current.revision;

    /// <summary>
    /// Gets the current owner's lifetime identity. Pair it with revision when caching an isolated settings snapshot.
    /// </summary>
    public static Guid ownerID => ProjectSettingsExecutionContext.current.ownerID;

    /// <summary>
    /// Creates one complete project identity from a display or local name.
    /// </summary>
    /// <param name="name">
    /// The project-local name.
    /// </param>
    /// <returns>
    /// The canonical <c>projectId.name</c> identity.
    /// </returns>
    public static ProjectScopedID QualifyID(string name)
        => Get<ProjectIdentitySettings>(new ProjectSettingID(ProjectIdentitySettings.SETTING_PROTOCOL_ID)).Qualify(name);

    /// <summary>
    /// Gets an isolated effective setting from the current extension generation.
    /// </summary>
    /// <typeparam name="TSetting">
    /// The required setting contract.
    /// </typeparam>
    /// <param name="id">
    /// The stable setting protocol identity.
    /// </param>
    /// <returns>
    /// An independently owned effective setting snapshot.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no project settings lookup is active or its owner is no longer initialized.
    /// </exception>
    /// <exception cref="System.Collections.Generic.KeyNotFoundException">
    /// Thrown by the standard project settings store when the setting is unavailable.
    /// </exception>
    /// <exception cref="InvalidCastException">
    /// Thrown by the standard project settings store when the setting does not implement the requested contract.
    /// </exception>
    public static TSetting Get<TSetting>(ProjectSettingID id)
        where TSetting : class, ISerializable
            => ProjectSettingsExecutionContext.current.Get<TSetting>(id);

    /// <summary>
    /// Tries to get an isolated effective setting from the current extension generation.
    /// </summary>
    /// <typeparam name="TSetting">
    /// The required setting contract.
    /// </typeparam>
    /// <param name="id">
    /// The stable setting protocol identity.
    /// </param>
    /// <param name="setting">
    /// Receives an independently owned effective snapshot when available.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a compatible setting exists; otherwise,
    /// <see langword="false"/>.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no project settings lookup is active for the caller.
    /// </exception>
    public static bool TryGet<TSetting>(
        ProjectSettingID id,
        out TSetting? setting
    ) where TSetting : class, ISerializable
        => ProjectSettingsExecutionContext.current.TryGet(id, out setting);
}
