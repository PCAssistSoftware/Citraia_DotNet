using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CitraiaBlazor.Services;

/// <summary>
/// A certificate the app makes for itself, so the page can be served over https://.
/// A browser only lets a page use the microphone on https:// (or on localhost), so dictation is blocked when the page is opened
/// from another computer over plain http. With --https the app makes a self-signed certificate the first time and serves the
/// page with it. Nothing vouches for such a certificate, so each browser shows a "not secure" warning once; after you choose to
/// continue, the page counts as secure and the microphone works.
/// The certificate lists the names and addresses the page can be reached by (this computer's name, its network addresses and
/// any extra names given with --https-name). A browser refuses a certificate used under a name that is not in its list, so it is
/// made again when that list changes or when it is close to expiring. The files sit in the data folder, in a "tls" folder, and
/// are the same format the Python edition uses.
/// </summary>
public static class SelfSignedCertificate
{
    public const string FolderName = "tls";
    public const string CertFile = "citraia-cert.pem";
    public const string KeyFile = "citraia-key.pem";
    public const int ValidDays = 825;       // about two years: the longest lifetime phones and Apple's browsers still accept
    public const int RenewBeforeDays = 30;  // made again when it has less time than this to run

    /// <summary>The certificate to serve with (and whether this call made it, so the person can be told about the browser warning).</summary>
    public static (X509Certificate2 Certificate, bool Created, string Folder) EnsureCertificate(
        string dataFolder, IEnumerable<string> extraNames, DateTimeOffset? now = null)
    {
        var folder = Path.Combine(dataFolder, FolderName);
        var certPath = Path.Combine(folder, CertFile);
        var keyPath = Path.Combine(folder, KeyFile);
        var moment = now ?? DateTimeOffset.UtcNow;
        var (names, addresses) = WantedNames(extraNames);

        var created = false;
        if (!StillGood(certPath, keyPath, names, addresses, moment))
        {
            Make(certPath, keyPath, names, addresses, moment);
            created = true;
        }
        return (Load(certPath, keyPath), created, folder);
    }

    /// <summary>The names and the addresses the certificate should list, sorted so that the same computer gives the same list.</summary>
    public static (List<string> Names, List<string> Addresses) WantedNames(IEnumerable<string> extra)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { "localhost" };
        var host = Dns.GetHostName().Trim();
        if (host.Length > 0)
        {
            names.Add(host);
            if (!host.Contains('.')) names.Add(host + ".local");
        }

        var addresses = new SortedSet<string>(StringComparer.Ordinal) { "127.0.0.1", "::1" };
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                var address = unicast.Address;
                if (address.AddressFamily == AddressFamily.InterNetworkV6 && (address.IsIPv6LinkLocal || address.ScopeId != 0)) continue;
                addresses.Add(address.ToString());
            }
        }

        foreach (var item in extra)
        {
            var text = item.Trim().Trim('[', ']');
            if (text.Length == 0) continue;
            if (IPAddress.TryParse(text, out var parsed)) addresses.Add(parsed.ToString());
            else names.Add(text);
        }
        return (names.ToList(), addresses.ToList());
    }

    private static bool StillGood(string certPath, string keyPath, List<string> names, List<string> addresses, DateTimeOffset now)
    {
        if (!File.Exists(certPath) || !File.Exists(keyPath)) return false;
        try
        {
            using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(certPath));
            if (certificate.NotAfter.ToUniversalTime() - now.UtcDateTime < TimeSpan.FromDays(RenewBeforeDays)) return false;
            var (listedNames, listedAddresses) = Listed(certificate);
            return names.All(n => listedNames.Contains(n, StringComparer.OrdinalIgnoreCase))
                && addresses.All(a => listedAddresses.Contains(a));
        }
        catch (CryptographicException)
        {
            return false; // damaged: make a new one
        }
    }

    // The subject alternative name extension, read as text lines ("DNS Name=ubuntu", "IP Address=192.168.1.20").
    private static (HashSet<string> Names, HashSet<string> Addresses) Listed(X509Certificate2 certificate)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addresses = new HashSet<string>(StringComparer.Ordinal);
        var extension = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (extension is null) return (names, addresses);
        foreach (var name in extension.EnumerateDnsNames()) names.Add(name);
        foreach (var address in extension.EnumerateIPAddresses()) addresses.Add(address.ToString());
        return (names, addresses);
    }

    private static void Make(string certPath, string keyPath, List<string> names, List<string> addresses, DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var subject = new X500DistinguishedName("CN=Citraia");
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);

        var alternative = new SubjectAlternativeNameBuilder();
        foreach (var name in names) alternative.AddDnsName(name);
        foreach (var address in addresses) alternative.AddIpAddress(IPAddress.Parse(address));
        request.CertificateExtensions.Add(alternative.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false)); // server authentication

        using var certificate = request.CreateSelfSigned(now.AddHours(-1), now.AddDays(ValidDays)); // a little slack for a slow clock

        Directory.CreateDirectory(Path.GetDirectoryName(certPath)!);
        File.Delete(keyPath); // an existing file keeps its old permissions when written again
        File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.WriteAllText(certPath, certificate.ExportCertificatePem());
    }

    private static X509Certificate2 Load(string certPath, string keyPath)
    {
        using var fromPem = X509Certificate2.CreateFromPemFile(certPath, keyPath);
        // Windows cannot use a key loaded straight from PEM for a TLS server ("no credentials are available"); going through
        // a PFX copy gives it a key it can use.
        return X509CertificateLoader.LoadPkcs12(fromPem.Export(X509ContentType.Pfx), null);
    }
}
