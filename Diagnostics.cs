using System;
using System.IO;

namespace Inow;

internal static class Diagnostics
{
    static readonly object Gate = new();
    static readonly string Folder = AppData.Folder;
    public static readonly string FilePath = Path.Combine(Folder, "connection.log");
    public static bool Enabled { get; set; }

    // Only pass fixed stage names, protocol statuses and counts here.
    public static void Log(string stage)
    {
        if (!Enabled) return;
        lock (Gate) {
            try {
                Directory.CreateDirectory(Folder);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 128 * 1024)
                    File.Move(FilePath, FilePath + ".old", true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {stage}\r\n");
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
