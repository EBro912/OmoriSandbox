namespace OmoriSandbox.Battle.Modifier;

internal sealed class OmoriAfraidStatModifier : StatModifier
{
    public OmoriAfraidStatModifier()
    {
        WithCategories("EMOTION", "AFRAID");
    }

    public override void OnAdd() => Actor.SetEmotionForced("afraid");

    public override void OnRemove()
    {
        if (Actor.CurrentEmotion.Id == "afraid")
            Actor.SetEmotionForced("neutral");
    }
}
