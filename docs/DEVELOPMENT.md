# DNA-desktop-linux 维护指南

DNA-desktop-linux 是面向 Debian 和 Ubuntu x86_64 的 ROM 镜像工作台。用户可以在桌面窗口管理工程，也可以用 `DNA` MCP 服务操作同一份文件。维护时先判断问题出在哪一层：镜像内容是否正确、工程路径是否正确、界面或 MCP 是否如实呈现了结果。

## 从哪里改

| 要改的行为 | 先看这里 | 需要一起核对 |
| --- | --- | --- |
| 镜像识别、拆包、合成与格式转换 | [镜像命令入口](../src/engine/dna_cli.py)、[格式识别](../src/engine/gettype.py) | [桌面引擎服务](../src/DnaLinuxDesktop/Services/DnaEngineService.cs) 和 MCP 传入的参数；[原生工具目录](../src/tools) 是否包含所调用的程序 |
| 工程位置、设置和文件操作 | [路径规则](../src/DnaLinuxDesktop/Services/AppPaths.cs)、[桌面服务](../src/DnaLinuxDesktop/Services) | 更换工程父目录后，桌面和 MCP 是否仍列出同一批工程 |
| 本地版本管理 | [历史引擎](../src/engine/decomp_versions.py)、[桌面版本服务](../src/DnaLinuxDesktop/Services/DecompVersionService.cs) | 当前分支、文件树、界面提示和 MCP 返回值 |
| 窗口布局、配色和文案 | [视图](../src/DnaLinuxDesktop/Views)、[主题资源](../src/DnaLinuxDesktop/App.axaml)、[中英文文案](../src/DnaLinuxDesktop/Services/LocalizationService.cs) | 明暗主题下的真实渲染、键盘和鼠标操作 |
| MCP 工具、插件入口 | [MCP 服务](../src/mcp/dna_mcp_server.py)、[桌面插件服务](../src/DnaLinuxDesktop/Services/PluginService.cs) | [MCP 接口指南](MCP_GUIDE.md)、[插件参数与运行环境](PLUGIN_GUIDE.md) |

## 工程数据和用户配置

默认工程根目录是 `~/DNA`。设置中选择的是**父目录**：选择 `/work/rom` 后，工程放在 `/work/rom/DNA`。用户配置固定在 `~/.DNA/settings.json`，插件放在 `~/.DNA/plugins`，两者不随工程目录切换。

每个 `DNA_*` 工程分为三个目录：`input/` 放输入镜像，`decomp/` 是可编辑的解包树，`out/` 存放合成结果。排查某个分区时，先记录输入格式和分区名，用小样本拆包、修改、再合成。除了检查输出能否再次读取，还要核对文件内容、权限和 SELinux 标签。不要用用户的唯一一份 ROM 做回退或删除测试。

版本管理只跟踪 `decomp/`，不跟踪输入和输出镜像。查询状态不能顺带初始化 Git。临时回退新增提交，不删除历史；连续回退后仍应能恢复到第一次回退前的内容。永久回退需要确认，只移动当前分支，不动其他分支或标签。删除版本管理则只移除该工程的 Git 历史，保留当前文件。改动这些操作时，测试应分别断言**提交关系**和**磁盘内容**，不能只检查成功提示。

## 本地构建与故障定位

在仓库根目录执行以下命令。桌面程序使用 .NET 10 和 Avalonia；镜像处理使用 Python 3 和 x86_64 工具。系统依赖见 [README](../README.md)。

```bash
dotnet build src/DnaLinuxDesktop/DnaLinuxDesktop.csproj
dotnet run --project src/DnaLinuxDesktop/DnaLinuxDesktop.csproj
```

若改了 Python 脚本但窗口行为没变，先核对实际执行路径。桌面端优先查找程序输出目录旁的引擎，再查安装目录和源码目录；版本引擎会随桌面构建复制。安装包的 `DNA` 和 `dna-mcp` 启动器使用 `/usr/local/DNA` 下的组件。不要用已安装的旧引擎验证工作区里的新逻辑。

若桌面正常而 MCP 失败，先用同一测试工程核对工具参数、项目根目录和引擎路径；诊断日志不能写入承载 MCP 协议的标准输出。若引擎已返回正确差异而窗口显示不对，检查所选提交、文件以及右侧实际渲染的文本，不要只测接口。

## 按改动选择测试

以下命令均从仓库根目录执行。使用专用测试账户或临时用户环境，尤其不要把服务测试指向日常工程目录：测试会创建和删除固定名称的工程。桌面测试需要图形会话。

```bash
# 历史引擎、文本差异、导航和 MCP 接口
python3 -m unittest discover -s tests -p 'test_decomp_versions.py'
python3 -m unittest discover -s tests -p 'test_version_diff_details.py'
python3 -m unittest discover -s tests -p 'test_version_navigation.py'
python3 -m unittest discover -s tests -p 'test_mcp_versions.py'

# 工程服务与 ViewModel；版本窗口实际渲染与交互
dotnet run --project tests/DnaServiceTests/DnaServiceTests.csproj
dotnet run --project tests/EditorCutTests/EditorCutTests.csproj -- --versions-only
```

修改 Payload 读取、EXT4 或插件时，从[测试目录](../tests)选择对应的专项测试。修改版本窗口时，至少检查待提交和历史提交两种视图，覆盖文本增删行、二进制摘要和危险操作的取消路径。

## 打包与发布

[打包脚本](../packaging/build_deb.sh)发布自包含的 `linux-x64` 桌面程序，并将 Python 引擎、MCP 服务和原生工具一起装入 Debian 包。输出在仓库根目录。发新版本时，同时核对[桌面项目](../src/DnaLinuxDesktop/DnaLinuxDesktop.csproj)中的 `Version` 和打包脚本的 Debian `Version` 字段。

```bash
bash packaging/build_deb.sh
python3 tests/test_version_package.py ./DNA-desktop-linux-install.deb
sha256sum ./DNA-desktop-linux-install.deb
```

版本管理包级测试不覆盖所有镜像格式。改了工具链或镜像引擎时，还应在专用测试环境运行[端到端测试](../tests/run_e2e_tests.py)。默认测试安装在 `/usr/local/DNA` 的程序；要验证刚构建的包，可先用 `dpkg-deb -x` 解开，再将 `DNA_TEST_INSTALL_PREFIX` 指向解包根目录，而不是其中的 `usr/local/DNA`。

发布前记录源码提交和安装包摘要。替换已有 Release 附件时，核对远端附件的 SHA-256 与本地一致；替换附件不会移动 Git 标签，不能据此把旧标签当作本次构建的源码版本。
