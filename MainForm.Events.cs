// MainForm.Events.cs

using System;

using System.Collections.Generic;

using System.Linq;

using System.Threading.Tasks;

using System.Windows.Forms;

using System.Runtime.InteropServices;

using Microsoft.Win32;



namespace WindowToggler

{

    public partial class MainForm

    {

        private void SetupHooks()

        {

            try

            {

                _winEventHookForeground = NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventDelegate, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);

                if (_winEventHookForeground == IntPtr.Zero) Log("Failed to set foreground event hook");

                else Log("Foreground event hook set");

                _winEventHookMinimize = NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_MINIMIZESTART, NativeMethods.EVENT_SYSTEM_MINIMIZESTART, IntPtr.Zero, _winEventDelegate, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);

                if (_winEventHookMinimize == IntPtr.Zero) Log("Failed to set minimize event hook");

                else Log("Minimize event hook set");

                _winEventHookDestroy = NativeMethods.SetWinEventHook(NativeMethods.EVENT_OBJECT_DESTROY, NativeMethods.EVENT_OBJECT_DESTROY, IntPtr.Zero, _winEventDelegate, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);

                if (_winEventHookDestroy == IntPtr.Zero) Log("Failed to set destroy event hook");

                else Log("Destroy event hook set");

            }

            catch (Exception ex)

            {

                Log($"Exception setting up hooks: {ex}");

            }

        }

        private void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hWnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)

        {

            try

            {

                if (eventType == NativeMethods.EVENT_OBJECT_DESTROY && hWnd == _gmGameHandle && _gmSnapshotLocked)

                {

                    Log("Game window closed");

                    Log("Context switch: GameMode deactivated, Work Mode restored");

                    PerformGameRestore().FireAndForget();

                    return;

                }

                if (_swapInProgress)

                {

                    if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND)

                    {

                        _foregroundEventTimes.GetOrAdd(hWnd, _ => new List<uint>()).Add(dwmsEventTime);

                        var list = _foregroundEventTimes[hWnd];

                        list.Sort();

                        bool hasRepeated = false;

                        for (int i = 1; i < list.Count; i++)

                        {

                            if (list[i] - list[i - 1] <= 2000)

                            {

                                hasRepeated = true;

                                break;

                            }

                        }

                        if (hasRepeated && !_repeatedStealTriggered.ContainsKey(hWnd))

                        {

                            _repeatedStealTriggered[hWnd] = null;

                            string className = GetWindowClass(hWnd);

                            string title = GetWindowTitle(hWnd);

                            string key = $"{className}:{title}";

                            string procName = GetProcessName(hWnd);

                            _mismatchCounters.AddOrUpdate(key, 1, (_, v) => v + 1);

                            int score = _mismatchCounters[key];

                            Log($"Offender score: {procName}:{title} = {score} (threshold={OffenderThreshold})");

                            if (score >= OffenderThreshold)

                            {

                                _knownOffenders[key] = null;

                                if (_handleSpecialCases)

                                {

                                    SuppressFocusSteal(hWnd, procName, title);

                                }

                            }

                        }

                        if (_currentCycle != null && eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND)

                        {

                            _currentCycle.AddChurn(GetWindowTitle(hWnd));

                        }

                    }

                    else if (eventType == NativeMethods.EVENT_SYSTEM_MINIMIZESTART)

                    {

                        _minimizeEvents.AddOrUpdate(hWnd, 1, (_, count) => count + 1);

                    }

                }

                if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND)

                {

                    IntPtr newFg = hWnd;

                    long currentTicks = Environment.TickCount64;

                    if (currentTicks - _lastCycleCompletion < 250 && newFg != _expectedForeground && _expectedForeground != IntPtr.Zero)

                    {

                        if (NativeMethods.IsIconic(_expectedForeground) || !NativeMethods.IsWindow(_expectedForeground))

                        {

                            Log($"Skipping churn suppression to {_expectedForeground} as it is invalid/minimized");

                        }

                        else

                        {

                            bool success = NativeMethods.SetForegroundWindow(_expectedForeground);

                            if (!success)

                            {

                                int error = Marshal.GetLastWin32Error();

                                _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(_expectedForeground)} → fallback succeeded (recovered)");

                            }

                            Log($"Churn suppressed: forced back to {GetWindowTitle(_expectedForeground)} from {GetWindowTitle(newFg)}");

                        }

                    }

                    if (IsFocusStealOffender(newFg) && _handleSpecialCases)

                    {

                        string procName = GetProcessName(newFg);

                        string title = GetWindowTitle(newFg);

                        if (_swapInProgress)

                        {

                            SuppressFocusSteal(newFg, procName, title);

                        }

                        else

                        {

                            Log($"User activation respected: {title}");

                            _lastKnownForeground = newFg;

                        }

                    }

                    else

                    {

                        if (!_suppressForegroundLogs)

                        {

                            Log($"Foreground window changed: {GetWindowTitle(newFg)}");

                        }

                        _lastKnownForeground = newFg;

                    }

                }

                else if (eventType == NativeMethods.EVENT_SYSTEM_MINIMIZESTART && !_swapInProgress && !_gmInProgress)

                {

                    if (_suppressMinimizeLogs)

                    {

                        Log("False minimize suppressed: OS misreport ignored.");

                        return;

                    }

                    if (IsGameWindow(hWnd))

                    {

                        Log("Game window manual minimize ignored for selective toggle.");

                        return;

                    }

                    _manualMinimized.Add(hWnd);

                    Log("False minimize suppressed: OS misreport ignored.");

                }

            }

            catch (Exception ex)

            {

                Log($"Exception in WinEventProc: {ex}");

            }

        }

        private string GetEventTypeName(uint eventType)

        {

            switch (eventType)

            {

                case NativeMethods.EVENT_SYSTEM_FOREGROUND: return "EVENT_SYSTEM_FOREGROUND";

                case NativeMethods.EVENT_SYSTEM_MINIMIZESTART: return "EVENT_SYSTEM_MINIMIZESTART";

                case NativeMethods.EVENT_OBJECT_DESTROY: return "EVENT_OBJECT_DESTROY";

                default: return $"Unknown ({eventType})";

            }

        }

        protected override void WndProc(ref Message m)

        {

            if (m.Msg == NativeMethods.WM_HOTKEY)

            {

                int id = m.WParam.ToInt32();

                if (id == HotkeyIdF13)

                {

                    Log("WM_HOTKEY received for F13");

                    HandleHotkey(true).FireAndForget();

                }

                else if (id == HotkeyIdShiftF13)

                {

                    Log("WM_HOTKEY received for Shift+F13");

                    GameModeHandler().FireAndForget();

                }

            }

            base.WndProc(ref m);

        }

        private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)

        {

            BeginInvoke(new Action(() =>

            {

                Log($"UserPreferenceChanged event: Category={e.Category}");

            }));

        }

    }

}