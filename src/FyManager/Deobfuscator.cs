using System.Text;

namespace FyManager;

public static class Deobfuscator
{
    public static string DexInfo(byte[] dex)
    {
        if (dex.Length < 4) return "文件太短";
        string magic = Encoding.ASCII.GetString(dex, 0, 4);
        if (magic != "dex\n")
            return "非 DEX 格式 (magic=" + magic.Replace("\n", "\\n") + ")";

        int version = BitConverter.ToInt32(dex, 4);
        int headerSize = BitConverter.ToInt32(dex, 32);
        int endianByte = BitConverter.ToInt32(dex, 36);
        string endian = (endianByte == 0x12345678) ? "小端" : "大端";

        var sb = new StringBuilder();
        sb.AppendLine("magic: dex");
        sb.AppendLine($"版本: 0x{version:X}");
        sb.AppendLine($"头大小: {headerSize}");
        sb.AppendLine($"字节序: {endian}");
        return sb.ToString();
    }

    public static string SoInfo(byte[] elf)
    {
        if (elf.Length < 4 || elf[0] != 0x7F)
            return "非 ELF 格式（首字节非 0x7F）";
        int classType = elf[4];
        int endianness = elf[5];
        int version = elf[6];
        int machine = BitConverter.ToInt16(elf, 18);

        string arch = machine switch
        {
            0x03 => "x86",
            0x08 => "MIPS",
            0x28 => "PowerPC",
            0x3E => "x86-64",
            0xB7 => "ARM",
            0xB8 => "AARCH64",
            _ => $"未知 (0x{machine:X})"
        };

        string text = ExtractAscii(elf);
        var exportStrings = text.Split('\n')
            .Where(s => s.StartsWith("Java_") || s.Contains("JNI_OnLoad") ||
                        s.Contains("fymanager") || s.Contains("fy_"))
            .Take(50).ToList();

        var sb = new StringBuilder();
        string bitness = (classType == 2) ? "64位" : "32位";
        string endiannessStr = (endianness == 1) ? "小端" : "大端";
        sb.AppendLine($"ELF: {bitness} {endiannessStr}, ABI v{version}");
        sb.AppendLine($"架构: {arch}");
        if (exportStrings.Count > 0)
        {
            sb.AppendLine("相关符号:");
            sb.AppendLine(string.Join("\n", exportStrings));
        }
        return sb.ToString();
    }

    static string ExtractAscii(byte[] data)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < data.Length)
        {
            int start = i;
            while (i < data.Length && data[i] >= 0x20 && data[i] < 0x7F) i++;
            if (i - start >= 4)
                sb.Append(Encoding.ASCII.GetString(data, start, i - start)).Append('\n');
        }
        return sb.ToString();
    }
}
