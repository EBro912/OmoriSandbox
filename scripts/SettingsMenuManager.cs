using System;
using System.Collections.Generic;
using Godot;
using OmoriSandbox.Extensions;

namespace OmoriSandbox.Editor;

/// <summary>
/// Handles the user's settings and keybinds.
/// </summary>
public partial class SettingsMenuManager : Control
{
	public override void _Ready()
	{
		ConfigFile config = new();
		Error loadError = config.Load(SettingsPath);
		bool generate = loadError != Error.Ok;
		if (generate && loadError != Error.FileNotFound)
		{
			GD.PrintErr($"Failed to load settings ({loadError}), keeping a copy at {SettingsPath}.bak");
			Error backupError = DirAccess.CopyAbsolute(SettingsPath, SettingsPath + ".bak");
			if (backupError != Error.Ok)
				GD.PrintErr($"Failed to back up settings: {backupError}");
		}
		if (generate)
			GD.PushWarning("Generating new settings file...");

		FullscreenCheckbox.Toggled += value =>
		{
			DisplayServer.WindowSetMode(value ? FullscreenMode(OS.GetName()) : DisplayServer.WindowMode.Windowed);
		};

		AspectDropdown.ItemSelected += index =>
		{
			DisplayLayout layout = DisplayLayout.Instance;
			if (layout == null)
				return;
			layout.SetCanvasWidth(AspectWidths[index]);
			ApplyWindowedSize();
		};

		WindowSizeDropdown.ItemSelected += _ => ApplyWindowedSize();

		PortraitsDropdown.ItemSelected += index =>
		{
			DisplayLayout.Instance?.SetEdgePortraits(index == 1);
			if (index == 1)
				ShowNote("Warning", "Some animations may look odd or broken when using edge portraits.");
		};

		PixelSnappingCheckbox.Toggled += ApplyPixelSnapping;

		IntegerScalingCheckbox.Toggled += value => DisplayLayout.Instance?.SetIntegerScaling(value);

		TitleMusicDropdown.ItemSelected += index =>
		{
			string picked = TitleMusicDropdown.GetItemText((int)index);
			if (picked != TitleBGM)
				TitleBGMLoopPoint = 0;
			TitleBGM = picked;
			PlayTitleBGM();
			RefreshTitleLoopPoint(TitleBGM);
		};

		TitleLoopPointSpinBox.ValueChanged += value =>
		{
			if (value == 0 && TitleTrackLoopPoint > 0)
			{
				TitleLoopPointSpinBox.Value = TitleTrackLoopPoint;
				return;
			}
			double point = value == TitleTrackLoopPoint ? 0 : value;
			if (AudioManager.Instance.TryGetBGM(TitleBGM, out _))
				TitleBGMLoopPoint = point;
			AudioManager.Instance.ForceSetBGMLoopOffset(point);
		};

		TitleLoopSetCurrentButton.Pressed += () =>
		{
			TitleLoopPointSpinBox.Value = AudioManager.Instance.GetBGMPosition();
		};

		MasterSlider.ValueChanged += value =>
		{
			SetBusVolume("Master", (float)value);
		};
		
		BGMSlider.ValueChanged += value =>
		{
			SetBusVolume("BGM", (float)value);
		};

		BGSSlider.ValueChanged += value =>
		{
			SetBusVolume("BGS", (float)value);
		};

		SFXSlider.ValueChanged += value =>
		{
			SetBusVolume("SFX",  (float)value);
		};

		TestSFXButton.Pressed += () =>
		{
			AudioManager.Instance.PlaySFX("BA_basic_attack_omori");
		};

		RestartHoldTimeSlider.ValueChanged += value =>
		{
			RestartHoldTimeLabel.Text = $"{value:0.00}";
		};

		SpeedUpSlider.ValueChanged += value =>
		{
			SpeedUpLabel.Text = $"{value:0.00}x";
		};

		DPadSizeSlider.ValueChanged += value =>
		{
			DPadSizeLabel.Text = $"{value * 100:0}%";
		};

		DialogueSpeedSlider.ValueChanged += value =>
		{
			DialogueSpeedLabel.Text = value >= DialogueSpeedSlider.MaxValue ? "Instant" : $"{value:0.00}x";
		};

		SelectionChangeSpeedSlider.ValueChanged += value =>
		{
			SelectionChangeSpeedLabel.Text = $"{value:0.00}";
		};

		SelectionHoldTimeSlider.ValueChanged += value =>
		{
			SelectionHoldTimeLabel.Text = $"{value:0.00}";
		};

		ResetKeybindsButton.Pressed += () =>
		{
			foreach (Node node in KeybindGrid.GetChildren())
			{
				if (node is KeybindButton keybind)
				{
					keybind.Reset();
				}
			}
		};

		BackButton.Pressed += Close;
		
		// calling these after subscribing to the above events
		int canvasWidth = (int)config.GetValue("Settings", "CanvasWidth", Platform.IsMobile ? 0 : 640);
		AspectDropdown.Selected = Math.Max(0, Array.IndexOf(AspectWidths, canvasWidth));
		DisplayLayout.Instance?.SetCanvasWidth(AspectWidths[AspectDropdown.Selected]);
		WindowSizeDropdown.Selected = Math.Max(0, Array.IndexOf(WindowScales, (int)config.GetValue("Settings", "WindowScale", 1)));
		ApplyWindowedSize();
		LastWindowMode = GetWindow().Mode;
		LockWindowSize(IsFullscreen(LastWindowMode));
		PortraitsDropdown.Selected = (bool)config.GetValue("Settings", "EdgePortraits", false) ? 1 : 0;
		DisplayLayout.Instance?.SetEdgePortraits(PortraitsDropdown.Selected == 1);
		if (Platform.IsMobile)
			FullscreenCheckbox.SetPressedNoSignal((bool)config.GetValue("Settings", "Fullscreen", false));
		else
			FullscreenCheckbox.ButtonPressed = (bool)config.GetValue("Settings", "Fullscreen", false);
		PixelSnappingCheckbox.ButtonPressed = (bool)config.GetValue("Settings", "PixelSnapping", false);
		ApplyPixelSnapping(PixelSnappingCheckbox.ButtonPressed);
		IntegerScalingCheckbox.ButtonPressed = (bool)config.GetValue("Settings", "IntegerScaling", false);
		DisplayLayout.Instance?.SetIntegerScaling(IntegerScalingCheckbox.ButtonPressed);
		MasterSlider.Value = (float)config.GetValue("Settings", "MasterVolume", 0.75f);
		SFXSlider.Value = (float)config.GetValue("Settings", "SFXVolume", 1f);
		BGMSlider.Value = (float)config.GetValue("Settings", "BGMVolume", 0.5f);
		BGSSlider.Value = (float)config.GetValue("Settings", "BGSVolume", 0.5f);
		SetBusVolume("Master", (float)MasterSlider.Value);
		SetBusVolume("BGM", (float)BGMSlider.Value);
		SetBusVolume("BGS", (float)BGSSlider.Value);
		SetBusVolume("SFX", (float)SFXSlider.Value);
		foreach ((string key, CheckBox box, bool fallback) in CheckboxSettings)
			box.ButtonPressed = (bool)config.GetValue("Settings", key, fallback);
		foreach ((string key, CheckBox box) in RuleSettings)
			box.ButtonPressed = key == "AllowStateReapplyOnRemoval" ? ReadAllowStateReapplyOnRemoval(config) : (bool)config.GetValue("Settings", key, false);
		SelectionHoldTimeSlider.Value = (double)config.GetValue("Settings", "SelectionHoldTime", 0.4d);
		SelectionChangeSpeedSlider.Value = (double)config.GetValue("Settings", "SelectionChangeSpeed", 0.1d);
		BattlelogSpeedSlider.Value = (int)config.GetValue("Settings", "BattlelogSpeed", 3);
		ActionDelaySlider.Value = (int)config.GetValue("Settings", "ActionDelay", 3);
		DialogueSpeedSlider.Value = (double)config.GetValue("Settings", "DialogueSpeed", 1d);

		LastSelectedPreset = (string)config.GetValue("Settings", "LastSelectedPreset", "");
		TitleBGM = (string)config.GetValue("Settings", "TitleBGM", DefaultTitleBGM);
		TitleBGMLoopPoint = (double)config.GetValue("Settings", "TitleBGMLoopPoint", 0d);

		RestartHoldTimeSlider.Value = (double)config.GetValue("Keybinds", "RestartHoldTime", 1d);
		SpeedUpSlider.Value = (double)config.GetValue("Keybinds", "SpeedUpMultiplier", 1.5d);
		DPadSizeSlider.Value = (double)config.GetValue("Keybinds", "TouchDPadSize", 1d);
		SwapConfirmBackCheckbox.ButtonPressed = (bool)config.GetValue("Keybinds", "TouchSwapConfirmBack", false);
		foreach (Node node in KeybindGrid.GetChildren())
		{
			if (node is KeybindButton keybind)
			{
				Key key = OS.FindKeycodeFromString((string)config.GetValue("Keybinds", keybind.AssociatedAction,
					"unknown"));
				if (key is Key.Unknown)
					keybind.Reset();
				else
					keybind.SetKey(key);
				if (config.HasSectionKey("ControllerBinds", keybind.AssociatedAction))
					keybind.LoadControllerBinding(config.GetValue("ControllerBinds", keybind.AssociatedAction));
			}
		}

		TouchControls.Visible = Platform.IsMobile;
		if (Platform.IsMobile)
		{
			FullscreenCheckbox.Visible = false;
			WindowSizeDropdown.GetParent<Control>().Visible = false;
			PortraitsDropdown.GetParent<Control>().Visible = false;
			IntegerScalingCheckbox.Visible = false;
			KeyboardBindingHeader.Visible = false;
		}

		// persist settings whenever the menu is closed so a crash doesn't lose them
		VisibilityChanged += () =>
		{
			if (!Visible)
				SaveSettings();
			else
			{
				SettingsTabs.CurrentTab = 0;
				(Platform.IsMobile ? (Control)AspectDropdown : FullscreenCheckbox).GrabFocus(hideFocus: !MainMenuManager.Instance.UsingController);
			}
		};

		Instance = this;
		if (generate)
			SaveSettings();
	}

	/// <summary>Closes settings and returns to the title controls.</summary>
	public void Close()
	{
		MainControls.Visible = true;
		Logo.Visible = true;
		OmoriFace.Visible = true;
		Visible = false;
	}

	public override void _Process(double delta)
	{
		if (Platform.IsMobile)
			return;
		// a key being captured for a rebind must not also trigger its old/new action
		if ((Input.IsActionJustPressed("ToggleFullscreen", exactMatch: true) || Input.IsActionJustPressed("ui_toggle_fullscreen", exactMatch: true)) && !KeybindButton.IsCapturing)
		{
			FullscreenCheckbox.ButtonPressed = !FullscreenCheckbox.ButtonPressed;
		}

		Window.ModeEnum mode = GetWindow().Mode;
		if (mode == LastWindowMode)
			return;
		bool wasFullscreen = IsFullscreen(LastWindowMode);
		LastWindowMode = mode;
		FullscreenCheckbox.SetPressedNoSignal(IsFullscreen(mode));
		LockWindowSize(IsFullscreen(mode));
		if (wasFullscreen && !IsFullscreen(mode))
			ApplyWindowedSize();
	}

	public override void _ExitTree()
	{
		SaveSettings();
	}

	private bool IsWindowed()
	{
		return GetWindow().Mode is not (Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen or Window.ModeEnum.Maximized);
	}

	private static bool IsFullscreen(Window.ModeEnum mode)
	{
		return mode is Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen;
	}

	private DisplayServer.WindowMode FullscreenMode(string osName)
	{
		return osName == "Windows" ? DisplayServer.WindowMode.ExclusiveFullscreen : DisplayServer.WindowMode.Fullscreen;
	}

	private void ApplyPixelSnapping(bool enabled)
	{
		GetTree().Root.Snap2DTransformsToPixel = enabled;
		void Redraw(Node node)
		{
			if (node is Viewport viewport)
				viewport.Snap2DTransformsToPixel = enabled;
			if (node is CanvasItem item)
				item.QueueRedraw();
			foreach (Node child in node.GetChildren())
				Redraw(child);
		}
		Redraw(GetTree().Root);
	}

	internal static bool ReadAllowStateReapplyOnRemoval(ConfigFile config)
	{
		return (bool)config.GetValue("Settings", "AllowStateReapplyOnRemoval", config.GetValue("Settings", "AllowStateReapplyOnExpiry", false));
	}

	/// <summary>
	/// Saves the current settings and keybinds to disk.
	/// </summary>
	public void SaveSettings()
	{
		ConfigFile config = new();
		config.SetValue("Settings", "Fullscreen", FullscreenCheckbox.ButtonPressed);
		config.SetValue("Settings", "WindowScale", WindowScales[WindowSizeDropdown.Selected]);
		config.SetValue("Settings", "CanvasWidth", AspectWidths[AspectDropdown.Selected]);
		config.SetValue("Settings", "EdgePortraits", PortraitsDropdown.Selected == 1);
		config.SetValue("Settings", "PixelSnapping", PixelSnappingCheckbox.ButtonPressed);
		config.SetValue("Settings", "IntegerScaling", IntegerScalingCheckbox.ButtonPressed);
		config.SetValue("Settings", "MasterVolume", AudioServer.GetBusVolumeLinear(AudioServer.GetBusIndex("Master")));
		config.SetValue("Settings", "BGMVolume", AudioServer.GetBusVolumeLinear(AudioServer.GetBusIndex("BGM")));
		config.SetValue("Settings", "BGSVolume", AudioServer.GetBusVolumeLinear(AudioServer.GetBusIndex("BGS")));
		config.SetValue("Settings", "SFXVolume", AudioServer.GetBusVolumeLinear(AudioServer.GetBusIndex("SFX")));
		config.SetValue("Settings", "BattlelogSpeed", (int)BattlelogSpeedSlider.Value);
		config.SetValue("Settings", "ActionDelay", (int)ActionDelaySlider.Value);
		config.SetValue("Settings", "DialogueSpeed", DialogueSpeedSlider.Value);
		config.SetValue("Settings", "SelectionHoldTime", SelectionHoldTimeSlider.Value);
		config.SetValue("Settings", "SelectionChangeSpeed", SelectionChangeSpeedSlider.Value);
		foreach ((string key, CheckBox box, bool _) in CheckboxSettings)
			config.SetValue("Settings", key, box.ButtonPressed);
		foreach ((string key, CheckBox box) in RuleSettings)
			config.SetValue("Settings", key, box.ButtonPressed);
		config.SetValue("Settings", "LastSelectedPreset", LastSelectedPreset ?? "");
		config.SetValue("Settings", "TitleBGM", TitleBGM);
		config.SetValue("Settings", "TitleBGMLoopPoint", TitleBGMLoopPoint);

		config.SetValue("Keybinds", "RestartHoldTime", RestartHoldTimeSlider.Value);
		config.SetValue("Keybinds", "SpeedUpMultiplier", SpeedUpSlider.Value);
		config.SetValue("Keybinds", "TouchDPadSize", DPadSizeSlider.Value);
		config.SetValue("Keybinds", "TouchSwapConfirmBack", SwapConfirmBackCheckbox.ButtonPressed);
		foreach (Node node in KeybindGrid.GetChildren())
		{
			if (node is KeybindButton keybind)
			{
				config.SetValue("Keybinds", keybind.AssociatedAction, OS.GetKeycodeString(keybind.CurrentKey));
				config.SetValue("ControllerBinds", keybind.AssociatedAction, ControllerBinding.Serialize(keybind.CurrentControllerBinding));
			}
		}
		
		string text = config.EncodeToText();
		string failure;
		using (FileAccess file = FileAccess.Open(SettingsPath + ".tmp", FileAccess.ModeFlags.Write))
			failure = file == null ? FileAccess.GetOpenError().ToString() : file.StoreString(text) ? null : file.GetError().ToString();
		failure ??= PresetManager.ReplaceFile(SettingsPath + ".tmp", SettingsPath, System.Text.Encoding.UTF8.GetByteCount(text));
		if (failure != null)
			GD.PrintErr($"Failed to save settings: {failure}");
	}

	/// <summary>
	/// Retrieves the currently bound <see cref="Key"/> for a Godot <see cref="action"/>.
	/// </summary>
	/// <param name="action">The Godot action to get the key for.</param>
	/// <returns>The currently bound <see cref="Key"/>, or <see cref="Key.Unknown"/> if no key is bound.</returns>
	public Key GetKeybindForAction(string action)
	{
		foreach (Node node in KeybindGrid.GetChildren())
		{
			if (node is KeybindButton keybind && keybind.AssociatedAction == action)
				return keybind.CurrentKey;
		}
		return Key.Unknown;
	}

	/// <summary>Returns the keyboard and controller labels for an action's on-screen prompt.</summary>
	public string GetBindingDisplayForAction(string action)
	{
		foreach (Node node in KeybindGrid.GetChildren())
		{
			if (node is KeybindButton keybind && keybind.AssociatedAction == action)
				return keybind.GetBindingDisplayName();
		}
		return "Unbound";
	}

	private const string SettingsPath = "user://settings.cfg";
	private static readonly int[] AspectWidths = [0, 640, 768, 852, 1120];
	private static readonly int[] WindowScales = [1, 2];
	private Window.ModeEnum LastWindowMode;

	// the chosen canvas at the given whole-number scale, reduced until it fits on the screen
	private static Vector2I CanvasWindowSize(int width, int scale)
	{
		Vector2I screen = DisplayServer.ScreenGetUsableRect().Size;
		bool known = screen.X > 0 && screen.Y > 0;
		int WidthAt(int s)
		{
			if (width > 0)
				return width;
			int fit = known ? Math.Clamp(screen.X / s, DisplayLayout.MinWidth, DisplayLayout.MaxWidth) : DisplayLayout.MinWidth;
			return fit - fit % 2;
		}
		while (scale > 1 && known && (WidthAt(scale) * scale > screen.X || DisplayLayout.LogicalHeight * scale > screen.Y))
			scale--;
		return new Vector2I(WidthAt(scale) * scale, DisplayLayout.LogicalHeight * scale);
	}

	private void LockWindowSize(bool locked)
	{
		WindowSizeDropdown.Disabled = locked;
		WindowSizeDropdown.FocusMode = locked ? FocusModeEnum.None : FocusModeEnum.All;
	}

	private void ApplyWindowedSize()
	{
		if (Platform.IsMobile)
			return;
		if (!IsWindowed())
			return;
		Window window = GetWindow();
		window.Size = CanvasWindowSize(AspectWidths[AspectDropdown.Selected], WindowScales[WindowSizeDropdown.Selected]);
		window.MoveToCenter();
	}

	private void ShowNote(string title, string message)
	{
		this.ShowNoteDialog(title, message);
	}

	private void SetBusVolume(string bus, float volume)
	{
		int index = AudioServer.GetBusIndex(bus);
		if (index == -1)
		{
			GD.PrintErr("Unknown audio bus: " + bus);
			return;
		}
		AudioServer.SetBusVolumeLinear(index, volume);
	}

	public static SettingsMenuManager Instance { get; private set; }

	private IReadOnlyList<(string Key, CheckBox Box, bool Default)> CheckboxSettings =>
	[
		("TextSkip", TextSkipCheckbox, true),
		("ShowFPS", ShowFPSCheckbox, true),
		("LogDebugMessages", LogDebugCheckbox, false),
		("PreventAccidentalRun", PreventRunCheckbox, false),
		("ShowMoreInfo", ShowMoreInfoCheckbox, false),
		("ShowStateIcons", ShowStateIconsCheckbox, false),
		("BlinkExpiringStateIcons", BlinkExpiringStateIconsCheckbox, false),
		("DelayPortraitChange", DelayPortraitChangeCheckbox, false),
		("EnemySelectionWrapping", EnemySelectionWrappingCheckbox, false),
		("PlayFinalDuet", PlayFinalDuetCheckbox, false),
		("EnableDebugDamage", EnableDebugDamageCheckbox, false),
		("AllowNoParty", AllowNoPartyCheckbox, false),
		("AllowNoEnemies", AllowNoEnemiesCheckbox, false)
	];

	internal IReadOnlyList<(string Key, CheckBox Box)> RuleSettings =>
	[
		("DisableDamageLimit", DisableDamageLimitCheckbox),
		("DisableStatLimit", DisableStatLimitCheckbox),
		("UseConsoleDef", UseConsoleDefCheckbox),
		("UseConsoleSpd", UseConsoleSpdCheckbox),
		("InfiniteBuffsDebuffs", InfiniteBuffsDebuffsCheckbox),
		("VertigoUsesAtk", VertigoUsesAtkCheckbox),
		("CombinedAccuracy", CombinedAccuracyCheckbox),
		("AllowStateReapplyOnRemoval", AllowStateReapplyOnRemovalCheckbox),
		("ToysUseEmotionDamage", ToysUseEmotionDamageCheckbox),
		("SpaceExHusbandReleaseEnergy", SpaceExHusbandReleaseEnergyCheckbox),
		("FollowupImmortalityBug", FollowupImmortalityBugCheckbox),
		("ReleaseEnergyAnyParty", ReleaseEnergyAnyPartyCheckbox),
		("PerTargetBuffTiers", PerTargetBuffTiersCheckbox),
		("AllowEnemyAbort", AllowEnemyAbortCheckbox)
	];

	internal IReadOnlyDictionary<string, bool> ActiveRuleOverrides { get; set; }

	private bool Rule(string key, CheckBox box)
	{
		return ActiveRuleOverrides != null && ActiveRuleOverrides.TryGetValue(key, out bool value) ? value : box.ButtonPressed;
	}

	// fake "setting" that tracks the last selected preset across restarts
	public string LastSelectedPreset { get; internal set; } = "";

	internal const string DefaultTitleBGM = "ow_cattail_fields";

	internal string TitleBGM { get; private set; } = DefaultTitleBGM;

	internal double TitleBGMLoopPoint { get; private set; }

	private double TitleTrackLoopPoint;

	internal string ResolvedTitleBGM
	{
		get
		{
			if (AudioManager.Instance.TryGetBGM(TitleBGM, out _))
				return TitleBGM;
			GD.PushWarning($"Unknown title music \"{TitleBGM}\", using {DefaultTitleBGM}");
			return DefaultTitleBGM;
		}
	}

	internal void PopulateTitleMusic()
	{
		TitleMusicDropdown.Clear();
		foreach (string bgm in AudioManager.Instance.GetAllBGM())
			TitleMusicDropdown.AddItem(bgm);
		string resolved = ResolvedTitleBGM;
		TitleMusicDropdown.Selected = TitleMusicDropdown.GetItemIndex(resolved);
		RefreshTitleLoopPoint(resolved);
	}

	internal void PlayTitleBGM()
	{
		string bgm = ResolvedTitleBGM;
		AudioManager.Instance.PlayBGM(bgm);
		if (bgm == TitleBGM && TitleBGMLoopPoint > 0)
			AudioManager.Instance.ForceSetBGMLoopOffset(TitleBGMLoopPoint);
	}

	private void RefreshTitleLoopPoint(string bgm)
	{
		TitleTrackLoopPoint = AudioManager.Instance.GetDefaultBGMLoopOffset(bgm);
		TitleLoopPointSpinBox.SetValueNoSignal(0);
		TitleLoopPointSpinBox.MaxValue = 0;
		TitleLoopPointSpinBox.MaxValue = AudioManager.Instance.TryGetBGM(bgm, out AudioStreamOggVorbis stream) ? stream.GetLength() : 0;
		TitleLoopPointSpinBox.SetValueNoSignal(TitleTrackLoopPoint);
		TitleTrackLoopPoint = TitleLoopPointSpinBox.Value;
		TitleLoopPointSpinBox.SetValueNoSignal(bgm == TitleBGM && TitleBGMLoopPoint > 0 ? TitleBGMLoopPoint : TitleTrackLoopPoint);
	}

	public bool ShowFPS => ShowFPSCheckbox.ButtonPressed;
	public bool LogDebug => LogDebugCheckbox.ButtonPressed;
	public bool PreventAccidentalRun => PreventRunCheckbox.ButtonPressed;
	public bool DisableDamageLimit => Rule("DisableDamageLimit", DisableDamageLimitCheckbox);
	public bool DisableStatLimit => Rule("DisableStatLimit", DisableStatLimitCheckbox);
	public bool ShowMoreInfo => ShowMoreInfoCheckbox.ButtonPressed;
	public bool ShowStateIcons => ShowStateIconsCheckbox.ButtonPressed;
	public bool BlinkExpiringStateIcons => BlinkExpiringStateIconsCheckbox.ButtonPressed;
	public bool DelayPortraitChange => DelayPortraitChangeCheckbox.ButtonPressed;
	public bool UseConsoleSpeed => Rule("UseConsoleSpd", UseConsoleSpdCheckbox);
	public bool UseConsoleDefense => Rule("UseConsoleDef", UseConsoleDefCheckbox);
	public bool InfiniteBuffsDebuffs => Rule("InfiniteBuffsDebuffs", InfiniteBuffsDebuffsCheckbox);
	public bool VertigoUsesAtk => Rule("VertigoUsesAtk", VertigoUsesAtkCheckbox);
	public bool ToysUseEmotionDamage => Rule("ToysUseEmotionDamage", ToysUseEmotionDamageCheckbox);
	public bool SpaceExHusbandReleaseEnergy => Rule("SpaceExHusbandReleaseEnergy", SpaceExHusbandReleaseEnergyCheckbox);
	public bool FollowupImmortalityBug => Rule("FollowupImmortalityBug", FollowupImmortalityBugCheckbox);
	public bool ReleaseEnergyAnyParty => Rule("ReleaseEnergyAnyParty", ReleaseEnergyAnyPartyCheckbox);
	public bool PerTargetBuffTiers => Rule("PerTargetBuffTiers", PerTargetBuffTiersCheckbox);
	public bool AllowEnemyAbort => Rule("AllowEnemyAbort", AllowEnemyAbortCheckbox);
	public bool EnableDebugDamage => EnableDebugDamageCheckbox.ButtonPressed;
	public bool AllowNoParty => AllowNoPartyCheckbox.ButtonPressed;
	public bool AllowNoEnemies => AllowNoEnemiesCheckbox.ButtonPressed;
	public bool CombinedAccuracy => Rule("CombinedAccuracy", CombinedAccuracyCheckbox);
	public bool AllowStateReapplyOnRemoval => Rule("AllowStateReapplyOnRemoval", AllowStateReapplyOnRemovalCheckbox);
	public int BattlelogSpeed => (int)BattlelogSpeedSlider.Value;
	public int ActionDelay => (int)ActionDelaySlider.Value;
	public double DialogueSpeed => DialogueSpeedSlider.Value;
	public bool InstantDialogue => DialogueSpeedSlider.Value >= DialogueSpeedSlider.MaxValue;
	public bool TextSkip => TextSkipCheckbox.ButtonPressed;
	public bool EnemySelectionWrapping => EnemySelectionWrappingCheckbox.ButtonPressed;
	public bool PlayFinalDuet => PlayFinalDuetCheckbox.ButtonPressed;
	public double SelectionHoldTime => SelectionHoldTimeSlider.Value;
	public double SelectionChangeSpeed => SelectionChangeSpeedSlider.Value;
	public double RestartHoldTime => RestartHoldTimeSlider.Value;
	public double SpeedUpMultiplier => SpeedUpSlider.Value;
	public double DPadSize => DPadSizeSlider.Value;
	public bool SwapConfirmBack => SwapConfirmBackCheckbox.ButtonPressed;

	[Export] private TextureRect Logo;
	[Export] private AnimatedSprite2D OmoriFace;
	[Export] private HSlider MasterSlider;
	[Export] private HSlider BGMSlider;
	[Export] private HSlider BGSSlider;
	[Export] private HSlider SFXSlider;
	[Export] private Button TestSFXButton;
	[Export] private CheckBox FullscreenCheckbox;
	[Export] private OptionButton WindowSizeDropdown;
	[Export] private OptionButton AspectDropdown;
	[Export] private OptionButton PortraitsDropdown;
	[Export] private CheckBox PixelSnappingCheckbox;
	[Export] private CheckBox IntegerScalingCheckbox;
	[Export] private Label KeyboardBindingHeader;
	[Export] private HSlider BattlelogSpeedSlider;
	[Export] private HSlider ActionDelaySlider;
	[Export] private HSlider DialogueSpeedSlider;
	[Export] private Label DialogueSpeedLabel;
	[Export] private CheckBox TextSkipCheckbox;
	[Export] private CheckBox ShowFPSCheckbox;
	[Export] private CheckBox LogDebugCheckbox;
	[Export] private CheckBox PreventRunCheckbox;
	[Export] private CheckBox DisableDamageLimitCheckbox;
	[Export] private CheckBox DisableStatLimitCheckbox;
	[Export] private CheckBox ShowMoreInfoCheckbox;
	[Export] private CheckBox ShowStateIconsCheckbox;
	[Export] private CheckBox BlinkExpiringStateIconsCheckbox;
	[Export] private CheckBox DelayPortraitChangeCheckbox;
	[Export] private CheckBox EnemySelectionWrappingCheckbox;
	[Export] private CheckBox PlayFinalDuetCheckbox;
	[Export] private HSlider SelectionHoldTimeSlider;
	[Export] private Label SelectionHoldTimeLabel;
	[Export] private HSlider SelectionChangeSpeedSlider;
	[Export] private Label SelectionChangeSpeedLabel;
	[Export] private CheckBox UseConsoleSpdCheckbox;
	[Export] private CheckBox UseConsoleDefCheckbox;
	[Export] private CheckBox InfiniteBuffsDebuffsCheckbox;
	[Export] private CheckBox VertigoUsesAtkCheckbox;
	[Export] private CheckBox ToysUseEmotionDamageCheckbox;
	[Export] private CheckBox SpaceExHusbandReleaseEnergyCheckbox;
	[Export] private CheckBox FollowupImmortalityBugCheckbox;
	[Export] private CheckBox ReleaseEnergyAnyPartyCheckbox;
	[Export] private CheckBox PerTargetBuffTiersCheckbox;
	[Export] private CheckBox AllowEnemyAbortCheckbox;
	[Export] private CheckBox EnableDebugDamageCheckbox;
	[Export] private CheckBox AllowNoPartyCheckbox;
	[Export] private CheckBox AllowNoEnemiesCheckbox;
	[Export] private CheckBox CombinedAccuracyCheckbox;
	[Export] private CheckBox AllowStateReapplyOnRemovalCheckbox;
	[Export] private HSlider RestartHoldTimeSlider;
	[Export] private Label RestartHoldTimeLabel;
	[Export] private HSlider SpeedUpSlider;
	[Export] private Label SpeedUpLabel;
	[Export] private Control TouchControls;
	[Export] private HSlider DPadSizeSlider;
	[Export] private Label DPadSizeLabel;
	[Export] private CheckBox SwapConfirmBackCheckbox;
	[Export] private GridContainer KeybindGrid;
	[Export] private Button ResetKeybindsButton;
	[Export] private Button BackButton;
	[Export] private VBoxContainer MainControls;
	[Export] private TabContainer SettingsTabs;
	[Export] private OptionButton TitleMusicDropdown;
	[Export] private SpinBox TitleLoopPointSpinBox;
	[Export] private Button TitleLoopSetCurrentButton;
}
