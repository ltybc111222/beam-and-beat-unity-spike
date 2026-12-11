using UnityEditor;
using UnityEngine;

namespace BeamBeat.Spike.EditorTools
{
    /// <summary>
    /// Импорт модели героя со скином (Assets/Resources/Hero/*.fbx) как Humanoid с аватаром из самой модели: на неё
    /// ложатся клипы Mixamo (MixamoImport). Материалы модели не берутся — герою ставится свой материал (HeroRig).
    /// Модели — сторонний арт (лицензии вроде CC BY, автор указывается в титрах): в git и в публичное зеркало не идут
    /// (.gitignore), копируются из art/hero на машине, где идёт сборка.
    /// </summary>
    public sealed class HeroImport : AssetPostprocessor
    {
        private static bool Mine(string path)
        {
            return path.Replace('\\', '/').Contains("/Resources/Hero/") && path.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase);
        }

        private void OnPreprocessModel()
        {
            if (!Mine(assetPath)) return;
            var mi = (ModelImporter)assetImporter;
            mi.animationType = ModelImporterAnimationType.Human;
            mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            mi.materialImportMode = ModelImporterMaterialImportMode.None;
            mi.importBlendShapes = true;
            mi.importCameras = false;
            mi.importLights = false;
            // своя анимация модели не нужна: ходит на клипах Mixamo
            mi.importAnimation = false;

            // манекен Rob Allen (Sketchfab, CC BY): 15 костей с именами *_Bone, автоподбор Unity их не узнаёт —
            // карта костей явно. Груди, шеи и ключиц нет: для Humanoid они необязательны
            HumanDescription desc = mi.humanDescription;
            desc.human = Map(
                ("Hips", "Hip_Bone"), ("Spine", "Spine_Bone"), ("Head", "Head_Bone"),
                ("LeftUpperArm", "Arm_Upper_Bone_L"), ("LeftLowerArm", "Arm_Lower_Bone_L"), ("LeftHand", "Hand_Bone_L"),
                ("RightUpperArm", "Arm_Upper_Bone_R"), ("RightLowerArm", "Arm_Lower_Bone_R"), ("RightHand", "Hand_Bone_R"),
                ("LeftUpperLeg", "Leg_Upper_Bone_L"), ("LeftLowerLeg", "Leg_Lower_Bone_L"), ("LeftFoot", "Foot_Bone_L"),
                ("RightUpperLeg", "Leg_Upper_Bone_R"), ("RightLowerLeg", "Leg_Lower_Bone_R"), ("RightFoot", "Foot_Bone_R"));
            desc.upperArmTwist = 0.5f;
            desc.lowerArmTwist = 0.5f;
            desc.upperLegTwist = 0.5f;
            desc.lowerLegTwist = 0.5f;
            desc.armStretch = 0.05f;
            desc.legStretch = 0.05f;
            desc.feetSpacing = 0f;
            mi.humanDescription = desc;
        }

        private static HumanBone[] Map(params (string human, string bone)[] pairs)
        {
            var bones = new HumanBone[pairs.Length];
            for (int i = 0; i < pairs.Length; i++)
            {
                bones[i] = new HumanBone { humanName = pairs[i].human, boneName = pairs[i].bone, limit = new HumanLimit { useDefaultValues = true } };
            }
            return bones;
        }
    }
}
