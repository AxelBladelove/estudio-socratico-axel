using Estudio.Setup.Core;
using Estudio.Setup.Windows;

namespace Estudio.Setup.Tests;

public sealed class WindowsSetupExperienceMapperTests
{
    [Fact]
    public void CreateBlocks_matches_desired_state_execution_order()
    {
        var blocks = WindowsSetupExperienceMapper.CreateBlocks();

        Assert.Equal(
            new[]
            {
                "github-ready",
                "workspace-ready",
                "vscode-ready",
                "extension-ready",
                "compiler-ready",
                "exercises-ready",
            },
            blocks.Select(block => block.Id));
    }

    [Fact]
    public void CreateBlocks_uses_verify_language_for_verify_runs()
    {
        var blocks = WindowsSetupExperienceMapper.CreateBlocks(SetupMode.Verify);

        Assert.All(blocks, block => Assert.StartsWith("Verificando", block.Title, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(blocks, block => block.Id == "exercises-ready" && block.Title == "Verificando Exercism y ejercicios");
    }

    [Fact]
    public void ApplyProgress_marks_started_node_as_running()
    {
        var blocks = WindowsSetupExperienceMapper.CreateBlocks();

        WindowsSetupExperienceMapper.ApplyProgress(
            blocks,
            new DesiredStateNodePhaseStarted("workspace-ready", "tu carpeta de estudio", "apply", "Creando tu carpeta de estudio..."));

        var block = blocks.First(entry => entry.Id == "workspace-ready");
        Assert.Equal(SetupExecutionBlockStatus.Running, block.Status);
        Assert.Equal("En curso", block.StatusLabel);
        Assert.Equal("•", block.StatusGlyph);
        Assert.Equal("Creando tu carpeta de estudio...", block.HumanMessage);
    }

    [Fact]
    public void ApplyProgress_ignores_unknown_future_blocks_instead_of_throwing()
    {
        var blocks = WindowsSetupExperienceMapper.CreateBlocks();

        var exception = Record.Exception(() => WindowsSetupExperienceMapper.ApplyProgress(
            blocks,
            new DesiredStateNodePhaseStarted("future-ready", "futuro", "detect", "Detectando futuro...")));

        Assert.Null(exception);
        Assert.DoesNotContain(blocks, block => block.Id == "future-ready");
    }

    [Fact]
    public async Task ApplyProgress_maps_node_events_to_human_blocks_without_exposing_internal_ids()
    {
        var blocks = WindowsSetupExperienceMapper.CreateBlocks();
        var result = new SetupNodeResult(
            "compiler-ready",
            "el compilador de C",
            SetupNodeStatus.Failed,
            "No pude instalar MSYS2 automaticamente.",
            "msys2-toolchain failed",
            Array.Empty<StepExecution>());

        WindowsSetupExperienceMapper.ApplyProgress(
            blocks,
            new DesiredStateNodePhaseFinished("compiler-ready", "el compilador de C", "verify", result));

        var block = blocks.First(entry => entry.Id == "compiler-ready");
        Assert.Equal("No pude instalar MSYS2 automaticamente.", WindowsSetupExperienceMapper.HumanFailureMessage(block));
        Assert.DoesNotContain("msys2-toolchain", block.HumanMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("msys2-toolchain", block.TechnicalMessage, StringComparison.OrdinalIgnoreCase);
        await Task.CompletedTask;
    }

    [Fact]
    public void ApplyProgress_does_not_hide_failed_action_when_later_verify_is_pending()
    {
        var blocks = WindowsSetupExperienceMapper.CreateBlocks();
        var failedApply = new SetupNodeResult(
            "exercises-ready",
            "tus ejercicios",
            SetupNodeStatus.Failed,
            "No pude dejar Exercism listo.",
            "exercism-c-track.apply: token invalido",
            Array.Empty<StepExecution>());
        var pendingVerify = new SetupNodeResult(
            "exercises-ready",
            "tus ejercicios",
            SetupNodeStatus.ActionRequired,
            "Falta terminar Exercism.",
            "exercism-c-track.verify: falta token",
            Array.Empty<StepExecution>());

        WindowsSetupExperienceMapper.ApplyProgress(
            blocks,
            new DesiredStateNodePhaseFinished("exercises-ready", "tus ejercicios", "apply", failedApply));
        WindowsSetupExperienceMapper.ApplyProgress(
            blocks,
            new DesiredStateNodePhaseFinished("exercises-ready", "tus ejercicios", "verify", pendingVerify));

        var block = blocks.First(entry => entry.Id == "exercises-ready");
        Assert.Equal(SetupExecutionBlockStatus.Failed, block.Status);
        Assert.Contains("falta token", block.TechnicalMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApplyProgress_marks_verify_action_required_as_warning_not_stale_pending()
    {
        var blocks = WindowsSetupExperienceMapper.CreateBlocks(SetupMode.Verify);
        var result = new SetupNodeResult(
            "exercises-ready",
            "tus ejercicios",
            SetupNodeStatus.ActionRequired,
            "Exercism: falta token. Abre la pagina del token.",
            "exercism-c-track.verify: falta token",
            Array.Empty<StepExecution>());

        WindowsSetupExperienceMapper.ApplyProgress(
            blocks,
            new DesiredStateNodePhaseFinished("exercises-ready", "tus ejercicios", "verify", result),
            SetupMode.Verify);

        var block = blocks.First(entry => entry.Id == "exercises-ready");
        Assert.Equal(SetupExecutionBlockStatus.Warning, block.Status);
        Assert.Equal("Atencion", block.StatusLabel);
        Assert.Contains("falta token", block.HumanMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GuidedHelpUrl_returns_exercism_pages_for_exercises_block()
    {
        var block = new InstallerProgressBlock("exercises-ready", "Preparando ejercicios", "Preparando ejercicios...")
        {
            TechnicalMessage = Steps.ExercismCTrackStep.CTrackUrl,
            Status = SetupExecutionBlockStatus.Failed,
        };

        var url = WindowsSetupExperienceMapper.GuidedHelpUrl(block);

        Assert.Equal(Steps.ExercismCTrackStep.CTrackUrl, url);
    }

    [Fact]
    public void ApplyProgress_redacts_secret_like_technical_details()
    {
        var blocks = WindowsSetupExperienceMapper.CreateBlocks();
        var result = new SetupNodeResult(
            "exercises-ready",
            "tus ejercicios",
            SetupNodeStatus.Failed,
            "No pude dejar Exercism listo.",
            "exercism configure --token token-1234567890abcdefghijklmnop",
            Array.Empty<StepExecution>());

        WindowsSetupExperienceMapper.ApplyProgress(
            blocks,
            new DesiredStateNodePhaseFinished("exercises-ready", "tus ejercicios", "apply", result));

        var block = blocks.First(entry => entry.Id == "exercises-ready");
        Assert.DoesNotContain("token-1234567890abcdefghijklmnop", block.TechnicalMessage, StringComparison.Ordinal);
        Assert.Contains("EXERCISM_TOKEN_REDACTED", block.TechnicalMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("github-ready")]
    [InlineData("workspace-ready")]
    [InlineData("vscode-ready")]
    [InlineData("extension-ready")]
    [InlineData("compiler-ready")]
    [InlineData("exercises-ready")]
    [InlineData("gemini-ready")]
    [InlineData("f9-ready")]
    public void GuidedSolutionCatalog_contains_human_solution_for_each_supported_block(string blockId)
    {
        var solution = GuidedSolutionCatalog.ForBlock(blockId);

        Assert.NotNull(solution);
        Assert.NotEmpty(solution!.Steps);
    }
}
