using UnityEditor;
using UnityEngine;

namespace VariableMonitor.Editor
{
    [InitializeOnLoad]
    internal static class MonitorSettingsMenu
    {
        static MonitorSettingsMenu()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode) Cleanup();
            };
            AssemblyReloadEvents.beforeAssemblyReload += Cleanup;
            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isPlaying) MonitorRunner.Bootstrap();
            };
        }

        private static void Cleanup()
        {
            foreach (var runner in Resources.FindObjectsOfTypeAll<MonitorRunner>())
                if (runner != null && runner.gameObject.scene.IsValid()) Object.DestroyImmediate(runner.gameObject);
            MonitorRegistry.Clear();
        }

        [MenuItem("Tools/Variable Monitor/Create or Select Settings")]
        private static void CreateOrSelectSettings()
        {
            var settings = Resources.Load<MonitorSettings>("VariableMonitorSettings");
            if (settings == null)
            {
                const string folder = "Assets/Resources";
                const string path = folder + "/VariableMonitorSettings.asset";
                if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets", "Resources");
                if (AssetDatabase.LoadMainAssetAtPath(path) != null)
                {
                    Debug.LogWarning("Variable Monitor: an unrelated asset already exists at " + path + ". Nothing was overwritten.");
                    return;
                }
                settings = ScriptableObject.CreateInstance<MonitorSettings>();
                AssetDatabase.CreateAsset(settings, path);
                AssetDatabase.SaveAssets();
            }
            Selection.activeObject = settings;
            EditorGUIUtility.PingObject(settings);
        }
    }
}
