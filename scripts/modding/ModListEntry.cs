using System;
using Godot;
using OmoriSandbox.Editor;

namespace OmoriSandbox.Modding;

internal partial class ModListEntry : Control
{
    [Export] private TextureRect Icon;
    [Export] private Label NameVersion;
    [Export] private Label Status;
    [Export] private Label Author;
    [Export] private Label Description;
    [Export] private Button DetailsButton;
    [Export] private Button RemoveButton;

    internal string Key { get; set; }
    internal string Details { get; set; }
    internal bool IsFailed { get; private set; }
    internal Color? StatusColor { get; private set; }

    internal event Action DetailsPressed;
    internal event Action RemovePressed;

    public override void _Ready()
    {
        DetailsButton.Pressed += () => DetailsPressed?.Invoke();
        RemoveButton.Pressed += () => RemovePressed?.Invoke();
    }

    public void SetData(ModMetadata data)
    {
        NameVersion.Text = $"{data.Name} v{data.Version}";
        Author.Text = "by " + data.Author;
        Description.Text = data.Description;
        Description.Visible = !string.IsNullOrEmpty(data.Description);
    }

    public void SetIcon(Texture2D icon)
    {
        Icon.Texture = icon;
    }

    public void MarkErrors()
    {
        SetStatus("Load errors, select for details", Colors.Orange);
    }

    internal void MarkFailed(string title, string reason, string author = null)
    {
        NameVersion.Text = title;
        SetStatus("Failed to load", Colors.OrangeRed);
        Author.Text = author == null ? "" : "by " + author;
        Author.Visible = author != null;
        Description.Text = reason;
        Details = reason;
        IsFailed = true;
    }

    internal void MarkPending(string note)
    {
        SetStatus(note, Colors.Orange);
        if (RemoveButton.HasFocus() && MainMenuManager.Instance.UsingController)
            DetailsButton.GrabFocus();
        RemoveButton.Visible = false;
    }

    internal void ShowRemove(bool visible)
    {
        RemoveButton.Visible = visible;
    }

    internal void FocusRow(bool hideFocus)
    {
        DetailsButton.GrabFocus(hideFocus);
    }

    private void SetStatus(string text, Color color)
    {
        Status.Text = text;
        Status.AddThemeColorOverride("font_color", color);
        Status.Visible = true;
        StatusColor = color;
    }
}