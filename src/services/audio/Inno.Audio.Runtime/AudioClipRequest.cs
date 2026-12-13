using System;
using Inno.Assets;
using Inno.Core.Execution;

namespace Inno.Audio.Runtime;

internal sealed class AudioClipRequest : IDisposable
{
    private readonly string? m_failure;
    private ArtifactLease? m_artifact;

    internal AudioClipRequest(
        AudioClipAsset clip,
        IAssetArtifactLookup artifacts
    ) {
        this.persistentID = clip.identity.persistentID;
        this.contentVersion = clip.contentVersion;
        this.assetPath = clip.assetPath;
        this.metadata = clip.metadata;
        try
        {
            if (clip.isMissing || metadata is null)
            {
                throw new InvalidOperationException("The audio clip or its imported metadata is missing.");
            }
            m_artifact = artifacts.AcquireArtifact(persistentID, "audio-data");
        }
        catch (Exception pendingRetirement) when (new RetirementFailure(pendingRetirement).FindPending() is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            m_failure = exception.Message;
        }
    }

    /// <summary>
    /// Releases an artifact that was not transferred into the native clip cache.
    /// </summary>
    public void Dispose()
    {
        m_artifact?.Dispose();
        m_artifact = null;
    }

    internal Guid persistentID { get; }
    internal long contentVersion { get; }
    internal AssetPath assetPath { get; }
    internal AudioClipMetadata? metadata { get; }

    internal AssetArtifactInfo artifact
        => m_artifact?.info
           ?? throw new InvalidOperationException(m_failure ?? "The clip artifact was transferred or released.");

    internal IAudioClipSource source
        => new ArtifactAudioClipSource(
            m_artifact
            ?? throw new InvalidOperationException(m_failure ?? "The clip artifact was transferred or released.")
        );

    internal ArtifactLease TakeArtifact()
    {
        _ = artifact;
        ArtifactLease result = m_artifact!;
        m_artifact = null;
        return result;
    }
}
