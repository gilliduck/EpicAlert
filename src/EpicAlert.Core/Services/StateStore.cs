using System.Text.Json;
using EpicAlert.Core.Models;

namespace EpicAlert.Core.Services;

public sealed class StateStore
{
    private static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(180);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _sync = new();

    public string DataDirectory { get; }
    public string SettingsPath { get; }
    public string StatePath { get; }

    public StateStore(string? dataDirectory = null)
    {
        DataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EpicAlert")
            : dataDirectory;

        SettingsPath = Path.Combine(DataDirectory, "settings.json");
        StatePath = Path.Combine(DataDirectory, "state.json");
    }

    public AppSettings LoadSettings()
    {
        lock (_sync)
        {
            Directory.CreateDirectory(DataDirectory);

            if (!File.Exists(SettingsPath))
            {
                var defaults = new AppSettings();
                SaveSettingsInternal(defaults);
                return defaults;
            }

            try
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
            catch
            {
                return new AppSettings();
            }
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_sync)
        {
            Directory.CreateDirectory(DataDirectory);
            SaveSettingsInternal(settings);
        }
    }

    public AppState LoadState()
    {
        lock (_sync)
        {
            Directory.CreateDirectory(DataDirectory);

            if (!File.Exists(StatePath))
            {
                return new AppState();
            }

            try
            {
                var json = File.ReadAllText(StatePath);
                var state = JsonSerializer.Deserialize<AppState>(json, JsonOptions) ?? new AppState();
                state.NotifiedOffers ??= new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
                return state;
            }
            catch
            {
                return new AppState();
            }
        }
    }

    public void SaveState(AppState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        lock (_sync)
        {
            Directory.CreateDirectory(DataDirectory);
            WriteJsonAtomic(StatePath, state);
        }
    }

    public static IReadOnlyList<FreeGameOffer> GetUnnotifiedActiveOffers(EpicCatalogSnapshot snapshot, AppState state)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(state);

        return snapshot.ActiveOffers
            .Where(o => !o.IsMysteryPlaceholder && !state.NotifiedOffers.ContainsKey(o.NotificationKey))
            .ToList();
    }

    public static void MarkNotified(AppState state, IEnumerable<FreeGameOffer> offers, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(offers);

        var utcNow = nowUtc.ToUniversalTime();
        foreach (var offer in offers)
        {
            if (!offer.IsMysteryPlaceholder)
            {
                state.NotifiedOffers[offer.NotificationKey] = utcNow;
            }
        }

        PruneExpiredEntries(state, utcNow);
    }

    public static int PruneExpiredEntries(AppState state, DateTimeOffset nowUtc)
    {
        var cutoff = nowUtc.ToUniversalTime() - RetentionPeriod;
        var keysToRemove = state.NotifiedOffers
            .Where(kvp => kvp.Value.ToUniversalTime() < cutoff)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in keysToRemove)
        {
            state.NotifiedOffers.Remove(key);
        }

        return keysToRemove.Count;
    }

    private void SaveSettingsInternal(AppSettings settings) => WriteJsonAtomic(SettingsPath, settings);

    private static void WriteJsonAtomic<T>(string path, T value)
    {
        var tempPath = path + ".tmp";
        var json = JsonSerializer.Serialize(value, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}
