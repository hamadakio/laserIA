using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LaserIA.Core.Settings;
using QRCoder;

namespace LaserIA.Camera;

public sealed record CameraStatusInfo(
    bool HasFrame,
    bool IsClientActive,
    int FramesReceived,
    string LastClientIp,
    DateTime LastFrameUtc,
    string MobileCameraUrl,
    bool IsCalibrated,
    double OverlayOpacity);

public sealed class CameraStateService
{
    private readonly AppSettings _settings;
    private readonly object _lock = new();

    private byte[]? _rawFrameJpeg;
    private byte[]? _rectifiedFrameJpeg;
    private int _framesReceived;
    private string _lastClientIp = string.Empty;
    private DateTime _lastFrameUtc = DateTime.MinValue;

    public event Action? FrameUpdated;

    public CameraStateService(AppSettings settings)
    {
        _settings = settings;
    }

    public void UpdateFrame(byte[] jpegBytes, string clientIp)
    {
        if (jpegBytes.Length == 0) return;

        byte[]? rectified = null;
        if (_settings.CameraCalibration.IsCalibrated)
        {
            try
            {
                rectified = PerspectiveCalibrator.WarpToRectifiedBedJpeg(
                    jpegBytes,
                    _settings.CameraCalibration.SourcePointsNorm,
                    _settings.Machine.BedWidthMm,
                    _settings.Machine.BedHeightMm,
                    800);
            }
            catch
            {
                rectified = null;
            }
        }

        lock (_lock)
        {
            _rawFrameJpeg = jpegBytes;
            _rectifiedFrameJpeg = rectified;
            _framesReceived++;
            _lastClientIp = clientIp;
            _lastFrameUtc = DateTime.UtcNow;
        }

        FrameUpdated?.Invoke();
    }

    public void SetCalibration(double[] sourcePointsNorm, double overlayOpacity, bool calibrated = true)
    {
        if (sourcePointsNorm.Length != 8)
            throw new ArgumentException("São necessários 8 valores normalizados para os 4 cantos.");

        _settings.CameraCalibration.SourcePointsNorm = sourcePointsNorm.ToArray();
        _settings.CameraCalibration.OverlayOpacity = Math.Clamp(overlayOpacity, 0.0, 1.0);
        _settings.CameraCalibration.IsCalibrated = calibrated;
        _settings.Save();

        byte[]? rawCopy;
        lock (_lock) rawCopy = _rawFrameJpeg;
        if (rawCopy != null && calibrated)
        {
            var rectified = PerspectiveCalibrator.WarpToRectifiedBedJpeg(
                rawCopy,
                _settings.CameraCalibration.SourcePointsNorm,
                _settings.Machine.BedWidthMm,
                _settings.Machine.BedHeightMm,
                800);
            lock (_lock) _rectifiedFrameJpeg = rectified;
            FrameUpdated?.Invoke();
        }
    }

    public byte[]? GetRawFrameJpeg() { lock (_lock) return _rawFrameJpeg; }
    public byte[]? GetBestBedViewJpeg() { lock (_lock) return _rectifiedFrameJpeg ?? _rawFrameJpeg; }

    public CameraStatusInfo GetStatus(int port)
    {
        lock (_lock)
        {
            var ip = GetLocalIpv4();
            return new CameraStatusInfo(
                _rawFrameJpeg != null,
                (DateTime.UtcNow - _lastFrameUtc).TotalSeconds < 10,
                _framesReceived,
                _lastClientIp,
                _lastFrameUtc,
                $"http://{ip}:{port}/camera.html",
                _settings.CameraCalibration.IsCalibrated,
                _settings.CameraCalibration.OverlayOpacity);
        }
    }

    public static byte[] GenerateQrCodePng(string url, int pixelsPerModule = 8)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
        var png = new PngByteQRCode(data);
        return png.GetGraphic(pixelsPerModule);
    }

    public static string GetLocalIpv4()
    {
        try
        {
            using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
            sock.Connect("8.8.8.8", 65530);
            if (sock.LocalEndPoint is IPEndPoint ep)
                return ep.Address.ToString();
        }
        catch { }

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        return ua.Address.ToString();
                }
            }
        }
        catch { }

        return "127.0.0.1";
    }
}
