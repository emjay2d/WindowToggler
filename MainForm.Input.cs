// MainForm.Input.cs

using System;

using System.Collections.Generic;

using System.Threading;

using System.Runtime.InteropServices;

using System.Threading.Tasks;



namespace WindowToggler

{

    public partial class MainForm

    {

        private IntPtr LowLevelKeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)

        {

            try

            {

                if (nCode >= 0)

                {

                    var kb = (NativeMethods.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.KBDLLHOOKSTRUCT))!;

                    ushort vk = (ushort)kb.vkCode;

                    bool isDown = (int)wParam == NativeMethods.WM_KEYDOWN || (int)wParam == NativeMethods.WM_SYSKEYDOWN;

                    if (vk == NativeMethods.VK_F13 || vk == NativeMethods.VK_SNAPSHOT)

                    {

                        Log($"F13/Snapshot event: isDown={isDown}, flags={kb.flags}, time={kb.time}");

                        if (isDown && !_f13Down)

                        {

                            _lastF13Down = Environment.TickCount64;

                            _f13Down = true;

                            if (_shiftDown)

                            {

                                _lastShiftF13Down = Environment.TickCount64;

                                GameModeHandler().FireAndForget();

                                NativeMethods.keybd_event((byte)NativeMethods.VK_SHIFT, 0, NativeMethods.KEYEVENTF_KEYUP, 0);

                                _leftShiftDown = false;

                                _rightShiftDown = false;

                                _shiftDown = false;

                                Log("Shift+F13 pressed via hook");

                            }

                            else

                            {

                                HandleHotkey(true).FireAndForget();

                                Log("F13 pressed via hook");

                            }

                        }

                        else if (!isDown && _f13Down)

                        {

                            Log($"Low-level hook detected {(vk == NativeMethods.VK_F13 ? "F13" : "Snapshot")}: up");

                            _f13Down = false;

                        }

                        Log("Consuming F13 key event to block propagation");

                        return new IntPtr(1); // Consume to block side effects

                    }

                    else if (vk == NativeMethods.VK_LSHIFT || vk == NativeMethods.VK_RSHIFT)

                    {

                        Log($"Shift event: vk={vk}, isDown={isDown}");

                        if (vk == NativeMethods.VK_LSHIFT)

                        {

                            _leftShiftDown = isDown;

                        }

                        else

                        {

                            _rightShiftDown = isDown;

                        }

                        _shiftDown = _leftShiftDown || _rightShiftDown;

                        CheckShiftGrave();

                    }

                    else if (vk == NativeMethods.VK_OEM_3)

                    {

                        Log($"Grave event: isDown={isDown}");

                        _graveDown = isDown;

                        CheckShiftGrave();

                    }

                }

                return NativeMethods.CallNextHookEx(_llHook, nCode, wParam, lParam);

            }

            catch (Exception ex)

            {

                Log($"Exception in LowLevelKeyboardHookProc: {ex}");

                return NativeMethods.CallNextHookEx(_llHook, nCode, wParam, lParam);

            }

        }

        private void CheckShiftGrave()

        {

            try

            {

                if (_shiftDown && _graveDown && !_shiftGraveTriggered)

                {

                    long current = Environment.TickCount64;

                    if (current - _lastGraveTrigger < 1500)

                    {

                        Log("Debounce: Ignoring rapid Shift+Grave");

                        return;

                    }

                    _lastGraveTrigger = current;

                    _shiftGraveTriggered = true;

                    HandleHotkey(false).FireAndForget();

                    NativeMethods.keybd_event((byte)NativeMethods.VK_SHIFT, 0, NativeMethods.KEYEVENTF_KEYUP, 0);

                    _leftShiftDown = false;

                    _rightShiftDown = false;

                    _shiftDown = false;

                    _graveDown = false;

                    Log("Shift+Grave pressed via hook");

                }

                else if (!_shiftDown || !_graveDown)

                {

                    _shiftGraveTriggered = false;

                }

            }

            catch (Exception ex)

            {

                Log($"Exception in CheckShiftGrave: {ex}");

            }

        }

        private void ResetKeyStates()

        {

            try

            {

                _leftShiftDown = false;

                _rightShiftDown = false;

                _shiftDown = false;

                _f13Down = false;

                _graveDown = false;

                _shiftGraveTriggered = false;

            }

            catch (Exception ex)

            {

                Log($"Exception in ResetKeyStates: {ex}");

            }

        }

        private void FlushInputStates()

        {

            Task.Run(FlushInputStatesSync);

        }

        private void FlushInputStatesSync()

        {

            try

            {

                Log("[InputFlush] begin");

                List<NativeMethods.INPUT> inputs = new List<NativeMethods.INPUT>();

                ushort[] modifiers = { NativeMethods.VK_LWIN, NativeMethods.VK_RWIN, NativeMethods.VK_LSHIFT, NativeMethods.VK_RSHIFT, NativeMethods.VK_LCONTROL, NativeMethods.VK_RCONTROL, NativeMethods.VK_LMENU, NativeMethods.VK_RMENU, NativeMethods.VK_F13, NativeMethods.VK_OEM_3 };

                Action<ushort, uint> AddInput = (ushort vk, uint flags) =>

                {

                    NativeMethods.INPUT input = new NativeMethods.INPUT();

                    input.type = NativeMethods.INPUT_KEYBOARD;

                    input.ki.wVk = vk;

                    input.ki.dwFlags = flags;

                    inputs.Add(input);

                };

                // Reduced to 1x UP sweep

                foreach (var vk in modifiers)

                {

                    AddInput(vk, NativeMethods.KEYEVENTF_KEYUP);

                }

                NativeMethods.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(NativeMethods.INPUT)));

                inputs.Clear();

                Thread.Sleep(1);

                // DOWN+UP per key, reduced sleep to 5ms

                foreach (var vk in modifiers)

                {

                    AddInput(vk, 0); // DOWN

                    AddInput(vk, NativeMethods.KEYEVENTF_KEYUP); // UP

                    NativeMethods.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(NativeMethods.INPUT)));

                    inputs.Clear();

                    Thread.Sleep(5);

                }

                // Final UP sweep, reduced to 1x

                foreach (var vk in modifiers)

                {

                    AddInput(vk, NativeMethods.KEYEVENTF_KEYUP);

                }

                NativeMethods.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(NativeMethods.INPUT)));

                inputs.Clear();

                Thread.Sleep(1);

                Log("[InputFlush] complete");

            }

            catch (Exception ex)

            {

                Log($"Exception in FlushInputStatesSync: {ex}");

            }

        }

    }

}