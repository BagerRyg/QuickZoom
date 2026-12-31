using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

internal static class PersistenceReleaseChecks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(Assembly assembly, string root)
    {
        CheckReplacementRetry(assembly, root);
        Type type = assembly.GetType("QuickZoom.TrayContext", true)!;
        CheckBlockedWriter(type, root);
        foreach (bool strict in new[] { false, true })
        {
            using var context = (IDisposable)type.GetConstructors()[0].Invoke([null, true, false, Keys.None]);
            void Set(string name, object? value) => type.GetField(name, Instance)!.SetValue(context, value);
            T Get<T>(string name) => (T)type.GetField(name, Instance)!.GetValue(context)!;
            object? Call(string name, params object?[] values) => type.GetMethod(name, Instance)!.Invoke(context, values);
            string path = Path.Combine(root, "slow-save-" + strict + ".json");
            File.WriteAllText(path, "{\"StepPercent\":30}");
            Set("_settingsPath", path);
            Set("_screenshotMode", false);
            Set("_runtimeStopped", true);
            Call("LoadSettings");
            Set("_strictDataMode", strict);
            Set("_stepPercent", 84);
            Call("SaveSettings");
            using var held = new ManualResetEventSlim();
            Task slowWriter = Task.Run(() =>
            {
                lock (Get<object>("_settingsWriteSync"))
                {
                    held.Set();
                    Thread.Sleep(1250);
                }
            });
            try
            {
                if (!held.Wait(TimeSpan.FromSeconds(5))) throw new Exception("Slow save setup timed out.");
                Call("OnSettingsSaveTimerTick", null, EventArgs.Empty);
                Call("FlushSettingsSave");
                using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(path));
                if (saved.RootElement.GetProperty("StepPercent").GetInt32() != 84 ||
                    saved.RootElement.GetProperty("StrictDataMode").GetBoolean() != strict)
                    throw new Exception("Shutdown returned before the slow in-flight settings save completed.");
                Console.WriteLine("PASS: shutdown preserves an in-flight save within its grace period; strict=" + strict);
            }
            finally
            {
                slowWriter.GetAwaiter().GetResult();
                Get<Task?>("_settingsSaveTask")?.GetAwaiter().GetResult();
                Set("_screenshotMode", true);
                Set("_runtimeStopped", false);
            }
        }
    }

    private static void CheckBlockedWriter(Type type, string root)
    {
        using var context = (IDisposable)type.GetConstructors()[0].Invoke([null, true, false, Keys.None]);
        void Set(string name, object value) => type.GetField(name, Instance)!.SetValue(context, value);
        object Get(string name) => type.GetField(name, Instance)!.GetValue(context)!;
        void Call(string name) => type.GetMethod(name, Instance)!.Invoke(context, null);
        string path = Path.Combine(root, "blocked-save.json");
        File.WriteAllText(path, "{}");
        Set("_settingsPath", path);
        Set("_screenshotMode", false);
        Set("_runtimeStopped", true);
        Call("LoadSettings");
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task blocker = Task.Run(() =>
        {
            lock (Get("_settingsWriteSync"))
            {
                held.Set();
                release.Wait(TimeSpan.FromSeconds(6));
            }
        });
        try
        {
            if (!held.Wait(TimeSpan.FromSeconds(5))) throw new Exception("Could not stall test writer.");
            Call("SaveSettings");
            Call("QueueSettingsSave");
            Task writer = (Task)Get("_settingsSaveTask");
            for (int step = 1; step <= 100; step++)
            {
                Set("_stepPercent", step);
                Call("SaveSettings");
                Call("QueueSettingsSave");
                if (!ReferenceEquals(writer, Get("_settingsSaveTask"))) throw new Exception("Another writer was queued.");
            }
            Stopwatch watch = Stopwatch.StartNew();
            Call("FlushSettingsSave");
            if (watch.Elapsed >= TimeSpan.FromSeconds(3) || writer.IsCompleted || File.ReadAllText(path) != "{}")
                throw new Exception("The UI waited on the filesystem after its shutdown deadline.");
            release.Set();
            if (!writer.Wait(TimeSpan.FromSeconds(5))) throw new Exception("Writer did not finish after release.");
            using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(path));
            if (saved.RootElement.GetProperty("StepPercent").GetInt32() != 100)
                throw new Exception("The latest edit was lost.");
            Console.WriteLine("PASS: blocked I/O uses one writer, bounds shutdown and commits only up to the latest revision");
        }
        finally
        {
            release.Set();
            blocker.GetAwaiter().GetResult();
            Set("_screenshotMode", true);
            Set("_runtimeStopped", false);
        }
    }

    private static void CheckReplacementRetry(Assembly assembly, string root)
    {
        MethodInfo write = assembly.GetType("QuickZoom.FilePersistence", true)!
            .GetMethod("WriteAllTextAtomic", BindingFlags.Static | BindingFlags.NonPublic)!;
        string path = Path.Combine(root, "sharing-retry.json");
        File.WriteAllText(path, "original");
        using var held = new ManualResetEventSlim();
        Task reader = Task.Run(() =>
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            held.Set();
            Thread.Sleep(100);
        });
        if (!held.Wait(TimeSpan.FromSeconds(5))) throw new Exception("File sharing test setup timed out.");
        try { write.Invoke(null, [path, "updated"]); }
        finally { reader.GetAwaiter().GetResult(); }
        if (File.ReadAllText(path) != "updated") throw new Exception("A temporary file lock lost the settings save.");
        Console.WriteLine("PASS: atomic replacement recovers from a temporary sharing violation");

        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bool rejected = false;
            try { write.Invoke(null, [path, "must-not-replace"]); }
            catch (TargetInvocationException ex) when (ex.InnerException is IOException) { rejected = true; }
            if (!rejected || File.ReadAllText(path) != "updated")
                throw new Exception("An exhausted sharing retry did not preserve the original settings.");
        }
        if (Directory.GetFiles(root, "sharing-retry.json.*.tmp").Length != 0)
            throw new Exception("An exhausted atomic save left temporary files behind.");
        Console.WriteLine("PASS: persistent sharing violations fail cleanly and preserve the previous file");
    }
}
