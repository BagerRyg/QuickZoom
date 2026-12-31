using System;
using System.IO;
using System.Text;

namespace QuickZoom;

internal static class FilePersistence
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    internal static void WriteAllTextAtomic(string path, string content)
    {
        LocalStorage.RunAsUser(() => WriteCore(path, content, preserveOriginal: false));
    }

    internal static void ReplaceUnreadableSettings(string path, string content)
    {
        LocalStorage.RunAsUser(() => WriteCore(path, content, preserveOriginal: true));
    }

    private static void WriteCore(string path, string content, bool preserveOriginal)
    {
        LocalStorage.RequireLocalPath(path);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string uniquePath = path + "." + Guid.NewGuid().ToString("N");
        string tempPath = uniquePath + ".tmp";
        string? backupPath = preserveOriginal ? uniquePath + ".bak" : null;
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, Utf8NoBom))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(path))
                        File.Replace(tempPath, path, backupPath, ignoreMetadataErrors: true);
                    else
                        File.Move(tempPath, path);
                    break;
                }
                catch (IOException ex) when (attempt < 4 && (ex.HResult & 0xFFFF) is 32 or 33)
                {
                    // Antivirus and readers can briefly deny replacement. Keep
                    // the original intact and retry only sharing/lock failures.
                    System.Threading.Thread.Sleep(25 << attempt);
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best effort cleanup.
            }
        }
    }
}
