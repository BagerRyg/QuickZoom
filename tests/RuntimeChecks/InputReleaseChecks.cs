using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class InputReleaseChecks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(Assembly assembly, string root)
    {
        Type type = assembly.GetType("QuickZoom.TrayContext", true)!;
        using var context = (IDisposable)type.GetConstructors()[0].Invoke([null, true, false, Keys.None]);
        void Set(string name, object? value) => type.GetField(name, Instance)!.SetValue(context, value);
        T Get<T>(string name) => (T)type.GetField(name, Instance)!.GetValue(context)!;
        MethodInfo callback = type.GetMethod("KeyboardHookCallbackCore", Instance)!;
        Type dataType = type.GetNestedType("KBDLLHOOKSTRUCT", BindingFlags.NonPublic)!;
        IntPtr dataPointer = Marshal.AllocHGlobal(Marshal.SizeOf(dataType));
        var replayResults = new Queue<uint>();
        var deliveredKeys = new HashSet<int>();
        int replayCalls = 0;
        try
        {
            // This constructor installs no hooks or magnifier. All replay calls
            // use an in-memory sender so these checks never inject native input.
            Set("_shortcutInputSender", (Func<Array, uint>)Replay);
            Set("_settingsPath", Path.Combine(root, "input-release.json"));
            Set("_suppressShortcutKeystrokes", false);
            Set("_enableKey", Keys.ControlKey);
            Set("_followCursorKey", Keys.F);
            Set("_invertKey", Keys.I);
            Set("_enabled", false);
            Set("_invertEnabled", false);
            var suppressedKeys = Get<HashSet<int>>("_suppressedShortcutKeyUps");

            foreach (bool strict in new[] { false, true })
            {
                Set("_strictDataMode", strict);
                Set("_suppressShortcutKeystrokes", false);
                Set("_enableKey", Keys.ControlKey);
                Send(Keys.LControlKey, keyUp: false);
                Send(Keys.RMenu, keyUp: false);
                Check(Get<bool>("_enableKeyPressed") && Get<bool>("_altGrPressed"),
                    "Ctrl/AltGr sequence starts with both states tracked; strict=" + strict);
                Send(Keys.LControlKey, keyUp: true);
                Check(!Get<bool>("_enableKeyPressed") && !Get<bool>("_controlKeyPressed"),
                    "releasing Ctrl while AltGr is held clears the enable key; strict=" + strict);
                Send(Keys.RMenu, keyUp: true);
                Check(!Get<bool>("_altGrPressed"), "releasing AltGr clears its state; strict=" + strict);

                // Seed a consumed shortcut rather than invoking its live action.
                suppressedKeys.Add((int)Keys.F);
                Set("_followCursorKeyPressed", true);
                Check(Send(Keys.F, keyUp: false) == (IntPtr)1,
                    "shortcut repeats remain suppressed after the enable key is released; strict=" + strict);
                Check(Send(Keys.F, keyUp: true) == (IntPtr)1 &&
                    !Get<bool>("_followCursorKeyPressed") && suppressedKeys.Count == 0,
                    "shortcut release clears its consumed state; strict=" + strict);

                Send(Keys.LControlKey, keyUp: false);
                Send(Keys.RMenu, keyUp: false);
                suppressedKeys.Add((int)Keys.I);
                Set("_invertKeyPressed", true);
                Check(Send(Keys.I, keyUp: false) == (IntPtr)1,
                    "a consumed shortcut cannot leak repeats while AltGr is held; strict=" + strict);
                Check(Send(Keys.I, keyUp: true) == (IntPtr)1 &&
                    !Get<bool>("_invertKeyPressed") && suppressedKeys.Count == 0,
                    "AltGr does not skip consumed shortcut release bookkeeping; strict=" + strict);
                Send(Keys.RMenu, keyUp: true);
                Send(Keys.LControlKey, keyUp: true);
                Check(!Get<bool>("_enableKeyPressed") && !Get<bool>("_controlKeyPressed") &&
                    !Get<bool>("_altGrPressed"),
                    "reverse modifier release order also clears every state; strict=" + strict);

                foreach (var keys in new[]
                {
                    (Keys.ControlKey, Keys.LControlKey, Keys.RControlKey),
                    (Keys.ShiftKey, Keys.LShiftKey, Keys.RShiftKey),
                    (Keys.Menu, Keys.LMenu, Keys.RMenu),
                    (Keys.LWin, Keys.LWin, Keys.RWin)
                })
                foreach (bool suppress in new[] { false, true })
                foreach (bool originalReleasedFirst in new[] { false, true })
                foreach (bool usedByQuickZoom in new[] { false, true })
                {
                    Set("_enableKey", keys.Item1);
                    Set("_suppressShortcutKeystrokes", suppress);
                    Send(keys.Item2, keyUp: false);
                    if (suppress && usedByQuickZoom) Set("_enableKeyUsedByQuickZoom", true);
                    Send(keys.Item3, keyUp: false);
                    Send(originalReleasedFirst ? keys.Item2 : keys.Item3, keyUp: true);
                    Check(Get<bool>("_enableKeyPressed") &&
                        (keys.Item1 != Keys.ControlKey || Get<bool>("_controlKeyPressed")),
                        "the other modifier remains held: " + keys.Item1 + "; suppress=" + suppress +
                        "; original-first=" + originalReleasedFirst + "; used=" + usedByQuickZoom + "; strict=" + strict);
                    Send(originalReleasedFirst ? keys.Item3 : keys.Item2, keyUp: true);
                    Check(!Get<bool>("_enableKeyPressed") && !Get<bool>("_controlKeyPressed") &&
                        !Get<bool>("_enableKeyDownSuppressed") && deliveredKeys.Count == 0,
                        "both modifier releases balance forwarded and replayed input; strict=" + strict);
                }

                Set("_enableKey", Keys.ControlKey);
                Set("_suppressShortcutKeystrokes", true);
                foreach (uint sent in new uint[] { 0, 1, 2 })
                {
                    replayResults.Enqueue(sent);
                    Check(Send(Keys.LControlKey, keyUp: false) == (IntPtr)1,
                        "the initial enable down is withheld for replay; strict=" + strict);
                    IntPtr currentDown = Send(Keys.B, keyUp: false);
                    Check((currentDown == (IntPtr)1) == (sent == 2) &&
                        Get<bool>("_replayedEnableKeyDown") == (sent > 0),
                        "chord replay tracks exactly the inserted prefix: " + sent + "/2; strict=" + strict);
                    Send(Keys.B, keyUp: true);
                    Send(Keys.LControlKey, keyUp: true);
                    Check(deliveredKeys.Count == 0 && !Get<bool>("_enableKeyPressed"),
                        "partial chord replay leaves no delivered key held: " + sent + "/2; strict=" + strict);

                    replayResults.Enqueue(sent);
                    Send(Keys.LControlKey, keyUp: false);
                    IntPtr enableUp = Send(Keys.LControlKey, keyUp: true);
                    Check((enableUp == (IntPtr)1) == (sent != 1) && deliveredKeys.Count == 0,
                        "a partial tap replay is completed by the physical key-up: " + sent + "/2; strict=" + strict);
                }

                Set("_suppressShortcutKeystrokes", false);
                Send(Keys.LControlKey, keyUp: false);
                Send(Keys.RControlKey, keyUp: false);
                type.GetMethod("ResetTrackedModifierKeys", Instance)!.Invoke(context, null);
                Check(Get<HashSet<int>>("_pressedEnableKeys").Count == 0 &&
                    Get<HashSet<int>>("_pressedControlKeys").Count == 0 &&
                    !Get<bool>("_enableKeyPressed") && !Get<bool>("_controlKeyPressed"),
                    "modifier reset clears physical tracking as well as public state; strict=" + strict);
                Send(Keys.LControlKey, keyUp: true);
                Send(Keys.RControlKey, keyUp: true);
            }
            Check(replayCalls > 0 && replayResults.Count == 0 && deliveredKeys.Count == 0,
                "all simulated replay outcomes were consumed without native input or stuck keys");
            CheckSideButtons();
        }
        finally
        {
            Marshal.FreeHGlobal(dataPointer);
        }

        void CheckSideButtons()
        {
            // Call the hook core directly. Disable the native magnifier and replace
            // SendInput so neither test actions nor replay reach the desktop.
            int starts = 0, stops = 0;
            Set("_initializeMagnification", (Func<bool>)(() => { starts++; return false; }));
            Set("_uninitializeMagnification", (Func<bool>)(() => { stops++; return true; }));
            Set("_smoothZoom", false);
            Set("_stepPercent", 30);
            Set("_enabled", true);
            Set("_invertEnabled", true);
            Set("_invertColors", false);
            Set("_zoomPercent", 100);
            Set("_followCursor", true);
            void Mode(string mode) => Set("_shortcutInputMode",
                Enum.Parse(type.GetNestedType("ShortcutInputMode", BindingFlags.NonPublic)!, mode));
            Mode("Both");
            object? Call(string name, params object?[] values) => type.GetMethod(name, Instance)!.Invoke(context, values);
            Type roleType = type.GetNestedType("ShortcutKeyRole", BindingFlags.NonPublic)!;
            bool Rejected(string role, Keys key)
            {
                object result = Call("GetShortcutValidation", Enum.Parse(roleType, role), key)!;
                return result.GetType().GetProperty("Level")!.GetValue(result)!.ToString() == "Error";
            }

            var clicks = new List<(uint Button, uint Flags)>();
            IntPtr marker = (IntPtr)type.GetField("ShortcutReplayExtraInfo", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            Set("_shortcutInputSender", (Func<Array, uint>)(inputs =>
            {
                foreach (object input in inputs)
                {
                    object union = input.GetType().GetField("data")!.GetValue(input)!;
                    object mouse = union.GetType().GetField("mouse")!.GetValue(union)!;
                    object Field(string name) => mouse.GetType().GetField(name)!.GetValue(mouse)!;
                    if ((uint)input.GetType().GetField("type")!.GetValue(input)! != 0 || (IntPtr)Field("dwExtraInfo") != marker)
                        throw new Exception("Mouse replay was not marked.");
                    clicks.Add(((uint)Field("mouseData"), (uint)Field("dwFlags")));
                }
                return (uint)inputs.Length;
            }));
            Type mouseType = type.GetNestedType("MSLLHOOKSTRUCT", BindingFlags.NonPublic)!;
            bool Mouse(int message, int value = 0, bool replay = false)
            {
                object data = Activator.CreateInstance(mouseType)!;
                mouseType.GetField("mouseData")!.SetValue(data, value << 16);
                if (replay) mouseType.GetField("dwExtraInfo")!.SetValue(data, marker);
                IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf(mouseType));
                try
                {
                    Marshal.StructureToPtr(data, pointer, false);
                    return (IntPtr)Call("HookCallbackCore", 0, (IntPtr)message, pointer)! == (IntPtr)1;
                }
                finally { Marshal.FreeHGlobal(pointer); }
            }

            void Reconcile(long elapsed, Func<int, bool> isDown) =>
                Call("ReconcileActivation", Get<long>("_lastActivationUse") + elapsed, isDown);
            bool OrdinaryClicksPass() => !Mouse(0x201) && !Mouse(0x202) && !Mouse(0x204) && !Mouse(0x205);

            Set("_enableKey", Keys.Menu);
            Set("_suppressShortcutKeystrokes", false);
            Send(Keys.LMenu, keyUp: false);
            Reconcile(125, vk => vk == (int)Keys.LMenu);
            Check(Get<bool>("_enableKeyPressed"), "a physically held activation remains available");
            Check(Mouse(0x201), "activation consumes the initial gesture press");
            Reconcile(250, _ => false);
            Check(!Get<bool>("_enableKeyPressed") && OrdinaryClicksPass(),
                "a missed activation release cannot keep swallowing clicks");
            Set("_suppressShortcutKeystrokes", true);
            Send(Keys.LMenu, keyUp: false);
            Reconcile(250, _ => false);
            Check(Get<bool>("_enableKeyPressed"), "a withheld modifier has time to complete a gesture");
            Reconcile(5000, _ => false);
            Check(!Get<bool>("_enableKeyPressed") && OrdinaryClicksPass() && Send(Keys.LMenu, keyUp: true) == (IntPtr)1,
                "a lost priority release expires safely, including a late release");
            Set("_enableKey", Keys.XButton1);
            Mouse(0x20B, 1);
            Reconcile(5001, _ => false);
            Check(OrdinaryClicksPass() && Mouse(0x20C, 1) && clicks.Count == 0,
                "stale side button releases without navigation or trapped clicks");
            Mouse(0x20B, 1);
            Call("ClearHeldInput");
            Check(!Get<bool>("_enableKeyPressed") && OrdinaryClicksPass(), "session changes release held activation");

            foreach (int id in new[] { 1, 2 })
            {
                Keys activation = id == 1 ? Keys.XButton1 : Keys.XButton2;
                Keys action = id == 1 ? Keys.XButton2 : Keys.XButton1;
                Mode(id == 1 ? "Both" : "MouseOnly");
                Set("_enableKey", activation);
                Set("_invertKey", action);
                Set("_followCursorKey", Keys.F);
                Keys captured = Keys.None;
                Set("_captureSideButton", (Func<Keys, bool>)(key => { captured = key; return true; }));
                Check(Mouse(0x20B, id) && captured == activation && Mouse(0x20C, id) && !Get<bool>("_enableKeyPressed"),
                    "capture takes precedence over an existing side binding " + id);
                Set("_captureSideButton", null);
                Check(!Rejected("Enable", activation) && Rejected("Invert", activation) &&
                    Rejected("FollowCursor", action) && Rejected("Enable", action) && Rejected("Invert", Keys.F),
                    "conflicts are rejected in all three binding roles " + id);
                Check(Mouse(0x20B, id) && Mouse(0x20A, 60) && Mouse(0x20A, 60) && Mouse(0x20A, 20) &&
                    Mouse(0x20C, id) && !Get<bool>("_enableKeyPressed") && Get<int>("_wheelDeltaRemainder") == 0 &&
                    clicks.Count == 0 && Get<int>("_zoomPercent") == 100, "wheel input returns before rendering " + id);
                Application.DoEvents();
                Check(Get<int>("_zoomPercent") == 130, "high-resolution wheel steps zoom after release " + id);
                Check(Mouse(0x20B, id) && Mouse(0x20A, -120) && Mouse(0x20C, id), "side + wheel down consumed " + id);
                Application.DoEvents();
                Check(Get<int>("_zoomPercent") == 100, "side + wheel down zooms out " + id);
                foreach (int releasedFirst in new[] { id, 3 - id })
                {
                    Check(Mouse(0x20B, id) && Mouse(0x20B, 3 - id) && Mouse(0x20B, 3 - id) &&
                        Mouse(0x20C, releasedFirst) && Mouse(0x20C, 3 - releasedFirst) &&
                        clicks.Count == 0, $"side inversion consumes both releases, activation {id}, released first {releasedFirst}");
                    Application.DoEvents();
                    Check(Get<bool>("_invertColors"), "side inversion fires once " + id);
                    Set("_invertColors", false);
                }
                Check(Mouse(0x20B, id) && clicks.Count == 0 && Mouse(0x20C, id) &&
                    clicks.SequenceEqual([((uint)id, 0x80u), ((uint)id, 0x100u)]),
                    "a plain side tap replays exactly one matching Back or Forward click " + id);
                Mouse(0x20B, id, true);
                Mouse(0x20C, id, true);
                Check(clicks.Count == 2 && !Get<bool>("_enableKeyPressed"), "replayed side events cannot recurse");
                clicks.Clear();
            }
            Mode("MouseOnly");
            Set("_enableKey", Keys.XButton1);
            Set("_invertKey", Keys.I);
            Set("_suppressShortcutKeystrokes", true);
            Set("_autoDisableAt100", true);
            Set("_stepPercent", 46);
            for (int cycle = 0; cycle < 100; cycle++)
            {
                int before = starts;
                if (!Mouse(0x20B, 1) || !Mouse(0x20A, 120) || !Mouse(0x207, 0) || !Mouse(0x207, 0) ||
                    !Mouse(0x208, 0) || starts != before || Get<bool>("_invertColors"))
                    throw new Exception("Mouse hook ran native work or leaked a middle click.");
                Application.DoEvents();
                if (Get<int>("_zoomPercent") != 146 || !Get<bool>("_invertColors") || starts != before + 1)
                    throw new Exception("Queued zoom and inversion should render together.");
                Mouse(0x20A, -120);
                Application.DoEvents();
                Set("_magActive", true); // Only the stubbed teardown runs at 100%.
                if (!Mouse(0x207, 0) || !Mouse(0x20C, 1) || !Mouse(0x208, 0) || stops != cycle)
                    throw new Exception("Releasing activation first leaked input or ran teardown in the hook.");
                Application.DoEvents();
                if (Get<int>("_zoomPercent") != 100 || Get<bool>("_invertColors") ||
                    Get<bool>("_magActive") || Get<bool>("_enableKeyPressed") || stops != cycle + 1)
                    throw new Exception("Magnification did not reset after the final inversion.");
            }
            Check(clicks.Count == 0, "100 Mouse 4 zoom and middle-click cycles defer native work and never navigate");

            Mode("Both");
            Set("_enableKey", Keys.Menu);
            Set("_zoomMode", Enum.Parse(type.GetField("_zoomMode", Instance)!.FieldType, "Fullscreen"));
            Set("_zoomPercent", 200);
            string ZoomMode() => Get<object>("_zoomMode").ToString()!;
            int beforeSwitch = starts;
            bool released = false;
            Set("_initializeMagnification", (Func<bool>)(() =>
            {
                // Native work may pump a key-up before it returns.
                if (starts++ == beforeSwitch) released = Send(Keys.Z, true) == (IntPtr)1;
                return false;
            }));
            Send(Keys.LMenu, false);
            Check(Send(Keys.Z, false) == (IntPtr)1 && Send(Keys.Z, false) == (IntPtr)1 &&
                starts == beforeSwitch && ZoomMode() == "Fullscreen",
                "Alt+Z and its repeat return before changing the magnifier");
            Application.DoEvents();
            Check(released && !Get<bool>("_zoomModeCycleKeyPressed") &&
                starts == beforeSwitch + 1 && ZoomMode() == "Docked",
                "a Z release during the switch is consumed and clears the held key");
            Check(Send(Keys.Z, false) == (IntPtr)1 && Send(Keys.LMenu, true) == (IntPtr)1 &&
                Send(Keys.Z, true) == (IntPtr)1 && ZoomMode() == "Docked",
                "a second Alt+Z works even when Alt is released first");
            Application.DoEvents();
            Check(ZoomMode() == "Lens" && Get<int>("_zoomPercent") == 200,
                "the second press reaches Lens without changing zoom");

            Send(Keys.LMenu, false);
            Check(Mouse(0x201, 0) && Mouse(0x204, 0) && Mouse(0x202, 0) && Mouse(0x205, 0) &&
                ZoomMode() == "Lens" && starts == beforeSwitch + 2,
                "the mouse mode shortcut also defers the switch");
            Send(Keys.LMenu, true);
            Application.DoEvents();
            Check(ZoomMode() == "Fullscreen", "the mouse shortcut completes the mode cycle");
            Send(Keys.LMenu, false);
            for (int i = 0; i < 2; i++)
            {
                Send(Keys.Z, false);
                Send(Keys.Z, true);
            }
            Mouse(0x20A, 120);
            Send(Keys.LMenu, true);
            Application.DoEvents();
            Check(ZoomMode() == "Lens" && starts == beforeSwitch + 4 && Get<int>("_zoomPercent") == 246,
                "two rapid mode presses and wheel zoom apply together once");

            Set("_suppressShortcutKeystrokes", false);
            Set("_enableKey", Keys.ControlKey);
            Set("_invertKey", Keys.XButton1);
            Set("_followCursorKey", Keys.XButton2);
            Mode("KeyboardOnly");
            Send(Keys.LControlKey, false);
            Check(!Mouse(0x20B, 2) && !Mouse(0x20C, 2) && Get<bool>("_followCursor"),
                "keyboard-only mode leaves side-button actions to the active app");
            Send(Keys.LControlKey, true);
            Mode("Both");
            Send(Keys.LControlKey, false);
            Check(Mouse(0x20B, 2) && Mouse(0x20C, 2) && !Get<bool>("_followCursor"),
                "keyboard activation plus a side button toggles following");
            Send(Keys.LControlKey, true);
            Check(Rejected("Invert", Keys.RControlKey) && Rejected("Enable", Keys.Z) &&
                Rejected("FollowCursor", Keys.Add) && Rejected("Invert", Keys.MButton),
                "modifier aliases and built-in inputs cannot be double-bound");

            string path = Get<string>("_settingsPath");
            File.WriteAllText(path, JsonSerializer.Serialize(Call("CreateSettingsSnapshot")));
            Set("_invertKey", Keys.I);
            Set("_followCursorKey", Keys.F);
            Call("LoadSettings");
            Check(Get<Keys>("_invertKey") == Keys.XButton1 && Get<Keys>("_followCursorKey") == Keys.XButton2,
                "side-button action bindings survive a settings round trip");
            File.WriteAllText(path, """{"EnableKey":5,"InvertKey":5,"FollowCursorKey":5}""");
            Call("LoadSettings");
            Check(Get<Keys>("_enableKey") == Keys.XButton1 && Get<Keys>("_invertKey") == Keys.I &&
                Get<Keys>("_followCursorKey") == Keys.F, "duplicate saved side bindings recover to distinct keys");
            Type setup = assembly.GetType("QuickZoom.FirstRunSetup", true)!;
            const BindingFlags stat = BindingFlags.Static | BindingFlags.NonPublic;
            object initial = setup.GetMethod("ReadInitialSelection", stat)!.Invoke(null, [path])!;
            setup.GetMethod("SaveSelection", stat)!.Invoke(null, [initial, path]);
            using var saved = JsonDocument.Parse(File.ReadAllText(path));
            Check(saved.RootElement.GetProperty("EnableKey").GetInt32() == 5 &&
                saved.RootElement.GetProperty("InvertKey").GetInt32() == (int)Keys.I &&
                saved.RootElement.GetProperty("FollowCursorKey").GetInt32() == (int)Keys.F,
                "replaying setup preserves the side activation and repairs duplicate actions");
        }

        IntPtr Send(Keys key, bool keyUp)
        {
            object data = Activator.CreateInstance(dataType)!;
            dataType.GetField("vkCode")!.SetValue(data, (uint)key);
            Marshal.StructureToPtr(data, dataPointer, false);
            IntPtr result = (IntPtr)callback.Invoke(context, [0, (IntPtr)(keyUp ? 0x0101 : 0x0100), dataPointer])!;
            if (result != (IntPtr)1) RecordDelivered((int)key, keyUp);
            return result;
        }

        uint Replay(Array inputs)
        {
            replayCalls++;
            uint sent = replayResults.Count > 0 ? replayResults.Dequeue() : (uint)inputs.Length;
            for (int index = 0; index < sent; index++)
            {
                object input = inputs.GetValue(index)!;
                object union = input.GetType().GetField("data")!.GetValue(input)!;
                object keyboard = union.GetType().GetField("keyboard")!.GetValue(union)!;
                int key = (ushort)keyboard.GetType().GetField("wVk")!.GetValue(keyboard)!;
                uint flags = (uint)keyboard.GetType().GetField("dwFlags")!.GetValue(keyboard)!;
                RecordDelivered(key, (flags & 0x0002) != 0);
            }
            return sent;
        }

        void RecordDelivered(int key, bool keyUp)
        {
            if (keyUp) deliveredKeys.Remove(key);
            else deliveredKeys.Add(key);
        }
    }

    private static void Check(bool value, string description)
    {
        if (!value) throw new Exception("FAIL: " + description);
        Console.WriteLine("PASS: " + description);
    }
}
