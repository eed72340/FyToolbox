# FY 工具箱 / FY Toolkit

Windows 桌面文件管理器 + APK 逆向工坊，单文件分发，.NET 8 WinForms 实现。

## 下载

预编译包（单文件 exe + tools）见 [Releases](https://github.com/eed72340/FyToolbox/releases)。

> **命名与归属声明**：本项目为独立实现，与「MT管理器」（包名 `bin.mt.plus`）及其开发者无任何从属、授权或兼容关系。仓库内不含任何第三方应用的 APK、反编译产物、资源文件或商标素材；功能设计仅参考公开可见的文件管理器通用交互。

## 功能

**文件管理**
- 目录树 + 双窗格操作（复制/移动/同步/交换）
- 新建、重命名、删除（回收站）、批量重命名、属性与哈希（MD5/SHA1/SHA256/SHA512/CRC32）
- 递归搜索（名称/正则/时间/大小）、当前目录过滤、书签与最近访问
- 文本编辑器（编码识别、CRLF/LF、正则替换）与 Hex 编辑器（改写/插入/删除/保存）
- Hex 对比器：逐字节 diff、差异块导航、同步滚动、导出报告

**压缩包**
- 多格式浏览与解压（ZIP/TAR/GZ/BZ2/XZ/ZSTD/7z/RAR/ARJ/ACE 等，基于 SharpCompress）
- 创建压缩包、ZIP/APK 增量编辑（事务式重写，保留未修改条目）
- 条目 CRC 校验、Zip-Slip 路径校验

**APK 工坊**
- APK 结构树、条目增删改、重打包（CRC32/deflate/对齐）
- v1 + v2/v3 签名与签名信息查看、zipalign 校验
- AXML / ARSC 浏览与编辑，DEX 结构解析、类/方法/字段/字符串索引
- 「代码搜索」：跨类/方法/字段/字符串/类型的名称层检索 + Dalvik 指令层 `const-string`/引用反查
- Smali 工程构建、DEX 合并与拆分、APK 转 EXE（自解压封装）

**扩展**
- 插件系统（`IFyPlugin` 契约，DLL 扫描/加载/重载）
- 自定义图标、自定义字典（无数量上限）
- 网络存储（WebDAV / FTP）、ADB 设备桥、内置终端（ConPTY）

## 构建

需要 .NET 8 SDK（Windows x64）。

```powershell
dotnet build FYManager.sln -c Release
dotnet publish src/FyManager/FyManager.csproj -c Release -r win-x64 -p:EnableCompressionInSingleFile=true
```

产物：`src/FyManager/bin/Release/net8.0-windows/win-x64/FyManager.exe`（发布模式下为单文件自包含 exe）。

## 运行

```powershell
FyManager.exe                 # 从桌面开始
FyManager.exe D:\some\dir     # 指定起始目录
FyManager.exe D:\a\file.zip   # 直接打开文件
```

本地数据目录：`%LOCALAPPDATA%\FYManager`（字典、图标）与 `%APPDATA%\FYManager`（插件、签名密钥、设备设置）。

## 目录结构

```
FY工具箱/
├─ FYManager.sln
├─ src/FyManager/          # 37 个源文件，WinForms 单项目
│  ├─ MainForm.cs          # 主窗体
│  ├─ DualPaneForm.cs      # 双窗格
│  ├─ ApkStudioForm.cs     # APK 工坊
│  ├─ DexToolForm.cs       # DEX 工具 / 代码搜索
│  ├─ ArscEditorForm.cs    # ARSC 编辑
│  ├─ ArchiveUtil.cs       # 压缩包引擎封装
│  ├─ Decompiler.cs        # .NET/PE/ELF/DEX/class 反编译与反汇编
│  └─ ...
├─ LICENSE
├─ SECURITY.md
└─ .gitignore
```

## 安全与合规边界

- **不提供**授权校验绕过、破解注册、去除 DRM、去除 APK 签名校验、Hook 注入等能力，代码中不存在相关实现。
- **不包含**任何针对第三方商业应用的专有加密容器解包逻辑，也不含其反编译代码、资源或商标素材。
- 删除文件默认送**回收站**并二次确认，避免误删不可恢复。
- 所有 APK 编辑/签名能力面向**自有应用与已获授权的应用**；用于修改他人应用前请自行确认授权与当地法律。
- 程序不做任何遥测与上报，不访问除「按需下载 apktool / 提示 platform-tools 下载页」以外的外部地址。
- 详见 [SECURITY.md](SECURITY.md)。

## 依赖

| 依赖 | 版本 | 许可证 |
| --- | --- | --- |
| SharpCompress | 0.50.8 | MIT |
| .NET 8 / WinForms | — | MIT |

可选外部工具（运行期按需）：Apktool（Apache-2.0）、Android platform-tools（ADB）、Java 运行时。

## 许可证

MIT，见 [LICENSE](LICENSE)。
