namespace Inno.Input.Runtime;

/// <summary>
/// Processes one normalized scalar in a binding, independently of platform input and gameplay time.
/// </summary>
/// <param name="value">
/// The nonzero scalar after dead-zone rescaling. A processor is never asked to activate an idle control.
/// </param>
/// <param name="configuration">
/// The binding's neutral authored configuration.
/// </param>
/// <returns>
/// A finite scalar, clamped to [-1, 1] before combination.
/// </returns>
/// <remarks>
/// Runs synchronously on the owning runtime thread. The result must depend only on the two arguments.
/// A failed invocation leaves the affected binding idle for the rest of the frame and reports a diagnostic.
/// </remarks>
public delegate float InputBindingProcessor(
    float value,
    string configuration
);
