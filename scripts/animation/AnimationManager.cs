using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OmoriSandbox.Actors;
using OmoriSandbox.Extensions;
using OmoriSandbox.Menu;
using OmoriSandbox.Modding;
using FileAccess = Godot.FileAccess;

namespace OmoriSandbox.Animation;

/// <summary>
/// Handles all animation related functionality, including playing animations and screen shake.
/// </summary>
public partial class AnimationManager : Node
{
	/// <summary>
	/// Fired whenever all animations finish playing.
	/// </summary>
	[Signal]
	public delegate void AnimationFinishedEventHandler();

	[Export] private Node2D BattlebackRoot;
	[Export] private Node2D EnemyAnimations;
	[Export] private PackedScene ReleaseEnergyScene;
	[Export] private PackedScene ReleaseEnergyBasilScene;
	[Export] private PackedScene RedHandsScene;
	[Export] private PackedScene FlowerCrownScene;
	[Export] private PackedScene OmoriSpecialAnimationScene;
	[Export] private PackedScene BasilSpecialAnimationScene;
	[Export] private PackedScene PhotographScene;
	[Export] private PackedScene SnaleyScene;
	[Export] private PackedScene HumphreySwarmScene;
	[Export] private PackedScene EncoreScene;
	[Export] private PackedScene CherishScene;
	[Export] private PackedScene SuccumbScene;
	[Export] private Node2D Pictures;
	[Export] private PackedScene HumphreySwallowScene;
	[Export] private PackedScene HumphreyFaceSwallowScene;
	[Export] private PackedScene PerfectheartOverlaySprite;
	[Export] private PackedScene OmoriIntroScene;
	[Export] private Node2D PerfectheartOverlayParent;
	[Export] private Node2D FullScreenEffectNode;
	[Export] private ColorRect ScreenTint;
	[Export] private ColorRect Glitch;
	[Export] private Sprite2D PerfectheartOverlayDarken;
	[Export] private Sprite2D PerfectheartOverlay;
	private AnimatedSprite2D ReleaseEnergy;
	private AnimatedSprite2D ReleaseEnergyBasil;
	private AnimatedSprite2D RedHands;
	private AnimatedSprite2D FlowerCrown;
	private ColorRect Photograph;
	private Tween PhotographTween;
	private TextureRect Snaley;
	private TextureRect HumphreySwarm;
	private TextureRect Encore;
	private TextureRect Cherish;
	private TextureRect Succumb;
	private AnimatedSprite2D HumphreySwallow;
	private AnimatedSprite2D HumphreyFaceSwallow;
	internal ColorRect LivePhotograph => IsInstanceValid(Photograph) ? Photograph : null;
	private ColorRect ScreenTone;
	private ShaderMaterial ScreenToneMaterial;
	private Tween ScreenToneTween;
	private int ScreenToneRequests;
	private Vector4 CurrentTone;
	private ShaderMaterial UIToneMaterial;
	private ShaderMaterial UIToneAddMaterial;
	private ShaderMaterial UIDimMaterial;
	private bool BelowUI;
	private bool UIToneDimmed;
	private bool MessageDimOff;
	internal ShaderMaterial UIToneGrayMaterial { get; private set; }

	private Dictionary<int, RPGMAnimatedSprite> Animations = [];
	private readonly RegEx LayerRegex = RegEx.CreateFromString(@"(?i)<Layer:\s*(\d+)>");
	
	internal const float FPS = 15f;
	private float FrameDuration = 1f / FPS;
	private List<PlayingAnimation> PlayingAnimations = [];
	private readonly List<VideoStreamPlayer> PlayingVideos = [];
	private Tween ScreenTintTween;
	private readonly List<OmoriIntroSprite> IntroSprites = [];
	private static readonly Vector2 IntroOffset = new(-253f, -194.5f);
	private const int IntroGateFrame = 2;
	private const int IntroDelayFrames = 15;
	private const int IntroDrawingFrames = 10;
	private const int IntroLastDrawing = 21;

	internal BattleCamera Camera { get; } = new();
	private float Shake;
	private float ShakePwr;
	private float ShakeSpd;
	private int ShakeDuration;
	private float ShakeDirection = 1f;

	public static AnimationManager Instance { get; private set; }

	public override void _EnterTree()
	{
		Instance = this;
	}

	internal void Init()
	{
		CreateScreenTone();
		CreateUITone();
		PerfectheartOverlayParent.ChildEnteredTree += _ => SetPerfectheartOverlayVisible(true);
		PerfectheartOverlayParent.ChildExitingTree += _ => SetPerfectheartOverlayVisible(PerfectheartOverlayParent.GetChildCount() > 1);
		string data = FileAccess.GetFileAsString("res://animations/animations.json");
		List<AnimationInfo> animationData = JsonConvert.DeserializeObject<List<AnimationInfo>>(data);
		foreach (AnimationInfo info in animationData)
		{
			bool missingTexture = string.IsNullOrWhiteSpace(info.Texture);
			bool missingAltTexture = string.IsNullOrWhiteSpace(info.AltTexture);

			if (missingTexture && missingAltTexture)
				continue;

			RPGMAnimatedSprite animation = new(info.Id, info.Layer, info.Position,
				missingTexture ? null : ResourceLoader.Load<Texture2D>($"res://assets/animations/{info.Texture}.png"),
				missingAltTexture
					? null
					: ResourceLoader.Load<Texture2D>($"res://assets/animations/{info.AltTexture}.png"));

			foreach (float[][] frame in info.Frames)
			{
				List<Frame> frames = [];
				foreach (float[] f in frame)
				{
					frames.Add(FrameFromCell(f));
				}

				animation.CreateFrame(frames);
			}

			foreach (SFXInfo sfx in info.SFX)
			{
				animation.SetFrameSFX(sfx.Frame, new SFX(sfx.Name, sfx.Pitch, sfx.Volume));
			}

			foreach (ShakeInfo shake in info.Shake)
			{
				animation.SetFrameShake(shake.Frame, shake.Power, shake.Speed, shake.Duration);
			}

			foreach (int[] flash in info.Flash)
			{
				animation.SetFrameFlash(flash[0], flash[1], flash[2..6], flash[6]);
			}

			if (!Animations.TryAdd(info.Id, animation))
			{
				GD.PrintErr("Unable to add animation ID " + info.Id + ", is there a duplicate?");
			}
		}

		GD.Print($"Loaded {Animations.Count} animations");
	}

	internal void LoadModded(string root, string dir, ModLoadReport report)
	{
		string data = FileAccess.GetFileAsString($"user://mods/{root}/{dir}/Animations.json");
		List<RPGMakerAnimation> animationData = JsonConvert.DeserializeObject<List<RPGMakerAnimation>>(data);
		if (animationData == null)
		{
			report.Error("animations", "Animations.json", "Failed to parse file");
			return;
		}
		Dictionary<(string Path, int Hue), Texture2D> textures = [];
		int total = 0;
		int attempted = 0;
		foreach (RPGMakerAnimation animation in animationData)
		{
			if (animation == null)
			{
				report.Warn("animations", "Animations.json", "Skipping a null entry");
				continue;
			}
			try
			{
				bool missingTexture = string.IsNullOrEmpty(animation.Animation1Name);
				bool missingAltTexture = string.IsNullOrEmpty(animation.Animation2Name);
				if (missingTexture && missingAltTexture)
					continue;

				attempted++;
				if (Animations.ContainsKey(animation.Id))
				{
					report.Warn("animations", animation.Name, $"Skipping modded animation, ID {animation.Id} is already taken");
					report.CountSkipped();
					continue;
				}

				if (missingTexture)
					animation.Animation1Name = null;
				if (missingAltTexture)
					animation.Animation2Name = null;

				RPGMAnimatedSprite anim = ConvertAnimation(root, dir, animation, animation.Name, "modded", textures, report);
				if (anim == null)
					continue;

				Animations.Add(animation.Id, anim);
				report.CountLoaded();
				total++;
			}
			catch (Exception ex)
			{
				report.Error("animations", animation.Name ?? animation.Id.ToString(), $"Failed to convert: {ex.Message}");
				report.CountSkipped();
			}
		}

		GD.Print($"{root}: Converted {total}/{attempted} RPGM animations");
	}

	internal void LoadDeltaPatch(string root, string dir, ModLoadReport report)
	{
		string data = FileAccess.GetFileAsString($"user://mods/{root}/{dir}/Animations.jsond");
		if (string.IsNullOrEmpty(data))
		{
			report.Error("animations", "Animations.jsond", "Failed to read file");
			return;
		}

		JArray ops = JArray.Parse(data);
		Dictionary<(string Path, int Hue), Texture2D> textures = [];

		// group operations by animation ID
		Dictionary<int, List<JObject>> grouped = [];
		foreach (JToken op in ops)
		{
			string[] segments = op["path"].ToString().TrimStart('/').Split('/');
			if (int.TryParse(segments[0], out int id))
			{
				if (!grouped.TryGetValue(id, out List<JObject> list))
				{
					list = [];
					grouped[id] = list;
				}

				list.Add((JObject)op);
			}
			else
				WarnUnsupportedOperation("Animations.jsond", op, report);
		}

		int total = 0;
		int attempted = 0;
		foreach (var (id, operations) in grouped)
		{
			try
			{
				string name = null;
				int position = 1;
				string textureName = null;
				string altTextureName = null;
				int hue = 0;
				int altHue = 0;
				SortedDictionary<int, List<float[]>> frameData = [];
				Dictionary<int, SortedDictionary<int, float[]>> frameCellData = [];
				List<Timings> timingData = [];
				bool isWhole = false;

				foreach (JObject op in operations)
				{
					string[] segments = op["path"].ToString().TrimStart('/').Split('/');
					if (op["op"]?.ToString() is not (null or "add" or "replace"))
					{
						WarnUnsupportedOperation(id.ToString(), op, report);
						continue;
					}

					if (segments.Length == 1)
					{
						if (op["value"] is not JObject value)
						{
							WarnUnsupportedOperation(id.ToString(), op, report);
							continue;
						}

						RPGMakerAnimation whole = value.ToObject<RPGMakerAnimation>();
						isWhole = true;
						name = whole.Name;
						position = whole.Position;
						textureName = string.IsNullOrEmpty(whole.Animation1Name) ? null : whole.Animation1Name;
						altTextureName = string.IsNullOrEmpty(whole.Animation2Name) ? null : whole.Animation2Name;
						hue = whole.Animation1Hue;
						altHue = whole.Animation2Hue;
						SetFrames(whole.Frames ?? []);
						timingData = [..whole.Timings ?? []];
						continue;
					}

					switch (segments[1])
					{
						case "name":
							name = op["value"].ToString();
							break;
						case "animation1Name":
							textureName = op["value"].ToString();
							break;
						case "animation2Name":
							altTextureName = op["value"].ToString();
							break;
						case "animation1Hue":
							hue = op["value"].ToObject<int>();
							break;
						case "animation2Hue":
							altHue = op["value"].ToObject<int>();
							break;
						case "position":
							position = op["value"].ToObject<int>();
							break;
						case "frames" when segments.Length == 2 && op["value"] is JArray value:
							SetFrames(value.ToObject<float[][][]>());
							break;
						case "frames" when segments.Length == 3:
						{
							int frameIdx = int.Parse(segments[2]);
							float[][] cells = op["value"].ToObject<float[][]>();
							frameData[frameIdx] = [..cells];
							break;
						}
						case "frames" when segments.Length == 4:
						{
							int frameIdx = int.Parse(segments[2]);
							int cellIdx = int.Parse(segments[3]);
							float[] cell = op["value"].ToObject<float[]>();
							if (!frameCellData.TryGetValue(frameIdx, out SortedDictionary<int, float[]> cellDict))
							{
								cellDict = [];
								frameCellData[frameIdx] = cellDict;
							}

							cellDict[cellIdx] = cell;
							break;
						}
						case "timings" when segments.Length == 2 && op["value"] is JArray value:
							timingData = value.ToObject<List<Timings>>();
							break;
						case "timings" when segments.Length == 3:
							timingData.Add(op["value"].ToObject<Timings>());
							break;
						default:
							WarnUnsupportedOperation(id.ToString(), op, report);
							break;
					}
				}

				void SetFrames(float[][][] frames)
				{
					frameData.Clear();
					frameCellData.Clear();
					for (int i = 0; i < frames.Length; i++)
						frameData[i] = [..frames[i]];
				}

				// skip blank entries
				if ((frameData.Count == 0 || (isWhole && frameData.Values.All(x => x.Count == 0)))
					&& frameCellData.Count == 0 && timingData.Count == 0
					&& textureName == null && altTextureName == null)
					continue;

				attempted++;
				if (Animations.ContainsKey(id))
				{
					report.Warn("animations", id.ToString(), $"Skipping delta-patched animation, ID {id} is already taken");
					report.CountSkipped();
					continue;
				}

				if (textureName == null && altTextureName == null)
				{
					report.Warn("animations", id.ToString(), $"Skipping delta-patched animation {id}, it has no textures");
					report.CountSkipped();
					continue;
				}

				int maxFrame = 0;
				if (frameData.Count > 0)
					maxFrame = Math.Max(maxFrame, frameData.Keys.Max() + 1);
				if (frameCellData.Count > 0)
					maxFrame = Math.Max(maxFrame, frameCellData.Keys.Max() + 1);

				float[][][] allFrames = new float[maxFrame][][];
				for (int i = 0; i < maxFrame; i++)
				{
					List<float[]> frame = frameData.TryGetValue(i, out List<float[]> cells) ? cells : [];

					if (frameCellData.TryGetValue(i, out SortedDictionary<int, float[]> cellPatches))
					{
						foreach (var (cellIdx, cellData) in cellPatches)
						{
							while (frame.Count <= cellIdx)
								frame.Add([0, 0, 0, 100, 0, 0, 255, 0]);
							frame[cellIdx] = cellData;
						}
					}

					allFrames[i] = [..frame];
				}

				RPGMakerAnimation animation = new()
				{
					Id = id,
					Name = name,
					Position = position,
					Animation1Name = textureName,
					Animation1Hue = hue,
					Animation2Name = altTextureName,
					Animation2Hue = altHue,
					Frames = allFrames,
					Timings = [..timingData]
				};
				RPGMAnimatedSprite anim = ConvertAnimation(root, dir, animation, id.ToString(), "delta-patched", textures, report);
				if (anim == null)
					continue;

				Animations.Add(id, anim);
				report.CountLoaded();
				total++;
			}
			catch (Exception ex)
			{
				report.Error("animations", id.ToString(), $"Failed to apply delta patch: {ex.Message}");
				report.CountSkipped();
			}
		}

		GD.Print($"{root}: Loaded {total}/{attempted} delta-patched animations");
	}

	private static void WarnUnsupportedOperation(string item, JToken op, ModLoadReport report)
	{
		report.Warn("animations", item, $"Skipping unsupported delta patch operation \"{op["op"]}\" on path \"{op["path"]}\"");
	}

	private RPGMAnimatedSprite ConvertAnimation(string root, string dir, RPGMakerAnimation animation, string item, string kind,
		Dictionary<(string Path, int Hue), Texture2D> textures, ModLoadReport report)
	{
		int layer = 3;
		if (animation.Name != null)
		{
			RegExMatch match = LayerRegex.Search(animation.Name);
			if (match != null)
				int.TryParse(match.GetString(1), out layer);
		}

		Texture2D texture = null;
		Texture2D altTexture = null;

		if (animation.Animation1Name != null)
		{
			texture = LoadModTexture(root, dir, animation.Animation1Name, animation.Animation1Hue, textures);
			if (texture == null)
			{
				report.Error("animations", item,
					$"Unable to find texture {animation.Animation1Name}.png for {kind} animation {animation.Id}");
				report.CountSkipped();
				return null;
			}
		}

		if (animation.Animation2Name != null)
		{
			altTexture = LoadModTexture(root, dir, animation.Animation2Name, animation.Animation2Hue, textures);
			if (altTexture == null)
			{
				report.Error("animations", item,
					$"Unable to find alt texture {animation.Animation2Name}.png for {kind} animation {animation.Id}");
				report.CountSkipped();
				return null;
			}
		}

		RPGMAnimatedSprite anim = new(animation.Id, layer, animation.Position, texture, altTexture);
		foreach (float[][] frame in animation.Frames)
			anim.CreateFrame(frame.Select(FrameFromCell).ToList());

		foreach (Timings timing in animation.Timings)
		{
			if (timing.Se?.Name == "ft_doShake")
			{
				anim.SetFrameShake(timing.Frame, timing.FlashColor[0], timing.FlashColor[1], timing.FlashDuration);
				continue;
			}
			if (timing.FlashScope is 1 or 2 or 3)
				anim.SetFrameFlash(timing.Frame, timing.FlashScope, timing.FlashColor, timing.FlashDuration);
			if (timing.Se == null)
				continue;
			if (!LoadModSFX(root, dir, timing.Se.Name))
				report.Warn("animations", item,
					$"Unable to find SFX {timing.Se.Name}.ogg for modded animation {animation.Id}");
			anim.SetFrameSFX(timing.Frame, new SFX(timing.Se.Name, timing.Se.Pitch, timing.Se.Volume));
		}

		return anim;
	}

	private static Frame FrameFromCell(float[] f)
	{
		// mirror only ever checks for 0 or 1
		// ReSharper disable once CompareOfFloatsByEqualityOperator
		return new Frame((int)f[0], f[1], f[2], f[3], f[4], f[5] == 1, f[6], f.Length > 7 ? (int)f[7] : 0);
	}

	private static Texture2D LoadModTexture(string root, string dir, string name, int hue,
		Dictionary<(string Path, int Hue), Texture2D> textures)
	{
		string path = $"user://mods/{root}/{dir}/{name}.png";
		bool isModFile = FileAccess.FileExists(path);
		if (!isModFile)
		{
			path = $"res://assets/animations/{name}.png";
			if (!ResourceLoader.Exists(path))
				return null;
		}

		if (textures.TryGetValue((path, hue), out Texture2D cached))
			return cached;

		Texture2D texture;
		if (isModFile)
			texture = ImageTexture.CreateFromImage(RotateHue(Image.LoadFromFile(path), hue));
		else
		{
			texture = ResourceLoader.Load<Texture2D>(path);
			if (hue % 360 != 0)
				texture = ImageTexture.CreateFromImage(RotateHue((Image)texture.GetImage().Duplicate(), hue));
		}

		if (texture != null)
			textures[(path, hue)] = texture;
		return texture;
	}

	private static Image RotateHue(Image image, int offset)
	{
		offset = (offset % 360 + 360) % 360;
		if (offset == 0 || image == null || image.IsEmpty())
			return image;
		if (image.IsCompressed())
			image.Decompress();
		image.Convert(Image.Format.Rgba8);
		byte[] pixels = image.GetData();
		for (int i = 0; i < pixels.Length; i += 4)
		{
			double r = pixels[i];
			double g = pixels[i + 1];
			double b = pixels[i + 2];
			double cmin = Math.Min(r, Math.Min(g, b));
			double cmax = Math.Max(r, Math.Max(g, b));
			double h = 0;
			double s = 0;
			double l = (cmin + cmax) / 2;
			double delta = cmax - cmin;
			if (delta > 0)
			{
				if (r == cmax)
					h = 60 * (((g - b) / delta + 6) % 6);
				else if (g == cmax)
					h = 60 * ((b - r) / delta + 2);
				else
					h = 60 * ((r - g) / delta + 4);
				s = delta / (255 - Math.Abs(2 * l - 255));
			}
			h = (h + offset) % 360;
			double c = (255 - Math.Abs(2 * l - 255)) * s;
			double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
			double m = l - c / 2;
			double cm = c + m;
			double xm = x + m;
			(double nr, double ng, double nb) = h < 60 ? (cm, xm, m)
				: h < 120 ? (xm, cm, m)
				: h < 180 ? (m, cm, xm)
				: h < 240 ? (m, xm, cm)
				: h < 300 ? (xm, m, cm)
				: (cm, m, xm);
			pixels[i] = (byte)Math.Clamp(Math.Round(nr), 0, 255);
			pixels[i + 1] = (byte)Math.Clamp(Math.Round(ng), 0, 255);
			pixels[i + 2] = (byte)Math.Clamp(Math.Round(nb), 0, 255);
		}
		image.SetData(image.GetWidth(), image.GetHeight(), image.HasMipmaps(), Image.Format.Rgba8, pixels);
		return image;
	}

	private bool LoadModSFX(string root, string dir, string name)
	{
		if (AudioManager.Instance.HasSFX(name))
			return true;
		string path = $"user://mods/{root}/{dir}/{name}.ogg";
		if (FileAccess.FileExists(path))
			return AudioManager.Instance.LoadCustomSFX(path);
		string sfxDir = DirAccess.GetDirectoriesAt($"user://mods/{root}").FirstOrDefault(x => x.ToLower() == "sfx");
		if (sfxDir != null && FileAccess.FileExists($"user://mods/{root}/{sfxDir}/{name}.ogg"))
			return true;
		return ResourceLoader.Exists($"res://audio/sfx/{name}.ogg");
	}

	public override void _Process(double delta)
	{
		PlayingAnimation[] advancing = [.. PlayingAnimations];
		for (int i = advancing.Length - 1; i >= 0; i--)
		{
			PlayingAnimation playing = advancing[i];
			if (!PlayingAnimations.Contains(playing))
				continue;
			playing.FrameTimer += (float)delta;
			while (playing.FrameTimer >= FrameDuration)
			{
				playing.FrameTimer -= FrameDuration;
				if (NextFrame(playing))
					break;
			}
		}
	}

	public override void _PhysicsProcess(double delta)
	{
		// physics process runs at 60 fps, just like screen shake
		if (ShakeDuration > 0 || Shake != 0f)
		{
			UpdateShake();
		}
		
		Camera.Tick();
		BattlebackRoot.Scale = new Vector2(Camera.Scale, Camera.Scale);
		BattlebackRoot.Position = Camera.FieldPosition() + new Vector2((float)Math.Round(Shake), 0);
		Pictures.Scale = Vector2.One / BattlebackRoot.Scale;
		Pictures.Position = -BattlebackRoot.Position / BattlebackRoot.Scale;

		foreach (PlayingAnimation playing in PlayingAnimations)
		{
			playing.UpdateFlashes();
		}
	}

	private bool NextFrame(PlayingAnimation playing)
	{
		// returns true if we're out of frames
		if (playing.AdvanceFrame())
		{
			PlayingAnimations.Remove(playing);
			playing.RestoreTarget();
			playing.EmitSignal(PlayingAnimation.SignalName.Finished);
			playing.QueueFree();
			if (PlayingAnimations.Count == 0)
				EmitSignal(SignalName.AnimationFinished);
			return true;
		}

		if (playing.Animation.TryGetFrameSFX(playing.CurrentFrame, out List<SFX> sfx))
		{
			sfx.ForEach(AudioManager.Instance.PlaySFX);
		}

		if (playing.Animation.TryGetFrameShake(playing.CurrentFrame, out Shake shake))
		{
			InitShake(shake);
		}

		if (playing.Animation.TryGetFrameFlash(playing.CurrentFrame, out List<Flash> flashes))
		{
			flashes.ForEach(playing.StartFlash);
		}
		return false;
	}

	private void UpdateShake()
	{
		float delta = (ShakePwr * (2f * ShakeSpd) * ShakeDirection) / 5f;
		if (ShakeDuration <= 1 && Shake * (Shake + delta) < 0)
			Shake = 0;
		else
			Shake += delta;
		if (Shake > ShakePwr * 2f)
			ShakeDirection = -1;
		if (Shake < -ShakePwr * 2f)
			ShakeDirection = 1;
		ShakePwr *= 0.9f;
		ShakeDuration--;

		// check for any remaining shake and snap back to the neutral position
		if (ShakeDuration <= 0 && Math.Abs(delta) * 10f < 0.5f)
		{
			Shake = 0f;
			ShakePwr = 0f;
		}
	}

	/// <summary>
	/// Initializes a new screenshake that will begin on the next valid frame.
	/// Calling this method while a shake is already happening replaces its power, speed and duration,
	/// however the current offset carries over.
	/// </summary>
	public void InitShake(Shake shake)
	{
		ShakePwr = shake.Power;
		ShakeSpd = shake.Speed;
		ShakeDuration = shake.Duration;
	}

	private void ResetShake()
	{
		BattlebackRoot.Position = Vector2.Zero;
		Shake = 0f;
		ShakePwr = 0f;
		ShakeSpd = 0f;
		ShakeDuration = 0;
		ShakeDirection = 1f;
	}

	/// <summary>
	/// Plays an animation with the given <paramref name="id"/> centered on the given <paramref name="target"/>.<br/>
	/// Use <see cref="WaitForAnimation(int, Actor, int?)"/> if you want to wait for the animation to finish.
	/// </summary>
	/// <remarks>
	/// An animation whose data sets it to play on the screen (position 3) plays at the center of the screen instead, like the base game.
	/// </remarks>
	/// <param name="id">The animation ID to play. Uses the same ID numbers as OMORI for all vanilla animations.</param>
	/// <param name="target">The <see cref="Actor"/> that this animation will play centered on.</param>
	/// <param name="layer">The z-index to draw the animation at, overriding the layer from its animation data. Null keeps the animation's own layer.</param>
	public void PlayAnimation(int id, Actor target, int? layer = null)
	{
		StartAnimation(id, target.CenterPoint, target is Enemy, target, layer: layer);
	}

	/// <summary>
	/// Plays an animation with the given <paramref name="id"/> centered on the given <paramref name="position"/>.<br/>
	/// Use <see cref="WaitForAnimation(int, Vector2, bool, int?)"/> if you want to wait for the animation to finish.
	/// </summary>
	/// <remarks>
	/// An animation whose data sets it to play on the screen (position 3) plays at the center of the screen instead, like the base game.
	/// </remarks>
	/// <param name="id">The animation ID to play. Uses the same ID numbers as OMORI for all vanilla animations.</param>
	/// <param name="position">The coordinates to play the animation at.</param>
	/// <param name="targetsEnemy">Whether the animation should play on the enemy layer.</param>
	/// <param name="layer">The z-index to draw the animation at, overriding the layer from its animation data. Null keeps the animation's own layer.</param>
	public void PlayAnimation(int id, Vector2 position, bool targetsEnemy, int? layer = null)
	{
		StartAnimation(id, position, targetsEnemy, layer: layer);
	}

	/// <summary>
	/// Plays an animation with the given <paramref name="id"/> centered on the screen.<br/>
	/// Use <see cref="WaitForScreenAnimation(int, bool, int?)"/> if you want to wait for the animation to finish.
	/// </summary>
	/// <param name="id">The animation ID to play. Uses the same ID numbers as OMORI for all vanilla animations.</param>
	/// <param name="targetsEnemy">Whether this animation targets an enemy.<br/>
	/// Mainly used for animation layering, such as skill animations that target enemies and need to display underneath the UI.</param>
	/// <param name="layer">The z-index to draw the animation at, overriding the layer from its animation data. Null keeps the animation's own layer.</param>
	public void PlayScreenAnimation(int id, bool targetsEnemy, int? layer = null)
	{
		StartAnimation(id, new Vector2(320, 240), targetsEnemy, layer: layer);
	}

	/// <summary>
	/// Plays an animation with the given <paramref name="id"/> centered on the given <paramref name="target"/>, and waits for it to finish.<br/>
	/// Use <see cref="PlayAnimation(int, Actor, int?)"/> if you want the animation to play without waiting.
	/// </summary>
	/// <remarks>
	/// An animation whose data sets it to play on the screen (position 3) plays at the center of the screen instead, like the base game.
	/// </remarks>
	/// <param name="id">The animation ID to play. Uses the same ID numbers as OMORI for all vanilla animations.</param>
	/// <param name="target">The <see cref="Actor"/> that this animation will play centered on.</param>
	/// <param name="layer">The z-index to draw the animation at, overriding the layer from its animation data. Null keeps the animation's own layer.</param>
	/// <returns>An awaitable <see cref="Task"/> that will complete whenever the animation finishes playing.</returns>
	public async Task WaitForAnimation(int id, Actor target, int? layer = null)
	{
		PlayingAnimation playing = StartAnimation(id, target.CenterPoint, target is Enemy, target, layer: layer);
		if (playing == null) return;
		await ToSignal(playing, PlayingAnimation.SignalName.Finished);
	}

	/// <summary>
	/// Plays an animation with the given <paramref name="id"/> centered on the given <paramref name="position"/>, and waits for it to finish.<br/>
	/// Use <see cref="PlayAnimation(int, Vector2, bool, int?)"/> if you want the animation to play without waiting.
	/// </summary>
	/// <remarks>
	/// An animation whose data sets it to play on the screen (position 3) plays at the center of the screen instead, like the base game.
	/// </remarks>
	/// <param name="id">The animation ID to play. Uses the same ID numbers as OMORI for all vanilla animations.</param>
	/// <param name="position">The coordinates to play the animation at.</param>
	/// <param name="targetsEnemy">Whether the animation should play on the enemy layer.</param>
	/// <param name="layer">The z-index to draw the animation at, overriding the layer from its animation data. Null keeps the animation's own layer.</param>
	/// <returns>An awaitable <see cref="Task"/> that will complete whenever the animation finishes playing.</returns>
	public async Task WaitForAnimation(int id, Vector2 position, bool targetsEnemy, int? layer = null)
	{
		PlayingAnimation playing = StartAnimation(id, position, targetsEnemy, layer: layer);
		if (playing == null) return;
		await ToSignal(playing, PlayingAnimation.SignalName.Finished);
	}

	/// <summary>
	/// Plays an animation with the given <paramref name="id"/> centered on the screen, and waits for it to finish.<br/>
	/// Use <see cref="PlayScreenAnimation(int, bool, int?)"/> if you want the animation to play without waiting.
	/// </summary>
	/// <param name="id">The animation ID to play. Uses the same ID numbers as OMORI for all vanilla animations.</param>
	/// <param name="targetsEnemy">Whether this animation targets an enemy.<br/>
	/// Mainly used for animation layering, such as skill animations that target enemies and need to display underneath the UI.</param>
	/// <param name="layer">The z-index to draw the animation at, overriding the layer from its animation data. Null keeps the animation's own layer.</param>
	/// <returns>An awaitable <see cref="Task"/> that will complete whenever the animation finishes playing.</returns>
	public async Task WaitForScreenAnimation(int id, bool targetsEnemy, int? layer = null)
	{
		PlayingAnimation playing = StartAnimation(id, new Vector2(320, 240), targetsEnemy, layer: layer);
		if (playing == null) return;
		await ToSignal(playing, PlayingAnimation.SignalName.Finished);
	}

	/// <summary>
	/// Plays the given <paramref name="animationName"/> from the <see cref="SpriteFrames"/> at the specified <paramref name="position"/>.
	/// </summary>
	/// <param name="frames">The <see cref="SpriteFrames"/> to use.</param>
	/// <param name="animationName">The animation from the <see cref="SpriteFrames"/> to play.</param>
	/// <param name="position">The position to show the animation at.</param>
	/// <param name="layer">The layer to show the animation on.</param>
	public void PlaySpriteFrames(SpriteFrames frames, string animationName, Vector2 position, int layer = 0)
	{
		AnimatedSprite2D sprite = new()
		{
			SpriteFrames = frames,
			Animation = animationName,
			Position = position,
			ZIndex = layer
		};
		sprite.SpriteFrames.SetAnimationLoopMode(animationName, SpriteFrames.LoopMode.None);
		AddChild(sprite);
		sprite.Play();
		void Finished()
		{
			sprite.AnimationFinished -= Finished;
			RemoveChild(sprite);
			sprite.QueueFree();
		}
		sprite.AnimationFinished += Finished;
	}

	/// <summary>
	/// Plays the given <paramref name="animationName"/> from the <see cref="SpriteFrames"/> at the specified <paramref name="position"/>, and waits for it to finish.
	/// </summary>
	/// <param name="frames">The <see cref="SpriteFrames"/> to use.</param>
	/// <param name="animationName">The animation from the <see cref="SpriteFrames"/> to play.</param>
	/// <param name="position">The position to show the animation at.</param>
	/// <param name="layer">The layer to show the animation on.</param>
	public async Task WaitForPlaySpriteFrames(SpriteFrames frames, string animationName, Vector2 position,
		int layer = 0)
	{
		AnimatedSprite2D sprite = new()
		{
			SpriteFrames = frames,
			Animation = animationName,
			Position = position,
			ZIndex = layer
		};
		sprite.SpriteFrames.SetAnimationLoopMode(animationName, SpriteFrames.LoopMode.None);
		AddChild(sprite);
		sprite.Play();
		await ToSignal(sprite, AnimatedSprite2D.SignalName.AnimationFinished);
		RemoveChild(sprite);
		sprite.QueueFree();
	}

	/// <summary>
	/// Plays an .ogv video.
	/// </summary>
	/// <param name="path">The path to the .ogv file, relative to user://mods.</param>
	/// <param name="layer">The layer to show the video on.</param>
	/// <param name="volume">The volume to play the video's audio at, from 0 to 2.</param>
	public void PlayVideo(string path, int layer = 0, float volume = 1f)
	{
		VideoStreamPlayer player = SpawnVideo(path, layer, volume);
		if (player == null)
			return;
		void Finished()
		{
			player.Finished -= Finished;
			PlayingVideos.Remove(player);
			player.QueueFree();
		}
		player.Finished += Finished;
	}

	/// <summary>
	/// Plays an .ogv video and waits for it to finish.
	/// </summary>
	/// <param name="path">The path to the .ogv file, relative to user://mods.</param>
	/// <param name="layer">The layer to show the video on.</param>
	/// <param name="volume">The volume to play the video's audio at, from 0 to 2.</param>
	public Task WaitForVideo(string path, int layer = 0, float volume = 1f)
	{
		return WaitForVideoPlayer(SpawnVideo(path, layer, volume));
	}

	/// <summary>
	/// Stops and removes all currently playing videos.
	/// </summary>
	public void StopAllVideos()
	{
		foreach (VideoStreamPlayer player in PlayingVideos.ToList())
		{
			player.Stop();
			// stop doesn't emit finished so call it ourselves
			player.EmitSignal(VideoStreamPlayer.SignalName.Finished);
			if (IsInstanceValid(player))
				player.QueueFree();
		}
		PlayingVideos.Clear();
	}

	private VideoStreamPlayer SpawnVideo(string path, int layer, float volume)
	{
		if (!SandboxExtensions.IsSafeModPath(path))
		{
			GD.PushError($"Invalid video path '{path}' (path traversal not allowed)");
			return null;
		}
		if (!FileAccess.FileExists("user://mods/" + path))
		{
			GD.PrintErr("Unknown video: " + path);
			return null;
		}
		return CreateVideoPlayer("user://mods/" + path, layer, volume);
	}

	private VideoStreamPlayer CreateVideoPlayer(string file, int layer, float volume)
	{
		if (!file.EndsWith(".ogv", StringComparison.OrdinalIgnoreCase))
			GD.PushWarning("Videos should be .ogv files, " + file + " may not play correctly!");

		VideoStreamPlayer player = new()
		{
			Stream = new VideoStreamTheora { File = file },
			Size = new Vector2(640, 480),
			Expand = true,
			Volume = Math.Clamp(volume, 0f, 2f),
			Bus = "SFX",
			ZIndex = layer
		};
		AddChild(player);
		PlayingVideos.Add(player);
		player.Play();
		if (!player.IsPlaying())
		{
			GD.PrintErr("Failed to play video: " + file);
			PlayingVideos.Remove(player);
			player.QueueFree();
			return null;
		}
		return player;
	}

	internal Task WaitForVideoInternal(string path, int layer = 0, float volume = 1f)
	{
		return WaitForVideoPlayer(CreateVideoPlayer(path, layer, volume));
	}

	private async Task WaitForVideoPlayer(VideoStreamPlayer player)
	{
		if (player == null)
			return;
		await ToSignal(player, VideoStreamPlayer.SignalName.Finished);
		if (IsInstanceValid(player))
		{
			PlayingVideos.Remove(player);
			player.QueueFree();
		}
	}

	/// <summary>
	/// Plays the Omori version of the Release Energy animation, and waits for it to finish.
	/// </summary>
	/// <returns>An awaitable <see cref="Task"/> that will complete whenever the animation finishes playing.</returns>
	public async Task WaitForReleaseEnergy()
	{
		if (!IsInstanceValid(ReleaseEnergy))
			ReleaseEnergy = SpawnEffect<AnimatedSprite2D>(ReleaseEnergyScene);
		ReleaseEnergy.Modulate = Colors.Transparent;
		AudioManager.Instance.PlaySFX("BA_release_energy", 1, 0.9f);
		ReleaseEnergy.Play();
		Tween tween = GetTree().CreateTween();
		tween.TweenProperty(ReleaseEnergy, "modulate:a", 1f, 0.5f);
		await UntilSignalOrFreed(ReleaseEnergy, AnimatedSprite2D.SignalName.AnimationFinished);
		FreeEffect(ref ReleaseEnergy);
	}

	/// <summary>
	/// Plays the Basil version of the Release Energy animation, and waits for it to finish.
	/// </summary>
	/// <returns>An awaitable <see cref="Task"/> that will complete whenever the animation finishes playing.</returns>
	public  async Task WaitForReleaseEnergyBasil()
	{
		if (!IsInstanceValid(ReleaseEnergyBasil))
			ReleaseEnergyBasil = SpawnEffect<AnimatedSprite2D>(ReleaseEnergyBasilScene);
		ReleaseEnergyBasil.Modulate = Colors.Transparent;
		AudioManager.Instance.PlaySFX("BA_release_energy", 1, 0.9f);
		ReleaseEnergyBasil.Play();
		Tween tween = GetTree().CreateTween();
		tween.TweenProperty(ReleaseEnergyBasil, "modulate:a", 1f, 0.5f);
		tween.TweenInterval(2.5f);
		tween.TweenProperty(ReleaseEnergyBasil, "modulate:a", 0f, 0.5f);
		await ToSignal(tween, Tween.SignalName.Finished);
		FreeEffect(ref ReleaseEnergyBasil);
	}

	/// <summary>
	/// Plays the Red Hands skill animation, and waits for it to finish.
	/// </summary>
	/// <returns>An awaitable <see cref="Task"/> that will complete whenever the animation finishes playing.</returns>
	public async Task WaitForRedHands()
	{
		if (!IsInstanceValid(RedHands))
			RedHands = SpawnEffect<AnimatedSprite2D>(RedHandsScene);
		AudioManager.Instance.PlaySFX("SE_red_hands", 0.8f, 0.9f);
		RedHands.Play();
		await UntilSignalOrFreed(RedHands, AnimatedSprite2D.SignalName.AnimationFinished);
		FreeEffect(ref RedHands);
	}

	/// <summary>
	/// Plays the Flower Crown skill animation, and waits for it to finish.
	/// </summary>
	/// <returns>An awaitable <see cref="Task"/> that will complete whenever the animation finishes playing.</returns>
	public async Task WaitForFlowerCrown()
	{
		if (!IsInstanceValid(FlowerCrown))
			FlowerCrown = SpawnEffect<AnimatedSprite2D>(FlowerCrownScene);
		AudioManager.Instance.PlaySFX("SE_red_hands", 0.8f, 0.9f);
		FlowerCrown.Play();
		await UntilSignalOrFreed(FlowerCrown, AnimatedSprite2D.SignalName.AnimationFinished);
		FreeEffect(ref FlowerCrown);
	}


	/// <summary>
	/// Plays the full-screen effect of OMORI's special skills and waits for it to finish. The overlay fades in and out
	/// while the effect image zooms in over the battle.
	/// </summary>
	/// <param name="overlay">The <c>res://</c> path of the full-screen overlay texture.</param>
	/// <param name="effect">The <c>res://</c> path of the effect texture shown in the middle of the screen.</param>
	/// <remarks>
	/// If <paramref name="overlay"/> or <paramref name="effect"/> is null, an error is logged and nothing plays.
	/// </remarks>
	public async Task WaitForOmoriSpecialAnimation(string overlay, string effect)
	{
		if (overlay == null || effect == null)
		{
			GD.PushError("WaitForOmoriSpecialAnimation needs an overlay and an effect path.");
			return;
		}

		Node2D special = OmoriSpecialAnimationScene.Instantiate<Node2D>();
		Sprite2D effectTex = special.GetNode<Sprite2D>("Effect");
		effectTex.Texture = ResourceLoader.Load<Texture2D>(effect);
		Sprite2D overlayTex = special.GetNode<Sprite2D>("Overlay");
		overlayTex.Texture = ResourceLoader.Load<Texture2D>(overlay);
		FullScreenEffectNode.AddChild(special);

		Tween overlayTween = GetTree().CreateTween();
		overlayTween.TweenProperty(overlayTex, "modulate:a", 0.60f, 1f);
		overlayTween.TweenInterval(0.66f);
		overlayTween.TweenProperty(overlayTex, "modulate:a", 0f, 0.66f);

		Tween effectTween = GetTree().CreateTween();
		effectTween.TweenProperty(effectTex, "modulate:a", 1f, 1f);
		effectTween.Parallel().TweenProperty(effectTex, "position:y", 180f, 1f);
		effectTween.Parallel().TweenProperty(effectTex, "scale", new Vector2(0.65f, 0.65f), 1f);
		effectTween.TweenInterval(0.66f);
		effectTween.TweenProperty(effectTex, "modulate:a", 0f, 0.66f);
		effectTween.Parallel().TweenProperty(effectTex, "position:y", 150f, 0.66f);
		effectTween.Parallel().TweenProperty(effectTex, "scale", new Vector2(2f, 2f), 0.66f);
		effectTween.TweenInterval(0.33f);
		
		await ToSignal(effectTween, Tween.SignalName.Finished);
		FreeEffect(ref special);
	}

	/// <summary>
	/// Plays the full-screen effect of BASIL's special skills and waits for it to finish. The effect image fades in over the battle, an animation plays, and the image zooms out.
	/// </summary>
	/// <param name="effect">The <c>res://</c> path of the effect texture.</param>
	/// <param name="animationId">The id of the screen animation played once the effect image is in place.</param>
	public async Task WaitForBasilSpecialAnimation(string effect, int animationId)
	{
		Node2D special = BasilSpecialAnimationScene.Instantiate<Node2D>();
		Sprite2D effectTex = special.GetNode<Sprite2D>("Effect");
		effectTex.Texture = ResourceLoader.Load<Texture2D>(effect);
		FullScreenEffectNode.AddChild(special);

		Tween effectTween = GetTree().CreateTween();
		effectTween.TweenProperty(effectTex, "modulate:a", 1f, 1f);
		effectTween.Parallel().TweenProperty(effectTex, "position:y", 240f, 1f);
		effectTween.Parallel().TweenProperty(effectTex, "scale", new Vector2(1f, 1f), 1f);
		effectTween.TweenCallback(Callable.From(() => PlayScreenAnimation(animationId, true)));
		effectTween.TweenInterval(1.5f);
		effectTween.TweenProperty(effectTex, "modulate:a", 0f, 0.66f);
		effectTween.Parallel().TweenProperty(effectTex, "position:y", 150f, 0.66f);
		effectTween.Parallel().TweenProperty(effectTex, "scale", new Vector2(2f, 2f), 0.66f);
		effectTween.TweenInterval(0.33f);
		
		await ToSignal(effectTween, Tween.SignalName.Finished);
		FreeEffect(ref special);
	}

	/// <summary>
	/// Plays the Photograph animation. Mainly used by Basil skills.
	/// </summary>
	public void PlayPhotograph()
	{
		if (!IsInstanceValid(Photograph))
		{
			Photograph = SpawnEffect<ColorRect>(PhotographScene);
			DisplayLayout.Instance?.FillCoverage(Photograph);
		}
		PhotographTween?.Kill();
		Photograph.Modulate = Colors.White;
		PhotographTween = GetTree().CreateTween();
		PhotographTween.TweenProperty(Photograph, "modulate:a", 0f, 1f);
		PhotographTween.TweenCallback(Callable.From(() => FreeEffect(ref Photograph)));
	}

	/// <summary>
	/// Covers the battle with a color overlay above the enemies. Can be applied over a duration, in seconds.
	/// </summary>
	/// <remarks>
	/// If you would like to wait for the overlay to finish, use <see cref="WaitForTintOverlay"/>.
	/// To change the battle's colors like RPG Maker's Tint Screen instead of covering them, use <see cref="TintScreen"/>.
	/// A fade that starts while the overlay is fully transparent fades in <paramref name="color"/> without blending from the overlay's previous color.
	/// </remarks>
	/// <param name="color">The Color to set the screen tint to. This includes alpha.</param>
	/// <param name="duration">The duration of the tint. If left as 0, the tint will be instant.</param>
	/// <param name="layer">The layer to show the screen tint on. Defaults to -4, just above the enemy layer.</param>
	public void TintOverlay(Color color, float duration = 0f, int layer = -4)
	{
		ScreenTint.ZIndex = layer;
		if (duration == 0f)
		{
			ScreenTintTween?.Kill();
			SetScreenTintColor(color);
		}
		else
			StartScreenTint(color, duration);
	}

	/// <summary>
	/// Covers the battle with a color overlay above the enemies and waits for it to finish.
	/// </summary>
	/// <remarks>
	/// A fade that starts while the overlay is fully transparent fades in <paramref name="color"/> without blending from the overlay's previous color.
	/// </remarks>
	/// <param name="color">The Color to set the screen tint to. This includes alpha.</param>
	/// <param name="duration">The duration of the tint.</param>
	/// <param name="layer">The layer to show the screen tint on. Defaults to -4, just above the enemy layer.</param>
	/// <returns></returns>
	public async Task WaitForTintOverlay(Color color, float duration, int layer = -4)
	{
		ScreenTint.ZIndex = layer;
		Tween tween = StartScreenTint(color, duration);
		while (tween.IsValid() && tween.IsRunning())
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
	}

	private Tween StartScreenTint(Color color, float duration)
	{
		ScreenTintTween?.Kill();
		if (ScreenTint.Color.A == 0f)
			ScreenTint.Color = new Color(color.R, color.G, color.B, 0f);
		ScreenTint.Visible = true;
		ScreenTintTween = GetTree().CreateTween();
		ScreenTintTween.TweenProperty(ScreenTint, "color", color, duration);
		if (color.A == 0f)
			ScreenTintTween.Finished += () => ScreenTint.Visible = false;
		return ScreenTintTween;
	}

	private void SetScreenTintColor(Color color)
	{
		ScreenTint.Color = color;
		ScreenTint.Visible = color.A > 0f;
	}

	/// <summary>
	/// Whether <see cref="TintScreen"/> only changes the battlefield.
	/// </summary>
	/// <remarks>
	/// While this is false, the default, a tint also changes the menus, the battle log, the energy bar, the portraits and the party's animations and damage numbers.
	/// While it's true, they keep their colors and only the battleback, the enemies and their animations change, and a dialogue message doesn't dim the party's UI.
	/// It turns off again when a battle starts or resets, when you leave it, and when a Boss Rush stage changes.
	/// </remarks>
	public bool ToneBelowUI
	{
		get => BelowUI;
		set
		{
			BelowUI = value;
			RefreshUITone();
		}
	}

	/// <summary>
	/// Changes the colors of the battle, including the party's menus, portraits and battle log. Can be applied over a duration, in seconds.
	/// </summary>
	/// <remarks>
	/// Works like RPG Maker's Tint Screen.
	/// To change only the battlefield, set <see cref="ToneBelowUI"/>. <c>TintScreen(0, 0, 0, 0)</c> restores the normal colors.
	/// If you would like to wait for the change to finish, use <see cref="WaitForTintScreen"/>.
	/// To cover the battle with a color instead, use <see cref="TintOverlay"/>.
	/// </remarks>
	/// <param name="red">How much red to add, from -255 to 255.</param>
	/// <param name="green">How much green to add, from -255 to 255.</param>
	/// <param name="blue">How much blue to add, from -255 to 255.</param>
	/// <param name="gray">How much color to remove, from 0 (none) to 255 (fully gray).</param>
	/// <param name="duration">The duration of the change. If left as 0, the change will be instant.</param>
	public void TintScreen(int red, int green, int blue, int gray, float duration = 0f)
	{
		int request = ++ScreenToneRequests;
		StopScreenToneTween();
		if (request != ScreenToneRequests)
			return;
		Vector4 target = new(Math.Clamp(red, -255, 255) / 255f, Math.Clamp(green, -255, 255) / 255f,
			Math.Clamp(blue, -255, 255) / 255f, Math.Clamp(gray, 0, 255) / 255f);
		if (duration <= 0f)
		{
			SetScreenTone(target);
			return;
		}
		ScreenToneTween = CreateTween();
		ScreenToneTween.TweenMethod(Callable.From<Vector4>(SetScreenTone), CurrentTone, target, duration);
	}

	/// <summary>
	/// Changes the colors of the battle, including the party's menus, portraits and battle log, and waits for the change to finish.
	/// </summary>
	/// <remarks>
	/// See <see cref="TintScreen"/>. If another tint starts before this one finishes, the wait ends early.
	/// </remarks>
	/// <param name="red">How much red to add, from -255 to 255.</param>
	/// <param name="green">How much green to add, from -255 to 255.</param>
	/// <param name="blue">How much blue to add, from -255 to 255.</param>
	/// <param name="gray">How much color to remove, from 0 (none) to 255 (fully gray).</param>
	/// <param name="duration">The duration of the change.</param>
	public async Task WaitForTintScreen(int red, int green, int blue, int gray, float duration)
	{
		TintScreen(red, green, blue, gray, duration);
		Tween tween = ScreenToneTween;
		if (tween != null)
			await ToSignal(tween, Tween.SignalName.Finished);
	}

	private void StopScreenToneTween()
	{
		Tween tween = ScreenToneTween;
		if (tween == null)
			return;
		ScreenToneTween = null;
		tween.Kill();
		tween.EmitSignal(Tween.SignalName.Finished);
	}

	private void SetScreenTone(Vector4 tone)
	{
		bool wasToned = CurrentTone != Vector4.Zero;
		CurrentTone = tone;
		ScreenToneMaterial.SetShaderParameter("tone", tone);
		UIToneMaterial.SetShaderParameter("tone", tone);
		UIToneAddMaterial.SetShaderParameter("tone", tone);
		UIToneGrayMaterial.SetShaderParameter("tone", tone);
		ScreenTone.Visible = tone != Vector4.Zero;
		if (ScreenTone.Visible != wasToned)
			RefreshUITone();
	}

	private void CreateScreenTone()
	{
		ScreenToneMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://assets/screen_tone_shader.gdshader") };
		ScreenTone = new ColorRect
		{
			Name = "ScreenTone",
			Material = ScreenToneMaterial,
			ZIndex = -4,
			Visible = false,
			MouseFilter = Control.MouseFilterEnum.Ignore,
			Position = new Vector2(-1280f, -64f),
			Size = new Vector2(3200f, 608f)
		};
		FullScreenEffectNode.AddChild(ScreenTone);
		FullScreenEffectNode.MoveChild(ScreenTone, 0);
	}

	private void CreateUITone()
	{
		UIToneMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://assets/ui_tone_shader.gdshader") };
		UIToneAddMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://assets/ui_tone_add_shader.gdshader") };
		UIToneGrayMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://assets/ui_tone_gray_shader.gdshader") };
		UIDimMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://assets/ui_tone_shader.gdshader") };
		foreach ((CanvasItem root, bool _) in GetUIToneRoots())
			InheritUITone(root);
	}

	/// <summary>
	/// Whether a dialogue message dims the party's UI.
	/// </summary>
	/// <remarks>
	/// Dialogue dim tint will override the tint from <see cref="TintScreen"/> until the dialogue closes.
	/// </remarks>
	public bool DimUIOnMessage
	{
		get => !MessageDimOff;
		set
		{
			MessageDimOff = !value;
			RefreshUITone();
		}
	}

	internal static void InheritUITone(Node root)
	{
		foreach (Node child in root.GetChildren())
		{
			if (child is CanvasItem item && item.Material == null && child is not CursorBounce)
				item.UseParentMaterial = true;
			InheritUITone(child);
		}
	}

	private bool IsUIToned(bool dims)
	{
		return CurrentTone != Vector4.Zero && !BelowUI && !(dims && UIToneDimmed && !MessageDimOff);
	}

	private bool IsUIDimmed(bool dims)
	{
		return dims && UIToneDimmed && !BelowUI && !MessageDimOff;
	}

	internal void ApplyUITone(CanvasItem root, bool dims = false)
	{
		root.UseParentMaterial = false;
		root.Material = IsUIDimmed(dims) ? UIDimMaterial : IsUIToned(dims) ? UIToneMaterial : null;
		RefreshGrayCursors(root);
	}

	private void ApplyAnimationTone(PlayingAnimation playing)
	{
		bool party = playing.ZIndex > -4;
		bool toned = IsUIToned(true) && party;
		playing.SetTone(IsUIDimmed(true) && party ? UIDimMaterial : toned ? UIToneMaterial : null, toned ? UIToneAddMaterial : null);
	}

	internal void SetUIDim(float rate)
	{
		float t = -100f / 255f * rate;
		UIDimMaterial.SetShaderParameter("tone", new Vector4(t, t, t, 0f));
		bool dimmed = rate > 0f;
		if (UIToneDimmed == dimmed)
			return;
		UIToneDimmed = dimmed;
		RefreshUITone();
	}

	private void RefreshUITone()
	{
		foreach ((CanvasItem root, bool dims) in GetUIToneRoots())
			ApplyUITone(root, dims);
		foreach (PlayingAnimation playing in PlayingAnimations)
		{
			if (playing.GetParent() == this)
				ApplyAnimationTone(playing);
		}
		if (BattleManager.Instance == null)
			return;
		foreach (Node child in BattleManager.Instance.GetChildren())
		{
			if (child is DamageNumber { Party: true } number)
				ApplyUITone(number, dims: true);
		}
	}

	private static IEnumerable<(CanvasItem Root, bool Dims)> GetUIToneRoots()
	{
		if (MenuManager.Instance != null)
		{
			foreach (CanvasItem menu in MenuManager.Instance.AllMenus)
				yield return (menu, false);
			yield return (MenuManager.Instance.EnergyDisplay, true);
		}
		if (BattleLogManager.Instance != null)
		{
			yield return (BattleLogManager.Instance, false);
			foreach (CanvasItem text in BattleLogManager.Instance.TextNodes)
				yield return (text, true);
		}
		if (BattleManager.Instance == null)
			yield break;
		foreach (PartyMember member in BattleManager.Instance.GetAllPartyMembers())
		{
			if (member.Component?.GetParent() is CanvasItem card)
				yield return (card, true);
		}
	}

	private static void RefreshGrayCursors(Node node)
	{
		foreach (Node child in node.GetChildren())
		{
			if (child is CursorBounce cursor)
				cursor.RefreshGray();
			RefreshGrayCursors(child);
		}
	}

	internal void ResetScreenEffects()
	{
		Camera.ResetInstant();
		ClearScreenTints();
	}

	internal bool OverlayOpaque => ScreenTint.Color.A >= 1f;

	/// <summary>
	/// Displays a glitch effect over the battleback and the enemies, behind the party's cards and menus. Set <paramref name="on"/> to false to turn it off.
	/// </summary>
	/// <param name="on">Whether the glitch effect should appear.</param>
	public void SetGlitch(bool on)
	{
		Glitch.Visible = on;
	}

	/// <summary>
	/// Removes every screen tint, including the overlay from <see cref="TintOverlay"/>, the tone from <see cref="TintScreen"/> and the glitch effect.
	/// </summary>
	public void ClearScreenTints()
	{
		ClearScreenTone();
		ScreenTintTween?.Kill();
		ScreenTintTween = null;
		ScreenTint.ZIndex = -4;
		SetScreenTintColor(ColorsExtension.TransparentBlack);
		SetGlitch(false);
	}

	/// <summary>
	/// Removes the tone set by <see cref="TintScreen"/>.
	/// </summary>
	/// <remarks>
	/// Also turns <see cref="ToneBelowUI"/> off and <see cref="DimUIOnMessage"/> back on.
	/// </remarks>
	public void ClearScreenTone()
	{
		StopScreenToneTween();
		BelowUI = false;
		MessageDimOff = false;
		UIToneDimmed = false;
		SetScreenTone(Vector4.Zero);
		RefreshUITone();
	}

	/// <summary>
	/// Fades out the overlay from <see cref="TintOverlay"/> and the tone from <see cref="TintScreen"/> together, and waits for both.
	/// </summary>
	/// <param name="seconds">How long the fade takes.</param>
	public async Task FadeOutScreenTints(float seconds)
	{
		Task tone = WaitForTintScreen(0, 0, 0, 0, seconds);
		Color overlay = ScreenTint.Color;
		Task fade = overlay.A > 0f ? WaitForTintOverlay(new Color(overlay.R, overlay.G, overlay.B, 0f), seconds, ScreenTint.ZIndex) : Task.CompletedTask;
		await Task.WhenAll(tone, fade);
	}

	private sealed class PictureState
	{
		internal Node2D Node;
		internal Tween Move;
		internal TaskCompletionSource MoveDone;
		internal TaskCompletionSource AnimationDone;
	}

	private readonly Dictionary<int, PictureState> PictureStates = [];

	/// <summary>
	/// Shows one of the base game's pictures over the battle. See <see cref="ShowPicture(int,Godot.Texture2D,Godot.Vector2,bool,Godot.Vector2,int)"/> to show custom pictures.
	/// </summary>
	/// <remarks>
	/// Pictures draw over the battle, including the party's cards and menus, in screen coordinates (640x480), and stay in place while the battle camera moves.
	/// A higher id draws on top, and showing a picture in a slot already in use replaces it.<br/>
	/// Every picture is erased when the battle is exited or restarted, and between Boss Rush stages. Winning or losing keeps them on screen.
	/// </remarks>
	/// <param name="id">The picture's slot.</param>
	/// <param name="name">The file name of a picture in the <c>assets/pictures</c> folder, without the extension.</param>
	/// <param name="position">Where the picture goes.</param>
	/// <param name="centered">True to put the picture's center at <paramref name="position"/>, false for its top-left corner.</param>
	/// <param name="scale">The picture's scale. <c>Vector2.One</c> is full size.</param>
	/// <param name="opacity">The opacity, from 0 to 255.</param>
	public void ShowPicture(int id, string name, Vector2 position, bool centered, Vector2 scale, int opacity)
	{
		string framesPath = $"res://animations/pictures/{name}.tres";
		string path = $"res://assets/pictures/{name}.png";
		Node2D node;
		if (ResourceLoader.Exists(framesPath))
			node = new AnimatedSprite2D { SpriteFrames = ResourceLoader.Load<SpriteFrames>(framesPath), Centered = centered };
		else if (ResourceLoader.Exists(path))
			node = new Sprite2D { Texture = ResourceLoader.Load<Texture2D>(path), Centered = centered };
		else
		{
			GD.PushError($"Picture '{name}' was not found in assets/pictures.");
			return;
		}
		AddPicture(id, node, position, scale, opacity);
	}

	/// <summary>
	/// Shows a texture as a picture over the battle. See <see cref="ShowPicture(int, string, Vector2, bool, Vector2, int)"/> for base game pictures.
	/// </summary>
	/// <param name="id">The picture's slot.</param>
	/// <param name="texture">The texture to show. With null, an error is logged and nothing changes.</param>
	/// <param name="position">Where the picture goes.</param>
	/// <param name="centered">True to put the picture's center at <paramref name="position"/>, false for its top-left corner.</param>
	/// <param name="scale">The picture's scale. <c>Vector2.One</c> is full size.</param>
	/// <param name="opacity">The opacity, from 0 to 255.</param>
	public void ShowPicture(int id, Texture2D texture, Vector2 position, bool centered, Vector2 scale, int opacity)
	{
		if (texture == null)
		{
			GD.PushError("ShowPicture needs a texture.");
			return;
		}
		AddPicture(id, new Sprite2D { Texture = texture, Centered = centered }, position, scale, opacity);
	}

	/// <summary>
	/// Shows an animated picture over the battle. See <see cref="ShowPicture(int, string, Vector2, bool, Vector2, int)"/> for base game pictures.
	/// </summary>
	/// <remarks>
	/// Pictures don't animate until <see cref="PlayPictureAnimation"/> is called.
	/// </remarks>
	/// <param name="id">The picture's slot.</param>
	/// <param name="frames">The picture's animations.</param>
	/// <param name="position">Where the picture goes.</param>
	/// <param name="centered">True to put the picture's center at <paramref name="position"/>, false for its top-left corner.</param>
	/// <param name="scale">The picture's scale. <c>Vector2.One</c> is full size.</param>
	/// <param name="opacity">The opacity, from 0 to 255.</param>
	public void ShowPicture(int id, SpriteFrames frames, Vector2 position, bool centered, Vector2 scale, int opacity)
	{
		if (frames == null)
		{
			GD.PushError("ShowPicture needs sprite frames.");
			return;
		}
		AddPicture(id, new AnimatedSprite2D { SpriteFrames = frames, Centered = centered }, position, scale, opacity);
	}

	private void AddPicture(int id, Node2D node, Vector2 position, Vector2 scale, int opacity)
	{
		if (PictureStates.Remove(id, out PictureState old))
			RemovePicture(old);
		PictureState state = new() { Node = node };
		if (node is AnimatedSprite2D sprite)
			sprite.AnimationFinished += () => FinishPictureAnimation(state);
		node.Name = $"Picture{id}";
		node.Position = position;
		node.Scale = scale;
		node.Modulate = new Color(1f, 1f, 1f, opacity / 255f);
		PictureStates[id] = state;
		Pictures.AddChild(node);
		Pictures.MoveChild(node, PictureStates.Keys.Count(other => other < id));
	}

	/// <summary>
	/// Moves a picture to a new position, scale and opacity over time.
	/// </summary>
	/// <remarks>
	/// Calling this on a running move will replace it.
	/// </remarks>
	/// <param name="id">The picture's slot.</param>
	/// <param name="position">The position to move to.</param>
	/// <param name="scale">The scale to reach.</param>
	/// <param name="opacity">The opacity to reach, from 0 to 255.</param>
	/// <param name="frames">How long the move takes, in frames at 60 per second. At least 1.</param>
	public void MovePicture(int id, Vector2 position, Vector2 scale, int opacity, int frames)
	{
		if (frames <= 0 || !PictureStates.TryGetValue(id, out PictureState state))
			return;
		StopPictureMove(state);
		float seconds = frames / 60f;
		TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
		state.MoveDone = done;
		state.Move = state.Node.CreateTween().SetParallel().SetTrans(Tween.TransitionType.Linear);
		state.Move.TweenProperty(state.Node, "position", position, seconds);
		state.Move.TweenProperty(state.Node, "scale", scale, seconds);
		state.Move.TweenProperty(state.Node, "modulate:a", opacity / 255f, seconds);
		state.Move.Finished += () => done.TrySetResult();
	}

	/// <summary>
	/// Moves a picture like <see cref="MovePicture"/> and waits for the move to finish.
	/// </summary>
	/// <param name="id">The picture's slot.</param>
	/// <param name="position">The position to move to.</param>
	/// <param name="scale">The scale to reach.</param>
	/// <param name="opacity">The opacity to reach, from 0 to 255.</param>
	/// <param name="frames">How long the move takes, in frames at 60 per second. At least 1.</param>
	public Task WaitForMovePicture(int id, Vector2 position, Vector2 scale, int opacity, int frames)
	{
		MovePicture(id, position, scale, opacity, frames);
		if (frames <= 0 || !PictureStates.TryGetValue(id, out PictureState state))
			return Task.CompletedTask;
		return state.MoveDone.Task;
	}

	/// <summary>
	/// Plays an animation on an animated picture.
	/// </summary>
	/// <remarks>
	/// The returned task completes when a non-looping animation finishes. For a looping animation, an unused id or an unknown animation, it completes immediately.
	/// </remarks>
	/// <param name="id">The picture's slot.</param>
	/// <param name="animation">The animation's name in the picture's <see cref="SpriteFrames"/>.</param>
	public Task PlayPictureAnimation(int id, string animation)
	{
		if (!PictureStates.TryGetValue(id, out PictureState state))
			return Task.CompletedTask;
		if (state.Node is not AnimatedSprite2D sprite || !sprite.SpriteFrames.HasAnimation(animation))
		{
			GD.PushError($"Picture {id} has no animation '{animation}'.");
			return Task.CompletedTask;
		}
		FinishPictureAnimation(state);
		sprite.Stop();
		sprite.Play(animation);
		if (sprite.SpriteFrames.GetAnimationLoopMode(animation) != SpriteFrames.LoopMode.None)
			return Task.CompletedTask;
		state.AnimationDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		return state.AnimationDone.Task;
	}

	/// <summary>
	/// Removes a picture. Does nothing if the slot isn't in use.
	/// </summary>
	/// <param name="id">The picture's slot.</param>
	public void ErasePicture(int id)
	{
		if (PictureStates.Remove(id, out PictureState state))
			RemovePicture(state);
	}

	/// <summary>
	/// Removes every picture.
	/// </summary>
	public void ClearPictures()
	{
		foreach (int id in PictureStates.Keys.ToList())
			ErasePicture(id);
	}

	private void RemovePicture(PictureState state)
	{
		StopPictureMove(state);
		FinishPictureAnimation(state);
		Pictures.RemoveChild(state.Node);
		state.Node.QueueFree();
	}

	private static void StopPictureMove(PictureState state)
	{
		state.Move?.Kill();
		state.Move = null;
		state.MoveDone?.TrySetResult();
		state.MoveDone = null;
	}

	private static void FinishPictureAnimation(PictureState state)
	{
		state.AnimationDone?.TrySetResult();
		state.AnimationDone = null;
	}

	private void SetPerfectheartOverlayVisible(bool visible)
	{
		PerfectheartOverlayDarken.Visible = visible;
		PerfectheartOverlay.Visible = visible;
	}

	internal Sprite2D SpawnPerfectheartOverlay(Vector2 position)
	{
		Sprite2D sprite = PerfectheartOverlaySprite.Instantiate<Sprite2D>();
		PerfectheartOverlayParent.AddChild(sprite);
		sprite.Modulate = Colors.Transparent;
		sprite.Position = position;
		Tween tween = sprite.CreateTween();
		tween.TweenProperty(sprite, "modulate:a", 1f, 1f);
		return sprite;
	}

	internal void SpawnOmoriIntros(IReadOnlyList<Enemy> omoris)
	{
		foreach (Enemy omori in omoris)
		{
			Node2D node = omori.Component.GetParent<Node2D>();
			OmoriIntroSprite sprite = OmoriIntroScene.Instantiate<OmoriIntroSprite>();
			sprite.ZIndex = node.ZIndex;
			sprite.ZAsRelative = node.ZAsRelative;
			node.AddSibling(sprite);
			sprite.GlobalPosition = node.GlobalPosition + IntroOffset;
			sprite.ShowDrawing(0);
			IntroSprites.Add(sprite);
		}
	}

	internal async Task<bool> PlayOmoriIntro(IReadOnlyList<Enemy> omoris, Func<bool> stop)
	{
		List<Enemy> targets = [.. omoris];
		List<OmoriIntroSprite> sprites = [.. IntroSprites];
		int delay = IntroDelayFrames;
		int count = IntroDrawingFrames;
		int index = 0;
		for (int frame = 1; ; frame++)
		{
			if (frame > IntroGateFrame)
				await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
			if (stop())
			{
				FreeOmoriIntros(sprites);
				return false;
			}
			if (delay > 0)
			{
				delay--;
				continue;
			}
			if (--count > 0)
				continue;
			count = IntroDrawingFrames;
			if (++index > IntroLastDrawing)
				break;
			foreach (OmoriIntroSprite sprite in sprites)
			{
				if (IsInstanceValid(sprite))
					sprite.ShowDrawing(index);
			}
		}
		FreeOmoriIntros(sprites);
		foreach (Enemy omori in targets)
			omori.SetOpacity(1f);
		return true;
	}

	private void FreeOmoriIntros(List<OmoriIntroSprite> sprites)
	{
		foreach (OmoriIntroSprite sprite in sprites)
		{
			IntroSprites.Remove(sprite);
			if (IsInstanceValid(sprite))
				sprite.QueueFree();
		}
	}

	/// <summary>
	/// Plays SNALEY's full-screen effect and waits for it to finish.
	/// </summary>
	public async Task WaitForSnaley()
	{
		if (!IsInstanceValid(Snaley))
			Snaley = SpawnEffect<TextureRect>(SnaleyScene);
		Snaley.Position = new Vector2(400f, 0f);
		Snaley.Modulate = Colors.Transparent;
		AudioManager.Instance.PlaySFX("BA_release_energy", volume: 0.9f);
		Tween tween = GetTree().CreateTween();
		tween.TweenProperty(Snaley, "position:x", 55f, 1.5f);
		tween.Parallel().TweenProperty(Snaley, "modulate:a", 1f, 1.5f);
		tween.TweenProperty(Snaley, "position:x", -200f, 1.5f);
		tween.Parallel().TweenProperty(Snaley, "modulate:a", 0f, 1.5f);
		tween.TweenInterval(2f);
		await ToSignal(tween, Tween.SignalName.Finished);
		FreeEffect(ref Snaley);
	}

	/// <summary>
	/// Plays HUMPHREY's swarm effect and waits for it to finish.
	/// </summary>
	/// <remarks>
	/// The screen turns black when it ends and stays black. Make sure to call <c>TintScreen(0, 0, 0, 0)</c> to restore it.
	/// </remarks>
	public async Task WaitForHumphreySwarm()
	{
		if (!IsInstanceValid(HumphreySwarm))
			HumphreySwarm = SpawnEffect<TextureRect>(HumphreySwarmScene);
		HumphreySwarm.Position = new Vector2(0, -65);
		Tween tween = GetTree().CreateTween();
		tween.TweenCallback(Callable.From(() => AudioManager.Instance.PlaySFX("ba_goop", 0.9f, 0.9f))).SetDelay(0.33f);
		tween.TweenProperty(HumphreySwarm, "position:y", -450f, 0.5f);
		tween.TweenCallback(Callable.From(() => TintScreen(-255, -255, -255, 0)));
		tween.TweenInterval(0.5f);
		await ToSignal(tween, Tween.SignalName.Finished);
		FreeEffect(ref HumphreySwarm);
	}

	/// <summary>
	/// Plays HUMPHREY's swallow animation over the screen and waits for it to finish.
	/// </summary>
	public async Task WaitForHumphreySwallow()
	{
		if (!IsInstanceValid(HumphreySwallow))
			HumphreySwallow = SpawnEffect<AnimatedSprite2D>(HumphreySwallowScene);
		AudioManager.Instance.PlaySFX("SE_humphrey_burp", volume: 0.9f);
		HumphreySwallow.Play();
		await UntilSignalOrFreed(HumphreySwallow, AnimatedSprite2D.SignalName.AnimationFinished);
		FreeEffect(ref HumphreySwallow);
	}
	
	/// <summary>
	/// Plays HUMPHREY's swallow animation with his face over the screen and waits for it to finish.
	/// </summary>
	public async Task WaitForHumphreyFaceSwallow()
	{
		if (!IsInstanceValid(HumphreyFaceSwallow))
			HumphreyFaceSwallow = SpawnEffect<AnimatedSprite2D>(HumphreyFaceSwallowScene);
		AudioManager.Instance.PlaySFX("SE_humphrey_burp", volume: 0.9f);
		HumphreyFaceSwallow.Play();
		await UntilSignalOrFreed(HumphreyFaceSwallow, AnimatedSprite2D.SignalName.AnimationFinished);
		FreeEffect(ref HumphreyFaceSwallow);
	}

	/// <summary>
	/// Plays the full-screen effect of ENCORE and waits for it to finish.
	/// </summary>
	public async Task WaitForEncore()
	{
		AudioManager.Instance.PlaySFX("SE_bs_realization", 0.9f, 0.9f);
		if (!IsInstanceValid(Encore))
			Encore = SpawnEffect<TextureRect>(EncoreScene);
		Encore.Modulate = Colors.Transparent;
		Tween tween = GetTree().CreateTween();
		tween.TweenProperty(Encore, "modulate:a", 1f, 1.5f);
		tween.TweenInterval(2f);
		tween.TweenProperty(Encore, "modulate:a", 0f, 1f);
		await ToSignal(tween, Tween.SignalName.Finished);
		FreeEffect(ref Encore);
	}

	/// <summary>
	/// Shows the CHERISH picture with one friend's lines and waits for the dialogue to finish.
	/// </summary>
	/// <remarks>
	/// The picture stays on screen until <see cref="HideCherish"/>.
	/// </remarks>
	/// <param name="index">Which friend is remembered: 0 KEL, 1 AUBREY, 2 HERO, 3 BASIL, 4 MARI.</param>
	public async Task PlayCherish(int index)
	{
		if (!IsInstanceValid(Cherish))
			Cherish = SpawnEffect<TextureRect>(CherishScene);
		Cherish.Modulate = Colors.Transparent;
		Tween tween = GetTree().CreateTween();
		tween.TweenProperty(Cherish, "modulate:a", 1f, 45 / 60f);
		await ToSignal(tween, Tween.SignalName.Finished);
		await Wait.Frames(45);
		string remember = "You remembered " + index switch
		{
			4 => "MARI's request.",
			3 => "BASIL's hope.",
			2 => "HERO's promise.",
			1 => "AUBREY's wish.",
			_ => "KEL's words."
		};
		DialogueManager.Instance.QueueMessage(remember);
		await DialogueManager.Instance.WaitForDialogue();
		await Wait.Seconds(1);
		switch (index)
		{
			case 4:
				string name = BattleManager.Instance.GetPartyMember(0).Name;
				DialogueManager.Instance.QueueMessage("MARI", $@"You'll forgive yourself...\|[br]Won't you... {name.ToUpper()}?");
				break;
			case 3:
				DialogueManager.Instance.QueueMessage("BASIL", @"Maybe one day...\| things can go back to the way they were before.");
				break;
			case 2:
				DialogueManager.Instance.QueueMessage("HERO", "Last time...");
				DialogueManager.Instance.QueueMessage("HERO", "We made the mistake of leaving each other when we needed each other the most.");
				DialogueManager.Instance.QueueMessage("HERO", @"This time...\| we'll stay together.");
				break;
			case 1:
				DialogueManager.Instance.QueueMessage("AUBREY", @"I hope you can find some peace...\| or you know...\| some happiness.");
				break;
			default:
				DialogueManager.Instance.QueueMessage("KEL", @"Friends...\! Friends are supposed to be there for each other.");
				break;
		}
		await DialogueManager.Instance.WaitForDialogue();
		await Wait.Frames(60);
	}

	/// <summary>
	/// Fades out the picture shown by <see cref="PlayCherish"/> and waits for the fade.
	/// </summary>
	public async Task HideCherish()
	{
		if (!IsInstanceValid(Cherish))
			return;
		Tween tween = GetTree().CreateTween();
		tween.TweenProperty(Cherish, "modulate:a", 0f, 45 / 60f);
		await ToSignal(tween, Tween.SignalName.Finished);
		FreeEffect(ref Cherish);
	}

	/// <summary>
	/// Fades the SUCCUMB picture to the given opacity and waits for the fade.
	/// </summary>
	/// <remarks>
	/// The picture is created automatically. An opacity of 0 removes it when the fade ends.
	/// </remarks>
	/// <param name="closed">True for the picture with closed eyes.</param>
	/// <param name="alpha">The target opacity, from 0 to 1.</param>
	/// <param name="seconds">How long the fade takes.</param>
	public async Task FadeSuccumb(bool closed, float alpha, float seconds)
	{
		if (!IsInstanceValid(Succumb))
		{
			Succumb = SpawnEffect<TextureRect>(SuccumbScene, overTint: true);
			Succumb.Modulate = Colors.Transparent;
		}
		Succumb.Texture = ResourceLoader.Load<Texture2D>(closed ? "res://assets/pictures/omori_succumb_closed.png" : "res://assets/pictures/omori_succumb.png");
		Tween tween = GetTree().CreateTween();
		tween.TweenProperty(Succumb, "modulate:a", alpha, seconds);
		await ToSignal(tween, Tween.SignalName.Finished);
		if (alpha <= 0f)
			FreeEffect(ref Succumb);
	}

	internal void DespawnAll()
	{
		foreach (Node child in PerfectheartOverlayParent.GetChildren())
			child.QueueFree();
		FreeOmoriIntros([.. IntroSprites]);
		FreeEffect(ref ReleaseEnergy);
		FreeEffect(ref ReleaseEnergyBasil);
		FreeEffect(ref RedHands);
		FreeEffect(ref FlowerCrown);
		FreeEffect(ref Photograph);
		FreeEffect(ref Snaley);
		FreeEffect(ref HumphreySwarm);
		FreeEffect(ref Encore);
		FreeEffect(ref Cherish);
		FreeEffect(ref Succumb);
		FreeEffect(ref HumphreySwallow);
		FreeEffect(ref HumphreyFaceSwallow);
	}

	private T SpawnEffect<T>(PackedScene scene, bool overTint = false) where T : Node
	{
		T effect = scene.Instantiate<T>();
		FullScreenEffectNode.AddChild(effect);
		FullScreenEffectNode.MoveChild(effect, ScreenTint.GetIndex() + (overTint ? 1 : 0));
		return effect;
	}

	private static void FreeEffect<T>(ref T live) where T : Node
	{
		T effect = live;
		live = null;
		if (!IsInstanceValid(effect))
			return;
		effect.GetParent()?.RemoveChild(effect);
		effect.QueueFree();
	}

	private static Task UntilSignalOrFreed(Node node, StringName signal)
	{
		TaskCompletionSource done = new();
		node.Connect(signal, Callable.From(done.TrySetResult), (uint)ConnectFlags.OneShot);
		node.TreeExiting += () => Callable.From(done.TrySetResult).CallDeferred();
		return done.Task;
	}

	private PlayingAnimation StartAnimation(int id, Vector2 position, bool targetsEnemy, Actor target = null, int? layer = null)
	{
		if (!Animations.TryGetValue(id, out RPGMAnimatedSprite animation))
		{
			GD.PrintErr("Unknown animation: " + id);
			return null;
		}

		int index = -4;
		if (!targetsEnemy)
		{
			switch (animation.Layer)
			{
				case 0:
					index = 4;
					break;
				case 1:
					index = 6;
					break;
				case 2:
					index = 7;
					break;
				default:
					index = 11;
					break;
			}
		}

		if (animation.TryGetFrameSFX(0, out List<SFX> sfx))
		{
			sfx.ForEach(AudioManager.Instance.PlaySFX);
		}

		if (animation.TryGetFrameShake(0, out Shake shake))
		{
			InitShake(shake);
		}

		if (animation.Position == 3)
			position = new Vector2(320, 240);
		else if (animation.Position == 0 && target?.Component != null)
			position.Y -= target.Component.HalfHeight;
		else if (animation.Position == 2 && target?.Component != null)
			position.Y += target.Component.HalfHeight;

		PlayingAnimation playing = new(animation, position, layer ?? index, target);
		if (targetsEnemy)
			EnemyAnimations.AddChild(playing);
		else
		{
			AddChild(playing);
			ApplyAnimationTone(playing);
		}
		PlayingAnimations.Add(playing);
		if (animation.TryGetFrameFlash(0, out List<Flash> flashes))
		{
			flashes.ForEach(playing.StartFlash);
		}
		return playing;
	}

	internal PlayingAnimation PreviewAnimation(int id, int layer)
	{
		if (!Animations.TryGetValue(id, out RPGMAnimatedSprite animation))
			return null;

		if (animation.TryGetFrameSFX(0, out List<SFX> sfx))
		{
			sfx.ForEach(AudioManager.Instance.PlaySFX);
		}

		if (animation.TryGetFrameShake(0, out Shake shake))
		{
			InitShake(shake);
		}

		PlayingAnimation playing = new(animation, new Vector2(320, 240), layer);
		PlayingAnimations.Add(playing);
		if (animation.TryGetFrameFlash(0, out List<Flash> flashes))
		{
			flashes.ForEach(playing.StartFlash);
		}
		return playing;
	}

	/// <summary>
	/// Stops every playing animation at once and ends any screen shake.
	/// </summary>
	public void StopAllAnimations()
	{
		List<PlayingAnimation> stopping = [.. PlayingAnimations];
		PlayingAnimations.Clear();
		foreach (PlayingAnimation animation in stopping)
		{
			animation.RestoreTarget();
			animation.EmitSignal(PlayingAnimation.SignalName.Finished);
			animation.QueueFree();
		}
		ResetShake();
		EmitSignal(SignalName.AnimationFinished);
	}

	internal IEnumerable<RPGMAnimatedSprite> GetAllAnimations()
	{
		return Animations.Values;
	}
}

#pragma warning disable CS0649
internal class AnimationInfo
{
	public int Id;
	public int Layer;
	public int Position;
	public string Texture;
	public string AltTexture;
	public float[][][] Frames;
	public SFXInfo[] SFX;
	public ShakeInfo[] Shake;
	public int[][] Flash;
}

internal class SFXInfo
{
	public int Frame;
	public string Name;
	public float Pitch;
	public float Volume;
}

internal class ShakeInfo
{
	public int Frame;
	public int Power;
	public int Speed;
	public int Duration;
}
#pragma warning restore CS0649
