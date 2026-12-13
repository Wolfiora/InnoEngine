using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;
using Inno.Extensibility.Reload;
using Inno.Scripting.Api;

namespace Inno.Editor.Settings;

public sealed partial class EditorSettings : IEditorSettingProjection
{
    IGenerationChange IEditorSettingProjection.Prepare(IReadOnlyList<(AuthoringSetting declaration, Type asset)> settings)
    {
        var candidate = new Dictionary<string, EditorSetting>(StringComparer.Ordinal);
        foreach ((AuthoringSetting declaration, Type asset) in settings)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(declaration.property);
            var field = new ProjectSetting(declaration, asset);
            field.BindPlacement(declaration.path, 0);
            if (m_catalog.snapshot.byPath.ContainsKey(field.path) || !candidate.TryAdd(field.path, field))
            {
                throw new InvalidOperationException($"Duplicate setting '{field.path}'.");
            }
        }
        return new Change(this, candidate);
    }

    private sealed class Change(
        EditorSettings owner,
        Dictionary<string, EditorSetting> candidate
    ) : IGenerationChange
    {
        private readonly Dictionary<string, EditorSetting> m_previous = owner.m_project;
        private readonly long m_revision = owner.m_projectRevision;

        /// <inheritdoc/>
        public void PrepareForActivation()
        {
            if (owner.m_project != m_previous)
            {
                throw new InvalidOperationException("Settings changed during preparation.");
            }
        }

        /// <inheritdoc/>
        public void Apply()
        {
            owner.m_project = candidate;
            owner.m_projectRevision++;
        }

        /// <inheritdoc/>
        public void Complete() {}

        /// <inheritdoc/>
        public void RollbackStructure()
        {
            owner.m_project = m_previous;
            owner.m_projectRevision = m_revision;
        }

        /// <inheritdoc/>
        public void RestorePreviousState() {}
    }

    private sealed class ProjectSetting(
        AuthoringSetting declaration,
        Type asset
    ) : EditorSetting
    {
        /// <inheritdoc/>
        public override EditorSettingObject defaultValue => new();

        /// <inheritdoc/>
        protected override void BuildContent(
            EditorPanelContent content,
            EditorSettingObject setting
        ) => content.AddAssetReference(
            asset,
            declaration.field.label,
            setting.GetAsString(declaration.property),
            token => setting.SetAsString(declaration.property, token)
        );
    }
}
