using System;
using System.Threading;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Interactions.Tests;

[StableTypeID("9746f7aa-8f18-4d7a-818c-bd921f268975")]
internal sealed class RejectedHistoryComponent : GameBehavior
{
    private static readonly AsyncLocal<Rejection?> REJECTION = new();

    private int m_value;

    [SerializableProperty]
    public int value
    {
        get => m_value;
        set
        {
            if (REJECTION.Value is not null && value == 42)
            {
                throw new InvalidOperationException("The current extension rejects this value.");
            }
            m_value = value;
        }
    }

    internal sealed class Rejection : IDisposable
    {
        internal Rejection()
        {
            REJECTION.Value = this;
        }

        /// <inheritdoc/>
        public void Dispose() => REJECTION.Value = null;
    }
}
