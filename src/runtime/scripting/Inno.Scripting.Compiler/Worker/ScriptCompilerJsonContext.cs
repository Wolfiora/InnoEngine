using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Inno.Scripting.Compiler;

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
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

internal sealed class ManagedImageConverter : JsonConverter<ImmutableArray<byte>>
{
    public override ImmutableArray<byte> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    ) => ImmutableArray.Create(reader.GetBytesFromBase64());

    public override void Write(
        Utf8JsonWriter writer,
        ImmutableArray<byte> value,
        JsonSerializerOptions options
    ) => writer.WriteBase64StringValue(value.AsSpan());
}
