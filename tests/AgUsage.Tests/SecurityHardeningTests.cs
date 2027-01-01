using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    public class SecurityHardeningTests
    {
        private sealed class FakeApi : NativeSqlite.IApi
        {
            public int ColumnTypeValue { get; set; }
            public int ColumnBytesValue { get; set; }
            public IntPtr ColumnBlobPtr { get; set; }
            public IntPtr ColumnTextPtr { get; set; }

            public int OpenV2(byte[] filenameUtf8, out IntPtr db, int flags, IntPtr zVfs) { db = IntPtr.Zero; return NativeSqlite.SQLITE_OK; }
            public int CloseV2(IntPtr db) => NativeSqlite.SQLITE_OK;
            public int BusyTimeout(IntPtr db, int ms) => NativeSqlite.SQLITE_OK;
            public int Exec(IntPtr db, byte[] sqlUtf8, IntPtr callback, IntPtr arg, out IntPtr errMsg) { errMsg = IntPtr.Zero; return NativeSqlite.SQLITE_OK; }
            public int PrepareV2(IntPtr db, byte[] sqlUtf8, int nByte, out IntPtr stmt, out IntPtr tail) { stmt = IntPtr.Zero; tail = IntPtr.Zero; return NativeSqlite.SQLITE_OK; }
            public int Step(IntPtr stmt) => NativeSqlite.SQLITE_DONE;
            public int Finalize(IntPtr stmt) => NativeSqlite.SQLITE_OK;
            public long ColumnInt64(IntPtr stmt, int col) => 0;
            public IntPtr ColumnBlob(IntPtr stmt, int col) => ColumnBlobPtr;
            public int ColumnBytes(IntPtr stmt, int col) => ColumnBytesValue;
            public IntPtr ColumnText(IntPtr stmt, int col) => ColumnTextPtr;
            public int ColumnType(IntPtr stmt, int col) => ColumnTypeValue;
            public IntPtr Errmsg(IntPtr db) => IntPtr.Zero;
            public int Errcode(IntPtr db) => NativeSqlite.SQLITE_OK;
            public void Free(IntPtr ptr) { }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(NativeSqlite.SqliteStatement.MaxCellBytes + 1)]
        [InlineData(int.MaxValue)]
        public void NativeSqlite_GetBlob_RejectsInvalidAndOversizedLengths(int len)
        {
            var api = new FakeApi
            {
                ColumnTypeValue = 4, // SQLITE_BLOB
                ColumnBlobPtr = new IntPtr(0x1234),
                ColumnBytesValue = len,
            };
            using (var stmt = new NativeSqlite.SqliteStatement(api, null, IntPtr.Zero))
            {
                byte[] result = stmt.GetBlob(0);
                Assert.NotNull(result);
                Assert.Empty(result);
            }
        }

        [Fact]
        public void NativeSqlite_GetBlob_NullAndValidBytes()
        {
            var api = new FakeApi
            {
                ColumnTypeValue = NativeSqlite.SQLITE_NULL,
                ColumnBlobPtr = new IntPtr(0x1234),
                ColumnBytesValue = 16,
            };
            using (var stmt = new NativeSqlite.SqliteStatement(api, null, IntPtr.Zero))
            {
                byte[] nullResult = stmt.GetBlob(0);
                Assert.NotNull(nullResult);
                Assert.Empty(nullResult);
            }

            byte[] expected = new byte[] { 1, 2, 3, 4 };
            IntPtr unmanaged = Marshal.AllocHGlobal(expected.Length);
            try
            {
                Marshal.Copy(expected, 0, unmanaged, expected.Length);
                var validApi = new FakeApi
                {
                    ColumnTypeValue = 4,
                    ColumnBlobPtr = unmanaged,
                    ColumnBytesValue = expected.Length,
                };
                using (var stmt = new NativeSqlite.SqliteStatement(validApi, null, IntPtr.Zero))
                {
                    Assert.Equal(expected, stmt.GetBlob(0));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(unmanaged);
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(NativeSqlite.SqliteStatement.MaxCellBytes + 1)]
        [InlineData(int.MaxValue)]
        public void NativeSqlite_GetText_RejectsInvalidAndOversizedLengths(int len)
        {
            var api = new FakeApi
            {
                ColumnTypeValue = 3, // SQLITE_TEXT
                ColumnTextPtr = new IntPtr(0x1234),
                ColumnBytesValue = len,
            };
            using (var stmt = new NativeSqlite.SqliteStatement(api, null, IntPtr.Zero))
            {
                Assert.Equal(string.Empty, stmt.GetText(0));
            }
        }

        [Fact]
        public void NativeSqlite_GetText_NullAndValidText()
        {
            var api = new FakeApi
            {
                ColumnTypeValue = NativeSqlite.SQLITE_NULL,
                ColumnTextPtr = new IntPtr(0x1234),
                ColumnBytesValue = 16,
            };
            using (var stmt = new NativeSqlite.SqliteStatement(api, null, IntPtr.Zero))
            {
                Assert.Null(stmt.GetText(0));
            }

            byte[] utf8 = Encoding.UTF8.GetBytes("hello");
            IntPtr unmanaged = Marshal.AllocHGlobal(utf8.Length);
            try
            {
                Marshal.Copy(utf8, 0, unmanaged, utf8.Length);
                var validApi = new FakeApi
                {
                    ColumnTypeValue = 3,
                    ColumnTextPtr = unmanaged,
                    ColumnBytesValue = utf8.Length,
                };
                using (var stmt = new NativeSqlite.SqliteStatement(validApi, null, IntPtr.Zero))
                {
                    Assert.Equal("hello", stmt.GetText(0));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(unmanaged);
            }
        }

        [Fact]
        public void ConversationDbReader_TryCheckTotalCopySize_SumsDbWalShmAndRejectsOverflow()
        {
            using (var tmp = new TempDir())
            {
                string dbPath = Path.Combine(tmp.Path, "conv.db");
                File.WriteAllBytes(dbPath, new byte[400]);
                File.WriteAllBytes(dbPath + "-wal", new byte[400]);
                File.WriteAllBytes(dbPath + "-shm", new byte[300]);

                long total;
                Assert.True(ConversationDbReader.TryCheckTotalCopySize(dbPath, 1100, out total));
                Assert.Equal(1100, total);

                Assert.False(ConversationDbReader.TryCheckTotalCopySize(dbPath, 1099, out total));
            }

            using (var tmp = new TempDir())
            {
                string dbOnly = Path.Combine(tmp.Path, "only.db");
                File.WriteAllBytes(dbOnly, new byte[250]);

                long total;
                Assert.True(ConversationDbReader.TryCheckTotalCopySize(dbOnly, 250, out total));
                Assert.Equal(250, total);
                Assert.False(ConversationDbReader.TryCheckTotalCopySize(dbOnly, 249, out total));
            }
        }

        [Fact]
        public void ConversationDbReader_CleanupStaleTempDirs_DeletesOldPreservesRecentAndUnrelated()
        {
            using (var tmp = new TempDir())
            {
                string oldDb = Path.Combine(tmp.Path, "ag-usage-db-old1");
                string oldAgy = Path.Combine(tmp.Path, "ag-usage-agy-old2");
                string freshDb = Path.Combine(tmp.Path, "ag-usage-db-fresh");
                string freshAgy = Path.Combine(tmp.Path, "ag-usage-agy-fresh");
                string unrelatedOld = Path.Combine(tmp.Path, "unrelated-old");

                Directory.CreateDirectory(oldDb);
                Directory.CreateDirectory(oldAgy);
                Directory.CreateDirectory(freshDb);
                Directory.CreateDirectory(freshAgy);
                Directory.CreateDirectory(unrelatedOld);

                DateTime oldTime = DateTime.UtcNow.AddMinutes(-10);
                Directory.SetLastWriteTimeUtc(oldDb, oldTime);
                Directory.SetLastWriteTimeUtc(oldAgy, oldTime);
                Directory.SetLastWriteTimeUtc(unrelatedOld, oldTime);

                ConversationDbReader.CleanupStaleTempDirs(tmp.Path, TimeSpan.FromMinutes(2));

                Assert.False(Directory.Exists(oldDb));
                Assert.False(Directory.Exists(oldAgy));
                Assert.True(Directory.Exists(freshDb));
                Assert.True(Directory.Exists(freshAgy));
                Assert.True(Directory.Exists(unrelatedOld));
            }
        }

        [Fact]
        public async Task UsageEngine_StartAndDispose_AreIdempotent()
        {
            using (var tmp = new TempDir())
            {
                int fetchCount = 0;
                var settings = new AppSettings { QuotaRefreshSeconds = 60, RealtimePollSeconds = 2 };
                var engine = new UsageEngine(settings, tmp.Path, _ =>
                {
                    Interlocked.Increment(ref fetchCount);
                    return Task.FromResult(new QuotaSnapshot { Status = QuotaStatus.Ok, FetchedUtc = DateTime.UtcNow });
                });

                var startTasks = new Task[8];
                for (int i = 0; i < startTasks.Length; i++)
                    startTasks[i] = Task.Run(() => engine.Start());
                await Task.WhenAll(startTasks);

                await Task.Delay(150);
                Assert.Equal(1, Volatile.Read(ref fetchCount));

                var disposeTasks = new Task[8];
                for (int i = 0; i < disposeTasks.Length; i++)
                    disposeTasks[i] = Task.Run(() => engine.Dispose());
                await Task.WhenAll(disposeTasks);

                engine.Start();
                engine.ApplySettings(new AppSettings { QuotaRefreshSeconds = 30, RealtimePollSeconds = 5 });
                engine.Dispose();
            }
        }

        [Fact]
        public async Task UsageEngine_RebuildWatchersConcurrentWithDispose_DoesNotThrow()
        {
            var rebuildMethod = typeof(UsageEngine).GetMethod("RebuildWatchers", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(rebuildMethod);

            using (var tmp = new TempDir())
            {
                string extra1 = Path.Combine(tmp.Path, "extra1");
                string extra2 = Path.Combine(tmp.Path, "extra2");
                Directory.CreateDirectory(extra1);
                Directory.CreateDirectory(extra2);

                for (int iter = 0; iter < 15; iter++)
                {
                    var settings = new AppSettings { QuotaRefreshSeconds = 60, RealtimePollSeconds = 2 };
                    var engine = new UsageEngine(settings, tmp.Path, _ =>
                        Task.FromResult(new QuotaSnapshot { Status = QuotaStatus.Ok, FetchedUtc = DateTime.UtcNow }));
                    engine.Start();

                    var rebuildTask = Task.Run(() =>
                    {
                        for (int i = 0; i < 10; i++)
                        {
                            rebuildMethod.Invoke(engine, null);
                            engine.ApplySettings(new AppSettings
                            {
                                QuotaRefreshSeconds = 60,
                                RealtimePollSeconds = 2,
                                ExtraHistoryRoots = (i % 2 == 0)
                                    ? new System.Collections.Generic.List<string> { extra1 }
                                    : new System.Collections.Generic.List<string> { extra2 },
                            });
                        }
                    });

                    var disposeTask = Task.Run(() =>
                    {
                        Thread.Sleep(iter % 3);
                        engine.Dispose();
                    });

                    await Task.WhenAll(rebuildTask, disposeTask);
                }
            }
        }

        [Fact]
        public void SqliteTempCopyHelper_TryCopySqliteSet_UsesPrefixUnderBaseDirAndCleansUp()
        {
            using (var tmp = new TempDir())
            {
                string dbPath = Path.Combine(tmp.Path, "sample.db");
                byte[] payload = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
                File.WriteAllBytes(dbPath, payload);

                string tempDir = null;
                string copiedDbPath = null;
                try
                {
                    Assert.True(SqliteTempCopyHelper.TryCopySqliteSet(dbPath, "ag-act-", out tempDir, out copiedDbPath));
                    Assert.False(string.IsNullOrEmpty(tempDir));
                    Assert.False(string.IsNullOrEmpty(copiedDbPath));
                    Assert.True(Directory.Exists(tempDir));
                    Assert.True(File.Exists(copiedDbPath));
                    Assert.Equal(payload, File.ReadAllBytes(copiedDbPath));

                    string fullBase = Path.GetFullPath(SqliteTempCopyHelper.TempBaseDir)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;
                    string fullTempDir = Path.GetFullPath(tempDir);
                    StringComparison comparison = Path.DirectorySeparatorChar == '\\'
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal;

                    Assert.StartsWith(fullBase, fullTempDir, comparison);
                    Assert.StartsWith("ag-act-", Path.GetFileName(fullTempDir), StringComparison.Ordinal);
                }
                finally
                {
                    SqliteTempCopyHelper.CleanupTempDir(tempDir);
                }

                Assert.False(Directory.Exists(tempDir));
            }
        }

        [Fact]
        public void SqliteTempCopyHelper_TryCopySqliteSet_RejectsOversizedCombinedSet()
        {
            using (var tmp = new TempDir())
            {
                string dbPath = Path.Combine(tmp.Path, "oversized.db");
                File.WriteAllBytes(dbPath, new byte[400]);
                File.WriteAllBytes(dbPath + "-wal", new byte[400]);
                File.WriteAllBytes(dbPath + "-shm", new byte[300]);

                string tempDir;
                string copiedDbPath;
                bool ok = SqliteTempCopyHelper.TryCopySqliteSet(dbPath, "ag-act-", out tempDir, out copiedDbPath, maxBytes: 1099);

                Assert.False(ok);
                Assert.Null(tempDir);
                Assert.Null(copiedDbPath);
                Assert.False(tempDir != null && Directory.Exists(tempDir));
            }
        }

        [Fact]
        public void SqliteTempCopyHelper_CleanupStaleTempDirs_DeletesOldActAndIgnoresUnrelated()
        {
            using (var tmp = new TempDir())
            {
                string oldAct = Path.Combine(tmp.Path, "ag-act-old");
                string freshAct = Path.Combine(tmp.Path, "ag-act-fresh");
                string unrelatedOld = Path.Combine(tmp.Path, "unrelated-old");

                Directory.CreateDirectory(oldAct);
                Directory.CreateDirectory(freshAct);
                Directory.CreateDirectory(unrelatedOld);

                DateTime oldTime = DateTime.UtcNow.AddMinutes(-10);
                Directory.SetLastWriteTimeUtc(oldAct, oldTime);
                Directory.SetLastWriteTimeUtc(unrelatedOld, oldTime);

                SqliteTempCopyHelper.CleanupStaleTempDirs(tmp.Path, TimeSpan.FromMinutes(2));

                Assert.False(Directory.Exists(oldAct));
                Assert.True(Directory.Exists(freshAct));
                Assert.True(Directory.Exists(unrelatedOld));
            }
        }
    }
}
