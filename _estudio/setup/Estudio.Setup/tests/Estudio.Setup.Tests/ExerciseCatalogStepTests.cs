using Estudio.Setup.Core;
using Estudio.Setup.Steps;
using Estudio.Setup.Services;
using System.IO.Compression;

namespace Estudio.Setup.Tests;

public class ExerciseCatalogStepTests
{
    [Fact]
    public async Task VerifyAsync_succeeds_when_alejandro_catalog_contains_gist_backed_exercises()
    {
        var root = MakeTempRoot();
        await WriteCatalogAsync(
            root,
            """
            {
              "provider": "alejandro",
              "exercises": [
                {
                  "slug": "alejandro-imprimir-nombre",
                  "title": "Imprimir nombre",
                  "gistInstructionsUrl": "https://gist.githubusercontent.com/user/id/raw/instructions.md"
                }
              ]
            }
            """);
        var step = new ExerciseCatalogStep(root);

        var result = await step.VerifyAsync(new SetupContext(new SetupOptions(SetupMode.Verify)), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Contains("1 ejercicios", result.Message);
    }

    [Fact]
    public async Task VerifyAsync_returns_missing_when_catalog_file_is_absent()
    {
        var step = new ExerciseCatalogStep(MakeTempRoot());

        var result = await step.VerifyAsync(new SetupContext(new SetupOptions(SetupMode.Verify)), CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(result.IsMissing);
    }

    [Fact]
    public async Task RepairAsync_restores_missing_catalog_from_packaged_framework_payload()
    {
        var root = MakeTempRoot();
        var setupRoot = MakeTempRoot();
        await WriteBundledFrameworkCatalogAsync(
            setupRoot,
            """
            {
              "provider": "alejandro",
              "exercises": [
                {
                  "slug": "alejandro-restaurado",
                  "title": "Restaurado",
                  "gistInstructionsUrl": "https://gist.githubusercontent.com/user/id/raw/instructions.md"
                }
              ]
            }
            """);
        var step = new ExerciseCatalogStep(root, setupRoot);

        var result = await step.RepairAsync(new SetupContext(new SetupOptions(SetupMode.Repair)), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Contains("1 ejercicios", result.Message);
        Assert.True(File.Exists(Path.Combine(root, "_estudio", "soporte", "exercism", "catalogs", "alejandro.json")));
    }

    [Fact]
    public async Task RepairAsync_replaces_invalid_catalog_from_packaged_framework_payload()
    {
        var root = MakeTempRoot();
        var setupRoot = MakeTempRoot();
        await WriteCatalogAsync(root, "{ invalid json");
        await WriteBundledFrameworkCatalogAsync(
            setupRoot,
            """
            {
              "provider": "alejandro",
              "exercises": [
                {
                  "slug": "alejandro-reparado",
                  "title": "Reparado",
                  "gistInstructionsUrl": "https://gist.githubusercontent.com/user/id/raw/instructions.md"
                }
              ]
            }
            """);
        var step = new ExerciseCatalogStep(root, setupRoot);

        var result = await step.RepairAsync(new SetupContext(new SetupOptions(SetupMode.Repair)), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Contains("1 ejercicios", result.Message);
        var restored = await File.ReadAllTextAsync(Path.Combine(root, "_estudio", "soporte", "exercism", "catalogs", "alejandro.json"));
        Assert.Contains("alejandro-reparado", restored, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifyAsync_fails_when_catalog_has_no_exercises()
    {
        var root = MakeTempRoot();
        await WriteCatalogAsync(root, """{"provider":"alejandro","exercises":[]}""");
        var step = new ExerciseCatalogStep(root);

        var result = await step.VerifyAsync(new SetupContext(new SetupOptions(SetupMode.Verify)), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("no contiene ejercicios", result.Message);
    }

    [Fact]
    public async Task VerifyAsync_fails_when_exercise_is_missing_instruction_source()
    {
        var root = MakeTempRoot();
        await WriteCatalogAsync(
            root,
            """
            {
              "provider": "alejandro",
              "exercises": [
                { "slug": "alejandro-sin-fuente", "title": "Sin fuente" }
              ]
            }
            """);
        var step = new ExerciseCatalogStep(root);

        var result = await step.VerifyAsync(new SetupContext(new SetupOptions(SetupMode.Verify)), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("gistInstructionsUrl", result.Message);
    }

    [Fact]
    public async Task VerifyAsync_reports_precise_index_and_missing_property()
    {
        var root = MakeTempRoot();
        await WriteCatalogAsync(
            root,
            """
            {
              "provider": "alejandro",
              "exercises": [
                { "slug": "first", "title": "First", "driveFileId": "123" },
                { "slug": "second", "driveFileId": "456" }
              ]
            }
            """);
        var step = new ExerciseCatalogStep(root);

        var result = await step.VerifyAsync(new SetupContext(new SetupOptions(SetupMode.Verify)), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("índice 1", result.Message);
        Assert.Contains("title", result.Message);
    }

    [Fact]
    public async Task VerifyAsync_fails_when_catalog_json_is_invalid()
    {
        var root = MakeTempRoot();
        await WriteCatalogAsync(root, "{ invalid json");
        var step = new ExerciseCatalogStep(root);

        var result = await step.VerifyAsync(new SetupContext(new SetupOptions(SetupMode.Verify)), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("JSON valido", result.Message);
    }

    private static async Task WriteCatalogAsync(string root, string json)
    {
        var path = Path.Combine(root, "_estudio", "soporte", "exercism", "catalogs", "alejandro.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, json);
    }

    private static async Task WriteBundledFrameworkCatalogAsync(string setupRoot, string json)
    {
        var frameworkPath = Path.Combine(
            setupRoot,
            SetupPackageLayout.PayloadDirectoryName,
            SetupPackageLayout.FrameworkArchiveFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(frameworkPath)!);
        var stagingRoot = Path.Combine(setupRoot, "staging");
        await WriteCatalogAsync(stagingRoot, json);
        ZipFile.CreateFromDirectory(stagingRoot, frameworkPath);
    }

    private static string MakeTempRoot()
    {
        return Path.Combine(Path.GetTempPath(), "estudio-setup-tests", Guid.NewGuid().ToString("N"));
    }
}
