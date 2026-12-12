using System.Buffers.Binary;
using System.Globalization;
using Microsoft.AspNetCore.Http;

internal static class CurrentMatchHeroDamagePayloadService
{
    public const string Channel =
        "current-match-hero-damage";

    private const int ExpectedPlayerCount =
        12;

    private const int PayloadHeaderSize =
        10;

    private const int BytesPerPlayer =
        5;

    private const int PayloadSize =
        PayloadHeaderSize +
        ExpectedPlayerCount * BytesPerPlayer;

    public static bool TryParseQuery(
        IQueryCollection query,
        out uint[] accountIds,
        out string error
    )
    {
        accountIds =
            Array.Empty<uint>();

        error =
            String.Empty;

        if (
            !Int32.TryParse(
                query["count"].ToString(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var count
            ) ||
            count != ExpectedPlayerCount
        )
        {
            error =
                "Current-match hero-damage count must be exactly 12.";

            return false;
        }

        var parsedAccountIds =
            new uint[ExpectedPlayerCount];

        var seenAccountIds =
            new HashSet<uint>();

        for (
            var index = 0;
            index < ExpectedPlayerCount;
            index++
        )
        {
            var parameterName =
                "a" +
                index.ToString(
                    CultureInfo.InvariantCulture
                );

            if (
                !UInt32.TryParse(
                    query[parameterName].ToString(),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var accountId
                )
            )
            {
                error =
                    "Current-match hero-damage parameter " +
                    parameterName +
                    " must be an unsigned integer.";

                return false;
            }

            if (
                accountId != 0 &&
                !seenAccountIds.Add(
                    accountId
                )
            )
            {
                error =
                    "Current-match hero-damage account IDs must be unique" +
                    " | duplicate=" +
                    accountId.ToString(
                        CultureInfo.InvariantCulture
                    );

                return false;
            }

            parsedAccountIds[index] =
                accountId;
        }

        accountIds =
            parsedAccountIds;

        return true;
    }

    public static byte[] BuildPacket(
        IReadOnlyList<uint> accountIds,
        CurrentMatchLiveDamageSnapshot snapshot,
        IQueryCollection? recoveryQuery = null,
        DeadlockHeroCatalogService? catalog = null,
        uint ownAccountId = 0
    )
    {
        ArgumentNullException.ThrowIfNull(
            accountIds
        );

        ArgumentNullException.ThrowIfNull(
            snapshot
        );

        if (
            accountIds.Count !=
            ExpectedPlayerCount
        )
        {
            throw new InvalidOperationException(
                "Current-match hero-damage request must contain exactly 12 account IDs."
            );
        }

        var requestedAccountIds =
            new HashSet<uint>();

        for (
            var index = 0;
            index < accountIds.Count;
            index++
        )
        {
            var accountId =
                accountIds[index];

            if (
                accountId != 0 &&
                !requestedAccountIds.Add(
                    accountId
                )
            )
            {
                throw new InvalidOperationException(
                    "Current-match hero-damage request contains a duplicate account ID" +
                    " | accountId=" +
                    accountId.ToString(
                        CultureInfo.InvariantCulture
                    )
                );
            }
        }

        var players =
            snapshot.Players ??
            throw new InvalidOperationException(
                "Current-match hero-damage snapshot players are missing."
            );

        if (
            snapshot.MatchId == 0 &&
            players.Count != 0
        )
        {
            throw new InvalidOperationException(
                "Current-match hero-damage snapshot has players without a match ID."
            );
        }

        var damageByAccountId =
            new Dictionary<uint, uint>();

        for (
            var index = 0;
            index < players.Count;
            index++
        )
        {
            var player =
                players[index];

            if (player.AccountId == 0)
            {
                throw new InvalidOperationException(
                    "Current-match hero-damage snapshot contains accountId=0."
                );
            }

            if (
                !damageByAccountId.TryAdd(
                    player.AccountId,
                    ToUInt32(
                        player.HeroDamage,
                        player.AccountId
                    )
                )
            )
            {
                throw new InvalidOperationException(
                    "Current-match hero-damage snapshot contains a duplicate account ID" +
                    " | accountId=" +
                    player.AccountId.ToString(
                        CultureInfo.InvariantCulture
                    )
                );
            }
        }

        var recovered = FindMissingAccounts(accountIds, snapshot, recoveryQuery, catalog, ownAccountId);
        var payload = new byte[PayloadSize + 5 * recovered.Count];

        payload[0] =
            snapshot.MatchId == 0
                ? (byte)0
                : players.Count == 0
                    ? (byte)1
                    : (byte)2;

        BinaryPrimitives
            .WriteUInt64LittleEndian(
                payload.AsSpan(
                    1,
                    8
                ),

                snapshot.MatchId
            );

        payload[9] =
            ExpectedPlayerCount;

        for (
            var index = 0;
            index < ExpectedPlayerCount;
            index++
        )
        {
            var offset =
                PayloadHeaderSize +
                index * BytesPerPlayer;

            var accountId =
                accountIds[index];

            if (
                accountId == 0 ||
                !damageByAccountId.TryGetValue(
                    accountId,
                    out var damage
                )
            )
            {
                continue;
            }

            payload[offset] =
                1;

            BinaryPrimitives
                .WriteUInt32LittleEndian(
                    payload.AsSpan(
                        offset + 1,
                        4
                    ),

                    damage
                );
        }

        // Optional trailer for the new HUD: (slot: u8, account ID: u32 LE).
        // Without a safe new identity the packet is byte-for-byte unchanged.
        var tail = PayloadSize;
        foreach (var (slot, id) in recovered)
        {
            payload[tail] = (byte)slot;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(tail + 1, 4), id);
            tail += 5;
        }

        return BridgeProtocol.CreatePacket(
            BridgeMessageType
                .CurrentMatchHeroDamage,

            payload
        );
    }

    internal static bool IsExpectedMatch(ulong matchId, string key) =>
        matchId != 0 && key == FormattableString.Invariant($"{matchId >> 32}:{(uint)(matchId & uint.MaxValue)}");

    private static List<(int Slot, uint AccountId)> FindMissingAccounts(
        IReadOnlyList<uint> known, CurrentMatchLiveDamageSnapshot snapshot,
        IQueryCollection? query, DeadlockHeroCatalogService? catalog, uint ownAccountId)
    {
        var result = new List<(int, uint)>();
        if (query is null || catalog is null || ownAccountId == 0 ||
            snapshot.MatchId == 0 || snapshot.Players.Count == 0 || !known.Contains(0u) ||
            !query.TryGetValue("recoverMatch", out var key) || !IsExpectedMatch(snapshot.MatchId, key.ToString()))
            return result;

        var names = new string[ExpectedPlayerCount];
        for (int i = 0; i < names.Length; i++)
        {
            var name = query["h" + i.ToString(CultureInfo.InvariantCulture)];
            if (name.Count != 1 || string.IsNullOrWhiteSpace(name[0]) || name[0]!.Length > 128)
                return result;
            names[i] = name[0]!;
        }
        var heroes = catalog.GetCachedHeroIds(names);
        var byHero = new Dictionary<uint, uint>();
        foreach (var p in snapshot.Players)
        {
            if (!byHero.TryAdd(p.HeroId, p.AccountId)) byHero[p.HeroId] = 0;
        }

        var localSlot = int.TryParse(query["localSlot"].ToString(), NumberStyles.None,
            CultureInfo.InvariantCulture, out var local) && local >= 0 && local < 6 ? local : -1;
        bool anchored = false, localConfirmed = false, conflict = false;
        for (int i = 0; i < heroes.Length; i++)
        {
            uint hero = heroes[i];
            if (hero == 0 || Array.IndexOf(heroes, hero) != Array.LastIndexOf(heroes, hero) ||
                !byHero.TryGetValue(hero, out uint account) || account == 0)
                continue;
            if (localSlot >= 0 && (i == localSlot) != (account == ownAccountId))
                return new();
            if (known[i] != 0 && known[i] != account)
            {
                conflict = true;
                continue;
            }
            if (i == localSlot && account == ownAccountId) localConfirmed = true;
            if (known[i] == account) anchored = true;
            if (known[i] == 0 && !known.Contains(account) && (account != ownAccountId || i == localSlot))
                result.Add((i, account));
        }
        if (!localConfirmed && (!anchored || conflict)) result.Clear();
        return result;
    }

    private static uint ToUInt32(
        long damage,
        uint accountId
    )
    {
        if (
            damage < 0 ||
            damage > UInt32.MaxValue
        )
        {
            throw new InvalidOperationException(
                "Current-match hero damage does not fit in uint32" +
                " | accountId=" +
                accountId.ToString(
                    CultureInfo.InvariantCulture
                ) +
                " | damage=" +
                damage.ToString(
                    CultureInfo.InvariantCulture
                )
            );
        }

        return checked(
            (uint)damage
        );
    }
}
