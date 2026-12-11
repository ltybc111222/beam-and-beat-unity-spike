using System.IO;
using UnityEditor;

namespace BeamBeat.Spike.EditorTools
{
    /// <summary>
    /// Импорт клипов Mixamo (Assets/Resources/Mixamo/*.fbx, без скина) как Humanoid: клип переносится на любой
    /// гуманоидный скелет (HeroRig и будущая модель). Корень: поворот и высота запекаются в позу, сдвиг по полу
    /// уходит в корневое движение, которое игра не применяет (героя ведёт CharacterController): клипы «не на месте»
    /// тоже остаются на месте.
    /// FBX Mixamo — исходники под лицензией Adobe: в git и тем более в публичное зеркало не кладутся (.gitignore),
    /// копируются из art/mixamo на машине, где идёт сборка.
    /// </summary>
    public sealed class MixamoImport : AssetPostprocessor
    {
        private static readonly string[] Looped = { "Walking", "Running", "Breathing Idle", "Sneak Walk", "Looking Around" };

        private static bool Mine(string path)
        {
            return path.Replace('\\', '/').Contains("/Resources/Mixamo/") && path.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase);
        }

        private void OnPreprocessModel()
        {
            if (!Mine(assetPath)) return;
            var mi = (ModelImporter)assetImporter;
            mi.animationType = ModelImporterAnimationType.Human;
            mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            mi.materialImportMode = ModelImporterMaterialImportMode.None;
            mi.importCameras = false;
            mi.importLights = false;
            mi.importAnimation = true;
            mi.animationCompression = ModelImporterAnimationCompression.Optimal;
        }

        private void OnPreprocessAnimation()
        {
            if (!Mine(assetPath)) return;
            var mi = (ModelImporter)assetImporter;
            string name = Path.GetFileNameWithoutExtension(assetPath);
            bool loop = System.Array.IndexOf(Looped, name) >= 0;
            ModelImporterClipAnimation[] clips = mi.defaultClipAnimations;
            foreach (ModelImporterClipAnimation c in clips)
            {
                c.name = name;
                c.loopTime = loop;
                c.lockRootRotation = true;
                c.keepOriginalOrientation = true;
                c.lockRootHeightY = true;
                c.keepOriginalPositionY = true;
                c.lockRootPositionXZ = false;
            }
            mi.clipAnimations = clips;
        }
    }
}
