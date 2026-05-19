using Estudio.Setup.Core;

namespace Estudio.Setup.Tests;

public class NonBlockingSetupStepTests
{
    [Fact]
    public async Task Verify_mode_converts_non_blocking_missing_step_to_warning()
    {
        var step = new OptionalStep(
            StepResult.Missing("Gemini missing"),
            verify: StepResult.Missing("Gemini still missing"));
        var engine = new SetupEngine(new[] { step });

        var report = await engine.RunAsync(new SetupOptions(SetupMode.Verify), CancellationToken.None);

        Assert.True(report.Success);
        Assert.All(report.Steps, execution => Assert.True(execution.Result.IsWarning));
        Assert.Contains(report.Steps, execution => execution.Result.Message.Contains("Gemini missing"));
    }

    [Fact]
    public async Task Install_mode_continues_when_non_blocking_action_fails()
    {
        var step = new OptionalStep(
            detect: StepResult.Missing("Gemini missing"),
            install: StepResult.Fail("Gemini unavailable"),
            verify: StepResult.Missing("Gemini still missing"));
        var engine = new SetupEngine(new[] { step });

        var report = await engine.RunAsync(new SetupOptions(SetupMode.Install), CancellationToken.None);

        Assert.True(report.Success);
        Assert.All(report.Steps, execution => Assert.True(execution.Result.IsWarning));
    }

    [Fact]
    public async Task Desired_state_install_keeps_non_blocking_step_failures_as_warnings()
    {
        var step = new OptionalStep(
            detect: StepResult.Missing("Gemini missing"),
            install: StepResult.Fail("Gemini unavailable"),
            verify: StepResult.Missing("Gemini still missing"));
        var node = new OptionalNode(new[] { step });
        var engine = new DesiredStateSetupEngine(new[] { node });

        var report = await engine.RunAsync(new SetupOptions(SetupMode.Install), CancellationToken.None);

        Assert.True(report.Success);
        var nodeReport = Assert.Single(report.Nodes);
        Assert.Equal(SetupNodeStatus.ActionRequired, nodeReport.DetectResult.Status);
        Assert.Equal(SetupNodeStatus.Ready, nodeReport.ActionResult!.Status);
        Assert.Equal(SetupNodeStatus.Ready, nodeReport.VerifyResult.Status);
        Assert.All(
            nodeReport.VerifyResult.StepExecutions,
            execution => Assert.True(execution.Result.IsWarning));
    }

    private sealed class OptionalNode : StepBackedSetupStateNode
    {
        public OptionalNode(IEnumerable<ISetupStep> steps)
            : base("optional-ready", "optional", steps)
        {
        }

        protected override string ReadyHumanMessage => "Optional ready.";
        protected override string PendingHumanMessage => "Optional pending.";
        protected override string RepairHumanMessage => "Optional repair.";
        protected override string AppliedHumanMessage => "Optional applied.";
        protected override string RepairedHumanMessage => "Optional repaired.";
    }

    private sealed class OptionalStep : ISetupStep, INonBlockingSetupStep
    {
        private readonly StepResult _detect;
        private readonly StepResult _install;
        private readonly StepResult _verify;

        public OptionalStep(
            StepResult detect,
            StepResult? install = null,
            StepResult? verify = null)
        {
            _detect = detect;
            _install = install ?? StepResult.Ok("installed");
            _verify = verify ?? StepResult.Ok("verified");
        }

        public string Id => "gemini";
        public string Name => "Gemini";

        public Task<StepResult> DetectAsync(SetupContext context, CancellationToken cancellationToken)
        {
            return Task.FromResult(_detect);
        }

        public Task<StepResult> InstallAsync(SetupContext context, CancellationToken cancellationToken)
        {
            return Task.FromResult(_install);
        }

        public Task<StepResult> UpdateAsync(SetupContext context, CancellationToken cancellationToken)
        {
            return Task.FromResult(_install);
        }

        public Task<StepResult> RepairAsync(SetupContext context, CancellationToken cancellationToken)
        {
            return Task.FromResult(_install);
        }

        public Task<StepResult> VerifyAsync(SetupContext context, CancellationToken cancellationToken)
        {
            return Task.FromResult(_verify);
        }
    }
}
