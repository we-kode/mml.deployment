namespace Mml.Installer.Web;

/// <summary>
/// The uploaded files of a certificate as PEM.
/// </summary>
public sealed record CertificateUpload(string? Certificate, string? Key);
