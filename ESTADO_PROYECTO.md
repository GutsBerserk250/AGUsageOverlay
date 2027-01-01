# ESTADO_PROYECTO — AG Usage Overlay v1.4.1

Sync: AGUsageOverlay v1.4.1 | agy v1.6.7 | ecosystem v2.1.0/v2.4.0

**Actualizado:** 2026-12-31
**Estado:** Publicado (**`tag v1.4.1`**, **`commit f405295`**, rama `master`). Completadas, probadas en vivo y auditadas las **Fases 0–2.6.1 + Security Gate final de v1.4.1**.

## Fases cerradas en v1.4.1
- **Fase 0 (Diagnóstico solo lectura):** Ubicación exacta de los 4 hallazgos `MEDIUM` de v1.4.0, 4 pruebas `/bin/chmod`, renderizado `UpdateLayeredWindow` + `AntiAliasGridFit`, `app.manifest` `PerMonitorV2` y 5 fricciones visuales.
- **Fase 1 (`9f8f50e`):** Endurecimiento de los 4 hallazgos `MEDIUM` de seguridad y pruebas 100% verdes en Windows/Linux (`TempBaseDir` + `MaxSqliteCopyBytes = 128 MiB` + `CleanupStaleTempDirs`, `MaxCellBytes = 4 MiB` en `NativeSqlite.cs`, lock único en `RebuildWatchers`, ciclo de vida seguro de timers en `UsageEngine.cs` y `OverlayWindow.cs`, `CreateScript` dual `.cmd`/`.sh` y `SecurityHardeningTests.cs`).
- **Fase 2 (`bd85fbb`):** Pulido visual Dark Glass y estabilidad en tiempo real (layout derecha-a-izquierda en `DrawCompactAgentRow`, sin `· App` duplicado, nombres legibles para subagentes, `ModelNames.UnifiedDisplay` en `TOKENS ESTA SEMANA`, indicador único de frescura + throttle visual `1000 ms`, cifras tabulares `DrawTabularNumber`, radios concéntricos `14/10/8/5 px`, *hairline* `1 px`, `UiScale` retrocompatible `0.85f..1.25f`, y `--selftest` ampliado con `overlay_narrow.png` y `overlay_waiting.png`).
- **Fase 2.5 (`d02ad2c`):** Micro-pulido visual en `OverlayRenderer.cs` (punto decimal proporcional `0.42f * maxDigitW`, centrado exacto con `GenericTypographic` en `DrawPill`, y barra de progreso ámbar en estado `Waiting`).
- **Fase 2.6 (`da5543b`):** Tiempo real preciso sin saltos fantasma a `"Finalizado · hace 5 s"` y limpieza en 1 clic (`Limpiar` global en cabecera, `×` individual en tarjetas `Completed`, ítem `"Limpiar finalizados"` en menú contextual, colapso limpio al quedar vacío y persistencia acotada `DismissedCompletedProjects` máx. 50 entradas / 24 h).
- **Fase 2.6.1 (`6b17dd9`):** Corrección de reaparición tras limpiar — `ProjectDismissalFilter.ShouldReappear` solo reactiva en `Running`/`Waiting`; `RegisterDismissed` registra `SessionId` principal y los `SessionId` de subagentes `Completed` en tarjetas agrupadas. **Validado en vivo por el usuario.**
- **Identidad de versión verificada:** `src/AgUsage.Core/Models.cs:153` (`AppInfo.AppVersion = "1.4.1"`) y `src/AgUsage.Overlay/AgUsage.Overlay.csproj` (`<Version>1.4.1</Version>`).

## Métricas verificadas de línea base (`v1.4.1`)
- `dotnet test tests/AgUsage.Tests/AgUsage.Tests.csproj -c Release --nologo` → **`171/171` superadas, `0` errores, `0` omitidas** (3 s).
- `dotnet build src/AgUsage.Overlay/AgUsage.Overlay.csproj -c Release --nologo` → **`0` advertencias, `0` errores** (`net48`).
- `AGUsageOverlay.exe` → **`466,432 bytes` (`455.5 KB`, dentro del tope `< 600 KB`)**.
- `AGUsageOverlay.exe --selftest` → **`EXIT=0`, `OK`**, cero entradas nuevas en `error.log`.
- `security_scan.py .` → **`PASS` (`0 CRITICAL`, `0 HIGH`, `0 MEDIUM`)**.
- `security-auditor` (`pro`, solo lectura) → **`PASS`** (`0 CRITICAL`, `0 HIGH`, `1 MEDIUM` preexistente en `ProjectActivityScanner.cs:2718-2762`, `5 LOW`, `6 INFO`; persistencia/poda `DismissedCompletedProjects` verificada, GDI+ 100% en `using`, `TopMost`/Z-order v1.3.0 intacto, cero rutas absolutas de usuario).

## Causas raíz resueltas en v1.3.0 (base protegida)
1. **Pérdida de TopMost:** fuga en contador de suspensión al abrir el menú con clic derecho (separado en flag idempotente para menú y contador para diálogos), guardia `WM_WINDOWPOSCHANGING`, watchdog Z-order cada 500 ms, restauración tras arrastrar/redimensionar/DPI/desbloqueo de sesión, `WM_CAPTURECHANGED` y límite de 1.5 s en `KeyboardHook`.
2. **Proyecto seguía como "activo" al terminar:** firma FNV-1a sobre WAL, lectura de `steps.status` / `step_payload` protobuf campo 4, detección de `task.md` completo, `ask_question` y fin de turno en `transcript.jsonl`, con estados visuales cian / verde / ámbar / gris.

## Repositorio GitHub y actualización en 1 clic
- **Repositorio:** `https://github.com/GutsBerserk250/AGUsageOverlay`
- **Rama principal:** `master` (tags anotados `v1.0.0`, `v1.0.1`, `v1.1.0`, `v1.2.0`, `v1.3.0`, `v1.4.1`).
- **Feed de actualización por defecto (`Models.cs`):** `https://api.github.com/repos/GutsBerserk250/AGUsageOverlay/releases/latest`

## Estructura de respaldo en Google Drive (`H:\Mi unidad\Antigravity_Proyectos\AGUsageOverlay`)
- Raíz del espejo (4 `.md` canónicos + `SHA256SUMS.txt` generados vía `scripts/sync_cuaderno_drive.py`).
- `01_Codigo_Fuente/` — código fuente limpio y bundle de Git (`v1.3.0`).
- `02_Versiones_Actuales/` — instalador/zip/manifest `v1.3.0` y `AGUsageOverlay.exe` `v1.4.1` (`466,432 B`).
- `versions/` — histórico preservado intacto (`v1.0.0`, `v1.0.1`, `v1.1.0`, `v1.2.0`, `v1.4.0`, `v1.4.1`).

## Siguiente hito en cola (`v1.5.0`)
Detalle completo en `docs/cuaderno/PLAN_MAESTRO_Y_PROTOCOLO.md`. **Arrancará con Fase 0 técnica de solo lectura sobre código.**
1. **Banner inteligente de actualizaciones:** subir referencia `"1.5.30"` a `"1.6.7"`, mostrar solo ante actualización accionable y añadir descarte por versión (`×`) persistido en `settings.json`.
2. **Cierre del hallazgo `MEDIUM` preexistente:** endurecer `WithReadOnlySqlite` / `CopyFileShared` en `ProjectActivityScanner.cs:2718-2762` unificando con `ConversationDbReader.cs`.
3. **Escalado y nitidez DPI (`net48`):** alineación limpia en 100%, 125% y 150% (incluyendo multimonitor) sin superar `< 600 KB`.
4. **Interacción HUD:** Click-through (`WS_EX_TRANSPARENT`) con salidas de escape seguras, Snap-to-Edge multimonitor y Hover-to-Peek sin regresiones en `TopMost`/Z-order `v1.3.0`.
5. **Fix de GitHub Actions (*Build & Release*):** diagnóstico de causa raíz y corrección de los workflows fallidos de `v1.4.0` y `v1.4.1`.
