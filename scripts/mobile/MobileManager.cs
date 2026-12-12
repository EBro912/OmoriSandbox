using System;
using Godot;
using OmoriSandbox.Editor;

namespace OmoriSandbox;

internal partial class MobileManager : Node
{
    internal const int MobileMaxFps = 60;
    internal const int TouchClickMargin = 3;

    internal static event Action Suspended;
    internal static event Action Resumed;

    private bool IsSuspended;
    private bool BackKeyHandled;
    private ulong LastBackFrame = ulong.MaxValue;

    public override void _Ready()
    {
        SetProcess(false);
        if (Platform.IsMobile)
        {
            Engine.MaxFps = MobileMaxFps;
            ThemeDB.GetDefaultTheme().SetConstant("click_margin", "BaseButton", TouchClickMargin);
        }
    }

    public override void _Process(double delta)
    {
        if (Input.IsKeyPressed(Key.Back))
            return;
        BackKeyHandled = false;
        SetProcess(false);
    }

    public override void _Notification(int what)
    {
        if (!Platform.IsMobile)
            return;
        switch ((long)what)
        {
            case NotificationApplicationPaused or NotificationApplicationFocusOut:
                if (IsSuspended)
                    return;
                SettingsMenuManager.Instance?.SaveSettings();
                Engine.TimeScale = 1;
                IsSuspended = true;
                Suspended?.Invoke();
                break;
            case NotificationApplicationResumed or NotificationApplicationFocusIn:
                if (!IsSuspended)
                    return;
                IsSuspended = false;
                Resumed?.Invoke();
                break;
            case NotificationWMGoBackRequest:
                ulong frame = Engine.GetProcessFrames();
                bool keyHeld = Input.IsKeyPressed(Key.Back);
                bool repeated = frame == LastBackFrame || (keyHeld && BackKeyHandled);
                LastBackFrame = frame;
                if (keyHeld)
                {
                    BackKeyHandled = true;
                    SetProcess(true);
                }
                if (!repeated)
                    MainMenuManager.Instance?.GoBack();
                break;
        }
    }
}
