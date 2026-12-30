namespace Juxta.Core;

public static class AtomicFile
{
    /// <summary>
    /// Writes a file so that it has either its old contents or all of the new ones, never part of them.
    /// Without <paramref name="flushToDisk"/> it's quicker, but a power cut soon after can lose the contents.
    /// </summary>
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> bytes, bool flushToDisk = true)
    {
        path = Path.GetFullPath(path);
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".juxta-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            // The first error is the one that says what went wrong.
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
