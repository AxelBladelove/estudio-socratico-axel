namespace Estudio.Setup.Services;

public sealed record CommandExecutionOptions(
    string? WorkingDirectory = null,
    TimeSpan? Timeout = null,
    string? StandardInput = null)
{
    public static CommandExecutionOptions Default { get; } = new();
}
