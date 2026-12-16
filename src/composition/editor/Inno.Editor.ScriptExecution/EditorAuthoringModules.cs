using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Inno.Core.Input;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scripting.Reload;

namespace Inno.Editor.ScriptExecution;

/// <summary>
/// Runs only the project and plugin modules inside an isolated authoring generation.
/// The desktop owns its own editor runtime and receives detached descriptions.
/// </summary>
/// <param name="host">
/// Worker engine holding the compiled assemblies.
/// </param>
/// <param name="directory">
/// Project directory selected by the worker.
/// </param>
public sealed class EditorAuthoringModules(
    EngineHost host,
    string directory
) : IAuthoringModuleRuntime
{
    private readonly Stopwatch m_clock = new();
    private EditorInteractionRuntime? m_runtime;
    private float m_lastTime;

    /// <inheritdoc/>
    public IReadOnlyList<AuthoringModule> Start()
    {
        TypeCacheSnapshot types = host.types.current;
        var classifier = new AssemblyClassifier();
        List<string> ids = [];
        foreach (TypeRef reference in types.GetTypesWithAttribute<EditorModuleAttribute>())
        {
            Type type = reference.Resolve(types);
            if (classifier.TryGetClassification(type.Assembly, out AssemblyDomain domain, out AssemblyScope scope)
                && domain != AssemblyDomain.InnoInternal && scope == AssemblyScope.Editor
            ) {
                ids.Add(types.GetAttribute<EditorModuleAttribute>(reference, inherit: false)!.id);
            }
        }
        if (ids.Count == 0) return [];
        var keyboard = new EditorKeyboardPolicy(KeyModifier.Control, "Super");
        var context = new EditorContext(directory, keyboard);
        m_runtime = new EditorInteractionRuntime(context, host.types, host.logs, [host.serialization, host.diagnostics], moduleIDs: ids);
        m_runtime.Start();
        m_clock.Start();
        List<AuthoringModule> modules = [];
        foreach (EditorModuleInfo item in m_runtime.interactions.DescribeModules().Where(static row => row.isModule))
        {
            if (item.status != "Started" || item.source == "Built-in")
            {
                throw new InvalidOperationException($"Cannot activate authoring module '{item.id}'.");
            }
            modules.Add(
                new AuthoringModule(
                    item.id,
                    item.name,
                    item.source == "Project" ? null : item.source,
                    null,
                    item.typeName,
                    item.assembly,
                    item.dependencies.ToArray()
                )
            );
        }
        if (modules.Count != ids.Count)
        {
            throw new InvalidOperationException("Every authoring module must be constructible in its worker.");
        }
        return modules;
    }

    /// <inheritdoc/>
    public void Update()
    {
        if (m_runtime is null) return;
        float time = (float)m_clock.Elapsed.TotalSeconds;
        float delta = time - m_lastTime;
        m_lastTime = time;
        m_runtime.Update(new EditorFrame(delta, time, false));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_runtime?.Dispose();
        m_runtime = null;
    }
}
