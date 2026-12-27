using System;

namespace Knossos.NET.Classes.Mods;

[Flags]
internal enum ModCardStatus
{
    None = 0,
    Development = 1,
    UpdateAvailable = 2,
    MissingDependencies = 4
}
