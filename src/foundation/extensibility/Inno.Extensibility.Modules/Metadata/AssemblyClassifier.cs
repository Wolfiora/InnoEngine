using System;
using System.Reflection;

using ClassificationTable = System.Runtime.CompilerServices.ConditionalWeakTable<System.Reflection.Assembly, System.Tuple<int?, int?>>;

namespace Inno.Extensibility.Modules;

/// <summary>
/// Provides ownership and scope metadata helpers for assemblies participating in the Inno runtime.
/// </summary>
public sealed class AssemblyClassifier
{
    private const string ASSEMBLY_DOMAIN_KEY = "Inno.AssemblyDomain";
    private const string ASSEMBLY_SCOPE_KEY = "Inno.AssemblyScope";

    private readonly ClassificationTable m_classifications;

    /// <summary>
    /// Creates a reader for the process metadata associated with each live assembly.
    /// </summary>
    public AssemblyClassifier()
    {
        lock (AppDomain.CurrentDomain)
        {
            m_classifications = (ClassificationTable?)AppContext.GetData(AssemblyClassificationManager.KEY)
                                ?? AssemblyClassificationManager.Acquire().state;
        }
    }

    /// <summary>
    /// Resolves the reload domain declared by an assembly.
    /// </summary>
    /// <param name="assembly">
    /// The assembly whose metadata should be inspected.
    /// </param>
    /// <returns>
    /// The declared assembly domain.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="assembly"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the metadata is absent or invalid.
    /// </exception>
    public AssemblyDomain GetDomain(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        (AssemblyDomain? domain, AssemblyScope? scope) classification = GetClassification(assembly);
        return classification.domain ?? throw new InvalidOperationException(
            $"Assembly '{assembly.GetName().Name}' has no valid {ASSEMBLY_DOMAIN_KEY} metadata."
        );
    }

    /// <summary>
    /// Resolves the dependency scope declared by an assembly.
    /// </summary>
    /// <param name="assembly">
    /// The assembly whose metadata should be inspected.
    /// </param>
    /// <returns>
    /// The declared assembly scope.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="assembly"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the metadata is absent or invalid.
    /// </exception>
    public AssemblyScope GetScope(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        (AssemblyDomain? domain, AssemblyScope? scope) classification = GetClassification(assembly);
        return classification.scope ?? throw new InvalidOperationException(
            $"Assembly '{assembly.GetName().Name}' has no valid {ASSEMBLY_SCOPE_KEY} metadata."
        );
    }

    /// <summary>
    /// Reads ownership metadata without treating an unrelated assembly as an extension.
    /// </summary>
    /// <param name="assembly">
    /// The assembly whose declared classification is inspected.
    /// </param>
    /// <param name="domain">
    /// Receives the declared domain when metadata is complete.
    /// </param>
    /// <param name="scope">
    /// Receives the declared dependency scope when metadata is complete.
    /// </param>
    /// <returns>
    /// Whether both classifications are present and valid; outputs are default values on failure.
    /// </returns>
    public bool TryGetClassification(
        Assembly assembly,
        out AssemblyDomain domain,
        out AssemblyScope scope
    ) {
        ArgumentNullException.ThrowIfNull(assembly);
        (AssemblyDomain? domain, AssemblyScope? scope) classification = GetClassification(assembly);
        domain = classification.domain.GetValueOrDefault();
        scope = classification.scope.GetValueOrDefault();
        return classification.domain.HasValue && classification.scope.HasValue;
    }

    internal void Register(
        Assembly assembly,
        AssemblyDomain domain,
        AssemblyScope scope
    ) {
        ArgumentNullException.ThrowIfNull(assembly);
        m_classifications.AddOrUpdate(assembly, new Tuple<int?, int?>((int)domain, (int)scope));
    }

    private (AssemblyDomain? domain, AssemblyScope? scope) GetClassification(Assembly assembly)
    {
        Tuple<int?, int?> metadata = m_classifications.GetValue(assembly, ResolveClassification);
        return ((AssemblyDomain?)metadata.Item1, (AssemblyScope?)metadata.Item2);
    }

    private static Tuple<int?, int?> ResolveClassification(Assembly assembly)
    {
        AssemblyDomain? domain = null;
        AssemblyScope? scope = null;
        foreach (AssemblyMetadataAttribute metadata in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (string.Equals(metadata.Key, ASSEMBLY_DOMAIN_KEY, StringComparison.Ordinal))
            {
                if (Enum.TryParse(metadata.Value, ignoreCase: false, out AssemblyDomain parsedDomain))
                {
                    domain = parsedDomain;
                }
                continue;
            }
            if (string.Equals(metadata.Key, ASSEMBLY_SCOPE_KEY, StringComparison.Ordinal)
                && Enum.TryParse(metadata.Value, ignoreCase: false, out AssemblyScope parsedScope)
            ) {
                scope = parsedScope;
            }
        }
        return new((int?)domain, (int?)scope);
    }
}
