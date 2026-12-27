# AGENTS.md — AG Usage Overlay

Instrucciones automáticas para cualquier conversación que trabaje en este repositorio.

## Al iniciar cualquier tarea
1. Lee `ESTADO_PROYECTO.md` primero para conocer la versión vigente, causas raíz ya resueltas, arquitectura y enlaces de respaldo en Google Drive.
2. Verifica `git status` y `git log -n 5 --oneline`.

## Estándar de desarrollo y pruebas
- El código de `src/AgUsage.Core` debe compilar para **`net48` y `net8.0`** (sin `record`, `init` ni `Math.Clamp`).
- Antes de publicar o dar por terminada una tarea, ejecuta:
  - `dotnet test tests/AgUsage.Tests -c Release`
  - `installer/build.sh` (si se modificó UI, instalador o versión).
- No hagas cambios especulativos en áreas críticas (Win32 TopMost/Z-order, P/Invoke, SQLite, concurrencia, actualizador).

## Publicación y respaldo dual (GitHub + Google Drive)
1. Al cerrar una versión o fase importante:
   - Actualiza `ESTADO_PROYECTO.md`.
   - Haz commit y push a `origin master` (`https://github.com/GutsBerserk250/AGUsageOverlay`).
   - Sube el tag anotado `vX.Y.Z` para que GitHub Actions (`.github/workflows/release.yml`) compile, pruebe y publique el Release de actualización en **1 clic**.
2. Mantén respaldado en Google Drive (`Antigravity_Proyectos/AGUsageOverlay`):
   - `ESTADO_PROYECTO.md`
   - `AGENTS.md`
   - `01_Codigo_Fuente/` (código limpio y bundle si cambia de versión mayor/menor)
   - `02_Versiones_Actuales/` (versión vigente) y `versions/vX.Y.Z/` (histórico).
