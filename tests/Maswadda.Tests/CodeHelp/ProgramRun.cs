using System.Diagnostics;
using System.Text;

namespace Maswadda.Tests.CodeHelp;

/// <summary>Runs a small program in a temp folder and returns what it printed, to check a model's code by running it.</summary>
internal static class ProgramRun
{
    public static async Task<(bool Ran, string Output)> RunAsync(string language, string code)
    {
        (string file, string tool, string[] arguments) = language switch
        {
            "C#" => ("program.cs", "dotnet", ["run", "program.cs"]),
            "Python" => ("program.py", "python", ["-I", "program.py"]),
            "JavaScript" => ("program.js", "node", new[] { "program.js" }),
            _ => throw new ArgumentOutOfRangeException(nameof(language))
        };
        string folder = Directory.CreateTempSubdirectory("MaswaddaProgram_").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, file), code);
            var start = new ProcessStartInfo(tool, arguments)
            {
                WorkingDirectory = folder,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            start.Environment["PYTHONIOENCODING"] = "utf-8";
            start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            start.Environment["UseSharedCompilation"] = "false";
            using Process process = Process.Start(start)!;
            process.StandardInput.Close();
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                return (false, "It did not end in 60 seconds.");
            }

            string printed = (await output).ReplaceLineEndings("\n").Trim();
            return process.ExitCode == 0 ? (true, printed) : (false, $"{printed}\n{await errors}".Trim());
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort.
            }
        }
    }
}
