using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using FlaxEngine;
using HundunAgent.Core;

namespace HundunAgent.Tools
{
    /// <summary>
    /// 只读导出模型 LOD 网格的顶点/索引数据到本地目录（positions.f32 / normals.f32 / uvs.f32 / indices.u32 + meta.json），
    /// 供外部工具（重新蒙皮、对齐分析等）读取。走 MeshAccessor.LoadMesh，不修改资产。
    /// </summary>
    public static class ModelMeshExportTool
    {
        public static void Register()
        {
            ToolRegistry.Register(new AgentToolDescriptor
            {
                Name = "model_export_mesh",
                Description = "只读：把 SkinnedModel/Model 的某级 LOD 网格几何导出为原始二进制（每个网格一组 positions.f32 / normals.f32 / uvs.f32 / indices.u32 与 meta.json）。" +
                              "不修改资产，不做续写；用于外部重新蒙皮/对齐分析。",
                InputSchemaJson = "{\"type\":\"object\",\"properties\":{" +
                                  "\"path\":{\"type\":\"string\",\"description\":\"模型资产路径或 Guid\"}," +
                                  "\"outDir\":{\"type\":\"string\",\"description\":\"导出目录（绝对路径，自动创建）\"}," +
                                  "\"lod\":{\"type\":\"integer\",\"description\":\"LOD 索引，默认 0\"}," +
                                  "\"meshIndex\":{\"type\":\"integer\",\"description\":\"只导出某个网格索引；缺省 -1 表示该 LOD 全部网格\"}}," +
                                  "\"required\":[\"path\",\"outDir\"]}",
                Dangerous = false,
                Execute = ExportAsync
            });
        }

        private static Task<object> ExportAsync(JsonElement args)
        {
            string pathArg = EditorUtils.GetString(args, "path", null);
            string outDir = EditorUtils.GetString(args, "outDir", null);
            int lodIndex = EditorUtils.GetInt(args, "lod", 0);
            int meshIndex = EditorUtils.GetInt(args, "meshIndex", -1);
            if (string.IsNullOrWhiteSpace(pathArg))
                throw new ArgumentException("缺少 path");
            if (string.IsNullOrWhiteSpace(outDir))
                throw new ArgumentException("缺少 outDir");

            string fullOut = Path.GetFullPath(outDir);
            Directory.CreateDirectory(fullOut);

            return MainThread.InvokeAsync<object>(() =>
            {
                string resolved = EditorUtils.ResolveAssetPath(pathArg);
                var model = EditorUtils.LoadAsset(resolved, 60000) as ModelBase;
                if (model == null)
                    throw new ArgumentException("资产加载失败或不是模型: " + resolved);

                int lodCount = model.LODsCount;
                int lod = Math.Clamp(lodIndex, 0, Math.Max(0, lodCount - 1));
                // 与 model_inspect 相同：用 GetMeshes 而不是 lods[idx].Meshes（后者重载后可能是空壳）
                model.GetMeshes(out MeshBase[] meshes, lod);
                if (meshes == null || meshes.Length == 0)
                    throw new InvalidOperationException("LOD " + lod + " 没有网格: " + resolved);

                var layoutRows = new List<object>();
                var gl = meshIndex >= 0 && meshIndex < meshes.Length ? meshes[meshIndex] : meshes[0];
                if (gl != null && gl.VertexLayout != null)
                {
                    var elements = gl.VertexLayout.Elements;
                    if (elements != null)
                    {
                        for (int e = 0; e < elements.Length; e++)
                        {
                            var el = elements[e];
                            layoutRows.Add(new
                            {
                                type = el.Type.ToString(),
                                format = el.Format.ToString(),
                                offset = el.Offset,
                            });
                        }
                    }
                }

                var exported = new List<object>();
                for (int m = 0; m < meshes.Length; m++)
                {
                    if (meshIndex >= 0 && m != meshIndex)
                        continue;
                    var mesh = meshes[m];
                    if (mesh == null)
                        continue;

                    string prefix = "mesh" + m;
                    var acc = new MeshAccessor();
                    MeshBufferType[] req = { MeshBufferType.Vertex0, MeshBufferType.Index };
                    bool failed = acc.LoadMesh(mesh, false, req);
                    if (failed)
                    {
                        exported.Add(new { mesh = m, ok = false, reason = "MeshAccessor.LoadMesh 失败", vertexCount = mesh.VertexCount });
                        continue;
                    }

                    Float3[] positions = acc.Positions;
                    Float3[] normals = acc.Normals;
                    Float2[] uvs = acc.TexCoords;
                    uint[] triangles = acc.Triangles;

                    int vertexCount = positions != null ? positions.Length : 0;
                    int indexCount = triangles != null ? triangles.Length : 0;
                    float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
                    float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

                    string posFile = prefix + "_positions.f32";
                    if (positions != null && vertexCount > 0)
                    {
                        using (var fs = new FileStream(Path.Combine(fullOut, posFile), FileMode.Create))
                        using (var bw = new BinaryWriter(fs))
                        {
                            for (int i = 0; i < vertexCount; i++)
                            {
                                var p = positions[i];
                                bw.Write(p.X);
                                bw.Write(p.Y);
                                bw.Write(p.Z);
                                if (p.X < minX) minX = p.X;
                                if (p.Y < minY) minY = p.Y;
                                if (p.Z < minZ) minZ = p.Z;
                                if (p.X > maxX) maxX = p.X;
                                if (p.Y > maxY) maxY = p.Y;
                                if (p.Z > maxZ) maxZ = p.Z;
                            }
                        }
                    }

                    string normFile = null;
                    if (normals != null && normals.Length > 0)
                    {
                        normFile = prefix + "_normals.f32";
                        using (var fs = new FileStream(Path.Combine(fullOut, normFile), FileMode.Create))
                        using (var bw = new BinaryWriter(fs))
                        {
                            int n = Math.Min(vertexCount, normals.Length);
                            for (int i = 0; i < n; i++)
                            {
                                var v = normals[i];
                                bw.Write(v.X);
                                bw.Write(v.Y);
                                bw.Write(v.Z);
                            }
                        }
                    }

                    string uvFile = null;
                    if (uvs != null && uvs.Length > 0)
                    {
                        uvFile = prefix + "_uvs.f32";
                        using (var fs = new FileStream(Path.Combine(fullOut, uvFile), FileMode.Create))
                        using (var bw = new BinaryWriter(fs))
                        {
                            int n = Math.Min(vertexCount, uvs.Length);
                            for (int i = 0; i < n; i++)
                            {
                                var v = uvs[i];
                                bw.Write(v.X);
                                bw.Write(v.Y);
                            }
                        }
                    }

                    string idxFile = prefix + "_indices.u32";
                    if (triangles != null && indexCount > 0)
                    {
                        using (var fs = new FileStream(Path.Combine(fullOut, idxFile), FileMode.Create))
                        using (var bw = new BinaryWriter(fs))
                        {
                            for (int i = 0; i < indexCount; i++)
                                bw.Write(triangles[i]);
                        }
                    }
                    else
                    {
                        idxFile = null;
                    }

                    exported.Add(new
                    {
                        mesh = m,
                        ok = true,
                        vertexCount,
                        indexCount,
                        triangleCount = indexCount / 3,
                        positionsFile = posFile,
                        normalsFile = normFile,
                        uvsFile = uvFile,
                        indicesFile = idxFile,
                        bounds = vertexCount > 0 ? new { min = new[] { minX, minY, minZ }, max = new[] { maxX, maxY, maxZ } } : null,
                    });
                }

                var meta = new Dictionary<string, object>
                {
                    ["path"] = model.Path ?? resolved,
                    ["id"] = model.ID.ToString(),
                    ["lod"] = lod,
                    ["lodCount"] = lodCount,
                    ["meshCount"] = meshes.Length,
                    ["outDir"] = fullOut,
                    ["vertexLayout"] = layoutRows,
                    ["meshes"] = exported,
                };
                string metaFile = Path.Combine(fullOut, "meta.json");
                File.WriteAllText(metaFile, JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));

                return new
                {
                    path = model.Path ?? resolved,
                    lod,
                    meshCount = meshes.Length,
                    metaFile,
                    meshes = exported,
                };
            });
        }
    }
}
