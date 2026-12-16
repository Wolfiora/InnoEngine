using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Inno.Assets;
using Inno.Core.Execution;
using Inno.Text;

namespace Inno.UI.Runtime;

/// <summary>
/// Owns one UI backend and keeps font artifacts alive until its documents or contexts retire.
/// </summary>
public sealed class UIDocumentResources : IDisposable
{
    private readonly Dictionary<FontRegistration, FontResidency> m_fonts = [];
    private readonly Dictionary<DocumentKey, FontRegistration[]> m_documentFonts = [];
    private readonly IUIBackend m_backend;
    private readonly IAssetArtifactLookup m_artifacts;
    private readonly HashSet<ArtifactLease> m_unmountedFonts = [];
    private bool m_backendRetired;

    /// <summary>
    /// Takes ownership of a fresh backend and borrows its artifact source.
    /// </summary>
    /// <param name="backend">
    /// The backend to dispose before releasing its retained fonts.
    /// </param>
    /// <param name="artifacts">
    /// The artifact lookup available throughout the backend lifetime.
    /// </param>
    public UIDocumentResources(
        IUIBackend backend,
        IAssetArtifactLookup artifacts
    ) {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(artifacts);
        m_backend = backend;
        m_artifacts = artifacts;
    }

    /// <summary>
    /// Destroys the context after its in-flight references retire.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    public void DestroyContext(UIContextHandle context)
    {
        EnsureActive();
        m_backend.DestroyContext(context);
        List<FontRegistration> registrations = [];
        foreach (DocumentKey key in m_documentFonts.Keys.Where(key => key.context == context).ToArray())
        {
            registrations.AddRange(m_documentFonts[key]);
            m_documentFonts.Remove(key);
        }
        ReleaseFonts(registrations);
    }

    /// <summary>
    /// Closes the selected document and releases its retained state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="document">
    /// The document consumed by close document; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public void CloseDocument(
        UIContextHandle context,
        UIDocumentHandle document
    ) {
        EnsureActive();
        m_backend.CloseDocument(context, document);
        var key = new DocumentKey(context, document);
        if (m_documentFonts.Remove(key, out FontRegistration[]? registrations))
        {
            ReleaseFonts(registrations);
        }
    }

    /// <summary>
    /// Mounts analyzed, unsaved content in a host-owned context without publishing an asset.
    /// </summary>
    /// <param name="context">
    /// The isolated context owned by the caller.
    /// </param>
    /// <param name="source">
    /// Canonical text and origin produced by the selected frontend.
    /// </param>
    /// <param name="implementationID">
    /// The exact backend required by the document.
    /// </param>
    /// <param name="fonts">
    /// Resolved font artifact identities for this source snapshot.
    /// </param>
    /// <returns>
    /// A hidden document handle. Its artifact leases live until the document or its context closes.
    /// </returns>
    /// <exception cref="NotSupportedException">
    /// The selected backend cannot load the document language.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The requested backend does not match this runtime.
    /// </exception>
    public UIDocumentHandle LoadDocument(
        UIContextHandle context,
        UIDocumentSource source,
        string implementationID,
        IReadOnlyList<UIDocumentFontFace> fonts
    ) {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(implementationID);
        ArgumentNullException.ThrowIfNull(fonts);
        EnsureActive();

        return LoadWithFonts(context, source, implementationID, fonts);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        List<Exception> failures = [];
        if (!m_backendRetired)
        {
            try
            {
                m_backend.Dispose();
            }
            catch (Exception error) when (RetirementPendingException.Find(error) is null)
            {
                failures.Add(error);
            }
            m_backendRetired = true;
            foreach (FontResidency residency in m_fonts.Values)
            {
                m_unmountedFonts.Add(residency.lease);
            }
            m_fonts.Clear();
            m_documentFonts.Clear();
        }
        try
        {
            ReleaseUnmountedFonts();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("UI runtime retirement failed.", failures);
        }
    }

    internal void EnsureLanguageSupported(UIDocumentLanguageID language)
    {
        if (!m_backend.capabilities.Supports(language))
        {
            throw new NotSupportedException(
                $"UI document language '{language}' is not supported by selected backend '{m_backend.implementationID}'."
            );
        }
    }

    private void EnsureActive() => ObjectDisposedException.ThrowIf(m_backendRetired, this);

    private UIDocumentHandle LoadWithFonts(
        UIContextHandle context,
        UIDocumentSource source,
        string implementationID,
        IReadOnlyList<UIDocumentFontFace> fonts
    ) {
        if (!string.Equals(implementationID, m_backend.implementationID, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"UI document implementation '{implementationID}' cannot be loaded by selected backend '{m_backend.implementationID}'."
            );
        }

        EnsureLanguageSupported(source.language);
        ReleaseUnmountedFonts();
        string text = source.text;
        var registrations = new List<FontRegistration>(fonts.Count);
        var candidates = new List<(UIDocumentFontFace face, ArtifactLease lease)>(fonts.Count);
        try
        {
            foreach (UIDocumentFontFace face in fonts)
            {
                ArtifactLease lease = m_artifacts.AcquireArtifact(face.assetID, "font-data");
                m_unmountedFonts.Add(lease);
                candidates.Add((face, lease));
            }
            IEnumerable<IGrouping<string, (UIDocumentFontFace face, ArtifactLease lease)>> families = candidates.GroupBy(
                static entry => entry.face.family,
                StringComparer.Ordinal
            );
            foreach (IGrouping<string, (UIDocumentFontFace face, ArtifactLease lease)> family in families)
            {
                string identity = string.Join(
                    "~",
                    family.Select(static entry => FormattableString.Invariant(
                        $"{(int)entry.face.style}/{entry.face.weight}/{entry.lease.info.contentHash}"
                    ))
                );
                string version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
                string versionedFamily = family.Key + "__" + version;
                text = text.Replace(family.Key, versionedFamily, StringComparison.Ordinal);
                foreach ((UIDocumentFontFace face, ArtifactLease candidate) in family)
                {
                    var registration = new FontRegistration(face.assetID, 0, versionedFamily, face.style, face.weight);
                    RegisterDocumentFont(registration, candidate);
                    registrations.Add(registration);
                }
            }
            ReleaseUnmountedFonts();
            UIDocumentHandle handle = m_backend.LoadDocument(
                context,
                new UIDocumentSource(source.language, text, source.sourceUri)
            );
            if (registrations.Count > 0)
            {
                var key = new DocumentKey(context, handle);
                if (!m_documentFonts.TryAdd(key, registrations.ToArray()))
                {
                    m_backend.CloseDocument(context, handle);
                    throw new InvalidOperationException("The UI backend returned a document handle that is already in use.");
                }
            }
            return handle;
        }
        catch (Exception original)
        {
            List<Exception> failures = [original];
            try
            {
                ReleaseFonts(registrations, waitForRetirement: true);
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
            if (failures.Count > 1)
            {
                throw new AggregateException("UI document font preparation and rollback failed.", failures);
            }
            throw;
        }
    }

    private void RegisterBackendFont(
        ArtifactLease artifact,
        FontRegistration registration
    ) => m_backend.RegisterFont(
        new UIFontRegistration(
            artifact.ReadAllBytes(),
            registration.faceIndex,
            registration.family,
            registration.style,
            registration.weight
        )
    );

    private void RegisterDocumentFont(
        FontRegistration registration,
        ArtifactLease candidate
    ) {
        if (m_fonts.TryGetValue(registration, out FontResidency? existing))
        {
            existing.references++;
            return;
        }
        RegisterBackendFont(candidate, registration);
        m_fonts.Add(registration, new FontResidency(candidate));
        m_unmountedFonts.Remove(candidate);
    }

    private void ReleaseUnmountedFonts(bool waitForRetirement = true)
    {
        List<Exception>? failures = null;
        foreach (ArtifactLease candidate in m_unmountedFonts.ToArray())
        {
            try
            {
                candidate.Dispose();
                m_unmountedFonts.Remove(candidate);
            }
            catch (Exception error)
            {
                if (RetirementPendingException.Find(error) is null)
                {
                    m_unmountedFonts.Remove(candidate);
                }
                if (waitForRetirement || RetirementPendingException.Find(error) is null)
                {
                    (failures ??= []).Add(error);
                }
            }
        }
        if (failures is not null)
        {
            throw new AggregateException("UI font artifact release failed.", failures);
        }
    }

    private void ReleaseFonts(
        IEnumerable<FontRegistration> registrations,
        bool waitForRetirement = false
    ) {
        foreach (FontRegistration registration in registrations)
        {
            FontResidency residency = m_fonts[registration];
            if (--residency.references > 0)
            {
                continue;
            }
            m_fonts.Remove(registration);
            m_unmountedFonts.Add(residency.lease);
        }
        ReleaseUnmountedFonts(waitForRetirement);
    }

    private sealed class FontResidency(ArtifactLease lease)
    {
        internal int references = 1;

        internal ArtifactLease lease { get; } = lease;
    }

    private readonly record struct DocumentKey(
        UIContextHandle context,
        UIDocumentHandle document
    );

    private readonly record struct FontRegistration(
        Guid persistentID,
        int faceIndex,
        string family,
        TextFontStyle style,
        int weight
    );
}
