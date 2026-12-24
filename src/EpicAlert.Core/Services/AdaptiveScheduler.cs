using EpicAlert.Core.Models;

namespace EpicAlert.Core.Services;

public sealed record ScheduleDecision(
    TimeSpan Delay,
    DateTimeOffset NextCheckUtc,
    string Reason,
    bool IsRapidMode);

public static class AdaptiveScheduler
{
    private static readonly int[] ErrorBackoffMinutes = [1, 2, 5, 15, 30];
    private static readonly int[] RolloverRetryMinutes = [2, 3, 5];
    private static readonly TimeSpan MinDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ShortWindowThreshold = TimeSpan.FromHours(48);
    private static readonly TimeSpan ImminentTransitionThreshold = TimeSpan.FromMinutes(30);

    public static ScheduleDecision ComputeNextCheck(
        DateTimeOffset nowUtc,
        EpicCatalogSnapshot? lastSnapshot,
        int consecutiveFailures,
        int rolloverRetryCount,
        AppSettings settings)
    {
        var utcNow = nowUtc.ToUniversalTime();
        var normalPollMinutes = Math.Max(5, settings.NormalPollMinutes);
        var rapidPollMinutes = Math.Clamp(settings.RapidPollMinutes, 1, normalPollMinutes);
        var graceMinutes = Math.Clamp(settings.RolloverGraceMinutes, 0, 15);

        if (consecutiveFailures > 0)
        {
            var idx = Math.Min(consecutiveFailures - 1, ErrorBackoffMinutes.Length - 1);
            var backoffMinutes = Math.Min(ErrorBackoffMinutes[idx], normalPollMinutes);
            var delay = TimeSpan.FromMinutes(backoffMinutes);
            return new ScheduleDecision(delay, utcNow + delay, $"error backoff (#{consecutiveFailures})", IsRapidMode: true);
        }

        if (lastSnapshot is null)
        {
            var delay = TimeSpan.FromMinutes(rapidPollMinutes);
            return new ScheduleDecision(delay, utcNow + delay, "initial retry", IsRapidMode: true);
        }

        var hasActiveMystery = lastSnapshot.ActiveOffers.Any(o => o.IsMysteryPlaceholder);
        var hasShortWindow = lastSnapshot.ActiveOffers.Any(o => o.Duration <= ShortWindowThreshold)
            || lastSnapshot.UpcomingOffers.Any(o => o.Duration <= ShortWindowThreshold);

        var nextTransitionUtc = FindEarliestFutureTransition(utcNow, lastSnapshot);
        var transitionImminent = nextTransitionUtc.HasValue
            && (nextTransitionUtc.Value - utcNow) <= ImminentTransitionThreshold;

        var isRapidMode = hasActiveMystery || hasShortWindow || transitionImminent;

        if (hasActiveMystery || rolloverRetryCount > 0)
        {
            var retryIdx = Math.Clamp(rolloverRetryCount, 0, RolloverRetryMinutes.Length - 1);
            var retryMinutes = Math.Min(RolloverRetryMinutes[retryIdx], rapidPollMinutes);
            var retryDelay = TimeSpan.FromMinutes(retryMinutes);
            var reason = hasActiveMystery
                ? $"mystery game reveal check (retry #{rolloverRetryCount + 1})"
                : $"rollover propagation check (retry #{rolloverRetryCount + 1})";
            return new ScheduleDecision(retryDelay, utcNow + retryDelay, reason, IsRapidMode: true);
        }

        var safetyDelay = TimeSpan.FromMinutes(isRapidMode ? rapidPollMinutes : normalPollMinutes);
        var safetyReason = isRapidMode
            ? (hasShortWindow ? "rapid mode (short-window special)" : "rapid mode (transition imminent)")
            : "normal schedule";

        if (nextTransitionUtc.HasValue)
        {
            var transitionWakeUtc = nextTransitionUtc.Value + TimeSpan.FromMinutes(graceMinutes);
            var transitionDelay = transitionWakeUtc - utcNow;
            if (transitionDelay < MinDelay)
            {
                transitionDelay = MinDelay;
            }

            if (transitionDelay < safetyDelay)
            {
                return new ScheduleDecision(
                    transitionDelay,
                    utcNow + transitionDelay,
                    $"scheduled transition at {nextTransitionUtc.Value:HH:mm} UTC (+{graceMinutes}m grace)",
                    isRapidMode);
            }
        }

        return new ScheduleDecision(safetyDelay, utcNow + safetyDelay, safetyReason, isRapidMode);
    }

    public static DateTimeOffset? FindEarliestFutureTransition(DateTimeOffset nowUtc, EpicCatalogSnapshot snapshot)
    {
        var utcNow = nowUtc.ToUniversalTime();
        DateTimeOffset? earliest = null;

        foreach (var offer in snapshot.ActiveOffers)
        {
            var end = offer.EndDateUtc.ToUniversalTime();
            if (end > utcNow && (earliest is null || end < earliest.Value))
            {
                earliest = end;
            }
        }

        foreach (var offer in snapshot.UpcomingOffers)
        {
            var start = offer.StartDateUtc.ToUniversalTime();
            if (start > utcNow && (earliest is null || start < earliest.Value))
            {
                earliest = start;
            }
        }

        return earliest;
    }
}
