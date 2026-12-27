using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UEAssetConverterEditor
{
    /// <summary>调用 UE 编辑器命令行执行 UsmapDumper 插件的批量 FBX 导出。</summary>
    public static class UeFbxExportLauncher
    {
        /// <summary>UE 侧导出进度（stdout 行）。</summary>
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
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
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

        /// <summary>
        /// -ExportFbx 只有装了 UsmapDumper 插件的 UE 工程才认；否则 UE 只会启动后空跑退出。
        /// 工程内 Plugins/UsmapDumper 存在即默认启用，或在 .uproject 的 Plugins 里显式启用。
        /// </summary>
        public static bool HasFbxExportSupport(string uproject, out string detail)
        {
            detail = null;
            if (string.IsNullOrWhiteSpace(uproject) || !File.Exists(uproject))
            {
                detail = "UE 工程文件不存在。";
                return false;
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
                detail = "读取 .uproject 失败：" + ex.Message;
                return false;
            }

            if (!explicitlyDisabled)
            {
                string projectDir = Path.GetDirectoryName(Path.GetFullPath(uproject));
                string pluginDescriptor = Path.Combine(projectDir ?? string.Empty,
                    "Plugins", "UsmapDumper", "UsmapDumper.uplugin");
                if (explicitlyEnabled || File.Exists(pluginDescriptor))
                    return true;
            }

            string hint = @"C:\Works\GitHubProjects\20260801\HundunWorld\HundunWorld.uproject";
            detail = "所选 UE 工程没有启用 UsmapDumper 插件，-ExportFbx 不会被 UE 执行（只会空跑后退出）。\n"
                + "请改用带 UsmapDumper 插件的 .uproject"
                + (File.Exists(hint) ? "（例如 " + hint + "）" : "")
                + "，或把该插件复制并启用到当前工程后再点「UE 导出 FBX」。";
            return false;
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
