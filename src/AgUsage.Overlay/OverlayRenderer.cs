using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using AgUsage.Core;

namespace AgUsage.Overlay
{
    public enum OverlayHoverTarget
    {
        None = 0,
        Minimize,
        Close,
        UpdateBanner,
        UpdateBannerDismiss,
        ClearCompleted,
        DismissProject,
    }

    public sealed class DismissProjectHit
    {
        public string SessionId { get; set; } = "";
        public Rectangle Rect { get; set; }
    }

    public sealed class OverlayRenderResult
    {
        public Bitmap Bitmap { get; set; }
        public Rectangle HeaderRect { get; set; }
        public Rectangle MinimizeRect { get; set; }
        public Rectangle CloseRect { get; set; }
        public Rectangle UpdateBannerRect { get; set; }
        public Rectangle UpdateBannerDismissRect { get; set; }
        public Rectangle ResizeGripRect { get; set; }
        public Rectangle ClearCompletedRect { get; set; }
        public List<DismissProjectHit> DismissProjectHits { get; set; } = new List<DismissProjectHit>();
    }

    public static class OverlayRenderer
    {
        // Palette per CONTRACT.md
        public static readonly Color ColorGemini = Color.FromArgb(0x4C, 0x8D, 0xF6);
        public static readonly Color ColorClaude = Color.FromArgb(0xE0, 0x7A, 0x4F);
        public static readonly Color ColorGpt = Color.FromArgb(0x10, 0xA3, 0x7F);
        public static readonly Color ColorOther = Color.FromArgb(0x9A, 0xA0, 0xA6);

        private static readonly Color BarGreen = Color.FromArgb(0x22, 0xC5, 0x5E);
        private static readonly Color BarAmber = Color.FromArgb(0xF5, 0x9E, 0x0B);
        private static readonly Color BarRed = Color.FromArgb(0xEF, 0x44, 0x44);
        private static readonly Color LiveCyan = Color.FromArgb(0x38, 0xBD, 0xF8);

        private static readonly Color TextPrimary = Color.FromArgb(245, 241, 245, 249);
        private static readonly Color TextSecondary = Color.FromArgb(220, 148, 163, 184);
        private static readonly Color TextMuted = Color.FromArgb(190, 118, 132, 154);
        private static readonly Color DividerColor = Color.FromArgb(28, 255, 255, 255);
        private static readonly Color CardSurface = Color.FromArgb(14, 255, 255, 255);
        private static readonly Color CardBorder = Color.FromArgb(22, 255, 255, 255);
        private static readonly Color TrackColor = Color.FromArgb(30, 255, 255, 255);

        private static readonly string CachedFontFamily = ResolveFontFamily();

        public const int BaseWidth = 368;
        public const int MinLogicalWidth = 260;
        public const int MaxLogicalWidth = 680;
        private const int MaxVisibleModels = 8;
        private const int MaxVisibleProjects = 2;
        private const int MaxVisibleAgentRows = 3;

        public static Color FamilyColor(ModelFamily family)
        {
            switch (family)
            {
                case ModelFamily.Gemini: return ColorGemini;
                case ModelFamily.Claude: return ColorClaude;
                case ModelFamily.Gpt: return ColorGpt;
                default: return ColorOther;
            }
        }

        public static Color UsageBarColor(double usedFraction)
        {
            if (usedFraction > 0.90) return BarRed;
            if (usedFraction >= 0.70) return BarAmber;
            return BarGreen;
        }

        public static string HotkeyDisplayLabel(HotkeyMode mode)
        {
            switch (mode)
            {
                case HotkeyMode.NumpadPlus: return "+ num.";
                case HotkeyMode.CtrlPlus: return "Ctrl + +";
                case HotkeyMode.AltPlus: return "Alt + +";
                default: return "+";
            }
        }

        public static Bitmap Render(UsageState state, AppSettings settings, DateTime nowUtc, float dpiScale = 1f)
        {
            return RenderWithLayout(state, settings, nowUtc, dpiScale, OverlayHoverTarget.None).Bitmap;
        }

        public static OverlayRenderResult RenderWithLayout(
            UsageState state,
            AppSettings settings,
            DateTime nowUtc,
            float dpiScale = 1f,
            OverlayHoverTarget hover = OverlayHoverTarget.None,
            string hoveredDismissSessionId = null)
        {
            if (state == null) state = new UsageState();
            if (settings == null) settings = new AppSettings();
            dpiScale = DpiScaleMath.ClampDpiScale(dpiScale);

            // Ensure all views (expanded, compact, minimized, narrow) reflect non-dismissed projects.
            List<string> unusedReappeared;
            var filteredActivity = ProjectDismissalFilter.ApplyFilter(
                state.Activity,
                settings.DismissedCompletedProjects,
                out unusedReappeared);
            if (!ReferenceEquals(filteredActivity, state.Activity))
            {
                state = new UsageState
                {
                    Quota = state.Quota,
                    Tokens = state.Tokens,
                    Activity = filteredActivity,
                    Updates = state.Updates,
                    QuotaRefreshing = state.QuotaRefreshing,
                    TokensRefreshing = state.TokensRefreshing,
                    UpdatedUtc = state.UpdatedUtc,
                };
            }

            float userScale = Math.Max(75, Math.Min(180, settings.ScalePercent)) / 100f;
            float eff = DpiScaleMath.EffectiveScale(dpiScale, settings.UiScale);
            float s = userScale * eff;
            bool compact = settings.Compact;

            int minPx;
            int maxPx;
            DpiScaleMath.ComputeWidthBoundsPx(MinLogicalWidth, MaxLogicalWidth, dpiScale, settings.UiScale, out minPx, out maxPx);
            int width = Math.Max(minPx, Math.Min(maxPx, DpiScaleMath.ComputeWindowWidthPx(
                settings.OverlayWidth,
                BaseWidth,
                settings.ScalePercent,
                MinLogicalWidth,
                MaxLogicalWidth,
                dpiScale,
                settings.UiScale)));

            if (settings.Minimized)
            {
                return RenderMinimizedPill(state, settings, nowUtc, s, width, hover);
            }

            var modelRows = BuildDisplayModels(state.Tokens);
            var hit = new LayoutHitboxes();

            // First pass: measure exact height
            int height;
            using (var measureBmp = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
            {
                measureBmp.SetResolution(96f, 96f);
                using (var mg = Graphics.FromImage(measureBmp))
                {
                    ConfigureGraphics(mg);
                    using (var fonts = new FontPack(s))
                    {
                        height = LayoutAndPaint(mg, width, 0, s, state, settings, nowUtc, compact, modelRows, fonts, false, hover, hoveredDismissSessionId, hit);
                    }
                }
            }

            int finalHeight = Math.Max(120, height);
            hit = new LayoutHitboxes();
            var bmp = new Bitmap(width, finalHeight, PixelFormat.Format32bppPArgb);
            bmp.SetResolution(96f, 96f);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                ConfigureGraphics(g);
                using (var fonts = new FontPack(s))
                {
                    LayoutAndPaint(g, width, finalHeight, s, state, settings, nowUtc, compact, modelRows, fonts, true, hover, hoveredDismissSessionId, hit);
                }
            }

            return new OverlayRenderResult
            {
                Bitmap = bmp,
                HeaderRect = hit.HeaderRect,
                MinimizeRect = hit.MinimizeRect,
                CloseRect = hit.CloseRect,
                UpdateBannerRect = hit.UpdateBannerRect,
                UpdateBannerDismissRect = hit.UpdateBannerDismissRect,
                ResizeGripRect = hit.ResizeGripRect,
                ClearCompletedRect = hit.ClearCompletedRect,
                DismissProjectHits = hit.DismissProjectHits,
            };
        }

        private sealed class LayoutHitboxes
        {
            public Rectangle HeaderRect;
            public Rectangle MinimizeRect;
            public Rectangle CloseRect;
            public Rectangle UpdateBannerRect;
            public Rectangle UpdateBannerDismissRect;
            public Rectangle ResizeGripRect;
            public Rectangle ClearCompletedRect;
            public List<DismissProjectHit> DismissProjectHits = new List<DismissProjectHit>();
        }

        private static OverlayRenderResult RenderMinimizedPill(
            UsageState state,
            AppSettings settings,
            DateTime nowUtc,
            float s,
            int requestedWidth,
            OverlayHoverTarget hover)
        {
            int pillH = Math.Max(32, (int)Math.Round(38f * s));
            int width = Math.Max((int)Math.Round(250f * s), Math.Min(requestedWidth, (int)Math.Round(520f * s)));
            var hit = new LayoutHitboxes();

            var bmp = new Bitmap(width, pillH, PixelFormat.Format32bppPArgb);
            bmp.SetResolution(96f, 96f);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                ConfigureGraphics(g);
                using (var fonts = new FontPack(s))
                {
                    float cornerR = Math.Min(14f * s, pillH / 2f - 1f);
                    var bounds = new RectangleF(0.5f, 0.5f, width - 1f, pillH - 1f);
                    DrawCardBackground(g, bounds, cornerR, s);

                    float padX = 11f * s;
                    float btnSize = 20f * s;
                    float btnGap = 4f * s;
                    float btnY = (pillH - btnSize) / 2f;

                    // Right action buttons: [Restore] [Hide]
                    var closeRectF = new RectangleF(width - padX - btnSize, btnY, btnSize, btnSize);
                    var restoreRectF = new RectangleF(closeRectF.X - btnGap - btnSize, btnY, btnSize, btnSize);
                    DrawWindowButton(g, restoreRectF, s, WindowGlyph.Restore, hover == OverlayHoverTarget.Minimize);
                    DrawWindowButton(g, closeRectF, s, WindowGlyph.Close, hover == OverlayHoverTarget.Close);

                    hit.MinimizeRect = Rectangle.Round(restoreRectF);
                    hit.CloseRect = Rectangle.Round(closeRectF);
                    hit.HeaderRect = new Rectangle(0, 0, Math.Max(1, hit.MinimizeRect.Left - 2), pillH);

                    // Left badge
                    float badgeSize = 18f * s;
                    float by = (pillH - badgeSize) / 2f;
                    DrawMiniBadge(g, padX, by, badgeSize, s);

                    // Status dot (reused with subtle readable halo; buttons stay anchored on the right)
                    var indicatorState = ResolveMinimizedIndicatorState(state);
                    Color dotColor;
                    Color haloColor;
                    float haloExpand;
                    ResolveMinimizedDotStyle(indicatorState, nowUtc, s, out dotColor, out haloColor, out haloExpand);
                    float dotD = 7f * s;
                    float curX = padX + badgeSize + 8f * s;
                    float dotY = (pillH - dotD) / 2f;
                    DrawDot(g, haloColor, curX - haloExpand, dotY - haloExpand, dotD + haloExpand * 2f);
                    DrawDot(g, dotColor, curX, dotY, dotD);
                    curX += dotD + 7f * s;

                    // Compact summary text between status dot and buttons
                    float availW = Math.Max(40f, restoreRectF.X - curX - 8f * s);
                    string summary = BuildMinimizedSummary(state);
                    var textRect = new RectangleF(curX, 0, availW, pillH);
                    using (var sf = new StringFormat(StringFormatFlags.NoWrap)
                    {
                        Alignment = StringAlignment.Near,
                        LineAlignment = StringAlignment.Center,
                        Trimming = StringTrimming.EllipsisCharacter,
                    })
                    using (var br = new SolidBrush(TextPrimary))
                    {
                        g.DrawString(summary, fonts.SmallBold, br, textRect, sf);
                    }
                }
            }

            return new OverlayRenderResult
            {
                Bitmap = bmp,
                HeaderRect = hit.HeaderRect,
                MinimizeRect = hit.MinimizeRect,
                CloseRect = hit.CloseRect,
                UpdateBannerRect = Rectangle.Empty,
                UpdateBannerDismissRect = Rectangle.Empty,
                ResizeGripRect = Rectangle.Empty,
                ClearCompletedRect = Rectangle.Empty,
                DismissProjectHits = new List<DismissProjectHit>(),
            };
        }

        public static MinimizedIndicatorState ResolveMinimizedIndicatorState(UsageState state)
        {
            return MinimizedIndicator.ResolveState(state);
        }

        public static string BuildMinimizedSummary(UsageState state)
        {
            return MinimizedIndicator.BuildSummary(state);
        }

        private static void ResolveMinimizedDotStyle(
            MinimizedIndicatorState indicatorState,
            DateTime nowUtc,
            float s,
            out Color dotColor,
            out Color haloColor,
            out float haloExpand)
        {
            if (indicatorState == MinimizedIndicatorState.Running)
            {
                double pulse = MinimizedIndicator.ComputePulseFactor(nowUtc);
                double wave = (pulse - MinimizedIndicator.PulseMinAlpha)
                            / (MinimizedIndicator.PulseMaxAlpha - MinimizedIndicator.PulseMinAlpha);
                wave = Math.Max(0.0, Math.Min(1.0, wave));

                int dotAlpha = Math.Max(0, Math.Min(255, (int)Math.Round(255.0 * pulse)));
                int haloAlpha = Math.Max(0, Math.Min(255, (int)Math.Round(26.0 + 62.0 * wave)));
                dotColor = Color.FromArgb(dotAlpha, LiveCyan.R, LiveCyan.G, LiveCyan.B);
                haloColor = Color.FromArgb(haloAlpha, LiveCyan.R, LiveCyan.G, LiveCyan.B);
                haloExpand = (float)(1.8 + 1.5 * wave) * s;
            }
            else if (indicatorState == MinimizedIndicatorState.Waiting)
            {
                // Steady amber (#F59E0B), no blinking
                dotColor = BarAmber;
                haloColor = Color.FromArgb(62, BarAmber.R, BarAmber.G, BarAmber.B);
                haloExpand = 2.0f * s;
            }
            else if (indicatorState == MinimizedIndicatorState.Completed)
            {
                // Steady neutral (#9AA0A6), no animation
                dotColor = ColorOther;
                haloColor = Color.FromArgb(36, ColorOther.R, ColorOther.G, ColorOther.B);
                haloExpand = 2.0f * s;
            }
            else
            {
                // Muted neutral (#9AA0A6), no animation
                dotColor = Color.FromArgb(190, ColorOther.R, ColorOther.G, ColorOther.B);
                haloColor = Color.FromArgb(22, ColorOther.R, ColorOther.G, ColorOther.B);
                haloExpand = 2.0f * s;
            }
        }

        private static Color ResolveStatusColor(UsageState state)
        {
            if (state.Activity != null && state.Activity.RunningCount > 0) return LiveCyan;
            if (state.QuotaRefreshing) return BarAmber;
            if (state.Quota != null && state.Quota.Status == QuotaStatus.Ok) return BarGreen;
            if (state.Quota != null && state.Quota.Status == QuotaStatus.Unknown) return ColorOther;
            return BarRed;
        }

        private static void ConfigureGraphics(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.CompositingQuality = CompositingQuality.HighQuality;
            // AntiAliasGridFit avoids ClearType subpixel alpha holes on Format32bppPArgb layered windows.
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        }

        private static int LayoutAndPaint(
            Graphics g,
            int width,
            int knownHeight,
            float s,
            UsageState state,
            AppSettings settings,
            DateTime nowUtc,
            bool compact,
            List<ModelTokenTotals> modelRows,
            FontPack f,
            bool paint,
            OverlayHoverTarget hover,
            string hoveredDismissSessionId,
            LayoutHitboxes hit)
        {
            float padX = 16f * s;
            float padTop = 13f * s;
            float padBottom = 12f * s;
            float contentW = width - padX * 2f;
            float cornerR = 14f * s;

            if (paint)
            {
                var bounds = new RectangleF(0.5f, 0.5f, width - 1f, knownHeight - 1f);
                DrawCardBackground(g, bounds, cornerR, s);
            }

            float y = padTop;

            // ===== HEADER =====
            float headerH = (compact ? 22f : 24f) * s;
            DrawHeader(g, padX, y, contentW, headerH, s, state, nowUtc, f, paint, hover, hit);
            y += headerH + (compact ? 7f : 9f) * s;

            // ===== OPTIONAL UPDATE NOTICE BANNER =====
            float bannerH = MeasureAndDrawUpdateBanner(g, padX, y, contentW, s, state.Updates, settings, f, paint, hover, hit);
            if (bannerH > 0f)
            {
                y += bannerH + (compact ? 7f : 9f) * s;
            }

            // ===== SECTION: ACTIVIDAD DE PROYECTOS (LIVE) =====
            if (settings.ShowProjectActivity && HasEligibleProjects(state.Activity))
            {
                if (paint) DrawDivider(g, padX, y, contentW);
                y += (compact ? 7f : 9f) * s;
                float actH = MeasureAndDrawProjectActivity(g, padX, y, contentW, s, state.Activity, nowUtc, compact, f, paint, hover, hoveredDismissSessionId, hit);
                y += actH + (compact ? 8f : 10f) * s;
            }

            if (paint) DrawDivider(g, padX, y, contentW);
            y += (compact ? 8f : 10f) * s;

            // ===== SECTION: CUOTA =====
            float secHdrH = 16f * s;
            if (paint)
            {
                DrawSectionLabel(g, "CUOTA", padX, y, f.Section);
                string quotaRight = GetQuotaSectionTag(state.Quota);
                if (!string.IsNullOrEmpty(quotaRight))
                {
                    DrawRightText(g, quotaRight, padX + contentW, y + 0.5f * s, f.Tiny, TextMuted);
                }
                if (state.QuotaRefreshing)
                {
                    float lineY = y + secHdrH + 0.5f * s;
                    using (var qLinePen = new Pen(Color.FromArgb(140, LiveCyan.R, LiveCyan.G, LiveCyan.B), 1f))
                    {
                        g.DrawLine(qLinePen, padX, lineY, padX + contentW, lineY);
                    }
                }
            }
            y += secHdrH + (compact ? 5f : 7f) * s;

            var quota = state.Quota ?? new QuotaSnapshot();
            if (quota.Status == QuotaStatus.Ok && quota.Groups != null && quota.Groups.Count > 0)
            {
                for (int i = 0; i < quota.Groups.Count; i++)
                {
                    var grp = quota.Groups[i];
                    float gh = MeasureAndDrawQuotaGroup(g, padX, y, contentW, s, grp, nowUtc, compact, f, paint);
                    y += gh + (i < quota.Groups.Count - 1 ? (compact ? 6f : 8f) * s : 0f);
                }
            }
            else
            {
                string msg, hint;
                Color accent;
                GetQuotaFallbackMessage(quota, state.QuotaRefreshing, out msg, out hint, out accent);
                float ch = MeasureAndDrawCallout(g, padX, y, contentW, s, msg, hint, accent, compact, f, paint);
                y += ch;
            }

            y += (compact ? 9f : 12f) * s;
            if (paint) DrawDivider(g, padX, y, contentW);
            y += (compact ? 8f : 11f) * s;

            // ===== SECTION: TOKENS ESTA SEMANA =====
            var tokens = state.Tokens ?? new TokenReport();
            if (paint)
            {
                DrawSectionLabel(g, "TOKENS ESTA SEMANA", padX, y + 1f * s, f.Section);
                string modeLabel = WeekModeLabel(settings.WeekMode);
                DrawPill(g, modeLabel, padX + contentW, y - 1.5f * s, f.Tiny, TextSecondary,
                    Color.FromArgb(22, 255, 255, 255), Color.FromArgb(34, 255, 255, 255), s, alignRight: true);
            }
            y += secHdrH + (compact ? 6f : 8f) * s;

            // Summary KPI pills (Total, Hoy, 1 h)
            float pillGap = 6f * s;
            float pillW = (contentW - pillGap * 2f) / 3f;
            float pillH = (compact ? 38f : 44f) * s;
            if (paint)
            {
                DrawStatTile(g, padX, y, pillW, pillH, s, "TOTAL", Fmt.Tokens(tokens.TotalTokens), f, compact, Color.FromArgb(20, 76, 141, 246), Color.FromArgb(44, 76, 141, 246));
                DrawStatTile(g, padX + pillW + pillGap, y, pillW, pillH, s, "HOY", Fmt.Tokens(tokens.TodayTokens), f, compact, CardSurface, CardBorder);
                DrawStatTile(g, padX + (pillW + pillGap) * 2f, y, pillW, pillH, s, "1 H", Fmt.Tokens(tokens.LastHourTokens), f, compact, CardSurface, CardBorder);
            }
            y += pillH + (compact ? 7f : 10f) * s;

            // Per-model breakdown rows
            if (modelRows.Count == 0)
            {
                string msg = !string.IsNullOrWhiteSpace(tokens.Error)
                    ? tokens.Error
                    : "Aún no hay consumo registrado en el historial local.";
                string hint = !string.IsNullOrWhiteSpace(tokens.Error)
                    ? null
                    : "Se lee de %USERPROFILE%\\.gemini\\antigravity en modo solo lectura.";
                float ch = MeasureAndDrawCallout(g, padX, y, contentW, s, msg, hint, ColorOther, compact, f, paint);
                y += ch;
            }
            else
            {
                long maxTokens = 1;
                foreach (var m in modelRows)
                {
                    if (m.TotalTokens > maxTokens) maxTokens = m.TotalTokens;
                }

                for (int i = 0; i < modelRows.Count; i++)
                {
                    var m = modelRows[i];
                    float rh = MeasureAndDrawModelRow(g, padX, y, contentW, s, m, maxTokens, settings.ShowTokenBreakdown && !compact, compact, f, paint);
                    y += rh;
                    if (i < modelRows.Count - 1)
                    {
                        y += (compact ? 5f : 7f) * s;
                    }
                }

                if (tokens.DatabasesFailed > 0)
                {
                    y += 5f * s;
                    string warn = tokens.DatabasesFailed == 1
                        ? "1 base de datos local no se pudo leer."
                        : tokens.DatabasesFailed + " bases de datos locales no se pudieron leer.";
                    if (paint)
                    {
                        using (var wbr = new SolidBrush(Color.FromArgb(210, BarAmber.R, BarAmber.G, BarAmber.B)))
                        {
                            g.DrawString(warn, f.Tiny, wbr, padX, y);
                        }
                    }
                    y += 13f * s;
                }
            }

            y += (compact ? 8f : 11f) * s;
            if (paint) DrawDivider(g, padX, y, contentW);
            y += (compact ? 6f : 8f) * s;

            // ===== FOOTER =====
            float footerH = 15f * s;
            float totalHeight = y + footerH + padBottom;
            if (paint)
            {
                string hk = "Tecla " + HotkeyDisplayLabel(settings.Hotkey) + " para ocultar";
                using (var br = new SolidBrush(TextMuted))
                {
                    g.DrawString(hk, f.Tiny, br, padX, y);
                }

                float rightEdge = padX + contentW;
                if (settings.ClickThrough)
                {
                    DrawPill(g, "Clic pasante", rightEdge, y - 1f * s, f.Tiny,
                        Color.FromArgb(230, 125, 211, 252),
                        Color.FromArgb(28, 56, 189, 248),
                        Color.FromArgb(60, 56, 189, 248), s, alignRight: true);
                }
                else
                {
                    DrawRightText(g, "Arrastra · clic der.", rightEdge - 10f * s, y, f.Tiny, Color.FromArgb(145, 148, 163, 184));
                    DrawResizeGrip(g, width, (int)Math.Ceiling(totalHeight), s, hit);
                }
            }
            y = totalHeight;

            return (int)Math.Ceiling(y);
        }

        private static void DrawCardBackground(Graphics g, RectangleF bounds, float radius, float s)
        {
            using (var path = RoundRect(bounds, radius))
            {
                // Deep obsidian-slate glass gradient
                using (var bg = new LinearGradientBrush(
                    bounds,
                    Color.FromArgb(245, 16, 22, 35),
                    Color.FromArgb(246, 10, 14, 24),
                    LinearGradientMode.Vertical))
                {
                    g.FillPath(bg, path);
                }

                // Clip ambient highlights to card shape
                var state = g.Save();
                g.SetClip(path, CombineMode.Intersect);

                // Subtle top-left blue ambient wash
                using (var gp = new GraphicsPath())
                {
                    gp.AddEllipse(bounds.X - bounds.Width * 0.25f, bounds.Y - bounds.Height * 0.22f, bounds.Width * 0.95f, bounds.Width * 0.65f);
                    using (var pgb = new PathGradientBrush(gp))
                    {
                        pgb.CenterColor = Color.FromArgb(24, 76, 141, 246);
                        pgb.SurroundColors = new[] { Color.FromArgb(0, 76, 141, 246) };
                        g.FillPath(pgb, gp);
                    }
                }

                // Subtle bottom-right warm orange wash
                using (var gp = new GraphicsPath())
                {
                    gp.AddEllipse(bounds.X + bounds.Width * 0.35f, bounds.Bottom - bounds.Width * 0.50f, bounds.Width * 0.90f, bounds.Width * 0.68f);
                    using (var pgb = new PathGradientBrush(gp))
                    {
                        pgb.CenterColor = Color.FromArgb(18, 224, 122, 79);
                        pgb.SurroundColors = new[] { Color.FromArgb(0, 224, 122, 79) };
                        g.FillPath(pgb, gp);
                    }
                }

                // Top interior hairline highlight (1 px, alpha 22 white)
                DrawTopHairline(g, bounds, radius, 22);

                g.Restore(state);

                // Luminous gradient border (subtle blue -> slate -> orange)
                using (var borderBrush = new LinearGradientBrush(
                    bounds,
                    Color.FromArgb(108, 76, 141, 246),
                    Color.FromArgb(92, 224, 122, 79),
                    42f))
                {
                    var cb = new ColorBlend(3);
                    cb.Colors = new[]
                    {
                        Color.FromArgb(112, 76, 141, 246),
                        Color.FromArgb(52, 203, 213, 225),
                        Color.FromArgb(96, 224, 122, 79)
                    };
                    cb.Positions = new[] { 0f, 0.52f, 1f };
                    borderBrush.InterpolationColors = cb;
                    using (var pen = new Pen(borderBrush, Math.Max(1f, 1.15f * Math.Min(s, 1.5f))))
                    {
                        g.DrawPath(pen, path);
                    }
                }
            }
        }

        private enum WindowGlyph { Minimize, Restore, Close }

        private static void DrawMiniBadge(Graphics g, float x, float y, float badgeSize, float s)
        {
            var badgeRect = new RectangleF(x, y, badgeSize, badgeSize);
            using (var bp = RoundRect(badgeRect, 5f * s))
            {
                using (var bbg = new SolidBrush(Color.FromArgb(255, 18, 26, 44)))
                    g.FillPath(bbg, bp);
                using (var grad = new LinearGradientBrush(badgeRect, ColorGemini, ColorClaude, 45f))
                using (var bpen = new Pen(grad, Math.Max(1f, 1.2f * s)))
                    g.DrawPath(bpen, bp);
            }
            float cx = badgeRect.X + badgeSize / 2f;
            float cy = badgeRect.Y + badgeSize / 2f;
            float arm = 3.4f * s;
            using (var ppen = new Pen(Color.FromArgb(245, 248, 250, 252), Math.Max(1.3f, 1.6f * s)))
            {
                ppen.StartCap = LineCap.Round;
                ppen.EndCap = LineCap.Round;
                g.DrawLine(ppen, cx - arm, cy, cx + arm, cy);
                g.DrawLine(ppen, cx, cy - arm, cx, cy + arm);
            }
        }

        private static void DrawWindowButton(Graphics g, RectangleF rect, float s, WindowGlyph glyph, bool hovered)
        {
            using (var path = RoundRect(rect, 5f * s))
            {
                Color bg = hovered
                    ? (glyph == WindowGlyph.Close ? Color.FromArgb(140, 239, 68, 68) : Color.FromArgb(52, 255, 255, 255))
                    : Color.FromArgb(16, 255, 255, 255);
                Color border = hovered
                    ? Color.FromArgb(90, 255, 255, 255)
                    : Color.FromArgb(26, 255, 255, 255);
                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
            }

            float cx = rect.X + rect.Width / 2f;
            float cy = rect.Y + rect.Height / 2f;
            Color iconColor = hovered ? Color.White : Color.FromArgb(215, 203, 213, 225);
            using (var pen = new Pen(iconColor, Math.Max(1.2f, 1.4f * s)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (glyph == WindowGlyph.Minimize)
                {
                    float half = 3.6f * s;
                    g.DrawLine(pen, cx - half, cy + 0.5f * s, cx + half, cy + 0.5f * s);
                }
                else if (glyph == WindowGlyph.Restore)
                {
                    float sz = 6.6f * s;
                    g.DrawRectangle(pen, cx - sz / 2f, cy - sz / 2f, sz, sz);
                }
                else
                {
                    float d = 3.1f * s;
                    g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                    g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
                }
            }
        }

        private static void DrawResizeGrip(Graphics g, int width, int height, float s, LayoutHitboxes hit)
        {
            int gripPx = Math.Max(16, (int)Math.Round(18f * s));
            hit.ResizeGripRect = new Rectangle(width - gripPx, height - gripPx, gripPx, gripPx);
            using (var pen = new Pen(Color.FromArgb(90, 148, 163, 184), Math.Max(1f, 1.15f * s)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                float pad = 7.5f * s;
                float[] offsets = { 2.8f * s, 5.8f * s, 8.8f * s };
                for (int i = 0; i < offsets.Length; i++)
                {
                    float o = offsets[i];
                    g.DrawLine(pen, width - pad - o, height - pad, width - pad, height - pad - o);
                }
            }
        }

        private static float MeasureAndDrawUpdateBanner(
            Graphics g,
            float x,
            float y,
            float w,
            float s,
            UpdateInfo u,
            AppSettings settings,
            FontPack f,
            bool paint,
            OverlayHoverTarget hover,
            LayoutHitboxes hit)
        {
            var decision = UpdateBannerPolicy.Evaluate(
                u,
                AppInfo.AppVersion,
                settings != null ? settings.DismissedOverlayUpdateVersion : "",
                settings != null ? settings.DismissedAgyUpdateVersion : "");

            if (!decision.ShouldShow)
            {
                if (hit != null)
                {
                    hit.UpdateBannerRect = Rectangle.Empty;
                    hit.UpdateBannerDismissRect = Rectangle.Empty;
                }
                return 0f;
            }

            float bh = 22f * s;
            var rect = new RectangleF(x, y, w, bh);
            float dismissSize = Math.Min(bh - 4f * s, 16f * s);
            float dismissPadRight = 4f * s;
            float dismissGap = 5f * s;
            float dismissY = y + (bh - dismissSize) / 2f;
            var dismissRectF = new RectangleF(x + w - dismissPadRight - dismissSize, dismissY, dismissSize, dismissSize);

            if (hit != null)
            {
                hit.UpdateBannerRect = Rectangle.Round(rect);
                hit.UpdateBannerDismissRect = Rectangle.Round(dismissRectF);
            }

            if (!paint) return bh;

            bool bannerHovered = hover == OverlayHoverTarget.UpdateBanner;
            bool dismissHovered = hover == OverlayHoverTarget.UpdateBannerDismiss;
            Color accent = decision.Kind == UpdateBannerKind.Overlay ? ColorGemini : BarAmber;

            using (var path = RoundRect(rect, Math.Min(rect.Height / 2f, 5f * s)))
            {
                using (var bg = new SolidBrush(Color.FromArgb(bannerHovered ? 46 : 28, accent.R, accent.G, accent.B)))
                    g.FillPath(bg, path);
                using (var pen = new Pen(Color.FromArgb(bannerHovered ? 140 : 88, accent.R, accent.G, accent.B), 1f))
                    g.DrawPath(pen, path);
            }

            // Right-to-left reservation: dismiss '×' button on right, text gets remaining width
            DrawDismissProjectButton(g, dismissRectF, s, dismissHovered);

            float textLeft = x + 8f * s;
            float textRight = dismissRectF.X - dismissGap;
            float textW = Math.Max(12f * s, textRight - textLeft);
            var textRect = new RectangleF(textLeft, y, textW, bh);
            using (var sf = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
            })
            using (var br = new SolidBrush(Color.FromArgb(240, 241, 245, 249)))
            {
                g.DrawString(decision.Text, f.TinyBold, br, textRect, sf);
            }

            return bh;
        }

        private static void DrawHeader(
            Graphics g,
            float x,
            float y,
            float w,
            float h,
            float s,
            UsageState state,
            DateTime nowUtc,
            FontPack f,
            bool paint,
            OverlayHoverTarget hover,
            LayoutHitboxes hit)
        {
            float right = x + w;
            float btnSize = 19f * s;
            float btnGap = 4f * s;
            float btnY = y + (h - btnSize) / 2f;

            var closeRectF = new RectangleF(right - btnSize, btnY, btnSize, btnSize);
            var minRectF = new RectangleF(closeRectF.X - btnGap - btnSize, btnY, btnSize, btnSize);

            hit.CloseRect = Rectangle.Round(closeRectF);
            hit.MinimizeRect = Rectangle.Round(minRectF);
            hit.HeaderRect = new Rectangle((int)Math.Floor(x), (int)Math.Floor(y - 4f * s), Math.Max(1, hit.MinimizeRect.Left - (int)Math.Floor(x) - 2), (int)Math.Ceiling(h + 8f * s));

            if (!paint) return;

            // Mini vector badge matching app icon
            float badgeSize = 18f * s;
            float by = y + (h - badgeSize) / 2f;
            DrawMiniBadge(g, x, by, badgeSize, s);

            // Right buttons: [−] [×]
            DrawWindowButton(g, minRectF, s, WindowGlyph.Minimize, hover == OverlayHoverTarget.Minimize);
            DrawWindowButton(g, closeRectF, s, WindowGlyph.Close, hover == OverlayHoverTarget.Close);

            // Status dot + unified freshness label to the left of buttons
            Color dotColor = ResolveStatusColor(state);
            string statusText = UsageState.FormatFreshness(state, nowUtc);

            float statusRight = minRectF.X - 8f * s;
            var stSize = g.MeasureString(statusText, f.Tiny);
            float dotD = 7.5f * s;
            float statusBlockW = dotD + 5f * s + stSize.Width;

            // Hide text label if very narrow, keep dot visible
            bool showStatusText = w >= 285f * s;
            float leftLimit = statusRight - (showStatusText ? statusBlockW : dotD) - 8f * s;

            if (showStatusText)
            {
                float sty = y + (h - stSize.Height) / 2f;
                using (var sbr = new SolidBrush(TextMuted))
                    g.DrawString(statusText, f.Tiny, sbr, statusRight - stSize.Width, sty);

                float dotX = statusRight - stSize.Width - dotD - 5f * s;
                float dotY = y + (h - dotD) / 2f;
                DrawDot(g, Color.FromArgb(62, dotColor.R, dotColor.G, dotColor.B), dotX - 2.2f * s, dotY - 2.2f * s, dotD + 4.4f * s);
                DrawDot(g, dotColor, dotX, dotY, dotD);
            }
            else
            {
                float dotX = statusRight - dotD;
                float dotY = y + (h - dotD) / 2f;
                DrawDot(g, Color.FromArgb(62, dotColor.R, dotColor.G, dotColor.B), dotX - 2.2f * s, dotY - 2.2f * s, dotD + 4.4f * s);
                DrawDot(g, dotColor, dotX, dotY, dotD);
            }

            // Clipped title (never collides with status or buttons)
            float tx = x + badgeSize + 7f * s;
            float titleAvailW = Math.Max(30f, leftLimit - tx);
            string titleStr = w < 260f * s ? "Antigravity" : "Antigravity · Uso semanal";
            var titleRect = new RectangleF(tx, y, titleAvailW, h);
            using (var sf = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
            })
            using (var tbr = new SolidBrush(TextPrimary))
            {
                g.DrawString(titleStr, f.Title, tbr, titleRect, sf);
            }
        }

        private static bool HasEligibleProjects(ActivityReport activity)
        {
            if (activity == null || activity.Projects == null)
                return false;
            for (int i = 0; i < activity.Projects.Count; i++)
            {
                var p = activity.Projects[i];
                if (p == null) continue;
                if (p.IsRunning
                    || p.Status == ProjectActivityStatus.Waiting
                    || p.Status == ProjectActivityStatus.Completed
                    || p.Status == ProjectActivityStatus.Recent)
                {
                    return true;
                }
            }
            return false;
        }

        private static float MeasureAndDrawProjectActivity(
            Graphics g,
            float x,
            float y,
            float w,
            float s,
            ActivityReport activity,
            DateTime nowUtc,
            bool compact,
            FontPack f,
            bool paint,
            OverlayHoverTarget hover,
            string hoveredDismissSessionId,
            LayoutHitboxes hit)
        {
            int runningCount = activity != null ? activity.RunningCount : 0;
            var visibleProjects = new List<ProjectActivity>();
            int eligibleCount = 0;
            int completedTotalCount = 0;
            if (activity != null && activity.Projects != null)
            {
                for (int i = 0; i < activity.Projects.Count; i++)
                {
                    var p = activity.Projects[i];
                    if (p == null) continue;
                    bool eligible = p.IsRunning
                                    || p.Status == ProjectActivityStatus.Waiting
                                    || p.Status == ProjectActivityStatus.Completed
                                    || p.Status == ProjectActivityStatus.Recent;
                    if (!eligible) continue;

                    eligibleCount++;
                    if (p.Status == ProjectActivityStatus.Completed)
                        completedTotalCount++;
                    if (visibleProjects.Count < MaxVisibleProjects)
                        visibleProjects.Add(p);
                }
            }
            int hiddenProjects = Math.Max(0, eligibleCount - visibleProjects.Count);

            if (eligibleCount == 0)
            {
                if (hit != null)
                    hit.ClearCompletedRect = Rectangle.Empty;
                return 0f;
            }

            float startY = y;

            // Section header
            float secH = 16f * s;
            if (paint)
            {
                float rightCursor = x + w;

                // Show subtle "Limpiar" button only when at least 1 Completed project exists
                // (visible or hidden behind "+N proyectos más").
                if (completedTotalCount > 0)
                {
                    bool clearHovered = hover == OverlayHoverTarget.ClearCompleted;
                    Color clearTxt = clearHovered ? TextPrimary : TextSecondary;
                    Color clearBg = clearHovered
                        ? Color.FromArgb(46, 255, 255, 255)
                        : Color.FromArgb(18, 255, 255, 255);
                    Color clearBorder = clearHovered
                        ? Color.FromArgb(98, 255, 255, 255)
                        : Color.FromArgb(38, 255, 255, 255);

                    var clearRectF = MeasureAndDrawActionPill(
                        g,
                        "Limpiar",
                        rightCursor,
                        y - 1.5f * s,
                        f.TinyBold,
                        clearTxt,
                        clearBg,
                        clearBorder,
                        s,
                        alignRight: true);
                    if (hit != null)
                        hit.ClearCompletedRect = Rectangle.Round(clearRectF);
                    rightCursor = clearRectF.X - 5f * s;
                }
                else if (hit != null)
                {
                    hit.ClearCompletedRect = Rectangle.Empty;
                }

                if (runningCount > 0)
                {
                    string pillText = runningCount == 1 ? "• 1 activo" : "• " + runningCount + " activos";
                    var activeRectF = MeasureAndDrawActionPill(
                        g,
                        pillText,
                        rightCursor,
                        y - 1.5f * s,
                        f.TinyBold,
                        Color.FromArgb(240, 125, 211, 252),
                        Color.FromArgb(30, 56, 189, 248),
                        Color.FromArgb(72, 56, 189, 248),
                        s,
                        alignRight: true);
                    rightCursor = activeRectF.X - 6f * s;
                }
                else
                {
                    bool hasWaiting = visibleProjects.Count > 0 && visibleProjects[0].Status == ProjectActivityStatus.Waiting;
                    bool hasCompleted = visibleProjects.Count > 0 && visibleProjects[0].Status == ProjectActivityStatus.Completed;
                    string idleLabel = hasWaiting ? "esperando" : (hasCompleted ? "finalizado" : "detenido");
                    Color idleCol = hasWaiting ? BarAmber : (hasCompleted ? BarGreen : TextMuted);
                    var idleSz = g.MeasureString(idleLabel, f.Tiny);
                    DrawRightText(g, idleLabel, rightCursor, y + 0.5f * s, f.Tiny, idleCol);
                    rightCursor -= idleSz.Width + 6f * s;
                }

                bool tightHeader = w < 290f * s && completedTotalCount > 0 && runningCount > 0;
                string secTitle = runningCount > 0
                    ? (tightHeader ? "PROYECTOS" : "PROYECTOS EN EJECUCIÓN")
                    : (w < 290f * s && completedTotalCount > 0 ? "ACTIVIDAD" : "ACTIVIDAD DE PROYECTOS");
                float labelAvailW = Math.Max(20f * s, rightCursor - x);
                using (var sf = new StringFormat(StringFormatFlags.NoWrap)
                {
                    Alignment = StringAlignment.Near,
                    LineAlignment = StringAlignment.Near,
                    Trimming = StringTrimming.EllipsisCharacter,
                })
                using (var sbr = new SolidBrush(TextSecondary))
                {
                    g.DrawString(secTitle, f.Section, sbr, new RectangleF(x, y + 1f * s, labelAvailW, secH), sf);
                }
            }
            y += secH + (compact ? 5f : 6f) * s;

            // Smooth 0..1 breathing/scanning phase from current clock
            double phase = (nowUtc.Ticks / TimeSpan.TicksPerMillisecond % 2000L) / 2000.0;

            for (int i = 0; i < visibleProjects.Count; i++)
            {
                float ch = MeasureAndDrawProjectCard(g, x, y, w, s, visibleProjects[i], nowUtc, phase, compact, f, paint, hover, hoveredDismissSessionId, hit);
                y += ch;
                if (i < visibleProjects.Count - 1)
                    y += (compact ? 5f : 6f) * s;
            }

            if (hiddenProjects > 0)
            {
                y += 3.5f * s;
                float moreH = 12.5f * s;
                if (paint)
                {
                    string moreText = hiddenProjects == 1 ? "+1 proyecto más" : "+" + hiddenProjects + " proyectos más";
                    var mr = new RectangleF(x + 4f * s, y, Math.Max(20f, w - 8f * s), moreH);
                    using (var sf = new StringFormat(StringFormatFlags.NoWrap)
                    {
                        Alignment = StringAlignment.Center,
                        LineAlignment = StringAlignment.Center,
                        Trimming = StringTrimming.EllipsisCharacter,
                    })
                    using (var br = new SolidBrush(TextMuted))
                    {
                        g.DrawString(moreText, f.Tiny, br, mr, sf);
                    }
                }
                y += moreH;
            }

            return y - startY;
        }

        private static List<AgentActivity> ResolveDisplayAgents(ProjectActivity proj)
        {
            if (proj.Agents != null && proj.Agents.Count > 0)
                return proj.Agents;

            if (string.IsNullOrEmpty(proj.SessionId) && string.IsNullOrEmpty(proj.ModelDisplay))
                return new List<AgentActivity>(0);

            string baseModel, parsedTier;
            ModelNames.SplitBaseAndTier(proj.ModelDisplay, out baseModel, out parsedTier);
            string tier = !string.IsNullOrEmpty(proj.TierDisplay) ? proj.TierDisplay : parsedTier;
            string sid = proj.SessionId ?? "";
            bool isSub = !string.IsNullOrEmpty(proj.ParentSessionId);
            string humanLabel = AgentActivity.ResolveHumanLabel(proj.TaskTitle, "", proj.CurrentAction, sid, isSub, 1);

            return new List<AgentActivity>(1)
            {
                new AgentActivity
                {
                    SessionId = sid,
                    ParentSessionId = proj.ParentSessionId ?? "",
                    IsSubagent = isSub,
                    Label = humanLabel,
                    Status = proj.Status,
                    ModelDisplay = baseModel,
                    TierDisplay = tier,
                    LastActivityUtc = proj.LastActivityUtc,
                }
            };
        }

        private static float MeasureAndDrawProjectCard(
            Graphics g,
            float x,
            float y,
            float w,
            float s,
            ProjectActivity proj,
            DateTime nowUtc,
            double phase,
            bool compact,
            FontPack f,
            bool paint,
            OverlayHoverTarget hover,
            string hoveredDismissSessionId,
            LayoutHitboxes hit)
        {
            bool running = proj.IsRunning;
            bool completed = proj.Status == ProjectActivityStatus.Completed;
            bool waiting = proj.Status == ProjectActivityStatus.Waiting;
            bool hasActionLine = !compact && !string.IsNullOrWhiteSpace(proj.CurrentAction);
            bool hasBar = proj.ProgressFraction.HasValue || running;

            var agents = ResolveDisplayAgents(proj);
            int totalAgents = agents.Count;
            int shownAgentItems = totalAgents > MaxVisibleAgentRows ? MaxVisibleAgentRows - 1 : totalAgents;
            int hiddenAgents = Math.Max(0, totalAgents - shownAgentItems);
            int agentVisualRows = totalAgents > MaxVisibleAgentRows ? MaxVisibleAgentRows : totalAgents;

            float padX = 10f * s;
            float padY = (compact ? 6f : 8f) * s;
            float row1H = 16f * s;
            float row2H = (!compact && !string.IsNullOrWhiteSpace(proj.TaskTitle) &&
                           !string.Equals(proj.TaskTitle, proj.ProjectName, StringComparison.OrdinalIgnoreCase))
                          ? 14f * s : 0f;
            float barH = hasBar ? (compact ? 8.5f : 11f) * s : 0f;
            float actionH = hasActionLine ? 14f * s : 0f;
            float agentRowH = (compact ? 13.5f : 14f) * s;
            float agentRowGap = 2f * s;
            float agentsBlockH = agentVisualRows > 0
                ? agentVisualRows * agentRowH + Math.Max(0, agentVisualRows - 1) * agentRowGap
                : 0f;

            float totalH = padY * 2f + row1H
                + (row2H > 0 ? 2f * s + row2H : 0f)
                + (barH > 0 ? 4f * s + barH : 0f)
                + (actionH > 0 ? 3f * s + actionH : 0f)
                + (agentsBlockH > 0 ? (compact ? 3f : 4f) * s + agentsBlockH : 0f);

            if (!paint) return totalH;

            Color accent = running ? LiveCyan : (completed ? BarGreen : (waiting ? BarAmber : ColorOther));
            var cardRect = new RectangleF(x, y, w, totalH);
            const float cardRadiusBase = 10f;
            float cardRadius = cardRadiusBase * s;
            using (var cp = RoundRect(cardRect, cardRadius))
            {
                Color bg = running
                    ? Color.FromArgb(20, 56, 189, 248)
                    : (waiting ? Color.FromArgb(16, 245, 158, 11) : CardSurface);
                Color border = running
                    ? Color.FromArgb(62, 56, 189, 248)
                    : (completed ? Color.FromArgb(48, 34, 197, 94) : (waiting ? Color.FromArgb(56, 245, 158, 11) : CardBorder));
                using (var br = new SolidBrush(bg)) g.FillPath(br, cp);
                if (running)
                {
                    var cardClip = g.Save();
                    g.SetClip(cp, CombineMode.Intersect);
                    DrawTopHairline(g, cardRect, cardRadius, 22);
                    g.Restore(cardClip);
                }
                using (var pen = new Pen(border, 1f)) g.DrawPath(pen, cp);
            }

            float ix = x + padX;
            float iw = w - padX * 2f;
            float cy = y + padY;

            // Row 1: pulsing dot (only while running) + project name + right status/progress metric
            float dotD = 7.5f * s;
            float dotY = cy + (row1H - dotD) / 2f;
            if (running)
            {
                double pulse = 0.5 + 0.5 * Math.Sin(phase * Math.PI * 2.0);
                int haloAlpha = (int)Math.Round(35 + 65 * pulse);
                float haloExpand = (float)(2.0 + 1.8 * pulse) * s;
                DrawDot(g, Color.FromArgb(haloAlpha, LiveCyan.R, LiveCyan.G, LiveCyan.B), ix - haloExpand, dotY - haloExpand, dotD + haloExpand * 2f);
            }
            DrawDot(g, accent, ix, dotY, dotD);

            string rightMetric;
            Color rightColor;
            if (running)
            {
                if (proj.ProgressFraction.HasValue)
                {
                    int pct = (int)Math.Round(proj.ProgressFraction.Value * 100);
                    rightMetric = proj.CompletedSteps + "/" + proj.TotalSteps + " · " + pct + " %";
                }
                else
                {
                    rightMetric = proj.StepCount > 0 ? "Paso " + proj.StepCount + " · activo" : "EN EJECUCIÓN";
                }
                rightColor = Color.FromArgb(245, 125, 211, 252);
            }
            else if (completed)
            {
                rightMetric = proj.TotalSteps > 0
                    ? "Listo · " + proj.CompletedSteps + "/" + proj.TotalSteps
                    : "Finalizado · " + FormatRelative(proj.LastActivityUtc, nowUtc);
                rightColor = BarGreen;
            }
            else if (waiting)
            {
                rightMetric = "Esperando usuario";
                rightColor = BarAmber;
            }
            else
            {
                rightMetric = "Detenido · " + FormatRelative(proj.LastActivityUtc, nowUtc);
                rightColor = TextSecondary;
            }

            // Right-to-left reservation on Row 1:
            // [optional '×' dismiss button on Completed ONLY] -> gap -> rightMetric -> gap -> title
            float metricRight = ix + iw;
            if (completed)
            {
                float dismissSize = (compact ? 14f : 15f) * s;
                float dismissGap = 5f * s;
                float dismissY = cy + (row1H - dismissSize) / 2f;
                var dismissRectF = new RectangleF(ix + iw - dismissSize, dismissY, dismissSize, dismissSize);
                bool dismissHovered = hover == OverlayHoverTarget.DismissProject
                                      && !string.IsNullOrEmpty(proj.SessionId)
                                      && string.Equals(hoveredDismissSessionId, proj.SessionId, StringComparison.OrdinalIgnoreCase);

                DrawDismissProjectButton(g, dismissRectF, s, dismissHovered);
                if (hit != null && !string.IsNullOrEmpty(proj.SessionId))
                {
                    hit.DismissProjectHits.Add(new DismissProjectHit
                    {
                        SessionId = proj.SessionId,
                        Rect = Rectangle.Round(dismissRectF),
                    });
                }
                metricRight = dismissRectF.X - dismissGap;
            }

            var rightSz = g.MeasureString(rightMetric, f.TinyBold);
            float nameLeft = ix + dotD + 6.5f * s;
            float availRow1 = Math.Max(20f * s, metricRight - nameLeft);
            float minTitleReserve = Math.Min(44f * s, availRow1 * 0.36f);
            float maxMetricW = Math.Max(34f * s, availRow1 - minTitleReserve - 6f * s);
            float metricW = Math.Min((float)Math.Ceiling(rightSz.Width) + 2f, maxMetricW);
            float nameAvailW = Math.Max(20f * s, metricRight - metricW - 6f * s - nameLeft);

            string headerLabel = ProjectActivity.FormatProjectHeader(proj.ProjectName, proj.Client);

            var nameRect = new RectangleF(nameLeft, cy, nameAvailW, row1H);
            using (var sf = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
            })
            using (var br = new SolidBrush(TextPrimary))
            {
                g.DrawString(headerLabel, f.SmallBold, br, nameRect, sf);
            }

            var metricRect = new RectangleF(metricRight - metricW, cy, metricW, row1H);
            using (var msf = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Far,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
            })
            using (var mbr = new SolidBrush(rightColor))
            {
                g.DrawString(rightMetric, f.TinyBold, mbr, metricRect, msf);
            }
            cy += row1H;

            // Row 2: Task title + session tokens
            if (row2H > 0)
            {
                cy += 2f * s;
                string tokText = proj.SessionTokens > 0 ? Fmt.Tokens(proj.SessionTokens) + " tok" : "";
                float tokW = string.IsNullOrEmpty(tokText) ? 0f : g.MeasureString(tokText, f.Tiny).Width + 6f * s;
                var taskRect = new RectangleF(ix, cy, Math.Max(30f, iw - tokW), row2H);
                using (var sf = new StringFormat(StringFormatFlags.NoWrap)
                {
                    Alignment = StringAlignment.Near,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                })
                using (var br = new SolidBrush(TextSecondary))
                {
                    g.DrawString(proj.TaskTitle, f.Tiny, br, taskRect, sf);
                }
                if (!string.IsNullOrEmpty(tokText))
                {
                    DrawRightText(g, tokText, ix + iw, cy + 0.5f * s, f.Tiny, TextMuted);
                }
                cy += row2H;
            }

            // Row 3: Progress bar (determinate or live animated activity bar)
            if (hasBar)
            {
                cy += 4f * s;
                float bh = (compact ? 4.5f : 5.5f) * s;
                float by = cy + (barH - bh) / 2f;
                var trackRect = new RectangleF(ix, by, iw, bh);
                using (var tp = RoundRect(trackRect, bh / 2f))
                using (var tbr = new SolidBrush(TrackColor))
                {
                    g.FillPath(tbr, tp);
                }

                if (proj.ProgressFraction.HasValue)
                {
                    float frac = (float)proj.ProgressFraction.Value;
                    float fillW = Math.Max(frac > 0f ? bh : 0f, iw * frac);
                    if (fillW > 0.5f)
                    {
                        var fillRect = new RectangleF(ix, by, Math.Min(iw, fillW), bh);
                        bool useGreen = !waiting && (completed || frac >= 0.999f);
                        Color barStart = waiting ? Lighten(BarAmber, 0.14f) : ColorGemini;
                        Color barCol = waiting ? BarAmber : (useGreen ? BarGreen : LiveCyan);
                        if (fillRect.Width <= bh + 1f)
                        {
                            DrawDot(g, barCol, fillRect.X, fillRect.Y, bh);
                        }
                        else
                        {
                            using (var fp = RoundRect(fillRect, bh / 2f))
                            using (var lg = new LinearGradientBrush(fillRect, barStart, barCol, LinearGradientMode.Horizontal))
                            {
                                g.FillPath(lg, fp);
                            }
                        }
                    }
                }
                else if (running)
                {
                    // Indeterminate smooth scanning pill
                    float segW = Math.Max(bh * 3f, iw * 0.28f);
                    float travel = Math.Max(0f, iw - segW);
                    // Ping-pong motion: 0 -> 1 -> 0
                    double t = phase <= 0.5 ? (phase * 2.0) : ((1.0 - phase) * 2.0);
                    float segX = ix + (float)(travel * t);
                    var segRect = new RectangleF(segX, by, segW, bh);
                    using (var fp = RoundRect(segRect, bh / 2f))
                    using (var lg = new LinearGradientBrush(segRect, ColorGemini, LiveCyan, LinearGradientMode.Horizontal))
                    {
                        g.FillPath(lg, fp);
                    }
                }
                cy += barH;
            }

            // Row 4: Current action (model/tier now live inside the compact agent rows below)
            if (actionH > 0)
            {
                cy += 3f * s;
                var actRect = new RectangleF(ix, cy, iw, actionH);
                using (var sf = new StringFormat(StringFormatFlags.NoWrap)
                {
                    Alignment = StringAlignment.Near,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                })
                using (var br = new SolidBrush(running ? Color.FromArgb(225, 203, 213, 225) : TextMuted))
                {
                    g.DrawString(proj.CurrentAction, f.Tiny, br, actRect, sf);
                }
                cy += actionH;
            }

            // Compact agent rows (VISIBLE EVEN WHEN compact == true; hard cap: 3 rows max)
            if (agentsBlockH > 0)
            {
                cy += (compact ? 3f : 4f) * s;
                int subOrdinal = 0;
                for (int i = 0; i < shownAgentItems; i++)
                {
                    var ag = agents[i];
                    int rowSubNum = 1;
                    if (ag != null && ag.IsSubagent && AgentActivity.LooksLikeRawId(ag.Label, ag.SessionId))
                    {
                        subOrdinal++;
                        rowSubNum = subOrdinal;
                    }
                    DrawCompactAgentRow(g, x, cy, w, agentRowH, s, ag, rowSubNum, f);
                    cy += agentRowH;
                    if (i < shownAgentItems - 1 || hiddenAgents > 0)
                        cy += agentRowGap;
                }

                if (hiddenAgents > 0)
                {
                    string overflowText = hiddenAgents == 1 ? "+1 agente" : "+" + hiddenAgents + " agentes";
                    var ovRect = new RectangleF(ix + 10f * s, cy, Math.Max(20f, iw - 10f * s), agentRowH);
                    using (var sf = new StringFormat(StringFormatFlags.NoWrap)
                    {
                        Alignment = StringAlignment.Near,
                        LineAlignment = StringAlignment.Center,
                        Trimming = StringTrimming.EllipsisCharacter,
                    })
                    using (var br = new SolidBrush(TextMuted))
                    {
                        g.DrawString(overflowText, f.Tiny, br, ovRect, sf);
                    }
                }
            }

            return totalH;
        }

        private static void DrawCompactAgentRow(
            Graphics g,
            float x,
            float y,
            float w,
            float h,
            float s,
            AgentActivity agent,
            int subagentNumber,
            FontPack f)
        {
            if (agent == null)
                return;

            // Strict card horizontal padding
            float padIzq = 10f * s;
            float padDer = 10f * s;
            float innerLeft = x + padIzq;
            float rightEdge = x + w - padDer - 0.5f;
            float innerW = Math.Max(20f * s, rightEdge - innerLeft);

            // Prefix ("P" for parent, "└" for subagent)
            string prefix = agent.IsSubagent ? "└" : "P";
            float prefixW = 10f * s;
            var pRect = new RectangleF(innerLeft, y, prefixW, h);
            using (var sf = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
            })
            using (var pbr = new SolidBrush(agent.IsSubagent ? TextMuted : Color.FromArgb(220, 125, 211, 252)))
            {
                g.DrawString(prefix, agent.IsSubagent ? f.Tiny : f.TinyCaps, pbr, pRect, sf);
            }

            // Status dot (cyan Running, amber Waiting, green/neutral Completed/Idle)
            float dotD = 5.2f * s;
            float dotX = innerLeft + prefixW + 1.5f * s;
            float dotY = y + (h - dotD) / 2f;
            Color dotColor = agent.Status == ProjectActivityStatus.Running ? LiveCyan
                           : agent.Status == ProjectActivityStatus.Waiting ? BarAmber
                           : agent.Status == ProjectActivityStatus.Completed ? BarGreen
                           : ColorOther;
            DrawDot(g, dotColor, dotX, dotY, dotD);

            // Right-to-left reservation: padDer -> tier pill -> gap 6*s -> model chip -> gap 8*s -> agent name
            float tierGap = 6f * s;
            float labelGap = 8f * s;
            float labelX = dotX + dotD + 4.5f * s;
            float minLabelW = 24f * s;

            float chipH = Math.Min(h - 1f * s, 12f * s);
            float chipY = y + (h - chipH) / 2f;

            bool hasTier = !string.IsNullOrWhiteSpace(agent.TierDisplay);
            bool hasModel = !string.IsNullOrWhiteSpace(agent.ModelDisplay);
            string tierText = hasTier ? agent.TierDisplay.Trim() : "";
            string modelText = hasModel ? agent.ModelDisplay.Trim() : "";

            float availSpan = Math.Max(0f, rightEdge - labelX);
            float cursor = rightEdge;
            float tierX = 0f, tierW = 0f;
            float modelX = 0f, modelW = 0f;

            if (hasTier)
            {
                float tierNatural = MeasureMiniChipWidth(g, tierText, f.TinyCaps, s);
                float maxTierW = Math.Max(52f * s, innerW * 0.30f);
                float minModelReserve = hasModel ? (tierGap + 34f * s) : 0f;
                float rowCapForTier = Math.Max(20f * s, availSpan - minModelReserve - labelGap - minLabelW);
                tierW = Math.Min(Math.Min(tierNatural, maxTierW), rowCapForTier);
                tierX = cursor - tierW;
                cursor = tierX;
            }

            if (hasModel)
            {
                if (hasTier)
                    cursor -= tierGap;
                float modelNatural = MeasureMiniChipWidth(g, modelText, f.TinyCaps, s);
                float maxModelW = Math.Max(46f * s, innerW * 0.44f);
                float rowCapForModel = Math.Max(24f * s, (cursor - labelX) - labelGap - minLabelW);
                modelW = Math.Min(Math.Min(modelNatural, maxModelW), rowCapForModel);
                modelX = cursor - modelW;
                cursor = modelX;
            }

            if (hasTier || hasModel)
            {
                cursor -= labelGap;
            }

            // Draw tier pill strictly inside [tierX, rightEdge]
            if (hasTier && tierW > 4f)
            {
                Color tierTxt, tierBg, tierBorder;
                ResolveTierColors(tierText, out tierTxt, out tierBg, out tierBorder);
                DrawMiniChipExact(g, tierText, tierX, chipY, tierW, chipH, f.TinyCaps, tierTxt, tierBg, tierBorder, s);
            }

            // Draw model chip strictly inside [modelX, tierX - tierGap]
            if (hasModel && modelW > 4f)
            {
                string canonicalBase, unusedTier;
                ModelNames.SplitBaseAndTier(modelText, out canonicalBase, out unusedTier);
                string chipModel = !string.IsNullOrEmpty(canonicalBase) ? canonicalBase : modelText;
                Color famCol = FamilyColor(ModelNames.FamilyOf(modelText));
                DrawMiniChipExact(
                    g,
                    chipModel,
                    modelX,
                    chipY,
                    modelW,
                    chipH,
                    f.TinyCaps,
                    Lighten(famCol, 0.35f),
                    Color.FromArgb(24, famCol.R, famCol.G, famCol.B),
                    Color.FromArgb(68, famCol.R, famCol.G, famCol.B),
                    s);
            }

            // Assign exact remaining width to agent label with EllipsisCharacter + NoWrap
            float labelW = Math.Max(0f, cursor - labelX);
            if (labelW > 2f)
            {
                string label = AgentActivity.ResolveDisplayLabel(agent, subagentNumber);
                var labelRect = new RectangleF(labelX, y, labelW, h);
                using (var sf = new StringFormat(StringFormatFlags.NoWrap)
                {
                    Alignment = StringAlignment.Near,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                })
                using (var lbr = new SolidBrush(agent.IsRunning ? TextPrimary : TextSecondary))
                {
                    g.DrawString(label, f.Tiny, lbr, labelRect, sf);
                }
            }
        }

        private static float MeasureMiniChipWidth(Graphics g, string text, Font font, float s)
        {
            float padX = 4.5f * s;
            using (var sf = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
            })
            {
                var measured = g.MeasureString(text, font, int.MaxValue, sf);
                float chipW = (float)Math.Ceiling(measured.Width) + padX * 2f;
                return Math.Max(18f * s, chipW);
            }
        }

        private static void DrawMiniChipExact(
            Graphics g,
            string text,
            float px,
            float y,
            float chipW,
            float h,
            Font font,
            Color textColor,
            Color bgColor,
            Color borderColor,
            float s)
        {
            float padX = 4.5f * s;
            var rect = new RectangleF(px, y, chipW, h);
            using (var path = RoundRect(rect, Math.Min(h / 2f, 5f * s)))
            {
                using (var bg = new SolidBrush(bgColor)) g.FillPath(bg, path);
                using (var pen = new Pen(borderColor, 1f)) g.DrawPath(pen, path);
            }

            var textRect = new RectangleF(px + padX * 0.55f, y, Math.Max(4f, chipW - padX * 1.1f), h);
            using (var sf = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
            })
            using (var br = new SolidBrush(textColor))
            {
                g.DrawString(text, font, br, textRect, sf);
            }
        }

        private static void ResolveTierColors(string tier, out Color textColor, out Color bgColor, out Color borderColor)
        {
            string t = (tier ?? "").Trim().ToLowerInvariant();
            if (t == "xhigh" || t == "x high")
            {
                textColor = Color.FromArgb(240, 216, 180, 254);
                bgColor = Color.FromArgb(34, 168, 85, 247);
                borderColor = Color.FromArgb(84, 168, 85, 247);
            }
            else if (t == "high")
            {
                textColor = Color.FromArgb(240, 125, 211, 252);
                bgColor = Color.FromArgb(28, 56, 189, 248);
                borderColor = Color.FromArgb(72, 56, 189, 248);
            }
            else if (t == "medium" || t == "med")
            {
                textColor = Color.FromArgb(240, 252, 211, 77);
                bgColor = Color.FromArgb(26, 245, 158, 11);
                borderColor = Color.FromArgb(68, 245, 158, 11);
            }
            else
            {
                textColor = TextSecondary;
                bgColor = Color.FromArgb(20, 255, 255, 255);
                borderColor = Color.FromArgb(44, 255, 255, 255);
            }
        }

        private static float MeasureAndDrawQuotaGroup(
            Graphics g,
            float x,
            float y,
            float w,
            float s,
            QuotaGroup grp,
            DateTime nowUtc,
            bool compact,
            FontPack f,
            bool paint)
        {
            var buckets = (grp.Buckets ?? new List<QuotaBucket>())
                .OrderBy(b => b.IsWeekly ? 0 : (b.IsFiveHour ? 1 : 2))
                .ToList();

            float innerPadX = 10f * s;
            float innerPadY = (compact ? 6f : 8f) * s;
            float headerH = (compact ? 15f : 17f) * s;
            float rowH = compact ? 17f * s : 32f * s;
            float rowGap = compact ? 3f * s : 7f * s;
            float totalH = innerPadY * 2f + headerH + (buckets.Count > 0 ? (compact ? 3f : 5f) * s + buckets.Count * rowH + (buckets.Count - 1) * rowGap : 0f);

            if (!paint) return totalH;

            Color famColor = FamilyColor(grp.Family);
            var cardRect = new RectangleF(x, y, w, totalH);
            using (var cp = RoundRect(cardRect, 10f * s))
            {
                using (var cbr = new SolidBrush(CardSurface)) g.FillPath(cbr, cp);
                using (var cpen = new Pen(CardBorder, 1f)) g.DrawPath(cpen, cp);
            }

            // Group header: family dot + name
            float gx = x + innerPadX;
            float gy = y + innerPadY;
            float dotD = 7f * s;
            using (var dbr = new SolidBrush(famColor))
            {
                g.FillEllipse(dbr, gx, gy + (headerH - dotD) / 2f, dotD, dotD);
            }

            string grpName = GetGroupDisplayName(grp);
            using (var nbr = new SolidBrush(TextPrimary))
            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                var nr = new RectangleF(gx + dotD + 6f * s, gy, w - innerPadX * 2f - dotD - 6f * s, headerH);
                g.DrawString(grpName, f.BodyBold, nbr, nr, sf);
            }

            float by = gy + headerH + (compact ? 3f : 5f) * s;
            float bw = w - innerPadX * 2f;

            for (int i = 0; i < buckets.Count; i++)
            {
                var b = buckets[i];
                string bLabel = GetBucketLabel(b);

                if (compact)
                {
                    DrawQuotaBucketCompact(g, gx, by, bw, rowH, s, b, bLabel, nowUtc, f);
                }
                else
                {
                    DrawQuotaBucketFull(g, gx, by, bw, rowH, s, b, bLabel, nowUtc, f);
                }
                by += rowH + rowGap;
            }

            return totalH;
        }

        private static void DrawQuotaBucketFull(
            Graphics g, float x, float y, float w, float h, float s,
            QuotaBucket b, string label, DateTime nowUtc, FontPack f)
        {
            using (var lbr = new SolidBrush(TextSecondary))
            {
                g.DrawString(label, f.Small, lbr, x, y);
            }

            if (b.Disabled)
            {
                DrawRightText(g, "Desactivado", x + w, y, f.Small, TextMuted);
                return;
            }

            if (b.RemainingFraction.HasValue)
            {
                double rem = Math.Max(0, Math.Min(1, b.RemainingFraction.Value));
                double used = Math.Max(0, Math.Min(1, 1.0 - rem));
                Color barColor = UsageBarColor(used);

                Color usedTxtColor = used >= 0.70 ? Lighten(barColor, 0.2f) : TextPrimary;
                DrawTabularNumber(g, Fmt.Percent(used), x + w, y, f.SmallBold, usedTxtColor, s, alignRight: true, trailingSuffix: " usado");

                float barY = y + 15f * s;
                float barH = 6f * s;
                DrawProgressBar(g, x, barY, w, barH, (float)used, barColor, TrackColor);

                float metaY = barY + barH + 2.5f * s;
                DrawTabularNumber(g, Fmt.Percent(rem), x, metaY, f.Tiny, TextMuted, s, alignRight: false, trailingSuffix: " rest.");

                if (b.ResetTimeUtc.HasValue)
                {
                    TimeSpan left = b.ResetTimeUtc.Value - nowUtc;
                    string resetText = left > TimeSpan.Zero
                        ? "reinicia en " + Fmt.Countdown(left)
                        : "reiniciando…";
                    DrawRightText(g, resetText, x + w, metaY, f.Tiny, TextMuted);
                }
            }
            else if (b.RemainingAmount.HasValue)
            {
                DrawRightText(g, b.RemainingAmount.Value.ToString("N0") + " rest.", x + w, y, f.SmallBold, TextPrimary);
                if (b.ResetTimeUtc.HasValue)
                {
                    TimeSpan left = b.ResetTimeUtc.Value - nowUtc;
                    string resetText = left > TimeSpan.Zero ? "reinicia en " + Fmt.Countdown(left) : "reiniciando…";
                    DrawRightText(g, resetText, x + w, y + 15f * s, f.Tiny, TextMuted);
                }
            }
            else
            {
                DrawRightText(g, "Sin datos", x + w, y, f.Small, TextMuted);
            }
        }

        private static void DrawQuotaBucketCompact(
            Graphics g, float x, float y, float w, float h, float s,
            QuotaBucket b, string label, DateTime nowUtc, FontPack f)
        {
            float labelW = 54f * s;
            float pctW = 36f * s;
            float resetW = 46f * s;
            float gap = 6f * s;

            using (var lbr = new SolidBrush(TextSecondary))
            {
                g.DrawString(label, f.Tiny, lbr, x, y + 2f * s);
            }

            if (b.Disabled)
            {
                DrawRightText(g, "Desact.", x + w, y + 2f * s, f.Tiny, TextMuted);
                return;
            }

            if (b.RemainingFraction.HasValue)
            {
                double used = Math.Max(0, Math.Min(1, 1.0 - b.RemainingFraction.Value));
                Color barColor = UsageBarColor(used);
                float barX = x + labelW + gap;
                float barW = Math.Max(40f * s, w - labelW - pctW - resetW - gap * 3f);
                float barH = 5f * s;
                DrawProgressBar(g, barX, y + (h - barH) / 2f, barW, barH, (float)used, barColor, TrackColor);

                DrawTabularNumber(
                    g,
                    Fmt.Percent(used),
                    x + w - resetW - gap,
                    y + 1.5f * s,
                    f.TinyBold,
                    used >= 0.70 ? Lighten(barColor, 0.2f) : TextPrimary,
                    s,
                    alignRight: true);

                if (b.ResetTimeUtc.HasValue)
                {
                    TimeSpan left = b.ResetTimeUtc.Value - nowUtc;
                    string rt = left > TimeSpan.Zero ? Fmt.Countdown(left) : "ahora";
                    DrawRightText(g, rt, x + w, y + 2f * s, f.Tiny, TextMuted);
                }
            }
            else if (b.RemainingAmount.HasValue)
            {
                DrawRightText(g, b.RemainingAmount.Value.ToString("N0") + " rest.", x + w, y + 2f * s, f.Tiny, TextPrimary);
            }
            else
            {
                DrawRightText(g, "—", x + w, y + 2f * s, f.Tiny, TextMuted);
            }
        }

        private static float MeasureAndDrawModelRow(
            Graphics g,
            float x,
            float y,
            float w,
            float s,
            ModelTokenTotals m,
            long maxTokens,
            bool showBreakdown,
            bool compact,
            FontPack f,
            bool paint)
        {
            float topH = (compact ? 14f : 16f) * s;
            float barH = (compact ? 3.5f : 4f) * s;
            float gap1 = 3f * s;
            float bdH = showBreakdown ? 13f * s : 0f;
            float gap2 = showBreakdown ? 2.5f * s : 0f;
            float totalH = topH + gap1 + barH + gap2 + bdH;

            if (!paint) return totalH;

            Color famColor = FamilyColor(m.Family);
            float dotD = (compact ? 6.5f : 7.5f) * s;
            DrawDot(g, famColor, x, y + (topH - dotD) / 2f - 0.5f * s, dotD);

            string totalText = Fmt.Tokens(m.TotalTokens);
            var totSize = g.MeasureString(totalText, compact ? f.SmallBold : f.BodyBold);
            using (var tbr = new SolidBrush(TextPrimary))
            {
                g.DrawString(totalText, compact ? f.SmallBold : f.BodyBold, tbr, x + w - totSize.Width, y);
            }

            string display = m.Model == "others"
                ? (!string.IsNullOrWhiteSpace(m.DisplayName) ? m.DisplayName : "Otros modelos")
                : (!string.IsNullOrWhiteSpace(m.DisplayName) ? m.DisplayName : ModelNames.UnifiedDisplay(m.Model));
            float nameX = x + dotD + 6.5f * s;
            float nameW = Math.Max(40f, w - dotD - 6.5f * s - totSize.Width - 8f * s);
            using (var nbr = new SolidBrush(TextPrimary))
            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.DrawString(display, compact ? f.Small : f.Body, nbr, new RectangleF(nameX, y, nameW, topH + 2f * s), sf);
            }

            float barY = y + topH + gap1;
            float frac = maxTokens > 0 ? Math.Max(0.02f, Math.Min(1f, (float)m.TotalTokens / maxTokens)) : 0f;
            DrawProgressBar(g, x, barY, w, barH, frac, famColor, TrackColor);

            if (showBreakdown)
            {
                string bd = FormatBreakdown(m);
                if (!string.IsNullOrEmpty(bd))
                {
                    using (var bbr = new SolidBrush(TextMuted))
                    using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    {
                        g.DrawString(bd, f.Tiny, bbr, new RectangleF(x + dotD + 6.5f * s, barY + barH + gap2, w - dotD - 6.5f * s, bdH + 2f * s), sf);
                    }
                }
            }

            return totalH;
        }

        private static string FormatBreakdown(ModelTokenTotals m)
        {
            var parts = new List<string>(4);
            parts.Add("in " + Fmt.Tokens(m.InputTokens));
            parts.Add("out " + Fmt.Tokens(m.OutputTokens));
            if (m.ReasoningTokens > 0)
                parts.Add("razon. " + Fmt.Tokens(m.ReasoningTokens));
            long cache = m.CacheReadTokens + m.CacheCreationTokens;
            if (cache > 0)
                parts.Add("caché " + Fmt.Tokens(cache));
            return string.Join(" · ", parts);
        }

        private static float MeasureAndDrawCallout(
            Graphics g, float x, float y, float w, float s,
            string message, string hint, Color accent, bool compact, FontPack f, bool paint)
        {
            float padX = 12f * s;
            float padY = (compact ? 8f : 10f) * s;
            float textW = w - padX * 2f - 4f * s;

            var msgSize = g.MeasureString(message, f.Small, (int)Math.Ceiling(textW));
            float hintH = 0f;
            SizeF hintSize = SizeF.Empty;
            if (!string.IsNullOrEmpty(hint))
            {
                hintSize = g.MeasureString(hint, f.Tiny, (int)Math.Ceiling(textW));
                hintH = hintSize.Height + 3.5f * s;
            }
            float h = padY * 2f + msgSize.Height + hintH;

            if (!paint) return h;

            var rect = new RectangleF(x, y, w, h);
            using (var rp = RoundRect(rect, 10f * s))
            {
                using (var bg = new SolidBrush(Color.FromArgb(20, accent.R, accent.G, accent.B)))
                    g.FillPath(bg, rp);

                // Left accent stripe
                var stState = g.Save();
                g.SetClip(rp, CombineMode.Intersect);
                using (var sbr = new SolidBrush(Color.FromArgb(230, accent.R, accent.G, accent.B)))
                    g.FillRectangle(sbr, x, y, 3.5f * s, h);
                g.Restore(stState);

                using (var pen = new Pen(Color.FromArgb(68, accent.R, accent.G, accent.B), 1f))
                    g.DrawPath(pen, rp);
            }

            float tx = x + padX + 2f * s;
            float ty = y + padY;
            using (var mbr = new SolidBrush(TextPrimary))
                g.DrawString(message, f.Small, mbr, new RectangleF(tx, ty, textW, msgSize.Height + 4f));

            if (!string.IsNullOrEmpty(hint))
            {
                using (var hbr = new SolidBrush(TextMuted))
                    g.DrawString(hint, f.Tiny, hbr, new RectangleF(tx, ty + msgSize.Height + 3.5f * s, textW, hintSize.Height + 4f));
            }

            return h;
        }

        private static void DrawStatTile(
            Graphics g, float x, float y, float w, float h, float s,
            string label, string value, FontPack f, bool compact, Color fill, Color border)
        {
            var rect = new RectangleF(x, y, w, h);
            using (var path = RoundRect(rect, 8f * s))
            {
                using (var fbr = new SolidBrush(fill)) g.FillPath(fbr, path);
                using (var bpen = new Pen(border, 1f)) g.DrawPath(bpen, path);
            }

            float padX = 8f * s;
            float ly = y + (compact ? 5f : 6f) * s;
            using (var lbr = new SolidBrush(TextMuted))
                g.DrawString(label, f.TinyCaps, lbr, x + padX, ly);

            float vy = y + (compact ? 17f : 20f) * s;
            DrawTabularNumber(
                g,
                value,
                x + w - padX,
                vy,
                compact ? f.BodyBold : f.StatValue,
                TextPrimary,
                s,
                alignRight: true,
                maxWidth: Math.Max(20f, w - padX * 2f));
        }

        private static void DrawTopHairline(Graphics g, RectangleF bounds, float radius, int alpha)
        {
            float inset = Math.Min(radius, bounds.Width / 2f);
            float x1 = bounds.X + inset;
            float x2 = bounds.Right - inset;
            if (x2 <= x1)
                return;
            using (var topPen = new Pen(Color.FromArgb(alpha, 255, 255, 255), 1f))
            {
                g.DrawLine(topPen, x1, bounds.Y + 1f, x2, bounds.Y + 1f);
            }
        }

        /// <summary>
        /// Emulates tabular numerals in GDI+ by placing every digit ('0'..'9') inside a fixed
        /// cell of width <c>maxDigitWidth</c> (right-aligned inside the cell), decimal separators
        /// ('.', ',') inside a proportional <c>0.42f * maxDigitWidth</c> centered cell, and
        /// trailing units (M, K, B, %) separated by a constant <c>3f * s</c> gap.
        /// </summary>
        private static float DrawTabularNumber(
            Graphics g,
            string rawValue,
            float anchorX,
            float y,
            Font font,
            Color color,
            float s,
            bool alignRight,
            string trailingSuffix = null,
            float maxWidth = 0f)
        {
            if (string.IsNullOrEmpty(rawValue))
                return 0f;

            string numberPart;
            string unitPart;
            SplitNumberAndUnit(rawValue, out numberPart, out unitPart);
            float unitGap = !string.IsNullOrEmpty(unitPart) ? 3f * s : 0f;

            using (var typoSf = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var cellSf = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var sepSf = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var brush = new SolidBrush(color))
            {
                typoSf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                typoSf.Alignment = StringAlignment.Near;
                typoSf.LineAlignment = StringAlignment.Near;

                cellSf.FormatFlags |= StringFormatFlags.NoWrap;
                cellSf.Alignment = StringAlignment.Far;
                cellSf.LineAlignment = StringAlignment.Near;

                sepSf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
                sepSf.Alignment = StringAlignment.Center;
                sepSf.LineAlignment = StringAlignment.Near;

                float maxDigitW = 0f;
                for (int d = 0; d <= 9; d++)
                {
                    float dw = g.MeasureString(d.ToString(), font, PointF.Empty, typoSf).Width;
                    if (dw > maxDigitW) maxDigitW = dw;
                }
                maxDigitW = (float)Math.Ceiling(maxDigitW);
                float sepCellW = Math.Max(2f * s, maxDigitW * 0.42f);
                float lineH = Math.Max(font.GetHeight(g) + 2f, 10f * s);

                var widths = new float[numberPart.Length];
                float numTotalW = 0f;
                for (int i = 0; i < numberPart.Length; i++)
                {
                    char ch = numberPart[i];
                    if (ch >= '0' && ch <= '9')
                    {
                        widths[i] = maxDigitW;
                    }
                    else if (ch == '.' || ch == ',')
                    {
                        widths[i] = sepCellW;
                    }
                    else
                    {
                        widths[i] = g.MeasureString(ch.ToString(), font, PointF.Empty, typoSf).Width;
                    }
                    numTotalW += widths[i];
                }

                float unitW = !string.IsNullOrEmpty(unitPart)
                    ? g.MeasureString(unitPart, font, PointF.Empty, typoSf).Width
                    : 0f;
                float suffixW = !string.IsNullOrEmpty(trailingSuffix)
                    ? g.MeasureString(trailingSuffix, font, PointF.Empty, typoSf).Width
                    : 0f;

                float totalW = numTotalW + unitGap + unitW + suffixW;
                float startX = alignRight ? anchorX - totalW : anchorX;
                if (alignRight && maxWidth > 0f && totalW > maxWidth)
                {
                    startX = anchorX - maxWidth;
                }

                float cursorX = startX;
                for (int i = 0; i < numberPart.Length; i++)
                {
                    char ch = numberPart[i];
                    float cw = widths[i];
                    if (ch >= '0' && ch <= '9')
                    {
                        g.DrawString(ch.ToString(), font, brush, new RectangleF(cursorX, y, cw, lineH), cellSf);
                    }
                    else if (ch == '.' || ch == ',')
                    {
                        g.DrawString(ch.ToString(), font, brush, new RectangleF(cursorX, y, cw, lineH), sepSf);
                    }
                    else
                    {
                        g.DrawString(ch.ToString(), font, brush, new RectangleF(cursorX, y, cw + 2f, lineH), typoSf);
                    }
                    cursorX += cw;
                }

                if (!string.IsNullOrEmpty(unitPart))
                {
                    cursorX += unitGap;
                    g.DrawString(unitPart, font, brush, new RectangleF(cursorX, y, unitW + 4f, lineH), typoSf);
                    cursorX += unitW;
                }

                if (!string.IsNullOrEmpty(trailingSuffix))
                {
                    g.DrawString(trailingSuffix, font, brush, new RectangleF(cursorX, y, suffixW + 4f, lineH), typoSf);
                }

                return totalW;
            }
        }

        private static void SplitNumberAndUnit(string rawValue, out string numberPart, out string unitPart)
        {
            numberPart = "";
            unitPart = "";
            if (string.IsNullOrWhiteSpace(rawValue))
                return;

            string trimmed = rawValue.Trim();
            int end = trimmed.Length - 1;
            while (end >= 0 && (trimmed[end] == 'M' || trimmed[end] == 'K' || trimmed[end] == 'B' || trimmed[end] == '%'))
            {
                end--;
            }

            if (end < trimmed.Length - 1)
            {
                unitPart = trimmed.Substring(end + 1).Trim();
                numberPart = trimmed.Substring(0, end + 1).Trim();
            }
            else
            {
                numberPart = trimmed;
            }
        }

        private static void DrawDot(Graphics g, Color color, float x, float y, float diameter)
        {
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(x, y, diameter, diameter);
                using (var br = new SolidBrush(color))
                {
                    g.FillPath(br, path);
                }
            }
        }

        private static void DrawProgressBar(
            Graphics g, float x, float y, float w, float h, float fraction, Color fill, Color track)
        {
            if (w <= 1f || h <= 1f) return;
            float r = Math.Min(h / 2f, w / 2f);
            var tr = new RectangleF(x, y, w, h);
            using (var tp = RoundRect(tr, r))
            using (var tbr = new SolidBrush(track))
            {
                g.FillPath(tbr, tp);
            }

            if (fraction <= 0.001f) return;
            float clamped = Math.Max(0f, Math.Min(1f, fraction));
            float fw = w * clamped;
            if (fw <= h + 1f)
            {
                DrawDot(g, Lighten(fill, 0.08f), x, y, h);
                return;
            }
            if (fw > w) fw = w;
            var fr = new RectangleF(x, y, fw, h);
            using (var fp = RoundRect(fr, Math.Min(r, fw / 2f)))
            using (var fbr = new LinearGradientBrush(fr, Lighten(fill, 0.14f), fill, LinearGradientMode.Horizontal))
            {
                g.FillPath(fbr, fp);
            }
        }

        private static void DrawSectionLabel(Graphics g, string text, float x, float y, Font font)
        {
            using (var br = new SolidBrush(TextSecondary))
            {
                g.DrawString(text, font, br, x, y);
            }
        }

        private static void DrawRightText(Graphics g, string text, float rightX, float y, Font font, Color color)
        {
            var sz = g.MeasureString(text, font);
            using (var br = new SolidBrush(color))
            {
                g.DrawString(text, font, br, rightX - sz.Width, y);
            }
        }

        private static void DrawDismissProjectButton(Graphics g, RectangleF rect, float s, bool hovered)
        {
            using (var path = RoundRect(rect, Math.Min(rect.Height / 2f, 4f * s)))
            {
                Color bg = hovered ? Color.FromArgb(135, 239, 68, 68) : Color.FromArgb(16, 255, 255, 255);
                Color border = hovered ? Color.FromArgb(170, 239, 68, 68) : Color.FromArgb(30, 255, 255, 255);
                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
            }

            float cx = rect.X + rect.Width / 2f;
            float cy = rect.Y + rect.Height / 2f;
            float d = Math.Min(2.7f * s, rect.Width * 0.2f);
            Color iconColor = hovered ? Color.White : Color.FromArgb(195, 203, 213, 225);
            using (var pen = new Pen(iconColor, Math.Max(1.05f, 1.2f * s)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
            }
        }

        private static RectangleF MeasureAndDrawActionPill(
            Graphics g, string text, float anchorX, float y, Font font,
            Color textColor, Color bgColor, Color borderColor, float s, bool alignRight)
        {
            using (var sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                sf.Alignment = StringAlignment.Near;
                sf.LineAlignment = StringAlignment.Center;

                var sz = g.MeasureString(text, font, PointF.Empty, sf);
                float padX = 6.5f * s;
                float padY = 2.5f * s;
                float pw = (float)Math.Ceiling(sz.Width) + padX * 2f;
                float ph = (float)Math.Ceiling(sz.Height) + padY * 2f;
                float px = alignRight ? anchorX - pw : anchorX;
                var rect = new RectangleF(px, y, pw, ph);
                using (var path = RoundRect(rect, Math.Min(ph / 2f, 5f * s)))
                {
                    using (var bg = new SolidBrush(bgColor)) g.FillPath(bg, path);
                    using (var pen = new Pen(borderColor, 1f)) g.DrawPath(pen, path);
                }

                sf.Alignment = StringAlignment.Center;
                using (var br = new SolidBrush(textColor))
                {
                    g.DrawString(text, font, br, rect, sf);
                }
                return rect;
            }
        }

        private static void DrawPill(
            Graphics g, string text, float anchorX, float y, Font font,
            Color textColor, Color bgColor, Color borderColor, float s, bool alignRight)
        {
            using (var sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                sf.Alignment = StringAlignment.Near;
                sf.LineAlignment = StringAlignment.Center;

                var sz = g.MeasureString(text, font, PointF.Empty, sf);
                float padX = 7.5f * s;
                float padY = 2.5f * s;
                float pw = (float)Math.Ceiling(sz.Width) + padX * 2f;
                float ph = (float)Math.Ceiling(sz.Height) + padY * 2f;
                float px = alignRight ? anchorX - pw : anchorX;
                var rect = new RectangleF(px, y, pw, ph);
                using (var path = RoundRect(rect, Math.Min(ph / 2f, 5f * s)))
                {
                    using (var bg = new SolidBrush(bgColor)) g.FillPath(bg, path);
                    using (var pen = new Pen(borderColor, 1f)) g.DrawPath(pen, path);
                }

                sf.Alignment = StringAlignment.Center;
                using (var br = new SolidBrush(textColor))
                {
                    g.DrawString(text, font, br, rect, sf);
                }
            }
        }

        private static void DrawDivider(Graphics g, float x, float y, float w)
        {
            using (var pen = new Pen(DividerColor, 1f))
            {
                g.DrawLine(pen, x, y, x + w, y);
            }
        }

        private static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Max(1f, radius * 2f);
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;

            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static Color Lighten(Color c, float amount)
        {
            int r = Math.Min(255, (int)Math.Round(c.R + (255 - c.R) * amount));
            int g = Math.Min(255, (int)Math.Round(c.G + (255 - c.G) * amount));
            int b = Math.Min(255, (int)Math.Round(c.B + (255 - c.B) * amount));
            return Color.FromArgb(c.A, r, g, b);
        }

        private static List<ModelTokenTotals> BuildDisplayModels(TokenReport report)
        {
            var result = new List<ModelTokenTotals>();
            if (report == null || report.Models == null || report.Models.Count == 0)
                return result;

            var mergedByDisplay = new Dictionary<string, ModelTokenTotals>(StringComparer.OrdinalIgnoreCase);
            var ordered = new List<ModelTokenTotals>();
            for (int i = 0; i < report.Models.Count; i++)
            {
                var src = report.Models[i];
                if (src == null || src.TotalTokens <= 0)
                    continue;
                string raw = !string.IsNullOrWhiteSpace(src.Model) ? src.Model : src.DisplayName;
                string normModel = ModelNames.Normalize(raw, null);
                string unified = ModelNames.UnifiedDisplay(raw);
                ModelTokenTotals agg;
                if (!mergedByDisplay.TryGetValue(unified, out agg))
                {
                    agg = new ModelTokenTotals
                    {
                        Model = normModel,
                        DisplayName = unified,
                        Family = ModelNames.FamilyOf(normModel),
                        LastUsedUtc = src.LastUsedUtc,
                    };
                    mergedByDisplay[unified] = agg;
                    ordered.Add(agg);
                }
                agg.InputTokens += src.InputTokens;
                agg.OutputTokens += src.OutputTokens;
                agg.ReasoningTokens += src.ReasoningTokens;
                agg.CacheReadTokens += src.CacheReadTokens;
                agg.CacheCreationTokens += src.CacheCreationTokens;
                agg.Requests += src.Requests;
                if (src.LastUsedUtc > agg.LastUsedUtc) agg.LastUsedUtc = src.LastUsedUtc;
            }

            var sorted = ordered
                .OrderByDescending(m => m.TotalTokens)
                .ToList();

            if (sorted.Count <= MaxVisibleModels)
            {
                return sorted;
            }

            for (int i = 0; i < MaxVisibleModels; i++)
            {
                result.Add(sorted[i]);
            }

            int extraCount = sorted.Count - MaxVisibleModels;
            var others = new ModelTokenTotals
            {
                Model = "others",
                DisplayName = extraCount == 1 ? "Otro (1 modelo)" : "Otros (" + extraCount + " modelos)",
                Family = ModelFamily.Other
            };
            for (int i = MaxVisibleModels; i < sorted.Count; i++)
            {
                var m = sorted[i];
                others.InputTokens += m.InputTokens;
                others.OutputTokens += m.OutputTokens;
                others.ReasoningTokens += m.ReasoningTokens;
                others.CacheReadTokens += m.CacheReadTokens;
                others.CacheCreationTokens += m.CacheCreationTokens;
                others.Requests += m.Requests;
                if (m.LastUsedUtc > others.LastUsedUtc) others.LastUsedUtc = m.LastUsedUtc;
            }
            if (others.TotalTokens > 0)
                result.Add(others);

            return result;
        }

        private static string GetGroupDisplayName(QuotaGroup grp)
        {
            string raw = (grp.Name ?? "").Trim();
            if (raw.IndexOf("argon", StringComparison.OrdinalIgnoreCase) >= 0)
                return raw;
            switch (grp.Family)
            {
                case ModelFamily.Gemini: return "Gemini";
                case ModelFamily.Claude: return "Claude y GPT";
                case ModelFamily.Gpt: return "GPT";
                default: return string.IsNullOrEmpty(raw) ? "Otros modelos" : raw;
            }
        }

        private static string GetBucketLabel(QuotaBucket b)
        {
            if (b.IsWeekly) return "Semanal";
            if (b.IsFiveHour) return "5 h";
            if (!string.IsNullOrWhiteSpace(b.Name)) return b.Name;
            if (!string.IsNullOrWhiteSpace(b.Window)) return b.Window;
            return "Límite";
        }

        private static string GetQuotaSectionTag(QuotaSnapshot q)
        {
            if (q == null) return "";
            if (q.Status == QuotaStatus.Ok) return "";
            if (q.Status == QuotaStatus.CliNotInstalled) return "agy no instalado";
            if (q.Status == QuotaStatus.NotSignedIn) return "sin sesión";
            if (q.Status == QuotaStatus.ApiKeyMode) return "modo API key";
            if (q.Status == QuotaStatus.CliTooOld) return "CLI antiguo";
            if (q.Status == QuotaStatus.Timeout) return "timeout";
            if (q.Status == QuotaStatus.Error) return "error";
            return "";
        }

        private static void GetQuotaFallbackMessage(QuotaSnapshot q, bool refreshing, out string msg, out string hint, out Color accent)
        {
            hint = null;
            switch (q.Status)
            {
                case QuotaStatus.CliNotInstalled:
                    msg = "Instala Antigravity CLI (agy) e inicia sesión para ver la cuota.";
                    hint = "Si ya lo instalaste, configura la ruta en el menú de bandeja.";
                    accent = BarAmber;
                    break;
                case QuotaStatus.NotSignedIn:
                    msg = "Inicia sesión en Antigravity CLI para consultar tu cuota.";
                    hint = "Ejecuta «agy» en una terminal para completar el inicio de sesión.";
                    accent = BarAmber;
                    break;
                case QuotaStatus.ApiKeyMode:
                    msg = "La cuota no está disponible al usar una API key de Gemini.";
                    hint = "Los tokens locales se siguen mostrando abajo.";
                    accent = BarAmber;
                    break;
                case QuotaStatus.CliTooOld:
                    msg = "Tu versión de Antigravity CLI es antigua y no incluye «agy usage».";
                    hint = "Actualiza agy a la versión 1.5.22 o superior.";
                    accent = BarAmber;
                    break;
                case QuotaStatus.Timeout:
                    msg = "Se agotó el tiempo de espera al consultar la cuota (agy usage).";
                    hint = "Se reintentará automáticamente en el próximo ciclo.";
                    accent = BarAmber;
                    break;
                case QuotaStatus.Unknown:
                    msg = refreshing ? "Consultando cuota de Antigravity…" : "Esperando datos de cuota…";
                    accent = ColorGemini;
                    break;
                default:
                    msg = !string.IsNullOrWhiteSpace(q.Error)
                        ? q.Error
                        : "No se pudo obtener la cuota de Antigravity.";
                    hint = "Reintenta desde el menú de bandeja («Actualizar ahora»).";
                    accent = BarRed;
                    break;
            }
        }

        private static string WeekModeLabel(WeekMode mode)
        {
            switch (mode)
            {
                case WeekMode.Rolling7Days: return "Últimos 7 d";
                case WeekMode.CalendarWeekMonday: return "Desde lunes";
                default: return "Ciclo cuota";
            }
        }

        private static string FormatRelative(DateTime updatedUtc, DateTime nowUtc)
        {
            if (updatedUtc == default(DateTime)) return "sin actualizar";
            TimeSpan d = nowUtc - updatedUtc;
            if (d.TotalSeconds < 5) return "ahora";
            if (d.TotalSeconds < 60) return "hace " + (int)Math.Floor(d.TotalSeconds) + " s";
            if (d.TotalMinutes < 60) return "hace " + (int)Math.Floor(d.TotalMinutes) + " min";
            if (d.TotalHours < 24) return "hace " + (int)Math.Floor(d.TotalHours) + " h";
            return "hace " + (int)Math.Floor(d.TotalDays) + " d";
        }

        private static string ResolveFontFamily()
        {
            string[] candidates = { "Segoe UI", "Liberation Sans", "DejaVu Sans", "Arial" };
            using (var installed = new InstalledFontCollection())
            {
                var names = new HashSet<string>(installed.Families.Select(ff => ff.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var c in candidates)
                {
                    if (names.Contains(c)) return c;
                }
            }
            return FontFamily.GenericSansSerif.Name;
        }

        private sealed class FontPack : IDisposable
        {
            public readonly Font Title;
            public readonly Font Section;
            public readonly Font Body;
            public readonly Font BodyBold;
            public readonly Font StatValue;
            public readonly Font Small;
            public readonly Font SmallBold;
            public readonly Font Tiny;
            public readonly Font TinyBold;
            public readonly Font TinyCaps;

            public FontPack(float s)
            {
                Title = Create(9.75f * s, FontStyle.Bold);
                Section = Create(7.4f * s, FontStyle.Bold);
                Body = Create(8.5f * s, FontStyle.Regular);
                BodyBold = Create(8.5f * s, FontStyle.Bold);
                StatValue = Create(11.0f * s, FontStyle.Bold);
                Small = Create(7.9f * s, FontStyle.Regular);
                SmallBold = Create(7.9f * s, FontStyle.Bold);
                Tiny = Create(7.1f * s, FontStyle.Regular);
                TinyBold = Create(7.1f * s, FontStyle.Bold);
                TinyCaps = Create(6.7f * s, FontStyle.Bold);
            }

            private static Font Create(float sizePt, FontStyle style)
            {
                float emSizePx = Math.Max(5.5f, sizePt) * (96f / 72f);
                try
                {
                    return new Font(CachedFontFamily, emSizePx, style, GraphicsUnit.Pixel);
                }
                catch
                {
                    return new Font(FontFamily.GenericSansSerif, emSizePx, FontStyle.Regular, GraphicsUnit.Pixel);
                }
            }

            public void Dispose()
            {
                Title.Dispose();
                Section.Dispose();
                Body.Dispose();
                BodyBold.Dispose();
                StatValue.Dispose();
                Small.Dispose();
                SmallBold.Dispose();
                Tiny.Dispose();
                TinyBold.Dispose();
                TinyCaps.Dispose();
            }
        }
    }
}
