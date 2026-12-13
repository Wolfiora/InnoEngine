using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Inno.Core.Jobs;
using Inno.Editor.Settings;
using Inno.Editor.SettingsEditing;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaSettingsWindow
{
    private Control? CreateEditorField(SettingsField field)
    {
        if (field.editor is not { } definition)
        {
            return null;
        }
        EditorSettingObject value = m_session.GetValue(definition);
        Control? control = definition switch
        {
            JobBudgetSetting budget => CreateJobBudgetField(field, budget, value),
            VerticalSyncSetting => Check(VerticalSyncSetting.Get(value), enabled =>
            {
                VerticalSyncSetting.Set(value, enabled);
                m_session.UpdateDirty(field);
            }),
            ClearConsoleOnPlaySetting => Check(ClearConsoleOnPlaySetting.Get(value), enabled =>
            {
                ClearConsoleOnPlaySetting.Set(value, enabled);
                m_session.UpdateDirty(field);
            }),
            MaximumFrameRateSetting => CreateIntegerField(
                field,
                MaximumFrameRateSetting.Get(value),
                MaximumFrameRateSetting.LIMIT,
                rate => MaximumFrameRateSetting.Set(value, rate)
            ),
            CodeAnalysisDelaySetting => CreateIntegerField(
                field,
                CodeAnalysisDelaySetting.Get(value),
                CodeAnalysisDelaySetting.LIMIT,
                milliseconds => CodeAnalysisDelaySetting.Set(value, milliseconds)
            ),
            _ => null
        };
        if (control is not null)
        {
            AutomationProperties.SetName(control, field.label);
        }
        return control;
    }

    private StackPanel CreateJobBudgetField(
        SettingsField field,
        JobBudgetSetting budget,
        EditorSettingObject value
    ) {
        (JobBudgetMode mode, int limit) = budget.Get(value);
        JobResourceManager jobs = JobResourceManager.instance;
        int capacity = jobs.maximumComputeCapacity;
        var effective = new TextBlock { Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap };
        NumericUpDown custom = AvaloniaFormFields.PositiveInt(Math.Min(limit, capacity), count =>
        {
            limit = count;
            UpdateDraft();
        });
        custom.Maximum = capacity;
        custom.IsVisible = mode == JobBudgetMode.Custom;
        AutomationProperties.SetName(custom, "Custom compute limit");
        ComboBox policy = AvaloniaFormFields.Select(
            Enum.GetValues<JobBudgetMode>(),
            mode,
            static choice => choice == JobBudgetMode.EnergySaving ? "Energy saving" : choice.ToString(),
            choice =>
            {
                mode = choice;
                custom.IsVisible = mode == JobBudgetMode.Custom;
                UpdateDraft();
            }
        );
        AutomationProperties.SetName(policy, field.label);
        Refresh();
        return new StackPanel { Spacing = 4, Children = { policy, custom, effective } };

        void UpdateDraft()
        {
            budget.Set(value, mode, limit);
            m_session.UpdateDirty(field);
            Refresh();
            UpdateButtons();
        }

        void Refresh()
        {
            int slots = budget.Resolve(value, jobs.automaticComputeCapacity, capacity);
            effective.Text = $"Compute slots after Apply: {slots} of {capacity}";
        }
    }

    private NumericUpDown CreateIntegerField(
        SettingsField field,
        int value,
        int maximum,
        Action<int> update
    ) {
        var control = new NumericUpDown
        {
            Minimum = 0,
            Maximum = maximum,
            Value = value,
            Increment = 1,
            FormatString = "0"
        };
        control.ValueChanged += (
            _,
            args
        ) =>
        {
            if (args.NewValue is decimal current)
            {
                update((int)current);
                m_session.UpdateDirty(field);
                UpdateButtons();
            }
        };
        return control;
    }
}
