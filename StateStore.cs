using System.Text.Json;

namespace DiscordSocialWebhook;

/// <summary>Reads and writes one JSON file per profile in the state directory.</summary>
public sealed class StateStore(string directory)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public ProfileState Load(string profileName)
    {
        var path = PathFor(profileName);
        if (!File.Exists(path))
            return new ProfileState();

        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<ProfileState>(json, Options) ?? new ProfileState();
    }

    public void Save(string profileName, ProfileState state)
    {
        Directory.CreateDirectory(directory);
        var path = PathFor(profileName);

        // Write to a temp file first so a crash can never leave a half-written state file.
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, Options) + "\n");
        File.Move(temp, path, overwrite: true);
    }

    private string PathFor(string profileName) => Path.Combine(directory, profileName + ".json");
}
