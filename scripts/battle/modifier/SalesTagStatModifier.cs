using System;

namespace OmoriSandbox.Battle.Modifier;

public sealed class SalesTagStatModifier : StatModifier
{
    /// <inheritdoc/>
    public SalesTagStatModifier(params StatBonus[] bonuses) : base(bonuses) {}

    public override void OverrideJuiceCost(ref int juice)
    {
        juice = (int)Math.Floor(juice / 2d);
    }
}