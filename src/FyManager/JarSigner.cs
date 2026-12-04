using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace FyManager;

// APK 签名入口：统一走 apksigner（uber-apk-signer），v1+v2+v3 由 apksig 生成。
// v2/v3 摘要块规范非常严格（整条流连续 1 MiB 分块 + EOCD 偏移改写），自写实现装不上，
// 因此这里不再保留自写签名器：找不到 apksigner 时明确报错，而不是产生不可安装的包。
public static class JarSigner
{
    const string ManifestName = "META-INF/MANIFEST.MF";
    const string SfName = "META-INF/CERT.SF";
    const string RsaName = "META-INF/CERT.RSA";

    public sealed class SignResult
    {
        public string OutputPath;
        public string KeyPath;
        public string Thumbprint;
        public int EntryCount;
    }

    // 供 UI 显示当前签名器状态
    public static string SignerDescription =>
        ApkSignerCli.Ready
            ? "apksigner: " + ApkSignerCli.Jar
            : "apksigner 未就绪（需要 JDK/JRE + tools\\uber-apk-signer.jar）";

    public static SignResult SignApk(string apkPath, string outPath)
    {
        if (!File.Exists(apkPath)) throw new Exception("APK 不存在: " + apkPath);

        if (!ApkSignerCli.Ready)
            throw new Exception("未找到 uber-apk-signer.jar 或 java.exe，无法生成可安装签名。\r\n" +
                                "请安装 JDK/JRE，并把 uber-apk-signer.jar 放到程序目录的 tools 文件夹。");

        var external = ApkSignerCli.Sign(apkPath, outPath, _ => { });
        return new SignResult
        {
            OutputPath = external.OutputPath,
            KeyPath = ApkSignerCli.Jar,
            Thumbprint = external.Thumbprint,
            EntryCount = 0
        };
    }

    static bool IsSignatureFile(string name)
    {
        if (name.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase))
        {
            string f = name["META-INF/".Length..];
            if (f.Contains('/')) return false;
            string upper = f.ToUpperInvariant();
            if (upper == "MANIFEST.MF") return true;
            if (upper.EndsWith(".SF") || upper.EndsWith(".RSA") || upper.EndsWith(".DSA") || upper.EndsWith(".EC"))
                return true;
            if (upper.StartsWith("SIG-")) return true;
        }
        return false;
    }

    static byte[] ReadAll(Stream s)
    {
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    // ---------------- 校验 ----------------

    // 完整校验：有 apksigner 用它（可验 v1/v2/v3），否则只做 v1 校验并说明限制
    public static string VerifyApk(string apkPath)
    {
        if (ApkSignerCli.Ready)
            return "apksigner 校验:\r\n" + ApkSignerCli.Verify(apkPath);

        string v1;
        try { v1 = VerifyV1(apkPath); }
        catch (Exception ex) { v1 = "v1 校验: " + ex.Message; }

        return v1 + "\r\nv2/v3 校验: 需要 apksigner（JDK/JRE + tools\\uber-apk-signer.jar），当前未就绪";
    }

    public static string VerifyV1(string apkPath)
    {
        using var fs = File.OpenRead(apkPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        var manifestEntry = zip.GetEntry(ManifestName);
        if (manifestEntry == null) throw new Exception("缺少 " + ManifestName + "，不是 v1 签名的 APK");
        byte[] manifestBytes;
        using (var s = manifestEntry.Open()) manifestBytes = ReadAll(s);

        var expected = ParseManifestDigests(manifestBytes);
        int ok = 0, bad = 0;
        foreach (var e in zip.Entries)
        {
            if (e.FullName.EndsWith("/") || IsSignatureFile(e.FullName)) continue;
            if (!expected.TryGetValue(e.FullName, out string want))
            {
                bad++;
                continue;
            }
            using var s = e.Open();
            string got = Convert.ToBase64String(SHA256.HashData(ReadAll(s)));
            if (string.Equals(want, got, StringComparison.Ordinal)) ok++;
            else bad++;
        }

        var sfEntry = zip.GetEntry(SfName);
        bool sfOk = false;
        if (sfEntry != null)
        {
            using var s = sfEntry.Open();
            string sfText = Encoding.UTF8.GetString(ReadAll(s));
            string want = Convert.ToBase64String(SHA256.HashData(manifestBytes));
            sfOk = sfText.Contains("SHA-256-Digest-Manifest: " + want);
        }
        bool rsaOk = zip.GetEntry(RsaName) != null;

        string certInfo = "";
        try
        {
            var cert = ReadCertFromPkcs7(zip);
            if (cert != null) certInfo = "    证书: " + cert.Subject + "    指纹: " + cert.Thumbprint;
        }
        catch { }

        return string.Format("v1 校验: 条目 {0} 通过 / {1} 失败    CERT.SF {2}    CERT.RSA {3}{4}",
            ok, bad, sfOk ? "摘要匹配" : "缺失或摘要不符", rsaOk ? "存在" : "缺失", certInfo);
    }

    static Dictionary<string, string> ParseManifestDigests(byte[] manifestBytes)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string text = Encoding.UTF8.GetString(manifestBytes);
        foreach (string section in text.Split(new[] { "\r\n\r\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            string name = null, digest = null;
            foreach (string rawLine in section.Split(new[] { "\r\n" }, StringSplitOptions.None))
            {
                string line = rawLine;
                if (line.Length == 0 || char.IsWhiteSpace(line[0])) continue;   // 忽略续行
                int idx = line.IndexOf(": ", StringComparison.Ordinal);
                if (idx < 0) continue;
                string key = line[..idx];
                string value = line[(idx + 2)..];
                if (key == "Name") name = value;
                else if (key == "SHA-256-Digest") digest = value;
            }
            if (name != null && digest != null) result[name] = digest;
        }
        return result;
    }

    // 从 CERT.RSA 里取出证书：遍历 DER 中的 SEQUENCE，按 X.509 试解析，取第一张成功解析的证书
    static X509Certificate2 ReadCertFromPkcs7(ZipArchive zip)
    {
        var entry = zip.GetEntry(RsaName);
        if (entry == null) return null;
        byte[] data;
        using (var s = entry.Open()) data = ReadAll(s);
        return FindFirstCertificate(data);
    }

    static X509Certificate2 FindFirstCertificate(byte[] pkcs7)
    {
        for (int i = 0; i < pkcs7.Length - 4; i++)
        {
            if (pkcs7[i] != 0x30) continue;
            int len = DerLength(pkcs7, i + 1, out int headerLen);
            if (len <= 0 || i + headerLen + len > pkcs7.Length) continue;
            byte[] candidate = pkcs7.AsSpan(i, headerLen + len).ToArray();
            try
            {
                var cert = new X509Certificate2(candidate);
                if (cert.Subject.Length > 0) return cert;
            }
            catch { }
        }
        return null;
    }

    // 解析 DER 长度字段；pos 指向首字节（长度首字节）
    static int DerLength(byte[] data, int pos, out int headerLen)
    {
        headerLen = 2;
        if (pos >= data.Length) return -1;
        byte b = data[pos];
        if (b < 0x80) return b;
        int n = b & 0x7F;
        if (n == 0 || n > 4 || pos + n >= data.Length) return -1;
        int len = 0;
        for (int i = 0; i < n; i++) len = (len << 8) | data[pos + 1 + i];
        headerLen = 2 + n;
        return len;
    }
}
