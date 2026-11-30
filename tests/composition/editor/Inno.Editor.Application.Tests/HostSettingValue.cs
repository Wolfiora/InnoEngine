using Inno.Core.Serialization;
using Inno.Core.Settings;

namespace Inno.Editor.Application.Tests;

[ProjectSettingDefinition("tests.headless.settings")]
public sealed class HostSettingValue : ISerializable
{
    [SerializableProperty]
    public int number { get; set; }
}
