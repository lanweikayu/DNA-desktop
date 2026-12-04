# Windows F2FS 提取器

`f2fs_extract.exe` 基于 blackeangel/f2fs_unpacker 的 v1.3.0（提交 `e1db6d174c36d347d9f2fd1093457426936b12ae`），以 GPL-3.0 分发。DNA 在 2026-12-04 修改了 Windows 路径编码、Android 链接的导出方式，以及 F2FS 的行内扩展属性区和跨块扩展属性读取。补丁见 `windows.patch`。解包后的 uid、gid、mode、SELinux 标签和链接目标通过元数据交给 DNA 引擎。上游仓库为 <https://github.com/blackeangel/f2fs_unpacker>。

`f2fs-source.tar.gz` 随应用放在 `tools/licenses`。它包含应用上述补丁后的源代码、CMake 构建文件及参与链接的三个压缩库。LZ4、Zstandard、miniLZO 的来源提交分别为 `5ff839680134437dbf4678f3d0c7b371d84f4964`、`63779c798237346c2b245c546c40b72a5a5913fe`、`0083878c235a89ef96a009d1ff0b500f3a364e4b`。各项目原始许可证随源码提供。

### 在 Windows x64 重建

验证环境使用 CMake 3.31.6、Ninja 1.11.1 和 LLVM-MinGW 20251216 的 UCRT x86_64 发行包。LLVM-MinGW 压缩包 SHA-256 为 `2d96a4b758f7f8deaec5065833fe025aa53cfc5f704d0524002510984da0ccf4`。将工具链的 `bin`、CMake、Ninja 加入当前终端 PATH 后，在包含源码包的目录执行以下 PowerShell 命令。编译过程可以离线进行。[LLVM-MinGW 发行版](https://github.com/mstorsjo/llvm-mingw/releases/tag/20251216)

```powershell
New-Item -ItemType Directory -Path source
tar.exe -xzf f2fs-source.tar.gz -C source
$source = (Resolve-Path source).Path.Replace('\','/')
cmake -S $source -B build -G Ninja `
  -DCMAKE_BUILD_TYPE=Release `
  -DCMAKE_C_COMPILER=x86_64-w64-mingw32-clang `
  -DCMAKE_CXX_COMPILER=x86_64-w64-mingw32-clang++ `
  -DCMAKE_RC_COMPILER=x86_64-w64-mingw32-windres `
  '-DCMAKE_EXE_LINKER_FLAGS=-static -Wl,--no-insert-timestamp' `
  "-DFETCHCONTENT_SOURCE_DIR_LZ4_SRC=$source/deps/lz4" `
  "-DFETCHCONTENT_SOURCE_DIR_ZSTD_SRC=$source/deps/zstd" `
  "-DFETCHCONTENT_SOURCE_DIR_LZO_SRC=$source/deps/lzo" `
  -DFETCHCONTENT_FULLY_DISCONNECTED=ON
cmake --build build --target f2fs_extract --parallel
llvm-strip -o f2fs_extract.exe build/f2fs_extract.exe
```
