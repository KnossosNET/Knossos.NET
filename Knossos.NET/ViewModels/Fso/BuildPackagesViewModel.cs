using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Views;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Knossos.NET.ViewModels.Fso
{
    internal partial class BuildPackagesViewModel : ViewModelBase
    {
        private readonly KnossosWindow window;
        private readonly bool isModify;

        internal string Title { get; }
        internal IReadOnlyList<BuildPackageChoice> Packages { get; }
        internal bool Accepted { get; private set; }
        internal bool IsManifestUnavailable { get; }
        internal string ApplyText => isModify ? "Apply changes" : "Install selected packages";

        internal BuildPackagesViewModel(KnossosWindow window, string title, Mod? remote, Mod? local,
            FsoExecType? preferredExecutable = null)
        {
            this.window = window;
            Title = title;
            isModify = local != null;
            IsManifestUnavailable = remote == null;
            var installed = local?.packages.ToDictionary(Key) ?? new();
            var available = remote?.packages ?? new List<ModPackage>();
            var candidates = preferredExecutable is { } type
                ? available.Where(package => SuppliesExecutable(package, type)).ToList()
                : available;
            var best = isModify && preferredExecutable == null ? null : FsoBuild.SelectBestPackage(candidates) ??
                candidates.Where(BuildPlatform.IsWinePackage).MaxBy(FsoBuild.GetPackageScore);

            Packages = installed.Values.Select(package => new BuildPackageChoice(package, true, true))
                .Concat(available.Where(package => !installed.ContainsKey(Key(package)))
                    .Select(package => new BuildPackageChoice(package, false, package == best))).ToArray();
            foreach (var package in Packages)
                package.PropertyChanged += (_, _) => ApplyCommand.NotifyCanExecuteChanged();
        }

        private static (string Name, string? Folder) Key(ModPackage package) => (package.name, package.folder);

        internal static bool SuppliesExecutable(ModPackage package, FsoExecType type) =>
            BuildPlatform.CanInstallPackage(package) &&
            package.executables?.Any(executable => FsoBuild.GetExecType(executable.label) == type) == true;

        internal IReadOnlySet<(string Name, string? Folder)> GetSelectedPackages() =>
            Packages.Where(choice => choice.IsSelected).Select(choice => Key(choice.Package)).ToHashSet();

        internal List<ModPackage> GetChanges() => Packages.Where(choice => choice.IsSelected != choice.WasInstalled)
            .Select(choice =>
            {
                var copy = JsonSerializer.Deserialize<ModPackage>(JsonSerializer.Serialize(choice.Package))!;
                copy.isSelected = choice.IsSelected;
                return copy;
            }).ToList();

        private bool CanApply() => isModify || Packages.Any(choice => choice.IsSelected && choice.CanSelect);

        [RelayCommand(CanExecute = nameof(CanApply))]
        private void Apply()
        {
            Accepted = true;
            window.Close();
        }

        [RelayCommand]
        private void Cancel() => window.Close();
    }

    internal partial class BuildPackageChoice : ViewModelBase
    {
        internal ModPackage Package { get; }
        internal bool WasInstalled { get; }
        internal bool CanSelect { get; }
        internal string Name => Package.name;
        internal string Platform { get; }

        [ObservableProperty] private bool isSelected;

        internal BuildPackageChoice(ModPackage package, bool installed, bool selected)
        {
            Package = package;
            WasInstalled = installed;
            IsSelected = selected;
            CanSelect = installed || BuildPlatform.CanInstallPackage(package);
            var platform = BuildPlatform.Parse(package.environment)?.ToString() ?? package.environment ?? "Platform not listed";
            Platform = BuildPlatform.IsWinePackage(package) ? platform + "  ·  FRED via Wine" :
                !CanSelect ? platform + "  ·  Incompatible" : platform;
        }
    }
}
