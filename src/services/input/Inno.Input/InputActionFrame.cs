using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Input;

/// <summary>
/// Freezes the evaluated action values and ordered activation edges for one runtime frame.
/// </summary>
public sealed class InputActionFrame
{
    private readonly FrozenDictionary<string, InputActionState> m_actions;

    /// <summary>
    /// Copies a complete action evaluation for publication.
    /// </summary>
    /// <param name="frameIndex">
    /// The runtime frame that supplied the input.
    /// </param>
    /// <param name="actions">
    /// Unique action states keyed by stable action ID.
    /// </param>
    /// <param name="edges">
    /// Activation changes in evaluation order.
    /// </param>
    /// <param name="diagnostics">
    /// Input profile diagnostics from the evaluation.
    /// </param>
    /// <exception cref="ArgumentException">
    /// An action ID appears more than once.
    /// </exception>
    public InputActionFrame(
        long frameIndex,
        IEnumerable<KeyValuePair<string, InputActionState>> actions,
        IEnumerable<InputActionEdge> edges,
        IEnumerable<string> diagnostics
    ) {
        this.frameIndex = frameIndex;
        m_actions = actions.ToFrozenDictionary(StringComparer.Ordinal);
        this.edges = Array.AsReadOnly(edges.ToArray());
        this.diagnostics = Array.AsReadOnly(diagnostics.ToArray());
    }

    /// <summary>
    /// Gets the initial frame published before the first action evaluation.
    /// </summary>
    public static InputActionFrame empty { get; } = new(0, [], [], []);

    /// <summary>
    /// Gets the index of the raw input frame used for evaluation.
    /// </summary>
    public long frameIndex { get; }

    /// <summary>
    /// Gets the action values keyed by their stable profile IDs.
    /// </summary>
    public IReadOnlyDictionary<string, InputActionState> actions => m_actions;

    /// <summary>
    /// Gets the ordered activation changes, including multiple edges for the same action.
    /// </summary>
    public IReadOnlyList<InputActionEdge> edges { get; }

    /// <summary>
    /// Gets diagnostics for bindings whose control or processor could not be resolved.
    /// </summary>
    public IReadOnlyList<string> diagnostics { get; }

    /// <summary>
    /// Reads the named action from this immutable frame.
    /// </summary>
    /// <param name="actionID">
    /// The case-sensitive ID declared in the active profile.
    /// </param>
    /// <param name="state">
    /// The action state, or the default value if the action is unavailable.
    /// </param>
    /// <returns>
    /// Whether the active profile declared the action, including actions in disabled maps.
    /// </returns>
    public bool TryGetAction(
        string actionID,
        out InputActionState state
    ) => m_actions.TryGetValue(actionID, out state);
}
