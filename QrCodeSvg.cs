using QRCoder;

namespace BartZilla;

/// <summary>
/// Offline SVG QR Code generator backed by QRCoder (ISO/IEC 18004 compliant).
/// </summary>
public static class QrCodeSvg
{
    public static string GenerateSvg(
        string text,
        char ecLevel = 'M',
        int margin = 4,
        int moduleSize = 8,
        string darkColor = "#0b0e14",
        string lightColor = "#ffffff")
    {
        var ecc = char.ToUpperInvariant(ecLevel) switch
        {
            'L' => QRCodeGenerator.ECCLevel.L,
            'Q' => QRCodeGenerator.ECCLevel.Q,
            'H' => QRCodeGenerator.ECCLevel.H,
            _ => QRCodeGenerator.ECCLevel.M
        };

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, ecc);
        var svgQr = new SvgQRCode(data);
        return svgQr.GetGraphic(
            pixelsPerModule: moduleSize,
            darkColorHex: darkColor,
            lightColorHex: lightColor,
            drawQuietZones: margin > 0);
    }
}
