using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace FyManager;

// APK Signature Scheme v2 / v3（APK Signing Block）实现，供 Android 11+ 安装校验使用。
// v1 由 JarSigner 生成；这里负责计算分块内容摘要、写入签名块，并在校验时复核摘要与签名。
public static class ApkSigningBlock
{
    const uint V2Id = 0x7109871a;
    const uint V3Id = 0xf05368c0;
    const uint RsaPkcs1Sha256 = 0x0103;
    const int ChunkSize = 1024 * 1024;
    const int V3MinSdk = 28;
    const int V3MaxSdk = int.MaxValue;

    static readonly byte[] Magic = Encoding.ASCII.GetBytes("APK Sig Block 42");

    public sealed class SignInfo
    {
        public long BlockOffset;
        public int BlockSize;
        public int EntryCount;
    }

    public struct ZipSections
    {
        public long CdStart;
        public long CdSize;
        public long EocdOffset;
        public long EocdSize;
    }

    // 在 ZIP 中央目录前插入签名块，并修正 EOCD 的中央目录偏移
    public static byte[] AddV2V3(byte[] zip, IReadOnlyList<byte[]> entryContents, X509Certificate2 cert, RSA rsa, out SignInfo info)
    {
        var z = FindSections(zip);
        byte[] digest = ComputeDigest(zip, z, entryContents);
        byte[] certDer = cert.RawData;
        using var pubRsa = cert.GetRSAPublicKey() ?? throw new Exception("证书缺少 RSA 公钥");
        byte[] pub = pubRsa.ExportSubjectPublicKeyInfo();

        // 只写 v2：Android 7+ 一律校验 v2，v3 是可选的密钥轮换方案。
        // 手写 v3 的 signer 记录容易被 apksigner 判 malformed，宁可不写也不要写坏。
        var pairs = new List<(uint Id, byte[] Value)>
        {
            (V2Id, BuildBlockValue(digest, certDer, pub, rsa, v3: false))
        };
        pairs.Sort((a, b) => a.Id.CompareTo(b.Id));

        using var blockMs = new MemoryStream();
        long pairsLen = 0;
        foreach (var p in pairs) pairsLen += 8 + 4 + p.Value.Length;
        long size = pairsLen + 8 + 16;                 // 尾部 size + magic
        WriteU64(blockMs, (ulong)size);
        foreach (var (id, value) in pairs)
        {
            WriteU64(blockMs, (ulong)(4 + value.Length));
            WriteU32(blockMs, id);
            blockMs.Write(value);
        }
        WriteU64(blockMs, (ulong)size);
        blockMs.Write(Magic);
        byte[] block = blockMs.ToArray();

        long newCdOffset = z.CdStart + block.Length;
        if (newCdOffset > uint.MaxValue) throw new Exception("APK 过大，超出 ZIP 32 位偏移上限");

        byte[] output = new byte[zip.Length + block.Length];
        Buffer.BlockCopy(zip, 0, output, 0, (int)z.CdStart);
        Buffer.BlockCopy(block, 0, output, (int)z.CdStart, block.Length);
        Buffer.BlockCopy(zip, (int)z.CdStart, output, (int)newCdOffset, zip.Length - (int)z.CdStart);
        long eocd = z.EocdOffset + block.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan((int)eocd + 16), (uint)newCdOffset);

        info = new SignInfo { BlockOffset = z.CdStart, BlockSize = block.Length, EntryCount = entryContents.Count };
        return output;
    }

    // ---------------- 签名块 ----------------

    // apksig 的每个“序列”都是双层长度前缀：外层是字段长度，内层是序列长度。
    // 少写一层 apksigner 会报 Malformed record。
    static byte[] LpBytes(byte[] data)
    {
        using var ms = new MemoryStream();
        WriteLp(ms, data);
        return ms.ToArray();
    }

    static byte[] BuildBlockValue(byte[] digest, byte[] certDer, byte[] pub, RSA rsa, bool v3)
    {
        using var signedData = new MemoryStream();

        using (var digests = new MemoryStream())
        {
            WriteU32(digests, RsaPkcs1Sha256);
            WriteLp(digests, digest);
            WriteLp(signedData, LpBytes(digests.ToArray()));
        }

        using (var certs = new MemoryStream())
        {
            // 证书序列里直接放 DER 字节（DER 自带长度），不要再加一层长度前缀
            certs.Write(certDer, 0, certDer.Length);
            WriteLp(signedData, LpBytes(certs.ToArray()));
        }

        if (v3)
        {
            WriteU32(signedData, V3MinSdk);
            WriteU32(signedData, V3MaxSdk);
        }
        // 附加属性：与 apksig 输出保持一致（verity padding 属性 + 尾部 0）
        // 结构 = 外层长度12 / 内层长度8 / 属性ID 0xbef0ef0d / 值3 / 结尾0
        WriteU32(signedData, 12);
        WriteU32(signedData, 8);
        WriteU32(signedData, 0xbef0ef0d);
        WriteU32(signedData, 3);
        WriteU32(signedData, 0);

        byte[] sd = signedData.ToArray();
        byte[] signature = rsa.SignData(sd, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        using var sigs = new MemoryStream();
        WriteU32(sigs, RsaPkcs1Sha256);
        WriteLp(sigs, signature);

        using var signer = new MemoryStream();
        WriteLp(signer, sd);
        if (v3)
        {
            // v3 的 signer 块在 signed data 之外还要再写一份 min/max SDK
            WriteU32(signer, V3MinSdk);
            WriteU32(signer, V3MaxSdk);
        }
        WriteLp(signer, LpBytes(sigs.ToArray()));
        WriteLp(signer, pub);

        using var signers = new MemoryStream();
        WriteLp(signers, signer.ToArray());

        using var value = new MemoryStream();
        WriteLp(value, signers.ToArray());
        return value.ToArray();
    }

    // ---------------- 摘要 ----------------

    // 三个分区分块摘要：条目内容 / 中央目录 / EOCD，再合并为一个摘要
    static byte[] ComputeDigest(byte[] zip, ZipSections z, IReadOnlyList<byte[]> entryContents)
    {
        using var entryDigests = new MemoryStream();
        foreach (byte[] data in entryContents)
        {
            byte[] d = ChunkedDigest(data);
            entryDigests.Write(d, 0, d.Length);
        }
        byte[] s1 = ChunkedDigest(entryDigests.ToArray());
        byte[] s2 = ChunkedDigest(zip.AsSpan((int)z.CdStart, (int)z.CdSize).ToArray());

        // EOCD 摘要要排除「中央目录偏移」字段本身（不是置零，而是把这 4 字节去掉）
        byte[] eocd = zip.AsSpan((int)z.EocdOffset, (int)z.EocdSize).ToArray();
        byte[] eocdForDigest = eocd.Length >= 20
            ? Concat(new[] { eocd.AsSpan(0, 16).ToArray(), eocd.AsSpan(20).ToArray() })
            : eocd;
        byte[] s3 = ChunkedDigest(eocdForDigest);
        return ChunkedDigest(Concat(new[] { s1, s2, s3 }));
    }

    // 分块摘要：每块 SHA-256(0xa5 || 块长 || 数据)，再 SHA-256(0x5a || 汇总长 || 各块摘要)
    static byte[] ChunkedDigest(byte[] data)
    {
        using var chunks = new MemoryStream();
        int pos = 0;
        while (pos < data.Length)
        {
            int n = Math.Min(ChunkSize, data.Length - pos);
            byte[] buf = new byte[5 + n];
            buf[0] = 0xa5;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(1), (uint)n);
            Buffer.BlockCopy(data, pos, buf, 5, n);
            byte[] h = SHA256.HashData(buf);
            chunks.Write(h, 0, h.Length);
            pos += n;
        }
        return WrapDigest(chunks.ToArray());
    }

    static byte[] ChunkedDigest(Stream input)
    {
        using var chunks = new MemoryStream();
        byte[] buf = new byte[ChunkSize];
        while (true)
        {
            int total = 0;
            while (total < buf.Length)
            {
                int n = input.Read(buf, total, buf.Length - total);
                if (n <= 0) break;
                total += n;
            }
            if (total == 0) break;
            byte[] chunk = new byte[5 + total];
            chunk[0] = 0xa5;
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(1), (uint)total);
            Buffer.BlockCopy(buf, 0, chunk, 5, total);
            byte[] h = SHA256.HashData(chunk);
            chunks.Write(h, 0, h.Length);
            if (total < buf.Length) break;
        }
        return WrapDigest(chunks.ToArray());
    }

    static byte[] WrapDigest(byte[] chunkDigests)
    {
        byte[] final = new byte[5 + chunkDigests.Length];
        final[0] = 0x5a;
        BinaryPrimitives.WriteUInt32LittleEndian(final.AsSpan(1), (uint)chunkDigests.Length);
        Buffer.BlockCopy(chunkDigests, 0, final, 5, chunkDigests.Length);
        return SHA256.HashData(final);
    }

    // ---------------- 校验 ----------------

    public static string Verify(string apkPath)
    {
        byte[] apk = File.ReadAllBytes(apkPath);
        var z = FindSections(apk);

        if (z.CdStart < 32 || !apk.AsSpan((int)z.CdStart - 16, 16).SequenceEqual(Magic))
            return "v2/v3 校验: 未找到 APK Signing Block（仅有 v1 签名）";

        long size2 = (long)ReadU64(apk, (int)z.CdStart - 24);
        long blockStart = z.CdStart - size2 - 8;
        if (blockStart < 0) return "v2/v3 校验: 签名块长度异常";

        var values = new Dictionary<uint, byte[]>();
        long pos = blockStart + 8;
        long pairsEnd = z.CdStart - 24;
        while (pos + 12 <= pairsEnd)
        {
            long len = (long)ReadU64(apk, (int)pos);
            if (len < 4 || pos + 8 + len > pairsEnd) return "v2/v3 校验: 签名块结构损坏";
            uint id = ReadU32(apk, (int)pos + 8);
            values[id] = apk.AsSpan((int)pos + 12, (int)(len - 4)).ToArray();
            pos += 8 + len;
        }
        if (pos != pairsEnd) return "v2/v3 校验: 签名块结构损坏";

        // EOCD 的中央目录偏移替换为签名块起点，再计算摘要
        byte[] eocd = apk.AsSpan((int)z.EocdOffset, (int)z.EocdSize).ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(eocd.AsSpan(16), (uint)blockStart);

        var entryDigests = new List<byte[]>();
        using (var ms = new MemoryStream(apk, false))
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Read, true))
        {
            foreach (var e in zip.Entries)
            {
                using var s = e.Open();
                entryDigests.Add(ChunkedDigest(s));
            }
        }

        byte[] s1 = ChunkedDigest(Concat(entryDigests));
        byte[] s2 = ChunkedDigest(apk.AsSpan((int)z.CdStart, (int)z.CdSize).ToArray());
        byte[] s3 = ChunkedDigest(eocd);
        byte[] expected = ChunkedDigest(Concat(new[] { s1, s2, s3 }));

        var parts = new List<string>();
        parts.Add(values.TryGetValue(V2Id, out byte[] v2) ? CheckBlock(v2, expected, false) : "v2 缺失");
        parts.Add(values.TryGetValue(V3Id, out byte[] v3) ? CheckBlock(v3, expected, true) : "v3 缺失");
        return "v2/v3 校验: " + string.Join("    ", parts);
    }

    static string CheckBlock(byte[] value, byte[] expectedDigest, bool v3)
    {
        string tag = v3 ? "v3" : "v2";
        try
        {
            int p = 0;
            int end = p + ReadU32At(value, ref p);
            int count = 0;
            string detail = "";
            while (p < end)
            {
                byte[] signer = ReadLp(value, ref p);
                detail = CheckSigner(signer, expectedDigest, v3);
                count++;
            }
            return $"{tag} 签名者 {count}: {detail}";
        }
        catch (Exception ex)
        {
            return $"{tag} 解析失败: {ex.Message}";
        }
    }

    static string CheckSigner(byte[] signer, byte[] expectedDigest, bool v3)
    {
        int p = 0;
        byte[] signedData = ReadLp(signer, ref p);
        if (v3)
        {
            ReadU32At(signer, ref p);
            ReadU32At(signer, ref p);
        }
        byte[] sigs = FirstLp(ReadLp(signer, ref p));
        byte[] pub = ReadLp(signer, ref p);

        int q = 0;
        byte[] digests = FirstLp(ReadLp(signedData, ref q));
        byte[] certs = FirstLp(ReadLp(signedData, ref q));
        int minSdk = 0, maxSdk = 0;
        if (v3)
        {
            minSdk = ReadU32At(signedData, ref q);
            maxSdk = ReadU32At(signedData, ref q);
        }

        using var cert = new X509Certificate2(certs);

        bool digestOk = false;
        int dp = 0;
        while (dp < digests.Length)
        {
            uint alg = (uint)ReadU32At(digests, ref dp);
            byte[] d = ReadLp(digests, ref dp);
            if (alg == RsaPkcs1Sha256) digestOk = d.AsSpan().SequenceEqual(expectedDigest);
        }

        int sp = 0;
        uint sigAlg = (uint)ReadU32At(sigs, ref sp);
        byte[] signature = ReadLp(sigs, ref sp);

        using var rsa = cert.GetRSAPublicKey();
        bool sigOk = rsa != null && sigAlg == RsaPkcs1Sha256 &&
                     rsa.VerifyData(signedData, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        bool keyOk = rsa != null && pub.AsSpan().SequenceEqual(rsa.ExportSubjectPublicKeyInfo());

        string suffix = v3 ? $" (minSdk {minSdk} / maxSdk {maxSdk})" : "";
        return $"摘要{(digestOk ? "匹配" : "不符")}，签名{(sigOk ? "有效" : "无效")}，公钥{(keyOk ? "一致" : "不一致")}{suffix}";
    }

    // ---------------- ZIP 结构 ----------------

    public static ZipSections FindSections(byte[] zip)
    {
        int min = Math.Max(0, zip.Length - 22 - 65535);
        for (int i = zip.Length - 22; i >= min; i--)
        {
            if (ReadU32(zip, i) != 0x06054b50u) continue;
            ushort comment = ReadU16(zip, i + 20);
            if (i + 22 + comment > zip.Length) continue;
            uint cdSize = ReadU32(zip, i + 12);
            uint cdOffset = ReadU32(zip, i + 16);
            if (cdSize == 0xFFFFFFFF || cdOffset == 0xFFFFFFFF)
                throw new Exception("暂不支持 ZIP64 APK");
            if (cdOffset > zip.Length) continue;
            return new ZipSections { CdStart = cdOffset, CdSize = cdSize, EocdOffset = i, EocdSize = 22 + comment };
        }
        throw new Exception("无法定位中央目录（EOCD 缺失或损坏）");
    }

    // ---------------- 编码工具 ----------------

    static void WriteU32(Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        s.Write(b);
    }

    static void WriteU64(Stream s, ulong v)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(b, v);
        s.Write(b);
    }

    static void WriteLp(Stream s, byte[] data)
    {
        WriteU32(s, (uint)data.Length);
        s.Write(data, 0, data.Length);
    }

    static byte[] ReadLp(byte[] data, ref int pos)
    {
        int len = ReadU32At(data, ref pos);
        if (len < 0 || pos + len > data.Length) throw new Exception("长度字段越界");
        byte[] value = data.AsSpan(pos, len).ToArray();
        pos += len;
        return value;
    }

    static byte[] FirstLp(byte[] data)
    {
        int pos = 0;
        return ReadLp(data, ref pos);
    }

    static int ReadU32At(byte[] data, ref int pos)
    {
        if (pos + 4 > data.Length) throw new Exception("数据截断");
        int v = (int)ReadU32(data, pos);
        pos += 4;
        return v;
    }

    static uint ReadU32(byte[] data, int pos) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));

    static ushort ReadU16(byte[] data, int pos) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2));

    static ulong ReadU64(byte[] data, int pos) =>
        BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(pos, 8));

    static byte[] Concat(IEnumerable<byte[]> parts)
    {
        using var ms = new MemoryStream();
        foreach (byte[] p in parts) ms.Write(p, 0, p.Length);
        return ms.ToArray();
    }
}
