using Avalonia.Platform.Storage;
using System.Linq;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.Fso;

internal static class FsoExecutablePicker
{
    internal static async Task<string?> BrowseAsync()
    {
        var files = await KnUtils.GetTopLevel().StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select an FSO executable",
            AllowMultiple = false
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
