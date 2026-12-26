using System;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Extensibility.Types;

namespace Inno.Runtime;

/// <summary>
/// Defines independent presentation and simulation rates for newly started games.
/// </summary>
[GenerateSerializationConverter]
[StableTypeID("3b364f12-6a16-4523-b00d-db82b251ed6e")]
[ProjectSettingDefinition(GameTimeSettings.SETTING_PROTOCOL_ID)]
public sealed class GameTimeSettings : ISerializable
{
    /// <summary>
    /// Identifies the project time settings in the runtime deployment.
    /// </summary>
    public const string SETTING_PROTOCOL_ID = "inno.runtime.game-time";

    /// <summary>
    /// The initial frequency of both independent clocks in hertz.
    /// </summary>
    public const int DEFAULT_RATE = 60;

    /// <summary>
    /// The highest supported frequency in hertz.
    /// </summary>
    public const int MAX_RATE = 1000;

    /// <summary>
    /// Gets the project setting identity.
    /// </summary>
    public static ProjectSettingID settingID => new(SETTING_PROTOCOL_ID);

    /// <summary>
    /// Gets or sets the requested Update and rendering frequency in frames per second, clamped to 1–1000.
    /// Display synchronization and frame workload can reduce the achieved rate.
    /// </summary>
    [SerializableProperty]
    public int targetFrameRate
    {
        get;
        set => field = Math.Clamp(value, 1, MAX_RATE);
    } = DEFAULT_RATE;

    /// <summary>
    /// Gets or sets the fixed simulation frequency in hertz, clamped to 4–1000.
    /// One manual Play step uses this interval even when the presentation rate differs.
    /// </summary>
    [SerializableProperty]
    public int fixedFrameRate
    {
        get;
        set => field = Math.Clamp(value, 4, MAX_RATE);
    } = DEFAULT_RATE;
}
