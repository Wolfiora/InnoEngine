using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using Inno.Core.Mathematics;

namespace Inno.Editor.Rendering;

/// <summary>
/// Exchanges camera settings and image-local interaction data without retaining an extension or scene object.
/// </summary>
public sealed class EditorDocumentView
{
    private readonly JsonSerializerOptions m_json = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };
    private Snapshot m_snapshot = new();

    /// <summary>
    /// Gets whether the image uses the Scene controller.
    /// </summary>
    public bool scene => m_snapshot.scene;

    /// <summary>
    /// Gets the selection address at capture time.
    /// </summary>
    public Guid? selected => m_snapshot.selected;

    /// <summary>
    /// Gets the camera belonging to this isolated request.
    /// </summary>
    public EditorViewportNavigationState? navigation => m_snapshot.navigation;

    /// <summary>
    /// Gets a detached diagnostic if the view failed.
    /// </summary>
    public string? error => m_snapshot.error;

    /// <summary>
    /// Gets or sets the detached payload for an asset view with no scene content.
    /// </summary>
    public ReadOnlyMemory<byte> asset
    {
        get => m_snapshot.asset;
        set => m_snapshot.asset = value;
    }

    /// <summary>
    /// Gets the active scene captured with the image.
    /// </summary>
    public Guid? sceneID => m_snapshot.sceneID;

    /// <summary>
    /// Gets the contributor that rendered the current image.
    /// </summary>
    public string? modeID => m_snapshot.contributor;

    /// <summary>
    /// Gets the available mode identifiers and their captions for the active scene.
    /// </summary>
    public IReadOnlyDictionary<string, string> modes => m_snapshot.modes;

    /// <summary>
    /// Gets the detached controls for this image and selection.
    /// </summary>
    public IReadOnlyList<EditorViewportControl> tools => m_snapshot.tools;

    /// <summary>
    /// Freezes a request while its source scope is active.
    /// </summary>
    /// <param name="context">
    /// The frame-only source context.
    /// </param>
    /// <returns>
    /// Serialized settings for the worker.
    /// </returns>
    public byte[] Capture(EditorViewportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        m_snapshot = new Snapshot
        {
            scene = context.kind.value == "inno.editor.viewport.scene",
            sceneID = context.content.activeContent,
            requestedMode = context.requestedMode,
            background = context.presentation.backgroundColor,
            density = context.presentation.pixelDensity,
            navigation = context.navigation.isInitialized ? context.navigation : null,
            selected = context.selectedTarget?.identity.persistentID
        };
        return Encode();
    }

    /// <summary>
    /// Reads one bounded document description.
    /// </summary>
    /// <param name="bytes">
    /// Detached data from the authenticated generation.
    /// </param>
    public void Read(ReadOnlySpan<byte> bytes)
        => m_snapshot = JsonSerializer.Deserialize<Snapshot>(bytes, m_json)
                        ?? throw new InvalidDataException("Missing viewport snapshot.");

    /// <summary>
    /// Serializes the interaction data corresponding to a completed image.
    /// </summary>
    /// <param name="error">
    /// Optional failure captured while creating this image.
    /// </param>
    /// <returns>
    /// Transport bytes with no live references.
    /// </returns>
    public byte[] Encode(string? error = null)
    {
        m_snapshot.error = error;
        return JsonSerializer.SerializeToUtf8Bytes(m_snapshot, m_json);
    }

    /// <summary>
    /// Resolves a point using the hit regions supplied with this exact document frame.
    /// </summary>
    /// <param name="x">
    /// Normalized horizontal coordinate.
    /// </param>
    /// <param name="y">
    /// Normalized vertical coordinate.
    /// </param>
    /// <param name="target">
    /// Persistent object ID, or null for empty space.
    /// </param>
    /// <returns>
    /// True when the contributor supplies hit regions.
    /// </returns>
    public bool TryPick(
        float x,
        float y,
        out Guid? target
    ) {
        target = null;
        if (m_snapshot.regions is not { } regions)
        {
            return false;
        }
        for (int index = regions.Length - 1; index >= 0; index--)
        {
            Hit hit = regions[index];
            var region = new EditorViewportPickRegion(default, hit.left, hit.top, hit.right, hit.bottom)
            {
                sampleOrigin = hit.origin,
                sampleHorizontal = hit.horizontal,
                sampleVertical = hit.vertical
            };
            if (region.Contains(x, y))
            {
                target = hit.id;
                break;
            }
        }
        return true;
    }

    internal string? requestedMode => m_snapshot.requestedMode;

    internal string? contributor
    {
        get => m_snapshot.contributor;
        set => m_snapshot.contributor = value;
    }

    internal EditorViewportPresentation presentation => new(m_snapshot.background, m_snapshot.density);

    internal EditorViewportNavigationProfile profile
        => m_snapshot.profileID is { } id
           ? new EditorViewportNavigationProfile(new EditorViewportNavigationProfileID(id), m_snapshot.capabilities, m_snapshot.mode)
           {
               focusBounds = m_snapshot.radius > 0f ? new EditorViewportFocusBounds(m_snapshot.center, m_snapshot.radius) : null,
               zoomSensitivity = m_snapshot.zoomSensitivity,
               minimumOrthographicSize = m_snapshot.minimumSize,
               maximumOrthographicSize = m_snapshot.maximumSize
           }
           : EditorViewportNavigationProfile.disabled;

    internal EditorViewportManipulationSpace? manipulation
        => m_snapshot.view is { } view && m_snapshot.projection is { } projection
           ? new EditorViewportManipulationSpace(view, projection, m_snapshot.orthographic, m_snapshot.plane)
           : null;

    internal void BeginSubmission() => m_snapshot.modes.Clear();

    internal void AddMode(EditorViewportContributorExtensionAttribute entry)
        => m_snapshot.modes.Add(entry.id, string.IsNullOrWhiteSpace(entry.sceneLabel) ? entry.id : entry.sceneLabel);

    internal void Complete(
        EditorViewportNavigationState navigation,
        EditorViewportNavigationProfile profile,
        EditorViewportManipulationSpace? space,
        ImmutableArray<EditorViewportPickRegion> regions,
        EditorGizmoFrame gizmos,
        IReadOnlyList<EditorViewportControl> tools
    ) {
        if (tools.Count > 4096)
        {
            throw new InvalidDataException("The viewport exceeds the limit of 4096 editing controls.");
        }
        m_snapshot.tools = [.. tools];
        m_snapshot.navigation = navigation.isInitialized ? navigation : null;
        m_snapshot.profileID = profile.id.value;
        m_snapshot.capabilities = profile.capabilities;
        m_snapshot.mode = profile.defaultMode;
        m_snapshot.zoomSensitivity = profile.zoomSensitivity;
        m_snapshot.minimumSize = profile.minimumOrthographicSize;
        m_snapshot.maximumSize = profile.maximumOrthographicSize;
        m_snapshot.center = profile.focusBounds?.center ?? default;
        m_snapshot.radius = profile.focusBounds?.radius ?? 0f;
        m_snapshot.view = space?.viewMatrix;
        m_snapshot.projection = space?.projectionMatrix;
        m_snapshot.orthographic = space?.isOrthographic ?? false;
        m_snapshot.plane = space?.plane ?? default;
        m_snapshot.icons = gizmos.icons.Select(static icon => new Icon(icon.owner.persistentID, icon.position, icon.iconID)).ToArray();
        m_snapshot.lines = gizmos.lines.ToArray();
        m_snapshot.regions = regions.IsDefault ? null : regions.Select(static region => new Hit(
            region.owner.persistentID,
            region.left,
            region.top,
            region.right,
            region.bottom,
            region.sampleOrigin,
            region.sampleHorizontal,
            region.sampleVertical
        )).ToArray();
    }

    internal void CollectGizmos(
        IEditorDocumentRenderer documents,
        EditorGizmoFrame frame
    ) {
        foreach (Icon icon in m_snapshot.icons)
        {
            if (documents.Resolve(icon.owner) is { } target)
            {
                frame.Icon(target.identity, icon.position, icon.id);
            }
        }
        foreach (EditorGizmoLine line in m_snapshot.lines)
        {
            frame.Line(line.start, line.end);
        }
    }

    private sealed class Snapshot
    {
        /// <summary>
        /// Indicates whether the request targets the independent Scene camera.
        /// </summary>
        public bool scene { get; init; }

        /// <summary>
        /// Identifies the scene that owns the captured view.
        /// </summary>
        public Guid? sceneID { get; init; }

        /// <summary>
        /// Carries the preferred contributor for this scene.
        /// </summary>
        public string? requestedMode { get; init; }

        /// <summary>
        /// Lists matching contributor identities and their labels.
        /// </summary>
        public Dictionary<string, string> modes { get; init; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Contains the controls declared by the selected contributor.
        /// </summary>
        public EditorViewportControl[] tools { get; set; } = [];

        /// <summary>
        /// Carries the asset descriptor or the detached result of a provider query.
        /// </summary>
        public ReadOnlyMemory<byte> asset { get; set; }

        /// <summary>
        /// Identifies the contributor that produced the returned image.
        /// </summary>
        public string? contributor { get; set; }

        /// <summary>
        /// Identifies the selected object in the source scene set.
        /// </summary>
        public Guid? selected { get; init; }

        /// <summary>
        /// Specifies the clear color for empty areas.
        /// </summary>
        public Color background { get; init; }

        /// <summary>
        /// Converts logical viewport units to pixels.
        /// </summary>
        public float density { get; init; }

        /// <summary>
        /// Persists the camera pose across isolated requests.
        /// </summary>
        public EditorViewportNavigationState? navigation { get; set; }

        /// <summary>
        /// Identifies the active navigation profile.
        /// </summary>
        public string? profileID { get; set; }

        /// <summary>
        /// Lists the gestures accepted by the active contributor.
        /// </summary>
        public EditorViewportNavigationCapabilities capabilities { get; set; }

        /// <summary>
        /// Selects the profile's initial camera controls.
        /// </summary>
        public EditorViewportNavigationMode mode { get; set; }

        /// <summary>
        /// Scales wheel movement before the camera changes size.
        /// </summary>
        public float zoomSensitivity { get; set; }

        /// <summary>
        /// Bounds the closest allowed orthographic zoom.
        /// </summary>
        public float minimumSize { get; set; }

        /// <summary>
        /// Bounds the widest allowed orthographic zoom.
        /// </summary>
        public float maximumSize { get; set; }

        /// <summary>
        /// Locates the selection in world space.
        /// </summary>
        public Vector3 center { get; set; }

        /// <summary>
        /// Defines the selection's framing radius, or zero when unavailable.
        /// </summary>
        public float radius { get; set; }

        /// <summary>
        /// Transforms world positions into the rendered camera space.
        /// </summary>
        public Matrix? view { get; set; }

        /// <summary>
        /// Maps the captured camera space to the viewport.
        /// </summary>
        public Matrix? projection { get; set; }

        /// <summary>
        /// Distinguishes parallel projection from perspective.
        /// </summary>
        public bool orthographic { get; set; }

        /// <summary>
        /// Constrains dragging to the contributor's editing plane.
        /// </summary>
        public EditorViewportManipulationPlane plane { get; set; }

        /// <summary>
        /// Stores ordered hits, or null if the contributor cannot provide a complete hit sample.
        /// </summary>
        public Hit[]? regions { get; set; }

        /// <summary>
        /// Associates world positions with selectable object icons.
        /// </summary>
        public Icon[] icons { get; set; } = [];

        /// <summary>
        /// Contains the gizmo segments collected for this capture.
        /// </summary>
        public EditorGizmoLine[] lines { get; set; } = [];

        /// <summary>
        /// Describes a failed rendering operation without retaining the worker exception.
        /// </summary>
        public string? error { get; set; }
    }

    private sealed record Icon(
        Guid owner,
        Vector3 position,
        string id
    );

    private sealed record Hit(
        Guid id,
        float left,
        float top,
        float right,
        float bottom,
        Vector2 origin,
        Vector2 horizontal,
        Vector2 vertical
    );
}
