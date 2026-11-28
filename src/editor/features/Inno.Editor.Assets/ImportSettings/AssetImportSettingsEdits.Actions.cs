using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

public sealed partial class AssetImportSettingsEdits
{
    /// <summary>
    /// Copies detached importer properties without modifying a source, importing or recording History.
    /// </summary>
    /// <param name="settings">
    /// Current-generation detached settings. The returned request retains only neutral bytes and identities.
    /// </param>
    /// <param name="expectedFingerprint">
    /// Sidecar fingerprint observed before the caller began editing; intervening changes reject execution.
    /// </param>
    /// <returns>
    /// A caller-owned argument for AssetActionIDs.C_IMPORT_SETTINGS, with an explicit asset entry target.
    /// </returns>
    public AssetImportSettingsRequest CaptureRequest(
        ISerializable settings,
        string expectedFingerprint
    ) {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(expectedFingerprint);
        return new AssetImportSettingsRequest
        {
            typeID = m_types.GetTypeRef(settings.GetType()).stableID,
            fingerprint = expectedFingerprint,
            data = Capture(settings)
        };
    }

    internal EditorActionState QueryRequest(
        AssetFileEntry entry,
        AssetImportSettingsRequest request
    ) {
        if (entry.isReadOnly || request.data is null || request.data.Length == 0 || request.fingerprint is null)
        {
            return new EditorActionState(
                true,
                false,
                unavailableReason: "Import settings require a writable source and encoded properties."
            );
        }
        AssetImportSettingsSnapshot current = m_assets.GetImportSettings(entry.assetPath);
        return current.value is not null && m_types.GetTypeRef(current.value.GetType()).stableID == request.typeID
               ? EditorActionState.enabled
               : new EditorActionState(true, false, unavailableReason: "The importer settings type is unavailable or has changed.");
    }

    internal EditorActionResult ApplyRequest(EditorActionContext<AssetFileEntry, AssetImportSettingsRequest> action)
    {
        AssetImportSettingsRequest request = action.argument;
        action.cancellationToken.ThrowIfCancellationRequested();
        AssetImportSettingsSnapshot current = m_assets.GetImportSettings(action.target.assetPath);
        if (current.fingerprint != request.fingerprint)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Import settings changed externally. Reload before applying.");
        }
        ISerializable candidate = current.value!;
        m_serialization.Decode(request.data, reader =>
        {
            reader.RestoreProperties(candidate);
            return true;
        }, AssetSerializationContext.Create(m_assets));
        action.cancellationToken.ThrowIfCancellationRequested();
        bool imported = Apply(action.target.assetPath, candidate, request.fingerprint);
        return EditorActionResult.SuccessWithValues(
            new Dictionary<string, string> { ["imported"] = imported ? "true" : "false" },
            EditorObjectReference.Capture(action.target)
        );
    }
}
