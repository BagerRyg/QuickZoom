namespace QuickZoom;

internal static class AppInfo
{
    internal const string ReleaseVersion = "3.4.1";
    internal const int BuildNumber = 360;
    internal const string ProductVersion = "3.4.1.360";

    internal static string DisplayVersion => $"Version {ReleaseVersion}, Build {BuildNumber}";
}
