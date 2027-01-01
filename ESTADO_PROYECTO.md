# ESTADO_PROYECTO — AG Usage Overlay v1.5.0

Sync: AGUsageOverlay v1.5.0 | agy v1.6.7 | ecosystem v2.1.0/v2.4.0

**Actualizado:** 2026-12-31
**Estado:** Publicado (**`tag v1.5.0`**, **`commit 27e6f89`**, rama `master`). Completados, probados en local y auditados los **Lotes 1–5c + bump y Security Gate final de v1.5.0**.

## Lotes cerrados en v1.5.0
- **Lote 1 (`2afac5a`):** Fix de GitHub Actions (*Build & Release*) e instalador NSIS — fuente única de versión desde `AgUsage.Overlay.csproj` con paridad contra `Models.cs` y tag, `installer/AGUsageOverlay.nsi` con `!ifndef APP_VERSION` + `VIProductVersion`/`VIFileVersion` dinámicos, `installer/build.sh` con validación `< 600 KB` y `MSYS_NO_PATHCONV=1`, y corrida `workflow_dispatch` en verde (`Build & Release #3`, artefacto `1.11 MB`).
- **Lote 2 (`df8f712`):** Cierre definitivo del hallazgo `MEDIUM` SQLite (`ProjectActivityScanner.cs:2718-2762`) — extracción y unificación en `SqliteTempCopyHelper.cs` (`net48;net8.0`, `128 MiB`, `TempBaseDir`, anti-`ReparsePoint`, `CleanupStaleTempDirs`, prefijo `ag-act-` + pruebas en `SecurityHardeningTests.cs`).
- **Lote 3 (`9bb7f40`):** Escalado y nitidez DPI (`net48`, 100%/125%/150%, multimonitor) — `DpiScaleMath.cs`, fin del doble escalado GDI+ (`SetResolution(96f, 96f)` + `GraphicsUnit.Pixel` manteniendo `TextRenderingHint.AntiAliasGridFit` y `Format32bppPArgb`), alineación `uiScale * _dpiScale` en `OverlayWindow.cs`, `WM_DPICHANGED` limpio y `--selftest` multi-DPI (`overlay_dpi100.png` 368×1010, `overlay_dpi125.png` 460×1262, `overlay_dpi150.png` 552×1515).
- **Lote 4 (`1618b71`):** Banner inteligente de actualizaciones — referencia `TestedAgyVersion` / fixtures `"1.5.30"` → `"1.6.7"`, `UpdateBannerPolicy.cs` (solo actualizaciones accionables con prioridad `Overlay > Agy` y semver estricto), botón `×` de descarte en 1 clic sin disparar descarga y campos independientes/retrocompatibles `DismissedOverlayUpdateVersion` / `DismissedAgyUpdateVersion` en `settings.json`.
- **Lote 5a (`75c46ef`):** `Snap-to-Edge` multimonitor y barra de tareas — `WindowSnapMath.cs`, arrastre no acumulativo con bypass `Alt`, soporte de coordenadas negativas y `WorkingArea`, toggle `"Ajustar a bordes (Snap)"` retrocompatible (`default true`), y `[Collection("SettingsStore")]` en pruebas.
- **Lote 5b (`80a649b`):** `Click-through` (`WS_EX_TRANSPARENT`) seguro — `ClickThroughPolicy.cs`, reinicio obligatorio a `false` al arrancar, `SWP_NOZORDER | SWP_FRAMECHANGED` + `EnsureTopMost(force: true)` y liberación de arrastre activo, 3 salidas de escape (atajo global `Ctrl+Alt+T` vía `RegisterHotKey`/`WM_HOTKEY` sin tocar `KeyboardHook.cs`, menú en bandeja sincronizado con `_notifyIcon.Text <= 63` chars, y reinicio limpio).
- **Lote 5c (`783cf22`):** `Hover-to-Peek` en modo `Click-through` — `HoverToPeekPolicy.cs`, sondeo ligero `50 ms` (`Cursor.Position` + `GetWindowRect`) solo cuando está activo y visible, modulación suave de `BLENDFUNCTION.SourceConstantAlpha` en `UpdateLayeredWindow` (`ULW_ALPHA`, cero `SetLayeredWindowAttributes`) y toggle `"Atenuar al pasar el ratón (Hover-to-Peek)"` retrocompatible (`default true`).
- **Identidad de versión (`27e6f89`):** `src/AgUsage.Overlay/AgUsage.Overlay.csproj`, `src/AgUsage.Core/Models.cs` (`AppInfo.AppVersion = "1.5.0"`) e `installer/AGUsageOverlay.nsi` en `"1.5.0"`.

## Métricas verificadas de línea base (`v1.5.0`)
- `dotnet test tests/AgUsage.Tests/AgUsage.Tests.csproj -c Release --nologo` → **`297/297` superadas, `0` errores, `0` omitidas** (`3 s`).
- `dotnet build src/AgUsage.Overlay/AgUsage.Overlay.csproj -c Release --nologo` → **`0` advertencias, `0` errores** (`net48`, `FileVersion=1.5.0.0`).
- `AGUsageOverlay.exe` → **`487,424 bytes` (`476.0 KB`, dentro del tope `< 600 KB`)**.
- `AGUsageOverlay.exe --selftest` → **`EXIT=0`, `selftest.txt: OK`** (incluyendo verificación multi-DPI 100%/125%/150% y banner).
- `security_scan.py .` → **`PASS` (`archivos=86`, `0 CRITICAL`, `0 HIGH`, `0 MEDIUM`)**.
- `security-auditor` (`pro`, solo lectura) → **`PASS` (`0 CRITICAL`, `0 HIGH`, `0 MEDIUM`, `8 LOW`, `10 INFO`; hallazgo `MEDIUM` SQLite cerrado definitivamente; `TopMost`/Z-order `v1.3.0`, `KeyboardHook.cs`, GDI+ `AntiAliasGridFit` + `using` y cero `SetLayeredWindowAttributes` verificados)**.

## Causas raíz resueltas en v1.3.0 (base protegida)
1. **Pérdida de TopMost:** fuga en contador de suspensión al abrir el menú con clic derecho (separado en flag idempotente para menú y contador para diálogos), guardia `WM_WINDOWPOSCHANGING`, watchdog Z-order cada 500 ms, restauración tras arrastrar/redimensionar/DPI/desbloqueo de sesión, `WM_CAPTURECHANGED` y límite de 1.5 s en `KeyboardHook`.
2. **Proyecto seguía como "activo" al terminar:** firma FNV-1a sobre WAL, lectura de `steps.status` / `step_payload` protobuf campo 4, detección de `task.md` completo, `ask_question` y fin de turno en `transcript.jsonl`, con estados visuales cian / verde / ámbar / gris.

## Historial previo resumido (`v1.4.1`)
- Endurecimiento de copias SQLite y `MaxCellBytes`, pulido Dark Glass + `UiScale`, tiempo real preciso y limpieza en 1 clic (`DismissedCompletedProjects` máx. 50 / 24 h) con `ShouldReappear` (`tag v1.4.1`, `commit f405295`, `171/171` pruebas).

## Repositorio GitHub y actualización en 1 clic
- **Repositorio:** `https://github.com/GutsBerserk250/AGUsageOverlay`
- **Rama principal:** `master` (tags anotados `v1.0.0`, `v1.0.1`, `v1.1.0`, `v1.2.0`, `v1.3.0`, `v1.4.1`, `v1.5.0`).
- **Feed de actualización por defecto (`Models.cs`):** `https://api.github.com/repos/GutsBerserk250/AGUsageOverlay/releases/latest`

## Estructura de respaldo en Google Drive (`H:\Mi unidad\Antigravity_Proyectos\AGUsageOverlay`)
- Raíz del espejo (4 `.md` canónicos + `SHA256SUMS.txt` generados vía `scripts/sync_cuaderno_drive.py`).
- `01_Codigo_Fuente/` — código fuente limpio y bundle de Git (`v1.3.0`).
- `02_Versiones_Actuales/` — instalador/zip/manifest `v1.3.0` y `AGUsageOverlay.exe` `v1.4.1` (los artefactos de `v1.5.0` se publican vía GitHub Actions *Build & Release*).
- `versions/` — histórico preservado intacto (`v1.0.0`, `v1.0.1`, `v1.1.0`, `v1.2.0`, `v1.4.0`, `v1.4.1`).

## Siguiente hito en cola (`Arq · v2.0.0`)
- Evaluación arquitectónica en chat **`Arq · v2.0.0`**: migración `.NET Framework 4.8` → `.NET 8+`, materiales nativos de Windows 11 (**Mica / Acrylic**) frente al tope `< 600 KB`, y backlog `LOW` opcional del Security Gate `v1.5.0`.
