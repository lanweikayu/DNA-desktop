# Windows 工具来源

本目录记录镜像处理进程及它们加载的运行库。`windows-tools.lock.json` 列出了每个文件的来源、固定版本和 SHA-256。安装包使用 Windows x64 的 PE 可执行文件。部分工具通过随包的 `cygwin1.dll` 处理 POSIX 路径和 Android 软链接。

| 文件 | 二进制发行与源码 |
|---|---|
| brotli、busybox、cpio、zstd、cygwin1.dll | [MIO Kitchen 的固定提交](https://github.com/ColdWindScholar/MIO-KITCHEN-SOURCE/tree/b77b7ff17cfbbc8707445c9e6cea407cfc7f2564/bin/Windows/AMD64)、[Brotli](https://github.com/google/brotli)、[BusyBox for Windows](https://github.com/rmyorston/busybox-w32)、[GNU cpio](https://www.gnu.org/software/cpio/)、[Zstandard](https://github.com/facebook/zstd)、[Cygwin](https://cygwin.com/git/?p=newlib-cygwin.git) |
| img2simg、lpmake、make_ext4fs、mke2fs、e2fsdroid | 同一 MIO Kitchen 提交，[android-tools](https://github.com/nmeum/android-tools)、[make_ext4fs](https://github.com/anpaza/make_ext4fs)、[AOSP e2fsprogs](https://android.googlesource.com/platform/external/e2fsprogs/) |
| mkfs.erofs、extract.erofs、mkfs.f2fs、sload.f2fs、magiskboot | 同一 MIO Kitchen 提交，[EROFS 工具](https://github.com/sekaiacg/erofs-utils)、[Android F2FS 工具](https://android.googlesource.com/platform/external/f2fs-tools/)、[Magisk](https://github.com/topjohnwu/Magisk) |
| simg2img | [android-tools-static 36.0.1 的 Windows x86_64 发行包、对应源码包及依赖清单](https://github.com/meator/android-tools-static/releases/tag/36.0.1) |
| resize2fs、cyge2p-2.dll、cygext2fs-2.dll、cygcom_err-2.dll | [Cygwin e2fsprogs 1.44.5-1 源码包](https://mirrors.dotsrc.org/cygwin/x86_64/release/e2fsprogs/e2fsprogs-1.44.5-1-src.tar.xz) |
| cygintl-8.dll、cygiconv-2.dll、cyggcc_s-seh-1.dll | Cygwin [gettext 0.22.5](https://mirrors.dotsrc.org/cygwin/x86_64/release/gettext/)、[libiconv 1.17](https://mirrors.dotsrc.org/cygwin/x86_64/release/libiconv/)、[GCC 11.5](https://mirrors.dotsrc.org/cygwin/x86_64/release/gcc/) |
| f2fs_extract | DNA 修改版。[重建说明](BUILD.md)、同目录的 `f2fs-source.tar.gz` 和 `windows.patch` 提供源码与修改记录。 |

第三方组件沿用其各自许可证。包含库例外、双重授权和文件级版权声明的具体条款见本目录随附的文本及对应上游源码。
