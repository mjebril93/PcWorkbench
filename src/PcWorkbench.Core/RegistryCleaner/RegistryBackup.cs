using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace PcWorkbench.Core.RegistryCleaner;

public sealed class BackedUpValue
{
    public string Name { get; set; } = "";
    public RegistryValueKind Kind { get; set; }
    public string? Text { get; set; }
    public string[]? Lines { get; set; }
    public long? Number { get; set; }
    public string? Bytes { get; set; }
}

public sealed class BackedUpKey
{
    public string Name { get; set; } = "";
    public List<BackedUpValue> Values { get; set; } = [];
    public List<BackedUpKey> SubKeys { get; set; } = [];
}

public sealed class BackupEntry
{
    public RegHive Hive { get; set; }
    public string KeyPath { get; set; } = "";
    public string? ValueName { get; set; }
    public BackedUpValue? Value { get; set; }
    public BackedUpKey? Key { get; set; }
    public string Title { get; set; } = "";
}

public sealed class BackupFile
{
    public DateTime Created { get; set; }
    public List<BackupEntry> Entries { get; set; } = [];
}

public sealed record BackupInfo(string Path, DateTime Created, int Count);

public sealed record FixResult(int Fixed, int Failed, string BackupPath, string RegFilePath, IReadOnlyList<string> Errors);

/// <summary>Backs up exactly what a fix removes (JSON for one-click undo, plus a .reg file), then removes it.</summary>
public sealed class RegistryFixer(RegistryLocations? locations = null, string? backupFolder = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly RegistryLocations _loc = locations ?? RegistryLocations.Real;

    public string BackupFolder { get; } = backupFolder ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench", "RegistryBackups");

    public FixResult Fix(IReadOnlyList<RegistryIssue> issues)
    {
        var backup = new BackupFile { Created = DateTime.Now };
        foreach (var i in issues)
        {
            var entry = new BackupEntry { Hive = i.Hive, KeyPath = i.KeyPath, ValueName = i.ValueName, Title = i.Title };
            using var key = _loc.Open(i.Hive, i.KeyPath);
            if (key is null) continue;
            if (i.ValueName is null) entry.Key = Capture(key, KeyName(i.KeyPath));
            else if (key.GetValueNames().Contains(i.ValueName, StringComparer.OrdinalIgnoreCase)) entry.Value = CaptureValue(key, i.ValueName);
            else continue;
            backup.Entries.Add(entry);
        }

        // Write (and flush) the backup before touching anything.
        Directory.CreateDirectory(BackupFolder);
        string stamp = backup.Created.ToString("yyyyMMdd-HHmmss");
        string jsonPath = Path.Combine(BackupFolder, $"registry-{stamp}.json");
        string regPath = Path.ChangeExtension(jsonPath, ".reg");
        using (var fs = new FileStream(jsonPath, FileMode.Create, FileAccess.Write))
        {
            JsonSerializer.Serialize(fs, backup, Json);
            fs.Flush(flushToDisk: true);
        }
        File.WriteAllText(regPath, ToRegFile(backup), Encoding.Unicode);

        int ok = 0;
        var errors = new List<string>();
        foreach (var e in backup.Entries)
        {
            try
            {
                if (e.ValueName is null)
                {
                    string parent = ParentPath(e.KeyPath);
                    using var p = _loc.Open(e.Hive, parent, writable: true) ?? throw new InvalidOperationException("Parent key is gone.");
                    p.DeleteSubKeyTree(KeyName(e.KeyPath), throwOnMissingSubKey: false);
                }
                else
                {
                    using var k = _loc.Open(e.Hive, e.KeyPath, writable: true) ?? throw new InvalidOperationException("Key is gone.");
                    k.DeleteValue(e.ValueName, throwOnMissingValue: false);
                }
                ok++;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or InvalidOperationException)
            {
                errors.Add($"{e.Title}: {(ex is UnauthorizedAccessException or System.Security.SecurityException ? "access denied (needs administrator)" : ex.Message)}");
            }
        }
        return new FixResult(ok, errors.Count, jsonPath, regPath, errors);
    }

    /// <summary>Puts back everything in a backup. Existing values are left as they are.</summary>
    public (int Restored, IReadOnlyList<string> Errors) Undo(string backupPath)
    {
        var backup = JsonSerializer.Deserialize<BackupFile>(File.ReadAllText(backupPath)) ?? new BackupFile();
        int restored = 0;
        var errors = new List<string>();
        foreach (var e in backup.Entries)
        {
            try
            {
                if (e.Key is not null)
                {
                    using var parent = _loc.HiveOf(e.Hive).CreateSubKey(_loc.Full(e.Hive, ParentPath(e.KeyPath)), writable: true);
                    Restore(parent, e.Key);
                }
                else if (e.Value is not null)
                {
                    using var k = _loc.HiveOf(e.Hive).CreateSubKey(_loc.Full(e.Hive, e.KeyPath), writable: true);
                    if (!k.GetValueNames().Contains(e.Value.Name, StringComparer.OrdinalIgnoreCase)) SetValue(k, e.Value);
                }
                restored++;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                errors.Add($"{e.Title}: {ex.Message}");
            }
        }
        if (errors.Count == 0) File.Move(backupPath, Path.ChangeExtension(backupPath, ".restored.json"), overwrite: true);
        return (restored, errors);
    }

    public IReadOnlyList<BackupInfo> ListBackups()
    {
        if (!Directory.Exists(BackupFolder)) return [];
        return Directory.EnumerateFiles(BackupFolder, "registry-*.json")
            .Where(f => !f.EndsWith(".restored.json", StringComparison.OrdinalIgnoreCase))
            .Select(f =>
            {
                try
                {
                    var b = JsonSerializer.Deserialize<BackupFile>(File.ReadAllText(f));
                    return b is null ? null : new BackupInfo(f, b.Created, b.Entries.Count);
                }
                catch (JsonException) { return null; }
            })
            .OfType<BackupInfo>()
            .OrderByDescending(b => b.Created)
            .ToList();
    }

    private static string KeyName(string path) => path[(path.LastIndexOf('\\') + 1)..];
    private static string ParentPath(string path) => path[..path.LastIndexOf('\\')];

    private static BackedUpKey Capture(RegistryKey key, string name)
    {
        var b = new BackedUpKey { Name = name };
        foreach (var v in key.GetValueNames()) b.Values.Add(CaptureValue(key, v));
        foreach (var s in key.GetSubKeyNames())
        {
            using var sub = key.OpenSubKey(s);
            if (sub is not null) b.SubKeys.Add(Capture(sub, s));
        }
        return b;
    }

    private static BackedUpValue CaptureValue(RegistryKey key, string name)
    {
        var kind = key.GetValueKind(name);
        object? data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        var v = new BackedUpValue { Name = name, Kind = kind };
        switch (data)
        {
            case string s: v.Text = s; break;
            case string[] arr: v.Lines = arr; break;
            case int i: v.Number = (uint)i; break;
            case long l: v.Number = l; break;
            case byte[] bytes: v.Bytes = Convert.ToBase64String(bytes); break;
        }
        return v;
    }

    private static void Restore(RegistryKey parent, BackedUpKey b)
    {
        using var key = parent.CreateSubKey(b.Name, writable: true);
        foreach (var v in b.Values) SetValue(key, v);
        foreach (var s in b.SubKeys) Restore(key, s);
    }

    private static void SetValue(RegistryKey key, BackedUpValue v)
    {
        object data = v.Kind switch
        {
            RegistryValueKind.MultiString => v.Lines ?? [],
            RegistryValueKind.DWord => unchecked((int)(uint)(v.Number ?? 0)),
            RegistryValueKind.QWord => v.Number ?? 0,
            RegistryValueKind.Binary or RegistryValueKind.None or RegistryValueKind.Unknown => Convert.FromBase64String(v.Bytes ?? ""),
            _ => v.Text ?? "",
        };
        key.SetValue(v.Name, data, v.Kind is RegistryValueKind.Unknown ? RegistryValueKind.Binary : v.Kind);
    }

    // ---- .reg export (for restoring by double-click, independent of PcWorkbench) ----

    private string ToRegFile(BackupFile backup)
    {
        var sb = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n");
        sb.Append($"; PcWorkbench registry backup, {backup.Created:g}. Double-click to put these entries back.\r\n\r\n");
        foreach (var e in backup.Entries)
        {
            string root = (e.Hive == RegHive.User ? "HKEY_CURRENT_USER" : "HKEY_LOCAL_MACHINE") + @"\" + _loc.Full(e.Hive, e.KeyPath);
            if (e.Key is not null) WriteKey(sb, root, e.Key);
            else if (e.Value is not null)
            {
                sb.Append('[').Append(root).Append("]\r\n");
                WriteValue(sb, e.Value);
                sb.Append("\r\n");
            }
        }
        return sb.ToString();
    }

    private static void WriteKey(StringBuilder sb, string path, BackedUpKey k)
    {
        sb.Append('[').Append(path).Append("]\r\n");
        foreach (var v in k.Values) WriteValue(sb, v);
        sb.Append("\r\n");
        foreach (var s in k.SubKeys) WriteKey(sb, path + @"\" + s.Name, s);
    }

    private static void WriteValue(StringBuilder sb, BackedUpValue v)
    {
        sb.Append(v.Name.Length == 0 ? "@" : Quote(v.Name)).Append('=');
        switch (v.Kind)
        {
            case RegistryValueKind.String: sb.Append(Quote(v.Text ?? "")); break;
            case RegistryValueKind.DWord: sb.Append("dword:").Append(((uint)(v.Number ?? 0)).ToString("x8")); break;
            case RegistryValueKind.QWord: sb.Append("hex(b):").Append(Hex(BitConverter.GetBytes(v.Number ?? 0))); break;
            case RegistryValueKind.ExpandString: sb.Append("hex(2):").Append(Hex(Encoding.Unicode.GetBytes((v.Text ?? "") + "\0"))); break;
            case RegistryValueKind.MultiString:
                sb.Append("hex(7):").Append(Hex(Encoding.Unicode.GetBytes(string.Concat((v.Lines ?? []).Select(l => l + "\0")) + "\0")));
                break;
            default: sb.Append("hex:").Append(Hex(Convert.FromBase64String(v.Bytes ?? ""))); break;
        }
        sb.Append("\r\n");
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    private static string Hex(byte[] b) => string.Join(",", b.Select(x => x.ToString("x2")));
}
