using System;

namespace UEAssetConverter
{
    /// <summary>UE 资产大类。转换器按这个分类决定走哪条写出路径。</summary>
    public enum UeAssetKind
    {
        Unknown = 0,
        Texture,
        StaticMesh,
        SkeletalMesh,
        Animation,
        Material,
        Blueprint,
        Other,
        /// <summary>动画蓝图（AnimBlueprint/AnimBlueprintGeneratedClass）：运行时姿态逻辑，不是动画数据。</summary>
        AnimationBlueprint,
        ControlRigBlueprint,
    }

    public static class UeAssetKindUtil
    {
        /// <summary>把 UE 导出类名（CUE4Parse 的 ExportType，不带 U 前缀）归到大类。</summary>
        public static UeAssetKind FromClassName(string className)
        {
            if (string.IsNullOrEmpty(className))
                return UeAssetKind.Unknown;

            switch (className)
            {
                case "Texture2D":
                case "TextureCube":
                case "Texture2DArray":
                case "TextureCubeArray":
                case "VolumeTexture":
                case "VirtualTexture2D":
                case "LightMapTexture2D":
                case "ShadowMapTexture2D":
                    return UeAssetKind.Texture;
                case "StaticMesh":
                    return UeAssetKind.StaticMesh;
                case "SkeletalMesh":
                    return UeAssetKind.SkeletalMesh;
                case "AnimSequence":
                case "AnimMontage":
                case "AnimComposite":
                case "AnimSequenceBase":
                case "BlendSpace":
                case "BlendSpace1D":
                case "AimOffsetBlendSpace":
                case "AimOffsetBlendSpace1D":
                case "PoseAsset":
                    return UeAssetKind.Animation;
                case "Material":
                case "MaterialInstance":
                case "MaterialInstanceConstant":
                case "MaterialInstanceDynamic":
                case "MaterialFunction":
                    return UeAssetKind.Material;
                case "AnimBlueprint":
                case "AnimBlueprintGeneratedClass":
                case "AnimationGraph":
                    return UeAssetKind.AnimationBlueprint;
                case "ControlRigBlueprint":
                case "ControlRigBlueprintGeneratedClass":
                    return UeAssetKind.ControlRigBlueprint;
                case "Blueprint":
                case "BlueprintGeneratedClass":
                case "WidgetBlueprint":
                case "WidgetBlueprintGeneratedClass":
                    return UeAssetKind.Blueprint;
                default:
                    return UeAssetKind.Other;
            }
        }

        /// <summary>界面与报告里用的中文名。</summary>
        public static string ToDisplayName(this UeAssetKind kind)
        {
            switch (kind)
            {
                case UeAssetKind.Texture: return "贴图";
                case UeAssetKind.StaticMesh: return "静态网格";
                case UeAssetKind.SkeletalMesh: return "骨骼网格";
                case UeAssetKind.Animation: return "动画";
                case UeAssetKind.Material: return "材质";
                case UeAssetKind.Blueprint: return "蓝图";
                case UeAssetKind.AnimationBlueprint: return "动画蓝图";
                case UeAssetKind.ControlRigBlueprint: return "控制绑定蓝图";
                case UeAssetKind.Other: return "其他";
                default: return "未知";
            }
        }

        /// <summary>能否自动产出 .flax。</summary>
        public static bool CanConvert(this UeAssetKind kind)
        {
            return kind == UeAssetKind.Texture
                || kind == UeAssetKind.StaticMesh
                || kind == UeAssetKind.SkeletalMesh
                || kind == UeAssetKind.Animation;
        }

        /// <summary>是否能作为「动画宿主」展开其引用的动画资源。</summary>
        public static bool CanHostAnimations(this UeAssetKind kind)
        {
            return kind == UeAssetKind.Blueprint
                || kind == UeAssetKind.AnimationBlueprint
                || kind == UeAssetKind.ControlRigBlueprint;
        }

        /// <summary>不能自动转换时的原因，直接进报告。</summary>
        public static string ExplainUnsupported(this UeAssetKind kind)
        {
            switch (kind)
            {
                case UeAssetKind.Material:
                    return "UE 材质是节点图 + 编译后的着色器，Flax 没有等价物：请在 UE 侧把材质烘焙成贴图（BaseColor/Normal/Roughness 等），转换后再用 Flax 材质重建。";
                case UeAssetKind.Blueprint:
                    return "蓝图是可执行逻辑，无法转成资产数据：请在 Flax 侧用 C# 脚本重写；它引用的动画（AnimSequence/BlendSpace/Montage 等）会被自动展开并逐个处理。";
                case UeAssetKind.AnimationBlueprint:
                    return "动画蓝图是运行时姿态逻辑（状态机/混合/控制绑定），Flax 没有等价资产：请在 Flax 侧用 C# 动画图重写；它引用的动画资源（AnimSequence/BlendSpace 等）会被自动展开并逐个处理。";
                case UeAssetKind.ControlRigBlueprint:
                    return "控制绑定蓝图是运行时姿态求解器（Control Rig），Flax 没有等价资产：需在 Flax 侧用 C# 重写；它引用的动画资源会被自动展开并逐个处理。";
                default:
                    return "该类型没有对应的 Flax 资产写出器。";
            }
        }
    }
}
