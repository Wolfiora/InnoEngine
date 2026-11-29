using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Automation;

namespace Inno.Editor.Hosting;

internal sealed class EditorCliMessageReader(TextReader input)
{
    private readonly char[] m_buffer = new char[4096];
    private int m_offset;
    private int m_count;

    internal async Task<string?> ReadAsync(CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        while (true)
        {
            if (m_offset == m_count)
            {
                m_count = await input.ReadAsync(m_buffer.AsMemory(), cancellationToken);
                m_offset = 0;
                if (m_count == 0)
                {
                    return line.Length == 0 ? null : line.ToString().TrimEnd('\r');
                }
            }
            int newline = Array.IndexOf(m_buffer, '\n', m_offset, m_count - m_offset);
            int end = newline < 0 ? m_count : newline;
            int length = end - m_offset;
            if (line.Length + length > EditorAutomationProtocol.C_MAX_MESSAGE_BYTES)
            {
                throw new InvalidDataException("The input message exceeds the protocol size limit.");
            }
            line.Append(m_buffer, m_offset, length);
            m_offset = end;
            if (newline >= 0)
            {
                m_offset++;
                return line.ToString().TrimEnd('\r');
            }
        }
    }
}
