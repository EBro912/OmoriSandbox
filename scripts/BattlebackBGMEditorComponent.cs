using System;
using Godot;
using OmoriSandbox.Extensions;

namespace OmoriSandbox.Editor;

internal partial class BattlebackBGMEditorComponent : Control
{
    public override void _Process(double delta)
    {
        if (PreviewingBGM && !BGMPlayer.Editable)
        {
            BGMPlayer.Value = BGMPreview.GetPlaybackPosition() + AudioServer.GetTimeSinceLastMix();
        }
    }

    public void Init(AudioStreamPlayer bgmPreview, BattlebackDisplayComponent battlebackPreview)
    {
	    BGMPreview = bgmPreview;
	    BattlebackPreview = battlebackPreview;
	    
        foreach (string battleback in BattlebackManager.Instance.GetAllBattlebacks())
        {
            BattlebackDropdown.AddItem(battleback);
        }

        foreach (string bgm in AudioManager.Instance.GetAllBGM())
        {
            BGMDropdown.AddItem(bgm);
        }
        
        BGMDropdown.Selected = BGMDropdown.GetItemIndex("battle_vf");
        if (AudioManager.Instance.TryGetBGM("battle_vf", out AudioStreamOggVorbis stream))
        {
            BGMPlayer.MaxValue = stream.GetLength();
            LoopPoint.MaxValue = stream.GetLength();
            BGMPlayButton.Text = "Play";
            BGMPlayer.Editable = true;
            if (!OtherPreviewPlaying)
            {
                SetPreviewStream(stream, AudioManager.Instance.GetDefaultBGMLoopOffset("battle_vf"));
                BGMPreview.Play();
                BGMPreview.StreamPaused = true;
            }
        }
        
        BattlebackDropdown.Selected = BattlebackDropdown.GetItemIndex("battleback_vf_default");
		BattlebackDropdown.ItemSelected += idx =>
		{
			string battleback = BattlebackDropdown.GetItemText((int)idx);
			BattlebackPreview.SetBattleback(battleback);	
		};
				
		BGMDropdown.ItemSelected += idx =>
		{
			bool otherPlaying = OtherPreviewPlaying;
			if (!otherPlaying)
				BGMPreview.Stop();
			BGMPlayerTimer.Text = "00:00.00";
			BGMPlayer.Value = 0;
			BGMPlayer.MaxValue = 0;
			BGMPlayer.Editable = true;
			BGMPlayButton.Text = "Play";
			BGMPitch.Value = 1;
			TrackLoopPoint = 0;
			LoopPoint.Value = 0;
			LoopPoint.MaxValue = 0;
			PreviewingBGM = false;
			string bgm = BGMDropdown.GetItemText((int)idx);
			if (AudioManager.Instance.TryGetBGM(bgm, out AudioStreamOggVorbis s))
			{
				double trackLoopPoint = AudioManager.Instance.GetDefaultBGMLoopOffset(bgm);
				if (!otherPlaying)
					SetPreviewStream(s, trackLoopPoint);
				BGMPlayer.MaxValue = s.GetLength();
				LoopPoint.MaxValue = s.GetLength();
				LoopPoint.Value = trackLoopPoint;
				TrackLoopPoint = LoopPoint.Value;
				BGMPlayButton.Text = "Play";
				if (!otherPlaying)
				{
					BGMPreview.Play();
					BGMPreview.StreamPaused = true;
				}
			}
		};
		
		BGMPlayButton.Pressed += () =>
		{
			if (BGMDropdown.Selected == -1)
				return;

			if (BGMPlayButton.Text == "Play")
			{
				if (!AudioManager.Instance.TryGetBGM(SelectedBGM, out AudioStreamOggVorbis s))
					return;
				BGMPlayButton.Text = "Pause";
				SetPreviewStream(s, LoopPoint.Value);
				BGMPlayer.MaxValue = s.GetLength();
				BGMPreview.PitchScale = (float)BGMPitch.Value;
				BGMPreview.Play((float)BGMPlayer.Value);
				BGMPlayer.Editable = false;
				PreviewingBGM = true;
			}
			else
			{
				BGMPlayButton.Text = "Play";
				BGMPreview.StreamPaused = true;
				BGMPlayer.Editable = true;
				PreviewingBGM = false;
			}
		};
		
		LoopSetCurrentButton.Pressed += () =>
		{
			LoopPoint.Value = BGMPlayer.Value;
		};

		LoopPoint.ValueChanged += value =>
		{
			if (value == 0 && TrackLoopPoint > 0)
			{
				LoopPoint.Value = TrackLoopPoint;
				return;
			}
			if (!OtherPreviewPlaying && BGMPreview.Stream is AudioStreamOggVorbis s)
			{
				if (value < s.GetLength())
					s.LoopOffset = value;
			}
		};

		BGMPlayer.ValueChanged += value =>
		{
			BGMPlayerTimer.Text = TimeSpan.FromSeconds(value).ToString(@"mm\:ss\.ff");
		};

		BGMPitch.ValueChanged += value =>
		{
			if (!OtherPreviewPlaying)
				BGMPreview.PitchScale = (float)value;
		};
    }

    public void Stop()
    {
	    if (PreviewingBGM)
	    {
		    BGMPlayButton.EmitSignal(BaseButton.SignalName.Pressed);
	    }
    }

    public void Load()
    {
	    BattlebackDropdown.EmitSignal(OptionButton.SignalName.ItemSelected, BattlebackDropdown.Selected);
	    string bgm = BGMDropdown.GetItemText(BGMDropdown.Selected);
	    if (AudioManager.Instance.TryGetBGM(bgm, out AudioStreamOggVorbis s))
	    {
		    SetPreviewStream(s, LoopPoint.Value);
		    BGMPlayer.MaxValue = s.GetLength();
		    LoopPoint.MaxValue = s.GetLength();
		    BGMPreview.PitchScale = (float)BGMPitch.Value;
		    BGMPlayButton.Text = "Play";
		    BGMPreview.Play();
		    BGMPreview.Seek((float)BGMPlayer.Value);
		    BGMPreview.StreamPaused = true;
	    }
    }

    public void Reset()
    {
	    SelectedBattleback = "battleback_vf_default";
	    SelectedBGM = "battle_vf";
	    BattlebackPreview.SetBattleback(SelectedBattleback);
    }

    internal void RefreshLists()
    {
        EditorManager.Refill(BattlebackDropdown, BattlebackManager.Instance.GetAllBattlebacks());
        EditorManager.Refill(BGMDropdown, AudioManager.Instance.GetAllBGM());
    }

    private void SetPreviewStream(AudioStreamOggVorbis source, double loopOffset)
    {
	    AudioStreamOggVorbis preview = (AudioStreamOggVorbis)source.Duplicate();
	    if (loopOffset < preview.GetLength())
		    preview.LoopOffset = loopOffset;
	    BGMPreview.Stream = preview;
    }
    
    public string SelectedBattleback
    {
	    get => BattlebackDropdown.GetItemText(BattlebackDropdown.Selected);
	    set
	    {
		    int index = BattlebackDropdown.GetItemIndex(value);
		    if (index == -1)
		    {
			    GD.PushWarning($"Failed to load battleback {value}, falling back to default.");
			    value = "battleback_vf_default";
			    index = BattlebackDropdown.GetItemIndex(value);
		    }
		    BattlebackDropdown.Selected = index;
	    }
    }

    public string SelectedBGM
    {
	    get => BGMDropdown.GetItemText(BGMDropdown.Selected);
	    set
	    {
		    BGMDropdown.Selected = BGMDropdown.GetItemIndex(value);
		    if (BGMDropdown.Selected == -1)
		    {
			    GD.PushWarning($"Failed to load BGM {value}, falling back to default.");
			    value = "battle_vf";
			    BGMDropdown.Selected = BGMDropdown.GetItemIndex(value);
		    }

		    BGMDropdown.EmitSignal(OptionButton.SignalName.ItemSelected, [BGMDropdown.Selected]);
	    }
    }

    public double BGMPitchValue
    {
	    get => BGMPitch.Value;
	    set => BGMPitch.Value = Math.Clamp(value, 0.1d, 2.0d);
    }
    public double BGMLoopPointValue 
    {
	    get => LoopPoint.Value == TrackLoopPoint ? 0 : LoopPoint.Value;
	    set => LoopPoint.Value = value > 0 ? value : TrackLoopPoint;
    }

    private bool OtherPreviewPlaying => !PreviewingBGM && BGMPreview.Playing && !BGMPreview.StreamPaused;
    private bool PreviewingBGM;
    private double TrackLoopPoint;
    private AudioStreamPlayer BGMPreview;
    private BattlebackDisplayComponent BattlebackPreview;
    [Export] private OptionButton BattlebackDropdown;
    [Export] private OptionButton BGMDropdown;
    [Export] private SpinBox BGMPitch;
    [Export] private Button BGMPlayButton;
    [Export] private Button LoopSetCurrentButton;
    [Export] private SpinBox LoopPoint;
    [Export] private Label BGMPlayerTimer;
    [Export] private HSlider BGMPlayer;
}