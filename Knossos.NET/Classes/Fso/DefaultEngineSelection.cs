using System.IO;

namespace Knossos.NET.Classes.Fso;

public sealed record DefaultEngineSelection(string? Id, string? Version, string? Executable)
{
    internal static DefaultEngineSelection FromBuild(FsoBuild build) => build.directExec is { } path
        ? new(null, null, path) : new(build.id, build.version, null);

    internal bool Matches(FsoBuild build) => Executable != null || build.directExec != null
        ? Knossos.LibraryPathComparer.Equals(Executable, build.directExec)
        : Id == build.id && Version == build.version;

    internal string DisplayName => Executable ?? $"{Id} {Version}";

    internal FsoBuild? Resolve()
    {
        if (Executable is { } path)
            return Path.IsPathFullyQualified(path) && File.Exists(path) ? new FsoBuild(path) : null;
        return Id != null && Version != null ? Knossos.GetInstalledBuild(Id, Version) : null;
    }
}
