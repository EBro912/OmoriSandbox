namespace OmoriSandbox.Battle.Modifier;

internal sealed class StunnedModifier : StatModifier
{
    public StunnedModifier() : base(1) { }

    public override void OnAdd() => Actor.Stunned = true;

    public override void OnRemove() => Actor.RefreshStunned();
}
