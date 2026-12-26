# ESTADO_PROYECTO — AG Usage Overlay v1.2.0

**Actualizado:** 2026-12-26
**Estado:** Liberada versión **v1.2.0** con monitor en tiempo real de proyectos en ejecución y progreso de tareas, actualización local en vivo cada 2 s (configurable 1–15 s) sin bloqueos ni flicker, y cuota reactiva inteligente.

## Cambios v1.2.0
1. **Indicador y monitor en tiempo real de proyectos en ejecución (`ProjectActivityScanner.cs`):**
   - Escanea en modo 100 % solo-lectura con caché por `(mtime, tamaño)`:
     - Las 8 conversaciones SQLite más recientes (`.db` / `.db-wal`, conteo de `steps`, protobuf `TaskBoundaryResponse` / `update_steps` / `update_focus` y `trajectory_metadata_blob`).
     - Directorios `brain/` (`.gemini/antigravity/brain`, `antigravity-cli`, `antigravity-ide`, `jetski`): checklists de `task.md` (`- [x]`, `- [/]`, `- [ ]`) y cola de `.system_generated/logs/transcript.jsonl` (últimos 48 KB).
     - Opcionalmente `%APPDATA%\Antigravity\User\globalStorage\state.vscdb` (`trajectorySummaries`) para IDE.
   - Muestra tarjetas en vivo en la nueva sección **`PROYECTOS EN EJECUCIÓN`** (hasta 3 proyectos activos/recientes) con punto cian pulsante (animación suave a 2 FPS cuando hay ejecución activa), barra de progreso determinada (`completados/totales · %`) o pulso de actividad, título de tarea, acción en curso, tokens de la sesión y modelo activo. En reposo colapsa a una línea discreta.
   - En **modo minimizado (mini-barra)** muestra el proyecto activo y su progreso (`AGUsageOverlay 4/6 · G 38% · 30.70 M`) + tooltip de bandeja (`• N activo(s)`).
2. **Consumos y actividad en tiempo real sin crasheos (`UsageEngine.cs`):**
   - `RealtimePollSeconds` por defecto en **2 s** (configurable desde clic derecho → **`Actualización en vivo`**: `1 s`, `2 s`, `5 s`, `15 s`), `TokenDebounceDelay` reducido de 1500 ms a **350 ms**, y `FileSystemWatcher` extendido a directorios `brain/`.
   - Refresco reactivo de cuota (`agy usage --json`) cuando aumenta `TotalTokens` (con separación mínima de 10 s y ejecución estrictamente *single-flight* sin procesos duplicados), más `QuotaRefreshSeconds` reducido a **30 s** por defecto (opción rápida `15 s`).
   - Huella de cambios (*change fingerprinting*) para publicar al hilo UI únicamente cuando algo cambia realmente (cero flicker, mínimo CPU/memoria).
3. **Pulido visual detectado en QA:**
   - Eliminado glifo `▶` (que mostraba recuadro en fuentes sin fallback) en la mini-barra y tooltip de bandeja; estandarizado bullet `•` Latin-1.
   - Agregado toggle **`Mostrar actividad de proyectos`** en el menú contextual.

## Verificación v1.2.0
- `dotnet build src/AgUsage.Core -c Release` (`net48` + `net8.0`): 0 errores, 0 advertencias.
- `dotnet test tests/AgUsage.Tests -c Release`: **69/69 aprobadas** (64 previas + 5 pruebas nuevas en `ProjectActivityTests.cs`).
- `installer/build.sh` (`net48` + NSIS): 0 errores, 0 advertencias.
- Wine QA:
  - `--selftest` (`OK`) e inspección visual de `overlay_demo.png`, `overlay_minimized.png`, `overlay_compact.png` y `overlay_update_wide.png`.
  - Prueba en vivo con sesión sintética mutando `task.md` y `transcript.jsonl` durante la ejecución: transición automática `2/4 (50 %)` → `3/4 (75 %)` en ~2 s sin clic manual ni `error.log`.
  - Menú clic derecho verificado encima del overlay (`Actualización en vivo`, `Mostrar actividad de proyectos`, `Actualizaciones (v1.2.0)`).
  - Instalación silenciosa NSIS `/S` → ejecución en vivo → desinstalación silenciosa `/S` limpia y sin `error.log`.

## Entregables vigentes v1.2.0 (Google Drive — privados)
- Instalador directo: `AGUsageOverlay_Setup_1.2.0.exe` (ID `1rMmmm_6QlLCP2-_tmZ2nE0a6O65EBZZM`, 362.0 KB, SHA-256 `285328b675b81193c791ca9123baab8f42161b8153a8b93575682d4b32d891bb`)
- Paquete completo ZIP (Drive + recurso del proyecto): `AGUsageOverlay_v1.2.0_Windows.zip` (ID `1EVv1fTMqYQi973We7aJHlrOhqJa1Mkwv`, 557.1 KB, SHA-256 del ejecutable portable `2e505e3242f9127ca396c862e5fd8ac7bae2e1cbd44762e5082cadca9237f67d`)

## Historial breve
- **v1.1.0** (`47db593`): Fix z-order menú clic derecho, minimizar a mini-barra, redimensionar con mouse, `UpdateManager.cs` (`releases.json`, SHA-256, local `.exe`).
- **v1.0.1** (`54ebc56`): Fix `NullReferenceException` en `OverlayWindow.CreateParams` al arrancar en Windows 10.
- **v1.0.0** (`60770f0`): Versión inicial Windows 10/11 overlay + instalador NSIS.
