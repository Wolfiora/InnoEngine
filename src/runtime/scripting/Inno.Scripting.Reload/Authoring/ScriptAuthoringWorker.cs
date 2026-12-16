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
    private readonly Dictionary<string, IAuthoringHistory> m_history = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IAuthoringLanguage> m_languages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AuthoringPanel> m_panels = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, Type> m_elements = [];
    private readonly Stack<IDisposable> m_owners = [];
    private readonly Dictionary<string, IAuthoringAction> m_actions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IAuthoringTextQuery> m_queries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (AuthoringContributor descriptor, IAuthoringChildContributor handler)> m_contributors = [];
    private readonly Dictionary<Guid, Type> m_dataTypes = [];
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
                await server.RunAsync(HandleAsync, cancellationToken);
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
            m_panels.Clear();
            m_history.Clear();
            m_languages.Clear();
            m_elements.Clear();
            m_actions.Clear();
            m_queries.Clear();
            m_contributors.Clear();
            m_dataTypes.Clear();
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
            CancellationToken cancellationToken
        ) {
            cancellationToken.ThrowIfCancellationRequested();
            AuthoringRequest request = JsonSerializer.Deserialize<AuthoringRequest>(payload)
                                       ?? throw new InvalidDataException("Missing authoring request.");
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
                    AuthoringManifest manifest = Discover(revision, builtins, types, serialization, directory, deployment);
                    m_owners.Push(editorModules);
                    IReadOnlyList<AuthoringModule> active = editorModules.Start();
                    manifest = manifest with { modules = [..manifest.modules, ..active] };
                    var activation = new AuthoringActivation(JsonSerializer.SerializeToUtf8Bytes(manifest), null);
                    return JsonSerializer.SerializeToUtf8Bytes(activation);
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
                    return JsonSerializer.SerializeToUtf8Bytes(new AuthoringActivation(null, report));
                }
            }
            if (revision == m_revision && request.retire)
            {
                try
                {
                    ReleaseOwners();
                    return JsonSerializer.SerializeToUtf8Bytes(new AuthoringResponse([], null));
                }
                catch (AggregateException error)
                {
                    string message = error.Flatten().Message;
                    var failure = new AuthoringResponse(null, message[..Math.Min(message.Length, 4096)]);
                    return JsonSerializer.SerializeToUtf8Bytes(failure);
                }
            }
            if (revision != m_revision || request.deployment is not null)
            {
                throw new InvalidDataException("Stale authoring generation.");
            }
            try
            {
                byte[] result = Execute(request);
                return JsonSerializer.SerializeToUtf8Bytes(new AuthoringResponse(result, null));
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                string message = exception.Message;
                var failure = new AuthoringResponse(null, message[..Math.Min(message.Length, 4096)]);
                return JsonSerializer.SerializeToUtf8Bytes(failure);
            }
        }

        byte[] Execute(AuthoringRequest request)
        {
            if (request.frame is { } frame)
            {
                editorModules.Update(frame.deltaTime, frame.totalTime, frame.isFocused);
                return [];
            }
            if (request.element is { } element && request.edits is { } edits)
            {
                return JsonSerializer.SerializeToUtf8Bytes(PrepareElement(types.current, serialization, element, edits));
            }
            if (request.createData != Guid.Empty)
            {
                AssetObject value = (AssetObject)types.current.CreateInstance(m_dataTypes[request.createData]);
                return serialization.Encode(writer => writer.WriteProperties(value));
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
                if (m_typedImporters.TryGetValue(request.id, out IAuthoringAssetImporter? typed))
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
                return JsonSerializer.SerializeToUtf8Bytes(result);
            }
            if (request.query is { } query && query.generation == m_revision && request.source is null)
            {
                return JsonSerializer.SerializeToUtf8Bytes(m_handlers[request.id].Execute(query));
            }
            throw new InvalidDataException("Invalid authoring operation.");
        }
    }

    private AuthoringManifest Discover(
        long revision,
        TypeCacheSnapshot builtins,
        TypeCatalog catalog,
        SerializationRegistry serialization,
        string directory,
        AuthoringDeployment deployment
    ) {
        TypeCacheSnapshot types = catalog.current;
        ProjectSettingsStore? settings = null;
        List<AuthoringType> declarations = [];
        List<AuthoringDataType> dataTypes = [];
        List<AuthoringSetting> editorSettings = [];
        List<AuthoringLanguage> languages = [];
        List<AuthoringInspector> inspectors = [];
        List<AuthoringModule> modules = [];
        List<AuthoringAction> actions = [];
        List<AuthoringTextQuery> queries = [];
        HashSet<Guid> builtinIDs = builtins.types.Select(static type => type.stableID).ToHashSet();
        var testScopes = new Dictionary<Assembly, bool>();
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
            if (typeof(GameComponent).IsAssignableFrom(type))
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
            string? settingID = type.GetCustomAttribute<ProjectSettingDefinitionAttribute>(inherit: false)?.id;
            if (settingID is not null)
            {
                if (settings is null)
                {
                    settings = new ProjectSettingsStore(
                        new FileByteDocumentStore(Path.Combine(directory, SettingsFileNames.PROJECT)),
                        catalog,
                        serialization,
                        ProjectID.FromName(new DirectoryInfo(directory).Name),
                        SerializationContext.empty
                    );
                    m_owners.Push(settings);
                }
                if (!settings.TryClone(new ProjectSettingID(settingID), out ISerializable? setting) || setting is null)
                {
                    throw new InvalidDataException($"Could not resolve the setting '{settingID}'.");
                }
                defaults = serialization.CapturePropertiesData(setting);
                m_elements.Add(reference.stableID, type);
            }
            var fact = new AuthoringType(reference.stableID, type.FullName ?? type.Name, properties, kind, defaults, settingID);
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
                    dataTypes.Add(new AuthoringDataType(reference.stableID, type.FullName ?? type.Name, editor, fields));
                }
            }
            if (!typeof(IAuthoringHandler).IsAssignableFrom(type)
                && !typeof(IAuthoringImporter).IsAssignableFrom(type)
                && !typeof(IAuthoringChildContributor).IsAssignableFrom(type)
                && !typeof(IAuthoringAssetImporter).IsAssignableFrom(type)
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
            try
            {
                Register(types.CreateInstance(type));
            }
            catch (Exception exception)
            {
                throw types.CaptureActivationFailure(type, "activate Editor extension", exception);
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

        void Register(object instance)
        {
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
        return new AuthoringManifest(
            revision,
            m_handlers.Values.Select(static handler => handler.command).ToArray(),
            m_importers.Values.Select(static importer => importer.importer)
                .Concat(m_typedImporters.Values.Select(static importer => importer.importer))
                .ToArray(),
            declarations,
            m_panels.Values.ToArray(),
            languages,
            m_history.Keys.ToArray(),
            inspectors,
            modules,
            actions,
            queries,
            m_contributors.Values.Select(static item => item.descriptor).ToArray(),
            dataTypes,
            editorSettings
        );
    }

    private AuthoringElement PrepareElement(
        TypeCacheSnapshot types,
        SerializationRegistry serialization,
        AuthoringElement element,
        AuthoringEdit[] edits
    ) {
        ISerializable target = (ISerializable)types.CreateInstance(m_elements[element.typeID]);
        // Only the owning scene can resolve live object references. Keep their original bytes through scalar edits.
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
            original.Where(member => !references.Contains(member.name)).ToArray()
        );
        if (!restored.success || (restored.ignoredCount > 0 && edits.Length > 0))
        {
            throw new InvalidDataException("Editing would discard serialized properties.");
        }
        Dictionary<string, SerializedProperty> properties = serialization.GetProperties(target)
            .Where(IsEditable)
            .ToDictionary(static property => property.name, StringComparer.Ordinal);
        foreach (AuthoringEdit edit in edits)
        {
            SerializedProperty property = properties[edit.path];
            property.SetValue(JsonSerializer.Deserialize(edit.value, property.propertyType));
        }
        byte[] state = element.properties;
        if (edits.Length > 0)
        {
            Dictionary<string, SerializationPropertySnapshot> preserved = original.Where(member => references.Contains(member.name))
                .ToDictionary(static member => member.name, StringComparer.Ordinal);
            state = serialization.EncodePropertySnapshots(
                serialization.CaptureProperties(target).Select(member => preserved.GetValueOrDefault(member.name, member)).ToArray()
            );
        }
        return new AuthoringElement(
            element.typeID,
            state,
            properties.ToDictionary(
                static pair => pair.Key,
                static pair => JsonSerializer.Serialize(pair.Value.GetValue(), pair.Value.propertyType),
                StringComparer.Ordinal
            )
        );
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
}
