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

        private static readonly Color TextPrimary = Color.FromArgb(245, 241, 245, 249);
        private static readonly Color TextSecondary = Color.FromArgb(220, 148, 163, 184);
        private static readonly Color TextMuted = Color.FromArgb(190, 118, 132, 154);
        private static readonly Color DividerColor = Color.FromArgb(28, 255, 255, 255);
        private static readonly Color CardSurface = Color.FromArgb(14, 255, 255, 255);
        private static readonly Color CardBorder = Color.FromArgb(22, 255, 255, 255);
        private static readonly Color TrackColor = Color.FromArgb(30, 255, 255, 255);

        private static readonly string CachedFontFamily = ResolveFontFamily();

        private const int BaseWidth = 368;
        private const int MaxVisibleModels = 8;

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
            if (state == null) state = new UsageState();
            if (settings == null) settings = new AppSettings();
            if (dpiScale < 0.5f || dpiScale > 4f) dpiScale = 1f;

            float userScale = Math.Max(80, Math.Min(160, settings.ScalePercent)) / 100f;
            float s = userScale * dpiScale;
            bool compact = settings.Compact;

            int width = Math.Max(260, (int)Math.Round(BaseWidth * s));
            var modelRows = BuildDisplayModels(state.Tokens);

            // First pass: measure exact height
            int height;
            using (var measureBmp = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
            using (var mg = Graphics.FromImage(measureBmp))
            {
                ConfigureGraphics(mg);
                using (var fonts = new FontPack(s))
                {
                    height = LayoutAndPaint(mg, width, 0, s, state, settings, nowUtc, compact, modelRows, fonts, false);
                }
            }

            int finalHeight = Math.Max(120, height);
            // Second pass: paint crisp premultiplied ARGB bitmap for UpdateLayeredWindow
            var bmp = new Bitmap(width, finalHeight, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                ConfigureGraphics(g);
                using (var fonts = new FontPack(s))
                {
                    LayoutAndPaint(g, width, finalHeight, s, state, settings, nowUtc, compact, modelRows, fonts, true);
                }
            }
            return bmp;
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
            bool paint)
        {
            float padX = 16f * s;
            float padTop = 14f * s;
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
            if (paint)
            {
                DrawHeader(g, padX, y, contentW, headerH, s, state, nowUtc, f);
            }
            y += headerH + (compact ? 8f : 10f) * s;

            if (paint) DrawDivider(g, padX, y, contentW);
            y += (compact ? 8f : 11f) * s;

            // ===== SECTION: CUOTA =====
            float secHdrH = 16f * s;
            if (paint)
            {
                DrawSectionLabel(g, "CUOTA", padX, y, f.Section);
                string quotaRight = GetQuotaSectionTag(state.Quota, state.QuotaRefreshing);
                if (!string.IsNullOrEmpty(quotaRight))
                {
                    DrawRightText(g, quotaRight, padX + contentW, y + 0.5f * s, f.Tiny, TextMuted);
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
            if (paint)
            {
                string hk = "Tecla " + HotkeyDisplayLabel(settings.Hotkey) + " para ocultar";
                using (var br = new SolidBrush(TextMuted))
                {
                    g.DrawString(hk, f.Tiny, br, padX, y);
                }

                if (settings.ClickThrough)
                {
                    DrawPill(g, "Clic pasante", padX + contentW, y - 1f * s, f.Tiny,
                        Color.FromArgb(230, 125, 211, 252),
                        Color.FromArgb(28, 56, 189, 248),
                        Color.FromArgb(60, 56, 189, 248), s, alignRight: true);
                }
                else
                {
                    DrawRightText(g, "Arrastra · clic der.", padX + contentW, y, f.Tiny, Color.FromArgb(145, 148, 163, 184));
                }
            }
            y += footerH + padBottom;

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

                // Top specular glass edge
                using (var topPen = new Pen(Color.FromArgb(34, 255, 255, 255), 1f))
                {
                    g.DrawLine(topPen, bounds.X + radius, bounds.Y + 0.8f, bounds.Right - radius, bounds.Y + 0.8f);
                }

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

        private static void DrawHeader(Graphics g, float x, float y, float w, float h, float s, UsageState state, DateTime nowUtc, FontPack f)
        {
            // Mini vector badge matching app icon
            float badgeSize = 18f * s;
            float by = y + (h - badgeSize) / 2f;
            var badgeRect = new RectangleF(x, by, badgeSize, badgeSize);
            using (var bp = RoundRect(badgeRect, 5f * s))
            {
                using (var bbg = new SolidBrush(Color.FromArgb(255, 18, 26, 44)))
                    g.FillPath(bbg, bp);
                using (var grad = new LinearGradientBrush(badgeRect, ColorGemini, ColorClaude, 45f))
                using (var bpen = new Pen(grad, Math.Max(1f, 1.2f * s)))
                    g.DrawPath(bpen, bp);
            }
            // Tiny white '+'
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

            // Title
            float tx = x + badgeSize + 8f * s;
            var titleSize = g.MeasureString("Antigravity · Uso semanal", f.Title);
            float ty = y + (h - titleSize.Height) / 2f;
            using (var tbr = new SolidBrush(TextPrimary))
            {
                g.DrawString("Antigravity · Uso semanal", f.Title, tbr, tx, ty);
            }

            // Right: status dot + relative time
            Color dotColor;
            string statusText;
            if (state.QuotaRefreshing || state.TokensRefreshing)
            {
                dotColor = BarAmber;
                statusText = "actualizando…";
            }
            else if (state.Quota != null && state.Quota.Status == QuotaStatus.Ok)
            {
                dotColor = BarGreen;
                statusText = FormatRelative(state.UpdatedUtc, nowUtc);
            }
            else if (state.Quota != null && state.Quota.Status == QuotaStatus.Unknown)
            {
                dotColor = ColorOther;
                statusText = FormatRelative(state.UpdatedUtc, nowUtc);
            }
            else
            {
                dotColor = BarRed;
                statusText = FormatRelative(state.UpdatedUtc, nowUtc);
            }

            float right = x + w;
            var stSize = g.MeasureString(statusText, f.Tiny);
            float sty = y + (h - stSize.Height) / 2f;
            using (var sbr = new SolidBrush(TextMuted))
            {
                g.DrawString(statusText, f.Tiny, sbr, right - stSize.Width, sty);
            }

            float dotD = 8f * s;
            float dotX = right - stSize.Width - dotD - 5.5f * s;
            float dotY = y + (h - dotD) / 2f;
            // Subtle halo
            DrawDot(g, Color.FromArgb(62, dotColor.R, dotColor.G, dotColor.B), dotX - 2.5f * s, dotY - 2.5f * s, dotD + 5f * s);
            DrawDot(g, dotColor, dotX, dotY, dotD);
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
            using (var cp = RoundRect(cardRect, 9f * s))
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

                string usedStr = Fmt.Percent(used) + " usado";
                Color usedTxtColor = used >= 0.70 ? Lighten(barColor, 0.2f) : TextPrimary;
                DrawRightText(g, usedStr, x + w, y, f.SmallBold, usedTxtColor);

                float barY = y + 15f * s;
                float barH = 6f * s;
                DrawProgressBar(g, x, barY, w, barH, (float)used, barColor, TrackColor);

                float metaY = barY + barH + 2.5f * s;
                using (var mbr = new SolidBrush(TextMuted))
                {
                    g.DrawString(Fmt.Percent(rem) + " rest.", f.Tiny, mbr, x, metaY);
                }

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

                DrawRightText(g, Fmt.Percent(used), x + w - resetW - gap, y + 1.5f * s, f.TinyBold,
                    used >= 0.70 ? Lighten(barColor, 0.2f) : TextPrimary);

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

            string display = !string.IsNullOrWhiteSpace(m.DisplayName) ? m.DisplayName : m.Model;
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
            using (var rp = RoundRect(rect, 9f * s))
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

            float padX = 9f * s;
            float ly = y + (compact ? 5f : 6f) * s;
            using (var lbr = new SolidBrush(TextMuted))
                g.DrawString(label, f.TinyCaps, lbr, x + padX, ly);

            float vy = y + (compact ? 17f : 20f) * s;
            using (var vbr = new SolidBrush(TextPrimary))
                g.DrawString(value, compact ? f.BodyBold : f.StatValue, vbr, x + padX, vy);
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

        private static void DrawPill(
            Graphics g, string text, float anchorX, float y, Font font,
            Color textColor, Color bgColor, Color borderColor, float s, bool alignRight)
        {
            var sz = g.MeasureString(text, font);
            float padX = 7f * s;
            float padY = 2f * s;
            float pw = sz.Width + padX * 2f;
            float ph = sz.Height + padY * 2f;
            float px = alignRight ? anchorX - pw : anchorX;
            var rect = new RectangleF(px, y, pw, ph);
            using (var path = RoundRect(rect, ph / 2f))
            {
                using (var bg = new SolidBrush(bgColor)) g.FillPath(bg, path);
                using (var pen = new Pen(borderColor, 1f)) g.DrawPath(pen, path);
            }
            using (var br = new SolidBrush(textColor))
                g.DrawString(text, font, br, px + padX, y + padY);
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

            var sorted = report.Models
                .Where(m => m != null && m.TotalTokens > 0)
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

        private static string GetQuotaSectionTag(QuotaSnapshot q, bool refreshing)
        {
            if (refreshing) return "actualizando…";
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
                try
                {
                    return new Font(CachedFontFamily, Math.Max(5.5f, sizePt), style, GraphicsUnit.Point);
                }
                catch
                {
                    return new Font(FontFamily.GenericSansSerif, Math.Max(5.5f, sizePt), FontStyle.Regular, GraphicsUnit.Point);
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
