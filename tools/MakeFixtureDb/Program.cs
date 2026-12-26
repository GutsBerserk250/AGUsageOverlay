using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MakeFixtureDb
{
    internal static class Program
    {
        private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static int Main(string[] args)
        {
            if (args.Length < 1 || string.IsNullOrWhiteSpace(args[0]))
            {
                Console.Error.WriteLine("Usage: MakeFixtureDb <outdir>");
                return 1;
            }

            string outDir = Path.GetFullPath(args[0]);
            string convDir = Path.Combine(outDir, ".gemini", "antigravity", "conversations");
            Directory.CreateDirectory(convDir);

            DateTime now = DateTime.UtcNow;

            // Session 1: Gemini 3.7 Flash (High) + Claude Opus 5.5 across days 0..2
            WriteSession(Path.Combine(convDir, "session-refactor-engine.db"), new[]
            {
                MakeGen(1, "model_placeholder_m298", 1298, now.AddMinutes(-22), 18400, 3200, 1900, 42000, 1200, "resp-101"),
                MakeGen(2, "model_placeholder_m298", 1298, now.AddHours(-3), 24100, 4100, 2600, 68000, 0, "resp-102"),
                MakeGen(3, "model_placeholder_m402", 1402, now.AddDays(-1).AddHours(-2), 15200, 2800, 3100, 35000, 4500, "resp-103"),
                MakeGen(4, "model_placeholder_m298", 1298, now.AddDays(-2).AddHours(-4), 31000, 5400, 2100, 91000, 0, "resp-104"),
            });

            // Session 2: Gemini Neon + GPT-OSS 120B across days 2..5
            WriteSession(Path.Combine(convDir, "session-ui-design.db"), new[]
            {
                MakeGen(1, "gemini-neon", 0, now.AddMinutes(-45), 14000, 2500, 1400, 28000, 800, "resp-201"),
                MakeGen(2, "model_openai_gpt_oss_120b_medium", 342, now.AddDays(-3).AddHours(-1), 9800, 1600, 900, 19000, 0, "resp-202"),
                MakeGen(3, "gemini-neon", 0, now.AddDays(-4).AddHours(-5), 22000, 4900, 3200, 52000, 0, "resp-203"),
                MakeGen(4, "model_placeholder_m402", 1402, now.AddDays(-5).AddHours(-2), 18500, 3900, 4200, 41000, 3200, "resp-204"),
            });

            // Session 3: Heavy Gemini 3.7 Flash (High) + GPT-OSS 120B over days 0..6
            WriteSession(Path.Combine(convDir, "session-tests-qa.db"), new[]
            {
                MakeGen(1, "Gemini 3.7 Flash (High)", 0, now.AddMinutes(-10), 12500, 2100, 800, 31000, 0, "resp-301"),
                MakeGen(2, "model_openai_gpt_oss_120b_medium", 342, now.AddDays(-1).AddHours(-6), 11200, 1950, 1100, 15000, 0, "resp-302"),
                MakeGen(3, "model_placeholder_m298", 1298, now.AddDays(-5).AddHours(-12), 27800, 6200, 3400, 74000, 2100, "resp-303"),
            });

            Console.WriteLine("Created fixture DBs in " + convDir);
            return 0;
        }

        private sealed class GenSpec
        {
            public long Idx;
            public byte[] Blob;
        }

        private static GenSpec MakeGen(
            long idx,
            string modelLabel,
            long modelId,
            DateTime tsUtc,
            ulong input,
            ulong visibleOut,
            ulong reasoning,
            ulong cacheRead,
            ulong cacheCreate,
            string responseId)
        {
            long unixSec = (long)(tsUtc - UnixEpoch).TotalSeconds;
            int nanos = tsUtc.Millisecond * 1_000_000;

            var usage = new ProtoWriter();
            if (modelId > 0) usage.WriteVarint(1, (ulong)modelId);
            usage.WriteVarint(2, input);
            usage.WriteVarint(3, visibleOut + reasoning);
            if (cacheCreate > 0) usage.WriteVarint(4, cacheCreate);
            if (cacheRead > 0) usage.WriteVarint(5, cacheRead);
            if (reasoning > 0) usage.WriteVarint(9, reasoning);
            usage.WriteVarint(10, visibleOut);
            if (!string.IsNullOrEmpty(responseId)) usage.WriteString(11, responseId);

            var ts = new ProtoWriter();
            ts.WriteVarint(1, (ulong)unixSec);
            ts.WriteVarint(2, (ulong)nanos);

            var genInfo = new ProtoWriter();
            genInfo.WriteMessage(4, ts.ToArray());

            var chatModel = new ProtoWriter();
            if (modelId > 0) chatModel.WriteVarint(3, (ulong)modelId);
            chatModel.WriteMessage(4, usage.ToArray());
            chatModel.WriteMessage(9, genInfo.ToArray());
            if (!string.IsNullOrEmpty(modelLabel)) chatModel.WriteString(19, modelLabel);

            var root = new ProtoWriter();
            root.WriteMessage(1, chatModel.ToArray());
            root.WriteVarint(2, (ulong)idx);

            return new GenSpec { Idx = idx, Blob = root.ToArray() };
        }

        private static void WriteSession(string dbPath, GenSpec[] rows)
        {
            if (File.Exists(dbPath))
                File.Delete(dbPath);

            using (var db = SqliteWriter.Open(dbPath))
            {
                db.Exec("CREATE TABLE gen_metadata (idx INTEGER PRIMARY KEY, data BLOB NOT NULL);");
                foreach (var r in rows)
                    db.InsertGen(r.Idx, r.Blob);
            }
        }

        private sealed class ProtoWriter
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

        private sealed class SqliteWriter : IDisposable
        {
            private const string Lib = "libsqlite3.so.0";
            private const int SQLITE_OK = 0;
            private const int SQLITE_DONE = 101;
            private static readonly IntPtr SQLITE_TRANSIENT = new IntPtr(-1);

            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close_v2(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr stmt, out IntPtr tail);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_int64(IntPtr stmt, int idx, long val);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_blob(IntPtr stmt, int idx, byte[] val, int n, IntPtr dtor);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr stmt);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr stmt);

            private IntPtr _db;

            public static SqliteWriter Open(string path)
            {
                // SQLITE_OPEN_READWRITE (2) | SQLITE_OPEN_CREATE (4)
                byte[] pathBytes = Encoding.UTF8.GetBytes(path + "\0");
                IntPtr db;
                int rc = sqlite3_open_v2(pathBytes, out db, 2 | 4, IntPtr.Zero);
                if (rc != SQLITE_OK)
                    throw new InvalidOperationException("sqlite3_open_v2 failed: " + rc);
                return new SqliteWriter { _db = db };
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
                byte[] sql = Encoding.UTF8.GetBytes("INSERT INTO gen_metadata (idx, data) VALUES (?, ?);\0");
                IntPtr stmt, tail;
                if (sqlite3_prepare_v2(_db, sql, sql.Length, out stmt, out tail) != SQLITE_OK)
                    throw new InvalidOperationException("sqlite3_prepare_v2 failed");
                try
                {
                    sqlite3_bind_int64(stmt, 1, idx);
                    sqlite3_bind_blob(stmt, 2, blob, blob.Length, SQLITE_TRANSIENT);
                    int rc = sqlite3_step(stmt);
                    if (rc != SQLITE_DONE)
                        throw new InvalidOperationException("sqlite3_step failed: " + rc);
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
    }
}
