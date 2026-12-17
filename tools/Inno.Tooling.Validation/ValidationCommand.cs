using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;
using Inno.Core.IO;
using Inno.Tooling.Documentation;

namespace Inno.Tooling.Validation;

/// <summary>
/// Provides repository validation planning, execution and evidence reconciliation to the existing Build entry.
/// </summary>
public sealed class ValidationCommand
{
    private readonly string m_operation;
    private readonly IReadOnlyDictionary<string, string> m_options;

    private ValidationCommand(
        string operation,
        IReadOnlyDictionary<string, string> options
    ) {
        m_operation = operation;
        m_options = options;
    }

    /// <summary>
    /// Executes planning, checks, evidence reconciliation, and shard joining.
    /// </summary>
    /// <param name="arguments">
    /// Pack-backends writes the selected staging inventory into a platform archive. Import-backends verifies an archive digest and target before installation.
    /// The operation followed by explicit engine-root, base, dotnet, configuration, artifacts-path, output, plan,
    /// evidence, full, extended, cache-input or cache-output options. Cache archives contain immutable native payloads only.
    /// Explicit docs-cache-root and docs-snapshot options select protected external documentation facts.
    /// Optional docs-base-snapshot identifies changed pages and facts without rescanning an authoring checkout.
    /// Profile selects execution depth; native-dependencies selects immutable consume-only dependencies.
    /// Shard and prerequisites select a frozen partition and its completed receipts. Join validates every partition
    /// without recapturing source inputs or executing checks.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels child processes while retaining the first failure and completed diagnostics.
    /// </param>
    /// <returns>
    /// Zero when the requested operation succeeds, one for unsuccessful execution, or two when planning requires
    /// explicitly prepared inputs. A blocked preparation report is written to preparation.json instead of producing
    /// a new executable plan. Rebinding a frozen plan returns three when the runner environment requires fresh planning.
    /// The command never fetches native source inputs automatically.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// An operation or option is unknown, duplicated or missing its value.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The caller cancels validation.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// A supplied plan or evidence record is invalid or does not describe the current input.
    /// </exception>
    public static async Task<int> ExecuteAsync(
        string[] arguments,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments is ["support-pack", "--archive", string archive])
        {
            new ValidationSupportPack().Check(archive);
            return 0;
        }
        if (arguments.Length == 0
            || arguments[0] is not ("plan"
                                    or "run"
                                    or "full"
                                    or "evidence"
                                    or "join"
                                    or "produce-backends"
                                    or "assemble-backends"
                                    or "pack-backends"
                                    or "import-backends"
                                    or "backend-inputs"
                                    or "bind-backends")
        ) {
            throw new ArgumentException(
                "Usage: validate <plan|run|full|evidence|join|produce-backends|assemble-backends|pack-backends|import-backends|backend-inputs|bind-backends> --engine-root ROOT --dotnet HOST [--base REV] [--output DIR] [--plan FILE] [--evidence FILE] [--profile NAME] [--shared-managed true|false] [--native-dependencies FILE] [--shard ID] [--prerequisites DIR]"
            );
        }
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        string[]? transportOptions = arguments[0] switch
        {
            "bind-backends" => ["--plan", "--engine-root", "--dotnet", "--packages", "--output"],
            "backend-inputs" => ["--plan", "--engine-root", "--dotnet", "--target", "--output"],
            "produce-backends" => ["--engine-root", "--dotnet", "--request"],
            "assemble-backends" => ["--artifacts-path", "--plans", "--selection", "--target", "--output"],
            "pack-backends" => ["--artifacts-path", "--inventory", "--output"],
            "import-backends" => ["--archive", "--sha256", "--target", "--output"],
            _ => null
        };
        for (int index = 1; index < arguments.Length; index += 2)
        {
            string key = arguments[index];
            bool allowed = transportOptions?.Contains(key, StringComparer.Ordinal)
                           ?? key is ("--engine-root"
                                      or "--dotnet"
                                      or "--base"
                                      or "--configuration"
                                      or "--artifacts-path"
                                      or "--output"
                                      or "--plan"
                                      or "--evidence"
                                      or "--extended"
                                      or "--full"
                                      or "--cache-input"
                                      or "--cache-output"
                                      or "--docs-cache-root"
                                      or "--docs-snapshot"
                                      or "--docs-base-snapshot"
                                      or "--profile"
                                      or "--native-dependencies"
                                      or "--shard"
                                      or "--prerequisites"
                                      or "--backend-store")
                              || (arguments[0] == "plan" && key is ("--rebuild-backends" or "--shared-managed"));
            if (arguments[0] == "backend-inputs" && key is ("--selection" or "--configuration"))
            {
                allowed = true;
            }
            if (arguments[0] == "bind-backends" && key == "--test-evidence")
            {
                allowed = true;
            }
            if (!allowed || index + 1 >= arguments.Length || !options.TryAdd(key, arguments[index + 1]))
            {
                throw new ArgumentException($"Unknown, duplicate or incomplete validation option: {key}");
            }
        }
        var command = new ValidationCommand(arguments[0], options);
        return await command.RunAsync(transportOptions, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> RunAsync(
        string[]? transportOptions,
        CancellationToken cancellationToken
    ) {
        var planner = new ValidationPlanner();
        var backendPrebuiltArchive = new BackendPrebuiltArchive();
        var nativeArtifactTransfer = new NativeArtifactTransfer();
        var atomicFile = new AtomicFile();
        if (transportOptions is not null)
        {
            if (transportOptions.Any(key => !m_options.ContainsKey(key)))
            {
                throw new ArgumentException("Required backend transport options: " + string.Join(", ", transportOptions));
            }
            if (m_operation == "bind-backends")
            {
                string engine = Path.GetFullPath(m_options["--engine-root"]);
                ValidationPlan frozen = ValidationPlanTransport.Read(m_options["--plan"], engine, m_options["--dotnet"]);
                ValidationPlan bound = await planner.BindBackendsAsync(
                    frozen,
                    m_options["--packages"],
                    m_options.GetValueOrDefault("--test-evidence"),
                    cancellationToken
                ).ConfigureAwait(false);
                atomicFile.WriteAllBytes(m_options["--output"], ValidationPlanTransport.Write(bound));
            }
            else if (m_operation == "backend-inputs")
            {
                string engine = Path.GetFullPath(m_options["--engine-root"]);
                ValidationPlan frozen = ValidationPlanTransport.Read(m_options["--plan"], engine, m_options["--dotnet"]);
                byte[]? native = m_options.TryGetValue("--selection", out string? selected)
                                 ? await File.ReadAllBytesAsync(selected, cancellationToken).ConfigureAwait(false)
                                 : null;
                BackendInputPlan selection = await planner.BackendInputsAsync(
                    frozen,
                    m_options["--target"],
                    native,
                    m_options.GetValueOrDefault("--configuration"),
                    cancellationToken
                ).ConfigureAwait(false);
                atomicFile.WriteAllBytes(m_options["--output"], JsonSerializer.SerializeToUtf8Bytes(selection));
            }
            else if (m_operation == "produce-backends")
            {
                await new BackendProductBuild(m_options["--engine-root"], m_options["--dotnet"], m_options["--request"], cancellationToken)
                    .RunAsync()
                    .ConfigureAwait(false);
            }
            else if (m_operation == "assemble-backends")
            {
                new BackendPackageInventory().Assemble(
                    m_options["--artifacts-path"],
                    m_options["--plans"],
                    m_options["--selection"],
                    m_options["--target"],
                    m_options["--output"],
                    cancellationToken
                );
            }
            else if (m_operation == "pack-backends")
            {
                backendPrebuiltArchive.Create(
                    m_options["--artifacts-path"],
                    m_options["--inventory"],
                    m_options["--output"],
                    cancellationToken
                );
            }
            else
            {
                await backendPrebuiltArchive.ExtractAsync(
                    m_options["--archive"],
                    m_options["--sha256"],
                    m_options["--target"],
                    m_options["--output"],
                    cancellationToken
                ).ConfigureAwait(false);
            }
            return 0;
        }
        string root = Path.GetFullPath(m_options.GetValueOrDefault("--engine-root", Directory.GetCurrentDirectory()));
        bool extended = m_options.TryGetValue("--extended", out string? depth) && bool.Parse(depth);
        bool full = m_operation == "full" || m_options.TryGetValue("--full", out string? complete) && bool.Parse(complete);
        ValidationProfile profile = ParseProfile(m_options.GetValueOrDefault("--profile", full ? "full" : "pull-request"));
        if (profile == ValidationProfile.Fast && (full || extended))
        {
            throw new ArgumentException("The selected profile cannot certify full or extended acceptance.");
        }
        string output = Path.GetFullPath(
            m_options.GetValueOrDefault("--output", Path.Combine(root, "artifacts", "validation", "runs", Guid.NewGuid().ToString("N")))
        );
        string artifacts = Path.GetFullPath(
            m_options.GetValueOrDefault(
                "--artifacts-path",
                Path.Combine(
                    root,
                    "artifacts",
                    "validation",
                    "workspaces",
                    m_options.GetValueOrDefault("--configuration", "Debug")
                )
            )
        );
        string dotnet = m_options.GetValueOrDefault("--dotnet", "dotnet");
        Directory.CreateDirectory(output);
        if (m_options.ContainsKey("--plan")
            && (m_options.ContainsKey("--rebuild-backends")
                || m_options.ContainsKey("--native-dependencies")
                || m_options.ContainsKey("--backend-store"))
        ) {
            throw new ArgumentException("The supplied plan already freezes its native dependency selection.");
        }
        if (m_options.ContainsKey("--plan")
            && (m_options.ContainsKey("--docs-cache-root")
                || m_options.ContainsKey("--docs-snapshot")
                || m_options.ContainsKey("--docs-base-snapshot"))
        ) {
            throw new ArgumentException("A supplied plan already fixes its documentation selection; regenerate the plan to change it.");
        }
        if (m_options.ContainsKey("--plan") && m_options.ContainsKey("--shared-managed"))
        {
            throw new ArgumentException("The supplied plan already freezes the shared managed test allocation.");
        }
        ValidationPlan plan;
        if (m_options.TryGetValue("--plan", out string? planPath))
        {
            plan = ValidationPlanTransport.Read(planPath, root, dotnet);
        }
        else
        {
            ValidationPlanningResult selected = await planner.CreateAsync(
                root,
                m_options.GetValueOrDefault("--base", "HEAD"),
                dotnet,
                m_options.GetValueOrDefault("--configuration", "Debug"),
                artifacts,
                full,
                extended,
                m_options.GetValueOrDefault("--docs-cache-root"),
                m_options.GetValueOrDefault("--docs-snapshot"),
                m_options.GetValueOrDefault("--docs-base-snapshot"),
                profile,
                m_options.GetValueOrDefault("--native-dependencies"),
                m_options.GetValueOrDefault("--backend-store"),
                m_options.GetValueOrDefault("--rebuild-backends"),
                !m_options.TryGetValue("--shared-managed", out string? allocation) || bool.Parse(allocation),
                cancellationToken
            ).ConfigureAwait(false);
            if (selected.preparation is not null)
            {
                await File.WriteAllTextAsync(
                    Path.Combine(output, "preparation.json"),
                    JsonSerializer.Serialize(selected.preparation, new JsonSerializerOptions { WriteIndented = true }),
                    cancellationToken
                ).ConfigureAwait(false);
                Console.WriteLine("Planning blocked: " + selected.preparation.reason + " No new executable plan was produced. " + output);
                return 2;
            }
            plan = selected.plan
                   ?? throw new InvalidDataException("Planning produced neither an executable plan nor explicit preparation requirements.");
        }
        if (m_options.ContainsKey("--profile") && profile != plan.profile)
        {
            throw new InvalidDataException("The supplied plan uses a different execution profile.");
        }
        if (plan.nativeDependencies is not null && (m_options.ContainsKey("--cache-input") || m_options.ContainsKey("--cache-output")))
        {
            throw new ArgumentException("Consume-only dependency validation does not use producer cache transport.");
        }
        if (plan.backendStore is not null && plan.backendPackages is null && m_operation != "plan")
        {
            throw new InvalidDataException("Backend acquisition must bind the exact packages before executing or certifying this plan.");
        }
        var shards = new ValidationShards(plan);
        if (m_operation == "join")
        {
            if (planPath is null || !m_options.TryGetValue("--prerequisites", out string? receiptsDirectory))
            {
                throw new ArgumentException("Joining shards requires the frozen plan and its receipt directory.");
            }
            ValidationEvidence joined = shards.Join(ReadReceipts(receiptsDirectory));
            await File.WriteAllTextAsync(
                Path.Combine(output, "results.json"),
                JsonSerializer.Serialize(joined, new JsonSerializerOptions { WriteIndented = true }),
                cancellationToken
            ).ConfigureAwait(false);
            return 0;
        }
        ValidationShard? shard = m_options.TryGetValue("--shard", out string? shardID) ? shards.Require(shardID) : null;
        if (shard is not null && m_operation != "run")
        {
            throw new ArgumentException("A shard is executed through validate run with a frozen plan.");
        }
        if (!Path.GetFullPath(plan.root)
            .Equals(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
        ) {
            throw new InvalidDataException("The supplied plan belongs to another workspace.");
        }
        if (plan.checks.Length == 0
            || plan.checks.Select(static check => check.id).Distinct(StringComparer.Ordinal).Count() != plan.checks.Length
        ) {
            throw new InvalidDataException("A validation plan must contain unique, explicit required checks.");
        }
        if (full && !plan.full)
        {
            throw new InvalidDataException("Full validation cannot execute a bounded supplied plan.");
        }
        if (extended && !plan.extended)
        {
            throw new InvalidDataException("Extended acceptance cannot execute a supplied plan without its required depth.");
        }
        if (m_operation == "evidence"
            && m_options.TryGetValue("--cache-output", out string? retentionArchive)
            && plan.contexts.ContainsKey("native")
        ) {
            Console.WriteLine(
                $"Retained {await nativeArtifactTransfer.ExportAsync(root, retentionArchive, cancellationToken: cancellationToken).ConfigureAwait(false)} complete immutable generations; reconciliation must still succeed independently."
            );
        }
        if (planPath is not null
            && plan.environment != await new ValidationEnvironment().CaptureAsync(
                root,
                plan.dotnet,
                plan.contexts.Values,
                cancellationToken: cancellationToken
            ).ConfigureAwait(false)
        ) {
            if (m_operation == "plan")
            {
                Console.WriteLine("The execution environment changed. Regenerate the plan on this runner.");
                return 3;
            }
            throw new InvalidDataException("The supplied plan belongs to another SDK or execution environment.");
        }
        await File.WriteAllBytesAsync(
            Path.Combine(output, "plan.json"),
            ValidationPlanTransport.Write(plan),
            cancellationToken
        ).ConfigureAwait(false);
        if (m_operation == "plan")
        {
            Console.WriteLine(
                $"Plan: {plan.owners.Length} affected owners, {plan.checks.Count(static check => check.exclusion is null)} required checks. {output}"
            );
            return 0;
        }
        ValidationEvidence? previous = m_options.TryGetValue("--evidence", out string? evidencePath)
                                       ? Read<ValidationEvidence>(evidencePath)
                                       : null;
        if (m_operation == "evidence")
        {
            if (previous is null)
            {
                throw new ArgumentException("Evidence reconciliation requires --evidence FILE.");
            }
            using DocumentationSnapshot? documentation = plan.documentation is null
                                                         ? null
                                                         : await DocumentationStore.OpenAsync(
                                                             plan.documentation.cacheRoot,
                                                             plan.documentation.snapshot,
                                                             cancellationToken: cancellationToken
                                                         ).ConfigureAwait(false);
            if (documentation is not null)
            {
                _ = await new ValidationDocumentation().ReadCatalogAsync(plan, documentation, cancellationToken).ConfigureAwait(false);
            }
            using CoordinatedFileLease? outputOwnership = plan.checks.Any(static check => check.kind == "build" && check.exclusion is null)
                ? await new ValidationWorkspace().AcquireReadAsync(plan, cancellationToken).ConfigureAwait(false)
                : null;
            Dictionary<string, string> current = await new ValidationInputs().CaptureAsync(root, cancellationToken).ConfigureAwait(false);
            if (ValidationInputs.Identity(current) != plan.tree || previous.tree != plan.tree || previous.environment != plan.environment)
            {
                throw new InvalidDataException("Evidence does not certify the current tree and environment.");
            }
            _ = shards.ValidateEvidence(previous);
            var outputDigests = new ValidationOutputs(plan, cancellationToken);
            var dependencies = new ValidationDependencyInputs(plan, cancellationToken);
            foreach (ValidationCheck check in plan.checks.Where(static check => check.exclusion is null))
            {
                ValidationResult prior = previous.results.Single(result => result.id == check.id);
                if (!outputDigests.Matches(check, prior) || !dependencies.Matches(check, prior.dependencyIdentity))
                {
                    throw new InvalidDataException($"Required output evidence is missing or changed: {check.id}");
                }
            }
            return 0;
        }
        if (m_options.TryGetValue("--cache-input", out string? cacheInput) && File.Exists(cacheInput))
        {
            try
            {
                int imported = await nativeArtifactTransfer.ImportAsync(root, cacheInput, cancellationToken).ConfigureAwait(false);
                Console.WriteLine(
                    $"Restored {imported} complete native candidates; publishers must verify their requested input identities before adoption."
                );
            }
            catch (IOException failure)
            {
                File.Copy(cacheInput, Path.Combine(output, "rejected-native-cache.zip"), overwrite: false);
                Console.Error.WriteLine(
                    "Rejected native cache transport; retained for diagnosis. Required producers will execute normally: " + failure.Message
                );
            }
        }
        ValidationEvidence evidence = await new ValidationRunner().RunAsync(
            plan,
            output,
            previous,
            shard,
            m_options.TryGetValue("--prerequisites", out string? receipts) ? ReadReceipts(receipts) : null,
            cancellationToken
        ).ConfigureAwait(false);
        _ = shards.ValidateEvidence(evidence, shard?.id);
        if (m_options.TryGetValue("--cache-output", out string? cacheOutput) && plan.contexts.ContainsKey("native"))
        {
            Console.WriteLine(
                $"Exported {await nativeArtifactTransfer.ExportAsync(root, cacheOutput, cancellationToken: cancellationToken).ConfigureAwait(false)} verified immutable generations."
            );
        }
        return 0;
    }

    private static ValidationProfile ParseProfile(string value)
        => value switch
    {
        "fast" => ValidationProfile.Fast,
        "pull-request" => ValidationProfile.PullRequest,
        "master" => ValidationProfile.Master,
        "full" => ValidationProfile.Full,
        "native-producer" => ValidationProfile.NativeProducer,
        _ => throw new ArgumentException("Unknown validation profile: " + value)
    };

    private static ValidationEvidence[] ReadReceipts(string directory)
        => Directory.GetFiles(directory, "results.json", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(Read<ValidationEvidence>)
            .ToArray();

    private static T Read<T>(string path)
        => JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? throw new InvalidDataException($"Empty validation document: {path}");
}
