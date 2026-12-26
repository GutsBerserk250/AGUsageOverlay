# ESTADO_PROYECTO — AG Usage Overlay v1.3.0

**Actualizado:** 2026-12-26
**Estado:** Liberada versión **v1.3.0** con corrección definitiva de ventana siempre encima (*TopMost* blindado con watchdog Z-order) y detección en tiempo real de proyectos **en ejecución / esperando / finalizado / detenido**.

## Causas raíz resueltas en v1.3.0
1. **Pérdida de TopMost (ventana se iba detrás de otras apps):**
   - **Causa raíz:** fuga en el contador de suspensión de TopMost al abrir el menú con clic derecho (se incrementaba doble en `ShowContextMenuAt` + `Opening` y solo decrementaba una vez en `Closed`), dejando el overlay permanentemente en `HWND_NOTOPMOST`. Además faltaba watchdog de orden Z, `ApplyClickThroughStyle` usaba `IntPtr.Zero` en vez de `HWND_TOPMOST` y la pérdida de captura al arrastrar podía dejar operaciones abiertas.
   - **Corrección (`TrayController.cs`, `Program.cs`, `OverlayWindow.cs`, `NativeMethods.cs`, `KeyboardHook.cs`):**
     - Separación en flag idempotente `onMenuSuspendTopMost` y contador `onDialogSuspendTopMost`, con autorreparación vía `isTopMostSuspensionAllowed`.
     - Guardia en `WM_WINDOWPOSCHANGING` que fuerza `HWND_TOPMOST` mientras el overlay es visible y no está suspendido.
     - Watchdog `_topMostWatchdog` cada 500 ms (`IsObscuredInZOrder()` recorriendo `GW_HWNDPREV` e ignorando PID propio, menús `#32768`, tooltips y barra de tareas).
     - Re-afirmación de `HWND_TOPMOST` tras arrastrar, redimensionar, cambiar DPI/pantalla y al desbloquear sesión (`SystemEvents.SessionSwitch`).
     - `WM_CAPTURECHANGED` para cerrar/cancelar arrastres y guard de 1.5 s en `KeyboardHook` para evitar repeticiones colgadas.
2. **Proyecto quedaba marcado como "activo" después de terminar:**
   - **Causa raíz:** no se leían estados terminales en SQLite `steps.status` / `step_payload`, la cola de `transcript.jsonl` no distinguía respuesta final sin tool calls ni `ask_question`, el WAL NTFS podía no invalidar caché si la escritura era *in-place*, y el texto de acción podía quedarse pegado en `"Ejecutando…"`.
   - **Corrección (`ProjectActivityScanner.cs`, `TokenScanner.cs`, `Models.cs`, `OverlayRenderer.cs`, `SelfTest.cs`):**
     - Nuevos estados `ProjectActivityStatus` (`Idle`, `Recent`, `Completed`, `Waiting`, `Running`).
     - Firma FNV-1a (`ComputeWalSignature`) sobre longitud y primeros/últimos 64 bytes del WAL.
     - Lectura de `steps.status` y protobuf campo 4 (`MapCortexStepStatus`: 1/2 = Running, 9 = Waiting, 3/4/5/6 = Done).
     - Detección de cierre en `task.md` (todos marcados), `transcript.jsonl` (última línea: respuesta sin tool calls, `finishReason: stop`, `notify_user`, `idle`/`done`, o `ask_question` → Waiting) y pasos terminales.
     - Tarjetas visuales diferenciadas: cian pulsante (`• N activo`), verde (`finalizado` · `Listo · N/N` · `"Tarea completada (N/N) · detenido"`), ámbar (`esperando`) y gris (`detenido`).

## Verificación v1.3.0
- `dotnet build src/AgUsage.Core -c Release` (`net48` + `net8.0`): 0 errores, 0 advertencias.
- `dotnet test tests/AgUsage.Tests -c Release`: **74/74 aprobadas** (incluye 6 pruebas nuevas en `ProjectActivityTests.cs`).
- `./installer/build.sh`: `dist/AGUsageOverlay.exe` (404,992 bytes) y `dist/AGUsageOverlay_Setup_1.3.0.exe` (374,722 bytes), 0 errores, 0 advertencias.
- `--selftest` (`OK`) e inspección visual de `overlay_demo.png`, `overlay_finished_idle.png`, `overlay_minimized.png`, `overlay_compact.png` y `overlay_update_wide.png`.
- **Wine QA en modo X11 (sin escritorio virtual), con Notepad a pantalla completa (1280×900):**
  - Capturas diagnósticas (`diag_1`–`diag_4`): overlay visible encima de Notepad antes y después de clics, menú clic derecho encima del overlay (`Actualizaciones (v1.3.0)`), y overlay sigue encima tras cerrar el menú y volver a clicar Notepad.
  - QA extendida en vivo (`qa130_*`):
    - Transición en tiempo real **Running (`2/3 · 67 %`, `• 1 activo`) → Completed (`Listo · 3/3`, `finalizado`, `"Tarea completada (3/3) · detenido"`)** al mutar `task.md` y `transcript.jsonl` en ~4 s sin clic manual.
    - Arrastre `-250, +40` sobre Notepad y clic en Notepad: permanece encima.
    - Minimizado por menú contextual a mini-barra (38 px) y clic en Notepad: permanece encima.
    - Doble clic en mini-barra: restaura panel completo en la posición arrastrada encima de Notepad.
    - **Cero `error.log`**.
  - *Nota honesta:* Wine/Xvfb no ejecuta un gestor de ventanas real de Windows 10/11 (DWM/Alt+Tab/pantalla completa exclusiva), por lo que se recomienda confirmar TopMost en uso diario real en Windows 10.

## Entregables vigentes v1.3.0 (Google Drive — privados)
- Instalador directo: `AGUsageOverlay_Setup_1.3.0.exe` (ID `1gWvYTzRn_dDfywlP9pVaG8Ma3ejFGh88`, 365.9 KB / 374,722 bytes, SHA-256 `ada5ff0d015328fe68e84502bed18b07627d583184914a2cb579813ea879926e`)
- Paquete completo ZIP (Drive + recurso del proyecto): `AGUsageOverlay_v1.3.0_Windows.zip` (ID `1YGxL73_fGsZK-rUj_uaTBju11acYwIDc`, 566.9 KB / 580,545 bytes)
- Ejecutable portable `AGUsageOverlay.exe`: 404,992 bytes, SHA-256 `b50a9262f089853c7ddc7ebfc5aa86244e832c0fd2e6edb5d67b65119fe8b0d6`

## Historial breve
- **v1.2.0** (`da1cfec`): Monitor en tiempo real de proyectos y consumo cada 2 s + cuota reactiva.
- **v1.1.0** (`47db593`): Fix z-order menú clic derecho, minimizar a mini-barra, redimensionar con mouse, `UpdateManager.cs`.
- **v1.0.1** (`54ebc56`): Fix `NullReferenceException` en `OverlayWindow.CreateParams` al arrancar en Windows 10.
- **v1.0.0** (`60770f0`): Versión inicial Windows 10/11 overlay + instalador NSIS.
