using Knossos.NET;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Templates.Tasks;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Knet = Knossos.NET.Knossos;

static partial class Program
{
    static void UploadArchiveSizeChecks(string output)
    {
        var method = typeof(TaskItemViewModel).GetMethod("PrepareModPkg", BindingFlags.Instance | BindingFlags.NonPublic)!;
        const string compressingLabel = "Compressing (.tar.xz)";
        bool Prepare(ModPackage package, string path, List<string>? details = null, string? cancelAt = null,
            List<float>? xzPercentages = null)
        {
            using var cancellation = new CancellationTokenSource();
            var item = new TaskItemViewModel();
            if (details != null || cancelAt != null || xzPercentages != null)
            {
                item.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(item.Info))
                    {
                        details?.Add(item.Info);
                        if (item.Info == cancelAt) cancellation.Cancel();
                    }
                    else if (args.PropertyName == nameof(item.ProgressCurrent) && item.Info == compressingLabel)
                    {
                        xzPercentages?.Add(item.ProgressCurrent);
                    }
                };
            }
            var task = (Task<bool>)method.Invoke(item,
                new object[] { package, path, Knet.globalSettings.compressionMaxParallelism, cancellation })!;
            Pump(task);
            return task.Result;
        }

        var workspace = Directory.CreateDirectory(Path.Combine(output, "archive-size-workspace")).FullName;
        Directory.CreateDirectory(Path.Combine(workspace, "kn_upload"));
        var folder = Directory.CreateDirectory(Path.Combine(workspace, "payload", "data")).FullName;
        var content = new byte[8 * 1024 * 1024];
        new Random(42).NextBytes(content);
        // Keep the input compressible so Restart interrupts the LZMA decoder inside an XZ block.
        for (var index = 0; index < content.Length; index++)
            content[index] &= 0x03;
        File.WriteAllBytes(Path.Combine(folder, "fixture.tbl"), content);
        var plain = new ModPackage { name = "payload", folder = "payload" };
        Check(Prepare(plain, workspace) && plain.files!.Single() is { } plainArchive
            && plainArchive.filename == "payload.tar.xz" && plain.filelist!.Single().archive == plainArchive.filename
            && plainArchive.extractedsize == content.LongLength && plainArchive.filesize != content.LongLength,
            "a normal upload records the TAR.XZ name and extracted payload size");
        var preparedArchive = plain.files!.Single();
        var prepared = Path.Combine(workspace, "kn_upload", preparedArchive.filename!);
        Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(prepared))).Equals(
            preparedArchive.checksum![1], StringComparison.OrdinalIgnoreCase),
            "the published checksum matches the verified compressed archive");
        StreamingArchiveChecks(workspace, prepared, preparedArchive.checksum!, content);

        var corrupt = Path.Combine(workspace, "corrupt.tar.xz");
        var corruptBytes = File.ReadAllBytes(prepared);
        corruptBytes[^1] ^= 1;
        File.WriteAllBytes(corrupt, corruptBytes);
        var verify = typeof(Mod).Assembly.GetType("Knossos.NET.Classes.Tasks.NebulaPackageArchive")!
            .GetMethod("VerifyAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        var corruptCheck = (Task)verify.Invoke(null, new object[] { corrupt, CancellationToken.None })!;
        Pump(corruptCheck.ContinueWith(_ => { }, TaskScheduler.Default));
        Check(corruptCheck.Exception?.InnerException is InvalidDataException or IOException,
            "the upload verification reads through the XZ footer and rejects corruption after the TAR end");

        var vpPackage = new ModPackage { name = "payload", folder = "payload", isVp = true };
        var vpDetails = new List<string>();
        var xzPercentages = new List<float>();
        Check(Prepare(vpPackage, workspace, vpDetails, xzPercentages: xzPercentages) && vpPackage.files!.Single().extractedsize
            == new FileInfo(Path.Combine(workspace, "kn_upload", "vps", "payload.vp")).Length,
            "a VP upload records the actual VP size, including its directory data");
        var lastFileUpdate = vpDetails.FindLastIndex(detail => detail.EndsWith("fixture.tbl", StringComparison.Ordinal));
        var writingTar = vpDetails.IndexOf("Creating TAR");
        var compressing = vpDetails.IndexOf(compressingLabel);
        var verifying = vpDetails.IndexOf("Verifying package archive");
        Check(lastFileUpdate >= 0 && lastFileUpdate < writingTar && writingTar < compressing && compressing < verifying,
            "VP upload reports file progress before TAR creation, XZ compression and verification");
        Check(xzPercentages.Contains(100) && xzPercentages.All(percent => percent is 0 or 100),
            "single-block XZ compression advances only when the block has been compressed");
        Check(!Directory.EnumerateFiles(Path.Combine(workspace, "kn_upload"), "*.part*").Any(),
            "archive preparation removes its temporary TAR");
        var verifiedBeforeCancel = SHA256.HashData(File.ReadAllBytes(prepared));
        var cancelledPackage = new ModPackage { name = "payload", folder = "payload" };
        Check(!Prepare(cancelledPackage, workspace, cancelAt: compressingLabel) &&
            !Directory.EnumerateFiles(Path.Combine(workspace, "kn_upload"), "*.part*").Any() &&
            SHA256.HashData(File.ReadAllBytes(prepared)).SequenceEqual(verifiedBeforeCancel),
            "cancelling XZ compression removes the temporary TAR and preserves the previous archive");
        var tarPackage = new ModPackage { name = "payload", folder = "payload", environment = "macos" };
        Check(Prepare(tarPackage, workspace) && tarPackage.files!.Single().extractedsize == content.LongLength,
            "a macOS upload records its payload size without the TAR headers");

        var installed = Make("installed-archive-sizes", "1.0.0", Pkg("Core", "required"));
        installed.fullPath = workspace;
        installed.installed = true;
        var installedPackage = installed.packages.Single();
        ModFile Archive(char hash, string name, long? size = null) => new()
        {
            filename = name, checksum = new[] { "sha256", new string(hash, 64) }, extractedsize = size
        };
        var stored = Archive('a', "stored.7z", 9L * 1024 * 1024 * 1024);
        var installedOnly = Archive('b', "installed.7z");
        installedOnly.dest = "payload";
        installedPackage.files = new[] { stored, installedOnly };
        installedPackage.filelist = new ModFilelist[]
        {
            new() { archive = "installed.7z", origName = "data/fixture.tbl",
                checksum = new[] { "sha256", Convert.ToHexString(SHA256.HashData(content)) } }
        };
        Knet.AddMod(installed);

        var upload = Make("reuse-upload-archive-sizes", "1.0.0", Pkg("Core", "required"));
        var reused = Archive('A', "renamed.7z");
        var legacy = Archive('b', "legacy.7z");
        var missing = Archive('c', "missing.7z");
        upload.packages.Single().files = new[] { reused, legacy, missing };
        upload.tags = "Multiplayer, Custom";
        const BindingFlags internals = BindingFlags.Static | BindingFlags.NonPublic;
        var fill = typeof(Mod).Assembly.GetType("Knossos.NET.Classes.Tasks.UploadArchiveSizes")!
            .GetMethod("FillMissingAsync", internals)!;
        void FillSizes() => Pump((Task)fill.Invoke(null, new object?[] { upload, CancellationToken.None, null })!);
        FillSizes();
        Check(reused.extractedsize == stored.extractedsize && legacy.extractedsize == content.LongLength
            && missing.extractedsize == null,
            "reused archives recover 64-bit sizes by SHA-256 or verify installed contents, and unknown sizes stay optional");
        File.WriteAllBytes(Path.Combine(folder, "fixture.tbl"), new byte[] { 1, 2, 3 });
        legacy.extractedsize = null;
        FillSizes();
        Check(legacy.extractedsize == null, "changed installed data cannot provide a size for the published checksum");
        var serialize = typeof(Nebula).GetMethod("SerializeUploadMetadata", internals)!;
        using var wire = JsonDocument.Parse((string)serialize.Invoke(null, new object[] { upload, true })!);
        var files = wire.RootElement.GetProperty("packages")[0].GetProperty("files");
        Check(files[0].GetProperty("extractedsize").GetInt64() == stored.extractedsize
            && !files[2].TryGetProperty("extractedsize", out _)
            && wire.RootElement.GetProperty("tags").GetString() == upload.tags,
            "Nebula metadata includes known sizes and author tags, and omits unknown sizes");
    }
}
