using System;
using System.Diagnostics;
using System.IO;
using FlaxEngine;
using FlaxDebug = FlaxEngine.Debug;

namespace HundunWorld.Game.Services
{
    public enum GengDiClientEntry
    {
        Register,
        ForgotPassword
    }

    /// <summary>
    /// 耕地客户端（GengDi.exe）拉起器：按多级路径探测定位可执行文件，已在运行时提示切换而非重复启动。
    /// </summary>
    public static class GengDiClientLauncher
    {
        private const string LogPrefix = "[GengDiClientLauncher]";
        private const string ProcessName = "GengDi";
        private const string ExeName = "GengDi.exe";

        private const string AlreadyRunningMessage = "耕地客户端已在运行，请切换到耕地客户端窗口完成操作";
        private const string LaunchSuccessMessage = "已启动耕地客户端，请在客户端窗口中完成操作";
        private const string NotInstalledMessage = "未检测到耕地客户端，请先安装耕地客户端";

        public static bool TryLaunch(GengDiClientEntry entry, out string message)
        {
            try
            {
                FlaxDebug.Log($"{LogPrefix} 请求启动耕地客户端（入口：{DescribeEntry(entry)}）");

                if (IsAlreadyRunning())
                {
                    FlaxDebug.Log($"{LogPrefix} 检测到耕地客户端已在运行，跳过启动");
                    message = AlreadyRunningMessage;
                    return true;
                }

                string exePath = ResolveExePath();
                if (string.IsNullOrEmpty(exePath))
                {
                    FlaxDebug.LogWarning($"{LogPrefix} 未找到耕地客户端可执行文件");
                    message = NotInstalledMessage;
                    return false;
                }

                FlaxDebug.Log($"{LogPrefix} 找到耕地客户端：{exePath}");
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(exePath)
                });

                message = LaunchSuccessMessage;
                return true;
            }
            catch (Exception ex)
            {
                FlaxDebug.LogError($"{LogPrefix} 启动耕地客户端失败: {ex.Message}");
                message = $"启动耕地客户端失败：{ex.Message}";
                return false;
            }
        }

        private static string DescribeEntry(GengDiClientEntry entry)
        {
            return entry == GengDiClientEntry.Register ? "注册" : "找回密码";
        }

        private static bool IsAlreadyRunning()
        {
            try
            {
                return Process.GetProcessesByName(ProcessName).Length > 0;
            }
            catch (Exception ex)
            {
                FlaxDebug.LogWarning($"{LogPrefix} 检测运行实例失败: {ex.Message}");
                return false;
            }
        }

        private static string ResolveExePath()
        {
            // ① 环境变量显式指定
            string fromEnvironment = Environment.GetEnvironmentVariable("HUNDUNWORLD_GENGDI_EXE");
            if (IsExistingExe(fromEnvironment))
            {
                return fromEnvironment;
            }

            // ② 本地应用数据目录
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string localPath = Path.Combine(localAppData, "GengDi", ExeName);
            if (IsExistingExe(localPath))
            {
                return localPath;
            }

            // ③ 注册表卸载项
            string fromRegistry = ResolveFromRegistry();
            if (!string.IsNullOrEmpty(fromRegistry))
            {
                return fromRegistry;
            }

            // ④ 开发期兜底
            return ResolveFromDevelopmentFallback();
        }

        private static bool IsExistingExe(string path)
        {
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        }

        private static string ResolveFromRegistry()
        {
            try
            {
                using Microsoft.Win32.RegistryKey uninstall = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall == null)
                {
                    return null;
                }

                foreach (string subKeyName in uninstall.GetSubKeyNames())
                {
                    using Microsoft.Win32.RegistryKey subKey = uninstall.OpenSubKey(subKeyName);
                    if (subKey == null)
                    {
                        continue;
                    }

                    string displayIconPath = NormalizeDisplayIcon(subKey.GetValue("DisplayIcon") as string);
                    if (IsExistingExe(displayIconPath) &&
                        string.Equals(Path.GetFileName(displayIconPath), ExeName, StringComparison.OrdinalIgnoreCase))
                    {
                        return displayIconPath;
                    }

                    string installLocation = subKey.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(installLocation))
                    {
                        string candidate = Path.Combine(installLocation.Trim().Trim('"'), ExeName);
                        if (IsExistingExe(candidate))
                        {
                            return candidate;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                FlaxDebug.LogWarning($"{LogPrefix} 读取注册表失败: {ex.Message}");
            }

            return null;
        }

        private static string NormalizeDisplayIcon(string displayIcon)
        {
            if (string.IsNullOrWhiteSpace(displayIcon))
            {
                return null;
            }

            string value = displayIcon.Trim();
            int commaIndex = value.IndexOf(',');
            if (commaIndex >= 0)
            {
                value = value.Substring(0, commaIndex);
            }

            return value.Trim().Trim('"');
        }

        private static string ResolveFromDevelopmentFallback()
        {
            try
            {
                DirectoryInfo current = new DirectoryInfo(Directory.GetCurrentDirectory());
                for (int level = 0; level <= 3 && current != null; level++)
                {
                    string nestedCandidate = Path.Combine(current.FullName, "GengDi", ExeName);
                    if (IsExistingExe(nestedCandidate))
                    {
                        return nestedCandidate;
                    }

                    string buildCandidate = Path.Combine(
                        current.FullName, @"Horizon.Game.GengDi.PC\bin\Debug\net10.0", ExeName);
                    if (IsExistingExe(buildCandidate))
                    {
                        return buildCandidate;
                    }

                    current = current.Parent;
                }
            }
            catch (Exception ex)
            {
                FlaxDebug.LogWarning($"{LogPrefix} 探测开发路径失败: {ex.Message}");
            }

            return null;
        }
    }
}