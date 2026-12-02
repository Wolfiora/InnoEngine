using System;
using System.Collections.Generic;
using System.IO;

namespace Inno.Editor.Automation;

internal sealed record EditorCliOptions(
    string command,
    string discovery,
    Guid sessionID,
    string? file,
    bool mcp,
    TimeSpan timeout
) {
    internal static EditorCliOptions Parse(string[] arguments)
    {
        if (arguments.Length == 0)
        {
            throw new ArgumentException("Use sessions list or attach --session <id> (--file <path> | --stdio | --mcp).");
        }
        string command = arguments[0];
        int start = 1;
        if (command == "sessions" && arguments.Length > 1 && arguments[1] == "list")
        {
            start = 2;
        }
        else if (command != "attach")
        {
            throw new ArgumentException("The command must be sessions list or attach.");
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        bool stdio = false;
        bool mcp = false;
        for (int index = start; index < arguments.Length; index++)
        {
            string option = arguments[index];
            if (option == "--stdio" && !stdio)
            {
                stdio = true;
                continue;
            }
            if (option == "--mcp" && !mcp)
            {
                mcp = true;
                continue;
            }
            if (option is not "--session" and not "--file" and not "--discovery" and not "--timeout-seconds"
                || ++index >= arguments.Length || !values.TryAdd(option, arguments[index])
            ) {
                throw new ArgumentException($"Unknown, repeated or incomplete option '{option}'.");
            }
        }
        string? file = values.GetValueOrDefault("--file");
        Guid session = Guid.Empty;
        if (command == "attach" && (!Guid.TryParse(values.GetValueOrDefault("--session"), out session)
                                    || session == Guid.Empty
                                    || (stdio ? 1 : 0) + (mcp ? 1 : 0) + (file is null ? 0 : 1) != 1)
            || command == "sessions" && (stdio || mcp || file is not null || values.ContainsKey("--session"))
        ) {
            throw new ArgumentException("Only attach accepts --session and requires exactly one of --file, --stdio or --mcp.");
        }
        int seconds = 300;
        if (values.TryGetValue("--timeout-seconds", out string? timeout)
            && (!int.TryParse(timeout, out seconds) || seconds is < 1 or > 3600)
        ) {
            throw new ArgumentException("--timeout-seconds must be an integer from 1 through 3600.");
        }
        return new EditorCliOptions(
            command,
            Path.GetFullPath(values.GetValueOrDefault("--discovery", EditorAutomationSessions.defaultDirectory)),
            session,
            file is null ? null : Path.GetFullPath(file),
            mcp,
            TimeSpan.FromSeconds(seconds)
        );
    }
}
