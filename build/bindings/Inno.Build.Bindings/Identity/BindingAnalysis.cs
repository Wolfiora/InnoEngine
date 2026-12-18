using BGCS.Core.Inputs;

namespace Inno.Build.Bindings;

internal sealed record BindingAnalysis(
    SourceSnapshot snapshot,
    SourceSnapshot? argumentInputs,
    string target
);
