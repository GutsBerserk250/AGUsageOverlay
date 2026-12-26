# AG Usage Overlay — Technical contract (source of truth)

Windows overlay widget showing **real-time weekly Google Antigravity usage**: quota (Gemini / Claude & GPT
groups, weekly + 5-hour) and **tokens per model** for the current week. Toggled with the **"+"** key.
UI language: **Spanish**. Repo root: `/home/antigravity/AGUsageOverlay`.

## Tech stack (fixed)
- C# / **.NET Framework 4.8** (preinstalled on Windows 10/11 → tiny exe, no runtime install), WinForms + GDI+,
  custom-painted per-pixel-alpha layered window. Build on Linux with `dotnet build` (SDK 8) +
  `Microsoft.NETFramework.ReferenceAssemblies` (already proven to work).
- **No third-party runtime dependencies.** SQLite via P/Invoke to Windows' built-in `winsqlite3.dll`
  (System32, Win10 1903+), fallback `sqlite3.dll` next to the exe. On Linux tests: `libsqlite3.so.0`.
- Language features must compile for **both net48 and net8.0**: no records, no `init`, no Index/Range (`^1`, `..`),
  no default interface members, no `Span`-only APIs, no `string.Contains(char)`, no `Math.Clamp`,
  no `HashCode`, no `System.Text.Json`. `LangVersion latest` is set; nullable disabled.

## Layout
```
src/AgUsage.Core/        multi-target net48;net8.0  (engine, NO WinForms)     -> owner: engine agent
src/AgUsage.Overlay/     net48 WinExe; compiles Core sources by <Compile Include> (single exe) -> owner: UI agent
tests/AgUsage.Tests/     net8.0 xUnit, references Core                         -> owner: engine agent
tools/FakeAgy/           net48 console exe printing fixture JSON (Wine tests)   -> owner: engine agent
installer/               NSIS script (makensis on Linux)                        -> owner: UI agent
assets/                  app.ico etc.                                           -> owner: UI agent
```
`src/AgUsage.Core/Models.cs` is the shared contract (owned by coordinator). Do not change public members of it;
if you need something new ask the coordinator.

## Data sources (researched, Dec 2026)
### 1) Quota — official, documented: `agy usage --json` (Antigravity CLI ≥ v1.5.22)
- Docs: https://antigravity.google/docs/cli/commands/usage.md — "Run `agy usage` to check your quota without starting an
  interactive session … For scripts, add `--json`". Not available with Gemini API-key auth.
- Windows install path from the official installer: `%LOCALAPPDATA%\agy\bin\agy.exe`. Also search PATH (`agy.exe`, `agy.cmd`).
- Run with: no window (`CreateNoWindow`, `UseShellExecute=false`), stdin closed/redirected empty, working dir = a private temp
  dir, env `AGY_CLI_DISABLE_AUTO_UPDATE=true`, timeout 90 s (kill process tree on timeout), stdout cap 1 MiB.
- Output shape (snake_case or camelCase keys must both be accepted):
```json
{ "conversation_id": "", "status": "SUCCESS", "response": "...", "usage": {"input_tokens":0,...},
  "command": { "name": "usage", "data": {
      "description": "Models share limits",
      "groups": [
        { "name": "Gemini Models", "description": "Gemini models", "buckets": [
            { "id": "gemini-weekly", "name": "Weekly Limit Remaining", "window": "weekly",
              "remaining_fraction": 0.86, "reset_time": "2026-09-17T18:40:27Z" },
            { "id": "gemini-5h", "name": "Five Hour Limit Remaining", "window": "5h",
              "remaining_fraction": 0.95, "reset_time": "2026-09-13T03:48:04Z" } ] },
        { "name": "Claude and GPT models", "buckets": [ { "id": "3p-weekly", ... }, { "id": "3p-5h", ... } ] },
        { "name": "Gemini 4 Argon", "buckets": [ { "id": "gemini-argon-wtu-weekly", "name": "Gemini 4 Argon Weekly Limit",
              "window": "weekly", "remaining_fraction": 0.53, "reset_time": "..." } ] } ] } } }
```
  Also accept: a direct `{ "groups": [...] }` payload; `{ "response": {groups} }` / `{ "summary": {groups} }`;
  `displayName` instead of `name`; `bucketId` instead of `id`; `remaining: { "remainingFraction": x }` or
  `remaining: { "case": "remainingFraction", "value": x }`; `remaining_amount`/`remainingAmount` (a count);
  `disabled: true`. Protobuf-JSON omits 0.0 → a bucket with a reset time but no fraction/amount and not disabled ⇒ treat as 0 remaining (exhausted).
  `status` other than SUCCESS, or `command.name` != "usage" ⇒ error. Missing quota never means 0 usage (keep null).
- Family of a group: name contains "claude"/"gpt"/"3p"/"third" ⇒ Claude (label "Claude y GPT"); "gemini" ⇒ Gemini; else Other.
- Error classification from exit code / stderr / text: not found ⇒ CliNotInstalled; "unknown command"/"usage" not recognized ⇒ CliTooOld;
  "api key" ⇒ ApiKeyMode; "sign in"/"login"/"unauthenticated"/"401" ⇒ NotSignedIn; timeout ⇒ Timeout; else Error.
  Never print or store stderr verbatim beyond a short sanitized message (≤160 chars).
- Do NOT call any internal language-server RPC, CSRF discovery or OAuth endpoints (Google's terms; CodexBar dropped them).

### 2) Tokens per model — local conversation history (read-only SQLite), same method as ccusage/CodexBar
Roots (under `%USERPROFILE%`): `.gemini\antigravity`, `.gemini\antigravity-cli`, `.gemini\antigravity-ide`,
`.gemini\antigravity-backup`, `.gemini\antigravity-acp`, `.config\antigravity`, plus `.gemini\sessions\*` and
`AppSettings.ExtraHistoryRoots`. Each root: scan `<root>\conversations\*.db` (if `conversations` exists) else `<root>\*.db`.
Client label: antigravity→"App", antigravity-cli→"CLI", antigravity-ide→"IDE", antigravity-acp→"ACP", else "Otro".
Skip DBs without `gen_metadata` table (e.g. `conversation_summaries.db`). Open with `SQLITE_OPEN_READONLY`
(flags 0x1) + `PRAGMA query_only=1`; if open/read fails with BUSY/LOCKED/CANTOPEN, copy `x.db` (+ `-wal` if exists) to a temp
dir and read the copy; never create files beside the originals.

Tables & protobuf layout (field numbers; varint unless noted):
- `gen_metadata(idx INTEGER, data BLOB)` → GeneratorMetadata:
  - root.1 (bytes) = chatModel
    - chatModel.3 = model enum id (varint), chatModel.19 or .21 (string) = model label
    - chatModel.4 (bytes) = ModelUsage (primary)
    - chatModel.17 (bytes, repeated) = RetryInfo → RetryInfo.2 (bytes) = ModelUsage (drop ONE retry identical to primary: same counts and identity ⊆ primary's)
    - chatModel.9 (bytes) = GenerationInfo → .4 (bytes) = Timestamp{1=seconds, 2=nanos}
  - root.2 = step indices (varint or packed)
- `steps(idx, metadata BLOB)` (optional) → StepMetadata: .9 ModelUsage, .28 repeated RetryInfo, .24 ModelInfo{12 or 8 = label string, 1 = model id, 7 = provider},
  timestamp .8 or .1 (Timestamp message)
- `trajectory_metadata_blob(data BLOB)` (optional) → .2 = Timestamp (fallback for undated rows)
- ModelUsage: 1 model id, 2 input, 3 total output, 4 cache creation, 5 cache read, 6 provider, 7 message id (str),
  9 reasoning, 10 visible output, 11 response id (str), 12 provider-assigned message id (str)
- Output split: totalOut = max(f3, f10+f9); output = max(f10, totalOut-f9); reasoning = max(f9, totalOut-output).
- Skip non token-bearing usages (all zero). Continuation rows without model inherit the last model seen in the same DB.
- De-dup: identity = response id > provider msg id > message id; else `step:{session}:{idx}` / `gen:{session}:{idx}`.
  Events from `steps` and `gen_metadata` with the same identity are the same request → merge with max() per field.
  Copies of the same DB filename stem in several roots dedupe by identity.
- Model normalization: port ccusage `normalize_antigravity_model` + `model_name_from_id` tables (in engine source),
  and add a friendly display name + family (claude*/opus/sonnet/haiku ⇒ Claude; gpt*/oss ⇒ Gpt; gemini* ⇒ Gemini; else Other).
  Unknown placeholders `model_placeholder_mNNN` ⇒ display "Modelo mNNN" (family Other).

## Engine API (namespace AgUsage.Core) — implemented by engine agent, consumed by UI
```csharp
public static class Json { public static object Parse(string s); /* Dictionary<string,object>, List<object>, string, double, bool, null */
                           public static string Serialize(object o); }
public static class QuotaParser { public static QuotaSnapshot Parse(string json); }           // never throws; Status=Error on bad input
public sealed class AgyCliQuotaProvider {
    public AgyCliQuotaProvider(Func<string> agyPathOverride);                                  // returns AppSettings.AgyPath
    public static string Locate(string overridePath);                                           // null if not found
    public System.Threading.Tasks.Task<QuotaSnapshot> FetchAsync(System.Threading.CancellationToken ct);
}
public static class HistoryLocator { public static List<HistoryDb> FindDatabases(IEnumerable<string> extraRoots); }
public sealed class HistoryDb { public string Path; public string Client; public string SessionId; }
public static class ConversationDbReader { public static List<TokenUsageEvent> Read(HistoryDb db); } // throws on unreadable
public sealed class TokenScanner {                                                              // incremental, thread-safe
    public TokenReport Scan(DateTime windowStartUtc, DateTime nowUtc, WeekMode mode, IEnumerable<string> extraRoots);
    // caches parsed events per file keyed by (size, mtime) of .db and .db-wal; only re-reads changed files
}
public static class WeekWindow { public static DateTime StartUtc(WeekMode mode, DateTime nowUtc, DateTime? weeklyResetUtc); }
public static class ModelNames { public static string Normalize(string rawLabel, long? modelId);
                                 public static string Display(string normalized); public static ModelFamily FamilyOf(string normalized); }
public static class Fmt { public static string Tokens(long n);          // 987, 12.3 K, 4.56 M, 1.2 B
                          public static string Countdown(TimeSpan t);   // "2d 4h", "3h 12m", "45m", "<1m"
                          public static string Percent(double frac); }  // "86 %"
public static class SettingsStore { public static string Dir; public static AppSettings Load(); public static void Save(AppSettings s); } // never throws
public sealed class UsageEngine : IDisposable {
    public UsageEngine(AppSettings settings);
    public event Action<UsageState> StateChanged;      // raised on a background thread; UI must marshal (BeginInvoke)
    public UsageState Current { get; }
    public void Start();                               // starts quota timer (settings.QuotaRefreshSeconds), FileSystemWatchers on history dirs
                                                       // (debounced 1.5 s → token rescan), plus 30 s token safety timer
    public void RefreshNow();                          // quota + tokens, non-blocking
    public void NotifyOverlayShown();                  // refresh quota if last fetch > 20 s ago
    public void ApplySettings(AppSettings s);          // interval / week mode / paths changed
    public void Dispose();
}
```
Engine performance rules: all I/O off the UI thread; never two concurrent agy processes; quota refresh minimum spacing 15 s;
token rescans coalesced; memory for cached events bounded (keep only events from last 35 days).

## Overlay UI (namespace AgUsage.Overlay) — UI agent
- Borderless layered window (`WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE`), per-pixel alpha via
  `UpdateLayeredWindow`, rounded dark glass card (≈360 px wide @100 %), drawn with GDI+ (AntiAlias, ClearTypeGridFit text).
  Never steals focus (`ShowWithoutActivation`=true, WM_MOUSEACTIVATE → MA_NOACTIVATE). Re-assert HWND_TOPMOST when shown.
  Draggable by mouse (position persisted), scroll not needed (auto height). Optional click-through (WS_EX_TRANSPARENT).
- Sections: header (title "Antigravity · Uso semanal", status dot, last update "hace 12 s"); **Cuota** (each group: Weekly bar and 5h bar,
  % used, "reinicia en 2d 4h"); **Tokens esta semana** (total, hoy, última hora; per-model rows: color dot by family, display name,
  total tokens, bar relative to max model, optional split "in 1.2M · out 340K · razon. 120K · caché 5.6M"); footer hint "Tecla + para ocultar".
  Clear Spanish messages for CliNotInstalled ("Instala Antigravity CLI (agy) e inicia sesión para ver la cuota"), NotSignedIn, ApiKeyMode, CliTooOld, no history.
- Colors: Gemini #4C8DF6 (blue), Claude #E07A4F (orange), GPT #10A37F (green), Other #9AA0A6. Bars: green <70 % used, amber 70–90, red >90.
- Global hotkey: low-level keyboard hook (WH_KEYBOARD_LL) — VK_OEM_PLUS (0xBB) and VK_ADD (0x6B) per `HotkeyMode`; ignore auto-repeat
  (track key-down state), ignore injected events; pass through unless `SwallowHotkey`. Hook callback must return fast (post a message).
- Tray icon (NotifyIcon) with Spanish context menu: Mostrar/Ocultar (+), Actualizar ahora, Intervalo de cuota (30 s/1 min/2 min/5 min),
  Semana (Ciclo de cuota / Últimos 7 días / Desde el lunes), Tecla (+ cualquiera / + numérico / Ctrl + + / Alt + +), Consumir tecla,
  Opacidad (100/90/80/70/60), Tamaño (90/100/115/130 %), Atravesar clics, Mostrar desglose, Iniciar con Windows, Ruta de agy…, Abrir carpeta de datos, Salir.
- Single instance (named mutex `Local\AGUsageOverlay_v1`; second launch signals first to show via a registered window message).
- Start with Windows: HKCU\Software\Microsoft\Windows\CurrentVersion\Run value "AGUsageOverlay" = "\"<exe>\" --tray".
- Per-monitor DPI aware (app.manifest: PerMonitorV2 + dpiAware true/pm) and keep overlay inside the work area of its monitor.
- CLI flags: `--tray` (start hidden), `--selftest <outdir>` (headless: build a UsageState from fixtures in `<outdir>/fixtures` or built-in demo data,
  render overlay to `<outdir>/overlay.png`, write `<outdir>/selftest.txt` with "OK", exit 0) — used for Wine smoke tests.
- Installer: NSIS per-user (no admin) to `$LOCALAPPDATA\Programs\AGUsageOverlay`, Start-menu shortcut, optional desktop shortcut,
  optional autostart (checked), launches app at finish, uninstaller in Apps & Features (HKCU Uninstall key), Spanish language.
