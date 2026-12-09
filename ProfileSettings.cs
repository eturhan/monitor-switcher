using System.IO;
using System.Text.Json;

namespace MonitorSwitcher;

internal sealed record MonitorProfile(Guid Id, string Name, string[] MonitorIds, string PrimaryMonitorId);

internal sealed record ProfileSettings(MonitorProfile[] Profiles, Guid? QuickProfileId)
{
    internal static readonly ProfileSettings Empty = new([], null);
}

internal sealed class ProfileStore(string folder)
{
    internal static readonly string DefaultFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MonitorSwitcher");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string filePath = Path.Combine(folder, "profiles.json");
    private string? loadedJson;
    internal ProfileSettings? Settings { get; private set; }

    internal void Load(Func<IReadOnlyList<MonitorInfo>> getMonitors)
    {
        string? content = ReadIfPresent(filePath);
        var settings = content is null ? LoadLegacy(getMonitors) : ParseProfiles(content);
        loadedJson = content;
        Settings = settings;
    }

    internal void Save(ProfileSettings updated)
    {
        if (Settings is null)
            throw new InvalidOperationException("Load the saved profiles before making changes. Click Refresh to retry.");

        try
        {
            Directory.CreateDirectory(folder);
            using var writeLock = new FileStream(filePath + ".lock", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
            if (!string.Equals(ReadIfPresent(filePath), loadedJson, StringComparison.Ordinal))
            {
                Settings = null;
                throw new InvalidOperationException("The profile file changed. Click Refresh to load it before saving.");
            }

            string pendingPath = filePath + ".tmp";
            string content = JsonSerializer.Serialize(updated, JsonOptions);
            File.WriteAllText(pendingPath, content);
            File.Move(pendingPath, filePath, overwrite: loadedJson is not null);
            loadedJson = content;
            Settings = updated;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Could not save profiles.", ex);
        }
    }

    private static ProfileSettings ParseProfiles(string content)
    {
        var settings = JsonSerializer.Deserialize<ProfileSettings>(content);
        if (settings?.Profiles is null || settings.Profiles.Any(profile => profile is null ||
                profile.Id == Guid.Empty || string.IsNullOrWhiteSpace(profile.Name) ||
                profile.Name.Length > 48 || profile.MonitorIds is null ||
                profile.MonitorIds.Any(string.IsNullOrWhiteSpace) ||
                !profile.MonitorIds.Contains(profile.PrimaryMonitorId, StringComparer.OrdinalIgnoreCase)) ||
            settings.Profiles.Select(profile => profile.Id).Distinct().Count() != settings.Profiles.Length)
        {
            throw new JsonException("Invalid profile file.");
        }

        return settings;
    }

    private ProfileSettings LoadLegacy(Func<IReadOnlyList<MonitorInfo>> getMonitors)
    {
        string? content = ReadIfPresent(Path.Combine(folder, "monitors.json"));
        var ids = (content is null ? [] : JsonSerializer.Deserialize<string[]>(content) ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (ids.Length == 0)
            return ProfileSettings.Empty;

        string primary = getMonitors().FirstOrDefault(monitor => monitor.IsPrimary &&
            ids.Contains(monitor.Id, StringComparer.OrdinalIgnoreCase))?.Id ?? ids[0];
        var migrated = new MonitorProfile(Guid.NewGuid(), "Saved selection", ids, primary);
        return new ProfileSettings([migrated], migrated.Id);
    }

    private static string? ReadIfPresent(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }
}
