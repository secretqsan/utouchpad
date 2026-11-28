using System.Text;
using Utochpad.Contracts;

namespace Utochpad.Service;

/// <summary>
/// Reads and clears the service's own rolling log files. The Serilog file sink
/// runs in shared mode and keeps no long-term handle, so even the active file
/// can be deleted between writes and is recreated on the next log line.
/// </summary>
public static class LogFiles
{
    private const int MaxTailBytes = 128 * 1024;

    private static List<FileInfo> List(string logDirectory) =>
        new DirectoryInfo(logDirectory)
            .GetFiles("service-*.log")
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ToList();

    public static (LogSnapshot? Snapshot, string? Error) Read(string logDirectory, string? file)
    {
        var files = List(logDirectory);
        var selected = string.IsNullOrEmpty(file)
            ? files.FirstOrDefault()
            : files.FirstOrDefault(f => string.Equals(f.Name, file, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(file) && selected is null)
            return (null, "日志文件不存在");

        var snapshot = new LogSnapshot
        {
            File = selected?.Name ?? "",
            Tail = selected is null ? "" : ReadTail(selected.FullName),
            Files = files.Select(f => new LogFileInfo
            {
                Name = f.Name,
                SizeBytes = f.Length,
                ModifiedAt = f.LastWriteTime,
            }).ToArray(),
        };
        return (snapshot, null);
    }

    public static ClearLogsResult Clear(string logDirectory)
    {
        var result = new ClearLogsResult();
        foreach (var file in List(logDirectory))
        {
            try
            {
                file.Delete();
                result.Deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Failed++;
            }
        }
        return result;
    }

    private static string ReadTail(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        var start = Math.Max(0, stream.Length - MaxTailBytes);
        stream.Seek(start, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = reader.ReadToEnd();
        if (start > 0)
        {
            var newline = text.IndexOf('\n');
            if (newline >= 0)
                text = text[(newline + 1)..];
        }
        return text.TrimEnd();
    }
}
