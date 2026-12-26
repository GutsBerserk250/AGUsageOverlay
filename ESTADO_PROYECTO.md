# ESTADO_PROYECTO — AG Usage Overlay v1.0.0

**Actualizado:** 2026-12-25
**Objetivo:** Widget flotante (*overlay*) para Windows 10/11 que muestra en tiempo real el uso semanal de Google Antigravity (cuota Gemini / Claude y GPT + tokens por modelo desde historial local), activable con la tecla `+`.

## Decisiones clave
- **Stack:** C# `.NET Framework 4.8` WinForms + GDI+ (`UpdateLayeredWindow` 32bpp `Format32bppPArgb`), sin dependencias externas ni runtimes adicionales. `<Prefer32Bit>false</Prefer32Bit>` para ejecución nativa 64-bit en Windows x64.
- **Fuentes de datos (cumplimiento de términos):**
  - Cuotas: comando oficial documentado `agy usage --json` (Antigravity CLI ≥ v1.5.22). Sin RPC internos, sin OAuth/CSRF privados.
  - Tokens: lectura local solo lectura de `%USERPROFILE%\.gemini\antigravity*\conversations\*.db` vía `winsqlite3.dll` (`CallingConvention.StdCall`, fallback `sqlite3.dll` `Cdecl`). Caché incremental por `(size, mtime)` de `.db` y `-wal`, watchers con debounce 1.5 s y respaldo cada 30 s.
- **Atajo global:** Hook `WH_KEYBOARD_LL` para `VK_OEM_PLUS` (`0xBB`) y `VK_ADD` (`0x6B`), ignorando repetición e inyectados; configurable desde menú de bandeja (`+ cualquiera`, `+ numérico`, `Ctrl + +`, `Alt + +`, consumir tecla).
- **Auditoría final:** Corregido `WinSqlite3Native` de `Cdecl` a `StdCall` (crítico para x86/SysWOW64), orden `ColumnBlob` antes de `ColumnBytes`, `<Prefer32Bit>false</Prefer32Bit>` y ruta `%USERPROFILE%\.gemini\antigravity` en estado vacío.

## Verificación
- `dotnet build src/AgUsage.Core -c Release` (`net48` + `net8.0`): 0 errores, 0 advertencias.
- `dotnet test tests/AgUsage.Tests -c Release`: **54/54 aprobadas**.
- `installer/build.sh` (`AGUsageOverlay.exe` + NSIS `AGUsageOverlay_Setup_1.0.0.exe`): 0 errores, 0 advertencias.
- Wine smoke tests: `FakeAgy` JSON OK (exit 0 / exit 2), `--selftest` OK (todas las capturas PNG revisadas visualmente), instalador NSIS `/S` (archivos, accesos directos, `HKCU\...\Uninstall`, `HKCU\...\Run`) y desinstalación `/S` limpia OK.

## Entregables
- Instalador directo (Google Drive): `AGUsageOverlay_Setup_1.0.0.exe` (ID `19NqZTEDKU8J3MuERq-0dgAX-_6HH7F7i`, 344,385 bytes, SHA-256 `97908089acf72c989b8a9fad96d380b08f6a5c40dd5cc851c11d0d5623f02516`)
- Paquete completo (Google Drive + recurso del proyecto): `AGUsageOverlay_v1.0.0_Windows.zip` (ID `11v-4T6CLYN8MQwM3VF8WISlqj_uTxk0A`, 511,800 bytes, SHA-256 `81a0a99a955eb588531c14232bc6960691ee9aa2066c4aa5e171275f45a6f4dd`) — incluye instalador, versión portátil `AGUsageOverlay.exe` y `LEEME.txt`.
- Código fuente local en `/home/antigravity/AGUsageOverlay`.

## Pendientes opcionales
- Prueba final en PC Windows real con `agy` autenticado y firma de código (Code Signing) si se desea eliminar el aviso SmartScreen.
