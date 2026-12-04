// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Security.Cryptography;

namespace SevenZipPasswordHelper;

internal sealed class ReleaseInfo
{
    public Version Version = new Version(0, 0, 0);
    public string Tag = "";
    public string PageUrl = "";
    public string DownloadUrl = "";
    /// <summary>Lower-case hex SHA-256 published by GitHub for the asset, if any.</summary>
    public string? Sha256;
}

/// <summary>Checks GitHub Releases for a newer version and installs it.</summary>
internal static class Updater
{
    [DataContract]
    private sealed class GhRelease
    {
        [DataMember(Name = "tag_name")] public string? TagName { get; set; }
        [DataMember(Name = "html_url")] public string? HtmlUrl { get; set; }
        [DataMember(Name = "draft")] public bool Draft { get; set; }
        [DataMember(Name = "prerelease")] public bool Prerelease { get; set; }
        [DataMember(Name = "assets")] public GhAsset[]? Assets { get; set; }
    }

    [DataContract]
    private sealed class GhAsset
    {
        [DataMember(Name = "name")] public string? Name { get; set; }
        [DataMember(Name = "browser_download_url")] public string? Url { get; set; }
        [DataMember(Name = "digest")] public string? Digest { get; set; }
    }

    static Updater()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
    }

    /// <summary>Reads the latest release from GitHub. Throws on network errors.</summary>
    public static ReleaseInfo GetLatest()
    {
        var req = (HttpWebRequest)WebRequest.Create($"https://api.github.com/repos/{AppInfo.Repo}/releases/latest");
        req.UserAgent = AppInfo.Name + "/" + AppInfo.VersionText;
        req.Accept = "application/vnd.github+json";
        req.Timeout = 15000;
        using var resp = (HttpWebResponse)req.GetResponse();
        using var stream = resp.GetResponseStream()!;
        var rel = JsonFile.Deserialize<GhRelease>(stream)
                  ?? throw new InvalidDataException("Empty response from GitHub.");

        string tag = rel.TagName ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version))
            throw new InvalidDataException($"Unrecognised release tag '{tag}'.");

        var asset = rel.Assets?.FirstOrDefault(a =>
            string.Equals(a.Name, AppInfo.ExeName, StringComparison.OrdinalIgnoreCase));
        if (asset?.Url == null)
            throw new InvalidDataException($"Release {tag} has no {AppInfo.ExeName}.");

        string? sha = null;
        if (asset.Digest != null && asset.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            sha = asset.Digest.Substring(7).ToLowerInvariant();

        return new ReleaseInfo
        {
            Version = AppInfo.Normalize(version),
            Tag = tag,
            PageUrl = rel.HtmlUrl ?? AppInfo.RepoUrl + "/releases",
            DownloadUrl = asset.Url,
            Sha256 = sha,
        };
    }

    public static bool IsNewer(ReleaseInfo r) => r.Version > AppInfo.Version;

    /// <summary>
    /// Downloads the new exe and puts it in place of the running one. Windows
    /// allows renaming a running exe, so the current file becomes ".old" and is
    /// deleted on the next start. The caller then restarts the app.
    /// </summary>
    public static void DownloadAndReplace(ReleaseInfo r)
    {
        string exe = AppInfo.ExePath;
        string newFile = exe + ".new";
        string oldFile = exe + ".old";

        using (var wc = new WebClient())
        {
            wc.Headers[HttpRequestHeader.UserAgent] = AppInfo.Name + "/" + AppInfo.VersionText;
            wc.DownloadFile(r.DownloadUrl, newFile);
        }

        byte[] data = File.ReadAllBytes(newFile);
        if (data.Length < 1024 || data[0] != (byte)'M' || data[1] != (byte)'Z')
        {
            File.Delete(newFile);
            throw new InvalidDataException("The downloaded file is not a Windows program.");
        }
        if (r.Sha256 != null)
        {
            using var sha = SHA256.Create();
            string actual = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
            if (actual != r.Sha256)
            {
                File.Delete(newFile);
                throw new InvalidDataException("The download does not match GitHub's checksum.");
            }
        }

        if (File.Exists(oldFile)) File.Delete(oldFile);
        File.Move(exe, oldFile);
        try
        {
            File.Move(newFile, exe);
        }
        catch
        {
            File.Move(oldFile, exe); // put the working copy back
            throw;
        }
    }

    /// <summary>Removes leftovers from a previous update.</summary>
    public static void CleanupOldFiles()
    {
        foreach (string f in new[] { AppInfo.ExePath + ".old", AppInfo.ExePath + ".new" })
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { /* still locked; try next start */ }
        }
    }
}
