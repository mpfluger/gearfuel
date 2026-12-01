using System.Text;

namespace Gearfuel;

static class WholeFile
{
    /// <summary>
    /// Replaces a file's text whole or not at all: it's written beside the file and on disk before taking its place,
    /// so losing power or crashing mid-save leaves the previous version rather than a cut-off one.
    /// </summary>
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var next = path + ".tmp";
        using (var stream = new FileStream(next, FileMode.Create, FileAccess.Write))
        {
            stream.Write(Encoding.UTF8.GetBytes(text));
            stream.Flush(flushToDisk: true);
        }
        File.Move(next, path, overwrite: true);
    }
}
