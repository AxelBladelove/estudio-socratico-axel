namespace Estudio.Setup.Core;

public static class SetupErrorTranslator
{
    public static string TranslateWingetError(int exitCode, string stdErr)
    {
        string hexCode = $"0x{exitCode:X8}";

        return hexCode switch
        {
            "0x8A150006" => "Error de origen en Winget. Verifica tu conexión a internet o ejecuta 'winget source reset' en una consola de Administrador.",
            "0x80070002" => "Archivo no encontrado. Puede que el instalador de Winget se haya descargado de manera corrupta o el antivirus lo haya bloqueado.",
            "0x80070005" => "Acceso denegado. Asegúrate de ejecutar el instalador de Estudio con privilegios suficientes o que VS Code/consola no estén bloqueando el archivo.",
            "0x8A150056" => "El paquete de Winget requiere consentimiento. Por favor, acepta los términos de licencia manualmente o revisa la configuración del UAC de Windows.",
            "0x8A150014" => "El paquete no está instalado o no se pudo encontrar en el sistema.",
            _ => $"Winget falló con código {hexCode}. Detalles: {stdErr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "desconocido"}"
        };
    }

    public static string TranslatePacmanError(int exitCode, string stdErr, string stdOut)
    {
        var combined = $"{stdErr} {stdOut}";
        if (combined.Contains("db.lck"))
        {
            return "La base de datos de Pacman está bloqueada. Es probable que otro proceso de MSYS2 esté ejecutándose. Cierra todas las consolas y elimina manualmente 'C:\\msys64\\var\\lib\\pacman\\db.lck' si persiste.";
        }
        if (combined.Contains("could not resolve host"))
        {
            return "No se pudo conectar a los servidores de MSYS2. Comprueba tu conexión a internet o configura un servidor DNS alternativo.";
        }

        var firstLine = stdErr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(firstLine))
        {
            firstLine = stdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }

        return $"Pacman terminó con código de salida {exitCode}. {firstLine ?? "sin detalles de error"}";
    }
}
