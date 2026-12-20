using Knossos.NET.Classes.Mods;
using System;
using System.Linq;

namespace Knossos.NET.Classes.Fso
{
    internal readonly record struct BuildPlatform(FsoExecEnvironment OS, FsoExecArch Architecture)
    {
        internal static BuildPlatform? Parse(string? environment)
        {
            if (string.IsNullOrWhiteSpace(environment)) return null;
            var terms = environment.ToLowerInvariant()
                .Split(new[] { "&&", "||", "(", ")" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var os = terms.Select(term => term switch
            {
                "windows" => FsoExecEnvironment.Windows,
                "linux" => FsoExecEnvironment.Linux,
                "macos" or "macosx" => FsoExecEnvironment.MacOSX,
                "android" => FsoExecEnvironment.Android,
                _ => FsoExecEnvironment.Unknown
            }).Where(value => value != FsoExecEnvironment.Unknown).Distinct().ToArray();
            var architectures = terms.Where(term => term is "x86" or "x64" or "x86_64" or "arm32" or "arm64" or "riscv32" or "riscv64")
                .Select(term => term == "x64" ? "x86_64" : term).Distinct().ToArray();
            if (os.Length != 1 || architectures.Length != 1 || environment.Contains('!')) return null;
            var architecture = FsoBuild.GetExecArch(FsoBuild.FillProperties(environment));
            return new BuildPlatform(os[0], architecture);
        }

        internal bool IsNative => (OS switch
        {
            FsoExecEnvironment.Windows => KnUtils.IsWindows,
            FsoExecEnvironment.Linux => KnUtils.IsLinux,
            FsoExecEnvironment.MacOSX => KnUtils.IsMacOS,
            FsoExecEnvironment.Android => KnUtils.IsAndroid,
            _ => false
        }) && Architecture != FsoExecArch.other && FsoBuild.DetermineScoreFromArch(Architecture) > 0;

        internal bool CanUseWine => KnUtils.IsLinux && OS == FsoExecEnvironment.Windows &&
            Architecture is not FsoExecArch.other && FsoBuild.DetermineScoreFromArch(Architecture) > 0;

        internal static bool IsWinePackage(ModPackage package) =>
            Parse(package.environment) is { CanUseWine: true } &&
            package.executables?.Any(exe => FsoBuild.GetExecType(exe.label) is FsoExecType.Fred2 or FsoExecType.Fred2Debug) == true;

        internal static bool CanInstallPackage(ModPackage package) =>
            FsoBuild.IsEnviromentStringValidInstall(package.environment) || IsWinePackage(package);

        public override string ToString()
        {
            var os = OS == FsoExecEnvironment.MacOSX ? "macOS" : OS.ToString();
            var architecture = Architecture switch
            {
                FsoExecArch.x86 => "x86",
                FsoExecArch.x64 => "x64",
                FsoExecArch.x86_avx => "x86 AVX",
                FsoExecArch.x64_avx => "x64 AVX",
                FsoExecArch.x86_avx2 => "x86 AVX2",
                FsoExecArch.x64_avx2 => "x64 AVX2",
                FsoExecArch.other => "Unknown architecture",
                _ => Architecture.ToString().ToUpperInvariant()
            };
            return $"{os} {architecture}";
        }
    }
}
