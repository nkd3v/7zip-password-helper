// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace SevenZipPasswordHelper;

/// <summary>Names, paths and version information shared across the app.</summary>
internal static class AppInfo
{
    public const string Name = "SevenZipPasswordHelper";
    public const string DisplayName = "7-Zip Password Helper";
    public const string Publisher = "nkd3v";
    public const string Repo = "nkd3v/7zip-password-helper";
    public const string RepoUrl = "https://github.com/" + Repo;
    public const string ExeName = Name + ".exe";

    private static readonly string LocalAppData =
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Where the one-line installer puts the program (per user, no admin).</summary>
    public static string InstallDir => Path.Combine(LocalAppData, "Programs", Name);
    public static string InstalledExe => Path.Combine(InstallDir, ExeName);

    /// <summary>Settings and the encrypted password store.</summary>
    public static string DataDir => Path.Combine(LocalAppData, Name);

    public static string StartMenuShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        DisplayName + ".lnk");

    /// <summary>Full path of the running executable.</summary>
    public static string ExePath => Path.GetFullPath(Assembly.GetExecutingAssembly().Location);

    public static bool IsInstalledCopy =>
        string.Equals(ExePath, Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

    public static Version Version => Normalize(Assembly.GetExecutingAssembly().GetName().Version);

    public static string VersionText => Version.ToString(3);

    public static Version Normalize(Version v) =>
        new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    private const int TokenElevation = 20;

    private static bool? _elevated;

    /// <summary>
    /// True when this process runs elevated (administrator). Uses the token's
    /// elevation flag rather than group membership: the flag matches the
    /// integrity level Windows uses to decide whether we may type into 7-Zip.
    /// </summary>
    public static bool IsElevated
    {
        get
        {
            if (_elevated is bool b) return b;
            using var id = WindowsIdentity.GetCurrent();
            _elevated = GetTokenInformation(id.Token, TokenElevation, out int elevated, sizeof(int), out _)
                ? elevated != 0
                : new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            return _elevated.Value;
        }
    }

    public static string UserSid
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return id.User!.Value;
        }
    }
}
