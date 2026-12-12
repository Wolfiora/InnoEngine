using System;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Engine.Default;

internal static class InputSubsystem
{
    internal static RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => RuntimeSubsystemBinding.For(owner =>
        {
            InputActionProfile? profile = context.inputProfile?.Invoke();
            if (profile is { isMissing: true })
            {
                throw new InvalidOperationException($"The project's input action profile '{profile.assetPath}' is missing.");
            }
            var runtime = new InputRuntime(context.inputSource.CreateBackend(), owner.identities, owner.events);
            try
            {
                runtime.SetActionProfile(profile);
                return runtime;
            }
            catch
            {
                runtime.Dispose();
                throw;
            }
        });
}
