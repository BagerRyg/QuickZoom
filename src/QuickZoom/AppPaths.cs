using System;
using System.IO;

namespace QuickZoom;

internal static class AppPaths
{
    // Roaming profiles may be backed by a remote server.
    internal static string SettingsPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QuickZoom",
        "settings.json");
}
