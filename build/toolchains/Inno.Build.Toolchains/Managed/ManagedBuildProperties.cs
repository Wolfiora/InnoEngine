using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Inno.Build.Toolchains;

/// <summary>
/// Collects declared MSBuild inputs for a single evaluation. The caller retains the
/// original properties for execution and separately verifies imports and evaluated items.
/// </summary>
public sealed class ManagedBuildProperties
{
    private static readonly Regex REFERENCES = new(
        """\$\(\s*([\w.-]+)|%([\w.-]+)%|CompilerVisibleProperty\s+Include\s*=\s*["']([\w.-]+)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    // These inputs can be consumed directly by the SDK, restore or compiler without
    // a property expansion in a project. The SDK and Native selection already identify
    // the actual tools. Search paths matter here only when a declaration reads them.
    private readonly HashSet<string> m_names = new(StringComparer.OrdinalIgnoreCase)
    {
        "Configuration", "Platform", "TargetFramework", "RuntimeIdentifier", "ArtifactsPath",
        "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "MSBuildExtensionsPath", "MSBuildExtensionsPath32",
        "MSBuildExtensionsPath64", "DOTNET_ROOT", "DOTNET_HOST_PATH", "DOTNET_CLI_HOME",
        "DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR", "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR",
        "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER", "NUGET_PACKAGES", "NUGET_FALLBACK_PACKAGES",
        "NUGET_COMMON_APPLICATION_DATA", "RestoreConfigFile", "USERPROFILE", "HOME", "APPDATA",
        "LOCALAPPDATA", "SOURCE_DATE_EPOCH"
    };

    private readonly HashSet<string> m_tasks = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly string m_sdk;
    private bool m_dynamic;

    /// <summary>
    /// Uses the selected SDK's own task declarations as the built-in tool contract.
    /// </summary>
    /// <param name="sdkDirectory">
    /// Absolute tools directory of the SDK evaluating these projects.
    /// </param>
    public ManagedBuildProperties(string sdkDirectory)
    {
        m_sdk = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sdkDirectory)) + Path.DirectorySeparatorChar;
    }

    /// <summary>
    /// Registers the direct environment reads of a reviewed task or command.
    /// </summary>
    /// <param name="declaration">
    /// Absolute path to the reviewed project or import.
    /// </param>
    /// <param name="taskName">
    /// Registered task name, or Exec followed by a slash and its declaring target name.
    /// </param>
    /// <param name="environment">
    /// Semicolon-separated literal variable names. An empty list declares no additional reads.
    /// </param>
    public void Declare(
        string declaration,
        string taskName,
        string environment
    ) {
        m_tasks.Add(Path.GetFullPath(declaration) + "/" + taskName);
        foreach (string name in environment.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            m_names.Add(name);
        }
    }

    /// <summary>
    /// Includes conditional reads as well as active reads. An absent variable can
    /// enable a new import on the next invocation.
    /// </summary>
    /// <param name="path">
    /// The project, import or configuration declaration.
    /// </param>
    public void Include(string path)
    {
        string text = File.ReadAllText(path);
        if (!path.StartsWith(m_sdk, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            && (text.Contains("UsingTask", StringComparison.OrdinalIgnoreCase)
                || text.Contains("<Exec", StringComparison.OrdinalIgnoreCase))
            && Path.GetExtension(path).ToLowerInvariant() is not (".rsp" or ".config")
        ) {
            CheckTasks(path, text);
        }
        if (text.Contains("&#", StringComparison.Ordinal))
        {
            text = System.Net.WebUtility.HtmlDecode(text);
        }
        if (text.Contains("GetEnvironmentVariable", StringComparison.OrdinalIgnoreCase)
            || text.Contains("ExpandEnvironmentVariables", StringComparison.OrdinalIgnoreCase)
            || text.Contains("$($(", StringComparison.Ordinal)
        ) {
            m_dynamic = true;
        }
        foreach (Match match in REFERENCES.Matches(text))
        {
            string name = match.ValueSpan[0] switch
            {
                '$' => match.Groups[1].Value,
                '%' => match.Groups[2].Value,
                _ => match.Groups[3].Value
            };
            m_names.Add(name);
            int member = name.IndexOf('.');
            if (member > 0)
            {
                m_names.Add(name[..member]);
            }
        }
    }

    /// <summary>
    /// Captures the process inputs read by the selected build declarations.
    /// </summary>
    /// <returns>
    /// An opaque digest with no variable values in diagnostics or receipts.
    /// </returns>
    public string CaptureEnvironment()
    {
        IEnumerable<KeyValuePair<string, string>> environment = Environment.GetEnvironmentVariables()
            .Cast<DictionaryEntry>()
            .Select(static entry => new KeyValuePair<string, string>((string)entry.Key, (string)entry.Value!));
        return Capture(environment);
    }

    /// <summary>
    /// Captures relevant properties in deterministic order, including explicitly empty values.
    /// </summary>
    /// <param name="properties">
    /// The actual properties of one project instance or request.
    /// </param>
    /// <returns>
    /// A length-delimited digest of the selected names and values.
    /// </returns>
    public string Capture(IEnumerable<KeyValuePair<string, string>> properties)
    {
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach ((string name, string value) in properties.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            if (m_dynamic || m_names.Contains(name))
            {
                Append(name);
                Append(value);
            }
        }
        return Convert.ToHexString(digest.GetHashAndReset());

        void Append(string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            digest.AppendData(BitConverter.GetBytes(bytes.Length));
            digest.AppendData(bytes);
        }
    }

    private void CheckTasks(
        string path,
        string text
    ) {
        string prefix = Path.GetFullPath(path) + "/";
        foreach (XElement element in XDocument.Parse(text).Descendants())
        {
            string? declaration = element.Name.LocalName switch
            {
                "UsingTask" => (string?)element.Attribute("TaskName") ?? string.Empty,
                "Exec" => "Exec/" + (string?)element.Parent?.Attribute("Name"),
                _ => null
            };
            if (declaration is not null && !m_tasks.Contains(prefix + declaration))
            {
                // Undeclared third-party code can read any variable or global property.
                m_dynamic = true;
                return;
            }
        }
    }
}
