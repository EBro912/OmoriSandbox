using System;

namespace OmoriSandbox.Battle.Modifier;

/// <summary>
/// The stat modifier given to party members when Basil's Release Energy is used.
/// </summary>
public sealed class ReleaseEnergyBasilStatModifier : StatModifier
{
    /// <inheritdoc/>
    public ReleaseEnergyBasilStatModifier(params StatBonus[] bonuses) : base(bonuses) {}

    /// <inheritdoc/>
    public override void OnStartOfTurn()
    {
        int heal = (int)Math.Floor(Actor.CurrentStats.MaxHP * 0.1);
		int juice = (int)Math.Floor(Actor.CurrentStats.MaxJuice * 0.05);
		heal = Actor.Heal(heal);
		juice = Actor.HealJuice(juice);
		BattleManager.Instance.SpawnDamageNumber(heal, Actor, DamageType.Heal);
		BattleManager.Instance.SpawnDamageNumber(juice, Actor, DamageType.JuiceGain);
    }
}