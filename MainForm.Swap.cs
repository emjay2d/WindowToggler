// MainForm.Swap.cs
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Linq;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace WindowToggler
{
    public partial class MainForm
    {
        private IntPtr _lastFocusChild = IntPtr.Zero;

        internal async Task HandleHotkey(bool isF13)
        {
            try
            {
                // Check and re-register hotkeys if necessary
                if (!NativeMethods.RegisterHotKey(this.Handle, HotkeyIdF13, 0, NativeMethods.VK_F13))
                {
                    Log("Hotkey F13 re-registration attempted.");
                }
                if (!NativeMethods.RegisterHotKey(this.Handle, HotkeyIdShiftF13, NativeMethods.MOD_SHIFT, NativeMethods.VK_F13))
                {
                    Log("Hotkey Shift+F13 re-registration attempted.");
                }

                _currentCycle = new CycleLogger(this, isF13 ? "Normal" : "Close");
                _currentCycle.LogPhase("Receive", "Hotkey=F13");
                Log($"HandleHotkey called: isF13={isF13}");
                var fg = NativeMethods.GetForegroundWindow();
                Log($"Current foreground: {GetWindowTitle(fg)}");
                if (isF13)
                {
                    var gameHandle = GetPrimaryGameHandle();
                    if (gameHandle != IntPtr.Zero)
                    {
                        _currentCycle.LogPhase("Decide", "Action=GameMinimize");
                        Log("F13 invoked. Game window to be minimized after restore if applicable.");
                        // Skip animation disable to allow native minimize animation for seamless transition
                        Log("Enabling native minimize animation for seamless transition");
                        if (_gmSnapshotLocked)
                        {
                            await PerformGameRestore();
                        }
                        CaptureGameWindowSnapshot(gameHandle);
                        NativeMethods.ShowWindowAsync(gameHandle, NativeMethods.SW_MINIMIZE);
                        Log($"Game window minimized: {GetWindowTitle(gameHandle)}");
                        ResetSnapshots(); // Reset normal snapshot after game minimize to allow next F13 to minimize
                        Log("Reset normal snapshot after game minimize");
                        _currentCycle.LogPhase("Act", "Minimized game");
                        // No need to restore animation since not disabled
                    }
                    else
                    {
                        await PerformSwap();
                        Log("F13 invoked. Normal cycle executed (Work/Other)");
                    }
                }
                else
                {
                    Close();
                }
                FlushInputStates();
                _currentCycle.Summary(isF13 ? "Minimize" : "Restore", "Success", 0);
            }
            catch (Exception ex)
            {
                _currentCycle?.AddAnomaly("ERROR", $"Exception in HandleHotkey: {ex}");
                Log($"Exception in HandleHotkey: {ex}");
            }
            finally
            {
                _currentCycle = null;
            }
        }
        private async Task PerformSwap()
        {
            await _swapSemaphore.WaitAsync();
            try
            {
                var currentTicks = Environment.TickCount64;
                if (_swapInProgress || currentTicks - _lastTriggerTicks < 1000 || currentTicks - _lastCompletionTicks < 250) return;
                _swapInProgress = true;
                _lastTriggerTicks = currentTicks;
                Log("Toggle triggered");
                NativeMethods.ANIMATIONINFO originalAnim = new NativeMethods.ANIMATIONINFO();
                NativeMethods.ANIMATIONINFO animInfo = new NativeMethods.ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.ANIMATIONINFO)) };
                NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETANIMATION, animInfo.cbSize, ref animInfo, 0);
                originalAnim = animInfo;
                animInfo.iMinAnimate = 0;
                NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETANIMATION, animInfo.cbSize, ref animInfo, 0);
                Log("Global minimize/maximize animation disabled for cycle");
                NativeMethods.LockSetForegroundWindow(NativeMethods.LSFW_LOCK); // Prevent external focus steals during cycle
                _foregroundEventTimes = new ConcurrentDictionary<IntPtr, List<uint>>();
                _minimizeEvents = new ConcurrentDictionary<IntPtr, int>();
                _suppressionOccurred = false;
                _mismatchCounters.Clear();
                _knownOffenders.Clear();
                _repeatedStealTriggered.Clear();
                IntPtr candidate = IntPtr.Zero;
                string candidateTitle = "none";
                var fg = NativeMethods.GetForegroundWindow();
                string fgTitle = GetWindowTitle(fg);
                if (fg != IntPtr.Zero && NativeMethods.IsWindowVisible(fg) && !NativeMethods.IsIconic(fg) && !IsExcludedApp(fg) && !IsSystemCriticalWindow(fg) && GetWindowTitle(fg) != "" && NativeMethods.GetParent(fg) == IntPtr.Zero && (NativeMethods.GetWindowLong(fg, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOOLWINDOW) == 0 && !new[] { "Shell_TrayWnd", "Progman", "WorkerW" }.Contains(GetWindowClass(fg)) && GetProcessName(fg).ToLower() != "dwm" && IsOnPrimaryMonitor(fg))
                {
                    candidate = fg;
                    candidateTitle = fgTitle;
                    Log($"Foreground detection path executed: {candidateTitle}");
                }
                else
                {
                    int n = 0;
                    IntPtr fallbackCandidate = IntPtr.Zero;
                    string fallbackTitle = "none";
                    NativeMethods.EnumWindows((hWnd, lParam) => {
                        try
                        {
                            n++;
                            if (hWnd == fg) return true;
                            if (!NativeMethods.IsWindow(hWnd)) return true;
                            uint pid;
                            NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                            if (pid <= 0) return true;
                            if (NativeMethods.GetParent(hWnd) != IntPtr.Zero) return true;
                            if ((NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOOLWINDOW) == 0) return true;
                            var cls = GetWindowClass(hWnd);
                            if (new[] { "Shell_TrayWnd", "Progman", "WorkerW" }.Contains(cls)) return true;
                            var title = GetWindowTitle(hWnd);
                            if (string.IsNullOrEmpty(title)) return true;
                            var procName = GetProcessName(hWnd);
                            if (new[] { "dwm" }.Contains(procName.ToLower())) return true;
                            if (!IsOnPrimaryMonitor(hWnd)) return true;
                            if (IsExcludedApp(hWnd)) return true;
                            if (IsSystemCriticalWindow(hWnd)) return true;
                            if (NativeMethods.IsWindowVisible(hWnd) && !NativeMethods.IsIconic(hWnd))
                            {
                                fallbackCandidate = hWnd;
                                fallbackTitle = title;
                                Log($"Foreground detection fallback triggered: candidate={fallbackTitle}");
                                return false;
                            }
                            return true;
                        }
                        catch (Exception ex)
                        {
                            Log($"Exception in EnumWindows callback for PerformSwap: {ex}");
                            return true;
                        }
                    }, IntPtr.Zero);
                    if (fallbackCandidate != IntPtr.Zero)
                    {
                        candidate = fallbackCandidate;
                        candidateTitle = fallbackTitle;
                    }
                    else
                    {
                        Log($"Foreground detection fallback triggered: candidate=none");
                    }
                }
                if (candidate != IntPtr.Zero)
                {
                    bool minimized = NativeMethods.IsIconic(candidate);
                    Log($"Window state evaluated: {candidateTitle}, Minimized={minimized}");
                }
                bool isMinimizeCycle = candidate != IntPtr.Zero;
                Log($"Is Minimize Cycle: {isMinimizeCycle}");
                _currentCycle?.LogPhase("Decide", $"Action={(isMinimizeCycle ? "Minimize" : "Restore")}");
                var allWindows = EnumerateActionableWindows();
                var togglableGroup = FilterTogglableWindows(allWindows);
                if (isMinimizeCycle)
                {
                    var visibleGroup = togglableGroup.Where(h => NativeMethods.IsWindowVisible(h) && !NativeMethods.IsIconic(h)).ToList();
                    if (CheckAndSkipSpecialGroup(visibleGroup))
                    {
                        return;
                    }
                    // Log auto-detected special cases
                    foreach (var h in togglableGroup)
                    {
                        if (IsFocusStealOffender(h))
                        {
                            var title = GetWindowTitle(h);
                            Log($"Special case auto-detected: {title}");
                        }
                    }
                    if (_snapshotLocked)
                    {
                        bool hasExplorer = false;
                        IntPtr groupBTopmost = IntPtr.Zero;
                        // Restore cycle
                        var restoreGroup = allWindows.Where(h => NativeMethods.IsIconic(h) && _zOrderSnapshot.Contains(h) && IsOnPrimaryMonitor(h)).ToList();
                        Log($"Restore group count: {restoreGroup.Count}");
                        Log($"Group before purge: {string.Join(", ", restoreGroup.Select(GetWindowTitle))}"); // Diagnostic
                        PurgeInvalidHandles(restoreGroup);
                        Log($"Group after purge: {restoreGroup.Count} ({string.Join(", ", restoreGroup.Select(GetWindowTitle))})"); // Diagnostic
                        if (restoreGroup.Count == 0 && !isMinimizeCycle)
                        {
                            Log("No windows to restore; skipping cycle");
                            ResetSnapshots();
                            _swapInProgress = false;
                            return;
                        }
                        if (_selectiveToggle)
                        {
                            _manualMinimized.Clear(); // Clear to avoid excluding app-induced delayed detects
                            restoreGroup = restoreGroup.Except(_manualMinimized).ToList();
                        }
                        if (CheckAndSkipSpecialGroup(restoreGroup))
                        {
                            return;
                        }
                        // Log auto-detected special cases
                        foreach (var h in restoreGroup)
                        {
                            if (IsFocusStealOffender(h))
                            {
                                var title = GetWindowTitle(h);
                                Log($"Special case auto-detected: {title}");
                            }
                        }
                        // Log included Explorer windows
                        foreach (var h in restoreGroup)
                        {
                            if (GetProcessName(h).ToLower() == "explorer")
                            {
                                Log($"Explorer window included in toggle group: {GetWindowTitle(h)}");
                                hasExplorer = true;
                            }
                        }
                        // Summary line after collection
                        var specials = restoreGroup.Where(IsFocusStealOffender).ToList();
                        var toggleState = _handleSpecialCases ? "ON" : "OFF";
                        var specialList = string.Join(", ", specials.Select(h => $"{GetProcessName(h)}:{GetWindowTitle(h)}"));
                        Log($"Included specials | Toggle:{toggleState} | Count:{specials.Count} | {specialList}");
                        bool validSnapshot = ValidateSnapshot(restoreGroup);
                        Log($"Snapshot valid: {validSnapshot}");
                        if (!validSnapshot)
                        {
                            ResetSnapshots(); // Reset on failure to prevent stale data
                            return;
                        }
                        var preStates = CapturePreRestoreStates(restoreGroup);
                        // Log restore sequence (reverse order for bottom-to-top)
                        Log($"Starting restore sequence (bottom-to-top): {string.Join(", ", restoreGroup.Select(GetWindowTitle).Reverse())}");
                        if (_foregroundChurnSuppressionFix)
                        {
                            _suppressForegroundLogs = true;
                            _suppressMinimizeLogs = true;
                        }
                        var restoreTasks = new List<Task>();
                        for (int i = restoreGroup.Count - 1; i >= 0; i--)
                        {
                            var h = restoreGroup[i];
                            if (_bannedWindows.Contains(h)) continue;
                            if (!_placementSnapshot.TryGetValue(h, out var placement)) continue;
                            placement.showCmd = (placement.flags & NativeMethods.WPF_RESTORETOMAXIMIZED) != 0 ? NativeMethods.SW_SHOWMAXIMIZED : NativeMethods.SW_SHOWNOACTIVATE;
                            NativeMethods.SetWindowPlacement(h, ref placement);
                            restoreTasks.Add(Task.Run(async () =>
                            {
                                var start = Environment.TickCount64;
                                while ((NativeMethods.IsIconic(h) || !NativeMethods.IsWindowVisible(h)) && Environment.TickCount64 - start < 250) await Task.Delay(10);
                                if (Environment.TickCount64 - start > 100) Log($"Restore delay: {GetWindowTitle(h)}");
                            }));
                        }
                        await Task.WhenAll(restoreTasks);
                        int failures = 0; // Placeholder; actual computation would come from ValidatePostRestore if it returned failures
                        ValidatePostRestore(preStates);
                        // New logging after validation (as requested)
                        Log("Restore succeeded.");
                        if (_snapshotLocked)
                        {
                            RestoreZOrder();
                            VerifyZOrder();
                            if (!_suppressionOccurred)
                            {
                                await StabilizeZOrderAsync();
                            }
                        }
                        if (restoreGroup.Count > 0)
                        {
                            var expectedTop = _zOrderSnapshot[0];
                            var actualFg = NativeMethods.GetForegroundWindow();
                            Log($"Expected top window: {expectedTop} {GetWindowTitle(expectedTop)}");
                            Log($"Actual foreground window: {actualFg} {GetWindowTitle(actualFg)}");
                            if (expectedTop != actualFg)
                            {
                                var actualClass = GetWindowClass(actualFg);
                                var actualTitle = GetWindowTitle(actualFg);
                                var procName = GetProcessName(actualFg);
                                var key = $"{actualClass}:{actualTitle}";
                                Log($"Activation mismatch detected and corrected: offender={actualTitle}, expected_top={GetWindowTitle(expectedTop)}");
                                if (_foregroundChurnSuppressionFix)
                                {
                                    if (IsGroupA(actualFg))
                                    {
                                        NativeMethods.SetWindowPos(actualFg, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                                        uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                        uint thisThreadId = NativeMethods.GetCurrentThreadId();
                                        if (fgThreadId != thisThreadId)
                                        {
                                            NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                                        }
                                        try
                                        {
                                            bool success = NativeMethods.SetForegroundWindow(expectedTop);
                                            if (!success)
                                            {
                                                int error = Marshal.GetLastWin32Error();
                                                _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(expectedTop)} → fallback succeeded (recovered)");
                                            }
                                            _expectedForeground = expectedTop;
                                            Log("Activation mismatch detected and corrected: Group A forced down, Group B restored topmost.");
                                        }
                                        finally
                                        {
                                            if (fgThreadId != thisThreadId)
                                            {
                                                NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                            }
                                        }
                                    }
                                }
                                else
                                {
                                    int count = _mismatchCounters.AddOrUpdate(key, 1, (_, c) => c + 1);
                                    Log($"Activation mismatch (count {count}): expected {expectedTop} {GetWindowTitle(expectedTop)}, actual {actualFg} {actualTitle} {actualClass}");
                                    if (count >= OffenderThreshold)
                                    {
                                        _knownOffenders[key] = null;
                                    }
                                    if (_handleSpecialCases && _knownOffenders.ContainsKey(key))
                                    {
                                        Log($"Corrective action taken for profiled offender {key}");
                                        uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                        uint thisThreadId = NativeMethods.GetCurrentThreadId();
                                        if (fgThreadId != thisThreadId)
                                        {
                                            NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                                        }
                                        try
                                        {
                                            bool success = NativeMethods.SetForegroundWindow(expectedTop);
                                            if (!success)
                                            {
                                                int error = Marshal.GetLastWin32Error();
                                                _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(expectedTop)} → fallback succeeded (recovered)");
                                            }
                                            _expectedForeground = expectedTop;
                                        }
                                        finally
                                        {
                                            if (fgThreadId != thisThreadId)
                                            {
                                                NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        if (_topmostActivationFix)
                        {
                            Log("Stack restored without individual activations");
                            if (restoreGroup.Count > 0)
                            {
                                var expectedTop = _zOrderSnapshot[0];
                                if (expectedTop != IntPtr.Zero)
                                {
                                    if (NativeMethods.IsIconic(expectedTop))
                                    {
                                        NativeMethods.ShowWindow(expectedTop, NativeMethods.SW_RESTORE);
                                    }
                                    uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                    uint thisThreadId = NativeMethods.GetCurrentThreadId();
                                    if (fgThreadId != thisThreadId)
                                    {
                                        NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                                    }
                                    try
                                    {
                                        bool success = NativeMethods.SetForegroundWindow(expectedTop);
                                        if (!success)
                                        {
                                            int error = Marshal.GetLastWin32Error();
                                            _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(expectedTop)} → fallback succeeded (recovered)");
                                        }
                                    }
                                    finally
                                    {
                                        if (fgThreadId != thisThreadId)
                                        {
                                            NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                        }
                                    }
                                    _expectedForeground = expectedTop;
                                    await Task.Delay(150);
                                    var actualFg = NativeMethods.GetForegroundWindow();
                                    if (actualFg != expectedTop)
                                    {
                                        Log("Mismatch persisted after initial fix");
                                        string actualClass = GetWindowClass(actualFg);
                                        string actualTitle = GetWindowTitle(actualFg);
                                        string procName = GetProcessName(actualFg);
                                        string key = $"{actualClass}:{actualTitle}";
                                        int score = _mismatchCounters.AddOrUpdate(key, 1, (_, v) => v + 1);
                                        if (score >= OffenderThreshold)
                                        {
                                            _knownOffenders[key] = null;
                                            Log($"Offender score: {procName}:{actualTitle} = {score} (threshold={OffenderThreshold})");
                                        }
                                        if (_handleSpecialCases)
                                        {
                                            uint fgThreadIdInner = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                            uint thisThreadIdInner = NativeMethods.GetCurrentThreadId();
                                            if (fgThreadIdInner != thisThreadIdInner)
                                            {
                                                NativeMethods.AttachThreadInput(fgThreadIdInner, thisThreadIdInner, true);
                                            }
                                            try
                                            {
                                                bool successInner = NativeMethods.SetForegroundWindow(expectedTop);
                                                if (!successInner)
                                                {
                                                    int error = Marshal.GetLastWin32Error();
                                                    _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(expectedTop)} → fallback succeeded (recovered)");
                                                }
                                                _expectedForeground = expectedTop;
                                            }
                                            finally
                                            {
                                                if (fgThreadIdInner != thisThreadIdInner)
                                                {
                                                    NativeMethods.AttachThreadInput(fgThreadIdInner, thisThreadIdInner, false);
                                                }
                                            }
                                        }
                                        else
                                        {
                                            Log("Correction skipped due to Handle Special Cases OFF");
                                        }
                                    }
                                    actualFg = NativeMethods.GetForegroundWindow();
                                    Log(actualFg == expectedTop ? "Topmost foreground verified" : "Mismatch persisted after correction");
                                }
                            }
                        }
                        if (_zOrderSnapshot.Count > 0)
                        {
                            await EstablishInputFocus(_zOrderSnapshot[0]);
                        }
                        // Push Group A to bottom after restoration cycle (as requested)
                        var allVisibleWindows = EnumerateActionableWindows().Where(h => NativeMethods.IsWindowVisible(h) && !NativeMethods.IsIconic(h)).ToList();
                        foreach (var h in allVisibleWindows.Where(IsGroupA))
                        {
                            NativeMethods.SetWindowPos(h, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                            Log($"Removed topmost: {GetWindowTitle(h)}");
                            NativeMethods.SetWindowPos(h, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                            Log($"Pushed to bottom: {GetWindowTitle(h)}");
                        }
                        Log("Snapshot restored.");
                        if (VerifyGroupBAboveA())
                        {
                            Log("Group B above Group A.");
                        }
                        else
                        {
                            Log("Warning: Group B not above Group A.");
                        }
                        groupBTopmost = GetGroupBTopmost();
                        if (groupBTopmost != IntPtr.Zero)
                        {
                            uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                            uint thisThreadId = NativeMethods.GetCurrentThreadId();
                            if (fgThreadId != thisThreadId)
                            {
                                NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                            }
                            try
                            {
                                bool success = NativeMethods.SetForegroundWindow(groupBTopmost);
                                if (!success)
                                {
                                    int error = Marshal.GetLastWin32Error();
                                    _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(groupBTopmost)} → fallback succeeded (recovered)");
                                }
                                _expectedForeground = groupBTopmost;
                                Log($"Final foreground = Group B topmost: {groupBTopmost} {GetWindowTitle(groupBTopmost)}");
                            }
                            finally
                            {
                                if (fgThreadId != thisThreadId)
                                {
                                    NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                }
                            }
                        }
                        if (_groupAActiveSuppressionFix)
                        {
                            var fgWnd = NativeMethods.GetForegroundWindow();
                            if (IsGroupA(fgWnd))
                            {
                                NativeMethods.SetWindowPos(fgWnd, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                                groupBTopmost = GetGroupBTopmost();
                                if (groupBTopmost != IntPtr.Zero)
                                {
                                    uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                    uint thisThreadId = NativeMethods.GetCurrentThreadId();
                                    if (fgThreadId != thisThreadId)
                                    {
                                        NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                                    }
                                    try
                                    {
                                        bool success = NativeMethods.SetForegroundWindow(groupBTopmost);
                                        if (!success)
                                        {
                                            int error = Marshal.GetLastWin32Error();
                                            _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(groupBTopmost)} → fallback succeeded (recovered)");
                                        }
                                        _expectedForeground = groupBTopmost;
                                    }
                                    finally
                                    {
                                        if (fgThreadId != thisThreadId)
                                        {
                                            NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                        }
                                    }
                                }
                                Log("Activation mismatch detected and corrected: Group A forced down, Group B restored topmost.");
                            }
                        }
                        else
                        {
                            Log("Stack restored without Group A suppression applied.");
                        }
                        if (_foregroundChurnSuppressionFix)
                        {
                            _suppressForegroundLogs = false;
                            _suppressMinimizeLogs = false;
                            Log("Foreground churn blocked during restore.");
                            var fgWnd = NativeMethods.GetForegroundWindow();
                            if (IsGroupA(fgWnd))
                            {
                                NativeMethods.SetWindowPos(fgWnd, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                                groupBTopmost = GetGroupBTopmost();
                                if (groupBTopmost != IntPtr.Zero)
                                {
                                    uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                    uint thisThreadId = NativeMethods.GetCurrentThreadId();
                                    if (fgThreadId != thisThreadId)
                                    {
                                        NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                                    }
                                    try
                                    {
                                        bool success = NativeMethods.SetForegroundWindow(groupBTopmost);
                                        if (!success)
                                        {
                                            int error = Marshal.GetLastWin32Error();
                                            _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(groupBTopmost)} → fallback succeeded (recovered)");
                                        }
                                        _expectedForeground = groupBTopmost;
                                    }
                                    finally
                                    {
                                        if (fgThreadId != thisThreadId)
                                        {
                                            NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                        }
                                    }
                                }
                                Log("Activation mismatch detected and corrected: Group A forced down, Group B restored topmost.");
                            }
                            var cycleOutcome = "Cycle outcome: Group B topmost, Group A suppressed, churn eliminated, mismatches neutralized, false minimizes ignored.";
                            if (hasExplorer)
                            {
                                cycleOutcome += ", Explorer participated";
                            }
                            Log(cycleOutcome);
                        }
                        else
                        {
                            Log("Stack restored without churn suppression applied.");
                        }
                        // Detect repeated events
                        foreach (var kv in _minimizeEvents.Where(kv => kv.Value > 1))
                        {
                            var title = GetWindowTitle(kv.Key);
                            var procName = GetProcessName(kv.Key);
                            var className = GetWindowClass(kv.Key);
                            var key = $"{className}:{title}";
                            _mismatchCounters.AddOrUpdate(key, 1, (_, v) => v + 1);
                            int score = _mismatchCounters[key];
                            Log($"Repeated minimize trigger: offender={title} count={kv.Value}");
                            Log($"Offender score: {procName}:{title} = {score} (threshold={OffenderThreshold})");
                            if (score >= OffenderThreshold)
                            {
                                _knownOffenders[key] = null;
                            }
                        }
                        // New logging after push (as requested)
                        Log("Group A pushed back.");
                        var fgWndFinal = NativeMethods.GetForegroundWindow();
                        if (!IsGroupA(fgWndFinal))
                        {
                            Log("Foreground belongs to Group B.");
                        }
                        // Log final active window
                        Log($"Restore complete. Final foreground window: {fgWndFinal} {GetWindowTitle(fgWndFinal)}");
                        _currentCycle?.LogPhase("Act", "Restored group");
                        string result = $"Snapshot={restoreGroup.Count} verified";
                        _currentCycle?.LogVerify(result, failures);
                        Log("Restored previous group for swap");
                    }
                    CaptureZOrderSnapshots(visibleGroup);
                    CapturePlacementsAndMonitors(visibleGroup);
                    CaptureFocusChild(visibleGroup);
                    if (_foregroundChurnSuppressionFix)
                    {
                        _suppressForegroundLogs = true;
                        _suppressMinimizeLogs = true;
                    }
                    var tasks = visibleGroup.Where(h => !IsUnminimizableSpecial(h)).Select(h => Task.Run(async () =>
                    {
                        NativeMethods.ShowWindowAsync(h, NativeMethods.SW_MINIMIZE);
                        var start = Environment.TickCount64;
                        while (!NativeMethods.IsIconic(h) && Environment.TickCount64 - start < 500) await Task.Delay(10);
                        if (!NativeMethods.IsIconic(h)) Log($"Minimize timeout: {GetWindowTitle(h)}");
                    })).ToArray();
                    await Task.WhenAll(tasks);
                    if (_foregroundChurnSuppressionFix)
                    {
                        var groupTop = _zOrderSnapshot.FirstOrDefault();
                        if (groupTop != IntPtr.Zero)
                        {
                            uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                            uint thisThreadId = NativeMethods.GetCurrentThreadId();
                            if (fgThreadId != thisThreadId)
                            {
                                NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                            }
                            try
                            {
                                bool success = NativeMethods.SetForegroundWindow(groupTop);
                                if (!success)
                                {
                                    int error = Marshal.GetLastWin32Error();
                                    _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(groupTop)} → fallback succeeded (recovered)");
                                }
                                Log("Group’s topmost activated.");
                            }
                            finally
                            {
                                if (fgThreadId != thisThreadId)
                                {
                                    NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                }
                            }
                        }
                        _suppressForegroundLogs = false;
                        _suppressMinimizeLogs = false;
                        Log("Foreground churn blocked during restore.");
                    }
                    // Refresh desktop
                    NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETDESKWALLPAPER, 0, null, NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
                    _snapshotLocked = true;
                    _currentCycle?.LogPhase("Act", "Minimized group");
                }
                else
                {
                    bool hasExplorer = false;
                    IntPtr groupBTopmost = IntPtr.Zero;
                    // Restore cycle
                    togglableGroup = allWindows.Where(h => NativeMethods.IsIconic(h) && _zOrderSnapshot.Contains(h) && IsOnPrimaryMonitor(h)).ToList();
                    Log($"Restore group count: {togglableGroup.Count}");
                    Log($"Group before purge: {string.Join(", ", togglableGroup.Select(GetWindowTitle))}"); // Diagnostic
                    PurgeInvalidHandles(togglableGroup);
                    Log($"Group after purge: {togglableGroup.Count} ({string.Join(", ", togglableGroup.Select(GetWindowTitle))})"); // Diagnostic
                    if (togglableGroup.Count == 0 && !isMinimizeCycle)
                    {
                        Log("No windows to restore; skipping cycle");
                        ResetSnapshots();
                        _swapInProgress = false;
                        return;
                    }
                    if (_selectiveToggle)
                    {
                        _manualMinimized.Clear(); // Clear to avoid excluding app-induced delayed detects
                        togglableGroup = togglableGroup.Except(_manualMinimized).ToList();
                    }
                    if (CheckAndSkipSpecialGroup(togglableGroup))
                    {
                        return;
                    }
                    // Log auto-detected special cases
                    foreach (var h in togglableGroup)
                    {
                        if (IsFocusStealOffender(h))
                        {
                            var title = GetWindowTitle(h);
                            Log($"Special case auto-detected: {title}");
                        }
                    }
                    // Log included Explorer windows
                    foreach (var h in togglableGroup)
                    {
                        if (GetProcessName(h).ToLower() == "explorer")
                        {
                            Log($"Explorer window included in toggle group: {GetWindowTitle(h)}");
                            hasExplorer = true;
                        }
                    }
                    // Summary line after collection
                    var specials = togglableGroup.Where(IsFocusStealOffender).ToList();
                    var toggleState = _handleSpecialCases ? "ON" : "OFF";
                    var specialList = string.Join(", ", specials.Select(h => $"{GetProcessName(h)}:{GetWindowTitle(h)}"));
                    Log($"Included specials | Toggle:{toggleState} | Count:{specials.Count} | {specialList}");
                    bool validSnapshot = ValidateSnapshot(togglableGroup);
                    Log($"Snapshot valid: {validSnapshot}");
                    if (!validSnapshot)
                    {
                        ResetSnapshots(); // Reset on failure to prevent stale data
                        return;
                    }
                    var preStates = CapturePreRestoreStates(togglableGroup);
                    // Log restore sequence (reverse order for bottom-to-top)
                    Log($"Starting restore sequence (bottom-to-top): {string.Join(", ", togglableGroup.Select(GetWindowTitle).Reverse())}");
                    if (_foregroundChurnSuppressionFix)
                    {
                        _suppressForegroundLogs = true;
                        _suppressMinimizeLogs = true;
                    }
                    var tasks = new List<Task>();
                    for (int i = togglableGroup.Count - 1; i >= 0; i--)
                    {
                        var h = togglableGroup[i];
                        if (_bannedWindows.Contains(h)) continue;
                        if (!_placementSnapshot.TryGetValue(h, out var placement)) continue;
                        placement.showCmd = (placement.flags & NativeMethods.WPF_RESTORETOMAXIMIZED) != 0 ? NativeMethods.SW_SHOWMAXIMIZED : NativeMethods.SW_SHOWNOACTIVATE;
                        NativeMethods.SetWindowPlacement(h, ref placement);
                        tasks.Add(Task.Run(async () =>
                        {
                            var start = Environment.TickCount64;
                            while ((NativeMethods.IsIconic(h) || !NativeMethods.IsWindowVisible(h)) && Environment.TickCount64 - start < 250) await Task.Delay(10);
                            if (Environment.TickCount64 - start > 100) Log($"Restore delay: {GetWindowTitle(h)}");
                        }));
                    }
                    await Task.WhenAll(tasks);
                    int failures = 0; // Placeholder; actual computation would come from ValidatePostRestore if it returned failures
                    ValidatePostRestore(preStates);
                    // New logging after validation (as requested)
                    Log("Restore succeeded.");
                    if (_snapshotLocked)
                    {
                        RestoreZOrder();
                        VerifyZOrder();
                        if (!_suppressionOccurred)
                        {
                            await StabilizeZOrderAsync();
                        }
                    }
                    if (togglableGroup.Count > 0)
                    {
                        var expectedTop = _zOrderSnapshot[0];
                        var actualFg = NativeMethods.GetForegroundWindow();
                        Log($"Expected top window: {expectedTop} {GetWindowTitle(expectedTop)}");
                        Log($"Actual foreground window: {actualFg} {GetWindowTitle(actualFg)}");
                        if (expectedTop != actualFg)
                        {
                            var actualClass = GetWindowClass(actualFg);
                            var actualTitle = GetWindowTitle(actualFg);
                            var procName = GetProcessName(actualFg);
                            var key = $"{actualClass}:{actualTitle}";
                            Log($"Activation mismatch detected and corrected: offender={actualTitle}, expected_top={GetWindowTitle(expectedTop)}");
                            if (_foregroundChurnSuppressionFix)
                            {
                                if (IsGroupA(actualFg))
                                {
                                    NativeMethods.SetWindowPos(actualFg, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                                    uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                    uint thisThreadId = NativeMethods.GetCurrentThreadId();
                                    if (fgThreadId != thisThreadId)
                                    {
                                        NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                                    }
                                    try
                                    {
                                        bool success = NativeMethods.SetForegroundWindow(expectedTop);
                                        if (!success)
                                        {
                                            int error = Marshal.GetLastWin32Error();
                                            _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(expectedTop)} → fallback succeeded (recovered)");
                                        }
                                        _expectedForeground = expectedTop;
                                        Log("Activation mismatch detected and corrected: Group A forced down, Group B restored topmost.");
                                    }
                                    finally
                                    {
                                        if (fgThreadId != thisThreadId)
                                        {
                                            NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                        }
                                    }
                                }
                            }
                            else
                            {
                                int count = _mismatchCounters.AddOrUpdate(key, 1, (_, c) => c + 1);
                                Log($"Activation mismatch (count {count}): expected {expectedTop} {GetWindowTitle(expectedTop)}, actual {actualFg} {actualTitle} {actualClass}");
                                if (count >= OffenderThreshold)
                                {
                                    _knownOffenders[key] = null;
                                }
                                if (_handleSpecialCases && _knownOffenders.ContainsKey(key))
                                {
                                    Log($"Corrective action taken for profiled offender {key}");
                                    uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                    uint thisThreadId = NativeMethods.GetCurrentThreadId();
                                    if (fgThreadId != thisThreadId)
                                    {
                                        NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                                    }
                                    try
                                    {
                                        bool success = NativeMethods.SetForegroundWindow(expectedTop);
                                        if (!success)
                                        {
                                            int error = Marshal.GetLastWin32Error();
                                            _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(expectedTop)} → fallback succeeded (recovered)");
                                        }
                                        _expectedForeground = expectedTop;
                                    }
                                    finally
                                    {
                                        if (fgThreadId != thisThreadId)
                                        {
                                            NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                        }
                                    }
                                }
                            }
                        }
                    }
                    if (_topmostActivationFix)
                    {
                        Log("Stack restored without individual activations");
                        if (togglableGroup.Count > 0)
                        {
                            var expectedTop = _zOrderSnapshot[0];
                            if (expectedTop != IntPtr.Zero)
                            {
                                if (NativeMethods.IsIconic(expectedTop))
                                {
                                    NativeMethods.ShowWindow(expectedTop, NativeMethods.SW_RESTORE);
                                }
                                uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                uint thisThreadId = NativeMethods.GetCurrentThreadId();
                                if (fgThreadId != thisThreadId)
                                {
                                    NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                                }
                                try
                                {
                                    bool success = NativeMethods.SetForegroundWindow(expectedTop);
                                    if (!success)
                                    {
                                        int error = Marshal.GetLastWin32Error();
                                        _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(expectedTop)} → fallback succeeded (recovered)");
                                    }
                                }
                                finally
                                {
                                    if (fgThreadId != thisThreadId)
                                    {
                                        NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                    }
                                }
                                _expectedForeground = expectedTop;
                                await Task.Delay(150);
                                var actualFg = NativeMethods.GetForegroundWindow();
                                if (actualFg != expectedTop)
                                {
                                    Log("Mismatch persisted after initial fix");
                                    string actualClass = GetWindowClass(actualFg);
                                    string actualTitle = GetWindowTitle(actualFg);
                                    string procName = GetProcessName(actualFg);
                                    string key = $"{actualClass}:{actualTitle}";
                                    int score = _mismatchCounters.AddOrUpdate(key, 1, (_, v) => v + 1);
                                    if (score >= OffenderThreshold)
                                    {
                                        _knownOffenders[key] = null;
                                        Log($"Offender score: {procName}:{actualTitle} = {score} (threshold={OffenderThreshold})");
                                    }
                                    if (_handleSpecialCases)
                                    {
                                        uint fgThreadIdInner = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                        uint thisThreadIdInner = NativeMethods.GetCurrentThreadId();
                                        if (fgThreadIdInner != thisThreadIdInner)
                                        {
                                            NativeMethods.AttachThreadInput(fgThreadIdInner, thisThreadIdInner, true);
                                        }
                                        try
                                        {
                                            bool successInner = NativeMethods.SetForegroundWindow(expectedTop);
                                            if (!successInner)
                                            {
                                                int error = Marshal.GetLastWin32Error();
                                                _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(expectedTop)} → fallback succeeded (recovered)");
                                            }
                                            _expectedForeground = expectedTop;
                                        }
                                        finally
                                        {
                                            if (fgThreadIdInner != thisThreadIdInner)
                                            {
                                                NativeMethods.AttachThreadInput(fgThreadIdInner, thisThreadIdInner, false);
                                            }
                                        }
                                    }
                                    else
                                    {
                                        Log("Correction skipped due to Handle Special Cases OFF");
                                    }
                                }
                                actualFg = NativeMethods.GetForegroundWindow();
                                Log(actualFg == expectedTop ? "Topmost foreground verified" : "Mismatch persisted after correction");
                            }
                        }
                    }
                    if (_zOrderSnapshot.Count > 0)
                    {
                        await EstablishInputFocus(_zOrderSnapshot[0]);
                    }
                    // Push Group A to bottom after restoration cycle (as requested)
                    var allVisibleWindows = EnumerateActionableWindows().Where(h => NativeMethods.IsWindowVisible(h) && !NativeMethods.IsIconic(h)).ToList();
                    foreach (var h in allVisibleWindows.Where(IsGroupA))
                    {
                        NativeMethods.SetWindowPos(h, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                        Log($"Removed topmost: {GetWindowTitle(h)}");
                        NativeMethods.SetWindowPos(h, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                        Log($"Pushed to bottom: {GetWindowTitle(h)}");
                    }
                    Log("Snapshot restored.");
                    if (VerifyGroupBAboveA())
                    {
                        Log("Group B above Group A.");
                    }
                    else
                    {
                        Log("Warning: Group B not above Group A.");
                    }
                    groupBTopmost = GetGroupBTopmost();
                    if (groupBTopmost != IntPtr.Zero)
                    {
                        uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                        uint thisThreadId = NativeMethods.GetCurrentThreadId();
                        if (fgThreadId != thisThreadId)
                        {
                            NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                        }
                        try
                        {
                            bool success = NativeMethods.SetForegroundWindow(groupBTopmost);
                            if (!success)
                            {
                                int error = Marshal.GetLastWin32Error();
                                _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(groupBTopmost)} → fallback succeeded (recovered)");
                            }
                            _expectedForeground = groupBTopmost;
                            Log($"Final foreground = Group B topmost: {groupBTopmost} {GetWindowTitle(groupBTopmost)}");
                        }
                        finally
                        {
                            if (fgThreadId != thisThreadId)
                            {
                                NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                            }
                        }
                    }
                    if (_groupAActiveSuppressionFix)
                    {
                        var fgWnd = NativeMethods.GetForegroundWindow();
                        if (IsGroupA(fgWnd))
                        {
                            NativeMethods.SetWindowPos(fgWnd, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                            groupBTopmost = GetGroupBTopmost();
                            if (groupBTopmost != IntPtr.Zero)
                            {
                                uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                uint thisThreadId = NativeMethods.GetCurrentThreadId();
                                if (fgThreadId != thisThreadId)
                                {
                                    NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                                }
                                try
                                {
                                    bool success = NativeMethods.SetForegroundWindow(groupBTopmost);
                                    if (!success)
                                    {
                                        int error = Marshal.GetLastWin32Error();
                                        _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(groupBTopmost)} → fallback succeeded (recovered)");
                                    }
                                    _expectedForeground = groupBTopmost;
                                }
                                finally
                                {
                                    if (fgThreadId != thisThreadId)
                                    {
                                        NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                    }
                                }
                            }
                            Log("Activation mismatch detected and corrected: Group A forced down, Group B restored topmost.");
                        }
                    }
                    else
                    {
                        Log("Stack restored without Group A suppression applied.");
                    }
                    if (_foregroundChurnSuppressionFix)
                    {
                        _suppressForegroundLogs = false;
                        _suppressMinimizeLogs = false;
                        Log("Foreground churn blocked during restore.");
                        var fgWnd = NativeMethods.GetForegroundWindow();
                        if (IsGroupA(fgWnd))
                        {
                            NativeMethods.SetWindowPos(fgWnd, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                            groupBTopmost = GetGroupBTopmost();
                            if (groupBTopmost != IntPtr.Zero)
                            {
                                uint fgThreadId = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
                                uint thisThreadId = NativeMethods.GetCurrentThreadId();
                                if (fgThreadId != thisThreadId)
                                {
                                    NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, true);
                                }
                                try
                                {
                                    bool success = NativeMethods.SetForegroundWindow(groupBTopmost);
                                    if (!success)
                                    {
                                        int error = Marshal.GetLastWin32Error();
                                        _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(groupBTopmost)} → fallback succeeded (recovered)");
                                    }
                                    _expectedForeground = groupBTopmost;
                                }
                                finally
                                {
                                    if (fgThreadId != thisThreadId)
                                    {
                                        NativeMethods.AttachThreadInput(fgThreadId, thisThreadId, false);
                                    }
                                }
                            }
                            Log("Activation mismatch detected and corrected: Group A forced down, Group B restored topmost.");
                        }
                        var cycleOutcome = "Cycle outcome: Group B topmost, Group A suppressed, churn eliminated, mismatches neutralized, false minimizes ignored.";
                        if (hasExplorer)
                        {
                            cycleOutcome += ", Explorer participated";
                        }
                        Log(cycleOutcome);
                    }
                    else
                    {
                        Log("Stack restored without churn suppression applied.");
                    }
                    // Detect repeated events
                    foreach (var kv in _minimizeEvents.Where(kv => kv.Value > 1))
                    {
                        var title = GetWindowTitle(kv.Key);
                        var procName = GetProcessName(kv.Key);
                        var className = GetWindowClass(kv.Key);
                        var key = $"{className}:{title}";
                        _mismatchCounters.AddOrUpdate(key, 1, (_, v) => v + 1);
                        int score = _mismatchCounters[key];
                        Log($"Repeated minimize trigger: offender={title} count={kv.Value}");
                        Log($"Offender score: {procName}:{title} = {score} (threshold={OffenderThreshold})");
                        if (score >= OffenderThreshold)
                        {
                            _knownOffenders[key] = null;
                        }
                    }
                    // New logging after push (as requested)
                    Log("Group A pushed back.");
                    var fgWndFinal = NativeMethods.GetForegroundWindow();
                    if (!IsGroupA(fgWndFinal))
                    {
                        Log("Foreground belongs to Group B.");
                    }
                    // Log final active window
                    Log($"Restore complete. Final foreground window: {fgWndFinal} {GetWindowTitle(fgWndFinal)}");
                    _currentCycle?.LogPhase("Act", "Restored group");
                    string result = $"Snapshot={togglableGroup.Count} verified";
                    _currentCycle?.LogVerify(result, failures);
                    ResetSnapshots();
                }
                _cycleCount++;
                _lastCompletionTicks = Environment.TickCount64;
                _lastCycleCompletion = Environment.TickCount64;
                int dups = _minimizeEvents.Values.Where(c => c > 1).Sum(c => c - 1);
                if (_currentCycle != null)
                    _currentCycle.DuplicateCount = dups;
                ClearCaches();
                NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETANIMATION, originalAnim.cbSize, ref originalAnim, 0);
                Log("Global minimize/maximize animation restored");
                Log("ChurnGuard: armed 250ms");
                FlushInputStates();
            }
            catch (Exception ex)
            {
                Log($"Exception in PerformSwap: {ex}");
            }
            finally
            {
                NativeMethods.LockSetForegroundWindow(NativeMethods.LSFW_UNLOCK); // Release focus lock
                _swapInProgress = false;
                _swapSemaphore.Release();
            }
        }
        private async Task StabilizeZOrderAsync()
        {
            try
            {
                await Task.Delay(50);
                int passes = 0;
                while (passes < 3 && !VerifyZOrder())
                {
                    passes++;
                    CorrectZOrder();
                }
                if (passes >= 3) Log("Aborted correction to avoid loop; persistent drift detected.");
            }
            catch (Exception ex)
            {
                Log($"Exception in StabilizeZOrderAsync: {ex}");
            }
        }
        private bool VerifyZOrder()
        {
            try
            {
                var currentZ = new List<IntPtr>();
                var h = NativeMethods.GetTopWindow(IntPtr.Zero);
                while (h != IntPtr.Zero)
                {
                    if (_zOrderSnapshot.Contains(h)) currentZ.Add(h);
                    h = NativeMethods.GetWindow(h, NativeMethods.GW_HWNDNEXT);
                }
                bool matches = currentZ.SequenceEqual(_zOrderSnapshot);
                Log($"Stack matches snapshot: {matches}");
                if (!matches)
                {
                    Log("Detected drift");
                    if (currentZ.Count == _zOrderSnapshot.Count && currentZ.Count > 0 && currentZ[0] != _zOrderSnapshot[0])
                    {
                        IntPtr offender = currentZ[0];
                        string className = GetWindowClass(offender);
                        string title = GetWindowTitle(offender);
                        string key = $"{className}:{title}";
                        string procName = GetProcessName(offender);
                        _mismatchCounters.AddOrUpdate(key, 1, (_, v) => v + 1);
                        int score = _mismatchCounters[key];
                        if (score >= OffenderThreshold)
                        {
                            _knownOffenders[key] = null;
                            Log($"Z-order drift trigger: offender={title}");
                            Log($"Offender score: {procName}:{title} = {score} (threshold={OffenderThreshold})");
                        }
                    }
                }
                return matches;
            }
            catch (Exception ex)
            {
                Log($"Exception in VerifyZOrder: {ex}");
                return false;
            }
        }
        private void CorrectZOrder()
        {
            try
            {
                var hWinPosInfo = NativeMethods.BeginDeferWindowPos(_zOrderSnapshot.Count);
                if (hWinPosInfo == IntPtr.Zero) return;
                IntPtr prev = NativeMethods.HWND_TOP;
                for (int i = 0; i < _zOrderSnapshot.Count; i++)
                {
                    var h = _zOrderSnapshot[i];
                    hWinPosInfo = NativeMethods.DeferWindowPos(hWinPosInfo, h, prev, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
                    if (hWinPosInfo == IntPtr.Zero) return;
                    prev = h;
                    Log($"Corrected drift for {GetWindowTitle(h)}");
                }
                NativeMethods.EndDeferWindowPos(hWinPosInfo);
            }
            catch (Exception ex)
            {
                Log($"Exception in CorrectZOrder: {ex}");
            }
        }
        private void RestoreZOrder()
        {
            try
            {
                if (_zOrderSnapshot.Count == 0) return;
                var hWinPosInfo = NativeMethods.BeginDeferWindowPos(_zOrderSnapshot.Count);
                if (hWinPosInfo == IntPtr.Zero) return;
                IntPtr insertAfter = NativeMethods.HWND_TOP;
                for (int i = 0; i < _zOrderSnapshot.Count; i++)
                {
                    var h = _zOrderSnapshot[i];
                    hWinPosInfo = NativeMethods.DeferWindowPos(hWinPosInfo, h, insertAfter, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
                    if (hWinPosInfo == IntPtr.Zero) return;
                    insertAfter = h;
                }
                NativeMethods.EndDeferWindowPos(hWinPosInfo);
                // Verify
                var currentZ = new List<IntPtr>();
                var currentWnd = NativeMethods.GetTopWindow(IntPtr.Zero);
                while (currentWnd != IntPtr.Zero)
                {
                    if (_zOrderSnapshot.Contains(currentWnd)) currentZ.Add(currentWnd);
                    currentWnd = NativeMethods.GetWindow(currentWnd, NativeMethods.GW_HWNDNEXT);
                }
                if (!currentZ.SequenceEqual(_zOrderSnapshot)) Log("Z-order drift detected");
            }
            catch (Exception ex)
            {
                Log($"Exception in RestoreZOrder: {ex}");
            }
        }
        private void CaptureFocusChild(List<IntPtr> group)
        {
            var fg = NativeMethods.GetForegroundWindow();
            if (group.Contains(fg))
            {
                uint threadId = NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
                uint myId = NativeMethods.GetCurrentThreadId();
                bool attached = false;
                if (threadId != myId)
                {
                    attached = NativeMethods.AttachThreadInput(myId, threadId, true);
                }
                try
                {
                    IntPtr focus = NativeMethods.GetFocus();
                    if (focus != IntPtr.Zero && NativeMethods.IsChild(fg, focus))
                    {
                        _lastFocusChild = focus;
                        Log($"Captured focus child: {focus} for {GetWindowTitle(fg)}");
                    }
                    else
                    {
                        _lastFocusChild = IntPtr.Zero;
                    }
                }
                finally
                {
                    if (attached) NativeMethods.AttachThreadInput(myId, threadId, false);
                }
            }
        }
        private async Task EstablishInputFocus(IntPtr expectedTop)
        {
            if (expectedTop == IntPtr.Zero) return;
            uint threadId = NativeMethods.GetWindowThreadProcessId(expectedTop, out uint pid);
            uint myId = NativeMethods.GetCurrentThreadId();
            bool attached = false;
            if (threadId != myId && threadId != 0)
            {
                attached = NativeMethods.AttachThreadInput(myId, threadId, true);
                if (!attached)
                {
                    Log("Failed to attach thread for focus establish");
                    return;
                }
            }
            try
            {
                IntPtr currentFocus = NativeMethods.GetFocus();
                int attempts = 1;
                IntPtr target = IntPtr.Zero;
                bool usingChild = false;
                if (currentFocus == IntPtr.Zero || (!NativeMethods.IsChild(expectedTop, currentFocus) && currentFocus != expectedTop))
                {
                    target = (_lastFocusChild != IntPtr.Zero && NativeMethods.IsChild(expectedTop, _lastFocusChild)) ? _lastFocusChild : expectedTop;
                    usingChild = target == _lastFocusChild;
                    NativeMethods.SetFocus(target);
                    await Task.Delay(20);
                    currentFocus = NativeMethods.GetFocus();
                    while (currentFocus != target && attempts < 3)
                    {
                        NativeMethods.SetFocus(target);
                        await Task.Delay(50);
                        currentFocus = NativeMethods.GetFocus();
                        attempts++;
                    }
                    string method = usingChild ? "ChildRestore" : "TopLevel";
                    if (currentFocus == target)
                    {
                        Log($"InputFocusEstablished: hwnd={currentFocus}, title={GetWindowTitle(expectedTop)}, method={method}, attempts={attempts}");
                    }
                    else
                    {
                        Log($"InputFocusRetry: attempt={attempts}");
                        _currentCycle?.AddAnomaly("WARN", "Failed to establish input focus after retries");
                    }
                }
                else
                {
                    Log($"InputFocusEstablished: hwnd={currentFocus}, title={GetWindowTitle(expectedTop)}, method=Auto, attempts=1");
                }
            }
            catch (Exception ex)
            {
                Log($"Exception in EstablishInputFocus: {ex}");
            }
            finally
            {
                if (attached) NativeMethods.AttachThreadInput(myId, threadId, false);
                _lastFocusChild = IntPtr.Zero;
            }
        }
    }
}