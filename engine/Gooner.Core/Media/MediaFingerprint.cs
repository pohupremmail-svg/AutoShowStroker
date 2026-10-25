using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Gooner.Core.Media;

// What a medium is known by when the app learns what the user skips and rewinds: its content, so a
// renamed or moved file keeps what it learned, and never its path or name.
//
// A file is read in three samples - start, middle, end - beside its length, not whole: a 2 GB clip
// costs what a photo does. Two different files that agree in length and all three samples are not
// a case that occurs among pictures and clips.
//
// Keyed with a random key of this install (HMAC), so the fingerprints kept on disk cannot be
// matched against anybody's list of known files. Deleting the key deletes what they mean.
public static class MediaFingerprint
{
    public const int SampleBytes = 64 * 1024;

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    // Null for a file that cannot be read: gone, locked, an unplugged drive.
    public static string? Of(string path, ReadOnlySpan<byte> key)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 1, FileOptions.RandomAccess);
            var length = file.Length;
            using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
            Span<byte> lengthBytes = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(lengthBytes, length);
            hmac.AppendData(lengthBytes);
            var buffer = new byte[SampleBytes];
            foreach (var offset in SampleOffsets(length))
            {
                file.Position = offset;
                var wanted = (int)Math.Min(SampleBytes, length - offset);
                file.ReadExactly(buffer, 0, wanted);
                hmac.AppendData(buffer, 0, wanted);
            }
            // 128 bits are plenty to tell a collection apart and keep the file small.
            return Convert.ToHexStringLower(hmac.GetHashAndReset(), 0, 16);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    // A file no longer than three samples is read whole, in one piece.
    private static IEnumerable<long> SampleOffsets(long length)
    {
        if (length <= 3L * SampleBytes)
        {
            for (long offset = 0; offset < length; offset += SampleBytes)
                yield return offset;
            yield break;
        }
        yield return 0;
        yield return length / 2 - SampleBytes / 2;
        yield return length - SampleBytes;
    }
}
