# DNA Desktop · Windows Python 插件开发指南

桌面端和 MCP 运行相同的本地 Python 3 插件。插件以当前用户身份运行，并不在沙箱内；只安装信任来源的代码。

## 最小插件与安装

创建一个 `rom-summary` 目录，根目录包含 `plugin.json` 与 `run.py`。以下例子仅打印当前工程及其输入镜像：

**plugin.json**

```json
{
  "id": "rom-summary",
  "name": "工程镜像列表",
  "version": "1.0.0",
  "description": "列出 input 中的镜像文件",
  "entry": "run.py",
  "interpreter": "python3",
  "parameters": [{"name": "PREFIX", "label": "文件名前缀", "type": "text", "default": ""}]
}
```

**run.py**

```python
import os
from pathlib import Path

print(os.environ["DNA_PROJECT_NAME"])
for image in sorted(Path(os.environ["DNA_INPUT"]).glob("*.img")):
    if image.name.startswith(os.environ.get("PREFIX", "")):
        print(image.name)
```

主页「插件管理」可导入本地目录，或使用 ZIP 格式的 `.zip` / `.zip2` 压缩包。文件可以直接位于压缩包根目录，也可以位于唯一的顶层目录。安装后的插件位于 `%USERPROFILE%/.DNA/plugins/<目录名>/`。打开工程，选择「运行插件」，填写参数并执行。有空格或中文的目录可直接使用。

## 入口规则与迁移

- 清单使用小写字段名。`entry` 默认为 `run.py`；如指定子目录，填写 `scripts/inspect.py` 等相对路径。文件必须存在、以 `.py` 结尾，不得经过符号链接或包含 `..`。`interpreter` 可以省略，若提供，只能为 `python3`。
- 没有 `plugin.json` 和 `index.xml` 时可使用插件根目录下的 `main.py`。已有 `plugin.json` 但内容不合法时，不会退回到该入口。
- 不再支持 Bash、其他自定义解释器、`inline_command` 或 `index.xml` 的 `<set>`。迁移旧插件时请将执行逻辑改写为 Python；在 `parameters` 中声明输入。单纯重命名 shell 文件不会转换其内容。
- 桌面端使用应用随附的 `python\python.exe` 以 UTF-8、无缓冲模式运行入口，工作目录为插件根目录。标准输出和标准错误进入日志；成功时返回 0，失败时返回非零。按参数列表调用工具，例如 `subprocess.run([sys.executable, os.environ["DNA_ENGINE"], "gettype", str(image)], check=True)`。
- `id` 和 `name` 缺省时使用目录名；`version` 默认为 `1.0.0`。可提供 `author`、`description` 和 `parameters`。完整示例为 `examples/rom-info-inspector/`，同名 ZIP 可直接导入。

## 参数类型

每个参数对象在插件运行时都会以**环境变量**形式注入（变量名为 `name` 字段值）：

| `type` | UI 渲染控件 | 传入脚本的环境变量值 | 附加字段 |
|---|---|---|---|
| `"text"` | 单行文本输入框 (`TextBox`) | 用户输入的字符串 | `default`, `required` |
| `"number"` | 文本输入框（数值） | 数值字符串 | `default`, `required` |
| `"file"` | 路径输入框 | 文件路径字符串 | `default`, `required` |
| `"checkbox"` | 复选框 (`CheckBox`) | 勾选为 `"1"`，未勾选为 `"0"` | `default` (`"1"` / `"0"`) |
| `"select"` | 下拉选择框 (`ComboBox`) | 选中项的 `option.value` | `options`: `[{value, label}]`, `default` |
| `"slider"` | 滑动条 (`Slider`) | 整数字符串 | `min`, `max`, `default` |

---

## 运行时环境变量

当用户在二级活页点击 **「运行插件」→「开始执行」** 时，主程序会自动切换工作目录至该插件目录，并注入以下环境变量：

| 环境变量 | 示例值 | 说明 |
|---|---|---|
| `DNA_DIR` | `%USERPROFILE%/DNA` | 总工程根目录 |
| `DNA_PRO` | `%USERPROFILE%/DNA/DNA_HyperOS` | 当前选中的工程根目录 |
| `DNA_INPUT` | `%USERPROFILE%/DNA/DNA_HyperOS/input` | 当前工程输入镜像目录 (`input`) |
| `DNA_DECOMP` | `%USERPROFILE%/DNA/DNA_HyperOS/decomp` | 当前工程分解目录 (`decomp`，含 `decomp/config/`) |
| `DNA_DRO` | `%USERPROFILE%/DNA/DNA_HyperOS/decomp` | 当前工程的解包目录，可用来定位待处理的分区文件 |
| `DNA_OUT` | `%USERPROFILE%/DNA/DNA_HyperOS/out` | 当前工程合成输出目录 (`out`) |
| `DNA_PROJECT_NAME` | `DNA_HyperOS` | 当前工程文件夹名 |
| `DNA_CONFIG_DIR` | `%USERPROFILE%/.DNA` | 软件配置与插件根目录 |
| `DNA_TOOLS_DIR` | `C:\Program Files\DNA Desktop/tools` | 内置 x86_64 原生工具链目录 |
| `DNA_ENGINE` | `C:\Program Files\DNA Desktop/engine/dna_cli.py` | 核心 Python 引擎 CLI 路径 |
| `DNA_PLUGIN_DIR` | `%USERPROFILE%/.DNA/plugins/xxx` | 当前插件自身所在目录 |
| `PATH` | `C:\Program Files\DNA Desktop\tools;…` | 已前置内置工具链，可直接调用 `simg2img`、`lpmake`、`mkfs.erofs`、`magiskboot`、`brotli`、`zstd` 等 |
| `PYTHONUNBUFFERED` | `1` | 确保 Python `print()` 实时刷新到左侧终端日志栏 |
| `<自定义参数名>` | 由用户界面输入决定 | `parameters` 中定义的每一个参数值 |


## Windows 插件移植

清单中的 `python3` 表示解释器类型。调用同一解释器下的子脚本时使用 `sys.executable`，拼接工程路径时使用 `pathlib.Path`。工具名带点号时应保留完整扩展名，例如 `mkfs.erofs.exe`。下面的代码在工具内部需要相对路径时也能保留工作目录。

```python
import os
import subprocess
from pathlib import Path

tool = Path(os.environ["DNA_TOOLS_DIR"]) / "zstd.exe"
subprocess.run([str(tool), "--version"], cwd=os.environ["DNA_PRO"], check=True)
```

已装应用和便携包的安装路径不同，插件应读取上表中的环境变量。示例插件位于仓库的 [rom-info-inspector](../examples/rom-info-inspector)，其 [ZIP](../examples/rom-info-inspector.zip) 可直接从主页导入。
