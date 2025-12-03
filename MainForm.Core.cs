// MainForm.Core.cs

using System;

using System.Collections.Concurrent;

using System.Collections.Generic;

using System.Diagnostics;

using System.Drawing;

using System.IO;

using System.Linq;

using System.Runtime.InteropServices;

using System.Text;

using System.Text.Json;

using System.Text.RegularExpressions;

using System.Threading;

using System.Threading.Tasks;

using System.Windows.Forms;

using System.Runtime.Versioning;

using Microsoft.Win32;

using System.Timers;



namespace WindowToggler

{

    [SupportedOSPlatform("windows")] // Silences CA1416 platform-specific API warnings

    public partial class MainForm : Form

    {

        private NotifyIcon _trayIcon = new();

        private ContextMenuStrip _contextMenu = new();

        private ToolStripMenuItem _selectiveToggleItem = new();

        private ToolStripMenuItem _loggingItem = new();

        private ToolStripMenuItem _topmostActivationFixItem = new();

        private ToolStripMenuItem _groupAActiveSuppressionFixItem = new();

        private ToolStripMenuItem _foregroundChurnSuppressionFixItem = new();

        private ToolStripMenuItem _handleSpecialCasesItem = new();

        private AppSettings _settings = new();

        private readonly StringBuilder _logBuffer = new();

        private readonly object _logLock = new();

        private bool _loggingEnabled = true;

        private bool _selectiveToggle = true;

        private bool _topmostActivationFix = true;

        private bool _groupAActiveSuppressionFix = true;

        private bool _foregroundChurnSuppressionFix = true;

        private bool _handleSpecialCases = true;

        private bool _swapInProgress;

        private bool _gmInProgress;

        private bool _suppressForegroundLogs;

        private bool _suppressMinimizeLogs;

        private long _lastTriggerTicks;

        private long _lastCompletionTicks;

        private long _lastGmTriggerTicks;

        private long _lastCycleCompletion;

        private int _restoreSettleMs = 50;

        private int _settleCheckIntervalMs = 10;

        private int _retryIncrementMs = 30;

        private int _gameRetryCount = 1;

        private int _gameRetryIntervalMs = 50;

        private int _shiftF13BlockMs = 1000;

        private long _shiftF13BlockedUntil = 0;

        private List<IntPtr> _zOrderSnapshot = new();

        private List<IntPtr> _fullZOrderSnapshot = new();

        private Dictionary<IntPtr, int> _zOrderIndex = new();

        private Dictionary<IntPtr, bool> _topmostSnapshot = new();

        private Dictionary<IntPtr, NativeMethods.WINDOWPLACEMENT> _placementSnapshot = new();

        private Dictionary<IntPtr, int> _monitorSnapshot = new();

        private bool _snapshotLocked;

        private HashSet<IntPtr> _manualMinimized = new();

        private HashSet<IntPtr> _bannedWindows = new();

        private int _cycleCount;

        private NativeMethods.WinEventDelegate _winEventDelegate = null!; // Initialized in constructor

        private GCHandle _winEventDelegateHandle;

        private IntPtr _winEventHookForeground;

        private IntPtr _winEventHookMinimize;

        private IntPtr _winEventHookDestroy;

        private readonly ConcurrentDictionary<IntPtr, string> _windowTitles = new();

        private readonly ConcurrentDictionary<IntPtr, string> _windowClasses = new();

        private readonly ConcurrentDictionary<IntPtr, Process> _windowProcesses = new();

        private readonly ConcurrentDictionary<int, string> _pidToName = new();

        private readonly ConcurrentDictionary<int, bool> _isSystemProcess = new();

        private readonly Regex _dynalistRegex = new("Dynalist$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly Regex _dynalistFirefoxRegex = new(@"Dynalist.*Mozilla Firefox$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly HashSet<string> _systemWindowClasses = new() { "SysAnimate32", "SysDateTimePick32", "SysHeader32", "SysListView32", "SysMonthCal32", "msctls_progress32", "ReBarWindow32", "msctls_statusbar32", "SysTabControl32", "ToolbarWindow32", "tooltips_class32", "msctls_trackbar32", "msctls_updown32", "Button", "ComboBox", "Edit", "ListBox", "ScrollBar", "Static", "#32770", "NotifyIconOverflowWindow", "OleMainThreadWndClass", "IME", "MSCTFIME UI", "SysFader", "BluetoothNotificationAreaIconWindowClass" };

        private readonly HashSet<string> _systemWindowTitles = new() { "BroadcastListenerWindow", "Hidden Window", "Input-Sink", "NvSvc", "UxdService" };

        private readonly ConcurrentDictionary<string, int> _mismatchCounters = new();

        private readonly ConcurrentDictionary<string, object?> _knownOffenders = new();

        private const int OffenderThreshold = 2;

        private ConcurrentDictionary<IntPtr, object?> _repeatedStealTriggered = new();

        private ConcurrentDictionary<IntPtr, int> _minimizeEvents = new();

        private ConcurrentDictionary<IntPtr, List<uint>> _foregroundEventTimes = new();

        private IntPtr _lastKnownForeground = IntPtr.Zero;

        private IntPtr _expectedForeground = IntPtr.Zero;

        private bool _suppressionOccurred;

        private bool _gmAutoMinWork = false;

        private bool _gmAutoMinOther = false;

        private ToolStripMenuItem _gmAutoMinWorkItem = new();

        private ToolStripMenuItem _gmAutoMinOtherItem = new();

        private List<IntPtr> _gmZOrderSnapshot = new();

        private Dictionary<IntPtr, int> _gmZOrderIndex = new();

        private Dictionary<IntPtr, bool> _gmTopmostSnapshot = new();

        private Dictionary<IntPtr, NativeMethods.WINDOWPLACEMENT> _gmPlacementSnapshot = new();

        private Dictionary<IntPtr, int> _gmMonitorSnapshot = new();

        private bool _gmSnapshotLocked;

        private IntPtr _gmGameHandle = IntPtr.Zero;

        private NativeMethods.WINDOWPLACEMENT _gmGamePlacement;

        private bool _gmGameTopmost;

        private int _gmGameMonitor;

        private IntPtr _consoleHandle;

        private IntPtr _llHook = IntPtr.Zero;

        private NativeMethods.LowLevelKeyboardProc _llProc = null!;

        private bool _leftShiftDown;

        private bool _rightShiftDown;

        private bool _shiftDown;

        private bool _f13Down;

        private bool _graveDown;

        private bool _shiftGraveTriggered;

        private readonly SemaphoreSlim _swapSemaphore = new(1, 1);

        private readonly SemaphoreSlim _gmSemaphore = new(1, 1);

        private long _lastF13Down;

        private long _lastShiftF13Down;

        private long _lastGraveTrigger;

        private const int HotkeyIdF13 = 1;

        private const int HotkeyIdShiftF13 = 2;

        private static int _globalCycleId = 0;

        private CycleLogger? _currentCycle;

        private System.Timers.Timer? _hookWatchdogTimer;

        private class CycleLogger

        {

            public int Id { get; }

            public string Type { get; }

            public int DuplicateCount { get; set; }

            public List<string> ChurnEvents { get; } = new();

            public List<(string Severity, string Message)> Anomalies { get; } = new();

            private Stopwatch _sw;

            private MainForm _form;

            public CycleLogger(MainForm form, string type)

            {

                _form = form;

                Id = Interlocked.Increment(ref _globalCycleId);

                Type = type;

                _sw = Stopwatch.StartNew();

            }

            public void LogPhase(string phase, string message)

            {

                _form.Log($"cycle={Id} [{phase}] {message}");

            }

            public void AddAnomaly(string severity, string message)

            {

                Anomalies.Add((severity, message));

                _form.Log($"cycle={Id} [{severity}] {message}");

            }

            public void AddChurn(string transition)

            {

                ChurnEvents.Add(transition);

            }

            public void LogEnumeration(int total, int excluded)

            {

                _form.Log($"cycle={Id} [Enumerated] Windows={total}, Excluded={excluded} system");

            }

            public void LogVerify(string result, int failures)

            {

                _form.Log($"cycle={Id} [Verify] {result}, Failures={failures}");

            }

            public void Summary(string mode, string verification, int failures)

            {

                long latency = _sw.ElapsedMilliseconds;

                _form.Log($"cycle={Id} [Latency] Hotkey→Action = {latency}ms");

                if (latency > 500)

                {

                    AddAnomaly("WARN", $"High latency: {latency}ms");

                }

                string churnSummary = ChurnEvents.Any() ? $"Transitions: {string.Join(" → ", ChurnEvents)} ({ChurnEvents.Count} in {latency}ms)" : "None";

                string anomaliesSummary = Anomalies.Any() ? $"Count={Anomalies.Count} ({string.Join(", ", Anomalies.Select(a => a.Severity))})" : "None";

                _form.Log($"cycle={Id} [CycleSummary] Mode={mode} Latency={latency}ms Duplicates={DuplicateCount} Churn={churnSummary} Anomalies={anomaliesSummary} Verification={verification} Failures={failures}");

            }

        }

        public MainForm(IntPtr consoleHandle)

        {

            _consoleHandle = consoleHandle;

            this.ShowInTaskbar = false;

            this.WindowState = FormWindowState.Minimized;

            this.Visible = false;

            this.Opacity = 0;

            _winEventDelegate = WinEventProc;

            _winEventDelegateHandle = GCHandle.Alloc(_winEventDelegate);

            LoadSettings();

            SetupTrayIcon();

            SetupHooks();

            InitializeWatchdog();

            _lastKnownForeground = NativeMethods.GetForegroundWindow();

            FlushInputStates();

            ResetKeyStates();

            Log("NoWinSynth: true");

            Log("RawStateReset: shift/grave/f13=false");

            _llProc = LowLevelKeyboardHookProc;

            IntPtr hMod = Marshal.GetHINSTANCE(typeof(MainForm).Module);

            _llHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _llProc, hMod, 0);

            if (_llHook == IntPtr.Zero)

            {

                Log($"Failed to set low-level keyboard hook: {Marshal.GetLastWin32Error()}");

            }

            else

            {

                Log("Low-level keyboard hook set for F13 blocking");

            }

            _lastF13Down = 0;

            _lastShiftF13Down = 0;

            _lastGraveTrigger = 0;

            SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;

            NativeMethods.RegisterHotKey(this.Handle, HotkeyIdF13, 0, NativeMethods.VK_F13);

            NativeMethods.RegisterHotKey(this.Handle, HotkeyIdShiftF13, NativeMethods.MOD_SHIFT, NativeMethods.VK_F13);

            Log("Registered hotkeys for F13 and Shift+F13");

        }

        protected override void SetVisibleCore(bool value)

        {

            if (!IsHandleCreated) CreateHandle();

            base.SetVisibleCore(false);

        }

        private void LoadSettings()

        {

            try

            {

                if (File.Exists("settings.json"))

                {

                    var json = File.ReadAllText("settings.json");

                    var deserialized = JsonSerializer.Deserialize<AppSettings>(json);

                    if (deserialized != null)

                    {

                        _settings = deserialized;

                    }

                }

            }

            catch (Exception ex)

            {

                Log($"Exception loading settings: {ex}");

            }

            _selectiveToggle = _settings.SelectiveToggle;

            _loggingEnabled = _settings.Logging;

            _topmostActivationFix = _settings.TopmostActivationFix;

            _groupAActiveSuppressionFix = _settings.GroupAActiveSuppressionFix;

            _foregroundChurnSuppressionFix = _settings.ForegroundChurnSuppressionFix;

            _handleSpecialCases = _settings.HandleSpecialCases;

            _gmAutoMinWork = _settings.GmAutoMinWork;

            _gmAutoMinOther = _settings.GmAutoMinOther;

            if (!_loggingEnabled)

            {

                NativeMethods.ShowWindow(_consoleHandle, NativeMethods.SW_HIDE);

            }

        }

        private void SaveSettings()

        {

            try

            {

                _settings.SelectiveToggle = _selectiveToggle;

                _settings.Logging = _loggingEnabled;

                _settings.TopmostActivationFix = _topmostActivationFix;

                _settings.GroupAActiveSuppressionFix = _groupAActiveSuppressionFix;

                _settings.ForegroundChurnSuppressionFix = _foregroundChurnSuppressionFix;

                _settings.HandleSpecialCases = _handleSpecialCases;

                _settings.GmAutoMinWork = _gmAutoMinWork;

                _settings.GmAutoMinOther = _gmAutoMinOther;

                var json = JsonSerializer.Serialize(_settings);

                File.WriteAllText("settings.json", json);

            }

            catch (Exception ex)

            {

                Log($"Exception saving settings: {ex}");

            }

        }

        private void SetupTrayIcon()

        {

            try

            {

                _trayIcon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

                _trayIcon.Text = "Tray App";

                _trayIcon.Visible = true;

                _selectiveToggleItem = new ToolStripMenuItem("Selective Toggle Mode", null, OnSelectiveToggle) { Checked = _selectiveToggle };

                _loggingItem = new ToolStripMenuItem("Logging", null, OnLogging) { Checked = _loggingEnabled };

                _topmostActivationFixItem = new ToolStripMenuItem("Topmost Activation Fix", null, OnTopmostActivationFix) { Checked = _topmostActivationFix };

                _groupAActiveSuppressionFixItem = new ToolStripMenuItem("Group A Active Suppression Fix", null, OnGroupAActiveSuppressionFix) { Checked = _groupAActiveSuppressionFix };

                _foregroundChurnSuppressionFixItem = new ToolStripMenuItem("Foreground Churn Suppression Fix", null, OnForegroundChurnSuppressionFix) { Checked = _foregroundChurnSuppressionFix };

                _handleSpecialCasesItem = new ToolStripMenuItem("Handle Special Cases", null, OnHandleSpecialCases) { Checked = _handleSpecialCases };

                var exitItem = new ToolStripMenuItem("Exit", null, OnExit);

                _contextMenu.Items.Add(_selectiveToggleItem);

                _contextMenu.Items.Add(_loggingItem);

                _contextMenu.Items.Add(_topmostActivationFixItem);

                _contextMenu.Items.Add(_groupAActiveSuppressionFixItem);

                _contextMenu.Items.Add(_foregroundChurnSuppressionFixItem);

                _contextMenu.Items.Add(_handleSpecialCasesItem);

                _contextMenu.Items.Add(exitItem);

                SetupGameModeTrayItems();

                _trayIcon.ContextMenuStrip = _contextMenu;

            }

            catch (Exception ex)

            {

                Log($"Exception setting up tray icon: {ex}");

            }

        }

        private void OnSelectiveToggle(object? sender, EventArgs? e)

        {

            try

            {

                _selectiveToggle = !_selectiveToggle;

                _selectiveToggleItem.Checked = _selectiveToggle;

                SaveSettings();

            }

            catch (Exception ex)

            {

                Log($"Exception in OnSelectiveToggle: {ex}");

            }

        }

        private void OnLogging(object? sender, EventArgs? e)

        {

            try

            {

                _loggingEnabled = !_loggingEnabled;

                _loggingItem.Checked = _loggingEnabled;

                if (_loggingEnabled)

                {

                    NativeMethods.ShowWindow(_consoleHandle, NativeMethods.SW_SHOW);

                }

                else

                {

                    NativeMethods.ShowWindow(_consoleHandle, NativeMethods.SW_HIDE);

                }

                SaveSettings();

            }

            catch (Exception ex)

            {

                Log($"Exception in OnLogging: {ex}");

            }

        }

        private void OnTopmostActivationFix(object? sender, EventArgs? e)

        {

            try

            {

                _topmostActivationFix = !_topmostActivationFix;

                _topmostActivationFixItem.Checked = _topmostActivationFix;

                SaveSettings();

            }

            catch (Exception ex)

            {

                Log($"Exception in OnTopmostActivationFix: {ex}");

            }

        }

        private void OnGroupAActiveSuppressionFix(object? sender, EventArgs? e)

        {

            try

            {

                _groupAActiveSuppressionFix = !_groupAActiveSuppressionFix;

                _groupAActiveSuppressionFixItem.Checked = _groupAActiveSuppressionFix;

                SaveSettings();

            }

            catch (Exception ex)

            {

                Log($"Exception in OnGroupAActiveSuppressionFix: {ex}");

            }

        }

        private void OnForegroundChurnSuppressionFix(object? sender, EventArgs? e)

        {

            try

            {

                _foregroundChurnSuppressionFix = !_foregroundChurnSuppressionFix;

                _foregroundChurnSuppressionFixItem.Checked = _foregroundChurnSuppressionFix;

                SaveSettings();

            }

            catch (Exception ex)

            {

                Log($"Exception in OnForegroundChurnSuppressionFix: {ex}");

            }

        }

        private void OnHandleSpecialCases(object? sender, EventArgs? e)

        {

            try

            {

                _handleSpecialCases = !_handleSpecialCases;

                _handleSpecialCasesItem.Checked = _handleSpecialCases;

                SaveSettings();

                Log($"Special case handling toggled via menu: {_handleSpecialCases}");

            }

            catch (Exception ex)

            {

                Log($"Exception in OnHandleSpecialCases: {ex}");

            }

        }

        private void OnExit(object? sender, EventArgs? e)

        {

            try

            {

                Close();

            }

            catch (Exception ex)

            {

                Log($"Exception in OnExit: {ex}");

            }

        }

        private void SetupGameModeTrayItems()

        {

            try

            {

                _gmAutoMinWorkItem = new ToolStripMenuItem("Auto-Minimize Work on Game Mode", null, OnGmAutoMinWork) { Checked = _gmAutoMinWork };

                _gmAutoMinOtherItem = new ToolStripMenuItem("Auto-Minimize Other on Game Mode", null, OnGmAutoMinOther) { Checked = _gmAutoMinOther };

                _contextMenu.Items.Add(_gmAutoMinWorkItem);

                _contextMenu.Items.Add(_gmAutoMinOtherItem);

            }

            catch (Exception ex)

            {

                Log($"Exception in SetupGameModeTrayItems: {ex}");

            }

        }

        private void OnGmAutoMinWork(object? sender, EventArgs? e)

        {

            try

            {

                _gmAutoMinWork = !_gmAutoMinWork;

                _gmAutoMinWorkItem.Checked = _gmAutoMinWork;

                SaveSettings();

            }

            catch (Exception ex)

            {

                Log($"Exception in OnGmAutoMinWork: {ex}");

            }

        }

        private void OnGmAutoMinOther(object? sender, EventArgs? e)

        {

            try

            {

                _gmAutoMinOther = !_gmAutoMinOther;

                _gmAutoMinOtherItem.Checked = _gmAutoMinOther;

                SaveSettings();

            }

            catch (Exception ex)

            {

                Log($"Exception in OnGmAutoMinOther: {ex}");

            }

        }

        protected override void OnFormClosing(FormClosingEventArgs e)

        {

            try

            {

                NativeMethods.UnregisterHotKey(this.Handle, HotkeyIdF13);

                NativeMethods.UnregisterHotKey(this.Handle, HotkeyIdShiftF13);

                Log("Unregistered hotkeys for F13 and Shift+F13");

                SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;

                NativeMethods.UnhookWinEvent(_winEventHookForeground);

                NativeMethods.UnhookWinEvent(_winEventHookMinimize);

                NativeMethods.UnhookWinEvent(_winEventHookDestroy);

                NativeMethods.UnhookWindowsHookEx(_llHook);

                Log("Unhooked low-level keyboard hook");

                _trayIcon.Visible = false;

                _trayIcon.Dispose();

                _contextMenu.Dispose();

                SaveSettings();

                // Release all modifier keys to prevent stuck keys after exit

                FlushInputStates();

                ResetKeyStates();

                Log("RawStateReset: shift/grave/f13=false");

                _winEventDelegateHandle.Free();

                base.OnFormClosing(e);

            }

            catch (Exception ex)

            {

                Log($"Exception in OnFormClosing: {ex}");

            }

        }

        internal void Log(string message)

        {

            if (!_loggingEnabled) return;

            lock (_logLock)

            {

                string prefixed = message.StartsWith("cycle=") ? message : $"[{DateTime.Now:HH:mm:ss.fff}] {message}";

                _logBuffer.AppendLine(prefixed);

                Console.Write(_logBuffer.ToString());

                _logBuffer.Clear();

            }

        }



        private void InitializeWatchdog()

        {

            _hookWatchdogTimer = new System.Timers.Timer(30000); // Check every 30 seconds

            _hookWatchdogTimer.Elapsed += CheckHooksStatus;

            _hookWatchdogTimer.AutoReset = true;

            _hookWatchdogTimer.Start();

        }



        private void CheckHooksStatus(object? sender, ElapsedEventArgs e)

        {

            try

            {

                // Test if hooks are active by checking handles

                if (_llHook == IntPtr.Zero || _winEventHookForeground == IntPtr.Zero)

                {

                    Log("Hook failure detected. Re-initializing hooks.");

                    SetupHooks();

                    NativeMethods.UnregisterHotKey(this.Handle, HotkeyIdF13);

                    NativeMethods.UnregisterHotKey(this.Handle, HotkeyIdShiftF13);

                    NativeMethods.RegisterHotKey(this.Handle, HotkeyIdF13, 0, NativeMethods.VK_F13);

                    NativeMethods.RegisterHotKey(this.Handle, HotkeyIdShiftF13, NativeMethods.MOD_SHIFT, NativeMethods.VK_F13);

                    Log("Hooks and hotkeys re-initialized.");

                }

            }

            catch (Exception ex)

            {

                Log($"Exception in hook watchdog: {ex}");

            }

        }

    }

}