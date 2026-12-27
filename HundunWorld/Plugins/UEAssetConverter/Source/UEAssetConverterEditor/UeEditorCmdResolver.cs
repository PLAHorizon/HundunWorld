// UE 编辑器命令行工具仅存在于 Windows；注册表 API 调用均有 try/catch 保护。
#pragma warning disable CA1416

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UEAssetConverterEditor
{
    /// <summary>一次 UnrealEditor-Cmd.exe 定位的结果。</summary>
    public sealed class UeEditorCmdResolution
    {
        public string Path;
        public string Source;
        public bool IsManual;
    }

    /// <summary>
    /// 按 .uproject 的 EngineAssociation 定位对应版本的 UnrealEditor-Cmd.exe。
    /// UE 可以装在任意目录（Epic 启动器把自定义安装位置登记在 HKCU\...\Builds），
    /// 因此绝不能把引擎写到固定路径；这里是唯一取数口。
    /// </summary>
    public static class UeEditorCmdResolver
    {
        private const string ExeName = "UnrealEditor-Cmd.exe";
        private static readonly Regex VersionRegex = new Regex(@"\b(\d+\.\d+)\b", RegexOptions.Compiled);

        public static UeEditorCmdResolution Resolve(string uproject, string configuredPath)
        {
            string manual = (configuredPath ?? string.Empty).Trim();
            if (manual.Length > 0 && File.Exists(manual))
                return Ok(Path.GetFullPath(manual), "手动指定", true);

            string association = ReadEngineAssociation(uproject);
            string version = ExtractVersion(association);

            // 源码构建或自定义引擎可以用绝对路径作为 EngineAssociation。
            if (!string.IsNullOrEmpty(association) && Path.IsPathRooted(association))
            {
                if (string.Equals(Path.GetFileName(association), ExeName, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(association))
                    return Ok(Path.GetFullPath(association), ".uproject 的 EngineAssociation", false);

                string direct = FromInstallDir(association);
                if (direct != null)
                    return Ok(direct, ".uproject 的 EngineAssociation", false);
            }

            string fromRegistry = FindInRegistry(version, out string registrySource);
            if (fromRegistry != null)
                return Ok(fromRegistry, registrySource, false);

            string fromRoots = FindInCommonRoots(version);
            if (fromRoots != null)
                return Ok(fromRoots, "常见安装目录", false);

            string fromPath = FindInEnvPath();
            if (fromPath != null)
                return Ok(fromPath, "系统 PATH", false);

            // 最后手段：用机器上已注册的其它 UE 版本，日志里会明示版本可能不一致。
            string any = FindAnyRegistered();
            if (any != null)
                return Ok(any, "机器上已注册的其它 UE 版本（与 .uproject 的 "
                    + (string.IsNullOrEmpty(association) ? "未知版本" : association) + " 不一致）", false);

            return null;
        }

        /// <summary>定位失败时给出可操作的诊断，而不是一句干巴巴的「找不到文件」。</summary>
        public static string DescribeFailure(string uproject, string configuredPath)
        {
            string association = ReadEngineAssociation(uproject);
            string version = ExtractVersion(association);
            string manual = (configuredPath ?? string.Empty).Trim();

            var lines = new List<string>();
            lines.Add("找不到 " + ExeName + "。");
            lines.Add("UE 工程：" + (string.IsNullOrEmpty(uproject) ? "（未填）" : uproject));
            lines.Add("EngineAssociation：" + (string.IsNullOrEmpty(association) ? "（读不到）" : association));
            if (manual.Length > 0)
                lines.Add("当前配置路径无效：" + manual);
            lines.Add("已查过 Epic 注册表（HKCU Builds / HKLM EpicGames）、常见安装目录与系统 PATH。");
            lines.Add("请点「自动定位」重新按工程版本查找，或点「浏览」手动指定 UnrealEditor-Cmd.exe。");
            return string.Join("\n", lines);
        }

        private static UeEditorCmdResolution Ok(string path, string source, bool isManual)
        {
            return new UeEditorCmdResolution { Path = path, Source = source, IsManual = isManual };
        }

        private static string ReadEngineAssociation(string uproject)
        {
            if (string.IsNullOrWhiteSpace(uproject) || !File.Exists(uproject))
                return null;

            try
            {
                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(uproject)))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("EngineAssociation", out JsonElement element)
                        && element.ValueKind == JsonValueKind.String)
                        return element.GetString();
                }
            }
            catch (Exception)
            {
                // .uproject 损坏时继续尝试注册表/常见目录。
            }

            return null;
        }

        private static string ExtractVersion(string association)
        {
            if (string.IsNullOrEmpty(association))
                return null;

            Match match = VersionRegex.Match(association);
            return match.Success ? match.Groups[1].Value : null;
        }

        private static string FromInstallDir(string installDir)
        {
            if (string.IsNullOrWhiteSpace(installDir))
                return null;

            string trimmed = installDir.Trim().TrimEnd('\\', '/');
            string[] candidates =
            {
                Path.Combine(trimmed, "Engine", "Binaries", "Win64", ExeName),
                Path.Combine(trimmed, "Binaries", "Win64", ExeName),
                Path.Combine(trimmed, ExeName),
            };

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }

            return null;
        }

        private static string FindInRegistry(string version, out string source)
        {
            source = null;

            // Epic 启动器把「自定义安装位置」登记在 HKCU\SOFTWARE\Epic Games\Unreal Engine\Builds，
            // 键名就是 EngineAssociation（例如 5.9），键值是引擎根目录。
            if (!string.IsNullOrEmpty(version))
            {
                TryRegistryBuilds(version, out string fromBuilds);
                if (fromBuilds != null)
                {
                    source = "Epic 注册表（HKCU Builds，" + version + "）";
                    return fromBuilds;
                }

                TryRegistryInstalled(Registry.LocalMachine, @"SOFTWARE\EpicGames\Unreal Engine", version, out string fromHklm);
                if (fromHklm != null)
                {
                    source = "Epic 注册表（HKLM，" + version + "）";
                    return fromHklm;
                }

                TryRegistryInstalled(Registry.CurrentUser, @"SOFTWARE\Epic Games\Unreal Engine", version, out string fromHkcu);
                if (fromHkcu != null)
                {
                    source = "Epic 注册表（HKCU，" + version + "）";
                    return fromHkcu;
                }
            }

            // EngineAssociation 不是纯版本号（如 5.9-Custom）时，用版本前缀再查一次。
            foreach (var root in EnumerateRegistryInstalls())
            {
                if (!string.IsNullOrEmpty(version) && root.Key != version)
                    continue;

                string exe = FromInstallDir(root.Value);
                if (exe != null)
                {
                    source = "Epic 注册表（" + root.Key + "，近似版本）";
                    return exe;
                }
            }

            return null;
        }

        private static bool TryRegistryBuilds(string version, out string exe)
        {
            exe = null;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Epic Games\Unreal Engine\Builds"))
                {
                    if (key == null)
                        return false;
                    object value = key.GetValue(version) ?? key.GetValue(version + "-Win64-Shipping");
                    exe = value == null ? null : FromInstallDir(value.ToString());
                    return exe != null;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryRegistryInstalled(RegistryKey hive, string basePath, string version, out string exe)
        {
            exe = null;
            try
            {
                using (RegistryKey key = hive.OpenSubKey(basePath + @"\" + version))
                {
                    object value = key == null ? null : key.GetValue("InstalledDirectory");
                    exe = value == null ? null : FromInstallDir(value.ToString());
                    return exe != null;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static List<KeyValuePair<string, string>> EnumerateRegistryInstalls()
        {
            var result = new List<KeyValuePair<string, string>>();
            CollectBuilds(result);
            CollectInstalledKeys(Registry.LocalMachine, @"SOFTWARE\EpicGames\Unreal Engine", result);
            CollectInstalledKeys(Registry.CurrentUser, @"SOFTWARE\Epic Games\Unreal Engine", result);
            return result;
        }

        private static void CollectBuilds(List<KeyValuePair<string, string>> result)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Epic Games\Unreal Engine\Builds"))
                {
                    if (key == null)
                        return;
                    foreach (string name in key.GetValueNames())
                    {
                        object value = key.GetValue(name);
                        if (value != null && !string.IsNullOrWhiteSpace(value.ToString()))
                            AddInstall(result, name, value.ToString());
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        private static void CollectInstalledKeys(RegistryKey hive, string path, List<KeyValuePair<string, string>> result)
        {
            try
            {
                using (RegistryKey parent = hive.OpenSubKey(path))
                {
                    if (parent == null)
                        return;
                    foreach (string name in parent.GetSubKeyNames())
                    {
                        using (RegistryKey child = parent.OpenSubKey(name))
                        {
                            object value = child == null ? null : child.GetValue("InstalledDirectory");
                            if (value != null && !string.IsNullOrWhiteSpace(value.ToString()))
                                AddInstall(result, name, value.ToString());
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        private static void AddInstall(List<KeyValuePair<string, string>> result, string version, string dir)
        {
            foreach (var existing in result)
            {
                if (string.Equals(existing.Value, dir, StringComparison.OrdinalIgnoreCase))
                    return;
            }
            result.Add(new KeyValuePair<string, string>(version, dir));
        }

        private static string FindInCommonRoots(string version)
        {
            var roots = new List<string>();
            AddRoot(roots, Environment.GetEnvironmentVariable("UE_ROOT"));
            AddRoot(roots, Environment.GetEnvironmentVariable("UNREAL_ENGINE_ROOT"));

            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            AddRoot(roots, programFiles == null ? null : Path.Combine(programFiles, "Epic Games"));
            AddRoot(roots, programFilesX86 == null ? null : Path.Combine(programFilesX86, "Epic Games"));
            AddRoot(roots, @"C:\Programs\Epic Games");
            AddRoot(roots, userProfile == null ? null : Path.Combine(userProfile, "Epic Games"));
            AddRoot(roots, @"D:\Epic Games");
            AddRoot(roots, @"E:\Epic Games");
            AddRoot(roots, @"D:\Program Files\Epic Games");

            foreach (string root in roots)
            {
                if (!Directory.Exists(root))
                    continue;

                if (!string.IsNullOrEmpty(version))
                {
                    string direct = FromInstallDir(Path.Combine(root, "UE_" + version));
                    if (direct != null)
                        return direct;
                }

                // 目录名不一定严格叫 UE_5.9（例如源码构建 UE5），再扫一层。
                string[] subdirs;
                try { subdirs = Directory.GetDirectories(root, "UE*", SearchOption.TopDirectoryOnly); }
                catch (Exception) { continue; }

                Array.Sort(subdirs, (a, b) => string.CompareOrdinal(b, a));
                foreach (string subdir in subdirs)
                {
                    string exe = FromInstallDir(subdir);
                    if (exe != null)
                        return exe;
                }
            }

            return null;
        }

        private static void AddRoot(List<string> roots, string root)
        {
            if (string.IsNullOrWhiteSpace(root))
                return;
            string full = Path.GetFullPath(root.Trim().TrimEnd('\\', '/'));
            if (!roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                roots.Add(full);
        }

        private static string FindInEnvPath()
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(pathEnv))
                return null;

            foreach (string dir in pathEnv.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir))
                    continue;
                string candidate = Path.Combine(dir.Trim().Trim('"'), ExeName);
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }

            return null;
        }

        private static string FindAnyRegistered()
        {
            var installs = EnumerateRegistryInstalls();
            installs.Sort((a, b) => string.CompareOrdinal(
                ExtractVersion(b.Key) ?? b.Key, ExtractVersion(a.Key) ?? a.Key));

            foreach (var install in installs)
            {
                string exe = FromInstallDir(install.Value);
                if (exe != null)
                    return exe;
            }

            return null;
        }
    }
}
