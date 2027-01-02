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
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ReadFile_DecodesWideTextBeforeTestingForNul(bool bigEndian, bool utf32)
    {
        Encoding encoding = utf32 ? new UTF32Encoding(bigEndian, true) : new UnicodeEncoding(bigEndian, true);
        using var data = new Fixture().WithFile("wide.txt", "a\r\n界", encoding);

        var preview = await _reader.ReadFileAsync(data.PathOf("wide.txt"), CancellationToken.None);

        Assert.Equal(["a", "界"], preview.Lines);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x41, 0x00, 0x42 })]
    [InlineData(new byte[] { 0xFE, 0xFF, 0x00, 0x41, 0x00 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0xD8 })]
    [InlineData(new byte[] { 0xFE, 0xFF, 0xD8, 0x00 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0x00, 0x41, 0x00, 0x00, 0x00, 0x42 })]
    [InlineData(new byte[] { 0x00, 0x00, 0xFE, 0xFF, 0x00, 0x00, 0x00, 0x41, 0x00, 0x00 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0x00, 0x00, 0xD8, 0x00, 0x00 })]
    [InlineData(new byte[] { 0x00, 0x00, 0xFE, 0xFF, 0x00, 0x11, 0x00, 0x00 })]
    public async Task ReadFile_InvalidWideText_ReturnsBinary(byte[] bytes)
    {
        using var data = new Fixture().WithBytes("invalid.txt", bytes);

        var preview = await _reader.ReadFileAsync(data.PathOf("invalid.txt"), CancellationToken.None);

        Assert.Equal(ReadError.Binary, preview.Error);
        Assert.Empty(preview.Lines);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadFile_PreservesUtf8LineBoundariesAndSnapshotAfterTheFileChanges(bool bom)
    {
        using var data = new Fixture().WithFile("mixed.txt", "\nПривет\r界\r\n\r\n👩‍💻\n", new UTF8Encoding(bom));
        var path = data.PathOf("mixed.txt");

        var preview = await _reader.ReadFileAsync(path, CancellationToken.None);
        File.WriteAllText(path, "changed");

        Assert.Equal("👩‍💻", preview.Lines[4]);
        Assert.Equal(["", "Привет", "界", "", "👩‍💻", ""], preview.Lines);
    }

    [Fact]
    public async Task ReadFile_InvalidUtf8OutsideTheFirstPage_RejectsTheWholePreview()
    {
        using var data = new Fixture().WithFile("invalid.txt", "");
        var path = data.PathOf("invalid.txt");
        var bytes = new byte[70_000];
        Array.Fill(bytes, (byte)'\n');
        bytes[^1] = 0xC2;
        File.WriteAllBytes(path, bytes);

        var preview = await _reader.ReadFileAsync(path, CancellationToken.None);

        Assert.Equal(ReadError.Binary, preview.Error);
        Assert.Empty(preview.Lines);
    }

    [Fact]
    public async Task ReadFile_LongLineAcrossReadBoundaries_PreservesAllText()
    {
        var line = new string('a', 65_535) + "界";
        using var data = new Fixture().WithFile("long.txt", line + "\r\nend");

        var preview = await _reader.ReadFileAsync(data.PathOf("long.txt"), CancellationToken.None);

        Assert.Equal([line, "end"], preview.Lines);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("a\0b", ReadError.Binary)]
    public async Task ReadFile_DistinguishesEmptyAndBinaryFiles(string content, ReadError? expected)
    {
        using var data = new Fixture().WithFile("test", content);

        var preview = await _reader.ReadFileAsync(data.PathOf("test"), CancellationToken.None);

        Assert.Equal(expected, preview.Error);
        Assert.Equal(expected is null ? [""] : Array.Empty<string>(), preview.Lines);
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

    [Fact]
    public async Task CheckFile_AllowsBinaryFilesReleasesHandleAndRejectsDirectoryOrMissingPath()
    {
        using var data = new Fixture().WithBytes("binary", [0, 1, 2]).WithDirectory("folder");
        var path = data.PathOf("binary");

        Assert.Null(await _reader.CheckFileAsync(path, CancellationToken.None));
        Assert.Equal(ReadError.NotFound, await _reader.CheckFileAsync(data.PathOf("folder"), CancellationToken.None));
        Assert.Equal(ReadError.NotFound, await _reader.CheckFileAsync(data.PathOf("missing"), CancellationToken.None));

        using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(ReadError.ReadFailed, await _reader.CheckFileAsync(path, CancellationToken.None));
    }

    [Fact]
    public void CreatePathResolver_ResolvesDiskCasingAndPreservesMissingLeaf()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var data = new Fixture().WithDirectory("Src").WithFile(Path.Combine("Src", "Readme.txt"), "text");
        if (!File.Exists(data.PathOf(Path.Combine("src", "readme.txt"))))
            return;

        var resolve = _reader.CreatePathResolver(CancellationToken.None);
        Assert.NotNull(resolve);
        Assert.Equal(data.PathOf(Path.Combine("Src", "Readme.txt")), resolve(data.PathOf(Path.Combine("src", "readme.txt"))));
        Assert.Equal(data.PathOf(Path.Combine("Src", "deleted.txt")), resolve(data.PathOf(Path.Combine("src", "deleted.txt"))));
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

        public Fixture WithBytes(string name, byte[] content)
        {
            var path = PathOf(name);
            File.WriteAllBytes(path, content);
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
            for (var i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].IsDirectory)
                    Directory.Delete(_entries[i].Path);
                else
                    File.Delete(_entries[i].Path);
            }
            _root.Delete();
        }
    }
}
