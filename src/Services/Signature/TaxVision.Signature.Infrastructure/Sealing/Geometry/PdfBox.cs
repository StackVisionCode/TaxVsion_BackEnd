namespace TaxVision.Signature.Infrastructure.Sealing.Geometry;

/// <summary>Rectángulo en coordenadas PDF (origen abajo a la izquierda).</summary>
public readonly record struct PdfBox(double Left, double Bottom, double Right, double Top)
{
    public double Width => Right - Left;

    public double Height => Top - Bottom;
}
