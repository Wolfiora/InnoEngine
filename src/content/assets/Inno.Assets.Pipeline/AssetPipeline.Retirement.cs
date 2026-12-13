using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

public sealed partial class AssetPipeline
{
    /// <summary>
    /// Releases watchers, catalog participants, canonical objects, and rebuildable staging state.
    /// </summary>
    public void Dispose()
    {
        lock (m_lifecycleLock)
        {
            ShutdownLocked();
        }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Collects assets that have no external managed references.
    /// </summary>
    /// <returns>
    /// The number of released canonical assets.
    /// </returns>
    public int UnloadUnusedAssets() => GetLoader().UnloadUnusedAssets();

    private void PruneRetiredObservers()
    {
        RemoveRetiredObservers(m_changed, observer => changed -= observer);
        RemoveRetiredObservers(m_assetReloaded, observer => assetReloaded -= observer);
        RemoveRetiredObservers(m_sourceMountsChanged, observer => sourceMountsChanged -= observer);
    }

    private void RemoveRetiredObservers<THandler>(
        THandler? handlers,
        Action<THandler> remove
    ) where THandler : Delegate
    {
        if (handlers is null)
        {
            return;
        }
        foreach (Delegate observer in handlers.GetInvocationList())
        {
            if (!IsRetiredCollectibleObserver(observer))
            {
                continue;
            }
            remove((THandler)observer);
        }
    }

    private bool IsRetiredCollectibleObserver(Delegate observer)
    {
        Type? declaringType = observer.Method.DeclaringType;
        Type? targetType = observer.Target?.GetType();
        return IsRetiredCollectibleType(declaringType)
               || IsRetiredCollectibleType(targetType);
    }

    private bool IsRetiredCollectibleType(Type? type)
    {
        if (type is null
            || !type.Assembly.IsCollectible
        ) {
            return false;
        }
        return !m_types.TryGetTypeRef(type, out _);
    }

    private void ShutdownLocked()
    {
        m_generations.EnsureRetirementSafe();
        m_sampleImport?.Rollback();
        m_sourceMountCandidate?.Rollback();
        if (m_shutdown is null)
        {
            m_shutdownBarrier = new RetirementBarrier("Asset Pipeline shutdown");
            m_shutdown = new LifetimeScope();
            m_changed = null;
            m_assetReloaded = null;
            m_sourceMountsChanged = null;
            if (m_loader is not null)
            {
                m_loader.assetReloaded -= OnAssetReloaded;
                m_shutdown.Own(m_loader);
            }
            if (m_fileSystem is not null)
            {
                m_shutdown.Own(m_fileSystem);
            }
            if (m_catalogParticipantRegistration is not null)
            {
                m_shutdown.Own(m_catalogParticipantRegistration);
            }
            if (m_failedPreparation is not null)
            {
                m_shutdown.Own(m_failedPreparation);
            }
        }
        try
        {
            Retire(m_shutdown, m_shutdownBarrier!);
        }
        catch (Exception pendingRetirement) when (new RetirementFailure(pendingRetirement).FindPending() is not null)
        {
            throw;
        }
        catch
        {
            FinishShutdown();
            throw;
        }
        FinishShutdown();
    }

    private void FinishShutdown()
    {
        m_catalogParticipantRegistration = null;
        m_failedPreparation = null;
        m_diagnostics.ResolveSourceDatabase();
        m_fileSystem = null;
        m_loader = null;
        assetRoot = string.Empty;
        libraryRoot = string.Empty;
        artifactRoot = string.Empty;
        sourceMounts = [];
        m_ownerThreadID = 0;
        m_revision = 0;
        m_reconcileSampleImport = false;
        m_cacheOptions = default;
        m_options = default;
        m_lastArtifactCollectionTimestamp = 0;
        isInitialized = false;
    }
}
