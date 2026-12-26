using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AgUsage.Core
{
    public static class ModelNames
    {
        internal const string DefaultModel = "gemini-internal-model";
        private const string UnresolvedPlaceholderPrefix = "model_placeholder_m";
        private const string UnresolvedIdPrefix = "antigravity-model-";

        private static readonly object AliasLock = new object();
        private static Dictionary<string, string> _dynamicAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static bool _diskAliasesLoaded;

        public static void LoadDynamicAliases(IDictionary<string, string> aliases)
        {
            var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (aliases != null)
            {
                foreach (var kv in aliases)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        next[kv.Key.Trim()] = kv.Value.Trim();
                }
            }
            lock (AliasLock)
            {
                _dynamicAliases = next;
                _diskAliasesLoaded = true;
            }
        }

        public static void EnsureDiskAliasesLoaded()
        {
            lock (AliasLock)
            {
                if (_diskAliasesLoaded)
                    return;
                _diskAliasesLoaded = true;
            }
            try
            {
                string path = Path.Combine(SettingsStore.Dir, "model_aliases.json");
                if (!File.Exists(path))
                    return;
                string text = File.ReadAllText(path, Encoding.UTF8);
                var dict = Json.Parse(text) as Dictionary<string, object>;
                if (dict == null)
                    return;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in dict)
                {
                    var s = kv.Value as string;
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(s))
                        map[kv.Key.Trim()] = s.Trim();
                }
                lock (AliasLock)
                {
                    _dynamicAliases = map;
                }
            }
            catch
            {
                // Ignore corrupt or missing optional alias file.
            }
        }

        private static bool TryGetDynamicAlias(string key, out string mapped)
        {
            EnsureDiskAliasesLoaded();
            lock (AliasLock)
            {
                return _dynamicAliases.TryGetValue(key, out mapped);
            }
        }

        private static readonly string[] GeminiFlashEffortFamilies =
        {
            "gemini-3.8-flash",
            "gemini-3.7-flash",
            "gemini-3.6-flash",
            "gemini-3.5-flash",
        };

        private static readonly string[] GeminiFlashEfforts = { "high", "medium", "low" };

        private static readonly Dictionary<string, string> DisplayOverrides =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "gemini-internal-model", "Gemini (interno)" },
                { "gemini-4-argon", "Gemini 4 Argon" },
                { "gemini-4-neon", "Gemini 4 Neon" },
                { "gemini-neon", "Gemini Neon" },
                { "gemini-4-helium", "Gemini 4 Helium" },
                { "gemini-helium", "Gemini Helium" },
                { "gemini-4-carbon", "Gemini 4 Carbon" },
                { "gemini-carbon", "Gemini Carbon" },
                { "gemini-4-hydrogen", "Gemini 4 Hydrogen" },
                { "gemini-4-hydrogen-tiered-high", "Gemini 4 Hydrogen (High)" },
                { "gemini-4-hydrogen-tiered-xhigh", "Gemini 4 Hydrogen (XHigh)" },
                { "gemini-hydrogen", "Gemini Hydrogen" },
                { "gemini-3.8-flash", "Gemini 3.8 Flash" },
                { "gemini-3.8-flash-high", "Gemini 3.8 Flash (High)" },
                { "gemini-3.8-flash-medium", "Gemini 3.8 Flash (Medium)" },
                { "gemini-3.8-flash-low", "Gemini 3.8 Flash (Low)" },
                { "gemini-3.7-flash", "Gemini 3.7 Flash" },
                { "gemini-3.7-flash-high", "Gemini 3.7 Flash (High)" },
                { "gemini-3.7-flash-medium", "Gemini 3.7 Flash (Medium)" },
                { "gemini-3.7-flash-low", "Gemini 3.7 Flash (Low)" },
                { "gemini-3.7-pro", "Gemini 3.7 Pro" },
                { "gemini-3.6-flash", "Gemini 3.6 Flash" },
                { "gemini-3.6-flash-high", "Gemini 3.6 Flash (High)" },
                { "gemini-3.6-flash-medium", "Gemini 3.6 Flash (Medium)" },
                { "gemini-3.6-flash-low", "Gemini 3.6 Flash (Low)" },
                { "gemini-3.6-pro", "Gemini 3.6 Pro" },
                { "gemini-3.5-flash", "Gemini 3.5 Flash" },
                { "gemini-3.5-flash-high", "Gemini 3.5 Flash (High)" },
                { "gemini-3.5-flash-medium", "Gemini 3.5 Flash (Medium)" },
                { "gemini-3.5-flash-low", "Gemini 3.5 Flash (Low)" },
                { "gemini-3.5-flash-extra-low", "Gemini 3.5 Flash (Extra Low)" },
                { "gemini-3.1-pro", "Gemini 3.1 Pro" },
                { "gemini-3.1-flash-lite", "Gemini 3.1 Flash Lite" },
                { "gemini-3-pro", "Gemini 3 Pro" },
                { "gemini-3-flash-preview", "Gemini 3 Flash (Preview)" },
                { "gemini-2.5-pro", "Gemini 2.5 Pro" },
                { "gemini-2.5-flash", "Gemini 2.5 Flash" },
                { "gemini-2.5-flash-thinking", "Gemini 2.5 Flash (Thinking)" },
                { "gemini-2.5-flash-lite", "Gemini 2.5 Flash Lite" },
                { "gemini-2.0-flash", "Gemini 2.0 Flash" },
                { "gemini-2.0-pro", "Gemini 2.0 Pro" },
                { "gemini-1.5-flash", "Gemini 1.5 Flash" },
                { "gemini-1.5-pro", "Gemini 1.5 Pro" },
                { "claude-opus-5-5", "Claude Opus 5.5" },
                { "claude-sonnet-5-5", "Claude Sonnet 5.5" },
                { "claude-opus-4-6", "Claude Opus 4.6" },
                { "claude-sonnet-4-6", "Claude Sonnet 4.6" },
                { "claude-4.5-sonnet", "Claude 4.5 Sonnet" },
                { "claude-4.5-haiku", "Claude 4.5 Haiku" },
                { "claude-sonnet-4", "Claude Sonnet 4" },
                { "claude-opus-4", "Claude Opus 4" },
                { "claude-3-7-sonnet", "Claude 3.7 Sonnet" },
                { "claude-3-5-sonnet", "Claude 3.5 Sonnet" },
                { "claude-3-5-haiku", "Claude 3.5 Haiku" },
                { "claude-3-opus", "Claude 3 Opus" },
                { "gpt-oss-120b-medium", "GPT-OSS 120B (Medium)" },
            };

        public static string Normalize(string rawLabel, long? modelId)
        {
            string normalized = NormalizeLabel(rawLabel);
            if (normalized != null)
                return normalized;

            if (modelId.HasValue && modelId.Value > 0)
            {
                string fromId = ModelFromId(modelId.Value);
                if (fromId != null)
                    return fromId;
            }

            return DefaultModel;
        }

        internal static string ModelNameFromId(long modelId)
        {
            switch (modelId)
            {
                case 246: return "gemini-2.5-pro";
                case 312: return "gemini-2.5-flash";
                case 313:
                case 329: return "gemini-2.5-flash-thinking";
                case 330: return "gemini-2.5-flash-lite";
                case 281:
                case 282: return "claude-sonnet-4";
                case 290:
                case 291: return "claude-opus-4";
                case 333:
                case 334: return "claude-4.5-sonnet";
                case 340:
                case 341: return "claude-4.5-haiku";
                case 342: return "model_openai_gpt_oss_120b_medium";
                default:
                    if (modelId >= 1000)
                        return UnresolvedPlaceholderPrefix + (modelId - 1000).ToString(CultureInfo.InvariantCulture);
                    return UnresolvedIdPrefix + modelId.ToString(CultureInfo.InvariantCulture);
            }
        }

        internal static string ModelFromId(long modelId)
        {
            return NormalizeLabel(ModelNameFromId(modelId));
        }

        internal static string RowModel(string model, long? modelId)
        {
            if (!string.IsNullOrWhiteSpace(model))
                return model;
            if (modelId.HasValue && modelId.Value > 0)
                return ModelFromId(modelId.Value);
            return null;
        }

        internal static int ModelResolution(string model)
        {
            if (string.IsNullOrEmpty(model) || model == DefaultModel)
                return 0; // Default
            if (model.StartsWith(UnresolvedPlaceholderPrefix, StringComparison.Ordinal) ||
                model.StartsWith(UnresolvedIdPrefix, StringComparison.Ordinal))
                return 1; // Placeholder
            return 2; // Resolved
        }

        internal static bool IsResolvedModel(string model)
        {
            return ModelResolution(model) == 2;
        }

        internal static string NormalizeLabel(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            string trimmed = raw.Trim();
            string lower = trimmed.ToLowerInvariant();
            string effortVariant = GeminiFlashEffortVariant(lower);
            if (effortVariant != null)
                lower = effortVariant;

            int parenIdx = lower.IndexOf('(');
            string baseStr = parenIdx >= 0 ? lower.Substring(0, parenIdx).Trim() : lower;

            switch (baseStr)
            {
                case "gemini 3.8 flash":
                case "gemini 3.8 flash thinking": return "gemini-3.8-flash";
                case "gemini 3.7 flash":
                case "gemini 3.7 flash thinking": return "gemini-3.7-flash";
                case "gemini 3.7 pro":
                case "gemini 3.7 pro thinking": return "gemini-3.7-pro";
                case "gemini 3.6 flash":
                case "gemini 3 flash": return "gemini-3.6-flash";
                case "gemini 3.6 pro": return "gemini-3.6-pro";
                case "gemini 3 pro":
                case "gemini 3 pro thinking": return "gemini-3-pro";
                case "gemini 2.5 flash": return "gemini-2.5-flash";
                case "gemini 2.5 pro": return "gemini-2.5-pro";
                case "gemini 2.0 flash":
                case "gemini 2 flash": return "gemini-2.0-flash";
                case "gemini 2.0 pro": return "gemini-2.0-pro";
                case "gemini 1.5 flash": return "gemini-1.5-flash";
                case "gemini 1.5 pro": return "gemini-1.5-pro";
                case "model_placeholder_m318": return "gemini-3.8-flash-high";
                case "model_placeholder_m319": return "gemini-3.8-flash-medium";
                case "model_placeholder_m320": return "gemini-3.8-flash-low";
                case "model_placeholder_m298": return "gemini-3.7-flash-high";
                case "model_placeholder_m299": return "gemini-3.7-flash-medium";
                case "model_placeholder_m300": return "gemini-3.7-flash-low";
                case "model_placeholder_m71": return "gemini-3.6-flash-high";
                case "model_placeholder_m72": return "gemini-3.6-flash-medium";
                case "model_placeholder_m73": return "gemini-3.6-flash-low";
                case "model_placeholder_m417":
                case "model_placeholder_m418":
                case "model_placeholder_m419": return "gemini-4-argon";
                case "model_placeholder_m402": return "claude-opus-5-5";
                case "model_placeholder_m50": return "gemini-3.1-flash-lite";
                case "model_placeholder_m26": return "claude-opus-4-6";
                case "model_placeholder_m35": return "claude-sonnet-4-6";
                case "model_placeholder_m36":
                case "model_placeholder_m37":
                case "model_placeholder_m16": return "gemini-3.1-pro";
                case "model_placeholder_m18":
                case "model_placeholder_m84":
                case "model_placeholder_m47": return "gemini-3-flash-preview";
                case "model_placeholder_m132":
                case "model_placeholder_m133": return "gemini-3.5-flash-high";
                case "model_placeholder_m187": return "gemini-3.5-flash-extra-low";
                case "model_placeholder_m20": return "gemini-3.5-flash-medium";
                case "model_openai_gpt_oss_120b_medium": return "gpt-oss-120b-medium";
                case "gemini-pro-default":
                case "gemini-pro-agent": return "gemini-3.1-pro";
                case "gemini-3-flash-agent":
                case "gemini-3-flash-agent-a":
                case "gemini-3-flash-agent-b":
                case "gemini-3-flash-a":
                case "gemini-3-flash-b": return "gemini-3.5-flash-high";
                case "gemini-3-flash-c":
                case "gemini-3-flash": return "gemini-3-flash-preview";
                case "gemini-3.5-flash-low": return "gemini-3.5-flash-medium";
                case "gemini-3.1-pro-high":
                case "gemini-3.1-pro-low": return "gemini-3.1-pro";
                case "gemini-3-pro-high":
                case "gemini-3-pro-low": return "gemini-3-pro";
                case "claude 3.7 sonnet":
                case "claude 3.7 sonnet thinking": return "claude-3-7-sonnet";
                case "claude 3.5 sonnet": return "claude-3-5-sonnet";
                case "claude 3.5 haiku": return "claude-3-5-haiku";
                case "claude 3 opus": return "claude-3-opus";
                default:
                    string dyn;
                    if (TryGetDynamicAlias(baseStr, out dyn) || TryGetDynamicAlias(trimmed, out dyn))
                        return dyn;
                    string converted = baseStr.Replace(' ', '-');
                    if (TryGetDynamicAlias(converted, out dyn))
                        return dyn;
                    if (converted.StartsWith("gemini-", StringComparison.Ordinal) ||
                        converted.StartsWith("claude-", StringComparison.Ordinal) ||
                        converted.StartsWith("gpt-", StringComparison.Ordinal))
                    {
                        return converted;
                    }
                    return trimmed;
            }
        }

        private static string GeminiFlashPricingAlias(string model)
        {
            if (model == "gemini-3.5-flash-extra-low")
                return "gemini-3.5-flash";

            int lastDash = model.LastIndexOf('-');
            if (lastDash <= 0 || lastDash >= model.Length - 1)
                return null;

            string family = model.Substring(0, lastDash);
            string effort = model.Substring(lastDash + 1);

            bool effortMatch = false;
            for (int i = 0; i < GeminiFlashEfforts.Length; i++)
            {
                if (GeminiFlashEfforts[i] == effort)
                {
                    effortMatch = true;
                    break;
                }
            }
            if (!effortMatch)
                return null;

            for (int i = 0; i < GeminiFlashEffortFamilies.Length; i++)
            {
                if (GeminiFlashEffortFamilies[i] == family)
                    return family;
            }
            return null;
        }

        private static string GeminiFlashEffortVariant(string displayName)
        {
            int idx = displayName.IndexOf(" (", StringComparison.Ordinal);
            if (idx < 0)
                return null;
            string baseStr = displayName.Substring(0, idx);
            string rest = displayName.Substring(idx + 2);
            if (!rest.EndsWith(")", StringComparison.Ordinal))
                return null;
            if (baseStr.IndexOf('-') >= 0)
                return null;
            string effort = rest.Substring(0, rest.Length - 1);
            string variant = (baseStr + "-" + effort).Replace(' ', '-');
            return GeminiFlashPricingAlias(variant) != null ? variant : null;
        }

        public static string Display(string normalized)
        {
            if (string.IsNullOrWhiteSpace(normalized))
                return "Modelo desconocido";

            string key = normalized.Trim();
            string exact;
            if (DisplayOverrides.TryGetValue(key, out exact))
                return exact;

            if (key.StartsWith(UnresolvedPlaceholderPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string suffix = key.Substring(UnresolvedPlaceholderPrefix.Length);
                return "Modelo m" + suffix;
            }

            if (key.StartsWith(UnresolvedIdPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string suffix = key.Substring(UnresolvedIdPrefix.Length);
                return "Modelo #" + suffix;
            }

            string suffixLabel = null;
            string core = key;
            string[] suffixes = { "-extra-low", "-xhigh", "-high", "-medium", "-low", "-thinking", "-preview" };
            string[] prettySuffixes = { "Extra Low", "XHigh", "High", "Medium", "Low", "Thinking", "Preview" };
            for (int i = 0; i < suffixes.Length; i++)
            {
                if (core.EndsWith(suffixes[i], StringComparison.OrdinalIgnoreCase))
                {
                    core = core.Substring(0, core.Length - suffixes[i].Length);
                    suffixLabel = prettySuffixes[i];
                    break;
                }
            }

            string[] parts = core.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder();
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i];
                if (i > 0)
                {
                    // Join Claude-style numeric minor version (e.g., claude-opus-5-5 -> 5.5)
                    if (core.StartsWith("claude", StringComparison.OrdinalIgnoreCase) &&
                        IsAllDigits(parts[i - 1]) && IsAllDigits(p))
                    {
                        sb.Append('.');
                        sb.Append(p);
                        continue;
                    }
                    sb.Append(' ');
                }

                string pl = p.ToLowerInvariant();
                if (pl == "gpt")
                    sb.Append("GPT");
                else if (pl == "oss")
                    sb.Append("OSS");
                else if (pl.Length > 1 && IsAllDigits(pl.Substring(0, pl.Length - 1)) && (pl[pl.Length - 1] == 'b' || pl[pl.Length - 1] == 'm'))
                    sb.Append(pl.ToUpperInvariant());
                else if (p.Length > 0)
                    sb.Append(char.ToUpperInvariant(p[0])).Append(p.Substring(1));
            }

            if (suffixLabel != null)
            {
                sb.Append(" (");
                sb.Append(suffixLabel);
                sb.Append(')');
            }

            return sb.ToString();
        }

        public static ModelFamily FamilyOf(string normalized)
        {
            if (string.IsNullOrEmpty(normalized))
                return ModelFamily.Other;

            string lower = normalized.ToLowerInvariant();
            if (lower.StartsWith("claude", StringComparison.Ordinal) ||
                lower.IndexOf("opus", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("sonnet", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("haiku", StringComparison.Ordinal) >= 0)
                return ModelFamily.Claude;

            if (lower.StartsWith("gpt", StringComparison.Ordinal) ||
                lower.IndexOf("oss", StringComparison.Ordinal) >= 0)
                return ModelFamily.Gpt;

            if (lower.StartsWith("gemini", StringComparison.Ordinal))
                return ModelFamily.Gemini;

            return ModelFamily.Other;
        }

        private static bool IsAllDigits(string s)
        {
            if (string.IsNullOrEmpty(s))
                return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] < '0' || s[i] > '9')
                    return false;
            }
            return true;
        }
    }
}
