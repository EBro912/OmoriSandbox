using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OmoriSandbox.Actors;
using OmoriSandbox.Battle;
using OmoriSandbox.Battle.Emotions;
using OmoriSandbox.Extensions;

namespace OmoriSandbox.Editor;
internal partial class PartyMemberEditorComponent : Control
{
	[Export] public OptionButton ActorDropdown { get; private set; }
	[Export] public OptionButton WeaponDropdown { get; private set; }
	[Export] public OptionButton CharmDropdown { get; private set; }
	[Export] public OptionButton EmotionDropdown { get; private set; }
	[Export] public HSlider LevelSlider { get; private set; }
	[Export] private Label LevelSliderValue;
	[Export] public OptionButton FollowupSetDropdown { get; private set; }
	[Export] public LineEdit AttackSkill { get; private set; }
	[Export] private GridContainer SkillsContainer;
	[Export] private Control SkillSlotTemplate;
	[Export] private Button AddSkillSlotButton;
	[Export] private Button RemoveButton;
	[Export] private CheckBox FilterEquippableCheckbox;
	[Export] private StatAdjustmentEditor StatAdjustmentEditor;

	private Control BattleCard;
	private AnimatedSprite2D Face;
	private StateAnimator Animator;
	private Label HealthLabel;
	private Label JuiceLabel;
	private PartyMember SelectedPartyMember;
	private Equipment SelectedWeapon;
	private Equipment SelectedCharm;
	private Stats BaseStats;
	private Emotion SelectedEmotion;

	public int ActorPosition { get; private set; }

	// registered emotions plus the pseudo-states party members can be spawned in
	private static string[] States => [.. Database.GetAllEmotionIds(), "hurt", "toast", "victory"];
	private string[] EquippableWeapons = [];
	
	public override void _Ready()
	{
		foreach (string member in Database.GetAllPartyMemberNames())
			ActorDropdown.AddItem(member);

		ActorDropdown.Selected = ActorDropdown.GetItemIndex("Omori");
		ActorDropdown.ItemSelected += idx =>
		{
			Populate(ActorDropdown.GetItemText((int)idx));
			FilterWeapons(FilterEquippableCheckbox.ButtonPressed);
			RefreshSelected((int)LevelSlider.Value - 1);
			RecalculateStats();
		};
		EmotionDropdown.ItemSelected += idx =>
		{
			UpdateState(EmotionDropdown.GetItemText((int)idx));
			RecalculateStats();
		};

		WeaponDropdown.AddItem("None");
		foreach (string weapon in Database.GetAllWeaponNames())
			WeaponDropdown.AddItem(weapon);
		WeaponDropdown.ItemSelected += item =>
		{
			SelectWeapon(WeaponDropdown.GetItemText((int)item));
			RecalculateStats();
		};

		CharmDropdown.AddItem("None");
		foreach (string charm in Database.GetAllCharmNames())
			CharmDropdown.AddItem(charm);
		CharmDropdown.ItemSelected += item =>
		{
			if (item == 0)
				SelectedCharm = null;
			else 
				SelectCharm(CharmDropdown.GetItemText((int)item));
			RecalculateStats();
		};

		FollowupSetDropdown.AddItem(FollowupSets.NoneId);
		foreach (FollowupSet set in FollowupSets.All)
			FollowupSetDropdown.AddItem(set.Id);

		AddSkillSlotButton.Pressed += AddSkillSlot;
		SetSkillSlotCount(4);

		FilterEquippableCheckbox.Toggled += toggled =>
		{
			FilterWeapons(toggled);
			RecalculateStats();
		};

		StatAdjustmentEditor.StatsAdjusted += RecalculateStats;

		LevelSlider.ValueChanged += value =>
		{
			LevelSliderValue.Text = value.ToString();
			int level = (int)value - 1;
			BaseStats = new Stats(SelectedPartyMember.HPTree[level], SelectedPartyMember.JuiceTree[level],
				SelectedPartyMember.ATKTree[level], SelectedPartyMember.DEFTree[level],
				SelectedPartyMember.SPDTree[level], SelectedPartyMember.BaseLuck);
			RecalculateStats();
		};
	}

	private void BindCard(Control battleCard, int position)
	{
		BattleCard = battleCard;
		Animator = BattleCard.GetNode<StateAnimator>("Battlecard/StateAnimatorComponent");
		Face = BattleCard.GetNode<AnimatedSprite2D>("Battlecard/Face");
		HealthLabel = BattleCard.GetNode<Label>("Battlecard/Health/HealthLabel");
		JuiceLabel = BattleCard.GetNode<Label>("Battlecard/Juice/JuiceLabel");
		ActorPosition = position;

		RemoveButton.Pressed += () =>
		{
			BattleCard.QueueFree();
			QueueFree();
		};
	}

	public void Init(Control battleCard, int position)
	{
		BindCard(battleCard, position);
		FollowupSetDropdown.Selected = FollowupSetDropdown.GetItemIndex(FollowupSets.DefaultIdForPosition(position));

		WeaponDropdown.Selected = 1;
		// charms are optional so we can leave it unselected
		Populate("Omori");
		RefreshSelected(0);
		RecalculateStats();
	}

	public void Init(Control battleCard, BattlePresetActor actor, string followupSetId)
	{
		Init(battleCard, actor.Name, actor.Weapon, actor.Charm, actor.Level, followupSetId, actor.Emotion, actor.Skills, actor.Position, actor.AdjustedStats);
	}

	public void Init(Control battleCard, string name, string weapon, string charm, int level, string followupSetId, string emotion, string[] skills, int position, Stats adjustedStats)
	{
		BindCard(battleCard, position);
		StatAdjustmentEditor.SetStats(adjustedStats);

		ActorDropdown.Selected = ActorDropdown.GetItemIndex(name);
		Populate(name);
		SelectEquipmentItem(WeaponDropdown, weapon, name, "weapon");
		SelectEquipmentItem(CharmDropdown, charm, name, "charm");
		int emotionIndex = EmotionDropdown.GetItemIndex(emotion);
		if (emotionIndex == -1)
		{
			GD.PushWarning($"Party member {name} cannot be spawned as \"{emotion}\", falling back to neutral.");
			emotionIndex = 0;
			emotion = EmotionDropdown.GetItemText(0);
		}
		EmotionDropdown.Selected = emotionIndex;
		int followupIndex = FollowupSetDropdown.GetItemIndex(followupSetId);
		FollowupSetDropdown.Selected = followupIndex != -1
			? followupIndex
			: FollowupSetDropdown.GetItemIndex(FollowupSets.DefaultIdForPosition(position));
		level = Math.Clamp(level, 1, SelectedPartyMember.HPTree.Length);
		LevelSlider.SetValueNoSignal(level);
		LevelSliderValue.Text = level.ToString();
		UpdateState(emotion);
		skills ??= [SelectedPartyMember.DefaultAttackSkill ?? "OAttack"];
		if (skills.Length > 0)
		{
			// first index should always be the attack skill
			AttackSkill.Text = skills[0];
			SetSkillSlotCount(Mathf.Max(4, skills.Length - 1));
			for (int i = 0; i < SkillsContainer.GetChildCount(); i++)
				GetSlotLineEdit(i).Text = i < skills.Length - 1 ? skills[i + 1] : "";
		}

		int index = level - 1;
		RefreshSelected(index);
		RecalculateStats();
	}

	private static string EquipmentItem(string name)
	{
		return name == null || name.Equals("none", StringComparison.OrdinalIgnoreCase) ? "None" : name;
	}

	private static void SelectEquipmentItem(OptionButton dropdown, string equipment, string member, string kind)
	{
		int index = dropdown.GetItemIndex(EquipmentItem(equipment));
		if (index == -1)
		{
			GD.PushWarning($"Unknown {kind} \"{equipment}\" for party member {member}, falling back to None.");
			index = 0;
		}
		dropdown.Selected = index;
	}

	public void Populate(string who)
	{
		Node parent = GetParent();
		if (parent is TabContainer container)
		{
			int index = container.GetTabIdxFromControl(this);
			container.SetTabTitle(index, who);
		}
		
		SelectedPartyMember = Database.CreatePartyMember(who);
		if (SelectedPartyMember == null)
			return; // CreatePartyMember already logged the unknown name

		string attackSkill = SelectedPartyMember.DefaultAttackSkill;
		if (!string.IsNullOrWhiteSpace(attackSkill))
		{
			if (Database.TryGetSkill(attackSkill, out _))
				AttackSkill.Text = attackSkill;
			else
				GD.PushWarning("Unknown default attack skill: " + attackSkill + " (" + who + ")");
		}

		SpriteFrames animation = SelectedPartyMember.Animation;
		if (animation == null)
		{
			GD.PrintErr("Failed to load Face animations for PartyMember: " + who);
			return;
		}

		Face.SpriteFrames = animation;
		Face.Play("neutral");
		Animator.SetState("neutral");
		SelectedEmotion = null;

		LevelSlider.SetValueNoSignal(1);
		LevelSliderValue.Text = "1";
		LevelSlider.MinValue = 1;
		LevelSlider.MaxValue = SelectedPartyMember.HPTree.Length;

		EmotionDropdown.Clear();
		foreach (string state in States.Except(SelectedPartyMember.InvalidStates))
			EmotionDropdown.AddItem(state);
		EmotionDropdown.Selected = 0;

		EquippableWeapons = SelectedPartyMember.EquippableWeapons;
	}

	private void UpdateState(string state)
	{
		Face.Animation = state;
		switch (state)
		{
			// hurt doesn't update the emotion HUD
			case "hurt":
				break;
			case "toast":
				Animator.ShowAsset(EmotionAsset.Toast);
				break;
			case "victory":
				Animator.ShowAsset(EmotionAsset.Victory);
				break;
			default:
				Animator.SetState(state);
				break;
		}
		// pseudo-states like hurt/toast/victory aren't emotions and preview no stat bonuses
		SelectedEmotion = Database.TryGetEmotion(state, out Emotion emotion) ? emotion : null;
	}

	public Stats GetAdjustedStats()
	{
		return StatAdjustmentEditor.GetStats();
	}

	private LineEdit GetSlotLineEdit(int index)
	{
		return SkillsContainer.GetChild(index).GetNode<LineEdit>("Skill");
	}

	private void AddSkillSlot()
	{
		HBoxContainer row = (HBoxContainer)SkillSlotTemplate.Duplicate();
		row.Visible = true;
		row.GetNode<Button>("RemoveSlot").Pressed += () =>
		{
			SkillsContainer.RemoveChild(row);
			row.QueueFree();
			RenumberSlots();
		};
		SkillsContainer.AddChild(row);
		RenumberSlots();
	}

	private void SetSkillSlotCount(int count)
	{
		while (SkillsContainer.GetChildCount() < count)
			AddSkillSlot();
		while (SkillsContainer.GetChildCount() > count)
		{
			Node row = SkillsContainer.GetChild(SkillsContainer.GetChildCount() - 1);
			SkillsContainer.RemoveChild(row);
			row.QueueFree();
		}
		RenumberSlots();
	}

	private void RenumberSlots()
	{
		for (int i = 0; i < SkillsContainer.GetChildCount(); i++)
		{
			Node row = SkillsContainer.GetChild(i);
			row.GetNode<Label>("Label").Text = $"Skill {i + 1}";
			// the default 4 slots are permanent, only extras can be removed
			row.GetNode<Button>("RemoveSlot").Visible = i >= 4;
		}
	}

	public string[] GetSkills()
	{
		List<string> skills = [AttackSkill.Text];
		for (int i = 0; i < SkillsContainer.GetChildCount(); i++)
			skills.Add(GetSlotLineEdit(i).Text);
		// old presets always carry 5 entries, trim unused extra slots but keep the shape
		while (skills.Count > 5 && string.IsNullOrWhiteSpace(skills[^1]))
			skills.RemoveAt(skills.Count - 1);
		return [.. skills];
	}

	private void FilterWeapons(bool toggled)
	{
		string original = WeaponDropdown.GetItemText(WeaponDropdown.Selected);
		WeaponDropdown.Clear();
		WeaponDropdown.AddItem("None");
		IEnumerable<string> weapons = Database.GetAllWeaponNames();
		if (toggled && EquippableWeapons != null && EquippableWeapons.Length > 0)
			weapons = weapons.Where(w => EquippableWeapons.Contains(w));
		foreach (string weapon in weapons)
			WeaponDropdown.AddItem(weapon);
		int index = WeaponDropdown.GetItemIndex(original);
		WeaponDropdown.Selected = index != -1 ? index : Mathf.Min(1, WeaponDropdown.ItemCount - 1);
		SelectWeapon(WeaponDropdown.GetItemText(WeaponDropdown.Selected));
	}

	private void RecalculateStats()
	{
		Stats stats = BaseStats + StatAdjustmentEditor.GetStats();
		SelectedWeapon?.Apply(ref stats);
		SelectedCharm?.Apply(ref stats);
		if (SelectedEmotion != null)
			StatBonus.ApplyParams(ref stats, SelectedEmotion.StatBonuses);
		// finalize like Actor.CurrentStats so the preview matches in-battle values
		stats.ApplyStatLimits();
		HealthLabel.Text = $"{stats.MaxHP}/{stats.MaxHP}";
		JuiceLabel.Text = $"{stats.MaxJuice}/{stats.MaxJuice}";
		StatAdjustmentEditor.UpdateStats(stats);
	}

	private void RefreshSelected(int index)
	{
		BaseStats = new Stats(SelectedPartyMember.HPTree[index], SelectedPartyMember.JuiceTree[index], 
			SelectedPartyMember.ATKTree[index], SelectedPartyMember.DEFTree[index],SelectedPartyMember.SPDTree[index], SelectedPartyMember.BaseLuck);
		SelectWeapon(WeaponDropdown.GetItemText(WeaponDropdown.Selected));
		SelectCharm(CharmDropdown.GetItemText(CharmDropdown.Selected));
	}

	private void SelectWeapon(string name)
	{
		if (name == "None")
			SelectedWeapon = null;
		else if (Database.TryGetEquipment(name, out Equipment weapon))
			SelectedWeapon = weapon;
	}

	private void SelectCharm(string name)
	{
		if (Database.TryGetEquipment(name, out Equipment charm))
			SelectedCharm = charm;
	}
}
