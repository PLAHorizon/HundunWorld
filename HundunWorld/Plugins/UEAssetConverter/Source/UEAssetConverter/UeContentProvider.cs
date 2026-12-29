using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.IO;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.VirtualFileSystem;

namespace UEAssetConverter
{
    /// <summary>
    /// CUE4Parse 内容提供器的薄封装：初始化（含映射与密钥）、枚举资产、按需求出对象。
    /// 只做「读」这一层，不涉及任何 Flax 编辑器 API，因此可以放在 Game 模块里。
    /// </summary>
    public sealed class UeContentProvider : IDisposable
    {
        private DefaultFileProvider _provider;
        private readonly Dictionary<string, List<string>> _referencedObjectCache =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        public string RootPath { get; private set; }

        public bool IsInitialized
        {
            get { return _provider != null; }
        }

        /// <summary>
        /// 资产本身的类名白名单。一个 .uasset 里的导出顺序并不固定 ——
        /// Fab 包常见「导入数据 / 缩略图在前、资产本身在最后」，只认「第一个非辅助导出」会全部误判。
        /// </summary>
        private static readonly string[] AssetClassNames =
        {
            "Texture2D", "VirtualTexture2D", "TextureCube", "Texture2DArray", "VolumeTexture", "LightMapTexture2D", "ShadowMapTexture2D",
            "StaticMesh", "SkeletalMesh",
            "AnimSequence", "AnimMontage", "AnimComposite", "BlendSpace", "BlendSpace1D", "AimOffsetBlendSpace", "AimOffsetBlendSpace1D", "PoseAsset",
            "Material", "MaterialInstance", "MaterialInstanceConstant", "MaterialInstanceDynamic", "MaterialFunction",
            "Blueprint", "WidgetBlueprint", "BlueprintGeneratedClass", "WidgetBlueprintGeneratedClass",
            "AnimBlueprint", "AnimBlueprintGeneratedClass", "ControlRigBlueprint", "ControlRigBlueprintGeneratedClass",
            "Skeleton", "PhysicsAsset", "CurveFloat", "CurveLinearColor", "CurveTable", "DataTable", "SoundWave", "SoundCue",
        };

        /// <summary>辅助导出：碰撞、导入设置、缩略图、材质表达式等，永远不是「这份资产本身」。</summary>
        private static readonly HashSet<string> AuxiliaryClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "BodySetup", "NavCollision", "MetaData", "PackageMetaData", "AssetImportData",
            "FbxStaticMeshImportData", "FbxSkeletalMeshImportData", "FbxSceneImportData", "FbxAnimSequenceImportData",
            "StaticMeshDescriptionBulkData", "HiResMeshDescription", "AssetUserData",
            "ThumbnailInfo", "SceneThumbnailInfo", "TextureImportData", "Package",
            "SkeletalMeshSocket", "ClothConfigNv", "ClothConfigCommon", "AnimationModifiersAssetUserData",
            "ArrowComponent", "BillboardComponent", "AtmosphericFog", "SubsurfaceProfile", "MaterialParameterCollection",
            "DistributionFloatConstant", "DistributionFloatConstantCurve", "AnimCompress_BitwiseCompressOnly",
            "StructProperty", "Function", "UserDefinedStruct", "StringTable",
            // 动画立方体内部的图/节点导出：即使包主对象一时识别不到，也不该拿它们充当资产类名。
            "AnimationGraph", "AnimationStateGraph", "AnimationStateMachineGraph", "AnimationTransitionGraph",
            "AnimGraphNodeBinding_Base", "AnimBlueprintExtension_Base", "AnimBlueprintExtension_Attributes",
            "AnimBlueprintExtension_PropertyAccess", "AnimBlueprintExtension_CachedPose", "AnimBlueprintExtension_StateMachine",
            "AnimBlueprintExtension_LinkedAnimGraph", "EdGraph", "EdGraphNode",
        };

        public void Initialize(UeProviderOptions options)
        {
            if (options == null)
                throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrWhiteSpace(options.ContentRoot))
                throw new ArgumentException("UE 内容目录不能为空。");
            if (!Directory.Exists(options.ContentRoot))
                throw new DirectoryNotFoundException("UE 内容目录不存在：" + options.ContentRoot);

            Dispose();

            var versions = new VersionContainer(UeProviderOptions.ParseEngineVersion(options.EngineVersionName));
            var comparer = options.CaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var provider = new DefaultFileProvider(new DirectoryInfo(options.ContentRoot), SearchOption.AllDirectories, versions, comparer);

            // 映射必须在 Initialize 之前挂上：cooked 资产是不带字段名的属性流，
            // 没有映射时贴图能读、网格/动画的属性一律读不出来。
            if (!string.IsNullOrWhiteSpace(options.MappingsPath))
            {
                if (!File.Exists(options.MappingsPath))
                    throw new FileNotFoundException("映射文件不存在：" + options.MappingsPath);
                if (!options.MappingsPath.EndsWith(".usmap", StringComparison.OrdinalIgnoreCase))
                    throw new NotSupportedException("当前只支持 .usmap 映射文件（JSON 映射在该版 CUE4Parse 里没有公开构造）。");

                provider.MappingsContainer = new FileUsmapTypeMappingsProvider(options.MappingsPath);
            }

            var keys = new List<FAesKey>();
            foreach (string key in UeProviderOptions.SplitAesKeys(options.AesKey))
            {
                try
                {
                    keys.Add(new FAesKey(key));
                }
                catch (Exception ex)
                {
                    throw new ArgumentException("AES 密钥格式不对：" + key + "（" + ex.Message + "）");
                }
            }

            provider.Initialize();
            SubmitKeys(provider, keys);

            _provider = provider;
            RootPath = options.ContentRoot;
        }

        /// <summary>
        /// 提交 AES 密钥。密钥按「加密容器自己的 KeyGuid」登记，
        /// 没有可加密容器时退化成空 Guid 的默认密钥（散装 .uasset 用的就是这一档）。
        /// </summary>
        private static void SubmitKeys(DefaultFileProvider provider, List<FAesKey> keys)
        {
            if (keys.Count == 0)
                return;

            foreach (FAesKey key in keys)
            {
                bool submitted = false;
                foreach (IAesVfsReader vfs in provider.UnloadedVfs)
                {
                    if (vfs == null || !vfs.IsEncrypted)
                        continue;

                    provider.SubmitKey(vfs.EncryptionKeyGuid, key);
                    submitted = true;
                }

                if (!submitted)
                    provider.SubmitKey(new FGuid(0u), key);
            }
        }

        /// <summary>
        /// 枚举内容库里的全部 UPackage（.uasset/.umap）并判定大类。
        /// 判定读包头而不反序列化属性体，所以批量扫描依然很快。
        /// </summary>
        public List<UeAssetEntry> Scan(Action<string, int, int> progress = null, Func<bool> cancelled = null)
        {
            EnsureInitialized();

            var packages = new List<GameFile>();
            foreach (KeyValuePair<string, GameFile> pair in _provider.Files)
            {
                GameFile file = pair.Value;
                if (file != null && file.IsUePackage)
                    packages.Add(file);
            }

            var entries = new List<UeAssetEntry>(packages.Count);
            for (int i = 0; i < packages.Count; i++)
            {
                if (cancelled != null && cancelled())
                    break;

                GameFile file = packages[i];
                if (progress != null)
                    progress(file.Path, i + 1, packages.Count);

                var entry = new UeAssetEntry
                {
                    PackagePath = file.Path,
                    Name = file.NameWithoutExtension,
                    SizeBytes = file.Size,
                };

                try
                {
                    entry.ClassName = ResolvePrimaryClassName(file.Path);
                    entry.Kind = UeAssetKindUtil.FromClassName(entry.ClassName);

                    // Landscape/场景构建数据（*_BuiltData）是地形构件，不是可直接使用的贴图或网格；
                    // 它们内部确实带 Texture2D 导出，但按贴图去转只会得到一堆无意义的失败。
                    if (entry.Name != null && entry.Name.EndsWith("_BuiltData", StringComparison.OrdinalIgnoreCase))
                    {
                        entry.Kind = UeAssetKind.Other;
                        entry.ScanNote = "地形/场景构建数据（_BuiltData），不是可独立转换的资产";
                    }
                }
                catch (Exception ex)
                {
                    entry.Kind = UeAssetKind.Unknown;
                    entry.ScanNote = ex.Message;
                }

                entries.Add(entry);
            }

            return entries;
        }

        /// <summary>
        /// 判定资产类名：优先取白名单里的资产类，认不出来再退回「第一个非辅助类」。
        /// 不这么做的话，Fab 包里排在资产前面的 SceneThumbnailInfo / Fbx*ImportData 会把整包判成「其他」。
        /// </summary>
        public string ResolvePrimaryClassName(string packagePath)
        {
            EnsureInitialized();

            IPackage package = _provider.LoadPackage(packagePath);
            if (package == null)
                return null;

            string fallback = null;
            string generatedClassCandidate = null;
            bool hasAnimEvidence = false;
            bool hasControlRigEvidence = false;

            foreach (ResolvedObject export in EnumerateExports(package))
            {
                string className = export.Class != null ? export.Class.Name.ToString() : null;
                if (string.IsNullOrEmpty(className))
                    continue;

                if (className.IndexOf("AnimBlueprint", StringComparison.OrdinalIgnoreCase) >= 0
                    || string.Equals(className, "AnimationGraph", StringComparison.OrdinalIgnoreCase))
                    hasAnimEvidence = true;
                if (className.IndexOf("ControlRigBlueprint", StringComparison.OrdinalIgnoreCase) >= 0)
                    hasControlRigEvidence = true;

                if (IsAssetClass(className))
                    return className;

                // 蓝图包的资产导出常是生成类默认对象（名为 Default__X_C、类名为 X_C）。
                // 类名不在白名单里时不能把 X_C 当成资产类，否则 ABP_* 会被判成「其他」而整类漏掉。
                string exportName = export.Name != null ? export.Name.ToString() : null;
                if (generatedClassCandidate == null
                    && !string.IsNullOrEmpty(exportName)
                    && exportName.StartsWith("Default__", StringComparison.Ordinal)
                    && className.EndsWith("_C", StringComparison.Ordinal))
                {
                    generatedClassCandidate = className;
                }

                if (fallback == null && !AuxiliaryClasses.Contains(className))
                    fallback = className;
            }

            if (generatedClassCandidate != null)
            {
                if (hasControlRigEvidence)
                    return "ControlRigBlueprintGeneratedClass";
                if (hasAnimEvidence)
                    return "AnimBlueprintGeneratedClass";
                return "BlueprintGeneratedClass";
            }

            if (hasControlRigEvidence && fallback == null)
                return "ControlRigBlueprint";
            if (hasAnimEvidence && fallback == null)
                return "AnimBlueprintGeneratedClass";

            return fallback;
        }

        /// <summary>
        /// 包内是否存在类名包含指定片段的导出（如 AnimationSequencerDataModel / AnimDataModel / MovieScene）。
        /// 用于给未 cook 动画的关键帧缺失写出可诊断的原因，而不是笼统说「在压缩流里」。
        /// </summary>
        public bool HasExportClassLike(string packagePath, string classNameFragment)
        {
            EnsureInitialized();
            if (string.IsNullOrEmpty(packagePath) || string.IsNullOrEmpty(classNameFragment))
                return false;

            try
            {
                IPackage package = _provider.LoadPackage(packagePath);
                if (package == null)
                    return false;

                foreach (ResolvedObject export in EnumerateExports(package))
                {
                    string className = export.Class != null ? export.Class.Name.ToString() : null;
                    if (!string.IsNullOrEmpty(className)
                        && className.IndexOf(classNameFragment, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch (Exception)
            {
                // 诊断查询失败不影响主流程。
            }

            return false;
        }

        /// <summary>
        /// 收集一个包里所有导出对象属性所引用的对象名（蓝图/动画蓝图节点、蒙太奇分段、混合空间采样、
        /// ChooserTable 结果、蓝图组件默认值里的动画引用等）。
        /// 返回值是对象/资产名（如 MM_Idle、CT_HitReactionMain），调用方再与扫描结果对照归类。
        /// </summary>
        public List<string> CollectReferencedObjectNames(string packagePath)
        {
            EnsureInitialized();
            if (string.IsNullOrEmpty(packagePath))
                return new List<string>();

            if (_referencedObjectCache.TryGetValue(packagePath, out List<string> cached))
                return cached;

            var ordered = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            IPackage package = _provider.LoadPackage(packagePath);
            if (package == null)
                return ordered;

            foreach (ResolvedObject export in EnumerateExports(package))
            {
                UObject obj = TryLoad(export);
                if (obj == null)
                    continue;

                try
                {
                    CollectReferencesFromProperties(obj.Properties, seen, ordered, 0);
                }
                catch (Exception)
                {
                    // 单个导出属性解析失败不影响其余导出。
                }

                // CUE4Parse 对已知类型（AnimMontage / BlendSpace 等）会把引用直接反序列化进字段
                // （SlotAnimTracks → AnimSegments[].AnimReference、SampleData[].Animation），
                // 这些字段不在 Properties 标签里，需要单独扫一遍字段。
                try
                {
                    foreach (FieldInfo field in obj.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                    {
                        if (field.DeclaringType == typeof(UObject))
                            continue;

                        object fieldValue = field.GetValue(obj);
                        CollectReferencesFromValue(fieldValue, seen, ordered, 1);
                    }
                }
                catch (Exception)
                {
                    // 字段扫描失败不影响其余导出。
                }
            }

            _referencedObjectCache[packagePath] = ordered;
            return ordered;
        }

        private static void CollectReferencesFromProperties(IEnumerable<FPropertyTag> properties, HashSet<string> seen, List<string> ordered, int depth)
        {
            if (properties == null || depth > 6)
                return;

            foreach (FPropertyTag tag in properties)
            {
                if (tag == null)
                    continue;

                object value = null;
                try
                {
                    value = tag.Tag != null ? tag.Tag.GenericValue : null;
                }
                catch (Exception)
                {
                    // 单个属性读不出来就跳过。
                }

                CollectReferencesFromValue(value, seen, ordered, depth + 1);
            }
        }

        private static void CollectReferencesFromValue(object value, HashSet<string> seen, List<string> ordered, int depth)
        {
            if (value == null || depth > 8)
                return;

            if (value is string)
                return;

            if (value is FPackageIndex index)
            {
                string name = null;
                try
                {
                    name = index.Name;
                }
                catch (Exception)
                {
                    // 未解析的索引没有名字。
                }

                AddReferenceName(name, seen, ordered);
                return;
            }

            if (value is FSoftObjectPath softPath)
            {
                string text = null;
                try
                {
                    text = softPath.ToString();
                }
                catch (Exception)
                {
                }

                if (!string.IsNullOrEmpty(text))
                {
                    // "/Game/Foo/ABP_Bar.ABP_Bar_C" → 取资产对象名（'.' 前最后一段或 '.' 后对象名）。
                    string pathPart = text;
                    int dot = pathPart.IndexOf('.');
                    if (dot > 0)
                    {
                        string objectPart = pathPart.Substring(dot + 1);
                        int colon = objectPart.IndexOf(':');
                        if (colon > 0)
                            objectPart = objectPart.Substring(0, colon);
                        AddReferenceName(objectPart, seen, ordered);
                        pathPart = pathPart.Substring(0, dot);
                    }

                    int slash = pathPart.LastIndexOf('/');
                    AddReferenceName(slash >= 0 ? pathPart.Substring(slash + 1) : pathPart, seen, ordered);
                }

                return;
            }

            if (value is FStructFallback structFallback)
            {
                CollectReferencesFromProperties(structFallback.Properties, seen, ordered, depth + 1);
                return;
            }

            if (value is FPropertyTag propertyTag)
            {
                object inner = null;
                try
                {
                    inner = propertyTag.Tag != null ? propertyTag.Tag.GenericValue : null;
                }
                catch (Exception)
                {
                }

                CollectReferencesFromValue(inner, seen, ordered, depth + 1);
                return;
            }

            if (value is UObject)
                return;

            if (value is IEnumerable enumerable)
            {
                foreach (object item in enumerable)
                    CollectReferencesFromValue(item, seen, ordered, depth + 1);
                return;
            }

            Type type = value.GetType();
            if (type.Namespace == null || !type.Namespace.StartsWith("CUE4Parse", StringComparison.Ordinal))
                return;

            if (type.IsPrimitive || type.IsEnum)
                return;

            foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (field.FieldType == typeof(string) || field.FieldType.IsPrimitive || field.FieldType.IsEnum)
                    continue;

                try
                {
                    CollectReferencesFromValue(field.GetValue(value), seen, ordered, depth + 1);
                }
                catch (Exception)
                {
                }
            }
        }

        private static void AddReferenceName(string name, HashSet<string> seen, List<string> ordered)
        {
            if (string.IsNullOrEmpty(name) || name == "0" || string.Equals(name, "None", StringComparison.OrdinalIgnoreCase))
                return;

            // 去掉 FName 可能带出的子对象路径。
            int dot = name.IndexOf('.');
            if (dot > 0)
                name = name.Substring(0, dot);

            // 蓝图属性里引用的往往是生成类名（ABP_Foo_C / Default__ABP_Foo_C），
            // 对照扫描结果时要还原成资产名 ABP_Foo。
            if (name.StartsWith("Default__", StringComparison.Ordinal))
                name = name.Substring("Default__".Length);
            if (name.EndsWith("_C", StringComparison.Ordinal) && name.Length > 2)
                name = name.Substring(0, name.Length - 2);

            if (seen.Add(name))
                ordered.Add(name);
        }

        private static bool IsAssetClass(string className)
        {
            for (int i = 0; i < AssetClassNames.Length; i++)
            {
                if (string.Equals(AssetClassNames[i], className, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 枚举导出表的壳（ResolvedObject），不反序列化对象体 —— 批量扫描靠这一点保持速度。
        /// FPackageIndex 里正数是导出表下标，从 1 开始，0 表示空。
        /// </summary>
        private static IEnumerable<ResolvedObject> EnumerateExports(IPackage package)
        {
            int count = package.ExportMapLength;
            for (int i = 1; i <= count; i++)
            {
                ResolvedObject export = null;
                try
                {
                    export = package.ResolvePackageIndex(new FPackageIndex(package, i));
                }
                catch (Exception)
                {
                    // 单条导出坏掉不影响其余导出。
                }

                if (export != null)
                    yield return export;
            }
        }

        /// <summary>加载资产的主对象（跳过辅助导出）。</summary>
        public UObject LoadMainObject(UeAssetEntry entry)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));
            return LoadMainObject(entry.PackagePath);
        }

        public UObject LoadMainObject(string packagePath)
        {
            EnsureInitialized();

            IPackage package = _provider.LoadPackage(packagePath);
            if (package == null)
                throw new FileNotFoundException("包读不出来：" + packagePath);

            // 第一轮只认白名单里的资产类：Fab 包的资产导出常排在最后，
            // 按「第一个非辅助导出」会先撞上缩略图或导入数据，得到 UObject 后强转失败。
            ResolvedObject fallback = null;
            foreach (ResolvedObject export in EnumerateExports(package))
            {
                string className = export.Class != null ? export.Class.Name.ToString() : null;
                if (string.IsNullOrEmpty(className))
                    continue;

                if (IsAssetClass(className))
                {
                    UObject main = TryLoad(export);
                    if (main != null)
                        return main;
                }

                if (fallback == null && !AuxiliaryClasses.Contains(className))
                    fallback = export;
            }

            if (fallback != null)
            {
                UObject obj = TryLoad(fallback);
                if (obj != null)
                    return obj;
            }

            throw new InvalidOperationException("包内没有可用的导出对象：" + packagePath);
        }

        private static UObject TryLoad(ResolvedObject export)
        {
            try
            {
                return export.Load();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 包路径 → 盘上真实 .uasset 路径。
        /// 未 cook 的资产里贴图的原始图直接嵌在包字节中，而 CUE4Parse 不一定把它暴露成属性，
        /// 所以需要能拿到原始文件去自己抠（见 UeTextureExporter 的回退通路）。
        /// </summary>
        public bool TryGetLocalFilePath(string packagePath, out string filePath)
        {
            filePath = null;
            if (string.IsNullOrWhiteSpace(packagePath) || string.IsNullOrEmpty(RootPath))
                return false;

            string relative = packagePath.Replace('/', Path.DirectorySeparatorChar);
            string candidate = Path.Combine(RootPath, relative);
            if (File.Exists(candidate))
            {
                filePath = candidate;
                return true;
            }

            // 虚拟路径可能带挂载前缀（GameName/Content/...），按文件名在根目录下再找一次。
            try
            {
                string fileName = Path.GetFileName(relative);
                if (string.IsNullOrEmpty(fileName))
                    return false;

                foreach (string found in Directory.EnumerateFiles(RootPath, fileName, SearchOption.AllDirectories))
                {
                    filePath = found;
                    return true;
                }
            }
            catch (Exception)
            {
                // 目录不可枚举时就走「拿不到本地文件」这条路。
            }

            return false;
        }

        public void Dispose()
        {
            DefaultFileProvider provider = _provider;
            _provider = null;
            _referencedObjectCache.Clear();
            if (provider == null)
                return;

            try
            {
                provider.Dispose();
            }
            catch (Exception)
            {
                // 提供器已在异常路径上拆过一半，吞掉避免掩盖真正的转换错误。
            }
        }

        private void EnsureInitialized()
        {
            if (_provider == null)
                throw new InvalidOperationException("内容提供器尚未初始化。");
        }
    }
}
