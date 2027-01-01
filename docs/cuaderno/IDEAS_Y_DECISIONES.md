# IDEAS Y DECISIONES — AG Usage Overlay

Sync: AGUsageOverlay v1.5.0 | agy v1.6.7 | ecosystem v2.1.0/v2.4.0

## 1. Decisiones firmes (intocables salvo sesión `Arq ·`)
- **Estabilidad `TopMost`/Z-order de `v1.3.0`:** blindaje intacto; cero cambios especulativos.
- **Renderizado GDI+ sobre `UpdateLayeredWindow`:** `TextRenderingHint.AntiAliasGridFit` obligatorio (prohibido `ClearType` y prohibido `SetLayeredWindowAttributes`; bloques `using` en todos los recursos GDI+).
- **Tope de peso del binario:** `AGUsageOverlay.exe` debe mantenerse `< 600 KB` durante toda la línea `1.x`.
- **Fuente única de versión (`v1.5.0`):** `<Version>` en `AgUsage.Overlay.csproj` validada contra `Models.cs` y tag `vX.Y.Z` tanto en `.github/workflows/release.yml` como en `installer/build.sh` y `AGUsageOverlay.nsi` (`!ifndef APP_VERSION`).
- **Copias SQLite seguras (`v1.5.0`):** centralizadas en `SqliteTempCopyHelper` (`128 MiB`, `TempBaseDir`, anti-`ReparsePoint`, `CleanupStaleTempDirs`).
- **Renderizado DPI determinista (`v1.5.0`):** `DpiScaleMath`, `SetResolution(96f, 96f)`, `GraphicsUnit.Pixel` y `AntiAliasGridFit`.
- **Banner inteligente accionable (`v1.5.0`):** `UpdateBannerPolicy`, referencia `agy 1.6.7`, prioridad `Overlay > Agy` y descarte independiente por versión en `settings.json`.
- **Interacción HUD no intrusiva (`v1.5.0`):** `Snap-to-Edge` multimonitor (`WorkingArea`, bypass `Alt`), `Click-through` volátil con `Ctrl+Alt+T` vía `RegisterHotKey` (sin tocar `KeyboardHook.cs`) y `SWP_NOZORDER`, `Hover-to-Peek` vía `UpdateLayeredWindow`.
- **Regla `ShouldReappear`:** una tarjeta descartada solo reaparece en estados `Running` o `Waiting`.
- **Limpieza manual de finalizados:** en 1 clic (sin borrado automático por tiempo), con poda acotada de `50` entradas / `24 h` en `settings.json`.
- **`AGENTS.md` delgado en repo:** sin duplicar la regla global del ecosistema. Los 3 aprendizajes técnicos de `v1.4.1` (check de paridad pre-tag, copias SQLite seguras en `%TEMP%`, GDI+ `AntiAliasGridFit` + `using`) ya están integrados globalmente en `ingenieria-software-cero-crasheos` y no se duplican aquí.
- **Flujo documental unidireccional:** 4 `.md` canónicos en el repo, espejo único en la raíz de `H:\Mi unidad\Antigravity_Proyectos\AGUsageOverlay` + `SHA256SUMS.txt` vía `scripts/sync_cuaderno_drive.py` (sin `.gdoc` y sin editar directo en `H:\`).
- **Gobernanza de cierres y chats:** orden estándar de 5 pasos en todo cierre de versión y convención `Arq ·`, `Parche ·`, `Hotfix ·`.

## 2. Descartes registrados (con motivo técnico)
| Descarte | Motivo técnico |
| :--- | :--- |
| `ClearType` sobre `UpdateLayeredWindow` | Genera artefactos alfa en texto sobre superficie transparente. |
| `SetLayeredWindowAttributes` sobre ventana `UpdateLayeredWindow` | Corrompe el canal alfa por píxel `AC_SRC_ALPHA`. |
| `GraphicsUnit.Point` sin `SetResolution(96f, 96f)` en `Bitmap` GDI+ | Provoca doble escalado de fuentes en monitores 125%/150%. |
| Persistir `ClickThrough = true` entre reinicios | Riesgo de dejar al usuario bloqueado al arrancar. |
| Versiones hardcodeadas en `AGUsageOverlay.nsi` / `build.sh` | Causa raíz de los fallos de GitHub Actions en `v1.4.0`/`v1.4.1`. |
| Borrado automático por tiempo de tareas finalizadas | Pérdida de visibilidad; sustituido por limpieza manual en 1 clic + poda `50 / 24 h`. |
| Duplicar reglas globales del ecosistema en `AGENTS.md` | Provocó colisión de versiones (`v2.3` vs `v2.4.0`). |
| Editar `.md` en Google Drive o usar `.gdoc` | Rompe la fuente única de verdad en Git. |
| Subcarpeta separada para `.md` dentro de `H:\` | Dejaría copias huérfanas antiguas en la raíz de `H:\`. |
| Migración a `.NET 8` / Mica / Acrylic dentro de `1.x` | Rompería el tope `< 600 KB` y el foco de `net48`; diferido a `Arq · v2.0.0`. |

## 3. Incubadora de ideas futuras
### Evaluación `v2.0.0` (en cola para `Arq · v2.0.0`)
- **Idea:** Migración a `.NET 8+` y materiales nativos de Windows 11 (Mica / Acrylic).
- **Problema que resuelve:** Integración visual nativa con Windows 11 y modernización del runtime.
- **Restricciones a validar:** Peso portable vs `AGUsageOverlay.exe < 600 KB`, consumo de memoria en segundo plano y paridad de estabilidad `TopMost`/Z-order.
- **Versión candidata:** `v2.0.0`.

### Backlog opcional de endurecimiento `LOW` (Security Gate `v1.5.0`)
- Pinning SHA de GitHub Actions en `.github/workflows/release.yml`, ruta absoluta `$SYSDIR\taskkill.exe` en `installer/AGUsageOverlay.nsi`, y `is_junction` + escritura atómica en `scripts/sync_cuaderno_drive.py`.

### Plantilla para nuevas ideas
- **Idea:** `<descripción breve>`
- **Problema que resuelve:** `<qué fricción o necesidad atiende>`
- **Restricciones a validar:** `<peso, DPI, TopMost, compatibilidad net48, seguridad>`
- **Versión candidata:** `<v1.x / v2.0.0 / Backlog>`
