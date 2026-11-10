using System.Collections.Generic;
using System.IO;
using Godot;
using StbImageNext;

namespace OmoriSandbox;

/// <summary>
/// Represents an animated battleback.
/// </summary>
public sealed class AnimatedBattleback : IBattleback
{
    /// <inheritdoc/>
    public string Name { get; init; }
    /// <inheritdoc/>
    public int FrameCount => Frames.Count;

    private readonly List<(Texture2D Texture, double Delay)> Frames = [];

    /// <summary>
    /// Represents an animated battleback.
    /// </summary>
    /// <param name="resourcePath">The full or Godot-like path to the resource.</param>
    public AnimatedBattleback(string resourcePath)
    {
        Name = resourcePath.GetFile().GetBaseName();
        using FileStream stream = File.OpenRead(ProjectSettings.GlobalizePath(resourcePath));
        foreach (AnimatedFrameResult frame in ImageResult.AnimatedGifFramesFromStream(stream, ColorComponents.RedGreenBlueAlpha))
        {
            int delayMs = frame.DelayInMs;
            if (delayMs <= 0)
                delayMs = 100;
            Frames.Add((ImageTexture.CreateFromImage(Image.CreateFromData(frame.Width, frame.Height, false, Image.Format.Rgba8, frame.Data)), delayMs / 1000d));
        }
        if (Frames.Count == 0)
            throw new InvalidDataException("No frames in GIF: " + resourcePath);
    }

    /// <inheritdoc/>
    public Texture2D GetFrame(int index)
    {
        return Frames[index].Texture;
    }
    
    /// <inheritdoc/>
    public double GetFrameDelay(int index)
    {
        return Frames[index].Delay;
    }
}
