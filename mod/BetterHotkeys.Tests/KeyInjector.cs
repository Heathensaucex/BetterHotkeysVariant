// Real keyboard input for the tests: Input System state events queued on the keyboard device, so the key
// presses go through the same path as a physical keyboard (the game's input actions and the mod's
// Keyboard.current polling both see them).
using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace BetterHotkeys.Tests;

public static class KeyInjector
{
    private static readonly HashSet<Key> Down = new();
    private static readonly HashSet<MouseKey> DownMouse = new();
    private const int StateDataOffset = 24; // InputEvent (20 bytes) + FourCC stateFormat

    /// <summary>Let the game take input while its window is in the background (a run must not need focus).</summary>
    public static void AllowBackgroundInput()
    {
        try
        {
            UnityEngine.Application.runInBackground = true;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            TestPlugin.L.LogInfo("Input: background behaviour IgnoreFocus, runInBackground on.");
        }
        catch (Exception e) { TestPlugin.L.LogWarning($"Input: couldn't set background behaviour: {e.Message}"); }
    }

    public static void Press(Key k) { Down.Add(k); Send(); }
    public static void Release(Key k) { Down.Remove(k); Send(); }

    public static void Press(InputKey k)
    {
        if (k.IsMouse) PressMouse(k.MouseButton);
        else Press(k.KeyboardKey);
    }

    public static void Release(InputKey k)
    {
        if (k.IsMouse) ReleaseMouse(k.MouseButton);
        else Release(k.KeyboardKey);
    }

    public static void PressMouse(MouseKey k) { DownMouse.Add(k); SendMouse(); }
    public static void ReleaseMouse(MouseKey k) { DownMouse.Remove(k); SendMouse(); }

    public static void ReleaseAll()
    {
        Down.Clear();
        DownMouse.Clear();
        Send();
        SendMouse();
    }

    /// <summary>Queue a keyboard state event with exactly the keys in Down pressed.</summary>
    private static unsafe void Send()
    {
        var kb = Keyboard.current;
        if (kb == null) { TestPlugin.L.LogWarning("Input: no keyboard device."); return; }
        var buffer = StateEvent.From(kb, out var ptr, Allocator.Temp);
        try
        {
            var state = (byte*)ptr.m_EventPtr + StateDataOffset;
            var size = (int)ptr.stateSizeInBytes;
            var keyCount = Enum.GetValues(typeof(Key)).Length;
            for (var k = 1; k < keyCount + 8 && k / 8 < size; k++)
            {
                var on = Down.Contains((Key)k);
                if (on) state[k / 8] |= (byte)(1 << (k % 8));
                else state[k / 8] &= (byte)~(1 << (k % 8));
            }
            InputSystem.QueueEvent(ptr);
        }
        finally { buffer.Dispose(); }
    }

    /// <summary>Queue the mouse state with the buttons currently in DownMouse (bit 0 left, 1 right, 2 middle,
    /// 3 forward, 4 back) and the pointer's position unchanged; motion delta and scroll are cleared.</summary>
    private static unsafe void SendMouse()
    {
        var m = Mouse.current;
        if (m == null) return;
        var buffer = StateEvent.From(m, out var ptr, Allocator.Temp);
        try
        {
            var state = (byte*)ptr.m_EventPtr + StateDataOffset;
            var buttons = (ushort*)(state + 24);
            ushort bits = 0;
            foreach (var k in DownMouse) bits |= MouseBit(k);
            *buttons = bits;
            var f = (float*)state; f[2] = 0; f[3] = 0; f[4] = 0; f[5] = 0;
            InputSystem.QueueEvent(ptr);
        }
        finally { buffer.Dispose(); }
    }

    private static ushort MouseBit(MouseKey k) => (ushort)(1 << (k switch
    {
        MouseKey.Left => 0,
        MouseKey.Right => 1,
        MouseKey.Middle => 2,
        MouseKey.Forward => 3,
        MouseKey.Back => 4,
        _ => 31,
    }));

    /// <summary>Left mouse button down or up at the pointer's position (MouseState buttons, bit 0).</summary>
    public static void MouseButton(bool down)
    {
        if (down) PressMouse(MouseKey.Left);
        else ReleaseMouse(MouseKey.Left);
    }

    public static unsafe void MoveMouse(UnityEngine.Vector2 pos)
    {
        var m = Mouse.current;
        if (m == null) { TestPlugin.L.LogWarning("Input: no mouse device."); return; }
        var buffer = StateEvent.From(m, out var ptr, Allocator.Temp);
        try
        {
            var state = (float*)((byte*)ptr.m_EventPtr + StateDataOffset); // MouseState: position, delta, scroll
            state[0] = pos.x; state[1] = pos.y;
            state[2] = 0; state[3] = 0; state[4] = 0; state[5] = 0;
            InputSystem.QueueEvent(ptr);
        }
        finally { buffer.Dispose(); }
    }

    public static string Describe() => Down.Count == 0 ? "(none)" : string.Join("+", Down);
}
