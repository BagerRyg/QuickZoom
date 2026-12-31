using System.Drawing;
using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

internal static class NativeRecoveryChecks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(Assembly assembly, string root)
    {
        Type type = assembly.GetType("QuickZoom.TrayContext", true)!;
        using var context = (IDisposable)type.GetConstructors()[0].Invoke([null, true, false, Keys.None]);
        void Set(string name, object? value) => type.GetField(name, Instance)!.SetValue(context, value);
        T Get<T>(string name) => (T)type.GetField(name, Instance)!.GetValue(context)!;
        object? Call(string name, params object?[] values) => type.GetMethod(name, Instance)!.Invoke(context, values);

        int reconnects = 0;
        Action reconnect = () => reconnects++;
        Set("_lastInputPumpTick", 1000L);
        Call("CheckInputPump", 1500L, reconnect);
        Check(reconnects == 0, "an active UI pump keeps its hook registrations");
        Set("_enableKeyPressed", true);
        Call("CheckInputPump", 3500L, reconnect);
        Call("CheckInputPump", 4000L, reconnect);
        Check(reconnects == 1 && !Get<bool>("_enableKeyPressed"),
            "a stalled pump reconnects once and clears stale input without waiting for a hook callback");

        using var recovery = new System.Windows.Forms.Timer();
        Set("_trayRecoveryTimer", recovery);
        Set("_coreRuntimeInitialized", true);
        Set("_zoomPercent", 250);
        Set("_invertColors", true);
        int trayAttempts = 0, prompts = 0;
        Func<bool> unavailable = () => ++trayAttempts == 1 ? throw new InvalidOperationException() : false;
        Func<bool> retry = () => { prompts++; return true; };
        Call("ScheduleTrayIconRecovery");
        for (int i = 0; i < 10; i++) Call("TryRecoverTray", unavailable, retry);
        Check(!Get<bool>("_startupInitialized") && trayAttempts == 10 && prompts == 1 && recovery.Enabled &&
            !Get<bool>("_invertColors") && Get<int>("_zoomPercent") == 100,
            "a thrown tray add and rejected registrations reset effects and offer a bounded retry");
        Call("TryRecoverTray", (Func<bool>)(() => true), retry);
        Check(Get<bool>("_startupInitialized") && !recovery.Enabled && prompts == 1,
            "only a confirmed shell registration completes startup");
        Call("ClearTrayReadiness");
        Set("_coreRuntimeInitialized", false);
        Set("_trayRecoveryTimer", null);

        Check(type.GetMethod("TryApplyTransparentSystemCursors", Instance) == null &&
            type.GetMethod("CreateTransparentCursor", BindingFlags.Static | BindingFlags.NonPublic) == null,
            "wiggle never creates or installs transparent system cursors");
        foreach (bool strict in new[] { false, true })
        {
            Set("_strictDataMode", strict);
            Set("_cursorEnhancementEnabled", false);
            Set("_cursorEnhancementApplied", true);
            int attempts = 0;
            Set("_restoreSystemCursors", (Func<bool>)(() => ++attempts >= 3));
            Set("_cursorSpotlightVisibleUntilTick", Environment.TickCount64 - 1);
            Call("HandleCursorSpotlightTick");
            Call("StopCursorSpotlight");
            Check(attempts == 0 && Get<bool>("_cursorEnhancementApplied"),
                "spotlight expiry does not reset a shared cursor scheme, strict=" + strict);

            Call("RestoreSystemCursorAtShutdown");
            Check(attempts == 3 && !Get<bool>("_cursorEnhancementApplied"),
                "shutdown retries transient enhancement restore failures, strict=" + strict);
            Set("_cursorEnhancementApplied", true);
            attempts = 0;
            Set("_restoreSystemCursors", (Func<bool>)(() => { attempts++; return false; }));
            Call("RestoreSystemCursorAtShutdown");
            Check(attempts == 3 && Get<bool>("_cursorEnhancementApplied"),
                "shutdown bounds permanent restore failures and preserves pending state, strict=" + strict);
            Set("_restoreSystemCursors", (Func<bool>)(() => true));
            Call("RestoreSystemCursorAtShutdown");
        }

        Screen current = Screen.AllScreens[0];
        Screen stale = (Screen)typeof(object).GetMethod("MemberwiseClone", Instance)!.Invoke(current, null)!;
        typeof(Screen).GetField("_bounds", Instance)!.SetValue(stale, new Rectangle(-5000, -4000, 320, 200));
        Set("_lockedScreen", stale);
        Call("EnsureLockedScreenStillValid");
        Check(ReferenceEquals(Get<Screen>("_lockedScreen"), current) && Get<Screen>("_lockedScreen").Bounds == current.Bounds,
            "display recovery refreshes the locked monitor snapshot after resolution or position changes");
        typeof(Screen).GetField("_deviceName", Instance)!.SetValue(stale, "missing-display-for-test");
        Set("_lockedScreen", stale);
        Call("EnsureLockedScreenStillValid");
        Check(Get<Screen?>("_lockedScreen") == null, "display recovery releases a removed locked monitor");

        Call("NotifyMagnifierInitializationFailure");
        Check(Get<bool>("_magnifierFailureNotificationPending"),
            "magnifier creation errors queue a notification without blocking an input callback");
        Set("_runtimeStopped", true);
        Application.DoEvents();
        Check(!Get<bool>("_magnifierFailureNotificationPending"),
            "queued magnifier failure notifications are discarded after shutdown without showing a dialog");
        Set("_runtimeStopped", false);
        CheckMagnifierFailureRecovery(type, context);
        CheckDisplayTransitions(type, context);
        CheckInputMapping(type, context);
        CheckFullscreenRecovery(type, context);
    }

    private static void CheckInputMapping(Type type, object context)
    {
        var setter = type.GetField("_setInputTransform", Instance)!;
        var parameters = setter.FieldType.GetMethod("Invoke")!.GetParameters()
            .Select(p => Expression.Parameter(p.ParameterType)).ToArray();
        int calls = 0;
        bool accept = true;
        bool Record(bool enabled, object source, object destination)
        {
            calls++;
            static Rectangle Bounds(object rect)
            {
                int Side(string name) => (int)rect.GetType().GetField(name)!.GetValue(rect)!;
                return Rectangle.FromLTRB(Side("left"), Side("top"), Side("right"), Side("bottom"));
            }
            if (enabled && (Bounds(source) != new Rectangle(-940, -100, 2240, 900) ||
                            Bounds(destination) != new Rectangle(-1920, -250, 4480, 1800)))
                throw new Exception("Fullscreen input was mapped to a different source.");
            return accept;
        }
        var invoke = Expression.Invoke(Expression.Constant((Func<bool, object, object, bool>)Record),
            parameters[0], Expression.Convert(parameters[1], typeof(object)), Expression.Convert(parameters[2], typeof(object)));
        setter.SetValue(context, Expression.Lambda(setter.FieldType, invoke, parameters).Compile());
        var access = type.GetField("_hasUiAccess", Instance)!;
        bool Map(float mag) => (bool)type.GetMethod("MapFullscreenInput", Instance)!.Invoke(context,
            [new Rectangle(-1920, -250, 4480, 1800), mag, 20, 25])!;
        access.SetValue(context, false);
        Check(Map(2f) && calls == 0, "ordinary builds leave global input mapping untouched");
        access.SetValue(context, true);
        Check(Map(2f) && calls == 1, "UIAccess input and visual offsets agree across a negative origin");
        accept = false;
        Check(!Map(1f) && calls == 4, "failed input reset retries are bounded");
        accept = true;
        Check(Map(1f) && calls == 5 && Map(1f) && calls == 5, "input mapping resets once after recovery");
        access.SetValue(context, false);
    }

    private static void CheckDisplayTransitions(Type type, object context)
    {
        void Set(string name, object? value) => type.GetField(name, Instance)!.SetValue(context, value);
        T Get<T>(string name) => (T)type.GetField(name, Instance)!.GetValue(context)!;
        object? Call(string name, params object?[] values) => type.GetMethod(name, Instance)!.Invoke(context, values);
        object Mode(string field, string name) => Enum.Parse(type.GetField(field, Instance)!.FieldType, name);
        Screen FakeScreen(string name, Rectangle bounds)
        {
            Screen screen = (Screen)typeof(object).GetMethod("MemberwiseClone", Instance)!.Invoke(Screen.AllScreens[0], null)!;
            typeof(Screen).GetField("_bounds", Instance)!.SetValue(screen, bounds);
            typeof(Screen).GetField("_deviceName", Instance)!.SetValue(screen, name);
            return screen;
        }

        var a = FakeScreen("A", new Rectangle(0, 0, 2560, 1440));
        var b = FakeScreen("B", new Rectangle(2560, 1200, 1080, 1920));
        var c = FakeScreen("C", new Rectangle(-1920, -250, 1920, 1080));
        var selected = new List<Screen> { a, b };
        var screens = new List<Screen> { a, b, c };
        Set("_cachedOrderedScreens", screens);
        Set("_autoSwitchMonitor", false);
        Set("_lockedScreen", c);
        Check(Call("ResolveActiveScreen", selected, new Point(-15, 5)) == a &&
              Call("ResolveActiveScreen", selected, new Point(2700, 1500)) == a,
              "lock outside the selection is replaced by a stable eligible display");

        Set("_autoSwitchMonitor", true);
        Set("_lensSize", 360);
        Set("_centerCursor", true);
        var source = type.GetMethod("BuildLensSourceRect", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var screen in screens)
        foreach (float zoom in new[] { 1f, 1.01f, 1.3f, 2f, 4f, 7.5f })
        foreach (int x in new[] { 0, 45, screen.Bounds.Width / 2, screen.Bounds.Width - 1 })
        foreach (int y in new[] { 0, 45, screen.Bounds.Height / 2, screen.Bounds.Height - 1 })
        {
            var pointer = new Point(screen.Bounds.X + x, screen.Bounds.Y + y);
            var lens = (Rectangle)Call("BuildLensBounds", pointer, screen.Bounds)!;
            object rect = source.Invoke(null, [screen.Bounds, pointer, lens, zoom])!;
            int Side(string field) => (int)rect.GetType().GetField(field)!.GetValue(rect)!;
            if (!screen.Bounds.Contains(Rectangle.FromLTRB(Side("left"), Side("top"), Side("right"), Side("bottom"))) ||
                Side("left") + (int)Math.Floor((pointer.X - lens.Left) / (double)zoom) != pointer.X ||
                Side("top") + (int)Math.Floor((pointer.Y - lens.Top) / (double)zoom) != pointer.Y)
                throw new InvalidOperationException("The pixel under the pointer moved in the lens.");
        }
        Check(true, "lens preserves the click target at edges, corners and negative origins (288 cases)");

        // All fullscreen setters are substituted. Never apply a real desktop effect.
        Set("_setFullscreenColorEffect", (Func<bool, bool>)(_ => true));
        int offsetX = 0, offsetY = 0;
        Set("_setFullscreenTransform", (Func<float, int, int, bool>)((_, x, y) => { offsetX = x; offsetY = y; return true; }));
        Type pointType = type.GetNestedType("POINT", BindingFlags.NonPublic)!;
        foreach (Point point in new[] { new Point(1400, 1100), new Point(3000, 1900), new Point(-800, -70) })
        {
            object p = Activator.CreateInstance(pointType)!;
            pointType.GetField("X")!.SetValue(p, point.X);
            pointType.GetField("Y")!.SetValue(p, point.Y);
            Call("ApplyFullscreenTransform", p, 2f, screens);
            Check(screens.Single(s => s.Bounds.Contains(point)).Bounds.Contains(
                (point.X - offsetX) * 2, (point.Y - offsetY) * 2),
                "centered fullscreen projection stays on a physical monitor " + point);
        }

        using var animation = new System.Windows.Forms.Timer();
        Set("_animTimer", animation);
        Set("_zoomPercent", 200);
        Set("_animTargetPercent", 400);
        Set("_maxPercent", 150);
        animation.Start();
        Call("ClampZoom");
        Check(!animation.Enabled && Get<int>("_zoomPercent") == 150 && Get<int>("_animTargetPercent") == 150,
            "lowering maximum zoom settles the animation at the new cap");
        Set("_animTargetPercent", 100);
        animation.Start();
        Call("SuspendPerMonitorTracking");
        Call("ResumePerMonitorTracking");
        Check(!animation.Enabled && Get<int>("_zoomPercent") == 100, "menu interruption completes the pending return to 1x");
        Set("_animTimer", null);

        Set("_magActive", true);
        Set("_zoomMode", Mode("_zoomMode", "Lens"));
        Set("_invertColors", true);
        Set("_enabled", false);
        Set("_followCursor", true);
        Check((bool)Call("ShouldRunFollowTimer")!, "inverted 1x lens still follows when zoom is disabled");
        Set("_followCursor", false);
        Set("_suspendPerMonitorTrackingForShellUi", true);
        Check((bool)Call("ShouldRunFollowTimer")!, "paused shell suspension still polls for recovery");
        Set("_suspendPerMonitorTrackingForShellUi", false);
        Set("_magActive", false);
        Set("_invertColors", false);
    }

    private static void CheckFullscreenRecovery(Type type, object context)
    {
        void Set(string name, object? value) => type.GetField(name, Instance)!.SetValue(context, value);
        T Get<T>(string name) => (T)type.GetField(name, Instance)!.GetValue(context)!;
        object? Call(string name, params object?[] values) => type.GetMethod(name, Instance)!.Invoke(context, values);
        Set("_initializeMagnification", (Func<bool>)(() => false));
        Set("_uninitializeMagnification", (Func<bool>)(() => true));
        Set("_zoomPercent", 150);
        Call("EnsureMag", true);
        Check(!Get<bool>("_magActive") && Get<int>("_zoomPercent") == 100 &&
            Get<bool>("_magnifierFailureNotificationPending"), "failed initial acquisition resets state and posts an alert");

        var point = Activator.CreateInstance(type.GetNestedType("POINT", BindingFlags.NonPublic)!)!;
        foreach (string operation in new[] { "transform", "color" })
        {
            Set("_magActive", true);
            Set("_useFullscreenBackend", true);
            Set("_zoomPercent", 200);
            Set("_invertColors", true);
            int identity = 0, neutral = 0;
            Set("_setFullscreenTransform", (Func<float, int, int, bool>)((zoom, _, _) =>
                zoom == 1 ? ++identity > 1 : operation != "transform"));
            Set("_setFullscreenColorEffect", (Func<bool, bool>)(invert =>
                invert ? operation != "color" : ++neutral > 1));
            Call("ApplyFullscreenTransform", point, 2f, new List<Screen> { Screen.FromPoint(Point.Empty) });
            Check(!Get<bool>("_magActive") && !Get<bool>("_invertColors") &&
                Get<int>("_zoomPercent") == 100 && identity == 2 && neutral == 2,
                "failed fullscreen " + operation + " retries both neutralizations");
        }

        int resets = 0;
        Set("_magActive", true);
        Set("_useFullscreenBackend", true);
        Set("_setFullscreenTransform", (Func<float, int, int, bool>)((_, _, _) => { resets++; return false; }));
        Call("DisableMagAndReset");
        Check(Get<bool>("_magActive") && Get<bool>("_useFullscreenBackend") &&
            Get<bool>("_magnifierResetPending") && resets == 3, "permanent identity failure retains ownership and bounds retries");
        Set("_setFullscreenTransform", (Func<float, int, int, bool>)((_, _, _) => true));
        Set("_uninitializeMagnification", (Func<bool>)(() => false));
        Call("DisableMagAndReset");
        Check(Get<bool>("_magActive") && !Get<bool>("_useFullscreenBackend") &&
            Get<bool>("_magnifierResetPending"), "failed teardown retains the pending engine without reapplying fullscreen");
        Set("_uninitializeMagnification", (Func<bool>)(() => true));
        Call("DisableMagAndReset");
        Check(!Get<bool>("_magActive") && !Get<bool>("_magnifierResetPending"), "a later teardown can complete");
        Set("_runtimeStopped", true);
        Application.DoEvents();
        Set("_runtimeStopped", false);
    }

    private static void CheckMagnifierFailureRecovery(Type type, object context)
    {
        void Set(string name, object? value) => type.GetField(name, Instance)!.SetValue(context, value);
        T Get<T>(string name) => (T)type.GetField(name, Instance)!.GetValue(context)!;
        object? Call(string name, params object?[] values) => type.GetMethod(name, Instance)!.Invoke(context, values);
        Type apiType = type.GetNestedType("MagnifierWindowApi", BindingFlags.NonPublic)!;
        Type pointType = type.GetNestedType("POINT", BindingFlags.NonPublic)!;
        object point = Activator.CreateInstance(pointType)!;
        Screen screen = Screen.FromPoint(Point.Empty);
        var windows = Get<IDictionary>("_monitorWindows");

        foreach (bool strict in new[] { false, true })
        foreach (bool overlay in new[] { false, true })
        foreach (string operation in new[] { "SetColorEffect", "SetTransform", "SetSource", "SetFilterList", "Move" })
        {
            Set("_strictDataMode", strict);
            Set("_zoomMode", Enum.Parse(type.GetField("_zoomMode", Instance)!.FieldType, overlay ? "Lens" : "Fullscreen"));
            Set("_followCursor", true);
            Set("_displaySelectionMode", Enum.Parse(type.GetField("_displaySelectionMode", Instance)!.FieldType, "AllDisplays"));
            Set("_lensShape", Enum.Parse(type.GetField("_lensShape", Instance)!.FieldType, "Rectangle"));
            Set("_smoothedLensCenter", null);
            Set("_cachedSelectedScreens", new List<Screen> { screen });
            Set("_monitorLayoutDirty", operation == "Move");
            Set("_lastShellUiTrackingCheckTick", long.MaxValue);
            Set("_useFullscreenBackend", false);
            Set("_magActive", true);
            Set("_zoomPercent", 200);
            int uninitialized = 0;
            Set("_uninitializeMagnification", (Func<bool>)(() => { uninitialized++; return true; }));

            Rectangle bounds = overlay ? (Rectangle)Call("BuildLensBounds", Point.Empty, screen.Bounds)! : screen.Bounds;
            Type windowType = type.GetNestedType(overlay ? "OverlayMagnifierWindow" : "MonitorMagnifierWindow", BindingFlags.NonPublic)!;
            Type hostType = type.GetNestedType(overlay ? "OverlayMagnifierHostForm" : "MonitorMagnifierHostForm", BindingFlags.NonPublic)!;
            // Bypass native creation and Show; only an ordinary hidden Form exists.
            object window = RuntimeHelpers.GetUninitializedObject(windowType);
            using var host = (Form)Activator.CreateInstance(hostType, [bounds])!;
            windowType.GetField("_host", Instance)!.SetValue(window, host);
            windowType.GetField("_magnifierHandle", Instance)!.SetValue(window, new IntPtr(1));
            object api = Activator.CreateInstance(apiType, nonPublic: true)!;
            foreach (FieldInfo field in apiType.GetFields())
            {
                ParameterExpression[] parameters = field.FieldType.GetMethod("Invoke")!.GetParameters()
                    .Select(parameter => Expression.Parameter(parameter.ParameterType, parameter.Name)).ToArray();
                bool result = field.Name != operation && !(operation == "Move" && field.Name == "SetColorEffect");
                field.SetValue(api, Expression.Lambda(field.FieldType, Expression.Constant(result), parameters).Compile());
            }
            int moves = 0;
            if (operation == "Move")
                apiType.GetField("Move")!.SetValue(api, (Func<IntPtr, int, int, int, int, bool, bool>)((_, _, _, _, _, _) =>
                {
                    moves++;
                    return false;
                }));
            int destroyed = 0;
            apiType.GetField("Destroy")!.SetValue(api, (Func<IntPtr, bool>)(_ => { destroyed++; return true; }));
            windowType.GetField("_native", Instance)!.SetValue(window, api);

            if (overlay)
            {
                windowType.GetField("_lastBounds", Instance)!.SetValue(window, operation == "Move" ? Rectangle.Empty : bounds);
                windowType.GetField("_lastSize", Instance)!.SetValue(window, operation == "Move" ? Size.Empty : bounds.Size);
                windowType.GetField("_lastShape", Instance)!.SetValue(window, Get<object>("_lensShape"));
                Set("_overlayWindow", window);
            }
            else
            {
                if (operation == "Move") host.Size = new Size(100, 100);
                windows.Add(screen.DeviceName, window);
            }

            if (operation == "SetFilterList")
            {
                bool accepted = overlay
                    ? (bool)windowType.GetMethod("ExcludeFromSource")!.Invoke(window, null)!
                    : (bool)Call("ApplyMagnifierFilterLists")!;
                Check(!accepted, "failed magnifier source exclusion is reported: overlay=" + overlay);
                Call("HandleMagnifierFailure");
            }
            else if (overlay)
            {
                Call("ApplyOverlayTransform", point);
            }
            else
            {
                Call("ApplyTransformAtPoint", point, 2f);
            }

            Check(!Get<bool>("_magActive") && Get<int>("_zoomPercent") == 100 && host.IsDisposed &&
                (operation != "Move" || moves == 1) &&
                destroyed == 1 && uninitialized == 1 && windows.Count == 0 && Get<object?>("_overlayWindow") == null,
                "native magnifier failure removes its host and resets zoom: " + operation + "; overlay=" + overlay + "; strict=" + strict);
            Set("_runtimeStopped", true);
            Application.DoEvents(); // Discards deferred error notification; no dialog appears.
            Set("_runtimeStopped", false);
        }
    }

    private static void Check(bool passed, string description)
    {
        Console.WriteLine((passed ? "PASS: " : "FAIL: ") + description);
        if (!passed) throw new InvalidOperationException(description);
    }
}
