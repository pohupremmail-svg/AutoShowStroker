using Gooner.Core.Media;

namespace Gooner.Core.Tests.Media;

// What a medium is known by when the app learns from skips and rewinds: its content, not its name,
// and only under this install's own key.
public sealed class MediaFingerprintTests : IDisposable
{
    private static readonly byte[] Key = [1, 2, 3, 4, 5, 6, 7, 8];
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("gooner-fingerprint-");

    public void Dispose() => _tmp.Delete(recursive: true);

    private string Write(string name, byte[] content)
    {
        var path = Path.Combine(_tmp.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static byte[] Bytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    [Fact]
    public void a_renamed_or_moved_file_keeps_its_fingerprint()
    {
        var content = Bytes(1000, 1);
        var first = Write("a.png", content);
        var moved = Write(Path.Combine("elsewhere", "renamed.png"), content);

        Assert.Equal(MediaFingerprint.Of(first, Key), MediaFingerprint.Of(moved, Key));
    }

    [Fact]
    public void different_content_of_the_same_size_gets_a_different_fingerprint()
    {
        var a = Write("a.png", Bytes(1000, 1));
        var b = Write("b.png", Bytes(1000, 2));

        Assert.NotEqual(MediaFingerprint.Of(a, Key), MediaFingerprint.Of(b, Key));
    }

    // A large file is read in three samples, not whole - a 2 GB clip costs what a photo does. A
    // change in any of them shows; so does a change of length.
    [Theory]
    [InlineData(0)]
    [InlineData(500_000)]
    [InlineData(999_999)]
    public void a_large_file_is_told_apart_by_its_start_middle_and_end(int changedByte)
    {
        var content = Bytes(1_000_000, 3);
        var original = Write("clip.mp4", content);
        var changed = (byte[])content.Clone();
        changed[changedByte] ^= 0xFF;
        var other = Write("other.mp4", changed);

        Assert.NotEqual(MediaFingerprint.Of(original, Key), MediaFingerprint.Of(other, Key));
    }

    [Fact]
    public void a_file_one_byte_longer_gets_a_different_fingerprint()
    {
        var content = Bytes(1_000_000, 4);
        var original = Write("clip.mp4", content);
        var longer = Write("longer.mp4", [.. content, 0]);

        Assert.NotEqual(MediaFingerprint.Of(original, Key), MediaFingerprint.Of(longer, Key));
    }

    // Keyed per install, so the stored fingerprints cannot be matched against anybody's list of
    // known files.
    [Fact]
    public void another_key_gives_another_fingerprint()
    {
        var path = Write("a.png", Bytes(1000, 5));

        Assert.NotEqual(MediaFingerprint.Of(path, Key), MediaFingerprint.Of(path, [9, 9, 9, 9]));
    }

    [Fact]
    public void a_file_that_cannot_be_read_has_no_fingerprint()
    {
        Assert.Null(MediaFingerprint.Of(Path.Combine(_tmp.FullName, "gone.png"), Key));
    }

    [Fact]
    public void a_new_key_is_random_and_long_enough()
    {
        var a = MediaFingerprint.NewKey();
        var b = MediaFingerprint.NewKey();

        Assert.Equal(32, a.Length);
        Assert.NotEqual(a, b);
    }
}
