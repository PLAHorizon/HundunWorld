using System;
using System.Collections.Generic;
using System.IO;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Map.Regions;

namespace PlanetRegionEditorEditor
{
    /// <summary>
    /// 编辑器控制器：文档读写、撤销/重做、所有会改动内容的操作都在这里过一遍。
    /// <para>界面层只读 <see cref="Catalog"/>、只调这里的方法；每次改动后自动重算分区，
    /// 区域集合 / 种子 / 面积 / 标识归属同步刷新。</para>
    /// </summary>
    public sealed class PlanetRegionEditorController
    {
        private const int MaxUndoDepth = 64;

        private readonly List<string> _undo = new List<string>();
        private readonly List<string> _redo = new List<string>();

        public PlanetRegionEditorController(string documentPath = null)
        {
            DocumentPath = string.IsNullOrWhiteSpace(documentPath) ? ResolveDocumentPath() : documentPath;
            Catalog = MapRegionCatalog.CreateEmpty();
        }

        public MapRegionCatalog Catalog { get; private set; }

        public string DocumentPath { get; }

        public bool Dirty { get; private set; }

        public string LastError { get; private set; } = "";

        public string LastAction { get; private set; } = "";

        /// <summary>文档内容或区域集合发生变化（界面刷新面板用）。</summary>
        public event Action Changed;

        public static string ResolveDocumentPath()
        {
            string root = Globals.ProjectFolder;
            if (string.IsNullOrEmpty(root)) root = AppContext.BaseDirectory;
            return Path.GetFullPath(Path.Combine(root, MapRegionCatalog.DefaultRelativePath));
        }

        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        // ── 读写 ─────────────────────────────────────────────────────────

        public bool LoadFromDisk()
        {
            if (File.Exists(DocumentPath))
            {
                if (!MapRegionCatalog.TryLoadFromFile(DocumentPath, out var catalog, out string error))
                {
                    LastError = "读取失败：" + error;
                    return false;
                }
                Catalog = catalog;
            }
            else
            {
                Catalog = MapRegionCatalog.CreateEmpty();
            }

            _undo.Clear();
            _redo.Clear();
            bool normalized = MapCurveIntersections.Normalize(Catalog.Document, Catalog.Document.GridLevel);
            if (normalized) Catalog.Rebuild();
            Dirty = normalized;
            LastError = "";
            LastAction = normalized
                ? "已载入并自动切割/合并交汇曲线（记得保存）"
                : "已载入 " + DocumentPath;
            Changed?.Invoke();
            return true;
        }

        public bool SaveToDisk()
        {
            try
            {
                Catalog.SaveToFile(DocumentPath);
                Dirty = false;
                LastError = "";
                LastAction = "已保存到 " + DocumentPath + "（旧文件备份为 .bak）";
                Changed?.Invoke();
                return true;
            }
            catch (Exception e)
            {
                LastError = "保存失败：" + e.Message;
                return false;
            }
        }

        // ── 撤销 / 重做 ──────────────────────────────────────────────────

        public void PushUndo()
        {
            _undo.Add(MapRegionJson.Serialize(Catalog.Document));
            if (_undo.Count > MaxUndoDepth) _undo.RemoveAt(0);
            _redo.Clear();
        }

        public bool Undo()
        {
            if (_undo.Count == 0) return false;
            _redo.Add(MapRegionJson.Serialize(Catalog.Document));
            string snapshot = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            Restore(snapshot, "已撤销");
            return true;
        }

        public bool Redo()
        {
            if (_redo.Count == 0) return false;
            _undo.Add(MapRegionJson.Serialize(Catalog.Document));
            string snapshot = _redo[_redo.Count - 1];
            _redo.RemoveAt(_redo.Count - 1);
            Restore(snapshot, "已重做");
            return true;
        }

        private void Restore(string snapshot, string action)
        {
            var document = MapRegionJson.DeserializeOrEmpty(snapshot);
            Catalog = MapRegionCatalog.FromDocument(document);
            Dirty = true;
            LastError = "";
            LastAction = action;
            Changed?.Invoke();
        }

        // ── 曲线操作 ─────────────────────────────────────────────────────

        public MapCurve AddCurve(IReadOnlyList<MapGeoPoint> points, bool closed, bool smooth = true, string name = "")
        {
            PushUndo();
            var curve = MapRegionDocumentOps.AddCurve(Catalog.Document, points, closed, smooth, name);
            RebuildAfterEdit(curve.Closed ? "已新增闭环曲线" : "已新增开放曲线");
            return curve;
        }

        public bool RemoveCurve(int curveId)
        {
            PushUndo();
            if (!MapRegionDocumentOps.RemoveCurve(Catalog.Document, curveId))
            {
                DropLastUndo();
                return false;
            }
            RebuildAfterEdit("已删除曲线（两侧区域合并）");
            return true;
        }

        public bool MoveCurvePoint(int curveId, int pointIndex, double lat, double lon)
        {
            var curve = Catalog.Document.FindCurve(curveId);
            if (curve == null || pointIndex < 0 || pointIndex >= curve.Points.Count) return false;

            PushUndo();
            // 共用节点（多条曲线端点重合处）一起移动，保证打断后的曲线始终相连
            MapRegionDocumentOps.MoveCurvePoint(Catalog.Document, curveId, pointIndex, lat, lon);
            RebuildAfterEdit("已移动曲线控制点");
            return true;
        }

        public bool InsertCurvePoint(int curveId, int insertIndex, double lat, double lon)
        {
            var curve = Catalog.Document.FindCurve(curveId);
            if (curve == null) return false;

            PushUndo();
            int index = Math.Clamp(insertIndex, 0, curve.Points.Count);
            curve.Points.Insert(index, new MapGeoPoint(lat, lon));
            RebuildAfterEdit("已插入曲线控制点");
            return true;
        }

        public bool RemoveCurvePoint(int curveId, int pointIndex)
        {
            var curve = Catalog.Document.FindCurve(curveId);
            if (curve == null || pointIndex < 0 || pointIndex >= curve.Points.Count) return false;
            int minPoints = curve.Closed ? 3 : 2;
            if (curve.Points.Count <= minPoints)
            {
                LastError = $"曲线至少保留 {minPoints} 个控制点（不够就先删整条曲线）";
                return false;
            }

            PushUndo();
            curve.Points.RemoveAt(pointIndex);
            RebuildAfterEdit("已删除曲线控制点");
            return true;
        }

        public bool SetCurveClosed(int curveId, bool closed)
        {
            var curve = Catalog.Document.FindCurve(curveId);
            if (curve == null) return false;
            if (curve.Shared && closed)
            {
                LastError = "共用曲线段不能改为闭环";
                return false;
            }
            if (closed && curve.Points.Count < 3)
            {
                LastError = "闭环曲线至少需要 3 个控制点";
                return false;
            }

            PushUndo();
            curve.Closed = closed;
            RebuildAfterEdit(closed ? "已闭合曲线" : "已打开曲线");
            return true;
        }

        public bool SetCurveSmooth(int curveId, bool smooth)
        {
            var curve = Catalog.Document.FindCurve(curveId);
            if (curve == null) return false;

            PushUndo();
            curve.Smooth = smooth;
            RebuildAfterEdit(smooth ? "已切换为平滑曲线" : "已切换为折线");
            return true;
        }

        public bool RenameCurve(int curveId, string name)
        {
            var curve = Catalog.Document.FindCurve(curveId);
            if (curve == null) return false;

            PushUndo();
            curve.Name = name ?? "";
            MarkEdited("已修改曲线名称");
            return true;
        }

        // ── 标识操作 ─────────────────────────────────────────────────────

        public MapMarker AddMarker(in PlanetVector3 direction, MapMarkerKind kind, string name = "")
        {
            PushUndo();
            string finalName = string.IsNullOrWhiteSpace(name) ? MapMarkerKindNames.Name(kind) : name;
            var marker = MapRegionDocumentOps.AddMarker(Catalog.Document, Catalog, direction, kind, finalName);
            if (marker == null)
            {
                DropLastUndo();
                LastError = "该位置不在任何区域内，无法放置标识";
                return null;
            }
            MarkEdited("已放置标识：" + finalName);
            return marker;
        }

        public bool RemoveMarker(int markerId)
        {
            PushUndo();
            if (!MapRegionDocumentOps.RemoveMarker(Catalog.Document, markerId))
            {
                DropLastUndo();
                return false;
            }
            MarkEdited("已删除标识");
            return true;
        }

        public bool MoveMarker(int markerId, in PlanetVector3 direction)
        {
            PushUndo();
            if (!MapRegionDocumentOps.MoveMarker(Catalog.Document, Catalog, markerId, direction))
            {
                DropLastUndo();
                return false;
            }
            MarkEdited("已移动标识");
            return true;
        }

        public bool SetMarkerProperties(int markerId, MapMarkerKind kind, string name, string note,
                                        string extra, bool showOnMinimap, bool showOnWorldMap)
        {
            var marker = Catalog.Document.FindMarker(markerId);
            if (marker == null) return false;

            PushUndo();
            marker.Kind = kind;
            marker.Name = name ?? "";
            marker.Note = note ?? "";
            marker.Extra = extra ?? "";
            marker.ShowOnMinimap = showOnMinimap;
            marker.ShowOnWorldMap = showOnWorldMap;
            MarkEdited("已更新标识属性");
            return true;
        }

        // ── 区域属性 ─────────────────────────────────────────────────────

        public bool SetRegionProperties(int regionId, string name, string shortName, MapRegionKind kind,
                                        string color, string description)
        {
            var region = Catalog.Document.FindRegion(regionId);
            if (region == null) return false;

            PushUndo();
            region.Name = name ?? "";
            region.ShortName = shortName ?? "";
            region.Kind = kind;
            if (!string.IsNullOrWhiteSpace(color)) region.Color = color.Trim();
            region.Description = description ?? "";
            MarkEdited("已更新区域属性");
            return true;
        }

        // ── 内部 ─────────────────────────────────────────────────────────

        private void DropLastUndo()
        {
            if (_undo.Count > 0) _undo.RemoveAt(_undo.Count - 1);
        }

        private void RebuildAfterEdit(string action)
        {
            // 交汇 / 重合的两条曲线自动打断，把重合段合并成一条相邻区域共用的曲线段
            bool merged = MapCurveIntersections.Normalize(Catalog.Document, Catalog.Document.GridLevel);
            Catalog.Rebuild();
            Dirty = true;
            LastError = "";
            LastAction = merged ? action + "（交汇曲线已自动切割/合并）" : action;
            Changed?.Invoke();
        }

        private void MarkEdited(string action)
        {
            Dirty = true;
            LastError = "";
            LastAction = action;
            Changed?.Invoke();
        }
    }
}
