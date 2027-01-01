# PLAN MAESTRO Y PROTOCOLO — AG Usage Overlay

Sync: AGUsageOverlay v1.5.0 | agy v1.6.7 | ecosystem v2.1.0/v2.4.0

## 1. Arquitectura del Cuaderno `AG Usage Overlay`
Las **4 fuentes `.md` canónicas** viven en el repositorio Git como fuente única de verdad (cero duplicados):

| # | Fuente `.md` | Ruta en el repo | Rol |
| :---: | :--- | :--- | :--- |
| 1 | `AGENTS.md` | `AGENTS.md` | Reglas propias del repo y referencia al ecosistema global |
| 2 | `ESTADO_PROYECTO.md` | `ESTADO_PROYECTO.md` | Línea base verificada, métricas y estado actual |
| 3 | `PLAN_MAESTRO_Y_PROTOCOLO.md` | `docs/cuaderno/PLAN_MAESTRO_Y_PROTOCOLO.md` | Hoja de ruta, protocolo y orden de cierres |
| 4 | `IDEAS_Y_DECISIONES.md` | `docs/cuaderno/IDEAS_Y_DECISIONES.md` | Decisiones firmes, descartes e incubadora |

**Flujo estrictamente unidireccional:**
`Repo Git (master)` → `H:\Mi unidad\Antigravity_Proyectos\AGUsageOverlay` (raíz + `SHA256SUMS.txt` vía `scripts/sync_cuaderno_drive.py`) → `Cuaderno Gemini Web`

- Nunca editar `.md` directamente en `H:\`.
- Nunca usar archivos `.gdoc`.
- Nunca tocar carpetas de versiones previas (`01_Codigo_Fuente`, `02_Versiones_Actuales`, `versions`).

## 2. Convención de chats y disciplina de trabajo
- **Nomenclatura de chats:**
  - `Arq · [Tema]` — diseño, decisiones arquitectónicas o evaluación de versiones mayores.
  - `Parche · vX.Y.Z` — desarrollo por fases de una versión planificada.
  - `Hotfix · vX.Y.Z` — corrección puntual y acotada en producción.
- **Disciplina operativa:**
  - Ejecución por **lotes cortos** con punto de control y aprobación antes de avanzar.
  - **Diagnóstico de solo lectura primero** (Fase 0) antes de editar código o configuración.
  - **Candado anti-bucles:** máximo 2 intentos ante cualquier fallo; si persiste, detenerse y reportar causa raíz completa sin recortar trazas.
  - **Cobertura completa** sin recortar esquinas.
  - **Separación estricta de turnos:** nunca mezclar preguntas de aprendizaje (`¿Lo guardo?`) con permisos de `git push` o despliegues.

## 3. Bloque 2 — `v1.5.0` (Completado y cerrado)
> **Estado:** Completado y cerrado (**`tag v1.5.0`**, **`commit 27e6f89`**, **`297/297` pruebas**, **`476.0 KB`**, **`0 CRITICAL/HIGH/MEDIUM`**).

1. **Fix de GitHub Actions (*Build & Release*):** fuente única de versión desde `AgUsage.Overlay.csproj`, paridad `.csproj` ↔ `Models.cs` ↔ tag, `AGUsageOverlay.nsi` con `!ifndef APP_VERSION` y `workflow_dispatch` validado en verde (`2afac5a`).
2. **Cierre del hallazgo `MEDIUM` SQLite:** unificación en `SqliteTempCopyHelper.cs` (`128 MiB`, `TempBaseDir`, anti-`ReparsePoint`, `CleanupStaleTempDirs`, prefijo `ag-act-`) eliminando `CopyFileShared` sin cota (`df8f712`).
3. **Escalado y nitidez DPI (`net48`):** `DpiScaleMath.cs`, `SetResolution(96f, 96f)` + `GraphicsUnit.Pixel` (cero doble escalado), alineación `uiScale * _dpiScale` y `--selftest` multi-DPI 100%/125%/150% (`9bb7f40`).
4. **Banner inteligente de actualizaciones:** referencia `agy 1.6.7`, `UpdateBannerPolicy.cs` (prioridad `Overlay > Agy`, semver estricto) y botón `×` con descarte independiente por versión en `settings.json` (`1618b71`).
5. **Interacción HUD sin regresiones `TopMost`:**
   - **Snap-to-Edge** multimonitor respetando barra de tareas (`WorkingArea`, bypass `Alt`) (`75c46ef`).
   - **Click-through** (`WS_EX_TRANSPARENT`) volátil (`false` al arrancar) con `SWP_NOZORDER` y `Ctrl+Alt+T` vía `RegisterHotKey` sin tocar `KeyboardHook.cs` (`80a649b`).
   - **Hover-to-Peek** vía `UpdateLayeredWindow` (`SourceConstantAlpha`, cero `SetLayeredWindowAttributes`) (`783cf22`).

## 4. Bloque 3 — `v2.0.0` (evaluación arquitectónica futura)
A evaluar en un chat **`Arq · v2.0.0`** tras cerrar `v1.5.0`:
- Migración de `.NET Framework 4.8` a `.NET 8+`.
- Materiales nativos de Windows 11 (**Mica / Acrylic**).
- Contraste explícito de beneficios de UI/rendimiento contra el peso portable actual (`< 600 KB`).

## 5. Orden estándar obligatorio de 5 pasos en todo cierre de versión
1. Bump de versión (con check de paridad `AppVersion` / `.csproj` / tag) + pruebas (`dotnet test`, `--selftest`, peso `< 600 KB`) + Security Gate (`security_scan.py` en `PASS` + `security-auditor`).
2. Actualizar los `.md` locales con el nuevo encabezado `Sync:`.
3. Tag anotado + `git push` + espejo unidireccional seguro a `H:\` vía `scripts/sync_cuaderno_drive.py` con `SHA256SUMS.txt`.
4. Retrospectiva verificable en solo lectura (Learning Gate en 2 cubetas, en turno separado).
5. Refrescar las 4 fuentes `.md` en el Cuaderno Gemini Web (~30 s manual).
