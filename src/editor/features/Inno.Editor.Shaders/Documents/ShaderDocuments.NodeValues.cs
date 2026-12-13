using Inno.Core.Collections;
using Inno.Rendering.Shaders;
using Inno.Scripting.Api;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    /// <summary>
    /// Reads a node value from a detached Shader graph snapshot using the workspace's serializers and asset references.
    /// </summary>
    /// <typeparam name="T">
    /// Declared type of the node value.
    /// </typeparam>
    /// <param name="node">
    /// Node from the detached snapshot.
    /// </param>
    /// <param name="key">
    /// Stable property key declared by the node.
    /// </param>
    /// <param name="defaultValue">
    /// Node default when the property is absent.
    /// </param>
    /// <returns>
    /// The decoded value or its declared default.
    /// </returns>
    [ScriptingApiIgnore]
    public T ReadNodeValue<T>(
        GraphNodeRecord node,
        string key,
        T defaultValue
    ) => m_shaderGraphDocument.Read(node, key, defaultValue, m_serialization, context);

    /// <summary>
    /// Sets a local node property on a caller-owned graph candidate without applying it to the source document.
    /// </summary>
    /// <typeparam name="T">
    /// Declared type of the node value.
    /// </typeparam>
    /// <param name="node">
    /// Node from a detached graph candidate.
    /// </param>
    /// <param name="key">
    /// Stable property key. Properties that change graph-level bindings use the corresponding Shader graph operations.
    /// </param>
    /// <param name="value">
    /// Value to encode with the workspace serializers and asset references.
    /// </param>
    [ScriptingApiIgnore]
    public void WriteNodeValue<T>(
        GraphNodeRecord node,
        string key,
        T value
    ) => node.SetValue(key, m_shaderGraphDocument.Encode(value, m_serialization, context));
}
