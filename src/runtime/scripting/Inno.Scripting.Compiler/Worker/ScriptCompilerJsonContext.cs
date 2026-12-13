using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Inno.Scripting.Compiler;

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    Converters = [typeof(ManagedImageConverter)]
)]
[JsonSerializable(typeof(ScriptCompilerRequest))]
[JsonSerializable(typeof(ScriptCompilerReply))]
internal sealed partial class ScriptCompilerJsonContext : JsonSerializerContext;

internal sealed record ScriptCompilerRequest(
    ScriptCompilerOperation operation,
    ScriptCompilationManifest manifest,
    TimeSpan capture
);

internal enum ScriptCompilerOperation
{
    Prewarm,
    Compile,
    Project
}

internal sealed record ScriptCompilerReply(
    bool success,
    IReadOnlyList<ScriptDiagnostic> diagnostics,
    string? outputDirectory,
    IReadOnlyList<ScriptModuleDeployment> modules,
    IReadOnlyList<string> compiled,
    IReadOnlyList<string> reused,
    IReadOnlyList<ScriptCompilationStageTiming> timings,
    IReadOnlyDictionary<string, string> fingerprints
);
