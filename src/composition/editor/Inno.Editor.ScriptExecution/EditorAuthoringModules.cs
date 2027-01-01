using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Editor.Annotations;
using Inno.Editor.Core;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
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
public sealed partial class EditorAuthoringModules(
    EngineHost host,
    string directory
) : IAuthoringModuleRuntime
{
    private readonly InspectionMetadata m_inspection = new();
    private readonly EditorValueCodec m_codec = new();
    private readonly SceneAuthoringClient m_scenes = new(host.serialization, host.types);
    private readonly UpdateErrors m_errors = new();
    private Dictionary<(Type owner, string name), Lazy<FieldEditor>>? m_drawers;
    private EditorInteractionRuntime? m_runtime;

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
        m_runtime = new EditorInteractionRuntime(
            context,
            host.types,
            host.logs,
            [host.serialization, host.diagnostics, m_scenes],
            moduleIDs: ids
        );
        m_runtime.Start();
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
        host.logs.RegisterSink(m_errors);
        return modules;
    }

    /// <inheritdoc/>
    public string[] DescribeAssetReferences(Type type)
    {
        List<string> contracts = [];
        for (Type? current = type; current is not null && typeof(AssetObject).IsAssignableFrom(current); current = current.BaseType)
        {
            contracts.Add(m_codec.Describe(current, null)[0].contract);
        }
        return [.. contracts];
    }

    /// <inheritdoc/>
    public AuthoringField DescribeField(
        Type owner,
        string name,
        object? instance = null
    ) {
        if (m_inspection.Resolve(owner, name) is not { } member)
        {
            return new AuthoringField(name, string.Empty, true, true, null, null);
        }
        InspectionPropertyState state = instance is null
                                        ? m_inspection.DescribeDeclaration(owner, name)
                                        : m_inspection.Describe(instance, name);
        var field = new AuthoringField(state.label, state.tooltip, state.isVisible, state.isReadOnly, state.minimum, state.maximum)
        {
            hasDrawer = Drawers().ContainsKey((owner, name)),
            headers = m_inspection.GetAttributes(member)
                .OfType<HeaderAttribute>()
                .Select(header => KeyValuePair.Create(header.title, header.description))
                .ToArray()
        };
        if (instance is not null || state.conditionMembers.Count == 0) return field;

        List<AuthoringCondition> conditions = [];
        foreach (Attribute attribute in m_inspection.GetAttributes(member))
        {
            if (attribute is ShowIfAttribute show)
            {
                conditions.Add(CaptureCondition(owner, show.memberName, show.condition, show.expectedValue, false));
            }
            if (attribute is HideIfAttribute hide)
            {
                conditions.Add(CaptureCondition(owner, hide.memberName, hide.condition, hide.expectedValue, true));
            }
        }
        return field with { conditions = [.. conditions] };
    }

    /// <inheritdoc/>
    public AssetEditorPage PresentInspector(
        IElementPropertyEditor? editor,
        AssetEditorRequest request,
        AuthoringAssetScope assets,
        AssetEditorFrame frame
    ) {
        if (editor is null)
        {
            Type owner = new TypeRef(request.typeID).Resolve(host.types.current);
            if (request.fields?.SingleOrDefault(item => item.name == request.section) is not { canWrite: true } field)
            {
                throw new InvalidOperationException("A property drawer requires one matching field.");
            }
            editor = Drawers()[(owner, field.name)].Value;
        }
        var references = new AuthoringReferences(assets, host.types);
        return InspectorContext.Present(
            editor,
            request,
            (
                json,
                type
            ) => m_codec.ReadJson(json, type, host.serialization, references),
            (
                value,
                type
            ) => m_codec.WriteJson(value, type, host.serialization, references),
            frame
        );
    }

    /// <inheritdoc/>
    public byte[] Update(
        float deltaTime,
        float totalTime,
        bool isFocused,
        byte[]? reply
    ) {
        if (m_runtime is null) return [];
        if (reply is not null) m_scenes.Complete(reply);
        m_runtime.Update(new EditorFrame(deltaTime, totalTime, isFocused));
        if (m_errors.Take() is { } error)
        {
            // The catalog already isolated the failed modules. Relay the error without stopping the worker.
            throw new InvalidOperationException(error);
        }
        return m_scenes.TakeRequest();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_scenes.Dispose();
        if (m_runtime is null) return;
        host.logs.UnregisterSink(m_errors);
        m_runtime.Dispose();
        m_runtime = null;
    }

    private Dictionary<(Type owner, string name), Lazy<FieldEditor>> Drawers()
    {
        if (m_drawers is not null) return m_drawers;
        TypeCacheSnapshot types = host.types.current;
        var drawers = new Dictionary<(Type, string), Lazy<FieldEditor>>();
        var classifier = new AssemblyClassifier();
        foreach (TypeRef reference in types.GetTypesWithAttribute<EditorPropertyDrawerAttribute>())
        {
            Type type = reference.Resolve(types);
            if (type.IsAbstract || type.ContainsGenericParameters
                || !classifier.TryGetClassification(type.Assembly, out AssemblyDomain domain, out AssemblyScope scope)
                || domain == AssemblyDomain.InnoInternal || scope != AssemblyScope.Editor
            ) {
                continue;
            }
            foreach (EditorPropertyDrawerAttribute registration in type.GetCustomAttributes<EditorPropertyDrawerAttribute>(false))
            {
                // Preserve transient controls such as search text across samples within this generation.
                var editor = new Lazy<FieldEditor>(
                    () => new FieldEditor((EditorPropertyDrawer)types.CreateInstance(type), registration.property)
                );
                drawers.Add((registration.targetType, registration.property), editor);
            }
        }
        return m_drawers = drawers;
    }

    private AuthoringCondition CaptureCondition(
        Type owner,
        string member,
        InspectorCondition comparison,
        object? expected,
        bool hide
    ) {
        Type? type = m_inspection.Resolve(owner, member) switch
        {
            FieldInfo field => field.FieldType,
            PropertyInfo property => property.PropertyType,
            _ => null
        };
        if (type is { IsEnum: true } && expected is string text && Enum.TryParse(type, text, false, out object? parsed))
        {
            expected = parsed;
        }
        if (expected is Enum value)
        {
            expected = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        return new AuthoringCondition(
            member,
            comparison.ToString(),
            expected is null ? null : Convert.ToString(expected, CultureInfo.InvariantCulture),
            hide,
            type?.IsEnum == true
        );
    }

    private sealed class FieldEditor(
        EditorPropertyDrawer drawer,
        string name
    ) : IElementPropertyEditor
    {
        /// <inheritdoc/>
        public void Edit(InspectorContext context) => drawer.Draw(context, context.Property(name));
    }

    private sealed class UpdateErrors : ILogSink
    {
        private string? m_error;

        void ILogSink.Receive(LogEntry entry)
        {
            if (entry.level == LogLevel.Error)
            {
                System.Threading.Interlocked.CompareExchange(ref m_error, entry.message, null);
            }
        }

        internal string? Take() => System.Threading.Interlocked.Exchange(ref m_error, null);
    }
}
