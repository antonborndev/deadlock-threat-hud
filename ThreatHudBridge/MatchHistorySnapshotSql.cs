// The input CTE supplies one new snapshot, the previous snapshot of the same DB
// row (if any), and the accepted HUD responses frozen at capture time. Everything
// below is local; the 12 slots always come from an ordered Bridge roster.
internal static class MatchHistorySnapshotSql
{
    private const string CaptureInput = """
        WITH input(fresh,prior,hud) AS (
            SELECT $snapshotJson, (SELECT snapshot_json FROM match_history WHERE match_id=$matchId), $hud
        ),
        """;

    private const string ReadInput = """
        WITH input(fresh,prior,hud) AS (
            SELECT snapshot_json, NULL, '{}' FROM match_history WHERE match_id=$matchId
        ),
        """;

    private const string Reconcile = """

        docs(doc,src) AS (
            SELECT fresh,2 FROM input
            UNION ALL SELECT prior,1 FROM input WHERE json_valid(prior)
        ),
        same_match AS (
            SELECT * FROM docs WHERE doc->>'schemaVersion'=1 AND CAST(doc->>'matchId' AS TEXT)=$matchId
        ),
        rosters AS (
            SELECT doc->'playerDetails' AS details,src FROM same_match
            WHERE doc->>'$.playerDetails.status'='ready' AND json_array_length(doc,'$.playerDetails.players')=12
              AND (SELECT count(DISTINCT p.value->>'index') FROM json_each(doc,'$.playerDetails.players') p
                   WHERE json_type(p.value,'$.index')='integer' AND p.value->>'index' BETWEEN 0 AND 11)=12
        ),
        base AS (SELECT details FROM rosters ORDER BY src DESC LIMIT 1),
        roster_rows AS (
            SELECT p.value AS row, r.details->>'generatedAtUtc' AS at, r.src
            FROM rosters r, json_each(r.details,'$.players') p
        ),
        slots AS (
            SELECT p.value AS row,p.value->>'index' AS slot,p.value->>'heroId' AS hero,p.value->>'accountId' AS id
            FROM base, json_each(details,'$.players') p
        ),
        damage AS (
            SELECT p.value AS row,d.src,p.value->>'heroId' AS hero,p.value->>'accountId' AS id
            FROM same_match d,json_each(d.doc,'$.heroDamage.players') p
            WHERE CAST(d.doc->>'$.heroDamage.matchId' AS TEXT)=$matchId AND p.value->>'accountId'>0
              AND p.value->>'heroId'>0 AND p.value->>'heroDamage'>=0
              AND (p.value->>'steamId64' IS NULL OR ((p.value->>'steamId64') & 4294967295)=p.value->>'accountId')
        ),
        hud_wr AS (SELECT p.value AS row FROM input,json_each(hud,'$.wr') p),
        hud_rank AS (SELECT p.value AS row FROM input,json_each(hud,'$.ranks') p),
        -- Only a match-tagged HUD receipt may establish a new identity itself.
        pairs(hero,id) AS (
            SELECT hero,id FROM damage
            UNION SELECT row->>'heroId',row->>'accountId' FROM roster_rows WHERE row->>'accountId'>0 AND row->>'heroId'>0
            UNION SELECT row->>'heroId',row->>'accountId' FROM hud_wr WHERE row->>'confirmed'=1
        ),
        unique_pairs AS (
            SELECT hero,min(id) AS id FROM pairs GROUP BY hero HAVING count(*)=1
        ),
        identified AS (
            SELECT s.*,CASE WHEN s.id>0 THEN s.id ELSE COALESCE((
                SELECT u.id FROM unique_pairs u WHERE u.hero=s.hero
                  AND (SELECT count(*) FROM slots WHERE hero=s.hero)=1
                  AND (SELECT count(*) FROM pairs WHERE id=u.id)=1
                  AND NOT EXISTS(SELECT 1 FROM slots other WHERE other.slot!=s.slot AND other.id=u.id)
            ),0) END AS account FROM slots s
        ),
        -- Only copy the stats group for the exact account AND hero, and the
        -- rank group for the same account. Never transfer indices, teams or icons.
        sources(row,at,src) AS (
            SELECT row,at,src FROM roster_rows
            UNION ALL SELECT row,NULL,3 FROM hud_wr
            UNION ALL SELECT row,NULL,3 FROM hud_rank
        ),
        wr AS (
            SELECT row,COALESCE(row->>'historyStatsAtUtc',at) AS t,src,
                   row->>'accountId' AS a,row->>'heroId' AS h FROM sources
            WHERE row->>'status'='ok' AND row->>'matchesPlayed'>0 AND row->>'accountId'>0 AND row->>'heroId'>0
        ),
        ranks AS (
            SELECT row,COALESCE(row->>'historyRankAtUtc',at) AS t,src,row->>'accountId' AS a FROM sources
            WHERE row->>'accountId'>0 AND (row->>'rankStatus' IN ('unranked','protected','not_found')
                OR (row->>'rankStatus'='ok' AND row->>'rank' BETWEEN 1 AND 11 AND row->>'subrank' BETWEEN 1 AND 6))
        ),
        selected AS (
            SELECT i.*,
                (SELECT json_set(w.row,'$.historyStatsAtUtc',w.t) FROM wr w WHERE w.a=i.account AND w.h=i.hero
                 ORDER BY julianday(w.t) DESC,w.src DESC LIMIT 1) AS w,
                (SELECT json_set(r.row,'$.historyRankAtUtc',r.t) FROM ranks r WHERE r.a=i.account
                 ORDER BY julianday(r.t) DESC,r.src DESC LIMIT 1) AS r
            FROM identified i
        ),
        filled AS (
            SELECT slot,account,hero,json_patch(json_patch(
                CASE WHEN id=0 AND account>0 THEN json_set(row,'$.accountId',account,'$.status','stats-unavailable')
                     ELSE row END,
                CASE WHEN w IS NULL THEN '{}' ELSE json_object(
                    'status','ok','matchesPlayed',w->>'matchesPlayed','wins',w->>'wins','winRatePercent',w->>'winRatePercent',
                    'averagePlayerDamage',w->>'averagePlayerDamage','soulsPerMinute',w->>'soulsPerMinute',
                    'headshotRatePercent',w->>'headshotRatePercent','accuracyPercent',w->>'accuracyPercent',
                    'historyStatsAtUtc',w->>'historyStatsAtUtc') END),
                CASE WHEN r IS NULL THEN '{}' ELSE json_object('rankStatus',r->>'rankStatus','rank',r->>'rank',
                    'subrank',r->>'subrank','historyRankAtUtc',r->>'historyRankAtUtc') END) AS row
            FROM selected
        ),
        damage_winners AS (
            SELECT *,row_number() OVER(PARTITION BY id,hero ORDER BY row->>'tick' DESC,
                julianday(row->>'updatedAtUtc') DESC,src DESC) AS n FROM damage
        ),
        capture_meta AS (
            -- A capture using only a previous roster cannot supply a new lane
            -- layout; keep the lane result belonging to that same saved roster.
            SELECT CASE WHEN json_type(fresh,'$.laneStats')='null' AND NOT EXISTS(SELECT 1 FROM rosters WHERE src=2)
                        AND EXISTS(SELECT 1 FROM same_match WHERE src=1 AND json_type(doc,'$.laneStats')='object')
                    THEN json_set(fresh,'$.laneStats',json(prior->'laneStats')) ELSE fresh END AS fresh, prior
            FROM input
        ),
        material AS (
            SELECT CASE WHEN json_type(fresh,'$.localPlayerWon') IN ('true','false') OR
                    NOT EXISTS(SELECT 1 FROM same_match WHERE src=1 AND json_type(doc,'$.localPlayerWon') IN ('true','false'))
                THEN fresh ELSE json_set(fresh,'$.localPlayerWon',json(prior->'localPlayerWon')) END AS fresh,
            json_set(details,'$.players',json((
                SELECT json_group_array(json(row)) FROM (SELECT row FROM filled ORDER BY slot)
            ))) AS players,
            (SELECT doc->'heroDamage' FROM same_match
             WHERE CAST(doc->>'$.heroDamage.matchId' AS TEXT)=$matchId ORDER BY src DESC LIMIT 1) AS damage_meta
            FROM capture_meta,base WHERE EXISTS(SELECT 1 FROM same_match WHERE src=2)
              AND EXISTS(SELECT 1 FROM filled WHERE account>0 AND hero>0)
        ),
        merged AS (
            SELECT CASE WHEN EXISTS(SELECT 1 FROM damage_winners) THEN
                json_set(fresh,'$.playerDetails',json(players),'$.heroDamage',json_set(damage_meta,'$.players',json((
                    SELECT json_group_array(json(row)) FROM (SELECT row FROM damage_winners WHERE n=1 ORDER BY id,hero)
                ))))
                ELSE json_set(fresh,'$.playerDetails',json(players)) END AS snapshot FROM material
        )

        """;

    // A single SQLite statement merges with the row we actually replace. It
    // also handles a worker restart; added_at_utc and the stale-write guard stay intact.
    public const string Upsert = CaptureInput + Reconcile + """
        INSERT INTO match_history(match_id,added_at_utc,updated_at_utc,snapshot_json)
        SELECT $matchId,$capturedAtUtc,$capturedAtUtc,snapshot FROM merged WHERE true
        ON CONFLICT(match_id) DO UPDATE SET updated_at_utc=excluded.updated_at_utc,snapshot_json=excluded.snapshot_json
        WHERE excluded.updated_at_utc>=match_history.updated_at_utc;
        """;

    // Old snapshots can still contain valid broadcast identities. Project
    // those on read without rewriting the archive or fetching today's stats.
    public const string Read = ReadInput + Reconcile + """
        SELECT match_id,added_at_utc,updated_at_utc,COALESCE((SELECT snapshot FROM merged),snapshot_json)
        FROM match_history WHERE match_id=$matchId LIMIT 1;
        """;
}
