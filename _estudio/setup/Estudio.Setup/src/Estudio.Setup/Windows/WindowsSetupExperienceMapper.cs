using Estudio.Setup.Security;
using Estudio.Setup.Core;

namespace Estudio.Setup.Windows;

public static class WindowsSetupExperienceMapper
{
    public static IReadOnlyList<InstallerProgressBlock> CreateBlocks()
    {
        return CreateBlocks(SetupMode.Install);
    }

    public static IReadOnlyList<InstallerProgressBlock> CreateBlocks(SetupMode mode)
    {
        return new[]
        {
            CreateBlock(mode, "github-ready", "tu copia en GitHub", "Verificando tu sesion y tu copia personal..."),
            CreateBlock(mode, "workspace-ready", "tu carpeta de estudio", "Creando el workspace real fuera del ZIP..."),
            CreateBlock(mode, "vscode-ready", "VS Code", "Instalando y ajustando VS Code para estudiar..."),
            CreateBlock(mode, "extension-ready", "el panel de ejercicios", "Instalando la extension local de Estudio..."),
            CreateBlock(mode, "compiler-ready", "el compilador de C", "Instalando GCC/MSYS2 y herramientas de prueba..."),
            CreateBlock(mode, "exercises-ready", "Exercism y ejercicios", "Validando Exercism, catalogos y ejercicios de C..."),
        };
    }

    public static void ApplyProgress(IReadOnlyList<InstallerProgressBlock> blocks, DesiredStateSetupProgressEvent progressEvent)
    {
        ApplyProgress(blocks, progressEvent, SetupMode.Install);
    }

    public static void ApplyProgress(IReadOnlyList<InstallerProgressBlock> blocks, DesiredStateSetupProgressEvent progressEvent, SetupMode mode)
    {
        switch (progressEvent)
        {
            case DesiredStateNodePhaseStarted started:
            {
                var block = FindBlock(blocks, started.NodeId);
                if (block is null)
                {
                    break;
                }

                block.Status = SetupExecutionBlockStatus.Running;
                block.HumanMessage = PhaseStartedMessage(mode, started.Phase, started.HumanMessage);

                break;
            }
            case DesiredStateNodePhaseFinished finished:
            {
                var block = FindBlock(blocks, finished.NodeId);
                if (block is null)
                {
                    break;
                }

                block.HumanMessage = finished.Result.HumanMessage;
                block.TechnicalMessage = SensitiveDataRedactor.Redact(finished.Result.TechnicalMessage);
                var nextStatus = finished.Phase switch
                {
                    "apply" when finished.Result.IsReady => SetupExecutionBlockStatus.Applied,
                    "repair" when finished.Result.IsReady => SetupExecutionBlockStatus.Repaired,
                    _ => StatusFor(finished.Result.Status, mode, finished.Phase),
                };

                if (ShouldPreserveFailure(block.Status, finished.Phase, nextStatus))
                {
                    break;
                }

                block.Status = nextStatus;
                break;
            }
        }
    }

    public static string HumanFailureMessage(InstallerProgressBlock block)
    {
        return block.Id switch
        {
            "compiler-ready" => "No pude instalar MSYS2 automaticamente.",
            "github-ready" => "No pude terminar la conexion con GitHub.",
            "workspace-ready" => "No pude terminar de preparar tu carpeta de estudio.",
            "vscode-ready" => "No pude dejar VS Code listo automaticamente.",
            "extension-ready" => "No pude instalar la extension de VS Code automaticamente.",
            "exercises-ready" => "No pude dejar Exercism y tus ejercicios listos automaticamente.",
            _ => "No pude completar este bloque automaticamente.",
        };
    }

    public static string? GuidedHelpUrl(InstallerProgressBlock block)
    {
        if (block.Id == "exercises-ready" && block.TechnicalMessage.Contains(Steps.ExercismCTrackStep.CTrackUrl, StringComparison.OrdinalIgnoreCase))
        {
            return Steps.ExercismCTrackStep.CTrackUrl;
        }

        return GuidedSolutionCatalog.ForBlock(block.Id)?.ActionUrl;
    }

    private static InstallerProgressBlock CreateBlock(SetupMode mode, string id, string subject, string installMessage)
    {
        var title = mode switch
        {
            SetupMode.Verify => $"Verificando {subject}",
            SetupMode.Update => $"Actualizando {subject}",
            SetupMode.Reinstall => $"Reinstalando {subject}",
            SetupMode.Repair => $"Reparando {subject}",
            SetupMode.Uninstall => $"Limpiando {subject}",
            _ => id == "extension-ready"
                ? $"Instalando {subject}"
                : $"Preparando {subject}",
        };

        var message = mode switch
        {
            SetupMode.Verify => $"Comprobando {subject} sin cambiar tu sistema...",
            SetupMode.Update => $"Revisando y actualizando {subject}...",
            SetupMode.Reinstall => $"Reaplicando la configuracion de {subject}...",
            SetupMode.Repair => $"Buscando como reparar {subject}...",
            SetupMode.Uninstall => $"Quitando integraciones locales de {subject}...",
            _ => installMessage,
        };

        return new InstallerProgressBlock(id, title, message);
    }

    private static InstallerProgressBlock? FindBlock(IReadOnlyList<InstallerProgressBlock> blocks, string nodeId)
    {
        return blocks.FirstOrDefault(block => string.Equals(block.Id, nodeId, StringComparison.OrdinalIgnoreCase));
    }

    private static SetupExecutionBlockStatus StatusFor(SetupNodeStatus status, SetupMode mode, string phase)
    {
        return status switch
        {
            SetupNodeStatus.Ready => SetupExecutionBlockStatus.Ready,
            SetupNodeStatus.ActionRequired => mode == SetupMode.Verify || phase == "verify"
                ? SetupExecutionBlockStatus.Warning
                : SetupExecutionBlockStatus.Pending,
            SetupNodeStatus.RepairRequired => SetupExecutionBlockStatus.Warning,
            SetupNodeStatus.Failed => SetupExecutionBlockStatus.Failed,
            _ => SetupExecutionBlockStatus.Failed,
        };
    }

    private static string PhaseStartedMessage(SetupMode mode, string phase, string fallback)
    {
        if (mode == SetupMode.Verify)
        {
            return phase switch
            {
                "detect" => "Revisando el estado actual...",
                "plan" => "Interpretando el resultado...",
                "verify" => "Comprobando que todo funcione...",
                _ => fallback,
            };
        }

        return fallback;
    }

    private static bool ShouldPreserveFailure(
        SetupExecutionBlockStatus currentStatus,
        string phase,
        SetupExecutionBlockStatus nextStatus)
    {
        return currentStatus == SetupExecutionBlockStatus.Failed
            && phase == "verify"
            && nextStatus is not SetupExecutionBlockStatus.Ready
                and not SetupExecutionBlockStatus.Applied
                and not SetupExecutionBlockStatus.Repaired;
    }
}
