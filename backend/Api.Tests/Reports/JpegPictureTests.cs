using System.Text;
using Game.Api.Reports;

namespace Game.Api.Tests.Reports;

/// <summary>Only a real JPG is taken, and only the picture in it is kept (ADR 041).</summary>
public sealed class JpegPictureTests
{
    /// <summary>16 x 9, made for these tests.</summary>
    public const string Baseline =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDABsSFBcUERsXFhceHBsgKEIrKCUlKFE6PTBCYFVlZF9VXVtqeJmBanGQc1tdhbWGkJ6jq62rZ4C8ybqmx5moq6T/2wBDARweHigjKE4rK06kbl1upKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKT/wAARCAAJABADASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAABAX/xAAYEAADAQEAAAAAAAAAAAAAAAAAA2EEBf/EABUBAQEAAAAAAAAAAAAAAAAAAAIE/8QAGBEAAwEBAAAAAAAAAAAAAAAAAAEEAhP/2gAMAwEAAhEDEQA/AJ6sEGq58FJGpIOjYJqNn//Z";

    private const string Progressive =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDABsSFBcUERsXFhceHBsgKEIrKCUlKFE6PTBCYFVlZF9VXVtqeJmBanGQc1tdhbWGkJ6jq62rZ4C8ybqmx5moq6T/2wBDARweHigjKE4rK06kbl1upKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKT/wgARCAAJABADASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAwT/xAAVAQEBAAAAAAAAAAAAAAAAAAACBP/aAAwDAQACEAMQAAABnZXnP//EABcQAQEBAQAAAAAAAAAAAAAAAAABAgP/2gAIAQEAAQUCmE5oj//EABYRAQEBAAAAAAAAAAAAAAAAAAMAAf/aAAgBAwEBPwE02//EABURAQEAAAAAAAAAAAAAAAAAAAAS/9oACAECAQE/Aaf/xAAUEAEAAAAAAAAAAAAAAAAAAAAg/9oACAEBAAY/Ah//xAAUEAEAAAAAAAAAAAAAAAAAAAAg/9oACAEBAAE/IQn/AP/aAAwDAQACAAMAAAAQb//EABQRAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQMBAT8QX//EABYRAAMAAAAAAAAAAAAAAAAAAAABEf/aAAgBAgEBPxCmf//EABYQAQEBAAAAAAAAAAAAAAAAAGEAEP/aAAgBAQABPxA4tP/Z";

    private static byte[] Real => Convert.FromBase64String(Baseline);

    /// <summary>The place of a marker's 0xFF.</summary>
    private static int At(byte[] file, byte marker)
    {
        for (var i = 2; i < file.Length - 1; i++)
        {
            if (file[i] == 0xFF && file[i + 1] == marker)
            {
                return i;
            }
        }

        throw new InvalidOperationException();
    }

    private static byte[] With(int height, int width)
    {
        var file = Real;
        var at = At(file, 0xC0);
        (file[at + 5], file[at + 6], file[at + 7], file[at + 8]) = ((byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width);
        return file;
    }

    [Theory]
    [InlineData(Baseline)]
    [InlineData(Progressive)]
    public void ARealPicture_IsTaken_AndReadingItAgainChangesNothing(string base64)
    {
        var clean = JpegPicture.Read(Convert.FromBase64String(base64));
        Assert.NotNull(clean);
        Assert.Equal(clean, JpegPicture.Read(clean));
    }

    [Fact]
    public void OnlyThePictureIsKept()
    {
        var file = Real;
        const string hidden = "<script>alert(1)</script>";
        var note = Encoding.ASCII.GetBytes(hidden);
        byte[] comment = [0xFF, 0xFE, 0, (byte)(note.Length + 2), .. note];
        byte[] camera = [0xFF, 0xE1, 0, (byte)(note.Length + 2), .. note];
        byte[] stuffed = [.. file[..2], .. comment, .. camera, .. file[2..], .. note];
        var clean = JpegPicture.Read(stuffed);
        Assert.Equal(JpegPicture.Read(file), clean);
        Assert.DoesNotContain("script", Encoding.Latin1.GetString(clean!), StringComparison.Ordinal);
    }

    [Fact]
    public void WhatOnlyLooksLikeOne_IsRefused()
    {
        var file = Real;
        Assert.Null(JpegPicture.Read([]));
        Assert.Null(JpegPicture.Read([0xFF, 0xD8]));
        Assert.Null(JpegPicture.Read([0xFF, 0xD8, 0xFF, 0xD9])); // starts and ends like one
        Assert.Null(JpegPicture.Read([0xFF, 0xD8, 0xFF, 0xE0, .. "<html><script>"u8]));
        Assert.Null(JpegPicture.Read([0x89, .. "PNG\r\n"u8, 0x1A, 0x0A, 0, 0, 0, 0]));
        Assert.Null(JpegPicture.Read([.. "GIF89a"u8, .. file]));
        Assert.Null(JpegPicture.Read([.. "<svg xmlns='http://www.w3.org/2000/svg'/>"u8]));
        Assert.Null(JpegPicture.Read(file.AsSpan(..^2))); // cut off
        Assert.Null(JpegPicture.Read(file.AsSpan(..At(file, 0xDA)))); // no picture data
        Assert.Null(JpegPicture.Read([.. file[..2], .. file[At(file, 0xDA)..]])); // no header
        for (var length = 0; length < file.Length; length++)
        {
            Assert.Null(JpegPicture.Read(file.AsSpan(0, length)));
        }
    }

    [Theory]
    [InlineData(720, 1280, true)]
    [InlineData(721, 1280, false)]
    [InlineData(720, 1281, false)]
    [InlineData(65535, 65535, false)] // a small file that unpacks to gigabytes
    [InlineData(0, 16, false)]
    [InlineData(9, 0, false)]
    public void ItsOwnSize_IsLookedAt(int height, int width, bool taken) =>
        Assert.Equal(taken, JpegPicture.Read(With(height, width)) is not null);

    [Fact]
    public void AnyBytes_AreReadWithoutAnError()
    {
        var random = new Random(41);
        for (var round = 0; round < 20_000; round++)
        {
            var file = Real;
            for (var change = random.Next(1, 6); change > 0; change--)
            {
                file[random.Next(2, file.Length)] = (byte)random.Next(256);
            }

            JpegPicture.Read(file.AsSpan(0, random.Next(2, file.Length + 1)));
        }
    }
}
