using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Godot;
using OmoriSandbox.Actors;
using OmoriSandbox.Editor;
using OmoriSandbox.Extensions;

namespace OmoriSandbox;

/// <summary>
/// Handles displaying messages in the battle log during battles.
/// </summary>
public partial class BattleLogManager : Control
{
	/// <summary>
	/// Fired whenever the battle log has finished logging messages.
	/// </summary>
	[Signal] public delegate void FinishedLoggingEventHandler();

	[Export] private PackedScene LogLine;
	[Export] private RichTextLabel ImmediateLabel;
	[Export] private Font Font;
	[Export] private Sprite2D Icon;
	[Export] private Control LineContainer;

	internal CanvasItem[] TextNodes => [ImmediateLabel, Icon, LineContainer];

	private readonly Queue<string> MessageQueue = [];
	private readonly Queue<string> LineQueue = [];
	private readonly List<Control> ActiveLines = [];
	private const int HEIGHT = 27;
	private const int FONT_SIZE = 24;
	private const float MAX_LINE_WIDTH = 335f;
	private readonly Vector2I NO_ICON = new(335, 78);
	private readonly Vector2I WITH_ICON = new(275, 78);
	private const int ICON_SIZE = 108;
	private readonly Dictionary<string, Texture2D> ModIconSheets = [];

	// normal position and description position are different to match base omori - pliplupp
	private readonly Vector2I NormalPosition = new(14, 0);
	private readonly Vector2I DescPosition = new(10, 1);
	
	/// <summary>
	/// Returns true when the battle log is busy with messages.
	/// </summary>
	public bool IsProcessingMessage { get; private set; }

	// tracks the current "generation" of messages
	// if the battlelog is ever cleared and the queue is emptied, lingering message events won't fire
	private int Generation;
	public static BattleLogManager Instance { get; private set; }

	public override void _EnterTree()
	{
		Instance = this;
	}

	/// <summary>
	/// Queues a message to be displayed in the battle log that shows the names of actors.<br/>
	/// Accepts Godot BBCode for formatting.
	/// </summary>
	/// <remarks>
	/// You can use [actor] and [target] in the message string to replace them with <paramref name="self"/> and <paramref name="target"/> respectively.
	/// </remarks>
	/// <param name="self">The actor to replace [actor] with in the <paramref name="message"/>.</param>
	/// <param name="target">The actor to replace [target] with in the <paramref name="message"/>.</param>
	/// <param name="message">The message to display. Occurences of the \n character will split the message up into different logs.</param>
	public void QueueMessage(Actor self, Actor target, string message)
	{
		QueueMessage(ParseMessage(self, target, message));
	}

	/// <summary>
	/// Queues a message to be displayed in the battle log that shows the names of the actor.<br/>
	/// Accepts Godot BBCode for formatting.
	/// </summary>
	/// <remarks>
	/// You can use [actor] in the message string to replace it with <paramref name="actor"/>.
	/// </remarks>
	/// <param name="actor">The actor to replace [actor] with in the <paramref name="message"/>.</param>
	/// <param name="message">The message to display. Occurences of the \n character will split the message up into different logs.</param>
	public void QueueMessage(Actor actor, string message)
	{
		QueueMessage(ParseMessage(actor, null, message));
	}

	/// <summary>
	/// Queues a message to be displayed in the battle log.<br/>
	/// Accepts Godot BBCode for formatting.
	/// </summary>
	/// <param name="message">The message to display. Occurrences of the \n character will split the message up into different logs.</param>
	public void QueueMessage(string message)
	{
		MessageQueue.Enqueue(message);

		if (!IsProcessingMessage)
			ProcessMessage();
	}

	/// <summary>
	/// Immediately shows a message in the battle log.<br/>
	/// Accepts Godot BBCode for formatting.
	/// </summary>
	/// <param name="message">The message to display.</param>
	public void ShowMessage(string message)
	{
		ImmediateLabel.Size = NO_ICON;
		ImmediateLabel.Position = NormalPosition;
		Icon.Visible = false;
		ImmediateLabel.Text = message;
	}

	/// <summary>
	/// Immediately shows a message in the battle log, but with the alternate position used for item/skill descriptions.<br/>
	/// Accepts Godot BBCode for formatting.
	/// </summary>
	/// <param name="message">The message to display.</param>
	public void ShowDescription(string message)
	{
		ImmediateLabel.Size = NO_ICON;
		ImmediateLabel.Position = DescPosition;
		Icon.Visible = false;
		ImmediateLabel.Text = message;
	}

	/// <summary>
	/// Immediately shows a message in the battle log, as well as an item icon from the specified <see cref="spritesheetPath"/>.<br/>
	/// Accepts Godot BBCode for formatting.
	/// </summary>
	/// <param name="message">The message to display.</param>
	/// <param name="spritesheetPath">The path to the spritesheet to use, either a <c>res://</c> path or a PNG path relative to your mod's folder such as <c>MyMod/assets/icons.png</c>.</param>
	/// <param name="index">The atlas index of the sprite.</param>
	public void ShowMessageWithIcon(string message, string spritesheetPath, int index)
	{
		ImmediateLabel.Size = WITH_ICON;
		ImmediateLabel.Position = DescPosition;
		Texture2D sheet = LoadIconSheet(spritesheetPath);
		Icon.Visible = sheet != null;
		if (sheet != null)
		{
			Icon.Texture = sheet;
			int columns = Math.Max(1, sheet.GetWidth() / ICON_SIZE);
			int column = index % columns;
			int row = index / columns;
			Icon.RegionEnabled = true;
			Icon.RegionRect = new Rect2(column * ICON_SIZE, row * ICON_SIZE, ICON_SIZE, ICON_SIZE);
		}
		ImmediateLabel.Text = message;
	}

	private Texture2D LoadIconSheet(string path)
	{
		path ??= "";
		if (path.StartsWith("res://"))
		{
			if (ResourceLoader.Exists(path) && ResourceLoader.Load(path) is Texture2D texture)
				return texture;
			GD.PushError("Failed to find icon spritesheet at path: " + path);
			return null;
		}
		if (ModIconSheets.TryGetValue(path, out Texture2D cached))
			return cached;
		Texture2D loaded = null;
		if (!SandboxExtensions.IsSafeModPath(path))
			GD.PushError($"Invalid icon spritesheet path '{path}' (path traversal not allowed)");
		else if (!FileAccess.FileExists("user://mods/" + path))
			GD.PushError("Failed to find icon spritesheet at path: user://mods/" + path);
		else
			loaded = ImageTexture.CreateFromImage(Image.LoadFromFile("user://mods/" + path));
		ModIconSheets[path] = loaded;
		return loaded;
	}

	/// <summary>
	/// Immediately shows a message in the battle log, clearing any queued or active messages first.
	/// </summary>
	/// <param name="message">The message to display.</param>
	public void ClearAndShowMessage(string message)
	{
		ClearBattleLog();
		ShowMessage(message);
	}

	/// <summary>
	/// Immediately shows a message in the battle log, clearing any queued or active messages first. Uses the alternate position meant for item/skill descriptions
	/// </summary>
	/// <param name="message">The message to display.</param>
	public void ClearAndShowDescription(string message)
	{
		ClearBattleLog();
		ShowDescription(message);
	}

	/// <summary>
	/// Immediately shows a message in the battle log, clearing any queued or active messages first.<br/>
	/// Also shows an item icon from the specified <see cref="spritesheetPath"/>.
	/// </summary>
	/// <param name="message">The message to display.</param>
	/// <param name="spritesheetPath">The path to the spritesheet to use, either a <c>res://</c> path or a PNG path relative to your mod's folder such as <c>MyMod/assets/icons.png</c>.</param>
	/// <param name="index">The atlas index of the sprite.</param>
	public void ClearAndShowMessageWithIcon(string message, string spritesheetPath, int index)
	{
		ClearBattleLog();
		ShowMessageWithIcon(message, spritesheetPath, index);
	}

	/// <summary>
	/// Immediately shows a message in the battle log, clearing any queued or active messages first.
	/// </summary>
	/// <remarks>
	/// You can use [actor] and [target] in the message string to replace them with <paramref name="self"/> and <paramref name="target"/> respectively.
	/// </remarks>
	/// <param name="self">The actor representing the sender of the message.</param>
	/// <param name="target">The actor representing the recipient of the message.</param>
	/// <param name="message">The raw message to be formatted and displayed.</param>
	public void ClearAndShowMessage(Actor self, Actor target, string message)
	{
		ClearAndShowMessage(ParseMessage(self, target, message));
	}

	/// <summary>
	/// Immediately shows a message in the battle log, clearing any queued or active messages first.<br/>
	/// Also shows an item icon from the specified <see cref="spritesheetPath"/>.
	/// </summary>
	/// <remarks>
	/// You can use [actor] and [target] in the message string to replace them with <paramref name="self"/> and <paramref name="target"/> respectively.
	/// </remarks>
	/// <param name="self"></param>
	/// <param name="target"></param>
	/// <param name="message"></param>
	/// <param name="spritesheetPath"></param>
	/// <param name="index"></param>
	public void ClearAndShowMessageWithIcon(Actor self, Actor target, string message, string spritesheetPath, int index)
	{
		ClearAndShowMessageWithIcon(ParseMessage(self, target, message), spritesheetPath, index);
	}

	/// <summary>
	/// Clears the battle log of all queued and active messages.
	/// </summary>
	/// <remarks>
	/// See <see cref="ClearAndShowMessage(string)"/> for a shorthand to clear the log and show a message.
	/// </remarks>
	public void ClearBattleLog()
	{
		Generation++;
		MessageQueue.Clear();
		LineQueue.Clear();
		ActiveLines.ForEach(x => x.QueueFree());
		ActiveLines.Clear();
		ImmediateLabel.Text = "";
		Icon.Visible = false;
		IsProcessingMessage = false;
	}

	/// <summary>
	/// Waits for the battle log to finish logging messages.
	/// </summary>
	/// <remarks>
	/// This method should be avoided unless you know what you're doing.
	/// In most situations, battle log waiting will be handled for you automatically.
	/// </remarks>
	public async Task WaitForBattleLog()
	{
		if (!IsProcessingMessage)
			return;
		
		await ToSignal(this, SignalName.FinishedLogging);
	}

	private string ParseMessage(Actor self, Actor target, string message)
	{
		return message.Replace("[actor]", self == null ? "" : self.Name.ToUpper()).Replace("[target]", target == null ? "" : target.Name.ToUpper());
	}

	private async Task ProcessMessage()
	{
		IsProcessingMessage = true;
		int gen = Generation;
		while (MessageQueue.Count > 0)
		{
			string next = MessageQueue.Dequeue();

			foreach (string wrap in WrapLines(next))
				LineQueue.Enqueue(wrap);

			await ProcessLines(gen);
			// avoid firing the finished event if the message is no longer valid
			if (gen != Generation)
				return;
		}

		IsProcessingMessage = false;
		EmitSignal(SignalName.FinishedLogging);
	}

	private async Task ProcessLines(int gen)
	{
		while (LineQueue.Count > 0)
		{
			// when the log is full, the new line spawns one slot beneath the box and
			// gets revealed by the clip mask as the whole stack shifts up, like vanilla
			bool scrolling = ActiveLines.Count >= 3;
			while (ActiveLines.Count >= 3)
			{
				MoveOffScreen(ActiveLines[0]);
				ActiveLines.RemoveAt(0);
			}

			Control newLine = LogLine.Instantiate<Control>();
			newLine.GetNode<RichTextLabel>("Label").Text = LineQueue.Dequeue();
			newLine.Position = new Vector2(11, (ActiveLines.Count + (scrolling ? 1 : 0)) * HEIGHT);
			newLine.Modulate = new Color(1f, 1f, 1f, 0f);
			LineContainer.AddChild(newLine);
			ActiveLines.Add(newLine);

			Tween tween = GetTree().CreateTween();
			tween.TweenProperty(newLine, "modulate:a", 1f, 0.15f);

			for (int i = 0; i < ActiveLines.Count; i++)
			{
				Control line = ActiveLines[i];
				Vector2 target = new(11, i * HEIGHT);
				Tween repositionTween = GetTree().CreateTween();
				repositionTween.TweenProperty(line, "position", target, 0.15f)
							   .SetTrans(Tween.TransitionType.Sine);
			}

			await ToSignal(GetTree().CreateTimer(MessageDelay), "timeout");
			// exit early if the message is no longer valid
			if (gen != Generation)
				return;
		}
	}

	internal List<string> WrapLines(string message)
	{
		List<string> result = [];
		if (!message.Contains('['))
		{
			// treat \n as a deliberate line break
			// only autowrap lines that are actually longer than the box
			foreach (string line in message.Split('\n'))
				result.AddRange(WordWrap(line));
			return result;
		}

		MatchCollection tags = TagPattern.Matches(message);
		HashSet<int> carried = [];
		foreach (Match tag in tags)
		{
			if (tag.Groups[1].Value.Length == 0
			    && message.IndexOf($"[/{tag.Groups[2].Value}]", tag.Index + tag.Length, StringComparison.Ordinal) >= 0)
				carried.Add(tag.Index);
		}
		RichTextLabel parser = new() { BbcodeEnabled = true };
		try
		{
			List<(string Name, string Text)> open = [];
			int start = 0;
			foreach (string piece in message.Split('\n'))
			{
				WrapTaggedPiece(piece, start, tags, carried, open, parser, result);
				start += piece.Length + 1;
			}
		}
		finally
		{
			parser.Free();
		}
		return result;
	}

	private static readonly Regex TagPattern = TagRegex();

	private void WrapTaggedPiece(string piece, int start, MatchCollection tags, HashSet<int> carried,
		List<(string Name, string Text)> open, RichTextLabel parser, List<string> result)
	{
		List<Match> pieceTags = tags.Where(tag => tag.Index >= start && tag.Index < start + piece.Length).ToList();
		string prefix = string.Concat(open.Select(tag => tag.Text));
		if (string.IsNullOrWhiteSpace(piece) || FitsParsed(prefix + piece, parser))
		{
			EmitTagged(piece, start, pieceTags, carried, open, result);
			return;
		}

		List<(int Start, int End)> words = [];
		int wordStart = -1;
		for (int i = 0; i <= piece.Length; i++)
		{
			Match inside = i < piece.Length ? pieceTags.FirstOrDefault(tag => tag.Index - start <= i && i < tag.Index - start + tag.Length) : null;
			bool space = i == piece.Length || (piece[i] == ' ' && inside == null);
			if (space)
			{
				if (wordStart >= 0)
					words.Add((wordStart, i));
				wordStart = -1;
			}
			else if (wordStart < 0)
				wordStart = i;
		}

		int lineStart = words[0].Start;
		int lineEnd = words[0].End;
		for (int i = 1; i < words.Count; i++)
		{
			string candidate = string.Concat(open.Select(tag => tag.Text)) + piece[lineStart..words[i].End];
			if (FitsParsed(candidate, parser))
			{
				lineEnd = words[i].End;
				continue;
			}
			EmitTagged(piece[lineStart..lineEnd], start + lineStart, pieceTags, carried, open, result);
			lineStart = words[i].Start;
			lineEnd = words[i].End;
		}
		EmitTagged(piece[lineStart..lineEnd], start + lineStart, pieceTags, carried, open, result);
	}

	private static void EmitTagged(string content, int start, List<Match> pieceTags, HashSet<int> carried,
		List<(string Name, string Text)> open, List<string> result)
	{
		string prefix = string.Concat(open.Select(tag => tag.Text));
		foreach (Match tag in pieceTags.Where(tag => tag.Index >= start && tag.Index < start + content.Length))
		{
			string name = tag.Groups[2].Value;
			if (tag.Groups[1].Value.Length > 0)
			{
				int last = open.FindLastIndex(entry => entry.Name == name);
				if (last >= 0)
					open.RemoveAt(last);
			}
			else if (carried.Contains(tag.Index))
				open.Add((name, tag.Value));
		}
		string closers = string.Concat(Enumerable.Reverse(open).Select(tag => $"[/{tag.Name}]"));
		result.Add(prefix + content + closers);
	}

	private bool FitsParsed(string text, RichTextLabel parser)
	{
		parser.Text = text;
		return Fits(parser.GetParsedText());
	}

	private List<string> WordWrap(string text)
	{
		List<string> result = [];

		if (string.IsNullOrWhiteSpace(text) || Fits(text))
		{
			result.Add(text);
			return result;
		}

		string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		StringBuilder line = new(words[0]);

		for (int i = 1; i < words.Length; i++)
		{
			string word = words[i];
			if (Fits(line + " " + word))
			{
				line.Append(' ').Append(word);
			}
			else
			{
				result.Add(line.ToString());
				line.Clear();
				line.Append(word);
			}
		}
		result.Add(line.ToString());
		return result;
	}

	private bool Fits(string text)
	{
		return Font.GetStringSize(text, HorizontalAlignment.Left, -1, FONT_SIZE).X <= MAX_LINE_WIDTH;
	}

	private void MoveOffScreen(Control line)
	{
		Tween tween = GetTree().CreateTween().SetParallel();
		tween.TweenProperty(line, "position", new Vector2(11, -HEIGHT), 0.15f)
			.SetTrans(Tween.TransitionType.Sine);
		tween.TweenProperty(line, "modulate:a", 0f, 0.15f)
			.SetTrans(Tween.TransitionType.Sine);
		tween.Chain().TweenCallback(Callable.From(line.QueueFree));
	}

	private float MessageDelay => 1f - SettingsMenuManager.Instance.BattlelogSpeed * 0.15f;

    [GeneratedRegex(@"\[(/?)([^\[\]\s=]+)[^\[\]\n]*\]")]
    private static partial Regex TagRegex();
}
