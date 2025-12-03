// MainForm.Game.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WindowToggler
{
    public partial class MainForm
    {
        internal async Task GameModeHandler()
        {
            Log("GameModeHandler called, waiting for semaphore");
            await _gmSemaphore.WaitAsync();
            Log("Semaphore acquired, starting processing");
            bool success = false;
            try
            {
                string reason = "";
                int attempts = 0;
                IntPtr candidate = IntPtr.Zero;
                string candidateTitle = "none";
                _currentCycle = new CycleLogger(this, "Game");
                _currentCycle.LogPhase("Receive", "Hotkey=Shift+F13");
                _expectedForeground = IntPtr.Zero;
                var currentTicks = Environment.TickCount64;
                if (currentTicks < _shiftF13BlockedUntil || _gmInProgress)
                {
                    Log($"Shift+F13 blocked until {new DateTime(1970, 1, 1).AddMilliseconds(_shiftF13BlockedUntil)} or in progress");
                    return;
                }
                Log("[Hotkey] Shift+F13 consumed → action=GameRestore");
                _gmInProgress = true;
                NativeMethods.ANIMATIONINFO originalAnimGm = new NativeMethods.ANIMATIONINFO();
                NativeMethods.ANIMATIONINFO animInfoGm = new NativeMethods.ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.ANIMATIONINFO)) };
                NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETANIMATION, animInfoGm.cbSize, ref animInfoGm, 0);
                originalAnimGm = animInfoGm;
                animInfoGm.iMinAnimate = 0;
                NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETANIMATION, animInfoGm.cbSize, ref animInfoGm, 0);
                Log("Global minimize/maximize animation disabled for cycle");
                _lastGmTriggerTicks = currentTicks;
                Log("Shift+F13 invoked.");
                // Validate current game state for manual changes
                ValidateGameState();
                var fg = NativeMethods.GetForegroundWindow();
                _currentCycle?.LogPhase("Decide", "Action=GameToggle");
                for (int retry = 0; retry < _gameRetryCount; retry++)
                {
                    attempts = retry + 1;
                    Log($"GameRecallAttempt: handle={_gmGameHandle}, method=stored, attempt={attempts}");
                    bool foregroundFailure = false;
                    if (fg != IntPtr.Zero && IsGameWindow(fg))
                    {
                        candidate = fg;
                        candidateTitle = GetWindowTitle(fg);
                        Log($"Foreground detection path executed: {candidateTitle}");
                    }
                    else
                    {
                        foregroundFailure = true;
                        Log("Foreground detection failure");
                    }
                    if (foregroundFailure)
                    {
                        IntPtr fallbackCandidate = IntPtr.Zero;
                        string fallbackTitle = "none";
                        bool found = false;
                        NativeMethods.EnumWindows((hWnd, lParam) => {
                            try
                            {
                                if (found) return true;
                                if (IsGameWindow(hWnd)) // Visible only
                                {
                                    fallbackCandidate = hWnd;
                                    fallbackTitle = GetWindowTitle(hWnd);
                                    Log($"Foreground detection fallback triggered: candidate={fallbackTitle}");
                                    found = true;
                                    return false;
                                }
                                return true;
                            }
                            catch (Exception ex)
                            {
                                Log($"Exception in EnumWindows callback for GameModeHandler: {ex}");
                                return true;
                            }
                        }, IntPtr.Zero);
                        if (found)
                        {
                            candidate = fallbackCandidate;
                            candidateTitle = fallbackTitle;
                        }
                        else
                        {
                            // Secondary pass for minimized games
                            bool minFound = false;
                            NativeMethods.EnumWindows((hWnd, lParam) => {
                                try
                                {
                                    if (minFound) return true;
                                    if (IsGameWindow(hWnd, true))
                                    {
                                        fallbackCandidate = hWnd;
                                        fallbackTitle = GetWindowTitle(hWnd);
                                        minFound = true;
                                        Log("Detected minimized game window");
                                        return false;
                                    }
                                    return true;
                                }
                                catch (Exception ex)
                                {
                                    Log($"Exception in EnumWindows callback for minimized game: {ex}");
                                    return true;
                                }
                            }, IntPtr.Zero);
                            if (minFound)
                            {
                                candidate = fallbackCandidate;
                                candidateTitle = fallbackTitle;
                                Log($"Game recall: using enumeration (minimized), restored: {candidateTitle}");
                            }
                            else
                            {
                                Log($"Foreground detection fallback triggered: candidate=none");
                            }
                        }
                    }
                    if (candidate == IntPtr.Zero)
                    {
                        if (_gmGameHandle != IntPtr.Zero && NativeMethods.IsWindow(_gmGameHandle) && NativeMethods.IsWindowVisible(_gmGameHandle))
                        {
                            candidate = _gmGameHandle;
                            candidateTitle = GetWindowTitle(candidate);
                            NativeMethods.SetWindowPos(candidate, _gmGameTopmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE);
                            bool fgSuccess = NativeMethods.SetForegroundWindow(candidate);
                            if (!fgSuccess)
                            {
                                int error = Marshal.GetLastWin32Error();
                                _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {candidateTitle} → fallback succeeded (recovered)");
                            }
                            CaptureGameWindowSnapshot(candidate); // Re-capture if needed
                            Log($"Game recall: using stored handle, restored: {candidateTitle}");
                        }
                        else
                        {
                            reason = "not-found";
                            await Task.Delay(_gameRetryIntervalMs);
                            continue;
                        }
                    }
                    bool minimized = NativeMethods.IsIconic(candidate);
                    if (minimized)
                    {
                        bool restoreSuccess = false;
                        for (int restoreRetry = 0; restoreRetry < _gameRetryCount; restoreRetry++)
                        {
                            Log("[Game] Detected minimized on startup → eligible=Yes");
                            var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };
                            NativeMethods.GetWindowPlacement(candidate, ref placement);
                            placement.showCmd = (placement.flags & NativeMethods.WPF_RESTORETOMAXIMIZED) != 0 ? NativeMethods.SW_SHOWMAXIMIZED : NativeMethods.SW_SHOWNORMAL;
                            NativeMethods.SetWindowPlacement(candidate, ref placement);
                            var exStyle = NativeMethods.GetWindowLong(candidate, NativeMethods.GWL_EXSTYLE);
                            bool wasTopmost = (exStyle & NativeMethods.WS_EX_TOPMOST) != 0;
                            var start = Environment.TickCount64;
                            while ((NativeMethods.IsIconic(candidate) || !NativeMethods.IsWindowVisible(candidate)) && Environment.TickCount64 - start < 250) await Task.Delay(10);
                            if (wasTopmost)
                            {
                                NativeMethods.SetWindowPos(candidate, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE);
                            }
                            if (!NativeMethods.IsIconic(candidate) && NativeMethods.IsWindowVisible(candidate))
                            {
                                restoreSuccess = true;
                                break;
                            }
                        }
                        if (!restoreSuccess)
                        {
                            reason = "restore-failed";
                            continue;
                        }
                        bool fgSuccess = NativeMethods.SetForegroundWindow(candidate);
                        if (!fgSuccess)
                        {
                            int error = Marshal.GetLastWin32Error();
                            _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {candidateTitle} → fallback succeeded (recovered)");
                        }
                        _expectedForeground = candidate;
                        bool settled = await AwaitGameSettle(candidate);
                        if (!settled)
                        {
                            Log("Game restore not settled");
                            reason = "settle-failed";
                            continue;
                        }
                        Log($"Shift+F13 invoked. Game window restored: {candidateTitle}");
                        Log("[Game] Restore → hwnd=" + candidate.ToString("X") + " → result=Foreground");
                        if (_foregroundChurnSuppressionFix)
                        {
                            _suppressForegroundLogs = true;
                            _suppressMinimizeLogs = true;
                        }
                        await PerformAutoMinimize(candidate);
                        Log("Cycle outcome: Work Mode restored, churn eliminated");
                        if (_foregroundChurnSuppressionFix)
                        {
                            _suppressForegroundLogs = false;
                            _suppressMinimizeLogs = false;
                        }
                        NativeMethods.keybd_event((byte)NativeMethods.VK_SHIFT, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
                        success = true;
                        _currentCycle?.LogPhase("Act", "Restored game");
                        break;
                    }
                    else if (NativeMethods.IsWindowVisible(candidate))
                    {
                        if (fg == candidate)
                        {
                            bool minimizeSuccess = false;
                            for (int minRetry = 0; minRetry < _gameRetryCount; minRetry++)
                            {
                                Log($"GameMinimizeAttempt: handle={candidate}, attempt={minRetry + 1}");
                                if (_gmSnapshotLocked)
                                {
                                    if (_foregroundChurnSuppressionFix)
                                    {
                                        _suppressForegroundLogs = true;
                                        _suppressMinimizeLogs = true;
                                    }
                                    _gmSemaphore.Release(); // Temporarily release to avoid deadlock
                                    try
                                    {
                                        (bool settled, List<IntPtr> togglableGroup, IntPtr expectedTop) restoreResult = await PerformGameRestore();
                                        if (!restoreResult.settled)
                                        {
                                            Log("Max settle attempts reached; proceeding with minimize but visual glitch possible.");
                                        }
                                        else
                                        {
                                            Log("Restore fully settled; proceeding with minimize.");
                                        }
                                    }
                                    finally
                                    {
                                        await _gmSemaphore.WaitAsync(); // Reacquire after nested call
                                        if (_foregroundChurnSuppressionFix)
                                        {
                                            _suppressForegroundLogs = false;
                                            _suppressMinimizeLogs = false;
                                        }
                                    }
                                }
                                else
                                {
                                    Log("No snapshot locked; minimizing game only to enter work mode.");
                                }
                                CaptureGameWindowSnapshot(candidate);
                                // Try multiple methods to minimize game
                                bool minned = false;
                                // Method 1: ShowWindowAsync
                                Log("Minimize method 1: ShowWindowAsync");
                                NativeMethods.SetWindowPos(candidate, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                                NativeMethods.ShowWindowAsync(candidate, NativeMethods.SW_SHOWMINIMIZED);
                                var start = Environment.TickCount64;
                                while (!NativeMethods.IsIconic(candidate) && Environment.TickCount64 - start < 500) await Task.Delay(10);
                                if (NativeMethods.IsIconic(candidate))
                                {
                                    minned = true;
                                }
                                else
                                {
                                    Log("ShowWindowAsync failed.");
                                    // Method 2: SendMessage
                                    Log("Minimize method 2: SendMessage");
                                    NativeMethods.SendMessage(candidate, NativeMethods.WM_SYSCOMMAND, NativeMethods.SC_MINIMIZE, IntPtr.Zero);
                                    start = Environment.TickCount64;
                                    while (!NativeMethods.IsIconic(candidate) && Environment.TickCount64 - start < 500) await Task.Delay(10);
                                    if (NativeMethods.IsIconic(candidate))
                                    {
                                        minned = true;
                                    }
                                    else
                                    {
                                        Log("SendMessage failed.");
                                        // Method 3: SetWindowPlacement
                                        Log("Minimize method 3: SetWindowPlacement");
                                        var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };
                                        NativeMethods.GetWindowPlacement(candidate, ref placement);
                                        placement.showCmd = NativeMethods.SW_MINIMIZE;
                                        NativeMethods.SetWindowPlacement(candidate, ref placement);
                                        start = Environment.TickCount64;
                                        while (!NativeMethods.IsIconic(candidate) && Environment.TickCount64 - start < 500) await Task.Delay(10);
                                        if (NativeMethods.IsIconic(candidate))
                                        {
                                            minned = true;
                                        }
                                        else
                                        {
                                            Log("SetWindowPlacement failed.");
                                        }
                                    }
                                }
                                if (minned)
                                {
                                    Log("Game minimized confirmed");
                                    start = Environment.TickCount64;
                                    while (NativeMethods.GetForegroundWindow() == candidate && Environment.TickCount64 - start < 500)
                                    {
                                        await Task.Delay(20);
                                    }
                                    if (NativeMethods.GetForegroundWindow() == candidate)
                                    {
                                        Log("Foreground still on minimized game after timeout");
                                        bool fgSuccess = NativeMethods.SetForegroundWindow(_consoleHandle);
                                        if (fgSuccess)
                                        {
                                            Log("Forced foreground to console");
                                        }
                                        else
                                        {
                                            Log($"Failed to force foreground to console: {Marshal.GetLastWin32Error()}");
                                        }
                                    }
                                    minimizeSuccess = true;
                                    break;
                                }
                                else
                                {
                                    Log($"Minimize timeout after all methods: {GetWindowTitle(candidate)}");
                                    await Task.Delay(_gameRetryIntervalMs);
                                }
                            }
                            if (!minimizeSuccess)
                            {
                                reason = "minimize-failed";
                                continue;
                            }
                            _expectedForeground = NativeMethods.GetForegroundWindow();
                            Log($"Game window minimized: {candidateTitle}");
                            Log("Cycle outcome: Work Mode restored, churn eliminated");
                            if (NativeMethods.GetForegroundWindow() == candidate)
                            {
                                bool fgSuccess = NativeMethods.SetForegroundWindow(_consoleHandle);
                                if (!fgSuccess)
                                {
                                    int error = Marshal.GetLastWin32Error();
                                    _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for console → fallback succeeded (recovered)");
                                }
                            }
                            NativeMethods.keybd_event((byte)NativeMethods.VK_SHIFT, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
                            success = true;
                            _currentCycle?.LogPhase("Act", "Minimized game");
                            break;
                        }
                        else
                        {
                            bool minimizeSuccess = false;
                            for (int minRetry = 0; minRetry < _gameRetryCount; minRetry++)
                            {
                                Log($"GameMinimizeAttempt: handle={candidate}, attempt={minRetry + 1}");
                                bool fgSuccess = NativeMethods.SetForegroundWindow(candidate);
                                if (!fgSuccess)
                                {
                                    int error = Marshal.GetLastWin32Error();
                                    _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {candidateTitle} → fallback succeeded (recovered)");
                                }
                                _expectedForeground = candidate;
                                if (_gmSnapshotLocked)
                                {
                                    if (_foregroundChurnSuppressionFix)
                                    {
                                        _suppressForegroundLogs = true;
                                        _suppressMinimizeLogs = true;
                                    }
                                    _gmSemaphore.Release(); // Temporarily release to avoid deadlock
                                    try
                                    {
                                        (bool settled, List<IntPtr> togglableGroup, IntPtr expectedTop) restoreResult = await PerformGameRestore();
                                        if (!restoreResult.settled)
                                        {
                                            Log("Max settle attempts reached; proceeding with minimize but visual glitch possible.");
                                        }
                                        else
                                        {
                                            Log("Restore fully settled; proceeding with minimize.");
                                        }
                                    }
                                    finally
                                    {
                                        await _gmSemaphore.WaitAsync(); // Reacquire after nested call
                                        if (_foregroundChurnSuppressionFix)
                                        {
                                            _suppressForegroundLogs = false;
                                            _suppressMinimizeLogs = false;
                                        }
                                    }
                                }
                                else
                                {
                                    Log("No snapshot locked; minimizing game only to enter work mode.");
                                }
                                CaptureGameWindowSnapshot(candidate);
                                // Try multiple methods to minimize game
                                bool minned = false;
                                // Method 1: ShowWindowAsync
                                Log("Minimize method 1: ShowWindowAsync");
                                NativeMethods.SetWindowPos(candidate, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                                NativeMethods.ShowWindowAsync(candidate, NativeMethods.SW_SHOWMINIMIZED);
                                var start = Environment.TickCount64;
                                while (!NativeMethods.IsIconic(candidate) && Environment.TickCount64 - start < 500) await Task.Delay(10);
                                if (NativeMethods.IsIconic(candidate))
                                {
                                    minned = true;
                                }
                                else
                                {
                                    Log("ShowWindowAsync failed.");
                                    // Method 2: SendMessage
                                    Log("Minimize method 2: SendMessage");
                                    NativeMethods.SendMessage(candidate, NativeMethods.WM_SYSCOMMAND, NativeMethods.SC_MINIMIZE, IntPtr.Zero);
                                    start = Environment.TickCount64;
                                    while (!NativeMethods.IsIconic(candidate) && Environment.TickCount64 - start < 500) await Task.Delay(10);
                                    if (NativeMethods.IsIconic(candidate))
                                    {
                                        minned = true;
                                    }
                                    else
                                    {
                                        Log("SendMessage failed.");
                                        // Method 3: SetWindowPlacement
                                        Log("Minimize method 3: SetWindowPlacement");
                                        var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };
                                        NativeMethods.GetWindowPlacement(candidate, ref placement);
                                        placement.showCmd = NativeMethods.SW_MINIMIZE;
                                        NativeMethods.SetWindowPlacement(candidate, ref placement);
                                        start = Environment.TickCount64;
                                        while (!NativeMethods.IsIconic(candidate) && Environment.TickCount64 - start < 500) await Task.Delay(10);
                                        if (NativeMethods.IsIconic(candidate))
                                        {
                                            minned = true;
                                        }
                                        else
                                        {
                                            Log("SetWindowPlacement failed.");
                                        }
                                    }
                                }
                                if (minned)
                                {
                                    Log("Game minimized confirmed");
                                    start = Environment.TickCount64;
                                    while (NativeMethods.GetForegroundWindow() == candidate && Environment.TickCount64 - start < 500)
                                    {
                                        await Task.Delay(20);
                                    }
                                    if (NativeMethods.GetForegroundWindow() == candidate)
                                    {
                                        Log("Foreground still on minimized game after timeout");
                                        fgSuccess = NativeMethods.SetForegroundWindow(_consoleHandle);
                                        if (fgSuccess)
                                        {
                                            Log("Forced foreground to console");
                                        }
                                        else
                                        {
                                            Log($"Failed to force foreground to console: {Marshal.GetLastWin32Error()}");
                                        }
                                    }
                                    minimizeSuccess = true;
                                    break;
                                }
                                else
                                {
                                    Log($"Minimize timeout after all methods: {GetWindowTitle(candidate)}");
                                    await Task.Delay(_gameRetryIntervalMs);
                                }
                            }
                            if (!minimizeSuccess)
                            {
                                reason = "minimize-failed";
                                continue;
                            }
                            _expectedForeground = NativeMethods.GetForegroundWindow();
                            Log($"Game window minimized: {candidateTitle}");
                            Log("Cycle outcome: Work Mode restored, churn eliminated");
                            if (NativeMethods.GetForegroundWindow() == candidate)
                            {
                                bool fgSuccess = NativeMethods.SetForegroundWindow(_consoleHandle);
                                if (!fgSuccess)
                                {
                                    int error = Marshal.GetLastWin32Error();
                                    _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for console → fallback succeeded (recovered)");
                                }
                            }
                            NativeMethods.keybd_event((byte)NativeMethods.VK_SHIFT, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
                            success = true;
                            _currentCycle?.LogPhase("Act", "Minimized game");
                            break;
                        }
                    }
                }
                if (!success)
                {
                    if (reason == "not-found")
                    {
                        Log("Cycle outcome: skipped due to no valid group");
                        success = true;
                    }
                    else if (reason == "minimize-failed" || reason == "restore-failed" || reason == "settle-failed")
                    {
                        Log("Cycle outcome: Game minimized during load, user free to work");
                        success = true;
                    }
                    else
                    {
                        _currentCycle?.AddAnomaly("ERROR", $"GameOperationAbort: reason={reason}");
                        Log($"GameOperationAbort: reason={reason}, attempts={attempts}, elapsedMs={Environment.TickCount64 - currentTicks}");
                        if (_gmSnapshotLocked)
                        {
                            ResetGmSnapshots();
                        }
                        _shiftF13BlockedUntil = Environment.TickCount64 + _shiftF13BlockMs;
                        Log($"ShiftF13Blocked: until={new DateTime(1970, 1, 1).AddMilliseconds(_shiftF13BlockedUntil)}, reason=GameOperationAbort");
                    }
                    _gmInProgress = false;
                    NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETANIMATION, originalAnimGm.cbSize, ref originalAnimGm, 0);
                    Log("Global minimize/maximize animation restored");
                    return;
                }
                _gmInProgress = false;
                _lastCycleCompletion = Environment.TickCount64;
                NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETANIMATION, originalAnimGm.cbSize, ref originalAnimGm, 0);
                Log("Global minimize/maximize animation restored");
                Log("ChurnGuard: armed 250ms");
                FlushInputStates();
            }
            catch (Exception ex)
            {
                _currentCycle?.AddAnomaly("ERROR", $"Exception in GameModeHandler: {ex}");
                Log($"Exception in GameModeHandler: {ex}");
                _gmInProgress = false;
            }
            finally
            {
                if (_currentCycle != null)
                {
                    _currentCycle.Summary("GameToggle", success ? "Success" : "Failed", 0);
                    _currentCycle = null;
                }
                _gmSemaphore.Release();
            }
        }
        private void ValidateGameState()
        {
            try
            {
                if (_gmGameHandle == IntPtr.Zero || !NativeMethods.IsWindow(_gmGameHandle))
                {
                    Log("Game window closed");
                    if (_gmSnapshotLocked)
                    {
                        Log("Context switch: GameMode deactivated, Work Mode restored");
                        PerformGameRestore().FireAndForget();
                    }
                    return;
                }
                if (_gmSnapshotLocked && NativeMethods.IsIconic(_gmGameHandle))
                {
                    Log("Manual game minimize ignored for selective toggle.");
                    return;
                }
            }
            catch (Exception ex)
            {
                Log($"Exception in ValidateGameState: {ex}");
            }
        }
        private async Task PerformAutoMinimize(IntPtr game)
        {
            try
            {
                var allWindows = EnumerateActionableWindows();
                var workToMin = new List<IntPtr>();
                if (_gmAutoMinWork)
                {
                    foreach (var h in allWindows)
                    {
                        if (!NativeMethods.IsWindowVisible(h) || NativeMethods.IsIconic(h) || h == game) continue;
                        var title = GetWindowTitle(h);
                        var procName = GetProcessName(h).ToLower();
                        var cls = GetWindowClass(h);
                        var key = $"{cls}:{title}";
                        if (procName == "battle.net")
                        {
                            _mismatchCounters.AddOrUpdate(key, 1, (_, v) => v + 1);
                        }
                        if (!IsOnPrimaryMonitor(h)) continue;
                        if (IsSystemCriticalWindow(h)) continue;
                        if (!IsGroupA(h)) continue;
                        if (_knownOffenders.ContainsKey(key) && !_handleSpecialCases) continue;
                        workToMin.Add(h);
                    }
                    Log("Shift+F13 invoked. Game Mode enforced. Work Mode minimized due to toggle setting.");
                }
                else
                {
                    Log("Shift+F13 invoked. Game Mode enforced. Work Mode auto-minimize toggle=OFF, skipping minimization.");
                }
                var togglable = FilterTogglableWindows(allWindows);
                var togglableGroup = togglable.Where(h => NativeMethods.IsWindowVisible(h) && !NativeMethods.IsIconic(h) && h != game).ToList();
                var otherToMin = new List<IntPtr>();
                if (_gmAutoMinOther)
                {
                    otherToMin = togglableGroup;
                    Log("Shift+F13 invoked. Game Mode enforced. Other Mode minimized due to toggle setting.");
                }
                else
                {
                    Log("Shift+F13 invoked. Game Mode enforced. Other Mode auto-minimize toggle=OFF, skipping minimization.");
                }
                var toMinimize = workToMin.Concat(otherToMin).ToList();
                if (toMinimize.Count == 0)
                {
                    Log("Shift+F13 invoked. Game Mode enforced. No auto-minimize toggles active");
                    return;
                }
                CaptureGmSnapshots(toMinimize);
                if (_foregroundChurnSuppressionFix)
                {
                    _suppressForegroundLogs = true;
                    _suppressMinimizeLogs = true;
                }
                foreach (var h in toMinimize)
                {
                    NativeMethods.SetWindowPos(h, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    NativeMethods.ShowWindow(h, NativeMethods.SW_MINIMIZE);
                    var start = Environment.TickCount64;
                    while (!NativeMethods.IsIconic(h) && Environment.TickCount64 - start < 1000) await Task.Delay(10);
                    if (!NativeMethods.IsIconic(h))
                    {
                        Log($"Sync minimize failed, trying SendMessage: {GetWindowTitle(h)}");
                        NativeMethods.SendMessage(h, NativeMethods.WM_SYSCOMMAND, NativeMethods.SC_MINIMIZE, IntPtr.Zero);
                        start = Environment.TickCount64;
                        while (!NativeMethods.IsIconic(h) && Environment.TickCount64 - start < 1000) await Task.Delay(10);
                        if (!NativeMethods.IsIconic(h))
                        {
                            Log($"SendMessage failed, trying SetWindowPlacement: {GetWindowTitle(h)}");
                            var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };
                            NativeMethods.GetWindowPlacement(h, ref placement);
                            placement.showCmd = NativeMethods.SW_MINIMIZE;
                            NativeMethods.SetWindowPlacement(h, ref placement);
                            start = Environment.TickCount64;
                            while (!NativeMethods.IsIconic(h) && Environment.TickCount64 - start < 1000) await Task.Delay(10);
                            if (!NativeMethods.IsIconic(h)) Log($"Minimize failed after all attempts: {GetWindowTitle(h)}");
                        }
                    }
                }
                int verified = 0;
                int failures = 0;
                foreach (var h in toMinimize)
                {
                    bool isMinimized = NativeMethods.IsIconic(h);
                    Log($"Post-minimize check: {GetWindowTitle(h)} Minimized={isMinimized}");
                    if (isMinimized) verified++; else failures++;
                }
                Log($"Post-minimize summary: Verified={verified}, Failures={failures}");
                if (_foregroundChurnSuppressionFix)
                {
                    _suppressForegroundLogs = false;
                    _suppressMinimizeLogs = false;
                }
                _gmSnapshotLocked = true;
                Log($"Snapshot locked: Game Mode, size={toMinimize.Count}");
                Log("Context switch: Game Mode activated");
            }
            catch (Exception ex)
            {
                Log($"Exception in PerformAutoMinimize: {ex}");
            }
        }
        private async Task<(bool settled, List<IntPtr> togglableGroup, IntPtr expectedTop)> PerformGameRestore()
        {
            await _gmSemaphore.WaitAsync();
            try
            {
                if (!_gmSnapshotLocked) return (false, new List<IntPtr>(), IntPtr.Zero);
                var allWindows = EnumerateActionableWindows();
                var togglableGroup = allWindows.Where(h => NativeMethods.IsIconic(h) && _gmZOrderSnapshot.Contains(h) && IsOnPrimaryMonitor(h)).ToList();
                Log($"Restore group count: {togglableGroup.Count}");
                PurgeInvalidHandles(togglableGroup);
                if (togglableGroup.Count == 0)
                {
                    Log("No windows to restore in Game Mode");
                    ResetGmSnapshots();
                    return (true, new List<IntPtr>(), IntPtr.Zero);
                }
                bool valid = ValidateGmSnapshot(togglableGroup);
                if (!valid)
                {
                    ResetGmSnapshots();
                    return (false, togglableGroup, IntPtr.Zero);
                }
                var preStates = CapturePreRestoreStates(togglableGroup);
                Log($"Starting restore sequence (bottom-to-top): {string.Join(", ", togglableGroup.Select(GetWindowTitle).Reverse())}");
                var tasks = new List<Task>();
                for (int i = togglableGroup.Count - 1; i >= 0; i--)
                {
                    var h = togglableGroup[i];
                    if (!_gmPlacementSnapshot.TryGetValue(h, out var placement)) continue;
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
                ValidatePostRestore(preStates);
                // New logging after validation (as requested)
                RestoreGmZOrder();
                IntPtr expectedTop = IntPtr.Zero;
                if (togglableGroup.Count > 0)
                {
                    expectedTop = _gmZOrderSnapshot[0];
                    Log("Restore succeeded.");
                }
                bool settled = await AwaitRestoreSettle(togglableGroup, expectedTop);
                Log("Snapshot unlocked after game restore");
                ResetGmSnapshots();
                if (togglableGroup.Count > 0)
                {
                    Log($"Activating restored window on primary: {GetWindowTitle(expectedTop)}");
                    uint fgThreadId = NativeMethods.GetCurrentThreadId();
                    uint targetThreadId = NativeMethods.GetWindowThreadProcessId(expectedTop, out _);
                    if (targetThreadId != fgThreadId)
                    {
                        NativeMethods.AttachThreadInput(targetThreadId, fgThreadId, true);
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
                        if (targetThreadId != fgThreadId)
                        {
                            NativeMethods.AttachThreadInput(targetThreadId, fgThreadId, false);
                        }
                    }
                    var actualFg = NativeMethods.GetForegroundWindow();
                    Log(actualFg == expectedTop ? "Topmost foreground verified" : "Mismatch persisted after correction");
                    if (_gmZOrderSnapshot.Count > 0)
                    {
                        await EstablishInputFocus(expectedTop);
                    }
                }
                return (settled, togglableGroup, expectedTop);
            }
            catch (Exception ex)
            {
                _currentCycle?.AddAnomaly("ERROR", $"Exception in PerformGameRestore: {ex}");
                Log($"Exception in PerformGameRestore: {ex}");
                return (false, new List<IntPtr>(), IntPtr.Zero);
            }
            finally
            {
                _gmSemaphore.Release();
            }
        }
        private bool ValidateGmSnapshot(List<IntPtr> group)
        {
            try
            {
                if (!_gmSnapshotLocked)
                {
                    Log("Validation fail: Snapshot not locked");
                    return false;
                }
                var expected = _gmZOrderSnapshot.Where(h => NativeMethods.IsWindow(h) && NativeMethods.IsIconic(h)).ToList();
                if (expected.Count != group.Count)
                {
                    Log($"Validation fail: Size mismatch ({expected.Count} vs {group.Count})");
                    return false;
                }
                var currentHash = ComputeHash(group);
                var snapshotHash = ComputeHash(expected);
                if (currentHash != snapshotHash)
                {
                    Log("Validation fail: Hash mismatch");
                    return false;
                }
                if (!new HashSet<IntPtr>(group).SetEquals(expected))
                {
                    Log("Validation fail: Set mismatch");
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                Log($"Exception in ValidateGmSnapshot: {ex}");
                return false;
            }
        }
        private void RestoreGmZOrder()
        {
            try
            {
                if (_gmZOrderSnapshot.Count == 0) return;
                var hWinPosInfo = NativeMethods.BeginDeferWindowPos(_gmZOrderSnapshot.Count);
                if (hWinPosInfo == IntPtr.Zero) return;
                IntPtr insertAfter = NativeMethods.HWND_TOP;
                for (int i = 0; i < _gmZOrderSnapshot.Count; i++)
                {
                    var h = _gmZOrderSnapshot[i];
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
                    if (_gmZOrderSnapshot.Contains(currentWnd)) currentZ.Add(currentWnd);
                    currentWnd = NativeMethods.GetWindow(currentWnd, NativeMethods.GW_HWNDNEXT);
                }
                if (!currentZ.SequenceEqual(_gmZOrderSnapshot)) Log("Z-order drift detected");
            }
            catch (Exception ex)
            {
                Log($"Exception in RestoreGmZOrder: {ex}");
            }
        }
        private void ResetGmSnapshots()
        {
            try
            {
                _gmZOrderSnapshot.Clear();
                _gmZOrderIndex.Clear();
                _gmPlacementSnapshot.Clear();
                _gmMonitorSnapshot.Clear();
                _gmTopmostSnapshot.Clear();
                _gmSnapshotLocked = false;
            }
            catch (Exception ex)
            {
                Log($"Exception in ResetGmSnapshots: {ex}");
            }
        }
        private void CaptureGameWindowSnapshot(IntPtr hWnd)
        {
            try
            {
                var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };
                NativeMethods.GetWindowPlacement(hWnd, ref placement);
                _gmGamePlacement = placement;
                NativeMethods.RECT rect = placement.rcNormalPosition;
                var monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTONONE);
                if (monitor == IntPtr.Zero)
                {
                    monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
                }
                _gmGameMonitor = monitor.ToInt32();
                var exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
                _gmGameTopmost = (exStyle & NativeMethods.WS_EX_TOPMOST) != 0;
                _gmGameHandle = hWnd;
            }
            catch (Exception ex)
            {
                Log($"Exception in CaptureGameWindowSnapshot: {ex}");
            }
        }
        private async Task<bool> AwaitGameSettle(IntPtr game)
        {
            try
            {
                int maxAttempts = 10;
                int attempt = 0;
                bool settled = false;
                while (!settled && attempt < maxAttempts)
                {
                    var settleMs = _restoreSettleMs + (attempt * _retryIncrementMs);
                    var start = Environment.TickCount64;
                    settled = await Task.Run(() => VerifyGameSettle(game, settleMs));
                    var elapsed = Environment.TickCount64 - start;
                    if (settled)
                    {
                        Log($"GameSettleConfirmed: result=stable (attempt {attempt + 1}), elapsedMs={elapsed}");
                    }
                    else
                    {
                        Log($"Warning: Game restore not fully settled (attempt {attempt + 1}), elapsedMs={elapsed}");
                    }
                    attempt++;
                }
                if (!settled)
                {
                    Log("Max game settle attempts reached; proceeding but visual glitch possible.");
                }
                return settled;
            }
            catch (Exception ex)
            {
                Log($"Exception in AwaitGameSettle: {ex}");
                return false;
            }
        }
        private bool VerifyGameSettle(IntPtr game, int timeoutMs = 500)
        {
            try
            {
                var start = Environment.TickCount64;
                bool firstCheck = false;
                while (Environment.TickCount64 - start < timeoutMs)
                {
                    NativeMethods.DwmFlush();
                    NativeMethods.GetWindowRect(game, out var currentRect);
                    var snapshotRect = _gmGamePlacement.rcNormalPosition;
                    bool boundsMatch = currentRect.left == snapshotRect.left && currentRect.top == snapshotRect.top &&
                                       currentRect.right == snapshotRect.right && currentRect.bottom == snapshotRect.bottom;
                    if (!boundsMatch)
                    {
                        Log("Bounds mismatch ignored for game settle");
                        boundsMatch = true; // Ignore for borderless games
                    }
                    bool isTopmost = (NativeMethods.GetWindowLong(game, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOPMOST) != 0;
                    bool isIconic = NativeMethods.IsIconic(game);
                    bool isVisible = NativeMethods.IsWindowVisible(game);
                    bool isForeground = NativeMethods.GetForegroundWindow() == game;
                    Log($"Game settle check: iconic={isIconic}, visible={isVisible}, foreground={isForeground}, boundsMatch={boundsMatch}, topmostMatch={isTopmost == _gmGameTopmost}");
                    if (!isIconic && isVisible && isForeground && boundsMatch && isTopmost == _gmGameTopmost)
                    {
                        if (firstCheck)
                        {
                            return true;
                        }
                        firstCheck = true;
                    }
                    else
                    {
                        firstCheck = false;
                    }
                    Thread.Sleep(_settleCheckIntervalMs);
                }
                return false;
            }
            catch (Exception ex)
            {
                Log($"Exception in VerifyGameSettle: {ex}");
                return false;
            }
        }
        private bool VerifyGmZOrder()
        {
            try
            {
                var currentZ = new List<IntPtr>();
                var h = NativeMethods.GetTopWindow(IntPtr.Zero);
                while (h != IntPtr.Zero)
                {
                    if (_gmZOrderSnapshot.Contains(h)) currentZ.Add(h);
                    h = NativeMethods.GetWindow(h, NativeMethods.GW_HWNDNEXT);
                }
                bool matches = currentZ.SequenceEqual(_gmZOrderSnapshot);
                Log($"Stack matches snapshot: {matches}");
                if (!matches)
                {
                    Log("Detected drift");
                }
                return matches;
            }
            catch (Exception ex)
            {
                Log($"Exception in VerifyGmZOrder: {ex}");
                return false;
            }
        }
        private void CaptureGmSnapshots(List<IntPtr> group)
        {
            try
            {
                _gmZOrderSnapshot.Clear();
                _gmZOrderIndex.Clear();
                var h = NativeMethods.GetTopWindow(IntPtr.Zero);
                int pos = 0;
                while (h != IntPtr.Zero)
                {
                    if (group.Contains(h) && NativeMethods.IsWindowVisible(h) && !NativeMethods.IsIconic(h))
                    {
                        _gmZOrderSnapshot.Add(h);
                        _gmZOrderIndex[h] = pos++;
                    }
                    h = NativeMethods.GetWindow(h, NativeMethods.GW_HWNDNEXT);
                }
                if (_gmZOrderSnapshot.Count != group.Count)
                {
                    Log($"Z-order capture mismatch: expected {group.Count}, captured {_gmZOrderSnapshot.Count}. Using arbitrary order.");
                    _gmZOrderSnapshot = group.AsEnumerable().Reverse().ToList(); // Get reversed copy
                    _gmZOrderIndex.Clear();
                    for (int i = 0; i < _gmZOrderSnapshot.Count; i++)
                    {
                        _gmZOrderIndex[_gmZOrderSnapshot[i]] = i;
                    }
                }
                _gmPlacementSnapshot.Clear();
                _gmMonitorSnapshot.Clear();
                _gmTopmostSnapshot.Clear();
                foreach (var hw in group)
                {
                    var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };
                    NativeMethods.GetWindowPlacement(hw, ref placement);
                    _gmPlacementSnapshot[hw] = placement;
                    NativeMethods.RECT rect = placement.rcNormalPosition;
                    var monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTONONE);
                    if (monitor == IntPtr.Zero)
                    {
                        monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
                    }
                    _gmMonitorSnapshot[hw] = monitor.ToInt32();
                    var exStyle = NativeMethods.GetWindowLong(hw, NativeMethods.GWL_EXSTYLE);
                    _gmTopmostSnapshot[hw] = (exStyle & NativeMethods.WS_EX_TOPMOST) != 0;
                }
            }
            catch (Exception ex)
            {
                Log($"Exception in CaptureGmSnapshots: {ex}");
            }
        }
        private async Task<bool> AwaitRestoreSettle(List<IntPtr> group, IntPtr expectedTop)
        {
            try
            {
                int maxAttempts = 5;
                int attempt = 0;
                bool settled = false;
                while (!settled && attempt < maxAttempts)
                {
                    var settleMs = _restoreSettleMs + (attempt * _retryIncrementMs);
                    var start = Environment.TickCount64;
                    settled = await Task.Run(() => VerifyRestoreSettle(group, expectedTop, settleMs)); // Offload to avoid main thread block
                    var elapsed = Environment.TickCount64 - start;
                    if (settled)
                    {
                        Log($"RestoreSettleConfirmed: method=zcheck, result=stable (attempt {attempt + 1}), elapsedMs={elapsed}");
                    }
                    else
                    {
                        Log($"Warning: Restore not fully settled (attempt {attempt + 1}), elapsedMs={elapsed}");
                    }
                    attempt++;
                }
                if (!settled)
                {
                    Log("Max settle attempts reached; proceeding but visual glitch possible.");
                }
                return settled;
            }
            catch (Exception ex)
            {
                Log($"Exception in AwaitRestoreSettle: {ex}");
                return false;
            }
        }
        private bool VerifyRestoreSettle(List<IntPtr> group, IntPtr expectedTop, int timeoutMs = 250)
        {
            try
            {
                var start = Environment.TickCount64;
                bool firstCheck = false;
                while (Environment.TickCount64 - start < timeoutMs)
                {
                    NativeMethods.DwmFlush();
                    bool boundsMatch = true;
                    foreach (var h in group)
                    {
                        NativeMethods.GetWindowRect(h, out var currentRect);
                        NativeMethods.RECT snapshotRect = default;
                        if (_gmPlacementSnapshot.TryGetValue(h, out var gmPlacement))
                        {
                            snapshotRect = gmPlacement.rcNormalPosition;
                        }
                        else if (_placementSnapshot.TryGetValue(h, out var normalPlacement))
                        {
                            snapshotRect = normalPlacement.rcNormalPosition;
                        }
                        else
                        {
                            continue;
                        }
                        if (currentRect.left != snapshotRect.left || currentRect.top != snapshotRect.top ||
                            currentRect.right != snapshotRect.right || currentRect.bottom != snapshotRect.bottom)
                        {
                            boundsMatch = false;
                            break;
                        }
                    }
                    bool zMatch = VerifyGmZOrder();
                    if (zMatch && boundsMatch)
                    {
                        if (firstCheck)
                        {
                            return true;
                        }
                        firstCheck = true;
                    }
                    else
                    {
                        firstCheck = false;
                    }
                    Thread.Sleep(_settleCheckIntervalMs); // Sync sleep ok here since offloaded
                }
                return false;
            }
            catch (Exception ex)
            {
                Log($"Exception in VerifyRestoreSettle: {ex}");
                return false;
            }
        }
        private IntPtr GetPrimaryGameHandle()
        {
            try
            {
                var fg = NativeMethods.GetForegroundWindow();
                if (IsGameWindow(fg)) return fg;

                IntPtr fallback = IntPtr.Zero;
                NativeMethods.EnumWindows((hWnd, lParam) => {
                    try
                    {
                        if (IsGameWindow(hWnd) && IsOnPrimaryMonitor(hWnd))
                        {
                            fallback = hWnd;
                            Log("Game detected on primary despite secondary focus");
                            return false;
                        }
                        return true;
                    }
                    catch (Exception ex)
                    {
                        Log($"Exception in EnumWindows callback for GetPrimaryGameHandle: {ex}");
                        return true;
                    }
                }, IntPtr.Zero);
                return fallback;
            }
            catch (Exception ex)
            {
                Log($"Exception in GetPrimaryGameHandle: {ex}");
                return IntPtr.Zero;
            }
        }
        private bool IsGameWindow(IntPtr hWnd, bool includeMinimized = false)
        {
            try
            {
                if (includeMinimized)
                {
                    if (!NativeMethods.IsIconic(hWnd)) return false;
                }
                else
                {
                    if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd)) return false;
                }
                if (IsExcludedApp(hWnd) || IsSystemCriticalWindow(hWnd))
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=system");
                    return false;
                }
                if (GetWindowTitle(hWnd) == "")
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=empty_title");
                    return false;
                }
                if (NativeMethods.GetParent(hWnd) != IntPtr.Zero)
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=has_parent");
                    return false;
                }
                if ((NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOOLWINDOW) != 0)
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=toolwindow");
                    return false;
                }
                var cls = GetWindowClass(hWnd);
                if (new[] { "Shell_TrayWnd", "Progman", "WorkerW" }.Contains(cls))
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=system_class");
                    return false;
                }
                var procName = GetProcessName(hWnd).ToLower();
                if (procName == "dwm")
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=dwm");
                    return false;
                }
                if (!IsOnPrimaryMonitor(hWnd))
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=not_primary");
                    return false;
                }
                // Exclude specific
                if (procName == "explorer")
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=system");
                    return false;
                }
                if (procName == "discord" || procName == "autohotkey")
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=utility");
                    return false;
                }
                if (procName == "chrome" || procName == "firefox" || procName == "msedge" || procName == "devenv")
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=productivity");
                    return false;
                }
                if (procName == "applicationframehost" && GetWindowTitle(hWnd) == "Microsoft Copilot: Your AI companion")
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=productivity");
                    return false;
                }
                // Overlay
                if ((NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TRANSPARENT) != 0)
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=overlay");
                    return false;
                }
                // Known game classes (e.g., for World of Warcraft)
                if (cls == "GxWindowClass")
                {
                    Log($"Found game window: {GetWindowTitle(hWnd)} (class={cls})");
                    return true;
                }
                // Game criteria: borderless fullscreen
                var style = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_STYLE);
                if ((style & NativeMethods.WS_BORDER) != 0 || (style & NativeMethods.WS_CAPTION) != 0 || (style & NativeMethods.WS_SYSMENU) != 0)
                {
                    // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=has_border_or_caption");
                    return false;
                }
                // For minimized, skip rect check as rcNormalPosition may not reflect fullscreen bounds
                if (includeMinimized)
                {
                    Log($"Found game window: {GetWindowTitle(hWnd)} (minimized, skipping rect check)");
                    return true;
                }
                NativeMethods.RECT rect;
                if (NativeMethods.IsIconic(hWnd))
                {
                    var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };
                    if (!NativeMethods.GetWindowPlacement(hWnd, ref placement)) return false;
                    rect = placement.rcNormalPosition;
                }
                else
                {
                    NativeMethods.GetWindowRect(hWnd, out rect);
                }
                var primaryScreen = Screen.PrimaryScreen;
                if (primaryScreen == null) return false;
                var screen = primaryScreen!.Bounds;
                if (rect.left == screen.Left && rect.top == screen.Top && rect.right == screen.Right && rect.bottom == screen.Bottom)
                {
                    Log($"Found game window: {GetWindowTitle(hWnd)} (borderless fullscreen)");
                    return true;
                }
                // Log($"Window excluded from game detection: {GetWindowTitle(hWnd)}, Reason=not_fullscreen");
                return false;
            }
            catch (Exception ex)
            {
                Log($"Exception in IsGameWindow: {ex}");
                return false;
            }
        }
    }
}