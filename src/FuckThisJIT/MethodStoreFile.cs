using System.IO;
using System.Text;

namespace FuckThisJIT;

/// <summary>Reads and writes a <see cref="MethodStore"/> on disk. Writes are atomic: temp file, flush, replace.</summary>
internal static class MethodStoreFile
{
    private const string TempSuffix = ".tmp";

    /// <summary>Loads the store at <paramref name="path"/>; a missing file is an empty store.</summary>
    /// <exception cref="InvalidDataException">The file has no valid header or an unsupported version. It is left untouched.</exception>
    internal static MethodStore Load(string path, out int malformedLines)
    {
        malformedLines = 0;
        if (!File.Exists(path))
        {
            return new MethodStore();
        }

        using var reader = new StreamReader(path, new UTF8Encoding(false), true);
        return MethodStore.Read(reader, out malformedLines);
    }

    /// <summary>
    /// Writes the store next to <paramref name="path"/> as <c>.tmp</c>, flushes it to disk, then replaces the target, so a
    /// crash leaves either the old or the new file. Clears the store's dirty flag on success.
    /// </summary>
    internal static void Save(string path, MethodStore store)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + TempSuffix;
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                store.Write(writer);
                writer.Flush();
                stream.Flush(true);
            }
        }

        if (File.Exists(path))
        {
            File.Replace(temp, path, null);
        }
        else
        {
            File.Move(temp, path);
        }

        store.MarkClean();
    }
}
