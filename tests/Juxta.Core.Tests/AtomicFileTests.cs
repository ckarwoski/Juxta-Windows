namespace Juxta.Core.Tests;

public sealed class AtomicFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("juxta-atomic-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void ReplacesAFileAndLeavesNothingElse()
    {
        var path = Path.Combine(_folder, "a.juxta");
        AtomicFile.WriteAllBytes(path, "one"u8);
        AtomicFile.WriteAllBytes(path, "two"u8, flushToDisk: false);
        Assert.Equal("two", File.ReadAllText(path));
        Assert.Single(Directory.GetFileSystemEntries(_folder));
    }

    [Fact]
    public void TakesTheLongestNameWindowsDoes()
    {
        var path = Path.Combine(_folder, new string('n', 249) + ".juxta");
        AtomicFile.WriteAllBytes(path, "long"u8);
        Assert.Equal("long", File.ReadAllText(path));
    }

    [Fact]
    public void KeepsTheOldFileAndTheFirstErrorWhenItFails()
    {
        var path = Path.Combine(_folder, "a.juxta");
        File.WriteAllText(path, "old");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => AtomicFile.WriteAllBytes(path, "new"u8));
        Assert.Equal("old", File.ReadAllText(path));
        Assert.Single(Directory.GetFileSystemEntries(_folder));
        Assert.Throws<DirectoryNotFoundException>(() => AtomicFile.WriteAllBytes(Path.Combine(_folder, "missing", "a"), "new"u8));
    }
}
