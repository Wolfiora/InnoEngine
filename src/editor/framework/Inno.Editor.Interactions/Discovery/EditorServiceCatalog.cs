using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Inno.Editor.Interactions;

internal sealed class EditorServiceCatalog : IEditorServices
{
    private readonly EditorInteractions m_interactions;
    private readonly object[] m_hostServices;

    internal EditorServiceCatalog(
        EditorInteractions interactions,
        IEnumerable<object> hostServices
    ) {
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(hostServices);
        m_interactions = interactions;
        m_hostServices = hostServices.ToArray();
    }

    /// <inheritdoc/>
    public TService Get<TService>()
        where TService : class
            => TryGet(out TService? service)
               ? service
               : throw new InvalidOperationException($"No editor host service implements '{typeof(TService).FullName}'.");

    /// <inheritdoc/>
    public bool TryGet<TService>([NotNullWhen(true)] out TService? service)
        where TService : class
    {
        bool found = TryResolve(typeof(TService), out object? value);
        service = value as TService;
        return found;
    }

    internal bool TryResolve(
        Type contract,
        [NotNullWhen(true)] out object? service
    ) {
        ArgumentNullException.ThrowIfNull(contract);
        if (contract.IsInterface && contract.IsAssignableFrom(typeof(EditorInteractions)))
        {
            service = m_interactions;
            return true;
        }
        if (contract == typeof(IEditorDocumentService))
        {
            service = m_interactions.documents;
            return true;
        }
        if (contract == typeof(IEditorHistory))
        {
            service = m_interactions.history;
            return true;
        }
        object[] matches = m_hostServices.Where(contract.IsInstanceOfType).ToArray();
        if (matches.Length > 1)
        {
            throw new InvalidOperationException(
                $"Editor host service contract '{contract.FullName}' is ambiguous: "
                + $"{string.Join(", ", matches.Select(static match => match.GetType().FullName))}."
            );
        }
        service = matches.Length == 1 ? matches[0] : null;
        return service is not null;
    }
}
