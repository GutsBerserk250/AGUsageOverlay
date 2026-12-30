using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AgUsage.Tests
{
    internal sealed class ProtoWriter
    {
        private readonly MemoryStream _ms = new MemoryStream();

        public void WriteVarint(uint field, ulong value)
        {
            WriteRawVarint(((ulong)field << 3) | 0UL);
            WriteRawVarint(value);
        }

        public void WriteMessage(uint field, byte[] bytes)
        {
            WriteRawVarint(((ulong)field << 3) | 2UL);
            WriteRawVarint((ulong)bytes.Length);
            _ms.Write(bytes, 0, bytes.Length);
        }

        public void WriteString(uint field, string value)
        {
            WriteMessage(field, Encoding.UTF8.GetBytes(value));
        }

        public void WritePackedVarints(uint field, params ulong[] values)
        {
            using (var inner = new MemoryStream())
            {
                for (int i = 0; i < values.Length; i++)
                {
                    ulong v = values[i];
                    while (v >= 0x80)
                    {
                        inner.WriteByte((byte)((v & 0x7F) | 0x80));
                        v >>= 7;
                    }
                    inner.WriteByte((byte)v);
                }
                WriteMessage(field, inner.ToArray());
            }
        }

        public void WriteFixed64(uint field, ulong value)
        {
            WriteRawVarint(((ulong)field << 3) | 1UL);
            for (int i = 0; i < 8; i++)
                _ms.WriteByte((byte)((value >> (i * 8)) & 0xFF));
        }

        public void WriteFixed32(uint field, uint value)
        {
            WriteRawVarint(((ulong)field << 3) | 5UL);
            for (int i = 0; i < 4; i++)
                _ms.WriteByte((byte)((value >> (i * 8)) & 0xFF));
        }

        private void WriteRawVarint(ulong v)
        {
            while (v >= 0x80)
            {
                _ms.WriteByte((byte)((v & 0x7F) | 0x80));
                v >>= 7;
            }
            _ms.WriteByte((byte)v);
        }

        public byte[] ToArray() => _ms.ToArray();
    }

    internal static class ProtoFixtures
    {
        private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static byte[] Timestamp(DateTime utc)
        {
            long sec = (long)(utc - UnixEpoch).TotalSeconds;
            int nanos = utc.Millisecond * 1_000_000;
            var w = new ProtoWriter();
            w.WriteVarint(1, (ulong)sec);
            w.WriteVarint(2, (ulong)nanos);
            return w.ToArray();
        }

        public static byte[] ModelUsage(
            ulong modelId = 0,
            ulong input = 0,
            ulong totalOut = 0,
            ulong cacheCreate = 0,
            ulong cacheRead = 0,
            ulong provider = 0,
            string messageId = null,
            ulong reasoning = 0,
            ulong visibleOut = 0,
            string responseId = null,
            string providerMsgId = null)
        {
            var w = new ProtoWriter();
            if (modelId > 0) w.WriteVarint(1, modelId);
            if (input > 0) w.WriteVarint(2, input);
            if (totalOut > 0) w.WriteVarint(3, totalOut);
            if (cacheCreate > 0) w.WriteVarint(4, cacheCreate);
            if (cacheRead > 0) w.WriteVarint(5, cacheRead);
            if (provider > 0) w.WriteVarint(6, provider);
            if (!string.IsNullOrEmpty(messageId)) w.WriteString(7, messageId);
            if (reasoning > 0) w.WriteVarint(9, reasoning);
            if (visibleOut > 0) w.WriteVarint(10, visibleOut);
            if (!string.IsNullOrEmpty(responseId)) w.WriteString(11, responseId);
            if (!string.IsNullOrEmpty(providerMsgId)) w.WriteString(12, providerMsgId);
            return w.ToArray();
        }

        public static byte[] RetryInfo(byte[] usageBlob)
        {
            var w = new ProtoWriter();
            w.WriteMessage(2, usageBlob);
            return w.ToArray();
        }

        public static byte[] GeneratorBlob(
            ulong modelId = 0,
            string modelLabel = null,
            string altModelLabel = null,
            byte[] usageBlob = null,
            byte[][] retryBlobs = null,
            DateTime? timestampUtc = null,
            ulong[] stepIndices = null,
            bool packSteps = false)
        {
            var cm = new ProtoWriter();
            if (modelId > 0) cm.WriteVarint(3, modelId);
            if (usageBlob != null) cm.WriteMessage(4, usageBlob);
            if (timestampUtc.HasValue)
            {
                var gi = new ProtoWriter();
                gi.WriteMessage(4, Timestamp(timestampUtc.Value));
                cm.WriteMessage(9, gi.ToArray());
            }
            if (retryBlobs != null)
            {
                foreach (var r in retryBlobs)
                    cm.WriteMessage(17, RetryInfo(r));
            }
            if (!string.IsNullOrEmpty(modelLabel)) cm.WriteString(19, modelLabel);
            if (!string.IsNullOrEmpty(altModelLabel)) cm.WriteString(21, altModelLabel);

            var root = new ProtoWriter();
            root.WriteMessage(1, cm.ToArray());
            if (stepIndices != null && stepIndices.Length > 0)
            {
                if (packSteps)
                    root.WritePackedVarints(2, stepIndices);
                else
                {
                    foreach (var s in stepIndices)
                        root.WriteVarint(2, s);
                }
            }
            return root.ToArray();
        }

        public static byte[] StepBlob(
            byte[] usageBlob = null,
            byte[][] retryBlobs = null,
            ulong modelId = 0,
            string modelLabel = null,
            ulong provider = 0,
            DateTime? timestampUtc = null,
            bool useAltTimestampField = false)
        {
            var w = new ProtoWriter();
            if (timestampUtc.HasValue)
                w.WriteMessage(useAltTimestampField ? 1u : 8u, Timestamp(timestampUtc.Value));
            if (usageBlob != null)
                w.WriteMessage(9, usageBlob);
            if (modelId > 0 || !string.IsNullOrEmpty(modelLabel) || provider > 0)
            {
                var mi = new ProtoWriter();
                if (modelId > 0) mi.WriteVarint(1, modelId);
                if (provider > 0) mi.WriteVarint(7, provider);
                if (!string.IsNullOrEmpty(modelLabel)) mi.WriteString(12, modelLabel);
                w.WriteMessage(24, mi.ToArray());
            }
            if (retryBlobs != null)
            {
                foreach (var r in retryBlobs)
                    w.WriteMessage(28, RetryInfo(r));
            }
            return w.ToArray();
        }

        public static byte[] TrajectoryBlob(DateTime timestampUtc)
        {
            var w = new ProtoWriter();
            w.WriteMessage(2, Timestamp(timestampUtc));
            return w.ToArray();
        }
    }

    internal sealed class TestSqliteDb : IDisposable
    {
        private const string Lib = "libsqlite3.so.0";
        private const int SQLITE_OK = 0;
        private const int SQLITE_DONE = 101;
        private static readonly IntPtr SQLITE_TRANSIENT = new IntPtr(-1);

        static TestSqliteDb()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                NativeLibrary.SetDllImportResolver(typeof(TestSqliteDb).Assembly, (name, assembly, searchPath) =>
                {
                    if (name == Lib && NativeLibrary.TryLoad("winsqlite3.dll", assembly, searchPath, out IntPtr handle))
                        return handle;
                    return IntPtr.Zero;
                });
            }
        }

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close_v2(IntPtr db);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr stmt, out IntPtr tail);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_int64(IntPtr stmt, int idx, long val);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_blob(IntPtr stmt, int idx, byte[] val, int n, IntPtr dtor);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr stmt);

        private IntPtr _db;

        public string Path { get; private set; }

        public static TestSqliteDb Open(string path, bool createSchema = true, bool walMode = false)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            byte[] pathBytes = Encoding.UTF8.GetBytes(path + "\0");
            IntPtr db;
            int rc = sqlite3_open_v2(pathBytes, out db, 2 | 4, IntPtr.Zero);
            if (rc != SQLITE_OK)
                throw new InvalidOperationException("sqlite3_open_v2 failed: " + rc);
            var wrapper = new TestSqliteDb { _db = db, Path = path };
            if (walMode)
                wrapper.Exec("PRAGMA journal_mode=WAL;");
            if (createSchema)
            {
                wrapper.Exec("CREATE TABLE IF NOT EXISTS gen_metadata (idx INTEGER PRIMARY KEY, data BLOB NOT NULL);");
            }
            return wrapper;
        }

        public void Exec(string sql)
        {
            byte[] sqlBytes = Encoding.UTF8.GetBytes(sql + "\0");
            IntPtr err;
            int rc = sqlite3_exec(_db, sqlBytes, IntPtr.Zero, IntPtr.Zero, out err);
            if (rc != SQLITE_OK)
                throw new InvalidOperationException("sqlite3_exec failed: " + rc);
        }

        public void InsertGen(long idx, byte[] blob)
        {
            InsertIdxBlob("INSERT INTO gen_metadata (idx, data) VALUES (?, ?);", idx, blob);
        }

        public void EnsureStepsTable()
        {
            Exec("CREATE TABLE IF NOT EXISTS steps (idx INTEGER PRIMARY KEY, metadata BLOB);");
        }

        public void InsertStep(long idx, byte[] blob)
        {
            InsertIdxBlob("INSERT INTO steps (idx, metadata) VALUES (?, ?);", idx, blob);
        }

        public void EnsureTrajectoryTable()
        {
            Exec("CREATE TABLE IF NOT EXISTS trajectory_metadata_blob (data BLOB);");
        }

        public void InsertTrajectory(byte[] blob)
        {
            byte[] sql = Encoding.UTF8.GetBytes("INSERT INTO trajectory_metadata_blob (data) VALUES (?);\0");
            IntPtr stmt, tail;
            if (sqlite3_prepare_v2(_db, sql, sql.Length, out stmt, out tail) != SQLITE_OK)
                throw new InvalidOperationException("prepare failed");
            try
            {
                sqlite3_bind_blob(stmt, 1, blob, blob.Length, SQLITE_TRANSIENT);
                if (sqlite3_step(stmt) != SQLITE_DONE)
                    throw new InvalidOperationException("step failed");
            }
            finally
            {
                sqlite3_finalize(stmt);
            }
        }

        private void InsertIdxBlob(string query, long idx, byte[] blob)
        {
            byte[] sql = Encoding.UTF8.GetBytes(query + "\0");
            IntPtr stmt, tail;
            if (sqlite3_prepare_v2(_db, sql, sql.Length, out stmt, out tail) != SQLITE_OK)
                throw new InvalidOperationException("prepare failed");
            try
            {
                sqlite3_bind_int64(stmt, 1, idx);
                sqlite3_bind_blob(stmt, 2, blob, blob.Length, SQLITE_TRANSIENT);
                if (sqlite3_step(stmt) != SQLITE_DONE)
                    throw new InvalidOperationException("step failed");
            }
            finally
            {
                sqlite3_finalize(stmt);
            }
        }

        public void Dispose()
        {
            if (_db != IntPtr.Zero)
            {
                sqlite3_close_v2(_db);
                _db = IntPtr.Zero;
            }
        }
    }

    internal sealed class TempDir : IDisposable
    {
        public string Path { get; }

        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ag-usage-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, true);
            }
            catch { }
        }
    }
}
