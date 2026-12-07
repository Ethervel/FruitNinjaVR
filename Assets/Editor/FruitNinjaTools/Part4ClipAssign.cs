using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Phase A, étape 1 : assigne Geste.asset au champ clip du GesturePlayer de GhostAvatar,
// puis sauvegarde la scène. Ne touche à rien d'autre (ni contrôleur, ni masques, ni renderers).
// Lancement (batchmode, Unity fermé sur ce projet) :
//   Unity.exe -batchmode -projectPath . -executeMethod FruitNinjaTools.Part4ClipAssign.Run -quit
namespace FruitNinjaTools
{
    public static class Part4ClipAssign
    {
        const string ScenePath = "Assets/Scenes/FruitNinjaVR_Main.unity";
        const string ClipPath = "Assets/FruitNinja/Avatar/Gestures/Geste.asset";
        const string ScriptPath = "Assets/FruitNinja/Avatar/Scripts/GestureClip.cs";
        const string DumpFile = "C:/Users/jungk/Documents/Fruit_Ninja/.aibox/scratch/hub-unity/p4-clip-assign.txt";

        static string log = "";
        static void L(string m) { log += m + "\n"; Debug.Log("[P4Clip] " + m); }

        public static void Run()
        {
            log = "";
            int code = 0;
            try { code = Assign() ? 0 : 1; }
            catch (Exception e) { L("ERREUR : " + e); code = 1; }
            File.WriteAllText(DumpFile, log);
            if (Application.isBatchMode) EditorApplication.Exit(code);
        }

        static bool Assign()
        {
            // Diagnostic : le MonoScript de GestureClip.cs est-il bien relié à la classe ?
            var ms = AssetDatabase.LoadAssetAtPath<MonoScript>(ScriptPath);
            L("MonoScript GestureClip.cs : " + (ms == null ? "NULL" : "classe=" + (ms.GetClass() == null ? "NULL" : ms.GetClass().FullName)));

            var clip = AssetDatabase.LoadAssetAtPath<GestureClip>(ClipPath);
            if (clip == null) { L("GestureClip introuvable : " + ClipPath); return false; }
            L("clip charge : " + clip.name + " frames=" + clip.frames.Count + " duree=" + clip.Duration.ToString("0.###") +
              "s persistant=" + EditorUtility.IsPersistent(clip) + " type=" + clip.GetType().AssemblyQualifiedName);

            var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            GameObject ghost = null;
            foreach (var root in scene.GetRootGameObjects())
                if (root.name == "GhostAvatar") { ghost = root; break; }
            if (ghost == null) { L("GhostAvatar absent de la scene"); return false; }
            var gp = ghost.GetComponent<GesturePlayer>();
            if (gp == null) { L("GesturePlayer absent de GhostAvatar"); return false; }
            L("avant : clip=" + (gp.Clip == null ? "null" : gp.Clip.name));

            // Essai 1 : setter type (propriete publique Clip).
            gp.Clip = clip;
            EditorUtility.SetDirty(gp);
            L("essai 1 (setter type) : clip=" + (gp.Clip == null ? "null" : gp.Clip.name));

            // Essai 2 seulement si l'essai 1 n'a rien donne : SerializedProperty sans typer GestureClip.
            if (gp.Clip == null)
            {
                var so = new SerializedObject(gp);
                var p = so.FindProperty("clip");
                if (p != null)
                {
                    p.objectReferenceValue = AssetDatabase.LoadMainAssetAtPath(ClipPath);
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
                L("essai 2 (SerializedProperty) : clip=" + (gp.Clip == null ? "null" : gp.Clip.name));
            }

            // Verification cote serialisation, avant sauvegarde.
            var so2 = new SerializedObject(gp);
            var p2 = so2.FindProperty("clip");
            L("relecture SerializedObject : " + (p2 == null || p2.objectReferenceValue == null ? "null" : p2.objectReferenceValue.name));

            EditorSceneManager.MarkSceneDirty(scene);
            L("sauvegarde scene : " + EditorSceneManager.SaveScene(scene));

            // Preuve sur disque : la ligne clip du GesturePlayer dans le fichier de scene.
            string guid = AssetDatabase.AssetPathToGUID(ClipPath);
            string text = File.ReadAllText(ScenePath);
            bool onDisk = text.Contains("clip: {fileID: 11400000, guid: " + guid);
            L("relecture fichier scene : reference a " + guid + " presente=" + onDisk);
            return onDisk;
        }
    }
}
