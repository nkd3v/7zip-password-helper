// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Runtime.Serialization;

namespace SevenZipPasswordHelper;

/// <summary>Non-secret preferences, stored as plain JSON next to the password store.</summary>
[DataContract]
internal sealed class Settings
{
    [DataMember] public bool AutoStart { get; set; }
    [DataMember] public bool RunAsAdmin { get; set; }
    [DataMember] public bool AutoCheckUpdates { get; set; }
    [DataMember] public bool SubmitAfterFill { get; set; }

    /// <summary>Ask for Windows Hello before a saved password is filled in or shown.</summary>
    [DataMember] public bool RequireWindowsHello { get; set; }

    /// <summary>
    /// Minutes after a successful Windows Hello check during which it is not asked
    /// again. 0 = every time; -1 = until Windows is locked or signed out.
    /// </summary>
    [DataMember] public int HelloGraceMinutes { get; set; }

    /// <summary>True when the elevated sign-in task exists (it can only be read back as admin).</summary>
    [DataMember] public bool AdminTaskInstalled { get; set; }

    [DataMember] public DateTime? LastUpdateCheckUtc { get; set; }

    public Settings() => SetDefaults();

    // The DataContract serializer skips constructors, so defaults for fields
    // missing from an older file are applied here.
    [OnDeserializing]
    private void OnDeserializing(StreamingContext _) => SetDefaults();

    private void SetDefaults()
    {
        AutoStart = true;
        RunAsAdmin = false;
        AutoCheckUpdates = true;
        SubmitAfterFill = true;
        RequireWindowsHello = true;
        HelloGraceMinutes = 5;
    }

    public static string FilePath => Path.Combine(AppInfo.DataDir, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonFile.Deserialize<Settings>(File.ReadAllBytes(FilePath)) ?? new Settings();
        }
        catch
        {
            // Unreadable settings: fall back to defaults.
        }
        return new Settings();
    }

    public void Save() => JsonFile.WriteAllBytesAtomic(FilePath, JsonFile.Serialize(this));
}
