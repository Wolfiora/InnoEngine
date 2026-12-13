using System;
using System.Collections.Generic;
using Inno.Extensibility.Reload;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Projects authoring declarations into the host settings catalog.
/// </summary>
public interface IEditorSettingProjection
{
    /// <summary>
    /// Prepares settings and checks placement before activation.
    /// </summary>
    /// <param name="settings">
    /// Settings and their resolved engine asset contracts.
    /// </param>
    /// <returns>
    /// A reversible settings catalog update.
    /// </returns>
    IGenerationChange Prepare(IReadOnlyList<(AuthoringSetting declaration, Type asset)> settings);
}
