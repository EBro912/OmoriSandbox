using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Godot;
using OmoriSandbox.Animation;
using OmoriSandbox.Extensions;
using OmoriSandbox.Modding;

namespace OmoriSandbox.Editor;

internal partial class MainMenuManager : Node
{
	private static readonly HashSet<Key> DeviceKeys =
	[
		Key.Back, Key.Volumeup, Key.Volumedown, Key.Volumemute, Key.Mediaplay, Key.Mediastop,
		Key.Mediaprevious, Key.Medianext, Key.Mediarecord, Key.Standby, Key.Unknown, Key.None,
	];
	private int ActiveController = -1;
	internal InputMode CurrentInputMode { get; private set; }
	internal bool UsingController => CurrentInputMode == InputMode.Controller;

	public override void _Ready()
	{
		Instance = this;
		ResetInputMode();
		GetWindow().WindowInput += TrackInputDevice;
		Input.JoyConnectionChanged += OnJoyConnectionChanged;
	}

	internal void ResetInputMode()
	{
		CurrentInputMode = Platform.IsMobile ? InputMode.Touch : InputMode.KeyboardMouse;
		ActiveController = -1;
	}

	public override void _ExitTree()
	{
		GetWindow().WindowInput -= TrackInputDevice;
		Input.JoyConnectionChanged -= OnJoyConnectionChanged;
	}

	private void TrackInputDevice(InputEvent @event)
	{
		if (@event is InputEventKey or InputEventJoypadButton or InputEventJoypadMotion or InputEventMouseButton or InputEventScreenTouch)
			ModListScroll.FollowFocus = @event is not (InputEventMouseButton or InputEventScreenTouch);
		switch (@event)
		{
			case InputEventJoypadButton { Pressed: true }:
			case InputEventJoypadMotion motion when Mathf.Abs(motion.AxisValue) >= 0.75f:
				ActiveController = @event.Device;
				CurrentInputMode = InputMode.Controller;
				break;
			case InputEventKey { Pressed: true, Echo: false } key when !Platform.IsMobile || !DeviceKeys.Contains(key.Keycode):
			case InputEventMouseButton { Pressed: true } mouseButton when mouseButton.Device != InputEvent.DeviceIdEmulation || !Platform.IsMobile:
			case InputEventMouseMotion mouse when mouse.Relative != Vector2.Zero && (mouse.Device != InputEvent.DeviceIdEmulation || !Platform.IsMobile):
				ActiveController = -1;
				CurrentInputMode = InputMode.KeyboardMouse;
				break;
			case InputEventScreenTouch { Pressed: true }:
			case InputEventScreenDrag:
				ActiveController = -1;
				CurrentInputMode = Platform.IsMobile ? InputMode.Touch : InputMode.KeyboardMouse;
				break;
		}
	}

	private void OnJoyConnectionChanged(long device, bool connected)
	{
		if (!connected && device == ActiveController)
			ResetInputMode();
	}

	public override void _Process(double delta)
	{
		Window window = GetWindow().GetLastExclusiveWindow() ?? GetWindow();
		Control focus = window.GuiGetFocusOwner();
		// check if the user has swapped to controller input and grab focus
		if (focus != null && focus is not (LineEdit or TextEdit) &&
		    focus.HasFocus(ignoreHiddenFocus: true) != UsingController)
			focus.GrabFocus(hideFocus: !UsingController);
	}

	public override void _Input(InputEvent @event)
	{
		if (ModDetailsView.IsVisibleInTree() && (@event.IsActionPressed("ui_up") || @event.IsActionPressed("ui_down")))
		{
			ModDetailsScroll.ScrollVertical += (@event.IsActionPressed("ui_down") ? 3 : -3) * (ModDetailsText.GetLineHeight() + ModDetailsText.GetThemeConstant("line_spacing"));
			GetViewport().SetInputAsHandled();
			return;
		}
		if (!MainMenu.Visible || KeybindButton.IsCapturing || !ControllerBinding.IsController(@event) ||
		    !(@event is InputEventJoypadButton { Pressed: true } ||
		      @event is InputEventJoypadMotion motion && Mathf.Abs(motion.AxisValue) >= 0.75f))
			return;
		if (GetViewport().GuiGetFocusOwner() is { } focus && focus.IsVisibleInTree())
			return;
		Control first = Settings.Visible ? Settings.GetNode<Button>("BackButton") :
			CreditsPanel.Visible ? CreditsBackButton : ModListParent.Visible ? ModsMenuBack : PlayButton.Visible ? PlayButton : LoadExistingButton;
		first.GrabFocus();
		GetViewport().SetInputAsHandled();
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (!MainMenu.Visible || KeybindButton.IsCapturing || !ControllerBinding.IsController(@event) ||
		    !@event.IsActionPressed("ui_cancel"))
			return;
		if (!TitleBack())
			return;
		GetViewport().SetInputAsHandled();
	}

	private bool TitleBack()
	{
		if (ModListParent.Visible)
			ModsMenuBack.Press();
		else if (Settings.Visible)
			Settings.Close();
		else if (CreditsPanel.Visible)
			CreditsBackButton.Press();
		else if (QuitButton.Text == "Back")
			QuitButton.Press();
		else
			return false;
		return true;
	}

	internal bool GoBack()
	{
		if (KeybindButton.IsCapturing)
			return false;
		if (GetWindow().GetEmbeddedSubwindows().LastOrDefault(window => window is PopupMenu) is { } dropdown)
		{
			dropdown.Notification((int)NotificationWMCloseRequest);
			return true;
		}
		if (GetWindow().GetLastExclusiveWindow() is AcceptDialog dialog)
		{
			dialog.Notification((int)NotificationWMCloseRequest);
			return true;
		}
		if (Editor.Visible)
		{
			EditorManager.Instance.RequestReturn();
			return true;
		}
		return MainMenu.Visible && TitleBack();
	}

	public void Init()
	{
		VersionLabel.Text = GameManager.Version;
		
		SettingsMenuManager.Instance.PlayTitleBGM();
		PlayButton.GrabFocus(hideFocus: !UsingController);
		if (Platform.IsMobile)
			SetQuitButtonBack(false);
		ApplyModFolderButtonMode();
		Settings.VisibilityChanged += () =>
		{
			if (!Settings.Visible && !CreditsPanel.Visible)
			{
				SetTitleExtrasVisible(true);
				CreditsButton.GetParent<Control>().Visible = true;
			}
			if (!Settings.Visible && MainMenu.Visible && MainControls.Visible)
				SettingsButton.GrabFocus(hideFocus: !UsingController);
		};

		PlayButton.Pressed += () =>
		{
			if (TitlePresetDropdown.Selected == -1)
			{
				this.ShowNoteDialog("No Presets", "You don't have any presets yet.\nSelect Editor, then Normal or Boss Rush to make one.");
				return;
			}

			string presetName = TitlePresetDropdown.GetItemText(TitlePresetDropdown.Selected);
			if (!PresetManager.Instance.TryGetPreset(presetName, out BattlePreset preset))
			{
				GD.PrintErr($"Preset {presetName} not found.");
				return;
			}

			LastLoadedPreset = presetName;
			SettingsMenuManager.Instance.LastSelectedPreset = presetName;
			SettingsMenuManager.Instance.SaveSettings();
			if (GameManager.Instance.LoadBattlePreset(preset, (int)StageSelectorSpinBox.Value - 1))
				MainMenu.Visible = false;
		};

		ConfigureButton.Pressed += () =>
		{
			PlayButton.Visible = false;
			EditorSettingsContainer.Visible = false;
			LoadExistingButton.Visible = true;
			NewPresetContainer.Visible = true;
			SetQuitButtonBack(true);
		};

		NormalPresetButton.Pressed += () =>
		{
			EditorManager.Instance.SetEditorMode(GameModeType.Normal);
			EnterEditor();
		};

		BossRushPresetButton.Pressed += () =>
		{
			EditorManager.Instance.SetEditorMode(GameModeType.BossRush);
			EnterEditor();
		};

		LoadExistingButton.Pressed += () =>
		{
			if (TitlePresetDropdown.Selected == -1)
			{
				this.ShowNoteDialog("No Presets", "You don't have any presets yet.\nSelect Normal or Boss Rush to make one.");
				return;
			}
			EditorManager.Instance.LoadPreset(TitlePresetDropdown.Selected);
			EnterEditor();
		};

		SettingsButton.Pressed += () =>
		{
			MainControls.Visible = false;
			Logo.Visible = false;
			OmoriFace.Visible = false;
			SetTitleExtrasVisible(false);
			CreditsButton.GetParent<Control>().Visible = false;
			Settings.Visible = true;
		};

		CreditsButton.Pressed += () =>
		{
			MainControls.Visible = false;
			Logo.Visible = false;
			OmoriFace.Visible = false;
			SetTitleExtrasVisible(false);
			CreditsPanel.Visible = true;
			CreditsButton.GetParent<Control>().Visible = false;
		};

		CreditsBackButton.Pressed += () =>
		{
			MainControls.Visible = true;
			Logo.Visible = true;
			OmoriFace.Visible = true;
			CreditsPanel.Visible = false;
			SetTitleExtrasVisible(true);
			CreditsButton.GetParent<Control>().Visible = true;
			CreditsButton.GrabFocus(hideFocus: !UsingController);
		};

		QuitButton.Pressed += () =>
		{
			if (QuitButton.Text == "Back")
			{
				PlayButton.Visible = true;
				EditorSettingsContainer.Visible = true;
				LoadExistingButton.Visible = false;
				NewPresetContainer.Visible = false;
				SetQuitButtonBack(false);
			}
			else
			{
				GetTree().Quit();
			}
		};

		ModFolderButton.Pressed += () =>
		{
			if (Platform.Mobile == MobileOs.IOS)
			{
				ShowModDetails("Adding Mods", "1. Open the Files app and go to On My iPhone (or On My iPad) > OmoriSandbox > mods.\n2. Copy the mod's .zip, or its folder, into mods. A folder's files must be directly inside it: mods/MyMod/mod.json.\n3. Return to OmoriSandbox. The mod loads while the title screen is showing.\n\nTo remove or update a mod, delete its folder from mods in the Files app, then close OmoriSandbox completely and open it again.\nC# mods (folders with .dll files) aren't supported on mobile.");
				return;
			}
			if (Platform.Mobile == MobileOs.Android)
			{
				ModZipDialog.PopupFileDialog();
				return;
			}
			Error error = OS.ShellOpen(ProjectSettings.GlobalizePath("user://mods"));
			if (error != Error.Ok)
			{
				GD.PrintErr("Failed to open mods folder");
			}
		};

		ModsMenuBack.Pressed += () =>
		{
			if (ModDetailsView.Visible)
				ReturnToModList();
			else
				CloseModsMenu();
		};
		ModZipDialog.FileSelected += path => WithImportNote(() => ImportModZip(path));

		ShowModsButton.Pressed += OpenModsMenu;

		GithubButton.Pressed += () =>
		{
			Error error = OS.ShellOpen("https://github.com/EBro912/OmoriSandbox");
			if (error != Error.Ok)
			{
				GD.PrintErr("Failed to open Github link");
			}
		};

		TitlePresetDropdown.ItemSelected += index =>
		{
			if (index == -1)
				return;
			UpdateStageSelectorVisiblity((int)index);
			// remember the selection across game restarts
			SettingsMenuManager.Instance.LastSelectedPreset = TitlePresetDropdown.GetItemText((int)index);
			SettingsMenuManager.Instance.SaveSettings();
		};

		TitleReloadPresetsButton.Pressed += () => EditorManager.Instance.ReloadPresets();
	}

	// re-selects the preset remembered in the settings
	// if the preset no longer exists, the first option is chosen
	public void RestoreLastSelectedPreset()
	{
		string saved = SettingsMenuManager.Instance.LastSelectedPreset;
		if (string.IsNullOrEmpty(saved))
			return;

		int index = TitlePresetDropdown.GetItemIndex(saved);
		if (index == -1)
			return;

		TitlePresetDropdown.Selected = index;
		UpdateStageSelectorVisiblity(index);
	}

	internal bool IsTitleShowing => MainMenu.Visible;

	internal string SelectedTitlePreset => TitlePresetDropdown.Selected == -1 ? "" : TitlePresetDropdown.GetItemText(TitlePresetDropdown.Selected);

	internal void SelectTitlePreset(string name)
	{
		if (TitlePresetDropdown.ItemCount == 0)
		{
			StageSelectorParent.Visible = false;
			return;
		}
		int index = Mathf.Max(0, TitlePresetDropdown.GetItemIndex(name));
		TitlePresetDropdown.Selected = index;
		UpdateStageSelectorVisiblity(index, StageSelectorParent.Visible && TitlePresetDropdown.GetItemText(index) == StageSelectorPreset);
	}

	private void SetTitleExtrasVisible(bool visible)
	{
		ModsLoaded.Visible = visible;
		ShowModsButton.Visible = visible;
	}

	private void OpenModsMenu()
	{
		MainControls.Visible = false;
		Logo.Visible = false;
		OmoriFace.Visible = false;
		SetTitleExtrasVisible(false);
		CreditsButton.GetParent<Control>().Visible = false;
		ShowModList();
		ModListParent.Visible = true;
		FocusModsMenu();
	}

	private void CloseModsMenu()
	{
		ModListParent.Visible = false;
		MainControls.Visible = true;
		Logo.Visible = true;
		OmoriFace.Visible = true;
		SetTitleExtrasVisible(true);
		CreditsButton.GetParent<Control>().Visible = true;
		ShowModsButton.GrabFocus(hideFocus: !UsingController);
	}

	private void ShowModList()
	{
		SetModsMenuStatus("");
		ModDetailsView.Visible = false;
		ModListView.Visible = true;
	}

	private void ReturnToModList()
	{
		ShowModList();
		if (IsInstanceValid(ModListFocus) && ModListFocus.IsVisibleInTree())
			ModListFocus.GrabFocus(hideFocus: !UsingController);
		else
			FocusModsMenu();
	}

	private void FocusModsMenu()
	{
		ModListEntry first = ModList.GetChildren().OfType<ModListEntry>().FirstOrDefault(entry => entry.Visible);
		if (first != null)
			first.FocusRow(!UsingController);
		else
			ModFolderButton.GrabFocus(hideFocus: !UsingController);
	}

	private void SetModsMenuStatus(string text, Color? color = null)
	{
		ModsMenuStatus.Text = text;
		if (color is { } value)
			ModsMenuStatus.AddThemeColorOverride("font_color", value);
		else
			ModsMenuStatus.RemoveThemeColorOverride("font_color");
	}

	private void EnterEditor()
	{
		AudioManager.Instance.StopBGM();
		MainMenu.Visible = false;
		Editor.Visible = true;
	}

	internal ModListEntry AddModListEntry(string key, ModMetadata data, Texture2D icon, ModLoadReport report)
	{
		ModListEntry entry = NewModListEntry(key);
		entry.SetData(data);
		if (icon != null)
			entry.SetIcon(icon);
		if (report.HasErrors)
			entry.MarkErrors();
		entry.Details = report.Details();
		entry.DetailsPressed += () => ShowModDetails($"{data.Name} v{data.Version}", entry.Details, entry.StatusColor);
		entry.RemovePressed += () => ConfirmRemove(entry, data.Name);
		return entry;
	}

	internal ModListEntry AddFailedModEntry(string key, string title, string reason, string author = null)
	{
		ModListEntry entry = NewModListEntry(key);
		entry.MarkFailed(title, reason, author);
		entry.DetailsPressed += () => ShowModDetails(title, reason, entry.StatusColor);
		entry.RemovePressed += () => ConfirmRemove(entry, key);
		return entry;
	}

	internal void ShowModDetails(string title, string text, Color? color = null)
	{
		if (!ModListParent.Visible)
			OpenModsMenu();
		if (ModListView.Visible)
			ModListFocus = GetViewport().GuiGetFocusOwner();
		SetModsMenuStatus(title, color);
		ModDetailsText.Text = text;
		ModDetailsScroll.ScrollVertical = 0;
		ModListView.Visible = false;
		ModDetailsView.Visible = true;
		ModsMenuBack.GrabFocus(hideFocus: !UsingController);
	}

	internal void ApplyModFolderButtonMode()
	{
		ModFolderButton.Text = Platform.Mobile switch
		{
			MobileOs.IOS => "How to Add Mods",
			MobileOs.Android => "Import Mod (.zip)",
			_ => "Open Mods Folder"
		};
	}

	internal void ImportModZip(string path)
	{
		string error = ModArchive.CopyToStaging(path, StagedZip, ModArchiveLimits.Current.MaxArchiveBytes);
		ModArchiveInfo info = error == null ? ModArchive.Inspect(StagedZip, ModArchiveLimits.Current) : null;
		if (error != null || !info.Success)
		{
			DirAccess.RemoveAbsolute(StagedZip);
			ShowImportError(error ?? info.Error);
			return;
		}
		string id = info.Metadata.Id;
		string zipName = (info.TopFolder ?? LeadingDot().Replace(UnsafeFileNameCharacter().Replace(id, "_"), "_")) + ".zip";
		string folderName = ModInstaller.FolderNameFor(info, zipName);
		string installed = ModInstaller.Default.FindInstalledDir(id);
		string loadedFrom = ModManager.Instance.LoadedFolderOf(id);
		if (folderName != installed && DirAccess.DirExistsAbsolute($"user://mods/{folderName}"))
		{
			DirAccess.RemoveAbsolute(StagedZip);
			ShowImportError(ModInstaller.NameTaken(folderName));
			return;
		}
		if (installed != null)
		{
			this.ShowChoiceDialog("Mod Already Installed", $"{DialogName(info.Metadata.Name)} is already installed.\nReplace it with v{info.Metadata.Version}?",
				"Replace", "Keep Existing", () => WithImportNote(() => InstallModZip(info, zipName, installed, loadedFrom)), () => DirAccess.RemoveAbsolute(StagedZip));
			return;
		}
		InstallModZip(info, zipName, null, loadedFrom);
	}

	private void ShowImportError(string reason) => ShowModDetails("Couldn't Import Mod", reason, Colors.OrangeRed);

	private async void WithImportNote(Action work)
	{
		SetModsMenuStatus("Importing...");
		// give enough frames for the status to appear
		for (int i = 0; i < 3; i++)
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		work();
		if (ModsMenuStatus.Text == "Importing...")
			SetModsMenuStatus("");
	}

	private void InstallModZip(ModArchiveInfo info, string zipName, string installed, string loadedFrom)
	{
		try
		{
			File.Move(ProjectSettings.GlobalizePath(StagedZip), ProjectSettings.GlobalizePath($"user://mods/{zipName}"), true);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			DirAccess.RemoveAbsolute(StagedZip);
			ShowImportError($"Couldn't install: {ex.Message}");
			return;
		}
		string name = DialogName(info.Metadata.Name);
		ZipResult result = ModInstaller.Default.InstallZip(zipName, ModArchiveLimits.Current, installed);
		RemoveModEntry(zipName);
		if (result.Outcome != ZipOutcome.Installed)
		{
			DirAccess.RemoveAbsolute($"user://mods/{zipName}");
			ShowImportError(result.Reason);
			return;
		}
		if (loadedFrom != null)
		{
			ModManager.Instance.SetTried(result.FolderName, true);
			FindModEntry(loadedFrom)?.MarkPending("Updates when you reopen the game");
			this.ShowNoteDialog("Mod Imported", $"{name} v{info.Metadata.Version} will replace the installed\nversion when you reopen the game.");
			return;
		}
		if (installed != null)
		{
			RemoveModEntry(installed);
			ModManager.Instance.SetTried(installed, false);
		}
		ModManager.Instance.SetTried(result.FolderName, false);
		ModManager.Instance.LoadNewMods();
		SettingsMenuManager.Instance.PopulateTitleMusic();
		EditorManager.Instance.RefreshModLists();
		if (ModManager.Instance.IsLoaded(info.Metadata.Id))
			this.ShowNoteDialog("Mod Imported", $"{name} v{info.Metadata.Version} is ready to use.");
		else
			ShowImportError(FindModEntry(result.FolderName)?.Details);
	}

	private void ConfirmRemove(ModListEntry entry, string name)
	{
		string note = entry.IsFailed ? "" : "\nIt will be removed when you reopen the game.";
		this.ShowChoiceDialog("Remove Mod", $"Remove {DialogName(name)}?{note}", "Remove", "Cancel", () => RemoveMod(entry), null);
	}

	private void RemoveMod(ModListEntry entry)
	{
		string key = entry.Key;
		bool zip = entry.IsFailed && key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
		string error = zip ? ModInstaller.Default.RemoveZip(key) : ModInstaller.Default.RemoveFolder(key);
		if (error != null)
		{
			ShowModDetails("Couldn't Remove Mod", error, Colors.OrangeRed);
			return;
		}
		if (!entry.IsFailed)
		{
			entry.MarkPending("Removed when you reopen the game");
			return;
		}
		RemoveModEntry(key);
		if (!zip)
			ModManager.Instance.SetTried(key, false);
	}

	private static string DialogName(string name) => name.Length > 40 ? name[..40] + "…" : name;

	internal ModListEntry FindModEntry(string key)
	{
		return ModList.GetChildren().OfType<ModListEntry>().FirstOrDefault(entry => entry.Key == key);
	}

	internal void RemoveModEntry(string key)
	{
		ModListEntry entry = FindModEntry(key);
		if (entry == null)
			return;
		if (UsingController && GetViewport().GuiGetFocusOwner() is { } focus && entry.IsAncestorOf(focus))
		{
			int index = entry.GetIndex();
			if (index + 1 < ModList.GetChildCount())
				ModList.GetChild<ModListEntry>(index + 1).FocusRow(false);
			else if (index > 0)
				ModList.GetChild<ModListEntry>(index - 1).FocusRow(false);
			else
				ModFolderButton.GrabFocus();
		}
		entry.GetParent().RemoveChild(entry);
		entry.QueueFree();
	}

	private ModListEntry NewModListEntry(string key)
	{
		RemoveModEntry(key);
		ModListEntry entry = ModListEntry.Instantiate<ModListEntry>();
		entry.Key = key;
		ModList.AddChild(entry);
		entry.ShowRemove(Platform.Mobile == MobileOs.Android && key != "custom");
		return entry;
	}

	public void UpdateModsLoaded(int count, int total)
	{
		ModsLoaded.Text = $"{count} mod{(count != 1 ? "s" : "")} loaded ({total} installed)";
		ModsMenuCount.Text = ModsLoaded.Text;
	}

	public void ClearPresetDropdown()
	{
		TitlePresetDropdown.Clear();
	}

	public void PopulatePresetDropdown(string entry)
	{
		TitlePresetDropdown.AddItem(entry);
	}

	public void ReturnToTitle()
	{
		int index = TitlePresetDropdown.GetItemIndex(LastLoadedPreset);
		if (index > -1)
		{
			TitlePresetDropdown.Selected = index;
			UpdateStageSelectorVisiblity(index);
			SettingsMenuManager.Instance.LastSelectedPreset = LastLoadedPreset;
			SettingsMenuManager.Instance.SaveSettings();
		}

		AnimationManager.Instance.StopAllAnimations();
		GameManager.Instance.HideBattleScene();
		SettingsMenuManager.Instance.PlayTitleBGM();
		PlayButton.Visible = true;
		EditorSettingsContainer.Visible = true;
		LoadExistingButton.Visible = false;
		NewPresetContainer.Visible = false;
		SetQuitButtonBack(false);
		MainMenu.Visible = true;
		Editor.Visible = false;
		PlayButton.GrabFocus(hideFocus: !UsingController);
		GameManager.Instance.DiscordManager.SetMainMenu();
		BattleManager.SetSpeed(1d);
	}

	private void SetQuitButtonBack(bool back)
	{
		QuitButton.Text = back ? "Back" : "Quit";
		QuitButton.Visible = back || !Platform.IsMobile;
	}

	private void UpdateStageSelectorVisiblity(int index, bool keepStage = false)
	{
		string selected = TitlePresetDropdown.GetItemText(index);
		StageSelectorPreset = selected;
		if (PresetManager.Instance.TryGetPreset(selected, out BattlePreset preset))
		{
			if (preset.Type is GameModeType.BossRush)
			{
				StageSelectorParent.Visible = true;
				StageSelectorSpinBox.MaxValue = preset.Stages.Count;
				if (!keepStage)
					StageSelectorSpinBox.Value = 1;
			}
			else
			{
				StageSelectorParent.Visible = false;
			}
		}
	}

	[GeneratedRegex("[^A-Za-z0-9 _.-]")]
	private static partial Regex UnsafeFileNameCharacter();

	[GeneratedRegex(@"^\.")]
	private static partial Regex LeadingDot();

	public static MainMenuManager Instance;
	public string LastLoadedPreset = "";
	private string StageSelectorPreset;
	private Control ModListFocus;
	private const string StagedZip = "user://mods/" + ModInstaller.Importing;

	[Export] private Label VersionLabel;
	[Export] private TextureRect Logo;
	[Export] private AnimatedSprite2D OmoriFace; 
	[Export] private PackedScene ModListEntry;
	[Export] private Panel ModListParent;
	[Export] private Button ShowModsButton;
	[Export] private CanvasLayer MainMenu;
	[Export] private CanvasLayer Editor;
	[Export] private Button PlayButton;
	[Export] private Button ConfigureButton;
	[Export] private Button SettingsButton;
	[Export] private Button QuitButton;
	[Export] private VBoxContainer MainControls;
	[Export] private SettingsMenuManager Settings;
	[Export] private HBoxContainer EditorSettingsContainer;
	[Export] private HBoxContainer NewPresetContainer;
	[Export] private Button LoadExistingButton;
	[Export] private Button NormalPresetButton;
	[Export] private Button BossRushPresetButton;
	[Export] private Button ModFolderButton;
	[Export] private Label ModsLoaded;
	[Export] private Button GithubButton;
	[Export] private Button CreditsButton;
	[Export] private Button CreditsBackButton;
	[Export] private Panel CreditsPanel;
	[Export] private OptionButton TitlePresetDropdown;
	[Export] private HBoxContainer StageSelectorParent;
	[Export] private SpinBox StageSelectorSpinBox;
	[Export] private Label ModsMenuStatus;
	[Export] private Label ModsMenuCount;
	[Export] private VBoxContainer ModList;
	[Export] private ScrollContainer ModListScroll;
	[Export] private Control ModListView;
	[Export] private Control ModDetailsView;
	[Export] private ScrollContainer ModDetailsScroll;
	[Export] private Label ModDetailsText;
	[Export] private Button ModsMenuBack;
	[Export] private FileDialog ModZipDialog;
	[Export] private Button TitleReloadPresetsButton;
}
