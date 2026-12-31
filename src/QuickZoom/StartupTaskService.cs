using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;

namespace QuickZoom;

internal enum StartupTaskStatus
{
    Ready,
    Missing,
    Broken,
    Unknown
}

internal sealed class StartupTaskInfo
{
    public StartupTaskStatus Status { get; init; }
    public string? ExecutePath { get; init; }
    public string? Arguments { get; init; }
    public string? UserId { get; init; }
    public string? Details { get; init; }
    internal bool OtherUser { get; init; }
    internal string? DefinitionXml { get; set; }
    internal bool IsManagedDefinition { get; init; }
}

internal static class StartupTaskService
{
    private const string ElevatedLaunchFlag = "--quickzoom-elevated";
    private static readonly object CacheSync = new();
    private static StartupTaskInfo? _cachedInfo;
    private static DateTime _cachedInfoAtUtc;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(5);

    internal const string ElevatedStartupTaskName = "QuickZoom Startup (Elevated)";
    internal const string TaskDescription = "Launch QuickZoom at user logon with highest privileges.";

    private static Task<StartupTaskInfo>? _query;
    private static int _generation;
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(4);

    internal static StartupTaskInfo GetStatusInfo(bool forceRefresh = false) =>
        GetStatusInfoAsync(forceRefresh).GetAwaiter().GetResult();

    internal static async Task<StartupTaskInfo> GetStatusInfoAsync(bool forceRefresh = false)
    {
        Task<StartupTaskInfo> query;
        int generation;
        lock (CacheSync)
        {
            if (!forceRefresh && _cachedInfo != null && DateTime.UtcNow - _cachedInfoAtUtc < CacheDuration)
                return _cachedInfo;

            generation = _generation;
            if (_query == null || _query.IsCompleted)
                _query = Task.Run(() => ForCurrentUser(QueryStatusInfo()));
            query = _query;
        }

        StartupTaskInfo info = await ReadWithinDeadlineAsync(query).ConfigureAwait(false);
        lock (CacheSync)
        {
            if (generation == _generation && ReferenceEquals(query, _query))
            {
                Volatile.Write(ref _cachedInfo, info);
                _cachedInfoAtUtc = DateTime.UtcNow;
            }
        }
        return info;
    }

    private static async Task<StartupTaskInfo> ReadWithinDeadlineAsync(Task<StartupTaskInfo> query)
    {
        try { return await query.WaitAsync(QueryTimeout).ConfigureAwait(false); }
        catch (Exception ex)
        {
            ErrorLog.WriteThrottled("StartupTaskService.Timeout", ex);
            return new StartupTaskInfo { Status = StartupTaskStatus.Unknown, Details = "Task Scheduler did not respond." };
        }
    }

    // Install verification bypasses the display cache, including in the elevated
    // helper where the interactive user may differ from the current identity.
    internal static StartupTaskInfo ReadForInstall(string? expectedExePath = null) =>
        ReadWithinDeadlineAsync(Task.Run(() => QueryStatusInfo(expectedExePath, includeDefinition: true))).GetAwaiter().GetResult();

    internal static bool IsReadyForCurrentBuild(out string? executePath)
    {
        StartupTaskInfo info = GetStatusInfo(forceRefresh: true);
        executePath = info.ExecutePath;
        return info.Status == StartupTaskStatus.Ready &&
               !string.IsNullOrWhiteSpace(info.ExecutePath) &&
               GetExecutableBuildNumber(info.ExecutePath) >= AppInfo.BuildNumber;
    }

    internal static bool IsReadyForCurrentBuild(string expectedExePath, string? expectedUser, out StartupTaskInfo info)
    {
        // A newly staged payload is verified before it becomes current. Do not
        // publish it merely to make task verification accept its path.
        info = ReadForInstall(expectedExePath);
        return info.Status == StartupTaskStatus.Ready &&
               !string.IsNullOrWhiteSpace(info.ExecutePath) &&
               PathsEqual(info.ExecutePath, expectedExePath) &&
               UserMatches(info.UserId, expectedUser) &&
               GetExecutableBuildNumber(info.ExecutePath) >= AppInfo.BuildNumber;
    }

    internal static void InvalidateCache()
    {
        lock (CacheSync)
        {
            _generation++;
            _query = null;
            Volatile.Write(ref _cachedInfo, null);
            _cachedInfoAtUtc = DateTime.MinValue;
        }
    }

    // A cached tray-label read never blocks behind the scheduler.
    internal static string GetCachedStatusLabel(UiLanguage language) =>
        FormatStatusLabel(Volatile.Read(ref _cachedInfo)?.Status ?? StartupTaskStatus.Unknown, language);

    internal static string FormatStatusLabel(StartupTaskStatus status, UiLanguage language)
    {
        return status switch
        {
            StartupTaskStatus.Ready => UiText.Get(language, "Tray.StartupConfigured"),
            StartupTaskStatus.Missing => UiText.Get(language, "Tray.StartupMissing"),
            StartupTaskStatus.Broken => UiText.Get(language, "Tray.StartupBroken"),
            _ => UiText.Get(language, "Tray.StartupUnknown")
        };
    }

    private static StartupTaskInfo QueryStatusInfo(string? expectedExePath = null, bool includeDefinition = false)
    {
        object? scheduler = null, folder = null, task = null;
        try
        {
            scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
            ((dynamic)scheduler).Connect();
            folder = ((dynamic)scheduler).GetFolder(@"\");
            try { task = ((dynamic)folder).GetTask(ElevatedStartupTaskName); }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x80070002)) // ERROR_FILE_NOT_FOUND
            {
                return new StartupTaskInfo { Status = StartupTaskStatus.Missing };
            }

            string xml = ((dynamic)task).Xml;
            StartupTaskInfo info = ParseTaskXml(xml, expectedExePath);
            if (includeDefinition) info.DefinitionXml = xml;
            return info;
        }
        catch (Exception ex)
        {
            ErrorLog.Write("StartupTaskService", ex);
            return new StartupTaskInfo { Status = StartupTaskStatus.Unknown, Details = ex.Message };
        }
        finally
        {
            if (task != null) Marshal.ReleaseComObject(task);
            if (folder != null) Marshal.ReleaseComObject(folder);
            if (scheduler != null) Marshal.ReleaseComObject(scheduler);
        }
    }

    private static bool HasResidentPolicy(XElement? settings)
    {
        if (settings == null) return false;
        XNamespace ns = settings.Name.Namespace;
        string? duration = settings.Element(ns + "ExecutionTimeLimit")?.Value;
        return duration != null && XmlConvert.ToTimeSpan(duration) == TimeSpan.Zero &&
            (bool?)settings.Element(ns + "DisallowStartIfOnBatteries") == false &&
            (bool?)settings.Element(ns + "StopIfGoingOnBatteries") == false;
    }

    private static StartupTaskInfo ParseTaskXml(string xml, string? expectedExePath)
    {
        try
        {
            XDocument document = XDocument.Parse(xml);
            XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
            XElement? root = document.Root;
            XElement? actions = root?.Element(ns + "Actions");
            XElement? exec = actions?.Element(ns + "Exec");
            XElement? principals = root?.Element(ns + "Principals");
            XElement? principal = principals?.Element(ns + "Principal");
            XElement? triggers = root?.Element(ns + "Triggers");
            XElement? trigger = triggers?.Element(ns + "LogonTrigger");
            string? executePath = exec?.Element(ns + "Command")?.Value;
            string? arguments = exec?.Element(ns + "Arguments")?.Value;
            string? userId = principal?.Element(ns + "UserId")?.Value;
            bool managed = root?.Name == ns + "Task" &&
                root.Element(ns + "RegistrationInfo")?.Element(ns + "Description")?.Value == TaskDescription &&
                actions?.Elements().Count() == 1 && exec != null &&
                exec.Elements(ns + "Command").Count() == 1 && exec.Elements(ns + "Arguments").Count() == 1 &&
                exec.Elements().Count() == 2 && principals?.Elements().Count() == 1 && principal != null &&
                (string?)actions.Attribute("Context") == (string?)principal.Attribute("id") &&
                principal.Element(ns + "RunLevel")?.Value == "HighestAvailable" &&
                principal.Element(ns + "LogonType")?.Value == "InteractiveToken" &&
                triggers?.Elements().Count() == 1 && trigger != null &&
                arguments == ElevatedLaunchFlag && !string.IsNullOrWhiteSpace(executePath) &&
                Path.IsPathFullyQualified(executePath) && InstalledAppService.IsManagedInstallPath(executePath) &&
                string.Equals(Path.GetFileName(executePath), "QuickZoom.exe", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(userId) && !string.IsNullOrWhiteSpace(trigger.Element(ns + "UserId")?.Value) &&
                UserMatches(userId, trigger.Element(ns + "UserId")?.Value);

            XElement? settings = root?.Element(ns + "Settings");
            bool enabled = IsEnabled(trigger?.Element(ns + "Enabled")) &&
                IsEnabled(settings?.Element(ns + "Enabled"));

            StartupTaskInfo Result(StartupTaskStatus status, string? details = null) => new()
            {
                Status = status, UserId = userId, ExecutePath = executePath, Arguments = arguments,
                Details = details, IsManagedDefinition = managed
            };

            if (!managed || !enabled || !InstalledAppService.IsSecureInstallPath(executePath!))
                return Result(StartupTaskStatus.Broken, "The startup task definition or installed executable is not trusted.");
            if (!HasResidentPolicy(settings))
                return Result(StartupTaskStatus.Broken, "The task may stop during extended use or on battery.");
            string? expected = expectedExePath ?? InstalledAppService.GetCurrentInstalledExecutablePath();
            if (string.IsNullOrWhiteSpace(expected) || !PathsEqual(executePath!, expected) ||
                GetExecutableBuildNumber(executePath!) < AppInfo.BuildNumber)
                return Result(StartupTaskStatus.Broken, "The startup task needs to be updated.");
            return Result(StartupTaskStatus.Ready);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("StartupTaskService", ex);
            return new StartupTaskInfo
            {
                Status = StartupTaskStatus.Unknown,
                Details = ex.Message
            };
        }
    }

    // Task Scheduler omits true (the schema default) when saving a task.
    // Explicitly disabled tasks or triggers must still fail verification.
    private static bool IsEnabled(XElement? enabledElement) => (bool?)enabledElement ?? true;

    internal static bool IsOwnedByDifferentUser(StartupTaskInfo info) => info.OtherUser;

    private static bool PathsEqual(string left, string right)
    {
        return string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            StringComparison.OrdinalIgnoreCase);
    }

    internal static bool UserMatches(string? taskUser, string? expectedUser)
    {
        if (string.IsNullOrWhiteSpace(taskUser) || string.IsNullOrWhiteSpace(expectedUser))
        {
            return false;
        }

        string normalizedTaskUser = NormalizeUserName(taskUser);
        string normalizedExpectedUser = NormalizeUserName(expectedUser);
        if (string.Equals(normalizedTaskUser, normalizedExpectedUser, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        SecurityIdentifier? taskSid = TryResolveSid(normalizedTaskUser);
        SecurityIdentifier? expectedSid = TryResolveSid(normalizedExpectedUser) ??
                                          GetCurrentUserSidIfMatches(normalizedExpectedUser);
        return taskSid != null && expectedSid != null && taskSid.Equals(expectedSid);
    }

    private static StartupTaskInfo ForCurrentUser(StartupTaskInfo info)
    {
        if (string.IsNullOrWhiteSpace(info.UserId)) return info;
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            if (identity.User != null && UserMatches(info.UserId, identity.User.Value)) return info;
        }
        catch (Exception ex) { ErrorLog.Write("StartupTaskService.User", ex); }
        return new StartupTaskInfo
        {
            Status = StartupTaskStatus.Broken,
            OtherUser = true,
            ExecutePath = info.ExecutePath,
            Arguments = info.Arguments,
            UserId = info.UserId,
            Details = "The startup task is configured for a different Windows user."
        };
    }

    private static SecurityIdentifier? GetCurrentUserSidIfMatches(string expectedUser)
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string currentUser = NormalizeUserName(identity.Name);
            if (!string.Equals(currentUser, expectedUser, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return identity.User;
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeUserName(string userName)
    {
        return userName.Trim().Replace('/', '\\');
    }

    private static SecurityIdentifier? TryResolveSid(string userName)
    {
        try
        {
            if (userName.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
            {
                return new SecurityIdentifier(userName);
            }

            return new NTAccount(userName).Translate(typeof(SecurityIdentifier)) as SecurityIdentifier;
        }
        catch
        {
            return null;
        }
    }

    internal static int GetExecutableBuildNumber(string exePath)
    {
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(exePath);
            return Math.Max(info.FileBuildPart, info.FilePrivatePart);
        }
        catch
        {
            return 0;
        }
    }
}
