using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UEAssetConverterEditor
{
    /// <summary>UsmapDumper 插件当前状态：是否装了、模块是否与引擎匹配、要不要重编。</summary>
    public sealed class UeFbxPluginState
    {
        /// <summary>所选 .uproject 是否启用了 UsmapDumper 插件。</summary>
        public bool Installed;

        /// <summary>插件源码是否在工程 Plugins/UsmapDumper/Source 下（能自动重编）。</summary>
        public bool SourceAvailable;

        /// <summary>插件预编译模块（UnrealEditor-UsmapDumper.dll）是否存在。</summary>
        public bool ModulePresent;

        /// <summary>插件模块与引擎 BuildId 不一致（UE 会跳过该模块，-ExportFbx 不会执行）。</summary>
        public bool NeedsRebuild;

        public string PluginBuildId;
        public string EngineBuildId;
        public string PluginDir;

        /// <summary>可直接展示给用户的原因/下一步。</summary>
        public string Detail;
    }

    /// <summary>调用 UE 编辑器命令行执行 UsmapDumper 插件的批量 FBX 导出。</summary>
    public static class UeFbxExportLauncher
    {
        /// <summary>
        /// 检查 UsmapDumper 插件状态：工程是否启用、预编译模块是否存在、
        /// 模块 BuildId 是否和 UnrealEditor-Cmd 同一引擎（不一致时 UE 直接跳过模块，插件完全不会执行）。
        /// </summary>
        public static UeFbxPluginState InspectPlugin(string uproject, string editorCmd)
        {
            var state = new UeFbxPluginState();
            if (string.IsNullOrWhiteSpace(uproject) || !File.Exists(uproject))
            {
                state.Detail = "UE 工程文件不存在。";
                return state;
            }

            bool explicitlyDisabled = false;
            bool explicitlyEnabled = false;
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(uproject)))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("Plugins", out JsonElement plugins)
                        && plugins.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement item in plugins.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object
                                || !item.TryGetProperty("Name", out JsonElement name)
                                || !string.Equals(name.GetString(), "UsmapDumper", StringComparison.OrdinalIgnoreCase))
                                continue;

                            bool enabled = !item.TryGetProperty("Enabled", out JsonElement flag)
                                || flag.ValueKind != JsonValueKind.False;
                            if (enabled)
                                explicitlyEnabled = true;
                            else
                                explicitlyDisabled = true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                state.Detail = "读取 .uproject 失败：" + ex.Message;
                return state;
            }

            string projectDir = Path.GetDirectoryName(Path.GetFullPath(uproject));
            state.PluginDir = Path.Combine(projectDir ?? string.Empty, "Plugins", "UsmapDumper");
            string pluginDescriptor = Path.Combine(state.PluginDir, "UsmapDumper.uplugin");

            if (explicitlyDisabled || (!explicitlyEnabled && !File.Exists(pluginDescriptor)))
            {
                string hint = @"C:\Works\GitHubProjects\20260801\HundunWorld\HundunWorld.uproject";
                state.Detail = "所选 UE 工程没有启用 UsmapDumper 插件，-ExportFbx 不会被 UE 执行（只会空跑后退出）。\n"
                    + "请改用带 UsmapDumper 插件的 .uproject"
                    + (File.Exists(hint) ? "（例如 " + hint + "）" : "")
                    + "，或把该插件复制并启用到当前工程后再点「UE 导出 FBX」。";
                return state;
            }

            state.Installed = true;
            state.SourceAvailable = File.Exists(Path.Combine(state.PluginDir, "Source", "UsmapDumper", "UsmapDumper.Build.cs"));

            string moduleDir = Path.Combine(state.PluginDir, "Binaries", "Win64");
            string moduleDll = Path.Combine(moduleDir, "UnrealEditor-UsmapDumper.dll");
            state.ModulePresent = File.Exists(moduleDll);
            state.PluginBuildId = ReadBuildId(Path.Combine(moduleDir, "UnrealEditor.modules"));

            if (!string.IsNullOrWhiteSpace(editorCmd) && File.Exists(editorCmd))
            {
                string engineBin = Path.GetDirectoryName(Path.GetFullPath(editorCmd));
                state.EngineBuildId = ReadBuildId(Path.Combine(engineBin ?? string.Empty, "UnrealEditor.modules"));
            }

            if (!state.ModulePresent)
            {
                state.NeedsRebuild = true;
                state.Detail = "UsmapDumper 插件已安装但没有预编译模块（Binaries/Win64/UnrealEditor-UsmapDumper.dll 缺失），"
                    + "UE 加载插件会失败。";
                if (state.SourceAvailable)
                    state.Detail += "将先用工程里的插件源码自动重编。";
                else
                    state.Detail += "工程里也没有插件源码，请复制完整插件（含 Source）后再试。";
                return state;
            }

            if (!string.IsNullOrEmpty(state.EngineBuildId)
                && !string.IsNullOrEmpty(state.PluginBuildId)
                && !string.Equals(state.EngineBuildId, state.PluginBuildId, StringComparison.OrdinalIgnoreCase))
            {
                state.NeedsRebuild = true;
                state.Detail = "UsmapDumper 插件模块与当前 UE 引擎版本不匹配（插件 BuildId="
                    + state.PluginBuildId + "，引擎 BuildId=" + state.EngineBuildId + "），"
                    + "UE 会直接跳过该模块，-ExportFbx 不会执行。";
                if (state.SourceAvailable)
                    state.Detail += "将先用工程里的插件源码自动重编。";
                else
                    state.Detail += "工程里没有插件源码，需用对应 UE 版本重新编译插件。";
                return state;
            }

            state.Detail = "UsmapDumper 插件已就绪"
                + (string.IsNullOrEmpty(state.PluginBuildId) ? string.Empty : "（BuildId=" + state.PluginBuildId + "）") + "。";
            return state;
        }

        private static string ReadBuildId(string modulesFile)
        {
            try
            {
                if (!File.Exists(modulesFile))
                    return null;

                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(modulesFile)))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("BuildId", out JsonElement buildId))
                        return buildId.GetString();
                }
            }
            catch (Exception)
            {
                // 读不出来就当作未知，不阻塞导出（旧版本模块文件可能没有 BuildId）。
            }

            return null;
        }

        /// <summary>
        /// 用 UE 官方 Build.bat 重编工程编辑器目标（同时编译 Plugins/UsmapDumper 插件）。
        /// 仅在插件模块缺失或 BuildId 与引擎不匹配、且工程里有插件源码时调用。
        /// </summary>
        public static Task<int> RebuildPluginAsync(
            string editorCmd,
            string uproject,
            Action<string> log,
            CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(editorCmd) || !File.Exists(editorCmd))
                throw new FileNotFoundException("找不到 UnrealEditor-Cmd.exe：" + editorCmd);
            if (string.IsNullOrWhiteSpace(uproject) || !File.Exists(uproject))
                throw new FileNotFoundException("找不到 UE 工程 .uproject：" + uproject);

            string engineBin = Path.GetDirectoryName(Path.GetFullPath(editorCmd));
            string engineRoot = Path.GetFullPath(Path.Combine(engineBin ?? string.Empty, "..", ".."));
            string buildBat = Path.Combine(engineRoot, "Build", "BatchFiles", "Build.bat");
            if (!File.Exists(buildBat))
                throw new FileNotFoundException("找不到 UE 构建脚本：" + buildBat);

            string projectName = Path.GetFileNameWithoutExtension(uproject);
            string target = projectName + "Editor";
            string projectDir = Path.GetDirectoryName(Path.GetFullPath(uproject)) ?? Environment.CurrentDirectory;

            string arguments = "/c call \"" + buildBat + "\" " + target + " Win64 Development -Project=\"" + uproject
                + "\" -WaitMutex -NoHotReload";

            var startInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = projectDir,
            };

            log?.Invoke("重编 UsmapDumper 插件：" + buildBat + " " + target + " Win64 Development");

            return Task.Run(() =>
            {
                using (var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true })
                {
                    process.OutputDataReceived += (s, e) =>
                    {
                        if (!string.IsNullOrEmpty(e.Data) && LooksLikeBuildOutput(e.Data))
                            log?.Invoke("[UE Build] " + e.Data.Trim());
                    };
                    process.ErrorDataReceived += (s, e) =>
                    {
                        if (!string.IsNullOrEmpty(e.Data) && LooksLikeBuildOutput(e.Data))
                            log?.Invoke("[UE Build] " + e.Data.Trim());
                    };

                    if (!process.Start())
                        throw new InvalidOperationException("无法启动 UE 构建进程。");

                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();

                    while (!process.HasExited)
                    {
                        if (token.IsCancellationRequested)
                        {
                            try { process.Kill(true); } catch { }
                            break;
                        }

                        Thread.Sleep(300);
                    }

                    process.WaitForExit(5000);
                    return process.HasExited ? process.ExitCode : -1;
                }
            }, token);
        }

        private static bool LooksLikeBuildOutput(string line)
        {
            return line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("Result:", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("Building ", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("Compile [", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("Link [", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("UsmapDumper", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("Total execution time", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static Task<int> RunAsync(
            string editorCmd,
            string uproject,
            string contentPath,
            string mountPoint,
            string filter,
            string outputRoot,
            Action<string> log,
            CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(editorCmd) || !File.Exists(editorCmd))
                throw new FileNotFoundException("找不到 UnrealEditor-Cmd.exe：" + editorCmd
                    + "（请点「自动定位」按 UE 工程版本查找，或点「浏览」手动指定）");
            if (string.IsNullOrWhiteSpace(uproject) || !File.Exists(uproject))
                throw new FileNotFoundException("找不到 UE 工程 .uproject：" + uproject);

            Directory.CreateDirectory(outputRoot);

            // 参数全部加引号：内容目录可能含中文/空格（迅雷下载目录就是）。
            string args = "\"" + uproject + "\" -ExportFbx -unattended -nosplash -nullrhi -nopause"
                + " -Content=\"" + contentPath + "\""
                + " -Mount=\"" + mountPoint + "\""
                + " -Filter=\"" + filter + "\""
                + " -Output=\"" + outputRoot + "\"";

            var startInfo = new ProcessStartInfo
            {
                FileName = editorCmd,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(uproject) ?? Environment.CurrentDirectory,
            };

            return Task.Run(() =>
            {
                using (var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true })
                {
                    process.OutputDataReceived += (s, e) =>
                    {
                        if (!string.IsNullOrEmpty(e.Data) && LooksUseful(e.Data))
                            log?.Invoke("[UE] " + e.Data.Trim());
                    };
                    process.ErrorDataReceived += (s, e) =>
                    {
                        if (!string.IsNullOrEmpty(e.Data) && LooksUseful(e.Data))
                            log?.Invoke("[UE] " + e.Data.Trim());
                    };

                    if (!process.Start())
                        throw new InvalidOperationException("无法启动 UE 编辑器进程。");

                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();

                    while (!process.HasExited)
                    {
                        if (token.IsCancellationRequested)
                        {
                            try { process.Kill(true); } catch { }
                            break;
                        }

                        Thread.Sleep(300);
                    }

                    process.WaitForExit(5000);
                    return process.HasExited ? process.ExitCode : -1;
                }
            }, token);
        }

        /// <summary>UE 日志非常吵，只转发与导出/错误相关的行。</summary>
        private static bool LooksUseful(string line)
        {
            return line.IndexOf("FBX", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("UsmapDumper", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("Error:", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("Failed", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
