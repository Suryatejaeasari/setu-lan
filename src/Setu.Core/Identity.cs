using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Setu.Core;

// Keys are created on the PC that uses them and never leave it.
// protect/unprotect is Windows DPAPI in the apps: the file is useless to other users and PCs.
public static class Identity
{
    // The console's TLS certificate. A damaged file is an error, never silently replaced:
    // a new identity would make every agent refuse this console.
    public static X509Certificate2 Console(string path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
    {
        if (!File.Exists(path))
        {
            using var rsa = RSA.Create(3072);
            var req = new CertificateRequest("CN=Setu Console", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            using var c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-1), DateTimeOffset.UtcNow.AddYears(30));
            Write(path, protect(c.Export(X509ContentType.Pfx, "")));
        }
        // loading from PFX (not using the fresh object) is what Windows TLS needs
        // The newer X509CertificateLoader may store the key differently in Windows, so keep the call that works.
#pragma warning disable SYSLIB0057
        return new X509Certificate2(unprotect(File.ReadAllBytes(path)), "", X509KeyStorageFlags.UserKeySet);
#pragma warning restore SYSLIB0057
    }

    // A lab PC's signing key. If it cannot be read, a new one is made and the console asks again.
    public static ECDsa Agent(string path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
    {
        var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            if (File.Exists(path)) { k.ImportPkcs8PrivateKey(unprotect(File.ReadAllBytes(path)), out _); return k; }
        }
        catch { k.Dispose(); k = ECDsa.Create(ECCurve.NamedCurves.nistP256); }
        Write(path, protect(k.ExportPkcs8PrivateKey()));
        return k;
    }

    static void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", data);
        File.Move(path + ".tmp", path, true);
    }

    public static string Pin(X509Certificate2 c) => Print(c.PublicKey.ExportSubjectPublicKeyInfo());
    public static string Print(byte[] publicKey) => Convert.ToHexString(SHA256.HashData(publicKey));

    // Short form for people to compare: 4F2A-91BC-07DE-A1B2
    public static string Code(string print) => string.Join("-", print[..16].Chunk(4).Select(c => new string(c)));

    // What an agent signs. It includes the console's identity, so an answer given to a
    // fake console cannot be passed on to the real one.
    internal static byte[] Challenge(string nonce, string consolePin, string name)
        => Encoding.UTF8.GetBytes($"setu-agent-1\n{nonce}\n{consolePin}\n{name}");
}
