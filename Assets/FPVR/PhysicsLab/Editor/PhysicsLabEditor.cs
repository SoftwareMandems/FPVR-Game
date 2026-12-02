using System;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace FPVR.PhysicsLab.EditorTools
{
    [InitializeOnLoad]
    public static class PhysicsLabEditor
    {
        const string PreviousScene = "FPVR.PhysicsLab.PreviousStartScene";

        static PhysicsLabEditor() => EditorApplication.playModeStateChanged += RestoreStartScene;

        [MenuItem("FPVR/Physics Lab/Open Lab Scene")]
        public static void Open()
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                EditorSceneManager.OpenScene(PhysicsLabSession.ScenePath);
        }

        [MenuItem("FPVR/Physics Lab/Play Lab Scene")]
        public static void Play()
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode &&
                EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) EnterLab();
        }

        internal static void EnterLab()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Open PhysicsLab from Edit Mode.");
            var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(PhysicsLabSession.ScenePath);
            if (!scene) throw new InvalidOperationException("PhysicsLab scene asset is missing.");
            SessionState.SetString(PreviousScene, AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            SessionState.SetBool(PreviousScene + ".Active", true);
            EditorSceneManager.playModeStartScene = scene;
            EditorApplication.isPlaying = true;
        }

        static void RestoreStartScene(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredEditMode || !SessionState.GetBool(PreviousScene + ".Active", false)) return;
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(PreviousScene, ""));
            SessionState.EraseString(PreviousScene);
            SessionState.EraseBool(PreviousScene + ".Active");
        }
    }
}
