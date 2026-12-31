using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace QuickZoom;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\QuickZoom2.SingleInstance";
    private static Mutex? _singleInstanceMutex;
    private static IDisposable? _startupYieldingMarker;
    // Per-monitor v2 gives physical pixel coordinates across mixed-DPI setups.
    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);
    // Keep older shortcuts compatible, but always open the current wizard.
    private const string StartupSetupFlag = "--install-startup-task";
    internal const string SetupStartupTaskInstallFlag = "--setup-install-startup-task";
    internal const string VerifyStandaloneFlag = "--verify-standalone";
    private const string StartupReadyEventFlag = "--startup-ready-event";
    private const string StartupTaskUserFlag = "--startup-task-user";
    private const string CaptureUiScreenshotsFlag = "--capture-ui-screenshots";
    private const string CaptureSettingsSmokeFlag = "--capture-settings-smoke";
    private const string CaptureSetupSmokeFlag = "--capture-setup-smoke";
    private const string SetupFlag = "-setup";
    private const string LongSetupFlag = "--setup";
    private const int StartupTaskPriority = 3;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiFlag);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, StringBuilder text, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    private static void EnablePerMonitorDpiAwareness()
    {
        try
        {
            if (!SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
            {
                SetProcessDPIAware();
            }
        }
        catch
        {
            // Best effort.
        }
    }

    private const string ElevatedFlag = "--quickzoom-elevated";

    private static UiLanguage StartupLanguage => UiText.GetStartupLanguage();

    private static string T(string key, params object[] args) => UiText.Get(StartupLanguage, key, args);

    [STAThread]
    private static void Main(string[] args)
    {
        if (args is [VerifyStandaloneFlag])
        {
            // A staged launch must not enter setup, open preferences, register
            // hooks, or contend with the owner that requested verification.
            Environment.ExitCode = InstalledAppService.IsStandalonePayload(Environment.ProcessPath) ? 0 : 1;
            return;
        }
        try
        {
            LocalStorage.RequireLocalPath(AppContext.BaseDirectory);
            LocalStorage.RequireLocalPath(AppPaths.SettingsPath);
        }
        catch
        {
            MessageBox.Show("QuickZoom requires local, non-redirected application and settings paths.", "QuickZoom", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = 1;
            return;
        }
        string? exePath = GetExecutablePath();
        bool isElevatedLaunch = HasArg(args, ElevatedFlag);
        bool shouldRunStartupSetup = HasArg(args, StartupSetupFlag);
        bool shouldInstallSetupStartupTask = HasArg(args, SetupStartupTaskInstallFlag);
        string? startupReadyEventName = GetArgValue(args, StartupReadyEventFlag);
        string? startupTaskUser = GetArgValue(args, StartupTaskUserFlag);
        bool shouldCaptureUiScreenshots = HasArg(args, CaptureUiScreenshotsFlag);
        bool shouldCaptureSettingsSmoke = HasArg(args, CaptureSettingsSmokeFlag);
        bool shouldCaptureSetupSmoke = HasArg(args, CaptureSetupSmokeFlag);
        AccessibilityPreferences.CaptureHighContrast = HasArg(args, "--capture-high-contrast") &&
            (shouldCaptureSetupSmoke || shouldCaptureUiScreenshots || shouldCaptureSettingsSmoke);
        bool shouldRunSetup = HasArg(args, SetupFlag) || HasArg(args, LongSetupFlag);

        EnablePerMonitorDpiAwareness();
        try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => TrayContext.HandleUiFailure(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => TrayContext.HandleProcessFailure(e.ExceptionObject as Exception);
        // Setup and live practice must own the same lease as the resident
        // process before either can write preferences or install hooks.
        bool isCapture = shouldCaptureUiScreenshots || shouldCaptureSettingsSmoke || shouldCaptureSetupSmoke;
        if (!isCapture && !shouldInstallSetupStartupTask)
        {
            if (!TryAcquireSingleInstanceMutex())
            {
                if (!isElevatedLaunch) StartupDialogs.ShowAlreadyRunning();
                return;
            }

            try
            {
                bool autoSetup = !isElevatedLaunch && startupReadyEventName == null &&
                    FirstRunSetup.ShouldRunAutomatically();
                if (shouldRunSetup || shouldRunStartupSetup || autoSetup)
                {
                    ShowSetupAndStartRuntime(exePath);
                    return;
                }
                RunResidentApplication(exePath, isElevatedLaunch, startupReadyEventName);
            }
            finally
            {
                _startupYieldingMarker?.Dispose();
                _startupYieldingMarker = null;
                ReleaseSingleInstanceMutex();
            }
            return;
        }

        _ = AppThemeBootstrap.TryApplyNativeColorMode(AppThemeBootstrap.ReadPersistedThemeMode());

        if (shouldCaptureUiScreenshots)
        {
            string workingDirectory = Directory.GetCurrentDirectory();
            string screenshotsRoot = GetArgValue(args, "--capture-output") ?? Path.Combine(
                workingDirectory, "test-validation", $"Build {AppInfo.BuildNumber}", "Interface");
            try { TrayContext.CaptureUiScreenshots(screenshotsRoot, GetArgValue(args, "--capture-language"), GetArgValue(args, "--capture-font")); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            return;
        }

        if (shouldCaptureSettingsSmoke)
        {
            string workingDirectory = Directory.GetCurrentDirectory();
            try
            {
                TrayContext.CaptureSettingsSmoke(GetArgValue(args, "--capture-output") ?? Path.Combine(
                    workingDirectory, "test-validation", $"Build {AppInfo.BuildNumber}", "Settings"));
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            return;
        }

        if (shouldCaptureSetupSmoke)
        {
            try
            {
                string workingDirectory = Directory.GetCurrentDirectory();
                string captureRoot = GetArgValue(args, "--capture-output") ?? Path.Combine(
                    workingDirectory, "test-validation", $"Build {AppInfo.BuildNumber}", "Setup");
                FirstRunSetup.CaptureSmoke(captureRoot, GetArgValue(args, "--capture-language"));
                StartupDialogs.CaptureSmoke(Path.Combine(captureRoot, "startup-messages"), GetArgValue(args, "--capture-language"));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                ErrorLog.WriteAlways("Program.CaptureSetupSmoke", ex.ToString());
                Environment.ExitCode = 1;
            }
            return;
        }

        Environment.ExitCode = InstallStartupTaskForSetup(startupTaskUser);
    }

    private static void RunResidentApplication(string? exePath, bool isElevatedLaunch, string? startupReadyEventName)
    {
        _ = AppThemeBootstrap.TryApplyNativeColorMode(AppThemeBootstrap.ReadPersistedThemeMode());
        InitializeStartupMaintenance(exePath);

        if (!isElevatedLaunch && !IsRunningAsAdministrator() && !FirstRunSetup.StartupServiceWasSkipped())
        {
            if (!InstalledAppService.ShouldOfferInstallOrUpdate(exePath) &&
                StartElevatedScheduledTaskAndVerify() != StartupTaskLaunchResult.Failed)
                return;

            ShowSetupAndStartRuntime(exePath, startupMaintenanceComplete: true);
            return;
        }

        try
        {
            using var context = new TrayContext(startupReadyEventName);
            Application.Run(context);
        }
        catch (Exception ex)
        {
            ErrorLog.WriteCrash("ApplicationRun", ex);
            Environment.ExitCode = 1;
            MessageBox.Show(T("Error.MagnifierInit"), T("Common.AppName"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            ErrorLog.WriteAlways("Shutdown", "QuickZoom process exiting.");
        }
    }

    private static void InitializeStartupMaintenance(string? exePath)
    {
        // Legacy files, Run keys and other tasks have no ownership record.
        // Leave those entries intact for the user to review explicitly.
        if (!IsRunningAsAdministrator() || string.IsNullOrWhiteSpace(exePath)) return;
        if (InstalledAppService.IsPendingInstall(exePath))
        {
            using var transaction = InstalledAppService.TryAcquireInstallTransaction(out _);
            if (transaction != null && InstalledAppService.IsPendingInstall(exePath) &&
                StartupTaskService.IsReadyForCurrentBuild(exePath, GetCurrentWindowsUserName(), out _))
                InstalledAppService.TryCommitInstalledPayload(exePath, out _);
        }
        else if (InstalledAppService.NeedsSecureInstallMigration(exePath))
        {
            InstallStartupTaskForSetup(null);
        }
    }

    private static void ShowSetupAndStartRuntime(string? exePath, bool startupMaintenanceComplete = false)
    {
        TrayContext? context = null;
        bool runtimeReady = false;
        EventHandler closeSetup = (_, _) => Application.Exit();
        try
        {
            FirstRunSetup.Show(allowLivePractice: true, async skipped =>
            {
                if (runtimeReady) return;
                // A previous attempt can time out while the scheduled child
                // still owns the lease. Never start practice or a second owner.
                if (_singleInstanceMutex == null && !TryAcquireSingleInstanceMutex())
                {
                    if (!await Task.Run(() => HasOtherQuickZoomInstance(null, requireReady: true)))
                        throw new InvalidOperationException("The startup owner has not reported readiness yet.");
                    runtimeReady = true;
                    return;
                }
                _startupYieldingMarker?.Dispose();
                _startupYieldingMarker = null;

                if (context == null && !skipped && !IsRunningAsAdministrator())
                {
                    StartupTaskLaunchResult result = await StartElevatedScheduledTaskForSetupAsync();
                    if (result == StartupTaskLaunchResult.Ready)
                    {
                        runtimeReady = true;
                        return;
                    }
                    if (result == StartupTaskLaunchResult.Pending)
                        throw new TimeoutException("The elevated QuickZoom instance has not reported readiness. Retry to check it again.");
                }

                if (context == null)
                {
                    if (!startupMaintenanceComplete)
                    {
                        await Task.Run(() => InitializeStartupMaintenance(exePath));
                        startupMaintenanceComplete = true;
                    }
                    ErrorLog.WriteAlways("Startup", $"Starting {AppInfo.DisplayVersion} before setup completion from {exePath}");
                    context = new TrayContext();
                    context.ThreadExit += closeSetup;
                }
                await context.WaitForStartupReadyAsync();
                runtimeReady = true;
            });

            if (!runtimeReady) return;
            // The wizard's modal loop has already been serving the hooks and
            // tray. Continue with the same runtime, without restarting it.
            if (context is { IsStartupReady: true })
            {
                context.ThreadExit -= closeSetup;
                Application.Run(context);
            }
        }
        catch (Exception ex)
        {
            ErrorLog.WriteCrash("Setup.ApplicationRun", ex);
            Environment.ExitCode = 1;
            MessageBox.Show(T("Error.MagnifierInit"), T("Common.AppName"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            context?.Dispose();
        }
    }

    private static bool TryAcquireSingleInstanceMutex()
    {
        try
        {
            bool createdNew;
            var mutex = new Mutex(initiallyOwned: true, name: SingleInstanceMutexName, createdNew: out createdNew);
            _singleInstanceMutex = mutex;
            if (!createdNew)
            {
                mutex.Dispose();
                _singleInstanceMutex = null;
                return false;
            }

            return true;
        }
        catch
        {
            ErrorLog.Write("Startup", "Could not acquire the single-instance mutex. Startup was stopped to avoid duplicate runtimes.");
            return false;
        }
    }

    private static void ReleaseSingleInstanceMutex()
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch
        {
            // Ignore shutdown races.
        }

        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
    }

    private static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Elevation", ex);
            return false;
        }
    }

    private static int InstallStartupTaskForSetup(string? targetUser)
    {
        if (!IsRunningAsAdministrator()) return 1;
        string? source = GetExecutablePath();
        if (!InstalledAppService.IsStandalonePayload(source)) return 3;
        string user = string.IsNullOrWhiteSpace(targetUser) ? GetCurrentWindowsUserName() : targetUser;
        if (string.IsNullOrWhiteSpace(user)) return 1;
        try
        {
            using var transaction = InstalledAppService.TryAcquireInstallTransaction(out _);
            if (transaction == null) return 1;
            StartupTaskInfo previous = StartupTaskService.ReadForInstall();
            if (!string.IsNullOrWhiteSpace(previous.UserId) && !StartupTaskService.UserMatches(previous.UserId, user))
                return 2;
            if (!CanReplaceTask(previous, user)) return 1;

            // Do not discard any directory still referenced by a task, even
            // after an interrupted install or rollback.
            InstalledAppService.DiscardPendingInstalls(previous.ExecutePath);
            if (previous.Status == StartupTaskStatus.Ready) return 0;
            if (!InstalledAppService.TryPrepareInstalledPayload(source!, out string staged, out _))
                return 1;

            try
            {
                return CommitStartupUpdate(
                    register: () => RegisterStartupTask(staged, user, previous),
                    verify: () => StartupTaskService.IsReadyForCurrentBuild(staged, user, out _),
                    commit: () => InstalledAppService.TryCommitInstalledPayload(staged, out _),
                    rollback: () => RollbackStartupTask(staged, user, previous)) ? 0 : 1;
            }
            finally
            {
                StartupTaskService.InvalidateCache();
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Write("FirstRunSetup.Startup", ex);
            return 1;
        }
    }

    private static bool CanReplaceTask(StartupTaskInfo previous, string user) =>
        previous.Status == StartupTaskStatus.Missing ||
        (previous.Status != StartupTaskStatus.Unknown && previous.IsManagedDefinition &&
         !string.IsNullOrWhiteSpace(previous.DefinitionXml) && !string.IsNullOrWhiteSpace(user) &&
         StartupTaskService.UserMatches(previous.UserId, user));

    private static bool CommitStartupUpdate(Func<bool> register, Func<bool> verify, Func<bool> commit, Action rollback)
    {
        bool published = false;
        try
        {
            published = register() && verify() && commit();
            return published;
        }
        finally
        {
            if (!published) rollback();
        }
    }

    private static bool RegisterStartupTask(string staged, string user, StartupTaskInfo previous)
    {
        if (!InstalledAppService.IsSecureInstallPath(staged)) return false;
        // Recheck the snapshot after copying the payload. A foreign or edited
        // definition must not be overwritten merely because the name matches.
        StartupTaskInfo current = StartupTaskService.ReadForInstall();
        if (!CanReplaceTask(current, user) || current.DefinitionXml != previous.DefinitionXml) return false;
        return RegisterTaskDefinition(staged, previous.Status != StartupTaskStatus.Missing,
            path => WriteStartupTaskDefinition(path, staged, user));
    }

    private static void RollbackStartupTask(string staged, string user, StartupTaskInfo previous)
    {
        StartupTaskInfo current = StartupTaskService.ReadForInstall(staged);
        if (current.Status == StartupTaskStatus.Unknown) return; // retain the pending copy for recovery
        if (PathsEqual(current.ExecutePath, staged))
        {
            if (!CanReplaceTask(current, user)) return;
            bool reverted = previous.Status == StartupTaskStatus.Missing
                ? RunSchedulerCommand("/Delete /TN " + QuoteArgument(StartupTaskService.ElevatedStartupTaskName) + " /F")
                : RegisterTaskDefinition(staged, overwrite: true,
                    path => File.WriteAllText(path, previous.DefinitionXml!, Encoding.Unicode));
            if (!reverted)
            {
                ErrorLog.Write("StartupTaskInstall.Rollback", "Startup rollback could not complete.");
                return;
            }
            current = StartupTaskService.ReadForInstall();
        }
        if (current.Status != StartupTaskStatus.Unknown)
            InstalledAppService.DiscardPendingInstalls(current.ExecutePath);
    }

    private static bool RegisterTaskDefinition(string staged, bool overwrite, Action<string> write)
    {
        string path = Path.Combine(Path.GetDirectoryName(staged)!, Guid.NewGuid().ToString("N") + ".task.xml");
        try
        {
            write(path);
            return RunSchedulerCommand("/Create /TN " + QuoteArgument(StartupTaskService.ElevatedStartupTaskName) +
                " /XML " + QuoteArgument(path) + (overwrite ? " /F" : ""));
        }
        finally
        {
            try { File.Delete(path); }
            catch (Exception ex) { ErrorLog.Write("StartupTaskInstall.Cleanup", ex); }
        }
    }

    private static bool RunSchedulerCommand(string arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
            Arguments = arguments,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using Process? process = Process.Start(startInfo);
        if (process == null) return false;
        process.StandardInput.Close();
        return ProcessOutput.TryRead(process, 15000, out _, out _) && process.ExitCode == 0;
    }

    private static void WriteStartupTaskDefinition(string path, string installedExePath, string currentUser)
    {
        // Finish and close the writer before schtasks.exe opens the XML. A live
        // write handle causes ERROR_SHARING_VIOLATION even with FileShare.Read.
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var settings = new XmlWriterSettings { Encoding = Encoding.Unicode, Indent = true };
        using (XmlWriter writer = XmlWriter.Create(stream, settings))
        {
            CreateStartupTaskDefinition(installedExePath, currentUser).Save(writer);
        }
        stream.Flush(flushToDisk: true);
    }

    private static XDocument CreateStartupTaskDefinition(string installedExePath, string currentUser)
    {
        XNamespace taskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        return new XDocument(
            new XDeclaration("1.0", "utf-16", null),
            new XElement(taskNamespace + "Task",
                new XAttribute("version", "1.3"),
                new XElement(taskNamespace + "RegistrationInfo",
                    new XElement(taskNamespace + "Description", StartupTaskService.TaskDescription)),
                new XElement(taskNamespace + "Triggers",
                    new XElement(taskNamespace + "LogonTrigger",
                        new XElement(taskNamespace + "Enabled", true),
                        new XElement(taskNamespace + "UserId", currentUser))),
                new XElement(taskNamespace + "Principals",
                    new XElement(taskNamespace + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(taskNamespace + "UserId", currentUser),
                        new XElement(taskNamespace + "LogonType", "InteractiveToken"),
                        new XElement(taskNamespace + "RunLevel", "HighestAvailable"))),
                new XElement(taskNamespace + "Settings",
                    new XElement(taskNamespace + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(taskNamespace + "DisallowStartIfOnBatteries", false),
                    new XElement(taskNamespace + "StopIfGoingOnBatteries", false),
                    new XElement(taskNamespace + "StartWhenAvailable", true),
                    new XElement(taskNamespace + "ExecutionTimeLimit", "PT0S"),
                    new XElement(taskNamespace + "Priority", StartupTaskPriority)),
                new XElement(taskNamespace + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(taskNamespace + "Exec",
                        new XElement(taskNamespace + "Command", installedExePath),
                        new XElement(taskNamespace + "Arguments", ElevatedFlag)))));
    }

    private static bool TryStartElevatedScheduledTask()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
            Arguments = "/Run /TN \"" + StartupTaskService.ElevatedStartupTaskName + "\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        try
        {
            using var process = Process.Start(startInfo);
            if (process == null)
            {
                return false;
            }

            if (!ProcessOutput.TryRead(process, 3000, out string output, out string error))
            {
                ErrorLog.Write("StartupTaskRun", "Timed out while starting the elevated scheduled task.");
                return false;
            }

            bool success = process.ExitCode == 0;
            if (!success)
            {
                ErrorLog.Write("StartupTaskRun", "Could not start the elevated scheduled task. StdOut: " + output + " StdErr: " + error);
            }

            return success;
        }
        catch (Exception ex)
        {
            ErrorLog.Write("StartupTaskRun", ex);
            return false;
        }
    }

    private enum StartupTaskLaunchResult
    {
        Failed,
        Ready,
        Pending
    }

    private static StartupTaskLaunchResult StartElevatedScheduledTaskAndVerify()
    {
        if (!StartupTaskService.IsReadyForCurrentBuild(out string? targetExePath)) return StartupTaskLaunchResult.Failed;
        IDisposable? yielding = StartupHandoff.MarkYielding();
        if (yielding == null) return StartupTaskLaunchResult.Failed;
        bool replacementReady = false;
        bool launcherOwnsMutex = false;
        ReleaseSingleInstanceMutex();
        try
        {
            replacementReady = TryStartElevatedScheduledTask() &&
                WaitForOtherQuickZoomInstance(targetExePath, timeoutMs: 15000, pollMs: 250);
            if (!replacementReady)
                ErrorLog.Write("StartupTaskRun", "The startup task did not signal a ready replacement within the launch deadline.");
        }
        catch (Exception ex)
        {
            ErrorLog.Write("StartupTaskRun", ex);
        }
        finally
        {
            if (!replacementReady && _singleInstanceMutex == null)
            {
                launcherOwnsMutex = TryAcquireSingleInstanceMutex();
            }
            CompleteStartupYielding(yielding, replacementReady, launcherOwnsMutex);
        }

        StartupTaskLaunchResult result = GetStartupTaskLaunchResult(replacementReady, launcherOwnsMutex);
        if (result == StartupTaskLaunchResult.Pending)
            ErrorLog.Write("StartupTaskRun", "Another QuickZoom process still owns startup. The launcher is exiting without starting a duplicate runtime.");
        return result;
    }

    private static async Task<StartupTaskLaunchResult> StartElevatedScheduledTaskForSetupAsync()
    {
        StartupTaskInfo target = await StartupTaskService.GetStatusInfoAsync(forceRefresh: true);
        if (target.Status != StartupTaskStatus.Ready || string.IsNullOrWhiteSpace(target.ExecutePath))
            return StartupTaskLaunchResult.Failed;
        IDisposable? yielding = StartupHandoff.MarkYielding();
        if (yielding == null) return StartupTaskLaunchResult.Failed;
        bool replacementReady = false;
        bool launcherOwnsMutex = false;
        ReleaseSingleInstanceMutex();
        try
        {
            // Only the blocking process operations run in the background; the
            // mutex belongs to the setup UI thread before and after this await.
            replacementReady = await Task.Run(() => TryStartElevatedScheduledTask() &&
                WaitForOtherQuickZoomInstance(target.ExecutePath, timeoutMs: 15000, pollMs: 100));
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Setup.StartupTaskRun", ex);
        }
        finally
        {
            if (!replacementReady) launcherOwnsMutex = TryAcquireSingleInstanceMutex();
            CompleteStartupYielding(yielding, replacementReady, launcherOwnsMutex, keepLauncherYielding: true);
        }
        return GetStartupTaskLaunchResult(replacementReady, launcherOwnsMutex);
    }

    private static StartupTaskLaunchResult GetStartupTaskLaunchResult(bool replacementReady, bool launcherOwnsMutex)
        => replacementReady ? StartupTaskLaunchResult.Ready :
            launcherOwnsMutex ? StartupTaskLaunchResult.Failed : StartupTaskLaunchResult.Pending;

    private static void CompleteStartupYielding(IDisposable marker, bool replacementReady, bool launcherOwnsMutex,
        bool keepLauncherYielding = false)
    {
        if ((replacementReady && !keepLauncherYielding) || launcherOwnsMutex)
        {
            marker.Dispose();
            return;
        }

        // Older versions still check this marker during launch arbitration.
        _startupYieldingMarker = marker;
    }

    private static string? GetExecutablePath()
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            exePath = Application.ExecutablePath;
        }

        return string.IsNullOrWhiteSpace(exePath) ? null : exePath;
    }

    private static bool HasArg(string[] args, string value)
    {
        foreach (string arg in args)
        {
            if (string.Equals(arg, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string GetCurrentWindowsUserName()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return identity.Name;
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Elevation", ex);
            return string.Empty;
        }
    }

    private static string? GetArgValue(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
            {
                return string.IsNullOrWhiteSpace(args[i + 1]) ? null : args[i + 1];
            }
        }

        return null;
    }

    private static string QuoteArgument(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "\"\"";
        }

        if (value.IndexOfAny([' ', '\t', '\n', '\r', '"']) < 0)
        {
            return value;
        }

        var quoted = new StringBuilder();
        quoted.Append('"');
        int backslashCount = 0;
        foreach (char c in value)
        {
            if (c == '\\')
            {
                backslashCount++;
                continue;
            }

            if (c == '"')
            {
                quoted.Append('\\', (backslashCount * 2) + 1);
                quoted.Append('"');
                backslashCount = 0;
                continue;
            }

            if (backslashCount > 0)
            {
                quoted.Append('\\', backslashCount);
                backslashCount = 0;
            }

            quoted.Append(c);
        }

        if (backslashCount > 0)
        {
            quoted.Append('\\', backslashCount * 2);
        }

        quoted.Append('"');
        return quoted.ToString();
    }

    private static bool WaitForOtherQuickZoomInstance(string? expectedExePath, int timeoutMs, int pollMs)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds <= timeoutMs)
        {
            if (HasOtherQuickZoomInstance(expectedExePath, requireReady: true))
            {
                return true;
            }

            Thread.Sleep(pollMs);
        }

        return false;
    }

    private static bool HasOtherQuickZoomInstance(string? expectedExePath, bool requireReady = false)
    {
        using Process currentProcess = Process.GetCurrentProcess();
        bool ready = false;
        foreach (Process otherProcess in Process.GetProcessesByName(currentProcess.ProcessName))
        {
            using (otherProcess)
            {
                if (ready || !TryGetSameSessionQuickZoomProcessPath(currentProcess, otherProcess, out string? otherExePath))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(expectedExePath) && !PathsEqual(otherExePath, expectedExePath))
                {
                    continue;
                }

                ready = !requireReady || StartupHandoff.IsReady(otherProcess);
            }
        }

        return ready;
    }

    private static bool TryGetSameSessionQuickZoomProcessPath(Process currentProcess, Process otherProcess, out string otherExePath)
    {
        otherExePath = string.Empty;
        if (otherProcess.Id == currentProcess.Id)
        {
            return false;
        }

        try
        {
            if (otherProcess.SessionId != currentProcess.SessionId || otherProcess.HasExited)
            {
                return false;
            }
        }
        catch
        {
            return false;
        }

        string? path = TryGetProcessExecutablePath(otherProcess);
        if (string.IsNullOrWhiteSpace(path) || !LooksLikeQuickZoomExecutable(path))
        {
            return false;
        }

        otherExePath = path;
        return true;
    }

    private static bool LooksLikeQuickZoomExecutable(string exePath)
    {
        try
        {
            return string.Equals(Path.GetFileName(exePath), "QuickZoom.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string? TryGetProcessExecutablePath(Process process)
    {
        try
        {
            IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, inheritHandle: false, process.Id);
            if (handle != IntPtr.Zero)
            {
                try
                {
                    int size = 1024;
                    var buffer = new StringBuilder(size);
                    if (QueryFullProcessImageName(handle, 0, buffer, ref size) && size > 0)
                    {
                        string path = buffer.ToString(0, size);
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            return Path.GetFullPath(path);
                        }
                    }
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
        }
        catch
        {
            // Fall through to the slower MainModule path.
        }

        try
        {
            if (process.MainModule?.FileName is string path && !string.IsNullOrWhiteSpace(path))
            {
                return Path.GetFullPath(path);
            }
        }
        catch
        {
            // Ignore access failures.
        }

        return null;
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
}
