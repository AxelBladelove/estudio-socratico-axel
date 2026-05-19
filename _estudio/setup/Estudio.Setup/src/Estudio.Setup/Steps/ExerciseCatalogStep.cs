using System.Text.Json;
using System.IO.Compression;
using Estudio.Setup.Core;
using Estudio.Setup.Services;

namespace Estudio.Setup.Steps;

public sealed class ExerciseCatalogStep : ISetupStep
{
    private readonly string _workspaceRoot;
    private readonly string _setupRoot;

    public ExerciseCatalogStep(string workspaceRoot, string? setupRoot = null)
    {
        _workspaceRoot = workspaceRoot;
        _setupRoot = setupRoot ?? AppContext.BaseDirectory;
    }

    public string Id => "exercise-catalog";
    public string Name => "Exercise catalog";

    public Task<StepResult> DetectAsync(SetupContext context, CancellationToken cancellationToken)
    {
        return VerifyCatalogAsync(cancellationToken);
    }

    public Task<StepResult> InstallAsync(SetupContext context, CancellationToken cancellationToken)
    {
        return EnsureCatalogAsync(cancellationToken);
    }

    public Task<StepResult> UpdateAsync(SetupContext context, CancellationToken cancellationToken)
    {
        return EnsureCatalogAsync(cancellationToken);
    }

    public Task<StepResult> RepairAsync(SetupContext context, CancellationToken cancellationToken)
    {
        return EnsureCatalogAsync(cancellationToken);
    }

    public Task<StepResult> VerifyAsync(SetupContext context, CancellationToken cancellationToken)
    {
        return VerifyCatalogAsync(cancellationToken);
    }

    private async Task<StepResult> VerifyCatalogAsync(CancellationToken cancellationToken)
    {
        var catalogPath = ResolveAlejandroCatalogPath(_workspaceRoot);
        if (!File.Exists(catalogPath))
        {
            return StepResult.Missing($"Catalogo: no existe {catalogPath}.");
        }

        try
        {
            await using var stream = File.OpenRead(catalogPath);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (!document.RootElement.TryGetProperty("exercises", out var exercises)
                || exercises.ValueKind != JsonValueKind.Array)
            {
                return StepResult.Fail("Catalogo: alejandro.json no contiene arreglo exercises.");
            }

            var count = 0;
            foreach (var exercise in exercises.EnumerateArray())
            {
                var index = count;
                count++;

                TryGetNonEmptyString(exercise, "slug", out var slug);
                TryGetNonEmptyString(exercise, "title", out var title);

                if (string.IsNullOrEmpty(slug) || string.IsNullOrEmpty(title))
                {
                    var identifier = !string.IsNullOrEmpty(title) ? $"'{title}'" : $"índice {index}";
                    var missingProp = string.IsNullOrEmpty(slug) ? "slug" : "title";
                    return StepResult.Fail($"Catalogo: el ejercicio {identifier} requiere una propiedad '{missingProp}' no vacía.");
                }

                if (!HasNonEmptyString(exercise, "gistInstructionsUrl")
                    && !HasNonEmptyString(exercise, "instructionMarkdown")
                    && !HasNonEmptyString(exercise, "driveFileId"))
                {
                    return StepResult.Fail($"Catalogo: el ejercicio '{slug}' (índice {index}) requiere al menos una fuente de instrucciones ('gistInstructionsUrl', 'instructionMarkdown' o 'driveFileId').");
                }
            }

            if (count == 0)
            {
                return StepResult.Fail("Catalogo: alejandro.json no contiene ejercicios.");
            }

            return StepResult.Ok($"Catalogo: {count} ejercicios Alejandro disponibles.");
        }
        catch (JsonException ex)
        {
            return StepResult.Fail($"Catalogo: alejandro.json no es JSON valido. {ex.Message}");
        }
        catch (IOException ex)
        {
            return StepResult.Fail($"Catalogo: no se pudo leer alejandro.json. {ex.Message}");
        }
    }

    private async Task<StepResult> EnsureCatalogAsync(CancellationToken cancellationToken)
    {
        var current = await VerifyCatalogAsync(cancellationToken);
        if (current.Success)
        {
            return current;
        }

        var restored = await RestoreBundledCatalogAsync(cancellationToken);
        if (!restored.Success)
        {
            return restored;
        }

        return await VerifyCatalogAsync(cancellationToken);
    }

    private async Task<StepResult> RestoreBundledCatalogAsync(CancellationToken cancellationToken)
    {
        var frameworkPath = Path.Combine(
            SetupPackageLayout.ResolvePayloadRoot(_setupRoot),
            SetupPackageLayout.FrameworkArchiveFileName);
        if (!File.Exists(frameworkPath))
        {
            return StepResult.Missing($"Catalogo: no existe {ResolveAlejandroCatalogPath(_workspaceRoot)} y no encontre el payload {frameworkPath} para restaurarlo.");
        }

        try
        {
            using var archive = ZipFile.OpenRead(frameworkPath);
            var entry = archive.GetEntry("_estudio/soporte/exercism/catalogs/alejandro.json");
            if (entry is null)
            {
                return StepResult.Missing($"Catalogo: el payload {frameworkPath} no contiene alejandro.json.");
            }

            var catalogPath = ResolveAlejandroCatalogPath(_workspaceRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
            await using var source = entry.Open();
            await using var destination = File.Create(catalogPath);
            await source.CopyToAsync(destination, cancellationToken);
            return StepResult.Ok("Catalogo: alejandro.json restaurado desde el payload del instalador.");
        }
        catch (InvalidDataException ex)
        {
            return StepResult.Fail($"Catalogo: el payload del instalador no es un ZIP valido. {ex.Message}");
        }
        catch (IOException ex)
        {
            return StepResult.Fail($"Catalogo: no pude restaurar alejandro.json desde el payload. {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            return StepResult.Fail($"Catalogo: no tengo permisos para restaurar alejandro.json. {ex.Message}");
        }
    }

    public static string ResolveAlejandroCatalogPath(string workspaceRoot)
    {
        return Path.Combine(workspaceRoot, "_estudio", "soporte", "exercism", "catalogs", "alejandro.json");
    }

    private static bool HasNonEmptyString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(property.GetString());
    }

    private static bool TryGetNonEmptyString(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String)
        {
            var str = property.GetString();
            if (!string.IsNullOrWhiteSpace(str))
            {
                value = str.Trim();
                return true;
            }
        }
        return false;
    }
}
