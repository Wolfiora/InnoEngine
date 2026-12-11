using System;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Core.Serialization.Converters;
using Inno.Extensibility.Types;

namespace Inno.Animation;

[StableTypeID("43c51435-d175-4165-a50a-22629790c274")]
internal sealed class AnimationExtensionValueConverter : SerializationConverter<AnimationExtensionValue>
{
    /// <inheritdoc/>
    public override void Write(
        SerializationWriter writer,
        AnimationExtensionValue value
    ) {
        writer.Write("stableTypeID", value.stableTypeID);
        writer.Write("data", value.data);
        writer.Write("dependencies", value.dependencies);
        if (writer.context.TryGet(out AssetDependencyCollection? captured) && captured is not null)
        {
            foreach (AssetDependency dependency in value.dependencies)
            {
                captured.Add(dependency);
            }
        }
    }

    /// <inheritdoc/>
    public override AnimationExtensionValue Read(SerializationReader reader)
        => new()
    {
        stableTypeID = reader.Read<Guid>("stableTypeID"),
        data = reader.Read<byte[]>("data"),
        dependencies = reader.Read<AssetDependency[]>("dependencies")
    };
}
