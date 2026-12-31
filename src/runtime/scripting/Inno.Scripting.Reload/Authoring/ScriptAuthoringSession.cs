using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets.Pipeline;
using Inno.Core.Jobs;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Scripting.Api;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Owns the published authoring process, staged claims and retirement for one project.
/// </summary>
public sealed class ScriptAuthoringSession : IDisposable
{
    private readonly Guid m_sessionID = Guid.NewGuid();
    private readonly object m_sync = new();
    private readonly string m_directory;
    private readonly string? m_entryAssembly;
    private Task m_retirement = Task.CompletedTask;
    private string? m_stopError;
    private volatile Worker? m_active;
    private volatile Func<Guid, string, AuthoringDependency?>? m_inputs;
    private (string fingerprint, string message)? m_workerFailure;
    private long m_nextRevision;
    private volatile bool m_disposed;

    /// <summary>
    /// Binds a worker session to a project root.
    /// </summary>
    /// <param name="projectDirectory">
    /// The editor's selected project.
    /// </param>
    /// <param name="entryAssembly">
    /// Explicit managed entry assembly for a hosted Editor, or null for the running executable.
    /// </param>
    public ScriptAuthoringSession(
        string projectDirectory,
        string? entryAssembly = null
    ) : this(projectDirectory, entryAssembly, new ScriptWorkerBudget()) {}

    /// <summary>
    /// Shares the Editor's replacement capacity between Authoring and Execution until worker exit.
    /// </summary>
    /// <param name="projectDirectory">
    /// The Editor's selected project.
    /// </param>
    /// <param name="entryAssembly">
    /// Explicit managed entry assembly for a hosted Editor, or null for the running executable.
    /// </param>
    /// <param name="workerBudget">
    /// The project-owned budget shared with the Execution role.
    /// </param>
    public ScriptAuthoringSession(
        string projectDirectory,
        string? entryAssembly,
        ScriptWorkerBudget workerBudget
    ) {
        ArgumentNullException.ThrowIfNull(workerBudget);
        m_directory = Path.GetFullPath(projectDirectory);
        m_entryAssembly = entryAssembly;
        this.workerBudget = workerBudget;
    }

    /// <summary>
    /// Gets the budget that the host must share across the project's script roles.
    /// </summary>
    public ScriptWorkerBudget workerBudget { get; }

    /// <summary>
    /// Gets the number of Authoring claims, including preparation waiting for shared capacity and retiring workers.
    /// </summary>
    public int workerCount => workerBudget.authoringCount;

    /// <summary>
    /// Gets the active process identity for lifecycle diagnostics.
    /// </summary>
    public int? processID => m_active?.client.processID;

    /// <summary>
    /// Gets the published generation without copying its manifest.
    /// </summary>
    public long? revision => m_active is { isAvailable: true } worker ? worker.revision : null;

    /// <summary>
    /// Gets a detached copy of the currently published type and extension descriptions.
    /// </summary>
    public AuthoringManifest? manifest => m_active?.ReadManifest();

    /// <summary>
    /// Gets exit and artifact release evidence for previously revoked workers.
    /// Ownership failures and final shutdown errors fault this task. An outgoing script's
    /// stop error is reported separately once its process and resources have retired.
    /// </summary>
    public Task retirement
    {
        get
        {
            lock (m_sync)
            {
                return m_retirement;
            }
        }
    }

    /// <summary>
    /// Consumes a pending module interaction on the Editor thread.
    /// </summary>
    /// <param name="revision">
    /// Expected authoring generation.
    /// </param>
    /// <returns>
    /// One detached request, or null when idle or retired.
    /// </returns>
    public byte[]? TakeInteraction(long revision)
        => m_active is { } worker && worker.revision == revision ? worker.TakeInteraction() : null;

    /// <summary>
    /// Queues one outcome for the next admitted frame of the original generation.
    /// </summary>
    /// <param name="revision">
    /// Generation that issued the request.
    /// </param>
    /// <param name="reply">
    /// Detached outcome. Late replies to retired generations are discarded.
    /// </param>
    public void CompleteInteraction(
        long revision,
        byte[] reply
    ) {
        if (m_active is { } worker && worker.revision == revision)
        {
            worker.CompleteInteraction(reply);
        }
    }

    /// <summary>
    /// Submits one editor tick to the published generation on the workbench thread.
    /// When the worker is backlogged, elapsed time carries into its next admitted frame.
    /// </summary>
    /// <param name="revision">
    /// The revision that supplied the workbench modules.
    /// </param>
    /// <param name="deltaTime">
    /// Elapsed editor time in seconds.
    /// </param>
    /// <param name="totalTime">
    /// Editor time in seconds.
    /// </param>
    /// <param name="isFocused">
    /// Whether an editor viewport has focus.
    /// </param>
    public void AdvanceEditorFrame(
        long revision,
        float deltaTime,
        float totalTime,
        bool isFocused
    ) {
        Worker? worker = m_active;
        if (worker is null || worker.revision != revision) return;
        if (RetireFailedWorker(worker) is { } failure)
        {
            throw new InvalidOperationException(failure);
        }
        worker.Advance(new AuthoringFrame(deltaTime, totalTime, isFocused));
    }

    /// <summary>
    /// Computes an edit batch against a single published generation.
    /// </summary>
    /// <param name="id">
    /// The command identifier from the current manifest.
    /// </param>
    /// <param name="query">
    /// Host-owned target snapshot and observed versions.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation before host publication.
    /// </param>
    /// <returns>
    /// Detached edits for validation by the host transaction.
    /// </returns>
    public async Task<AuthoringEdit[]> ExecuteAsync(
        string id,
        AuthoringQuery query,
        CancellationToken cancellationToken = default
    ) {
        Worker worker = m_active ?? throw new InvalidOperationException("Authoring is unavailable.");
        if (worker.revision != query.generation || !worker.ReadManifest().commands.Any(command => command.id == id))
        {
            throw new InvalidOperationException("The authoring command is stale.");
        }
        byte[] bytes = await worker.RequestAsync(new AuthoringRequest(id: id, query: query), cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (m_active != worker)
        {
            throw new InvalidOperationException("The authoring result is stale.");
        }
        AuthoringEdit[] edits = JsonSerializer.Deserialize<AuthoringEdit[]>(bytes)
                                ?? throw new InvalidDataException("Missing authoring edits.");
        if (edits.Length > 256 || edits.Any(static edit => edit is null || string.IsNullOrWhiteSpace(edit.path)))
        {
            throw new InvalidDataException("Invalid edit batch.");
        }
        return edits;
    }

    /// <summary>
    /// Reads scalar values and computed Inspector conditions on a detached scene element.
    /// </summary>
    /// <param name="generation">
    /// Worker revision observed when the target was captured.
    /// </param>
    /// <param name="element">
    /// Stable type identity and serialized document properties.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the read.
    /// </param>
    /// <returns>
    /// The original state and the inspection results from this generation.
    /// </returns>
    public async Task<AuthoringElement> PrepareElementAsync(
        long generation,
        AuthoringElement element,
        CancellationToken cancellationToken = default
    ) {
        Worker worker = m_active ?? throw new InvalidOperationException("Authoring is unavailable.");
        if (generation != worker.revision)
        {
            throw new InvalidOperationException("Invalid authoring generation.");
        }
        var request = new AuthoringRequest(element: element);
        byte[] bytes = await worker.RequestAsync(request, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        AuthoringElement? candidate = JsonSerializer.Deserialize<AuthoringElement>(bytes);
        if (m_active != worker || candidate?.typeID != element.typeID)
        {
            throw new InvalidOperationException("The worker rejected the element or its generation retired.");
        }
        return candidate;
    }

    /// <summary>
    /// Reads the completions for a single document revision.
    /// </summary>
    /// <param name="generation">
    /// Published generation observed by the language registry.
    /// </param>
    /// <param name="id">
    /// Language identity.
    /// </param>
    /// <param name="document">
    /// Detached text snapshot.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels admission or discards the reply.
    /// </param>
    /// <returns>
    /// Detached symbols for this document.
    /// </returns>
    public Task<AuthoringAnalysis> AnalyzeAsync(
        long generation,
        string id,
        AuthoringText document,
        CancellationToken cancellationToken = default
    ) => ReadAsync<AuthoringAnalysis>(generation, new AuthoringRequest(id: id, text: document), cancellationToken);

    /// <summary>
    /// Queries or applies a History operation to worker-owned extension state.
    /// </summary>
    /// <param name="generation">
    /// Current History handler generation.
    /// </param>
    /// <param name="kind">
    /// History payload protocol.
    /// </param>
    /// <param name="transition">
    /// Requested change and direction.
    /// </param>
    /// <returns>
    /// Empty on success or a rejection reason.
    /// </returns>
    public Task<string> TransitionAsync(
        long generation,
        string kind,
        AuthoringTransition transition
    ) => ReadAsync<string>(generation, new AuthoringRequest(id: kind, transition: transition), CancellationToken.None);

    /// <summary>
    /// Invokes a declared action against the specified generation.
    /// </summary>
    /// <param name="generation">
    /// Revision that supplied the descriptor.
    /// </param>
    /// <param name="id">
    /// Action identifier.
    /// </param>
    /// <param name="input">
    /// Captured host facts.
    /// </param>
    /// <returns>
    /// The rejection reason, or an empty string on success.
    /// </returns>
    public Task<string> InvokeAsync(
        long generation,
        string id,
        AuthoringActionInput input
    ) => ReadAsync<string>(generation, new AuthoringRequest(id: id, action: input), CancellationToken.None);

    /// <summary>
    /// Reads a text query from its declaring worker.
    /// </summary>
    /// <param name="generation">
    /// Revision that supplied the descriptor.
    /// </param>
    /// <param name="id">
    /// Query identifier.
    /// </param>
    /// <returns>
    /// The detached query value.
    /// </returns>
    public Task<string> CaptureTextAsync(
        long generation,
        string id
    ) => ReadAsync<string>(generation, new AuthoringRequest(id: id, captureText: true), CancellationToken.None);

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (m_sync)
        {
            if (m_disposed)
            {
                return;
            }
            m_disposed = true;
            m_inputs = null;
            Worker? previous = m_active;
            m_active = null;
            Retire(previous);
        }
    }

    /// <summary>
    /// Creates a separate project test channel using the same project root and managed product entry.
    /// </summary>
    /// <returns>
    /// An unstarted client owned and retired by the caller.
    /// </returns>
    public ScriptRoleClient CreateProjectTestClient()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return new ScriptRoleClient(
            ScriptWorkerRole.ProjectTests,
            m_directory,
            Guid.NewGuid(),
            m_entryAssembly,
            workerBudget.admissionGroup
        );
    }

    internal void PublishInputs(AssetPipeline assets)
    {
        // Capture before dispatch. Re-entering the live loader from a pipe continuation can deadlock
        // with an import waiting for this worker's admission slot.
        m_inputs = assets.CaptureEditorInputs();
    }

    internal async Task<Worker> StageAsync(
        ScriptCompilationResult compilation,
        IReadOnlyList<ScriptCodeDeployment> modules,
        CancellationToken cancellationToken
    ) {
        IDisposable claim = await workerBudget.ReserveAuthoringAsync(cancellationToken).ConfigureAwait(false);
        Worker? worker = null;
        IDisposable? lease = null;
        try
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            lease = compilation.AcquireLease();
            long revision = Interlocked.Increment(ref m_nextRevision);
            worker = new Worker(
                new ScriptRoleClient(ScriptWorkerRole.Authoring, m_directory, m_sessionID, m_entryAssembly, workerBudget.admissionGroup),
                revision,
                lease,
                claim,
                this
            );
            var deployment = new AuthoringDeployment(
                compilation.outputDirectory ?? throw new InvalidOperationException("Missing authoring artifacts."),
                compilation.artifactFingerprints,
                modules.Select(module => new ScriptExecutionModule(
                    module.moduleName,
                    Path.GetFileName(module.mainAssemblyPath),
                    module.domain == AssemblyDomain.InnoPlugin,
                    module.scope == AssemblyScope.Editor,
                    module.preloadAssemblyPaths.Select(static file => Path.GetFileName(file)).ToArray(),
                    module.upstreamModuleNames,
                    module.assemblyScopes.ToDictionary(static pair => pair.Key, static pair => pair.Value == AssemblyScope.Editor),
                    module.managedDependencyNames
                )).ToArray()
            );
            await worker.InitializeAsync(deployment, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return worker;
        }
        catch
        {
            if (worker is null)
            {
                claim.Dispose();
                lease?.Dispose();
            }
            else
            {
                Retire(worker);
            }
            throw;
        }
    }

    internal void Publish(
        Worker candidate,
        GenerationCoordinator generations,
        AssetPipeline assets,
        IGenerationChange pluginChange,
        IScriptReloadCoordinator coordinator,
        Func<bool> isCurrent
    ) {
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            AuthoringManifest facts = candidate.ReadManifest();
            IGenerationChange imports = assets.PrepareAuthoringImporters(facts.importers, candidate);
            var publication = new Publication(this, m_active, candidate, isCurrent);
            List<IGenerationChange> changes = [imports, pluginChange];
            if (coordinator.PrepareAuthoring(this, facts) is { } projection)
            {
                changes.Add(projection);
            }
            generations.Execute("publish authoring generation", publication, changes);
            coordinator.AuthoringPublished(this);
        }
    }

    internal void Discard(Worker? worker)
    {
        if (worker != m_active)
        {
            Retire(worker);
        }
    }

    internal string? TakeStopError() => Interlocked.Exchange(ref m_stopError, null);

    internal (string? fingerprint, string message)? TakeUpdateFailure()
    {
        lock (m_sync)
        {
            if (m_active is { } worker)
            {
                RetireFailedWorker(worker);
                if (worker.TakeUpdateError() is { } error) return (null, error);
            }
            if (m_workerFailure is not { } failure) return null;
            m_workerFailure = null;
            return failure;
        }
    }

    private async Task<T> ReadAsync<T>(
        long generation,
        AuthoringRequest request,
        CancellationToken cancellationToken
    ) {
        Worker worker = m_active ?? throw new InvalidOperationException("Authoring is unavailable.");
        if (worker.revision != generation)
        {
            throw new InvalidOperationException("The authoring provider is stale.");
        }
        byte[] bytes;
        try
        {
            bytes = await worker.RequestAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // A project with only commands or queries may never receive an EditorModule frame.
            RetireFailedWorker(worker);
            throw;
        }
        if (m_active != worker)
        {
            throw new InvalidOperationException("The authoring provider retired during the operation.");
        }
        return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException("Missing authoring response.");
    }

    private string? RetireFailedWorker(Worker worker)
    {
        if (worker.failure is not { } reason) return null;
        lock (m_sync)
        {
            if (m_active != worker) return null;
            m_active = null;
            string message = $"Authoring generation {worker.revision} stopped updating: {reason}";
            m_workerFailure = (worker.fingerprint, message);
            Retire(worker);
            return message;
        }
    }

    private void Retire(Worker? worker)
    {
        lock (m_sync)
        {
            if (worker is null || !worker.Revoke())
            {
                return;
            }
            Task retirement = ObserveRetirementAsync(worker, m_disposed);
            m_retirement = m_retirement.IsCompletedSuccessfully ? retirement : Task.WhenAll(m_retirement, retirement);
        }
    }

    private async Task ObserveRetirementAsync(
        Worker worker,
        bool finalShutdown
    ) {
        await worker.retirement.WaitAsync(TimeSpan.FromSeconds(Worker.RETIREMENT_SECONDS * 2)).ConfigureAwait(false);
        if (worker.stopError is not { } error) return;
        if (finalShutdown) throw error;
        Interlocked.Exchange(ref m_stopError, error.Message);
    }

    internal sealed class Worker : IAuthoringImportSource, IAssetEditorSource
    {
        internal const int RETIREMENT_SECONDS = 10;
        private const int INTERACTIVE_TIMEOUT_SECONDS = 2;
        private const int MAX_PENDING_FRAMES = 8;

        private readonly SemaphoreSlim m_requests = new(1, 1);
        private readonly TaskCompletionSource m_revoked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly IDisposable m_lease;
        private readonly IDisposable m_claim;
        private readonly ScriptAuthoringSession m_session;
        private byte[]? m_manifest;
        private int m_pendingFrames;
        private byte[]? m_interaction;
        private byte[]? m_reply;
        private float m_deferredTime;
        private volatile string? m_requestFailure;
        private string? m_updateError;

        internal Worker(
            ScriptRoleClient client,
            long revision,
            IDisposable lease,
            IDisposable claim,
            ScriptAuthoringSession session
        ) {
            this.client = client;
            this.revision = revision;
            m_lease = lease;
            m_claim = claim;
            m_session = session;

            // Reserve shutdown admission before launch so publication can always revoke a live worker.
            this.retirement = JobResourceManager.instance.RunShutdownAsync(RetireAsync);
        }

        /// <inheritdoc/>
        public bool isAvailable => !m_revoked.Task.IsCompleted && failure is null;

        /// <inheritdoc/>
        public string fingerprint { get; private set; } = string.Empty;

        /// <inheritdoc/>
        public IReadOnlyList<AuthoringDataType> dataTypes { get; private set; } = [];

        /// <inheritdoc/>
        public IReadOnlyList<AuthoringAssetTemplate> templates { get; private set; } = [];

        /// <inheritdoc/>
        public IReadOnlyList<AuthoringContributor> contributors { get; private set; } = [];

        /// <inheritdoc/>
        public Task<byte[]> CreateDataAsync(Guid typeID)
            => RequestAsync(new AuthoringRequest(createData: typeID), CancellationToken.None);

        /// <inheritdoc/>
        public Task<byte[]> CreateTemplateAsync(string id)
            => RequestAsync(new AuthoringRequest(createTemplate: id), CancellationToken.None);

        /// <inheritdoc/>
        public async Task<AssetEditorPage> EditAsync(
            AssetEditorRequest request,
            CancellationToken cancellationToken
        ) {
            byte[] bytes = await RequestAsync(new AuthoringRequest(editor: request), cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<AssetEditorPage>(bytes)
                   ?? throw new InvalidDataException("Missing asset editor response.");
        }

        /// <inheritdoc/>
        public async Task<AuthoringChildResult[]> ContributeAsync(
            string id,
            AuthoringSource source,
            CancellationToken cancellationToken
        ) {
            var request = new AuthoringRequest(id: id, source: source, contribute: true);
            byte[] bytes = await RequestAsync(request, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<AuthoringChildResult[]>(bytes)
                   ?? throw new InvalidDataException("Missing child contribution result.");
        }

        /// <inheritdoc/>
        public async Task<AuthoringImportResult> ImportAsync(
            string id,
            AuthoringSource source,
            CancellationToken cancellationToken
        ) {
            byte[] bytes = await RequestAsync(new AuthoringRequest(id: id, source: source), cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<AuthoringImportResult>(bytes)
                   ?? throw new InvalidDataException("Missing authoring import result.");
        }

        internal ScriptRoleClient client { get; }
        internal long revision { get; }
        internal Task retirement { get; }
        internal Exception? stopError { get; private set; }

        internal string? failure
            => m_requestFailure ?? (m_manifest is not null && !client.processID.HasValue
                                    ? "The authoring process exited."
                                    : null);

        internal string? TakeUpdateError() => Interlocked.Exchange(ref m_updateError, null);

        internal byte[]? TakeInteraction() => Interlocked.Exchange(ref m_interaction, null);

        internal void CompleteInteraction(byte[] reply) => m_reply = reply;

        internal void Advance(AuthoringFrame frame)
        {
            if (!isAvailable) return;
            if (Volatile.Read(ref m_pendingFrames) >= MAX_PENDING_FRAMES)
            {
                m_deferredTime += frame.deltaTime;
                return;
            }
            AuthoringFrame tick = frame with { deltaTime = frame.deltaTime + m_deferredTime, reply = m_reply };
            m_reply = null;
            m_deferredTime = 0f;
            Interlocked.Increment(ref m_pendingFrames);
            _ = SendFrameAsync(tick);
        }

        internal async Task InitializeAsync(
            AuthoringDeployment deployment,
            CancellationToken cancellationToken
        ) {
            m_manifest = await RequestAsync(new AuthoringRequest(deployment), cancellationToken).ConfigureAwait(false);
            byte[] artifacts = JsonSerializer.SerializeToUtf8Bytes(
                deployment.artifacts.OrderBy(static item => item.Key, StringComparer.Ordinal)
            );
            fingerprint = Convert.ToHexString(SHA256.HashData(artifacts));
            AuthoringManifest manifest = ReadManifest();
            contributors = manifest.contributors;
            dataTypes = manifest.dataTypes;
            templates = manifest.templates;
            var inspectors = new HashSet<(Guid, string)>();
            foreach (AuthoringInspector inspector in manifest.inspectors)
            {
                if (string.IsNullOrWhiteSpace(inspector.label) || string.IsNullOrWhiteSpace(inspector.property)
                    || manifest.types.All(type => type.id != inspector.typeID)
                    || !inspectors.Add((inspector.typeID, inspector.property))
                ) {
                    throw new InvalidDataException("Invalid or conflicting inspector declaration.");
                }
            }
            var languages = new HashSet<string>(StringComparer.Ordinal);
            foreach (AuthoringLanguage language in manifest.languages)
            {
                if (!language.synchronous && !language.semantic)
                {
                    throw new InvalidDataException($"Language '{language.id}' requires synchronous or semantic analysis.");
                }
                if (!languages.Add(language.id))
                {
                    throw new InvalidDataException($"Multiple Editor extensions declared language '{language.id}'.");
                }
            }
            if (manifest.revision != revision
                || manifest.commands.Any(static command => (
                    string.IsNullOrWhiteSpace(command.id)
                    || string.IsNullOrWhiteSpace(command.title)
                    || command.actionID != "scene/set-properties"
                    || command.queryID != "scene/properties"
                ))
                || manifest.commands.DistinctBy(static command => command.id).Count() != manifest.commands.Count
                || manifest.types.DistinctBy(static type => type.id).Count() != manifest.types.Count
                || manifest.types.Any(static type => type.id == Guid.Empty)
                || manifest.panels.Any(static panel => (
                    string.IsNullOrWhiteSpace(panel.id)
                    || string.IsNullOrWhiteSpace(panel.title)
                    || panel.labels.Any(string.IsNullOrWhiteSpace)
                ))
                || manifest.historyKinds.Any(string.IsNullOrWhiteSpace)
                || manifest.languages.Any(static language => (
                    string.IsNullOrWhiteSpace(language.id) || string.IsNullOrWhiteSpace(language.title)
                ))
            ) {
                throw new InvalidDataException("Invalid or conflicting authoring contributions.");
            }
        }

        internal AuthoringManifest ReadManifest()
            => JsonSerializer.Deserialize<AuthoringManifest>(m_manifest!)
               ?? throw new InvalidDataException("Missing authoring manifest.");

        internal async Task<byte[]> RequestAsync(
            AuthoringRequest request,
            CancellationToken cancellationToken
        ) {
            ObjectDisposedException.ThrowIf(!isAvailable, this);
            if (request.action is null && !request.captureText && request.transition is null
                && request.text is null && request.element is null
            ) {
                return await ExchangeAsync(request, null, cancellationToken).ConfigureAwait(false);
            }

            // Include queue time. Expiry before admission must leave an unrelated import alone.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(INTERACTIVE_TIMEOUT_SECONDS));
            try
            {
                return await ExchangeAsync(request, deadline, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException exception) when (deadline.IsCancellationRequested)
            {
                throw new TimeoutException($"Editor request exceeded {INTERACTIVE_TIMEOUT_SECONDS} seconds.", exception);
            }
        }

        internal bool Revoke() => m_revoked.TrySetResult();

        private async Task<byte[]> ExchangeAsync(
            AuthoringRequest request,
            CancellationTokenSource? budget,
            CancellationToken cancellationToken
        ) {
            CancellationToken interactive = budget?.Token ?? CancellationToken.None;
            using CancellationTokenSource? admission = interactive.CanBeCanceled
                                                       ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, interactive)
                                                       : null;
            Func<Guid, string, AuthoringDependency?>? inputs = m_session.m_inputs;
            await m_requests.WaitAsync(admission?.Token ?? cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(!isAvailable, this);
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(request);
                // Canceling the transport tears down the process. Drain an admitted call and discard its
                // reply on caller cancellation so other extensions in the same generation stay available.
                cancellationToken.ThrowIfCancellationRequested();
                // Only time the frame callback after admission. A concurrent import owns its own deadline.
                using CancellationTokenSource? deadline = request.frame.HasValue
                                                          ? new CancellationTokenSource(TimeSpan.FromSeconds(INTERACTIVE_TIMEOUT_SECONDS))
                                                          : null;
                CancellationToken transport = request.deployment is not null ? cancellationToken : deadline?.Token ?? interactive;
                AuthoringResponse? response = null;
                bool accessedInputs = false;
                await client.RequestInteractiveAsync(revision, bytes, Answer, transport).WaitAsync(transport).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(!isAvailable, this);
                if (response?.failure is { } activation)
                {
                    throw new AuthoringActivationException(activation);
                }
                if (accessedInputs && !ReferenceEquals(inputs, m_session.m_inputs))
                {
                    if (request.frame.HasValue) return [];
                    throw new InvalidOperationException("The editor inputs changed during the operation.");
                }
                if (request.frame.HasValue && response?.error is { } message)
                {
                    Interlocked.CompareExchange(ref m_updateError, message, null);
                    return [];
                }
                return response?.payload ?? throw new InvalidOperationException(response?.error ?? "Missing authoring response.");

                byte[]? Answer(byte[] result)
                {
                    response = JsonSerializer.Deserialize<AuthoringResponse>(result)
                               ?? throw new InvalidDataException("Missing authoring response.");
                    if (response.input is not { } input) return null;
                    if (request.source is not null || (input.id == Guid.Empty) == string.IsNullOrEmpty(input.path))
                    {
                        throw new InvalidDataException("Invalid editor asset request.");
                    }
                    accessedInputs = true;
                    AuthoringDependency? dependency = m_revoked.Task.IsCompleted ? null : inputs?.Invoke(input.id, input.path);
                    return dependency is null ? [] : JsonSerializer.SerializeToUtf8Bytes(dependency);
                }
            }
            catch (Exception failure) when ((request.frame.HasValue || interactive.IsCancellationRequested) && !m_revoked.Task.IsCompleted)
            {
                // Fence queued requests before the client can relaunch a worker without its deployment.
                m_requestFailure = failure is OperationCanceledException
                    ? $"Editor {(request.frame.HasValue ? "update" : "request")} exceeded {INTERACTIVE_TIMEOUT_SECONDS} seconds."
                    : failure.Message;
                throw;
            }
            finally
            {
                m_requests.Release();
            }
        }

        private async Task SendFrameAsync(AuthoringFrame frame)
        {
            try
            {
                byte[] request = await RequestAsync(new AuthoringRequest(frame: frame), CancellationToken.None).ConfigureAwait(false);
                if (request.Length != 0 && Interlocked.CompareExchange(ref m_interaction, request, null) is not null)
                {
                    throw new InvalidDataException("A module submitted overlapping interactions.");
                }
            }
            catch (Exception failure)
            {
                if (isAvailable) m_requestFailure = failure.Message;
            }
            finally
            {
                Interlocked.Decrement(ref m_pendingFrames);
            }
        }

        private async Task RetireAsync()
        {
            await m_revoked.Task.ConfigureAwait(false);
            int? processID = client.processID;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(RETIREMENT_SECONDS));
            try
            {
                await m_requests.WaitAsync(timeout.Token).ConfigureAwait(false);
                try
                {
                    if (m_manifest is null || m_requestFailure is not null || !client.processID.HasValue) return;

                    byte[] release = JsonSerializer.SerializeToUtf8Bytes(new AuthoringRequest(retire: true));
                    byte[] bytes = await client.RequestAsync(revision, release, timeout.Token).ConfigureAwait(false);
                    AuthoringResponse? response = JsonSerializer.Deserialize<AuthoringResponse>(bytes);
                    if (response?.payload is null)
                    {
                        string reason = response?.error ?? "Missing retirement response.";
                        throw new InvalidOperationException($"Authoring generation {revision} retirement failed: {reason}");
                    }
                }
                finally
                {
                    m_requests.Release();
                }
            }
            catch (OperationCanceledException exception) when (timeout.IsCancellationRequested)
            {
                stopError = new TimeoutException(
                    $"Authoring generation {revision} (process {processID}) exceeded its {RETIREMENT_SECONDS}-second retirement budget.",
                    exception
                );
            }
            catch (Exception exception)
            {
                stopError = exception;
            }
            finally
            {
                // This shutdown job keeps ownership even if the caller's wait has expired.
                try
                {
                    await client.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    if (!client.processID.HasValue)
                    {
                        try
                        {
                            m_lease.Dispose();
                        }
                        finally
                        {
                            m_claim.Dispose();
                        }
                    }
                }
            }
        }
    }

    private sealed class Publication(
        ScriptAuthoringSession session,
        Worker? previous,
        Worker candidate,
        Func<bool> isCurrent
    ) : IGenerationPublication<Publication>, IAssemblyUnloadProbe
    {
        /// <inheritdoc/>
        public string description => "Authoring worker publication";

        /// <inheritdoc/>
        public bool isCompleted => true;

        /// <inheritdoc/>
        public void Activate()
        {
            if (session.m_disposed || session.m_active != previous || !isCurrent())
            {
                throw new InvalidOperationException("The authoring candidate was superseded.");
            }
        }

        /// <inheritdoc/>
        public void Rollback() => session.Discard(candidate);

        /// <inheritdoc/>
        public Publication Complete()
        {
            session.m_active = candidate;
            session.m_workerFailure = null;
            session.Retire(previous);
            return this;
        }
    }
}
