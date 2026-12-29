using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FlaxEditor;
using FlaxEditor.Windows;
using FlaxEngine;
using FlaxEngine.GUI;
using UEAssetConverter;
using EditorComboBox = FlaxEditor.GUI.ComboBox;

namespace UEAssetConverterEditor
{
    /// <summary>
    /// UE 资产转换器窗口。分区沿用工程里其它编辑器窗口的写法：
    /// 输入行（标签 + 输入框 + 紧跟它作用的按钮）→ 操作行 → 日志区。
    ///
    /// 三条贯穿全窗的口径：
    /// 1. 后台线程只做读包导中间件，Flax 的 Editor.Import 一律回主线程；
    /// 2. 每条资产的成败都单独记，一条失败不牵连整批；
    /// 3. 没产出 .flax 的一律标「部分成功/失败」，不拿「导出了中间文件」冒充转换成功。
    /// </summary>
    public sealed class UeAssetConverterWindow : EditorWindow
    {
        private const float RowHeight = 24.0f;
        private const float LabelWidth = 96.0f;
        private const float ButtonWidth = 96.0f;
        private const float Gap = 4.0f;
        private const float Padding = 10.0f;
        private const float MinFieldWidth = 160.0f;
        private const float MinLogHeight = 140.0f;

        private sealed class UiRow
        {
            public Label Title;
            public Control Field;
            public readonly List<Button> Buttons = new List<Button>();
            public float Height
            {
                get { return RowHeight + 2.0f; }
            }
        }

        private readonly List<UiRow> _rows = new List<UiRow>();
        private readonly object _logLock = new object();
        private readonly List<string> _pendingLog = new List<string>();

        private TextBox _contentRootBox;
        private TextBox _mappingsBox;
        private TextBox _aesBox;
        private TextBox _outputBox;
        private EditorComboBox _versionCombo;
        private EditorComboBox _scopeCombo;
        private EditorComboBox _sourceTypeCombo;
        private EditorComboBox _modelTargetCombo;
        private CheckBox _importBlendShapesCheck;
        private TextBox _ueProjectBox;
        private TextBox _ueEditorCmdBox;
        private TextBox _fbxOutputBox;
        private Label _statusLabel;
        private TextBox _logBox;

        private CancellationTokenSource _cancellation;
        private volatile bool _running;
        private string _lastLayoutSize = string.Empty;
        private string _statusText = "就绪";

        public UeAssetConverterWindow(Editor editor) : base(editor, true, ScrollBars.None)
        {
            Title = "UE 资产转换器";
            BuildGui();
            ApplySettings(UeConverterSettings.Load(UeEditorBridge.SettingsPath));
        }

        public static UeAssetConverterWindow ShowFor(Editor editor)
        {
            if (editor == null)
                return null;

            var window = new UeAssetConverterWindow(editor);
            window.Show();
            return window;
        }

        #region 界面搭建

        private void BuildGui()
        {
            _sourceTypeCombo = new EditorComboBox();
            _sourceTypeCombo.Items = new List<string> { "UE 资产 (.uasset)", "模型/贴图文件 (FBX·glTF·PNG…)" };
            _sourceTypeCombo.SelectedIndex = 0;
            _modelTargetCombo = new EditorComboBox();
            _modelTargetCombo.Items = new List<string> { "自动（按清单/特征识别）", "Model", "SkinnedModel", "动画" };
            _modelTargetCombo.SelectedIndex = 0;

            AddRow("源类型", _sourceTypeCombo,
                "UE 资产：读 .uasset 解包转换（受 cooked/映射影响）。模型/贴图文件：直接把 FBX/glTF/PNG 批量导入，最稳的一条路。");

            _contentRootBox = new TextBox();
            AddRow("源目录", _contentRootBox,
                "UE 资产模式填 Content 或 Paks 目录；文件模式填放着 FBX/glTF/PNG 的目录（会递归扫描）。",
                MakeButton("浏览目录", BrowseContentRootClicked, "选一个目录，选完自动填上"),
                MakeButton("开始转换", StartClicked, "按「源类型」与「范围」处理；已存在的同名 .flax 会被覆盖"));

            _mappingsBox = new TextBox();
            AddRow("映射文件", _mappingsBox,
                "可选的 .usmap。cooked 资产不带字段名，缺映射时网格/动画的属性读不出来；未 cook 的工程 Content 不需要它。",
                MakeButton("浏览文件", BrowseMappingsClicked, "选一个 .usmap 映射文件"),
                MakeButton("检查映射", ProbeMappingsClicked, "解析一遍映射文件，报告结构体/枚举数量"),
                MakeButton("清空", ClearMappingsClicked, "不使用映射（只有未 cook 的资产能读全）"));

            _aesBox = new TextBox();
            AddRow("AES 密钥", _aesBox,
                "可选，加密 pak 才需要。多个密钥用分号分隔，均为 hex。",
                MakeButton("停止", StopClicked, "停止当前这批，已产出的资产保留"));

            _versionCombo = new EditorComboBox();
            _versionCombo.Items = new List<string>(UeProviderOptions.EngineVersionNames);
            _versionCombo.SelectedIndex = 0;
            _scopeCombo = new EditorComboBox();
            _scopeCombo.Items = new List<string> { "全部可转换", "仅贴图", "仅网格", "仅动画" };
            _scopeCombo.SelectedIndex = 0;

            AddRow("引擎版本", _versionCombo, "源资产的 UE 版本。版本不对会解析失败或产出错数据，不确定就用「UE5 最新」。");
            AddRow("转换范围", _scopeCombo, "决定这一批只处理哪一类资产。");
            AddRow("模型导成", _modelTargetCombo,
                "只对「模型/贴图文件」模式下的模型文件生效：自动=按 UE 导出清单或文件特征选择静态模型/骨骼模型/动画，识别不了再依次尝试。");

            _importBlendShapesCheck = new CheckBox();
            AddRow("导入 Morph", _importBlendShapesCheck,
                "默认关闭。部分 UE FBX 开启 ImportBlendShapes 后会导致整个模型无产物；勾选后若失败，插件会自动关闭 morph 重试，保证网格本身能导入。");

            _outputBox = new TextBox { Text = "Content/UEImported" };
            AddRow("输出到", _outputBox,
                "Flax 资产目录（工程相对路径）。源包里的子目录会被镜像出来。",
                MakeButton("打开输出目录", OpenOutputClicked, "在资源管理器里打开输出目录"),
                MakeButton("打开中间目录", OpenIntermediateClicked, "PNG / glTF / psa 中间件所在目录"));

            _ueProjectBox = new TextBox();
            AddRow("UE 工程", _ueProjectBox,
                "含 UsmapDumper 插件的 .uproject。点「UE 导出 FBX」时会按它的 EngineAssociation 找到对应引擎的 UnrealEditor-Cmd。",
                MakeButton("浏览工程", BrowseUeProjectClicked, "选择 .uproject；换工程后会自动重定位 UE 编辑器"));

            _ueEditorCmdBox = new TextBox();
            AddRow("UE 编辑器", _ueEditorCmdBox,
                "UnrealEditor-Cmd.exe 路径。留空或失效时自动按 UE 工程版本从 Epic 注册表/常见安装目录定位，也可手动指定。",
                MakeButton("自动定位", AutoDetectEditorCmdClicked, "按 UE 工程的 EngineAssociation 重新查找 UnrealEditor-Cmd.exe"),
                MakeButton("浏览", BrowseEditorCmdClicked, "手动选择 UnrealEditor-Cmd.exe"));

            _fbxOutputBox = new TextBox();
            AddRow("FBX 导出目录", _fbxOutputBox,
                "UE 把网格/动画写到这里，随后 Flax 批量导入这里的 FBX。",
                MakeButton("UE 导出 FBX", ExportFbxClicked, "调用 UE 编辑器把源目录里的 StaticMesh/SkeletalMesh/AnimSequence 全部导出为 FBX（需要 UE 工程已安装 UsmapDumper 插件）"));

            _statusLabel = new Label { Text = _statusText };
            _statusLabel.Parent = this;
            _rows.Add(new UiRow { Field = _statusLabel });

            AddButtonRow(
                MakeButton("打开报告", OpenReportClicked, "打开上一批写出的 conversion-report.json"),
                MakeButton("复制日志", CopyLogClicked, "把日志全文放进剪贴板"),
                MakeButton("清空日志", ClearLogClicked, "只清界面日志，不动盘上任何文件"));

            _logBox = new TextBox { IsMultiline = true, IsReadOnly = true };
            _logBox.Parent = this;
            _logBox.Text = "两种源类型：\n"
                + "· UE 资产 (.uasset)：解包转换。贴图走嵌图/解码通路；网格与动画要求资产带渲染数据（cooked 或未裁剪的包），否则会明确报「跳过」并说明原因。\n"
                + "· 模型/贴图文件：把 FBX/glTF/PNG 批量导入成 .flax。这条通路不依赖 cooked 与 .usmap，网格与动画最稳。\n"
                + "自动模式会按 UE 导出清单、目录/文件名和 FBX 曲线特征区分静态/骨骼/动画；每条都回读真实类型，旧同名资产不会被误算成功。\n"
                + "UE 导出 FBX 会自动沿依赖把蓝图/动画蓝图/蒙太奇/混合空间/Chooser 引用的 AnimSequence 一起导出（蓝图里的动画不用手工挑）。\n"
                + "插件模块缺失或与引擎 BuildId 不匹配时，会先用工程里的 UsmapDumper 源码自动重编再导出。";
        }

        private Button MakeButton(string text, Action onClick, string tooltip)
        {
            var button = new Button
            {
                Text = text,
                TooltipText = tooltip,
            };
            button.Clicked += onClick;
            return button;
        }

        private void AddRow(string labelText, Control field, string tooltip, params Button[] buttons)
        {
            var label = new Label { Text = labelText, Parent = this };
            field.Parent = this;
            field.TooltipText = tooltip;

            var row = new UiRow { Title = label, Field = field };
            foreach (Button button in buttons)
            {
                button.Parent = this;
                row.Buttons.Add(button);
            }

            _rows.Add(row);
        }

        private void AddButtonRow(params Button[] buttons)
        {
            var row = new UiRow();
            foreach (Button button in buttons)
            {
                button.Parent = this;
                row.Buttons.Add(button);
            }

            _rows.Add(row);
        }

        /// <summary>
        /// 构造期窗口宽高为 0，非 TopLeft 锚的控件会按 0 尺寸算位置而不显示，
        /// 所以摆位必须等到有真实尺寸后再做。
        /// </summary>
        public override void OnUpdate()
        {
            base.OnUpdate();

            FlushLog();

            string size = Width + "x" + Height;
            if (size != _lastLayoutSize)
            {
                _lastLayoutSize = size;
                LayoutControls();
            }
        }

        private void LayoutControls()
        {
            float y = Padding;
            foreach (UiRow row in _rows)
            {
                bool isStatusRow = row.Title == null && row.Field is Label;

                if (isStatusRow)
                {
                    row.Field.Bounds = new Rectangle(Padding, y, Mathf.Max(MinFieldWidth, Width - 2.0f * Padding), RowHeight);
                    y += row.Height;
                    continue;
                }

                float buttonsWidth = row.Buttons.Count * (ButtonWidth + Gap);
                float fieldX = Padding + LabelWidth;
                float fieldWidth = Mathf.Max(MinFieldWidth, Width - fieldX - buttonsWidth - 2.0f * Padding);

                if (row.Title != null)
                    row.Title.Bounds = new Rectangle(Padding, y, LabelWidth - Gap, RowHeight);

                if (row.Field != null)
                    row.Field.Bounds = new Rectangle(fieldX, y, fieldWidth, RowHeight);

                float x = row.Field == null ? Padding : fieldX + fieldWidth + Gap;
                foreach (Button button in row.Buttons)
                {
                    button.Bounds = new Rectangle(x, y, ButtonWidth, RowHeight - 2.0f);
                    x += ButtonWidth + Gap;
                }

                y += row.Height;
            }

            float logTop = y + Gap;
            _logBox.Bounds = new Rectangle(Padding, logTop,
                Mathf.Max(MinFieldWidth, Width - 2.0f * Padding),
                Mathf.Max(MinLogHeight, Height - logTop - Padding));
        }

        #endregion

        #region 浏览

        private void BrowseContentRootClicked()
        {
            string picked;
            if (!TryPickFolder(_contentRootBox.Text, "选择 UE 内容目录", out picked))
                return;

            _contentRootBox.Text = picked;
            AppendLog("已选内容目录：" + picked);
            AutoDetectMappings(picked);
            SaveSettings();
        }

        /// <summary>
        /// 内容目录一确定就在它上下级找现成的 .usmap，找到就填上并自检一遍。
        /// cook 产物旁边、UE 工程根目录是最常见的落点；找不到也不报错——未 cook 的资产本就不需要映射。
        /// </summary>
        private void AutoDetectMappings(string contentRoot)
        {
            if (!string.IsNullOrWhiteSpace(_mappingsBox.Text))
                return;

            System.Collections.Generic.List<string> candidates = UeConverterSettings.DetectMappingCandidates(contentRoot);
            if (candidates.Count == 0)
            {
                AppendLog("目录附近没有 .usmap。若这批资产是 cook 产物，需要另配映射文件；未 cook 的工程 Content 不用配。");
                return;
            }

            _mappingsBox.Text = candidates[0];
            AppendLog("自动发现映射文件：" + candidates[0]);
            ProbeMappingsClicked();

            if (candidates.Count > 1)
                AppendLog("另外还找到 " + (candidates.Count - 1) + " 个 .usmap，需要换用请点「浏览文件」。");
        }

        private void ProbeMappingsClicked()
        {
            string path = (_mappingsBox.Text ?? string.Empty).Trim();
            if (path.Length == 0)
            {
                AppendLog("「映射文件」是空的。cook 产物才需要它；未 cook 的工程 Content 可以留空。");
                return;
            }

            UeMappingsProbeResult result = UeMappingsProbe.Inspect(path);
            AppendLog(result.Describe());
            SaveSettings();
        }

        private void BrowseMappingsClicked()
        {
            string[] files;
            if (FileSystem.ShowOpenFileDialog(OwnerWindow, null, "映射文件 (*.usmap)\0*.usmap\0所有文件 (*.*)\0*.*\0",
                    false, "选择 .usmap 映射文件", out files))
                return;

            if (files == null || files.Length == 0)
                return;

            _mappingsBox.Text = files[0];
            AppendLog("已选映射文件：" + files[0]);
            ProbeMappingsClicked();
            SaveSettings();
        }

        private void ClearMappingsClicked()
        {
            _mappingsBox.Text = string.Empty;
        }

        /// <summary>对话框返回值是 true = 取消（引擎里 result 先置 true，拿到结果才改 false）。</summary>
        private bool TryPickFolder(string initial, string title, out string folder)
        {
            folder = null;
            string start = string.IsNullOrEmpty(initial) || !Directory.Exists(initial)
                ? Globals.ProjectFolder
                : initial;

            string picked;
            if (FileSystem.ShowBrowseFolderDialog(OwnerWindow, start, title, out picked))
                return false;

            folder = picked;
            return !string.IsNullOrEmpty(picked);
        }

        private static FlaxEngine.Window OwnerWindow
        {
            get { return Editor.Instance != null ? Editor.Instance.Windows.MainWindow : null; }
        }

        #endregion

        #region 转换

        private void StartClicked()
        {
            if (_running)
            {
                AppendLog("上一批还在跑。要中止先点「停止」。");
                return;
            }

            string contentRoot = (_contentRootBox.Text ?? string.Empty).Trim();
            if (contentRoot.Length == 0)
            {
                AppendLog("「源目录」是空的。点它旁边的「浏览目录」选一个。");
                return;
            }

            if (!Directory.Exists(contentRoot))
            {
                AppendLog("源目录不存在：" + contentRoot);
                return;
            }

            string outputFolder = (_outputBox.Text ?? string.Empty).Trim();
            if (outputFolder.Length == 0)
            {
                AppendLog("「输出到」是空的，填一个 Content 下的目录（如 Content/UEImported）。");
                return;
            }

            bool fileMode = _sourceTypeCombo.SelectedIndex == 1;
            if (fileMode)
            {
                StartFileImport(contentRoot, outputFolder);
                return;
            }

            var request = new UeConversionRequest
            {
                Provider = new UeProviderOptions
                {
                    ContentRoot = contentRoot,
                    MappingsPath = EmptyToNull(_mappingsBox.Text),
                    EngineVersionName = _versionCombo.SelectedItem,
                    AesKey = _aesBox.Text,
                },
                OutputAssetFolder = outputFolder,
                Scope = (UeScopeFilter)Math.Max(0, _scopeCombo.SelectedIndex),
                Log = AppendLog,
                Progress = SetStatus,
            };

            _cancellation = new CancellationTokenSource();
            request.Token = _cancellation.Token;
            _running = true;

            SaveSettings();
            AppendLog("=== 开始：" + DateTime.Now.ToString("HH:mm:ss") + " ===");
            SetStatus("准备中…", 0f);

            Task.Run(async () =>
            {
                try
                {
                    UeBatchReport report = await UeConversionRunner.RunAsync(request);
                    AppendLog("=== 汇总：" + report.Summary + " ===");
                    SetStatus("完成：" + report.Summary, 1f);
                }
                catch (Exception ex)
                {
                    AppendLog("转换异常：" + ex.Message);
                    SetStatus("失败：" + ex.Message, 0f);
                }
                finally
                {
                    _running = false;
                    _cancellation = null;
                }
            });
        }

        /// <summary>
        /// 文件模式：把目录里的 FBX/glTF/PNG 批量导入。不经过 CUE4Parse，
        /// 所以不受 cooked / .usmap 限制 —— 这是网格与动画唯一稳定的通路。
        /// </summary>
        private void StartFileImport(string sourceFolder, string outputFolder)
        {
            int scope = Math.Max(0, _scopeCombo.SelectedIndex);
            var request = new UeFileImportRequest
            {
                SourceFolder = sourceFolder,
                OutputAssetFolder = outputFolder,
                ModelTarget = (UeModelTarget)Math.Max(0, _modelTargetCombo.SelectedIndex),
                ImportBlendShapes = _importBlendShapesCheck.Checked,
                Scope = (UeScopeFilter)scope,
                IncludeModels = scope == 0 || scope == 2 || scope == 3,
                IncludeTextures = scope == 0 || scope == 1,
                Log = AppendLog,
                Progress = SetStatus,
            };

            if (scope == 3 && request.ModelTarget == UeModelTarget.Auto)
                AppendLog("仅动画：自动模式会按 UE 清单、目录/文件名和 FBX 曲线特征挑出动画，并按 Animation 导入。");

            if (request.ModelTarget == UeModelTarget.Animation && scope != 3 && scope != 0)
                AppendLog("提示：「模型导成」强制为动画，但范围限制为网格/贴图，只有被选中的模型文件会按动画尝试。");

            _cancellation = new CancellationTokenSource();
            request.Token = _cancellation.Token;
            _running = true;

            SaveSettings();
            AppendLog("=== 开始（文件导入）：" + DateTime.Now.ToString("HH:mm:ss") + " ===");
            SetStatus("准备中…", 0f);

            Task.Run(async () =>
            {
                try
                {
                    UeBatchReport report = await UeFileImportRunner.RunAsync(request);
                    AppendLog("=== 汇总：" + report.Summary + " ===");
                    SetStatus("完成：" + report.Summary, 1f);
                }
                catch (Exception ex)
                {
                    AppendLog("文件导入异常：" + ex.Message);
                    SetStatus("失败：" + ex.Message, 0f);
                }
                finally
                {
                    _running = false;
                    _cancellation = null;
                }
            });
        }

        private void StopClicked()
        {
            CancellationTokenSource cancellation = _cancellation;
            if (!_running || cancellation == null)
            {
                AppendLog("当前没有在跑的任务。");
                return;
            }

            cancellation.Cancel();
            AppendLog("已请求停止：当前这一条会跑完，剩下的不再处理。");
        }

        private static string EmptyToNull(string text)
        {
            string value = (text ?? string.Empty).Trim();
            return value.Length == 0 ? null : value;
        }

        /// <summary>
        /// 从内容目录反推 UE 挂载点：...\Content\IdaFaber → /Game/IdaFaber；...\Content → /Game。
        /// 保持原挂载点是为了让包之间的相互引用还能解析。
        /// </summary>
        private static string DeriveMountPoint(string contentRoot)
        {
            string full = Path.GetFullPath(contentRoot).TrimEnd('\\', '/');
            var directory = new DirectoryInfo(full);
            if (string.Equals(directory.Name, "Content", StringComparison.OrdinalIgnoreCase))
                return "/Game";

            if (directory.Parent != null && string.Equals(directory.Parent.Name, "Content", StringComparison.OrdinalIgnoreCase))
                return "/Game/" + directory.Name;

            // 不是标准 Content 结构时用固定挂载点，至少保证包能被加载。
            return "/Game/UeExternal";
        }

        private void BrowseUeProjectClicked()
        {
            string[] files;
            if (FileSystem.ShowOpenFileDialog(OwnerWindow, null, "UE 工程 (*.uproject)\0*.uproject\0所有文件 (*.*)\0*.*\0",
                    false, "选择 .uproject", out files))
                return;

            if (files != null && files.Length > 0)
            {
                _ueProjectBox.Text = files[0];
                // 换工程往往意味着换引擎版本，重新定位，避免沿用旧的 UnrealEditor-Cmd.exe。
                ResolveEditorCmd(true);
                SaveSettings();
            }
        }

        private void BrowseEditorCmdClicked()
        {
            string[] files;
            if (FileSystem.ShowOpenFileDialog(OwnerWindow, null,
                    "UE 命令行编辑器 (UnrealEditor-Cmd.exe)\0UnrealEditor-Cmd.exe\0所有文件 (*.*)\0*.*\0",
                    false, "选择 UnrealEditor-Cmd.exe", out files))
                return;

            if (files != null && files.Length > 0)
            {
                _ueEditorCmdBox.Text = files[0];
                AppendLog("已手动指定 UE 编辑器：" + files[0]);
                SaveSettings();
            }
        }

        private void AutoDetectEditorCmdClicked()
        {
            ResolveEditorCmd(true);
            SaveSettings();
        }

        /// <summary>
        /// 取当前可用的 UnrealEditor-Cmd.exe：优先用户显式且有效的配置，否则按 .uproject 自动定位。
        /// 配置里写了旧引擎的失效路径（重装/搬家后常见）时自动回退到定位，不因此中断导出。
        /// </summary>
        private string ResolveEditorCmd(bool forceAutoDetect)
        {
            string uproject = (_ueProjectBox.Text ?? string.Empty).Trim();
            string configured = (_ueEditorCmdBox.Text ?? string.Empty).Trim();

            if (!forceAutoDetect && configured.Length > 0 && File.Exists(configured))
            {
                string manual = Path.GetFullPath(configured);
                if (manual != configured)
                    _ueEditorCmdBox.Text = manual;
                return manual;
            }

            UeEditorCmdResolution resolution = UeEditorCmdResolver.Resolve(
                uproject, forceAutoDetect ? null : configured);
            if (resolution == null)
            {
                AppendLog(UeEditorCmdResolver.DescribeFailure(uproject, configured));
                return null;
            }

            _ueEditorCmdBox.Text = resolution.Path;
            if (configured.Length > 0 && !File.Exists(configured))
                AppendLog("原配置的 UE 编辑器不存在，已自动改定位：" + resolution.Path);
            AppendLog("UE 编辑器（" + resolution.Source + "）：" + resolution.Path);
            return resolution.Path;
        }

        /// <summary>
        /// 调 UE 自己的导出器把网格/动画写成 FBX，输出目录随即成为文件模式的源目录。
        /// 这样即便 CUE4Parse 读不到几何（未 cook / 压缩流），只要 UE 编辑器能打开就能导出。
        /// </summary>
        private void ExportFbxClicked()
        {
            if (_running)
            {
                AppendLog("已有任务在跑，先点「停止」。");
                return;
            }

            string contentRoot = (_contentRootBox.Text ?? string.Empty).Trim();
            if (!Directory.Exists(contentRoot))
            {
                AppendLog("「源目录」不存在，无法作为 UE 的 Content 挂载：" + contentRoot);
                return;
            }

            string uproject = (_ueProjectBox.Text ?? string.Empty).Trim();
            if (uproject.Length == 0 || !File.Exists(uproject))
            {
                AppendLog("先在「UE 工程」里选择含 UsmapDumper 插件的 .uproject。");
                return;
            }

            string outputRoot = (_fbxOutputBox.Text ?? string.Empty).Trim();
            if (outputRoot.Length == 0)
            {
                AppendLog("「FBX 导出目录」不能为空。");
                return;
            }

            string editorCmd = ResolveEditorCmd(false);
            if (editorCmd == null)
                return;

            UeFbxPluginState pluginState = UeFbxExportLauncher.InspectPlugin(uproject, editorCmd);
            if (!pluginState.Installed)
            {
                AppendLog("UE 导出 FBX 无法启动：" + pluginState.Detail);
                SetStatus("FBX 导出失败：缺少 UsmapDumper 插件", 0f);
                return;
            }

            if (pluginState.NeedsRebuild && !pluginState.SourceAvailable)
            {
                AppendLog("UE 导出 FBX 无法启动：" + pluginState.Detail);
                SetStatus("FBX 导出失败：UsmapDumper 插件模块不可用", 0f);
                return;
            }

            if (pluginState.NeedsRebuild)
                AppendLog(pluginState.Detail);

            // 相对路径按 Flax 工程根解析，方便与 Flax 的 Saved 目录共用。
            if (!Path.IsPathRooted(outputRoot))
                outputRoot = Path.GetFullPath(Path.Combine(Globals.ProjectFolder, outputRoot));

            _cancellation = new CancellationTokenSource();
            _running = true;
            SaveSettings();

            AppendLog("=== 调用 UE 导出 FBX（会启动一个无界面 UE 编辑器，耗时几分钟）===");
            SetStatus(pluginState.NeedsRebuild ? "重编 UsmapDumper 插件…" : "UE 导出 FBX 中…", 0.03f);

            Task.Run(async () =>
            {
                try
                {
                    if (pluginState.NeedsRebuild)
                    {
                        int buildCode = await UeFbxExportLauncher.RebuildPluginAsync(
                            editorCmd, uproject, AppendLog, _cancellation.Token);
                        AppendLog("插件重编进程退出码 " + buildCode + "。");
                        if (buildCode != 0)
                        {
                            AppendLog("插件重编失败（退出码 " + buildCode + "），停止 UE 导出。可查看上方 [UE Build] 日志定位编译错误。");
                            SetStatus("FBX 导出失败：插件重编失败", 0f);
                            return;
                        }

                        UeFbxPluginState afterBuild = UeFbxExportLauncher.InspectPlugin(uproject, editorCmd);
                        if (afterBuild.NeedsRebuild)
                        {
                            AppendLog("重编后插件仍不可用：" + afterBuild.Detail);
                            SetStatus("FBX 导出失败：插件仍不可用", 0f);
                            return;
                        }
                        AppendLog("插件已重编：" + afterBuild.Detail);
                    }

                    SetStatus("UE 导出 FBX 中…", 0.1f);
                    int exitCode = await UeFbxExportLauncher.RunAsync(
                        editorCmd,
                        uproject,
                        contentRoot,
                        DeriveMountPoint(contentRoot),
                        DeriveMountPoint(contentRoot),
                        outputRoot,
                        AppendLog,
                        _cancellation.Token);

                    AppendLog("UE 进程退出码 " + exitCode + "（UE 即使导出成功也常返回 1，以日志里的『成功 N / 扫描 M』和 FBX 文件为准）。");

                    int fbxCount = Directory.Exists(outputRoot)
                        ? Directory.GetFiles(outputRoot, "*.fbx", SearchOption.AllDirectories).Length
                        : 0;
                    AppendLog("FBX 目录现有 " + fbxCount + " 个 .fbx：" + outputRoot);

                    if (fbxCount > 0)
                    {
                        UeFbxManifestBuilder.TryBuild(
                            contentRoot,
                            EmptyToNull(_mappingsBox.Text),
                            _versionCombo.SelectedItem,
                            _aesBox.Text,
                            DeriveMountPoint(contentRoot),
                            outputRoot,
                            AppendLog);
                    }

                    if (fbxCount > 0)
                    {
                        _contentRootBox.Text = outputRoot;
                        _sourceTypeCombo.SelectedIndex = 1;
                        _scopeCombo.SelectedIndex = 0;
                        _modelTargetCombo.SelectedIndex = 0;
                        AppendLog("已自动把「源目录」切到 FBX 输出目录、「源类型」切到文件模式、范围切到全部；点「开始转换」即可批量落成 .flax。");
                    }

                    SetStatus("FBX 导出完成，共 " + fbxCount + " 个", 1f);
                }
                catch (Exception ex)
                {
                    AppendLog("UE 导出 FBX 失败：" + ex.Message);
                    SetStatus("FBX 导出失败", 0f);
                }
                finally
                {
                    _running = false;
                    _cancellation = null;
                }
            });
        }

        #endregion

        #region 日志与状态

        /// <summary>把上次的填写放回各格（控件要先由 BuildGui 造出来，所以回填单独一步）。</summary>
        private void ApplySettings(UeConverterSettings settings)
        {
            if (settings == null)
                return;

            _contentRootBox.Text = settings.ContentRoot ?? string.Empty;
            _mappingsBox.Text = settings.MappingsPath ?? string.Empty;
            _aesBox.Text = settings.AesKey ?? string.Empty;
            _outputBox.Text = string.IsNullOrWhiteSpace(settings.OutputAssetFolder)
                ? "Content/UEImported"
                : settings.OutputAssetFolder;

            int versionIndex = Array.IndexOf(UeProviderOptions.EngineVersionNames, settings.EngineVersionName);
            _versionCombo.SelectedIndex = versionIndex >= 0 ? versionIndex : 0;

            _scopeCombo.SelectedIndex = settings.ScopeIndex >= 0 && settings.ScopeIndex < _scopeCombo.Items.Count
                ? settings.ScopeIndex
                : 0;

            _sourceTypeCombo.SelectedIndex = settings.SourceTypeIndex >= 0 && settings.SourceTypeIndex < _sourceTypeCombo.Items.Count
                ? settings.SourceTypeIndex
                : 0;

            _ueProjectBox.Text = settings.UeProjectPath ?? string.Empty;
            _ueEditorCmdBox.Text = settings.UeEditorCmdPath ?? string.Empty;
            // 配置为空或指向已搬走的旧引擎时，按 .uproject 版本自动定位并回填。
            ResolveEditorCmd(false);
            _fbxOutputBox.Text = string.IsNullOrWhiteSpace(settings.FbxExportFolder)
                ? @"Saved\UEAssetConverter\FbxFab"
                : settings.FbxExportFolder;

            _modelTargetCombo.SelectedIndex = settings.ModelTargetIndex >= 0 && settings.ModelTargetIndex < _modelTargetCombo.Items.Count
                ? settings.ModelTargetIndex
                : 0;
            _importBlendShapesCheck.Checked = settings.ImportBlendShapes;
        }

        private void SaveSettings()
        {
            try
            {
                var settings = new UeConverterSettings
                {
                    ContentRoot = (_contentRootBox.Text ?? string.Empty).Trim(),
                    MappingsPath = (_mappingsBox.Text ?? string.Empty).Trim(),
                    EngineVersionName = _versionCombo.SelectedItem,
                    OutputAssetFolder = (_outputBox.Text ?? string.Empty).Trim(),
                    AesKey = _aesBox.Text ?? string.Empty,
                    ScopeIndex = Math.Max(0, _scopeCombo.SelectedIndex),
                    SourceTypeIndex = Math.Max(0, _sourceTypeCombo.SelectedIndex),
                    ModelTargetIndex = Math.Max(0, _modelTargetCombo.SelectedIndex),
                    ImportBlendShapes = _importBlendShapesCheck.Checked,
                    UeProjectPath = (_ueProjectBox.Text ?? string.Empty).Trim(),
                    UeEditorCmdPath = (_ueEditorCmdBox.Text ?? string.Empty).Trim(),
                    FbxExportFolder = (_fbxOutputBox.Text ?? string.Empty).Trim(),
                };

                settings.Save(UeEditorBridge.SettingsPath);
            }
            catch (Exception ex)
            {
                AppendLog("配置保存失败：" + ex.Message);
            }
        }

        private void AppendLog(string line)
        {
            if (string.IsNullOrEmpty(line))
                return;

            lock (_logLock)
            {
                _pendingLog.Add(line);
            }
        }

        private void FlushLog()
        {
            List<string> lines;
            lock (_logLock)
            {
                if (_pendingLog.Count == 0)
                    return;

                lines = new List<string>(_pendingLog);
                _pendingLog.Clear();
            }

            var builder = new System.Text.StringBuilder(_logBox.Text ?? string.Empty);
            foreach (string line in lines)
            {
                if (builder.Length > 0)
                    builder.Append('\n');
                builder.Append(line);
            }

            _logBox.Text = builder.ToString();
        }

        private void SetStatus(string status, float progress)
        {
            _statusText = status + "（" + (int)(progress * 100.0f) + "%）";
            if (_statusLabel != null)
                _statusLabel.Text = _statusText;
        }

        private void CopyLogClicked()
        {
            Clipboard.Text = _logBox.Text ?? string.Empty;
            AppendLog("（日志已复制）");
        }

        private void ClearLogClicked()
        {
            _logBox.Text = string.Empty;
        }

        private void OpenOutputClicked()
        {
            string folder = (_outputBox.Text ?? string.Empty).Trim();
            if (folder.Length == 0)
            {
                AppendLog("「输出到」是空的。");
                return;
            }

            string path = UeEditorBridge.ToProjectFile(folder);
            string directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory))
            {
                AppendLog("解析不出输出目录：" + folder);
                return;
            }

            Directory.CreateDirectory(directory);
            FileSystem.ShowFileExplorer(directory);
        }

        private void OpenIntermediateClicked()
        {
            string directory = UeEditorBridge.IntermediateRoot;
            Directory.CreateDirectory(directory);
            FileSystem.ShowFileExplorer(directory);
        }

        private void OpenReportClicked()
        {
            string report = Path.Combine(UeEditorBridge.ReportRoot, "file-import-report.json");
            if (!File.Exists(report))
                report = Path.Combine(UeEditorBridge.ReportRoot, "conversion-report.json");
            if (!File.Exists(report))
            {
                AppendLog("还没有报告文件：" + report);
                return;
            }

            FileSystem.ShowFileExplorer(report);
        }

        #endregion

        public override void OnDestroy()
        {
            try
            {
                _cancellation?.Cancel();
            }
            catch (Exception)
            {
                // 销毁路径上取消失败无所谓，进程退出会一起收掉。
            }

            SaveSettings();
            base.OnDestroy();
        }
    }
}
