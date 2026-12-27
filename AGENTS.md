# AGENTS.md — AG Usage Overlay

Instrucciones automáticas para cualquier conversación que trabaje en este repositorio.

## Al iniciar cualquier tarea
1. Lee `ESTADO_PROYECTO.md` primero para conocer la versión vigente, causas raíz ya resueltas, arquitectura y enlaces de respaldo en Google Drive.
2. Verifica `git status` y `git log -n 5 --oneline`.

## Enrutamiento automático de modelos (Smart Model Router v2.1.0)
- Prioridad innegociable: calidad, seguridad (`0 CRITICAL/HIGH` abiertos) y cero regresiones antes que ahorro.
- **Prohibido usar `Model: "inherit"`** en `invoke_subagent` cuando el chat principal esté en `Gemini Helium (Low)` para tareas `standard`, `elevated`, `critical` o `ultra`: pasa siempre `flash` o `pro` explícito (prevalece sobre el default `inherit` del entorno).
- **Asignación obligatoria (en planeación y ejecución):**
  - Diagnóstico de causa raíz, tiempo real/polling, SQLite/WAL, concurrencia, Win32 `TopMost`/Z-order, P/Invoke o núcleo `net48`/`net8.0` → **`pro`** (`deep-architect`, o `define_subagent` / `TypeName="self"` con `Model="pro"` si el especialista no está montado; **jamás `research` + `flash`**).
  - UI acotada / 1–3 archivos no críticos → **`flash`** (`quick-fixer` o `self` con `Model="flash"`).
  - Pruebas, compilación y QA (`dotnet test`, `installer/build.sh`, Wine X11) → **`flash`** (`verifier-gate` o `self` con `Model="flash"`).
  - **Security Gate obligatorio al cierre:** ejecutar `security_scan.py` en `PASS` (`0 CRITICAL/HIGH`) y revisión `security-auditor` (`pro`, solo lectura) si se tocó parsing, SQLite, concurrencia o seguridad.
- Si no aparece el badge `⚡ Smart Router` en la sesión, respeta igualmente esta matriz desde el turno 0 y consulta la skill `optimizacion-modelos-y-cuota` si requieres el detalle completo.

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
