using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations.Rigging;
using UnityEngine.SceneManagement;

// Part 4, Task 3 : rig du ghost, avatar fantome, geste. Tout par script.
// Perimetre : ne touche pas AC_PlayerAvatar.controller, aux .mask, ni aux renderers URP.
namespace FruitNinjaTools
{
    public static class Part4GhostSetup
    {
        const string ScenePath = "Assets/Scenes/FruitNinjaVR_Main.unity";
        const string GhostMatPath = "Assets/FruitNinja/Avatar/Shaders/M_Ghost.mat";
        const string DumpFile = "C:/Users/jungk/Documents/Fruit_Ninja/.aibox/scratch/hub-unity/part4-ghost.txt";

        static readonly StringBuilder Dump = new StringBuilder();
        static void Log(string m) { Dump.AppendLine(m); Debug.Log("[G] " + m); }

        public static void Run()
        {
            try { Build(); }
            catch (Exception e) { Debug.LogError("[G][ERREUR] " + e); }
            finally
            {
                try { File.WriteAllText(DumpFile, Dump.ToString()); Debug.Log("[G] dump -> " + DumpFile); }
                catch (Exception e2) { Debug.LogWarning("[G] dump non ecrit : " + e2.Message); }
            }
        }

        static void Build()
        {
            var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            if (!scene.IsValid()) { Log("scene non ouverte"); return; }

            var playerAvatar = FindDeep(scene, "PlayerAvatar");
            var targetD = FindDeep(scene, "Target_MainD");
            var targetG = FindDeep(scene, "Target_MainG");
            var xrRig = FindDeep(scene, "XRRig");
            var cam = FindDeep(scene, "Main Camera");
            var ctrL = FindDeep(scene, "Left Controller");
            var ctrR = FindDeep(scene, "Right Controller");
            var ghostMat = AssetDatabase.LoadAssetAtPath<Material>(GhostMatPath);
            Log("reperes : PlayerAvatar=" + N(playerAvatar) + " Target_MainD=" + N(targetD) +
                " Target_MainG=" + N(targetG) + " XRRig=" + N(xrRig) + " M_Ghost=" + (ghostMat == null ? "NULL" : ghostMat.name));
            if (playerAvatar == null || targetD == null || targetG == null || xrRig == null ||
                cam == null || ctrL == null || ctrR == null || ghostMat == null)
            { Log("reperes manquants : stop (lancer Part4SceneSetup.Run d'abord)."); return; }

            int ghostLayer = LayerMask.NameToLayer("Ghost");
            Log("layer Ghost -> " + ghostLayer);

            // idempotence
            foreach (var n in new[] { "GhostRig", "GhostAvatar", "GestureTools" })
            {
                var old = FindDeep(scene, n);
                if (old != null) { Log("suppression existant : " + n); UnityEngine.Object.DestroyImmediate(old); }
            }

            // ---------- 1. GhostRig + 3 enfants vides ----------
            var ghostRig = new GameObject("GhostRig");
            ghostRig.transform.SetParent(null, false);
            ghostRig.transform.localPosition = Vector3.zero;
            ghostRig.transform.localRotation = Quaternion.identity;
            ghostRig.transform.localScale = Vector3.one;
            var ghostHead = Empty(ghostRig.transform, "GhostHead");
            var ghostLeft = Empty(ghostRig.transform, "GhostLeft");
            var ghostRight = Empty(ghostRig.transform, "GhostRight");
            Log("GhostRig cree + GhostHead/GhostLeft/GhostRight (vides, TRS identite)");

            // ---------- 2. Cibles du ghost : copies des valeurs des Target du joueur ----------
            var copyD = CopyTarget(targetD.transform, ghostRight, "Target_MainD");
            var copyG = CopyTarget(targetG.transform, ghostLeft, "Target_MainG");

            // ---------- 3. GhostAvatar : copie de PlayerAvatar ----------
            var ghostAvatar = UnityEngine.Object.Instantiate(playerAvatar);
            ghostAvatar.name = "GhostAvatar";
            ghostAvatar.transform.SetParent(null, false);
            ghostAvatar.transform.localPosition = Vector3.zero;
            ghostAvatar.transform.localRotation = Quaternion.identity;
            ghostAvatar.transform.localScale = Vector3.one;

            // a) AvatarAnimatorParameters retire : le ghost n'est pas pilote par les gachettes
            var aap = ghostAvatar.GetComponent<AvatarAnimatorParameters>();
            if (aap != null) { UnityEngine.Object.DestroyImmediate(aap); Log("AvatarAnimatorParameters supprime du ghost"); }
            else Log("!! AvatarAnimatorParameters absent du ghost");

            // b) Culling Completely : invisible = pas d'evaluation de l'Animator ni du rig
            var gAnimator = ghostAvatar.GetComponent<Animator>();
            if (gAnimator == null) Log("!! pas d'Animator sur le ghost");
            else
            {
                gAnimator.cullingMode = AnimatorCullingMode.CullCompletely;
                EditorUtility.SetDirty(gAnimator);
                Log("ghost Animator : culling=" + gAnimator.cullingMode + " ctrl=" +
                    (gAnimator.runtimeAnimatorController == null ? "NULL" : gAnimator.runtimeAnimatorController.name) +
                    " avatar=" + (gAnimator.avatar == null ? "NULL" : gAnimator.avatar.name));
            }

            // c) contre-cibles : le IK du ghost pointe ses propres Target
            Retarget(ghostAvatar.transform, "IK_BrasDroit", copyD);
            Retarget(ghostAvatar.transform, "IK_BrasGauche", copyG);

            // d) AvatarBodyDriver du ghost : il suit les proxys du GhostRig, pas le casque
            var gDriver = ghostAvatar.GetComponent<AvatarBodyDriver>();
            if (gDriver == null) Log("!! AvatarBodyDriver absent du ghost");
            else
            {
                var so = new SerializedObject(gDriver);
                Ref(so, "head", ghostHead);
                Ref(so, "leftController", ghostLeft);
                Ref(so, "rightController", ghostRight);
                Ref(so, "floor", xrRig.transform);
                Num(so, "calibrationDelay", 0f);
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(gDriver);
                Log("ghost AvatarBodyDriver : " + DumpFields(so, new[] { "head", "leftController", "rightController", "floor", "calibrationDelay" }));
            }

            // e) materiaux -> M_Ghost, partout
            int swapped = 0, renderers = 0;
            foreach (var r in ghostAvatar.GetComponentsInChildren<Renderer>(true))
            {
                renderers++;
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) { mats[i] = ghostMat; swapped++; }
                r.sharedMaterials = mats;
                EditorUtility.SetDirty(r);
            }
            Log("materiaux du ghost : " + swapped + " slots sur " + renderers + " renderer(s) -> M_Ghost");

            // f) layer Ghost, avec les enfants
            SetLayerRecursively(ghostAvatar, ghostLayer);
            Log("layer ghost = " + ghostLayer + " sur " + ghostAvatar.GetComponentsInChildren<Transform>(true).Length + " objets");

            // ---------- 4. GestureGhost + GesturePlayer ----------
            var gg = ghostAvatar.AddComponent<GestureGhost>();
            EditorUtility.SetDirty(gg);
            Log("GestureGhost ajoute (hideHead=" + Val(new SerializedObject(gg), "hideHead") + ")");

            var gp = ghostAvatar.AddComponent<GesturePlayer>();
            var soP = new SerializedObject(gp);
            Ref(soP, "playerHead", cam.transform);
            Ref(soP, "playerLeft", ctrL.transform);
            Ref(soP, "playerRight", ctrR.transform);
            Ref(soP, "floor", xrRig.transform);
            Ref(soP, "playerAvatar", playerAvatar.transform);
            Ref(soP, "ghostHead", ghostHead);
            Ref(soP, "ghostLeft", ghostLeft);
            Ref(soP, "ghostRight", ghostRight);
            soP.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(gp);
            Log("GesturePlayer : " + DumpFields(soP, new[] { "playerHead", "playerLeft", "playerRight", "floor",
                "playerAvatar", "ghostHead", "ghostLeft", "ghostRight", "clip" }));

            // ---------- 5. GestureTools + GestureRecorder ----------
            var tools = new GameObject("GestureTools");
            tools.transform.SetParent(null, false);
            var gr = tools.AddComponent<GestureRecorder>();
            var soR = new SerializedObject(gr);
            Ref(soR, "head", cam.transform);
            Ref(soR, "leftController", ctrL.transform);
            Ref(soR, "rightController", ctrR.transform);
            Ref(soR, "floor", xrRig.transform);
            Ref(soR, "avatarAnimator", playerAvatar.GetComponent<Animator>());
            Ref(soR, "player", gp);
            soR.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(gr);
            Log("GestureRecorder (GestureTools) : " + DumpFields(soR, new[] { "head", "leftController",
                "rightController", "floor", "avatarAnimator", "player", "countdown", "duration" }));

            // ---------- 6. statut des renderers du ghost (visibilite initiale) ----------
            var states = new List<string>();
            foreach (var r in ghostAvatar.GetComponentsInChildren<Renderer>(true))
                states.Add(r.GetType().Name + ":" + (r.enabled ? "ACTIF" : "coupe") + ":layer" + LayerMask.LayerToName(r.gameObject.layer));
            Log("renderers du ghost tels que serialises : " + string.Join(" | ", states));
            Log("(GestureGhost.Start() appelle SetGhostVisibility(0) : la coupure se fait a l'entree en Play mode, " +
                "donc ici les renderers restent enablies dans la scene = normal. A verifier au casque.)");

            // ---------- sauvegarde ----------
            EditorSceneManager.MarkSceneDirty(scene);
            Log("sauvegarde scene : " + EditorSceneManager.SaveScene(scene));

            Log("---- HIERARCHIE GHOST ----");
            Walk(ghostRig.transform, 0);
            Walk(ghostAvatar.transform, 0);
            Walk(tools.transform, 0);
        }

        // ---------- helpers ----------
        static Transform Empty(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            return go.transform;
        }

        // Copie des VALEURS de transform (equivalent Paste Component Values), pas des references.
        static Transform CopyTarget(Transform original, Transform newParent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(newParent, false);
            go.transform.localPosition = original.localPosition;
            go.transform.localRotation = original.localRotation;
            go.transform.localScale = original.localScale;
            Log("  copie " + name + " sous " + newParent.name + " : pos=" + V(go.transform.localPosition) +
                " rotEuler=" + V(go.transform.localEulerAngles) + " scale=" + V(go.transform.localScale) +
                " (original " + original.parent.name + " pos=" + V(original.localPosition) + " rotEuler=" + V(original.localEulerAngles) + ")");
            return go.transform;
        }

        static void Retarget(Transform ghostRoot, string constraintName, Transform newTarget)
        {
            var t = FindByName(ghostRoot, constraintName);
            if (t == null) { Log("!! " + constraintName + " absent du ghost"); return; }
            var ik = t.GetComponent<TwoBoneIKConstraint>();
            if (ik == null) { Log("!! TwoBoneIKConstraint absent de " + constraintName); return; }
            var old = ik.data.target;
            ik.data.target = newTarget;
            EditorUtility.SetDirty(ik);
            Log("  " + constraintName + ".target : " + N2(old) + " -> " + newTarget.name +
                " (parent " + N2(newTarget.parent) + ") ; hint=" + N2(ik.data.hint) +
                " root/mid/tip=" + N2(ik.data.root) + "/" + N2(ik.data.mid) + "/" + N2(ik.data.tip));
        }

        static void SetLayerRecursively(GameObject go, int layer)
        {
            go.layer = layer;
            for (int i = 0; i < go.transform.childCount; i++) SetLayerRecursively(go.transform.GetChild(i).gameObject, layer);
        }

        static void Ref(SerializedObject so, string field, UnityEngine.Object v)
        {
            var p = so.FindProperty(field);
            if (p == null) { Log("!! champ absent : " + field + " (" + so.targetObject.GetType().Name + ")"); return; }
            p.objectReferenceValue = v;
        }

        static void Num(SerializedObject so, string field, float v)
        {
            var p = so.FindProperty(field);
            if (p == null) { Log("!! champ absent : " + field + " (" + so.targetObject.GetType().Name + ")"); return; }
            if (p.propertyType == SerializedPropertyType.Float) p.floatValue = v;
            else if (p.propertyType == SerializedPropertyType.Integer) p.intValue = Mathf.RoundToInt(v);
            else Log("!! type inattendu " + field + " = " + p.propertyType);
        }

        static string Val(SerializedObject so, string field)
        {
            var p = so.FindProperty(field);
            return p == null ? "ABSENT" : "" + p.boxedValue;
        }

        static string DumpFields(SerializedObject so, string[] fields)
        {
            var sb = new StringBuilder();
            foreach (var f in fields)
            {
                var p = so.FindProperty(f);
                if (p == null) { sb.Append(f + "=ABSENT "); continue; }
                if (p.propertyType == SerializedPropertyType.ObjectReference)
                    sb.Append(f + "=" + (p.objectReferenceValue == null ? "null" : p.objectReferenceValue.name) + " ");
                else sb.Append(f + "=" + p.boxedValue + " ");
            }
            return sb.ToString().Trim();
        }

        static GameObject FindDeep(Scene scene, string name)
        {
            foreach (var go in scene.GetRootGameObjects())
            {
                if (go.name == name) return go;
                var hit = FindByName(go.transform, name);
                if (hit != null) return hit.gameObject;
            }
            return null;
        }

        static Transform FindByName(Transform root, string name)
        {
            if (root.name == name) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                var hit = FindByName(root.GetChild(i), name);
                if (hit != null) return hit;
            }
            return null;
        }

        static string N(GameObject go) { return go == null ? "NULL" : go.name; }
        static string N2(Transform t) { return t == null ? "NULL" : t.name; }
        static string V(Vector3 v) { return "(" + v.x.ToString("0.###") + ", " + v.y.ToString("0.###") + ", " + v.z.ToString("0.###") + ")"; }

        static void Walk(Transform t, int depth)
        {
            var comps = new List<string>();
            foreach (var c in t.GetComponents<Component>())
            {
                if (c == null) { comps.Add("!!COMPOSANT_MANQUANT"); continue; }
                if (c.GetType().Name == "Transform") continue;
                comps.Add(c.GetType().Name);
            }
            Log(new string(' ', depth * 2) + t.name + " p" + V(t.localPosition) + " r" + V(t.localEulerAngles) +
                " s" + V(t.localScale) + " L" + LayerMask.LayerToName(t.gameObject.layer) +
                (comps.Count > 0 ? " {" + string.Join(", ", comps) + "}" : ""));
            for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), depth + 1);
        }
    }
}
