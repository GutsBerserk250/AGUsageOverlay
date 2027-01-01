# IDEAS Y DECISIONES — AG Usage Overlay

Sync: AGUsageOverlay v1.4.1 | agy v1.6.7 | ecosystem v2.1.0/v2.4.0

## 1. Decisiones firmes (intocables salvo sesión `Arq ·`)
- **Estabilidad `TopMost`/Z-order de `v1.3.0`:** blindaje intacto; cero cambios especulativos.
- **Renderizado GDI+ sobre `UpdateLayeredWindow`:** `TextRenderingHint.AntiAliasGridFit` obligatorio (prohibido `ClearType`; bloques `using` en todos los recursos GDI+).
- **Tope de peso del binario:** `AGUsageOverlay.exe` debe mantenerse `< 600 KB` durante toda la línea `1.x`.
- **Regla `ShouldReappear`:** una tarjeta descartada solo reaparece en estados `Running` o `Waiting`.
- **Limpieza manual de finalizados:** en 1 clic (sin borrado automático por tiempo), con poda acotada de `50` entradas / `24 h` en `settings.json`.
- **`AGENTS.md` delgado en repo:** sin duplicar la regla global del ecosistema. Los 3 aprendizajes técnicos de `v1.4.1` (check de paridad pre-tag, copias SQLite seguras en `%TEMP%`, GDI+ `AntiAliasGridFit` + `using`) ya están integrados globalmente en `ingenieria-software-cero-crasheos` y no se duplican aquí.
- **Flujo documental unidireccional:** 4 `.md` canónicos en el repo, espejo único en la raíz de `H:\Mi unidad\Antigravity_Proyectos\AGUsageOverlay` + `SHA256SUMS.txt` vía `scripts/sync_cuaderno_drive.py` (sin `.gdoc` y sin editar directo en `H:\`).
- **Gobernanza de cierres y chats:** orden estándar de 5 pasos en todo cierre de versión y convención `Arq ·`, `Parche ·`, `Hotfix ·`.

## 2. Descartes registrados (con motivo técnico)
| Descarte | Motivo técnico |
| :--- | :--- |
| `ClearType` sobre `UpdateLayeredWindow` | Genera artefactos alfa en texto sobre superficie transparente. |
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

### Plantilla para nuevas ideas
- **Idea:** `<descripción breve>`
- **Problema que resuelve:** `<qué fricción o necesidad atiende>`
- **Restricciones a validar:** `<peso, DPI, TopMost, compatibilidad net48, seguridad>`
- **Versión candidata:** `<v1.x / v2.0.0 / Backlog>`
