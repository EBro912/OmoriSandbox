using Godot;

namespace OmoriSandbox;

internal enum MobileOs { None, Android, IOS }

internal static class Platform
{
    internal static MobileOs? Override;
    internal static MobileOs Mobile => Override ?? (OS.HasFeature("android") ? MobileOs.Android : OS.HasFeature("ios") ? MobileOs.IOS : MobileOs.None);
    internal static bool IsMobile => Mobile != MobileOs.None;
}
