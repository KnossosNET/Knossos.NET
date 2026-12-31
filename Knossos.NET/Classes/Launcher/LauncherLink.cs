using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Knossos.NET.Classes.Fso;

namespace Knossos.NET.Classes.Launcher;

internal enum LauncherLinkAction
{
    Focus, Information, Versions, Dlc, Options, Files, IngameSettings, TouchUi, Install, Play, ConfigurePxo
}

/// <summary>
/// A validated request from an external application. Keep parsing free of side effects
/// so native entry points and the instance pipe can use the same validation.
/// </summary>
internal sealed class LauncherLink
{
    internal const string Scheme = "fso";
    internal const int MaxLength = 512;
    private const string Prefix = Scheme + "://";

    // To add a link, name the action here, give it a handler in LauncherLinkHandler,
    // and declare any action-specific query parameters in TryParse. Android registers
    // the scheme and uses this same allowlist. Keep README and the link checks in sync.
    private static readonly Dictionary<string, LauncherLinkAction> actions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["focus"] = LauncherLinkAction.Focus,
        ["open"] = LauncherLinkAction.Information,
        ["information"] = LauncherLinkAction.Information,
        ["versions"] = LauncherLinkAction.Versions,
        ["versions-and-packages"] = LauncherLinkAction.Versions,
        ["dlc"] = LauncherLinkAction.Dlc,
        ["options"] = LauncherLinkAction.Options,
        ["launch-options"] = LauncherLinkAction.Options,
        ["settings"] = LauncherLinkAction.Options,
        ["files"] = LauncherLinkAction.Files,
        ["local-files"] = LauncherLinkAction.Files,
        ["ingame-settings"] = LauncherLinkAction.IngameSettings,
        ["touch-ui"] = LauncherLinkAction.TouchUi,
        ["install"] = LauncherLinkAction.Install,
        ["play"] = LauncherLinkAction.Play,
        ["config"] = LauncherLinkAction.ConfigurePxo,
    };

    private static readonly Dictionary<string, FsoExecType> executableTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["release"] = FsoExecType.Release,
        ["default"] = FsoExecType.Release,
        ["debug"] = FsoExecType.Debug,
        ["fred2"] = FsoExecType.Fred2,
        ["fred2debug"] = FsoExecType.Fred2Debug,
        ["qtfred"] = FsoExecType.QtFred,
        ["qtfreddebug"] = FsoExecType.QtFredDebug,
    };

    private LauncherLink(LauncherLinkAction action) => Action = action;

    internal LauncherLinkAction Action { get; }
    internal string? Id { get; private init; }
    internal string? Version { get; private init; }
    internal string? EngineId { get; private init; }
    internal string? EngineVersion { get; private init; }
    internal FsoExecType EngineType { get; private init; } = FsoExecType.Release;
    internal string? PxoLogin { get; private init; }
    internal string? PxoPassword { get; private init; }

    internal static bool TryParse(string? text, [NotNullWhen(true)] out LauncherLink? link)
    {
        link = null;
        if (text == null || text.Length > MaxLength || !text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            || text.Any(c => c <= ' ' || c >= 127 || c is '#' or '"' or '\\'))
            return false;

        // Split before decoding. Encoded separators must stay inside their original field.
        var uri = text[Prefix.Length..].Split('?', 2);
        var path = uri[0];
        if (path.EndsWith('/')) path = path[..^1];
        var route = path.Split('/', 2);
        if (!actions.TryGetValue(route[0], out var action)) return false;
        if (action == LauncherLinkAction.Focus)
        {
            if (route.Length != 1 || uri.Length != 1) return false;
            link = new LauncherLink(action);
            return true;
        }

        if (route.Length != 2 || !TryDecode(route[1], out var id) || !IsId(id)) return false;
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (uri.Length == 2 && !TryReadQuery(uri[1], parameters)) return false;

        if (action == LauncherLinkAction.ConfigurePxo)
        {
            if (!id.Equals("pxo", StringComparison.OrdinalIgnoreCase) || parameters.Count != 2
                || !parameters.TryGetValue("login", out var login) || !parameters.TryGetValue("password", out var password))
                return false;
            // Credentials have no part in logging, notifications, or display until approved.
            link = new LauncherLink(action) { PxoLogin = login, PxoPassword = password };
            return true;
        }

        parameters.Remove("version", out var version);
        if (version != null && !IsVersion(version)) return false;

        string? engine = null;
        string? engineVersion = null;
        var engineType = FsoExecType.Release;
        if (action == LauncherLinkAction.Play)
        {
            if (parameters.Remove("engine", out engine) && !IsId(engine)) return false;
            if (parameters.Remove("engineversion", out engineVersion) && !IsVersion(engineVersion)) return false;
            if (parameters.Remove("enginetype", out var type) && !executableTypes.TryGetValue(type, out engineType)) return false;
            if (engineVersion != null) engine ??= "FSO";
        }

        if (parameters.Count != 0) return false;
        link = new LauncherLink(action)
        {
            Id = id, Version = version, EngineId = engine, EngineVersion = engineVersion, EngineType = engineType
        };
        return true;
    }

    private static bool TryReadQuery(string query, Dictionary<string, string> parameters)
    {
        foreach (var entry in query.Split('&'))
        {
            var pair = entry.Split('=', 2);
            if (pair.Length != 2 || !TryDecode(pair[0], out var name) || !TryDecode(pair[1], out var value)
                || !parameters.TryAdd(name, value))
                return false;
        }
        return true;
    }

    private static bool TryDecode(string text, out string value)
    {
        value = string.Empty;
        for (var i = text.IndexOf('%'); i >= 0; i = text.IndexOf('%', i + 3))
        {
            if (i + 2 >= text.Length || !Uri.IsHexDigit(text[i + 1]) || !Uri.IsHexDigit(text[i + 2]))
                return false;
        }
        value = Uri.UnescapeDataString(text);
        return !value.Any(char.IsControl);
    }

    private static bool IsId(string value) =>
        value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static bool IsVersion(string value) =>
        value.Length > 0 && value is not ("." or "..") && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '+');
}
