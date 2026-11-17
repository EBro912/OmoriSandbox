using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Godot;
using Newtonsoft.Json;
using OmoriSandbox.Extensions;
using FileAccess = Godot.FileAccess;

namespace OmoriSandbox.Modding;

internal sealed record ModArchiveLimits(long MaxArchiveBytes, int MaxEntries, long MaxEntryBytes, long MaxTotalBytes, int MaxImageSide, bool AllowDll)
{
    internal static readonly ModArchiveLimits Mobile = new(512L << 20, 2000, 64L << 20, 512L << 20, 4096, false);
    internal static readonly ModArchiveLimits Desktop = new(0, 20000, 0, 4L << 30, 0, true);
    internal static ModArchiveLimits Current => Platform.IsMobile ? Mobile : Desktop;
}

internal sealed record ModArchiveInfo(bool Success, string Error, ModMetadata Metadata, string TopFolder);

internal static class ModArchive
{
    private const int ChunkSize = 1 << 20;
    private const string ReadFailed = "Couldn't read the file. Please try again.";
    private const string NotAZip = "This file isn't a valid .zip archive.";
    private const string NotOneMod = "The .zip must contain exactly one mod, with mod.json at the top or inside one folder.";
    private const string UnsafeCharacters = "<>:\"|?*";
    
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++)
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private sealed record Item(ZipArchiveEntry Entry, string Name)
    {
        internal bool IsFolder => Name.EndsWith('/');
    }

    internal static ModArchiveInfo Inspect(string zipPath, ModArchiveLimits limits) => Open(zipPath, limits, null);

    internal static string Unpack(string zipPath, string destDir, ModArchiveLimits limits)
    {
        string dest = ProjectSettings.GlobalizePath(destDir);
        string error = Open(zipPath, limits, dest).Error;
        try
        {
            if (error != null && Directory.Exists(dest))
                Directory.Delete(dest, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return error;
    }

    internal static string CopyToStaging(string sourcePath, string destPath, long maxBytes)
    {
        using FileAccess source = FileAccess.Open(sourcePath, FileAccess.ModeFlags.Read);
        if (source == null)
            return ReadFailed;
        DirAccess.MakeDirRecursiveAbsolute(destPath.GetBaseDir());
        string error = Copy(source, destPath, maxBytes);
        if (error != null && FileAccess.FileExists(destPath))
            DirAccess.RemoveAbsolute(destPath);
        return error;
    }

    private static string Copy(FileAccess source, string destPath, long maxBytes)
    {
        using FileAccess dest = FileAccess.Open(destPath, FileAccess.ModeFlags.Write);
        if (dest == null)
            return ReadFailed;
        long copied = 0;
        while (true)
        {
            byte[] chunk = source.GetBuffer(ChunkSize);
            if (source.GetError() is not (Error.Ok or Error.FileEof))
                return ReadFailed;
            if (chunk.Length == 0)
                return null;
            copied += chunk.Length;
            if (maxBytes > 0 && copied > maxBytes)
                return $"The .zip is larger than {maxBytes >> 20} MB.";
            if (!dest.StoreBuffer(chunk))
                return ReadFailed;
        }
    }

    private static ModArchiveInfo Open(string zipPath, ModArchiveLimits limits, string extractTo)
    {
        try
        {
            string path = ProjectSettings.GlobalizePath(zipPath);
            if (limits.MaxArchiveBytes > 0 && new FileInfo(path).Length > limits.MaxArchiveBytes)
                return Failed($"The .zip is larger than {limits.MaxArchiveBytes >> 20} MB.");
            using FileStream stream = File.OpenRead(path);
            using ZipArchive archive = new(stream, ZipArchiveMode.Read);
            ModArchiveInfo info = Check(archive, limits);
            if (!info.Success || extractTo == null)
                return info;
            string error = Extract(archive, info.TopFolder, extractTo, limits);
            return error == null ? info : Failed(error);
        }
        catch (InvalidDataException)
        {
            return Failed(NotAZip);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed(ReadFailed);
        }
    }

    private static ModArchiveInfo Check(ZipArchive archive, ModArchiveLimits limits)
    {
        List<Item> all = archive.Entries.Select(x => new Item(x, NameOf(x))).ToList();
        List<Item> items = all.Where(x => !IsHidden(x.Name)).ToList();
        List<Item> files = items.Where(x => !x.IsFolder).ToList();

        if (limits.MaxEntries > 0 && files.Count > limits.MaxEntries)
            return Failed($"The .zip has more than {limits.MaxEntries} files.");
        if (all.FirstOrDefault(x => !IsSafeName(x.Name)) is { } unsafeItem)
            return Failed($"The .zip contains an unsafe file path: {unsafeItem.Name}");
        if (items.FirstOrDefault(x => ((x.Entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) is { } link)
            return Failed($"The .zip contains a link, which isn't allowed: {link.Name}");
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        if (items.FirstOrDefault(x => !seen.Add(x.Name.TrimEnd('/'))) is { } twin)
            return Failed($"The .zip contains two files whose names differ only in case: {twin.Name}");

        string top = null;
        if (items.All(x => x.Name != "mod.json"))
        {
            top = items.Count > 0 ? items[0].Name.Split('/')[0] : "";
            if (top == "" || !items.All(x => x.Name.StartsWith(top + "/", StringComparison.Ordinal)) || items.All(x => x.Name != top + "/mod.json"))
                return Failed(NotOneMod);
        }

        if (!limits.AllowDll && files.Any(x => x.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            return Failed("C# mods aren't supported on mobile.");
        if (limits.MaxEntryBytes > 0 && files.FirstOrDefault(x => x.Entry.Length > limits.MaxEntryBytes) is { } big)
            return Failed(EntryTooBig(big.Name, limits));
        if (limits.MaxTotalBytes > 0 && files.Sum(x => Math.Clamp(x.Entry.Length, 0, limits.MaxTotalBytes + 1)) > limits.MaxTotalBytes)
            return Failed(TotalTooBig(limits));

        string json;
        using (StreamReader reader = new(items.First(x => x.Name == (top == null ? "mod.json" : top + "/mod.json")).Entry.Open()))
            json = reader.ReadToEnd();
        ModMetadata metadata;
        try
        {
            metadata = JsonConvert.DeserializeObject<ModMetadata>(json);
            if (!metadata.Validate(out string validationError))
                return Failed($"Invalid mod.json: {validationError}");
        }
        catch
        {
            return Failed("Couldn't read mod.json: it isn't valid JSON.");
        }

        if (limits.MaxImageSide > 0 && files.FirstOrDefault(x => ImageSide(x) > limits.MaxImageSide) is { } image)
            return Failed($"{image.Name} is larger than {limits.MaxImageSide} pixels on a side.");
        return new ModArchiveInfo(true, null, metadata, top);
    }

    private static string Extract(ZipArchive archive, string top, string dest, ModArchiveLimits limits)
    {
        Directory.CreateDirectory(dest);
        int skip = top == null ? 0 : top.Length + 1;
        byte[] buffer = new byte[ChunkSize];
        long total = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string name = NameOf(entry);
            if (IsHidden(name) || name.Length <= skip)
                continue;
            string path = Path.Join(dest, name[skip..]);
            if (name.EndsWith('/'))
            {
                Directory.CreateDirectory(path);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using Stream input = entry.Open();
            using FileStream output = new(path, FileMode.CreateNew);
            long size = 0;
            uint crc = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                size += read;
                total += read;
                if (limits.MaxEntryBytes > 0 && size > limits.MaxEntryBytes)
                    return EntryTooBig(name, limits);
                if (limits.MaxTotalBytes > 0 && total > limits.MaxTotalBytes)
                    return TotalTooBig(limits);
                output.Write(buffer, 0, read);
                crc = Crc32(crc, buffer.AsSpan(0, read));
            }
            if (crc != entry.Crc32)
                return NotAZip;
        }
        return null;
    }

    private static string NameOf(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/');

    private static bool IsHidden(string name) => name.Split('/').Any(SandboxExtensions.IsHiddenModEntry);

    private static bool IsSafeName(string name) =>
        !name.StartsWith('/') &&
        !name.Split('/').Any(x => x is "." or "..") &&
        !name.Any(x => char.IsControl(x) || UnsafeCharacters.Contains(x));

    private static long ImageSide(Item item)
    {
        bool png = item.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        if (!png && !item.Name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            return 0;
        byte[] header = new byte[24];
        int read;
        using (Stream stream = item.Entry.Open())
            read = stream.ReadAtLeast(header, header.Length, false);
        if (png)
            return read < 24 ? 0 : Math.Max(BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(16)), BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(20)));
        return read < 10 ? 0 : Math.Max(BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)), BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8)));
    }

    // our .NET version's ZipArchive doesn't verify the CRC, so we have to do it ourselves
    private static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        crc = ~crc;
        foreach (byte b in data)
            crc = CrcTable[(byte)(crc ^ b)] ^ (crc >> 8);
        return ~crc;
    }

    private static string EntryTooBig(string name, ModArchiveLimits limits) => $"{name} is larger than {limits.MaxEntryBytes >> 20} MB.";

    private static string TotalTooBig(ModArchiveLimits limits) => $"The mod is larger than {limits.MaxTotalBytes >> 20} MB when extracted.";

    private static ModArchiveInfo Failed(string error) => new(false, error, null, null);
}
