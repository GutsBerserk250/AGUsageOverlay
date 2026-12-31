using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AgUsage.Core
{
    /// <summary>
    /// Reads Antigravity conversation SQLite databases (gen_metadata, optional steps,
    /// optional trajectory_metadata_blob), faithfully porting ccusage's proto.rs,
    /// sqlite.rs, and parser.rs logic.
    /// </summary>
    public static class ConversationDbReader
    {
        internal static readonly string TempBaseDir = Path.Combine(Path.GetTempPath(), "AGUsageOverlay");
        internal const long MaxSqliteCopyBytes = 128L * 1024 * 1024;
        internal static readonly TimeSpan StaleTempMaxAge = TimeSpan.FromMinutes(2);

        public static List<TokenUsageEvent> Read(HistoryDb db)
        {
            if (db == null || string.IsNullOrEmpty(db.Path))
                throw new ArgumentNullException(nameof(db));

            string sessionId = !string.IsNullOrEmpty(db.SessionId)
                ? db.SessionId
                : (Path.GetFileNameWithoutExtension(db.Path) ?? "unknown");
            string client = db.Client ?? "Otro";

            try
            {
                return ReadFromPath(db.Path, sessionId, client);
            }
            catch (SqliteException ex) when (ex.IsBusyOrLockedOrCantOpen)
            {
                return ReadViaTempCopy(db.Path, sessionId, client);
            }
        }

        private static List<TokenUsageEvent> ReadViaTempCopy(string sourcePath, string sessionId, string client)
        {
            CleanupStaleTempDirs(TempBaseDir, StaleTempMaxAge);

            long totalBytes;
            if (!TryCheckTotalCopySize(sourcePath, MaxSqliteCopyBytes, out totalBytes))
                return new List<TokenUsageEvent>();

            Directory.CreateDirectory(TempBaseDir);
            string tempDir = Path.Combine(TempBaseDir, "ag-usage-db-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                long remaining = MaxSqliteCopyBytes;
                string fileName = Path.GetFileName(sourcePath);
                string copyPath = Path.Combine(tempDir, fileName);
                if (!TryCopyFileShared(sourcePath, copyPath, ref remaining))
                    return new List<TokenUsageEvent>();

                string walSrc = sourcePath + "-wal";
                if (File.Exists(walSrc) && !TryCopyFileShared(walSrc, copyPath + "-wal", ref remaining))
                    return new List<TokenUsageEvent>();

                string shmSrc = sourcePath + "-shm";
                if (File.Exists(shmSrc) && !TryCopyFileShared(shmSrc, copyPath + "-shm", ref remaining))
                    return new List<TokenUsageEvent>();

                return ReadFromPath(copyPath, sessionId, client);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir))
                        Directory.Delete(tempDir, true);
                }
                catch
                {
                    // Best effort cleanup.
                }
            }
        }

        internal static bool TryCheckTotalCopySize(string sourcePath, long maxBytes, out long totalBytes)
        {
            totalBytes = 0;
            if (string.IsNullOrEmpty(sourcePath) || maxBytes < 0)
                return false;

            string[] candidates = new[] { sourcePath, sourcePath + "-wal", sourcePath + "-shm" };
            for (int i = 0; i < candidates.Length; i++)
            {
                string path = candidates[i];
                long len;
                try
                {
                    if (!File.Exists(path))
                        continue;
                    len = new FileInfo(path).Length;
                }
                catch (FileNotFoundException)
                {
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }
                catch
                {
                    return false;
                }

                if (len < 0 || len > maxBytes - totalBytes)
                    return false;
                totalBytes += len;
            }
            return true;
        }

        private static bool TryCopyFileShared(string src, string dst, ref long remainingBytes)
        {
            if (remainingBytes < 0)
                return false;

            byte[] buffer = new byte[81920];
            using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                while (true)
                {
                    int read = input.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                        break;
                    if (read > remainingBytes)
                        return false;
                    output.Write(buffer, 0, read);
                    remainingBytes -= read;
                }
            }
            return true;
        }

        internal static void CleanupStaleTempDirs(string baseDir, TimeSpan maxAge)
        {
            try
            {
                if (string.IsNullOrEmpty(baseDir))
                    return;

                string fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!Directory.Exists(fullBase))
                    return;

                if ((File.GetAttributes(fullBase) & FileAttributes.ReparsePoint) != 0)
                    return;

                if (maxAge < TimeSpan.Zero)
                    maxAge = TimeSpan.Zero;

                DateTime cutoffUtc = DateTime.UtcNow - maxAge;
                string basePrefix = fullBase + Path.DirectorySeparatorChar;
                StringComparison comparison = Path.DirectorySeparatorChar == '\\'
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;

                string[] subDirs = Directory.GetDirectories(fullBase);
                for (int i = 0; i < subDirs.Length; i++)
                {
                    try
                    {
                        string sub = subDirs[i];
                        string name = Path.GetFileName(sub);
                        if (string.IsNullOrEmpty(name))
                            continue;
                        if (!name.StartsWith("ag-usage-db-", StringComparison.OrdinalIgnoreCase) &&
                            !name.StartsWith("ag-usage-agy-", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        string fullSub = Path.GetFullPath(sub);
                        if (!fullSub.StartsWith(basePrefix, comparison))
                            continue;

                        if ((File.GetAttributes(fullSub) & FileAttributes.ReparsePoint) != 0)
                            continue;

                        if (Directory.GetLastWriteTimeUtc(fullSub) > cutoffUtc)
                            continue;

                        Directory.Delete(fullSub, true);
                    }
                    catch
                    {
                        // Best effort cleanup per directory.
                    }
                }
            }
            catch
            {
                // Best effort cleanup.
            }
        }

        private static List<TokenUsageEvent> ReadFromPath(string path, string sessionId, string client)
        {
            using (var conn = NativeSqlite.OpenReadOnly(path))
            {
                conn.Exec("BEGIN DEFERRED TRANSACTION;");
                if (DatabaseIsEmpty(conn))
                    return new List<TokenUsageEvent>();

                if (!TableExists(conn, "gen_metadata"))
                    return new List<TokenUsageEvent>();

                DateTime? trajectoryTimestamp = ReadTrajectoryTimestamp(conn);
                var generationRows = ReadGenerationRows(conn);
                var stepRows = ReadStepRows(conn);

                string generationModel = null;
                for (int i = generationRows.Count - 1; i >= 0; i--)
                {
                    var m = ModelNames.RowModel(generationRows[i].Metadata.Model, generationRows[i].Metadata.ModelId);
                    if (m != null)
                    {
                        generationModel = m;
                        break;
                    }
                }

                var rawEvents = new List<RawEvent>();
                var identityTimestamps = new Dictionary<string, TimestampEntry>(StringComparer.Ordinal);

                // Pre-populate identity timestamps from timed steps and timed generations (earliest wins)
                for (int i = 0; i < stepRows.Count; i++)
                {
                    var row = stepRows[i];
                    if (!row.Metadata.TimestampUtc.HasValue)
                        continue;
                    DateTime ts = row.Metadata.TimestampUtc.Value;
                    RecordIdentityTimestamp(identityTimestamps, "step:" + sessionId + ":" + row.Idx, ts, 3);
                    if (row.Metadata.Usage != null)
                        RecordUsageTimestamps(identityTimestamps, row.Metadata.Usage, ts, 3);
                    for (int r = 0; r < row.Metadata.RetryUsages.Count; r++)
                        RecordUsageTimestamps(identityTimestamps, row.Metadata.RetryUsages[r], ts, 3);
                }

                for (int i = 0; i < generationRows.Count; i++)
                {
                    var row = generationRows[i];
                    if (!row.Metadata.TimestampUtc.HasValue)
                        continue;
                    DateTime ts = row.Metadata.TimestampUtc.Value;
                    var genIds = GenerationIdentities(sessionId, row.Idx, row.Metadata.StepIndices);
                    for (int k = 0; k < genIds.Count; k++)
                        RecordIdentityTimestamp(identityTimestamps, genIds[k], ts, 3);
                    if (row.Metadata.Usage != null)
                        RecordUsageTimestamps(identityTimestamps, row.Metadata.Usage, ts, 3);
                    for (int r = 0; r < row.Metadata.RetryUsages.Count; r++)
                        RecordUsageTimestamps(identityTimestamps, row.Metadata.RetryUsages[r], ts, 3);
                }

                // Process step rows
                for (int i = 0; i < stepRows.Count; i++)
                {
                    var row = stepRows[i];
                    var meta = row.Metadata;
                    string model = ModelNames.RowModel(meta.Model, meta.ModelId) ?? generationModel;
                    TimestampEntry? ts = meta.TimestampUtc.HasValue
                        ? (TimestampEntry?)new TimestampEntry(meta.TimestampUtc.Value, 3)
                        : null;
                    var fallbackIds = new List<string> { "step:" + sessionId + ":" + row.Idx };

                    if (meta.Usage != null)
                    {
                        AppendUsageEvent(rawEvents, identityTimestamps, meta.Usage,
                            model, meta.ModelId, ts, trajectoryTimestamp, sessionId, client, fallbackIds);
                    }
                    var emptyFallback = new List<string>();
                    for (int r = 0; r < meta.RetryUsages.Count; r++)
                    {
                        AppendUsageEvent(rawEvents, identityTimestamps, meta.RetryUsages[r],
                            model, meta.ModelId, ts, trajectoryTimestamp, sessionId, client, emptyFallback);
                    }
                }

                // Process generation rows with model inheritance
                string currentModel = null;
                for (int i = 0; i < generationRows.Count; i++)
                {
                    var row = generationRows[i];
                    var meta = row.Metadata;
                    string resolvedModel = ModelNames.RowModel(meta.Model, meta.ModelId);
                    if (resolvedModel == null && meta.Usage != null && meta.Usage.ModelId.HasValue)
                        resolvedModel = ModelNames.ModelFromId(meta.Usage.ModelId.Value);

                    if (resolvedModel != null)
                        currentModel = resolvedModel;

                    string model = currentModel;
                    var fallbackIds = GenerationIdentities(sessionId, row.Idx, meta.StepIndices);
                    TimestampEntry? ts = meta.TimestampUtc.HasValue
                        ? (TimestampEntry?)new TimestampEntry(meta.TimestampUtc.Value, 3)
                        : null;

                    if (meta.Usage != null)
                    {
                        AppendUsageEvent(rawEvents, identityTimestamps, meta.Usage,
                            model, meta.ModelId, ts, trajectoryTimestamp, sessionId, client, fallbackIds);
                    }
                    var emptyFallback = new List<string>();
                    for (int r = 0; r < meta.RetryUsages.Count; r++)
                    {
                        AppendUsageEvent(rawEvents, identityTimestamps, meta.RetryUsages[r],
                            model, meta.ModelId, ts, trajectoryTimestamp, sessionId, client, emptyFallback);
                    }
                }

                // Merge duplicate events sharing any identity key
                var merged = MergeEventsByIdentity(rawEvents);
                var result = new List<TokenUsageEvent>(merged.Count);
                for (int i = 0; i < merged.Count; i++)
                {
                    var e = merged[i];
                    result.Add(new TokenUsageEvent
                    {
                        TimestampUtc = e.TimestampUtc,
                        SessionId = e.SessionId,
                        Model = e.Model,
                        Client = e.Client,
                        InputTokens = ClampToLong(e.InputTokens),
                        OutputTokens = ClampToLong(e.OutputTokens),
                        ReasoningTokens = ClampToLong(e.ReasoningTokens),
                        CacheReadTokens = ClampToLong(e.CacheReadTokens),
                        CacheCreationTokens = ClampToLong(e.CacheCreationTokens),
                        DedupKey = e.PreferredDedupKey,
                    });
                }
                return result;
            }
        }

        private static long ClampToLong(ulong v)
        {
            return v > (ulong)long.MaxValue ? long.MaxValue : (long)v;
        }

        private static ulong SaturatingAdd(ulong a, ulong b)
        {
            return ulong.MaxValue - a < b ? ulong.MaxValue : a + b;
        }

        private static ulong SaturatingSub(ulong a, ulong b)
        {
            return a > b ? a - b : 0UL;
        }

        private static void RecordUsageTimestamps(
            Dictionary<string, TimestampEntry> map,
            ModelUsage usage,
            DateTime ts,
            byte rank)
        {
            var keys = usage.IdentityKeys();
            for (int i = 0; i < keys.Count; i++)
                RecordIdentityTimestamp(map, keys[i], ts, rank);
        }

        private static void RecordIdentityTimestamp(
            Dictionary<string, TimestampEntry> map,
            string identity,
            DateTime ts,
            byte rank)
        {
            TimestampEntry existing;
            if (!map.TryGetValue(identity, out existing))
            {
                map[identity] = new TimestampEntry(ts, rank);
                return;
            }

            if (rank > existing.Rank || (rank == existing.Rank && ts < existing.TimestampUtc))
            {
                map[identity] = new TimestampEntry(ts, rank);
            }
        }

        private static List<string> GenerationIdentities(string sessionId, long idx, List<long> stepIndices)
        {
            var list = new List<string>();
            if (stepIndices == null || stepIndices.Count == 0)
            {
                list.Add("gen:" + sessionId + ":" + idx);
            }
            else
            {
                for (int i = 0; i < stepIndices.Count; i++)
                    list.Add("step:" + sessionId + ":" + stepIndices[i]);
            }
            return list;
        }

        private static void AppendUsageEvent(
            List<RawEvent> events,
            Dictionary<string, TimestampEntry> identityTimestamps,
            ModelUsage usage,
            string contextModel,
            long? contextModelId,
            TimestampEntry? contextTimestamp,
            DateTime? trajectoryTimestamp,
            string sessionId,
            string client,
            List<string> fallbackIdentities)
        {
            if (!usage.IsTokenBearing)
                return;

            var identities = usage.IdentityKeys();
            if (identities.Count == 0)
            {
                for (int i = 0; i < fallbackIdentities.Count; i++)
                    identities.Add(fallbackIdentities[i]);
            }

            TimestampEntry? resolvedTs = contextTimestamp;
            if (!resolvedTs.HasValue)
            {
                for (int i = 0; i < identities.Count; i++)
                {
                    TimestampEntry found;
                    if (identityTimestamps.TryGetValue(identities[i], out found))
                    {
                        resolvedTs = found;
                        break;
                    }
                }
            }
            if (!resolvedTs.HasValue)
            {
                for (int i = 0; i < fallbackIdentities.Count; i++)
                {
                    TimestampEntry found;
                    if (identityTimestamps.TryGetValue(fallbackIdentities[i], out found))
                    {
                        resolvedTs = found;
                        break;
                    }
                }
            }
            if (!resolvedTs.HasValue && trajectoryTimestamp.HasValue)
            {
                resolvedTs = new TimestampEntry(trajectoryTimestamp.Value, 1);
            }

            if (!resolvedTs.HasValue)
                return;

            ulong totalOut = Math.Max(usage.TotalOutputTokens, SaturatingAdd(usage.VisibleOutputTokens, usage.ReasoningTokens));
            ulong output = Math.Max(usage.VisibleOutputTokens, SaturatingSub(totalOut, usage.ReasoningTokens));
            ulong reasoning = Math.Max(usage.ReasoningTokens, SaturatingSub(totalOut, output));

            string idModel = usage.ModelId.HasValue ? ModelNames.ModelFromId(usage.ModelId.Value) : null;
            string rowModel = ModelNames.NormalizeLabel(contextModel);
            bool sameModelId = contextModelId == usage.ModelId;

            string model;
            if (idModel != null && ModelNames.IsResolvedModel(idModel))
                model = idModel;
            else if (rowModel != null && sameModelId && ModelNames.IsResolvedModel(rowModel))
                model = rowModel;
            else if (idModel != null)
                model = idModel;
            else if (rowModel != null)
                model = rowModel;
            else
                model = ModelNames.DefaultModel;

            string preferredKey;
            byte dedupRank;
            usage.GetPreferredIdentity(fallbackIdentities, out preferredKey, out dedupRank);

            DateTime tsVal = resolvedTs.Value.TimestampUtc;
            byte tsRank = resolvedTs.Value.Rank;
            for (int i = 0; i < identities.Count; i++)
                RecordIdentityTimestamp(identityTimestamps, identities[i], tsVal, tsRank);

            events.Add(new RawEvent
            {
                TimestampUtc = tsVal,
                TimestampRank = tsRank,
                SessionId = sessionId,
                Model = model,
                Client = client,
                InputTokens = usage.InputTokens,
                OutputTokens = output,
                ReasoningTokens = reasoning,
                CacheReadTokens = usage.CacheReadTokens,
                CacheCreationTokens = usage.CacheCreationTokens,
                TotalOutputTokens = totalOut,
                PreferredDedupKey = preferredKey,
                DedupRank = dedupRank,
                Identities = identities,
            });
        }

        private static List<RawEvent> MergeEventsByIdentity(List<RawEvent> rawEvents)
        {
            var merged = new List<RawEvent>();
            var alive = new List<bool>();
            var idToIndex = new Dictionary<string, int>(StringComparer.Ordinal);

            for (int i = 0; i < rawEvents.Count; i++)
            {
                var ev = rawEvents[i];

                // Find all existing merged entries that share any identity with ev
                List<int> matches = null;
                for (int k = 0; k < ev.Identities.Count; k++)
                {
                    int idx;
                    if (idToIndex.TryGetValue(ev.Identities[k], out idx) && alive[idx])
                    {
                        if (matches == null)
                            matches = new List<int>();
                        if (!matches.Contains(idx))
                            matches.Add(idx);
                    }
                }

                if (matches == null || matches.Count == 0)
                {
                    int newIdx = merged.Count;
                    merged.Add(ev);
                    alive.Add(true);
                    for (int k = 0; k < ev.Identities.Count; k++)
                        idToIndex[ev.Identities[k]] = newIdx;
                }
                else
                {
                    matches.Sort();
                    int targetIdx = matches[0];
                    var target = merged[targetIdx];
                    MergeInto(target, ev);

                    // Merge any additional matched clusters into targetIdx
                    for (int m = 1; m < matches.Count; m++)
                    {
                        int otherIdx = matches[m];
                        if (!alive[otherIdx]) continue;
                        var other = merged[otherIdx];
                        MergeInto(target, other);
                        alive[otherIdx] = false;
                        for (int k = 0; k < other.Identities.Count; k++)
                            idToIndex[other.Identities[k]] = targetIdx;
                    }

                    for (int k = 0; k < target.Identities.Count; k++)
                        idToIndex[target.Identities[k]] = targetIdx;
                }
            }

            var result = new List<RawEvent>();
            for (int i = 0; i < merged.Count; i++)
            {
                if (alive[i])
                    result.Add(merged[i]);
            }
            return result;
        }

        private static void MergeInto(RawEvent target, RawEvent dup)
        {
            target.InputTokens = Math.Max(target.InputTokens, dup.InputTokens);
            target.OutputTokens = Math.Max(target.OutputTokens, dup.OutputTokens);
            target.CacheCreationTokens = Math.Max(target.CacheCreationTokens, dup.CacheCreationTokens);
            target.CacheReadTokens = Math.Max(target.CacheReadTokens, dup.CacheReadTokens);
            target.ReasoningTokens = Math.Max(target.ReasoningTokens, dup.ReasoningTokens);
            target.TotalOutputTokens = Math.Max(
                Math.Max(target.TotalOutputTokens, dup.TotalOutputTokens),
                SaturatingAdd(target.OutputTokens, target.ReasoningTokens));

            if (ModelNames.ModelResolution(dup.Model) > ModelNames.ModelResolution(target.Model))
                target.Model = dup.Model;

            if (dup.TimestampRank > target.TimestampRank ||
                (dup.TimestampRank == target.TimestampRank && dup.TimestampUtc < target.TimestampUtc))
            {
                target.TimestampUtc = dup.TimestampUtc;
                target.TimestampRank = dup.TimestampRank;
            }

            if (dup.DedupRank > target.DedupRank ||
                (dup.DedupRank == target.DedupRank && string.IsNullOrEmpty(target.PreferredDedupKey)))
            {
                target.PreferredDedupKey = dup.PreferredDedupKey;
                target.DedupRank = dup.DedupRank;
            }

            for (int i = 0; i < dup.Identities.Count; i++)
            {
                if (!target.Identities.Contains(dup.Identities[i]))
                    target.Identities.Add(dup.Identities[i]);
            }
        }

        private static bool DatabaseIsEmpty(NativeSqlite.SqliteConnection conn)
        {
            using (var stmt = conn.Prepare("PRAGMA page_count"))
            {
                if (!stmt.Step())
                    throw new SqliteException(1, "database page count is unavailable");
                return stmt.GetInt64(0) == 0;
            }
        }

        private static bool TableExists(NativeSqlite.SqliteConnection conn, string tableName)
        {
            using (var stmt = conn.Prepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name='" + tableName.Replace("'", "''") + "' LIMIT 1"))
            {
                return stmt.Step();
            }
        }

        private static List<IndexedRow<GeneratorMetadata>> ReadGenerationRows(NativeSqlite.SqliteConnection conn)
        {
            var rows = new List<IndexedRow<GeneratorMetadata>>();
            using (var stmt = conn.Prepare("SELECT idx, data FROM gen_metadata ORDER BY idx ASC"))
            {
                while (stmt.Step())
                {
                    long idx = stmt.GetInt64(0);
                    byte[] blob = stmt.GetBlob(1);
                    if (blob.Length == 0)
                        throw new InvalidDataException("generation metadata row has empty blob");
                    var meta = Proto.ParseGeneratorMetadata(blob);
                    rows.Add(new IndexedRow<GeneratorMetadata>(idx, meta));
                }
            }
            return rows;
        }

        private static List<IndexedRow<StepMetadata>> ReadStepRows(NativeSqlite.SqliteConnection conn)
        {
            var rows = new List<IndexedRow<StepMetadata>>();
            if (!TableExists(conn, "steps"))
                return rows;

            using (var stmt = conn.Prepare("SELECT idx, metadata FROM steps WHERE metadata IS NOT NULL ORDER BY idx ASC"))
            {
                while (stmt.Step())
                {
                    long idx = stmt.GetInt64(0);
                    byte[] blob = stmt.GetBlob(1);
                    var meta = Proto.ParseStepMetadata(blob);
                    rows.Add(new IndexedRow<StepMetadata>(idx, meta));
                }
            }
            return rows;
        }

        private static DateTime? ReadTrajectoryTimestamp(NativeSqlite.SqliteConnection conn)
        {
            if (!TableExists(conn, "trajectory_metadata_blob"))
                return null;

            DateTime? result = null;
            using (var stmt = conn.Prepare("SELECT data FROM trajectory_metadata_blob ORDER BY rowid ASC"))
            {
                while (stmt.Step())
                {
                    byte[] blob = stmt.GetBlob(0);
                    if (blob.Length == 0)
                        continue;
                    DateTime? candidate = Proto.ParseTrajectoryTimestamp(blob);
                    if (!result.HasValue && candidate.HasValue)
                        result = candidate;
                }
            }
            return result;
        }

        // ---- Internal data structures ----

        private struct TimestampEntry
        {
            public readonly DateTime TimestampUtc;
            public readonly byte Rank;

            public TimestampEntry(DateTime timestampUtc, byte rank)
            {
                TimestampUtc = timestampUtc;
                Rank = rank;
            }
        }

        private struct IndexedRow<T>
        {
            public readonly long Idx;
            public readonly T Metadata;

            public IndexedRow(long idx, T metadata)
            {
                Idx = idx;
                Metadata = metadata;
            }
        }

        private sealed class RawEvent
        {
            public DateTime TimestampUtc;
            public byte TimestampRank;
            public string SessionId;
            public string Model;
            public string Client;
            public ulong InputTokens;
            public ulong OutputTokens;
            public ulong ReasoningTokens;
            public ulong CacheReadTokens;
            public ulong CacheCreationTokens;
            public ulong TotalOutputTokens;
            public string PreferredDedupKey;
            public byte DedupRank;
            public List<string> Identities;
        }

        internal sealed class GeneratorMetadata
        {
            public string Model;
            public long? ModelId;
            public ModelUsage Usage;
            public List<ModelUsage> RetryUsages = new List<ModelUsage>();
            public DateTime? TimestampUtc;
            public List<long> StepIndices = new List<long>();
        }

        internal sealed class StepMetadata
        {
            public string Model;
            public long? ModelId;
            public ulong? Provider;
            public ModelUsage Usage;
            public List<ModelUsage> RetryUsages = new List<ModelUsage>();
            public DateTime? TimestampUtc;
        }

        internal sealed class ModelUsage
        {
            public long? ModelId;
            public ulong InputTokens;
            public ulong TotalOutputTokens;
            public ulong CacheCreationTokens;
            public ulong CacheReadTokens;
            public ulong ReasoningTokens;
            public ulong VisibleOutputTokens;
            public ulong? Provider;
            public string MessageId;
            public string ResponseId;
            public string ProviderAssignedMessageId;

            public bool IsTokenBearing
            {
                get
                {
                    return InputTokens > 0 ||
                           TotalOutputTokens > 0 ||
                           CacheCreationTokens > 0 ||
                           CacheReadTokens > 0 ||
                           ReasoningTokens > 0 ||
                           VisibleOutputTokens > 0;
                }
            }

            public bool SameTokenCounts(ModelUsage other)
            {
                return ModelId == other.ModelId &&
                       InputTokens == other.InputTokens &&
                       TotalOutputTokens == other.TotalOutputTokens &&
                       CacheCreationTokens == other.CacheCreationTokens &&
                       CacheReadTokens == other.CacheReadTokens &&
                       ReasoningTokens == other.ReasoningTokens &&
                       VisibleOutputTokens == other.VisibleOutputTokens;
            }

            public bool IsMirrorOf(ModelUsage primary)
            {
                if (!SameTokenCounts(primary))
                    return false;
                var myKeys = IdentityKeys();
                var primaryKeys = primary.IdentityKeys();
                for (int i = 0; i < myKeys.Count; i++)
                {
                    if (!primaryKeys.Contains(myKeys[i]))
                        return false;
                }
                return true;
            }

            public List<string> IdentityKeys()
            {
                var keys = new List<string>(3);
                if (!string.IsNullOrEmpty(ResponseId))
                    keys.Add("response:" + ResponseId);
                if (!string.IsNullOrEmpty(ProviderAssignedMessageId))
                    keys.Add("provider:" + ProviderAssignedMessageId);
                if (!string.IsNullOrEmpty(MessageId))
                    keys.Add("message:" + MessageId);
                return keys;
            }

            public void GetPreferredIdentity(List<string> fallback, out string key, out byte rank)
            {
                if (!string.IsNullOrEmpty(ResponseId))
                {
                    key = "response:" + ResponseId;
                    rank = 4;
                    return;
                }
                if (!string.IsNullOrEmpty(ProviderAssignedMessageId))
                {
                    key = "provider:" + ProviderAssignedMessageId;
                    rank = 3;
                    return;
                }
                if (!string.IsNullOrEmpty(MessageId))
                {
                    key = "message:" + MessageId;
                    rank = 2;
                    return;
                }
                key = (fallback != null && fallback.Count > 0) ? fallback[0] : "";
                rank = 1;
            }
        }

        // ---- Protobuf decoder (faithful port of ccusage proto.rs) ----

        internal static class Proto
        {
            private enum WireType
            {
                Varint,
                Fixed64,
                Bytes,
                Fixed32,
            }

            private struct ProtoField
            {
                public uint Number;
                public WireType Kind;
                public ulong Varint;
                public int Offset;
                public int Length;
            }

            private static readonly DateTime UnixEpochUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            public static GeneratorMetadata ParseGeneratorMetadata(byte[] blob)
            {
                var root = DecodeFields(blob, 0, blob.Length);
                int cmOff, cmLen;
                if (!TryFieldBytes(root, 1, out cmOff, out cmLen))
                    throw new InvalidDataException("missing chat model field 1");

                var cmFields = DecodeFields(blob, cmOff, cmLen);

                ModelUsage usage = null;
                int uOff, uLen;
                if (TryFieldBytes(cmFields, 4, out uOff, out uLen))
                    usage = ParseModelUsage(blob, uOff, uLen);

                var retryUsages = new List<ModelUsage>();
                for (int i = 0; i < cmFields.Count; i++)
                {
                    if (cmFields[i].Number == 17 && cmFields[i].Kind == WireType.Bytes)
                    {
                        var retry = ParseRetryInfo(blob, cmFields[i].Offset, cmFields[i].Length);
                        if (retry != null)
                            retryUsages.Add(retry);
                    }
                }
                DropPrimaryMirror(usage, retryUsages);

                DateTime? timestamp = null;
                int giOff, giLen;
                if (TryFieldBytes(cmFields, 9, out giOff, out giLen))
                    timestamp = ParseGenerationInfoTimestamp(blob, giOff, giLen);

                string model = FieldText(blob, cmFields, 19) ?? FieldText(blob, cmFields, 21);
                ulong? modelIdRaw = FieldVarint(cmFields, 3);
                long? modelId = (modelIdRaw.HasValue && modelIdRaw.Value != 0 && modelIdRaw.Value <= long.MaxValue)
                    ? (long?)modelIdRaw.Value
                    : null;

                var stepIndices = ParseStepIndices(blob, root);

                return new GeneratorMetadata
                {
                    Model = model,
                    ModelId = modelId,
                    Usage = usage,
                    RetryUsages = retryUsages,
                    TimestampUtc = timestamp,
                    StepIndices = stepIndices,
                };
            }

            public static StepMetadata ParseStepMetadata(byte[] blob)
            {
                var fields = DecodeFields(blob, 0, blob.Length);

                ModelUsage usage = null;
                int uOff, uLen;
                if (TryFieldBytes(fields, 9, out uOff, out uLen))
                    usage = ParseModelUsage(blob, uOff, uLen);

                var retryUsages = new List<ModelUsage>();
                for (int i = 0; i < fields.Count; i++)
                {
                    if (fields[i].Number == 28 && fields[i].Kind == WireType.Bytes)
                    {
                        var retry = ParseRetryInfo(blob, fields[i].Offset, fields[i].Length);
                        if (retry != null)
                            retryUsages.Add(retry);
                    }
                }
                DropPrimaryMirror(usage, retryUsages);

                string model = null;
                long? modelId = null;
                ulong? provider = null;
                int miOff, miLen;
                if (TryFieldBytes(fields, 24, out miOff, out miLen))
                {
                    var miFields = DecodeFields(blob, miOff, miLen);
                    model = FieldText(blob, miFields, 12) ?? FieldText(blob, miFields, 8);
                    ulong? rawMid = FieldVarint(miFields, 1);
                    if (rawMid.HasValue && rawMid.Value != 0 && rawMid.Value <= long.MaxValue)
                        modelId = (long)rawMid.Value;
                    ulong? rawProv = FieldVarint(miFields, 7);
                    if (rawProv.HasValue && rawProv.Value != 0)
                        provider = rawProv.Value;
                }

                DateTime? timestamp = null;
                int tsOff, tsLen;
                if (TryFieldBytes(fields, 8, out tsOff, out tsLen) ||
                    TryFieldBytes(fields, 1, out tsOff, out tsLen))
                {
                    timestamp = ParseTimestampMessage(blob, tsOff, tsLen);
                }

                return new StepMetadata
                {
                    Model = model,
                    ModelId = modelId,
                    Provider = provider,
                    Usage = usage,
                    RetryUsages = retryUsages,
                    TimestampUtc = timestamp,
                };
            }

            public static DateTime? ParseTrajectoryTimestamp(byte[] blob)
            {
                var fields = DecodeFields(blob, 0, blob.Length);
                int tsOff, tsLen;
                if (!TryFieldBytes(fields, 2, out tsOff, out tsLen))
                    return null;
                return ParseTimestampMessage(blob, tsOff, tsLen);
            }

            private static void DropPrimaryMirror(ModelUsage primary, List<ModelUsage> retries)
            {
                if (primary == null)
                    return;
                for (int i = 0; i < retries.Count; i++)
                {
                    if (retries[i].IsMirrorOf(primary))
                    {
                        retries.RemoveAt(i);
                        return; // Drop only ONE mirror, keeping distinct retries
                    }
                }
            }

            private static List<long> ParseStepIndices(byte[] blob, List<ProtoField> root)
            {
                var indices = new List<long>();
                for (int i = 0; i < root.Count; i++)
                {
                    if (root[i].Number != 2)
                        continue;
                    if (root[i].Kind == WireType.Varint)
                    {
                        if (root[i].Varint <= long.MaxValue)
                            indices.Add((long)root[i].Varint);
                    }
                    else if (root[i].Kind == WireType.Bytes)
                    {
                        int pos = root[i].Offset;
                        int end = pos + root[i].Length;
                        while (pos < end)
                        {
                            ulong v;
                            if (!TryReadVarint(blob, ref pos, end, out v) || v > long.MaxValue)
                                break;
                            indices.Add((long)v);
                        }
                    }
                }
                return indices;
            }

            private static ModelUsage ParseRetryInfo(byte[] blob, int off, int len)
            {
                var fields = DecodeFields(blob, off, len);
                int uOff, uLen;
                if (!TryFieldBytes(fields, 2, out uOff, out uLen))
                    return null;
                return ParseModelUsage(blob, uOff, uLen);
            }

            private static ModelUsage ParseModelUsage(byte[] blob, int off, int len)
            {
                var fields = DecodeFields(blob, off, len);
                ulong? rawMid = FieldVarint(fields, 1);
                ulong? rawProv = FieldVarint(fields, 6);
                return new ModelUsage
                {
                    ModelId = (rawMid.HasValue && rawMid.Value != 0 && rawMid.Value <= long.MaxValue) ? (long?)rawMid.Value : null,
                    InputTokens = FieldVarint(fields, 2) ?? 0UL,
                    TotalOutputTokens = FieldVarint(fields, 3) ?? 0UL,
                    CacheCreationTokens = FieldVarint(fields, 4) ?? 0UL,
                    CacheReadTokens = FieldVarint(fields, 5) ?? 0UL,
                    Provider = (rawProv.HasValue && rawProv.Value != 0) ? rawProv : null,
                    MessageId = FieldText(blob, fields, 7),
                    ReasoningTokens = FieldVarint(fields, 9) ?? 0UL,
                    VisibleOutputTokens = FieldVarint(fields, 10) ?? 0UL,
                    ResponseId = FieldText(blob, fields, 11),
                    ProviderAssignedMessageId = FieldText(blob, fields, 12),
                };
            }

            private static DateTime? ParseGenerationInfoTimestamp(byte[] blob, int off, int len)
            {
                var fields = DecodeFields(blob, off, len);
                int tsOff, tsLen;
                if (!TryFieldBytes(fields, 4, out tsOff, out tsLen))
                    return null;
                return ParseTimestampMessage(blob, tsOff, tsLen);
            }

            private static DateTime? ParseTimestampMessage(byte[] blob, int off, int len)
            {
                var fields = DecodeFields(blob, off, len);
                ulong? secRaw = FieldVarint(fields, 1);
                if (!secRaw.HasValue || secRaw.Value == 0 || secRaw.Value > long.MaxValue)
                    return null;

                long seconds = (long)secRaw.Value;
                if (seconds <= 0)
                    return null;

                ulong nanosRaw = FieldVarint(fields, 2) ?? 0UL;
                if (nanosRaw > 999_999_999UL)
                    nanosRaw = 999_999_999UL;

                long millis = seconds;
                if (millis > (long.MaxValue / 1000))
                    return null;
                millis = millis * 1000 + (long)(nanosRaw / 1_000_000UL);

                try
                {
                    return UnixEpochUtc.AddMilliseconds(millis);
                }
                catch
                {
                    return null;
                }
            }

            private static List<ProtoField> DecodeFields(byte[] blob, int offset, int length)
            {
                var fields = new List<ProtoField>();
                int pos = offset;
                int end = offset + length;
                if (pos < 0 || end > blob.Length || length < 0)
                    throw new InvalidDataException("protobuf slice out of bounds");

                while (pos < end)
                {
                    ulong tag = ReadVarint(blob, ref pos, end);
                    ulong numRaw = tag >> 3;
                    if (numRaw == 0 || numRaw > uint.MaxValue)
                        throw new InvalidDataException("invalid protobuf field number");
                    uint number = (uint)numRaw;
                    ulong wire = tag & 7;

                    switch (wire)
                    {
                        case 0:
                            ulong val = ReadVarint(blob, ref pos, end);
                            fields.Add(new ProtoField { Number = number, Kind = WireType.Varint, Varint = val });
                            break;
                        case 1:
                            if (end - pos < 8)
                                throw new InvalidDataException("truncated protobuf fixed64");
                            fields.Add(new ProtoField { Number = number, Kind = WireType.Fixed64, Offset = pos, Length = 8 });
                            pos += 8;
                            break;
                        case 2:
                            ulong lenRaw = ReadVarint(blob, ref pos, end);
                            if (lenRaw > (ulong)(end - pos))
                                throw new InvalidDataException("truncated protobuf length-delimited field");
                            int fieldLen = (int)lenRaw;
                            fields.Add(new ProtoField { Number = number, Kind = WireType.Bytes, Offset = pos, Length = fieldLen });
                            pos += fieldLen;
                            break;
                        case 5:
                            if (end - pos < 4)
                                throw new InvalidDataException("truncated protobuf fixed32");
                            fields.Add(new ProtoField { Number = number, Kind = WireType.Fixed32, Offset = pos, Length = 4 });
                            pos += 4;
                            break;
                        default:
                            throw new InvalidDataException("unsupported protobuf wire type " + wire);
                    }
                }
                return fields;
            }

            private static ulong ReadVarint(byte[] blob, ref int pos, int end)
            {
                ulong value;
                if (!TryReadVarint(blob, ref pos, end, out value))
                    throw new InvalidDataException("invalid or truncated protobuf varint");
                return value;
            }

            private static bool TryReadVarint(byte[] blob, ref int pos, int end, out ulong value)
            {
                value = 0;
                for (int i = 0; i < 10; i++)
                {
                    if (pos >= end)
                        return false;
                    byte b = blob[pos++];
                    int shift = i * 7;
                    ulong payload = (ulong)(b & 0x7F);
                    if (shift == 63 && payload > 1)
                        return false;
                    value |= payload << shift;
                    if ((b & 0x80) == 0)
                        return true;
                }
                return false;
            }

            private static ulong? FieldVarint(List<ProtoField> fields, uint number)
            {
                for (int i = fields.Count - 1; i >= 0; i--)
                {
                    if (fields[i].Number == number && fields[i].Kind == WireType.Varint)
                        return fields[i].Varint;
                }
                return null;
            }

            private static bool TryFieldBytes(List<ProtoField> fields, uint number, out int offset, out int length)
            {
                for (int i = 0; i < fields.Count; i++)
                {
                    if (fields[i].Number == number && fields[i].Kind == WireType.Bytes)
                    {
                        offset = fields[i].Offset;
                        length = fields[i].Length;
                        return true;
                    }
                }
                offset = 0;
                length = 0;
                return false;
            }

            private static string FieldText(byte[] blob, List<ProtoField> fields, uint number)
            {
                for (int i = fields.Count - 1; i >= 0; i--)
                {
                    if (fields[i].Number == number && fields[i].Kind == WireType.Bytes)
                    {
                        try
                        {
                            string s = Encoding.UTF8.GetString(blob, fields[i].Offset, fields[i].Length);
                            return string.IsNullOrWhiteSpace(s) ? null : s;
                        }
                        catch
                        {
                            return null;
                        }
                    }
                }
                return null;
            }
        }
    }
}
