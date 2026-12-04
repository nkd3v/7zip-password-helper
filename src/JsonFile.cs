// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Runtime.Serialization.Json;

namespace SevenZipPasswordHelper;

/// <summary>Small helpers around the built-in DataContract JSON serializer.</summary>
internal static class JsonFile
{
    public static byte[] Serialize<T>(T value)
    {
        using var ms = new MemoryStream();
        new DataContractJsonSerializer(typeof(T)).WriteObject(ms, value);
        return ms.ToArray();
    }

    public static T? Deserialize<T>(byte[] data) where T : class
    {
        using var ms = new MemoryStream(data);
        return new DataContractJsonSerializer(typeof(T)).ReadObject(ms) as T;
    }

    public static T? Deserialize<T>(Stream stream) where T : class =>
        new DataContractJsonSerializer(typeof(T)).ReadObject(stream) as T;

    /// <summary>Write via a temp file and swap it in, so a crash never leaves half a file.</summary>
    public static void WriteAllBytesAtomic(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        if (File.Exists(path))
            File.Replace(tmp, path, null);
        else
            File.Move(tmp, path);
    }
}
