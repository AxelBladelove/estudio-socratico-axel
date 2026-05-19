using System.ComponentModel;
using System.Diagnostics;

namespace Estudio.Setup.Services;

public sealed class ProcessCommandRunner : ICommandRunner
{
    public async Task<CommandResult> RunAsync(
        string fileName,
        string arguments,
        CommandExecutionOptions executionOptions,
        CancellationToken cancellationToken)
    {
        var effectivePath = ProcessEnvironmentPath.Merge(
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User));
        var resolvedFileName = CommandPathResolver.Resolve(
            fileName,
            effectivePath,
            Environment.GetEnvironmentVariable("PATHEXT"));
        var startInfo = new ProcessStartInfo
        {
            FileName = CommandPathResolver.IsWindowsCommandScript(resolvedFileName) ? "cmd.exe" : resolvedFileName,
            Arguments = CommandPathResolver.IsWindowsCommandScript(resolvedFileName)
                ? BuildCommandScriptArguments(resolvedFileName, arguments)
                : arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = executionOptions.StandardInput is not null,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (!string.IsNullOrWhiteSpace(executionOptions.WorkingDirectory))
        {
            startInfo.WorkingDirectory = executionOptions.WorkingDirectory;
        }

        startInfo.Environment["PATH"] = effectivePath;

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                return CommandResult.NotFound(fileName);
            }
        }
        catch (Win32Exception)
        {
            return CommandResult.NotFound(fileName);
        }
        catch (FileNotFoundException)
        {
            return CommandResult.NotFound(fileName);
        }

        if (executionOptions.StandardInput is not null)
        {
            await process.StandardInput.WriteAsync(executionOptions.StandardInput.AsMemory(), cancellationToken);
            await process.StandardInput.FlushAsync(cancellationToken);
            process.StandardInput.Close();
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        var timeout = executionOptions.Timeout;
        using var timeoutCts = timeout.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        if (timeoutCts is not null)
        {
            timeoutCts.CancelAfter(timeout.GetValueOrDefault());
        }

        try
        {
            await process.WaitForExitAsync(timeoutCts?.Token ?? cancellationToken);
        }
        catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }

            var timedOutStdout = await ReadCompletedOutputAsync(stdoutTask);
            var timedOutStderr = await ReadCompletedOutputAsync(stderrTask);
            var timeoutMessage = FirstNonEmptyLine(timedOutStderr, timedOutStdout);
            if (string.IsNullOrWhiteSpace(timeoutMessage))
            {
                timeoutMessage = $"{fileName} tardo demasiado y fue detenido por el instalador.";
            }

            return CommandResult.Failure(124, timedOutStdout, timeoutMessage);
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        return new CommandResult(process.ExitCode, stdout, stderr, true);
    }

    private static string BuildCommandScriptArguments(string fileName, string arguments)
    {
        return string.IsNullOrWhiteSpace(arguments)
            ? $"/d /s /c \"\"{fileName}\"\""
            : $"/d /s /c \"\"{fileName}\" {arguments}\"";
    }

    private static async Task<string> ReadCompletedOutputAsync(Task<string> outputTask)
    {
        try
        {
            return await outputTask;
        }
        catch (OperationCanceledException)
        {
            return string.Empty;
        }
    }

    private static string FirstNonEmptyLine(params string[] values)
    {
        foreach (var value in values)
        {
            using var reader = new StringReader(value ?? string.Empty);
            while (reader.ReadLine() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    return line.Trim();
                }
            }
        }

        return string.Empty;
    }
}
