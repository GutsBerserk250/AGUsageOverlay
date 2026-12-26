# ESTADO_PROYECTO — AG Usage Overlay v1.1.0

**Actualizado:** 2026-12-26
**Estado:** Liberada versión **v1.1.0** con auto-actualizador + monitor de versiones Antigravity, minimizar a mini-barra flotante, redimensionamiento con mouse y corrección definitiva del menú contextual clic derecho encima del overlay (y 5 bugs adicionales).

## Cambios v1.1.0
1. **Fix z-order menú clic derecho y diálogos:** `OverlayWindow.SetTopMostSuspended(bool)` baja temporalmente el overlay a `HWND_NOTOPMOST` al abrirse `ContextMenuStrip` o cualquier diálogo (`OpenFileDialog`, `UpdateDialogs`, `MessageBox`), mientras el menú y todos sus submenús en cascada se promueven a `HWND_TOPMOST` + `SetForegroundWindow`. Verificado en vivo en Wine haciendo clic derecho sobre el overlay, cruzando un tick de 1 s y ejecutando *"Minimizar (mini-barra)"* directamente desde el menú.
2. **Minimizar a mini-barra flotante:** botón `−` en encabezado, doble clic en encabezado o menú contextual → mini-píldora flotante en vivo (`G % · C % · tokens`) con botones `▢` (restaurar) y `×` (ocultar).
3. **Redimensionamiento con mouse:** bordes izquierdo/derecho ajustan `OverlayWidth` (`260–680 px`) manteniendo el borde opuesto anclado; esquinas inferiores escalan proporcionalmente (`75–180 %`); grip visual discreto en esquina inferior derecha + *"Restablecer tamaño y posición"*.
4. **Actualizaciones y seguimiento de versiones de Antigravity (`UpdateManager.cs`):**
   - Consulta `https://antigravity.google/api/releases.json` + `agy --version` local (cada 6 h y bajo demanda) e informa si hay nueva versión de `agy`, nueva versión de Antigravity App/modelos o versión más nueva que `TestedAgyVersion = 1.5.30`.
   - Soporta feed remoto HTTPS configurable (custom `update_manifest.json` o GitHub Releases API) con verificación **SHA-256** + descarga con barra de progreso + actualización silenciosa `/S` con relanzamiento automático.
   - Carga/guardado dinámico de alias de modelos (`%APPDATA%\AGUsageOverlay\model_aliases.json`) para soportar futuros modelos sin recompilar.
   - Opción *"Instalar actualización desde archivo (.exe)…"* para actualizaciones locales en 1 clic.
5. **Otros bugs corregidos:** `RefreshNow()` ya no queda bloqueado por el cooldown de 15 s; `HasSavedPosition` soporta coordenadas negativas multimonitor; elipsis segura en título estrecho; `TLS 1.2` forzado en `.NET 4.8`.

## Verificación
- `dotnet build src/AgUsage.Core -c Release` (`net48` + `net8.0`): 0 errores, 0 advertencias.
- `dotnet test tests/AgUsage.Tests -c Release`: **64/64 aprobadas**.
- `installer/build.sh` (`net48` + NSIS): 0 errores, 0 advertencias.
- Wine QA: `--selftest` (todas las variantes inspeccionadas visualmente), clic derecho en vivo sobre overlay + clic real en *"Minimizar (mini-barra)"* + `"Minimized":true` persistido + cero `error.log`, instalación/ejecución/desinstalación NSIS `/S` OK.

## Entregables vigentes v1.1.0 (Google Drive)
- Instalador directo: `AGUsageOverlay_Setup_1.1.0.exe` (ID `1_Y1-SKkTZB38xJ00CioKZhsYYc-7Jt3y`, 351.8 KB, SHA-256 `2bbf8e9cd1c0ce1416d8082435db4c3d3c486ec5794d4fe71c712d4440481970`)
- Paquete completo ZIP (Drive + recurso del proyecto): `AGUsageOverlay_v1.1.0_Windows.zip` (ID `1q7MvS6MRK6MGdzN2eow0j8x_ulOvjbRj`, 535.1 KB, SHA-256 `938b62ee421be945b959aa4feaaadc3ebc0114ebbcaa004ef92b5b6bbb31866a`) — incluye instalador, portátil, `update_manifest.json` plantilla y `LEEME.txt`.
