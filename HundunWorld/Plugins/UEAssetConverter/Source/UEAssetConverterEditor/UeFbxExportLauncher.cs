using System;
using System.Diagnostics;
using System.IO;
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
                throw new FileNotFoundException("找不到 UnrealEditor-Cmd.exe：" + editorCmd);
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
