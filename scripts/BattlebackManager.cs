using System.Collections.Generic;
using Godot;

namespace OmoriSandbox;

/// <summary>
/// Manages loading and retrieving Battlebacks.
/// </summary>
public sealed partial class BattlebackManager : Node
{
    public static BattlebackManager Instance;

    private readonly SortedDictionary<string, IBattleback> Battlebacks = [];
    
    public override void _EnterTree()
    {
        Instance = this;
        
        foreach (string battleback in ResourceLoader.ListDirectory("res://assets/battlebacks"))
        {
            Battlebacks.TryAdd(battleback.GetBaseName(), new StaticBattleback("res://assets/battlebacks/" + battleback));
        }
    }

    internal bool AddBattleback(string resourcePath)
    {
        string name = resourcePath.GetFile().GetBaseName();
        if (Battlebacks.ContainsKey(name))
        {
            GD.PushWarning($"Battleback '{name}' already exists, skipping.");
            return false;
        }
        string ext = resourcePath.GetExtension().ToLower();
        if (ext == "gif")
            return Battlebacks.TryAdd(name, new AnimatedBattleback(resourcePath));
        if (ext == "png")
        {
            StaticBattleback battleback = new(resourcePath);
            if (battleback.GetFrame(0) == null)
                return false;
            return Battlebacks.TryAdd(name, battleback);
        }
        GD.PrintErr("Invalid battleback filetype! Must be .gif or .png: " + resourcePath);
        return false;
    }

    internal bool AddBattleback(IBattleback battleback)
    {
        if (string.IsNullOrWhiteSpace(battleback?.Name))
        {
            GD.PrintErr("Cannot add a battleback without a name!");
            return false;
        }
        if (Battlebacks.ContainsKey(battleback.Name))
        {
            GD.PushWarning($"Battleback '{battleback.Name}' already exists, skipping.");
            return false;
        }
        return Battlebacks.TryAdd(battleback.Name, battleback);
    }

    /// <summary>
    /// Tries to retrieve a battleback by name from the cache.
    /// </summary>
    /// <param name="name">The name of the battleback to retrieve.</param>
    /// <param name="battleback">The corresponding battleback if present, otherwise null.</param>
    /// <returns>True if the battleback exists, false if not.</returns>
    public bool TryGetBattleback(string name, out IBattleback battleback)
    {
        if (!Battlebacks.TryGetValue(name, out battleback))
        {
            GD.PrintErr("Unknown battleback:" + name);
            return false;
        }
        return true;
    }

    /// <summary>
    /// The names of every battleback, built in and from mods.
    /// </summary>
    public IEnumerable<string> GetAllBattlebacks()
    {
        return Battlebacks.Keys;
    }
}