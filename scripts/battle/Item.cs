using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using OmoriSandbox.Actors;

namespace OmoriSandbox.Battle;

/// <summary>
/// An item. Represents both Snacks and Toys.
/// </summary>
public class Item : BattleAction
{
	/// <summary>
	/// The database ID this item was registered under.
	/// </summary>
	public string Id { get; internal set; }

	/// <summary>
	/// Whether this item is a Toy.
	/// </summary>
	public bool IsToy { get; private set; }
	
	/// <summary>
	/// The path to this item's spritesheet.
	/// </summary>
	/// <remarks>
	/// Supports both a <c>res://</c> path or PNG path relative to your mod's folder such as <c>MyMod/assets/icons.png</c>.<br/>
	/// Icons are 108x108 cells, counted left to right, then top to bottom.
	/// </remarks>
	public string SpritesheetPath { get; private set; }
	
	/// <summary>
	/// The sprite's atlas index into the spritesheet.
	/// </summary>
	public int SpriteIndex { get; private set; }

    /// <summary>
    /// Creates a new single-target item. Must be registered via <see cref="Modding.Mod.RegisterItem(string, Item)"/> to appear in-game.
    /// </summary>
    /// <param name="name">The name of the item.</param>
    /// <param name="description">The description of the item.</param>
    /// <param name="target">What this item can target. Mainly used for visual targeting.</param>
    /// <param name="effect">The code that runs when this item is used.</param>
    /// <param name="isToy">Whether this item is a Toy or not.</param>
    /// <param name="priority">The item's speed, added to the user's SPD for turn order.</param>
    public Item(string name, string description, SkillTarget target, Func<Actor, Actor, Task> effect, bool isToy = false, int priority = 0)
		: base(name, description, target, priority, effect)
	{
		IsToy = isToy;
		SpritesheetPath = null;
		SpriteIndex = -1;
	}
    
	/// <summary>
	/// Creates a new multi-target item. Must be registered via <see cref="Modding.Mod.RegisterItem(string, Item)"/> to appear in-game.
	/// </summary>
	/// <param name="name">The name of the item.</param>
	/// <param name="description">The description of the item.</param>
	/// <param name="target">What this item can target. Mainly used for visual targeting.</param>
	/// <param name="effect">The code that runs when this item is used.</param>
	/// <param name="isToy">Whether this item is a Toy or not.</param>
	/// <param name="priority">The item's speed, added to the user's SPD for turn order.</param>
	public Item(string name, string description, SkillTarget target, Func<Actor, IReadOnlyList<Actor>, Task> effect, bool isToy = false, int priority = 0)
		: base(name, description, target, priority, effect)
	{
		IsToy = isToy;
		SpritesheetPath = null;
		SpriteIndex = -1;
	}

    /// <summary>
    /// Creates a new single-target item with icon data. Must be registered via <see cref="Modding.Mod.RegisterItem(string, Item)"/> to appear in-game.
    /// </summary>
    /// <param name="name">The name of the item.</param>
    /// <param name="description">The description of the item.</param>
    /// <param name="target">What this item can target. Mainly used for visual targeting.</param>
    /// <param name="effect">The code that runs when this item is used.</param>
    /// <param name="spritesheetPath">The path to this item's spritesheet, either a <c>res://</c> path or a PNG path relative to your mod's folder such as <c>MyMod/assets/icons.png</c>.</param>
    /// <param name="spriteIndex">The sprite's atlas index into the spritesheet.</param>
    /// <param name="isToy">Whether this item is a Toy or not.</param>
    /// <param name="priority">The item's speed, added to the user's SPD for turn order.</param>
	public Item(string name, string description, SkillTarget target, Func<Actor, Actor, Task> effect,
		string spritesheetPath, int spriteIndex, bool isToy = false, int priority = 0)
		: base(name, description, target, priority, effect)
	{
		IsToy = isToy;
		SpritesheetPath = spritesheetPath;
		SpriteIndex = spriteIndex;
	}
    
	/// <summary>
	/// Creates a new multi-target item with icon data. Must be registered via <see cref="Modding.Mod.RegisterItem(string, Item)"/> to appear in-game.
	/// </summary>
	/// <param name="name">The name of the item.</param>
	/// <param name="description">The description of the item.</param>
	/// <param name="target">What this item can target. Mainly used for visual targeting.</param>
	/// <param name="effect">The code that runs when this item is used.</param>
	/// <param name="spritesheetPath">The path to this item's spritesheet, either a <c>res://</c> path or a PNG path relative to your mod's folder such as <c>MyMod/assets/icons.png</c>.</param>
	/// <param name="spriteIndex">The sprite's atlas index into the spritesheet.</param>
	/// <param name="isToy">Whether this item is a Toy or not.</param>
	/// <param name="priority">The item's speed, added to the user's SPD for turn order.</param>
	public Item(string name, string description, SkillTarget target, Func<Actor, IReadOnlyList<Actor>, Task> effect,
		string spritesheetPath, int spriteIndex, bool isToy = false, int priority = 0)
		: base(name, description, target, priority, effect)
	{
		IsToy = isToy;
		SpritesheetPath = spritesheetPath;
		SpriteIndex = spriteIndex;
	}

	/// <summary>
	/// Sets what this item records in <see cref="Actor.LastTarget"/> when it starts.
	/// </summary>
	/// <param name="record">What to record. Defaults to <see cref="LastTargetRecord.Target"/>.</param>
	public Item WithLastTarget(LastTargetRecord record)
	{
		LastTargetRecord = record;
		return this;
	}

	/// <summary>
	/// Makes tier step-ups on this item's targets follow the first target's next tier. See <see cref="Skill.WithTiersFromFirstTarget"/>.
	/// </summary>
	public Item WithTiersFromFirstTarget()
	{
		TiersFromFirstTarget = true;
		return this;
	}
}
