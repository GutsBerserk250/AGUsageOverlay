using System;
using System.Collections.Generic;

namespace AgUsage.Core
{
    /// <summary>Visual indicator state for the semi-minimized floating pill.</summary>
    public enum MinimizedIndicatorState
    {
        Idle = 0,
        Completed = 1,
        Waiting = 2,
        Running = 3,
    }

    /// <summary>
    /// Pure (net48 + net8.0) state resolution, animation gating, pulse math, and
    /// compact summary formatting shared by the overlay pill renderer, window timers,
    /// and unit tests.
    /// </summary>
    public static class MinimizedIndicator
    {
        public const int AnimIntervalMs = 220;
        public const double PulseCycleMs = 1600.0;
        public const double PulseMinAlpha = 0.35;
        public const double PulseMaxAlpha = 1.0;

        public const string ColorRunningHex = "#38BDF8";
        public const string ColorWaitingHex = "#F59E0B";
        public const string ColorNeutralHex = "#9AA0A6";

        public static bool HasRunningProjects(UsageState state)
        {
            return state != null && state.Activity != null && state.Activity.RunningCount > 0;
        }

        /// <summary>
        /// Resolves the pill indicator state with strict priority:
        /// Running (RunningCount &gt; 0) &gt; Waiting (&gt;=1 project Waiting) &gt; Completed &gt; Idle.
        /// </summary>
        public static MinimizedIndicatorState ResolveState(UsageState state)
        {
            return ResolveState(state != null ? state.Activity : null);
        }

        public static MinimizedIndicatorState ResolveState(ActivityReport activity)
        {
            if (activity == null)
                return MinimizedIndicatorState.Idle;

            if (activity.RunningCount > 0)
                return MinimizedIndicatorState.Running;

            bool hasWaiting = false;
            bool hasCompleted = false;
            if (activity.Projects != null)
            {
                for (int i = 0; i < activity.Projects.Count; i++)
                {
                    var p = activity.Projects[i];
                    if (p == null) continue;
                    if (p.Status == ProjectActivityStatus.Waiting)
                    {
                        hasWaiting = true;
                        break;
                    }
                    if (p.Status == ProjectActivityStatus.Completed)
                    {
                        hasCompleted = true;
                    }
                }
            }

            if (hasWaiting) return MinimizedIndicatorState.Waiting;
            if (hasCompleted) return MinimizedIndicatorState.Completed;
            return MinimizedIndicatorState.Idle;
        }

        public static string ResolveColorHex(MinimizedIndicatorState state)
        {
            switch (state)
            {
                case MinimizedIndicatorState.Running: return ColorRunningHex;
                case MinimizedIndicatorState.Waiting: return ColorWaitingHex;
                default: return ColorNeutralHex;
            }
        }

        /// <summary>
        /// Returns true only when the overlay is visible, not being dragged/resized,
        /// and at least one project is actively running (RunningCount &gt; 0).
        /// </summary>
        public static bool ShouldAnimate(UsageState state, bool isVisible, bool isInteracting = false)
        {
            return ShouldAnimate(ResolveState(state), isVisible, isInteracting);
        }

        public static bool ShouldAnimate(MinimizedIndicatorState state, bool isVisible, bool isInteracting = false)
        {
            return isVisible && !isInteracting && state == MinimizedIndicatorState.Running;
        }

        /// <summary>
        /// Sine-wave alpha factor in [0.35, 1.0] with a ~1.6 s cycle for Running state.
        /// </summary>
        public static double ComputePulseFactor(DateTime nowUtc)
        {
            double totalMs = nowUtc.Ticks / (double)TimeSpan.TicksPerMillisecond;
            double msInCycle = totalMs % PulseCycleMs;
            if (msInCycle < 0.0) msInCycle += PulseCycleMs;
            double phase01 = msInCycle / PulseCycleMs;
            double wave = 0.5 + 0.5 * Math.Sin(phase01 * Math.PI * 2.0);
            double alpha = PulseMinAlpha + (PulseMaxAlpha - PulseMinAlpha) * wave;
            return Math.Max(PulseMinAlpha, Math.Min(PulseMaxAlpha, alpha));
        }

        /// <summary>
        /// Returns pulsing alpha [0.35, 1.0] when Running, or steady 1.0 for Waiting/Completed/Idle.
        /// </summary>
        public static double ComputeDotAlpha(MinimizedIndicatorState state, DateTime nowUtc)
        {
            if (state == MinimizedIndicatorState.Running)
                return ComputePulseFactor(nowUtc);
            return 1.0;
        }

        public static string BuildSummary(UsageState state)
        {
            if (state == null)
                return "Antigravity · Uso semanal";

            var parts = new List<string>();
            var activity = state.Activity;
            var indicator = ResolveState(activity);

            if (indicator == MinimizedIndicatorState.Running && activity != null)
            {
                var primary = FindPrimaryRunningProject(activity);
                string name = ShortProjectName(primary, "Activo");
                int runningAgents = CountRunningAgents(primary);

                if (runningAgents > 0)
                {
                    parts.Add(name + " · " + runningAgents + " ag.");
                }
                else if (activity.RunningCount > 1)
                {
                    parts.Add(name + " · " + activity.RunningCount + " ag.");
                }
                else
                {
                    string prog = "";
                    if (primary != null)
                    {
                        if (primary.TotalSteps > 0)
                            prog = " " + primary.CompletedSteps + "/" + primary.TotalSteps;
                        else if (primary.StepCount > 0)
                            prog = " P" + primary.StepCount;
                    }
                    parts.Add(name + prog);
                }
            }
            else if (indicator == MinimizedIndicatorState.Waiting && activity != null)
            {
                var waitingProj = FindFirstWaitingProject(activity);
                string name = ShortProjectName(waitingProj, "Proyecto");
                parts.Add("Espera · " + name);
            }

            if (state.Quota != null && state.Quota.Status == QuotaStatus.Ok && state.Quota.Groups != null)
            {
                int quotaBudget = parts.Count > 0 ? 1 : 2;
                int added = 0;
                foreach (var grp in state.Quota.Groups)
                {
                    if (grp == null) continue;
                    QuotaBucket wk = null;
                    if (grp.Buckets != null)
                    {
                        foreach (var b in grp.Buckets)
                        {
                            if (b != null && b.IsWeekly && b.UsedFraction.HasValue)
                            {
                                wk = b;
                                break;
                            }
                        }
                    }
                    if (wk != null)
                    {
                        string tag = grp.Family == ModelFamily.Gemini ? "G"
                                   : grp.Family == ModelFamily.Claude ? "C"
                                   : grp.Family == ModelFamily.Gpt ? "O" : "M";
                        int usedPct = (int)Math.Round(wk.UsedFraction.Value * 100);
                        parts.Add(tag + " " + usedPct + "%");
                        added++;
                    }
                    if (added >= quotaBudget) break;
                }
            }

            if (state.Tokens != null && state.Tokens.TotalTokens > 0)
            {
                parts.Add(Fmt.Tokens(state.Tokens.TotalTokens));
            }

            if (state.Updates != null &&
                state.Updates.OverlayUpdateAvailable &&
                !string.IsNullOrEmpty(state.Updates.LatestOverlayVersion))
            {
                parts.Add("↑v" + state.Updates.LatestOverlayVersion);
            }

            if (parts.Count == 0)
                return "Antigravity · Uso semanal";

            return string.Join(" · ", parts);
        }

        private static ProjectActivity FindPrimaryRunningProject(ActivityReport activity)
        {
            if (activity == null || activity.Projects == null)
                return null;

            ProjectActivity firstNonNull = null;
            for (int i = 0; i < activity.Projects.Count; i++)
            {
                var p = activity.Projects[i];
                if (p == null) continue;
                if (firstNonNull == null) firstNonNull = p;
                if (p.IsRunning) return p;
            }
            return firstNonNull;
        }

        private static ProjectActivity FindFirstWaitingProject(ActivityReport activity)
        {
            if (activity == null || activity.Projects == null)
                return null;

            for (int i = 0; i < activity.Projects.Count; i++)
            {
                var p = activity.Projects[i];
                if (p != null && p.Status == ProjectActivityStatus.Waiting)
                    return p;
            }
            return null;
        }

        private static int CountRunningAgents(ProjectActivity project)
        {
            if (project == null || project.Agents == null)
                return 0;

            int count = 0;
            for (int i = 0; i < project.Agents.Count; i++)
            {
                var a = project.Agents[i];
                if (a != null && a.IsRunning)
                    count++;
            }
            return count;
        }

        private static string ShortProjectName(ProjectActivity project, string fallback)
        {
            string name = (project != null && !string.IsNullOrWhiteSpace(project.ProjectName))
                ? project.ProjectName.Trim()
                : fallback;
            if (name.Length > 14)
                name = name.Substring(0, 13) + "…";
            return name;
        }
    }
}
