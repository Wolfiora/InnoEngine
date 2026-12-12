using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Extensibility.Types;

namespace Inno.Input;

/// <summary>
/// Selects the default action profile for new Editor Play, Preview and Player sessions.
/// </summary>
[StableTypeID("71dab691-4f1a-46c0-a679-f7ce8108f722")]
[ProjectSettingDefinition(InputProjectSettings.PROTOCOL_ID)]
public sealed class InputProjectSettings : ISerializable
{
    /// <summary>
    /// The stable project-setting registration ID.
    /// </summary>
    public const string PROTOCOL_ID = "inno.input.actions";

    /// <summary>
    /// Gets the project-setting lookup key.
    /// </summary>
    public static ProjectSettingID settingID => new(PROTOCOL_ID);

    /// <summary>
    /// Gets or sets the authored profile to install, or null for raw input only.
    /// </summary>
    [SerializableProperty]
    public InputActionProfile? profile { get; set; }
}
