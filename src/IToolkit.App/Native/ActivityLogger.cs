namespace IToolkit.App.Native;

using System;
using System.IO;
using IToolkit.Core.Abstractions;
using IToolkit.Core.Models;

public class ActivityLogger : IActivityLogger, IDisposable
{
    private readonly object _lock = new();
    private readonly string _baseDirectory;
    private readonly string _logsDirectory;

    public string LogFilePath => Path.Combine(_logsDirectory, $"iToolKit_{DateTime.Now:yyyyMMdd}.log");

    public event Action<ActivityLogEntry>? EntryLogged;

    public ActivityLogger(string? customBaseDirectory = null)
    {
        _baseDirectory = ResolveBaseDirectory(customBaseDirectory);
        _logsDirectory = Path.Combine(_baseDirectory, "Logs");
        try
        {
            Directory.CreateDirectory(_logsDirectory);
        }
        catch
        {
            // Ignore directory creation failure in restricted environments
        }
    }

    public void Log(LogLevel level, string component, string message)
    {
        var entry = new ActivityLogEntry(DateTime.Now, level, component, message);

        lock (_lock)
        {
            try
            {
                string targetPath = Path.Combine(_logsDirectory, $"iToolKit_{entry.Timestamp:yyyyMMdd}.log");
                string line = $"[{entry.Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{entry.Level.ToString().ToUpperInvariant(),-7}] [{entry.Component}] {entry.Message}{Environment.NewLine}";
                try
                {
                    File.AppendAllText(targetPath, line);
                }
                catch (DirectoryNotFoundException)
                {
                    Directory.CreateDirectory(_logsDirectory);
                    File.AppendAllText(targetPath, line);
                }
            }
            catch
            {
                // Never crash on logging failure
            }
        }

        EntryLogged?.Invoke(entry);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    private static string ResolveBaseDirectory(string? customBaseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(customBaseDirectory))
        {
            return customBaseDirectory;
        }

        try
        {
            string? processPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(processPath))
            {
                string fileName = Path.GetFileName(processPath);
                string fileNameWithoutExt = Path.GetFileNameWithoutExtension(processPath);

                if (fileName.StartsWith("iToolKit", StringComparison.OrdinalIgnoreCase) ||
                    fileNameWithoutExt.StartsWith("iToolKit", StringComparison.OrdinalIgnoreCase))
                {
                    string? dir = Path.GetDirectoryName(processPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        return dir;
                    }
                }
            }
        }
        catch
        {
            // Fall back to AppContext.BaseDirectory in restricted environments
        }

        return AppContext.BaseDirectory;
    }
}
