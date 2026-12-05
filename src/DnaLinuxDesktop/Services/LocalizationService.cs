using System.ComponentModel;

namespace DnaLinuxDesktop.Services;

public class LocalizationService : INotifyPropertyChanged
{
    public static LocalizationService Instance { get; } = new();

    private string _currentLanguage = "zh-CN";
    public string CurrentLanguage => _currentLanguage;

    public event PropertyChangedEventHandler? PropertyChanged;

    private static readonly Dictionary<string, (string Zh, string En)> Strings = new()
    {
        ["AppTitle"] = ("DNA-desktop-linux", "DNA-desktop-linux"),
        ["TerminalTitle"] = ("运行日志", "Terminal Log"),
        ["ClearLog"] = ("清空", "Clear"),
        ["CopyLog"] = ("复制", "Copy"),
        ["StopTask"] = ("停止", "Stop"),
        ["AutoScroll"] = ("自动滚动", "Auto-scroll"),
        ["TaskRunning"] = ("运行中", "Running"),
        ["TaskIdle"] = ("就绪", "Ready"),

        // Home 4 options + Settings
        ["SelectProject"] = ("选择工程", "Select Project"),
        ["NewProject"] = ("新建工程", "New Project"),
        ["DeleteProject"] = ("删除工程", "Delete Project"),
        ["PluginManager"] = ("插件管理", "Plugins"),
        ["Settings"] = ("设置", "Settings"),

        // Home Modals
        ["Confirm"] = ("确认", "Confirm"),
        ["Cancel"] = ("取消", "Cancel"),
        ["Close"] = ("关闭", "Close"),
        ["Refresh"] = ("刷新", "Refresh"),
        ["Create"] = ("创建", "Create"),
        ["DeleteSelected"] = ("删除", "Delete"),
        ["ProjectNamePrompt"] = ("工程名称", "Project Name"),
        ["ProjectNamePlaceholder"] = ("输入名称", "Enter name"),
        ["NoProjectsFound"] = ("暂无工程", "No projects"),
        ["AddPluginArchive"] = ("导入插件包", "Import Archive"),
        ["AddPluginFolder"] = ("导入目录", "Import Folder"),
        ["DeletePlugin"] = ("删除插件", "Delete"),
        ["NoPluginsFound"] = ("暂无插件", "No plugins"),

        // Settings
        ["Back"] = ("返回", "Back"),
        ["SettingsTitle"] = ("设置", "Settings"),
        ["AppearanceSection"] = ("外观与语言", "Appearance & Language"),
        ["ThemeLabel"] = ("主题", "Theme"),
        ["LanguageLabel"] = ("语言", "Language"),
        ["TerminalFontSizeLabel"] = ("终端字号", "Terminal Font Size"),
        ["DefaultsSection"] = ("默认参数", "Defaults"),
        ["DefaultBrLevelLabel"] = ("BR 压缩等级", "Brotli Level"),
        ["DefaultErofsModeLabel"] = ("EROFS 压缩方式", "EROFS Compressor"),
        ["DefaultErofsLevelLabel"] = ("EROFS 压缩等级", "EROFS Level"),
        ["DefaultZstdLevelLabel"] = ("ZSTD 压缩等级", "ZSTD Level"),
        ["DefaultSuperGroupLabel"] = ("动态分区簇名", "Super Group Name"),
        ["DefaultSuperSizeLabel"] = ("Super 大小 (GB)", "Super Size (GB)"),
        ["Ext4SparePercentLabel"] = ("EXT4/F2FS 预留空间", "EXT4/F2FS Spare"),
        ["EditorSection"] = ("编辑器", "Editor"),
        ["CreateTextBackupLabel"] = ("保存文本时生成 .bak 备份", "Create .bak backup on save"),
        ["PathsSection"] = ("目录", "Directories"),
        ["ChooseProjectBase"] = ("选择父目录…", "Choose parent folder…"),
        ["ProjectBaseHint"] = ("工程保存在所选目录下的 DNA 文件夹中，现有工程不会移动。", "Projects use the DNA folder inside the selected directory. Existing projects are not moved."),
        ["UnsafeProjectRoot"] = ("工程目录不能是符号链接，也不能位于配置目录内。", "The projects root cannot be a symbolic link or be inside the configuration directory."),
        ["LocalFolderRequired"] = ("请选择本地文件夹。", "Select a local folder."),
        ["ProjectsRootLabel"] = ("工程目录", "Projects Root"),
        ["ConfigDirLabel"] = ("配置目录", "Config Directory"),
        ["ResetDefaults"] = ("恢复默认", "Reset Defaults"),

        ["MenuVersions"] = ("版本管理", "Version history"),
        ["VerDeleteHistory"] = ("删除全部版本历史", "Delete all version history"),
        ["VerDeleteHistoryHint"] = ("将永久删除此项目的所有快照、分支和标签，无法撤销。仅删除 decomp/.git；当前 decomp 文件原样保留，包括未提交的更改或正在预览的版本。", "Permanently delete every snapshot, branch, and tag in this project? This cannot be undone. Only decomp/.git will be removed. All current decomp files stay exactly as they are, including uncommitted changes and any snapshot being previewed."),
        ["VerSetup"] = ("尚未启用版本管理", "Version history is not enabled"),
        ["VerSetupHint"] = ("仅保存 decomp 中的内容，不包括 input 或 out。创建初始快照可能需要额外磁盘空间；关闭窗口不会创建快照。", "Only decomp is tracked, not input or out. The initial snapshot needs disk space. Closing this window creates nothing."),
        ["VerInit"] = ("创建初始快照", "Create initial snapshot"),
        ["VerSwitch"] = ("切换分支", "Switch branch"),
        ["VerNewBranch"] = ("新建分支", "Create branch"),
        ["VerReturn"] = ("结束临时回退", "Finish temporary rollback"),
        ["VerHead"] = ("丢弃修改并返回", "Discard changes and return"),
        ["VerHeadHint"] = ("非临时回退时恢复到当前分支 HEAD；临时回退时回到回退前的快照并记录恢复提交。所有未提交的修改将丢失，新建且未提交的文件（包括被 Git 忽略的文件）也会删除。此操作不会创建备份。", "Restore branch HEAD, or during temporary rollback record a commit restoring the original snapshot. All uncommitted changes will be lost, including newly created and Git-ignored files. No backup will be made."),
        ["VerMinimize"] = ("最小化", "Minimize"),
        ["VerMaximize"] = ("最大化或还原", "Maximize or restore"),
        ["VerCommitChanges"] = ("所选提交的变更", "Selected commit changes"),
        ["VerBinaryDiff"] = ("二进制文件：仅显示大小和对象标识。", "Binary file: sizes and object IDs shown above."),
        ["VerLargeDiff"] = ("文件过大，不显示内容。", "File too large for a content preview."),
        ["VerMetadataDiff"] = ("仅文件元数据有变化。", "Only file metadata changed."),
        ["VerHistory"] = ("提交历史", "Commit history"),
        ["VerChanges"] = ("待提交文件", "Pending changes"),
        ["VerCommit"] = ("提交快照", "Commit snapshot"),
        ["VerDiff"] = ("查看差异", "View differences"),
        ["VerPreview"] = ("临时回退", "Temporary rollback"),
        ["VerRestore"] = ("永久回退", "Permanent rollback"),
        ["VerInitializing"] = ("正在创建首次快照。需要读取并保存 decomp 中的文件；大型 ROM 可能需要几分钟或更久。", "Creating the first snapshot. Reading and storing a large ROM may take several minutes or longer."),
        ["VerSaving"] = ("正在保存修改到本地快照…", "Saving changes to the local snapshot…"),
        ["VerProjectBusy"] = ("请等待当前工程操作完成后再试。", "Wait for the current project operation to finish, then try again."),
        ["VerLoading"] = ("正在读取，请稍候…", "Working\u2026"),
        ["VerPreviewing"] = ("临时回退中，原分支", "Temporary rollback; original branch"),
        ["VerMerging"] = ("合并尚未结束，请在 MCP 中处理", "Merge in progress; finish it in MCP"),
        ["VerDirty"] = ("有未提交修改", "Uncommitted changes"),
        ["VerClean"] = ("没有未提交修改", "No pending changes"),
        ["VerCommitHint"] = ("把当前 decomp 的修改记录到此分支。", "Record the current decomp changes on this branch."),
        ["VerTitle"] = ("提交标题（必填）", "Title (required)"),
        ["VerReason"] = ("修改原因或说明（可选）", "Reason or description (optional)"),
        ["VerBranchHint"] = ("基于当前版本创建一个本地分支。", "Create a local branch from the current revision."),
        ["VerBranchName"] = ("分支名称", "Branch name"),
        ["VerSwitchHint"] = ("将 decomp 切换为所选分支的内容。", "Replace the decomp contents with the selected branch."),
        ["VerReturnHint"] = ("恢复临时回退前的文件内容，在原分支新增恢复提交。历史记录保留不变。", "Restore the contents from before the temporary rollback and record a new commit on the original branch. No history is deleted."),
        ["VerPreviewHint"] = ("在当前分支新增补偿提交，使文件内容与所选快照相同。已有提交不会删除。完成后可点击「结束临时回退」。", "Append a compensating commit on the current branch with the selected snapshot’s contents. Existing commits are kept. Use Finish temporary rollback to restore the original contents."),
        ["VerRestoreHint"] = ("将当前分支和文件永久回退到所选祖先提交。该提交之后的记录将从当前分支历史中移除，不会创建恢复提交。", "Move the current branch and its files back to the selected ancestor. Later commits will be removed from this branch’s history. No recovery commit is created."),
        ["VerParent"] = ("默认基准", "Default base"),
        ["VerNoDiff"] = ("两个版本的文件内容相同。", "No file differences between these versions."),
        ["VerTruncated"] = ("差异内容已截断。", "Diff output truncated."),

        // Workspace Menu (Pane 2)
        ["MenuRunPlugin"] = ("运行插件", "Run Plugin"),
        ["MenuExtractGroup"] = ("分解菜单", "Unpack"),
        ["MenuExtractBin"] = ("分解bin", "Unpack bin"),
        ["MenuExtractBr"] = ("分解br", "Unpack br"),
        ["MenuExtractDat"] = ("分解dat", "Unpack dat"),
        ["MenuExtractImg"] = ("分解img", "Unpack img"),
        ["MenuExtractSuper"] = ("分解super", "Unpack super"),
        ["MenuRepackGroup"] = ("合成菜单", "Repack"),
        ["MenuRepackBr"] = ("合成br", "Pack br"),
        ["MenuRepackDat"] = ("合成dat", "Pack dat"),
        ["MenuRepackImg"] = ("合成img", "Pack img"),
        ["MenuRepackSuper"] = ("合成super", "Pack super"),
        ["MenuConvertGroup"] = ("格式转换", "Convert"),
        ["MenuImgSimg"] = ("img-simg", "img-simg"),
        ["MenuImgDatBr"] = ("img-dat-br转换", "img-dat-br"),
        ["MenuZstImg"] = ("zst-img互转", "zst-img"),
        ["MenuMergeSparse"] = ("合并sparse分段", "Merge Sparse"),

        // Action Details (Pane 3)
        ["Execute"] = ("执行", "Execute"),
        ["DeleteSource"] = ("删除源文件", "Delete source"),
        ["AutoExtractImg"] = ("自动分解提取的 IMG", "Auto-unpack IMG"),
        ["SelectAll"] = ("全选", "All"),
        ["SelectNone"] = ("取消", "None"),
        ["InvertSelection"] = ("反选", "Invert"),
        ["LocalExtract"] = ("本地", "Local"),
        ["CloudExtract"] = ("云端", "Cloud"),
        ["ChooseFile"] = ("浏览", "Browse"),
        ["ReadingPayload"] = ("正在读取 Payload 分区表…", "Reading Payload partition table…"),
        ["ParsePartitions"] = ("解析分区", "Parse"),
        ["SelectPartitions"] = ("选择分区", "Partitions"),
        ["PackMethod"] = ("打包方式", "Filesystem"),
        ["PartitionRw"] = ("分区读写", "Read / Write"),
        ["RwReadWrite"] = ("读写", "rw"),
        ["RwReadOnly"] = ("只读", "ro"),
        ["PackSize"] = ("打包大小", "Image Size"),
        ["SizeAuto"] = ("自动计算", "Auto"),
        ["SizeOriginal"] = ("原 img 大小", "Original"),
        ["PackFormat"] = ("打包格式", "Format"),
        ["FormatRaw"] = ("raw", "raw"),
        ["FormatSparse"] = ("sparse", "sparse"),
        ["CompressExt4"] = ("压缩镜像空间", "Shrink space"),
        ["ErofsMode"] = ("压缩方式", "Compressor"),
        ["ErofsLevel"] = ("压缩等级", "Level"),
        ["F2fsCompress"] = ("启用压缩", "Enable compression"),
        ["BrLevel"] = ("BR 压缩等级", "Brotli Level"),
        ["ZstdLevel"] = ("ZSTD 压缩等级", "ZSTD Level"),
        ["SuperType"] = ("分区类型", "Partition Type"),
        ["SuperSourceDir"] = ("合并路径", "Source Folder"),
        ["SourceFolderLabel"] = ("来源目录", "Source Folder"),
        ["SuperSizeGb"] = ("总大小 (GB)", "Total Size (GB)"),
        ["SuperGroup"] = ("动态分区簇名", "Group Name"),
        ["ConvertTarget"] = ("转换类型", "Target"),
        ["SelectFilesLabel"] = ("选择文件", "Files"),
        ["SelectDirsLabel"] = ("选择目录", "Directories"),
        ["SelectSuperFileLabel"] = ("Super 文件", "Super File"),
        ["SelectPluginLabel"] = ("选择插件", "Plugin"),

        // File Manager (Pane 4)
        ["FileManagerTitle"] = ("文件管理", "Files"),
        ["FmRoot"] = ("总目录", "Root"),
        ["FmCurrentProject"] = ("工程", "Project"),
        ["FmUp"] = ("上级", "Up"),
        ["FmNewFolder"] = ("新建目录", "New Dir"),
        ["FmImport"] = ("导入", "Import"),
        ["FmCopy"] = ("复制", "Copy"),
        ["FmMove"] = ("移动", "Move"),
        ["FmPaste"] = ("粘贴", "Paste"),
        ["FmDelete"] = ("删除", "Delete"),
        ["FmSymlink"] = ("软链接", "Symlink"),
        ["FmRename"] = ("重命名", "Rename"),
        ["FmRenamePrompt"] = ("新名称", "New Name"),
        ["FmOpenText"] = ("以文本打开", "Open as Text"),
        ["FmOpenArchive"] = ("以压缩包打开", "Open as Archive"),
        ["FmOpenDir"] = ("打开目录", "Open Folder"),
        ["FmLocateParent"] = ("定位所在目录", "Reveal in Folder"),
        ["FmSearchPlaceholder"] = ("搜索文件或文件夹...", "Search files or folders..."),
        ["FmSearch"] = ("搜索", "Search"),
        ["FmSearchRecursive"] = ("含子目录", "Subfolders"),
        ["FmClearSearch"] = ("退出搜索", "Clear"),
        ["FmNameCol"] = ("名称", "Name"),
        ["FmTypeCol"] = ("类型", "Type"),
        ["FmSizeCol"] = ("大小", "Size"),
        ["FmDateCol"] = ("修改时间", "Modified"),
        ["FmSymlinkLinkName"] = ("链接名", "Link Name"),
        ["FmSymlinkTarget"] = ("目标路径", "Target Path"),
        ["FmNewFolderPrompt"] = ("目录名称", "Folder Name"),
        ["FmConflictTitle"] = ("存在同名文件", "File Already Exists"),
        ["FmConflictOverwrite"] = ("替换", "Replace"),
        ["FmConflictKeepBoth"] = ("保留两个", "Keep Both"),
        ["FmConflictSkip"] = ("跳过", "Skip"),
        ["FmConflictApplyAll"] = ("后续同名冲突应用相同操作", "Apply to all remaining conflicts"),
    };

    public string this[string key]
    {
        get
        {
            if (Strings.TryGetValue(key, out var pair))
                return _currentLanguage == "en-US" ? pair.En : pair.Zh;
            return key;
        }
    }

    public void SetLanguage(string language)
    {
        var norm = language == "en-US" ? "en-US" : "zh-CN";
        if (_currentLanguage == norm)
            return;
        _currentLanguage = norm;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
