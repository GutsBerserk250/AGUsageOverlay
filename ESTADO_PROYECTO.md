# ESTADO_PROYECTO — AG Usage Overlay v1.4.0 (local, pendiente prueba en vivo)

**Actualizado:** 2026-12-29
**Estado:** Completadas y verificadas en local las **Fases 0–5** (pendiente prueba en vivo por el usuario antes de `git push`, tag y respaldo en Google Drive):
- **Fase 1 (`d2bc301`, tests Windows `1b8b667`):** Corrección crítica de detección en tiempo real (soporte real `transcript.jsonl`, caché de cabecera `64 KB` para `workspaceUris`/`sender`, cola `256 KB` UTF-8 segura, `SQLITE_READONLY`/`SQLITE_IOERR` en fallback de solo lectura, firma WAL con 5 frames intermedios, `MaxHotDbProbes`, `BuildActivityFingerprint` completo y `FileSystemWatcher.Error` + `InternalBufferSize = 64 KB`).
- **Fase 2 (`8ba7133`):** Monitor compacto de actividad de Antigravity (correlación bidireccional `parentUuid ↔ childUuid`, herencia de `workspaceUris`/`ProjectName`, modelo y tier real vía `ModelNames.SplitBaseAndTier` sin mocks, máx. 2 proyectos y 3 filas de agente por proyecto, visible incluso con `"Compact": true`).
- **Fase 3 (`ad467f6`):** Indicador visual en barra flotante semi-minimizada (`Running` cian `#38BDF8` con respiración suave ~4.5 FPS, `Waiting` ámbar `#F59E0B` fijo, `Completed`/`Idle` neutro `#9AA0A6` fijo) con `_animTimer` dedicado (`220` ms) que ejecuta `Stop()` inmediato sin `Running` o al ocultar/arrastrar. `TopMost`/Z-order blindado en `v1.3.0` sin cambios.
- **Fase 4 (QA integral):** `dotnet test tests/AgUsage.Tests/AgUsage.Tests.csproj -c Release --nologo` → **120/124 aprobadas** (únicas 4 fallas esperadas de `/bin/chmod` en `ProviderAndEngineTests.cs`); `dotnet build src/AgUsage.Overlay/AgUsage.Overlay.csproj -c Release --nologo` → **0 errores, 0 advertencias**; `--selftest` → **OK**, `error.log = False`.
- **Fase 5 (Security Gate):** `security_scan.py` → **`PASS | archivos=65 | CRITICAL=0 HIGH=0 MEDIUM=0`**; `security-auditor` (`pro`, solo lectura) → **`PASS` (`0 CRITICAL`, `0 HIGH`, 4 `MEDIUM` de endurecimiento opcional para próxima iteración)**.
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
