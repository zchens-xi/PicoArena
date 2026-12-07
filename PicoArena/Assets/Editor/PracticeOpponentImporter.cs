using UnityEditor;

namespace PicoArena.Editor
{
    internal sealed class PracticeOpponentImporter : AssetPostprocessor
    {
        private void OnPreprocessModel()
        {
            var importer = (ModelImporter)assetImporter;
            if (assetPath == "Assets/Resources/Practice/TrainingOpponent.fbx"
                || assetPath == "Assets/Resources/Models/CyberWarrior.fbx"
                || assetPath == "Assets/Resources/Models/TargetDrone.fbx")
            {
                importer.animationType = ModelImporterAnimationType.Legacy;
                importer.importAnimation = true;
                importer.importCameras = false;
                importer.importLights = false;
                importer.meshCompression = ModelImporterMeshCompression.Medium;
                return;
            }

            if (assetPath == "Assets/Resources/Models/ArenaColumn.fbx"
                || assetPath == "Assets/Resources/Models/ArenaPad.fbx")
            {
                importer.animationType = ModelImporterAnimationType.None;
                importer.importAnimation = false;
                importer.importCameras = false;
                importer.importLights = false;
                importer.meshCompression = ModelImporterMeshCompression.Medium;
            }
        }
    }
}
