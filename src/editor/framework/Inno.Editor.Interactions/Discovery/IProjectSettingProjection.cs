using System;
using System.Collections.Generic;
using Inno.Extensibility.Reload;

namespace Inno.Editor.Interactions;

/// <summary>
/// Projects isolated setting editors into the project settings catalog for one generation.
/// </summary>
public interface IProjectSettingProjection
{
    /// <summary>
    /// Prepares detached settings descriptions without loading the implementation types.
    /// </summary>
    /// <param name="settings">
    /// Protocol names, type identities, default property bytes and ordered section paths.
    /// </param>
    /// <returns>
    /// A settings update participating in the same activation as the authoring worker.
    /// </returns>
    IGenerationChange Prepare(IReadOnlyList<(string id, Guid typeID, byte[] defaults, string[] sections)> settings);
}
