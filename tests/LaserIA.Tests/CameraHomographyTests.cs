using LaserIA.Camera;
using SkiaSharp;
using Xunit;

namespace LaserIA.Tests;

public sealed class CameraHomographyTests
{
    [Fact]
    public void PerspectiveCalibrator_ShouldMapCornersAndWarpImage()
    {
        var dst = new[] { (0.0, 400.0), (400.0, 400.0), (400.0, 0.0), (0.0, 0.0) };
        var src = new[] { (50.0, 450.0), (550.0, 440.0), (510.0, 80.0), (90.0, 90.0) };

        var h = PerspectiveCalibrator.ComputeHomography(dst, src);
        for (int i = 0; i < 4; i++)
        {
            var mapped = PerspectiveCalibrator.ApplyHomography(h, dst[i].Item1, dst[i].Item2);
            Assert.Equal(src[i].Item1, mapped.X, 2);
            Assert.Equal(src[i].Item2, mapped.Y, 2);
        }

        using var bmp = new SKBitmap(320, 240, SKColorType.Bgra8888, SKAlphaType.Opaque);
        bmp.Erase(new SKColor(40, 80, 120));
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, 90);

        var warped = PerspectiveCalibrator.WarpToRectifiedBedJpeg(
            data.ToArray(),
            new[] { 0.1, 0.9, 0.9, 0.9, 0.85, 0.1, 0.15, 0.1 },
            400, 400, 300);

        Assert.True(warped.Length > 500);
        var qr = CameraStateService.GenerateQrCodePng("http://192.168.1.50:5078/camera.html");
        Assert.True(qr.Length > 200);
    }
}
