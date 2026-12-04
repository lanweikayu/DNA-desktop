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
        ["ProjectsRootLabel"] = ("工程目录", "Projects Root"),
        ["ConfigDirLabel"] = ("配置目录", "Config Directory"),
        ["ResetDefaults"] = ("恢复默认", "Reset Defaults"),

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
