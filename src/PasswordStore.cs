// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace SevenZipPasswordHelper;

/// <summary>One saved password: a label the user recognises plus the secret.</summary>
[DataContract]
public sealed class PasswordEntry
{
    [DataMember] public string Label { get; set; } = "";
    [DataMember] public string Secret { get; set; } = "";
    [DataMember] public int UseCount { get; set; }
    [DataMember] public DateTime? LastUsedUtc { get; set; }
    [DataMember] public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Try this password automatically when 7-Zip asks for one. Ticked passwords
    /// are checked against the archive in the background and the one that fits
    /// is filled in.
    /// </summary>
    [DataMember] public bool AutoTry { get; set; }
}

/// <summary>
/// The user's own archive passwords, encrypted with Windows DPAPI for the
/// current user account. Only this Windows account on this PC can decrypt them.
/// </summary>
public sealed class PasswordStore
{
    private static readonly byte[] Entropy =
        Encoding.UTF8.GetBytes("SevenZipPasswordHelper/v1/dpapi-entropy");

    private List<PasswordEntry> _entries = new List<PasswordEntry>();

    public event Action? Changed;

    public PasswordStore() => Load();

    public static string FilePath => Path.Combine(AppInfo.DataDir, "passwords.dat");

    public int Count => _entries.Count;

    /// <summary>Best candidates first: most recently used, then most used, then newest.</summary>
    public List<PasswordEntry> Ranked() =>
        _entries
            .OrderByDescending(e => e.LastUsedUtc ?? DateTime.MinValue)
            .ThenByDescending(e => e.UseCount)
            .ThenByDescending(e => e.CreatedUtc)
            .ToList();

    /// <summary>Adds a password, or relabels it if the same secret is already saved.</summary>
    public PasswordEntry Add(string label, string secret)
    {
        var existing = _entries.FirstOrDefault(e => e.Secret == secret);
        if (existing != null)
        {
            if (!string.IsNullOrWhiteSpace(label)) existing.Label = label.Trim();
            Save();
            return existing;
        }

        var entry = new PasswordEntry
        {
            Label = string.IsNullOrWhiteSpace(label) ? $"Password {_entries.Count + 1}" : label.Trim(),
            Secret = secret,
        };
        _entries.Add(entry);
        Save();
        return entry;
    }

    public void Rename(PasswordEntry entry, string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        entry.Label = label.Trim();
        Save();
    }

    public void SetAutoTry(PasswordEntry entry, bool on)
    {
        if (entry.AutoTry == on) return;
        entry.AutoTry = on;
        Save();
    }

    /// <summary>Passwords ticked for automatic trying, best candidates first.</summary>
    public List<PasswordEntry> AutoTryCandidates() => Ranked().Where(e => e.AutoTry).ToList();

    public void Remove(PasswordEntry entry)
    {
        _entries.Remove(entry);
        Save();
    }

    public void MarkUsed(PasswordEntry entry)
    {
        entry.UseCount++;
        entry.LastUsedUtc = DateTime.UtcNow;
        Save();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            byte[] encrypted = File.ReadAllBytes(FilePath);
            if (encrypted.Length == 0) return;
            byte[] plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            _entries = JsonFile.Deserialize<List<PasswordEntry>>(plain) ?? new List<PasswordEntry>();
            Array.Clear(plain, 0, plain.Length);
        }
        catch (Exception ex)
        {
            // Unreadable (for example copied from another account). Keep the file
            // untouched until the user saves something, and note why.
            _entries = new List<PasswordEntry>();
            Log.Write("Could not read saved passwords: " + ex);
        }
    }

    private void Save()
    {
        byte[] plain = JsonFile.Serialize(_entries);
        byte[] encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
        Array.Clear(plain, 0, plain.Length);
        JsonFile.WriteAllBytesAtomic(FilePath, encrypted);
        Changed?.Invoke();
    }
}
