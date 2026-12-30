using System.IO;
using System.Text;

namespace WinBest;

// Only the installed apps' type and launch paths are needed. Never execute commands from the cache.
internal sealed record SteamMetadata(string Type, List<string> Executables)
{
    internal static Dictionary<uint, SteamMetadata> Read(string steam, HashSet<uint> installed, CancellationToken token)
    {
        Dictionary<uint, SteamMetadata> result = [];
        string directory = Path.Combine(steam, "appcache", "appinfo");
        if (!Directory.Exists(directory) || installed.Count == 0) return result;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "appinfo_??.vdf").Take(256))
            {
                token.ThrowIfCancellationRequested();
                try { ReadShard(file, installed, result); }
                catch (Exception e) when (SteamLibrary.Unreadable(e)) { /* Cache can be replaced during updates. */ }
                if (result.Count == installed.Count) break;
            }
        }
        catch (Exception e) when (SteamLibrary.Unreadable(e)) { }
        return result;
    }

    // Optional Steam 0x2a shards: 44-byte header, 80-byte index entries, shared names, then app records.
    static void ReadShard(string file, HashSet<uint> installed, Dictionary<uint, SteamMetadata> result)
    {
        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new BinaryReader(stream);
        if (stream.Length < 44 || reader.ReadUInt32() != 0x0756442a) return;
        stream.Position = 16;
        int count = reader.ReadInt32(), indexSize = reader.ReadInt32();
        int keys = reader.ReadInt32(), namesSize = reader.ReadInt32();
        if (count is <= 0 or > 100000 || indexSize != count * 80 || keys is < 1 or > 100000 ||
            namesSize is <= 0 or > 8_000_000) return;
        int data = 44 + indexSize + namesSize;
        if (data > stream.Length) return;
        string[]? names = null;
        for (int i = 0; i < count; i++)
        {
            stream.Position = 44 + i * 80;
            uint id = reader.ReadUInt32();
            if (!installed.Contains(id)) continue;
            long offset = data + (long)reader.ReadUInt32();
            int size = reader.ReadInt32();
            if (size is <= 20 or > 8_000_000 || offset + size > stream.Length) continue;
            if (names == null)
            {
                stream.Position = 44 + indexSize;
                names = Encoding.UTF8.GetString(reader.ReadBytes(namesSize)).Split('\0', keys + 1);
            }
            stream.Position = offset + 20;
            var bytes = reader.ReadBytes(size - 20);
            if (bytes.Length == size - 20 && Parse(bytes, names) is { } info) result[id] = info;
        }
    }

    static SteamMetadata? Parse(byte[] data, string[] names)
    {
        var path = new List<string>();
        var launches = new List<string>();
        string type = "";
        int pos = 0;
        while (pos < data.Length)
        {
            int kind = data[pos++];
            if (kind == 8)
            {
                if (path.Count <= 1)
                    return path is ["appinfo"] && type.Length > 0 ? new(type, launches) : null;
                path.RemoveAt(path.Count - 1);
                continue;
            }
            if (pos + 4 > data.Length) break;
            int index = BitConverter.ToInt32(data, pos);
            pos += 4;
            if ((uint)index >= names.Length || path.Count > 32) break;
            string key = names[index];
            if (kind == 0) { path.Add(key); continue; }
            if (kind == 1)
            {
                int end = Array.IndexOf(data, (byte)0, pos);
                if (end < 0) break;
                if (path is ["appinfo", "common"] && key == "type")
                    type = Encoding.UTF8.GetString(data, pos, end - pos);
                if (path is ["appinfo", "config", "launch", _] && key == "executable" && launches.Count < 128)
                    launches.Add(Encoding.UTF8.GetString(data, pos, end - pos).Replace('/', '\\'));
                pos = end + 1;
            }
            else if (kind is 2 or 3 or 4 or 6) pos += 4;
            else if (kind is 7 or 10) pos += 8;
            else break;
        }
        return null;
    }
}

// Small reader for the quoted text KeyValues used by libraryfolders.vdf and appmanifest_*.acf.
internal static class SteamText
{
    internal static IEnumerable<(string Parent, string Key, string Value)> Entries(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 4_000_000) throw new InvalidDataException();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        string text = Encoding.UTF8.GetString(bytes);
        var parents = new Stack<string>();
        string? key = null;
        int i = 0;
        while (i < text.Length)
        {
            char ch = text[i++];
            if (char.IsWhiteSpace(ch) || ch == '\uFEFF') continue;
            if (ch == '/' && i < text.Length && text[i] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (ch == '{' && key != null && parents.Count < 32)
            {
                parents.Push(key); key = null; continue;
            }
            if (ch == '}' && parents.Count > 0 && key == null) { parents.Pop(); continue; }
            if (ch != '"') throw new InvalidDataException();
            var value = new StringBuilder();
            while (i < text.Length && text[i] != '"')
            {
                if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '\\' or '"') i++;
                value.Append(text[i++]);
            }
            if (i++ >= text.Length) throw new InvalidDataException();
            if (key == null) key = value.ToString();
            else
            {
                if (parents.Count is 1 or 2) yield return (parents.Peek(), key, value.ToString());
                key = null;
            }
        }
        if (parents.Count != 0 || key != null) throw new InvalidDataException();
    }
}
