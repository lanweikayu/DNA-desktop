# DNA-desktop-windows 维护指南

DNA-desktop-windows 是面向 Windows x64 的 ROM 镜像工作台。用户可以在桌面窗口管理工程，也可以用 `DNA` MCP 服务操作同一份文件。维护时先判断问题出在哪一层：镜像内容是否正确、工程路径是否正确、界面或 MCP 是否如实呈现了结果。

## 从哪里改

| 要改的行为 | 先看这里 | 需要一起核对 |
| --- | --- | --- |
| 镜像识别、拆包、合成与格式转换 | [镜像命令入口](../src/engine/dna_cli.py)、[格式识别](../src/engine/gettype.py) | [桌面引擎服务](../src/DnaLinuxDesktop/Services/DnaEngineService.cs) 和 MCP 传入的参数；[原生工具清单](../packaging/windows-tools.lock.json) 是否包含所调用的程序 |
| 工程位置、设置和文件操作 | [路径规则](../src/DnaLinuxDesktop/Services/AppPaths.cs)、[桌面服务](../src/DnaLinuxDesktop/Services) | 更换工程父目录后，桌面和 MCP 是否仍列出同一批工程 |
| 本地版本管理 | [历史引擎](../src/engine/decomp_versions.py)、[桌面版本服务](../src/DnaLinuxDesktop/Services/DecompVersionService.cs) | 当前分支、文件树、界面提示和 MCP 返回值 |
| 窗口布局、配色和文案 | [视图](../src/DnaLinuxDesktop/Views)、[主题资源](../src/DnaLinuxDesktop/App.axaml)、[中英文文案](../src/DnaLinuxDesktop/Services/LocalizationService.cs) | 明暗主题下的真实渲染、键盘和鼠标操作 |
| MCP 工具、插件入口 | [MCP 服务](../src/mcp/dna_mcp_server.py)、[桌面插件服务](../src/DnaLinuxDesktop/Services/PluginService.cs) | [MCP 接口指南](MCP_GUIDE.md)、[插件参数与运行环境](PLUGIN_GUIDE.md) |

## 工程数据和用户配置

默认工程根目录是 `%USERPROFILE%\DNA`。设置中选择的是**父目录**：选择 `D:\ROM` 后，工程放在 `D:\ROM\DNA`。用户配置固定在 `%USERPROFILE%\.DNA\settings.json`，插件放在 `%USERPROFILE%\.DNA\plugins`，两者不随工程目录切换。

每个 `DNA_*` 工程分为三个目录：`input\` 放输入镜像，`decomp\` 是可编辑的解包树，`out\` 存放合成结果。排查某个分区时，先记录输入格式和分区名，用小样本拆包、修改、再合成。除了检查输出能否再次读取，还要核对文件内容、权限和 SELinux 标签。不要用用户的唯一一份 ROM 做回退或删除测试。

版本管理只跟踪 `decomp\`，不跟踪输入和输出镜像。查询状态不能顺带初始化 Git。临时回退新增提交，不删除历史；连续回退后仍应能恢复到第一次回退前的内容。永久回退需要确认，只移动当前分支，不动其他分支或标签。删除版本管理则只移除该工程的 Git 历史，保留当前文件。改动这些操作时，测试应分别断言**提交关系**和**磁盘内容**，不能只检查成功提示。

## 本地构建与故障定位

在仓库根目录打开 PowerShell。桌面程序使用 .NET 10 和 Avalonia，镜像处理使用 Python 3 和 Windows x64 工具。安装和构建环境见 [README](../README.md#安装与使用)。

```powershell
dotnet build .\src\DnaLinuxDesktop\DnaLinuxDesktop.csproj
$app = Join-Path $env:ProgramFiles 'DNA Desktop'
$env:DNA_PYTHON = "$app\python\python.exe"
$env:DNA_TOOLS_DIR = "$app\tools"
$env:PATH = "$app\git\cmd;$env:PATH"
dotnet run --project .\src\DnaLinuxDesktop\DnaLinuxDesktop.csproj
```

若改了 Python 脚本但窗口行为没变，先核对实际执行路径。构建会将 `src\engine` 复制到程序输出目录，桌面端优先查找输出目录旁的引擎。安装后的 `DNA.exe` 和 `dna-mcp.cmd` 使用安装目录中的组件。

若桌面正常而 MCP 失败，使用同一工程核对工具参数、工程根目录和引擎路径。诊断日志应写入标准错误，标准输出用于 MCP 协议。若引擎返回的差异正确而窗口显示有误，检查所选提交、文件和右侧实际渲染的文本。

Windows 工作树使用链接文件保存 Android 的链接目标。验证重打包样本时要读取镜像内的文件、权限、链接目标和 SELinux 标签。默认 NTFS 目录无法同时保存仅大小写不同的同级文件，Windows 也有保留文件名。工程所在路径可包含中文和空格。

## 按改动选择测试

以下命令从仓库根目录执行，沿用上节的运行时和工具。为桌面服务创建独立的测试用户目录。剪贴板和窗口测试需要图形会话。

```powershell
# 历史引擎、文本差异、导航和 MCP 接口
& $env:DNA_PYTHON -X utf8 -m unittest discover -s tests -p 'test_decomp_versions.py'
& $env:DNA_PYTHON -X utf8 -m unittest discover -s tests -p 'test_version_diff_details.py'
& $env:DNA_PYTHON -X utf8 -m unittest discover -s tests -p 'test_version_navigation.py'
& $env:DNA_PYTHON -X utf8 -m unittest discover -s tests -p 'test_mcp_versions.py'

# 工程服务与 ViewModel、版本窗口实际渲染与交互
$env:DNA_HOME = Join-Path $env:TEMP ("dna-test-" + [guid]::NewGuid())
dotnet run --project .\tests\DnaServiceTests -c Release
dotnet run --project .\tests\EditorCutTests -c Release -- --versions-only
```

修改 Payload 读取、EXT4 或插件时，从[测试目录](../tests)选择对应的专项测试。修改版本窗口时，至少检查待提交和历史提交两种视图，覆盖文本增删行、二进制摘要和危险操作的取消路径。

## 打包与发布

[打包脚本](../packaging/build_windows.ps1)发布自包含的 `win-x64` 桌面程序，将 Python、Git、镜像引擎、MCP 服务、原生工具、文档与插件示例装入 MSI。版本号取自[桌面项目](../src/DnaLinuxDesktop/DnaLinuxDesktop.csproj)中的 `Version`。更新随包组件时，同步核对[运行时清单](../packaging/windows-runtime.lock.json)、[工具清单](../packaging/windows-tools.lock.json)及对应许可证。

```powershell
.\packaging\build_windows.ps1
.\tests\test_windows.ps1
Get-FileHash .\artifacts\DNA-desktop-windows-x64.msi -Algorithm SHA256
```

[包级测试](../tests/test_windows.ps1)使用 Windows Installer 将当前 MSI 提取到临时目录，运行版本管理、镜像、MCP 和桌面测试。要复查实际安装目录，传入 `-AppDir "$env:ProgramFiles\DNA Desktop"`。两个脚本均接受 `-Dotnet` 指定 SDK 可执行文件。

发布前记录源码提交和安装包摘要。替换已有 Release 附件时，核对远端附件的 SHA-256。Git 标签应指向此次构建的源码提交。
