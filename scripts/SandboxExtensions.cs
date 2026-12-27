using System;
using System.Threading.Tasks;
using Godot;
using Path = System.IO.Path;

namespace OmoriSandbox.Extensions;

/// <summary>
/// Extension methods to help make certain things easier.
/// </summary>
public static class SandboxExtensions
{
    /// <summary>
    /// Retrieves the index of the specified item in the OptionButton.
    /// </summary>
    /// <returns>The index of the item, otherwise -1.</returns>
    public static int GetItemIndex(this OptionButton button, string item)
    {
        for (int i = 0; i < button.GetItemCount(); i++)
        {
            if (button.GetItemText(i) == item)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Creates a timer that waits for the given number of seconds.
    /// </summary>
    /// <remarks>
    /// If you are working outside a Node, you can use <see cref="GameManager.Wait(float)"/> instead.
    /// </remarks>
    /// <param name="node">The node to attach the timer to.</param>
    /// <param name="seconds">The amount of seconds to wait for.</param>
    public static async Task Wait(this Node node, float seconds)
    {
        await node.ToSignal(node.GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
    }

    internal static bool IsSafeModPath(string path)
    {
        return !string.IsNullOrWhiteSpace(path) && !path.Contains("..") && !path.Contains("://") && !Path.IsPathRooted(path);
    }

    internal static Texture2D LoadModTexture(string path, string kind)
    {
        if (!IsSafeModPath(path))
        {
            GD.PushError($"Invalid {kind} path '{path}' (path traversal not allowed)");
            return null;
        }
        if (!FileAccess.FileExists("user://mods/" + path))
        {
            GD.PushError($"Failed to find {kind} at path: user://mods/{path}");
            return null;
        }
        return ImageTexture.CreateFromImage(Image.LoadFromFile("user://mods/" + path));
    }

    internal static bool IsHiddenModEntry(string name)
    {
        return name.StartsWith('.') || name == "__MACOSX";
    }

    internal static void ShowNoteDialog(this Node parent, string title, string message)
    {
        AcceptDialog dialog = new()
        {
            Title = title,
            DialogText = message,
            Unresizable = true
        };
        parent.AddChild(dialog);
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
        dialog.Show();
    }

    internal static void ShowChoiceDialog(this Node parent, string title, string message, string okText, string cancelText, Action ok, Action cancel)
    {
        ConfirmationDialog dialog = new()
        {
            Title = title,
            DialogText = message,
            OkButtonText = okText,
            CancelButtonText = cancelText,
            Unresizable = true
        };
        parent.AddChild(dialog);
        dialog.Confirmed += () =>
        {
            ok?.Invoke();
            dialog.QueueFree();
        };
        dialog.Canceled += () =>
        {
            cancel?.Invoke();
            dialog.QueueFree();
        };
        dialog.PopupCentered();
        dialog.Show();
    }
}
