# AGENTS.md — AG Usage Overlay

Sync: AGUsageOverlay v1.5.0 | agy v1.6.7 | ecosystem v2.1.0/v2.4.0

Instrucciones propias del repositorio `AGUsageOverlay`.

## Al iniciar cualquier tarea
1. Lee `ESTADO_PROYECTO.md` primero para conocer la versión vigente, métricas verificadas, causas raíz ya resueltas y el estado del respaldo en Google Drive. Pasa a cada subagente solo su archivo y rango de líneas (`StartLine`/`EndLine`).
2. Verifica `git status` y `git log -n 5 --oneline`.

## Ecosistema global
- El enrutamiento de modelos, la escalera de especialistas, el Security Gate y las protecciones de ejecución se rigen por la regla global única `smart-model-router v2.4.0` + `antigravity-skills v2.1.0` en `%USERPROFILE%\.gemini\config\plugins\smart-model-router\rules\AGENTS.md` (no duplicar aquí).

## Arquitectura y límites técnicos del repo
- `src/AgUsage.Core`: multi-target **`net48;net8.0`** (sin `record`, `init` ni `Math.Clamp`).
- `src/AgUsage.Overlay`: **`net48`** (`WinExe`, `Prefer32Bit=false`, binario final `AGUsageOverlay.exe`).
- **Tope duro de peso del binario:** `< 600 KB` durante toda la línea `1.x`.
- **Áreas críticas protegidas (cero cambios especulativos):**
  - Blindaje `TopMost`/Z-order (`v1.3.0`).
  - P/Invoke Win32.
  - `UpdateLayeredWindow` (`TextRenderingHint.AntiAliasGridFit`; prohibido `ClearType` y prohibido `SetLayeredWindowAttributes`; todo recurso GDI+ en `using`).
  - Copias SQLite de solo lectura (`SqliteTempCopyHelper`).
  - Concurrencia y actualizador en 1 clic.

## Comandos de validación del repositorio
- `dotnet test tests/AgUsage.Tests -c Release`
- `AGUsageOverlay.exe --selftest`
- `installer/build.sh` (cuando se modifique UI, instalador o versión)
- `security_scan.py` en `PASS` (`0 CRITICAL/HIGH`)

## Publicación y respaldo dual (GitHub + Google Drive)
1. **GitHub:** rama `master` (`https://github.com/GutsBerserk250/AGUsageOverlay`) con tags anotados `vX.Y.Z` que disparan `.github/workflows/release.yml`.
2. **Espejo unidireccional en Google Drive:** `H:\Mi unidad\Antigravity_Proyectos\AGUsageOverlay`, ejecutando `scripts/sync_cuaderno_drive.py` para copiar los 4 `.md` canónicos y generar `SHA256SUMS.txt`. Nunca editar `.md` directo en `H:\`, nunca usar `.gdoc` y nunca tocar carpetas de versiones previas (`01_Codigo_Fuente`, `02_Versiones_Actuales`, `versions`).

## Documentación canónica
- Contrato técnico del proyecto: `specs/CONTRACT.md`.
- Fuentes adicionales del Cuaderno `AG Usage Overlay`: `docs/cuaderno/PLAN_MAESTRO_Y_PROTOCOLO.md` y `docs/cuaderno/IDEAS_Y_DECISIONES.md`.
