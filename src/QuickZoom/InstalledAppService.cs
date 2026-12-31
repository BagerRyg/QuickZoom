using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace QuickZoom;

internal static class InstalledAppService
{
    internal static IDisposable? TryAcquireInstallTransaction(out string? errorMessage,
        string? mutexName = null, int timeoutMilliseconds = 3000)
    {
        errorMessage = null;
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(false, mutexName ?? @"Global\QuickZoom.StartupInstallation");
            bool acquired;
            try { acquired = mutex.WaitOne(timeoutMilliseconds); }
            catch (AbandonedMutexException) { acquired = true; }
            if (acquired) return new InstallTransaction(mutex);
            errorMessage = "Another QuickZoom installation is still in progress.";
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            ErrorLog.Write("InstalledAppService.Lock", ex);
        }
        mutex?.Dispose();
        return null;
    }

    private sealed class InstallTransaction(Mutex mutex) : IDisposable
    {
        private Mutex? _mutex = mutex;
        public void Dispose()
        {
            Mutex? owned = Interlocked.Exchange(ref _mutex, null);
            if (owned == null) return;
            try { owned.ReleaseMutex(); }
            finally { owned.Dispose(); }
        }
    }

    private static readonly string StateRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QuickZoom");

    private static readonly string InstallRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "QuickZoom");
    private static readonly string PreviousInstallRoot = Path.Combine(StateRoot, "managed-install");
    private static readonly string PreviousVersionsRoot = Path.Combine(PreviousInstallRoot, "versions");
    private static readonly string VersionsRoot = Path.Combine(InstallRoot, "versions");
    private static readonly string CurrentInstallPointerPath = Path.Combine(InstallRoot, "current.txt");
    private static readonly string LegacyVersionsRoot = Path.Combine(StateRoot, "versions");
    private static readonly string LegacyCurrentInstallPointerPath = Path.Combine(StateRoot, "current.txt");
    private const string LocalesFolderName = "locales";
    private const int PreviousManagedVersionRetentionCount = 1;
    private const string PendingFileName = ".quickzoom-pending";

    // Only the standalone publish includes both the entry assembly and its
    // desktop runtime. A development apphost alone cannot start at logon.
#pragma warning disable IL3000 // Location is intentionally empty in bundled assemblies.
    internal static bool IsStandalonePayload(string? sourceExePath) =>
        !string.IsNullOrWhiteSpace(sourceExePath) && PathsEqual(sourceExePath, Environment.ProcessPath) &&
        LooksLikeQuickZoomExecutable(sourceExePath) && typeof(AppInfo).Assembly.Location.Length == 0 &&
        typeof(object).Assembly.Location.Length == 0 && typeof(Form).Assembly.Location.Length == 0;
#pragma warning restore IL3000

    internal static bool IsPendingInstall(string exePath) =>
        IsUnderRoot(Path.GetFullPath(exePath), VersionsRoot) &&
        File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(exePath))!, PendingFileName));

    internal static bool IsSecureInstallPath(string path)
    {
        try
        {
            LocalStorage.RequireLocalPath(path);
            if (!IsUnderRoot(Path.GetFullPath(path), VersionsRoot) || !File.Exists(path)) return false;
            string? current = Path.GetFullPath(path);
            while (current != null && (IsUnderRoot(current, InstallRoot) || PathsEqual(current, InstallRoot)))
            {
                RequireProtectedLocation(current);
                current = Path.GetDirectoryName(current);
            }
            foreach (string entry in Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                RequireProtectedLocation(entry);
            return true;
        }
        catch { return false; }
    }

    private static void RequireProtectedLocation(string path)
    {
        LocalStorage.RequireLocalPath(path);
        if (!Directory.Exists(path) && !File.Exists(path)) return;
        FileSystemSecurity security = Directory.Exists(path)
            ? new DirectoryInfo(path).GetAccessControl()
            : new FileInfo(path).GetAccessControl();
        SecurityIdentifier admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);
        IdentityReference? owner = security.GetOwner(typeof(SecurityIdentifier));
        if (owner == null || (!owner.Equals(admins) && !owner.Equals(system)))
            throw new IOException("The install location has an untrusted owner.");
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            const FileSystemRights writes = FileSystemRights.Write | FileSystemRights.Delete |
                FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & writes) != 0 &&
                !rule.IdentityReference.Equals(admins) && !rule.IdentityReference.Equals(system))
                throw new IOException("The install location permits non-administrator writes.");
        }
    }

    internal static bool IsManagedInstallPath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(exePath);
        return IsUnderRoot(fullPath, VersionsRoot) || IsUnderRoot(fullPath, PreviousVersionsRoot) || IsUnderRoot(fullPath, LegacyVersionsRoot);
    }

    internal static bool NeedsSecureInstallMigration(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(exePath);
        return IsUnderRoot(fullPath, PreviousVersionsRoot) || IsUnderRoot(fullPath, LegacyVersionsRoot);
    }

    internal static bool ShouldOfferInstallOrUpdate(string? currentExePath)
    {
        if (string.IsNullOrWhiteSpace(currentExePath))
        {
            return false;
        }

        if (IsManagedInstallPath(currentExePath))
        {
            return NeedsSecureInstallMigration(currentExePath);
        }

        string? installedExePath = GetCurrentInstalledExecutablePath();
        if (string.IsNullOrWhiteSpace(installedExePath) || !File.Exists(installedExePath))
        {
            return true;
        }

        if (NeedsSecureInstallMigration(installedExePath))
        {
            return true;
        }

        return !PayloadMetadataMatches(currentExePath, installedExePath);
    }

    private static bool PayloadMetadataMatches(string currentExePath, string installedExePath)
    {
        try
        {
            FileVersionInfo currentVersion = FileVersionInfo.GetVersionInfo(currentExePath);
            FileVersionInfo installedVersion = FileVersionInfo.GetVersionInfo(installedExePath);
            string? currentVersionText = currentVersion.FileVersion ?? currentVersion.ProductVersion;
            string? installedVersionText = installedVersion.FileVersion ?? installedVersion.ProductVersion;
            if (string.IsNullOrWhiteSpace(currentVersionText) ||
                string.IsNullOrWhiteSpace(installedVersionText) ||
                !string.Equals(currentVersionText, installedVersionText, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string currentDirectory = Path.GetDirectoryName(Path.GetFullPath(currentExePath))
                ?? throw new InvalidOperationException("Could not determine the current payload directory.");
            string installedDirectory = Path.GetDirectoryName(Path.GetFullPath(installedExePath))
                ?? throw new InvalidOperationException("Could not determine the installed payload directory.");

            Dictionary<string, long> currentFiles = GetPayloadFileLengths(currentExePath, currentDirectory);
            Dictionary<string, long> installedFiles = GetPayloadFileLengths(installedExePath, installedDirectory);
            if (currentFiles.Count != installedFiles.Count)
            {
                return false;
            }

            foreach ((string relativePath, long length) in currentFiles)
            {
                if (!installedFiles.TryGetValue(relativePath, out long installedLength) || installedLength != length)
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<string, long> GetPayloadFileLengths(string exePath, string directory)
    {
        var files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach ((string sourcePath, string relativePath) in EnumeratePayloadFiles(exePath, directory))
        {
            files[NormalizeRelativePath(relativePath)] = new FileInfo(sourcePath).Length;
        }

        return files;
    }

    internal static string? GetCurrentInstalledExecutablePath()
    {
        try
        {
            string? currentPointerTarget = ReadInstalledExecutablePointer(CurrentInstallPointerPath, VersionsRoot);
            if (!string.IsNullOrWhiteSpace(currentPointerTarget))
            {
                return currentPointerTarget;
            }

            string? legacyPointerTarget = ReadInstalledExecutablePointer(Path.Combine(PreviousInstallRoot, "current.txt"), PreviousVersionsRoot)
                ?? ReadInstalledExecutablePointer(LegacyCurrentInstallPointerPath, LegacyVersionsRoot);
            if (!string.IsNullOrWhiteSpace(legacyPointerTarget))
            {
                return legacyPointerTarget;
            }

            // The secure root contains staged releases. Only an atomically
            // published pointer identifies a committed version there.
            return FindNewestExecutableUnder(PreviousVersionsRoot) ?? FindNewestExecutableUnder(LegacyVersionsRoot);
        }
        catch
        {
            return null;
        }
    }

    internal static void DiscardPendingInstalls(string? taskTarget)
    {
        if (!Directory.Exists(VersionsRoot)) return;
        RequireProtectedLocation(VersionsRoot);
        string? committed = ReadInstalledExecutablePointer(CurrentInstallPointerPath, VersionsRoot);
        foreach (DirectoryInfo directory in new DirectoryInfo(VersionsRoot).EnumerateDirectories())
        {
            if (!File.Exists(Path.Combine(directory.FullName, PendingFileName)) ||
                PathsEqual(directory.FullName, Path.GetDirectoryName(committed)) ||
                PathsEqual(directory.FullName, Path.GetDirectoryName(taskTarget))) continue;
            TryDeleteManagedVersionDirectory(directory);
        }
    }

    internal static bool TryPrepareInstalledPayload(string sourceExePath, out string installedExePath, out string? errorMessage)
    {
        installedExePath = sourceExePath;
        errorMessage = null;
        string? pendingDirectory = null;

        try
        {
            if (!IsStandalonePayload(sourceExePath))
                throw new InvalidOperationException("Startup installation requires a standalone QuickZoom.exe.");
            sourceExePath = Path.GetFullPath(sourceExePath);
            string sourceDirectory = Path.GetDirectoryName(sourceExePath)
                ?? throw new InvalidOperationException("Could not determine the source directory.");

            LocalStorage.RequireLocalPath(InstallRoot);
            RequireProtectedLocation(InstallRoot);
            Directory.CreateDirectory(InstallRoot);
            HardenInstallDirectory(InstallRoot);
            LocalStorage.RequireLocalPath(VersionsRoot);
            RequireProtectedLocation(VersionsRoot);
            Directory.CreateDirectory(VersionsRoot);
            HardenInstallDirectory(VersionsRoot);

            string targetDirectory = Path.Combine(VersionsRoot, AppInfo.ProductVersion + "-" + Guid.NewGuid().ToString("N"));
            if (!IsUnderRoot(Path.GetFullPath(targetDirectory), VersionsRoot))
            {
                throw new InvalidOperationException("The managed install target resolved outside the QuickZoom install root.");
            }

            LocalStorage.RequireLocalPath(targetDirectory);
            if (Directory.Exists(targetDirectory) || File.Exists(targetDirectory))
                throw new IOException("The install destination already exists.");
            Directory.CreateDirectory(targetDirectory);
            pendingDirectory = targetDirectory;
            HardenInstallDirectory(targetDirectory);
            string marker = Path.Combine(targetDirectory, PendingFileName);
            using (File.Create(marker)) { }
            HardenInstallFile(marker);

            foreach ((string sourcePath, string relativePath) in EnumeratePayloadFiles(sourceExePath, sourceDirectory))
            {
                string destinationFile = Path.Combine(targetDirectory, NormalizeRelativePath(relativePath));
                if (!IsUnderRoot(Path.GetFullPath(destinationFile), targetDirectory))
                {
                    throw new InvalidOperationException("A payload file resolved outside the managed install target.");
                }

                string? destinationDirectory = Path.GetDirectoryName(destinationFile);
                if (!string.IsNullOrWhiteSpace(destinationDirectory))
                {
                    LocalStorage.RequireLocalPath(destinationDirectory);
                    Directory.CreateDirectory(destinationDirectory);
                    HardenInstallDirectory(destinationDirectory);
                }

                if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destinationFile), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                LocalStorage.RequireLocalPath(sourcePath);
                LocalStorage.RequireLocalPath(destinationFile);
                File.Copy(sourcePath, destinationFile, false);
                HardenInstallFile(destinationFile);
            }

            installedExePath = Path.Combine(targetDirectory, Path.GetFileName(sourceExePath));
            // Staging must leave the working install and its startup task intact.
            // Publish the pointer and prune versions only after task registration
            // has been read back successfully.
            if (!IsSecureInstallPath(installedExePath) ||
                !PayloadMetadataMatches(sourceExePath, installedExePath) ||
                StartupTaskService.GetExecutableBuildNumber(installedExePath) != AppInfo.BuildNumber ||
                !CanStartStandalone(installedExePath))
                throw new IOException("The staged QuickZoom payload is incomplete.");
            return true;
        }
        catch (Exception ex)
        {
            if (pendingDirectory != null)
                TryDeleteManagedVersionDirectory(new DirectoryInfo(pendingDirectory));
            errorMessage = ex.Message;
            ErrorLog.Write("InstalledAppService", ex);
            return false;
        }
    }

    private static bool CanStartStandalone(string stagedPath)
    {
        using Process? probe = Process.Start(new ProcessStartInfo
        {
            FileName = stagedPath,
            WorkingDirectory = Path.GetDirectoryName(stagedPath)!,
            Arguments = Program.VerifyStandaloneFlag,
            UseShellExecute = false,
            CreateNoWindow = true
        });
        return probe != null && probe.WaitForExit(15000) && probe.ExitCode == 0;
    }

    internal static bool TryCommitInstalledPayload(string installedExePath, out string? errorMessage)
    {
        errorMessage = null;
        string? pointerTemp = null;
        try
        {
            if (!IsPendingInstall(installedExePath) || !IsSecureInstallPath(installedExePath))
                throw new IOException("The staged install is not protected.");
            string targetDirectory = Path.GetDirectoryName(Path.GetFullPath(installedExePath))!;
            LocalStorage.RequireLocalPath(CurrentInstallPointerPath);
            string? previousExePath = ReadInstalledExecutablePointer(CurrentInstallPointerPath, VersionsRoot);
            string? previousVersionDirectory = previousExePath == null ? null : Path.GetDirectoryName(previousExePath);
            pointerTemp = Path.Combine(InstallRoot, Guid.NewGuid().ToString("N") + ".tmp");
            using (var pointerStream = new FileStream(pointerTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var writer = new StreamWriter(pointerStream);
                writer.Write(installedExePath);
                writer.Flush();
                pointerStream.Flush(flushToDisk: true);
            }
            HardenInstallFile(pointerTemp);
            // Commit last. A failed operation above leaves the prior pointer
            // in place, and cleanup errors below never undo a valid commit.
            File.Move(pointerTemp, CurrentInstallPointerPath, overwrite: true);
            pointerTemp = null;
            try { File.Delete(Path.Combine(targetDirectory, PendingFileName)); }
            catch (Exception ex) { ErrorLog.Write("InstalledAppService.MarkerCleanup", ex); }
            CleanupOldManagedVersions(targetDirectory, previousVersionDirectory);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            ErrorLog.Write("InstalledAppService", ex);
            return false;
        }
        finally
        {
            if (pointerTemp != null)
            {
                try { File.Delete(pointerTemp); }
                catch (Exception ex) { ErrorLog.Write("InstalledAppService.PointerCleanup", ex); }
            }
        }
    }

    private static string? ReadInstalledExecutablePointer(string pointerPath, string expectedRoot)
    {
        if (!File.Exists(pointerPath))
        {
            return null;
        }

        LocalStorage.RequireLocalPath(pointerPath);
        string? pointer = File.ReadAllText(pointerPath).Trim();
        if (string.IsNullOrWhiteSpace(pointer))
        {
            return null;
        }

        string fullPointer = Path.GetFullPath(pointer);
        if (IsUnderRoot(fullPointer, expectedRoot) && LooksLikeQuickZoomExecutable(fullPointer) && File.Exists(fullPointer))
        {
            return fullPointer;
        }

        return null;
    }

    private static string? FindNewestExecutableUnder(string rootPath)
    {
        if (!Directory.Exists(rootPath))
        {
            return null;
        }

        LocalStorage.RequireLocalPath(rootPath);
        DateTime newestWrite = DateTime.MinValue;
        string? newestExe = null;
        foreach (string candidate in Directory.EnumerateFiles(rootPath, "QuickZoom.exe",
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            DateTime writeTime = File.GetLastWriteTimeUtc(candidate);
            if (writeTime > newestWrite)
            {
                newestWrite = writeTime;
                newestExe = candidate;
            }
        }

        return newestExe;
    }

    private static IEnumerable<(string SourcePath, string RelativePath)> EnumeratePayloadFiles(string sourceExePath, string sourceDirectory)
    {
        yield return (sourceExePath, Path.GetFileName(sourceExePath));

        // Runtimeconfig, deps and managed assemblies are embedded. Do not copy
        // unrelated sidecars from the folder containing the standalone build.
        string localesDirectory = Path.Combine(sourceDirectory, LocalesFolderName);
        if (!Directory.Exists(localesDirectory))
        {
            yield break;
        }

        LocalStorage.RequireLocalPath(localesDirectory);
        foreach (string localeFile in Directory.EnumerateFiles(localesDirectory, "*.json", SearchOption.TopDirectoryOnly))
        {
            yield return (localeFile, Path.Combine(LocalesFolderName, Path.GetFileName(localeFile)));
        }
    }

    private static string NormalizeRelativePath(string relativePath)
    {
        return relativePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
    }

    private static void HardenInstallDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        DirectoryInfo directoryInfo = new(path);
        directoryInfo.SetAccessControl(CreateInstallDirectorySecurity());
    }

    private static void HardenInstallFile(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        FileInfo fileInfo = new(path);
        fileInfo.SetAccessControl(CreateInstallFileSecurity());
    }

    private static void CleanupOldManagedVersions(string currentVersionDirectory, string? previousVersionDirectory)
    {
        try
        {
            if (!Directory.Exists(VersionsRoot))
            {
                return;
            }

            string currentFullPath = Path.GetFullPath(currentVersionDirectory);
            string? pointerExePath = ReadInstalledExecutablePointer(CurrentInstallPointerPath, VersionsRoot);
            string? pointerDirectory = string.IsNullOrWhiteSpace(pointerExePath)
                ? null
                : Path.GetDirectoryName(pointerExePath);

            foreach (DirectoryInfo oldVersion in SelectOldManagedVersions(
                new DirectoryInfo(VersionsRoot).EnumerateDirectories(), currentFullPath, pointerDirectory, previousVersionDirectory))
            {
                TryDeleteManagedVersionDirectory(oldVersion);
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Write("InstalledAppService.Cleanup", ex);
        }
    }

    private static IEnumerable<DirectoryInfo> SelectOldManagedVersions(
        IEnumerable<DirectoryInfo> directories, string currentVersionDirectory,
        string? pointerDirectory, string? previousVersionDirectory)
    {
        return directories.Where(directory =>
                !PathsEqual(directory.FullName, currentVersionDirectory) &&
                !PathsEqual(directory.FullName, pointerDirectory) &&
                !PathsEqual(directory.FullName, previousVersionDirectory))
            .OrderByDescending(directory => directory.LastWriteTimeUtc)
            .Skip(previousVersionDirectory == null ? PreviousManagedVersionRetentionCount : 0);
    }

    private static void TryDeleteManagedVersionDirectory(DirectoryInfo directory)
    {
        try
        {
            string[] name = directory.Name.Split('-');
            if (name.Length != 2 || !Version.TryParse(name[0], out _) || !Guid.TryParseExact(name[1], "N", out _) ||
                !PathsEqual(directory.Parent?.FullName, VersionsRoot))
            {
                return;
            }

            LocalStorage.RequireLocalPath(directory.FullName);
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory.FullName, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                LocalStorage.RequireLocalPath(entry);
            directory.Delete(recursive: true);
            ErrorLog.Write("InstalledAppService.Cleanup", "Removed old managed install version: " + directory.FullName);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("InstalledAppService.Cleanup", "Could not remove old managed install version '" + directory.FullName + "'. " + ex.Message);
        }
    }

    private static DirectorySecurity CreateInstallDirectorySecurity()
    {
        SecurityIdentifier userSid = new(WellKnownSidType.BuiltinUsersSid, null);
        SecurityIdentifier adminsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        SecurityIdentifier systemSid = new(WellKnownSidType.LocalSystemSid, null);

        DirectorySecurity security = new();
        security.SetOwner(adminsSid);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    private static FileSecurity CreateInstallFileSecurity()
    {
        SecurityIdentifier userSid = new(WellKnownSidType.BuiltinUsersSid, null);
        SecurityIdentifier adminsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        SecurityIdentifier systemSid = new(WellKnownSidType.LocalSystemSid, null);

        FileSecurity security = new();
        security.SetOwner(adminsSid);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        return security;
    }

    private static bool IsUnderRoot(string fullPath, string rootPath)
    {
        string normalizedRoot = EnsureTrailingSeparator(Path.GetFullPath(rootPath));
        return fullPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool PathsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        return string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeQuickZoomExecutable(string path)
    {
        try
        {
            return string.Equals(Path.GetFileName(path), "QuickZoom.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string EnsureTrailingSeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
    }
}
