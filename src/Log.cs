// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;

namespace SevenZipPasswordHelper;

/// <summary>Appends problems to error.log in the data folder. Never logs passwords.</summary>
internal static class Log
{
    public static string FilePath => Path.Combine(AppInfo.DataDir, "error.log");

    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(AppInfo.DataDir);
            var info = new FileInfo(FilePath);
            if (info.Exists && info.Length > 256 * 1024) info.Delete();
            File.AppendAllText(FilePath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] v{AppInfo.VersionText}" +
                (AppInfo.IsElevated ? " (admin)" : "") + $" {message}\r\n");
        }
        catch
        {
            // Logging must never break the app.
        }
    }
}
