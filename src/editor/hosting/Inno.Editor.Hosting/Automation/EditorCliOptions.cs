using System;
using System.Collections.Generic;
using System.IO;
using Inno.Editor.Automation;

namespace Inno.Editor.Hosting;

internal sealed record EditorCliOptions(
    string command,
    string project,
    string dotnet,
    string discovery,
    Guid sessionID,
    string? file,
    bool stdio,
    bool mcp,
    TimeSpan timeout
) {
    internal static EditorCliOptions Parse(string[] arguments)
    {
        if (arguments.Length == 0)
        {
            throw new ArgumentException(
                "Use sessions list, run --project <directory>, or attach --session <id>; select --file, --stdio or --mcp."
            );
        }
        string command = arguments[0];
        int start = 1;
        if (command == "sessions" && arguments.Length > 1 && arguments[1] == "list")
        {
            start = 2;
        }
        else if (command is not "run" and not "attach")
        {
            throw new ArgumentException("The command must be sessions list, run or attach.");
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
            if (option is not "--project" and not "--session" and not "--file" and not "--discovery"
                and not "--dotnet" and not "--timeout-seconds"
                || ++index >= arguments.Length || !values.TryAdd(option, arguments[index])
            ) {
                throw new ArgumentException($"Unknown, repeated or incomplete option '{option}'.");
            }
        }
        string project = values.GetValueOrDefault("--project", string.Empty);
        string? file = values.GetValueOrDefault("--file");
        Guid session = Guid.Empty;
        if (command == "run" && (string.IsNullOrWhiteSpace(project) || values.ContainsKey("--session"))
            || command == "attach" && (!Guid.TryParse(values.GetValueOrDefault("--session"), out session)
                                       || session == Guid.Empty || values.ContainsKey("--project") || values.ContainsKey("--dotnet"))
            || command == "sessions" && (stdio || mcp || file is not null || values.ContainsKey("--project")
                                         || values.ContainsKey("--session") || values.ContainsKey("--dotnet"))
            || command != "sessions" && (stdio ? 1 : 0) + (mcp ? 1 : 0) + (file is null ? 0 : 1) != 1
        ) {
            throw new ArgumentException("Specify exactly the selected command's project/session and one of --file, --stdio or --mcp.");
        }
        int seconds = 300;
        if (values.TryGetValue("--timeout-seconds", out string? timeout)
            && (!int.TryParse(timeout, out seconds) || seconds is < 1 or > 3600)
        ) {
            throw new ArgumentException("--timeout-seconds must be an integer from 1 through 3600.");
        }
        return new EditorCliOptions(
            command,
            command == "run" ? Path.GetFullPath(project) : string.Empty,
            values.GetValueOrDefault("--dotnet", Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet"),
            Path.GetFullPath(values.GetValueOrDefault("--discovery", EditorAutomationSessions.defaultDirectory)),
            session,
            file is null ? null : Path.GetFullPath(file),
            stdio,
            mcp,
            TimeSpan.FromSeconds(seconds)
        );
    }
}
