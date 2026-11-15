using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

namespace FyManager
{
    /// <summary>反编译 / 反汇编二进制文件：.NET 程序集、原生 PE、ELF、DEX、Java class。</summary>
    public static class Decompiler
    {
        // ---------------- 入口 ----------------

        public static string Analyze(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            var sb = new StringBuilder();
            sb.AppendLine("[反编译 / 反汇编] " + path);
            sb.AppendLine("文件大小: " + (data.Length / 1024.0 / 1024.0).ToString("F2") + " MB    SHA256: " + FileUtil.Sha256Hex(path));
            sb.AppendLine();

            if (data.Length > 2 && data[0] == (byte)'M' && data[1] == (byte)'Z')
                return Pe(sb, data);
            if (data.Length > 4 && data[0] == 0x7F && data[1] == (byte)'E' && data[2] == (byte)'L' && data[3] == (byte)'F')
                return Elf(sb, data);
            if (data.Length > 8 && data[0] == (byte)'d' && data[1] == (byte)'e' && data[2] == (byte)'x' && data[3] == (byte)'\n')
            {
                sb.AppendLine("=== DEX 字节码 ===");
                sb.AppendLine(Deobfuscator.DexInfo(data));
                return sb.ToString();
            }
            if (data.Length > 4 && data[0] == 0xCA && data[1] == 0xFE && data[2] == 0xBA && data[3] == 0xBE)
            {
                Java(sb, data);
                return sb.ToString();
            }
            if (data.Length > 4 && data[0] == (byte)'P' && data[1] == (byte)'K' && data[2] == 3 && data[3] == 4)
            {
                sb.AppendLine("=== ZIP/APK 容器 ===");
                sb.AppendLine("这本身是压缩容器，请在容器内挑选条目再反编译。可反编译的条目:");
                foreach (var e in HexFile.ListApkEntries(path)
                    .Where(e => e.Path.EndsWith(".dex", StringComparison.OrdinalIgnoreCase) ||
                                e.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                                e.Path.EndsWith(".so", StringComparison.OrdinalIgnoreCase) ||
                                e.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    .Take(40))
                    sb.AppendLine("  " + e.Path + "  (" + (e.Size / 1024.0).ToString("F1") + " KB)");
                return sb.ToString();
            }

            sb.AppendLine("=== 未识别的格式：输出可打印字符串（前 200 条）===");
            sb.AppendLine(HexFile.DumpStrings(data, 5, 200));
            return sb.ToString();
        }

        // ---------------- PE / .NET ----------------

        static string Pe(StringBuilder sb, byte[] data)
        {
            using (var pe = new PEReader(System.Collections.Immutable.ImmutableArray.Create(data)))
            {
                if (!pe.HasMetadata && pe.PEHeaders.PEHeader == null)
                {
                    sb.AppendLine("PE 头解析失败：不是有效的 PE 映像。");
                    return sb.ToString();
                }
                var h = pe.PEHeaders;
                var coff = h.CoffHeader;
                var opt = h.PEHeader;

                sb.AppendLine("=== PE 头 ===");
                sb.AppendLine("Machine         : " + coff.Machine);
                sb.AppendLine("Characteristics : " + coff.Characteristics);
                sb.AppendLine("Subsystem       : " + opt.Subsystem + "   DLL: " + opt.DllCharacteristics);
                sb.AppendLine("ImageBase       : 0x" + opt.ImageBase.ToString("X"));
                sb.AppendLine("EntryPoint      : RVA 0x" + opt.AddressOfEntryPoint.ToString("X"));
                sb.AppendLine("SizeOfImage     : 0x" + opt.SizeOfImage.ToString("X"));
                sb.AppendLine();

                sb.AppendLine("=== 节表 ===");
                foreach (var s in h.SectionHeaders)
                {
                    string nm = s.Name ?? "";
                    sb.AppendLine(string.Format("  {0,-10} VA 0x{1:X8}  虚拟 0x{2:X6}  原始 0x{3:X6}  属性 {4}",
                        nm.Length > 10 ? nm.Substring(0, 10) : nm, s.VirtualAddress, s.VirtualSize, s.SizeOfRawData, s.SectionCharacteristics));
                }
                sb.AppendLine();

                Imports(sb, data, h);
                Exports(sb, data, h);

                if (h.CorHeader != null)
                    Managed(sb, pe);
                else
                {
                    sb.AppendLine("=== 原生代码 ===");
                    sb.AppendLine("无 CLR 头 —— 原生 PE。可执行节内容不做反汇编，可点击「十六进制」按 RVA 手工查看，");
                    sb.AppendLine("或用「提取字符串」/「文件信息」进一步分析。");
                }
            }
            return sb.ToString();
        }

        static int Rva2Off(PEHeaders h, int rva)
        {
            foreach (var s in h.SectionHeaders)
            {
                int size = Math.Max(s.VirtualSize, s.SizeOfRawData);
                if (rva >= s.VirtualAddress && rva < s.VirtualAddress + size)
                {
                    int off = s.PointerToRawData + (rva - s.VirtualAddress);
                    return off;
                }
            }
            return -1;
        }

        static string AsciiAt(byte[] d, int off)
        {
            if (off <= 0 || off >= d.Length) return "";
            int end = off;
            while (end < d.Length && d[end] != 0 && end - off < 256) end++;
            return Encoding.ASCII.GetString(d, off, end - off);
        }

        static void Imports(StringBuilder sb, byte[] data, PEHeaders h)
        {
            var dir = h.PEHeader.ImportTableDirectory;
            int off = Rva2Off(h, dir.RelativeVirtualAddress);
            bool pe32Plus = h.PEHeader.Magic == PEMagic.PE32Plus;
            sb.AppendLine("=== 导入表 ===");
            if (off <= 0)
            {
                sb.AppendLine("  (无导入表)");
                sb.AppendLine();
                return;
            }
            int total = 0;
            for (int i = 0; i < 64; i++)
            {
                int d = off + i * 20;
                if (d + 20 > data.Length) break;
                int oft = BitConverter.ToInt32(data, d + 0);
                int nameRva = BitConverter.ToInt32(data, d + 12);
                int ft = BitConverter.ToInt32(data, d + 16);
                if (oft == 0 && nameRva == 0 && ft == 0) break;

                string dll = AsciiAt(data, Rva2Off(h, nameRva));
                sb.AppendLine("  " + dll);
                int thunkRva = oft != 0 ? oft : ft;
                int toff = Rva2Off(h, thunkRva);
                int step = pe32Plus ? 8 : 4;
                int listed = 0;
                for (int k = 0; toff > 0 && k < 4096; k++)
                {
                    int at = toff + k * step;
                    if (at + step > data.Length) break;
                    ulong val = pe32Plus ? BitConverter.ToUInt64(data, at) : BitConverter.ToUInt32(data, at);
                    if (val == 0) break;
                    bool byOrdinal = pe32Plus ? (val >> 63) != 0 : (val >> 31) != 0;
                    if (listed < 40)
                    {
                        if (byOrdinal)
                            sb.AppendLine("      #" + (val & 0xFFFF));
                        else
                        {
                            int hintOff = Rva2Off(h, (int)(val & 0x7FFFFFFF));
                            sb.AppendLine("      " + AsciiAt(data, hintOff + 2));
                        }
                        listed++;
                    }
                    total++;
                }
                if (total > 300) { sb.AppendLine("  ... (导入项过多，已截断)"); break; }
            }
            sb.AppendLine("  合计 " + total + " 个导入函数");
            sb.AppendLine();
        }

        static void Exports(StringBuilder sb, byte[] data, PEHeaders h)
        {
            var dir = h.PEHeader.ExportTableDirectory;
            int off = Rva2Off(h, dir.RelativeVirtualAddress);
            sb.AppendLine("=== 导出表 ===");
            if (off <= 0) { sb.AppendLine("  (无导出表)"); sb.AppendLine(); return; }
            int baseOff = off;
            int nNames = BitConverter.ToInt32(data, baseOff + 24);
            int namesRva = BitConverter.ToInt32(data, baseOff + 32);
            int nOff = Rva2Off(h, namesRva);
            sb.AppendLine("  导出名称: " + nNames);
            for (int i = 0; nOff > 0 && i < nNames && i < 60; i++)
            {
                int nameRva = BitConverter.ToInt32(data, nOff + i * 4);
                sb.AppendLine("    " + AsciiAt(data, Rva2Off(h, nameRva)));
            }
            sb.AppendLine();
        }

        // ---------------- .NET 元数据 + IL ----------------

        static void Managed(StringBuilder sb, PEReader pe)
        {
            var md = pe.GetMetadataReader();
            _stringsSeen = new HashSet<string>();
            sb.AppendLine("=== .NET 程序集 ===");
            var ad = md.GetAssemblyDefinition();
            sb.AppendLine("程序集 : " + md.GetString(ad.Name) + " v" + ad.Version);
            sb.AppendLine("模块   : " + md.GetString(md.GetModuleDefinition().Name));
            foreach (var rh in md.AssemblyReferences)
            {
                var r = md.GetAssemblyReference(rh);
                sb.AppendLine("  引用 " + md.GetString(r.Name) + " " + r.Version);
            }
            sb.AppendLine();

            sb.AppendLine("=== 类型清单 ===");
            int typeCount = 0, methodCount = 0;
            var typeRows = new List<string>();
            var methodRows = new List<(string Type, string Name, int Rva)>();
            foreach (var th in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(th);
                string ns = md.GetString(td.Namespace);
                string name = md.GetString(td.Name);
                var ms = td.GetMethods();
                typeRows.Add("  " + (ns.Length > 0 ? ns + "." : "") + name + "  (" + ms.Count + " 方法)");
                typeCount++;
                foreach (var mh in ms)
                {
                    var m = md.GetMethodDefinition(mh);
                    methodCount++;
                    methodRows.Add((name, md.GetString(m.Name), m.RelativeVirtualAddress));
                }
            }
            foreach (var row in typeRows.Take(80)) sb.AppendLine(row);
            if (typeRows.Count > 80) sb.AppendLine("  ... 共 " + typeCount + " 个类型");
            sb.AppendLine("类型数: " + typeCount + "   方法数: " + methodCount);
            sb.AppendLine();

            sb.AppendLine("=== 方法 IL（前 40 个有方法体的方法）===");
            int shown = 0;
            foreach (var row in methodRows)
            {
                if (shown >= 40) break;
                if (row.Rva <= 0) continue;
                MethodBodyBlock body;
                try { body = pe.GetMethodBody(row.Rva); } catch { continue; }
                byte[] il = body.GetILBytes();
                if (il == null) continue;
                sb.AppendLine("--- " + row.Type + "::" + row.Name + "  (" + il.Length + " 字节 IL, 异常块 " +
                              body.ExceptionRegions.Length + ", 局部变量表 " +
                              (body.LocalSignature.IsNil ? "无" : "有") + ") ---");
                sb.AppendLine(IlText(md, il, 200));
                shown++;
            }
            sb.AppendLine("  已展示 " + shown + " 个方法");
            sb.AppendLine();

            sb.AppendLine("=== 引用到的字符串（ldstr，前 60 条）===");
            foreach (var s in _stringsSeen.Take(60))
                sb.AppendLine("  \"" + s.Replace("\r", "\\r").Replace("\n", "\\n") + "\"");
            sb.AppendLine("  共 " + _stringsSeen.Count + " 条");
        }

        // ---------------- IL 反汇编 ----------------

        static readonly Dictionary<int, (string Name, int Size)> Ops = BuildOps();
        [ThreadStatic] static HashSet<string> _stringsSeen;

        static Dictionary<int, (string, int)> BuildOps()
        {
            var d = new Dictionary<int, (string, int)>();
            string single = "00 nop:0|01 break:0|02 ldarg.0:0|03 ldarg.1:0|04 ldarg.2:0|05 ldarg.3:0|06 ldloc.0:0|07 ldloc.1:0|08 ldloc.2:0|09 ldloc.3:0|0a stloc.0:0|0b stloc.1:0|0c stloc.2:0|0d stloc.3:0|0e ldarg.s:1|0f ldarga.s:1|10 starg.s:1|11 ldloc.s:1|12 ldloca.s:1|13 stloc.s:1|14 ldnull:0|15 ldc.i4.m1:0|16 ldc.i4.0:0|17 ldc.i4.1:0|18 ldc.i4.2:0|19 ldc.i4.3:0|1a ldc.i4.4:0|1b ldc.i4.5:0|1c ldc.i4.6:0|1d ldc.i4.7:0|1e ldc.i4.8:0|1f ldc.i4.s:1|20 ldc.i4:4|21 ldc.i8:8|22 ldc.r4:4|23 ldc.r8:8|25 dup:0|26 pop:0|27 jmp:4|28 call:4|29 calli:4|2a ret:0|2b br.s:1|2c brfalse.s:1|2d brtrue.s:1|2e beq.s:1|2f bge.s:1|30 bgt.s:1|31 ble.s:1|32 blt.s:1|33 bne.un.s:1|34 bge.un.s:1|35 bgt.un.s:1|36 ble.un.s:1|37 blt.un.s:1|38 br:4|39 brfalse:4|3a brtrue:4|3b beq:4|3c bge:4|3d bgt:4|3e ble:4|3f blt:4|40 bne.un:4|41 bge.un:4|42 bgt.un:4|43 ble.un:4|44 blt.un:4|45 switch:4|46 ldind.i1:0|47 ldind.u1:0|48 ldind.i2:0|49 ldind.u2:0|4a ldind.i4:0|4b ldind.u4:0|4c ldind.i8:0|4d ldind.i:0|4e ldind.r4:0|4f ldind.r8:0|50 ldind.ref:0|51 stind.ref:0|52 stind.i1:0|53 stind.i2:0|54 stind.i4:0|55 stind.i8:0|56 stind.r4:0|57 stind.r8:0|58 add:0|59 sub:0|5a mul:0|5b div:0|5c div.un:0|5d rem:0|5e rem.un:0|5f and:0|60 or:0|61 xor:0|62 shl:0|63 shr:0|64 shr.un:0|65 neg:0|66 not:0|67 conv.i1:0|68 conv.i2:0|69 conv.i4:0|6a conv.i8:0|6b conv.r4:0|6c conv.r8:0|6d conv.u4:0|6e conv.u8:0|6f callvirt:4|70 cpobj:4|71 ldobj:4|72 ldstr:4|73 newobj:4|74 castclass:4|75 isinst:4|76 conv.r.un:0|79 unbox:4|7a throw:0|7b ldfld:4|7c ldflda:4|7d stfld:4|7e ldsfld:4|7f ldsflda:4|80 stsfld:4|81 stobj:4|8c box:4|8d newarr:4|8e ldlen:0|8f ldelema:4|90 ldelem.i1:0|91 ldelem.u1:0|92 ldelem.i2:0|93 ldelem.u2:0|94 ldelem.i4:0|95 ldelem.u4:0|96 ldelem.i8:0|97 ldelem.i:0|98 ldelem.r4:0|99 ldelem.r8:0|9a ldelem.ref:0|9b stelem.i:0|9c stelem.i1:0|9d stelem.i2:0|9e stelem.i4:0|9f stelem.i8:0|a0 stelem.r4:0|a1 stelem.r8:0|a2 stelem.ref:0|a3 ldelem.any:4|a4 stelem.any:4|a5 unbox.any:4|c2 refanyval:4|c3 ckfinite:0|c6 mkrefany:4|d0 ldtoken:4|d1 conv.u2:0|d2 conv.u1:0|d3 conv.i:0|d4 conv.ovf.i:0|d5 conv.ovf.u:0|d6 add.ovf:0|d7 add.ovf.un:0|d8 mul.ovf:0|d9 mul.ovf.un:0|da sub.ovf:0|db sub.ovf.un:0|dc endfinally:0|dd leave:4|de leave.s:1|df stind.i:0|e0 conv.u:0";
            string fe = "01 arglist:2|02 ceq:0|03 cgt:0|04 cgt.un:0|05 clt:0|06 clt.un:0|07 ldftn:4|08 ldvirtftn:4|09 ldarg:2|0a ldarga:2|0b starg:2|0c ldloc:2|0d ldloca:2|0e stloc:2|0f localloc:0|11 endfilter:0|12 unaligned.:1|13 volatile.:0|14 tail.:0|15 initobj:4|16 constrained.:4|17 cpblk:0|18 initblk:0|19 no.:1|1a rethrow:0|1c sizeof:4|1d refanytype:0|1e readonly.:0";

            foreach (var part in single.Split('|'))
            {
                var kv = part.Split(' ', 2);
                var nameSize = kv[1].Split(':');
                d[Convert.ToInt32(kv[0], 16)] = (nameSize[0], int.Parse(nameSize[1]));
            }
            foreach (var part in fe.Split('|'))
            {
                var kv = part.Split(' ', 2);
                var nameSize = kv[1].Split(':');
                d[0xFE00 | Convert.ToInt32(kv[0], 16)] = ("fe." + nameSize[0], int.Parse(nameSize[1]));
            }
            return d;
        }

        static string IlText(MetadataReader md, byte[] il, int maxLines)
        {
            var sb = new StringBuilder();
            int i = 0, lines = 0;
            while (i < il.Length && lines < maxLines)
            {
                int at = i;
                int op = il[i++];
                int key = op;
                if (op == 0xFE && i < il.Length) key = 0xFE00 | il[i++];
                if (!Ops.TryGetValue(key, out var info)) { sb.AppendLine("  IL_" + at.ToString("X4") + "  <0x" + key.ToString("X2") + ">"); lines++; continue; }

                string operand = "";
                int size = info.Size;
                if (key == 0x45) // switch
                {
                    if (i + 4 <= il.Length)
                    {
                        int n = BitConverter.ToInt32(il, i);
                        size = 4 + n * 4;
                        operand = "(" + n + " 个目标)";
                    }
                }
                else if (size == 1)
                {
                    if (i < il.Length) operand = il[i].ToString();
                }
                else if (size == 2)
                {
                    if (i + 2 <= il.Length) operand = BitConverter.ToUInt16(il, i).ToString();
                }
                else if (size == 4)
                {
                    if (i + 4 <= il.Length)
                    {
                        int v = BitConverter.ToInt32(il, i);
                        operand = "0x" + v.ToString("X8");
                        if (info.Name == "ldstr")
                        {
                            string sv = TokenName(md, v, true);
                            if (sv.Length > 0 && _stringsSeen != null) _stringsSeen.Add(sv);
                            operand += "  " + Quote(sv);
                        }
                        else if (info.Name == "call" || info.Name == "callvirt" || info.Name == "newobj" ||
                                 info.Name == "ldftn" || info.Name == "ldvirtftn" || info.Name == "jmp" ||
                                 info.Name == "ldfld" || info.Name == "stfld" || info.Name == "ldsfld" ||
                                 info.Name == "stsfld" || info.Name == "ldtoken" || info.Name == "box" ||
                                 info.Name == "castclass" || info.Name == "isinst" || info.Name == "newarr")
                            operand += "  " + TokenName(md, v, false);
                        else if (info.Name.StartsWith("br") || info.Name.StartsWith("beq") || info.Name.StartsWith("bge") ||
                                 info.Name.StartsWith("bgt") || info.Name.StartsWith("ble") || info.Name.StartsWith("blt") ||
                                 info.Name.StartsWith("bne") || info.Name == "leave")
                            operand += "  -> IL_" + (i + v).ToString("X4");
                    }
                }
                else if (size == 8)
                {
                    if (i + 8 <= il.Length) operand = "0x" + BitConverter.ToInt64(il, i).ToString("X16");
                }

                sb.AppendLine("  IL_" + at.ToString("X4") + "  " + info.Name.PadRight(12) + " " + operand);
                i += size;
                lines++;
            }
            if (i < il.Length) sb.AppendLine("  ... (IL 已截断, 共 " + il.Length + " 字节)");
            return sb.ToString();
        }

        static string Quote(string s)
        {
            s = s.Replace("\r", "\\r").Replace("\n", "\\n");
            return "\"" + (s.Length > 60 ? s.Substring(0, 60) + "..." : s) + "\"";
        }

        static string TokenName(MetadataReader md, int token, bool isString)
        {
            try
            {
                if (isString)
                {
                    var ush = System.Reflection.Metadata.Ecma335.MetadataTokens.UserStringHandle(token & 0x00FFFFFF);
                    return md.GetUserString(ush);
                }
                var handle = System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(token);
                switch (handle.Kind)
                {
                    case HandleKind.MethodDefinition:
                    {
                        var m = md.GetMethodDefinition((MethodDefinitionHandle)handle);
                        var t = md.GetTypeDefinition(m.GetDeclaringType());
                        return md.GetString(t.Name) + "::" + md.GetString(m.Name);
                    }
                    case HandleKind.MemberReference:
                    {
                        var mr = md.GetMemberReference((MemberReferenceHandle)handle);
                        string parent = "";
                        if (mr.Parent.Kind == HandleKind.TypeReference)
                            parent = md.GetString(md.GetTypeReference((TypeReferenceHandle)mr.Parent).Name);
                        else if (mr.Parent.Kind == HandleKind.TypeDefinition)
                            parent = md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)mr.Parent).Name);
                        return parent + "::" + md.GetString(mr.Name);
                    }
                    case HandleKind.FieldDefinition:
                    {
                        var f = md.GetFieldDefinition((FieldDefinitionHandle)handle);
                        return md.GetString(f.Name);
                    }
                    case HandleKind.TypeReference:
                        return md.GetString(md.GetTypeReference((TypeReferenceHandle)handle).Name);
                    case HandleKind.TypeDefinition:
                        return md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)handle).Name);
                    case HandleKind.MethodSpecification:
                    {
                        var ms = md.GetMethodSpecification((MethodSpecificationHandle)handle);
                        return TokenName(md, System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(ms.Method), false) + "<...>";
                    }
                }
                return "token 0x" + token.ToString("X8");
            }
            catch
            {
                return "token 0x" + token.ToString("X8");
            }
        }

        // ---------------- ELF ----------------

        static string Elf(StringBuilder sb, byte[] d)
        {
            bool is64 = d[4] == 2;
            bool le = d[5] == 1;
            sb.AppendLine("=== ELF 头 ===");
            sb.AppendLine("Class   : " + (is64 ? "ELF64" : "ELF32"));
            sb.AppendLine("Endian  : " + (le ? "little" : "big"));
            int type = le ? BitConverter.ToUInt16(d, 16) : 0;
            int machine = le ? BitConverter.ToUInt16(d, 18) : 0;
            sb.AppendLine("Type    : " + type + "   Machine: " + MachineName(machine));
            if (is64 && d.Length > 0x40)
            {
                ulong entry = BitConverter.ToUInt64(d, 24);
                sb.AppendLine("Entry   : 0x" + entry.ToString("X"));
                int shoff = (int)BitConverter.ToInt64(d, 0x28);
                int shentsize = BitConverter.ToUInt16(d, 0x3A);
                int shnum = BitConverter.ToUInt16(d, 0x3C);
                int shstrndx = BitConverter.ToUInt16(d, 0x3E);
                sb.AppendLine("Sections: " + shnum);
                sb.AppendLine();
                sb.AppendLine("=== 节表 ===");
                string shstr = "";
                if (shstrndx > 0 && shstrndx < shnum && shoff > 0 && shoff + shstrndx * shentsize + 24 <= d.Length)
                {
                    int stOff = (int)BitConverter.ToInt64(d, shoff + shstrndx * shentsize + 24);
                    int stSize = (int)BitConverter.ToInt64(d, shoff + shstrndx * shentsize + 32);
                    if (stOff > 0 && stOff + stSize <= d.Length && stSize > 0)
                        shstr = Encoding.ASCII.GetString(d, stOff, Math.Min(stSize, 64 * 1024));
                }
                for (int i = 0; i < shnum && i < 40; i++)
                {
                    int baseOff = shoff + i * shentsize;
                    if (baseOff + 40 > d.Length) break;
                    int nameOff = BitConverter.ToInt32(d, baseOff);
                    string nm = nameOff >= 0 && nameOff < shstr.Length ? shstr.Substring(nameOff).Split('\0')[0] : "";
                    int sz = (int)BitConverter.ToInt64(d, baseOff + 32);
                    sb.AppendLine("  " + nm.PadRight(18) + " 大小 0x" + sz.ToString("X"));
                }
            }
            else
            {
                sb.AppendLine("仅支持 ELF64 little-endian 的详细解析；ELF32 给出节名略。");
            }
            return sb.ToString();
        }

        static string MachineName(int m)
        {
            switch (m)
            {
                case 3: return "x86";
                case 62: return "x86-64";
                case 40: return "ARM";
                case 183: return "AArch64";
                case 8: return "MIPS";
                default: return "unknown(" + m + ")";
            }
        }

        // ---------------- Java class ----------------

        static void Java(StringBuilder sb, byte[] d)
        {
            sb.AppendLine("=== Java class ===");
            if (d.Length > 8)
            {
                int minor = (d[4] << 8) | d[5];
                int major = (d[6] << 8) | d[7];
                sb.AppendLine("Class 版本: " + major + "." + minor + "  (major 52=Java8, 61=Java17)");
                sb.AppendLine();
                sb.AppendLine("=== 常量池可打印字符串（前 80 条）===");
                sb.AppendLine(HexFile.DumpStrings(d, 4, 80));
            }
        }
    }
}
