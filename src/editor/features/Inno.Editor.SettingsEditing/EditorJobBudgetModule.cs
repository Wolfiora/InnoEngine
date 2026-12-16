using System;
using Inno.Core.Jobs;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

[EditorModule("editor-job-budget", order = 20)]
internal sealed class EditorJobBudgetModule : EditorModule
{
    private readonly JobBudgetSetting m_budget = new();
    private readonly JobResourceManager m_jobs = JobResourceManager.instance;
    private EditorSettings m_settings = null!;
    private IEditorPlayMode m_playMode = null!;
    private IDisposable? m_settingsSubscription;
    private IDisposable? m_playSubscription;
    private JobComputeStatistics? m_previous;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_settings = context.modules.Get<EditorSettings>();
        m_playMode = context.modules.TryGet(out IEditorPlayMode? mode) ? mode : context.services.Get<IEditorPlayMode>();
        m_previous = m_jobs.GetComputeStatistics();
        m_settingsSubscription = m_settings.ListenChanges(Apply);
        m_playSubscription = m_playMode.ListenStateChanges(_ => Apply(m_settings));
        Apply(m_settings);
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context) => Release();

    /// <inheritdoc/>
    protected override void OnDispose() => Release();

    private void Apply(EditorSettings current)
    {
        int capacity = m_budget.Resolve(
            current.Get(JobBudgetSetting.PATH),
            m_jobs.automaticComputeCapacity,
            m_jobs.maximumComputeCapacity
        );
        m_jobs.ConfigureCompute(capacity, m_playMode.isPlaying);
    }

    private void Release()
    {
        m_playSubscription?.Dispose();
        m_playSubscription = null;
        m_settingsSubscription?.Dispose();
        m_settingsSubscription = null;
        if (m_previous is { } previous)
        {
            m_jobs.ConfigureCompute(previous.capacity, previous.isPlaying);
            m_previous = null;
        }
    }
}
