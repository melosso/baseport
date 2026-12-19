using Xunit;

namespace Baseport.Tests;

public sealed class UploadLayoutTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("baseport-layout-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string content)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_root, path));

    private void SeedLegacyFiles()
    {
        Write("flat.txt", "flat");
        Write("docs/a.txt", "docs");
        Write("public/b.txt", "bucket named public");
        Write("private/c.txt", "bucket named private");
    }

    private void AssertUpgraded()
    {
        Assert.True(UploadLayout.IsCurrent(_root));
        Assert.Equal("flat", Read("public/flat.txt"));
        Assert.Equal("docs", Read("public/docs/a.txt"));
        Assert.Equal("bucket named public", Read("public/public/b.txt"));
        Assert.Equal("bucket named private", Read("public/private/c.txt"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_root, "private")));
    }

    [Fact]
    public void UpgradeMovesEveryLegacyFileBelowPublic()
    {
        SeedLegacyFiles();

        UploadLayout.Upgrade(_root);
        UploadLayout.Upgrade(_root);

        AssertUpgraded();
    }

    [Fact]
    public void UpgradeContinuesAfterInterruptedMoves()
    {
        SeedLegacyFiles();
        Directory.CreateDirectory(Path.Combine(_root, ".legacy"));
        Directory.Move(Path.Combine(_root, "public"), Path.Combine(_root, ".legacy", "public"));

        UploadLayout.Upgrade(_root);

        AssertUpgraded();
    }

    [Fact]
    public void UpgradeContinuesAfterInterruptedRename()
    {
        Write(".legacy/flat.txt", "flat");
        Directory.CreateDirectory(Path.Combine(_root, ".layout-2"));

        UploadLayout.Upgrade(_root);

        Assert.Equal("flat", Read("public/flat.txt"));
        Assert.True(UploadLayout.IsCurrent(_root));
    }
}
