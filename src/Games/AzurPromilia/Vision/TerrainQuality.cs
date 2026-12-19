using OpenCvSharp;
using System.Security.Cryptography;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Local terrain contrast and separation from shifted copies, sampled at minimap scale.</summary>
internal sealed class TerrainQuality
{
    private const int Step = 16;
    private readonly int columns;
    private readonly byte[] cells;

    public TerrainQuality(Mat texture, string? directory, string digest)
    {
        columns = (texture.Width + Step - 1) / Step;
        int rows = (texture.Height + Step - 1) / Step;
        string? file = directory == null ? null : Path.Combine(directory,
            $"terrain-v1-{digest}-{texture.Width}x{texture.Height}.bin");
        cells = new byte[columns * rows];
        if (file != null && Read(file)) return;
        Array.Clear(cells);
        Build(texture, rows);
        if (file != null) Save(file);
    }

    public byte At(double x, double y)
    {
        int col = Math.Clamp((int)(x / Step), 0, columns - 1);
        int row = Math.Clamp((int)(y / Step), 0, cells.Length / columns - 1);
        return cells[row * columns + col];
    }

    private void Build(Mat texture, int rows)
    {
        int width = texture.Width, height = texture.Height;
        texture.GetArray(out byte[] pixels);
        // Each cell samples the visible annulus, excluding the arrow and the fading rim.
        var offsets = new List<int>();
        for (int y = -72; y <= 72; y += 8)
        for (int x = -72; x <= 72; x += 8)
            if (x * x + y * y is >= 144 and <= 5184) offsets.Add(y * width + x);
        int[] shifts = [16, 16 * width, 16 * width + 16, 16 * width - 16,
                        32, 32 * width, 32 * width + 32, 32 * width - 32];
        for (int row = 0; row < rows; row++)
        for (int col = 0; col < columns; col++)
        {
            int x = col * Step + Step / 2, y = row * Step + Step / 2;
            if (x < 104 || y < 104 || x >= width - 104 || y >= height - 104) continue;
            int center = y * width + x;
            int contrast = 0;
            foreach (int delta in offsets)
                contrast += Math.Min(48, Math.Abs(pixels[center + delta] - 128));
            int separation = int.MaxValue;
            foreach (int shift in shifts)
            {
                int error = 0;
                foreach (int delta in offsets)
                {
                    int i = center + delta;
                    error += Math.Min(48, Math.Abs(pixels[i] - pixels[i + shift]));
                }
                separation = Math.Min(separation, error);
            }
            cells[row * columns + col] = (byte)(4 * Math.Min(contrast, separation) / offsets.Count);
        }
    }

    private bool Read(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length != cells.Length + SHA256.HashSizeInBytes) return false;
            stream.ReadExactly(cells);
            Span<byte> checksum = stackalloc byte[SHA256.HashSizeInBytes];
            stream.ReadExactly(checksum);
            return checksum.SequenceEqual(SHA256.HashData(cells));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private void Save(string file)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var stream = File.Create(temp))
            {
                stream.Write(cells);
                stream.Write(SHA256.HashData(cells));
            }
            File.Move(temp, file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // An unwritable cache only costs a rebuild on the next map load.
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }
}
