# ESTADO_PROYECTO — AG Usage Overlay v1.4.1 (local, listo para publicar)

**Actualizado:** 2026-12-30
**Estado:** Completadas, probadas en vivo y auditadas en local las **Fases 0–2.6.1 + Security Gate final de v1.4.1** (pendiente luz verde para `git push origin master --tags` y respaldo en `H:\` / Google Drive):
- **Fase 0 (Diagnóstico solo lectura):** Ubicación exacta de los 4 hallazgos `MEDIUM` de v1.4.0, 4 pruebas `/bin/chmod`, renderizado `UpdateLayeredWindow` + `AntiAliasGridFit`, `app.manifest` `PerMonitorV2` y 5 fricciones visuales.
- **Fase 1 (`9f8f50e`):** Endurecimiento de los 4 hallazgos `MEDIUM` de seguridad y pruebas 100% verdes en Windows/Linux (`TempBaseDir` + `MaxSqliteCopyBytes = 128 MiB` + `CleanupStaleTempDirs`, `MaxCellBytes = 4 MiB` en `NativeSqlite.cs`, lock único en `RebuildWatchers`, ciclo de vida seguro de timers en `UsageEngine.cs` y `OverlayWindow.cs`, `CreateScript` dual `.cmd`/`.sh` y `SecurityHardeningTests.cs`).
- **Fase 2 (`bd85fbb`):** Pulido visual Dark Glass y estabilidad en tiempo real (layout derecha-a-izquierda en `DrawCompactAgentRow`, sin `· App` duplicado, nombres legibles para subagentes, `ModelNames.UnifiedDisplay` en `TOKENS ESTA SEMANA`, indicador único de frescura + throttle visual `1000 ms`, cifras tabulares `DrawTabularNumber`, radios concéntricos `14/10/8/5 px`, *hairline* `1 px`, `UiScale` retrocompatible `0.85f..1.25f`, y `--selftest` ampliado con `overlay_narrow.png` y `overlay_waiting.png`).
- **Fase 2.5 (`d02ad2c`):** Micro-pulido visual en `OverlayRenderer.cs` (punto decimal proporcional `0.42f * maxDigitW`, centrado exacto con `GenericTypographic` en `DrawPill`, y barra de progreso ámbar en estado `Waiting`).
- **Fase 2.6 (`da5543b`):** Tiempo real preciso sin saltos fantasma a `"Finalizado · hace 5 s"` y limpieza en 1 clic (`Limpiar` global en cabecera, `×` individual en tarjetas `Completed`, ítem `"Limpiar finalizados"` en menú contextual, colapso limpio al quedar vacío y persistencia acotada `DismissedCompletedProjects` máx. 50 entradas / 24 h).
- **Fase 2.6.1 (`6b17dd9`):** Corrección de reaparición tras limpiar — `ProjectDismissalFilter.ShouldReappear` solo reactiva en `Running`/`Waiting`; `RegisterDismissed` registra `SessionId` principal y los `SessionId` de subagentes `Completed` en tarjetas agrupadas. **Validado en vivo por el usuario.**
- **Security Gate Final (sobre `6b17dd9`):**
  - `dotnet test tests/AgUsage.Tests/AgUsage.Tests.csproj -c Release --nologo` → **`171/171` superadas, `0` errores, `0` omitidas** (3 s).
  - `dotnet build src/AgUsage.Overlay/AgUsage.Overlay.csproj -c Release --nologo` → **`0` advertencias, `0` errores** (`net48`).
  - `AGUsageOverlay.exe` → **`466,432 bytes` (`455.5 KB`, `< 600 KB`)**.
  - `AGUsageOverlay.exe --selftest` → **`EXIT=0`, `OK`**, cero entradas nuevas en `error.log`.
  - `security_scan.py .` → **`PASS | archivos=72 | CRITICAL=0 HIGH=0 MEDIUM=0`**.
  - `security-auditor` (`pro`, solo lectura) → **`PASS`** (`CRITICAL=0`, `HIGH=0`, `MEDIUM=1` preexistente en `ProjectActivityScanner.cs:2718-2762`, `LOW=5`, `INFO=6`; persistencia/poda `DismissedCompletedProjects` verificada, GDI+ 100% en `using`, `TopMost`/Z-order v1.3.0 intacto, cero rutas absolutas de usuario).
- **Nota pre-release:** `AppInfo.AppVersion` en `Models.cs:153` sigue en `"1.3.0"`; actualizar a `"1.4.1"` antes de generar el tag/Release público.
- **Base liberada anterior:** **v1.3.0** con corrección definitiva de ventana siempre encima (*TopMost* blindado con watchdog Z-order), respaldo en **GitHub + Google Drive** y **actualización en 1 clic**.

## Repositorio GitHub y actualización en 1 clic
- **Repositorio:** `https://github.com/GutsBerserk250/AGUsageOverlay`
- **Rama principal:** `master` (con tags anotados `v1.0.0`, `v1.0.1`, `v1.1.0`, `v1.2.0`, `v1.3.0`)
- **Feed de actualización por defecto (`Models.cs`):**
  `https://api.github.com/repos/GutsBerserk250/AGUsageOverlay/releases/latest`
- **Release vigente:** `v1.3.0` con `AGUsageOverlay_Setup_1.3.0.exe`, `AGUsageOverlay_v1.3.0_Windows.zip` y `update_manifest.json`.
- **Nota:** Para usuarios que ya tienen `v1.3.0` instalado antes de este ajuste, pueden pegar la URL de arriba una sola vez en clic derecho → **Actualizaciones → Configurar URL de feed…**, y en futuras versiones (a partir del siguiente release) la actualización será directa en **1 clic**.

## Estructura en Google Drive (`Antigravity_Proyectos/AGUsageOverlay` — ID `12QjReGqqan2V1Hw6r2n-Y9k1Ez3FGy17`)
- `ESTADO_PROYECTO.md` (`1UIN8mo8kAaxOCJLM56-1DiKzInV6SRuY`)
- `AGENTS.md` (`1sxk0R-kp-0dqW9Oivk4n3hIafDo4Qg67`)
- **`01_Codigo_Fuente/`** (`12rdvExXjPFG2HRO7XKqeoMnFTbHnhZX2`):
  - `AGUsageOverlay_src_v1.3.0.zip` (`1UwNx2t1KXe8sX3Eqttr1SaaehsRmT1og`, 229.8 KB) — código fuente limpio (sin `bin`/`obj`/`dist`)
  - `AGUsageOverlay_repo_v1.3.0.bundle` (`18xytJEX8CTwIBNRTX-qDDZvEjuuZ03Jx`, 245.2 KB) — historial completo de Git + tags
- **`02_Versiones_Actuales/`** (`1xn6HUnkdpH7EPRMgBV3_AtC5tP5W__Oa`):
  - `AGUsageOverlay_Setup_1.3.0.exe` (`1gWvYTzRn_dDfywlP9pVaG8Ma3ejFGh88`, 365.9 KB, SHA-256 `ada5ff0d015328fe68e84502bed18b07627d583184914a2cb579813ea879926e`)
  - `AGUsageOverlay_v1.3.0_Windows.zip` (`1YGxL73_fGsZK-rUj_uaTBju11acYwIDc`, 566.9 KB)
  - `update_manifest.json` (`1kbgjR5OyxDfYLnX6Ft1F6fV_DrUM7Xj8`)
- **`versions/`** (`1f7-hW83vX4j6KnOTxJf6TSaOc_uFQ1Nl`):
  - `v1.0.0/` (`1m7xYM4T3K9i127K6K1ZODIqhE0d-i48c`): Setup + Windows.zip
  - `v1.0.1/` (`1GuI6GCJET2tBYY6CFh6irY5IBcT0Ntir`): Setup + Windows.zip
  - `v1.1.0/` (`1MGMguoEx9_92wsmSf1S2a7SHAB_7eX5u`): Setup + Windows.zip
  - `v1.2.0/` (`1-tR7Q52BkLloANIIXWo9HthvJMoTZGYQ`): Setup + Windows.zip

## Causas raíz resueltas en v1.3.0
1. **Pérdida de TopMost:** fuga en contador de suspensión al abrir el menú con clic derecho (separado en flag idempotente para menú y contador para diálogos), guardia `WM_WINDOWPOSCHANGING`, watchdog Z-order cada 500 ms, restauración tras arrastrar/redimensionar/DPI/desbloqueo de sesión, `WM_CAPTURECHANGED` y límite de 1.5 s en `KeyboardHook`.
2. **Proyecto seguía como "activo" al terminar:** firma FNV-1a sobre WAL, lectura de `steps.status` / `step_payload` protobuf campo 4, detección de `task.md` completo, `ask_question` y fin de turno en `transcript.jsonl`, con estados visuales cian / verde / ámbar / gris.

## Verificación
- `dotnet build` (`net48` + `net8.0`) y `installer/build.sh`: 0 errores, 0 advertencias.
- `dotnet test tests/AgUsage.Tests -c Release`: **74/74 aprobadas** (re-ejecutado tras configurar `UpdateFeedUrl`).
- Wine QA X11 (`qa130_*`, `diag_*`): transición en tiempo real Running → Completed, arrastre, minimizado/restaurado y menú clic derecho, cero `error.log`.

## Configuración del entorno (sincronizada 2026-12-29)
- `AGENTS.md` alineado a **`smart-model-router v2.3.0`** (Piloto Automático 5 patrones, escalera 6 peldaños, badge `non_direct`, `Command Guardrail`, Security Gate y reglas no-programador) y **`antigravity-skills v2.0.1`** (22 skills / 6 categorías, `ingenieria-software-cero-crasheos`, `seguridad-desarrollo-y-auditoria`, modo híbrido de `respaldo-automatico-aprendizajes`).
- `.agents/environment.json` validado idéntico a `.agents/environment.json.template` (`v2.3.0`); clona automáticamente `smart-model-router v2.3.0` en Remote Agents.
- Mantenimiento exclusivo de configuración y respaldos (código fuente y binarios `v1.3.0` sin modificaciones).
