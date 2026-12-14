using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using VScan.Server;

namespace VScan.Desktop.Services;

/// <summary>
/// PC 端 TLS 证书持久化：首次启动生成 ECDSA P-256 自签证书，把 PFX 用 DPAPI
/// （CurrentUser）保护后保存到 %LOCALAPPDATA%\VScan\tls.pfx；以后复用同一证书，
/// 指纹保持稳定，手机端配对二维码/发现信息中的 fp 才能继续信任。
/// </summary>
/// <remarks>
/// Windows 的 SChannel 不支持 ephemeral 私钥，因此加载 PFX 时必须使用 UserKeySet
/// 让私钥进入当前用户的密钥容器。某些受限环境（例如禁止访问用户密钥容器的沙箱）
/// 会在这里抛出 CryptographicException；调用方应回退到明文并在 UI 中明确警告。
/// </remarks>
public sealed class DesktopTlsCertificateStore
{
    private const string PfxPassword = "vscan-tls";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("VScan.TlsCertificate.v1");

    private readonly string _path;
    private readonly object _gate = new();

    public DesktopTlsCertificateStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VScan",
            "tls.pfx");
    }

    public string FilePath => _path;

    public X509Certificate2 LoadOrCreate()
    {
        lock (_gate)
        {
            byte[] pfx = ReadOrCreatePfx();
            X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(
                pfx,
                PfxPassword,
                X509KeyStorageFlags.UserKeySet);

            if (!certificate.HasPrivateKey)
            {
                certificate.Dispose();
                throw new CryptographicException("TLS 证书缺少私钥");
            }

            return certificate;
        }
    }

    private byte[] ReadOrCreatePfx()
    {
        if (File.Exists(_path))
        {
            byte[] protectedBytes = File.ReadAllBytes(_path);
            return ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
        }

        using X509Certificate2 ephemeral = SelfSignedCertificate.Create();
        byte[] pfx = ephemeral.Export(X509ContentType.Pkcs12, PfxPassword);
        byte[] protectedPfx = ProtectedData.Protect(pfx, Entropy, DataProtectionScope.CurrentUser);

        string? directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temp = _path + ".tmp";
        try
        {
            File.WriteAllBytes(temp, protectedPfx);
            File.Move(temp, _path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (Exception)
            {
                // 清理失败不掩盖原始异常。
            }

            throw;
        }

        return pfx;
    }
}
