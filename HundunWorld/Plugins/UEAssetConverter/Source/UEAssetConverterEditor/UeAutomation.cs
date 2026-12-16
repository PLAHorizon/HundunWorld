using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FlaxEditor;
using FlaxEngine;
using UEAssetConverter;

namespace UEAssetConverterEditor
{
    /// <summary>
    /// 可选的文件触发式自动化入口，用于无界面批量验证/CI。
    ///
    /// 仅当 <c>Saved/UEAssetConverter/automation-request.json</c> 存在时执行一次，
    /// 完成后改名为 .done / .failed。正常打开编辑器不会自动转换任何资产。
    /// 请求字段：sourceFolder、outputAssetFolder、modelTarget（Auto/Model/SkinnedModel/Animation）、
    /// scope（AllConvertible/MeshesOnly/AnimationsOnly/TexturesOnly）、includeTextures、importBlendShapes。
    /// </summary>
    public static class UeAutomation
    {
        private static bool _running;

        public static void OnEditorUpdate()
        {
            if (_running || Editor.Instance == null)
                return;

            string requestPath = Path.Combine(UeEditorBridge.ReportRoot, "automation-request.json");
            if (!File.Exists(requestPath))
                return;

            _running = true;

            UeAutomationRequest request;
            try
            {
                string json = File.ReadAllText(requestPath);
                request = System.Text.Json.JsonSerializer.Deserialize<UeAutomationRequest>(json,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (request == null || string.IsNullOrWhiteSpace(request.SourceFolder))
                    throw new InvalidDataException("请求缺少 sourceFolder。");
            }
            catch (Exception ex)
            {
                FinishWithFailure(requestPath, "读取自动化请求失败：" + ex.Message);
                _running = false;
                return;
            }

            // 先把请求移走，避免编辑器重载脚本或下一帧重复执行。
            string claimedPath = requestPath + ".running";
            try
            {
                if (File.Exists(claimedPath))
                    File.Delete(claimedPath);
                File.Move(requestPath, claimedPath);
            }
            catch (Exception ex)
            {
                _running = false;
                Debug.Log("[UEAssetConverter] 无法认领自动化请求：" + ex.Message);
                return;
            }

            var importRequest = new UeFileImportRequest
            {
                SourceFolder = request.SourceFolder,
                OutputAssetFolder = string.IsNullOrWhiteSpace(request.OutputAssetFolder)
                    ? "Content/UEImported"
                    : request.OutputAssetFolder,
                ModelTarget = ParseEnum(request.ModelTarget, UeModelTarget.Auto),
                Scope = ParseEnum(request.Scope, UeScopeFilter.AllConvertible),
                IncludeModels = request.IncludeModels,
                IncludeTextures = request.IncludeTextures,
                ImportBlendShapes = request.ImportBlendShapes,
                Log = line => Debug.Log("[UEAssetConverter][Automation] " + line),
                Progress = (status, progress) => Debug.Log("[UEAssetConverter][Automation] " + (int)(progress * 100) + "% " + status),
                Token = CancellationToken.None,
            };

            Task.Run(async () =>
            {
                try
                {
                    UeBatchReport report = await UeFileImportRunner.RunAsync(importRequest);
                    string donePath = Path.Combine(UeEditorBridge.ReportRoot, "automation-result.json");
                    report.WriteJson(donePath);
                    if (File.Exists(claimedPath))
                        File.Delete(claimedPath);
                    Debug.Log("[UEAssetConverter][Automation] 完成：" + report.Summary + " → " + donePath);
                }
                catch (Exception ex)
                {
                    FinishWithFailure(claimedPath, ex.ToString());
                }
                finally
                {
                    _running = false;
                }
            });
        }

        private static T ParseEnum<T>(string value, T fallback) where T : struct
        {
            return Enum.TryParse(value, true, out T parsed) ? parsed : fallback;
        }

        private static void FinishWithFailure(string requestPath, string error)
        {
            try
            {
                string failedPath = requestPath + ".failed.txt";
                File.WriteAllText(failedPath, error);
                if (File.Exists(requestPath))
                    File.Delete(requestPath);
                Debug.LogError("[UEAssetConverter][Automation] " + error);
            }
            catch (Exception ex)
            {
                Debug.LogError("[UEAssetConverter][Automation] 写出失败结果时再次异常：" + ex.Message);
            }
        }
    }

    public sealed class UeAutomationRequest
    {
        public string SourceFolder { get; set; }
        public string OutputAssetFolder { get; set; } = "Content/UEImported";
        public string ModelTarget { get; set; } = "Auto";
        public string Scope { get; set; } = "AllConvertible";
        public bool IncludeModels { get; set; } = true;
        public bool IncludeTextures { get; set; }
        public bool ImportBlendShapes { get; set; }
    }
}
