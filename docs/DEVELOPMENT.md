# Windows 版维护指南

Windows 分支以 Linux 提交 `c8e34d1` 为移植基线。产品界面使用 Avalonia 的 Win32 后端。窗口、ViewModel、CLI 命令、MCP 工具名和工程目录沿用 Linux 版，平台差异集中在宿主进程、文件系统和原生工具。

## 从哪里改

| 要改的行为 | 先看这里 | 需要一起核对 |
| --- | --- | --- |
| 镜像识别、拆包、合成与格式转换 | [镜像命令入口](../src/engine/dna_cli.py)、[格式识别](../src/engine/gettype.py) | [桌面引擎服务](../src/DnaLinuxDesktop/Services/DnaEngineService.cs) 和 MCP 传入的参数；[Windows 工具准备脚本](../packaging/prepare_windows_tools.ps1) 是否包含所调用的程序 |
| 工程位置、设置和文件操作 | [路径规则](../src/DnaLinuxDesktop/Services/AppPaths.cs)、[桌面服务](../src/DnaLinuxDesktop/Services) | 更换工程父目录后，桌面和 MCP 是否仍列出同一批工程 |
| 本地版本管理 | [历史引擎](../src/engine/decomp_versions.py)、[桌面版本服务](../src/DnaLinuxDesktop/Services/DecompVersionService.cs) | 当前分支、文件树、界面提示和 MCP 返回值 |
| 窗口布局、配色和文案 | [视图](../src/DnaLinuxDesktop/Views)、[主题资源](../src/DnaLinuxDesktop/App.axaml)、[中英文文案](../src/DnaLinuxDesktop/Services/LocalizationService.cs) | 明暗主题下的真实渲染、键盘和鼠标操作 |
| MCP 工具、插件入口 | [MCP 服务](../src/mcp/dna_mcp_server.py)、[桌面插件服务](../src/DnaLinuxDesktop/Services/PluginService.cs) | [MCP 接口指南](MCP_GUIDE.md)、[插件参数与运行环境](PLUGIN_GUIDE.md) |

## 工程数据和用户配置

默认工程根目录是 `%USERPROFILE%\DNA`。设置中选择的是**父目录**：选择 `D:\ROM` 后，工程放在 `D:\ROM\DNA`。用户配置固定在 `%USERPROFILE%/.DNA/settings.json`，插件放在 `%USERPROFILE%/.DNA/plugins`，两者不随工程目录切换。

每个 `DNA_*` 工程分为三个目录：`input/` 放输入镜像，`decomp/` 是可编辑的解包树，`out/` 存放合成结果。排查某个分区时，先记录输入格式和分区名，用小样本拆包、修改、再合成。除了检查输出能否再次读取，还要核对文件内容、权限和 SELinux 标签。不要用用户的唯一一份 ROM 做回退或删除测试。

版本管理只跟踪 `decomp/`，不跟踪输入和输出镜像。查询状态不能顺带初始化 Git。临时回退新增提交，不删除历史；连续回退后仍应能恢复到第一次回退前的内容。永久回退需要确认，只移动当前分支，不动其他分支或标签。删除版本管理则只移除该工程的 Git 历史，保留当前文件。改动这些操作时，测试应分别断言**提交关系**和**磁盘内容**，不能只检查成功提示。

## 本地构建与调试

在 Windows x64 上安装 .NET 10 SDK，在仓库根目录运行 PowerShell。WiX 5 由主脚本在构建目录中安装。Python embeddable、Python 扩展和 MinGit 的版本与摘要记录在 [运行时清单](../packaging/windows-runtime.lock.json)。镜像工具使用独立的 Windows 工具目录。

```powershell
.\packaging\build_windows.ps1
.\tests\test_windows.ps1
```

测试脚本默认解开本次构建的 ZIP。要测试 MSI 安装后的文件，使用 `.\tests\test_windows.ps1 -AppDir "$env:ProgramFiles\DNA Desktop"`。两个脚本都接受 `-Dotnet <dotnet.exe 路径>`。测试创建临时配置与工程目录，剪贴板和窗口测试需要桌面会话。

在调试器中修改 UI 或引擎时，可使用已构建包中的运行时和工具。以下示例从仓库根目录运行。

```powershell
$app = "$env:ProgramFiles\DNA Desktop"   # 便携版改为 ZIP 解压目录
$env:DNA_PYTHON = "$app\python\python.exe"
$env:DNA_TOOLS_DIR = "$app\tools"
$env:PATH = "$app\git\cmd;$env:PATH"
dotnet run --project src/DnaLinuxDesktop -c Debug
```

编译会把当前工作区的引擎复制到桌面输出目录。调试 Python 时可直接运行 `& $env:DNA_PYTHON -X utf8 src/engine/dna_cli.py --help`。要在本地准备单独的工具目录，可运行 `.\packaging\prepare_windows_tools.ps1 -Destination "$PWD\src\tools-windows"`。安装后的工具、GUI 与 MCP 应取自同一个包，避免版本混用。

## 验收范围

| 检查 | 覆盖内容 |
| --- | --- |
| [安装包端到端](../tests/run_e2e_tests.py) | 实际调用包内工具创建、分解并重打包 EXT4、EROFS、F2FS、Boot 与 Super，核对分槽、权限配置、BR/DAT、Sparse、ZST、本地 HTTP Range、示例插件和 GUI 启动 |
| [MCP 端到端](../tests/test_mcp_server.py) | 27 个工具的接口声明、3 个资源、两种 stdio 帧、文件和归档、镜像工具串联、插件与本地 Git |
| [版本管理包验收](../tests/test_version_package.py) | 使用包内解释器和 Git 验证初始化、差异、临时与永久回退、工程切换、删除历史 |
| Python 单元测试 | 版本树保护、Payload 分段请求、插件注册、实际 EXT4 回包与版本数据隔离 |
| [C# 服务测试](../tests/DnaServiceTests) | 工程路径、文件管理、归档、插件、设置、日志与后台任务取消 |
| [Win32 窗口测试](../tests/EditorCutTests) | 剪贴板、编辑历史、窗口标题栏、版本窗口中的选择、差异与回退 |

排查打包问题时，先记录日志中的原生工具名、参数与退出码，再比对输入和输出镜像中的文件内容、Android 权限、软链接目标及 SELinux 标签。比较时读取 `decomp/config` 和实际镜像。NTFS 的用户权限与 Android 文件权限属于不同的文件系统模型。

## 与 Linux 分支同步

Windows 的产品功能以 `origin/linux` 为对照。收到上游功能变更后，在工作树干净时查看新增提交并合并到本地 Windows 分支。

```powershell
git fetch origin linux
git switch windows
git log --oneline HEAD..origin/linux
git merge origin/linux
.\packaging\build_windows.ps1
.\tests\test_windows.ps1
```

合并时核对五处入口：桌面操作按钮与多语言文案、引擎参数、MCP 接口、插件环境、Windows 工具及依赖 DLL。新增 Linux 工具时，Windows 版也需要相应的 EXE 或功能等价的实现。新增功能的 Linux 验收样本应进入 Windows 回归。检查 `git merge-base --is-ancestor origin/linux HEAD` 可确认提交关系，功能结果以运行测试为准。

[Windows 工作流](../.github/workflows/windows.yml) 已配置为在 Windows 分支收到推送或拉取请求时构建 MSI 和 ZIP，运行回归后保存产物。发布前记录提交和两个文件的 SHA-256。MSI 使用 [主项目](../src/DnaLinuxDesktop/DnaLinuxDesktop.csproj) 中的版本号，默认安装位置为 `%ProgramFiles%\DNA Desktop`。ZIP 可从任意目录启动。
