using System.Buffers.Binary;

namespace Game.Api.Reports;

/// <summary>
/// Checks that bytes are one JPG picture and nothing else (ADR 041). It walks through the whole file, looks at the size in
/// the picture's own header, and writes it again with only the parts a picture needs: comments, camera data and anything
/// behind the end are left out, so nothing else can travel in it.
/// </summary>
internal static class JpegPicture
{
    public const int MaxWidth = 1280;
    public const int MaxHeight = 720;

    private const byte Start = 0xD8;
    private const byte End = 0xD9;
    private const byte Scan = 0xDA;
    private const byte QuantTable = 0xDB;
    private const byte HuffmanTable = 0xC4;
    private const byte RestartInterval = 0xDD;
    private const byte Baseline = 0xC0;
    private const byte Progressive = 0xC2;

    // A JPG without this part is drawn with other colours by some programs.
    private static ReadOnlySpan<byte> Jfif => [0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0];

    /// <summary>The picture as it may be stored, or null when it is none.</summary>
    public static byte[]? Read(ReadOnlySpan<byte> file)
    {
        if (file.Length < 4 || file[0] != 0xFF || file[1] != Start)
        {
            return null;
        }

        using var clean = new MemoryStream(file.Length + Jfif.Length);
        clean.Write(file[..2]);
        clean.Write(Jfif);
        var at = 2;
        var components = 0;
        var tables = 0;
        var scans = 0;
        while (at + 2 <= file.Length)
        {
            if (file[at] != 0xFF)
            {
                return null;
            }

            var marker = file[at + 1];
            if (marker == 0xFF)
            {
                at++; // a filling byte
                continue;
            }

            if (marker == End)
            {
                if (scans == 0)
                {
                    return null;
                }

                clean.Write(file.Slice(at, 2));
                return clean.ToArray(); // what comes behind is left out
            }

            if (at + 4 > file.Length)
            {
                return null;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(file[(at + 2)..]);
            if (length < 2 || at + 2 + length > file.Length)
            {
                return null;
            }

            var part = file.Slice(at, 2 + length);
            var data = part[4..];
            at += part.Length;
            switch (marker)
            {
                case Baseline or Progressive:
                    if (components != 0 || !IsHeader(data))
                    {
                        return null;
                    }

                    components = data[5];
                    clean.Write(part);
                    break;
                case QuantTable or HuffmanTable or RestartInterval:
                    if (data.Length == 0)
                    {
                        return null;
                    }

                    tables++;
                    clean.Write(part);
                    break;
                case Scan:
                    if (components == 0 || tables == 0 || data.Length < 4 || data[0] == 0 || data[0] > components || data.Length != 4 + data[0] * 2)
                    {
                        return null;
                    }

                    clean.Write(part);
                    var stop = EndOfScan(file, at);
                    if (stop == at)
                    {
                        return null;
                    }

                    clean.Write(file[at..stop]);
                    at = stop;
                    scans++;
                    break;
                case >= 0xE0 and <= 0xEF or 0xFE:
                    break; // camera data, colour profiles, comments: left out
                default:
                    return null; // other kinds of JPG, which the game never makes
            }
        }

        return null; // it stops in the middle
    }

    /// <summary>8 bits a colour, a size the game sends, one (grey) or three colours, and the parts' sizes make sense.</summary>
    private static bool IsHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6 || data[0] != 8 || data[5] is not (1 or 3) || data.Length != 6 + data[5] * 3)
        {
            return false;
        }

        var height = BinaryPrimitives.ReadUInt16BigEndian(data[1..]);
        var width = BinaryPrimitives.ReadUInt16BigEndian(data[3..]);
        return width is > 0 and <= MaxWidth && height is > 0 and <= MaxHeight;
    }

    /// <summary>The next marker behind the picture's data. 0xFF00 is a 0xFF in the data, 0xFFD0 to D7 are restarts in it.</summary>
    private static int EndOfScan(ReadOnlySpan<byte> file, int at)
    {
        while (at + 1 < file.Length)
        {
            if (file[at] == 0xFF && file[at + 1] is not (0 or >= 0xD0 and <= 0xD7))
            {
                return at;
            }

            at++;
        }

        return file.Length;
    }
}
