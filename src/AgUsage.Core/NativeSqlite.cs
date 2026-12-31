using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AgUsage.Core
{
    internal sealed class SqliteException : Exception
    {
        public int ErrorCode { get; }

        public SqliteException(int errorCode, string message)
            : base(message)
        {
            ErrorCode = errorCode;
        }

        public bool IsBusyOrLockedOrCantOpen
        {
            get
            {
                int primary = ErrorCode & 0xFF;
                return primary == NativeSqlite.SQLITE_BUSY ||
                       primary == NativeSqlite.SQLITE_LOCKED ||
                       primary == NativeSqlite.SQLITE_READONLY ||
                       primary == NativeSqlite.SQLITE_IOERR ||
                       primary == NativeSqlite.SQLITE_CANTOPEN;
            }
        }
    }

    /// <summary>
    /// Minimal read-only P/Invoke wrapper for SQLite:
    /// Windows: winsqlite3 (fallback sqlite3); Linux: libsqlite3.so.0.
    /// </summary>
    internal static class NativeSqlite
    {
        public const int SQLITE_OK = 0;
        public const int SQLITE_BUSY = 5;
        public const int SQLITE_LOCKED = 6;
        public const int SQLITE_READONLY = 8;
        public const int SQLITE_IOERR = 10;
        public const int SQLITE_CANTOPEN = 14;
        public const int SQLITE_ROW = 100;
        public const int SQLITE_DONE = 101;
        public const int SQLITE_OPEN_READONLY = 1;
        public const int SQLITE_NULL = 5;

        private const int BusyTimeoutMs = 2000;

        internal interface IApi
        {
            int OpenV2(byte[] filenameUtf8, out IntPtr db, int flags, IntPtr zVfs);
            int CloseV2(IntPtr db);
            int BusyTimeout(IntPtr db, int ms);
            int Exec(IntPtr db, byte[] sqlUtf8, IntPtr callback, IntPtr arg, out IntPtr errMsg);
            int PrepareV2(IntPtr db, byte[] sqlUtf8, int nByte, out IntPtr stmt, out IntPtr tail);
            int Step(IntPtr stmt);
            int Finalize(IntPtr stmt);
            long ColumnInt64(IntPtr stmt, int col);
            IntPtr ColumnBlob(IntPtr stmt, int col);
            int ColumnBytes(IntPtr stmt, int col);
            IntPtr ColumnText(IntPtr stmt, int col);
            int ColumnType(IntPtr stmt, int col);
            IntPtr Errmsg(IntPtr db);
            int Errcode(IntPtr db);
            void Free(IntPtr ptr);
        }

        private static readonly object InitLock = new object();
        private static IApi _api;

        private static IApi Api
        {
            get
            {
                if (_api != null)
                    return _api;
                lock (InitLock)
                {
                    if (_api != null)
                        return _api;

                    if (Path.DirectorySeparatorChar == '/')
                    {
                        _api = new LinuxLibSqlite3Api();
                    }
                    else
                    {
                        try
                        {
                            WinSqlite3Native.sqlite3_libversion();
                            _api = new WinSqlite3Api();
                        }
                        catch (DllNotFoundException)
                        {
                            _api = new FallbackSqlite3Api();
                        }
                        catch (BadImageFormatException)
                        {
                            _api = new FallbackSqlite3Api();
                        }
                        catch (EntryPointNotFoundException)
                        {
                            _api = new WinSqlite3Api();
                        }
                    }

                    return _api;
                }
            }
        }

        public static SqliteConnection OpenReadOnly(string path)
        {
            if (string.IsNullOrEmpty(path))
                throw new SqliteException(SQLITE_CANTOPEN, "Database path is empty.");

            IApi api = Api;
            byte[] pathBytes = ToUtf8NullTerminated(path);
            IntPtr db;
            int rc = api.OpenV2(pathBytes, out db, SQLITE_OPEN_READONLY, IntPtr.Zero);
            if (rc != SQLITE_OK)
            {
                string msg = db != IntPtr.Zero ? PtrToUtf8String(api.Errmsg(db)) : "sqlite3_open_v2 failed";
                int code = db != IntPtr.Zero ? api.Errcode(db) : rc;
                if (db != IntPtr.Zero)
                {
                    try { api.CloseV2(db); } catch { }
                }
                throw new SqliteException(code != 0 ? code : rc, msg ?? ("SQLite error " + rc));
            }

            var conn = new SqliteConnection(api, db);
            try
            {
                conn.SetBusyTimeout(BusyTimeoutMs);
                conn.Exec("PRAGMA query_only=1;");
                return conn;
            }
            catch
            {
                conn.Dispose();
                throw;
            }
        }

        internal static byte[] ToUtf8NullTerminated(string s)
        {
            int byteCount = Encoding.UTF8.GetByteCount(s);
            byte[] bytes = new byte[byteCount + 1];
            Encoding.UTF8.GetBytes(s, 0, s.Length, bytes, 0);
            bytes[byteCount] = 0;
            return bytes;
        }

        internal static string PtrToUtf8String(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return null;
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0)
                len++;
            if (len == 0)
                return "";
            byte[] buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        internal sealed class SqliteConnection : IDisposable
        {
            private readonly IApi _api;
            private IntPtr _db;

            internal SqliteConnection(IApi api, IntPtr db)
            {
                _api = api;
                _db = db;
            }

            public void SetBusyTimeout(int ms)
            {
                int rc = _api.BusyTimeout(_db, ms);
                if (rc != SQLITE_OK)
                    throw CreateError(rc);
            }

            public void Exec(string sql)
            {
                byte[] sqlBytes = ToUtf8NullTerminated(sql);
                IntPtr errPtr;
                int rc = _api.Exec(_db, sqlBytes, IntPtr.Zero, IntPtr.Zero, out errPtr);
                if (errPtr != IntPtr.Zero)
                {
                    string err = PtrToUtf8String(errPtr);
                    _api.Free(errPtr);
                    if (rc != SQLITE_OK)
                        throw new SqliteException(rc, err ?? ("SQLite exec error " + rc));
                }
                if (rc != SQLITE_OK)
                    throw CreateError(rc);
            }

            public SqliteStatement Prepare(string sql)
            {
                byte[] sqlBytes = ToUtf8NullTerminated(sql);
                IntPtr stmt;
                IntPtr tail;
                int rc = _api.PrepareV2(_db, sqlBytes, sqlBytes.Length, out stmt, out tail);
                if (rc != SQLITE_OK)
                {
                    if (stmt != IntPtr.Zero)
                    {
                        try { _api.Finalize(stmt); } catch { }
                    }
                    throw CreateError(rc);
                }
                return new SqliteStatement(_api, this, stmt);
            }

            internal SqliteException CreateError(int fallbackCode)
            {
                int code = _db != IntPtr.Zero ? _api.Errcode(_db) : fallbackCode;
                string msg = _db != IntPtr.Zero ? PtrToUtf8String(_api.Errmsg(_db)) : null;
                return new SqliteException(code != 0 ? code : fallbackCode, msg ?? ("SQLite error " + fallbackCode));
            }

            public void Dispose()
            {
                IntPtr db = _db;
                if (db != IntPtr.Zero)
                {
                    _db = IntPtr.Zero;
                    try { _api.CloseV2(db); } catch { }
                }
            }
        }

        internal sealed class SqliteStatement : IDisposable
        {
            private readonly IApi _api;
            private readonly SqliteConnection _conn;
            private IntPtr _stmt;

            internal SqliteStatement(IApi api, SqliteConnection conn, IntPtr stmt)
            {
                _api = api;
                _conn = conn;
                _stmt = stmt;
            }

            public bool Step()
            {
                int rc = _api.Step(_stmt);
                if (rc == SQLITE_ROW)
                    return true;
                if (rc == SQLITE_DONE)
                    return false;
                throw _conn.CreateError(rc);
            }

            public bool IsNull(int col)
            {
                return _api.ColumnType(_stmt, col) == SQLITE_NULL;
            }

            public long GetInt64(int col)
            {
                return _api.ColumnInt64(_stmt, col);
            }

            internal const int MaxCellBytes = 4 * 1024 * 1024;

            public byte[] GetBlob(int col)
            {
                if (IsNull(col))
                    return Array.Empty<byte>();
                IntPtr ptr = _api.ColumnBlob(_stmt, col);
                if (ptr == IntPtr.Zero)
                    return Array.Empty<byte>();
                int len = _api.ColumnBytes(_stmt, col);
                if (len <= 0 || len > MaxCellBytes)
                    return Array.Empty<byte>();
                byte[] buf = new byte[len];
                Marshal.Copy(ptr, buf, 0, len);
                return buf;
            }

            public string GetText(int col)
            {
                if (IsNull(col))
                    return null;
                IntPtr ptr = _api.ColumnText(_stmt, col);
                if (ptr == IntPtr.Zero)
                    return null;
                int len = _api.ColumnBytes(_stmt, col);
                if (len <= 0 || len > MaxCellBytes)
                    return string.Empty;
                byte[] buf = new byte[len];
                Marshal.Copy(ptr, buf, 0, len);
                return Encoding.UTF8.GetString(buf);
            }

            public void Dispose()
            {
                IntPtr stmt = _stmt;
                if (stmt != IntPtr.Zero)
                {
                    _stmt = IntPtr.Zero;
                    try { _api.Finalize(stmt); } catch { }
                }
            }
        }

        // ---- Windows built-in winsqlite3.dll (StdCall on x86; unified on x64) ----
        private static class WinSqlite3Native
        {
            private const string Lib = "winsqlite3";
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern IntPtr sqlite3_libversion();
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr zVfs);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_close_v2(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_close(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_busy_timeout(IntPtr db, int ms);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, out IntPtr errMsg);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, out IntPtr tail);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_step(IntPtr stmt);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_finalize(IntPtr stmt);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern long sqlite3_column_int64(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_column_bytes(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_column_type(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern IntPtr sqlite3_errmsg(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_errcode(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern void sqlite3_free(IntPtr ptr);
        }

        private sealed class WinSqlite3Api : IApi
        {
            private static bool _useCloseFallback;
            public int OpenV2(byte[] f, out IntPtr db, int flags, IntPtr vfs) => WinSqlite3Native.sqlite3_open_v2(f, out db, flags, vfs);
            public int CloseV2(IntPtr db)
            {
                if (!_useCloseFallback)
                {
                    try { return WinSqlite3Native.sqlite3_close_v2(db); }
                    catch (EntryPointNotFoundException) { _useCloseFallback = true; }
                }
                return WinSqlite3Native.sqlite3_close(db);
            }
            public int BusyTimeout(IntPtr db, int ms) => WinSqlite3Native.sqlite3_busy_timeout(db, ms);
            public int Exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err) => WinSqlite3Native.sqlite3_exec(db, sql, cb, arg, out err);
            public int PrepareV2(IntPtr db, byte[] sql, int n, out IntPtr stmt, out IntPtr tail) => WinSqlite3Native.sqlite3_prepare_v2(db, sql, n, out stmt, out tail);
            public int Step(IntPtr stmt) => WinSqlite3Native.sqlite3_step(stmt);
            public int Finalize(IntPtr stmt) => WinSqlite3Native.sqlite3_finalize(stmt);
            public long ColumnInt64(IntPtr stmt, int col) => WinSqlite3Native.sqlite3_column_int64(stmt, col);
            public IntPtr ColumnBlob(IntPtr stmt, int col) => WinSqlite3Native.sqlite3_column_blob(stmt, col);
            public int ColumnBytes(IntPtr stmt, int col) => WinSqlite3Native.sqlite3_column_bytes(stmt, col);
            public IntPtr ColumnText(IntPtr stmt, int col) => WinSqlite3Native.sqlite3_column_text(stmt, col);
            public int ColumnType(IntPtr stmt, int col) => WinSqlite3Native.sqlite3_column_type(stmt, col);
            public IntPtr Errmsg(IntPtr db) => WinSqlite3Native.sqlite3_errmsg(db);
            public int Errcode(IntPtr db) => WinSqlite3Native.sqlite3_errcode(db);
            public void Free(IntPtr ptr) => WinSqlite3Native.sqlite3_free(ptr);
        }

        // ---- Windows fallback sqlite3.dll ----
        private static class FallbackSqlite3Native
        {
            private const string Lib = "sqlite3";
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr zVfs);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_close_v2(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_close(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_busy_timeout(IntPtr db, int ms);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, out IntPtr errMsg);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, out IntPtr tail);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_step(IntPtr stmt);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_finalize(IntPtr stmt);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern long sqlite3_column_int64(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_column_bytes(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_column_type(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr sqlite3_errmsg(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_errcode(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern void sqlite3_free(IntPtr ptr);
        }

        private sealed class FallbackSqlite3Api : IApi
        {
            private static bool _useCloseFallback;
            public int OpenV2(byte[] f, out IntPtr db, int flags, IntPtr vfs) => FallbackSqlite3Native.sqlite3_open_v2(f, out db, flags, vfs);
            public int CloseV2(IntPtr db)
            {
                if (!_useCloseFallback)
                {
                    try { return FallbackSqlite3Native.sqlite3_close_v2(db); }
                    catch (EntryPointNotFoundException) { _useCloseFallback = true; }
                }
                return FallbackSqlite3Native.sqlite3_close(db);
            }
            public int BusyTimeout(IntPtr db, int ms) => FallbackSqlite3Native.sqlite3_busy_timeout(db, ms);
            public int Exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err) => FallbackSqlite3Native.sqlite3_exec(db, sql, cb, arg, out err);
            public int PrepareV2(IntPtr db, byte[] sql, int n, out IntPtr stmt, out IntPtr tail) => FallbackSqlite3Native.sqlite3_prepare_v2(db, sql, n, out stmt, out tail);
            public int Step(IntPtr stmt) => FallbackSqlite3Native.sqlite3_step(stmt);
            public int Finalize(IntPtr stmt) => FallbackSqlite3Native.sqlite3_finalize(stmt);
            public long ColumnInt64(IntPtr stmt, int col) => FallbackSqlite3Native.sqlite3_column_int64(stmt, col);
            public IntPtr ColumnBlob(IntPtr stmt, int col) => FallbackSqlite3Native.sqlite3_column_blob(stmt, col);
            public int ColumnBytes(IntPtr stmt, int col) => FallbackSqlite3Native.sqlite3_column_bytes(stmt, col);
            public IntPtr ColumnText(IntPtr stmt, int col) => FallbackSqlite3Native.sqlite3_column_text(stmt, col);
            public int ColumnType(IntPtr stmt, int col) => FallbackSqlite3Native.sqlite3_column_type(stmt, col);
            public IntPtr Errmsg(IntPtr db) => FallbackSqlite3Native.sqlite3_errmsg(db);
            public int Errcode(IntPtr db) => FallbackSqlite3Native.sqlite3_errcode(db);
            public void Free(IntPtr ptr) => FallbackSqlite3Native.sqlite3_free(ptr);
        }

        // ---- Linux libsqlite3.so.0 ----
        private static class LinuxSqlite3Native
        {
            private const string Lib = "libsqlite3.so.0";
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr zVfs);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_close_v2(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_close(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_busy_timeout(IntPtr db, int ms);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, out IntPtr errMsg);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, out IntPtr tail);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_step(IntPtr stmt);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_finalize(IntPtr stmt);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern long sqlite3_column_int64(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_column_bytes(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_column_type(IntPtr stmt, int col);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr sqlite3_errmsg(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_errcode(IntPtr db);
            [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern void sqlite3_free(IntPtr ptr);
        }

        private sealed class LinuxLibSqlite3Api : IApi
        {
            private static bool _useCloseFallback;
            public int OpenV2(byte[] f, out IntPtr db, int flags, IntPtr vfs) => LinuxSqlite3Native.sqlite3_open_v2(f, out db, flags, vfs);
            public int CloseV2(IntPtr db)
            {
                if (!_useCloseFallback)
                {
                    try { return LinuxSqlite3Native.sqlite3_close_v2(db); }
                    catch (EntryPointNotFoundException) { _useCloseFallback = true; }
                }
                return LinuxSqlite3Native.sqlite3_close(db);
            }
            public int BusyTimeout(IntPtr db, int ms) => LinuxSqlite3Native.sqlite3_busy_timeout(db, ms);
            public int Exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err) => LinuxSqlite3Native.sqlite3_exec(db, sql, cb, arg, out err);
            public int PrepareV2(IntPtr db, byte[] sql, int n, out IntPtr stmt, out IntPtr tail) => LinuxSqlite3Native.sqlite3_prepare_v2(db, sql, n, out stmt, out tail);
            public int Step(IntPtr stmt) => LinuxSqlite3Native.sqlite3_step(stmt);
            public int Finalize(IntPtr stmt) => LinuxSqlite3Native.sqlite3_finalize(stmt);
            public long ColumnInt64(IntPtr stmt, int col) => LinuxSqlite3Native.sqlite3_column_int64(stmt, col);
            public IntPtr ColumnBlob(IntPtr stmt, int col) => LinuxSqlite3Native.sqlite3_column_blob(stmt, col);
            public int ColumnBytes(IntPtr stmt, int col) => LinuxSqlite3Native.sqlite3_column_bytes(stmt, col);
            public IntPtr ColumnText(IntPtr stmt, int col) => LinuxSqlite3Native.sqlite3_column_text(stmt, col);
            public int ColumnType(IntPtr stmt, int col) => LinuxSqlite3Native.sqlite3_column_type(stmt, col);
            public IntPtr Errmsg(IntPtr db) => LinuxSqlite3Native.sqlite3_errmsg(db);
            public int Errcode(IntPtr db) => LinuxSqlite3Native.sqlite3_errcode(db);
            public void Free(IntPtr ptr) => LinuxSqlite3Native.sqlite3_free(ptr);
        }
    }
}
