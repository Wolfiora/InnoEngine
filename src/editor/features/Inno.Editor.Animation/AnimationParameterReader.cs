using System;
using System.Text.Json;
using Inno.Animation;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Animation;

internal sealed class AnimationParameterReader
{
    internal bool TryRead(
        IAnimationControllerPlayer player,
        Guid parameter,
        bool isFloat,
        out float value
    ) {
        value = 0f;
        if (player is not IAnimationPlaybackParameters reader)
        {
            return false;
        }
        if (isFloat)
        {
            return reader.TryGetFloat(parameter, out value);
        }
        bool found = reader.TryGetBool(parameter, out bool flag);
        value = flag ? 1f : 0f;
        return found;
    }
}
