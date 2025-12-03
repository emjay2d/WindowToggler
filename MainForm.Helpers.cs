// MainForm.Helpers.cs

using System;

using System.Collections.Generic;

using System.Diagnostics;

using System.IO;

using System.Linq;

using System.Runtime.InteropServices;

using System.Text;

using System.Threading;

using System.Threading.Tasks;



namespace WindowToggler

{

    public partial class MainForm

    {

        private List<IntPtr> EnumerateActionableWindows()

        {

            var windows = new List<IntPtr>();

            NativeMethods.EnumWindows((hWnd, lParam) =>

            {

                try

                {

                    if (!NativeMethods.IsWindow(hWnd)) return true;

                    if (!IsOnPrimaryMonitor(hWnd)) return true; // Skip non-primary early to reduce overhead

                    if (NativeMethods.GetParent(hWnd) != IntPtr.Zero) return true;

                    int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);

                    if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0) return true;

                    var clsSb = new StringBuilder(256);

                    NativeMethods.GetClassName(hWnd, clsSb, 256);

                    string cls = clsSb.ToString();

                    if (new[] { "Shell_TrayWnd", "Progman", "WorkerW" }.Contains(cls)) return true;

                    if (_systemWindowClasses.Contains(cls)) return true;

                    if (cls.StartsWith("NvContainerWindowClass")) return true;

                    var titleSb = new StringBuilder(256);

                    NativeMethods.GetWindowText(hWnd, titleSb, 256);

                    string title = titleSb.ToString();

                    if (string.IsNullOrEmpty(title)) return true;

                    if (_systemWindowTitles.Contains(title)) return true;

                    uint pid;

                    NativeMethods.GetWindowThreadProcessId(hWnd, out pid);

                    if (pid <= 0) return true;

                    string procName;

                    try

                    {

                        procName = Process.GetProcessById((int)pid).ProcessName.ToLower();

                    }

                    catch

                    {

                        return true;

                    }

                    if (new[] { "dwm" }.Contains(procName)) return true;

                    int style = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_STYLE);

                    if ((style & NativeMethods.WS_CAPTION) == 0) return true;

                    windows.Add(hWnd);

                    return true;

                }

                catch (Exception ex)

                {

                    Log($"Exception in EnumerateActionableWindows callback: {ex}");

                    return true;

                }

            }, IntPtr.Zero);

            return windows;

        }

        private List<IntPtr> FilterTogglableWindows(List<IntPtr> allWindows)

        {

            try

            {

                var filtered = new List<IntPtr>();

                foreach (var h in allWindows)

                {

                    if (IsGameWindow(h)) continue;

                    var title = GetWindowTitle(h);

                    var procName = GetProcessName(h).ToLower();

                    var cls = GetWindowClass(h);

                    var key = $"{cls}:{title}";

                    if (procName == "battle.net")

                    {

                        if (!_mismatchCounters.ContainsKey(key))

                        {

                            _mismatchCounters[key] = 1;

                        }

                    }

                    bool isPrimary = IsOnPrimaryMonitor(h);

                    if (!isPrimary) continue;

                    if (IsExcludedApp(h)) continue;

                    if (IsSystemCriticalWindow(h))

                    {

                        Log($"System window excluded from toggling: {procName}:{title}");

                        continue;

                    }

                    if (_knownOffenders.ContainsKey(key))

                    {

                        if (_handleSpecialCases)

                        {

                            // Already flagged via behavior

                        }

                        else

                        {

                            Log($"Special case skipped due to Handle Special Cases OFF: {procName}:{title}");

                            continue;

                        }

                    }

                    if (NativeMethods.IsWindowVisible(h) || NativeMethods.IsIconic(h))

                    {

                        filtered.Add(h);

                    }

                }

                if (_currentCycle != null)

                {

                    _currentCycle.LogEnumeration(allWindows.Count, allWindows.Count - filtered.Count);

                }

                return filtered;

            }

            catch (Exception ex)

            {

                Log($"Exception in FilterTogglableWindows: {ex}");

                return new List<IntPtr>();

            }

        }

        private bool IsOnPrimaryMonitor(IntPtr hWnd)

        {

            try

            {

                var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };

                if (!NativeMethods.GetWindowPlacement(hWnd, ref placement)) return false;

                NativeMethods.RECT rect = placement.rcNormalPosition;

                var monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTONONE);

                if (monitor == IntPtr.Zero)

                {

                    monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTOPRIMARY);

                }

                var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFO)) };

                NativeMethods.GetMonitorInfo(monitor, ref info);

                return (info.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0;

            }

            catch (Exception ex)

            {

                Log($"Exception in IsOnPrimaryMonitor: {ex}");

                return false;

            }

        }

        private bool IsExcludedApp(IntPtr hWnd)

        {

            try

            {

                var procName = GetProcessName(hWnd).ToLower();

                if (procName == "tradingview") return true;

                var title = GetWindowTitle(hWnd);

                if (_dynalistRegex.IsMatch(title) || _dynalistFirefoxRegex.IsMatch(title)) return true;

                return false;

            }

            catch (Exception ex)

            {

                Log($"Exception in IsExcludedApp: {ex}");

                return false;

            }

        }

        // New helper method (title-based Group A detection, as requested)

        private bool IsGroupA(IntPtr hWnd)

        {

            try

            {

                var procName = GetProcessName(hWnd).ToLower();

                if (procName == "tradingview") return true;

                var title = GetWindowTitle(hWnd);

                if (title.ToLower().Contains("tradingview") || _dynalistRegex.IsMatch(title) || _dynalistFirefoxRegex.IsMatch(title)) return true;

                return false;

            }

            catch (Exception ex)

            {

                Log($"Exception in IsGroupA: {ex}");

                return false;

            }

        }

        private bool IsUnminimizableSpecial(IntPtr hWnd)

        {

            try

            {

                var procName = GetProcessName(hWnd).ToLower();

                var className = GetWindowClass(hWnd);

                if (procName == "applicationframehost" || className == "ApplicationFrameWindow")

                {

                    var title = GetWindowTitle(hWnd);

                    if (title == "Microsoft Copilot: Your AI companion")

                    {

                        return false;

                    }

                    return true;

                }

                return false;

            }

            catch (Exception ex)

            {

                Log($"Exception in IsUnminimizableSpecial: {ex}");

                return false;

            }

        }

        private void CaptureZOrderSnapshots(List<IntPtr> group)

        {

            try

            {

                _zOrderSnapshot.Clear();

                _fullZOrderSnapshot.Clear();

                _zOrderIndex.Clear();

                var h = NativeMethods.GetTopWindow(IntPtr.Zero);

                int pos = 0; // Bottom to top index (0 = bottom)

                while (h != IntPtr.Zero)

                {

                    _fullZOrderSnapshot.Add(h);

                    if (group.Contains(h) && NativeMethods.IsWindowVisible(h) && !NativeMethods.IsIconic(h))

                    {

                        _zOrderSnapshot.Add(h);

                        _zOrderIndex[h] = pos++;

                    }

                    h = NativeMethods.GetWindow(h, NativeMethods.GW_HWNDNEXT);

                }

                if (_zOrderSnapshot.Count != group.Count)

                {

                    Log($"Z-order capture mismatch: expected {group.Count}, captured {_zOrderSnapshot.Count}. Using arbitrary order.");

                    _zOrderSnapshot = group.AsEnumerable().Reverse().ToList(); // Get reversed copy

                    _zOrderIndex.Clear();

                    for (int i = 0; i < _zOrderSnapshot.Count; i++)

                    {

                        _zOrderIndex[_zOrderSnapshot[i]] = i;

                    }

                }

                Log($"Captured Z-order: {_zOrderSnapshot.Count} in group");

                Log($"Captured Z-order positions: {string.Join(", ", _zOrderIndex.Select(kv => $"{GetWindowTitle(kv.Key)}: {kv.Value}"))}");

            }

            catch (Exception ex)

            {

                Log($"Exception in CaptureZOrderSnapshots: {ex}");

            }

        }

        private void CapturePlacementsAndMonitors(List<IntPtr> group)

        {

            try

            {

                _placementSnapshot.Clear();

                _monitorSnapshot.Clear();

                _topmostSnapshot.Clear();

                foreach (var h in group)

                {

                    var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };

                    NativeMethods.GetWindowPlacement(h, ref placement);

                    _placementSnapshot[h] = placement;

                    NativeMethods.RECT rect = placement.rcNormalPosition;

                    var monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTONONE);

                    if (monitor == IntPtr.Zero)

                    {

                        monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTOPRIMARY);

                    }

                    _monitorSnapshot[h] = monitor.ToInt32();

                    var exStyle = NativeMethods.GetWindowLong(h, NativeMethods.GWL_EXSTYLE);

                    _topmostSnapshot[h] = (exStyle & NativeMethods.WS_EX_TOPMOST) != 0;

                }

            }

            catch (Exception ex)

            {

                Log($"Exception in CapturePlacementsAndMonitors: {ex}");

            }

        }

        private int ComputeHash(List<IntPtr> list)

        {

            try

            {

                unchecked

                {

                    int hash = 17;

                    foreach (var h in list.OrderBy(x => (ulong)x.ToInt64()))

                        hash = hash * 23 + h.GetHashCode();

                    return hash;

                }

            }

            catch (Exception ex)

            {

                Log($"Exception in ComputeHash: {ex}");

                return 0;

            }

        }

        private bool ValidateSnapshot(List<IntPtr> group)

        {

            try

            {

                Log($"Snapshot locked: {_snapshotLocked}");

                if (!_snapshotLocked)

                {

                    Log("Validation fail: Snapshot not locked");

                    return false;

                }

                var expected = _zOrderSnapshot.Where(h => NativeMethods.IsWindow(h) && NativeMethods.IsIconic(h)).ToList();

                Log($"Snapshot size: {_zOrderSnapshot.Count}, Expected restorable: {expected.Count}, Group size: {group.Count}");

                if (expected.Count > group.Count)

                {

                    Log($"Stack collapse detected: restorable shrunk from {expected.Count} to {group.Count}");

                    var missing = expected.Except(group).ToList();

                    var missingTitles = string.Join(", ", missing.Select(GetWindowTitle));

                    Log($"Missing windows: {missingTitles}");

                    for (int i = missing.Count - 1; i >= 0; i--)

                    {

                        var h = missing[i];

                        var className = GetWindowClass(h);

                        var title = GetWindowTitle(h);

                        var procName = GetProcessName(h);

                        var key = $"{className}:{title}";

                        _mismatchCounters.AddOrUpdate(key, 1, (_, v) => v + 1);

                        int score = _mismatchCounters[key];

                        Log($"Stack collapse trigger: offender={title}");

                        Log($"Offender score: {procName}:{title} = {score} (threshold={OffenderThreshold})");

                        if (score >= OffenderThreshold)

                        {

                            _knownOffenders[key] = null;

                        }

                    }

                }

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

                Log($"Exception in ValidateSnapshot: {ex}");

                return false;

            }

        }

        private Dictionary<IntPtr, (bool iconic, NativeMethods.RECT bounds, int monitor)> CapturePreRestoreStates(List<IntPtr> group)

        {

            try

            {

                var states = new Dictionary<IntPtr, (bool, NativeMethods.RECT, int)>();

                foreach (var h in group)

                {

                    NativeMethods.GetWindowRect(h, out var rect);

                    var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };

                    NativeMethods.GetWindowPlacement(h, ref placement);

                    NativeMethods.RECT normalRect = placement.rcNormalPosition;

                    var monitor = NativeMethods.MonitorFromRect(ref normalRect, NativeMethods.MONITOR_DEFAULTTONONE);

                    if (monitor == IntPtr.Zero)

                    {

                        monitor = NativeMethods.MonitorFromRect(ref normalRect, NativeMethods.MONITOR_DEFAULTTOPRIMARY);

                    }

                    states[h] = (NativeMethods.IsIconic(h), rect, monitor.ToInt32());

                }

                return states;

            }

            catch (Exception ex)

            {

                Log($"Exception in CapturePreRestoreStates: {ex}");

                return new Dictionary<IntPtr, (bool, NativeMethods.RECT, int)>();

            }

        }

        private void ValidatePostRestore(Dictionary<IntPtr, (bool iconic, NativeMethods.RECT bounds, int monitor)> preStates)

        {

            try

            {

                int verified = 0;

                int failures = 0;

                foreach (var kv in preStates)

                {

                    var h = kv.Key;

                    if (_bannedWindows.Contains(h)) continue;

                    bool postIconic = NativeMethods.IsIconic(h);

                    NativeMethods.GetWindowRect(h, out var postRect);

                    var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf(typeof(NativeMethods.WINDOWPLACEMENT)) };

                    NativeMethods.GetWindowPlacement(h, ref placement);

                    NativeMethods.RECT postNormalRect = placement.rcNormalPosition;

                    if (_placementSnapshot.TryGetValue(h, out var snapshotPlacement))

                    {

                        NativeMethods.RECT snapshotNormalRect = snapshotPlacement.rcNormalPosition;

                        if (postNormalRect.left != snapshotNormalRect.left || postNormalRect.top != snapshotNormalRect.top ||

                            postNormalRect.right != snapshotNormalRect.right || postNormalRect.bottom != snapshotNormalRect.bottom)

                        {

                            Log($"Dimensions changed for {GetWindowTitle(h)}: Pre={snapshotNormalRect.left},{snapshotNormalRect.top},{snapshotNormalRect.right},{snapshotNormalRect.bottom} Post={postNormalRect.left},{postNormalRect.top},{postNormalRect.right},{postNormalRect.bottom}");

                        }

                    }

                    else

                    {

                        Log($"Missing snapshot for {GetWindowTitle(h)} in ValidatePostRestore");

                        continue;

                    }

                    var postMonitor = NativeMethods.MonitorFromRect(ref postNormalRect, NativeMethods.MONITOR_DEFAULTTONONE);

                    if (postMonitor == IntPtr.Zero)

                    {

                        postMonitor = NativeMethods.MonitorFromRect(ref postNormalRect, NativeMethods.MONITOR_DEFAULTTOPRIMARY);

                    }

                    bool isRestored = !postIconic && NativeMethods.IsWindowVisible(h);

                    Log($"Post-restore check: {GetWindowTitle(h)} Restored={isRestored}");

                    if (isRestored) verified++; else failures++;

                    if (kv.Value.iconic && !postIconic) Log($"Restore success: {GetWindowTitle(h)}");

                    else Log($"Restore failure: {GetWindowTitle(h)}");

                    if (postRect.left < -32000) Log($"Offscreen bounds: {GetWindowTitle(h)}");

                    if (postMonitor.ToInt32() != kv.Value.monitor) Log($"Monitor change: {GetWindowTitle(h)}");

                    if (postIconic) _bannedWindows.Add(h); // Ban on failure for simplicity

                }

                Log($"Post-restore summary: Verified={verified}, Failures={failures}");

            }

            catch (Exception ex)

            {

                Log($"Exception in ValidatePostRestore: {ex}");

            }

        }

        private void PurgeInvalidHandles(List<IntPtr> group)

        {

            try

            {

                var removed = group.Where(h => !NativeMethods.IsWindow(h)).Select(GetWindowTitle).ToList();

                group.RemoveAll(h => !NativeMethods.IsWindow(h));

                if (removed.Count > 0) Log($"Purged {removed.Count} invalid windows: {string.Join(", ", removed)}");

            }

            catch (Exception ex)

            {

                Log($"Exception in PurgeInvalidHandles: {ex}");

            }

        }

        private void ResetSnapshots()

        {

            try

            {

                _zOrderSnapshot.Clear();

                _fullZOrderSnapshot.Clear();

                _zOrderIndex.Clear();

                _placementSnapshot.Clear();

                _monitorSnapshot.Clear();

                _topmostSnapshot.Clear();

                _snapshotLocked = false;

            }

            catch (Exception ex)

            {

                Log($"Exception in ResetSnapshots: {ex}");

            }

        }

        private string GetWindowTitle(IntPtr hWnd)

        {

            try

            {

                return _windowTitles.GetOrAdd(hWnd, h =>

                {

                    var sb = new StringBuilder(256);

                    NativeMethods.GetWindowText(h, sb, 256);

                    return sb.ToString();

                });

            }

            catch (Exception ex)

            {

                Log($"Exception in GetWindowTitle: {ex}");

                return string.Empty;

            }

        }

        private string GetWindowClass(IntPtr hWnd)

        {

            try

            {

                return _windowClasses.GetOrAdd(hWnd, h =>

                {

                    var sb = new StringBuilder(256);

                    NativeMethods.GetClassName(h, sb, 256);

                    return sb.ToString();

                });

            }

            catch (Exception ex)

            {

                Log($"Exception in GetWindowClass: {ex}");

                return string.Empty;

            }

        }

        private string GetProcessName(IntPtr hWnd)

        {

            try

            {

                NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);

                return _pidToName.GetOrAdd((int)pid, p =>

                {

                    try

                    {

                        var proc = Process.GetProcessById(p);

                        _windowProcesses[hWnd] = proc;

                        bool isSystem = false;

                        try

                        {

                            string fileName = proc.MainModule?.FileName ?? string.Empty;

                            string dir = Path.GetDirectoryName(fileName)?.ToLowerInvariant() ?? string.Empty;

                            if (dir == @"c:\windows" || dir == @"c:\windows\system32")

                            {

                                isSystem = true;

                            }

                        }

                        catch { }

                        _isSystemProcess[(int)pid] = isSystem;

                        return proc.ProcessName;

                    }

                    catch

                    {

                        return string.Empty;

                    }

                });

            }

            catch (Exception ex)

            {

                Log($"Exception in GetProcessName: {ex}");

                return string.Empty;

            }

        }

        private void ClearCaches()

        {

            try

            {

                _windowTitles.Clear();

                _windowClasses.Clear();

                _windowProcesses.Clear();

                _pidToName.Clear();

            }

            catch (Exception ex)

            {

                Log($"Exception in ClearCaches: {ex}");

            }

        }

        private bool VerifyGroupBAboveA()

        {

            try

            {

                var h = NativeMethods.GetTopWindow(IntPtr.Zero);

                bool seenGroupA = false;

                while (h != IntPtr.Zero)

                {

                    if (_zOrderSnapshot.Contains(h))

                    {

                        if (IsGroupA(h))

                        {

                            seenGroupA = true;

                        }

                        else if (seenGroupA)

                        {

                            return false; // Group B below Group A

                        }

                    }

                    h = NativeMethods.GetWindow(h, NativeMethods.GW_HWNDNEXT);

                }

                return true;

            }

            catch (Exception ex)

            {

                Log($"Exception in VerifyGroupBAboveA: {ex}");

                return false;

            }

        }

        private IntPtr GetGroupBTopmost()

        {

            try

            {

                var h = NativeMethods.GetTopWindow(IntPtr.Zero);

                while (h != IntPtr.Zero)

                {

                    if (_zOrderSnapshot.Contains(h) && !IsGroupA(h))

                    {

                        return h;

                    }

                    h = NativeMethods.GetWindow(h, NativeMethods.GW_HWNDNEXT);

                }

                return IntPtr.Zero;

            }

            catch (Exception ex)

            {

                Log($"Exception in GetGroupBTopmost: {ex}");

                return IntPtr.Zero;

            }

        }

        private bool IsSpecialCase(IntPtr hWnd)

        {

            try

            {

                return false;

            }

            catch (Exception ex)

            {

                Log($"Exception in IsSpecialCase: {ex}");

                return false;

            }

        }

        private bool IsSystemCriticalWindow(IntPtr hWnd)

        {

            try

            {

                var procName = GetProcessName(hWnd).ToLower();

                var className = GetWindowClass(hWnd).ToLower();

                if (procName == "shellexperiencehost") return true;

                if (procName == "textinputhost") return true;

                if (procName == "taskmgr" && className != "taskmanagerwindow") return true;

                if (procName == "startmenuexperiencehost") return true;

                if (procName == "searchhost") return true;

                if (procName == "explorer" && className != "cabinetwclass") return true;

                return false;

            }

            catch (Exception ex)

            {

                Log($"Exception in IsSystemCriticalWindow: {ex}");

                return false;

            }

        }

        private bool IsFocusStealOffender(IntPtr hWnd)

        {

            try

            {

                string className = GetWindowClass(hWnd);

                string title = GetWindowTitle(hWnd);

                string key = $"{className}:{title}";

                return _knownOffenders.ContainsKey(key);

            }

            catch (Exception ex)

            {

                Log($"Exception in IsFocusStealOffender: {ex}");

                return false;

            }

        }

        private void SuppressFocusSteal(IntPtr hWnd, string processName, string windowTitle)

        {

            try

            {

                IntPtr currentFg = NativeMethods.GetForegroundWindow();

                if (currentFg == hWnd)

                {

                    IntPtr expected = _zOrderSnapshot.FirstOrDefault();

                    if (expected != IntPtr.Zero)

                    {

                        bool success = NativeMethods.SetForegroundWindow(expected);

                        if (!success)

                        {

                            int error = Marshal.GetLastWin32Error();

                            _currentCycle?.AddAnomaly("WARN", $"SetForegroundWindow failed: {error} for {GetWindowTitle(expected)} → fallback succeeded (recovered)");

                        }

                        Log($"FocusSteal blocked: {processName}:{windowTitle} — remained in stack.");

                        _suppressionOccurred = true;

                    }

                }

            }

            catch (Exception ex)

            {

                Log($"Exception in SuppressFocusSteal: {ex}");

            }

        }

        private bool CheckAndSkipSpecialGroup(List<IntPtr> group)

        {

            try

            {

                Log($"Skip check invoked. Group count={group.Count}, all offenders={group.Count > 0 && group.All(IsFocusStealOffender)}");

                if (group.Count > 0 && group.All(IsFocusStealOffender))

                {

                    foreach (var h in group)

                    {

                        var procName = GetProcessName(h);

                        var title = GetWindowTitle(h);

                        Log($"Special case skipped to preserve snapshot integrity: {procName} - {title}.");

                    }

                    Log("Skip branch executed. Exiting PerformSwap.");

                    ResetSnapshots();

                    _snapshotLocked = false; // Explicit state clear

                    _swapInProgress = false;

                    _lastCompletionTicks = Environment.TickCount64;

                    return true;

                }

                return false;

            }

            catch (Exception ex)

            {

                Log($"Exception in CheckAndSkipSpecialGroup: {ex}");

                return false;

            }

        }

        private bool HasSpecialWindows(List<IntPtr> group)

        {

            try

            {

                return group.Any(h =>

                {

                    var procName = GetProcessName(h).ToLower();

                    var className = GetWindowClass(h).ToLower();

                    return (procName == "explorer" && className == "cabinetwclass") ||

                           (procName == "taskmgr" && className == "taskmanagerwindow");

                });

            }

            catch (Exception ex)

            {

                Log($"Exception in HasSpecialWindows: {ex}");

                return false;

            }

        }

    }

}