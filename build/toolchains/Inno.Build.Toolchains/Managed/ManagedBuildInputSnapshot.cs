using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

/// <summary>
/// Freezes the selected SDK's evaluated managed source graph without compiling a product.
/// </summary>
public sealed class ManagedBuildInputSnapshot
{
    private readonly ManagedBuildExecution.Factory m_managedBuildExecutionFactory = new();
    private readonly ManagedBuildInputReader m_managedBuildInputReader = new();
    private readonly NativeBuildContext m_context;
    private readonly DotNetSdkDescriptor m_sdk;
    private readonly string m_project;
    private readonly IReadOnlyDictionary<string, string> m_properties;
    private readonly string[] m_declarations;

    private ManagedBuildInputSnapshot(
        NativeBuildContext context,
        DotNetSdkDescriptor sdk,
        string project,
        IReadOnlyDictionary<string, string> properties,
        ManagedBuildInputCapture captured
    ) {
        m_context = context;
        m_sdk = sdk;
        m_project = project;
        m_properties = properties;
        this.fingerprint = captured.fingerprint;
        m_declarations = captured.declarations;
    }

    /// <summary>
    /// Gets the content identity of the evaluated graph, compiler inputs and selected SDK.
    /// </summary>
    public string fingerprint { get; }

    /// <summary>
    /// Materializes the operation's declared repository inputs into an exclusively owned source workspace.
    /// Compilers and source extraction must use the returned project and root, never the mutable checkout.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels ownership acquisition or verified copying before execution ownership is returned.
    /// </param>
    /// <returns>
    /// Caller-owned fixed execution inputs. Dispose only after all compiler and source consumers finish.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// An input differs from its planned bytes while being copied.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The project does not belong to the operation's source root.
    /// </exception>
    public ValueTask<ManagedBuildExecution> CreateExecutionAsync(CancellationToken cancellationToken = default)
        => m_managedBuildExecutionFactory.CreateAsync(m_context, m_sdk, m_project, m_properties, cancellationToken);

    /// <summary>
    /// Re-evaluates the graph and re-reads its current bytes in a fresh verification phase.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels evaluation and verification without changing any published output.
    /// </param>
    /// <returns>
    /// Completion when the complete current input identity still matches this snapshot.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The graph, SDK, source, resource, analyzer or reference inputs changed.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Verification was canceled.
    /// </exception>
    public async ValueTask VerifyAsync(CancellationToken cancellationToken = default)
    {
        ManagedBuildInputCapture current = await m_managedBuildInputReader.CaptureAsync(
            m_context.BeginInputVerification("managed-inputs"),
            m_sdk,
            m_project,
            m_properties,
            cancellationToken
        ).ConfigureAwait(false);
        if (current.fingerprint != fingerprint)
        {
            List<string> changed = [];
            foreach (NativeInputSnapshot.Entry input in m_context.inputState.CaptureRecordedInputs(m_context.engineRoot).entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(input.physicalPath))
                {
                    changed.Add(input.logicalPath + " (missing)");
                }
                else
                {
                    using FileStream stream = File.OpenRead(input.physicalPath);
                    if (!SHA256.HashData(stream).AsSpan().SequenceEqual(input.hash))
                    {
                        changed.Add(input.logicalPath);
                    }
                }
            }
            throw new InvalidOperationException(
                "Managed compilation inputs changed after planning; the candidate cannot be accepted. "
                + (changed.Count == 0
                   ? "Changed declarations: " + string.Join(
                       "; ",
                       current.declarations.Except(m_declarations)
                           .Select(static item => "added " + item)
                           .Concat(m_declarations.Except(current.declarations).Select(static item => "removed " + item))
                           .Take(20)
                   )
                   : "Changed files: " + string.Join(", ", changed))
            );
        }
    }

    /// <summary>
    /// Reads and validates <see cref="ManagedBuildInputSnapshot"/> inputs for the current build operation.
    /// </summary>
    public sealed class Reader
    {
        private readonly PathBoundary m_paths = new();

        private readonly ManagedBuildInputReader m_managedBuildInputReader = new();

        /// <summary>
        /// Evaluates an explicit managed graph using its frozen SDK and hashes its declared compilation inputs.
        /// </summary>
        /// <param name="context">
        /// The borrowed operation that owns phase-local content reads and tool statistics.
        /// </param>
        /// <param name="sdk">
        /// The SDK already selected for this project; evaluation must use its exact CLI entry.
        /// </param>
        /// <param name="project">
        /// The existing entry project whose references define the managed source closure.
        /// </param>
        /// <param name="properties">
        /// The immutable compiler and product properties also passed to the actual managed build.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels SDK evaluation, drains its process and removes this operation's request directory.
        /// </param>
        /// <returns>
        /// A snapshot that can be freshly verified after waiting or executing; no Player compilation is performed.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// A required operation, SDK or property collection is null.
        /// </exception>
        /// <exception cref="FileNotFoundException">
        /// A required source, compiler, restored package input or SDK declaration is absent.
        /// </exception>
        /// <exception cref="IOException">
        /// The source entry escapes the physical checkout or a filesystem alias cannot be resolved.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// The selected SDK cannot evaluate the declared graph.
        /// </exception>
        /// <exception cref="OperationCanceledException">
        /// Evaluation or hashing was canceled.
        /// </exception>
        /// <remarks>
        /// Restore and evaluation use an owned SDK output layout, independently of ordinary IDE outputs.
        /// An explicit ArtifactsPath remains the caller's responsibility, including its concurrency protection.
        /// </remarks>
        public async ValueTask<ManagedBuildInputSnapshot> CaptureAsync(
            NativeBuildContext context,
            DotNetSdkDescriptor sdk,
            string project,
            IReadOnlyDictionary<string, string> properties,
            CancellationToken cancellationToken = default
        ) {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(sdk);
            ArgumentNullException.ThrowIfNull(properties);
            ArgumentException.ThrowIfNullOrWhiteSpace(project);
            cancellationToken.ThrowIfCancellationRequested();
            string selected = new PhysicalPathResolver().Resolve(Path.GetFullPath(project, context.engineRoot));
            m_paths.RequireContained(context.engineRoot, selected);
            if (!File.Exists(selected))
            {
                throw new FileNotFoundException("The managed input entry project is absent.", selected);
            }
            var frozen = new ReadOnlyDictionary<string, string>(
                properties.ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.OrdinalIgnoreCase)
            );
            ManagedBuildInputCapture identity = await m_managedBuildInputReader.CaptureAsync(
                context,
                sdk,
                selected,
                frozen,
                cancellationToken
            ).ConfigureAwait(false);
            return new(context, sdk, selected, frozen, identity);
        }
    }
}
