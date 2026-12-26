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
            return LoadStateUnsafe();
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

    public T UpdateState<T>(Func<AppState, T> mutator)
    {
        ArgumentNullException.ThrowIfNull(mutator);

        lock (_sync)
        {
            Directory.CreateDirectory(DataDirectory);
            var state = LoadStateUnsafe();
            var result = mutator(state);
            WriteJsonAtomic(StatePath, state);
            return result;
        }
    }

    public void UpdateState(Action<AppState> mutator)
    {
        ArgumentNullException.ThrowIfNull(mutator);

        UpdateState<object?>(state =>
        {
            mutator(state);
            return null;
        });
    }

    private AppState LoadStateUnsafe()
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
            state.PendingAlerts ??= [];
            return state;
        }
        catch
        {
            return new AppState();
        }
    }

    public static IReadOnlyList<FreeGameOffer> GetUnnotifiedActiveOffers(EpicCatalogSnapshot snapshot, AppState state)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(state);

        var pendingKeys = state.PendingAlerts
            .Select(p => p.NotificationKey)
            .ToHashSet(StringComparer.Ordinal);

        return snapshot.ActiveOffers
            .Where(o =>
                !o.IsMysteryPlaceholder &&
                !state.NotifiedOffers.ContainsKey(o.NotificationKey) &&
                !pendingKeys.Contains(o.NotificationKey))
            .ToList();
    }

    public static int UpsertPendingAlerts(
        AppState state,
        IEnumerable<FreeGameOffer> offers,
        IReadOnlyDictionary<string, string?>? localImagePaths,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(offers);

        var utcNow = nowUtc.ToUniversalTime();
        var added = 0;

        foreach (var offer in offers)
        {
            if (offer.IsMysteryPlaceholder || offer.EndDateUtc.ToUniversalTime() <= utcNow)
            {
                continue;
            }

            if (state.NotifiedOffers.ContainsKey(offer.NotificationKey))
            {
                continue;
            }

            string? localImagePath = null;
            localImagePaths?.TryGetValue(offer.NotificationKey, out localImagePath);

            var existing = state.PendingAlerts.FirstOrDefault(p =>
                string.Equals(p.NotificationKey, offer.NotificationKey, StringComparison.Ordinal));

            if (existing is not null)
            {
                existing.Title = offer.Title;
                existing.Description = offer.Description;
                existing.WebUrl = offer.WebUrl;
                existing.LauncherUrl = offer.LauncherUrl;
                existing.ImageUrl = offer.ImageUrl;
                existing.OriginalPriceFormatted = offer.OriginalPriceFormatted;
                existing.StartDateUtc = offer.StartDateUtc.ToUniversalTime();
                existing.EndDateUtc = offer.EndDateUtc.ToUniversalTime();
                if (!string.IsNullOrWhiteSpace(localImagePath))
                {
                    existing.LocalImagePath = localImagePath;
                }
            }
            else
            {
                state.PendingAlerts.Add(new PendingAlert
                {
                    NotificationKey = offer.NotificationKey,
                    OfferId = offer.Id,
                    Title = offer.Title,
                    Description = offer.Description,
                    WebUrl = offer.WebUrl,
                    LauncherUrl = offer.LauncherUrl,
                    ImageUrl = offer.ImageUrl,
                    LocalImagePath = localImagePath,
                    OriginalPriceFormatted = offer.OriginalPriceFormatted,
                    StartDateUtc = offer.StartDateUtc.ToUniversalTime(),
                    EndDateUtc = offer.EndDateUtc.ToUniversalTime(),
                    FirstAlertedUtc = utcNow,
                    SnoozedUntilUtc = null
                });
                added++;
            }
        }

        return added;
    }

    public static bool AcknowledgeAlert(AppState state, string notificationKey, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(notificationKey);

        var utcNow = nowUtc.ToUniversalTime();
        var removedCount = state.PendingAlerts.RemoveAll(p =>
            string.Equals(p.NotificationKey, notificationKey, StringComparison.Ordinal));

        var wasAlreadyNotified = state.NotifiedOffers.ContainsKey(notificationKey);
        state.NotifiedOffers[notificationKey] = utcNow;
        PruneExpiredEntries(state, utcNow);

        return removedCount > 0 || !wasAlreadyNotified;
    }

    public static int AcknowledgeAllAlerts(AppState state, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);

        var utcNow = nowUtc.ToUniversalTime();
        var count = state.PendingAlerts.Count;

        foreach (var alert in state.PendingAlerts)
        {
            state.NotifiedOffers[alert.NotificationKey] = utcNow;
        }

        state.PendingAlerts.Clear();
        PruneExpiredEntries(state, utcNow);
        return count;
    }

    public static bool SnoozeAlert(AppState state, string notificationKey, DateTimeOffset snoozeUntilUtc)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(notificationKey);

        var existing = state.PendingAlerts.FirstOrDefault(p =>
            string.Equals(p.NotificationKey, notificationKey, StringComparison.Ordinal));

        if (existing is null)
        {
            return false;
        }

        existing.SnoozedUntilUtc = snoozeUntilUtc.ToUniversalTime();
        return true;
    }

    public static int SnoozeAllAlerts(AppState state, DateTimeOffset snoozeUntilUtc)
    {
        ArgumentNullException.ThrowIfNull(state);

        var untilUtc = snoozeUntilUtc.ToUniversalTime();
        foreach (var alert in state.PendingAlerts)
        {
            alert.SnoozedUntilUtc = untilUtc;
        }

        return state.PendingAlerts.Count;
    }

    public static int PruneExpiredPendingAlerts(AppState state, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);

        var utcNow = nowUtc.ToUniversalTime();
        return state.PendingAlerts.RemoveAll(p => p.EndDateUtc.ToUniversalTime() <= utcNow);
    }

    public static IReadOnlyList<PendingAlert> GetDuePendingAlerts(AppState state, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);

        var utcNow = nowUtc.ToUniversalTime();
        return state.PendingAlerts
            .Where(p =>
                p.EndDateUtc.ToUniversalTime() > utcNow &&
                (!p.SnoozedUntilUtc.HasValue || p.SnoozedUntilUtc.Value.ToUniversalTime() <= utcNow))
            .OrderBy(p => p.EndDateUtc)
            .ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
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
