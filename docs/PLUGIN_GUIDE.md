# DNA-linux-desktop 插件配置与开发文档

## 1. 插件系统概述

**DNA-linux-desktop** 提供灵活的扩展插件机制，允许 Android ROM 开发者在不修改主程序的情况下，使用 Bash Shell、Python 或自定义可执行程序扩展解包/修改/打包自动化流程。

- **插件安装目录**：`~/.DNA/plugins/`（当前机器为 `/home/zhangweihan/.DNA/plugins/`）
- **每个插件占用独立子目录**：`~/.DNA/plugins/<插件目录名>/`
- **支持的插件格式**：
  1. **原生标准格式（推荐）**：`plugin.json` + 执行脚本（如 `run.sh` / `main.py`）
  2. **DNA-Android 兼容格式**：`index.xml`（兼容原 `KrScript` 风格的 `<action>` / `<param>` / `<set>`）
  3. **极简脚本格式**：目录内仅包含 `run.sh` 或 `main.py` 时也会被自动识别

---

## 2. 插件目录结构与打包规范

### 2.1 标准插件目录结构

```
my-awesome-plugin/
├── plugin.json          # 插件元数据与参数定义（推荐）
├── run.sh               # 入口执行脚本（或 main.py）
├── helper.py            # 可选：辅助脚本或资源文件
└── README.md            # 可选：说明文档
```

### 2.2 导入插件的两种方式

1. **压缩包导入（`.zip` 或 `.zip2`）**：
   - 将上述插件目录打包为 `my-awesome-plugin.zip`（支持压缩包顶层包含单个插件文件夹，也支持文件直接位于压缩包根目录）。
   - 在启动页点击 **「插件管理」→「导入插件包 (.zip/.zip2)」** 选择该文件即可自动解压并赋予脚本执行权限（`chmod +x`）。
2. **本地文件夹导入**：
   - 在启动页点击 **「插件管理」→「导入插件目录」**，直接选择插件所在文件夹即可复制到 `~/.DNA/plugins/`。

---

## 3. `plugin.json` 配置字段详解

### 3.1 顶层结构示例

```json
{
  "id": "rom-info-inspector",
  "name": "ROM 工程信息检测",
  "version": "1.0.0",
  "author": "YourName",
  "description": "扫描当前工程中的镜像格式与 build.prop 关键信息",
  "entry": "run.sh",
  "interpreter": "bash",
  "parameters": [
    {
      "name": "SHOW_BUILD_PROP",
      "label": "提取 build.prop 属性",
      "description": "勾选后自动检索已解包分区的 build.prop",
      "type": "checkbox",
      "default": "1",
      "required": false
    },
    {
      "name": "TARGET_MODE",
      "label": "扫描模式",
      "type": "select",
      "default": "fast",
      "options": [
        { "value": "fast", "label": "快速模式" },
        { "value": "full", "label": "深度扫描" }
      ]
    },
    {
      "name": "THREADS",
      "label": "并发线程数",
      "type": "slider",
      "min": 1,
      "max": 16,
      "default": "4"
    }
  ]
}
```

### 3.2 顶层字段说明

| 字段名 | 类型 | 必填 | 默认值 | 说明 |
|---|---|---|---|---|
| `id` | string | 否 | 目录名 | 插件唯一标识符，建议使用小写字母、数字和连字符 |
| `name` | string | 是 | 目录名 | 在 GUI 列表和下拉框中显示的插件名称 |
| `version` | string | 否 | `"1.0.0"` | 插件版本号 |
| `author` | string | 否 | `"Unknown"` | 插件作者 |
| `description` | string | 否 | `""` | 插件功能简介，选中插件时显示在第三栏 |
| `entry` | string | 是 | `"run.sh"` | 相对于插件目录的入口脚本路径（当 `interpreter` 不为 `inline` 时必填） |
| `interpreter` | string | 否 | `"bash"` | 解释器类型：`bash`、`sh`、`python3` 或 `inline` |
| `inline_command` | string | 否 | `null` | 当 `interpreter` 为 `"inline"` 时直接通过 `bash -c` 执行的命令 |
| `parameters` | array | 否 | `[]` | 动态表单参数列表，界面会自动渲染对应输入控件 |

### 3.3 `parameters` 参数控件类型说明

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

## 4. 运行时环境变量全表

当用户在二级活页点击 **「运行插件」→「开始执行」** 时，主程序会自动切换工作目录至该插件目录，并注入以下环境变量：

| 环境变量 | 示例值 | 说明 |
|---|---|---|
| `DNA_DIR` | `/home/zhangweihan/DNA` | 总工程根目录 |
| `DNA_PRO` | `/home/zhangweihan/DNA/DNA_HyperOS` | 当前选中的工程根目录 |
| `DNA_INPUT` | `/home/zhangweihan/DNA/DNA_HyperOS/input` | 当前工程输入镜像目录 (`input`) |
| `DNA_DECOMP` | `/home/zhangweihan/DNA/DNA_HyperOS/decomp` | 当前工程分解目录 (`decomp`，含 `decomp/config/`) |
| `DNA_DRO` | `/home/zhangweihan/DNA/DNA_HyperOS/decomp` | 兼容 DNA-Android 的解包目录变量（指向 `decomp`） |
| `DNA_OUT` | `/home/zhangweihan/DNA/DNA_HyperOS/out` | 当前工程合成输出目录 (`out`) |
| `DNA_PROJECT_NAME` | `DNA_HyperOS` | 当前工程文件夹名 |
| `DNA_CONFIG_DIR` | `/home/zhangweihan/.DNA` | 软件配置与插件根目录 |
| `DNA_TOOLS_DIR` | `/usr/local/DNA/tools` | 内置 x86_64 原生工具链目录 |
| `DNA_ENGINE` | `/usr/local/DNA/engine/dna_cli.py` | 核心 Python 引擎 CLI 路径 |
| `DNA_PLUGIN_DIR` | `/home/zhangweihan/.DNA/plugins/xxx` | 当前插件自身所在目录 |
| `PATH` | `/usr/local/DNA/tools:...` | 已前置内置工具链，可直接调用 `simg2img`、`lpmake`、`mkfs.erofs`、`magiskboot`、`brotli`、`zstd` 等 |
| `PYTHONUNBUFFERED` | `1` | 确保 Python `print()` 实时刷新到左侧终端日志栏 |
| `<自定义参数名>` | 由用户界面输入决定 | `parameters` 中定义的每一个参数值 |

---

## 5. 插件开发最佳实践与日志规范

1. **严禁屏蔽日志输出**：请勿在插件脚本中将关键命令重定向至 `> /dev/null` 或 `2>/dev/null`（除非是无关紧要的探测命令），这样所有运行输出都会实时呈现在左侧常驻终端日志窗口中，方便排查错误。
2. **使用正确的退出码**：脚本执行成功请返回 `exit 0`；失败请输出清晰错误信息并返回非零退出码（如 `exit 1`），GUI 会根据退出码在终端记录 `[OK]` 或 `[ERROR]` 状态。
3. **复用核心引擎能力**：插件内可以直接调用 `${DNA_ENGINE}` 执行镜像识别、解包或打包，例如：
   ```bash
   # 检测某个镜像类型
   img_type=$(python3 -u "${DNA_ENGINE}" gettype "${DNA_PRO}/system.img")
   echo "检测到 system.img 类型: ${img_type}"

   # 直接调用核心引擎打包指定目录为 EROFS
   python3 -u "${DNA_ENGINE}" repack system \
     --project "${DNA_PRO}" \
     --fs erofs --out-type img --erofs-mode lz4hc --erofs-level 8
   ```
4. **Python 插件建议开启 `flush=True`**：尽管主程序已注入 `PYTHONUNBUFFERED=1`，仍建议在关键进度打印时显式 `print("...", flush=True)`。

---

## 6. 完整开发示例

### 6.1 Bash Shell 插件示例（内置于 `examples/rom-info-inspector/`）

`plugin.json`：
```json
{
  "id": "rom-info-inspector",
  "name": "ROM 工程信息检测",
  "version": "1.0.0",
  "author": "DNA-linux-desktop",
  "description": "扫描当前工程目录中的镜像文件类型、已解包分区及 build.prop 关键信息。",
  "entry": "run.sh",
  "interpreter": "bash",
  "parameters": [
    {
      "name": "SHOW_BUILD_PROP",
      "label": "提取 build.prop 属性",
      "type": "checkbox",
      "default": "1"
    },
    {
      "name": "FILTER_KEY",
      "label": "属性过滤关键字",
      "type": "text",
      "default": ""
    }
  ]
}
```

### 6.2 Python 插件示例（批量移除系统预装 APK）

`plugin.json`：
```json
{
  "id": "debloat-helper",
  "name": "批量精简预装应用",
  "version": "1.0.0",
  "author": "ROM Dev",
  "description": "按包目录名列表精简已解包分区中的预装 APK（支持演练模式）",
  "entry": "main.py",
  "interpreter": "python3",
  "parameters": [
    {
      "name": "TARGET_PART",
      "label": "目标分区目录名",
      "type": "text",
      "default": "product",
      "required": true
    },
    {
      "name": "APP_LIST",
      "label": "应用目录名（逗号分隔）",
      "type": "text",
      "default": "DemoApp1,DemoApp2",
      "required": true
    },
    {
      "name": "DRY_RUN",
      "label": "仅预览不实际删除",
      "type": "checkbox",
      "default": "1"
    }
  ]
}
```

`main.py`：
```python
#!/usr/bin/env python3
import os, shutil

pro = os.environ["DNA_PRO"]
part = os.environ.get("TARGET_PART", "product").strip()
apps = [a.strip() for a in os.environ.get("APP_LIST", "").split(",") if a.strip()]
dry_run = os.environ.get("DRY_RUN", "1") == "1"

part_dir = os.path.join(pro, part)
if not os.path.isdir(part_dir):
    raise SystemExit(f"错误: 分区目录不存在 -> {part_dir}")

for sub in ("app", "priv-app", "data-app"):
    base = os.path.join(part_dir, sub)
    if not os.path.isdir(base):
        continue
    for app in apps:
        target = os.path.join(base, app)
        if os.path.isdir(target):
            if dry_run:
                print(f"[预览] 将删除: {target}", flush=True)
            else:
                shutil.rmtree(target)
                print(f"[已删除] {target}", flush=True)
print("精简扫描完成！", flush=True)
```

### 6.3 DNA-Android (`index.xml`) 兼容插件示例

原 `DNA-Android` 使用 KrScript XML 格式编写的插件（参见 `examples/legacy-xml-sample/index.xml`）无需重写即可直接放入 `~/.DNA/plugins/<名称>/index.xml` 或通过 `.zip2` 导入：

```xml
<?xml version="1.0" encoding="UTF-8"?>
<action>
    <title>兼容示例：统计工程文件数</title>
    <desc>演示 DNA-Android index.xml 插件在 DNA-linux-desktop 中的兼容运行</desc>
    <param name="TARGET_SUBDIR" label="子目录名（留空统计整个工程）" value="" />
    <set>
        DIR="${DNA_PRO}"
        if [ -n "${TARGET_SUBDIR}" ]; then
            DIR="${DNA_PRO}/${TARGET_SUBDIR}"
        fi
        echo "正在统计目录: ${DIR}"
        echo "文件总数: $(find "${DIR}" -type f | wc -l)"
    </set>
</action>
```

> **提示**：原 Android 插件若脚本中硬编码了 `/system/bin/sh` 或 `/sdcard/DNA`，建议改为使用环境变量 `${DNA_PRO}` 和 `${DNA_DIR}` 以获得最佳 Linux 兼容性。

---

## 7. 插件管理与运行操作流程

1. **安装插件**：启动 `DNA` → 主页点击 **「插件管理」** → 选择「导入插件包 (.zip/.zip2)」或「导入插件目录」。本仓库已在 `examples/rom-info-inspector.zip` 提供开箱即用的测试插件包。
2. **运行插件**：主页点击 **「选择工程」** 进入二级活页 → 第二栏点击 **「运行插件」** → 第三栏下拉选择目标插件并填写参数 → 点击底部 **「开始执行」**，右侧文件管理器会自动刷新，左侧日志终端实时打印完整执行日志。
3. **卸载插件**：返回主页 → 点击 **「插件管理」** → 勾选待删插件 → 点击 **「删除插件」** 即可彻底移除。
