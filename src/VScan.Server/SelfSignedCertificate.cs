using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace VScan.Server;

/// <summary>生成自签名证书并计算指纹（用于手机端绑定）。</summary>
public static class SelfSignedCertificate
{
    /// <summary>ECDSA P-256，10 年有效，含 localhost / 回环地址 SAN。</summary>
    public static X509Certificate2 Create(string commonName = "VScan")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var request = new CertificateRequest($"CN={commonName}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], false));

        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.Any);
        request.CertificateExtensions.Add(san.Build());

        var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(10));

        // 注意：部分受限环境（如无法访问 CNG 密钥容器的开发机）在 Kestrel/SChannel 握手阶段
        // 会直接失败；证书生成本身是成功的。正常 Windows 用户配置下可正常工作。
        return certificate;
    }

    /// <summary>
    /// 生成把私钥经当前用户密钥容器承载的证书，供 Windows SChannel/Kestrel 使用。
    /// <c>Create()</c> 返回的 ephemeral 私钥在 SChannel 下无法完成握手。
    /// 受限环境若禁止访问用户密钥容器，这里会抛出 CryptographicException。
    /// </summary>
    public static X509Certificate2 CreatePersisted(string commonName = "VScan")
    {
        using X509Certificate2 ephemeral = Create(commonName);
        byte[] pfx = ephemeral.Export(X509ContentType.Pkcs12, "vscan");
        return X509CertificateLoader.LoadPkcs12(pfx, "vscan", X509KeyStorageFlags.UserKeySet);
    }

    /// <summary>证书 DER 的 SHA-256，十六进制大写。手机端配对时保存该值。</summary>
    public static string Fingerprint(X509Certificate2 certificate)
        => Convert.ToHexString(SHA256.HashData(certificate.RawData));
}
