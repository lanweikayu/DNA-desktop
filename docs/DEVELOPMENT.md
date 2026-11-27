# DNA-linux-desktop 详细开发文档

## 1. 项目概述

**DNA-linux-desktop** 是一款面向 Android ROM 开发者的 Linux 桌面图形化镜像解包/打包工作台。本项目基于对 `DNA-Android.apk` 的完整逆向分析（APK 解构 + IDA Pro 逆向 Nuitka 编译核心 `dna` 二进制文件），使用 **x86_64 Linux 原生工具链**替代原 ARM64 Android 工具链，并基于跨平台现代桌面框架 **Avalonia UI (.NET 10)** 构建，最终交付标准 Debian/Ubuntu 安装包 `DNA-linux-desktop-install.deb`。

### 核心特性一览

- **完整镜像分解（释放权限配置）**：支持 `payload.bin`（本地 ZIP/BIN 及云端 HTTP Range 链接）、`.new.dat.br`、`.new.dat`（含分段 `.dat.1..99`）、`.img`（自动识别 `sparse` / `ext4` / `erofs` / `f2fs` / `super` / `kernel`）、`super.img`（支持 raw/sparse 直接解析分区表，VAB/AB/A-only 智能忽略 0B 空闲槽位与槽位后缀处理），分解前彻底清理旧目录与旧权限配置以保证完全重新分解，并同步释放 `decomp/config/{分区}_fs_config`、`{分区}_file_contexts` 与 `{分区}_info`。
- **完整镜像合成**：独立拆分为「合成 img」「合成 dat」「合成 br」「合成 super」四项功能，支持 EXT4（完整兼容 System-as-Root 根挂载点与权限前缀、读写 `rw`/只读 `ro`、自动/原大小、`resize2fs -M` 空间压缩）、EROFS（`lz4hc` / `lz4` / `lzma` + 0-9 压缩等级）、F2FS（Android 压缩与只读属性）、Kernel/Boot（`magiskboot` + `cpio`）、Super（`a_only` / `ab` / `virtual_ab`，支持 `raw` 与 `sparse`，合并路径可选 `input` 或 `out`，输出统一写入 `out/super.img`）；批量打包/分解单分区失败自动跳过并继续执行其余项；按需求移除「去除 AVB / data 加密」功能。
- **格式转换**：`img-simg` 互转（支持 `ext`/`erofs`/`f2fs`/`super` 互转，剔除 `kernel`/`vbmeta` 等不支持格式）、`img-dat-br` 转换（仅放行 `ext`/`erofs`/`f2fs` 逻辑分区，剔除 `super`/`kernel`/`vbmeta`）、`zst-img` 互转（前 3 项均支持切换 `input`/`out` 来源目录，输出统一至 `out`，`img-simg` 原地转换自动安全替换）、合并 Sparse 分段。
- **常驻终端日志**：全流程实时无缓冲流式输出所有子进程标准输出与标准错误，**严禁 `> /dev/null` 或 `1>null`**，支持深/浅主题自适应语义着色（成功绿/失败红）与虚拟化防卡顿渲染。
- **内置文件管理器与工具**：严格限定于总工程目录 `~/DNA` 内，支持多选、导入、新建目录、重命名（`F2`）、递归/通配符文件搜索、复制/移动同名冲突询问（替换/保留两个/跳过）、删除及创建软链接；支持右键不分后缀「以压缩包打开」（APK/JAR/ZIP/TAR 浏览、搜索、提取、包内编辑回写）与「以文本打开」（查找/替换/粘贴替换/LF-CRLF/可配置 `.bak` 备份）。
- **扩展插件系统**：支持原生 `plugin.json` 插件与原 `DNA-Android` (`KrScript`) `index.xml` 兼容插件。
- **主题、无白边外壳与多语言**：无系统宽白边自适应自定义标题栏与矢量图标，支持深色/浅色/跟随系统主题切换及简体中文/English 实时切换，配置持久化于 `~/.DNA/settings.json`。

---

## 2. 系统架构设计

```
┌────────────────────────────────────────────────────────────────────────────┐
│                     DNA-linux-desktop (Avalonia UI / .NET 10)              │
│                                                                            │
│  ┌─────────────────────┐  ┌──────────────────────────────────────────────┐ │
│  │  常驻日志终端 (1*)    │  │  动态内容区 (4*)                              │ │
│  │  TerminalLogView    │  │  • 主页 HomeView (四项居中 + 弹窗 + 右上设置)  │ │
│  │  • 实时流式 stdout   │  │  • 设置 SettingsView (主题/语言/默认参数)      │ │
│  │  • 复制/清空/中止    │  │  • 二级活页 WorkspaceView (1:1:2 子布局)      │ │
│  └─────────────────────┘  │     ├─ Pane 2 (1*): 工程菜单                   │ │
│                           │     ├─ Pane 3 (1*): 动态功能面板 (默认留空)     │ │
│                           │     └─ Pane 4 (2*): 内置文件管理器 (~/DNA)      │ │
│                           └──────────────────────────────────────────────┘ │
├────────────────────────────────────────────────────────────────────────────┤
│                       C# 服务层 (Services / MVVM)                           │
│  ProjectService │ DnaEngineService │ PluginService │ FileManagerService    │
│  SettingsService │ LocalizationService │ TerminalLogService                │
├────────────────────────────────────────────────────────────────────────────┤
│                   Python 核心算法引擎 (/usr/local/DNA/engine)               │
│  dna_cli.py │ gettype.py │ imgextractor.py │ ext4.py │ fspatch.py          │
│  lpunpack.py │ sdat2img.py │ blockimgdiff.py │ sparse_img.py │ payload_dumper.py │
├────────────────────────────────────────────────────────────────────────────┤
│                 Linux x86_64 原生工具链 (/usr/local/DNA/tools)              │
│  mke2fs │ e2fsdroid │ resize2fs │ mkfs.erofs │ extract.erofs               │
│  mkfs.f2fs │ sload.f2fs │ extract.f2fs │ lpmake │ magiskboot               │
│  simg2img │ img2simg │ brotli │ zstd │ cpio │ busybox                      │
└────────────────────────────────────────────────────────────────────────────┘
```

---

## 3. DNA-Android.apk 逆向分析成果

### 3.1 APK 结构与 IDA Pro 逆向过程

1. 使用 `apktool d DNA-Android.apk` 解包，发现其前端基于 `KrScript (PIO)` 框架：
   - `assets/kr-script/home.xml`：主页工程管理菜单结构；
   - `assets/kr-script/dna.xml`：二级工程菜单（插件功能、分解菜单、合成菜单、格式转换）；
   - `assets/samples/*.sh`：辅助脚本（文件扫描 `findfile.sh`、工程管理 `project.sh`、插件加载 `modun.sh`、格式转换 `img_ov_simg.sh` / `zstd_img.sh` / `merge_superchunk.sh`）；
   - `assets/tools/dna`：ARM64 核心算法可执行文件（7.3MB，未去符号）。
2. 使用 **IDA Pro MCP** 打开 `assets/tools/dna` 并反编译 `main` 函数：
   - 识别出其为 **Nuitka Onefile** 打包格式：文件尾部 8 字节存储压缩载荷长度，偏移处带有 `"KAY"` 魔数及 ZSTD 压缩流，解压后得到未去符号的 12.2MB 核心 ELF `dna.bin` 及 Python 3.11 扩展库。
3. 使用 **IDA Pro MCP** 加载 `dna.bin`，反编译 `loadConstantsBlob` 与 `_unpackBlobConstants`，解析 `.rodata` 中的 Nuitka 常量池 `constant_bin_data`，并反编译全部自定义模块：
   - `dna`（18 个函数）：核心 CLI 调度、`sdat2img`、`get_size`、`repack`、`extract_img`、`command_extract`、`command_convert`、`command_lpmake`、`command_lpunpack`；
   - `gettype`（10 个函数）：7 种镜像魔数检测与 7 种 ramdisk 压缩头检测；
   - `fspatch`（7 个函数）：`fs_config` 与 `file_contexts` 权限自动修补；
   - `imgextractor` + `ext4`：纯 Python EXT4 提取及 `security.selinux` / `security.capability` 导出；
   - `lpunpack`：Android `liblp` 元数据解析与分区提取；
   - `blockimgdiff`：`img2sdat` 块差分与稀疏转换；
   - `dumper` + `update_metadata_pb2`：`CrAU` payload.bin 解析。

### 3.2 关键算法与工具链替换对照

| 功能模块 | 原 DNA-Android (ARM64) | DNA-linux-desktop (Linux x86_64) | 关键改进 |
|---|---|---|---|
| 镜像类型识别 | `gettype.py` 魔数匹配 | `engine/gettype.py` | 新增 Sparse 内部透视（如 `sparse/super`、`sparse/ext`） |
| EXT4 分解 | `imgextractor` + `ext4` | `engine/imgextractor.py` + `ext4.py` | 完整释放 `fs_config`/`file_contexts`/`info` 及 capabilities |
| EXT4 打包 | `mke2fs` + `e2fsdroid` + `resize2fs -M` | x86_64 `mke2fs` + `e2fsdroid` + `resize2fs -M` | 支持 `rw`/`ro (-s)`、自动/原大小、空间压缩；无 `>null` |
| EROFS 分解/打包 | `extract.erofs ... 1>null` / `mkfs.erofs ... 1>null` | x86_64 Android 版 `extract.erofs` / `mkfs.erofs` | **移除 `1>null`**，完整输出日志；支持 `lz4hc`/`lz4`/`lzma` + 0-9 级 |
| F2FS 分解/打包 | `extract.f2fs` / `mkfs.f2fs` + `sload_f2fs` | x86_64 `extract.f2fs` / `mkfs.f2fs` + `sload.f2fs` | 适配 Linux `extract.f2fs -o <out> <in>`，自动修补 `file_contexts` 通配项 |
| Super 分解/打包 | `lpunpack` + `lpmake` | `engine/lpunpack.py` + x86_64 `lpmake` | 新增 `SparseReader` 支持免转换直接列表与提取 Sparse `super.img` |
| Kernel/Boot | `magiskboot` + `busybox cpio` | x86_64 `magiskboot` + `cpio` | 完整支持 `ANDROID!` / `VNDRBOOT` 与多种 ramdisk 压缩格式 |
| Payload 分解 | `payload_extract` (ARM64) / `dumper` | `engine/payload_dumper.py` | 支持本地 `.zip`/`.bin` 及云端 HTTP Range 流式按需提取 |
| AVB / Data 加密 | `--delavb` (`del_dm`) | **已移除** | 严格遵循需求不提供去除 AVB/加密选项 |

### 3.3 镜像魔数与权限修补算法

1. **魔数识别优先级（`engine/gettype.py`）**：
   - `sparse`：偏移 `0x0`，4 字节 `3A FF 26 ED`（`0xED26FF3A`）
   - `ext`：偏移 `0x438`（1080），2 字节 `53 EF`（`0xEF53`）
   - `erofs`：偏移 `0x400`（1024），4 字节 `E2 E1 F5 E0`
   - `super`：校验 `LpMetadataGeometry` (`0x616C4467`) 与 `LpMetadataHeader` (`0x414C5030`)
   - `f2fs`：偏移 `0x400`（1024），4 字节 `10 20 F5 F2`
   - `kernel`：偏移 `0x0`，8 字节 `ANDROID!` 或 `VNDRBOOT`
   - `vbmeta`：偏移 `0x0`，4 字节 `AVB0`
2. **权限同步规则（`engine/fspatch.py`）**：
   - 保留原有 `config/{name}_fs_config` 中的 UID/GID/权限位/Capabilities/软链接目标；新增目录默认 `0 0 0755`，含 `bin`/`xbin` 路径文件默认 `0 2000 0755`，其余普通文件默认 `0 0 0644`。
   - 对 `config/{name}_file_contexts` 自动转义正则特殊字符 `\^$.|?*+(){}[]`，保留原 SELinux 上下文，新增项对 `vendor`/`odm` 赋予 `u:object_r:vendor_file:s0`，其余赋予 `u:object_r:system_file:s0`，并对 F2FS 额外补齐 `/{name}(/.*)?` 规则避免 `sload.f2fs` 根目录上下文查找失败。

---

## 4. 目录结构与文件路径规范

### 4.1 源码仓库目录结构

```
/home/zhangweihan/workspace/dnalinux/
├── DNA-Android.apk                     # 原始参考 APK
├── DNA-linux-desktop-install.deb       # 最终交付 Debian 安装包
├── src/
│   ├── DnaLinuxDesktop.sln             # .NET 10 解决方案文件
│   ├── DnaLinuxDesktop/                # Avalonia UI 桌面应用源码
│   │   ├── Models/                     # 数据模型 (AppSettings, ProjectItem, PluginModels, FileEntry...)
│   │   ├── Services/                   # 业务服务 (Project, Engine, Plugin, FileManager, Settings, i18n, Log)
│   │   ├── ViewModels/                 # MVVM 视图模型 (MainWindow, Home, Settings, Workspace, FileManager)
│   │   ├── Views/                      # AXAML 视图及交互代码
│   │   └── Assets/                     # 应用图标
│   ├── engine/                         # Python 核心引擎脚本
│   └── tools/                          # Linux x86_64 原生工具链二进制
├── packaging/
│   └── build_deb.sh                    # 一键发布并生成 .deb 的构建脚本
├── examples/
│   ├── rom-info-inspector/             # 原生 plugin.json 示例插件源码
│   ├── rom-info-inspector.zip          # 可直接导入的示例插件包
│   └── legacy-xml-sample/              # DNA-Android index.xml 兼容示例插件
├── tests/
│   └── run_e2e_tests.py                # 端到端全功能自动化测试脚本
└── docs/
    ├── DEVELOPMENT.md                  # 本开发文档
    └── PLUGIN_GUIDE.md                 # 插件配置与开发文档
```

### 4.2 运行时文件存放路径

| 用途 | 路径（当前用户 `zhangweihan`） | 说明 |
|---|---|---|
| 程序安装目录 | `/usr/local/DNA/` | 包含主程序、`engine/`、`tools/` |
| 终端启动命令 | `/usr/local/bin/DNA` | 终端任意路径输入 `DNA` 即可启动 |
| 应用配置与插件目录 | `/home/zhangweihan/.DNA/` (`~/.DNA/`) | 存放 `settings.json` 与 `plugins/` |
| 总工程目录 | `/home/zhangweihan/DNA/` (`~/DNA/`) | 存放 `DNA_*` 工程文件夹，也是内置文件管理器根目录 |
| 单工程输入目录 | `~/DNA/DNA_<名称>/input/` | 存放待分解/转换的 `.img`、`.br`、`.dat`、`.zst`、`super.img`、分段文件等 |
| 单工程分解目录 | `~/DNA/DNA_<名称>/decomp/` | 存放解包后的分区目录，权限配置文件位于 `decomp/config/` (`*_fs_config`、`*_file_contexts`、`*_info`) |
| 单工程输出目录 | `~/DNA/DNA_<名称>/out/` | 存放合成与格式转换生成的输出文件 |

---

## 5. 界面设计与交互逻辑

### 5.1 布局比例架构

主窗口 `MainWindow.axaml` 采用根级 `Grid ColumnDefinitions="1*,4*"`：

- **启动主页 / 设置页**：左侧 `1*` 为常驻终端日志栏，右侧 `4*` 显示主页或设置页，形成精确 **`1:4` 二段式布局**。
- **二级活页工作台 (`WorkspaceView`)**：右侧 `4*` 内部进一步划分为 `ColumnDefinitions="1*,1*,2*"`，与左侧常驻 `1*` 终端栏组合后形成精确 **`1:1:1:2` 四段式布局**，且切换界面时左侧日志栏尺寸、内容与任务状态完全保持不变。

### 5.2 主页与弹窗行为

- 右上角固定放置「设置」按钮，点击后第二栏切换为设置页面（提供主题切换、语言切换、终端字号、默认打包压缩参数、路径展示与恢复默认）。
- 第二栏正中展示 4 个主操作入口：「选择工程」「新建工程」「删除工程」「插件管理」。
  - **选择工程**：列出 `~/DNA` 下所有 `DNA_` 开头的文件夹，选中并点击确认（或双击）后进入二级活页界面。
  - **新建工程**：右侧居中弹出输入框，强制校验非法字符及重名（**不允许重名**），创建 `~/DNA/DNA_<输入名>` 后关闭弹窗回到主页四选项居中界面。
  - **删除工程**：列出所有 `DNA_` 开头工程支持多选删除，完成后关闭弹窗回到主页四选项界面。
  - **插件管理**：列出 `~/.DNA/plugins` 中所有已安装插件，提供「导入插件包 (.zip/.zip2)」「导入插件目录」「删除插件」，关闭后回到主页四选项界面。

### 5.3 二级活页四段式细节

1. **第一栏 (`1*`)**：常驻运行日志终端，基于无锁并发队列（60ms 批量合并刷新）+ `VirtualizingStackPanel` 虚拟化列表实现高吞吐非阻塞渲染，即使高速输出上万行日志也不阻塞 UI 交互；支持按语义着色（成功/完成为绿色、失败/错误为红色、警告为琥珀色、命令为天蓝色），并默认自动滚动跟踪最新日志（支持手动关闭自动滚动、复制、清空及一键停止任务）。
2. **页面与弹窗过渡动画**：主内容区使用 `TransitioningContentControl` + `CompositePageTransition`（CrossFade + Horizontal PageSlide）实现主页/设置/二级活页平滑过渡；主页四宫格卡片、所有模态弹窗以及二级活页第三栏功能面板切换均配有缓动过渡动画（`CubicEaseOut`）。
2. **第二栏 (`1*`)**：顶部左上角放置「返回」按钮（返回启动页）+ 大号加粗字体显示当前工程名称；菜单包含「运行插件」、「分解菜单」（分解bin / 分解br / 分解dat / 分解img / 分解super）、「合成菜单」（合成br / 合成dat / 合成img / 合成super）、「格式转换」（img-simg / img-dat-br转换 / zst-img互转 / 合并sparse分段）。
3. **第三栏 (`1*`)**：进入工程时默认完全留空；仅在第二栏选中具体功能项后动态展示该功能所支持的参数控件与目标复选列表。针对拆分后的「合成 img」「合成 dat」「合成 br」，第三栏仅显示各自支持的配置项（例如仅「合成 img」显示 raw/sparse 格式，仅「合成 br」显示 BR 压缩等级）。
4. **第四栏 (`2*`)**：内置文件管理器，路径边界通过 `FileManagerService.IsInsideRoot()` 严格锁定在 `~/DNA` 内，支持复选框 + `Ctrl/Shift` 桌面级多选、表头全选、反选、进入子目录、返回上级、一键回总目录/当前工程、导入外部文件、新建目录、批量复制/移动/粘贴/删除及创建软链接。

---

## 6. 编译、打包与安装指南

### 6.1 开发环境依赖

```bash
sudo apt-get update
sudo apt-get install -y \
  dotnet-sdk-10.0 python3 python3-protobuf python3-httpx python3-zstd \
  brotli zstd e2fsprogs erofs-utils f2fs-tools android-sdk-libsparse-utils \
  dpkg-deb zip unzip fonts-wqy-microhei
```

### 6.2 本地编译与运行

```bash
cd /home/zhangweihan/workspace/dnalinux/src/DnaLinuxDesktop
dotnet build -c Release
dotnet run -c Release
```

### 6.3 生成 Debian 安装包 (`DNA-linux-desktop-install.deb`)

```bash
bash /home/zhangweihan/workspace/dnalinux/packaging/build_deb.sh
```

脚本将自动发布自包含（self-contained `linux-x64`）.NET 10 应用、打包 `engine/` 与 `tools/`、生成 `/usr/local/bin/DNA` 启动脚本与 `.desktop` 菜单项，并输出至：
`/home/zhangweihan/workspace/dnalinux/DNA-linux-desktop-install.deb`。

### 6.4 安装、启动与卸载

```bash
# 安装 .deb 包
sudo apt install -y /home/zhangweihan/workspace/dnalinux/DNA-linux-desktop-install.deb
# 或使用 dpkg
sudo dpkg -i /home/zhangweihan/workspace/dnalinux/DNA-linux-desktop-install.deb
sudo apt-get install -f -y

# 终端任意位置启动
DNA

# 卸载
sudo apt remove -y dna-linux-desktop
```

---

## 7. 自动化测试与验证

执行端到端测试套件（涵盖安装目录验证、工程增删防重名、全格式解包/打包/权限释放、Super raw/sparse、Payload 本地与云端 HTTP Range、Kernel/Boot、格式转换、插件导入/运行/删除、文件管理器安全沙箱与软链接测试）：

```bash
python3 /home/zhangweihan/workspace/dnalinux/tests/run_e2e_tests.py
```

---

## 8. 常见问题排查

1. **打包失败如何查看原因？**  
   左侧常驻日志终端完整保留了所有底层命令（`mke2fs`、`e2fsdroid`、`mkfs.erofs`、`mkfs.f2fs`、`sload.f2fs`、`lpmake`、`magiskboot` 等）的原始 stdout/stderr 输出，未做任何 `> /dev/null` 丢弃，直接点击日志栏右上角「复制」即可完整导出排障。
2. **WSL2 中图形界面中文显示方块？**  
   确保安装有中文字体（`fonts-wqy-microhei` 或 `fonts-noto-cjk`），并确保 WSLg 正常运行（`echo $DISPLAY` 非空）。
3. **云端分解 `payload.bin` 提示不支持分段读取？**  
   云端流式分解依赖目标下载链接支持 HTTP `Range` (`206 Partial Content`) 请求，且 ZIP 内的 `payload.bin` 需为标准 `STORE`（未二次压缩）存储方式。
