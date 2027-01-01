# PLAN MAESTRO Y PROTOCOLO — AG Usage Overlay

Sync: AGUsageOverlay v1.4.1 | agy v1.6.7 | ecosystem v2.1.0/v2.4.0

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

## 3. Bloque 2 — Hoja de ruta completa `v1.5.0`
> **Requisito de arranque:** `v1.5.0` iniciará con **Fase 0 técnica de solo lectura sobre código**.

1. **Banner inteligente de actualizaciones:**
   - Subir la referencia `"1.5.30"` a `"1.6.7"`.
   - Mostrar el banner naranja únicamente ante una actualización accionable (`agy local < oficial` o nueva versión del overlay).
   - Agregar descarte por versión en 1 clic (`×`) persistido en `settings.json` con retrocompatibilidad.
2. **Cierre del hallazgo `MEDIUM` preexistente:**
   - Endurecer `WithReadOnlySqlite` / `CopyFileShared` en `ProjectActivityScanner.cs` (`2718-2762`).
   - Auditar cualquier otro llamador de copias SQLite/temporales del repo y unificar con los helpers endurecidos de `ConversationDbReader.cs` (`MaxSqliteCopyBytes`, `TempBaseDir`, `CleanupStaleTempDirs`).
3. **Escalado y nitidez DPI (`net48`):**
   - Evaluar e implementar DPI awareness limpio para monitores al **100%, 125% y 150%** (incluyendo multimonitor).
   - Garantizar alineación exacta entre `UpdateLayeredWindow`, fuentes GDI+ y áreas `HitTest`/arrastre sin romper `< 600 KB`.
4. **Interacción HUD:**
   - **Click-through** (`WS_EX_TRANSPARENT`) con salidas de escape seguras (atajo global + menú en bandeja + estado reiniciable al abrir la app).
   - **Snap-to-Edge** respetando multimonitor y barra de tareas.
   - **Hover-to-Peek** resolviendo explícitamente el conflicto Win32 con `WS_EX_TRANSPARENT` (que deja pasar `WM_MOUSEMOVE`).
   - **Requisito innegociable:** cero regresiones en la estabilidad `TopMost`/Z-order de `v1.3.0`.
5. **Fix de GitHub Actions (*Build & Release*):**
   - Diagnosticar causa raíz y corregir los workflows fallidos de `v1.4.0` y `v1.4.1`.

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
