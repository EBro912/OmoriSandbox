using System.Threading.Tasks;
using Godot;

namespace OmoriSandbox.Actors;

internal sealed class Hero : PartyMember
{
    public override string Name => "Hero";
    public override SpriteFrames Animation => ResourceLoader.Load<SpriteFrames>("res://animations/hero.tres");
    private static readonly int[] HPTreeData = new[] { 30, 36, 43, 46, 53, 62, 66, 73, 80, 84, 90, 97, 103, 114, 117, 128, 130, 137, 142, 148, 152, 158, 165, 172, 178, 180, 187, 194, 205, 209, 221, 227, 234, 242, 244, 251, 257, 264, 271, 282, 295, 306, 319, 331, 342, 354, 366, 377, 388, 400 };
    public override int[] HPTree => HPTreeData;
    private static readonly int[] JuiceTreeData = new[] { 20, 25, 29, 31, 35, 39, 41, 46, 50, 53, 57, 61, 64, 73, 75, 82, 83, 86, 90, 95, 96, 100, 103, 106, 110, 112, 116, 121, 127, 129, 137, 142, 146, 150, 151, 154, 158, 161, 166, 173, 179, 186, 194, 203, 210, 218, 226, 232, 239, 250 };
    public override int[] JuiceTree => JuiceTreeData;
    private static readonly int[] ATKTreeData = new[] { 4, 5, 6, 7, 8, 8, 9, 10, 10, 11, 13, 14, 14, 16, 17, 19, 20, 21, 22, 22, 23, 24, 25, 26, 27, 29, 30, 30, 32, 33, 35, 36, 37, 38, 39, 40, 41, 42, 43, 45, 47, 49, 51, 53, 55, 57, 59, 60, 61, 63 };
    public override int[] ATKTree => ATKTreeData;
    private static readonly int[] DEFTreeData = new[] { 6, 7, 8, 9, 10, 11, 12, 14, 15, 17, 18, 19, 20, 24, 25, 29, 30, 32, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 47, 48, 50, 51, 52, 53, 54, 55, 56, 57, 58, 60, 62, 64, 66, 68, 70, 73, 76, 78, 80, 85 };
    public override int[] DEFTree => DEFTreeData;
    private static readonly int[] SPDTreeData = new[] { 2, 3, 4, 5, 6, 6, 7, 8, 8, 9, 10, 11, 12, 14, 14, 15, 16, 17, 18, 18, 19, 20, 20, 21, 22, 23, 24, 24, 25, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45 };
    public override int[] SPDTree => SPDTreeData;
    public override int BaseLuck => 5;
    private static readonly string[] InvalidStatesData = ["miserable", "manic", "furious", "stressed"];
    public override string[] InvalidStates => InvalidStatesData;
    public override bool IsRealWorld => false;
    public override async Task OnStartOfBattle()
    {
        if (BattleManager.Instance.PartyHasLivingWeapon("Hero's Trophy")) {
            BattleManager.Instance.MakeEmotionTier(this, "sad", 1, true);
        }
        await base.OnStartOfBattle();
    }
    
    private static readonly string[] EquippableWeaponsData = ["Spatula", "Rolling Pin", "Teapot", "Frying Pan", "Blender", "Baking Pan", "Tenderizer", "LOL Sword", "Ol' Reliable", "Shucker"];
    public override string[] EquippableWeapons => EquippableWeaponsData;
    public override string DefaultAttackSkill => "HAttack";
}