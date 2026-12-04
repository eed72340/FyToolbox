# FY 工具箱 / FY Toolkit

Windows 桌面文件管理器 + APK 逆向工坊，单文件分发；另提供 macOS / Linux 命令行版 `fytoolbox`，二者共享同一套压缩包与 APK 处理逻辑。

## 下载

预编译包见 [Releases](https://github.com/eed72340/FyToolbox/releases)：

| 文件 | 平台 |
| --- | --- |
| `FyToolbox-v1.1.0-win-x64.zip` | Windows x64 图形界面（单文件 exe + tools） |
| `FyToolbox-CLI-v1.1.0-linux-x64.tar.gz` | Linux x64 命令行 |
| `FyToolbox-CLI-v1.1.0-linux-arm64.tar.gz` | Linux arm64 命令行 |
| `FyToolbox-CLI-v1.1.0-osx-x64.tar.gz` | macOS Intel 命令行 |
| `FyToolbox-CLI-v1.1.0-osx-arm64.tar.gz` | macOS Apple Silicon 命令行 |

各 CLI 包内置 `tools/`（apktool、uber-apk-signer、smali2dex），解压即可用；运行 APK 解码/签名需要本机安装 Java。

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
- 签名（apksigner 生成 v1+v2+v3）与签名信息查看、zipalign 校验；未安装 Java 时明确报错，不产出不可安装的包
- AXML / ARSC 浏览与编辑，DEX 结构解析、类/方法/字段/字符串索引
- 「代码搜索」：跨类/方法/字段/字符串/类型的名称层检索 + Dalvik 指令层 `const-string`/引用反查
- Smali 工程构建、DEX 合并与拆分、APK 转 EXE（自解压封装）

**扩展**
- 插件系统（`IFyPlugin` 契约，DLL 扫描/加载/重载）
- 自定义图标、自定义字典（无数量上限）
- 网络存储（WebDAV / FTP）、ADB 设备桥、内置终端（ConPTY）

## 平台支持

| 能力 | Windows（GUI） | macOS / Linux（CLI） |
| --- | --- | --- |
| 图形界面、双窗格、编辑器、插件 | ✅ | — |
| 文件信息 / 哈希 / strings / hexdump / 搜索 | ✅ | ✅ |
| 删除到回收站 | 系统回收站 | macOS `~/.Trash`；Linux XDG Trash（`~/.local/share/Trash`） |
| 压缩包 list / extract / create | ✅ | ✅ |
| APK 列表 / 解包 / 验签 / 签名（apksigner） | ✅ | ✅（需 Java） |
| apktool 解码 / 回编译 / ARSC 读写 | ✅ | ✅（需 Java） |
| DEX 解析、反编译、Smali 构建 | ✅ | ✅ `decompile` |
| APK 转 EXE、WebDAV/FTP、ADB、内置终端 | ✅ | — |

> WinForms 仅支持 Windows；macOS / Linux 版为命令行实现（`src/FyToolbox.Cli`），复用 12 个与界面无关的共享源文件。

## 构建

需要 .NET 8 SDK。GUI 需在 Windows 上构建；CLI 可交叉编译。版本号只在根目录 `Directory.Build.props` 定义，程序集与运行时都从这里取值。

CI（`.github/workflows/ci.yml`）每次 push 都会用 Windows + Linux 构建解决方案，并对 CLI 做冒烟：`help`、`info`、`archive create/extract` 往返校验。

```powershell
dotnet build FYManager.sln -c Release
dotnet publish src/FyManager/FyManager.csproj -c Release -r win-x64 -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

# 跨平台 CLI（RID：win-x64 / linux-x64 / linux-arm64 / osx-x64 / osx-arm64）
dotnet publish src/FyToolbox.Cli/FyToolbox.Cli.csproj -c Release -r linux-x64 -p:PublishSingleFile=true -o dist/linux-x64
```

产物：`src/FyManager/bin/Release/net8.0-windows/win-x64/FyManager.exe`（单文件自包含 exe）与 `dist/<rid>/fytoolbox[.exe]`。

## 运行

```powershell
FyManager.exe                 # 从桌面开始
FyManager.exe D:\some\dir     # 指定起始目录
FyManager.exe D:\a\file.zip   # 直接打开文件
```

```bash
./fytoolbox help                        # 命令总览
./fytoolbox info README.md              # 大小/类型/哈希
./fytoolbox archive extract a.zip out/  # 解压
./fytoolbox apk verify app.apk          # 签名校验（有 apksigner 走 v1+v2+v3，否则仅 v1）
./fytoolbox apk decode app.apk proj/    # apktool 解码
./fytoolbox apk build proj/ new.apk     # 回编译
./fytoolbox apk sign new.apk signed.apk # 签名（需 Java）
```

外部工具的查找顺序：可执行文件所在目录 → 同目录 `tools/` → 用户数据目录（Windows `%LOCALAPPDATA%\FYManager\tools`；Linux `~/.local/share/FYManager/tools`；macOS `~/Library/Application Support/FYManager/tools`）。可用 `fytoolbox tools status` 查看，`tools download` 自动下载 apktool。

本地数据目录：Windows 下为 `%LOCALAPPDATA%\FYManager`（字典、图标）与 `%APPDATA%\FYManager`（插件、签名密钥、设备设置）。

## 目录结构

```
FY工具箱/
├─ FYManager.sln
├─ Directory.Build.props   # 版本号 / 产品元数据单一来源
├─ .github/workflows/      # CI：Windows GUI 构建 + Linux CLI 冒烟
├─ src/FyManager/          # WinForms 单项目（GUI）
│  ├─ MainForm.cs          # 主窗体
│  ├─ DualPaneForm.cs      # 双窗格
│  ├─ ApkStudioForm.cs     # APK 工坊
│  ├─ DexToolForm.cs       # DEX 工具 / 代码搜索
│  ├─ ArscEditorForm.cs    # ARSC 编辑
│  ├─ ArchiveUtil.cs       # 压缩包引擎封装（解压上限 / 取消 / 坏条目跳过）
│  ├─ FileUtil.cs          # 文件操作（原子写入、限量读取）
│  ├─ ProgressDialog.cs    # 通用可取消的后台进度对话框
│  ├─ CrashLog.cs          # 全局异常兜底与崩溃日志
│  ├─ Decompiler.cs        # .NET/PE/ELF/DEX/class 反编译与反汇编
│  └─ ...
├─ src/FyToolbox.Cli/      # 跨平台命令行（macOS / Linux / Windows）
│  ├─ Program.cs           # 命令集
│  └─ PlatformTrash.cs     # 回收站 / 废纸篓 / XDG Trash
├─ LICENSE
├─ SECURITY.md
└─ .gitignore
```

## 健壮性与质量

- **解压全程可取消**：批量解压走后台线程 + 进度对话框，随时可取消；取消不会降级到备用解压器。
- **资源上限**：默认总解压 8 GiB、单条目 4 GiB、条目数 200 000，超限即中止并说明原因；坏条目与非法路径逐条跳过并汇总，不再整包失败。
- **原子写入**：编辑器保存、压缩包重打包、签名产物都先写临时文件再原子换入，中断不会留下半个文件。
- **编码回退**：文本编辑器 UTF-8 校验失败后回退 GB18030，中文文本不再乱码。
- **崩溃可追溯**：UI 线程、后台线程、未观察 Task 的未处理异常统一写入 `%LOCALAPPDATA%\FYManager\logs`。
- **工具链安全**：自动下载的 apktool.jar 校验体积、ZIP 头与 SHA-256 指纹（记录在 `tools/apktool.jar.sha256`）；所有外部进程用 `ProcessStartInfo.ArgumentList` 传参，不用字符串拼命令行。
- **签名不做半成品**：v2/v3 摘要块严格由 apksig 生成，缺少 apksigner 时明确报错，而不是生成装不上的包。

已知限制（后续计划）：

- `MainForm.cs` 仍是较大的单文件窗体，按功能拆分为控制器与视图仍在进行。
- 少数 `catch` 仅作兜底静默，计划改为记录日志。
- 插件以 `Assembly.LoadFrom` 直接加载，尚未做进程隔离。
- 暂无自动化单元测试（CI 只做构建与 CLI 冒烟），计划补压缩包 / APK 解析的回归测试。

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
| System.Text.Encoding.CodePages | 8.0.0 | MIT |
| .NET 8 / WinForms | — | MIT |

可选外部工具（运行期按需）：Apktool（Apache-2.0）、Android platform-tools（ADB）、Java 运行时。

## 许可证

MIT，见 [LICENSE](LICENSE)。
