using System;
using System.Collections.Generic;
using Inno.Core.Identity;
using Inno.Editor.Interactions;

namespace Inno.Editor.Graph;

/// <summary>
/// Keeps neutral graph sessions and controller identities alive across overlapping generations of one editor host.
/// </summary>
internal sealed class GraphDocumentStore : IEditorDocumentStore
{
    internal IdentityAllocator identities { get; } = new();
    internal HashSet<Guid> documents { get; } = [];
    internal List<GraphDocumentSession> sessions { get; } = [];
    internal int attachments { get; set; }
}
