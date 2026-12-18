using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;

namespace Inno.Build.Tasks;

internal sealed record DevelopmentBuildIdentity(
    string project,
    string request,
    string globals,
    string environment,
    string native,
    string source
) {
    internal string Fingerprint() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));

    internal IEnumerable<string> Changes(DevelopmentBuildIdentity previous)
    {
        if (project != previous.project)
        {
            yield return "project/SDK/restore";
        }
        if (request != previous.request)
        {
            yield return "evaluated request";
        }
        if (globals != previous.globals)
        {
            yield return "global properties";
        }
        if (environment != previous.environment)
        {
            yield return "build environment";
        }
        if (native != previous.native)
        {
            yield return "native inputs";
        }
        if (source != previous.source)
        {
            yield return "source";
        }
    }
}
