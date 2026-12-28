using System.Text;
using Paelyx.Revi.Application;
using Paelyx.Revi.FileSystem;
using Xunit;

namespace Paelyx.Revi.IntegrationTests;

public sealed class ProjectReaderTests
{
    private readonly ProjectReader _reader = new();

    [Fact]
    public async Task ReadDirectory_FileArgument_ListsParentWithDirectoriesFirst()
    {
        using var data = new Fixture().WithFile("z.cs", "last").WithFile("A файл.cs", "first").WithDirectory("src");
        var path = data.PathOf("A файл.cs");

        var listing = await _reader.ReadDirectoryAsync(path, CancellationToken.None);

        Assert.Equal(data.Root, listing.Root);
        Assert.Equal("A файл.cs", listing.RequestedFile);
        Assert.Equal(
            [
                new ProjectEntry("src", data.PathOf("src"), true),
                new ProjectEntry("A файл.cs", path, false),
                new ProjectEntry("z.cs", data.PathOf("z.cs"), false)
            ],
            listing.Entries);
    }

    [Fact]
    public async Task ReadDirectory_EmptyDirectory_SucceedsWithoutEntries()
    {
        using var data = new Fixture();

        var listing = await _reader.ReadDirectoryAsync(data.Root, CancellationToken.None);

        Assert.Null(listing.Error);
        Assert.Empty(listing.Entries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadFile_DecodesUnicodeAndPreservesOriginalBytes(bool utf16)
    {
        const string text = "Привет\r\n\t界\n\nlast";
        var encoding = utf16 ? Encoding.Unicode : new UTF8Encoding(false);
        using var data = new Fixture().WithFile("test.txt", text, encoding);
        var path = data.PathOf("test.txt");
        var original = await File.ReadAllBytesAsync(path);

        var preview = await _reader.ReadFileAsync(path, CancellationToken.None);

        Assert.Equal(["Привет", "\t界", "", "last"], preview.Lines);
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("a\0b", ReadError.Binary)]
    public async Task ReadFile_DistinguishesEmptyAndBinaryFiles(string content, ReadError? expected)
    {
        using var data = new Fixture().WithFile("test", content);

        var preview = await _reader.ReadFileAsync(data.PathOf("test"), CancellationToken.None);

        Assert.Equal(expected, preview.Error);
        Assert.Empty(preview.Lines);
    }

    [Fact]
    public async Task ReadFile_OverLimit_ReturnsNoContent()
    {
        using var data = new Fixture().WithFile("large.txt", new string('x', 2 * 1024 * 1024 + 1));

        var preview = await _reader.ReadFileAsync(data.PathOf("large.txt"), CancellationToken.None);

        Assert.Equal(ReadError.TooLarge, preview.Error);
        Assert.Empty(preview.Lines);
    }

    [Fact]
    public async Task Read_MissingPath_ReturnsTypedErrors()
    {
        using var data = new Fixture();
        var missing = data.PathOf("missing");

        var listing = await _reader.ReadDirectoryAsync(missing, CancellationToken.None);
        Assert.Equal(ReadError.NotFound, listing.Error);
        var preview = await _reader.ReadFileAsync(missing, CancellationToken.None);
        Assert.Equal(ReadError.NotFound, preview.Error);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
        private readonly List<ProjectEntry> _entries = [];

        public string Root => _root.FullName;
        public string PathOf(string name) => Path.Combine(Root, name);

        public Fixture WithFile(string name, string content, Encoding? encoding = null)
        {
            var path = PathOf(name);
            File.WriteAllText(path, content, encoding ?? new UTF8Encoding(false));
            _entries.Add(new(name, path, false));
            return this;
        }

        public Fixture WithDirectory(string name)
        {
            var path = PathOf(name);
            Directory.CreateDirectory(path);
            _entries.Add(new(name, path, true));
            return this;
        }

        public void Dispose()
        {
            foreach (var entry in _entries)
            {
                if (entry.IsDirectory)
                    Directory.Delete(entry.Path);
                else
                    File.Delete(entry.Path);
            }
            _root.Delete();
        }
    }
}
