using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using OmoriSandbox.Actors;
using OmoriSandbox.Animation;
using OmoriSandbox.Battle;
using OmoriSandbox.Battle.Emotions;
using OmoriSandbox.Battle.Modifier;
using OmoriSandbox.Battle.Registry;
using OmoriSandbox.Editor;
using OmoriSandbox.Extensions;
using OmoriSandbox.Menu;

namespace OmoriSandbox;

/// <summary>
/// Handles the bulk flow of battles.
/// </summary>
public partial class BattleManager : Node
{
	[Export] private Label EnergyText;
	[Export] private Sprite2D EnergyBar;
	[Export] private EnergyDots EnergyDots;
	[Export] private VBoxContainer EndOfBattleOptionsContainer;
	[Export] private HBoxContainer StageSelectorContainer;
	[Export] private SpinBox StageSelectorSpinBox;
	[Export] private Label RestartLabel;

	private List<PartyMemberComponent> CurrentParty = [];
	private List<EnemyComponent> Enemies = [];
	private List<BattlePresetBossRushStage> Stages = [];
	private int CurrentStage = -1;
	private BattlePreset CurrentPreset;
	/// <summary>
	/// The currently loaded preset, if any.
	/// </summary>
	/// <remarks>
	/// You can check <see cref="IsBattling"/> instead to see if a battle is ongoing.
	/// </remarks>
	public string CurrentPresetName { get; private set; }

	private GameModeType GameType = GameModeType.Normal;
	internal BattlePhase Phase { get; private set; } = BattlePhase.PreBattle;
	private int CurrentPartyMember = -1;
	private int CurrentEnemyTarget = -1;
	private int CurrentPartyMemberTarget = -1;
	private readonly Dictionary<Actor, List<BattleCommand>> PlayerCommands = new();
	private readonly HashSet<Actor> ActedThisTurn = [];
	private Actor ActingSubject;
	private bool InstantCasting;
	private BattleCommand PendingInstant;
	private PartyMember InstantCaster;
	private int InstantForcedStart;
	private int InstantPriorityStart;
	private bool HideFollowupBeforeInstant;
	private readonly List<BattleCommand> ForcedCommands = [];
	private int ForcedCountAtCommandStart;
	private IReadOnlyList<Actor> CommandTargets = [];
	private IReadOnlyList<Actor> TierTargets = [];
	private readonly Dictionary<string, List<int>> TierLandings = [];
	private readonly Dictionary<(string, Actor), int> TierSteps = [];
	private int TierReactionDepth;
	private PendingFollowupData PendingFollowup;
	private readonly HashSet<BattleMenuOption> DisabledMenuOptions = [];

	// vanilla only spends followup energy when the followup is actually used, so the
	// selection records everything needed to re-validate and pay at use time
	private sealed record PendingFollowupData(BattleCommand Command, PartyMemberComponent User, FollowupEntry Entry);
	private readonly List<Actor> PriorityActors = [];
	private readonly HashSet<EnemyComponent> DeferredDeathEnemies = [];
	private BattleCommand CurrentCommand;
	private Timer Delay;
	private readonly List<Node2D> DyingEnemies = [];
	private Tween FallTween;
	/// <summary>
	/// The most of one item the inventory can hold, matching RPGMaker's item cap.
	/// </summary>
	public const int MaxItemCount = 99;
	private Dictionary<string, int> Items = [];
	private BattleAction SelectedAction;
	private int _Energy;

	/// <summary>
	/// The amount of Energy the party currently has.
	/// </summary>
	public int Energy
	{
		get => _Energy;
		internal set
		{
			_Energy = value;
			RaiseGuarded(EnergyChanged, "EnergyChanged");
		}
	}

	/// <summary>
	/// Fired whenever the Energy value changes.
	/// </summary>
	public event EventHandler EnergyChanged;

	/// <summary>
	/// Fired once per battle when the battle is exited for any reason
	/// (restart, running away, or returning to the title screen), after the battle state has been fully reset.
	/// Not fired when the end-of-battle results screen appears or between Boss Rush stages.
	/// </summary>
	public event EventHandler BattleExited;

	/// <summary>
	/// Fired when a battle starts, after every actor's <see cref="Actor.OnStartOfBattle"/> hook has run.
	/// In Boss Rush, this is fired again at the start of every stage.
	/// </summary>
	public event EventHandler<BattleStartedEventArgs> BattleStarted;

	/// <summary>
	/// Fired when a battle ends, after every actor's <see cref="Actor.OnEndOfBattle"/> hook has run.
	/// In Boss Rush, this is fired again at the end of every stage.
	/// </summary>
	/// <remarks>
	/// This is NOT fired when the battle is exited early, see <see cref="BattleExited"/>.
	/// Check <see cref="BattleEndedEventArgs.Outcome"/> to tell a victory, a defeat and an aborted battle apart.
	/// Once every handler has run, the battle stops the BGS. Screen tints, overlays and pictures stay on screen until the battle is exited or restarted.
	/// When another Boss Rush stage follows, they are cleared and <see cref="AnimationManager.ToneBelowUI"/> turns off, except a fully opaque overlay, which stays until that stage fades in.
	/// </remarks>
	public event EventHandler<BattleEndedEventArgs> BattleEnded;

	/// <summary>
	/// Fired at the start of each turn, after every start-of-turn stat modifier, weapon, charm,
	/// and enemy hook has run.
	/// </summary>
	public event EventHandler TurnStarted;

	/// <summary>
	/// Fired at the end of each turn, after every enemy's <see cref="Enemy.ProcessEndOfTurn"/> hook has run.
	/// </summary>
	public event EventHandler TurnEnded;

	/// <summary>
	/// Fired after an attack lands and its damage has been applied to any target.
	/// Not fired for misses, evades, or hits a modifier turned into a miss. Those raise <see cref="AttackMissed"/>.
	/// </summary>
	/// <remarks>
	/// A hit the target absorbs raises <see cref="Healed"/> instead. A hit the target reflects raises this event for the damage
	/// the original attacker then takes, with the reflecting actor as the attacker, unless the original attacker absorbs it.
	/// </remarks>
	public event EventHandler<DamageDealtEventArgs> DamageDealt;

	/// <summary>
	/// Fired when an attack misses, is evaded, or a stat modifier turns it into a miss.
	/// </summary>
	/// <remarks>
	/// Raised by every damage call that can miss and by <see cref="RollHit"/>, after the miss sound and MISS text.
	/// </remarks>
	public event EventHandler<AttackMissedEventArgs> AttackMissed;

	/// <summary>
	/// Fired after healing (Heart or Juice) is applied through <see cref="Heal"/> or <see cref="HealJuice"/>.
	/// Healing applied directly to an <see cref="Actor"/> (as most snacks do) does not raise this event.
	/// </summary>
	/// <remarks>
	/// Also fired when a target absorbs a hit, with the attacker as the healer.
	/// </remarks>
	public event EventHandler<HealedEventArgs> Healed;

	/// <summary>
	/// Fired once an action's targets are resolved, right before the action runs.
	/// Not fired for actions that don't run.
	/// </summary>
	/// <remarks>
	/// An action doesn't run, and raises neither this event nor <see cref="ActionEnded"/>, when:
	/// <list type="bullet">
	/// <item><description>the actor fails the skill's requirements (for example, it is too AFRAID), the skill is disallowed or cooling down, or the actor can't pay its JUICE, HP or Energy cost.</description></item>
	/// <item><description>no valid target is left.</description></item>
	/// </list>
	/// Forced commands skip the requirement, disallowed, cooldown and cost checks, but are still dropped when no valid target is left or their actor is toast.
	/// A command dropped for having no valid target still pays its costs and starts its cooldown.
	/// </remarks>
	public event EventHandler<ActionEventArgs> ActionStarted;

	/// <summary>
	/// Fired after an action's effect has finished running, whether it hit, missed or was evaded, and even if the effect threw.
	/// Every <see cref="ActionStarted"/> is followed by exactly one ActionEnded with the same arguments.
	/// </summary>
	public event EventHandler<ActionEventArgs> ActionEnded;

	/// <summary>
	/// Fired right before an enemy's <see cref="Enemy.ProcessAI"/> decides the action it performs.
	/// Not fired for the turn-order rolls made while <c>Enemy.PreRolling</c> is set, for forced commands, or when none of the enemy's skills can be used (it doesn't act).
	/// </summary>
	public event EventHandler<AIDecidingEventArgs> AIDeciding;

	/// <summary>
	/// Fired right after an enemy's <see cref="Enemy.ProcessAI"/> has decided the action it performs.
	/// Like <see cref="AIDeciding"/>, only the real roll raises it.
	/// Don't change or replace the command here; queue extra actions with <see cref="ForceCommand(Actor, Actor, Skill)"/> instead.
	/// </summary>
	public event EventHandler<AIDecidedEventArgs> AIDecided;

	/// <summary>
	/// Fired when a party member's command is locked in from the battle menu, once its target is chosen.
	/// </summary>
	/// <remarks>
	/// Fired before the next menu opens, so a change made here, such as giving the member another action, shows in that menu.<br/>
	/// For an instant skill (see <see cref="Skill.WithInstantCast"/>) it's fired right before the skill runs, and <see cref="CommandEventArgs.Index"/> is the slot the command would have filled.<br/>
	/// Not fired for forced or scripted commands. Don't change or replace the command here.
	/// </remarks>
	public event EventHandler<CommandEventArgs> CommandSelected;

	/// <summary>
	/// Fired when a party member's queued command is taken back during command input, such as when the player backs out of it.
	/// </summary>
	/// <remarks>
	/// Also fired when an instant skill leaves its user with fewer actions than queued commands.<br/>
	/// Not fired for commands dropped after input, for example when the member is toast before acting, or when the battle is left.
	/// </remarks>
	public event EventHandler<CommandEventArgs> CommandCanceled;

	private bool FollowupActive;
	private bool FollowupSelected;
	private bool ForceHideFollowup;
	private int FollowupTier = 1;
	private bool DamageNumbersDisabled;
	private bool DebugDamageHeld;
	private bool InActionEffect;
	private bool ActionForcedCrit;
	private bool RollingJuiceHit;

	internal bool CombinedBuffsDebuffs { get; private set; }

	/// <summary>
	/// Whether the current preset is in Toastless mode, where the battle is lost as soon as any party member becomes toast.
	/// </summary>
	public bool ToastlessMode { get; private set; }

	/// <summary>
	/// Whether the current preset is a Boss Rush.
	/// </summary>
	public bool IsBossRush => GameType is GameModeType.BossRush;

	private bool RestartQueued;
	private double RestartTimer;
	private bool RestartArmed;

	private readonly MenuRepeat DirectionRepeat = new();

	/// <summary>
	/// Whether a battle is currently ongoing.
	/// </summary>
	public bool IsBattling { get; private set; }

	internal bool EndOfBattleOptionsShown => EndOfBattleOptionsContainer.Visible;
	internal bool SwitchSidesAvailable => IsBattling && Phase == BattlePhase.TargetSelection && SelectedAction?.Target == SkillTarget.AllyOrEnemy;

	/// <summary>
	/// The battle's turn count. Starts from 0 at battle start and resets in every new battle and Boss Rush stage.
	/// </summary>
	/// <remarks>
	/// Like base game, it increments when the turn's commands start, so turn N reads N from <see cref="Enemy.ProcessStartOfCommands"/> through <see cref="TurnEnded"/>, while <see cref="TurnStarted"/> and the command menu before turn N read N - 1.
	/// </remarks>
	public int TurnCount { get; private set; }

	private bool ProcessedStartOfTurn;
	private bool ProcessedStartOfCommands;
	private bool ProcessedEndOfTurn;
	private bool InEndOfTurnHooks;
	private bool InStartOfTurnHooks;
	private bool InEndOfBattle;
	internal bool AbortRequested { get; private set; }
	internal bool PlayMode { get; set; }
	private bool DeathBeatUsed;
	private bool InDeathBeat;
	internal int BattleStartEnergy { get; private set; }
	private bool ResumingStartOfTurn;
	private bool BattleStartForcesOnly;
	private bool SpawnHooksArmed;
	private bool BattleBGMPending;
	private readonly List<Enemy> IntroOmoris = [];
	private Action PendingStageBGM;
	private int BattleGeneration;
	private readonly List<(CanvasItem Item, Vector2 Home)> IntroUIHomes = [];
	private Tween IntroUITween;
	private const int IntroBGMDelayFrames = 14;
	private readonly HashSet<Actor> SpawnedActors = [];
	private bool TransformingEnemy;

	public static BattleManager Instance { get; private set; }

	// table used for handling selecting a party member target
	// has a preferred and fallback target if the preferred party member does not exist
	private Dictionary<(int Position, InputDirection Direction), (int Preferred, int Fallback)> DirectionTable = new()
	{
		{ (0, InputDirection.Up), (1, 3) },
		{ (0, InputDirection.Right), (2, 3) },
		{ (1, InputDirection.Down), (0, 2) },
		{ (1, InputDirection.Right), (3, 2) },
		{ (2, InputDirection.Left), (0, 1) },
		{ (2, InputDirection.Up), (3, 1) },
		{ (3, InputDirection.Left), (1, 0) },
		{ (3, InputDirection.Down), (2, 0) },
	};

	public override void _EnterTree()
	{
		EndOfBattleOptionsContainer.GetChild(1).GetChild<Button>(0).Pressed += () =>
		{
			Reset();
			ReloadPreset();
		};

		EndOfBattleOptionsContainer.GetChild(1).GetChild<Button>(1).Pressed += () =>
		{
			Reset();
			MainMenuManager.Instance.ReturnToTitle();
		};

		StageSelectorContainer.Visible = false;
		StageSelectorSpinBox.Value = 1;
		Instance = this;
	}

	internal void Init(List<PartyMemberComponent> party, List<EnemyComponent> enemies,
		List<BattlePresetBossRushStage> stages, BattlePreset preset, int startingStage)
	{
		AnimationManager.Instance.Camera.ResetInstant();
		GameType = preset.Type;
		CurrentPresetName = preset.Name;
		CurrentPreset = preset;
		CurrentParty = party.OrderBy(x => x.Position).ToList();
		Stages = stages;
		
		if (GameType is GameModeType.Normal)
		{
			Enemies = enemies;
			CurrentStage = -1;
			GameManager.Instance.ForceSetBattleback(preset.Battleback);
			GameManager.Instance.BattlebackLayers.Clear();
			AudioManager.Instance.BGM.Stop();
			AudioManager.Instance.ForceStopBGS();
		}
		else
		{
			Enemies = [];
			CurrentStage = startingStage;
			SummonEnemiesForStage(stages[CurrentStage].Enemies);
			StageSelectorSpinBox.MaxValue = stages.Count;
			StageSelectorSpinBox.Value = startingStage + 1;
			GameManager.Instance.ForceSetBattleback(preset.Stages[CurrentStage].Battleback);
			GameManager.Instance.BattlebackLayers.Clear();
			AudioManager.Instance.BGM.Stop();
			AudioManager.Instance.ForceStopBGS();
		}

		Items = preset.Items.ToDictionary(x => x.Key, x => Math.Min(x.Value, MaxItemCount));
		MenuManager.Instance.SetPresetSkin(preset.MenuSkin, preset.ItemlessMode);
		Energy = Math.Clamp(preset.StartingEnergy, 0, 10);
		BattleStartEnergy = Energy;
		StorySwitches.Reset();
		FollowupTier = preset.FollowupTier;
		DamageNumbersDisabled = preset.DisableDamageNumbers;
		CombinedBuffsDebuffs = preset.CombinedBuffsDebuffs;
		ToastlessMode = preset.Toastless;
		GameManager.Instance.ApplyPresetWindowSkin(preset.WindowSkin);
		AudioManager.Instance.BGMLocked = preset.LockBGMAndBattleback;
		GameManager.Instance.BattlebackLocked = preset.LockBGMAndBattleback;
		EndOfBattleOptionsContainer.Visible = false;
		StageSelectorContainer.Visible = false;

		UpdateEnergyBarVisibility();

		BattleLogManager.Instance.Visible = true;
		AnimationManager.Instance.TintOverlay(ColorsExtension.TransparentBlack);
		AnimationManager.Instance.ToneBelowUI = false;
		AnimationManager.Instance.DimUIOnMessage = true;
		AnimationManager.Instance.TintScreen(0, 0, 0, 0);

		Delay = new Timer
		{
			OneShot = true,
			Autostart = false,
		};
		AddChild(Delay);
		Delay.Timeout += OnDelayTimeout;
		BattleLogManager.Instance.FinishedLogging += OnBattleLogFinished;

		DamageNumber.CacheTexture(ResourceLoader.Load<Texture2D>("res://assets/system/Damage.png"));

		BattleBGMPending = true;
		CallDeferred(MethodName.PreBattle);

		MenuManager.Instance.ShowMenu(MenuState.None, true);
		ArmBattleIntro();

		IsBattling = true;
	}

	private void SummonEnemiesForStage(List<BattlePresetEnemy> enemies)
	{
		GameManager.Instance.DespawnEnemies();
		Enemies.Clear();
		foreach (BattlePresetEnemy enemy in enemies)
		{
			if (GameManager.TryParsePosition(enemy, out Vector2 position))
				SummonEnemy(enemy, position);
		}
	}

	private async void PreBattle()
	{
		if (BattleBGMPending || IntroOmoris.Count > 0)
		{
			int generation = BattleGeneration;
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			if (generation != BattleGeneration)
				return;
			if (RestartQueued)
			{
				Reset();
				ReloadPreset();
				return;
			}
			if (await RunBattleIntro())
				return;
			if (BattleBGMPending)
			{
				PlayPresetBGM(1f);
				BattleBGMPending = false;
			}
		}
		SpawnHooksArmed = true;
		foreach (PartyMemberComponent member in CurrentParty.ToList())
			RunGuarded(member.Actor.ApplyPassiveStatModifiers, $"{member.Actor.Name}.ApplyPassiveStatModifiers");
		foreach (EnemyComponent component in Enemies.ToList())
			RunGuarded(component.Actor.ApplyPassiveStatModifiers, $"{component.Actor.Name}.ApplyPassiveStatModifiers");
		foreach (PartyMemberComponent member in CurrentParty.ToList())
		{
			await RunSpawnHook(member.Actor);
			if (RestartQueued)
			{
				Reset();
				ReloadPreset();
				return;
			}
		}
		if (!await RunEnemySpawnHooks())
		{
			Reset();
			ReloadPreset();
			return;
		}

		// since a party member's start of battle hook could spawn another party member,
		// run while party members have not been processed instead of indexing the party directly
		HashSet<Actor> processed = [];
		// SummonPartyMember already quits early on a full party so a while true here is safe to use
		while (true)
		{
			PartyMemberComponent next = CurrentParty.FirstOrDefault(x => !processed.Contains(x.Actor));
			if (next == null)
				break;
			processed.Add(next.Actor);
			await RunGuarded(() => next.Actor.OnStartOfBattle(), $"{next.Actor.Name}.OnStartOfBattle");
			if (RestartQueued)
			{
				Reset();
				ReloadPreset();
				return;
			}
		}

		foreach (EnemyComponent component in Enemies.ToList())
		{
			if (!Enemies.Contains(component))
				continue;
			Actor enemy = component.Actor;
			await RunGuarded(enemy.OnStartOfBattle, $"{enemy.Name}.OnStartOfBattle");
			if (RestartQueued)
			{
				Reset();
				ReloadPreset();
				return;
			}
		}
		RaiseGuarded(BattleStarted, new BattleStartedEventArgs(CurrentPresetName, CurrentStage), "BattleStarted");
		CurrentParty.ForEach(x => x.UpdateStateIcons());
		if (ForcedCommands.Any(x => !IsInvalidTarget(x.Actor)))
		{
			MarkEveryoneActed();
			ProcessedStartOfCommands = true;
			ProcessedEndOfTurn = false;
			BattleStartForcesOnly = true;
			SetPhase(BattlePhase.PreCommand);
			return;
		}
		SetPhase(BattlePhase.FightRun);
	}

	private async Task<bool> RunBattleIntro()
	{
		if (IntroOmoris.Count == 0)
			return false;
		int generation = BattleGeneration;
		bool finished = await AnimationManager.Instance.PlayOmoriIntro(IntroOmoris,
			() => RestartQueued || generation != BattleGeneration);
		if (generation != BattleGeneration)
			return true;
		if (!finished)
		{
			Reset();
			ReloadPreset();
			return true;
		}
		SlideInUIAfterIntro();
		Action music = PendingStageBGM;
		if (music == null && BattleBGMPending)
			music = () => PlayPresetBGM(1f);
		PendingStageBGM = null;
		BattleBGMPending = false;
		IntroOmoris.Clear();
		if (music != null)
			StartBGMAfterIntro(music, generation);
		return false;
	}

	private async void StartBGMAfterIntro(Action start, int generation)
	{
		for (int i = 0; i < IntroBGMDelayFrames; i++)
			await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
		if (generation == BattleGeneration && !RestartQueued && (Phase != BattlePhase.BattleOver || InDeathBeat))
			start();
	}

	private void ArmBattleIntro()
	{
		IntroOmoris.Clear();
		IntroOmoris.AddRange(Enemies.Select(x => x.Actor).OfType<OmoriEnemy>().Where(x => !x.IsToast));
		if (IntroOmoris.Count == 0)
			return;
		HideUIForIntro();
		foreach (Enemy omori in IntroOmoris)
			omori.SetOpacity(0f);
		AnimationManager.Instance.SpawnOmoriIntros(IntroOmoris);
	}

	private void HideUIForIntro()
	{
		float offsetX = DisplayLayout.Instance?.OffsetX ?? 0f;
		HideForIntro(BattleLogManager.Instance, new Vector2(BattleLogManager.Instance.Position.X, -100f));
		HideForIntro(EnergyBar, new Vector2(EnergyBar.Position.X, 480f));
		foreach (PartyMemberComponent member in CurrentParty)
		{
			Control card = member.GetParent<Control>();
			float x = member.Position < 2
				? -offsetX - card.GetNode<Control>("Battlecard").Size.X
				: 640f + offsetX;
			HideForIntro(card, new Vector2(x, card.Position.Y));
		}
	}

	private void HideForIntro(CanvasItem item, Vector2 hidden)
	{
		IntroUIHomes.Add((item, item.Get("position").AsVector2()));
		item.Set("position", hidden);
	}

	private void SlideInUIAfterIntro()
	{
		IntroUITween?.Kill();
		IntroUITween = CreateTween().SetParallel();
		foreach ((CanvasItem item, Vector2 home) in IntroUIHomes)
		{
			if (item == EnergyBar)
				MenuManager.Instance.SlideInEnergyBar();
			else if (IsInstanceValid(item))
				IntroUITween.TweenProperty(item, "position", home, 15f / 60f)
					.SetTrans(Tween.TransitionType.Circ).SetEase(Tween.EaseType.Out).SetDelay(1f / 60f);
		}
		IntroUITween.Chain().TweenCallback(Callable.From(IntroUIHomes.Clear));
	}

	private void RestoreUIHomes()
	{
		IntroUITween?.Kill();
		IntroUITween = null;
		foreach ((CanvasItem item, Vector2 home) in IntroUIHomes)
		{
			if (IsInstanceValid(item))
				item.Set("position", home);
		}
		IntroUIHomes.Clear();
	}

	private void MarkEveryoneActed()
	{
		foreach (PartyMemberComponent member in CurrentParty)
			ActedThisTurn.Add(member.Actor);
		foreach (EnemyComponent enemy in Enemies)
			ActedThisTurn.Add(enemy.Actor);
	}

	private Task RunSpawnHook(Actor actor)
	{
		if (!SpawnedActors.Add(actor))
			return Task.CompletedTask;
		return RunGuarded(actor.OnSpawned, $"{actor.Name}.OnSpawned");
	}

	private async Task<bool> RunEnemySpawnHooks()
	{
		foreach (EnemyComponent component in Enemies.ToList())
		{
			if (!Enemies.Contains(component))
				continue;
			await RunSpawnHook(component.Actor);
			if (RestartQueued)
				return false;
		}
		return true;
	}

	public override void _Process(double delta)
	{
		if (!IsBattling)
			return;

		double realDelta = delta / Engine.TimeScale;
		EnergyDots.Tick(delta);
		DirectionRepeat.Update(delta);

		foreach (PartyMemberComponent member in CurrentParty)
		{
			member.SelectionBoxVisible = Phase switch
			{
				BattlePhase.TargetSelection => member.Position == CurrentPartyMemberTarget,
				BattlePhase.PlayerCommand => CurrentPartyMember > -1 &&
				                             member.Actor == CurrentParty[CurrentPartyMember].Actor,
				_ => false
			};
		}

		DebugDamageHeld = Input.IsActionPressed("DebugDamage");

		SetSpeed(Input.IsActionPressed("SpeedUp") ? SettingsMenuManager.Instance.SpeedUpMultiplier : 1d);
		
		if (Input.IsActionJustPressed("Accept"))
		{
			if (Phase == BattlePhase.TargetSelection)
			{
				SelectTarget();
			}
			else
			{
				MenuManager.Instance.Select();
			}
		}

		// handle Back here instead of MenuManager to have more control and easier variable access
		if (Input.IsActionJustPressed("Back"))
		{
			switch (Phase)
			{
				case BattlePhase.PlayerCommand:
					BackFromPlayerCommand();
					break;
				case BattlePhase.TargetSelection:
					MenuState targetMenu;
					if (SelectedAction is Item i)
					{
						targetMenu = i.IsToy ? MenuState.Toy : MenuState.Snack;
						if (!Items.TryAdd(i.Id, 1))
							Items[i.Id]++;
					}
					else
						targetMenu = SelectedAction.Name == CurrentParty[CurrentPartyMember].Actor.Skills.Values.FirstOrDefault()?.Name
							? MenuState.Battle
							: MenuState.Skill;
					
					AudioManager.Instance.PlaySFX("sys_cancel", volume: 0.9f);
					if (CurrentEnemyTarget > -1)
						Enemies[CurrentEnemyTarget].ShowInfoBox(false);
					CurrentEnemyTarget = -1;
					CurrentPartyMemberTarget = -1;
					MenuManager.Instance.ShowMenu(targetMenu);
					SetPhase(targetMenu is MenuState.Battle ? BattlePhase.PlayerCommand : BattlePhase.SkillSelection);
					break;
				case BattlePhase.SkillSelection:
					AudioManager.Instance.PlaySFX("sys_cancel", volume: 0.9f);
					MenuManager.Instance.ShowMenu(MenuState.Battle, ignoreMemory: true);
					SetPhase(BattlePhase.PlayerCommand);
					break;
			}
		}

		if (DirectionRepeat.Direction != Vector2I.Zero)
		{
			InputDirection direction = DirectionRepeat.Direction switch
			{
				{ Y: < 0 } => InputDirection.Up,
				{ Y: > 0 } => InputDirection.Down,
				{ X: < 0 } => InputDirection.Left,
				_ => InputDirection.Right
			};
			HandleInputDirection(direction, DirectionRepeat.Fresh);
		}

		if (Input.IsActionJustPressed("SwitchSides"))
		{
			if (Phase == BattlePhase.TargetSelection && SelectedAction.Target == SkillTarget.AllyOrEnemy && Enemies.Count > 0)
			{
				if (CurrentPartyMemberTarget > -1)
				{
					CurrentPartyMemberTarget = -1;
					CurrentEnemyTarget = Enemies.FindIndex(x => !IsOut(x.Actor));
					Enemies[CurrentEnemyTarget].ShowInfoBox(true);
					MenuManager.Instance.MoveDownOpenMenus(false);
				}
				else
				{
					CurrentPartyMemberTarget = CurrentParty.First(x => x != null).Position;
					Enemies[CurrentEnemyTarget].ShowInfoBox(false);
					CurrentEnemyTarget = -1;
					MenuManager.Instance.MoveUpOpenMenus(false);
				}
			}
		}

		if (Input.IsActionJustPressed("Restart"))
		{
			if (!RestartQueued && !InDeathBeat)
			{
				RestartLabel.Visible = true;
				RestartLabel.Text = "Restarting...";
				RestartTimer = SettingsMenuManager.Instance.RestartHoldTime;
				RestartArmed = true;
			}
		}

		if (!Input.IsActionPressed("Restart"))
		{
			RestartArmed = false;
			if (!RestartQueued)
			{
				RestartLabel.Visible = false;
				RestartTimer = SettingsMenuManager.Instance.RestartHoldTime;
			}
		}

		if (RestartArmed)
		{
			if (!RestartQueued && !InDeathBeat)
			{
				RestartTimer -= (float)realDelta;
				if (RestartTimer <= 0)
				{
					// if the restart is requested during a turn or during the start-of-battle
					// hooks (intro dialogue), queue it to prevent anything breaking
					if (Phase is BattlePhase.PreBattle or
					    BattlePhase.PreCommand or
					    BattlePhase.CommandExecute or
					    BattlePhase.WaitForBattleLog or
					    BattlePhase.PostCommand or
					    BattlePhase.EnemyDying
					    || InStartOfTurnHooks || InEndOfBattle)
					{
						RestartQueued = true;
						RestartLabel.Text = "Restart Queued";
					}
					else
					{
						// otherwise, just reset immediately
						Reset();
						ReloadPreset();
					}
				}
			}
		}
	}

	private void HandleInputDirection(InputDirection direction, bool fresh)
	{
		if (fresh && Phase is BattlePhase.CommandExecute or BattlePhase.WaitForBattleLog)
		{
			if (HandleFollowup(direction))
			{
				ProcessFollowupSuccess(direction);
			}
		}

		if (Phase == BattlePhase.TargetSelection)
		{
			if (SelectedAction.Target is SkillTarget.Enemy or SkillTarget.AllyOrEnemy
			    && CurrentEnemyTarget > -1
			    && Enemies.Count(x => !IsOut(x.Actor)) > 1
			    && direction is InputDirection.Left or InputDirection.Right)
			{
				int old = CurrentEnemyTarget;
				CurrentEnemyTarget = SelectEnemy(CurrentEnemyTarget, direction, fresh);
				// only play a sound if the cursor actually moves
				if (CurrentEnemyTarget != old)
				{
					Enemies[old].ShowInfoBox(false);
					Enemies[CurrentEnemyTarget].ShowInfoBox(true);
					AudioManager.Instance.PlaySFX("SYS_move", volume: 0.9f);
				}
				return;
			}

			if (SelectedAction.Target is SkillTarget.Ally or SkillTarget.AllyNotSelf or SkillTarget.DeadAlly 
			    || (SelectedAction.Target == SkillTarget.AllyOrEnemy && CurrentPartyMemberTarget > -1))
			{
				int target = SelectPartyMember(CurrentPartyMemberTarget, direction);
				if (target > -1)
				{
					int old = CurrentPartyMemberTarget;
					CurrentPartyMemberTarget = target;
					// only play a sound if the cursor actually moves
					if (CurrentPartyMemberTarget != old)
						AudioManager.Instance.PlaySFX("SYS_move", volume: 0.9f);
				}
			}
		}
	}

	private int SelectEnemy(int current, InputDirection direction, bool allowWrap)
	{
		if (Enemies.Count < 2)
			return current;

		var sortedEnemies = Enemies
			.Select((enemy, index) => new { Enemy = enemy, Index = index })
			.Where(e => !IsOut(e.Enemy.Actor))
			.OrderBy(e => e.Enemy.Actor.CenterPoint.X)
			.ThenBy(e => e.Index)
			.ToList();

		int sortedPosition = sortedEnemies.FindIndex(e => e.Index == current);
		bool wrap = allowWrap && SettingsMenuManager.Instance.EnemySelectionWrapping;

		int nextPosition;
		if (direction == InputDirection.Right)
		{
			nextPosition = sortedPosition + 1;
			if (nextPosition >= sortedEnemies.Count)
				nextPosition = wrap ? 0 : sortedPosition;
		}
		else
		{
			nextPosition = sortedPosition - 1;
			if (nextPosition < 0)
				nextPosition = wrap ? sortedEnemies.Count - 1 : sortedPosition;
		}
		return sortedEnemies[nextPosition].Index;
	}

	private int SelectPartyMember(int current, InputDirection direction)
	{
		if (!DirectionTable.TryGetValue((current, direction), out var pair))
			return -1;
		if (CurrentParty.Any(x => x.Position == pair.Preferred))
			return pair.Preferred;
		if (CurrentParty.Any(x => x.Position == pair.Fallback))
			return pair.Fallback;
		return -1;
	}

	internal void OnFightSelected()
	{
		if (CurrentParty.Count == 0)
		{
			BattleLogManager.Instance.ClearBattleLog();
			MenuManager.Instance.ShowMenu(MenuState.None);
			SetPhase(BattlePhase.PreCommand);
			return;
		}
		CurrentPartyMember = 0;
		MenuManager.Instance.ShowMenu(MenuState.Battle, true);
		SetPhase(BattlePhase.PlayerCommand);
	}

	internal void OnPlaySelected()
	{
		PartyMember sunny = GetSunnyStandIn();
		Enemy target = Enemies.Select(x => x.Actor).FirstOrDefault(x => x is OmoriEnemy { IsToast: false, Phase: >= 5 });
		Database.TryGetSkill("Play", out Skill play);
		AddPlayerCommand(sunny, new BattleCommand(sunny, target, play));
		BattleLogManager.Instance.ClearBattleLog();
		MenuManager.Instance.ShowMenu(MenuState.None);
		SetPhase(BattlePhase.PreCommand);
	}

	internal void Reset()
	{
		bool wasBattling = IsBattling;
		GameManager.Instance.DespawnAll();
		AnimationManager.Instance.DespawnAll();
		AnimationManager.Instance.StopAllAnimations();
		AnimationManager.Instance.StopAllVideos();
		DamageNumber.DespawnAll();
		CurrentParty.Clear();
		Enemies.Clear();
		Items.Clear();
		CurrentPartyMember = -1;
		CurrentEnemyTarget = -1;
		CurrentPartyMemberTarget = -1;
		PlayerCommands.Clear();
		ActedThisTurn.Clear();
		ClearCommandQueue();
		DisabledMenuOptions.Clear();
		BossDisabledAttack = false;
		DeferredDeathEnemies.Clear();
		DyingEnemies.Clear();
		if (FallTween != null && FallTween.IsValid())
			FallTween.Kill();
		FallTween = null;
		CommandTargets = [];
		InActionEffect = false;
		ActionForcedCrit = false;
		ActionElementUser = null;
		ActionElement = null;
		EndTiersFromFirstTarget();
		GameManager.Instance.BattlebackLayers.Clear();
		GameManager.Instance.SetBattlebackGrayscale(false);
		AnimationManager.Instance.ResetScreenEffects();
		AnimationManager.Instance.ClearPictures();
		RestoreUIHomes();
		MenuManager.Instance.ShowMenu(MenuState.None, true);
		MenuManager.Instance.ClearLastSelected();
		EnergyBar.Visible = false;
		BattleLogManager.Instance.ClearBattleLog();
		BattleLogManager.Instance.Visible = false;
		Delay.Timeout -= OnDelayTimeout;
		Delay.QueueFree();
		BattleLogManager.Instance.FinishedLogging -= OnBattleLogFinished;
		DialogueManager.Instance.Reset();
		AudioManager.Instance.Reset();
		AudioManager.Instance.BGMLocked = false;
		GameManager.Instance.BattlebackLocked = false;
		SettingsMenuManager.Instance.ActiveRuleOverrides = null;
		ToastlessMode = false;
		GameManager.Instance.ApplyPresetWindowSkin(Database.DefaultWindowSkin);
		Phase = BattlePhase.PreBattle;
		TurnCount = 0;
		ProcessedStartOfTurn = false;
		ProcessedStartOfCommands = false;
		ProcessedEndOfTurn = false;
		InEndOfTurnHooks = false;
		InStartOfTurnHooks = false;
		InEndOfBattle = false;
		AbortRequested = false;
		PlayMode = false;
		DeathBeatUsed = false;
		InDeathBeat = false;
		BattleStartEnergy = 0;
		StorySwitches.Reset();
		ResumingStartOfTurn = false;
		BattleStartForcesOnly = false;
		SpawnHooksArmed = false;
		BattleBGMPending = false;
		IntroOmoris.Clear();
		PendingStageBGM = null;
		BattleGeneration++;
		SpawnedActors.Clear();
		RestartLabel.Visible = false;
		RestartQueued = false;
		RestartTimer = 1;
		RestartArmed = false;
		IsBattling = false;
		if (wasBattling)
			RaiseGuarded(BattleExited, "BattleExited");
	}

	private void ReloadPreset()
	{
		string presetName = MainMenuManager.Instance.LastLoadedPreset;
		if (!PresetManager.Instance.TryGetPreset(presetName, out BattlePreset preset))
		{
			GD.PrintErr("Could not find preset: " + presetName);
			return;
		}
		if (!GameManager.Instance.LoadBattlePreset(preset, (int)StageSelectorSpinBox.Value - 1))
			MainMenuManager.Instance.ReturnToTitle();
	}

	internal void OnSelectAttack()
	{
		if (!IsMenuOptionEnabled(BattleMenuOption.Attack))
		{
			AudioManager.Instance.PlaySFX("sys_buzzer", volume: 0.9f);
			return;
		}
		SelectedAction = CurrentParty[CurrentPartyMember].Actor.Skills.Values.FirstOrDefault();
		if (SelectedAction == null)
		{
			// the preset gave this actor no skills at all
			AudioManager.Instance.PlaySFX("sys_buzzer", volume: 0.9f);
			return;
		}
		PartyMember attacker = CurrentParty[CurrentPartyMember].Actor;
		if (SelectedAction is Skill attack && GetInputUseFailure(attacker, attack) != SkillUseFailure.None || NoEnemyToTarget(SelectedAction))
		{
			AudioManager.Instance.PlaySFX("sys_buzzer", volume: 0.9f);
			return;
		}
		MenuManager.Instance.SaveLastSelected(CurrentParty[CurrentPartyMember].Actor);
		MenuManager.Instance.ShowMenu(MenuState.None);
		SetPhase(BattlePhase.TargetSelection);
	}

	// idfk
	internal void OnSelectNotAttack(MenuState what)
	{
		BattleMenuOption option = what switch
		{
			MenuState.Snack => BattleMenuOption.Snack,
			MenuState.Toy => BattleMenuOption.Toy,
			_ => BattleMenuOption.Skill
		};
		if (!IsMenuOptionEnabled(option))
		{
			AudioManager.Instance.PlaySFX("sys_buzzer", volume: 0.9f);
			return;
		}
		MenuManager.Instance.SaveLastSelected(CurrentParty[CurrentPartyMember].Actor);
		MenuManager.Instance.ShowMenu(what);
		SetPhase(BattlePhase.SkillSelection);
	}

	internal SkillUseFailure GetInputUseFailure(PartyMember member, Skill skill)
	{
		SkillUseFailure failure = member.GetUseFailure(skill);
		if (failure is SkillUseFailure.Requirement or SkillUseFailure.UseDisallowed)
			return failure;
		if (IsReservedThisTurn(member, skill))
			return SkillUseFailure.Cooldown;
		return failure;
	}

	internal int GetInputCooldown(PartyMember member, Skill skill)
	{
		int cooldown = member.GetSkillCooldown(skill);
		if (IsReservedThisTurn(member, skill))
			cooldown = Math.Max(cooldown, skill.Cooldown + 1);
		return cooldown;
	}

	private bool IsReservedThisTurn(PartyMember member, Skill skill)
	{
		return skill.Cooldown > 0 && PlayerCommands.TryGetValue(member, out List<BattleCommand> commands)
		                          && commands.Any(x => x.Action == skill);
	}

	internal bool OnSelectSkill(Skill skill)
	{
		SelectedAction = skill;
		if (GetInputUseFailure(CurrentParty[CurrentPartyMember].Actor, skill) != SkillUseFailure.None)
		{
			AudioManager.Instance.PlaySFX("sys_buzzer", volume: 0.9f);
			return false;
		}

		if (SelectedAction.Target is SkillTarget.DeadAlly or SkillTarget.AllDeadAllies &&
		    CurrentParty.All(x => !x.Actor.IsToast) || NoEnemyToTarget(SelectedAction))
		{
			AudioManager.Instance.PlaySFX("sys_buzzer", volume: 0.9f);
			return false;
		}

		AudioManager.Instance.PlaySFX("SYS_select", volume: 0.9f);
		MenuManager.Instance.SaveLastSelected(CurrentParty[CurrentPartyMember].Actor);
		SetPhase(BattlePhase.TargetSelection);
		return true;
	}

	internal bool OnSelectItem(Item item)
	{
		SelectedAction = item;
		// VANILLA BUG: OMORI only blocks single-target revival items when nobody is toast
		// multi-target revives, such as jam packets, can still be selected and consumed
		// regardless of toast status
		if (SelectedAction.Target is SkillTarget.DeadAlly &&
		    CurrentParty.All(x => !x.Actor.IsToast) || NoEnemyToTarget(SelectedAction))
		{
			AudioManager.Instance.PlaySFX("sys_buzzer", volume: 0.9f);
			return false;
		}

		if (!Items.TryGetValue(item.Id, out int value))
		{
			GD.PrintErr("Selected item is not in the inventory: " + item.Id);
			return false;
		}
		Items[item.Id] = --value;
		if (value == 0)
			Items.Remove(item.Id);

		AudioManager.Instance.PlaySFX("SYS_select", volume: 0.9f);
		MenuManager.Instance.SaveLastSelected(CurrentParty[CurrentPartyMember].Actor);
		SetPhase(BattlePhase.TargetSelection);
		return true;
	}

	private void SetPhase(BattlePhase phase)
	{
		if (SettingsMenuManager.Instance.LogDebug)
			GD.Print("Entering Phase: " + phase);
		Phase = phase;

		double delayTime = SettingsMenuManager.Instance.ActionDelay switch
		{
			1 => 1.5d,
			2 => 1.25d,
			4 => 0.5d,
			5 => 0.25d,
			_ => 1d
		};

		switch (Phase)
		{
			case BattlePhase.FightRun:
				HandleFightRun();
				break;
			case BattlePhase.PlayerCommand:
				HandlePlayerCommand();
				break;
			case BattlePhase.TargetSelection:
				HandleTargetSelection();
				break;
			case BattlePhase.PreCommand:
				CheckBattleOver();
				Delay.Start(delayTime);
				break;
			case BattlePhase.CommandExecute:
				HandleCommandExecute();
				break;
			case BattlePhase.PostCommand:
				Delay.Start(delayTime);
				break;
			case BattlePhase.EnemyDying:
				HandleEnemyDying();
				break;

		}
	}

	private async void OnDelayTimeout()
	{
		switch (Phase)
		{
			case BattlePhase.PreCommand:
				if (RestartQueued)
				{
					Reset();
					ReloadPreset();
					return;
				}

				if (!ProcessedStartOfCommands && !InstantCasting)
				{
					TurnCount++;
					foreach (EnemyComponent enemy in Enemies.ToList())
					{
						if (IsOut(enemy.Actor) || !Enemies.Contains(enemy))
							continue;
						await RunGuarded(() => enemy.Actor.ProcessStartOfCommands(),
							$"{enemy.Actor.Name}.ProcessStartOfCommands");
					}
					// vanilla rolls every enemy's action at input time and sorts the turn by that action's speed,
					// re-rolls again whenever the enemy changes emotion group before acting,
					// then rolls it *again* when the enemy actually acts
					foreach (EnemyComponent enemy in Enemies.ToList())
					{
						if (IsOut(enemy.Actor) || enemy.Actor.Stunned)
							continue;
						RunGuarded(() => enemy.Actor.PreRollTurnPriority(), $"{enemy.Actor.Name}.PreRollTurnPriority");
					}
					ProcessedStartOfCommands = true;
				}

				CurrentCommand = InstantCasting ? NextInstantCommand() : GetNextAction();
				if (CurrentCommand == null)
				{
					if (InstantCasting)
						EndInstantCast();
					else
						EndOfTurn();
				}
				else
				{
					if (CurrentCommand.Actor is Enemy actingEnemy)
						actingEnemy.HasPreRolledAction = false;
					if (SettingsMenuManager.Instance.LogDebug)
						GD.Print("Next action: " + CurrentCommand.Action.Name + " by " + CurrentCommand.Actor.Name);
					SetPhase(BattlePhase.CommandExecute);
				}

				break;
			case BattlePhase.PostCommand:
			{
				// handle any stat modifiers that tick at the end of an action
				Actor ended = ResolveKeptBattler(CurrentCommand.Actor);
				if (!ended.IsToast)
				{
					// vanilla clears the actor's result before action-end states tick
					ended.ClearResult();
					ended.DecreaseActionStatTurnCounter();
				}

				if (CurrentCommand.Action is not Skill { FollowupImmortalMark: not FollowupImmortalMark.None }
				    && CurrentCommand.Action.Target is not (SkillTarget.DeadAlly or SkillTarget.AllDeadAllies))
				{
					foreach (PartyMember released in CommandTargets.OfType<PartyMember>())
						released.FollowupImmortal = false;
				}

				await ConvertDeadPartyMembers();

				if (CurrentCommand.Actor is PartyMember
				    && CurrentCommand.Action is Skill skill
				    && skill.ShowFollowups)
				{
					PartyMemberComponent component = ((PartyMember)CurrentCommand.Actor).Component;
					if (component.HasFollowup)
					{
						component.FadeOutFollowups();
					}
				}

				FollowupSelected = false;
				FollowupActive = false;

				if (CurrentCommand.Forced)
					await ResolveForcedCommandDeaths();

				await RunDamagedAfterActionHooks();

				foreach (PartyMemberComponent member in CurrentParty.ToList())
				{
					if (member.Actor.IsToast)
						continue;
					await RunGuarded(() => member.Actor.ProcessBattleConditions(),
						$"{member.Actor.Name}.ProcessBattleConditions");
				}

				foreach (EnemyComponent enemy in Enemies.ToList())
				{
					if (IsOut(enemy.Actor) || !Enemies.Contains(enemy))
						continue;
					await RunGuarded(() => enemy.Actor.ProcessBattleConditions(),
						$"{enemy.Actor.Name}.ProcessBattleConditions");
					await ResolveEnemyDeath(enemy);
				}
				await ResolveEnemyDeaths();

				// enemy ProcessBattleConditions/OnDefeat hooks above may have zeroed party members
				// convert them before they get a turn at 0 HP
				await ConvertDeadPartyMembers();

				if (DyingEnemies.Count > 0)
					SetPhase(BattlePhase.EnemyDying);
				else
					SetPhase(BattlePhase.PreCommand);
				break;
			}
		}
	}
	
	private async Task RunDamagedAfterActionHooks()
	{
		List<Actor> damaged = [];
		damaged.AddRange(CurrentParty.Select(x => x.Actor).Where(x => !x.IsToast && x.DamageTakenThisAction > 0));
		damaged.AddRange(Enemies.Select(x => x.Actor).Where(x => !IsOut(x) && x.DamageTakenThisAction > 0));
		foreach (Actor actor in damaged)
		{
			if (actor.IsToast || actor.Component == null)
				continue;
			await RunGuarded(() => actor.OnDamagedAfterAction(actor.DamageTakenThisAction),
				$"{actor.Name}.OnDamagedAfterAction");
		}
	}

	internal void EndEnemyHurtPoses()
	{
		foreach (EnemyComponent enemy in Enemies)
			enemy.EndHurt();
	}

	private void MarkFollowupImmortal(Skill skill, List<Actor> targets)
	{
		IEnumerable<PartyMember> members = skill.FollowupImmortalMark switch
		{
			FollowupImmortalMark.Party => CurrentParty.Select(x => x.Actor).Where(x => !x.IsToast),
			FollowupImmortalMark.Targets => targets.OfType<PartyMember>(),
			_ => []
		};
		foreach (PartyMember member in members)
			member.FollowupImmortal = true;
	}

	private async Task ConvertDeadPartyMembers()
	{
		RefreshPartyStatus();
		foreach (PartyMemberComponent member in CurrentParty)
		{
			if (member.Actor.CurrentHP == 0 && !member.Actor.IsToast && member.Actor.HasStatModifier("PersistentPlotArmor"))
				member.Actor.CurrentHP = 1;
			if (member.Actor.CurrentHP == 0 && !member.Actor.IsToast && (!member.Actor.FollowupImmortal || member.Actor is Omori))
			{
				member.Actor.SetToast();
				member.Actor.ClearStatModifiersOnDeath();
				// remove charm from any enemies
				foreach (EnemyComponent enemy in Enemies)
				{
					if (enemy.Actor.StatModifiers.TryGetValue("Charm", out StatModifier charmMod)
					    && charmMod is CharmStatModifier charm && charm.CharmedBy == member.Actor)
						enemy.Actor.RemoveStatModifier("Charm");
				}
				AudioManager.Instance.PlaySFX("SYS_you died_2", 1.2f);
			}

			member.UpdateStateIcons();

			if (member.Actor.HasStatModifier("PlotArmor")
			    && member.Actor.StatModifiers["PlotArmor"] is PlotArmorStatModifier pa
			    && !pa.HasAnnounced)
			{
				DialogueManager.Instance.QueueMessage($"{member.Actor.Name.ToUpper()} did not succumb.");
				await DialogueManager.Instance.WaitForDialogue();
				pa.HasAnnounced = true;
			}

			if (member.Actor.StatModifiers.TryGetValue("PersistentPlotArmor", out StatModifier persistent)
			    && persistent is PersistentPlotArmorStatModifier { AnnouncePending: true } armor)
			{
				DialogueManager.Instance.QueueMessage($"{member.Actor.Name.ToUpper()} did not succumb.");
				await DialogueManager.Instance.WaitForDialogue();
				armor.AnnouncePending = false;
			}
		}
	}

	private async Task<bool> ResolveEnemyDeath(EnemyComponent enemy)
	{
		// enemy may have been removed during ProcessBattleConditions
		if (!Enemies.Contains(enemy) || IsOut(enemy.Actor))
		{
			DeferredDeathEnemies.Remove(enemy);
			return false;
		}
		bool hasForced = ForcedCommands.Any(f => f.Actor == enemy.Actor);
		if (enemy.Actor.ImmortalReleasePending && !hasForced)
			enemy.Actor.RemoveImmortal();
		if (enemy.Actor.CurrentHP > 0 || enemy.Actor.IsImmortal)
		{
			DeferredDeathEnemies.Remove(enemy);
			return false;
		}
		bool keepsWindow = DeferredDeathEnemies.Contains(enemy)
			? hasForced
			: CurrentCommand is { Forced: false } && ForcedCommands.Skip(ForcedCountAtCommandStart).Any(f => f.Actor == enemy.Actor);
		if (keepsWindow)
		{
			// defer death until all forced commands for this enemy have executed
			DeferredDeathEnemies.Add(enemy);
			return false;
		}
		await DefeatEnemy(enemy);
		return true;
	}

	private async Task ResolveForcedCommandDeaths()
	{
		foreach (EnemyComponent enemy in Enemies.ToList())
		{
			if (!Enemies.Contains(enemy) || IsOut(enemy.Actor) || enemy.Actor.CurrentHP > 0 || enemy.Actor.IsImmortal)
				continue;
			if (DeferredDeathEnemies.Contains(enemy) && !CommandTargets.Contains(enemy.Actor))
				continue;
			await DefeatEnemy(enemy);
		}
	}

	private async Task ResolveEnemyDeaths()
	{
		HashSet<EnemyComponent> defeatedThisPass = [];
		bool defeated = true;
		while (defeated)
		{
			defeated = false;
			foreach (EnemyComponent enemy in Enemies.ToList())
			{
				if (defeatedThisPass.Contains(enemy))
					continue;
				if (await ResolveEnemyDeath(enemy))
				{
					defeatedThisPass.Add(enemy);
					defeated = true;
				}
			}
		}
	}

	private async Task DefeatEnemy(EnemyComponent enemy)
	{
		if (enemy.Actor.GrayscaleOnDefeat)
		{
			AudioManager.Instance.PlaySFX("BA_explosion_2", volume: 0.9f);
			AnimationManager.Instance.InitShake(new Shake(9, 5, 40));
			GameManager.Instance.SetBattlebackGrayscale(true);
			await Wait.Milliseconds(750);
		}
		await RunGuarded(() => enemy.Actor.OnDefeat(), $"{enemy.Actor.Name}.OnDefeat");
		if (!Enemies.Contains(enemy))
		{
			DeferredDeathEnemies.Remove(enemy);
			return;
		}
		enemy.Actor.SetToast();
		enemy.Actor.ClearStatModifiersOnDeath();
		if (enemy.Actor.FallsOffScreen)
			DyingEnemies.Add(enemy.GetParent<Node2D>());
		DeferredDeathEnemies.Remove(enemy);
	}

	private BattleCommand GetNextAction()
	{
		// forced commands have the highest priority
		BattleCommand forced = TakeForcedCommand(0);
		if (forced != null)
			return forced;

		// followups
		BattleCommand followup = TakePendingFollowup();
		if (followup != null)
			return followup;

		if (BattleStartForcesOnly)
			return null;

		if (ActingSubject != null)
		{
			Actor subject = ActingSubject;
			ActingSubject = null;
			if (CanContinue(subject))
			{
				BattleCommand continued = ResolveCommandForActor(subject);
				if (continued != null)
					return continued;
				SkipIdleEnemy(subject);
				return GetNextAction();
			}
			DropRemainingCommands(subject);
		}

		// priority actors, post-forced command actors or mid-battle spawns who haven't had their normal turn
		while (PriorityActors.Count > 0)
		{
			Actor actor = PriorityActors[0];
			PriorityActors.RemoveAt(0);
			if (ActedThisTurn.Contains(actor) || IsInvalidTarget(actor) || actor.Stunned || actor.RemainingActions <= 0) 
				continue;
			BattleCommand cmd = ResolveCommandForActor(actor);
			if (cmd != null)
				return cmd;
			SkipIdleEnemy(actor);
			if (actor.RemainingActions > 0)
				return GetNextAction();
			ActingSubject = null;
		}

		// regular turn order
		foreach (PartyMemberComponent member in CurrentParty)
		{
			if (!ActedThisTurn.Contains(member.Actor)
			    && (IsInvalidTarget(member.Actor) || member.Actor.Stunned || CommandCount(member.Actor) == 0
			        || member.Actor.RemainingActions <= 0))
			{
				DropRemainingCommands(member.Actor);
				ActedThisTurn.Add(member.Actor);
			}
		}

		List<Actor> candidates = [];
		foreach (PartyMemberComponent member in CurrentParty)
		{
			if (!ActedThisTurn.Contains(member.Actor) && !IsInvalidTarget(member.Actor)
			    && CommandCount(member.Actor) > 0 && !member.Actor.Stunned)
				candidates.Add(member.Actor);
		}
		foreach (EnemyComponent enemy in Enemies)
		{
			if (!ActedThisTurn.Contains(enemy.Actor) && !IsInvalidTarget(enemy.Actor) && !enemy.Actor.Stunned
			    && enemy.Actor.RemainingActions > 0)
				candidates.Add(enemy.Actor);
		}

		if (candidates.Count == 0)
			return null;

		Actor next = candidates
			.OrderByDescending(a =>
			{
				int priority = 0;
				if (a is PartyMember member && PlayerCommands.TryGetValue(member, out List<BattleCommand> commands))
					priority = commands.Min(x => x.Action.Priority);
				else if (a is Enemy enemy)
					priority = enemy.TurnPriority;
				return (long)a.CurrentStats.SPD + priority;
			})
			.ThenBy(a =>
			{
				PartyMemberComponent c = (a as PartyMember)?.Component;
				return c?.Position ?? int.MaxValue;
			})
			.First();

		BattleCommand command = ResolveCommandForActor(next);
		if (command != null)
			return command;
		SkipIdleEnemy(next);
		return GetNextAction();
	}

	private BattleCommand TakeForcedCommand(int from)
	{
		while (ForcedCommands.Count > from)
		{
			BattleCommand forced = ForcedCommands[from];
			ForcedCommands.RemoveAt(from);
			// skip forced commands whose actor has died since being queued
			if (!IsInvalidTarget(forced.Actor))
				return forced;
			// the dropped command no longer suppresses followup bubbles
			if (forced.Actor is PartyMember && forced.Action is Skill forcedSkill && forcedSkill.ShowFollowups)
				ForceHideFollowup = false;
		}
		return null;
	}

	private BattleCommand TakePendingFollowup()
	{
		if (PendingFollowup == null)
			return null;
		PendingFollowupData followup = PendingFollowup;
		PendingFollowup = null;
		// vanilla re-validates at use time and only then spends the energy
		// an invalid followup is silently skipped and costs nothing
		if (IsFollowupValid(followup))
		{
			Energy -= followup.Entry.EnergyCost;
			return followup.Command;
		}
		if (followup.Command.Action is Skill followupSkill && followupSkill.ShowFollowups)
			ForceHideFollowup = false;
		return null;
	}

	private static void SkipIdleEnemy(Actor actor)
	{
		if (actor is not Enemy idle)
			return;
		idle.HasPreRolledAction = false;
		idle.ClearResult();
	}

	private static readonly Skill BlockedTurnSkill = new("", "", SkillTarget.Self, (Actor _, Actor _) => Task.CompletedTask, 0);

	private BattleCommand ResolveCommandForActor(Actor actor)
	{
		ActedThisTurn.Add(actor);
		if (actor is PartyMember member)
		{
			if (!PlayerCommands.TryGetValue(member, out List<BattleCommand> commands) || commands.Count == 0)
				return null;
			BattleCommand cmd = commands[0];
			commands.RemoveAt(0);
			StartOwnAction(member, cmd);
			return cmd;
		}
		if (actor is Enemy enemy)
		{
			if (!enemy.HasUsableSkill)
			{
				BattleCommand blocked = enemy.CurrentEmotion.BlocksActions ? new BattleCommand(enemy, enemy, BlockedTurnSkill) : null;
				StartOwnAction(enemy, blocked);
				return blocked;
			}
			RaiseGuarded(AIDeciding, new AIDecidingEventArgs(enemy), "AIDeciding");
			BattleCommand decided = null;
			RunGuarded(() => decided = enemy.ProcessAI(), $"{enemy.Name}.ProcessAI");
			RaiseGuarded(AIDecided, new AIDecidedEventArgs(enemy, decided), "AIDecided");
			StartOwnAction(enemy, decided);
			return decided;
		}
		return null;
	}

	private void StartOwnAction(Actor actor, BattleCommand command)
	{
		ActingSubject = actor;
		ConsumeAction(actor, command);
	}

	private void ConsumeAction(Actor actor, BattleCommand command)
	{
		if (actor is Enemy && command?.Action is Skill { InstantCast: true, InstantCastUsesAction: false })
			return;
		actor.RemainingActions--;
	}

	private bool CanContinue(Actor actor)
	{
		return ActedThisTurn.Contains(actor) && actor.RemainingActions > 0 && !IsInvalidTarget(actor) && !actor.Stunned
		       && (actor is not PartyMember || CommandCount(actor) > 0);
	}

	// handles the quirk of enemy AI rerolling whenever their emotion group changes if they have not acted yet
	// this only matters for priority skills with high speed as they will reroll again whenever it is time to take their action
	internal void OnEnemyEmotionChanged(Enemy enemy, Emotion previous, Emotion current)
	{
		if (previous.GroupId == current.GroupId)
			return;
		
		// skip if the enemy cannot act
		if (!enemy.HasPreRolledAction || ActedThisTurn.Contains(enemy) || IsOut(enemy) || enemy.Stunned)
			return;
		RunGuarded(() => RunAsReaction(() => enemy.PreRollTurnPriority(emotionReroll: true)), $"{enemy.Name}.PreRollTurnPriority");
		if (SettingsMenuManager.Instance.LogDebug)
			GD.Print($"{enemy.Name} changed emotion group to {current.Id} before acting, re-rolled turn priority: {enemy.TurnPriority}");
	}

	private bool StopStartOfTurnForRestart()
	{
		if (!RestartQueued)
			return false;
		InStartOfTurnHooks = false;
		if (!InEndOfBattle)
		{
			Reset();
			ReloadPreset();
		}
		return true;
	}

	private bool StopEndOfBattleForRestart()
	{
		if (!RestartQueued)
			return false;
		InEndOfBattle = false;
		if (!InStartOfTurnHooks)
		{
			Reset();
			ReloadPreset();
		}
		return true;
	}

	private async void HandleFightRun()
	{
		// consume a restart that was queued in the frame between PreBattle's last
		// hook check and the phase change, so it doesn't linger until end of turn
		if (RestartQueued)
		{
			Reset();
			ReloadPreset();
			return;
		}

		if (ResumingStartOfTurn)
			ResumingStartOfTurn = false;
		else if (ProcessedStartOfTurn)
		{
			CurrentPartyMember = -1;
			CurrentEnemyTarget = -1;
			CurrentPartyMemberTarget = -1;
			foreach (PartyMember member in PlayerCommands.Keys.OfType<PartyMember>().ToList())
			{
				while (CommandCount(member) > 0)
					RemoveLastPlayerCommand(member);
			}
			PlayerCommands.Clear();
		}
		else
		{
			CurrentPartyMember = -1;
			CurrentEnemyTarget = -1;
			CurrentPartyMemberTarget = -1;
			PlayerCommands.Clear();
			ActedThisTurn.Clear();
			// a followup discarded here never spent its energy, so there is nothing to refund
			ClearCommandQueue();
			DeferredDeathEnemies.Clear();
			ProcessedEndOfTurn = false;
			ProcessedStartOfCommands = false;
			BattleStartForcesOnly = false;
			foreach (EnemyComponent enemy in Enemies)
				enemy.Actor.HasPreRolledAction = false;
			GameManager.Instance.FadeOutBattlebackGrayscale();
		}
		if (!ProcessedStartOfTurn)
		{
			InStartOfTurnHooks = true;
			foreach (PartyMemberComponent member in CurrentParty)
				member.Actor.RollActionTimes();
			foreach (EnemyComponent enemy in Enemies)
				enemy.Actor.RollActionTimes();
			foreach (PartyMemberComponent member in CurrentParty.ToList())
			{
				if (member.Actor.IsToast)
					continue;
				foreach (StatModifier modifier in member.Actor.StatModifiers.Values.ToList())
				{
					RunGuarded(() => modifier.OnStartOfTurn(),
						$"{modifier.GetType().Name}.OnStartOfTurn ({member.Actor.Name})");
				}

				if (member.Actor.Weapon != null)
					await RunGuarded(() => member.Actor.Weapon.StartOfTurn(member.Actor),
						$"weapon {member.Actor.Weapon.Name}.StartOfTurn ({member.Actor.Name})");
				if (StopStartOfTurnForRestart())
					return;
				if (member.Actor.Charm != null)
					await RunGuarded(() => member.Actor.Charm.StartOfTurn(member.Actor),
						$"charm {member.Actor.Charm.Name}.StartOfTurn ({member.Actor.Name})");
				if (StopStartOfTurnForRestart())
					return;
			}

			foreach (EnemyComponent e in Enemies.ToList())
			{
				if (IsOut(e.Actor) || !Enemies.Contains(e))
					continue;
				foreach (StatModifier modifier in e.Actor.StatModifiers.Values.ToList())
				{
					RunGuarded(() => modifier.OnStartOfTurn(),
						$"{modifier.GetType().Name}.OnStartOfTurn ({e.Actor.Name})");
				}
				
				await RunGuarded(() => e.Actor.ProcessStartOfTurn(), $"{e.Actor.Name}.ProcessStartOfTurn");
				if (StopStartOfTurnForRestart())
					return;
			}

			if (Phase == BattlePhase.FightRun)
			{
				await ResolveEnemyDeaths();
				if (StopStartOfTurnForRestart())
					return;
				await ConvertDeadPartyMembers();
				if (StopStartOfTurnForRestart())
					return;
			}
			EndEnemyHurtPoses();
			RaiseGuarded(TurnStarted, "TurnStarted");
			RefreshPartyStatus();
			ProcessedStartOfTurn = true;
			InStartOfTurnHooks = false;
		}

		CurrentParty.ForEach(x => x.UpdateStateIcons());

		// a start-of-turn hook may have ended the battle or changed phase
		// don't show the fight menu over it
		if (Phase != BattlePhase.FightRun)
			return;

		if (DyingEnemies.Count > 0)
		{
			ResumingStartOfTurn = true;
			SetPhase(BattlePhase.EnemyDying);
			return;
		}

		CheckBattleOver();
		if (Phase != BattlePhase.FightRun)
			return;

		GameManager.Instance.DiscordManager.SetBattling(Enemies.Count);
		if (CurrentParty.Count == 0)
		{
			BattleLogManager.Instance.ClearBattleLog();
			MenuManager.Instance.SetPartyPlayMode(PlayMode);
			MenuManager.Instance.ShowButtons();
			MenuManager.Instance.ShowMenu(MenuState.Party);
			return;
		}
		if (!CurrentParty.Any(x => NeedsInput(x.Actor)))
		{
			BattleLogManager.Instance.ClearBattleLog();
			MenuManager.Instance.ShowMenu(MenuState.None);
			SetPhase(BattlePhase.PreCommand);
			return;
		}
		switch (CurrentParty.Count)
		{
			case 1:
				BattleLogManager.Instance.ClearAndShowMessage("What will " + CurrentParty[0].Actor.Name.ToUpper() +
				                                              " do?");
				break;
			case 2:
				BattleLogManager.Instance.ClearAndShowMessage("What will " + CurrentParty[0].Actor.Name.ToUpper() +
				                                              " and " + CurrentParty[1].Actor.Name.ToUpper() + " do?");
				break;
			default:
				BattleLogManager.Instance.ClearAndShowMessage("What will " + CurrentParty[0].Actor.Name.ToUpper() +
				                                              " and friends do?");
				break;
		}

		MenuManager.Instance.SetPartyPlayMode(PlayMode);
		MenuManager.Instance.ShowButtons();
		MenuManager.Instance.ShowMenu(MenuState.Party);
	}

	private void HandlePlayerCommand()
	{
		RefreshPartyStatus();
		// treat stunned and toast actors the same
		// no point in letting a stunned party member choose a command if they can't do anything
		while (!NeedsInput(CurrentParty[CurrentPartyMember].Actor))
		{
			CurrentPartyMember++;
			if (CurrentPartyMember >= CurrentParty.Count)
			{
				BattleLogManager.Instance.ClearBattleLog();
				MenuManager.Instance.ShowMenu(MenuState.None);
				SetPhase(BattlePhase.PreCommand);
				return;
			}
		}

		if (SettingsMenuManager.Instance.ShowMoreInfo)
		{
			Stats stats = CurrentParty[CurrentPartyMember].Actor.CurrentStats;
			Equipment weapon = CurrentParty[CurrentPartyMember].Actor.Weapon;
			Equipment charm = CurrentParty[CurrentPartyMember].Actor.Charm;
			BattleLogManager.Instance.ClearAndShowMessage(
				$"What will {CurrentParty[CurrentPartyMember].Actor.Name.ToUpper()} do?" +
				$"[font_size=18]\n[ATK: {stats.ATK}, DEF: {stats.DEF}, SPD: {stats.SPD}, LCK: {stats.LCK}, HIT: {stats.HIT}, EVA: {stats.EVA}]" +
				$"\n[Weapon: [color=#c263e1]{(weapon == null ? "None" : weapon.Name)}[/color], Charm: [color=#c263e1]{(charm == null ? "None" : charm.Name)}[/color]]");
		}
		else
			BattleLogManager.Instance.ClearAndShowMessage("What will " +
			                                              CurrentParty[CurrentPartyMember].Actor.Name.ToUpper() +
			                                              " do?");

		MenuManager.Instance.ShowButtons();
	}

	private void HandleTargetSelection()
	{
		switch (SelectedAction.Target)
		{
			case SkillTarget.Ally:
			case SkillTarget.AllyNotSelf:
			case SkillTarget.DeadAlly:
				// keep selection box on current ally for ally targeting
				CurrentPartyMemberTarget = CurrentParty[CurrentPartyMember].Position;
				BattleLogManager.Instance.ClearAndShowMessage("Use on whom?");
				return;
			case SkillTarget.Enemy:
				CurrentEnemyTarget = Enemies.FindIndex(x => !IsOut(x.Actor));
				Enemies[CurrentEnemyTarget].ShowInfoBox(true);
				BattleLogManager.Instance.ClearAndShowMessage("Use on whom?");
				MenuManager.Instance.MoveDownOpenMenus(false);
				return;
			case SkillTarget.AllyOrEnemy:
				CurrentPartyMemberTarget = CurrentParty[CurrentPartyMember].Position;
				if (MainMenuManager.Instance.CurrentInputMode == InputMode.Touch)
				{
					BattleLogManager.Instance.ClearAndShowMessage("Use on whom?\nTap Switch sides to switch sides.");
					return;
				}

				string key = SettingsMenuManager.Instance.GetBindingDisplayForAction("SwitchSides")
					.ToUpper();
				BattleLogManager.Instance.ClearAndShowMessage($"Use on whom?\nPress {key} to switch sides.");
				return;
		}

		SelectTarget();
	}

	private void SelectTarget()
	{
		if (Enemies.Count > 0 && Enemies.All(x => IsOut(x.Actor)))
		{
			AudioManager.Instance.PlaySFX("sys_buzzer", volume: 0.9f);
			return;
		}

		if ((SelectedAction.Target == SkillTarget.Ally ||
		     (SelectedAction.Target == SkillTarget.AllyOrEnemy && CurrentPartyMemberTarget > -1))
		    && CurrentParty.First(x => x.Position == CurrentPartyMemberTarget).Actor.IsToast)
		{
			AudioManager.Instance.PlaySFX("sys_buzzer", volume: 0.9f);
			return;
		}

		if ((SelectedAction.Target == SkillTarget.DeadAlly ||
		     SelectedAction.Target == SkillTarget.AllDeadAllies && CurrentPartyMemberTarget > -1)
		    && !CurrentParty.First(x => x.Position == CurrentPartyMemberTarget).Actor.IsToast)
		{
			AudioManager.Instance.PlaySFX("sys_buzzer", volume: 0.9f);
			return;
		}

		if (SelectedAction.Target == SkillTarget.AllyNotSelf &&
		    (CurrentPartyMemberTarget == CurrentParty[CurrentPartyMember].Position
		     || CurrentParty.First(x => x.Position == CurrentPartyMemberTarget).Actor.IsToast))
		{
			AudioManager.Instance.PlaySFX("sys_buzzer", volume: 0.9f);
			return;
		}

		Actor actor = CurrentParty[CurrentPartyMember].Actor;
		BattleCommand command = null;
		switch (SelectedAction.Target)
		{
			case SkillTarget.Self:
				command = new BattleCommand(actor, actor, SelectedAction);
				AudioManager.Instance.PlaySFX("SYS_select", volume: 0.9f);
				break;
			case SkillTarget.Ally:
			case SkillTarget.AllyNotSelf:
			case SkillTarget.DeadAlly:
				command = new BattleCommand(actor,
					CurrentParty.First(x => x.Position == CurrentPartyMemberTarget).Actor, SelectedAction);
				AudioManager.Instance.PlaySFX("SYS_select", volume: 0.9f);
				break;
			case SkillTarget.Enemy:
				command = new BattleCommand(actor,
					Enemies[CurrentEnemyTarget].Actor, SelectedAction);
				AudioManager.Instance.PlaySFX("SYS_select", volume: 0.9f);
				break;
			case SkillTarget.AllyOrEnemy:
				if (CurrentEnemyTarget > -1)
					command = new BattleCommand(actor,
						Enemies[CurrentEnemyTarget].Actor, SelectedAction);
				else
					command = new BattleCommand(actor,
						CurrentParty.First(x => x.Position == CurrentPartyMemberTarget).Actor, SelectedAction);
				AudioManager.Instance.PlaySFX("SYS_select", volume: 0.9f);
				break;
			// select all party members for now, these will be resolved later
			case SkillTarget.AllAllies:
			case SkillTarget.AllDeadAllies:
				command = new BattleCommand(actor,
					GetAllPartyMembers(), SelectedAction);
				break;
			case SkillTarget.AllEnemies:
				command = new BattleCommand(actor, GetAliveEnemies(), SelectedAction);
				break;
			case SkillTarget.Everybody:
				command = new BattleCommand(actor, [.. GetAlivePartyMembers(), .. GetAliveEnemies()], SelectedAction);
				break;
			case SkillTarget.XRandomEnemies:
				command = new BattleCommand(actor,
					PickRandomAliveEnemies(SelectedAction is Skill randomSkill ? randomSkill.RandomTargetCount : 1), SelectedAction);
				break;
			default:
				GD.PrintErr("Unhandled SelectTarget case: " + SelectedAction.Target);
				break;
		}

		if (CurrentEnemyTarget > -1)
			Enemies[CurrentEnemyTarget].ShowInfoBox(false);
		CurrentEnemyTarget = -1;
		CurrentPartyMemberTarget = -1;
		SelectedAction = null;
		PartyMember member = CurrentParty[CurrentPartyMember].Actor;
		if (command?.Action is Skill { InstantCast: true })
		{
			RaiseGuarded(CommandSelected, new CommandEventArgs(member, command, CommandCount(member)), "CommandSelected");
			StartInstantCast(member, command);
			return;
		}
		if (command != null)
		{
			AddPlayerCommand(actor, command);
			RaiseGuarded(CommandSelected, new CommandEventArgs(member, command, CommandCount(member) - 1), "CommandSelected");
		}
		AdvanceInput(actor);
	}

	private void StartInstantCast(PartyMember caster, BattleCommand command)
	{
		InstantCasting = true;
		InstantCaster = caster;
		PendingInstant = command;
		InstantForcedStart = ForcedCommands.Count;
		InstantPriorityStart = PriorityActors.Count;
		HideFollowupBeforeInstant = ForceHideFollowup;
		ForceHideFollowup = false;
		if (command.Action is Skill { InstantCastUsesAction: true })
			caster.RemainingActions--;
		BattleLogManager.Instance.ClearBattleLog();
		MenuManager.Instance.ShowMenu(MenuState.None);
		SetPhase(BattlePhase.PreCommand);
	}

	private BattleCommand NextInstantCommand()
	{
		if (PendingInstant != null)
		{
			BattleCommand instant = PendingInstant;
			PendingInstant = null;
			return instant;
		}
		return TakeForcedCommand(InstantForcedStart) ?? TakePendingFollowup();
	}

	private void EndInstantCast()
	{
		PartyMember caster = InstantCaster;
		if (PriorityActors.Count > InstantPriorityStart)
			PriorityActors.RemoveRange(InstantPriorityStart, PriorityActors.Count - InstantPriorityStart);
		ForceHideFollowup = HideFollowupBeforeInstant;
		ClearInstantCast();
		CurrentCommand = null;
		foreach (PartyMemberComponent member in CurrentParty)
		{
			while (CommandCount(member.Actor) > member.Actor.RemainingActions)
				RemoveLastPlayerCommand(member.Actor);
		}
		CurrentPartyMember = CurrentParty.FindIndex(x => x.Actor == caster);
		AdvanceInput(caster);
	}

	private void ClearInstantCast()
	{
		InstantCasting = false;
		PendingInstant = null;
		InstantCaster = null;
		HideFollowupBeforeInstant = false;
	}

	private int CommandCount(Actor actor)
	{
		return PlayerCommands.TryGetValue(actor, out List<BattleCommand> commands) ? commands.Count : 0;
	}

	private static bool CanInput(Actor actor)
	{
		return !actor.IsToast && !actor.Stunned && actor.RemainingActions > 0;
	}

	private bool NeedsInput(Actor actor)
	{
		return CanInput(actor) && CommandCount(actor) < actor.RemainingActions;
	}

	private void AddPlayerCommand(Actor actor, BattleCommand command)
	{
		if (!PlayerCommands.TryGetValue(actor, out List<BattleCommand> commands))
			PlayerCommands[actor] = commands = [];
		commands.Add(command);
	}

	private void AdvanceInput(Actor actor)
	{
		if (CommandCount(actor) >= actor.RemainingActions)
			CurrentPartyMember++;
		if (CurrentPartyMember >= CurrentParty.Count)
		{
			BattleLogManager.Instance.ClearBattleLog();
			MenuManager.Instance.ShowMenu(MenuState.None);
			SetPhase(BattlePhase.PreCommand);
		}
		else
		{
			MenuManager.Instance.ShowMenu(MenuState.Battle);
			SetPhase(BattlePhase.PlayerCommand);
		}
	}

	private void BackFromPlayerCommand()
	{
		if (CommandCount(CurrentParty[CurrentPartyMember].Actor) == 0)
		{
			do
			{
				CurrentPartyMember--;
				if (CurrentPartyMember < 0)
				{
					AudioManager.Instance.PlaySFX("sys_cancel", volume: 0.9f);
					MenuManager.Instance.ShowMenu(MenuState.Party, true);
					SetPhase(BattlePhase.FightRun);
					return;
				}
			} while (!CanInput(CurrentParty[CurrentPartyMember].Actor));
		}

		RemoveLastPlayerCommand(CurrentParty[CurrentPartyMember].Actor);
		AudioManager.Instance.PlaySFX("sys_cancel", volume: 0.9f);
		MenuManager.Instance.ShowMenu(MenuState.Battle);
		SetPhase(BattlePhase.PlayerCommand);
	}

	private void RemoveLastPlayerCommand(PartyMember member)
	{
		if (!PlayerCommands.TryGetValue(member, out List<BattleCommand> commands) || commands.Count == 0)
			return;
		BattleCommand last = commands[^1];
		commands.RemoveAt(commands.Count - 1);
		RefundItem(last);
		RaiseGuarded(CommandCanceled, new CommandEventArgs(member, last, commands.Count), "CommandCanceled");
	}

	private void DropRemainingCommands(Actor actor)
	{
		if (!PlayerCommands.TryGetValue(actor, out List<BattleCommand> commands))
			return;
		foreach (BattleCommand command in commands)
			RefundItem(command);
		commands.Clear();
	}

	private void RefundItem(BattleCommand command)
	{
		if (command.Action is Item item && !Items.TryAdd(item.Id, 1))
			Items[item.Id]++;
	}

	private async void HandleCommandExecute()
	{
		BattleCommand currentAction = CurrentCommand;
		if (currentAction.Actor is Enemy acting)
			acting.Component?.EndHurt();
		ForcedCountAtCommandStart = ForcedCommands.Count;
		CommandTargets = [];
		foreach (PartyMemberComponent member in CurrentParty)
			member.Actor.DamageTakenThisAction = 0;
		foreach (EnemyComponent enemy in Enemies)
			enemy.Actor.DamageTakenThisAction = 0;

		if (currentAction.Action is EmptyAction)
		{
			GD.PushWarning("HandleCommandExecute received an EmptyAction from " + currentAction.Actor.Name + ". This is a problem!");
		}

		BattleLogManager.Instance.ClearBattleLog();
		GameManager.Instance.FadeOutBattlebackGrayscale();
		if (SettingsMenuManager.Instance.LogDebug)
			GD.Print("Processing action " + currentAction.Action.Name);
		List<Actor> resolvedTargets = [];
		bool noTarget = false;
		currentAction.Targets = currentAction.Targets?.Select(ResolveTransformed).ToList();
		if (currentAction.Targets is { Count: > 0 }
		    && (currentAction.Action.Target == SkillTarget.Enemy
		        || (currentAction.Action.Target == SkillTarget.AllyOrEnemy && currentAction.Targets[0] is PartyMember))
		    && currentAction.Actor.StatModifiers.TryGetValue("Charm", out StatModifier charm)
		    && charm is CharmStatModifier { CharmedBy: { } charmer } && currentAction.Actor is Enemy)
			currentAction.Targets = [charmer, .. currentAction.Targets.Skip(1)];
		ApplyObserveLock(currentAction);
		switch (currentAction.Action.Target)
		{
			case SkillTarget.AllAllies:
				resolvedTargets.AddRange(currentAction.Actor is Enemy
					? GetAliveEnemies()
					: GetAlivePartyMembers());
				break;
			case SkillTarget.AllEnemies:
				resolvedTargets.AddRange(currentAction.Actor is Enemy
					? GetAlivePartyMembers()
					: GetAliveEnemies());
				break;
			case SkillTarget.Everybody:
				if (currentAction.Actor is Enemy)
				{
					resolvedTargets.AddRange(GetAliveEnemies());
					resolvedTargets.AddRange(GetAlivePartyMembers());
				}
				else
				{
					resolvedTargets.AddRange(GetAlivePartyMembers());
					resolvedTargets.AddRange(GetAliveEnemies());
				}
				break;
			case SkillTarget.XRandomEnemies:
				foreach (Actor target in currentAction.Targets)
				{
					if (IsInvalidTarget(target))
					{
						Actor newTarget = target is Enemy ? GetRandomAliveEnemy() : GetRandomAlivePartyMember();
						if (newTarget == null)
						{
							noTarget = true;
							break;
						}
						resolvedTargets.Add(newTarget);
					}
					else
					{
						resolvedTargets.Add(target);
					}
				}

				break;
			case SkillTarget.Ally:
			case SkillTarget.AllyNotSelf:
			case SkillTarget.Enemy:
			case SkillTarget.AllyOrEnemy:
				// in vanilla, automatic retargeting will target the first valid actor in the troop, not a random one
				if (IsInvalidTarget(currentAction.Targets[0]))
				{
					Actor replacement = currentAction.Targets[0] is Enemy
						? GetAliveEnemies().FirstOrDefault()
						: GetAlivePartyMembers().FirstOrDefault();
					if (replacement == null)
						noTarget = true;
					else
						resolvedTargets.Add(replacement);
				}
				else
					resolvedTargets.Add(currentAction.Targets[0]);
				break;
			case SkillTarget.DeadAlly:
				if (!currentAction.Targets[0].IsToast)
				{
					Actor newTarget = currentAction.Targets[0] is Enemy
						? null
						: GetRandomAlivePartyMember();
					if (newTarget == null)
						noTarget = true;
					else
						resolvedTargets.Add(newTarget);
				}
				else
					resolvedTargets.Add(currentAction.Targets[0]);

				break;
			case SkillTarget.AllDeadAllies:
				List<PartyMember> deadAllies = GetDeadPartyMembers();
				if (currentAction.Actor is Enemy || (deadAllies.Count == 0 && currentAction.Action is not Item))
					noTarget = true;
				else if (deadAllies.Count > 0)
					resolvedTargets.AddRange(deadAllies);
				else
					// if nobody is toast, pass everybody so items like jam packets can still run the "it had no effect" logic
					resolvedTargets.AddRange(GetAllPartyMembers());
				break;
			default:
				resolvedTargets.AddRange(currentAction.Targets);
				break;
		}

		if (currentAction.Actor is Enemy && CurrentParty.Count == 0
		    && currentAction.Action.Target is SkillTarget.AllEnemies or SkillTarget.XRandomEnemies)
			noTarget = true;

		if (!noTarget && (currentAction.Action.Target == SkillTarget.Enemy
		        || (currentAction.Action.Target == SkillTarget.AllyOrEnemy && currentAction.Actor is Enemy))
		    && resolvedTargets.Count == 1)
			resolvedTargets[0] = ResolveTauntTarget(currentAction.Actor, resolvedTargets[0]);

		if (currentAction.Action is Skill skill)
		{
			if (!currentAction.Forced && RefuseSkill(currentAction, skill))
			{
				if (currentAction.Actor is Enemy && skill.InstantCast && !skill.InstantCastUsesAction)
					currentAction.Actor.RemainingActions--;
				return;
			}
			RunModifierHooks(currentAction.Actor, "OnActionStarted", modifier => modifier.OnActionStarted(currentAction));
			PaySkillCosts(currentAction.Actor, skill);

			if (noTarget)
			{
				EndCommandWithoutTarget(currentAction);
				return;
			}

			if (currentAction.Actor is PartyMember && skill.ShowFollowups)
			{
				if (ForceHideFollowup)
				{
					ForceHideFollowup = false;
				}
				else
				{
					PartyMemberComponent component = ((PartyMember)currentAction.Actor).Component;
					if (component.HasFollowup && component.FollowupSet != null)
					{
						bool afraid = currentAction.Actor.CurrentEmotion.BlocksActions;
						HashSet<InputDirection> disabledDirections = [];
						foreach (var entry in component.FollowupSet.Entries)
						{
							// each bubble already grays itself on energy via its own cost
							if (afraid || !IsFollowupEntryUsable(component, entry.Value, includeEnergy: false))
								disabledDirections.Add(FollowupSets.DirectionFor(entry.Key, component.Position));
						}

						component.FadeInFollowups(disabledDirections);
						FollowupActive = !afraid;
					}
				}
			}
		}
		else
			RunModifierHooks(currentAction.Actor, "OnActionStarted", modifier => modifier.OnActionStarted(currentAction));

		if (noTarget)
		{
			EndCommandWithoutTarget(currentAction);
			return;
		}

		if (resolvedTargets.Count > 0 && resolvedTargets[^1] != null)
		{
			switch (currentAction.Action.LastTargetRecord)
			{
				case LastTargetRecord.Target:
					RecordLastTarget(currentAction.Actor, resolvedTargets[^1]);
					break;
				case LastTargetRecord.User:
					RecordLastTarget(currentAction.Actor, currentAction.Actor);
					break;
			}
		}

		CommandTargets = resolvedTargets;
		// VANILLA BUG: these follow-ups never release the party members they target, causing them to unintentionally be come immortal until they are targeted again
		if (currentAction.Action is Skill marking && SettingsMenuManager.Instance.FollowupImmortalityBug)
			MarkFollowupImmortal(marking, resolvedTargets);
		ActionEventArgs actionArgs = new(currentAction.Actor, currentAction.Action, resolvedTargets);
		RaiseGuarded(ActionStarted, actionArgs, "ActionStarted");

		BeginTiersFromFirstTarget(currentAction.Action, resolvedTargets);
		ActionElementUser = currentAction.Actor;
		ActionElement = (currentAction.Action as Skill)?.Element;
		if (currentAction.Action.Setup != null)
			await RunGuarded(() => currentAction.Action.Setup(currentAction.Actor, resolvedTargets),
				$"setup of {currentAction.Action.Name} used by {currentAction.Actor.Name}");

		// RPGMaker clears the user's and each target's action result when the action applies,
		// so modifiers removed before this point stop blocking re-adds. a setup phase runs before this on purpose
		// to recreate the "bug" of attempting to apply a state before results are cleared
		ResolveKeptBattler(currentAction.Actor).ClearResult();
		foreach (Actor resolved in resolvedTargets)
			ResolveKeptBattler(resolved).ClearResult();

		ActionForcedCrit = false;
		InActionEffect = true;
		await RunGuarded(() => currentAction.Action.Effect(currentAction.Actor, resolvedTargets),
			$"effect of {currentAction.Action.Name} used by {currentAction.Actor.Name}");
		InActionEffect = false;
		if (currentAction.Action is Skill { AfterUse: { } afterUse } && currentAction.Actor is PartyMember afterUser)
			await RunGuarded(() => afterUse(afterUser), $"after use of {currentAction.Action.Name} used by {afterUser.Name}");
		AnimationManager.Instance.Camera.StartZoom(1f, 30);
		AnimationManager.Instance.Camera.ResetCamera(30);
		ActionForcedCrit = false;
		ActionElementUser = null;
		ActionElement = null;
		EndTiersFromFirstTarget();

		Actor ender = ResolveKeptBattler(currentAction.Actor);
		RunModifierHooks(ender, "OnActionEnded", modifier => modifier.OnActionEnded(currentAction));
		RaiseGuarded(ActionEnded, actionArgs, "ActionEnded");

		if (BattleLogManager.Instance.IsProcessingMessage)
			SetPhase(BattlePhase.WaitForBattleLog);
		else
			SetPhase(BattlePhase.PostCommand);
	}

	private bool RefuseSkill(BattleCommand command, Skill skill)
	{
		SkillUseFailure failure = command.Actor.GetUseFailure(skill);
		if (failure == SkillUseFailure.None)
			return false;
		string name = command.Actor.Name.ToUpper();
		switch (failure)
		{
			case SkillUseFailure.Requirement or SkillUseFailure.UseDisallowed:
				if (command.Actor.CurrentEmotion.BlocksActions)
					BattleLogManager.Instance.QueueMessage(name + " is too AFRAID to move!");
				else if (skill.RequirementFailureMessage != null)
					BattleLogManager.Instance.QueueMessage(command.Actor, skill.RequirementFailureMessage);
				if (BattleLogManager.Instance.IsProcessingMessage)
					SetPhase(BattlePhase.WaitForBattleLog);
				else
					SetPhase(BattlePhase.PostCommand);
				return true;
			case SkillUseFailure.Cooldown:
				BattleLogManager.Instance.QueueMessage(name + " can't use that yet!");
				break;
			case SkillUseFailure.Juice:
				BattleLogManager.Instance.QueueMessage(name + " does not have enough JUICE!");
				break;
			case SkillUseFailure.HP:
				BattleLogManager.Instance.QueueMessage(name + " does not have enough HP!");
				break;
			case SkillUseFailure.Energy:
				BattleLogManager.Instance.QueueMessage(name + " does not have enough ENERGY!");
				break;
		}
		SetPhase(BattlePhase.WaitForBattleLog);
		return true;
	}

	private void PaySkillCosts(Actor actor, Skill skill)
	{
		int juice = skill.Cost(actor);
		if (juice > 0)
			actor.CurrentJuice = Math.Max(0, actor.CurrentJuice - juice);
		int hp = skill.HPCost(actor);
		if (hp > 0)
			actor.CurrentHP = Math.Max(0, actor.CurrentHP - hp);
		int energy = actor is PartyMember ? skill.EnergyCost(actor) : 0;
		if (energy > 0)
			Energy = Math.Max(0, Energy - energy);
		actor.StartSkillCooldown(skill);
	}

	private void ApplyObserveLock(BattleCommand command)
	{
		if (command.Actor is not Enemy || command.Targets is not { Count: > 0 }
		    || !command.Actor.StatModifiers.TryGetValue("ObserveIgnoreTaunt", out StatModifier lockModifier)
		    || lockModifier is not ObserveStatModifier { ObservedBy: { } observer })
			return;
		if (command.Action.Target != SkillTarget.Enemy
		    && !(command.Action.Target == SkillTarget.AllyOrEnemy && command.Targets[0] is PartyMember))
			return;
		PartyMember slotOne = GetPartyMemberAtPosition(1);
		PartyMember slotTwo = GetPartyMemberAtPosition(2);
		// VANILLA BUG: the base game checks KEL's slot here, though its variable is named HERO
		if ((slotOne != null && slotOne.HasStatModifier("AubreyCounter"))
		    || (slotTwo != null && (slotTwo.HasStatModifier("Taunt") || slotTwo.HasStatModifier("Charm"))))
			return;
		command.Targets = [observer, .. command.Targets.Skip(1)];
	}

	private void EndCommandWithoutTarget(BattleCommand command)
	{
		Actor ender = ResolveKeptBattler(command.Actor);
		RunModifierHooks(ender, "OnActionEnded", modifier => modifier.OnActionEnded(command));
		BattleLogManager.Instance.QueueMessage(command.Actor.Name.ToUpper() + "'s skill did nothing.");
		SetPhase(BattlePhase.WaitForBattleLog);
	}

	private Actor ResolveTauntTarget(Actor user, Actor target)
	{
		if (target == null || (user is Enemy) == (target is Enemy)
		    || user.HasStatModifier("Charm") || user.HasStatModifier("ObserveIgnoreTaunt"))
			return target;
		List<Actor> taunting = target is Enemy
			? GetAliveEnemies().Where(x => x.HasStatModifier("Taunt")).Cast<Actor>().ToList()
			: GetAlivePartyMembers().Where(x => x.HasStatModifier("Taunt")).Cast<Actor>().ToList();
		if (taunting.Count == 0 || taunting.Contains(target))
			return target;
		return taunting[GameManager.Instance.Random.RandiRange(0, taunting.Count - 1)];
	}

	private void UpdateEnergyBarVisibility(bool onlyReveal = false)
	{
		EnergyBar.Visible = CurrentPreset.EnergyBarVisibility switch
		{
			EnergyBarVisibility.Always => true,
			EnergyBarVisibility.Never => false,
			_ => (onlyReveal && EnergyBar.Visible) || CurrentParty.Any(x => x.HasFollowup || x.Actor.Skills.Values.Any(skill => skill.EnergyCost(x.Actor) > 0))
		};
	}

	private bool HandleFollowup(InputDirection direction)
	{
		if (!FollowupActive || ForceHideFollowup || FollowupSelected)
			return false;

		PartyMemberComponent current = ((PartyMember)CurrentCommand.Actor).Component;
		FollowupInput? role = FollowupSets.InputFor(direction, current.Position);
		if (role == null || current.FollowupSet == null ||
		    !current.FollowupSet.Entries.TryGetValue(role.Value, out FollowupEntry pair))
			return false;

		if (!IsFollowupEntryUsable(current, pair, includeEnergy: true))
			return false;

		string name = FollowupSets.SkillNameFor(pair, current.FollowupSet, FollowupTier);

		if (!Database.TryGetSkill(name, out Skill skill))
			return false;

		// in base game, followups go after any other forced actions
		BattleCommand command = skill.Target switch
		{
			SkillTarget.AllEnemies => new BattleCommand(current.Actor, GetAliveEnemies(), skill),
			SkillTarget.XRandomEnemies when GetAliveEnemies().Count > 0
				=> new BattleCommand(current.Actor, PickRandomAliveEnemies(skill.RandomTargetCount), skill),
			SkillTarget.Enemy when GetEnemyTargetOrFirst(current.Actor.LastTargetIndex) is Enemy enemy
				=> new BattleCommand(current.Actor, enemy, skill),
			SkillTarget.Ally when GetPartyMemberTargetOrFirst(current.Actor.LastTargetIndex) is PartyMember member
				=> new BattleCommand(current.Actor, member, skill),
			SkillTarget.Self => new BattleCommand(current.Actor, current.Actor, skill),
			_ => new BattleCommand(current.Actor, CurrentCommand.Targets, skill)
		};
		PendingFollowup = new PendingFollowupData(command, current, pair);

		// prevent followup bubbles from showing again if the followup itself is an attack
		if (skill.ShowFollowups)
			ForceHideFollowup = true;

		return true;
	}

	/// <summary>
	/// Zooms the battlefield in or out over a number of frames.
	/// </summary>
	/// <remarks>
	/// <paramref name="frames"/> are 60 fps game frames.
	/// The zoom and the offset from <see cref="SetCameraOffset(float, float)"/> reset at the end of every action.
	/// The battle log, party cards and dialogue box stay as they are.
	/// </remarks>
	/// <param name="scale">The zoom to reach, where 1 is normal size.</param>
	/// <param name="frames">How many frames the zoom takes.</param>
	public void ZoomCamera(float scale, int frames = 30)
	{
		if (scale <= 0f)
		{
			GD.PushError($"ZoomCamera needs a scale above 0, got {scale}.");
			return;
		}
		AnimationManager.Instance.Camera.StartZoom(scale, Math.Max(frames, 1));
	}

	/// <summary>
	/// Moves the point the camera looks at, away from the center of the screen.
	/// </summary>
	/// <remarks>
	/// Left and up are negative. The offset only shows while the battlefield is zoomed in, and it resets at the end of every action along with the zoom.
	/// Spawning or moving enemies while the field is zoomed isn't supported.
	/// </remarks>
	/// <param name="x">The horizontal offset in pixels. Negative is left.</param>
	/// <param name="y">The vertical offset in pixels. Negative is up.</param>
	public void SetCameraOffset(float x, float y)
	{
		AnimationManager.Instance.Camera.SetOffset(x, y);
	}

	/// <summary>
	/// Zooms the battlefield back to normal size.
	/// </summary>
	/// <remarks>
	/// <paramref name="frames"/> are 60 fps game frames. The camera offset from <see cref="SetCameraOffset(float, float)"/> stays until the action ends, when the zoom and the offset both reset.
	/// </remarks>
	/// <param name="frames">How many frames the reset takes.</param>
	public void ResetCameraZoom(int frames = 30)
	{
		frames = Math.Max(frames, 1);
		AnimationManager.Instance.Camera.StartZoom(1f, frames);
	}

	/// <summary>
	/// Forces a skill command to be executed after the current one.
	/// </summary>
	/// <remarks>
	/// Also clears the currently acting battler's action result, if any.
	/// A forced command skips every usability check: the skill's requirements (including AFRAID), a disallowed use, the cooldown, and whether the actor can pay the JUICE, HP and Energy costs.
	/// It still pays those costs, down to 0, so an HP cost can knock the user out. It also starts the skill's cooldown, but doesn't use up one of the actor's actions (see <see cref="Actor.RemainingActions"/>).
	/// It is dropped if the actor is toast by the time it runs, or if no valid target is left, which still pays its costs and starts its cooldown.
	/// </remarks>
	/// <param name="self">The actor that the command is being forced upon.</param>
	/// <param name="target">The target of the command.</param>
	/// <param name="skill">The skill that is being forced.</param>
	public void ForceCommand(Actor self, Actor target, Skill skill)
	{
		ForceCommand(self, [target], skill);
	}

	/// <summary>
	/// Forces a skill command to be executed after the current one.
	/// </summary>
	/// <remarks>
	/// Also clears the currently acting battler's action result, if any.
	/// A forced command skips every usability check: the skill's requirements (including AFRAID), a disallowed use, the cooldown, and whether the actor can pay the JUICE, HP and Energy costs.
	/// It still pays those costs, down to 0, so an HP cost can knock the user out. It also starts the skill's cooldown, but doesn't use up one of the actor's actions (see <see cref="Actor.RemainingActions"/>).
	/// It is dropped if the actor is toast by the time it runs, or if no valid target is left, which still pays its costs and starts its cooldown.
	/// </remarks>
	/// <param name="self">The actor that the command is being forced upon.</param>
	/// <param name="targets">The targets of the command.</param>
	/// <param name="skill">The skill that is being forced.</param>
	public void ForceCommand(Actor self, IReadOnlyList<Actor> targets, Skill skill)
	{
		ResolveKeptBattler(CurrentCommand?.Actor)?.ClearResult();
		EnqueueForcedCommand(self, targets, skill);
	}

	/// <summary>
	/// Forces a skill command like <see cref="ForceCommand(Actor, Actor, Skill)"/>, but first clears every battler's action result,
	/// like YEP's <c>BattleManager.queueForceAction</c>, unless <paramref name="clearResults"/> is false.
	/// </summary>
	/// <remarks>
	/// A forced command skips every usability check: the skill's requirements (including AFRAID), a disallowed use, the cooldown, and whether the actor can pay the JUICE, HP and Energy costs.
	/// It still pays those costs, down to 0, so an HP cost can knock the user out. It also starts the skill's cooldown, but doesn't use up one of the actor's actions (see <see cref="Actor.RemainingActions"/>).
	/// It is dropped if the actor is toast by the time it runs, or if no valid target is left, which still pays its costs and starts its cooldown.
	/// </remarks>
	/// <param name="self">The actor that the command is being forced upon.</param>
	/// <param name="target">The target of the command.</param>
	/// <param name="skill">The skill that is being forced.</param>
	/// <param name="clearResults">Whether every battler's action result is cleared first.</param>
	public void QueueForceCommand(Actor self, Actor target, Skill skill, bool clearResults = true)
	{
		QueueForceCommand(self, [target], skill, clearResults);
	}

	/// <summary>
	/// Forces a skill command like <see cref="ForceCommand(Actor, IReadOnlyList{Actor}, Skill)"/>, but first clears every battler's action result,
	/// like YEP's <c>BattleManager.queueForceAction</c>, unless <paramref name="clearResults"/> is false.
	/// </summary>
	/// <remarks>
	/// A forced command skips every usability check: the skill's requirements (including AFRAID), a disallowed use, the cooldown, and whether the actor can pay the JUICE, HP and Energy costs.
	/// It still pays those costs, down to 0, so an HP cost can knock the user out. It also starts the skill's cooldown, but doesn't use up one of the actor's actions (see <see cref="Actor.RemainingActions"/>).
	/// It is dropped if the actor is toast by the time it runs, or if no valid target is left, which still pays its costs and starts its cooldown.
	/// </remarks>
	/// <param name="self">The actor that the command is being forced upon.</param>
	/// <param name="targets">The targets of the command.</param>
	/// <param name="skill">The skill that is being forced.</param>
	/// <param name="clearResults">Whether every battler's action result is cleared first.</param>
	public void QueueForceCommand(Actor self, IReadOnlyList<Actor> targets, Skill skill, bool clearResults = true)
	{
		if (clearResults)
		{
			foreach (PartyMemberComponent member in CurrentParty)
				member.Actor.ClearResult();
			foreach (EnemyComponent enemy in Enemies)
				enemy.Actor.ClearResult();
		}
		EnqueueForcedCommand(self, targets, skill);
	}

	private void EnqueueForcedCommand(Actor self, IReadOnlyList<Actor> targets, Skill skill)
	{
		if (self is PartyMember && skill.ShowFollowups)
			// if the forced skill is an attack, hide the followup bubbles
			ForceHideFollowup = true;
		// forced commands execute in the order they were queued
		ForcedCommands.Add(new BattleCommand(self, targets, skill) { Forced = true });
		// if this actor hasn't had their normal turn, queue them for a priority turn after forced commands
		// mimics base game behavior
		if (!ActedThisTurn.Contains(self) && !PriorityActors.Contains(self))
			PriorityActors.Add(self);
	}

	internal bool HasForcedCommandsSinceCommandStart => ForcedCommands.Count > ForcedCountAtCommandStart;

	internal void DropForcedCommandsSinceCommandStart()
	{
		while (ForcedCommands.Count > ForcedCountAtCommandStart)
		{
			BattleCommand dropped = ForcedCommands[^1];
			ForcedCommands.RemoveAt(ForcedCommands.Count - 1);
			if (dropped.Actor is PartyMember && dropped.Action is Skill droppedSkill && droppedSkill.ShowFollowups)
				ForceHideFollowup = false;
		}
	}

	private void ProcessFollowupSuccess(InputDirection direction)
	{
		FollowupSelected = true;
		AudioManager.Instance.PlaySFX("Skill2", 1f, 0.8f);
		((PartyMember)CurrentCommand.Actor).Component.FadeOutFollowupsExcept(direction);
	}
	
	private bool IsFollowupEntryUsable(PartyMemberComponent user, FollowupEntry entry, bool includeEnergy)
	{
		int position = entry.TargetPosition == FollowupEntry.User ? user.Position : entry.TargetPosition;
		PartyMemberComponent target = CurrentParty.FirstOrDefault(x => x.Position == position);
		if (target == null || target.Actor.IsToast)
			return false;

		bool anyParty = entry.IsReleaseEnergy && SettingsMenuManager.Instance.ReleaseEnergyAnyParty;
		if (!anyParty && CurrentParty.Count < entry.MinPartySize)
			return false;
		if (entry.RequiresAllAlive && CurrentParty.Any(x => x.Actor.IsToast))
			return false;
		if (includeEnergy && Energy < entry.EnergyCost)
			return false;
		if (user.FollowupSet != null
		    && Database.TryGetSkill(FollowupSets.SkillNameFor(entry, user.FollowupSet, FollowupTier), out Skill skill)
		    && user.Actor.GetFollowupUseFailure(skill) != SkillUseFailure.None)
			return false;

		return entry.Requirement == null || entry.Requirement(user.Actor);
	}

	private bool IsFollowupValid(PendingFollowupData followup)
	{
		if (IsInvalidTarget(followup.Command.Actor) || followup.Command.Actor.Stunned
		    || followup.Command.Actor.CurrentEmotion.BlocksActions)
			return false;

		return IsFollowupEntryUsable(followup.User, followup.Entry, includeEnergy: true);
	}

	private async void EndOfTurn()
	{
		if (!ProcessedEndOfTurn)
		{
			// tick down stat turn timers
			// vanilla omori bug: stats decrease before of end of turn enemy skills
			// vanilla clears each result before turn-end states expire, so those expiries stay recorded
			foreach (PartyMemberComponent x in CurrentParty.ToList())
			{
				x.Actor.ClearResult();
				x.Actor.DecreaseStatTurnCounter();
				RunEndOfTurnModifierHooks(x.Actor);
				x.Actor.TickSkillCooldowns();
				x.UpdateStateIcons();
			}
			foreach (EnemyComponent x in Enemies.ToList())
			{
				if (!Enemies.Contains(x))
					continue;
				if (!IsOut(x.Actor))
				{
					x.Actor.ClearResult();
					x.Actor.DecreaseStatTurnCounter();
					RunEndOfTurnModifierHooks(x.Actor);
				}
				x.Actor.TickSkillCooldowns();
			}

			// in vanilla, a reinforcement added by a TURN END page is not in the action order until next turn,
			// so mid-turn reinforcements are picked up by getNextSubject and act at once (unless stunned)
			InEndOfTurnHooks = true;
			foreach (EnemyComponent enemy in Enemies.ToList())
			{
				if (IsOut(enemy.Actor) || !Enemies.Contains(enemy))
					continue;
				await RunGuarded(() => enemy.Actor.ProcessEndOfTurn(), $"{enemy.Actor.Name}.ProcessEndOfTurn");
			}
			if (!AbortRequested && Energy == 10 && StorySwitches.BlackSpaceWorld
			    && GetSunnyStandIn() is { IsToast: false } standIn && standIn.IsEmotionValid("stressed"))
				await RunGuarded(() => SunnyRegistry.ReleaseStress(standIn), "Release Stress");
			await ResolveEnemyDeaths();
			await ConvertDeadPartyMembers();
			InEndOfTurnHooks = false;

			RaiseGuarded(TurnEnded, "TurnEnded");
			if (ForcedCommands.Count > 0)
				MarkEveryoneActed();
			ProcessedEndOfTurn = true;
		}
		
		if (RestartQueued)
		{
			Reset();
			ReloadPreset();
			return;
		}

		if (DyingEnemies.Count > 0)
		{
			SetPhase(BattlePhase.EnemyDying);
			return;
		}

		// if any forced commands or priority actors were added during ProcessEndOfTurn, run those still
		if (!AbortRequested && (ForcedCommands.Count > 0 ||
		    (!BattleStartForcesOnly && PriorityActors.Any(a => !ActedThisTurn.Contains(a) && !IsInvalidTarget(a)))))
		{
			SetPhase(BattlePhase.PreCommand);
			return;
		}

		CheckBattleOver();
		if (Phase == BattlePhase.BattleOver)
			return;

		ProcessedStartOfTurn = false;
		SetPhase(BattlePhase.FightRun);
	}

	internal void OnBattleLogFinished()
	{
		if (Phase == BattlePhase.WaitForBattleLog)
			SetPhase(BattlePhase.PostCommand);
	}

	private void HandleEnemyDying()
	{
		Tween tween = CreateTween();
		tween.TweenInterval(0.75f);
		// we need to call a standalone tween property here to make the above delay work
		// otherwise, all the falling tweens will run parallel to the interval, essentially defeating the purpose
		tween.TweenProperty(DyingEnemies[0], "position", new Vector2(DyingEnemies[0].Position.X, 600f), 0.50f);
		foreach (Node2D enemy in DyingEnemies.Skip(1))
		{
			tween.Parallel().TweenProperty(enemy, "position", new Vector2(enemy.Position.X, 600f), 0.50f);
		}

		tween.TweenCallback(Callable.From(EnemiesDoneDying));
		FallTween = tween;
	}

	private void EnemiesDoneDying()
	{
		DyingEnemies.ForEach(x => x.Visible = false);
		DyingEnemies.Clear();
		FallTween = null;
		SetPhase(InstantCasting || ProcessedStartOfCommands ? BattlePhase.PreCommand : BattlePhase.FightRun);
	}

	// restores an enemy's on-screen state when it is revived after falling (or while falling)
	internal void OnEnemyRevived(EnemyComponent enemy)
	{
		Node2D parent = enemy.GetParent<Node2D>();
		bool wasFalling = DyingEnemies.Remove(parent);
		if (wasFalling && Phase == BattlePhase.EnemyDying && FallTween != null && FallTween.IsValid())
		{
			// if an enemy was revived mid-fall, the best we can do is just skip ahead
			// this is a rare case but still worth handling
			FallTween.Kill();
			EnemiesDoneDying();
		}
		parent.Visible = true;
		parent.GlobalPosition = enemy.Actor.CenterPoint;
	}

	internal void RequestAbort() => AbortRequested = true;

	/// <summary>
	/// Runs a check to see if the battle is over.
	/// </summary>
	public async void CheckBattleOver()
	{
		if (AbortRequested)
		{
			SetPhase(BattlePhase.BattleOver);
			InEndOfBattle = true;
			await RunEndOfBattleHooks(BattleOutcome.Aborted);
			if (StopEndOfBattleForRestart())
				return;
			if (GameType is GameModeType.BossRush)
			{
				CurrentStage++;
				if (CurrentStage < Stages.Count)
				{
					await AdvanceBossRushStage(PlayingTrack(), null);
					return;
				}
			}
			InEndOfBattle = false;
			ShowEndOfBattleOptions();
			return;
		}

		PartyMemberComponent omori =
			CurrentParty.FirstOrDefault(x => x.Actor is Omori omori && omori.IsToast);
		// if any omori is toast, the battle is over
		// this may change in the future
		if (!AllowsEmptyParty && (CurrentParty.All(x => x.Actor.CurrentHP == 0 && !x.Actor.FollowupImmortal) 
		                          || omori != null || (ToastlessMode && CurrentParty.Any(x => x.Actor.IsToast))))
		{
			if (DeathBeatDue())
			{
				await RunDeathBeat();
				return;
			}
			SetPhase(BattlePhase.BattleOver);
			InEndOfBattle = true;
			await EndOfBattle(false);
			if (StopEndOfBattleForRestart())
				return;
			BattleLogManager.Instance.ClearAndShowMessage(GetPartyName() + " was defeated...");
			InEndOfBattle = false;
			ShowEndOfBattleOptions();
			return;
		}
		
		if (!AllowsEmptyEnemies && Enemies.All(x => IsOut(x.Actor)))
		{
			SetPhase(BattlePhase.BattleOver);
			InEndOfBattle = true;
			await EndOfBattle(true);
			if (StopEndOfBattleForRestart())
				return;
			CurrentParty.ForEach(x =>
			{
				x.Actor.RemoveStatModifier("PlotArmor");
				// the victory animation overrides plot armor
				if (!x.Actor.IsToast)
					x.Actor.PlayAnimation("victory", EmotionAsset.Victory);
			});
			if (GameType is GameModeType.BossRush)
			{
				string playingTrack = PlayingTrack();
				float currentPosition = AudioManager.Instance.GetBGMPosition();
				AudioManager.Instance.ForcePlayBGM("xx_victory", 1f, 1f);
				BattleLogManager.Instance.ClearAndShowMessage(GetPartyName() + " was victorious!");
				CurrentStage++;
				if (CurrentStage < Stages.Count)
				{
					await Wait.Milliseconds(3000);
					if (StopEndOfBattleForRestart())
						return;
					await AdvanceBossRushStage(playingTrack, currentPosition);
					return;
				}
			}
			else
			{
				AudioManager.Instance.ForcePlayBGM("xx_victory", 1f, 1f);
				BattleLogManager.Instance.ClearAndShowMessage(GetPartyName() + " was victorious!");
			}

			InEndOfBattle = false;
			ShowEndOfBattleOptions();
		}
	}

	internal static void SetSpeed(double multiplier)
	{
		Engine.TimeScale = multiplier;
		Engine.PhysicsTicksPerSecond = (int)Math.Round(60 * multiplier);
		Engine.MaxPhysicsStepsPerFrame = Math.Max(8, (int)Math.Ceiling(8 * multiplier));
	}

	private bool AllowsEmptyParty => GameType is GameModeType.Normal && SettingsMenuManager.Instance.AllowNoParty && CurrentParty.Count == 0;

	private bool AllowsEmptyEnemies => GameType is GameModeType.Normal && SettingsMenuManager.Instance.AllowNoEnemies && Enemies.Count == 0;

	private string GetPartyName()
	{
		if (CurrentParty.Count == 1)
			return CurrentParty[0].Actor.Name.ToUpper();
		return CurrentParty.Count > 0 ? CurrentParty[0].Actor.Name.ToUpper() + "'s party" : "The party";	
	} 

	private bool NoEnemyToTarget(BattleAction action) =>
		Enemies.Count == 0 && action?.Target is SkillTarget.Enemy or SkillTarget.AllEnemies or SkillTarget.XRandomEnemies;

	private static string PlayingTrack()
	{
		return AudioManager.Instance.BGM.Playing ? AudioManager.Instance.CurrentBGM : "";
	}

	private async Task AdvanceBossRushStage(string playingTrack, float? resumePosition)
	{
		bool black = AnimationManager.Instance.OverlayOpaque;
		RunGuarded(() => ClearBossBattleState(black), "ClearBossBattleState");
		if (!black)
			await AnimationManager.Instance.WaitForTintOverlay(Colors.Black, 0.5f);
		if (StopEndOfBattleForRestart())
			return;
		AnimationManager.Instance.Camera.ResetInstant();
		SpawnHooksArmed = false;
		SummonEnemiesForStage(Stages[CurrentStage].Enemies);
		ArmBattleIntro();
		if (IntroOmoris.Count > 0)
		{
			resumePosition ??= AudioManager.Instance.GetBGMPosition();
			AudioManager.Instance.BGM.Stop();
		}
		GameManager.Instance.ForceSetBattleback(Stages[CurrentStage].Battleback);
		GameManager.Instance.BattlebackLayers.Clear();
		GameManager.Instance.SetBattlebackGrayscale(false);
		AnimationManager.Instance.ToneBelowUI = false;
		AnimationManager.Instance.DimUIOnMessage = true;
		BattleLogManager.Instance.ClearBattleLog();
		MenuManager.Instance.ClearLastSelected();
		await Wait.Milliseconds(1000);
		if (StopEndOfBattleForRestart())
			return;
		CurrentParty.ForEach(x =>
		{
			bool marked = x.Actor.FollowupImmortal;
			x.Actor.FollowupImmortal = false;
			x.Actor.HasUsedPlotArmor = false;
			x.Actor.RemoveStatModifier("ObserveSingle");
			x.Actor.RemoveStatModifier("ObserveMulti");
			x.Actor.RemoveStatModifier("RandomEmotion");
			if (Stages[CurrentStage].HealParty)
			{
				if (x.Actor.IsToast)
					x.Actor.Revive(x.Actor.CurrentStats.MaxHP);
				else
					x.Actor.CurrentHP = x.Actor.CurrentStats.MaxHP;
				x.Actor.CurrentJuice = x.Actor.CurrentStats.MaxJuice;
			}
			else if (x.Actor.CurrentHP == 0 && marked && !x.Actor.IsToast)
			{
				x.Actor.CurrentHP = 1;
			}
			else if (x.Actor.CurrentHP == 0)
			{
				x.Actor.Revive(1);
				x.Actor.SetEmotionUnrecorded("neutral");
			}

			// drop the victory override, the emotion kept underneath shows again
			x.Actor.ClearAnimation();
			if (!Stages[CurrentStage].KeepEmotion)
				x.Actor.SetEmotionUnrecorded("neutral");
			if (!Stages[CurrentStage].KeepStatusEffects)
				x.Actor.ClearStatModifiersOnRecoverAll();
			x.Actor.ClearResult();
			x.Actor.ClearSkillCooldowns();
			x.UpdateStateIcons();
		});
		RefreshPartyStatus();
		if (!Stages[CurrentStage].KeepEnergy)
			Energy = Math.Clamp(CurrentPreset.StartingEnergy, 0, 10);
		float position = resumePosition ?? AudioManager.Instance.GetBGMPosition();
		void PlayStageBGM()
		{
			AudioManager.Instance.ForcePlayBGM(Stages[CurrentStage].BGM, 0.05f,
				(float)Stages[CurrentStage].BGMPitch);
			if (playingTrack == Stages[CurrentStage].BGM)
				AudioManager.Instance.ForceSeekBGM(position);
			AudioManager.Instance.ForceSetBGMLoopOffset(Stages[CurrentStage].BGMLoopPoint);
			AudioManager.Instance.ForceFadeBGMTo(1f, 0.5f);
		}
		if (IntroOmoris.Count > 0)
			PendingStageBGM = PlayStageBGM;
		else
			PlayStageBGM();
		SpawnHooksArmed = true;
		foreach (EnemyComponent component in Enemies.ToList())
			RunGuarded(component.Actor.ApplyPassiveStatModifiers, $"{component.Actor.Name}.ApplyPassiveStatModifiers");
		await RunEnemySpawnHooks();
		if (StopEndOfBattleForRestart())
			return;
		await AnimationManager.Instance.WaitForTintOverlay(ColorsExtension.TransparentBlack, 0.5f);
		if (StopEndOfBattleForRestart())
			return;
		ClearQueuedCommands();
		TurnCount = 0;
		ProcessedStartOfTurn = false;
		ResumingStartOfTurn = false;
		AbortRequested = false;
		PlayMode = false;
		DeathBeatUsed = false;
		BattleStartEnergy = Energy;
		// leave BattleOver so a restart during the next stage's intro dialogue
		// queues (like the first stage's) instead of resetting mid-hook
		InEndOfBattle = false;
		SetPhase(BattlePhase.PreBattle);
		CallDeferred(MethodName.PreBattle);
	}

	private void ClearQueuedCommands()
	{
		foreach (Actor actor in PlayerCommands.Keys.ToList())
			DropRemainingCommands(actor);
		ClearCommandQueue();
	}

	private void ClearCommandQueue()
	{
		ForcedCommands.Clear();
		ForcedCountAtCommandStart = 0;
		PendingFollowup = null;
		ForceHideFollowup = false;
		PriorityActors.Clear();
		ActingSubject = null;
		ClearInstantCast();
		CurrentCommand = null;
	}

	private bool DeathBeatDue()
	{
		return !DeathBeatUsed && Enemies.Any(x => x.Actor is OmoriEnemy { IsToast: false, Phase: >= 5 });
	}

	private async Task RunDeathBeat()
	{
		if (StopEndOfBattleForRestart())
			return;
		OmoriEnemy owner = Enemies.Select(x => x.Actor).OfType<OmoriEnemy>()
			.FirstOrDefault(x => x is { IsToast: false, Phase: >= 5, CanChangeBGM: true });
		SetPhase(BattlePhase.BattleOver);
		InDeathBeat = true;
		RestartLabel.Visible = false;
		RestartTimer = SettingsMenuManager.Instance.RestartHoldTime;
		RestartArmed = false;
		DeathBeatUsed = true;
		await Wait.Frames(20);
		AudioManager.Instance.PlaySFX("BA_ear_ringing", volume: 0.9f);
		await Wait.Frames(100);
		DialogueManager.Instance.QueueMessage("You should just die.", font: DialogueManager.FontType.Jagged);
		await DialogueManager.Instance.WaitForDialogue();
		await Wait.Frames(60);
		owner?.FadeOutBGS(4f);
		owner?.FadeBGM(0.001f, 4f);
		await AnimationManager.Instance.WaitForTintOverlay(Colors.Black, 220 / 60f, layer: 22);
		await Wait.Frames(300);
		foreach (PartyMemberComponent component in CurrentParty)
		{
			PartyMember member = component.Actor;
			member.RecoverAll();
			member.RemoveStatModifier("CherishDialogue", force: true);
			if (member.StartingEmotion != "toast")
				member.SetEmotionUnrecorded(member.StartingEmotion);
			member.HasUsedPlotArmor = false;
			member.ClearSkillCooldowns();
			member.ClearResult();
			member.ClearAnimation();
			member.ResetSkillModel();
			RunGuarded(member.ApplyPassiveStatModifiers, $"{member.Name}.ApplyPassiveStatModifiers");
			component.UpdateStateIcons();
		}
		RefreshPartyStatus();
		Energy = BattleStartEnergy;
		GetSunnyStandIn().AddStatModifier("ReleaseEnergyBasilBonus", silent: true);
		foreach (EnemyComponent component in Enemies)
		{
			if (component.Actor is OmoriEnemy omori)
				omori.RestoreForDeathBeat();
		}
		Enemies.Select(x => x.Actor).OfType<OmoriEnemy>()
			.Where(x => x is { IsToast: false, Phase: >= 5, CanChangeBattleback: true })
			.MaxBy(x => x.Phase)?.RebuildLayersForDeathBeat();
		owner?.StopBGM();
		owner?.ChangeBGS("amb_white_noise", 0.9f);
		PlayMode = true;
		ClearQueuedCommands();
		InDeathBeat = false;
		ProcessedStartOfTurn = false;
		ProcessedEndOfTurn = false;
		AnimationManager.Instance.TintOverlay(ColorsExtension.TransparentBlack, 180 / 60f, layer: 22);
		SetPhase(BattlePhase.FightRun);
	}

	internal void PlayPresetBGM(float volume)
	{
		if (GameType is GameModeType.BossRush)
		{
			AudioManager.Instance.ForcePlayBGM(Stages[CurrentStage].BGM, volume, (float)Stages[CurrentStage].BGMPitch);
			AudioManager.Instance.ForceSetBGMLoopOffset(Stages[CurrentStage].BGMLoopPoint);
		}
		else
		{
			AudioManager.Instance.ForcePlayBGM(CurrentPreset.BGM, volume, (float)CurrentPreset.BGMPitch);
			AudioManager.Instance.ForceSetBGMLoopOffset(CurrentPreset.BGMLoopPoint);
		}
	}

	internal async Task RestoreAfterScriptedEnding()
	{
		AnimationManager.Instance.ClearPictures();
		AudioManager.Instance.ForceStopBGS();
		if (!AudioManager.Instance.BGMLocked)
		{
			string track = GameType is GameModeType.BossRush ? Stages[CurrentStage].BGM : CurrentPreset.BGM;
			if (!AudioManager.Instance.BGM.Playing || AudioManager.Instance.CurrentBGM != track)
				PlayPresetBGM(0.05f);
			AudioManager.Instance.FadeBGMTo(1f, 3f);
		}
		await AnimationManager.Instance.FadeOutScreenTints(30 / 60f);
	}

	private static readonly string[] BossBattleModifiers =
	[
		"PersistentPlotArmor", "CalmDownText", "FocusText", "PersistText", "OvercomeText", "HangingEndFight", "PersistCheck",
		"Drowning1", "Drowning2", "Drowning3", "DrowningFinish", "SpecialImmortal", "BasilSomething", "Immobile", "BasilImmobile",
		"OmoriAfraid", "Hanging", "Immortal"
	];

	internal void ClearBossBattleState(bool keepOpaqueOverlay = false, bool clearScreen = true)
	{
		foreach (PartyMemberComponent component in CurrentParty)
		{
			PartyMember member = component.Actor;
			foreach (string key in BossBattleModifiers)
				member.RemoveStatModifier(key, force: true);
			if (member.SkillModelChanged)
				member.ResetSkillModel();
		}
		AudioManager.Instance.ForceStopBGS();
		if (clearScreen)
			AnimationManager.Instance.ClearPictures();
		StorySwitches.Reset();
		MenuManager.Instance.RestorePresetSkin();
		if (BossDisabledAttack)
		{
			SetMenuOptionEnabled(BattleMenuOption.Attack, true);
			BossDisabledAttack = false;
		}
		if (clearScreen)
		{
			if (keepOpaqueOverlay && AnimationManager.Instance.OverlayOpaque)
				AnimationManager.Instance.ClearScreenTone();
			else
				AnimationManager.Instance.ClearScreenTints();
		}
		foreach (PartyMemberComponent component in CurrentParty)
			component.UpdateStateIcons();
	}

	private void ShowEndOfBattleOptions()
	{
		EndOfBattleOptionsContainer.Visible = true;
		StageSelectorContainer.Visible = GameType is GameModeType.BossRush;
		EndOfBattleOptionsContainer.GetChild(1).GetChild<Button>(0).GrabFocus(hideFocus: !MainMenuManager.Instance.UsingController);
	}

	private Task EndOfBattle(bool victory) => RunEndOfBattleHooks(victory ? BattleOutcome.Victory : BattleOutcome.Defeat);

	private async Task RunEndOfBattleHooks(BattleOutcome outcome)
	{
		RefreshPartyStatus();
		if (RestartQueued)
			return;
		// use index loops since the collections may be modified by summons in hooks
		for (int i = 0; i < CurrentParty.Count; i++)
		{
			PartyMember member = CurrentParty[i].Actor;
			await RunGuarded(() => member.OnEndOfBattle(outcome), $"{member.Name}.OnEndOfBattle");
			if (RestartQueued)
				return;
		}
		foreach (EnemyComponent component in Enemies.ToList())
		{
			Enemy enemy = component.Actor;
			if (!Enemies.Contains(component) || IsOut(enemy))
				continue;
			await RunGuarded(() => enemy.OnEndOfBattle(outcome), $"{enemy.Name}.OnEndOfBattle");
			if (RestartQueued)
				return;
		}
		RaiseGuarded(BattleEnded, new BattleEndedEventArgs(outcome), "BattleEnded");
		if (!RestartQueued)
		{
			RunGuarded(() => ClearBossBattleState(clearScreen: false), "ClearBossBattleState");
			RefreshPartyStatus();
		}
	}

	// run all battle-related tasks guarded, so a broken skill or actor doesn't softlock the game
	private static async Task RunGuarded(Func<Task> hook, string context)
	{
		try
		{
			await hook();
		}
		catch (Exception ex)
		{
			GD.PushError($"Unhandled exception in {context}: {ex}");
		}
	}

	private static void RunGuarded(Action hook, string context)
	{
		try
		{
			hook();
		}
		catch (Exception ex)
		{
			GD.PushError($"Unhandled exception in {context}: {ex}");
		}
	}

	internal void RunGuardedReaction(Action reaction, string context)
	{
		RunGuarded(() => RunAsReaction(reaction), context);
	}

	private void RunModifierHooks(Actor actor, string hook, Action<StatModifier> call)
	{
		foreach (StatModifier modifier in actor.StatModifiers.Values.ToList())
			RunGuardedReaction(() => call(modifier), $"{modifier.GetType().Name}.{hook} ({actor.Name})");
	}

	private void RunEndOfTurnModifierHooks(Actor actor)
	{
		InEndOfTurnHooks = true;
		RunModifierHooks(actor, "OnEndOfTurn", modifier => modifier.OnEndOfTurn());
		InEndOfTurnHooks = false;
	}

	// mirrors RunGuarded for events. each subscriber is raised separately, so one throwing
	// handler is logged without skipping the others or breaking the battle flow
	private void RaiseGuarded(EventHandler handler, string context) => RaiseGuarded(this, handler, context);

	private void RaiseGuarded<T>(EventHandler<T> handler, T args, string context) => RaiseGuarded(this, handler, args, context);

	internal void RaiseGuarded(object sender, EventHandler handler, string context)
	{
		if (handler == null)
			return;
		foreach (EventHandler subscriber in handler.GetInvocationList().Cast<EventHandler>())
			RunGuardedReaction(() => subscriber(sender, EventArgs.Empty), $"{context} event handler");
	}

	internal void RaiseGuarded<T>(object sender, EventHandler<T> handler, T args, string context)
	{
		if (handler == null)
			return;
		foreach (EventHandler<T> subscriber in handler.GetInvocationList().Cast<EventHandler<T>>())
			RunGuardedReaction(() => subscriber(sender, args), $"{context} event handler");
	}

	/// <summary>
	/// Calculates damage. Misses, critical hits, emotion effectiveness, sad juice loss, and stat modifiers are all taken into account.
	/// </summary>
	/// <remarks>
	/// On top of calculating damage, this function also handles displaying damage numbers, playing sound effects, and queuing battle log messages for misses and critical hits.<br/>
	/// A hit the target absorbs, or reflects back at the attacker, returns 0. See <see cref="DamageContext.Outcome"/>.
	/// </remarks>
	/// <param name="self">The attacker.</param>
	/// <param name="target">The target/defender.</param>
	/// <param name="damageFunc">The damage function to use in the damage calculation.<br/><br/>
	/// A common example is the calculation for basic attacks, as shown by this example:<br/>
	/// <c>() => self.CurrentStats.ATK * 2 - target.CurrentStats.DEF;</c></param>
	/// <param name="neverMiss">If this attack should never miss.</param>
	/// <param name="variance">The damage variance. Damage will be multiplied between (1 - variance) and (1 + variance).</param>
	/// <param name="guaranteeCrit">If this attack should guarantee a critical hit.</param>
	/// <param name="neverCrit">If this attack should never be a critical hit.</param>
	/// <param name="ignoreEmotion">If this attack should ignore emotion advantage.</param>
	/// <param name="attackElement">Overrides the skill's <see cref="Skill.Element"/> and the attacker's emotion "element" in the advantage calculation.<br/>
	/// Use <c>"happy"</c>, <c>"sad"</c>, <c>"angry"</c> or a mod's emotion group id, <c>"emotion"</c> (also <c>"exploit"</c>) for a hit that is strong against every emotion, or <c>"afraid"</c>.</param>
	/// <param name="silent">If this attack should not log anything to the BattleLog. Damage numbers will still display.</param>
	/// <returns>The final damage after all critical, emotion, juice loss, and stat modifications have been applied, or -1 if the attack missed, was evaded, or a stat modifier turned it into a miss.</returns>
	public int Damage(Actor self, Actor target, Func<float> damageFunc, bool neverMiss = true, float variance = 0.2f,
		bool guaranteeCrit = false, bool neverCrit = false, bool ignoreEmotion = false, string attackElement = null, bool silent = false)
	{
		return Damage(self, target, damageFunc, ToOptions(neverMiss, variance, guaranteeCrit, neverCrit, ignoreEmotion, attackElement, silent));
	}

	/// <summary>
	/// Calculates damage with the given <paramref name="options"/>. Misses, critical hits, emotion effectiveness, sad juice loss, and stat modifiers are all taken into account.
	/// </summary>
	/// <remarks>
	/// A hit the target absorbs, or reflects back at the attacker, returns 0. See <see cref="DamageContext.Outcome"/>.
	/// </remarks>
	/// <param name="self">The attacker.</param>
	/// <param name="target">The target/defender.</param>
	/// <param name="damageFunc">The damage function to use in the damage calculation.</param>
	/// <param name="options">How the attack behaves. Null uses <see cref="DamageOptions.Default"/>.</param>
	/// <returns>The final damage after all critical, emotion, juice loss, and stat modifications have been applied, or -1 if the attack missed, was evaded, or a stat modifier turned it into a miss.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="self"/>, <paramref name="target"/> or <paramref name="damageFunc"/> is null.</exception>
	public int Damage(Actor self, Actor target, Func<float> damageFunc, DamageOptions options)
	{
		ArgumentNullException.ThrowIfNull(self);
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(damageFunc);
		return DamageCore(self, target, damageFunc, options ?? DamageOptions.Default, false, null);
	}

	private static DamageOptions ToOptions(bool neverMiss, float variance, bool guaranteeCrit, bool neverCrit, bool ignoreEmotion,
		string attackElement, bool silent)
	{
		return new DamageOptions
		{
			NeverMiss = neverMiss,
			Variance = variance,
			Crit = neverCrit ? CritMode.Never : guaranteeCrit ? CritMode.Always : CritMode.Roll,
			IgnoreEmotion = ignoreEmotion,
			AttackElement = attackElement,
			Silent = silent
		};
	}

	private int DamageCore(Actor self, Actor target, Func<float> damageFunc, DamageOptions options, bool juice,
		DamageContext reflecting)
	{
		target = ResolveTransformed(target);
		// VANILLA BUG: TICKLE never restores the critical hit it forces, so it lasts the rest of the action
		if (InActionEffect && options.Crit != CritMode.Never && target.HasStatModifier("Tickle"))
			ActionForcedCrit = true;
		if (!options.NeverMiss)
		{
			RollingJuiceHit = juice;
			bool hit = RollHit(self, target, options.Silent || juice);
			RollingJuiceHit = false;
			if (!hit)
				return -1;
		}

		float damage = Math.Max(0, damageFunc());
		// locked bosses resolve advantage as their locked emotion
		Emotion targetEmotion = target.EffectiveEmotion;
		string element = reflecting != null ? reflecting.Element : ResolveElement(self, options);
		DamageContext context = new(self, target, options, juice, element, reflecting != null);
		ApplyOutcomeRules(context);

		ApplyOverrides(DamagePhase.PreEmotion, ref damage, context);

		int effectiveness = 0;
		if (!options.IgnoreEmotion)
			damage = (float)CalculateEmotionModifiers(element, targetEmotion, damage, out effectiveness);
		context.Effectiveness = effectiveness;
		bool critical =
			(self.CurrentStats.LCK * .01f >= GameManager.Instance.Random.Randf() || options.Crit == CritMode.Always ||
			 ActionForcedCrit || target.HasStatModifier("Tickle")) && options.Crit != CritMode.Never;

		// even though we know if the attack is a crit or not at this stage, pass false
		// this may change in the future depending on feedback and use case
		ApplyOverrides(DamagePhase.PreCrit, ref damage, context);

		if (critical)
			damage = (float)(damage * options.CritMultiplier);

		context.IsCritical = critical;
		ApplyOverrides(DamagePhase.PreFlatCrit, ref damage, context);

		if (critical)
		{
			damage += 1.5f;
		}

		ApplyOverrides(DamagePhase.PreVariance, ref damage, context);

		damage = CalculateVariance(damage, options.Variance);

		ApplyOverrides(DamagePhase.PreRounding, ref damage, context);

		float rounded = (float)Math.Round(damage, MidpointRounding.AwayFromZero);

		// scale before the sad bleed so the juice loss follows the multiplied damage
		if (ShouldDoDebugDamage() && reflecting == null)
			rounded *= 10;
		if (rounded < 0)
			rounded = 0;
		rounded = (float)LimitDamage(rounded);

		ApplyOverrides(DamagePhase.PreJuice, ref rounded, context);

		if (IsDiverted(context))
		{
			options.OnHit?.Invoke();
			return DivertDamage(context, (int)Math.Round(rounded, MidpointRounding.AwayFromZero), options.Silent);
		}

		// sadness converts part of the damage to juice loss. emotion-locked states keep tier-1
		// element rates but bleed 0.5/1.0, so the bleed follows the displayed emotion, not the lock's advantage emotion
		int juiceLost = 0;
		if (!juice)
		{
			float bleed = target.CurrentEmotion.JuiceBleedFraction;
			if (bleed > 0)
			{
				juiceLost = Math.Min((int)Math.Floor(rounded * bleed), target.CurrentJuice);
				rounded -= juiceLost;
			}

			target.CurrentJuice -= juiceLost;
		}

		if (rounded < 0)
			rounded = 0;
		rounded = (float)LimitDamage(rounded);

		rounded = (float)Math.Round(rounded, MidpointRounding.AwayFromZero);

		ApplyOverrides(DamagePhase.PreApply, ref rounded, context);

		int roundedInt = (int)rounded;

		// if damage ends up being below zero due to a stat modifier, treat it as a pseudo-miss
		// exactly 0 damage still proceeds through as normal
		if (roundedInt < 0)
		{
			// undo the sad juice bleed, the hit never landed
			if (!juice)
				target.CurrentJuice += juiceLost;
			AudioManager.Instance.PlaySFX("BA_miss", volume: 0.9f);
			SpawnDamageNumber(-1, target, DamageType.Miss);
			if (!options.Silent && !juice) BattleLogManager.Instance.QueueMessage(self, "[actor]'s attack did nothing.");
			NotifyMiss(self, target, MissReason.Nullified, juice);
			return -1;
		}

		if (juice)
		{
			roundedInt = Math.Min(roundedInt, target.CurrentJuice);
			rounded = roundedInt;
			target.DamageJuice(roundedInt, applyDebugScale: false);
		}
		else
		{
			// scaled above already, before the sad bleed split it
			target.Damage(roundedInt, applyDebugScale: false);

			if (target is PartyMember && roundedInt > 0)
			{
				Energy = Math.Min(10, Energy + 1);
				AnimationManager.Instance.InitShake(new Shake(5, 5, 10));
			}
		}

		bool landedCritical = critical && roundedInt > 0;
		DamageDealtEventArgs dealt = new(self, target, juice ? 0 : roundedInt, juice ? roundedInt : juiceLost, landedCritical, roundedInt > 0 ? context.Effectiveness : 0, juice);
		RunModifierHooks(target, "OnDamageTaken", modifier => modifier.OnDamageTaken(dealt));
		RunModifierHooks(self, "OnDamageDealt", modifier => modifier.OnDamageDealt(dealt));
		options.OnHit?.Invoke();
		// VANILLA BUG: the moving/dull line and sound re-read the emotions after the hit's own effects
		if (!options.IgnoreEmotion)
			CalculateEmotionModifiers(ResolveElement(self, options), target.EffectiveEmotion, 0, out effectiveness);

		if (juice)
		{
			if (roundedInt > 0)
				SpawnDamageNumber(roundedInt, target, DamageType.JuiceLoss);
			if (!options.Silent && roundedInt > 0) BattleLogManager.Instance.QueueMessage(self, target, "[target] lost " + roundedInt + " JUICE...");
		}
		else
		{
			SpawnDamageNumber(roundedInt, target, critical: landedCritical);
			// a critical plays only its own sound, and nothing plays if there's no damage
			if (roundedInt > 0)
			{
				if (SettingsMenuManager.Instance.LogDebug)
					GD.Print("Effectiveness: " + effectiveness);
				if (critical)
					AudioManager.Instance.PlaySFX("BA_CRITICAL_HIT", volume: 2.5f);
				else if (effectiveness > 0)
					AudioManager.Instance.PlaySFX("se_impact_double", 1f, 1.5f);
				else if (effectiveness < 0)
					AudioManager.Instance.PlaySFX("se_impact_soft", 1f, 1.5f);
				else
					AudioManager.Instance.PlaySFX("SE_dig", 0.7f, 0.9f);
			}

			if (!options.Silent)
			{
				if (landedCritical)
					BattleLogManager.Instance.QueueMessage("IT HIT RIGHT IN THE HEART!");
				if (roundedInt > 0 && effectiveness > 0)
					BattleLogManager.Instance.QueueMessage("...It was a moving attack!");
				else if (roundedInt > 0 && effectiveness < 0)
					BattleLogManager.Instance.QueueMessage("...It was a dull attack.");
				BattleLogManager.Instance.QueueMessage(self, target,
					roundedInt > 0 ? "[target] takes " + roundedInt + " damage!" : "[actor]'s attack did nothing.");
			}

			if (juiceLost > 0 && options.ShowJuiceLoss)
			{
				if (!options.Silent) BattleLogManager.Instance.QueueMessage(self, target, "[target] lost " + juiceLost + " JUICE...");
				SpawnDamageNumber(juiceLost, target, DamageType.JuiceLoss);
			}
		}

		context.IsCritical = landedCritical;
		ApplyOverrides(DamagePhase.PostApply, ref rounded, context);

		RaiseGuarded(DamageDealt, dealt, "DamageDealt");

		return roundedInt;
	}

	/// <summary>
	/// Rolls whether an attack hits, using the attacker's HIT and the target's EVA.
	/// </summary>
	/// <remarks>
	/// The "Combined Accuracy Formula" rule changes how the roll works. Every damage call that can miss rolls through this method.<br/>
	/// For damage plus other effects on one roll, use <see cref="DamageOptions.OnHit"/> instead.
	/// </remarks>
	/// <param name="self">The attacker.</param>
	/// <param name="target">The target/defender.</param>
	/// <param name="silent">If true, a miss logs nothing to the BattleLog. The sound and MISS still show.</param>
	/// <returns>True if the attack hits.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="self"/> or <paramref name="target"/> is null.</exception>
	public bool RollHit(Actor self, Actor target, bool silent = false)
	{
		ArgumentNullException.ThrowIfNull(self);
		ArgumentNullException.ThrowIfNull(target);
		target = ResolveTransformed(target);
		int hitRate = self.CurrentStats.HIT;
		int evasion = target.CurrentStats.EVA;

		int roll = GameManager.Instance.Random.RandiRange(1, 100);
		bool miss, evaded;
		if (SettingsMenuManager.Instance.CombinedAccuracy)
		{
			// most OMORI mods use a combined accuracy roll
			miss = hitRate - evasion < roll;
			evaded = miss && roll <= hitRate;
		}
		else
		{
			//  base RPGMaker uses two separate rolls in this order
			miss = hitRate < roll;
			evaded = !miss && GameManager.Instance.Random.RandiRange(1, 100) <= evasion;
		}

		if (!miss && !evaded)
			return true;

		if (!silent) BattleLogManager.Instance.QueueMessage(self, target, "[actor]'s attack whiffed!");
		if (evaded)
			AudioManager.Instance.PlaySFX("GEN_Swish", volume: 0.9f);
		else
			AudioManager.Instance.PlaySFX("BA_miss", volume: 0.9f);
		// Miss text spawns a little further down
		SpawnDamageNumber(-1, target, DamageType.Miss);
		NotifyMiss(self, target, evaded ? MissReason.Evaded : MissReason.Missed, RollingJuiceHit);
		return false;
	}

	private void NotifyMiss(Actor self, Actor target, MissReason reason, bool juice)
	{
		AttackMissedEventArgs missed = new(self, target, reason, juice);
		RunModifierHooks(target, "OnAttackAvoided", modifier => modifier.OnAttackAvoided(missed));
		RunModifierHooks(self, "OnAttackMissed", modifier => modifier.OnAttackMissed(missed));
		RaiseGuarded(AttackMissed, missed, "AttackMissed");
	}

	private static void ApplyOutcomeRules(DamageContext context)
	{
		if (context.Defender.StatModifiers.Values.Any(x => x.Absorbs(context.Element)))
			context.Outcome = DamageOutcome.Absorb;
		else if (!context.IsReflected && context.Defender.StatModifiers.Values.Any(x => x.Reflects(context.Element)))
			context.Outcome = DamageOutcome.Reflect;
	}

	private static bool IsDiverted(DamageContext context)
	{
		return context.Outcome == DamageOutcome.Absorb || (context.Outcome == DamageOutcome.Reflect && !context.IsReflected);
	}

	private int DivertDamage(DamageContext context, int amount, bool silent)
	{
		Actor self = context.Attacker;
		Actor target = context.Defender;
		amount = Math.Max(0, amount);
		if (context.Outcome == DamageOutcome.Absorb)
		{
			int recovered = context.IsJuice ? target.HealJuice(amount, applyDebugScale: false) : target.Heal(amount, applyDebugScale: false);
			SpawnDamageNumber(recovered, target, context.IsJuice ? DamageType.JuiceGain : DamageType.Heal);
			if (!silent)
			{
				BattleLogManager.Instance.QueueMessage(self, target, "[target] absorbed the attack!");
				BattleLogManager.Instance.QueueMessage(self, target,
					context.IsJuice ? $"[target] recovered {recovered} JUICE!" : $"[target] recovered {recovered} HEART!");
			}
			RaiseGuarded(Healed, new HealedEventArgs(self, target, recovered, context.IsJuice), "Healed");
		}
		else
		{
			if (!silent)
				BattleLogManager.Instance.QueueMessage(self, target, "[target] reflected the attack!");
			DamageCore(target, self, () => amount, new DamageOptions
			{
				NeverMiss = true,
				Variance = 0f,
				Crit = CritMode.Never,
				IgnoreEmotion = true,
				AttackElement = context.AttackElement,
				Silent = silent
			}, context.IsJuice, context);
		}
		float none = 0f;
		ApplyOverrides(DamagePhase.PostApply, ref none, context);
		return 0;
	}

	private void ApplyOverrides(DamagePhase phase, ref float damage, DamageContext context)
	{
		TierReactionDepth++;
		try
		{
			if (phase == DamagePhase.PostApply)
			{
				RunOverrides(context.Defender, false, phase, ref damage, context);
				RunOverrides(context.Attacker, true, phase, ref damage, context);
			}
			else
			{
				RunOverrides(context.Attacker, true, phase, ref damage, context);
				RunOverrides(context.Defender, false, phase, ref damage, context);
			}
		}
		finally
		{
			TierReactionDepth--;
		}
	}

	private static void RunOverrides(Actor actor, bool attacking, DamagePhase phase, ref float damage, DamageContext context)
	{
		context.IsAttacking = attacking;
		foreach (StatModifier mod in actor.StatModifiers.Values.ToList())
			mod.OverrideDamage(phase, ref damage, context);
	}

	/// <summary>
	/// Calculates juice damage. Misses, critical hits, emotion effectiveness, and stat modifiers are all taken into account. Sadness damage reduction, however, is not.
	/// </summary>
	/// <remarks>
	/// Unlike <see cref="Damage(Actor, Actor, Func{float}, bool, float, bool, bool, bool, string, bool)"/>, this method does not play hit sounds, however it does display damage numbers and queues the battle log.<br/>
	/// The target can't lose more JUICE than it has. A miss, or a hit that lands for 0 JUICE, shows no battle log line, and a hit that lands for 0 JUICE shows no damage number. A critical hit shows no "IT HIT RIGHT IN THE HEART!" line and plays no sound.<br/>
	/// A hit the target absorbs, or reflects back at the attacker, returns 0. See <see cref="DamageContext.Outcome"/>.
	/// </remarks>
	/// <param name="self">The attacker.</param>
	/// <param name="target">The target/defender.</param>
	/// <param name="damageFunc">The damage function to use in the damage calculation.</param>
	/// <param name="neverMiss">If this attack should never miss.</param>
	/// <param name="variance">The damage variance. Damage will be multiplied between (1 - variance) and (1 + variance).</param>
	/// <param name="guaranteeCrit">If this attack should guarantee a critical hit.</param>
	/// <param name="neverCrit">If this attack should never be a critical hit.</param>
	/// <param name="ignoreEmotion">If this attack should ignore emotion advantage.</param>
	/// <param name="attackElement">Overrides the skill's <see cref="Skill.Element"/> and the attacker's emotion "element" in the advantage calculation.<br/>
	/// Use <c>"happy"</c>, <c>"sad"</c>, <c>"angry"</c> or a mod's emotion group id, <c>"emotion"</c> (also <c>"exploit"</c>) for a hit that is strong against every emotion, or <c>"afraid"</c>.</param>
	/// <param name="silent">If this attack should not log anything to the BattleLog. Damage numbers will still display.</param>
	/// <returns>The JUICE the target lost, at most the JUICE it had, or -1 if the attack missed, was evaded, or a stat modifier turned it into a miss.</returns>
	public int DamageJuice(Actor self, Actor target, Func<float> damageFunc, bool neverMiss = true,
		float variance = 0.2f, bool guaranteeCrit = false, bool neverCrit = false, bool ignoreEmotion = false, string attackElement = null, bool silent = false)
	{
		return DamageJuice(self, target, damageFunc, ToOptions(neverMiss, variance, guaranteeCrit, neverCrit, ignoreEmotion, attackElement, silent));
	}

	/// <summary>
	/// Calculates juice damage with the given <paramref name="options"/>. Misses, critical hits, emotion effectiveness, and stat modifiers are all taken into account.
	/// </summary>
	/// <remarks>
	/// <see cref="DamageOptions.ShowJuiceLoss"/> has no effect here.<br/>
	/// The target can't lose more JUICE than it has. A hit the target absorbs, or reflects back at the attacker, returns 0. See <see cref="DamageContext.Outcome"/>.
	/// </remarks>
	/// <param name="self">The attacker.</param>
	/// <param name="target">The target/defender.</param>
	/// <param name="damageFunc">The damage function to use in the damage calculation.</param>
	/// <param name="options">How the attack behaves. Null uses <see cref="DamageOptions.Default"/>.</param>
	/// <returns>The JUICE the target lost, at most the JUICE it had, or -1 if the attack missed, was evaded, or a stat modifier turned it into a miss.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="self"/>, <paramref name="target"/> or <paramref name="damageFunc"/> is null.</exception>
	public int DamageJuice(Actor self, Actor target, Func<float> damageFunc, DamageOptions options)
	{
		ArgumentNullException.ThrowIfNull(self);
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(damageFunc);
		return DamageCore(self, target, damageFunc, options ?? DamageOptions.Default, true, null);
	}

	// some healing and juice skills are affected by emotion

	/// <summary>
	/// Calculates emotion-based healing to the <paramref name="target"/>.
	/// </summary>
	/// <remarks>
	/// Some healing in OMORI is "bugged" and is influenced by emotion, which this method replicates.<br/>
	/// The amount is rounded with <see cref="RoundHealing"/>, so an exact half rounds down.<br/>
	/// A negative amount heals 0, and the healing is capped at 9999 unless "Disable Damage Limit" is on, like damage.
	/// </remarks>
	/// <param name="self">The healer.</param>
	/// <param name="target">The target being healed.</param>
	/// <param name="healFunc">The function to use in the heal calculation.</param>
	/// <param name="variance">The healing variance. Healed HP will be multiplied between (1 - variance) and (1 + variance).</param>
	/// <param name="silent">If this healing should not log anything to the BattleLog. Damage numbers will still be displayed.</param>
	/// <returns>The HEART healed, after emotion effects, variance, rounding, Debug Damage scaling and the 9999 cap. It can be more than the HEART actually restored.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="self"/>, <paramref name="target"/> or <paramref name="healFunc"/> is null.</exception>
	public int Heal(Actor self, Actor target, Func<double> healFunc, float variance = 0.2f, bool silent = false)
	{
		ArgumentNullException.ThrowIfNull(self);
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(healFunc);
		return HealCore(self, target, healFunc, variance, silent, false);
	}

	/// <summary>
	/// Calculates emotion-based juice healing to the <paramref name="target"/>.
	/// </summary>
	/// <remarks>
	/// Some juice healing in OMORI is "bugged" and is influenced by emotion, which this method replicates.<br/>
	/// The amount is rounded with <see cref="RoundHealing"/>, so an exact half rounds down.<br/>
	/// A negative amount heals 0, and the healing is capped at 9999 unless "Disable Damage Limit" is on, like damage.
	/// </remarks>
	/// <param name="self">The healer.</param>
	/// <param name="target">The target being healed.</param>
	/// <param name="healFunc">The function to use in the heal calculation.</param>
	/// <param name="variance">The healing variance. Healed Juice will be multiplied between (1 - variance) and (1 + variance). Defaults to 0, no variance.</param>
	/// <param name="silent">If this healing should not log anything to the BattleLog. Damage numbers will still be displayed.</param>
	/// <returns>The JUICE healed, after emotion effects, variance, rounding, Debug Damage scaling and the 9999 cap. It can be more than the JUICE actually restored.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="self"/>, <paramref name="target"/> or <paramref name="healFunc"/> is null.</exception>
	public int HealJuice(Actor self, Actor target, Func<double> healFunc, float variance = 0f, bool silent = false)
	{
		ArgumentNullException.ThrowIfNull(self);
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(healFunc);
		return HealCore(self, target, healFunc, variance, silent, true);
	}

	private int HealCore(Actor self, Actor target, Func<double> healFunc, float variance, bool silent, bool juice)
	{
		target = ResolveTransformed(target);
		HealContext context = new(self, target, juice);
		double amount = Math.Max(0, healFunc());
		amount = ApplyHealOverrides(DamagePhase.PreEmotion, amount, context);
		// vanilla's bugged healing reads the raw emotions, ignoring locks
		amount = CalculateEmotionModifiers(self.CurrentEmotion.Group?.Id, target.CurrentEmotion, amount, out _);
		amount = ApplyHealOverrides(DamagePhase.PreVariance, amount, context);
		amount = CalculateVariance(amount, variance);
		amount = ApplyHealOverrides(DamagePhase.PreRounding, amount, context);
		int rounded = (int)LimitDamage(DebugScale(RoundHealing(amount)));
		rounded = Math.Max(0, (int)ApplyHealOverrides(DamagePhase.PreApply, rounded, context));
		rounded = juice ? target.HealJuice(rounded, applyDebugScale: false) : target.Heal(rounded, applyDebugScale: false);
		SpawnDamageNumber(rounded, target, juice ? DamageType.JuiceGain : DamageType.Heal);
		if (!silent) BattleLogManager.Instance.QueueMessage(self, target, $"[target] recovered {rounded} {(juice ? "JUICE" : "HEART")}!");
		ApplyHealOverrides(DamagePhase.PostApply, rounded, context);
		RaiseGuarded(Healed, new HealedEventArgs(self, target, rounded, juice), "Healed");
		return rounded;
	}

	private double ApplyHealOverrides(DamagePhase phase, double amount, HealContext context)
	{
		float value = (float)amount;
		float original = value;
		TierReactionDepth++;
		try
		{
			if (phase == DamagePhase.PostApply)
			{
				RunHealOverrides(context.Target, false, phase, ref value, context);
				RunHealOverrides(context.Healer, true, phase, ref value, context);
			}
			else
			{
				RunHealOverrides(context.Healer, true, phase, ref value, context);
				RunHealOverrides(context.Target, false, phase, ref value, context);
			}
		}
		finally
		{
			TierReactionDepth--;
		}
		// no need for precision, any change should count
		// ReSharper disable once CompareOfFloatsByEqualityOperator
		return value == original ? amount : value;
	}

	private static void RunHealOverrides(Actor actor, bool healing, DamagePhase phase, ref float amount, HealContext context)
	{
		context.IsHealer = healing;
		foreach (StatModifier mod in actor.StatModifiers.Values.ToList())
			mod.OverrideHeal(phase, ref amount, context);
	}

	/// <summary>
	/// Rounds a healing amount the way the base game does: an exact half rounds down.
	/// </summary>
	/// <param name="amount">The unrounded healing amount.</param>
	/// <returns>The rounded amount.</returns>
	public static int RoundHealing(double amount)
	{
		double whole = Math.Floor(amount);
		return (int)(amount - whole > 0.5 ? whole + 1 : whole);
	}

	/// <summary>
	/// Returns a percentage of a value with the fraction dropped, like the base game's percentage heals.
	/// </summary>
	/// <param name="value">The value to take the percentage of, such as max HEART.</param>
	/// <param name="percent">The percentage, from 0 to 100.</param>
	/// <returns>The truncated result.</returns>
	public static int PercentOf(int value, int percent)
	{
		return (int)(value * percent * 0.01);
	}

	// RPGMaker applyVariance method
	private float CalculateVariance(float damage, float variance)
	{
		int amp = (int)Math.Floor(Math.Max(Math.Abs(damage) * variance, 0));
		int v = GameManager.Instance.Random.RandiRange(0, amp) + GameManager.Instance.Random.RandiRange(0, amp) - amp;
		return damage + v;
	}

	private double CalculateVariance(double damage, float variance)
	{
		int amp = (int)Math.Floor(Math.Max(Math.Abs(damage) * variance, 0));
		int v = GameManager.Instance.Random.RandiRange(0, amp) + GameManager.Instance.Random.RandiRange(0, amp) - amp;
		return damage + v;
	}

	// weaknesses and resistances by tier
	private readonly double[] weakness = [1.5, 2, 2.5];
	private readonly double[] resistance = [0.8, 0.65, 0.5];

	private Actor ActionElementUser;
	private string ActionElement;

	/// <summary>
	/// Whether <paramref name="element"/> is the attack element that is strong against every emotion: <c>"emotion"</c> or <c>"exploit"</c>, ignoring case.
	/// </summary>
	/// <param name="element">The attack element to check.</param>
	public static bool IsEmotionElement(string element)
	{
		return string.Equals(element, "emotion", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(element, "exploit", StringComparison.OrdinalIgnoreCase);
	}

	private string ResolveElement(Actor self, DamageOptions options)
	{
		return options.AttackElement ?? (self == ActionElementUser ? ActionElement : null) ?? self.EffectiveEmotion.Group?.Id;
	}

	private double CalculateEmotionModifiers(string element, Emotion target, double damage, out int effect)
	{
		double multiplier = EmotionMultiplier(element, target);
		effect = multiplier > 1 ? 1 : multiplier < 1 ? -1 : 0;
		return damage * multiplier;
	}

	/// <summary>
	/// The damage multiplier an attack element gets against an emotion.
	/// </summary>
	/// <remarks>
	/// An emotion group that beats the target's group gives 1.5, 2 or 2.5 by the target's tier, and one that the target's group beats gives 0.8, 0.65 or 0.5.
	/// The <c>"emotion"</c> element (see <see cref="IsEmotionElement"/>) counts as beating every emotion that is in a group.
	/// An emotion's own rate overrides replace these values. A null element or emotion gives 1.
	/// </remarks>
	/// <param name="element">The attack element: an emotion group id, <c>"emotion"</c>, or another element name.</param>
	/// <param name="target">The defender's emotion, usually its <see cref="Actor.EffectiveEmotion"/>.</param>
	public double EmotionMultiplier(string element, Emotion target)
	{
		if (element == null || target == null)
			return 1;

		if (IsEmotionElement(element))
		{
			if (target == Database.NeutralEmotion)
				return 1;
			if (target.DefensiveRateOverrides.TryGetValue("exploit", out float exploitRate))
				return exploitRate;
			return target.Group == null ? 1 : weakness[TierIndex(target)];
		}

		if (target.DefensiveRateOverrides.TryGetValue(element, out float rate))
			return rate;

		if (Database.TryGetEmotionGroup(element, out EmotionGroup group))
		{
			if (target.DefensiveRateOverrides.TryGetValue("emotion", out float emotionRate))
				return emotionRate;
			if (target.Group == null)
				return 1;
			if (group.BeatsGroupId == target.Group.Id)
				return weakness[TierIndex(target)];
			if (target.Group.BeatsGroupId == group.Id)
				return resistance[TierIndex(target)];
		}

		return 1;
	}

	private int TierIndex(Emotion emotion)
	{
		return Math.Clamp(emotion.Tier - 1, 0, weakness.Length - 1);
	}

	/// <summary>
	/// Redraws every party member's battlecard from their current emotion and animation.
	/// </summary>
	/// <remarks>
	/// Battlecards redraw by themselves at the end of each action. Call this from an effect that needs a change shown sooner while the Delay Portrait Change setting is on.
	/// </remarks>
	public void RefreshPartyStatus()
	{
		foreach (PartyMemberComponent member in CurrentParty)
			member.RefreshStatus();
	}

	/// <summary>
	/// Gives the provided <see cref="Actor"/> a random emotion.<br/>If the actor already has that emotion, it will be upgraded.
	/// </summary>
	/// <remarks>
	/// If the rolled emotion has no effect, such as at the group's highest tier, the group's no-effect line is shown, see <see cref="ShowEmotionNoEffect"/>.
	/// An emotion the actor lost since its action result was last cleared can be refused, like in <c>Actor.SetEmotion</c>.
	/// </remarks>
	/// <param name="who">The <see cref="Actor"/> to change.</param>
	/// <param name="silent">If true, no battle log messages will be shown.</param>
	/// <returns>False if the rolled emotion had no effect, otherwise true.</returns>
	public bool RandomEmotion(Actor who, bool silent = false)
	{
		who = ResolveTransformed(who);
		bool applied = RollRandomEmotion(who, silent);
		if (who is PartyMember)
			RefreshPartyStatus();
		return applied;
	}

	private bool RollRandomEmotion(Actor who, bool silent)
	{
		IReadOnlyList<EmotionGroup> pool = Database.GetRandomEmotionGroups();
		if (pool.Count == 0)
			return false;

		EmotionGroup group = pool[GameManager.Instance.Random.RandiRange(0, pool.Count - 1)];
		if (TryGetNextEmotionInGroup(who, group, out Emotion next) && !who.IsEmotionLocked && who.IsEmotionValid(next) && !who.IsImmuneToEmotion(next))
			return who.SetEmotion(next.Id, silent);
		if (!silent)
			ShowEmotionNoEffect(who, group.Id);
		return false;
	}

	/// <summary>
	/// Spawns a damage number at the specified <paramref name="position"/>.
	/// </summary>
	/// <remarks>
	/// If a damage number already exists at the given <paramref name="position"/>, it is pushed up 40px to make room, along with any numbers above it.<br/>
	/// This can be useful to spawn multiple damage numbers without having to calculate offsets yourself.
	/// </remarks>
	/// <param name="damage">The number to display.</param>
	/// <param name="position">The screen position to spawn the damage number at.</param>
	/// <param name="type">The <see cref="DamageType"/> of the damage. This value will modify the color of the damage number.</param>
	/// <param name="critical">If true, the damage number will blink red when spawned.</param>
	public void SpawnDamageNumber(int damage, Vector2 position, DamageType type = DamageType.Damage,
		bool critical = false)
	{
		SpawnDamageNumber(damage, position, type, critical, false);
	}

	internal void SpawnDamageNumber(int damage, Vector2 position, DamageType type, bool critical, bool party)
	{
		if (DamageNumbersDisabled)
			return;

		DamageNumber dmg = new(damage, position, type, critical, party);
		AddChild(dmg);
		if (party)
			AnimationManager.Instance.ApplyUITone(dmg, dims: true);
	}

	/// <summary>
	/// Spawns a damage number on a specific <paramref name="target"/>.
	/// </summary>
	/// <remarks>
	/// Damage numbers targeting a party member spawn under their face, with each one 40px below the previous one.<br/>
	/// Damage numbers targeting an enemy spawn at its <see cref="Enemy.DamageNumberOffset"/> relative to its feet and push older numbers up.
	/// </remarks>
	/// <param name="damage">The number to display.</param>
	/// <param name="target">The actor the number belongs to.</param>
	/// <param name="type">The <see cref="DamageType"/> of the damage. This value will modify the color of the damage number.</param>
	/// <param name="critical">If true, the damage number will blink red when spawned.</param>
	public void SpawnDamageNumber(int damage, Actor target, DamageType type = DamageType.Damage,
		bool critical = false)
	{
		if (DamageNumbersDisabled)
			return;

		target = ResolveTransformed(target);
		ActorComponent component = target.Component;
		if (component != null)
		{
			component.ShowDamageNumber(damage, type, critical);
			return;
		}

		GD.PushWarning("SpawnDamageNumber target has no component, falling back to actor CenterPoint!");
		SpawnDamageNumber(damage, target.CenterPoint, type, critical);
	}

	/// <summary>
	/// Spawns an enemy at the given screen <paramref name="position"/>.
	/// </summary>
	/// <param name="who">Which enemy to spawn.</param>
	/// <param name="position">The screen position to spawn the enemy at. The enemy will spawn centered at this position.</param>
	/// <param name="startingEmotion">The enemy's starting emotion.</param>
	/// <param name="fallsOffScreen">Whether this enemy should fall off-screen when defeated.</param>
	/// <param name="grayscaleOnDefeat">Whether this enemy should trigger a grayscale effect when defeated.</param>
	/// <param name="layer">The layer to spawn this enemy on.</param>
	/// <param name="adjustedStats">Stat adjustments added on top of the enemy's declared stats.</param>
	/// <param name="canChangeBattleback">Whether this enemy may change the battleback. See <see cref="Enemy.CanChangeBattleback"/>.</param>
	/// <param name="canChangeBGM">Whether this enemy may change the BGM and BGS. See <see cref="Enemy.CanChangeBGM"/>.</param>
	/// <returns>The spawned <see cref="Enemy"/>, or null if the spawn fails, such as for an unknown name.</returns>
	public Enemy SummonEnemy(string who, Vector2 position, string startingEmotion = "neutral",
		bool fallsOffScreen = true, bool grayscaleOnDefeat = false, int layer = 0, Stats adjustedStats = default,
		bool canChangeBattleback = true, bool canChangeBGM = true)
	{
		BattlePresetEnemy en = new()
		{
			Name = who,
			Emotion = startingEmotion,
			FallsOffScreen = fallsOffScreen,
			GrayscaleOnDefeat = grayscaleOnDefeat,
			Layer = layer,
			AdjustedStats = adjustedStats,
			PreventBattlebackChanges = !canChangeBattleback,
			PreventBGMChanges = !canChangeBGM
		};
		return SummonEnemy(en, position)?.Actor;
	}
	
	internal static Vector2 Unstacked(IEnumerable<EnemyComponent> others, Vector2 position)
	{
		while (others.Any(x => x.Actor.CenterPoint == position))
		{
			// if this enemy is going to spawn on top of another, nudge them a little
			// this way the targeting system still works
			position.X += 0.1f;
		}
		return position;
	}

	internal EnemyComponent SummonEnemy(BattlePresetEnemy en, Vector2 position)
	{
		bool transforming = TransformingEnemy;
		TransformingEnemy = false;
		EnemyComponent enemy = GameManager.Instance.SpawnEnemy(en, Unstacked(Enemies, position));
		if (enemy == null)
		{
			GD.PushWarning("Failed to spawn enemy: " + en.Name);
			return null;
		}
		Enemies.Add(enemy);

		// mid-battle spawns automatically get an immediate turn via PriorityActors, while end-of-turn spawns wait for next turn
		if (!InEndOfTurnHooks && Phase is BattlePhase.PreCommand or BattlePhase.CommandExecute
		    or BattlePhase.WaitForBattleLog or BattlePhase.PostCommand or BattlePhase.EnemyDying)
		{
			if (!PriorityActors.Contains(enemy.Actor))
				PriorityActors.Add(enemy.Actor);
		}
		else if (InEndOfTurnHooks)
			ActedThisTurn.Add(enemy.Actor);
		if (SpawnHooksArmed)
		{
			if (!transforming)
			{
				RunGuarded(enemy.Actor.ApplyPassiveStatModifiers, $"{enemy.Actor.Name}.ApplyPassiveStatModifiers");
				enemy.Actor.RollActionTimes();
			}
			_ = RunSpawnHook(enemy.Actor);
		}

		return enemy;
	}
	

	/// <summary>
	/// Spawns a party member into the battle at the given battlecard position, falling back to the
	/// next open position if it is already occupied. If the party is already full, this will do nothing.
	/// </summary>
	/// <remarks>
	/// A member summoned during the command phase at a position after the currently selecting member
	/// still chooses their commands on the current turn, otherwise they act from the next turn onward.<br/>
	/// </remarks>
	/// <param name="who">Which party member to spawn.</param>
	/// <param name="position">The battlecard position to spawn the member at, from 0 to 3. If the position
	/// is occupied, the next open position (wrapping around) is used instead.</param>
	/// <param name="level">The party member's level.</param>
	/// <param name="weapon">The party member's weapon.</param>
	/// <param name="charm">The party member's charm.</param>
	/// <param name="emotion">The party member's starting emotion.</param>
	/// <param name="skills">The skills to equip, or null for only the member's <see cref="PartyMember.DefaultAttackSkill"/> (OMORI's attack if they have none).</param>
	/// <param name="followupSet">The followup set id to use. Null uses the position's default set, "None" disables followups.</param>
	/// <param name="adjustedStats">Stat adjustments added on top of the member's base stats.</param>
	/// <returns>The summoned <see cref="PartyMember"/>, or null if the summon fails.</returns>
	public PartyMember SummonPartyMember(string who, int position, int level = 1,
		string weapon = "Knife", string charm = "None", string emotion = "neutral",
		string[] skills = null, string followupSet = null, Stats adjustedStats = default)
	{
		if (!IsBattling || Phase is BattlePhase.BattleOver)
		{
			GD.PushWarning("Cannot summon a party member outside of an active battle: " + who);
			return null;
		}
		if (position is < 0 or > 3)
		{
			GD.PushWarning($"Invalid position {position} for party member {who}");
			return null;
		}
		if (CurrentParty.Count >= 4)
		{
			GD.PushWarning("Party is full, cannot summon " + who);
			return null;
		}
		if (CurrentParty.Any(x => x.Position == position))
		{
			// the party isn't full at this point, so an open slot is guaranteed to exist
			int requested = position;
			do
			{
				position = (position + 1) % 4;
			} while (CurrentParty.Any(x => x.Position == position));
			GD.Print($"Position {requested} is already occupied, summoning {who} at position {position} instead");
		}

		string setId = followupSet ?? FollowupSets.DefaultIdForPosition(position);
		FollowupSet set = FollowupSets.Get(setId);
		BattlePresetActor entry = new()
		{
			Name = who,
			Level = level,
			Weapon = weapon,
			Charm = charm,
			Emotion = emotion,
			FollowupSet = setId,
			Skills = skills,
			Position = position,
			AdjustedStats = adjustedStats
		};
		PartyMemberComponent component = GameManager.Instance.SpawnPartyMember(set, entry);
		if (component == null)
		{
			GD.PushWarning("Failed to spawn party member: " + who);
			return null;
		}

		// insert keeping CurrentParty ordered by Position, without moving a live command cursor
		// off the member that is currently selecting
		PartyMemberComponent selecting = Phase is BattlePhase.PlayerCommand or BattlePhase.SkillSelection or BattlePhase.TargetSelection
			&& CurrentPartyMember > -1 && CurrentPartyMember < CurrentParty.Count
				? CurrentParty[CurrentPartyMember]
				: null;
		int insertAt = CurrentParty.FindIndex(x => x.Position > position);
		if (insertAt < 0)
			CurrentParty.Add(component);
		else
			CurrentParty.Insert(insertAt, component);
		if (selecting != null)
			CurrentPartyMember = CurrentParty.IndexOf(selecting);

		// a summoned member with followups may need to reveal the energy bar
		UpdateEnergyBarVisibility(true);
		if (SpawnHooksArmed)
		{
			RunGuarded(component.Actor.ApplyPassiveStatModifiers, $"{component.Actor.Name}.ApplyPassiveStatModifiers");
			component.Actor.RollActionTimes();
			_ = RunSpawnHook(component.Actor);
		}
		return component.Actor;
	}

	/// <summary>
	/// Transforms an enemy into another enemy. The new enemy takes over the original's place in the battle, and the original is removed.
	/// </summary>
	/// <remarks>
	/// Special care must be used when using this method, as the old enemy will immediately become invalid.<br/>
	/// The new enemy spawns at the original's position (plus <paramref name="offset"/>) and index (see <see cref="GetEnemy"/>), feeling the original's emotion, or <paramref name="startingEmotion"/> if it can't feel that one.
	/// It keeps the original's HP and JUICE (capped at its own maximums), stat modifiers (their <c>OnAdd</c> doesn't run again), <see cref="Actor.Stunned"/> flag,
	/// queued forced commands, and its place in the turn.
	/// </remarks>
	/// <param name="original">The enemy to transform from.</param>
	/// <param name="who">The database name of the enemy to transform into.</param>
	/// <param name="startingEmotion">The new enemy's emotion if it can't feel the original's.</param>
	/// <param name="offset">The position offset relative to the old enemy's position.</param>
	/// <param name="adjustedStats">Stat adjustments for the new enemy. Defaults to the original's <see cref="Enemy.AdjustedStats"/>.</param>
	/// <returns>The new <see cref="Enemy"/>, or null if <paramref name="original"/> or <paramref name="who"/> is null. Also null if the original enemy is not in the battle, or if the new one fails to spawn (the original is removed either way once found).</returns>
	public Enemy TransformEnemy(Enemy original, string who, string startingEmotion = "neutral", Vector2 offset = default, Stats? adjustedStats = null)
	{
		if (original == null || who == null)
		{
			GD.PushWarning("TransformEnemy needs an enemy to transform and the name of the enemy to transform it into.");
			return null;
		}
		bool acted = ActedThisTurn.Contains(original);
		bool acting = ActingSubject == original;
		int priority = PriorityActors.IndexOf(original);
		bool preRolled = original.HasPreRolledAction;
		TransformingEnemy = true;
		Enemy transformed = ReplaceEnemy(original, who, startingEmotion, offset, adjustedStats);
		TransformingEnemy = false;
		if (transformed == null)
			return null;
		transformed.KeepsBattler = true;
		if (transformed.CurrentEmotion != original.CurrentEmotion)
			transformed.SetEmotionUnrecorded(original.CurrentEmotion.Id);
		foreach (KeyValuePair<string, StatModifier> entry in original.StatModifiers)
		{
			entry.Value.Actor = transformed;
			transformed.StatModifiers[entry.Key] = entry.Value;
		}
		transformed.Stunned = original.Stunned;
		transformed.CopyBattlerState(original);
		transformed.ImmortalReleasePending = original.ImmortalReleasePending;
		Stats stats = transformed.CurrentStats;
		transformed.CurrentHP = Math.Min(original.CurrentHP, stats.MaxHP);
		transformed.CurrentJuice = Math.Min(original.CurrentJuice, stats.MaxJuice);
		if (SpawnHooksArmed)
			RunGuarded(transformed.ApplyPassiveStatModifiers, $"{transformed.Name}.ApplyPassiveStatModifiers");
		if (transformed.RemainingActions > 0)
			transformed.RollActionTimes();
		for (int i = 0; i < ForcedCommands.Count; i++)
		{
			if (ForcedCommands[i].Actor == original)
				ForcedCommands[i] = new BattleCommand(transformed, ForcedCommands[i].Targets, ForcedCommands[i].Action) { Forced = true };
		}
		PriorityActors.Remove(transformed);
		if (priority >= 0)
			PriorityActors[priority] = transformed;
		if (acting)
			ActingSubject = transformed;
		if (acted)
			ActedThisTurn.Add(transformed);
		else if (preRolled && !transformed.Stunned && !transformed.IsToast)
			RunGuarded(() => RunAsReaction(() => transformed.PreRollTurnPriority(emotionReroll: true)), $"{transformed.Name}.PreRollTurnPriority");
		return transformed;
	}

	/// <summary>
	/// Replaces an enemy with a new one, despawning the original and spawning the replacement
	/// at the same position and index (see <see cref="GetEnemy"/>). The original enemy is immediately removed from the battle.
	/// </summary>
	/// <remarks>
	/// Unlike <see cref="TransformEnemy"/>, the replacement is a new enemy. It starts with full HP and none of the original's
	/// stat modifiers or forced commands, and when it's spawned in the middle of a turn, it acts right after the current battler's actions.
	/// Like any summoned enemy, it gets the passive stat modifiers of its own skills before its <see cref="Actor.OnSpawned"/>
	/// (see <see cref="Skill.WithPassiveStatModifier"/>).<br/>
	/// Special care must be used when using this method, as the old enemy will immediately become invalid.
	/// </remarks>
	/// <param name="original">The enemy to replace.</param>
	/// <param name="who">The database name of the enemy to replace it with.</param>
	/// <param name="startingEmotion">Starting emotion for the new enemy.</param>
	/// <param name="offset">The position offset relative to the old enemy's position.</param>
	/// <param name="adjustedStats">Stat adjustments for the new enemy. Defaults to the original's <see cref="Enemy.AdjustedStats"/>.</param>
	/// <returns>The new <see cref="Enemy"/>, or null if <paramref name="original"/> or <paramref name="who"/> is null. Also null if the original enemy is not in the battle, or if the new one fails to spawn (the original is removed either way once found).</returns>
	public Enemy ReplaceEnemy(Enemy original, string who, string startingEmotion = "neutral", Vector2 offset = default, Stats? adjustedStats = null)
	{
		if (original == null || who == null)
		{
			GD.PushWarning("ReplaceEnemy needs an enemy to replace and the name of the enemy to replace it with.");
			return null;
		}
		EnemyComponent target = original.Component;
		if (target == null) return null;
		
		int index = Enemies.IndexOf(target);
		Enemies.Remove(target);
		target.GetParent().QueueFree();
		if (ActingSubject == original)
			ActingSubject = null;
		
		BattlePresetEnemy replacementEntry = new()
		{
			Name = who,
			Emotion = startingEmotion,
			FallsOffScreen = original.FallsOffScreen,
			GrayscaleOnDefeat = original.GrayscaleOnDefeat,
			Layer = original.Layer,
			AdjustedStats = adjustedStats ?? original.AdjustedStats,
			PreventBattlebackChanges = original.PreventBattlebackChanges,
			PreventBGMChanges = original.PreventBGMChanges
		};
		Enemy replacement = SummonEnemy(replacementEntry, original.CenterPoint + offset)?.Actor;
		if (replacement != null && index >= 0)
		{
			Enemies.Remove(replacement.Component);
			Enemies.Insert(index, replacement.Component);
		}
		original.TransformedInto = replacement;
		return replacement;
	}

	internal Actor ResolveTransformed(Actor actor)
	{
		while (actor is Enemy { TransformedInto: { } next })
			actor = next;
		return actor;
	}

	internal static Actor ResolveKeptBattler(Actor actor)
	{
		while (actor is Enemy { TransformedInto: { KeepsBattler: true } next })
			actor = next;
		return actor;
	}

	internal void BeginTiersFromFirstTarget(BattleAction action, IReadOnlyList<Actor> targets)
	{
		EndTiersFromFirstTarget();
		if (action.TiersFromFirstTarget && targets.Count > 1 && !SettingsMenuManager.Instance.PerTargetBuffTiers)
			TierTargets = targets.ToList();
	}

	internal void EndTiersFromFirstTarget()
	{
		TierTargets = [];
		TierLandings.Clear();
		TierSteps.Clear();
	}

	internal void RunAsReaction(Action reaction)
	{
		TierReactionDepth++;
		try
		{
			reaction();
		}
		finally
		{
			TierReactionDepth--;
		}
	}

	internal bool TryGetModifierLanding(Actor actor, string modifier, out int landing)
	{
		landing = 0;
		if (!IsTierTarget(actor) || Database.CreateModifier(modifier) is not TierStatModifier template)
			return false;
		landing = NextLanding("modifier:" + modifier, actor, first => first.GetStatModifierTier(modifier), template.MaxTier);
		return true;
	}

	internal bool TryGetEmotionLanding(Actor actor, string groupId, out int landing)
	{
		landing = 0;
		if (!IsTierTarget(actor))
			return false;
		int max = 0;
		while (Database.TryGetEmotionByGroupTier(groupId, max + 1, out _))
			max++;
		if (max == 0)
			return false;
		landing = NextLanding("emotion:" + groupId, actor,
			first => first.CurrentEmotion.Group?.Id == groupId ? first.CurrentEmotion.Tier : 0, max);
		return true;
	}

	private bool IsTierTarget(Actor actor)
	{
		if (TierTargets.Count == 0 || TierReactionDepth > 0)
			return false;
		Actor resolved = ResolveTransformed(actor);
		return TierTargets.Any(target => ResolveTransformed(target) == resolved);
	}

	private int NextLanding(string key, Actor actor, Func<Actor, int> heldTier, int maxTier)
	{
		Actor resolved = ResolveTransformed(actor);
		TierSteps.TryGetValue((key, resolved), out int step);
		TierSteps[(key, resolved)] = step + 1;
		if (!TierLandings.TryGetValue(key, out List<int> landings))
		{
			landings = [];
			TierLandings[key] = landings;
		}
		if (step == landings.Count)
		{
			int held = heldTier(ResolveTransformed(TierTargets[0]));
			landings.Add(held <= 0 || held >= maxTier ? 1 : held + 1);
		}
		return landings[step];
	}

	/// <summary>
	/// Adds the given <paramref name="amount"/> to the energy bar, up to a maximum of 10.
	/// </summary>
	/// <param name="amount">The amount of energy to add.</param>
	public void AddEnergy(int amount)
	{
		Energy = Math.Clamp(Energy + amount, 0, 10);
	}

	/// <summary>
	/// Returns true if "Enable Debug Damage" is enabled and if the user is holding down the Debug Damage key.
	/// </summary>
	public bool ShouldDoDebugDamage()
	{
		return DebugDamageHeld && SettingsMenuManager.Instance.EnableDebugDamage;
	}
	
	/// <summary>
	/// Multiplies <paramref name="amount"/> by 10 while Debug Damage is active, like the damage methods do. See <see cref="ShouldDoDebugDamage"/>.
	/// </summary>
	/// <param name="amount">The amount to scale.</param>
	public int DebugScale(int amount)
	{
		return ShouldDoDebugDamage() ? amount * 10 : amount;
	}

	/// <summary>
	/// Caps <paramref name="amount"/> at 9999, unless the damage limit is turned off in the settings.
	/// </summary>
	/// <param name="amount">The damage amount.</param>
	public double LimitDamage(double amount)
	{
		return !SettingsMenuManager.Instance.DisableDamageLimit && amount > 9999 ? 9999 : amount;
	}
	
	/// <summary>
	/// Enables or disables one of the battle menu's options. Selecting a disabled option plays a
	/// buzzer and does nothing. Persists across turns (and Boss Rush stages) until re-enabled,
	/// and is cleared when the battle is exited or restarted.
	/// </summary>
	/// <remarks>
	/// RUN cannot be disabled, so the party can always leave the battle.
	/// Disabling an option does not cancel commands that were already queued through it.
	/// </remarks>
	/// <param name="option">The battle menu option to change.</param>
	/// <param name="enabled">Whether the option can be selected.</param>
	public void SetMenuOptionEnabled(BattleMenuOption option, bool enabled)
	{
		if (enabled)
			DisabledMenuOptions.Remove(option);
		else
			DisabledMenuOptions.Add(option);
	}

	internal bool BossDisabledAttack { get; set; }

	/// <summary>
	/// Whether the given battle menu option is currently enabled. See <see cref="SetMenuOptionEnabled"/>.
	/// </summary>
	/// <param name="option">The battle menu option to check.</param>
	public bool IsMenuOptionEnabled(BattleMenuOption option)
	{
		return !DisabledMenuOptions.Contains(option);
	}

	/// <summary>
	/// Makes the given <see cref="Actor"/> feel an emotion of the given group, if possible.
	/// Increases the tier if the actor already feels an emotion of the group.
	/// </summary>
	/// <remarks>
	/// Inside a skill or item marked with <see cref="Skill.WithTiersFromFirstTarget"/>, the tier for one of its targets can follow the first target instead.
	/// If the emotion has no effect, the group's no-effect line is shown, see <see cref="ShowEmotionNoEffect"/>.
	/// An emotion the actor lost since its action result was last cleared can be refused, like in <c>Actor.SetEmotion</c>.
	/// </remarks>
	/// <param name="who">The <see cref="Actor"/> to change.</param>
	/// <param name="groupId">The id of the <see cref="EmotionGroup"/> to apply.</param>
	/// <param name="silent">If true, no battle log messages will be shown, including failure and max tier messages.</param>
	/// <returns>False if the emotion had no effect, such as at the group's highest tier or when the actor can't feel the next tier, otherwise true. Also true, with no change, when the action uses <see cref="Skill.WithTiersFromFirstTarget"/> and the landing tier is already held by a party member.</returns>
	public bool MakeEmotion(Actor who, string groupId, bool silent = false)
	{
		who = ResolveTransformed(who);
		if (!Database.TryGetEmotionGroup(groupId, out EmotionGroup group))
		{
			GD.PrintErr("Unknown emotion group: " + groupId);
			return false;
		}

		if (TryGetEmotionLanding(who, groupId, out int landing))
			return MakeEmotionTier(who, groupId, landing, silent);

		if (TryGetNextEmotionInGroup(who, group, out Emotion next) && !who.IsEmotionLocked && who.IsEmotionValid(next) && !who.IsImmuneToEmotion(next))
			return who.SetEmotion(next.Id, silent);
		if (!silent)
			ShowEmotionNoEffect(who, group.Id);
		return false;
	}
	
	/// <summary>
	/// Makes the given <see cref="Actor"/> feel an emotion of the given group and tier, if possible.
	/// </summary>
	/// <remarks>
	/// A higher tier of the same group is kept. A party member that already feels this exact tier still gets the usual "feels" line
	/// and loses its stat modifiers of the other emotion categories as in <c>Actor.SetEmotion</c>,
	/// while an enemy that already feels it and can feel it shows the no-effect line but loses those modifiers too,
	/// and every other case where nothing changes shows the no-effect line, see <see cref="ShowEmotionNoEffect"/>.
	/// An emotion the actor lost since its action result was last cleared can be refused, like in <c>Actor.SetEmotion</c>.
	/// </remarks>
	/// <param name="who">The <see cref="Actor"/> to change.</param>
	/// <param name="groupId">The id of the <see cref="EmotionGroup"/> to apply.</param>
	/// <param name="tier">The tier of the emotion to give, if possible.</param>
	/// <param name="silent">If true, no battle log messages will be shown, including failure and max tier messages.</param>
	/// <returns>False if the emotion had no effect, true if the actor now feels it, including a party member that already felt this tier.</returns>
	public bool MakeEmotionTier(Actor who, string groupId, int tier, bool silent)
	{
		who = ResolveTransformed(who);
		if (!Database.TryGetEmotionGroup(groupId, out EmotionGroup group)
		    || !Database.TryGetEmotionByGroupTier(groupId, tier, out Emotion next))
		{
			GD.PrintErr("Unknown emotion group tier: " + groupId + " " + tier);
			return false;
		}

		int held = who.CurrentEmotion.Group == group ? who.CurrentEmotion.Tier : 0;
		if (held == tier && who is not Enemy && !who.IsImmuneToEmotion(next))
		{
			who.RemoveOtherEmotionCategories(next);
			if (!silent)
				BattleLogManager.Instance.QueueMessage(next.FeelsMessage(who.Name));
			return true;
		}
		if (held == tier && !who.IsImmuneToEmotion(next))
			who.RemoveOtherEmotionCategories(next);
		if (held < tier && !who.IsEmotionLocked && who.IsEmotionValid(next) && !who.IsImmuneToEmotion(next))
			return who.SetEmotion(next.Id, silent);
		if (!silent)
			ShowEmotionNoEffect(who, group.Id);
		return false;
	}

	private bool TryGetNextEmotionInGroup(Actor who, EmotionGroup group, out Emotion next)
	{
		Emotion current = who.CurrentEmotion;
		int tier = current.Group == group ? current.Tier + 1 : 1;
		return Database.TryGetEmotionByGroupTier(group.Id, tier, out next);
	}

	/// <summary>
	/// Shows the battle log line for an emotion that had no effect on <paramref name="who"/>.
	/// </summary>
	/// <remarks>
	/// Useful after a silent emotion change that returned false. A group id shows the group's <see cref="EmotionGroup.MaxTierMessage"/>,
	/// or nothing if the group has none. The id of an emotion shows its group's <see cref="EmotionGroup.MaxTierMessage"/>. An emotion
	/// without a group, such as afraid, or whose group has no message, shows "NAME cannot be EMOTION!" with the emotion's display name.
	/// Nothing is shown for a null actor or id, and an unknown id logs an error.
	/// </remarks>
	/// <param name="who">The <see cref="Actor"/> the emotion had no effect on.</param>
	/// <param name="groupOrEmotionId">The id of an <see cref="EmotionGroup"/> or of an <see cref="Emotion"/>.</param>
	public void ShowEmotionNoEffect(Actor who, string groupOrEmotionId)
	{
		if (who == null || groupOrEmotionId == null)
			return;
		who = ResolveTransformed(who);
		if (Database.TryGetEmotionGroup(groupOrEmotionId, out EmotionGroup group))
		{
			if (group.MaxTierMessage != null)
				BattleLogManager.Instance.QueueMessage(null, who, group.MaxTierMessage);
			return;
		}
		if (!Database.TryGetEmotion(groupOrEmotionId, out Emotion emotion))
		{
			GD.PrintErr("Unknown emotion: " + groupOrEmotionId);
			return;
		}
		if (emotion.Group?.MaxTierMessage != null)
			BattleLogManager.Instance.QueueMessage(null, who, emotion.Group.MaxTierMessage);
		else
			BattleLogManager.Instance.QueueMessage(who.Name.ToUpper() + " cannot be " + emotion.DisplayName + "!");
	}

	/// <summary>
	/// Makes the given <see cref="Actor"/> sad, if possible. Increases the tier if the actor is already sad.
	/// </summary>
	/// <param name="who">The <see cref="Actor"/> to make sad.</param>
	/// <param name="silent">If true, no battle log messages will be shown, including failure and max tier messages.</param>
	/// <returns>False if it had no effect, such as at the highest tier; otherwise true.</returns>
	public bool MakeSad(Actor who, bool silent = false)
	{
		return MakeEmotion(who, "sad", silent);
	}

	/// <summary>
	/// Makes the given <see cref="Actor"/> happy, if possible. Increases the tier if the actor is already happy.
	/// </summary>
	/// <param name="who">The <see cref="Actor"/> to make happy.</param>
	/// <param name="silent">If true, no battle log messages will be shown, including failure and max tier messages.</param>
	/// <returns>False if it had no effect, such as at the highest tier, otherwise true.</returns>
	public bool MakeHappy(Actor who, bool silent = false)
	{
		return MakeEmotion(who, "happy", silent);
	}

	/// <summary>
	/// Makes the given <see cref="Actor"/> angry, if possible. Increases the tier if the actor is already angry.
	/// </summary>
	/// <param name="who">The <see cref="Actor"/> to make angry.</param>
	/// <param name="silent">If true, no battle log messages will be shown, including failure and max tier messages.</param>
	/// <returns>False if it had no effect, such as at the highest tier, otherwise true.</returns>
	public bool MakeAngry(Actor who, bool silent = false)
	{
		return MakeEmotion(who, "angry", silent);
	}

	/// <summary>
	/// Whether the given <see cref="Actor"/> has already acted this turn.
	/// </summary>
	/// <remarks>
	/// An actor with more than one action this turn counts as having acted from its first action. See <see cref="Actor.RemainingActions"/>.
	/// </remarks>
	/// <param name="who">The actor to check.</param>
	/// <returns>True if the actor has acted this turn.</returns>
	public bool HasActedThisTurn(Actor who)
	{
		return ActedThisTurn.Contains(who);
	}

	/// <returns>A random alive <see cref="PartyMember"/>, or null if no party members are alive.</returns>
	public PartyMember GetRandomAlivePartyMember()
	{
		List<PartyMemberComponent> alive = CurrentParty.Where(x => x.Actor.IsStanding).ToList();
		return alive.Count == 0 ? null : alive[GameManager.Instance.Random.RandiRange(0, alive.Count - 1)].Actor;
	}
	
	/// <returns>Returns a random alive <see cref="PartyMember"/> that's not the provided actor, or null if no match is found.</returns>
	public PartyMember GetRandomUniqueAlivePartyMember(Actor not)
	{
		List<PartyMemberComponent> alive = CurrentParty.Where(x => x.Actor.IsStanding && x.Actor != not).ToList();
		return alive.Count == 0 ? null : alive[GameManager.Instance.Random.RandiRange(0, alive.Count - 1)].Actor;
	}

	/// <summary>
	/// Gets the first party member at 0 HEART, in position order.
	/// </summary>
	/// <remarks>
	/// Like the base game, a skill or item meant for a toast ally that lands on a living one goes to the first toast ally instead.
	/// </remarks>
	/// <returns>The first <see cref="PartyMember"/> at 0 HEART, or null if none is found.</returns>
	public PartyMember GetFirstDeadPartyMember()
	{
		PartyMemberComponent result = CurrentParty.FirstOrDefault(x => !x.Actor.IsStanding);
		return result?.Actor;
	}

	/// <summary>
	/// Gets a random party member at 0 HEART.
	/// </summary>
	/// <remarks>
	/// In base game, selecting a dead party member uses <see cref="GetFirstDeadPartyMember"/> as a fallback, not a random one/
	/// </remarks>
	/// <returns>A random <see cref="PartyMember"/> at 0 HEART, or null if none is found.</returns>
	public PartyMember GetRandomDeadPartyMember()
	{
		List<PartyMemberComponent> dead = CurrentParty.Where(x => !x.Actor.IsStanding).ToList();
		return dead.Count == 0 ? null : dead[GameManager.Instance.Random.RandiRange(0, dead.Count - 1)].Actor;
	}

	private List<Actor> PickRandomAliveEnemies(int count)
	{
		List<Actor> targets = [];
		for (int i = 0; i < count; i++)
		{
			Enemy enemy = GetRandomAliveEnemy();
			if (enemy != null)
				targets.Add(enemy);
		}
		return targets;
	}

	/// <returns>A random alive <see cref="Enemy"/>, or null if none is found.</returns>
	/// <remarks>Any enemy that isn't toast yet is included, even at 0 HP. Enemies that escaped are left out (see <see cref="Enemy.HasEscaped"/>). See <see cref="GetAliveEnemies"/>.</remarks>
	public Enemy GetRandomAliveEnemy()
	{
		List<EnemyComponent> alive = Enemies.Where(x => !IsOut(x.Actor)).ToList();
		return alive.Count == 0 ? null : alive[GameManager.Instance.Random.RandiRange(0, alive.Count - 1)].Actor;
	}

	/// <returns>A random alive <see cref="Enemy"/> that's not the provided actor, or null if none is found.</returns>
	/// <remarks>Any enemy that isn't toast yet is included, even at 0 HP. Enemies that escaped are left out (see <see cref="Enemy.HasEscaped"/>). See <see cref="GetAliveEnemies"/>.</remarks>
	public Enemy GetRandomAliveUniqueEnemy(Actor not)
	{
		List<EnemyComponent> alive = Enemies.Where(x => !IsOut(x.Actor) && x.Actor != not).ToList();
		return alive.Count == 0 ? null :  alive[GameManager.Instance.Random.RandiRange(0, alive.Count - 1)].Actor;
	}

	/// <returns>All currently alive <see cref="Enemy"/>s.</returns>
	/// <remarks>
	/// An enemy is alive until it's defeated and becomes toast, so this includes enemies at 0 HP that are waiting on forced
	/// commands queued during the action that knocked them out, or that hold IMMORTAL (see <see cref="Enemy.AddImmortal"/>).
	/// Enemies that escaped are left out (see <see cref="Enemy.HasEscaped"/>).
	/// </remarks>
	public List<Enemy> GetAliveEnemies()
	{
		return Enemies.Select(x => x.Actor).Where(x => !IsOut(x)).ToList();
	}

	/// <returns>All current <see cref="Enemy"/>s, including both alive and dead enemies. See <see cref="GetAliveEnemies"/> to only select alive enemies.</returns>
	public List<Enemy> GetAllEnemies()
	{
		return Enemies.Select(x => x.Actor).ToList();
	}

	/// <summary>
	/// Checks if an <see cref="Actor"/> is valid for targeting, as in, they are not toast, have not escaped and have not been despawned.
	/// </summary>
	/// <param name="actor">The <see cref="Actor"/> to check.</param>
	/// <returns>True if the actor is considered invalid.</returns>
	public bool IsInvalidTarget(Actor actor)
	{
		return actor == null || actor.IsToast || actor is Enemy { HasEscaped: true } || actor.Component == null;
	}

	private static bool IsOut(Enemy enemy) => enemy.IsToast || enemy.HasEscaped;

	/// <returns>The <see cref="BattleCommand"/> that is currently being processed.</returns>
	public BattleCommand GetCurrentCommand()
	{
		return CurrentCommand;
	}

	/// <summary>
	/// Gets all party members who are not toast.
	/// </summary>
	public List<PartyMember> GetAlivePartyMembers()
	{
		return CurrentParty.Where(x => x.Actor.IsStanding).Select(x => x.Actor).ToList();
	}

	/// <summary>
	/// Gets all party members who are currently toast.
	/// </summary>
	public List<PartyMember> GetDeadPartyMembers()
	{
		return CurrentParty.Where(x => x.Actor.CurrentHP <= 0 && x.Actor.IsToast).Select(x => x.Actor).ToList();
	}

	/// <summary>
	/// Gets all party members, including ones who are toast.
	/// </summary>
	/// <remarks>
	/// In most situations, such as skill logic, use <see cref="GetAlivePartyMembers"/> instead.<br/>
	/// The list is a copy, so changing it doesn't change the party.
	/// </remarks>
	public List<PartyMember> GetAllPartyMembers()
	{
		return CurrentParty.Select(x => x.Actor).ToList();
	}

	/// <summary>
	/// Whether any living party member has one of the given weapons equipped.
	/// </summary>
	/// <remarks>
	/// Equipment perks (such as the FRYING PAN snack boost) do not apply while their wearer is toast.
	/// </remarks>
	public bool PartyHasLivingWeapon(params string[] weaponNames)
	{
		return GetAlivePartyMembers().Any(x => weaponNames.Contains(x.Weapon?.Name));
	}

	/// <summary>
	/// Whether any living party member has the given charm equipped.
	/// </summary>
	/// <remarks>
	/// Equipment perks (such as the BREADPHONES full-heal revive) do not apply while their wearer is toast.
	/// </remarks>
	public bool PartyHasLivingCharm(string charmName)
	{
		return GetAlivePartyMembers().Any(x => x.Charm?.Name == charmName);
	}

	/// <summary>
	/// Retrieves the <see cref="PartyMember"/> at the given internal array <paramref name="index"/> in the party.
	/// </summary>
	/// <remarks>
	/// Party members are counted in position order (0 to 3), skipping empty positions, so the index matches the position only when no earlier position is empty.<br/>
	/// Use <see cref="GetPartyMemberAtPosition"/> for that purpose instead.
	/// </remarks>
	/// <param name="index">The index to retrieve.</param>
	/// <returns>The party member at that index, or null if it's out of range.</returns>
	public PartyMember GetPartyMember(int index)
	{
		return CurrentParty.ElementAtOrDefault(index)?.Actor;
	}

	/// <summary>
	/// Retrieves the <see cref="Enemy"/> at the given <paramref name="index"/>, in <see cref="GetAllEnemies"/> order, or null if it's out of range.
	/// </summary>
	/// <remarks>
	/// Toast enemies keep their index, and summoned enemies are added at the end of the list.
	/// </remarks>
	/// <param name="index">The index to retrieve.</param>
	public Enemy GetEnemy(int index)
	{
		return Enemies.ElementAtOrDefault(index)?.Actor;
	}

	internal void RecordLastTarget(Actor user, Actor target)
	{
		user.LastTarget = target;
		user.LastTargetIndex = target is Enemy
			? Enemies.IndexOf(((Enemy)target).Component)
			: CurrentParty.IndexOf(((PartyMember)target).Component);
	}

	/// <summary>
	/// The enemy at <paramref name="index"/> if it can still be targeted, otherwise the first alive enemy.
	/// </summary>
	/// <param name="index">The enemy's index, as in <see cref="GetEnemy"/>.</param>
	/// <returns>The enemy, or null if no enemy is alive.</returns>
	public Enemy GetEnemyTargetOrFirst(int index)
	{
		Enemy enemy = GetEnemy(index);
		return enemy != null && !IsOut(enemy) ? enemy : GetAliveEnemies().FirstOrDefault();
	}

	/// <summary>
	/// The party member at <paramref name="index"/> if they are alive, otherwise the first alive party member.
	/// </summary>
	/// <param name="index">The party member's index, as in <see cref="GetPartyMember"/>.</param>
	/// <returns>The party member, or null if nobody is alive.</returns>
	public PartyMember GetPartyMemberTargetOrFirst(int index)
	{
		PartyMember member = CurrentParty.ElementAtOrDefault(index)?.Actor;
		return member != null && member.IsStanding && !member.IsToast ? member : GetAlivePartyMembers().FirstOrDefault();
	}

	internal PartyMember GetSunnyStandIn()
	{
		return CurrentParty.FirstOrDefault(x => x.Actor is Sunny or SunnyAlt)?.Actor ?? CurrentParty.FirstOrDefault()?.Actor;
	}

	/// <summary>
	/// Retrieves the <see cref="PartyMember"/> at the given <paramref name="position"/> in the party.
	/// If no party member is present at the given position, null is returned instead.
	/// </summary>
	/// <remarks>
	/// Valid <paramref name="position"/> values include 0 (Bottom Left), 1 (Top Left), 2 (Bottom Right), and 3 (Top Right).
	/// </remarks>
	/// <param name="position">The position to retrieve.</param>
	/// <returns>The corresponding <see cref="PartyMember"/> if present, otherwise null.</returns>
	public PartyMember GetPartyMemberAtPosition(int position)
	{
		PartyMemberComponent member = CurrentParty.FirstOrDefault(x => x.Position == position);
		return member?.Actor;
	}

	/// <summary>
	/// Retrieves the <see cref="PartyMember"/> who is currently selecting their action.
	/// </summary>
	/// <returns>The <see cref="PartyMember"/> who is currently selecting their action, otherwise null.</returns>
	public PartyMember GetCurrentPartyMember()
	{
		return CurrentParty.ElementAtOrDefault(CurrentPartyMember)?.Actor;
	}

	/// <summary>
	/// Adds an item to the party's inventory.
	/// </summary>
	/// <param name="name">The database name of the item.</param>
	/// <param name="quantity">The item quantity to give.</param>
	public void AddItem(string name, int quantity)
	{
		if (!Database.TryGetItem(name, out Item item))
		{
			GD.PrintErr("Unknown item: " + name);
			return;
		}
		if (!Items.TryAdd(name, Math.Min(quantity, MaxItemCount)))
			Items[name] = Math.Min(Items[name] + quantity, MaxItemCount);
	}

	/// <summary>
	/// Retrieves all snacks in the inventory, as well as their quantities.
	/// </summary>
	public List<(Item, int)> GetSnacks()
	{
		List<(Item, int)> result = [];
		foreach (var entry in Items)
		{
			if (Database.TryGetItem(entry.Key, out Item item))
			{
				if (!item.IsToy)
					result.Add((item, entry.Value));
			}
		}

		return result;
	}

	/// <summary>
	/// Retrieves all toys in the inventory, as well as their quantities.
	/// </summary>
	public List<(Item, int)> GetToys()
	{
		List<(Item, int)> result = [];
		foreach (var entry in Items)
		{
			if (Database.TryGetItem(entry.Key, out Item item))
			{
				if (item.IsToy)
					result.Add((item, entry.Value));
			}
		}

		return result;
	}

}

internal enum BattlePhase
{
	PreBattle,
	FightRun,
	PlayerCommand,
	TargetSelection,
	SkillSelection,
	PreCommand,
	CommandExecute,
	WaitForBattleLog,
	PostCommand,
	EnemyDying,
	BattleOver
}
