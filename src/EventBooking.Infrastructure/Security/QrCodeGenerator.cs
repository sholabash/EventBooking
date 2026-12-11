using EventBooking.Application.Abstractions;
using QRCoder;

namespace EventBooking.Infrastructure.Security;

/// <summary>Turns a ticket code into a PNG QR image (QRCoder library, no System.Drawing).</summary>
internal sealed class QrCodeGenerator : IQrCodeGenerator
{
    public byte[] CreatePng(string text)
    {
        using var generator = new QRCodeGenerator();
        // ECC level Q: still scans with ~25% of the code damaged (cracked phone screens, glare).
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.Q);
        return new PngByteQRCode(data).GetGraphic(pixelsPerModule: 10);
    }
}
