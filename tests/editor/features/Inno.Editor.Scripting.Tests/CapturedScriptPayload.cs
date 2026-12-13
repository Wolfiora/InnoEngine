using Inno.Core.Serialization;

namespace Inno.Editor.Scripting.Tests;

internal sealed class CapturedScriptPayload(byte[] payload) : ISerializable
{
    internal byte[] payload { get; } = payload;
}
