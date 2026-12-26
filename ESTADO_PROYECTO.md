# ESTADO_PROYECTO — AG Usage Overlay v1.0.1

**Actualizado:** 2026-12-25
**Estado:** Corregido bug crítico de arranque (v1.0.0 → v1.0.1) y verificado en ejecución real en Wine (sin errores).

## Causa raíz v1.0.0 → Corrección v1.0.1
- En WinForms, `Control..ctor()` invoca la propiedad virtual `OverlayWindow.CreateParams` **antes** de que el constructor derivado asigne `_settings`. En v1.0.0, `if (_settings.ClickThrough)` lanzaba `NullReferenceException` al abrir y se cerraba antes de mostrar ventana ni bandeja.
- `--selftest` no lo detectaba porque solo invocaba `OverlayRenderer.Render` sin instanciar `OverlayWindow`.
- **Corrección:** `if (_settings != null && _settings.ClickThrough)` en `src/AgUsage.Overlay/OverlayWindow.cs`, versión subida a `1.0.1`, y validación de ejecución **real** en Wine (modo normal, segunda instancia, `--tray`, instalación silenciosa, ejecución desde carpeta instalada y desinstalación).

## Verificación v1.0.1
- Compilación Release `net48`: 0 errores, 0 advertencias.
- Wine arranque real (`AGUsageOverlay.exe`): ventana flotante visible en esquina superior derecha + ícono de bandeja, `error.log` ausente, segunda instancia sin caída, modo `--tray` vivo sin errores, instalador NSIS `/S` + arranque instalado + desinstalación `/S` OK.
- Pruebas unitarias previas: 54/54 (sin cambios en Core).

## Entregables vigentes v1.0.1 (Google Drive)
- Instalador directo: `AGUsageOverlay_Setup_1.0.1.exe` (ID `1qonZgTlGyS9j9JA5_T1WO63S1tVz2NOS`, 344,330 bytes, SHA-256 `0e7b4f6e8261fac61cc65225fc09e023a73ef9f8db80ed62bef9520096f5dc27`)
- Paquete completo ZIP (Drive + recurso del proyecto): `AGUsageOverlay_v1.0.1_Windows.zip` (ID `180S_YrLZxbduzT9BUNYtxui9UQ0VMMRd`, 511,246 bytes, SHA-256 `e63121d62a627878795a6f9b77cab605fc9619fc713f94872d9dc378e09f9d96`)
