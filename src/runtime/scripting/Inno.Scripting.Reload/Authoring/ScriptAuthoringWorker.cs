using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Api;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Owns the extension registry for one isolated authoring generation.
/// </summary>
public sealed class ScriptAuthoringWorker
{
    private readonly PathBoundary m_paths = new();
    private readonly Dictionary<string, IAuthoringHandler> m_handlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IAuthoringImporter> m_importers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IAuthoringAssetImporter> m_typedImporters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NativeAssetImporter> m_nativeImporters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IAuthoringHistory> m_history = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IAuthoringLanguage> m_languages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AuthoringPanel> m_panels = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, Type> m_elements = [];
    private readonly Dictionary<Guid, string[]> m_conditionalFields = [];
    private readonly Stack<IDisposable> m_owners = [];
    private readonly Dictionary<string, IAuthoringAction> m_actions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IAuthoringTextQuery> m_queries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (AuthoringContributor descriptor, IAuthoringChildContributor handler)> m_contributors = [];
    private readonly Dictionary<Guid, Type> m_dataTypes = [];
    private readonly Dictionary<string, IAuthoringAssetTemplate> m_templates = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, AssetCommand[]> m_commands = [];
    private readonly Dictionary<Guid, IAssetEditor> m_assetEditors = [];
    private readonly Dictionary<Guid, IElementPropertyEditor> m_propertyEditors = [];
    private readonly Dictionary<Guid, IElementEditor> m_elementEditors = [];
    private long? m_revision;

    /// <summary>
    /// Serves a single private worker connection until shutdown or transport failure.
    /// </summary>
    /// <param name="directory">
    /// Launch-selected project root.
    /// </param>
    /// <param name="modules">
    /// The worker's private module host.
    /// </param>
    /// <param name="types">
    /// The worker's private type catalog.
    /// </param>
    /// <param name="serialization">
    /// The worker's serialization metadata.
    /// </param>
    /// <param name="createSource">
    /// Creates a platform source for a verified module.
    /// </param>
    /// <param name="editorModules">
    /// Isolated editor module lifecycle for the active authoring generation.
    /// </param>
    /// <param name="cancellationToken">
    /// The entry cancellation token.
    /// </param>
    public void Run(
        string directory,
        ModuleHost modules,
        TypeCatalog types,
        SerializationRegistry serialization,
        Func<ScriptExecutionModule, string, IModuleSource> createSource,
        IAuthoringModuleRuntime editorModules,
        CancellationToken cancellationToken
    ) {
        var server = new ScriptRoleServer(ScriptWorkerRole.Authoring, directory);
        try
        {
            // Editor interactions must start, update and stop on the worker's owning thread.
            new OwnerThreadExecution().Run(async () =>
            {
                await server.RunInteractiveAsync(HandleAsync, cancellationToken);
                return true;
            });
        }
        finally
        {
            ReleaseOwners();
        }

        void ReleaseOwners()
        {
            m_handlers.Clear();
            m_importers.Clear();
            m_typedImporters.Clear();
            m_nativeImporters.Clear();
            m_panels.Clear();
            m_history.Clear();
            m_languages.Clear();
            m_elements.Clear();
            m_actions.Clear();
            m_queries.Clear();
            m_contributors.Clear();
            m_dataTypes.Clear();
            m_templates.Clear();
            m_commands.Clear();
            m_assetEditors.Clear();
            m_propertyEditors.Clear();
            m_elementEditors.Clear();
            List<Exception> failures = [];
            while (m_owners.TryPop(out IDisposable? owner))
            {
                try
                {
                    owner.Dispose();
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
            }
            if (failures.Count > 0)
            {
                throw new AggregateException(failures);
            }
        }

        async Task<byte[]> HandleAsync(
            long revision,
            byte[] payload,
            Func<byte[], Task<byte[]>> exchange,
            CancellationToken cancellationToken
        ) {
            cancellationToken.ThrowIfCancellationRequested();
            AuthoringRequest request = new AuthoringImportCodec().DecodeRequest(payload);
            if (m_revision is null && request.deployment is { } deployment)
            {
                string root = await VerifyAsync(directory, deployment, cancellationToken);
                TypeCacheSnapshot builtins = types.current;
                IModuleSource[] sources = deployment.modules.Select(module => createSource(module, root)).ToArray();
                if (sources.Length != 0)
                {
                    using AssemblyReloadSession reload = modules.BeginReload(sources);
                    reload.Activate();
                    reload.Complete();
                }
                m_revision = revision;
                try
                {
                    using var inputs = new AuthoringAssetScope(types, serialization, null, ReadInput);
                    AuthoringManifest manifest = Discover(revision, builtins, types, serialization, deployment, editorModules, inputs);
                    m_owners.Push(editorModules);
                    IReadOnlyList<AuthoringModule> active = editorModules.Start();
                    manifest = manifest with { modules = [..manifest.modules, ..active] };
                    var activation = new AuthoringResponse(JsonSerializer.SerializeToUtf8Bytes(manifest), null);
                    return activation.Encode();
                }
                catch (TypeActivationException exception)
                {
                    TypeActivationFailure failure = exception.failure;
                    string message = exception.Message + " " + exception.GetBaseException().Message;
                    var report = new AuthoringFailure(
                        failure.moduleName,
                        failure.assemblyName,
                        failure.catalogVersion,
                        failure.moduleGeneration,
                        failure.typeID,
                        failure.affectedTypes,
                        message[..Math.Min(message.Length, 4096)]
                    );
                    return new AuthoringResponse(null, null, failure: report).Encode();
                }
            }
            if (revision == m_revision && request.retire)
            {
                try
                {
                    ReleaseOwners();
                    return new AuthoringResponse([], null).Encode();
                }
                catch (AggregateException error)
                {
                    string message = error.Flatten().Message;
                    var failure = new AuthoringResponse(null, message[..Math.Min(message.Length, 4096)]);
                    return failure.Encode();
                }
            }
            if (revision != m_revision || request.deployment is not null)
            {
                throw new InvalidDataException("Stale authoring generation.");
            }
            try
            {
                // Imports can consume only declared dependencies. Interactive tools may also request
                // project assets by path or ID without holding the host's import lock.
                HashSet<Guid>? unavailable = request.editor is { section: not null, fields: null } ? [] : null;
                using AuthoringAssetScope inputs = request.source is null
                                                   ? new AuthoringAssetScope(
                                                       types,
                                                       serialization,
                                                       null,
                                                       ReadInput,
                                                       request.editor?.dependencies,
                                                       unavailable
                                                   )
                                                   : new AuthoringAssetScope(types, serialization, request.source.dependencies ?? []);
                byte[] result = Execute(request, inputs, unavailable);
                return new AuthoringResponse(result, null).Encode();
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                string message = exception.Message;
                var failure = new AuthoringResponse(null, message[..Math.Min(message.Length, 4096)]);
                return failure.Encode();
            }

            AuthoringDependency? ReadInput(
                Guid id,
                string path
            ) {
                var question = new AuthoringResponse(null, null, new AuthoringInput(id, path));
                byte[] reply = exchange(question.Encode()).GetAwaiter().GetResult();
                return new AuthoringInputCodec().Decode(reply);
            }
        }

        byte[] Execute(
            AuthoringRequest request,
            AuthoringAssetScope scope,
            HashSet<Guid>? unavailable
        ) {
            if (request.frame is { } frame)
            {
                return editorModules.Update(frame.deltaTime, frame.totalTime, frame.isFocused, frame.reply);
            }
            if (request.element is { } element)
            {
                AuthoringElement result = element.requests is null
                                          ? PrepareElement(types.current, serialization, element, editorModules, scope)
                                          : editorModules.ProjectProperties(element, m_elements[element.typeID], scope);
                return JsonSerializer.SerializeToUtf8Bytes(result);
            }
            if (request.editor is { } editor)
            {
                if (editor.fields is not null)
                {
                    var controls = new AssetEditorFrame(
                        editor,
                        scope,
                        readSetting: type => ReadSetting(type, scope, types, serialization, directory)
                    );
                    IElementPropertyEditor? inspector = editor.section == string.Empty ? m_propertyEditors[editor.typeID] : null;
                    return JsonSerializer.SerializeToUtf8Bytes(editorModules.PresentInspector(inspector, editor, scope, controls));
                }
                AssetEditorPage page;
                if (editor.section is null)
                {
                    IAssetEditor provider = m_assetEditors[editor.typeID];
                    var view = new AssetEditorFrame(editor, scope);
                    if (editor.input.command is { } id)
                    {
                        if (provider is not IAssetCommandProvider commands
                            || m_commands[editor.typeID].FirstOrDefault(item => item.id == id) is not { } command
                            || command.parameters.Length != editor.input.arguments.Length
                        ) {
                            throw new InvalidDataException("The asset command is no longer declared.");
                        }
                        var arguments = new Dictionary<string, string>(StringComparer.Ordinal);
                        for (int i = 0; i < command.parameters.Length; i++)
                        {
                            arguments.Add(command.parameters[i].name, editor.input.arguments[i]);
                        }
                        AssetCommandResult result = commands.Execute(view, id, arguments);
                        page = new AssetEditorPage([], result.replacement) { output = result.output };
                    }
                    else
                    {
                        page = provider.Edit(view);
                    }
                }
                else
                {
                    IElementEditor provider = m_elementEditors[editor.typeID];
                    if (provider.sections.Count == 0 ? editor.section.Length != 0 : !provider.sections.Contains(editor.section))
                    {
                        throw new InvalidDataException("The selected editor does not own this section.");
                    }
                    ISerializable target = (ISerializable)types.current.CreateInstance(m_elements[editor.typeID]);
                    var view = new AssetEditorFrame(
                        editor,
                        scope,
                        target,
                        type => ReadSetting(type, scope, types, serialization, directory)
                    );
                    page = editor.referencesOnly || !editor.resolved && unavailable is { Count: > 0 }
                           ? new AssetEditorPage([]) { requiredReferences = unavailable!.ToArray() }
                           : provider.Edit(view, target);
                }
                return JsonSerializer.SerializeToUtf8Bytes(page);
            }
            if (request.createTemplate is { } template)
            {
                return m_templates[template].CreateSource(scope);
            }
            if (request.createData != Guid.Empty)
            {
                AssetObject value = (AssetObject)types.current.CreateInstance(m_dataTypes[request.createData]);
                return scope.services.CaptureProperties(value).data.ToArray();
            }
            if (request.id is null)
            {
                throw new InvalidDataException("Missing authoring handler.");
            }
            if (request.action is { } input)
            {
                return JsonSerializer.SerializeToUtf8Bytes(m_actions[request.id].Execute(input));
            }
            if (request.captureText)
            {
                return JsonSerializer.SerializeToUtf8Bytes(m_queries[request.id].Capture());
            }
            if (request.text is { } text)
            {
                return JsonSerializer.SerializeToUtf8Bytes(m_languages[request.id].Analyze(text));
            }
            if (request.transition is { } transition)
            {
                return JsonSerializer.SerializeToUtf8Bytes(m_history[request.id].Transition(transition));
            }
            if (request.source is { } source && request.query is null)
            {
                if (request.contribute)
                {
                    (AuthoringContributor declaration, IAuthoringChildContributor producer) = m_contributors[request.id];
                    List<AuthoringChildResult> children = [];
                    foreach (AuthoringChild child in producer.Contribute(source))
                    {
                        if (types.current.GetTypeRef(child.asset.GetType()).stableID != declaration.childTypeID)
                        {
                            throw new InvalidDataException("Child asset does not match the declared type.");
                        }
                        byte[] bytes = serialization.Encode(writer => writer.WriteProperties(child.asset));
                        var resultChild = new AuthoringChildResult(
                            child.localID,
                            bytes,
                            child.presentation,
                            child.runtimePayload,
                            child.deploymentScope
                        );
                        children.Add(resultChild);
                    }
                    return JsonSerializer.SerializeToUtf8Bytes(children);
                }
                AuthoringImportResult result;
                if (m_nativeImporters.TryGetValue(request.id, out NativeAssetImporter? native) && native is INativeAssetBaker baker)
                {
                    AuthoringDependency[] dependencies = source.dependencies
                        ?? throw new InvalidDataException("Native asset baking requires the declared dependency snapshots.");
                    var codec = new NativeAssetSourceSerialization();
                    AssetObject asset = codec.Import<AssetObject>(source.content, scope.services, out _);
                    if (asset.GetType() != native.assetType)
                    {
                        throw new InvalidDataException("The native source does not match its declared asset type.");
                    }
                    var outputs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                    Dictionary<Guid, AuthoringDependency> inputs = dependencies.ToDictionary(static value => value.persistentID);
                    baker.Bake(
                        asset,
                        id => inputs[id].content ?? throw new InvalidDataException($"Missing dependency source '{id:D}'."),
                        outputs
                    );
                    outputs.Add("runtime", source.content);
                    AssetPropertySnapshot snapshot = scope.services.CaptureProperties(asset);
                    result = new AuthoringImportResult(snapshot.stableTypeID, snapshot.data.ToArray(), outputs);
                }
                else if (m_typedImporters.TryGetValue(request.id, out IAuthoringAssetImporter? typed))
                {
                    AuthoringAssetProduct product = typed.Import(source);
                    Guid typeID = types.current.GetTypeRef(product.asset.GetType()).stableID;
                    if (typeID != typed.importer.assetTypeID)
                    {
                        throw new InvalidDataException("The imported object does not match its declared asset type.");
                    }
                    byte[] state = serialization.Encode(writer => writer.WriteProperties(product.asset));
                    result = new AuthoringImportResult(typeID, state, product.outputs);
                }
                else
                {
                    byte[] bytes = m_importers[request.id].Import(source);
                    result = new AuthoringImportResult(Guid.Empty, [], new Dictionary<string, byte[]> { ["runtime"] = bytes });
                }
                return new AuthoringImportCodec().EncodeResult(result);
            }
            if (request.query is { } query && query.generation == m_revision && request.source is null)
            {
                return JsonSerializer.SerializeToUtf8Bytes(m_handlers[request.id].Execute(query));
            }
            throw new InvalidDataException("Invalid authoring operation.");
        }
    }

    private object ReadSetting(
        Type type,
        AuthoringAssetScope scope,
        TypeCatalog types,
        SerializationRegistry serialization,
        string directory
    ) {
        ProjectSettingDefinitionAttribute definition = type.GetCustomAttribute<ProjectSettingDefinitionAttribute>(false)
            ?? throw new InvalidDataException($"'{type.FullName}' does not declare a project setting.");
        using var settings = new ProjectSettingsStore(
            new FileByteDocumentStore(Path.Combine(directory, SettingsFileNames.PROJECT)),
            types,
            serialization,
            ProjectID.FromName(new DirectoryInfo(directory).Name),
            new AssetSerializationContext().Create(scope)
        );
        if (!settings.TryClone(new ProjectSettingID(definition.id), out ISerializable? value) || value?.GetType() != type)
        {
            throw new InvalidDataException($"Could not resolve the setting '{definition.id}'.");
        }
        return value;
    }

    private AuthoringManifest Discover(
        long revision,
        TypeCacheSnapshot builtins,
        TypeCatalog catalog,
        SerializationRegistry serialization,
        AuthoringDeployment deployment,
        IAuthoringModuleRuntime editorModules,
        AuthoringAssetScope inputs
    ) {
        TypeCacheSnapshot types = catalog.current;
        List<AuthoringType> declarations = [];
        List<AuthoringDataType> dataTypes = [];
        List<AuthoringAssetTemplate> templates = [];
        List<AuthoringSetting> editorSettings = [];
        List<AuthoringLanguage> languages = [];
        List<AuthoringInspector> inspectors = [];
        List<AuthoringModule> modules = [];
        List<AuthoringAction> actions = [];
        List<AuthoringTextQuery> queries = [];
        HashSet<Guid> builtinIDs = builtins.types.Select(static type => type.stableID).ToHashSet();
        var testScopes = new Dictionary<Assembly, bool>();
        HashSet<TypeRef> editorTypes = types.GetTypesWithAttribute<AssetEditorAttribute>()
            .Concat(types.GetTypesWithAttribute<ElementEditorAttribute>())
            .Concat(types.GetTypesWithAttribute<ElementPropertyEditorAttribute>())
            .ToHashSet();
        List<AuthoringExtension> extensions = [];
        foreach (TypeRef reference in types.types)
        {
            if (builtinIDs.Contains(reference.stableID))
            {
                continue;
            }
            Type type = reference.Resolve(types);
            if (!testScopes.TryGetValue(type.Assembly, out bool testScope))
            {
                testScope = type.Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                    .Any(static metadata => metadata.Key == "Inno.ScriptScope" && metadata.Value == "Tests");
                testScopes.Add(type.Assembly, testScope);
            }
            if (testScope || type.IsAbstract || type.ContainsGenericParameters)
            {
                continue;
            }
            var properties = new Dictionary<string, string>(StringComparer.Ordinal);
            if (typeof(ISerializable).IsAssignableFrom(type))
            {
                foreach (SerializationMemberMetadata member in serialization.GetMetadata(type).members)
                {
                    const PropertyVisibility REQUIRED = PropertyVisibility.Serialize | PropertyVisibility.Deserialize;
                    if ((member.visibility & REQUIRED) == REQUIRED)
                    {
                        properties.Add(member.name, Shape(member.type));
                    }
                }
            }
            AuthoringElementKind kind = AuthoringElementKind.None;
            if (typeof(GameBehavior).IsAssignableFrom(type))
            {
                kind = AuthoringElementKind.Component;
            }
            else if (typeof(GameSystem).IsAssignableFrom(type))
            {
                kind = AuthoringElementKind.System;
            }
            if (kind != AuthoringElementKind.None)
            {
                m_elements.Add(reference.stableID, type);
            }
            byte[] defaults = kind == AuthoringElementKind.None
                              ? []
                              : serialization.CapturePropertiesData((ISerializable)types.CreateInstance(type));
            ProjectSettingDefinitionAttribute? settingDefinition = type.GetCustomAttribute<ProjectSettingDefinitionAttribute>(false);
            if (settingDefinition is not null)
            {
                // The host composes contributions and applied overrides over this generation's defaults.
                defaults = serialization.CapturePropertiesData(
                    (ISerializable)types.CreateInstance(type),
                    new AssetSerializationContext().Create(inputs)
                );
                m_elements.Add(reference.stableID, type);
            }
            var fact = new AuthoringType(
                reference.stableID,
                type.FullName ?? type.Name,
                properties,
                kind,
                defaults,
                settingDefinition?.id,
                allowPluginContributions: settingDefinition?.allowPluginContributions == true
            );
            if (kind != AuthoringElementKind.None)
            {
                fact = fact with
                {
                    fields = serialization.GetMetadata(type).members.Where(member => properties.ContainsKey(member.name))
                        .ToDictionary(
                            member => member.name,
                            member => editorModules.DescribeField(type, member.name) with
                            {
                                usesConverter = UsesConverter(member.type, [])
                            }
                        )
                };
                string[] conditional = fact.fields.Where(static pair => pair.Value.conditions.Length != 0)
                    .Select(static pair => pair.Key)
                    .ToArray();
                if (conditional.Length > 0)
                {
                    m_conditionalFields.Add(fact.id, conditional);
                }
            }
            declarations.Add(fact);
            if (typeof(AssetObject).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
            {
                string? scope = type.Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                    .FirstOrDefault(static value => value.Key == "Inno.ScriptScope")?.Value;
                if (scope != "Tests")
                {
                    string file = type.Assembly.GetName().Name + ".dll";
                    ScriptExecutionModule? origin = deployment.modules.FirstOrDefault(
                        item => item.primary == file || item.preload.Contains(file)
                    );
                    bool editor = scope == "Editor" || origin?.editorScopes.GetValueOrDefault(file, origin.editor) == true;
                    AuthoringDataField[] fields = serialization.GetMetadata(type).members
                        .Where(static member => (member.visibility & PropertyVisibility.Serialize) != 0)
                        .Select(member => new AuthoringDataField(member.name, Shape(member.type), member.visibility))
                        .ToArray();
                    m_dataTypes.Add(reference.stableID, type);
                    dataTypes.Add(new AuthoringDataType(reference.stableID, type.FullName ?? type.Name, editor, fields)
                    {
                        referenceContracts = editorModules.DescribeAssetReferences(type)
                    });
                }
            }
            if (!editorTypes.Contains(reference)
                && !typeof(IAuthoringHandler).IsAssignableFrom(type)
                && !typeof(IAssetEditor).IsAssignableFrom(type)
                && !typeof(IElementPropertyEditor).IsAssignableFrom(type)
                && !typeof(IElementEditor).IsAssignableFrom(type)
                && !typeof(IAuthoringImporter).IsAssignableFrom(type)
                && !typeof(IAuthoringChildContributor).IsAssignableFrom(type)
                && !typeof(IAuthoringAssetImporter).IsAssignableFrom(type)
                && !typeof(NativeAssetImporter).IsAssignableFrom(type)
                && !typeof(IAuthoringAssetTemplate).IsAssignableFrom(type)
                && !typeof(IAuthoringAction).IsAssignableFrom(type)
                && !typeof(IAuthoringTextQuery).IsAssignableFrom(type)
                && !typeof(IAuthoringSetting).IsAssignableFrom(type)
                && !typeof(IAuthoringModule).IsAssignableFrom(type)
                && !typeof(IAuthoringInspector).IsAssignableFrom(type)
                && !typeof(IAuthoringPanel).IsAssignableFrom(type)
                && !typeof(IAuthoringLanguage).IsAssignableFrom(type)
                && !typeof(IAuthoringHistory).IsAssignableFrom(type)
            ) {
                continue;
            }
            extensions.Add(
                new AuthoringExtension(
                    type,
                    ReadTargets<IAssetEditor, AssetEditorAttribute>(type, static declaration => declaration.assetType),
                    ReadTargets<IElementEditor, ElementEditorAttribute>(type, static declaration => declaration.elementType),
                    ReadTargets<IElementPropertyEditor, ElementPropertyEditorAttribute>(type, static declaration => declaration.elementType)
                )
            );
        }

        // Resolve all targets against the completed manifest before activating any competing editor.
        var assetTargets = new EditorTargetDeclarations();
        var elementTargets = new EditorTargetDeclarations();
        foreach (AuthoringExtension extension in extensions)
        {
            Type type = extension.provider;
            try
            {
                foreach (Type target in extension.assets)
                {
                    assetTargets.Declare<IAssetEditor>(type, target);
                    if (!types.TryGetTypeRef(target, out TypeRef asset) || !m_dataTypes.ContainsKey(asset.stableID))
                    {
                        throw new InvalidDataException(
                            $"Editor '{type.FullName}' requires a concrete authoring asset, got '{target.FullName}'."
                        );
                    }
                }
                foreach (Type target in extension.elements)
                {
                    elementTargets.Declare<IElementEditor>(type, target);
                    if (!types.TryGetTypeRef(target, out TypeRef element) || !m_elements.ContainsKey(element.stableID))
                    {
                        throw new InvalidDataException($"Editor '{type.FullName}' cannot present element '{target.FullName}'.");
                    }
                }
                foreach (Type target in extension.properties)
                {
                    elementTargets.Declare<IElementPropertyEditor>(type, target);
                    if (!types.TryGetTypeRef(target, out TypeRef element) || !m_elements.ContainsKey(element.stableID)
                        || !typeof(GameBehavior).IsAssignableFrom(target) && !typeof(GameSystem).IsAssignableFrom(target)
                    ) {
                        throw new InvalidDataException(
                            $"Property editor '{type.FullName}' requires a scene element, got '{target.FullName}'."
                        );
                    }
                }
            }
            catch (Exception exception)
            {
                throw types.CaptureActivationFailure(type, "declare Editor targets", exception);
            }
        }

        foreach (AuthoringExtension extension in extensions)
        {
            Type type = extension.provider;
            try
            {
                string? importerID = typeof(NativeAssetImporter).IsAssignableFrom(type)
                                     ? type.GetCustomAttribute<AssetImporterAttribute>(false)?.id
                                       ?? throw new InvalidDataException($"Native importer '{type.FullName}' has no protocol identity.")
                                     : null;
                Register(types.CreateInstance(type), importerID, extension);
            }
            catch (Exception exception)
            {
                throw types.CaptureActivationFailure(type, "activate Editor extension", exception);
            }
        }

        Type[] ReadTargets<TEditor, TAttribute>(
            Type provider,
            Func<TAttribute, Type> select
        ) where TAttribute : Attribute
        {
            try
            {
                Type[] targets = provider.GetCustomAttributes<TAttribute>(false).Select(select).ToArray();
                if (targets.Length == 0 && typeof(TEditor).IsAssignableFrom(provider))
                {
                    throw new InvalidDataException(
                        $"Editor '{provider.FullName}' implements {typeof(TEditor).Name} but has no {typeof(TAttribute).Name}."
                    );
                }
                return targets;
            }
            catch (Exception exception)
            {
                throw types.CaptureActivationFailure(provider, "declare Editor targets", exception);
            }
        }

        bool UsesConverter(
            Type value,
            HashSet<Type> visited
        ) {
            value = Nullable.GetUnderlyingType(value) ?? value;
            if (!visited.Add(value) || value.IsPrimitive || value.IsEnum || value == typeof(decimal)
                || value == typeof(Guid) || value == typeof(TypeRef)
            ) {
                return false;
            }
            if (value.IsSZArray)
            {
                return UsesConverter(value.GetElementType()!, visited);
            }
            if (value.IsGenericType && !value.IsValueType)
            {
                return value.GetGenericArguments().Any(argument => UsesConverter(argument, visited));
            }
            if (!value.IsValueType)
            {
                return false;
            }
            if (serialization.HasValueConverter(value))
            {
                return true;
            }
            try
            {
                return serialization.GetMetadata(value).members.Any(member => UsesConverter(member.type, visited));
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException)
            {
                // A declaration without structured metadata must not prevent publishing other script types.
                return false;
            }
        }

        string Shape(Type value)
        {
            if (typeof(AssetObject).IsAssignableFrom(value) && builtins.TryGetTypeRef(value, out TypeRef asset))
            {
                return asset.stableID.ToString("D");
            }
            if (value.IsSZArray)
            {
                return "array/" + Shape(value.GetElementType()!);
            }
            if (value.IsGenericType && value.GetGenericTypeDefinition() == typeof(List<>))
            {
                return "list/" + Shape(value.GetGenericArguments()[0]);
            }
            if (value.IsGenericType && value.GetGenericTypeDefinition() == typeof(Dictionary<,>)
                && value.GetGenericArguments()[0] == typeof(string)
            ) {
                return "map/" + Shape(value.GetGenericArguments()[1]);
            }
            return value.FullName ?? value.Name;
        }

        void Register(
            object instance,
            string? importerID,
            AuthoringExtension extension
        ) {
            if (instance is IDisposable owner)
            {
                m_owners.Push(owner);
            }
            if (instance is IAuthoringAction action)
            {
                AuthoringAction declaration = action.action;
                ArgumentException.ThrowIfNullOrWhiteSpace(declaration.id);
                ArgumentException.ThrowIfNullOrWhiteSpace(declaration.title);
                m_actions.Add(declaration.id, action);
                actions.Add(declaration);
            }
            if (instance is IAuthoringTextQuery query)
            {
                AuthoringTextQuery declaration = query.query;
                ArgumentException.ThrowIfNullOrWhiteSpace(declaration.id);
                m_queries.Add(declaration.id, query);
                queries.Add(declaration);
            }
            if (instance is IAuthoringSetting setting)
            {
                editorSettings.Add(setting.setting);
            }
            if (instance is IAuthoringModule module)
            {
                Type type = instance.GetType();
                string file = type.Assembly.GetName().Name + ".dll";
                ScriptExecutionModule? origin = deployment.modules.SingleOrDefault(
                    item => item.plugin && (item.primary == file || item.preload.Contains(file))
                );
                string? pluginID = origin?.name["Plugin.".Length..];
                modules.Add(
                    new AuthoringModule(
                        module.id,
                        type.Name,
                        pluginID,
                        module.icon,
                        type.FullName ?? type.Name,
                        type.Assembly.GetName().Name ?? string.Empty
                    )
                );
            }
            if (instance is IAssetEditor editor)
            {
                foreach (Type target in extension.assets)
                {
                    Guid assetType = types.GetTypeRef(target).stableID;
                    m_assetEditors.Add(assetType, editor);
                    if (editor is not IAssetCommandProvider provider) continue;
                    AssetCommand[] operations = provider.GetCommands(target).ToArray();
                    if (operations.DistinctBy(item => item.id).Count() != operations.Length
                        || operations.Any(item => (
                            string.IsNullOrWhiteSpace(item.id) || string.IsNullOrWhiteSpace(item.description)
                            || item.parameters.DistinctBy(parameter => parameter.name).Count() != item.parameters.Length
                            || item.parameters.Any(parameter => (
                                string.IsNullOrWhiteSpace(parameter.name)
                                || string.IsNullOrWhiteSpace(parameter.kind)
                            ))
                        ))
                    ) {
                        throw new InvalidDataException("Asset commands require unique names and parameter declarations.");
                    }
                    m_commands.Add(assetType, operations);
                }
            }
            if (instance is IElementPropertyEditor propertyEditor)
            {
                foreach (Type target in extension.properties)
                {
                    m_propertyEditors.Add(types.GetTypeRef(target).stableID, propertyEditor);
                }
            }
            if (instance is IElementEditor elementEditor)
            {
                foreach (Type target in extension.elements)
                {
                    bool project = target.IsDefined(typeof(ProjectSettingDefinitionAttribute), inherit: false);
                    if (project != (elementEditor.sections.Count > 0))
                    {
                        throw new InvalidDataException(
                            $"Editor '{extension.provider.FullName}' must declare sections only for project settings, got '{target.FullName}'."
                        );
                    }
                    m_elementEditors.Add(types.GetTypeRef(target).stableID, elementEditor);
                }
            }
            if (instance is IAuthoringInspector inspector)
            {
                inspectors.Add(inspector.inspector);
            }
            if (instance is IAuthoringPanel panel)
            {
                AuthoringPanel declaration = panel.panel;
                m_panels.Add(declaration.id, declaration);
            }
            if (instance is IAuthoringLanguage language)
            {
                AuthoringLanguage specification = language.language;
                languages.Add(specification);
                m_languages.TryAdd(specification.id, language);
            }
            if (instance is IAuthoringHistory history)
            {
                m_history.Add(history.kind, history);
            }
            if (instance is IAuthoringHandler handler)
            {
                m_handlers.Add(handler.command.id, handler);
            }
            if (instance is IAuthoringChildContributor producer)
            {
                AuthoringContributor descriptor = producer.contributor;
                ArgumentException.ThrowIfNullOrWhiteSpace(descriptor.id);
                Type parent = new TypeRef(descriptor.parentTypeID).Resolve(types);
                Type child = new TypeRef(descriptor.childTypeID).Resolve(types);
                if (!typeof(AssetObject).IsAssignableFrom(parent) || !typeof(AssetObject).IsAssignableFrom(child) || child.IsAbstract)
                {
                    throw new InvalidDataException("Invalid child contributor types.");
                }
                m_contributors.Add(descriptor.id, (descriptor, producer));
            }
            if (instance is IAuthoringAssetTemplate template)
            {
                AuthoringAssetTemplate declaration = template.Describe(types.GetTypeRef(template.assetType).stableID);
                m_templates.Add(declaration.id, template);
                templates.Add(declaration);
            }
            if (instance is NativeAssetImporter native)
            {
                m_nativeImporters.Add(importerID!, native);
            }
            if (instance is IAuthoringAssetImporter typed)
            {
                AuthoringImporter descriptor = typed.importer;
                Type asset = new TypeRef(descriptor.assetTypeID).Resolve(types);
                if (asset.IsAbstract || !typeof(AssetObject).IsAssignableFrom(asset))
                {
                    throw new InvalidDataException("Invalid authoring importer destination.");
                }
                m_typedImporters.Add(descriptor.id, typed);
            }
            if (instance is IAuthoringImporter importer)
            {
                if (importer.importer.assetTypeID != Guid.Empty)
                {
                    throw new InvalidDataException("Binary importers must not declare a typed asset.");
                }
                m_importers.Add(importer.importer.id, importer);
            }
        }
        Dictionary<(Guid, string), string> labels = inspectors.ToDictionary(
            static item => (item.typeID, item.property),
            static item => item.label
        );
        return new AuthoringManifest(
            revision,
            m_handlers.Values.Select(static handler => handler.command).ToArray(),
            m_importers.Values.Select(static importer => importer.importer)
                .Concat(m_typedImporters.Values.Select(static importer => importer.importer))
                .Concat(
                    m_nativeImporters.Select(pair => new AuthoringImporter(
                        pair.Key,
                        [pair.Value.extension],
                        types.GetTypeRef(pair.Value.assetType).stableID,
                        native: true,
                        includeSources: pair.Value is INativeAssetBaker
                    ))
                )
                .ToArray(),
            declarations.Select(item => item with
            {
                fields = labels.Count == 0 ? item.fields : item.fields.ToDictionary(
                    static pair => pair.Key,
                    pair => (
                        labels.TryGetValue((item.id, pair.Key), out string? label)
                        ? pair.Value with { label = label }
                        : pair.Value
                    )
                ),
                editorSections = m_elementEditors.GetValueOrDefault(item.id)?.sections.ToArray(),
                hasPropertyEditor = m_propertyEditors.ContainsKey(item.id),
                presentsInspector = m_elementEditors.GetValueOrDefault(item.id)?.presentsInspector == true
            }).ToArray(),
            m_panels.Values.ToArray(),
            languages,
            m_history.Keys.ToArray(),
            inspectors,
            modules,
            actions,
            queries,
            m_contributors.Values.Select(static item => item.descriptor).ToArray(),
            dataTypes.Select(item => item with
            {
                hasEditor = m_assetEditors.ContainsKey(item.id),
                commandGeneration = revision,
                commands = m_commands.GetValueOrDefault(item.id) ?? []
            }).ToArray(),
            editorSettings,
            templates
        );
    }

    private AuthoringElement PrepareElement(
        TypeCacheSnapshot types,
        SerializationRegistry serialization,
        AuthoringElement element,
        IAuthoringModuleRuntime editorModules,
        IAssetReferenceResolver assets
    ) {
        ISerializable target = (ISerializable)types.CreateInstance(m_elements[element.typeID]);
        // Only the scene owner can resolve live references. The worker never rewrites the source document.
        HashSet<string> references = serialization.GetProperties(target)
            .Where(static member => (
                member.propertyType == typeof(GameObject)
                || typeof(AssetObject).IsAssignableFrom(member.propertyType)
            ))
            .Select(static member => member.name)
            .ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<SerializationPropertySnapshot> original = serialization.DecodePropertySnapshots(element.properties);
        SerializationPropertyRestoreResult restored = serialization.RestoreProperties(
            target,
            original.Where(member => !references.Contains(member.name)).ToArray(),
            context: new AssetSerializationContext().Create(assets)
        );
        if (!restored.success)
        {
            throw new InvalidDataException("The detached scene element could not be restored.");
        }
        Dictionary<string, SerializedProperty> properties = serialization.GetProperties(target)
            .Where(IsEditable)
            .ToDictionary(static property => property.name, StringComparer.Ordinal);
        Dictionary<string, AuthoringField>? visibility = null;
        if (m_conditionalFields.TryGetValue(element.typeID, out string[]? fields))
        {
            visibility = fields.ToDictionary(
                static name => name,
                name => editorModules.DescribeField(target.GetType(), name, target),
                StringComparer.Ordinal
            );
        }
        return new AuthoringElement(
            element.typeID,
            element.properties,
            properties.ToDictionary(
                static pair => pair.Key,
                static pair => JsonSerializer.Serialize(pair.Value.GetValue(), pair.Value.propertyType),
                StringComparer.Ordinal
            )
        ) { visibility = visibility };
    }

    private bool IsEditable(SerializedProperty property)
    {
        const PropertyVisibility REQUIRED = PropertyVisibility.Serialize | PropertyVisibility.Deserialize;
        Type type = property.propertyType;
        return property.canRead && property.canWrite && (property.visibility & REQUIRED) == REQUIRED
               && (type.IsPrimitive || type == typeof(string) || type == typeof(decimal));
    }

    private async Task<string> VerifyAsync(
        string directory,
        AuthoringDeployment deployment,
        CancellationToken cancellationToken
    ) {
        string root = Path.Combine(directory, "Library", "Artifacts", "ScriptAssemblies");
        string candidate = m_paths.RequireUnlinkedPath(root, deployment.directory);
        if (deployment.artifacts.Count > 16_384 || deployment.modules.Length > deployment.artifacts.Count)
        {
            throw new InvalidDataException("Invalid authoring deployment size.");
        }
        foreach (ScriptExecutionModule module in deployment.modules)
        {
            if (!deployment.artifacts.ContainsKey(module.primary)
                || module.preload.Any(file => !deployment.artifacts.ContainsKey(file))
            ) {
                throw new InvalidDataException("A module references an undeclared artifact.");
            }
        }
        foreach ((string file, string fingerprint) in deployment.artifacts)
        {
            if (string.IsNullOrWhiteSpace(file) || Path.GetFileName(file) != file)
            {
                throw new InvalidDataException("Invalid artifact filename.");
            }
            string path = m_paths.RequireUnlinkedPath(candidate, Path.Combine(candidate, file));
            await using FileStream stream = File.OpenRead(path);
            byte[] digest = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(Convert.ToHexString(digest), fingerprint, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Authoring artifact '{file}' has changed.");
            }
        }
        return candidate;
    }

    private sealed record AuthoringExtension(
        Type provider,
        Type[] assets,
        Type[] elements,
        Type[] properties
    );
}
