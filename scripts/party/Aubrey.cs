using Godot;

namespace OmoriSandbox.Actors;
internal sealed class Aubrey : PartyMember
{
    public override string Name => "Aubrey";
    public override SpriteFrames Animation => ResourceLoader.Load<SpriteFrames>("res://animations/aubrey.tres");

    private static readonly int[] HPTreeData = new[] { 35, 43, 49, 55, 60, 68, 75, 81, 87, 93, 97, 105, 113, 125, 130, 140, 148, 154, 158, 164, 171, 176, 182, 187, 193, 200, 204, 210, 221, 226, 238, 244, 249, 256, 263, 269, 275, 281, 288, 300, 312, 324, 337, 348, 360, 375, 391, 407, 424, 444 };
    public override int[] HPTree => HPTreeData;
    private static readonly int[] JuiceTreeData = new[] { 10, 13, 15, 18, 20, 22, 24, 27, 29, 31, 32, 34, 36, 41, 43, 47, 50, 53, 54, 56, 58, 59, 62, 64, 66, 69, 71, 73, 77, 78, 83, 86, 87, 90, 93, 95, 98, 101, 104, 109, 114, 119, 124, 129, 134, 139, 144, 147, 148, 150 };
    public override int[] JuiceTree => JuiceTreeData;
    private static readonly int[] ATKTreeData = new[] { 6, 8, 10, 11, 12, 13, 15, 17, 19, 20, 21, 23, 24, 27, 28, 32, 35, 36, 37, 40, 42, 43, 44, 45, 47, 49, 50, 52, 55, 56, 60, 62, 63, 64, 65, 67, 68, 70, 72, 75, 78, 81, 84, 87, 90, 94, 98, 102, 106, 110 };
    public override int[] ATKTree => ATKTreeData;
    private static readonly int[] DEFTreeData = new[] { 3, 4, 5, 6, 7, 8, 9, 9, 10, 12, 13, 14, 15, 17, 18, 20, 21, 22, 23, 25, 26, 27, 28, 29, 31, 32, 33, 34, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 47, 49, 51, 53, 55, 57, 59, 62, 64, 66, 68, 70 };
    public override int[] DEFTree => DEFTreeData;
    private static readonly int[] SPDTreeData = new[] { 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 23, 24, 25, 26, 27, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 46, 48, 50, 52, 54, 57, 59, 61, 63, 65 };
    public override int[] SPDTree => SPDTreeData;
    public override int BaseLuck => 3;
    private static readonly string[] InvalidStatesData = ["miserable", "manic", "furious", "stressed"];
    public override string[] InvalidStates => InvalidStatesData;
    public override bool IsRealWorld => false;
    private static readonly string[] EquippableWeaponsData = ["Stuffed Toy", "Comet Hammer", "Body Pillow", "Pool Noodle", "Cool Noodle", "Hero's Trophy", "Mailbox", "Baguette", "Sweetheart Bust", "Baseball Bat"];
    public override string[] EquippableWeapons => EquippableWeaponsData;
    public override string DefaultAttackSkill => "AAttack";
}