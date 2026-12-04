# DNA-desktop-windows MCP Server 使用文档

**DNA-desktop-windows** 内置零外部依赖的 **Model Context Protocol (MCP)** `stdio` 服务（JSON-RPC 2.0），供 **CC Switch**、Codex、Claude Code、Antigravity、OpenCode、Gemini CLI 等 AI 编程代理直接调用 ROM 工程管理、解包、打包、格式转换、沙箱文件/配置编辑、压缩包检查与插件执行能力。

---

## 1. 安装与启动命令

安装 `DNA-desktop-windows-x64.msi` 后会自动部署：

- MCP 服务主程序：`%ProgramFiles%\DNA Desktop\mcp\dna_mcp_server.py`
- 全局 `stdio` 启动器：`%ProgramFiles%\DNA Desktop\dna-mcp.cmd`
- CC Switch 一键安装脚本：`%ProgramFiles%\DNA Desktop\mcp\install_to_ccswitch.py`

### 通用 MCP 客户端配置 (`stdio`)

以下示例使用默认安装路径。客户端直接启动随附的 Python，在 `args` 中分别传入每个参数。

```json
{
  "mcpServers": {
    "DNA": {
      "type": "stdio",
      "command": "C:\\Program Files\\DNA Desktop\\python\\python.exe",
      "args": ["-B", "-s", "-X", "utf8", "-u", "C:\\Program Files\\DNA Desktop\\mcp\\dna_mcp_server.py"]
    }
  }
}
```

### 一键注册到 CC Switch

```powershell
$app = Join-Path $env:ProgramFiles 'DNA Desktop'
& "$app\python\python.exe" -B -s -X utf8 "$app\mcp\install_to_ccswitch.py" --apps codex,agy,opencode,dsh
```

脚本会自动先备份 `%USERPROFILE%\.cc-switch\cc-switch.db` 至 `%USERPROFILE%\.cc-switch\backups\`，注册 `DNA`（单一旧注册项会改名为 `DNA`；存在多个同名候选时停止，不覆盖现有配置）并校验数据库完整性；打开/刷新 CC Switch 的 MCP 管理页面即可自由切换各客户端开关。

---

## 2. 提供的 MCP 工具一览（27 个）

### 工程与设置

| 工具名 | 功能说明 |
|---|---|
| `dna_list_projects` | 列出 `%USERPROFILE%\DNA` 下全部 `DNA_*` 工程及 `input`/`decomp`/`out` 文件数量 |
| `dna_create_project` | 新建 `%USERPROFILE%\DNA\DNA_<名称>` 工程（防重名，自动创建 `input`/`decomp\config`/`out`） |
| `dna_delete_project` | 删除指定工程（强制要求 `confirm=true` 且严格限定于 `%USERPROFILE%\DNA\DNA_*`） |
| `dna_scan_project` | 扫描工程候选文件（`dir`/`img`/`logical_in`/`logical_out`/`simg_in`/`simg_out`/`super`/`br`/`dat`/`zst_img`/`out_zst_img`/`split_sparse`） |
| `dna_decomp_versions` | 管理当前工程的解包历史，支持查看状态、差异、回退、分支与标签，操作参数见下文 |
| `dna_get_settings` | 读取 `%USERPROFILE%\.DNA\settings.json` 配置 |
| `dna_update_settings` | 更新配置（含 `Ext4SparePercent` 1%–10%、压缩默认参数、Super 默认参数、`CreateTextBackup` 等） |

### 镜像检测与分解

| 工具名 | 功能说明 |
|---|---|
| `dna_get_image_type` | 检测镜像魔数类型（`ext`/`erofs`/`f2fs`/`super`/`sparse/*`/`kernel`/`vbmeta`） |
| `dna_list_payload` | 列出本地 `payload.bin`/OTA `.zip` 或云端 HTTP Range 链接内的分区 |
| `dna_extract_payload` | 提取本地/云端 `payload.bin` 分区至 `input\`（可选自动分解） |
| `dna_list_super` | 列出 raw/sparse `super.img` 分区与槽位类型（`VAB`/`AB`/`A-only`，忽略 0B 空槽） |
| `dna_extract_super` | 提取 `super.img` 逻辑分区至 `input\`（自动去 `_a`/`_b` 或保留双槽） |
| `dna_extract_image` | 分解 `.img`/`.new.dat.br`/`.new.dat`/`super.img`/`boot.img` 至 `decomp\` 并释放权限配置 |

### 镜像合成与格式转换

| 工具名 | 功能说明 |
|---|---|
| `dna_repack` | 打包 `decomp\` 分区为 `img`/`dat`/`br`（`ext4`/`erofs`/`f2fs`/Kernel，默认沿用设置中的 `Ext4SparePercent`） |
| `dna_make_super` | 从 `input\` 或 `out\` 合并逻辑分区镜像为 `out\super.img`（`VAB`/`AB`/`A`） |
| `dna_convert_img_simg` | `img-simg` raw ↔ sparse 无损互转（支持 `input`/`out`，原地安全替换） |
| `dna_convert_img_dat_br` | 逻辑分区镜像转为 `.new.dat` / `.new.dat.br`（支持 `input`/`out`） |
| `dna_convert_zst_img` | `.img` ↔ `.img.zst` 互转（支持 `input`/`out`） |
| `dna_merge_sparse` | 合并 `input\` 中的 Sparse 分段文件为 `out\<前缀>.img` |

### 沙箱文件管理、压缩包与插件

| 工具名 | 功能说明 |
|---|---|
| `dna_file_list` | 列出或递归通配符搜索 `%USERPROFILE%\DNA` 沙箱内的文件与目录 |
| `dna_file_read_text` | 读取 `%USERPROFILE%\DNA` 内文本/配置文件（支持 `start_line`/`end_line` 行号切片与二进制防误读拦截） |
| `dna_file_write_text` | 原子写入 `%USERPROFILE%\DNA` 内完整文本文件（拒绝覆盖软链接，默认遵循 `CreateTextBackup` 自动生成 `.bak`） |
| `dna_file_edit_text` | 对 `%USERPROFILE%\DNA` 内文本文件执行精确查找替换（原子写回 + `.bak` 备份，适合修改 `.prop`/`.xml`/`.rc`） |
| `dna_file_manage` | `%USERPROFILE%\DNA` 沙箱内文件操作：`mkdir` / `rename` / `copy` / `move` / `symlink` / `delete`（含同名冲突策略与 `confirm=true` 删除保护） |
| `dna_archive_inspect` | 检查、读取或安全提取 `%USERPROFILE%\DNA` 内任意 ZIP/APK/JAR/APEX/TAR 压缩包（防 ZIP/TAR-Slip 与恶意软链接） |
| `dna_list_plugins` | 列出 `%USERPROFILE%\.DNA\plugins\` 已安装插件 |
| `dna_run_plugin` | 在指定工程上下文中执行插件并注入参数环境变量 |

---

## 3. MCP 资源（Resources）

- `dna://settings` — 当前 `%USERPROFILE%\.DNA\settings.json`
- `dna://projects` — 当前 `%USERPROFILE%\DNA` 工程列表
- `dna://plugins` — 当前 `%USERPROFILE%\.DNA\plugins` 已安装插件列表

### 插件执行约定

`dna_run_plugin` 直接以 Python 3 运行入口文件：`plugin.json` 的 `entry` 默认为 `run.py`，可指定插件目录内不经过符号链接的相对 `.py` 路径。`interpreter` 可省略，若提供只能是 `python3`。无清单的 `main.py` 兼容旧版纯 Python 插件。旧版 `index.xml`、Shell 脚本和 `inline_command` 不会执行；请将逻辑迁移为 Python。仅可覆盖清单已声明的参数；参数通过环境变量传入，不会被当作命令解析。插件以当前账户权限运行，仅安装可信插件。

工程沙箱以 GUI 设置中的工程目录为准（默认 `%USERPROFILE%\DNA`）；下文和示例中的 `%USERPROFILE%\DNA` 表示默认位置。选择新父目录后，后续 MCP 请求使用其 `DNA\` 子目录。配置文件仍固定保存在 `%USERPROFILE%\.DNA\`。

### `dna_decomp_versions`：本地解包目录版本管理

Agent 操作工程时遵循 README「本地版本管理」中的[分支与提交约定](../README.md#agent-操作-rom-工程的约定)。

每次调用都传 `project`、`action`；其余字段按下表传入，不接受任意 Git 参数。先调用 `status`；仅当用户明确要为该工程启用版本管理时调用 `init`。未启用的工程不会因查询而创建仓库。版本管理范围为该工程的 `decomp\`，不包括 `input\` 或 `out\`。无推送、拉取或远程仓库操作。

| `action` | 参数（`?` 为可选） | 用途 |
|---|---|---|
| `status` / `init` | 无 / `message?` | 查看状态 / 建立本地基线 |
| `delete_history` | `confirm: true` | 仅在用户明确确认后永久删除该工程的本地版本历史，保留当前文件，不恢复任何版本 |
| `commit` / `log` | `message, reason?` / `limit?` | 保存修改 / 查看历史 |
| `branches` / `branch` / `switch` | 无 / `name` / `branch` | 列出、创建、切换本地分支 |
| `diff` | `base?, target?, path?, working?` | 比较历史提交；用 `working: true` 比较当前文件与基准提交（默认 HEAD，不传 target）。指定 `path` 查看单个文件的文本增删行或二进制摘要 |
| `preview` / `return` | `revision` / 无 | 在当前分支新增抵消提交，内容与所选快照一致 / 再提交一次以恢复首次临时回退前的内容；普通返回拒绝丢弃未提交修改 |
| `return_head` | `confirm: true` | 丢弃待提交的修改和新增文件，恢复当前分支最新提交；在临时回退中则恢复首次回退前的内容并记录返回提交。须事先获得用户明确确认。 |
| `rollback` | `revision, confirm: true` | 永久回退：将当前分支移到选中的祖先提交，从该分支历史移除后续提交，不创建抵消提交。不改动其他分支或标签。必须先取得用户明确确认 |
| `tags` / `tag` | 无 / `name, revision?` | 查看标签 / 标记本地版本 |
| `merge` | `branch, message?` | 把指定分支合入当前分支 |
| `resolve` | `path, choice` | 对一个冲突文件采用当前分支 `ours`、对方分支 `theirs` 或已手动编辑的 `working` 内容 |
| `merge_continue` / `merge_abort` | `message?` / 无 | 解决冲突后结束合并 / 放弃本次合并 |

示例：`{"project":"demo","action":"commit","message":"调整系统配置","reason":"记录修改前后的差异"}`。切换、预览、合并和回滚会改变磁盘上的解包文件。遇到错误，先检查 `status`，不要自动丢弃未提交更改。
