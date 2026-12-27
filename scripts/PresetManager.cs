using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Newtonsoft.Json;
using OmoriSandbox.Modding;
using FileAccess = Godot.FileAccess;

namespace OmoriSandbox;

internal partial class PresetManager : Node
{
    public static PresetManager Instance { get; private set; }

    internal event Action PresetsChanged;

    private readonly Dictionary<string, BattlePreset> Presets = [];
    private readonly Dictionary<string, string> ModPresets = [];
    private readonly Dictionary<string, string> PresetFiles = [];
    private readonly List<string> SkippedFiles = [];

    internal IReadOnlyList<string> SkippedPresetFiles => SkippedFiles;
    
    public override void _EnterTree()
    {
        Instance = this;
        
        CreatePresetDirIfMissing();
        
        LoadPresetFiles();
    }

    internal void ReloadPresets()
    {
        foreach (string name in Presets.Keys.Where(name => !ModPresets.ContainsKey(name)).ToList())
            Presets.Remove(name);
        PresetFiles.Clear();
        SkippedFiles.Clear();
        CreatePresetDirIfMissing();
        LoadPresetFiles();
        PresetsChanged?.Invoke();
    }

    private void LoadPresetFiles()
    {
        string[] presets = DirAccess.GetFilesAt("user://presets");
        foreach (string file in presets)
        {
            if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                using FileAccess f = FileAccess.Open("user://presets/" + file, FileAccess.ModeFlags.Read);
                if (f == null)
                {
                    GD.PrintErr($"Failed to open file {file}:\n {FileAccess.GetOpenError()}");
                    SkippedFiles.Add($"{file}: couldn't be opened");
                    continue;
                }
                BattlePreset preset;
                try
                {
                    preset = ParsePreset(f.GetAsText());
                }
                catch (KeyNotFoundException ek)
                {
                    GD.PrintErr($"Failed to parse preset {file} due to missing key:\n{ek}");
                    SkippedFiles.Add($"{file}: isn't a valid preset");
                    continue;
                }
                catch (Exception ex)
                {
                    GD.PrintErr($"Failed to parse preset {file} due to an error:\n{ex}");
                    SkippedFiles.Add($"{file}: isn't a valid preset");
                    continue;
                }

                if (preset == null)
                {
                    SkippedFiles.Add($"{file}: is empty");
                    continue;
                }

                if (!Presets.TryAdd(preset.Name, preset))
                {
                    GD.PrintErr($"Failed to load preset {preset.Name}, a preset with this name already exists.");
                    SkippedFiles.Add($"{file}: has the same name as another preset (\"{preset.Name}\")");
                    continue;
                }
                PresetFiles[preset.Name] = file;
            }
        }
    }

    public void LoadModdedPreset(string file, ModLoadReport report)
    {
        using FileAccess f = FileAccess.Open(file, FileAccess.ModeFlags.Read);
        if (f == null)
        {
            report.Error("presets", file.GetFile(), FileAccess.GetOpenError().ToString());
            report.CountSkipped();
            return;
        }
        BattlePreset preset;
        try
        {
            preset = ParsePreset(f.GetAsText());
        }
        catch (KeyNotFoundException ek)
        {
            report.Error("presets", file.GetFile(),$"Missing JSON key: {ek}");
            report.CountSkipped();
            return;
        }
        catch (Exception ex)
        {
            report.Error("presets", file.GetFile(),$"Generic Error: {ex}");
            report.CountSkipped();
            return;
        }
        
        if (preset == null)
            return;

        if (Presets.ContainsKey(preset.Name))
        {
            string renamed = $"{preset.Name} ({report.ModName})";
            report.Warn("presets", file.GetFile(), $"A preset named \"{preset.Name}\" already exists, loading this one as \"{renamed}\" instead.");
            preset.Name = renamed;
        }

        if (!Presets.TryAdd(preset.Name, preset))
        {
            report.Error("presets", file.GetFile(),"A preset with this name already exists.");
            report.CountSkipped();
            return;
        }
        ModPresets[preset.Name] = report.ModName;
        report.CountLoaded();
    }

    public string GetPresetMod(string name)
    {
        return ModPresets.GetValueOrDefault(name);
    }

    /// <summary>
    /// Checks that a preset name is a safe, portable filename, without any path separators, traversal, or reserved characters.
    /// </summary>
    public static bool IsValidPresetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.') || name.Contains(".."))
            return false;
        foreach (char c in name)
        {
            if (c < 32 || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*')
                return false;
        }
        return true;
    }

    private static BattlePreset ParsePreset(string json)
    {
        BattlePreset preset = JsonConvert.DeserializeObject<BattlePreset>(json);
        if (preset == null)
            return null;
        preset.Items ??= [];
        preset.Enemies ??= [];
        preset.Stages ??= [];
        foreach (BattlePresetEnemy enemy in preset.Enemies.Concat(preset.Stages.SelectMany(stage => stage.Enemies)))
            enemy.Position ??= new BattlePresetEnemy().Position;
        return preset;
    }

    internal static string ToJson(BattlePreset preset)
    {
        return JsonConvert.SerializeObject(preset, Formatting.Indented);
    }

    public void SavePreset(BattlePreset preset)
    {
        TrySavePreset(preset, out _);
    }

    internal bool TrySavePreset(BattlePreset preset, out string error)
    {
        if (!IsValidPresetName(preset.Name))
        {
            error = $"\"{preset.Name}\" can't be used as a preset name.";
            GD.PrintErr(error);
            return false;
        }
        CreatePresetDirIfMissing();
        string target = preset.Name + ".json";
        string owner = FileOwner(preset.Name);
        string temp = "user://presets/" + target + ".tmp";
        string json = ToJson(preset);
        using (FileAccess file = FileAccess.Open(temp, FileAccess.ModeFlags.Write))
        {
            if (file == null)
            {
                error = $"Couldn't write user://presets/{target} ({FileAccess.GetOpenError()}).";
                GD.PrintErr(error);
                return false;
            }
            if (!file.StoreString(json))
            {
                error = $"Couldn't write user://presets/{target} ({file.GetError()}).";
                GD.PrintErr(error);
                file.Close();
                DirAccess.RemoveAbsolute(temp);
                return false;
            }
        }
        string failure = ReplaceFile(temp, "user://presets/" + target, System.Text.Encoding.UTF8.GetByteCount(json));
        if (failure != null)
        {
            error = $"Couldn't write user://presets/{target} ({failure}).";
            GD.PrintErr(error);
            return false;
        }

        if (owner != null)
        {
            Presets.Remove(owner);
            PresetFiles.Remove(owner);
        }

        if (PresetFiles.TryGetValue(preset.Name, out string old))
        {
            string[] listing = DirAccess.GetFilesAt("user://presets");
            if (ShouldRemoveOldFile(listing, old, target))
            {
                Error err = DirAccess.RemoveAbsolute("user://presets/" + old);
                if (err != Error.Ok)
                    GD.PrintErr("Failed to delete old preset file " + old + " due to error: " + err);
            }
        }
        PresetFiles[preset.Name] = FileOnDisk(target) ?? target;

        Presets[preset.Name] = preset;
        PresetsChanged?.Invoke();
        error = null;
        return true;
    }

    internal string FileOwner(string name)
    {
        string file = FileOnDisk(name + ".json");
        return file == null ? null : PresetFiles.FirstOrDefault(x => x.Key != name && x.Value == file).Key;
    }

    internal bool FileTaken(string name)
    {
        string file = FileOnDisk(name + ".json");
        return file != null && !(PresetFiles.TryGetValue(name, out string own) && own == file);
    }

    private static string FileOnDisk(string file)
    {
        string[] listing = DirAccess.GetFilesAt("user://presets");
        if (listing.Contains(file))
            return file;
        return FileAccess.FileExists("user://presets/" + file) ? listing.FirstOrDefault(x => x.Equals(file, StringComparison.OrdinalIgnoreCase)) : null;
    }

    internal static string ReplaceFile(string temp, string target, long expectedBytes)
    {
        try
        {
            string from = ProjectSettings.GlobalizePath(temp);
            if (new FileInfo(from).Length != expectedBytes)
            {
                File.Delete(from);
                return "the file wasn't written completely";
            }
            File.Move(from, ProjectSettings.GlobalizePath(target), true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DirAccess.RemoveAbsolute(temp);
            return ex.Message;
        }
    }

    internal static bool ShouldRemoveOldFile(IReadOnlyList<string> listing, string oldFile, string targetFile)
    {
        return oldFile != targetFile && listing.Contains(oldFile) && listing.Contains(targetFile);
    }

    internal PresetImportResult ImportPresetJson(string json, PresetConflictChoice choice)
    {
        BattlePreset preset;
        try
        {
            preset = ParsePreset(json);
        }
        catch (Exception ex)
        {
            string detail = ex.Message.Split('\n')[0].TrimEnd('\r');
            if (detail.Length > 70)
                detail = detail[..70] + "…";
            return new PresetImportResult(false, null, false, "That file isn't a valid preset.\n" + detail);
        }
        if (preset == null)
            return new PresetImportResult(false, null, false, "That file is empty or isn't a preset.");
        if (!IsValidPresetName(preset.Name))
            return new PresetImportResult(false, preset.Name, false, $"The preset's name \"{preset.Name}\" can't be used as a file name.");

        string existing = Presets.ContainsKey(preset.Name) ? preset.Name : FileOwner(preset.Name) ?? (FileTaken(preset.Name) ? preset.Name : null);
        bool conflict = existing != null;
        if (conflict)
        {
            switch (choice)
            {
                case PresetConflictChoice.Replace:
                    string mod = GetPresetMod(preset.Name);
                    if (mod != null)
                        return new PresetImportResult(false, preset.Name, true, $"The preset \"{preset.Name}\" comes from the mod \"{mod}\"\nand can't be replaced.");
                    break;
                case PresetConflictChoice.KeepBoth:
                    string baseName = preset.Name;
                    int n = 2;
                    while (Presets.ContainsKey($"{baseName} ({n})") || FileAccess.FileExists($"user://presets/{baseName} ({n}).json"))
                        n++;
                    preset.Name = $"{baseName} ({n})";
                    break;
                default:
                    return new PresetImportResult(false, existing, true, null);
            }
        }

        if (!TrySavePreset(preset, out string error))
            return new PresetImportResult(false, preset.Name, conflict, error);
        return new PresetImportResult(true, preset.Name, conflict, null);
    }

    public bool RemovePreset(string name)
    {
        using DirAccess access = DirAccess.Open("user://presets");
        if (access == null)
        {
            GD.PrintErr("Failed to open presets directory");
            return false;
        }
        Error err = access.Remove(PresetFiles.GetValueOrDefault(name, name + ".json"));
        if (err == Error.Ok)
        {
            Presets.Remove(name);
            PresetFiles.Remove(name);
            PresetsChanged?.Invoke();
            return true;
        }

        GD.PrintErr("Failed to delete preset " + name + " due to error: " + err);
        return false;
    }

    private void CreatePresetDirIfMissing()
    {
        if (DirAccess.DirExistsAbsolute("user://presets")) return;
        using DirAccess access = DirAccess.Open("user://");
        access.MakeDir("presets");
        GD.Print("Created user://presets directory");
    }

    public bool PresetExists(string name)
    {
        return Presets.ContainsKey(name);
    }

    public bool TryGetPreset(string name, out BattlePreset preset)
    {
        return Presets.TryGetValue(name, out preset);
    }

    public IEnumerable<BattlePreset> GetAllPresets()
    {
        return Presets.OrderBy(x => x.Key).Select(x => x.Value);
    }
}

internal enum PresetConflictChoice { Ask, Replace, KeepBoth, Cancel }

internal sealed record PresetImportResult(bool Success, string Name, bool NameConflict, string Error);
