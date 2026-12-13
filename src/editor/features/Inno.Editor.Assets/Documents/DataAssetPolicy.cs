using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

internal sealed class DataAssetPolicy
{
    private readonly EditorValueCodec m_editorValueCodec = new();

    internal bool Recoverable(Exception error)
        => error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException
           && new RetirementFailure(error).FindPending() is null;

    internal bool MatchesType(
        Type? type,
        string contract
    ) {
        for (Type? candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            if (m_editorValueCodec.Describe(candidate, null)[0].contract == contract)
            {
                return true;
            }
        }
        return false;
    }
}
