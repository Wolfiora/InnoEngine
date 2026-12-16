using System;
using Inno.Core.Input;

namespace Inno.Input.Runtime;

public sealed partial class InputModule : ITextInputService
{
    /// <inheritdoc/>
    public TextInputSession BeginTextInput(TextInputArea area)
    {
        ArgumentNullException.ThrowIfNull(area);
        EnsureInputThread();
        if (!m_accepting) throw new InvalidOperationException("The input session is retiring.");
        if (m_textRequest is not null)
        {
            throw new InvalidOperationException("The input session already owns a text-entry request.");
        }
        var request = new TextRequest(this);
        m_identities.Register(request);
        try
        {
            m_host.SetTextInput(this, new TextInputRequest(request.identity.runtimeIdentity!.Value, area));
            m_textRequest = request;
            return request;
        }
        catch
        {
            m_identities.Unregister(request);
            throw;
        }
    }

    private sealed class TextRequest(InputModule owner) : TextInputSession
    {
        private InputModule? m_owner = owner;

        /// <inheritdoc/>
        public override void Update(TextInputArea area)
        {
            ArgumentNullException.ThrowIfNull(area);
            InputModule owner = m_owner ?? throw new ObjectDisposedException(nameof(TextInputSession));
            owner.EnsureInputThread();
            owner.m_host.SetTextInput(owner, new TextInputRequest(identity.runtimeIdentity!.Value, area));
        }

        /// <inheritdoc/>
        public override void Dispose()
        {
            InputModule? owner = m_owner;
            if (owner is null) return;
            owner.EnsureInputThread();
            owner.m_host.SetTextInput(owner, null);
            owner.m_textRequest = null;
            m_owner = null;
            owner.m_identities.Unregister(this);
        }
    }
}
