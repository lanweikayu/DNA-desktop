# DNA-desktop-windows

`DNA-desktop` 的 `windows` 分支面向 Windows x64。

面向 Android ROM 开发者的 Windows 桌面图形化镜像解包、打包与编辑工作台。
采用 **Windows x64 原生工具链**与 **Avalonia UI (.NET 10)** 构建，提供 MSI 安装包 `DNA-desktop-windows-x64.msi`。安装后可从开始菜单打开 **DNA-desktop-windows**，也可在新终端输入 `DNA` 启动。

---

## Agent 操作 ROM 工程的约定

- **分支**：默认只在 `decomp` 的 `main` 分支上修改。除非用户明确要求，否则不得新建分支。开始前先检查状态；如果当前不在 `main`，先询问用户，不自行切换或迁移改动。尚未启用版本管理时，也须先征得用户同意再初始化。
- **提交**：修改后保留待提交状态，先打包到 `out`，按用户要求刷入设备并交由用户验收。只有用户验收通过，且明确表示允许提交本次版本后，才能提交。打包成功、测试通过或用户仅表示验收通过，都不等于提交授权。

---

## 功能特性

### 1. 镜像分解（自动释放权限配置）

- **支持格式**：`payload.bin`（本地 `.zip`/`.bin` 与云端 HTTP Range 按需提取）、`.new.dat.br`、`.new.dat`（含分段 `.dat.1..99`）、`.img`（自动识别 `sparse` / `ext4` / `erofs` / `f2fs` / `super` / `kernel`）及 `super.img`（raw/sparse 免转换解析）。
- **权限配置导出**：分解 `ext4` / `erofs` / `f2fs` 时自动生成 `decomp\config\{分区}_fs_config`、`{分区}_file_contexts` 与 `{分区}_info`。
- **Super 智能分槽解析**：自动识别 `VAB` / `AB` / `A-only`，统一忽略 `0 B` 空闲槽位；`VAB` 与单槽 `AB` 自动去除 `_a`/`_b` 后缀输出 `system.img`，双槽 `AB` 保留 `_a`/`_b` 避免互盖。
- **完全重新分解**：再次分解同一镜像前，先递归清理旧目录（含只读权限文件/目录）及旧权限配置文件，保证全新解包状态。
- **批量容错**：多选分解时若单项失败自动记录日志并跳过，继续分解剩余文件。

### 2. 镜像合成与格式转换

- **独立合成入口**：拆分为「合成 img」「合成 dat」「合成 br」「合成 super」，按需展示各自支持的参数，不包含去除 AVB / data 加密选项。
- **文件系统支持**：
  - `EXT4`：支持读写（`rw`）/ 只读（`ro`）、自动/原镜像大小（默认预留 `1%` 空间，最低 `1 MiB`，可在「设置」中按 `1%–10%` 调节，并含 4KB 块/元数据下限保底与 `ENOSPC` 自动重试）、`resize2fs -M` 空间压缩，完整兼容 Android 10+ System-as-Root (`system`) 挂载点与权限匹配。
  - `EROFS`：支持 `lz4hc` / `lz4` / `lzma` 压缩方式与 `0–9` 压缩等级。
  - `F2FS`：支持 Android 压缩与只读属性（同步使用设置中的 `EXT4/F2FS 预留空间` 比例）。
  - `Kernel / Boot`：使用 `magiskboot` 和内置的 newc 归档读写功能解包与重打包。

- **Super 合成**：支持 `virtual_ab`、`ab`、`a_only` 与 `raw`/`sparse` 格式；支持切换 **合并路径**（默认 `input`，可切换 `out` 直接合并新打包镜像，输出统一位于 `out\super.img`）；候选列表自动过滤仅保留逻辑分区镜像（`ext`/`erofs`/`f2fs`），剔除 `super`/`kernel`/`vbmeta` 等非逻辑分区。
- **批量打包容错**：多选打包时若某个分区失败，自动标红跳过并继续打包其余已选分区，结束后输出成功/失败汇总。
- **格式转换**（前 3 项均支持切换 `input` / `out` 来源目录，输出统一至 `out`）：
  - `img-simg` 互转：支持 `ext` / `erofs` / `f2fs` / `super`（raw ↔ sparse 无损互转，原地转换自动安全替换），候选列表与引擎校验自动剔除不支持的 `kernel` / `vbmeta` / 未知镜像。
  - `img-dat-br` 转换：仅支持 `ext` / `erofs` / `f2fs` 逻辑分区，候选列表与引擎校验自动剔除 `super` / `kernel` / `vbmeta` 等非逻辑分区镜像。
  - `zst-img` 互转与合并 Sparse 分段。

### 3. 内置文件管理器与编辑/预览工具

- **安全沙箱**：根目录严格限定于当前工程目录（默认 `%USERPROFILE%\DNA`），支持复选框 + `Ctrl`/`Shift` 多选、全选/反选、导入、新建目录、创建软链接、删除。
- **重命名与搜索**：支持文件/文件夹/软链接重命名（工具栏、右键菜单或 `F2`）；支持递归与通配符（如 `*.prop`）后台异步搜索，结果支持右键「定位所在目录」。
- **同名冲突处理**：复制或移动遇到同名文件/目录时弹窗询问 **替换 / 保留两个 / 跳过**，支持批量勾选「后续同名冲突应用相同操作」。
- **双击文件**：`.json`、`.prop`、`.txt`、`.xml`、`.cil` 和无后缀文件（如 `README`、`.env`）用内置文本编辑器打开；`.zip`、`.apk`、`.jar` 用压缩包浏览器打开。只看最后一个后缀，不区分大小写；双击目录始终进入目录。
- **右键选择打开方式**：不论文件后缀，都可选择：
  - **以压缩包打开**：按文件头识别 `.apk`、`.jar`、`.apex`、`.zip` 及 `.tar`/`.tar.gz`/`.tar.xz`/`.tar.zst`，支持包内目录浏览、即时筛选、提取选中/全部解压，以及双击直接编辑 ZIP/APK/JAR 内文本并回写保存。
  - **以文本打开**：内置文本编辑器，支持 `.prop`/`.conf`/`.json`/`.xml`/`.rc` 等任意后缀文本修改、UTF-8 与 `LF`/`CRLF` 切换、查找/替换/全部替换、复制/粘贴（可覆盖选区）、← 撤销 / → 恢复、重做（恢复打开时内容）及回退（恢复上次保存内容，未保存过则恢复打开时内容）、`Ctrl+S` 保存；默认修改保存时自动生成同名 `.bak` 备份（可在「设置 -> 编辑器」中关闭）。

### 4. 界面、日志终端与插件系统

- **布局与视觉**：启动页/设置页 `1:4` 二段式、二级活页 `1:1:1:2` 四段式；无系统宽白边自适应自定义标题栏、矢量图标、页面与弹窗过渡动画；支持深色 / 浅色 / 跟随系统主题及中文 / English 切换。
- **常驻日志终端**：左侧常驻不随页面切换消失，所有底层命令 stdout/stderr 实时无缓冲流式输出；采用无锁队列 + 虚拟化列表防止大日志卡顿，按深/浅主题自动适配语义着色（成功绿、失败红、警告橙、命令蓝）并支持自动滚动与任务中止。
- **插件扩展与 MCP 服务**：GUI 与 MCP 共用 Python 3 插件规范：`plugin.json` 默认入口为 `run.py`，无清单时可使用 `main.py`；旧 `.sh` 和 XML 内联 Shell 不会执行，已安装插件存放于 `%USERPROFILE%\.DNA\plugins\`，入口与参数见[插件指南](docs/PLUGIN_GUIDE.md)；内置零依赖 MCP `stdio` 服务 `dna-mcp.cmd`（提供 ROM、工程、插件与本地版本管理工具），支持一键注册到 CC Switch 供 AI 代理调用。

---

## 本地版本管理（可选）

在工作目录中点击「运行插件」下方的「版本管理」。首次打开仅检查 `decomp`，确认后才将当前内容保存为初始版本。分解、打包不会自动初始化或提交；修改会列入待提交状态。命名提交时建议同时写下修改原因，例如「替换设置应用」和「验证新资源是否生效」。

- **临时回退**保留历史：在当前分支新增一个抵消提交，使文件恢复为选中的版本。连续临时回退仍记住最初的状态；返回时再提交一次，恢复首次临时回退前的内容。
- **永久回退**改写当前分支：确认后直接退到选中的祖先提交，后续提交从本分支历史移除，不创建新提交。其他分支和标签不变；有待提交文件时拒绝操作。
- **回到头部状态**用于放弃待提交的内容：确认后撤销修改并清除新增的待提交文件。在临时回退期间，会同时恢复首次临时回退前的内容。
- **查看差异**：右侧可在待提交文件与所选历史提交之间切换。选择文件可查看文本增删行；APK 等二进制文件显示摘要。单个文件任一版本超过 1 MiB 时不展开内容，过长的补丁会截断。
- **空间边界**：只记录 `decomp`，不复制 `input` 原镜像、`out` 成品或整个工程。初始版本仍要存储文件内容；频繁替换大型 APK 等压缩文件，历史仍可能明显增长。本地历史不能代替磁盘故障备份。
- **快照记录什么**：普通文件的内容、保存 Android 链接目标的文件，以及工程内已有的 `fs_config` / `file_contexts` 配置文件。Android 权限位、属主和 SELinux 标签随这些配置保存。Git 本身不记录空目录、属主或扩展属性；不能把回退当作整块分区的逐字节还原。

## 目录规范

| 路径 | 用途 |
|---|---|
| `%ProgramFiles%\DNA Desktop\` | 程序安装目录（主程序、`engine\`、`tools\`） |
| `%ProgramFiles%\DNA Desktop\DNA.exe` | 全局终端启动入口（终端输入 `DNA` 启动） |
| `%USERPROFILE%\.DNA\` | 配置文件 `settings.json` 与已安装插件 `plugins\` |
| `%USERPROFILE%\DNA\` | 默认工程目录（存放 `DNA_*` 工程文件夹，文件管理器根目录） |
| `%USERPROFILE%\DNA\DNA_<名称>\input\` | 待分解/转换/合并的原始镜像与压缩包 |
| `%USERPROFILE%\DNA\DNA_<名称>\decomp\` | 分解后的分区目录，权限配置位于 `decomp\config\` |
| `%USERPROFILE%\DNA\DNA_<名称>\out\` | 合成与格式转换的输出产物 |

设置 → 工程目录中可打开系统文件夹选择器。选择父目录后，软件使用其下的 `DNA\`，不会复制、移动或删除旧工程；重新选择原父目录即可切回。配置目录固定为 `%USERPROFILE%\.DNA\`，不能修改。版本管理窗口中的「删除版本管理」只在确认后删除当前 `decomp\.git`：提交、分支和标签不可恢复，磁盘上的当前文件（包括未提交修改和预览版本）保持不变。

---

## 安装与使用

### 直接安装 `.msi` 包

双击 `DNA-desktop-windows-x64.msi`，按 Windows 提示完成安装。安装程序需要管理员权限，默认安装到 `%ProgramFiles%\DNA Desktop`，包含桌面程序、Python、Git 和镜像工具。也可在安装包所在目录打开 PowerShell 执行以下命令。

```powershell
msiexec.exe /i ".\DNA-desktop-windows-x64.msi"

# 安装完成后，在新终端任意路径启动
DNA
```

### 从源码构建与打包

在 Windows x64 上安装 Git 和 .NET 10 SDK，在仓库根目录打开 PowerShell。首次构建需联网获取 NuGet 包、WiX 及清单中固定版本的运行时与工具。

```powershell
.\packaging\build_windows.ps1
```

输出为 `artifacts\DNA-desktop-windows-x64.msi`。本地调试可使用已安装的运行时与工具。

```powershell
$app = Join-Path $env:ProgramFiles 'DNA Desktop'
$env:DNA_PYTHON = "$app\python\python.exe"
$env:DNA_TOOLS_DIR = "$app\tools"
$env:PATH = "$app\git\cmd;$env:PATH"
dotnet run --project .\src\DnaLinuxDesktop\DnaLinuxDesktop.csproj -c Release
```

---

## 自动化测试

```powershell
# 验证新 MSI，运行镜像端到端测试（9 大项）、MCP、版本管理和桌面测试
.\tests\test_windows.ps1

# 对已安装的程序运行相同测试
.\tests\test_windows.ps1 -AppDir "$env:ProgramFiles\DNA Desktop"
```

---

## 文档

- [项目维护指南](docs/DEVELOPMENT.md) — 源码入口、工程目录、回归测试和 MSI 发布流程
- [插件配置与开发指南](docs/PLUGIN_GUIDE.md)
- [MCP 服务与 CC Switch 接入指南](docs/MCP_GUIDE.md)
