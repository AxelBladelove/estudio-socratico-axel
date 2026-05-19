using Estudio.Setup.Core;
using Estudio.Setup.Services;

namespace Estudio.Setup.Tests;

public sealed class DesiredStateSetupNodesTests
{
    [Fact]
    public async Task WorkspaceReadyNode_plans_actions_for_incomplete_steps()
    {
        var node = new WorkspaceReadyNode(new ISetupStep[]
        {
            new FakeStep("git-workspace", detect: StepResult.Missing("git-workspace missing")),
            new FakeStep("git-identity", detect: StepResult.Ok("identity ok")),
            new FakeStep("git-remotes", detect: StepResult.Warning("remotes drifted")),
        });

        var detected = await node.DetectAsync(new SetupContext(new SetupOptions(SetupMode.Install)), CancellationToken.None);
        var plan = await node.PlanAsync(new SetupContext(new SetupOptions(SetupMode.Install)), detected, CancellationToken.None);

        Assert.Equal(SetupNodeStatus.ActionRequired, detected.Status);
        Assert.True(plan.RequiresChanges);
        Assert.Equal(new[] { "git-workspace", "git-remotes" }, plan.ApplyActions.Select(action => action.StepId));
    }

    [Fact]
    public async Task WorkspaceReadyNode_update_plan_runs_update_for_every_step_even_when_ready()
    {
        var node = new WorkspaceReadyNode(new ISetupStep[]
        {
            new FakeStep("git-workspace", detect: StepResult.Ok("workspace ok")),
            new FakeStep("git-remotes", detect: StepResult.Ok("remotes ok")),
        });

        var context = new SetupContext(new SetupOptions(SetupMode.Update));
        var detected = await node.DetectAsync(context, CancellationToken.None);
        var plan = await node.PlanAsync(context, detected, CancellationToken.None);
        var result = await node.ApplyAsync(context, plan, CancellationToken.None);

        Assert.Equal(SetupNodeStatus.Ready, detected.Status);
        Assert.True(plan.RequiresChanges);
        Assert.Equal(new[] { "git-workspace", "git-remotes" }, plan.ApplyActions.Select(action => action.StepId));
        Assert.All(plan.ApplyActions, action => Assert.Equal("update", action.Phase));
        Assert.True(result.IsReady);
    }

    [Fact]
    public async Task WorkspaceReadyNode_update_plan_installs_missing_steps_and_updates_ready_steps()
    {
        var node = new WorkspaceReadyNode(new ISetupStep[]
        {
            new FakeStep("git-workspace", detect: StepResult.Missing("workspace missing")),
            new FakeStep("git-remotes", detect: StepResult.Ok("remotes ok")),
        });

        var context = new SetupContext(new SetupOptions(SetupMode.Update));
        var detected = await node.DetectAsync(context, CancellationToken.None);
        var plan = await node.PlanAsync(context, detected, CancellationToken.None);

        Assert.Equal(SetupNodeStatus.ActionRequired, detected.Status);
        Assert.Collection(
            plan.ApplyActions,
            action =>
            {
                Assert.Equal("git-workspace", action.StepId);
                Assert.Equal("install", action.Phase);
            },
            action =>
            {
                Assert.Equal("git-remotes", action.StepId);
                Assert.Equal("update", action.Phase);
            });
    }

    [Fact]
    public async Task WorkspaceReadyNode_reinstall_repairs_every_step_even_when_detection_is_ready()
    {
        var workspace = new FakeStep("git-workspace", detect: StepResult.Ok("workspace ok"));
        var remotes = new FakeStep("git-remotes", detect: StepResult.Ok("remotes ok"));
        var node = new WorkspaceReadyNode(new ISetupStep[] { workspace, remotes });

        var context = new SetupContext(new SetupOptions(SetupMode.Reinstall));
        var detected = await node.DetectAsync(context, CancellationToken.None);
        var plan = await node.PlanAsync(context, detected, CancellationToken.None);
        var result = await node.RepairAsync(context, Assert.Single(plan.RepairActions), CancellationToken.None);

        Assert.Equal(SetupNodeStatus.Ready, detected.Status);
        Assert.True(plan.RequiresChanges);
        Assert.True(result.IsReady);
        Assert.Equal(1, workspace.RepairCalls);
        Assert.Equal(1, remotes.RepairCalls);
    }

    [Fact]
    public async Task Verify_action_required_uses_specific_step_message_instead_of_install_prompt()
    {
        var node = new ExercisesReadyNode(new ISetupStep[]
        {
            new FakeStep("exercism-c-track", verify: StepResult.Missing("Exercism: falta token. Abre la pagina del token.")),
            new FakeStep("exercise-catalog", verify: StepResult.Ok("catalog ok")),
        });

        var result = await node.VerifyAsync(new SetupContext(new SetupOptions(SetupMode.Verify)), CancellationToken.None);

        Assert.Equal(SetupNodeStatus.ActionRequired, result.Status);
        Assert.Contains("falta token", result.HumanMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Voy a preparar", result.HumanMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExtensionReadyNode_human_message_hides_internal_step_names()
    {
        var node = new ExtensionReadyNode(new ISetupStep[]
        {
            new FakeStep("git-remote-step", detect: StepResult.Missing("git-remote-step failed badly")),
        });

        var detected = await node.DetectAsync(new SetupContext(new SetupOptions(SetupMode.Install)), CancellationToken.None);

        Assert.DoesNotContain("git-remote-step", detected.HumanMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("git-remote-step", detected.TechnicalMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GitHubReadyNode_repair_retries_non_ready_steps()
    {
        var broken = new FakeStep(
            "github-auth",
            detect: StepResult.Fail("gh auth broken"),
            repair: StepResult.Ok("gh auth repaired"));
        var node = new GitHubReadyNode(new ISetupStep[]
        {
            new FakeStep("github-cli", detect: StepResult.Ok("gh ok")),
            broken,
        });

        var detected = await node.DetectAsync(new SetupContext(new SetupOptions(SetupMode.Repair)), CancellationToken.None);
        var plan = await node.PlanAsync(new SetupContext(new SetupOptions(SetupMode.Repair)), detected, CancellationToken.None);
        var result = await node.RepairAsync(new SetupContext(new SetupOptions(SetupMode.Repair)), Assert.Single(plan.RepairActions), CancellationToken.None);

        Assert.Equal(SetupNodeStatus.RepairRequired, detected.Status);
        Assert.True(result.IsReady);
        Assert.Equal(1, broken.RepairCalls);
    }

    private sealed class FakeStep : ISetupStep
    {
        private readonly StepResult _detect;
        private readonly StepResult _install;
        private readonly StepResult _repair;
        private readonly StepResult _verify;

        public FakeStep(
            string id,
            StepResult? detect = null,
            StepResult? install = null,
            StepResult? repair = null,
            StepResult? verify = null)
        {
            Id = id;
            Name = id;
            _detect = detect ?? StepResult.Ok("detected");
            _install = install ?? StepResult.Ok("installed");
            _repair = repair ?? StepResult.Ok("repaired");
            _verify = verify ?? StepResult.Ok("verified");
        }

        public string Id { get; }
        public string Name { get; }
        public int RepairCalls { get; private set; }
        public int UpdateCalls { get; private set; }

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
            UpdateCalls++;
            return Task.FromResult(_install);
        }

        public Task<StepResult> RepairAsync(SetupContext context, CancellationToken cancellationToken)
        {
            RepairCalls++;
            return Task.FromResult(_repair);
        }

        public Task<StepResult> VerifyAsync(SetupContext context, CancellationToken cancellationToken)
        {
            return Task.FromResult(_verify);
        }
    }
}
