using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Build.Toolchains;

/// <summary>
/// Binds one product component to an owned build operation and explicit deployment layout.
/// </summary>
public sealed class ProductNativeBuildStep
{
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    /// <summary>
    /// Freezes a component step without embedding any backend list in the shared executor.
    /// </summary>
    /// <param name="id">
    /// The expected published component identity.
    /// </param>
    /// <param name="component">
    /// The unique source and recipe owners.
    /// </param>
    /// <param name="options">
    /// Explicit product linkage, ordered component parameters and their input closure.
    /// </param>
    /// <param name="dependencies">
    /// Earlier component identities required by this operation.
    /// </param>
    /// <param name="build">
    /// The awaited standalone producer, or null when the component is executed by a static aggregate.
    /// </param>
    /// <param name="createRecipe">
    /// Declares the standalone producer's source inputs without creating generated outputs,
    /// or null for a component whose complete source definition is owned by a static aggregate.
    /// </param>
    /// <param name="deploymentPath">
    /// Maps a relative output and target to a deployment path, or null for build-only inputs.
    /// </param>
    /// <param name="configuration">
    /// An explicit component configuration, or null to use the product configuration.
    /// </param>
    /// <param name="bindDependencies">
    /// Optional backend-owned transformation adding the exact published dependency inputs to its source recipe.
    /// It must not generate outputs or execute tools.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The identity or dependency set is invalid.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// A required owner, producer or path policy is null.
    /// </exception>
    public ProductNativeBuildStep(
        string id,
        NativeComponentDescriptor component,
        NativeComponentBuildOptions options,
        IReadOnlyList<string> dependencies,
        Func<NativeBuildContext, IReadOnlyDictionary<string, NativeBuildProduct>, CancellationToken, Task<NativeBuildProduct>>? build,
        Func<NativeBuildContext, NativeBuildRecipe>? createRecipe,
        Func<string, string, string?> deploymentPath,
        string? configuration = null,
        Func<
            NativeBuildContext,
            NativeBuildRecipe,
            IReadOnlyDictionary<string, NativeBuildProduct>,
            NativeBuildRecipe
        >? bindDependencies = null
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(options);
        if (build is null && options.libraryKind != NativeLibraryKind.Static)
        {
            throw new ArgumentException("Aggregate-only steps require explicit static linkage.", nameof(options));
        }
        ArgumentNullException.ThrowIfNull(dependencies);
        if (build is null && component.staticBuild is null)
        {
            throw new ArgumentException("Aggregate-only steps require a real static build definition.", nameof(build));
        }
        if ((build is null) != (createRecipe is null))
        {
            throw new ArgumentException(
                "A standalone producer requires its own source declaration; aggregate steps use their static definition.",
                nameof(createRecipe)
            );
        }
        ArgumentNullException.ThrowIfNull(deploymentPath);
        if (configuration is not null)
        {
            m_toolchainEnvironment.ValidateConfiguration(configuration);
        }
        if (dependencies.Any(string.IsNullOrWhiteSpace) || dependencies.Distinct(StringComparer.Ordinal).Count() != dependencies.Count)
        {
            throw new ArgumentException("Component dependencies must be assigned and unique.", nameof(dependencies));
        }
        this.id = id;
        this.component = component;
        this.options = options;
        this.dependencies = Array.AsReadOnly(dependencies.ToArray());
        this.build = build;
        this.createRecipe = createRecipe;
        this.deploymentPath = deploymentPath;
        this.configuration = configuration;
        this.bindDependencies = bindDependencies;
    }

    /// <summary>
    /// Gets the exact expected component identity.
    /// </summary>
    public string id { get; }

    /// <summary>
    /// Gets the explicit source and recipe owners.
    /// </summary>
    public NativeComponentDescriptor component { get; }

    /// <summary>
    /// Gets product-owned configuration independently of the selected SDK.
    /// </summary>
    public NativeComponentBuildOptions options { get; }

    /// <summary>
    /// Gets dependencies that must precede this step.
    /// </summary>
    public IReadOnlyList<string> dependencies { get; }

    /// <summary>
    /// Gets the standalone producer, or null for a component owned by a static aggregate executor.
    /// </summary>
    public Func<
        NativeBuildContext,
        IReadOnlyDictionary<string, NativeBuildProduct>,
        CancellationToken,
        Task<NativeBuildProduct>
    >? build { get; }

    /// <summary>
    /// Gets the producer's source declaration, or null when a static aggregate owns the component recipe.
    /// The declaration must not generate bindings, run a compiler or create staging.
    /// </summary>
    public Func<NativeBuildContext, NativeBuildRecipe>? createRecipe { get; }

    /// <summary>
    /// Gets the explicit output layout policy; null results exclude build-only files.
    /// </summary>
    public Func<string, string, string?> deploymentPath { get; }

    /// <summary>
    /// Gets the step's explicit configuration, or null to borrow the containing product configuration.
    /// </summary>
    public string? configuration { get; }

    /// <summary>
    /// Gets the backend-owned dependency transformation, or null for an independent source recipe.
    /// The supplied products are borrowed only during recipe construction.
    /// </summary>
    public Func<
        NativeBuildContext,
        NativeBuildRecipe,
        IReadOnlyDictionary<string, NativeBuildProduct>,
        NativeBuildRecipe
    >? bindDependencies { get; }
}
