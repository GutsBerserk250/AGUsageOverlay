using System;
using System.Collections.Generic;
using System.Globalization;

namespace AgUsage.Core
{
    /// <summary>
    /// Parses `agy usage --json` output (and direct/response/summary quota payloads)
    /// into a QuotaSnapshot. Never throws; returns Status=Error on invalid input.
    /// </summary>
    public static class QuotaParser
    {
        public static QuotaSnapshot Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return Error("Respuesta de cuota vacía.");

            object parsed;
            try
            {
                parsed = Json.Parse(json);
            }
            catch
            {
                return Error("La salida de cuota no es JSON válido.");
            }

            var root = parsed as Dictionary<string, object>;
            if (root == null)
                return Error("Formato de cuota inesperado.");

            try
            {
                return ParseRoot(root);
            }
            catch
            {
                return Error("Error al interpretar los datos de cuota.");
            }
        }

        private static QuotaSnapshot ParseRoot(Dictionary<string, object> root)
        {
            // Check optional API error code field (0 / "ok" / "success" / "0" = OK)
            object codeObj;
            if (root.TryGetValue("code", out codeObj) && codeObj != null)
            {
                string failure = GetCodeFailure(codeObj);
                if (failure != null)
                    return Error("Error de API de cuota (" + failure + ").");
            }

            string status = GetString(root, "status");
            var commandObj = GetDict(root, "command");

            Dictionary<string, object> payload;
            if (commandObj != null)
            {
                if (!string.Equals(status, "SUCCESS", StringComparison.Ordinal))
                    return Error("El comando de cuota no devolvió SUCCESS.");

                string cmdName = GetString(commandObj, "name");
                if (!string.Equals(cmdName, "usage", StringComparison.Ordinal))
                    return Error("El comando devuelto no es 'usage'.");

                payload = GetDict(commandObj, "data");
                if (payload == null)
                    return Error("El reporte de cuota no contiene datos.");
            }
            else
            {
                if (status != null)
                    return Error("Falta el objeto command en la respuesta de cuota.");

                payload = GetDict(root, "response") ?? GetDict(root, "summary");
                if (payload == null && root.ContainsKey("groups"))
                    payload = root;

                if (payload == null)
                    return Error("No se encontró el resumen de cuota.");
            }

            var rawGroups = GetList(payload, "groups");
            if (rawGroups == null)
                return Error("Faltan los grupos de cuota.");

            var groups = new List<QuotaGroup>();
            bool hasKnownQuota = false;

            for (int i = 0; i < rawGroups.Count; i++)
            {
                var gDict = rawGroups[i] as Dictionary<string, object>;
                if (gDict == null)
                    continue;

                var group = ParseGroup(gDict);
                if (group == null)
                    continue;

                for (int j = 0; j < group.Buckets.Count; j++)
                {
                    var b = group.Buckets[j];
                    if (!b.Disabled && (b.RemainingFraction.HasValue || b.RemainingAmount.HasValue))
                        hasKnownQuota = true;
                }

                groups.Add(group);
            }

            if (groups.Count == 0)
                return Error("No hay grupos de cuota disponibles.");

            if (!hasKnownQuota)
                return Error("El reporte no contiene cuotas conocidas.");

            return new QuotaSnapshot
            {
                Status = QuotaStatus.Ok,
                Description = GetString(payload, "description") ?? "",
                Groups = groups,
                Error = "",
                FetchedUtc = DateTime.UtcNow,
            };
        }

        private static QuotaGroup ParseGroup(Dictionary<string, object> dict)
        {
            var rawBuckets = GetList(dict, "buckets");
            if (rawBuckets == null || rawBuckets.Count == 0)
                return null;

            var buckets = new List<QuotaBucket>();
            for (int i = 0; i < rawBuckets.Count; i++)
            {
                var bDict = rawBuckets[i] as Dictionary<string, object>;
                if (bDict == null)
                    continue;

                var bucket = ParseBucket(bDict);
                if (bucket != null)
                    buckets.Add(bucket);
            }

            if (buckets.Count == 0)
                return null;

            string name = FirstNonEmpty(
                GetString(dict, "displayName", "display_name"),
                GetString(dict, "name")) ?? "Quota";

            return new QuotaGroup
            {
                Name = name,
                Description = GetString(dict, "description") ?? "",
                Family = ClassifyGroupFamily(name),
                Buckets = buckets,
            };
        }

        private static QuotaBucket ParseBucket(Dictionary<string, object> dict)
        {
            string id = FirstNonEmpty(
                GetString(dict, "bucketId", "bucket_id"),
                GetString(dict, "id"));
            if (id == null)
                return null;

            string name = FirstNonEmpty(
                GetString(dict, "displayName", "display_name"),
                GetString(dict, "name")) ?? id;

            string window = GetString(dict, "window") ?? "";
            string description = GetString(dict, "description") ?? "";
            bool disabled = GetBool(dict, "disabled") ?? false;

            DateTime? resetTimeUtc = null;
            string resetStr = GetString(dict, "resetTime", "reset_time");
            if (!string.IsNullOrWhiteSpace(resetStr))
            {
                DateTimeOffset dto;
                if (DateTimeOffset.TryParse(
                        resetStr.Trim(),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out dto))
                {
                    resetTimeUtc = dto.UtcDateTime;
                }
            }

            double? remainingFraction = GetDouble(dict, "remainingFraction", "remaining_fraction");
            double? remainingAmount = GetDouble(dict, "remainingAmount", "remaining_amount");

            var remainingObj = GetDict(dict, "remaining");
            if (remainingObj != null)
            {
                if (!remainingFraction.HasValue)
                    remainingFraction = GetDouble(remainingObj, "remainingFraction", "remaining_fraction");

                string oneofCase = GetString(remainingObj, "case");
                if (string.Equals(oneofCase, "remainingFraction", StringComparison.Ordinal) ||
                    string.Equals(oneofCase, "remaining_fraction", StringComparison.Ordinal))
                {
                    if (!remainingFraction.HasValue)
                        remainingFraction = GetDouble(remainingObj, "value");
                }
                else if (string.Equals(oneofCase, "remainingAmount", StringComparison.Ordinal) ||
                         string.Equals(oneofCase, "remaining_amount", StringComparison.Ordinal))
                {
                    if (!remainingAmount.HasValue)
                        remainingAmount = GetDouble(remainingObj, "value");
                }

                if (!remainingAmount.HasValue)
                    remainingAmount = GetDouble(remainingObj, "remainingAmount", "remaining_amount");
            }

            // Protobuf-JSON omits 0.0: a bucket with a reset time but no fraction/amount
            // and not disabled represents 0 remaining (exhausted).
            if (!disabled && resetTimeUtc.HasValue && !remainingFraction.HasValue && !remainingAmount.HasValue)
            {
                remainingFraction = 0.0;
            }

            if (remainingFraction.HasValue)
            {
                double f = remainingFraction.Value;
                if (f < 0.0) f = 0.0;
                if (f > 1.0) f = 1.0;
                remainingFraction = f;
            }

            return new QuotaBucket
            {
                Id = id,
                Name = name,
                Window = window,
                Description = description,
                RemainingFraction = remainingFraction,
                RemainingAmount = remainingAmount,
                ResetTimeUtc = resetTimeUtc,
                Disabled = disabled,
            };
        }

        internal static ModelFamily ClassifyGroupFamily(string groupName)
        {
            if (string.IsNullOrEmpty(groupName))
                return ModelFamily.Other;

            string lower = groupName.ToLowerInvariant();
            if (lower.IndexOf("claude", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("gpt", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("3p", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("third", StringComparison.Ordinal) >= 0)
                return ModelFamily.Claude;

            if (lower.IndexOf("gemini", StringComparison.Ordinal) >= 0)
                return ModelFamily.Gemini;

            return ModelFamily.Other;
        }

        private static string GetCodeFailure(object codeObj)
        {
            if (codeObj is double)
            {
                double d = (double)codeObj;
                if (d == 0.0) return null;
                return d.ToString(CultureInfo.InvariantCulture);
            }
            if (codeObj is string)
            {
                string s = ((string)codeObj).Trim();
                string l = s.ToLowerInvariant();
                if (l == "ok" || l == "success" || l == "0")
                    return null;
                return s;
            }
            return "invalid";
        }

        private static QuotaSnapshot Error(string message)
        {
            return new QuotaSnapshot
            {
                Status = QuotaStatus.Error,
                Error = message,
                FetchedUtc = DateTime.UtcNow,
            };
        }

        private static object GetField(Dictionary<string, object> dict, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val))
                    return val;
            }
            return null;
        }

        private static string GetString(Dictionary<string, object> dict, params string[] keys)
        {
            object val = GetField(dict, keys);
            return val as string;
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> dict, params string[] keys)
        {
            object val = GetField(dict, keys);
            return val as Dictionary<string, object>;
        }

        private static List<object> GetList(Dictionary<string, object> dict, params string[] keys)
        {
            object val = GetField(dict, keys);
            return val as List<object>;
        }

        private static bool? GetBool(Dictionary<string, object> dict, params string[] keys)
        {
            object val = GetField(dict, keys);
            if (val is bool)
                return (bool)val;
            return null;
        }

        private static double? GetDouble(Dictionary<string, object> dict, params string[] keys)
        {
            object val = GetField(dict, keys);
            if (val is double)
            {
                double d = (double)val;
                if (double.IsNaN(d) || double.IsInfinity(d))
                    return null;
                return d;
            }
            return null;
        }

        private static string FirstNonEmpty(string a, string b)
        {
            if (a != null)
            {
                string ta = a.Trim();
                if (ta.Length > 0) return ta;
            }
            if (b != null)
            {
                string tb = b.Trim();
                if (tb.Length > 0) return tb;
            }
            return null;
        }
    }
}
