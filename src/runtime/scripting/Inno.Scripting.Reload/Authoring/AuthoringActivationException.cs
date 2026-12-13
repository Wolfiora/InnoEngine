using System;

namespace Inno.Scripting.Reload;

internal sealed class AuthoringActivationException(AuthoringFailure failure) : InvalidOperationException(failure.message)
{
    internal AuthoringFailure failure { get; } = failure;
}
