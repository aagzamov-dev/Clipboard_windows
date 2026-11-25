using System;
using System.IO;
using System.Reflection;

namespace Clipboard.Windows;

internal sealed class ProblemLog(string path)
{
    private readonly object gate = new();
    private string? writeFailure;
    private const int MaximumBytes = 2 * 1024 * 1024;

    internal void Write(string context, Exception? error = null)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length >= MaximumBytes)
                    File.Move(path, path + ".previous", overwrite: true);
                string version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
                File.AppendAllText(path, $"[{DateTimeOffset.Now:O}] Clipboard {version} | {context}\n{error?.ToString()}\n\n");
                writeFailure = null;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            { writeFailure = $"The problem log could not be saved: {failure.Message}"; }
        }
    }

    internal string Read()
    {
        lock (gate)
        {
            try
            {
                string text = (File.Exists(path + ".previous") ? File.ReadAllText(path + ".previous") : "") +
                    (File.Exists(path) ? File.ReadAllText(path) : "");
                return writeFailure is not null ? $"{writeFailure}\n\n{text}" : text.Length == 0 ? "No problems recorded." : text;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { return $"The problem log could not be read: {error.Message}"; }
        }
    }
}
