using System.Text.Json;

// Accessed only under the same lifecycle lock that freezes a match on exit.
// No Steam/Web requests and no work on individual damage ticks.
internal sealed class MatchHistoryHudResults
{
    private ulong _matchId;
    private readonly Dictionary<(uint Hero, uint Account), Wr> _wr = new();
    private readonly Dictionary<uint, RankReceipt> _ranks = new();

    private sealed record Wr(uint HeroId, uint AccountId, bool Confirmed, string Status,
        ulong MatchesPlayed, ulong Wins, double WinRatePercent, double AveragePlayerDamage,
        double SoulsPerMinute, double HeadshotRatePercent, double AccuracyPercent, DateTimeOffset HistoryStatsAtUtc);
    private sealed record RankReceipt(uint AccountId, string RankStatus, byte Rank, byte Subrank, DateTimeOffset HistoryRankAtUtc);

    private void SelectMatch(ulong matchId)
    {
        if (_matchId == matchId) return;
        _wr.Clear();
        _ranks.Clear();
        _matchId = matchId;
    }

    public void Record(ulong matchId, CurrentMatchPlayerStatsSnapshot stats, bool confirmed)
    {
        SelectMatch(matchId);
        foreach (var p in stats.Players)
        {
            if (p.AccountId == 0 || p.HeroId == 0) continue;
            var key = (p.HeroId, p.AccountId);
            _wr.TryGetValue(key, out var old);
            var data = p.HistoryStats;
            if (old != null && (old.HistoryStatsAtUtc > stats.GeneratedAtUtc ||
                    (old.MatchesPlayed > 0 && data is not { MatchesPlayed: > 0 })))
            {
                if (confirmed && !old.Confirmed) _wr[key] = old with { Confirmed = true };
                continue;
            }
            var ok = data is { MatchesPlayed: > 0 };
            _wr[key] = new Wr(p.HeroId, p.AccountId, confirmed || old?.Confirmed == true, ok ? "ok" : "stats-unavailable",
                data?.MatchesPlayed ?? 0, data?.Wins ?? 0, data?.WinRatePercent ?? 0,
                data is { MatchesPlayed: > 0 } measured ? (double)measured.TotalPlayerDamage / measured.MatchesPlayed : 0,
                data?.NetworthPerMinute ?? 0, Percent(data?.CriticalShotRate ?? 0), Percent(data?.Accuracy ?? 0),
                stats.GeneratedAtUtc);
        }
    }

    public void Record(ulong matchId, CurrentMatchPlayerRanksSnapshot ranks)
    {
        SelectMatch(matchId);
        foreach (var p in ranks.Players)
        {
            var status = p.Status switch
            {
                DeadlockPlayerRankStatus.Ok when p.Rank is >= 1 and <= 11 && p.Subrank is >= 1 and <= 6 => "ok",
                DeadlockPlayerRankStatus.Protected => "protected",
                DeadlockPlayerRankStatus.Unranked => "unranked",
                DeadlockPlayerRankStatus.NotFound => "not_found",
                _ => null
            };
            if (p.AccountId == 0 || status == null ||
                (_ranks.TryGetValue(p.AccountId, out var old) && old.HistoryRankAtUtc > ranks.GeneratedAtUtc)) continue;
            _ranks[p.AccountId] = new RankReceipt(p.AccountId, status, p.Rank, p.Subrank, ranks.GeneratedAtUtc);
        }
    }

    public string Freeze(ulong matchId, JsonSerializerOptions options)
    {
        if (_matchId != matchId || (_wr.Count == 0 && _ranks.Count == 0)) return "{}";
        return JsonSerializer.Serialize(new { wr = _wr.Values, ranks = _ranks.Values }, options);
    }

    private static double Percent(double rate) => double.IsFinite(rate) ? Math.Clamp(100 * rate, 0, 100) : 0;
}
