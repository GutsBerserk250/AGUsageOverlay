using System;
using System.Collections.Generic;
using AgUsage.Core;
using Xunit;

namespace AgUsage.Tests
{
    public sealed class Phase3MinimizedIndicatorTests
    {
        private static UsageState StateWith(int runningCount, params ProjectActivity[] projects)
        {
            return new UsageState
            {
                Activity = new ActivityReport
                {
                    RunningCount = runningCount,
                    Projects = new List<ProjectActivity>(projects),
                },
            };
        }

        [Fact]
        public void Transitions_IdleRunningWaitingCompleted_ResolveStateAndTimerGating()
        {
            // Idle (empty state)
            var idle = new UsageState();
            Assert.Equal(MinimizedIndicatorState.Idle, MinimizedIndicator.ResolveState(idle));
            Assert.Equal(MinimizedIndicator.ColorNeutralHex, MinimizedIndicator.ResolveColorHex(MinimizedIndicatorState.Idle));
            Assert.False(MinimizedIndicator.ShouldAnimate(idle, isVisible: true));
            Assert.False(MinimizedIndicator.ShouldAnimate(idle, isVisible: false));

            // Idle -> Running
            var running = StateWith(1, new ProjectActivity
            {
                ProjectName = "AGUsageOverlay",
                Status = ProjectActivityStatus.Running,
                Agents = new List<AgentActivity>
                {
                    new AgentActivity { Label = "main", Status = ProjectActivityStatus.Running },
                },
            });
            Assert.Equal(MinimizedIndicatorState.Running, MinimizedIndicator.ResolveState(running));
            Assert.Equal(MinimizedIndicator.ColorRunningHex, MinimizedIndicator.ResolveColorHex(MinimizedIndicatorState.Running));
            Assert.True(MinimizedIndicator.ShouldAnimate(running, isVisible: true));
            Assert.False(MinimizedIndicator.ShouldAnimate(running, isVisible: false));
            Assert.False(MinimizedIndicator.ShouldAnimate(running, isVisible: true, isInteracting: true));

            // Running -> Waiting
            var waiting = StateWith(0, new ProjectActivity
            {
                ProjectName = "AGUsageOverlay",
                Status = ProjectActivityStatus.Waiting,
            });
            Assert.Equal(MinimizedIndicatorState.Waiting, MinimizedIndicator.ResolveState(waiting));
            Assert.Equal(MinimizedIndicator.ColorWaitingHex, MinimizedIndicator.ResolveColorHex(MinimizedIndicatorState.Waiting));
            Assert.False(MinimizedIndicator.ShouldAnimate(waiting, isVisible: true));
            Assert.False(MinimizedIndicator.ShouldAnimate(waiting, isVisible: false));

            // Waiting -> Completed
            var completed = StateWith(0, new ProjectActivity
            {
                ProjectName = "AGUsageOverlay",
                Status = ProjectActivityStatus.Completed,
            });
            Assert.Equal(MinimizedIndicatorState.Completed, MinimizedIndicator.ResolveState(completed));
            Assert.Equal(MinimizedIndicator.ColorNeutralHex, MinimizedIndicator.ResolveColorHex(MinimizedIndicatorState.Completed));
            Assert.False(MinimizedIndicator.ShouldAnimate(completed, isVisible: true));

            // Completed -> Idle
            Assert.Equal(MinimizedIndicatorState.Idle, MinimizedIndicator.ResolveState(StateWith(0)));
            Assert.False(MinimizedIndicator.ShouldAnimate(StateWith(0), isVisible: true));
        }

        [Fact]
        public void Priority_RunningOverWaitingOverCompletedOverIdle()
        {
            var runningAndWaiting = StateWith(1,
                new ProjectActivity { ProjectName = "ProjWait", Status = ProjectActivityStatus.Waiting },
                new ProjectActivity { ProjectName = "ProjDone", Status = ProjectActivityStatus.Completed },
                new ProjectActivity { ProjectName = "ProjRun", Status = ProjectActivityStatus.Running });
            Assert.Equal(MinimizedIndicatorState.Running, MinimizedIndicator.ResolveState(runningAndWaiting));
            Assert.True(MinimizedIndicator.ShouldAnimate(runningAndWaiting, isVisible: true));

            var waitingAndCompleted = StateWith(0,
                new ProjectActivity { ProjectName = "ProjDone", Status = ProjectActivityStatus.Completed },
                new ProjectActivity { ProjectName = "ProjWait", Status = ProjectActivityStatus.Waiting });
            Assert.Equal(MinimizedIndicatorState.Waiting, MinimizedIndicator.ResolveState(waitingAndCompleted));
            Assert.False(MinimizedIndicator.ShouldAnimate(waitingAndCompleted, isVisible: true));

            var completedAndRecent = StateWith(0,
                new ProjectActivity { ProjectName = "ProjRecent", Status = ProjectActivityStatus.Recent },
                new ProjectActivity { ProjectName = "ProjDone", Status = ProjectActivityStatus.Completed });
            Assert.Equal(MinimizedIndicatorState.Completed, MinimizedIndicator.ResolveState(completedAndRecent));
            Assert.False(MinimizedIndicator.ShouldAnimate(completedAndRecent, isVisible: true));

            // RunningCount == 0 must keep timer stopped even if a stale project item says Running.
            var zeroCountStaleRunning = StateWith(0,
                new ProjectActivity { ProjectName = "Stale", Status = ProjectActivityStatus.Running },
                new ProjectActivity { ProjectName = "WaitMe", Status = ProjectActivityStatus.Waiting });
            Assert.Equal(MinimizedIndicatorState.Waiting, MinimizedIndicator.ResolveState(zeroCountStaleRunning));
            Assert.False(MinimizedIndicator.ShouldAnimate(zeroCountStaleRunning, isVisible: true));
        }

        [Fact]
        public void BuildSummary_RunningShowsProjectAndAgentCount()
        {
            var state = StateWith(1,
                new ProjectActivity { ProjectName = "DoneProj", Status = ProjectActivityStatus.Completed },
                new ProjectActivity
                {
                    ProjectName = "AlphaApp",
                    Status = ProjectActivityStatus.Running,
                    Agents = new List<AgentActivity>
                    {
                        new AgentActivity { Label = "parent", Status = ProjectActivityStatus.Running },
                        new AgentActivity { Label = "sub1", Status = ProjectActivityStatus.Running },
                        new AgentActivity { Label = "sub2", Status = ProjectActivityStatus.Completed },
                    },
                });

            Assert.Equal("AlphaApp · 2 ag.", MinimizedIndicator.BuildSummary(state));
        }

        [Fact]
        public void BuildSummary_RunningFallsBackToRunningCountOrProgress()
        {
            var multiNoAgentList = StateWith(3,
                new ProjectActivity { ProjectName = "Multi", Status = ProjectActivityStatus.Running });
            Assert.Equal("Multi · 3 ag.", MinimizedIndicator.BuildSummary(multiNoAgentList));

            var singleWithSteps = StateWith(1,
                new ProjectActivity
                {
                    ProjectName = "Single",
                    Status = ProjectActivityStatus.Running,
                    CompletedSteps = 4,
                    TotalSteps = 6,
                });
            Assert.Equal("Single 4/6", MinimizedIndicator.BuildSummary(singleWithSteps));
        }

        [Fact]
        public void BuildSummary_WaitingShowsEsperaAndWaitingProject()
        {
            var state = StateWith(0,
                new ProjectActivity { ProjectName = "OtherDone", Status = ProjectActivityStatus.Completed },
                new ProjectActivity { ProjectName = "BetaProj", Status = ProjectActivityStatus.Waiting });

            Assert.Equal("Espera · BetaProj", MinimizedIndicator.BuildSummary(state));
        }

        [Fact]
        public void BuildSummary_CompletedAndIdleUseDefaultOrMetricsOnly()
        {
            var idleEmpty = new UsageState();
            Assert.Equal("Antigravity · Uso semanal", MinimizedIndicator.BuildSummary(idleEmpty));

            var completedOnly = StateWith(0, new ProjectActivity
            {
                ProjectName = "DoneProj",
                Status = ProjectActivityStatus.Completed,
            });
            Assert.Equal("Antigravity · Uso semanal", MinimizedIndicator.BuildSummary(completedOnly));

            var waitingLong = StateWith(0, new ProjectActivity
            {
                ProjectName = "VeryLongProjectName",
                Status = ProjectActivityStatus.Waiting,
            });
            Assert.Equal("Espera · VeryLongProje…", MinimizedIndicator.BuildSummary(waitingLong));
        }

        [Fact]
        public void PulseAlpha_RunningOscillatesInRangeWith1600msCycle_OthersSteady()
        {
            var epoch = new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
            double a0 = MinimizedIndicator.ComputeDotAlpha(MinimizedIndicatorState.Running, epoch);
            double aPeak = MinimizedIndicator.ComputeDotAlpha(MinimizedIndicatorState.Running, epoch.AddMilliseconds(400));
            double aMid = MinimizedIndicator.ComputeDotAlpha(MinimizedIndicatorState.Running, epoch.AddMilliseconds(800));
            double aTrough = MinimizedIndicator.ComputeDotAlpha(MinimizedIndicatorState.Running, epoch.AddMilliseconds(1200));
            double aWrap = MinimizedIndicator.ComputeDotAlpha(MinimizedIndicatorState.Running, epoch.AddMilliseconds(1600));

            Assert.InRange(aPeak, 0.99, 1.0);
            Assert.InRange(aTrough, 0.35, 0.36);
            Assert.True(Math.Abs(a0 - aMid) < 0.001);
            Assert.True(Math.Abs(a0 - aWrap) < 0.001);

            for (int ms = 0; ms <= 1600; ms += 220)
            {
                var t = epoch.AddMilliseconds(ms);
                double r = MinimizedIndicator.ComputeDotAlpha(MinimizedIndicatorState.Running, t);
                Assert.InRange(r, MinimizedIndicator.PulseMinAlpha, MinimizedIndicator.PulseMaxAlpha);
                Assert.Equal(1.0, MinimizedIndicator.ComputeDotAlpha(MinimizedIndicatorState.Waiting, t));
                Assert.Equal(1.0, MinimizedIndicator.ComputeDotAlpha(MinimizedIndicatorState.Completed, t));
                Assert.Equal(1.0, MinimizedIndicator.ComputeDotAlpha(MinimizedIndicatorState.Idle, t));
            }
        }
    }
}
