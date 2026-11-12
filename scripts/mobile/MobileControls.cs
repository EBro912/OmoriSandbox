using System.Collections.Generic;
using Godot;
using OmoriSandbox.Editor;

namespace OmoriSandbox;

internal partial class MobileControls : CanvasLayer
{
    private const float RegionInset = 3;
    private const float TopGap = 16;
    private const float BottomGap = 24;
    private const float PadSize = 126;
    private const float PairHeight = 114;
    private const float CircleSize = 58;
    private const float HitGrow = 6;
    private const float MinLeftWidth = 120;
    private const float MinRightWidth = 121;
    private const float OverlayInset = 8;
    private const float OverlayWidth = 121;
    private const float OverlayAlpha = 0.6f;
    private const float IdleAlpha = 0.7f;
    private const float PressedAlpha = 1f;
    private const float DPadDeadZone = 12;
    private const float DPadGap = 4;
    private static readonly Vector2 PillSize = new(104, 40);
    private static readonly string[] HitOrder = ["DPad", "Restart", "SpeedUp", "SwitchSides", "Accept", "Back"];

    internal static MobileControls Instance { get; private set; }
    internal bool Overlay { get; private set; }
    internal IReadOnlyCollection<string> HeldActions => Held;

    [Export] private Control Root;
    [Export] private Panel Restart;
    [Export] private Panel SpeedUp;
    [Export] private Panel SwitchSides;
    [Export] private Panel Accept;
    [Export] private Panel Back;
    [Export] private Control DPad;
    [Export] private Panel DPadUp;
    [Export] private Panel DPadDown;
    [Export] private Panel DPadLeft;
    [Export] private Panel DPadRight;

    private readonly Dictionary<string, Rect2> HitRects = new();
    private Dictionary<string, Panel> Panels;
    private readonly Dictionary<int, string> Fingers = new();
    private readonly Dictionary<int, ulong> Unpressed = new();
    private readonly HashSet<string> Held = new();
    private int PadFinger = -1;
    private bool EmulatedPressHandled;
    private Vector2 LaidOutScreen;
    private Rect2 LaidOutCore;
    private Rect2 LaidOutSafe;
    private double LaidOutPadSize;
    private bool LaidOutSwap;

    public override void _EnterTree()
    {
        Instance = this;
    }

    public override void _Ready()
    {
        Panels = new()
        {
            ["Restart"] = Restart,
            ["SpeedUp"] = SpeedUp,
            ["SwitchSides"] = SwitchSides,
            ["Accept"] = Accept,
            ["Back"] = Back,
            ["MenuUp"] = DPadUp,
            ["MenuDown"] = DPadDown,
            ["MenuLeft"] = DPadLeft,
            ["MenuRight"] = DPadRight,
        };
        ApplyPlatform();
    }

    public override void _Process(double delta)
    {
        foreach ((int finger, ulong frame) in Unpressed)
        {
            if (frame < Engine.GetProcessFrames())
                Lift(finger);
        }
        Refresh();
    }

    public override void _Input(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventScreenTouch { Pressed: true, LongPress: true } touch:
                if (!Fingers.ContainsKey(touch.Index))
                    return;
                Unpressed.Remove(touch.Index);
                break;
            case InputEventScreenTouch { Pressed: true, Canceled: false } touch:
                if (Fingers.ContainsKey(touch.Index))
                    Lift(touch.Index);
                Refresh();
                string key = HitKey(touch.Position);
                if (key == null)
                    return;
                Claim(touch.Index, key, touch.Position);
                break;
            case InputEventScreenTouch { Pressed: false, Canceled: true } touch when Fingers.ContainsKey(touch.Index):
                Unpressed.TryAdd(touch.Index, Engine.GetProcessFrames());
                break;
            case InputEventScreenTouch touch:
                if (!Fingers.ContainsKey(touch.Index))
                    return;
                Lift(touch.Index);
                break;
            case InputEventScreenDrag drag:
                if (!Fingers.ContainsKey(drag.Index))
                    return;
                if (drag.Index == PadFinger)
                    Steer(drag.Position);
                break;
            case InputEventMouseButton mouse when mouse.Device == InputEvent.DeviceIdEmulation:
                if (mouse.Pressed)
                    EmulatedPressHandled = HitKey(mouse.Position) != null;
                if (!EmulatedPressHandled)
                    return;
                break;
            default:
                return;
        }
        GetViewport().SetInputAsHandled();
    }

    internal void ApplyPlatform()
    {
        if (Platform.IsMobile)
        {
            ProcessMode = ProcessModeEnum.Inherit;
            MobileManager.Suspended -= ReleaseAll;
            MobileManager.Suspended += ReleaseAll;
            Layout();
            return;
        }
        ProcessMode = ProcessModeEnum.Disabled;
        Root.Visible = false;
        ReleaseAll();
        MobileManager.Suspended -= ReleaseAll;
    }

    internal void Refresh()
    {
        DisplayLayout display = DisplayLayout.Instance;
        SettingsMenuManager settings = SettingsMenuManager.Instance;
        if (display.ScreenSize != LaidOutScreen || display.CoreRect != LaidOutCore || display.SafeAreaCanvas != LaidOutSafe
            || settings.DPadSize != LaidOutPadSize || settings.SwapConfirmBack != LaidOutSwap)
            Layout();
        BattleManager battle = BattleManager.Instance;
        bool visible = Platform.IsMobile && battle.IsBattling && !battle.EndOfBattleOptionsShown
            && GetWindow().GetLastExclusiveWindow() == GetWindow()
            && MainMenuManager.Instance.CurrentInputMode == InputMode.Touch;
        bool hiding = Root.Visible && !visible;
        Root.Visible = visible;
        SwitchSides.Visible = visible && battle.SwitchSidesAvailable;
        if (!SwitchSides.Visible)
            Drop("SwitchSides");
        if (hiding)
            ReleaseAll();
    }

    internal void ReleaseAll()
    {
        foreach (string action in Held)
            Input.ActionRelease(action);
        Held.Clear();
        Fingers.Clear();
        Unpressed.Clear();
        PadFinger = -1;
        foreach (Panel panel in Panels.Values)
            panel.Modulate = new Color(1, 1, 1, IdleAlpha);
    }

    internal Rect2 HitRect(string key) => HitRects[key];

    private string HitKey(Vector2 position)
    {
        if (!Root.Visible)
            return null;
        foreach (string key in HitOrder)
        {
            if ((key != "SwitchSides" || SwitchSides.Visible) && HitRects[key].HasPoint(position))
                return key;
        }
        return null;
    }

    private void Claim(int finger, string key, Vector2 position)
    {
        if (key != "DPad")
        {
            Fingers[finger] = key;
            Press(key);
            return;
        }
        if (PadFinger >= 0)
            return;
        PadFinger = finger;
        Fingers[finger] = null;
        Steer(position);
    }

    private void Steer(Vector2 position)
    {
        Vector2 offset = position - DPad.GetRect().GetCenter();
        string direction = null;
        if (offset.Length() > DPadDeadZone)
        {
            if (Mathf.Abs(offset.X) >= Mathf.Abs(offset.Y))
                direction = offset.X < 0 ? "MenuLeft" : "MenuRight";
            else
                direction = offset.Y < 0 ? "MenuUp" : "MenuDown";
        }
        string old = Fingers[PadFinger];
        if (direction == old)
            return;
        Fingers[PadFinger] = direction;
        Unpress(old);
        Press(direction);
    }

    private void Lift(int finger)
    {
        Fingers.Remove(finger, out string action);
        Unpressed.Remove(finger);
        if (finger == PadFinger)
            PadFinger = -1;
        Unpress(action);
    }

    private void Drop(string action)
    {
        if (!Held.Contains(action))
            return;
        foreach ((int finger, string held) in Fingers)
        {
            if (held == action)
            {
                Fingers.Remove(finger);
                Unpressed.Remove(finger);
            }
        }
        Unpress(action);
    }

    private void Press(string action)
    {
        if (action == null || !Held.Add(action))
            return;
        Input.ActionPress(action);
        Panels[action].Modulate = new Color(1, 1, 1, PressedAlpha);
    }

    private void Unpress(string action)
    {
        if (action == null || Fingers.ContainsValue(action) || !Held.Remove(action))
            return;
        Input.ActionRelease(action);
        Panels[action].Modulate = new Color(1, 1, 1, IdleAlpha);
    }

    private void Layout()
    {
        DisplayLayout display = DisplayLayout.Instance;
        LaidOutScreen = display.ScreenSize;
        LaidOutCore = display.CoreRect;
        LaidOutSafe = display.SafeAreaCanvas;
        LaidOutPadSize = SettingsMenuManager.Instance.DPadSize;
        LaidOutSwap = SettingsMenuManager.Instance.SwapConfirmBack;
        Rect2 safe = LaidOutSafe;
        Rect2 core = LaidOutCore;
        float top = safe.Position.Y;
        float bottom = safe.End.Y;
        float leftX0 = safe.Position.X + RegionInset;
        float leftX1 = core.Position.X - RegionInset;
        float rightX0 = core.End.X + RegionInset;
        float rightX1 = safe.End.X - RegionInset;
        Overlay = leftX1 - leftX0 < MinLeftWidth || rightX1 - rightX0 < MinRightWidth;
        if (Overlay)
        {
            leftX0 = safe.Position.X + OverlayInset;
            leftX1 = leftX0 + OverlayWidth;
            rightX1 = safe.End.X - OverlayInset;
            rightX0 = rightX1 - OverlayWidth;
        }
        Root.Modulate = new Color(1, 1, 1, Overlay ? OverlayAlpha : 1f);

        Rect2 leftClip = new(leftX0 - RegionInset, top, leftX1 - leftX0 + 2 * RegionInset, bottom - top);
        Rect2 rightClip = new(rightX0 - RegionInset, top, rightX1 - rightX0 + 2 * RegionInset, bottom - top);
        float padSize = PadSize * (float)LaidOutPadSize;
        float padX = Centre(leftX0, leftX1, padSize);
        if (!Overlay)
            padX = Mathf.Min(padX, core.Position.X - padSize);
        padX = Mathf.Max(padX, Mathf.Min(RegionInset, Centre(leftX0, leftX1, PadSize)));
        float padY = bottom - BottomGap - padSize;
        Rect2 padClip = new(0, top, Overlay ? LaidOutScreen.X : Mathf.Max(core.Position.X, padX + padSize), bottom - top);
        float pairY = bottom - BottomGap - PairHeight;
        float pairX0 = Centre(rightX0, rightX1, MinRightWidth);
        Rect2 confirm = new(pairX0 + MinRightWidth - CircleSize, pairY, CircleSize, CircleSize);
        Rect2 back = new(pairX0, bottom - BottomGap - CircleSize, CircleSize, CircleSize);
        if (LaidOutSwap)
            (confirm, back) = (back, confirm);
        Place("Restart", Restart, new Rect2(Centre(leftX0, leftX1, PillSize.X), top + TopGap, PillSize), leftClip);
        Place("DPad", DPad, new Rect2(padX, padY, padSize, padSize), padClip);
        PlaceCells(padSize);
        Place("SpeedUp", SpeedUp, new Rect2(Centre(rightX0, rightX1, PillSize.X), top + TopGap, PillSize), rightClip);
        Place("Accept", Accept, confirm, rightClip);
        Place("Back", Back, back, rightClip);
        Place("SwitchSides", SwitchSides, new Rect2(Centre(rightX0, rightX1, PillSize.X), pairY - TopGap - PillSize.Y, PillSize), rightClip);
    }

    private static float Centre(float x0, float x1, float width) => (x0 + x1 - width) / 2;

    private void PlaceCells(float padSize)
    {
        float cell = (padSize - 2 * DPadGap) / 3;
        float step = cell + DPadGap;
        Vector2 size = new(cell, cell);
        DPadUp.Position = new Vector2(step, 0);
        DPadLeft.Position = new Vector2(0, step);
        DPadRight.Position = new Vector2(2 * step, step);
        DPadDown.Position = new Vector2(step, 2 * step);
        foreach (Panel panel in new[] { DPadUp, DPadDown, DPadLeft, DPadRight })
            panel.Size = size;
    }

    private void Place(string key, Control control, Rect2 visual, Rect2 clip)
    {
        control.Position = visual.Position;
        control.Size = visual.Size;
        HitRects[key] = visual.Grow(HitGrow).Intersection(clip);
    }

    public override void _ExitTree()
    {
        ReleaseAll();
        MobileManager.Suspended -= ReleaseAll;
        if (Instance == this)
            Instance = null;
    }
}
