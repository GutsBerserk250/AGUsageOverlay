using System;
using System.Collections.Generic;
using System.IO;

namespace AgUsage.Core
{
    /// <summary>
    /// Thread-safe incremental scanner over local Antigravity SQLite conversation DBs.
    /// Caches parsed events per file keyed by (size, mtime) of both .db and .db-wal,
    /// retains only events from the last 35 days, and deduplicates across files by DedupKey.
    /// </summary>
    public sealed class TokenScanner
    {
        private const int RetentionDays = 35;

        private sealed class CacheEntry
        {
            public long DbSize;
            public DateTime DbMtimeUtc;
            public bool HasWal;
            public long WalSize;
            public DateTime WalMtimeUtc;
            public ulong WalSig;
            public List<TokenUsageEvent> Events;
        }

        private readonly object _lock = new object();
        private readonly Dictionary<string, CacheEntry> _cache;
        private readonly string _homeDirOverride;

        public TokenScanner()
            : this(null)
        {
        }

        public TokenScanner(string homeDirOverride)
        {
            _homeDirOverride = homeDirOverride;
            var comparer = Path.DirectorySeparatorChar == '\\'
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            _cache = new Dictionary<string, CacheEntry>(comparer);
        }

        public sealed class SessionQuickStats
        {
            public long TotalTokens;
            public string LatestModel = "";
            public DateTime LatestTimestampUtc;
        }

        public int CacheCount
        {
            get
            {
                lock (_lock)
                    return _cache.Count;
            }
        }

        public int LastReadCount { get; private set; }

        public Dictionary<string, SessionQuickStats> GetSessionStats()
        {
            var result = new Dictionary<string, SessionQuickStats>(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
            {
                foreach (var entry in _cache.Values)
                {
                    if (entry.Events == null) continue;
                    for (int i = 0; i < entry.Events.Count; i++)
                    {
                        var ev = entry.Events[i];
                        if (string.IsNullOrEmpty(ev.SessionId)) continue;
                        SessionQuickStats st;
                        if (!result.TryGetValue(ev.SessionId, out st))
                        {
                            st = new SessionQuickStats();
                            result[ev.SessionId] = st;
                        }
                        st.TotalTokens += ev.TotalTokens;
                        if (ev.TimestampUtc >= st.LatestTimestampUtc)
                        {
                            st.LatestTimestampUtc = ev.TimestampUtc;
                            if (!string.IsNullOrEmpty(ev.Model))
                                st.LatestModel = ev.Model;
                        }
                    }
                }
            }
            return result;
        }

        public TokenReport Scan(DateTime windowStartUtc, DateTime nowUtc, WeekMode mode, IEnumerable<string> extraRoots)
        {
            DateTime startUtc = WeekWindow.EnsureUtc(windowStartUtc);
            DateTime endUtc = WeekWindow.EnsureUtc(nowUtc);
            DateTime retentionCutoff = endUtc.AddDays(-RetentionDays);

            List<HistoryDb> dbs = _homeDirOverride != null
                ? HistoryLocator.FindDatabases(_homeDirOverride, extraRoots)
                : HistoryLocator.FindDatabases(extraRoots);

            var pathComparer = Path.DirectorySeparatorChar == '\\'
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            var presentPaths = new HashSet<string>(pathComparer);

            var report = new TokenReport
            {
                WindowStartUtc = startUtc,
                WindowEndUtc = endUtc,
                Mode = mode,
                DatabasesFound = dbs.Count,
                ScannedUtc = DateTime.UtcNow,
                FamilyTotals = new Dictionary<ModelFamily, long>
                {
                    { ModelFamily.Gemini, 0 },
                    { ModelFamily.Claude, 0 },
                    { ModelFamily.Gpt, 0 },
                    { ModelFamily.Other, 0 },
                },
            };

            if (dbs.Count == 0)
            {
                lock (_lock)
                {
                    _cache.Clear();
                }
                LastReadCount = 0;
                report.Error = "No se encontró historial local de Antigravity.";
                return report;
            }

            int readsThisScan = 0;
            var allEvents = new List<TokenUsageEvent>();

            lock (_lock)
            {
                for (int i = 0; i < dbs.Count; i++)
                {
                    HistoryDb db = dbs[i];
                    presentPaths.Add(db.Path);

                    long dbSize, walSize;
                    DateTime dbMtime, walMtime;
                    bool hasWal;
                    ulong walSig;
                    if (!TryStatDb(db.Path, out dbSize, out dbMtime, out hasWal, out walSize, out walMtime, out walSig))
                    {
                        report.DatabasesFailed++;
                        _cache.Remove(db.Path);
                        continue;
                    }

                    CacheEntry cached;
                    if (_cache.TryGetValue(db.Path, out cached) &&
                        cached.DbSize == dbSize &&
                        cached.DbMtimeUtc == dbMtime &&
                        cached.HasWal == hasWal &&
                        cached.WalSize == walSize &&
                        cached.WalMtimeUtc == walMtime &&
                        cached.WalSig == walSig)
                    {
                        AppendEvents(allEvents, cached.Events, retentionCutoff);
                        continue;
                    }

                    try
                    {
                        readsThisScan++;
                        List<TokenUsageEvent> parsed = ConversationDbReader.Read(db);
                        var retained = new List<TokenUsageEvent>(parsed.Count);
                        for (int j = 0; j < parsed.Count; j++)
                        {
                            if (parsed[j].TimestampUtc >= retentionCutoff)
                                retained.Add(parsed[j]);
                        }

                        _cache[db.Path] = new CacheEntry
                        {
                            DbSize = dbSize,
                            DbMtimeUtc = dbMtime,
                            HasWal = hasWal,
                            WalSize = walSize,
                            WalMtimeUtc = walMtime,
                            WalSig = walSig,
                            Events = retained,
                        };
                        AppendEvents(allEvents, retained, retentionCutoff);
                    }
                    catch
                    {
                        report.DatabasesFailed++;
                        _cache.Remove(db.Path);
                    }
                }

                // Prune removed files from cache
                List<string> staleKeys = null;
                foreach (var key in _cache.Keys)
                {
                    if (!presentPaths.Contains(key))
                    {
                        if (staleKeys == null)
                            staleKeys = new List<string>();
                        staleKeys.Add(key);
                    }
                }
                if (staleKeys != null)
                {
                    for (int i = 0; i < staleKeys.Count; i++)
                        _cache.Remove(staleKeys[i]);
                }
            }

            LastReadCount = readsThisScan;

            // Cross-file deduplication by DedupKey (merging max per field)
            var deduped = DeduplicateAcrossFiles(allEvents);

            // Compute local midnight for TodayTokens
            DateTime localNow = endUtc.ToLocalTime();
            DateTime localMidnightUtc = DateTime.SpecifyKind(localNow.Date, DateTimeKind.Local).ToUniversalTime();
            DateTime lastHourStartUtc = endUtc.AddHours(-1);
            DateTime upperBoundUtc = endUtc.AddMinutes(1);

            var modelsByName = new Dictionary<string, ModelTokenTotals>(StringComparer.OrdinalIgnoreCase);
            var sessions = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < deduped.Count; i++)
            {
                var ev = deduped[i];
                if (ev.TimestampUtc > upperBoundUtc)
                    continue;

                long evTotal = ev.TotalTokens;

                if (ev.TimestampUtc >= localMidnightUtc)
                    report.TodayTokens += evTotal;

                if (ev.TimestampUtc >= lastHourStartUtc)
                    report.LastHourTokens += evTotal;

                if (ev.TimestampUtc < startUtc)
                    continue;

                report.TotalTokens += evTotal;
                report.Requests++;
                if (!string.IsNullOrEmpty(ev.SessionId))
                    sessions.Add(ev.SessionId);

                string rawModel = string.IsNullOrEmpty(ev.Model) ? ModelNames.DefaultModel : ev.Model;
                string modelKey = ModelNames.Normalize(rawModel, null);
                string displayName = ModelNames.UnifiedDisplay(rawModel);
                ModelTokenTotals totals;
                if (!modelsByName.TryGetValue(displayName, out totals))
                {
                    ModelFamily fam = ModelNames.FamilyOf(modelKey);
                    totals = new ModelTokenTotals
                    {
                        Model = modelKey,
                        DisplayName = displayName,
                        Family = fam,
                        LastUsedUtc = ev.TimestampUtc,
                    };
                    modelsByName[displayName] = totals;
                }

                totals.InputTokens += ev.InputTokens;
                totals.OutputTokens += ev.OutputTokens;
                totals.ReasoningTokens += ev.ReasoningTokens;
                totals.CacheReadTokens += ev.CacheReadTokens;
                totals.CacheCreationTokens += ev.CacheCreationTokens;
                totals.Requests++;
                if (ev.TimestampUtc > totals.LastUsedUtc)
                    totals.LastUsedUtc = ev.TimestampUtc;

                long prevFam;
                report.FamilyTotals.TryGetValue(totals.Family, out prevFam);
                report.FamilyTotals[totals.Family] = prevFam + evTotal;
            }

            report.Sessions = sessions.Count;
            report.Models.AddRange(modelsByName.Values);
            report.Models.Sort((a, b) =>
            {
                int cmp = b.TotalTokens.CompareTo(a.TotalTokens);
                if (cmp != 0) return cmp;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });

            if (report.DatabasesFailed == report.DatabasesFound && report.DatabasesFound > 0)
            {
                report.Error = "No se pudieron leer las bases de datos de historial.";
            }

            return report;
        }

        private static bool TryStatDb(
            string path,
            out long dbSize,
            out DateTime dbMtimeUtc,
            out bool hasWal,
            out long walSize,
            out DateTime walMtimeUtc,
            out ulong walSig)
        {
            dbSize = 0;
            dbMtimeUtc = DateTime.MinValue;
            hasWal = false;
            walSize = 0;
            walMtimeUtc = DateTime.MinValue;
            walSig = 0;

            try
            {
                var dbInfo = new FileInfo(path);
                if (!dbInfo.Exists)
                    return false;
                dbSize = dbInfo.Length;
                dbMtimeUtc = dbInfo.LastWriteTimeUtc;

                string walPath = path + "-wal";
                var walInfo = new FileInfo(walPath);
                if (walInfo.Exists)
                {
                    hasWal = true;
                    walSize = walInfo.Length;
                    walMtimeUtc = walInfo.LastWriteTimeUtc;
                    walSig = ComputeWalSignature(walPath);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Fast FNV-1a 64-bit signature over the SQLite WAL length, header (salt-1/salt-2),
        /// intermediate frame samples, and tail bytes. Catches in-place WAL writes on Windows NTFS
        /// even when FileInfo.Length/LastWriteTimeUtc lag or only middle frames change.
        /// </summary>
        internal static ulong ComputeWalSignature(string walPath)
        {
            try
            {
                using (var fs = new FileStream(walPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    if (len <= 0) return 0;

                    ulong hash = 14695981039346656037UL;
                    hash = FnvMixUInt64(hash, (ulong)len);

                    // Small WALs (<= 8 KB, e.g. 1-2 frames): hash every byte in microseconds.
                    if (len <= 8192)
                    {
                        byte[] allBuf = new byte[(int)Math.Min(4096, len)];
                        int r;
                        while ((r = fs.Read(allBuf, 0, allBuf.Length)) > 0)
                        {
                            hash = FnvMixBytes(hash, allBuf, r);
                        }
                        return hash;
                    }

                    const int SampleSize = 64;
                    const int MaxMiddleSamples = 5;
                    byte[] buf = new byte[SampleSize];

                    // Header (includes WAL salt-1/salt-2) and start of file.
                    int rHead = ReadAtMost(fs, buf, SampleSize);
                    hash = FnvMixBytes(hash, buf, rHead);

                    long tailPos = len - SampleSize;
                    long middleSpan = tailPos - SampleSize;
                    if (middleSpan > 0)
                    {
                        long lastEnd = SampleSize;
                        for (int s = 1; s <= MaxMiddleSamples; s++)
                        {
                            long pos = SampleSize + (middleSpan * s) / (MaxMiddleSamples + 1);
                            if (pos < lastEnd)
                                pos = lastEnd;
                            if (pos >= tailPos)
                                break;
                            int toRead = (int)Math.Min(SampleSize, tailPos - pos);
                            if (toRead <= 0)
                                break;
                            fs.Seek(pos, SeekOrigin.Begin);
                            int rMid = ReadAtMost(fs, buf, toRead);
                            if (rMid > 0)
                            {
                                hash = FnvMixUInt64(hash, (ulong)pos);
                                hash = FnvMixBytes(hash, buf, rMid);
                                lastEnd = pos + rMid;
                            }
                        }
                    }

                    // Tail bytes.
                    fs.Seek(tailPos, SeekOrigin.Begin);
                    int rTail = ReadAtMost(fs, buf, SampleSize);
                    hash = FnvMixBytes(hash, buf, rTail);

                    return hash;
                }
            }
            catch
            {
                return 0;
            }
        }

        private static int ReadAtMost(FileStream fs, byte[] buffer, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = fs.Read(buffer, total, count - total);
                if (read <= 0)
                    break;
                total += read;
            }
            return total;
        }

        private static ulong FnvMixUInt64(ulong hash, ulong value)
        {
            hash ^= value;
            hash *= 1099511628211UL;
            return hash;
        }

        private static ulong FnvMixBytes(ulong hash, byte[] data, int count)
        {
            for (int i = 0; i < count; i++)
            {
                hash ^= data[i];
                hash *= 1099511628211UL;
            }
            return hash;
        }

        private static void AppendEvents(List<TokenUsageEvent> target, List<TokenUsageEvent> source, DateTime cutoff)
        {
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i].TimestampUtc >= cutoff)
                    target.Add(source[i]);
            }
        }

        private static List<TokenUsageEvent> DeduplicateAcrossFiles(List<TokenUsageEvent> events)
        {
            var result = new List<TokenUsageEvent>(events.Count);
            var byKey = new Dictionary<string, TokenUsageEvent>(StringComparer.Ordinal);

            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                if (string.IsNullOrEmpty(ev.DedupKey))
                {
                    result.Add(ev);
                    continue;
                }

                TokenUsageEvent existing;
                if (!byKey.TryGetValue(ev.DedupKey, out existing))
                {
                    var clone = new TokenUsageEvent
                    {
                        TimestampUtc = ev.TimestampUtc,
                        SessionId = ev.SessionId,
                        Model = ev.Model,
                        Client = ev.Client,
                        InputTokens = ev.InputTokens,
                        OutputTokens = ev.OutputTokens,
                        ReasoningTokens = ev.ReasoningTokens,
                        CacheReadTokens = ev.CacheReadTokens,
                        CacheCreationTokens = ev.CacheCreationTokens,
                        DedupKey = ev.DedupKey,
                    };
                    byKey[ev.DedupKey] = clone;
                    result.Add(clone);
                }
                else
                {
                    existing.InputTokens = Math.Max(existing.InputTokens, ev.InputTokens);
                    existing.OutputTokens = Math.Max(existing.OutputTokens, ev.OutputTokens);
                    existing.ReasoningTokens = Math.Max(existing.ReasoningTokens, ev.ReasoningTokens);
                    existing.CacheReadTokens = Math.Max(existing.CacheReadTokens, ev.CacheReadTokens);
                    existing.CacheCreationTokens = Math.Max(existing.CacheCreationTokens, ev.CacheCreationTokens);
                    if (ev.TimestampUtc < existing.TimestampUtc)
                        existing.TimestampUtc = ev.TimestampUtc;
                    if (ModelNames.ModelResolution(ev.Model) > ModelNames.ModelResolution(existing.Model))
                        existing.Model = ev.Model;
                }
            }

            return result;
        }
    }
}
