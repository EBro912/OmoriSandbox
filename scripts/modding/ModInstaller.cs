using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Godot;
using Newtonsoft.Json;
using OmoriSandbox.Extensions;
using FileAccess = Godot.FileAccess;

namespace OmoriSandbox.Modding;

internal enum ZipOutcome { Installed, Duplicate, NameTaken, Rejected }

internal sealed record ZipResult(ZipOutcome Outcome, string FolderName, string Reason);

internal sealed partial class ModInstaller
{
    internal static readonly ModInstaller Default = new("user://mods");

    private const string Installing = ".installing-";
    private const string Removing = ".removing-";
    internal const string Importing = ".importing.zip";

    private readonly string ModsRoot;

    internal ModInstaller(string modsRoot)
    {
        ModsRoot = modsRoot;
    }

    internal void CleanUp()
    {
        foreach (string dir in Directory.GetDirectories(ProjectSettings.GlobalizePath(ModsRoot)))
        {
            string name = Path.GetFileName(dir);
            if (name.StartsWith(Installing, StringComparison.Ordinal) || name.StartsWith(Removing, StringComparison.Ordinal))
                DeleteOrWarn(dir);
        }
        DeleteOrWarn(PathOf(Importing));
    }

    internal string RemoveFolder(string folderName)
    {
        if (string.IsNullOrEmpty(folderName) || SandboxExtensions.IsHiddenModEntry(folderName) ||
            folderName.Contains('/') || folderName.Contains('\\'))
            return "Couldn't remove this mod: invalid folder name.";
        string dir = PathOf(folderName);
        if (!Directory.Exists(dir))
            return null;
        string removing = PathOf(Removing + folderName);
        if (TryDeleteDir(removing) is { } leftover)
            return $"Couldn't remove this mod: {leftover}";
        try
        {
            Directory.Move(dir, removing);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't remove this mod: {ex.Message}";
        }
        TryDeleteDir(removing);
        return null;
    }

    internal string RemoveZip(string zipName)
    {
        try
        {
            File.Delete(PathOf(zipName));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't remove this mod: {ex.Message}";
        }
    }

    internal string FindInstalledDir(string id) =>
        DirAccess.GetDirectoriesAt(ModsRoot).FirstOrDefault(x => !SandboxExtensions.IsHiddenModEntry(x) && IdOf($"{ModsRoot}/{x}/mod.json") == id);

    internal static string FolderNameFor(ModArchiveInfo info, string zipName) =>
        info.TopFolder ?? FolderName().Replace(Path.GetFileNameWithoutExtension(zipName), "");

    internal static string NameTaken(string folderName) => $"The folder name \"{folderName}\" is already used by a different mod.";

    internal ZipResult InstallZip(string zipName, ModArchiveLimits limits, string replacing = null)
    {
        string zipPath = $"{ModsRoot}/{zipName}";
        ModArchiveInfo info = ModArchive.Inspect(zipPath, limits);
        if (!info.Success)
            return new ZipResult(ZipOutcome.Rejected, null, info.Error);

        string folderName = FolderNameFor(info, zipName);
        string id = info.Metadata.Id;
        string installed = FindInstalledDir(id);
        if (installed != null && installed != replacing)
        {
            string warning = $"{zipName} was not installed: the mod '{id}' is already installed in the folder '{installed}'. Delete that folder first to install the .zip.";
            GD.PushWarning(warning);
            return new ZipResult(ZipOutcome.Duplicate, folderName, warning);
        }
        string dir = PathOf(folderName);
        if (Directory.Exists(dir) && folderName != replacing)
            return new ZipResult(ZipOutcome.NameTaken, folderName, NameTaken(folderName));

        string temp = PathOf(Installing + folderName);
        if (TryDeleteDir(temp) is { } leftover)
            return new ZipResult(ZipOutcome.Rejected, folderName, $"Couldn't install: {leftover}");
        string error = ModArchive.Unpack(zipPath, temp, limits);
        if (error != null)
            return new ZipResult(ZipOutcome.Rejected, folderName, error);
        if (replacing != null && RemoveFolder(replacing) is { } removeError)
        {
            TryDeleteDir(temp);
            return new ZipResult(ZipOutcome.Rejected, folderName, removeError);
        }
        try
        {
            Directory.Move(temp, dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteDir(temp);
            return new ZipResult(ZipOutcome.Rejected, folderName, $"Couldn't install: {ex.Message}");
        }
        DirAccess.RemoveAbsolute(zipPath);
        return new ZipResult(ZipOutcome.Installed, folderName, null);
    }

    internal string[] ZipNames() =>
        DirAccess.GetFilesAt(ModsRoot)
            .Where(x => !SandboxExtensions.IsHiddenModEntry(x) && x.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

    private string PathOf(string name) => ProjectSettings.GlobalizePath($"{ModsRoot}/{name}");

    private static string IdOf(string modJsonPath)
    {
        if (!FileAccess.FileExists(modJsonPath))
            return null;
        try
        {
            return JsonConvert.DeserializeObject<ModMetadata>(FileAccess.GetFileAsString(modJsonPath))?.Id;
        }
        catch
        {
            return null;
        }
    }

    private static string TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
            else if (File.Exists(path))
                File.Delete(path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private static void DeleteOrWarn(string path)
    {
        if (TryDeleteDir(path) is { } error)
            GD.PushWarning($"Couldn't delete {path}: {error}");
    }

    [GeneratedRegex(@" \([0-9]+\)$")]
    private static partial Regex FolderName();
}
