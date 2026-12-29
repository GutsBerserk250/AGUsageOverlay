# AGENTS.md — AG Usage Overlay

Instrucciones automáticas para cualquier conversación que trabaje en este repositorio.

## Al iniciar cualquier tarea
1. Lee `ESTADO_PROYECTO.md` primero para conocer la versión vigente, causas raíz ya resueltas, arquitectura y enlaces de respaldo en Google Drive. Pasa a cada subagente solo su archivo y rango de líneas (`StartLine`/`EndLine`).
2. Verifica `git status` y `git log -n 5 --oneline`.

## Enrutamiento automático de modelos (Smart Model Router v2.3.0 + antigravity-skills v2.0.1)
- Prioridad innegociable: **calidad, seguridad (`0 CRITICAL/HIGH` abiertos) y cero regresiones antes que ahorro**.
- **Piloto Automático (`PreInvocation`, 0 tokens en `DIRECT`, `echo_badge_in_reply: "non_direct"`):**
  - `DIRECT` → resuelve en 1 hilo en **`Gemini Helium (Low)`** (sin lanzar agentes).
  - `SUBAGENT_PRO` → delega a `deep-architect` (`pro`) o `security-auditor` (`pro`, solo lectura).
  - `PARALLEL_SUBAGENTS` → despacha en paralelo con `invoke_subagent` (sin `/swarm`).
  - `AUTO_SWARM` → **autorización explícita** para lanzar `swarm` (2–4 workers, archivos disjuntos, `swarm kill` al cerrar).
  - `RUN_WORKFLOW` → usa `/run-workflow` con `workflows/smart_parallel_router.py` (`v2.3.0`).
  - En toda intervención no directa, repite verbatim el badge `⚡ **Smart Router v2.3**` devuelto por `PreInvocation`. Si no aparece el badge en la sesión, respeta igualmente esta matriz desde el turno 0.
- **Escalera Google AI Pro (`invoke_subagent` | `/swarm` | especialista):**
  - `trivial` *(solo lectura/inventario puro, nunca bugs)* → `flash_lite` | `Gemini Helium (Low)` | `scout-lite`.
  - `standard` *(UI/cambios acotados en 1–3 archivos no críticos)* → `flash` | `Gemini Helium (Medium)` | `quick-fixer`.
  - `verifier` *(pruebas `dotnet test`, `installer/build.sh`, Wine X11, QA)* → `flash` | `Claude Sonnet 5.5 (Medium)` *(fallback `Gemini Helium (High)`)* | `verifier-gate`.
  - `elevated` *(multi-archivo >3 o ambiguo)* → `pro` | `Gemini Neon (Medium)` | `deep-architect`.
  - `critical` *(diagnóstico de causa raíz, tiempo real/polling, SQLite/WAL, concurrencia, Win32 `TopMost`/Z-order, P/Invoke, núcleo `net48`/`net8.0`, parsers, async, timers, watchers, file-locks, IPC, WinForms, webhooks/API clients o seguridad)* → `pro` | `Gemini Neon (High)` | `deep-architect` / `security-auditor`.
  - `ultra` *(arquitectura mayor, crashes/causa raíz, race conditions/deadlocks)* → `pro` | `Gemini Carbon (High)` | `deep-architect`.
- **Candados, Precedencia, Circuit Breaker y Security Gate:**
  - **Prohibido usar `Model: "inherit"`** en `invoke_subagent` cuando el chat principal esté en `Gemini Helium (Low)` para tareas `standard`, `elevated`, `critical` o `ultra`: pasa siempre `flash` o `pro` explícito (prevalece sobre el default `inherit` del entorno).
  - **Fallback en Remote Agents:** si los especialistas no aparecen en `<subagents>`, usa `define_subagent` o `TypeName="self"` con `Model="pro"` / `"flash"` explícito (**jamás `research` + `flash`** para causa raíz o fallos en tiempo real).
  - **Modo Planeación:** todo plan debe respetar esta escalera con peldaño, especialista y modelo explícito e incluir el **Security Gate** al cierre.
  - **Zona Crítica y Circuit Breaker:** prohibido editar Zona Crítica directamente desde modelo ligero (`PreToolUse → deny`). 1er fallo ligero → `Gemini Neon (High)` / `pro`; 2do fallo tras `Neon` → `Gemini Carbon (High)` o `Claude Opus 5.5 (High)`.
  - **Security Gate obligatorio al cierre:** ejecutar `security_scan.py` en `PASS` (`0 CRITICAL/HIGH`) y revisión de solo lectura con `security-auditor` (`pro`) si se tocó parsing, SQLite, P/Invoke, concurrencia, actualizador o seguridad.
- **Skills canónicas (`antigravity-skills v2.0.1` · 22 skills / 6 categorías, `max_suggested_skills: 2`):**
  - Única Always-On: `optimizacion-modelos-y-cuota` (`v2.3.0`).
  - Por evento para este repositorio (`diseno_software` y `_transversal`): `ingenieria-software-cero-crasheos`, `seguridad-desarrollo-y-auditoria`, `integracion-apis-webhooks-automatizacion` (feeds/clientes HTTP) y `respaldo-automatico-aprendizajes` (**modo híbrido**: actualiza `ESTADO_PROYECTO.md` local automáticamente y propone **`¿Lo guardo?`** antes de editar skills globales).
- **Protección para usuario no-programador y Escudo de Comandos (`PreToolUse → run_command`):**
  - **Explicación previa en español (2 líneas):** antes de modificar/borrar archivos, instalar paquetes, hacer `git push` o contactar APIs/webhooks externos, escribe 2 líneas simples: *(1) qué hará y qué carpeta/recurso toca*, y *(2) si es Reversible (deshacible con Git) o Irreversible*.
  - **Punto de guardado en Git:** antes de editar código funcional, verifica un commit limpio previo (o rama `wip/...`) para revertir en 1 paso.
  - **Cero envíos de escritura a producción sin permiso explícito:** prohibido enviar `POST`/`PUT`/`PATCH`/`DELETE` a APIs o webhooks productivos sin mostrar antes destino + payload y recibir confirmación; prueba primero en local.
  - **Escudo de Comandos (`command_guardrail`):** respeta los bloqueos automáticos sobre comandos destructivos, otras unidades de disco, lectura de secretos y escrituras en `.gemini/config`/`.gemini/skills`; ante un bloqueo, propón una alternativa segura y reversible en español.
  - **Cierre comprensible:** al entregar cambios, resume en lenguaje claro qué cambió y cómo volver atrás si el usuario lo desea.

## Estándar de desarrollo y pruebas
- El código de `src/AgUsage.Core` debe compilar para **`net48` y `net8.0`** (sin `record`, `init` ni `Math.Clamp`).
- Antes de publicar o dar por terminada una tarea, ejecuta:
  - `dotnet test tests/AgUsage.Tests -c Release`
  - `installer/build.sh` (si se modificó UI, instalador o versión).
  - `security_scan.py` en `PASS` (`0 CRITICAL/HIGH`).
- Sigue `ingenieria-software-cero-crasheos` (contratos, nulos, timeouts, file-locks, UTF-8, Escritorio real dinámico en Windows y smoke test real obligatorio — prohibido cerrar solo con mocks).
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
