using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations.Rigging;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

// Part 4, etapes 1 a 4 : import Humanoid du FBX, PlayerAvatar dans la scene, Rig Builder,
// IK des bras, drivers. Tout par script (aucune edition YAML a la main).
// Perimetre : Ne TOUCHE PAS a AC_PlayerAvatar.controller, aux .mask, TagManager.asset,
// aux renderers URP (PC/Mobile) ni a M_Ghost.mat.
namespace FruitNinjaTools
{
    public static class Part4SceneSetup
    {
        const string ScenePath = "Assets/Scenes/FruitNinjaVR_Main.unity";
        const string FbxPath = "Assets/FruitNinja/Avatar/Models/Armature.fbx";
        const string IdleFbxPath = "Assets/FruitNinja/Avatar/Models/Stand--Idle.anim.fbx";
        const string CtrlPath = "Assets/FruitNinja/Avatar/Animations/AC_PlayerAvatar.controller";
        const string XriAssetPath = "Assets/Samples/XR Interaction Toolkit/3.0.8/Starter Assets/XRI Default Input Actions.inputactions";
        const string DumpFile = "C:/Users/jungk/Documents/Fruit_Ninja/.aibox/scratch/hub-unity/part4-hierarchy.txt";

        const string LeftMap = "XRI Left Interaction";
        const string RightMap = "XRI Right Interaction";
        const string SelectValue = "Select Value";

        static readonly StringBuilder Dump = new StringBuilder();
        static void Log(string m) { Dump.AppendLine(m); Debug.Log("[P4] " + m); }

        public static void Run()
        {
            try { Build(); }
            catch (Exception e) { Debug.LogError("[P4][ERREUR] " + e); }
            finally
            {
                try { File.WriteAllText(DumpFile, Dump.ToString()); Debug.Log("[P4] dump -> " + DumpFile); }
                catch (Exception e2) { Debug.LogWarning("[P4] dump non ecrit : " + e2.Message); }
            }
        }

        // ------------------------------------------------------------------
        static void Build()
        {
            // ---------- 1. Armature.fbx en Humanoid ----------
            var importer = AssetImporter.GetAtPath(FbxPath) as ModelImporter;
            if (importer == null) { Log("FBX introuvable : " + FbxPath); return; }
            Log("AVANT import : animationType=" + importer.animationType + " avatarSetup=" + importer.avatarSetup +
                " importAnimation=" + importer.importAnimation);
            bool dirty = false;
            // Unity 6 : l'enum s'appelle Human (pas Humanoid) ; le .meta de l'asset portait deja 3 = Human.
            if (importer.animationType != ModelImporterAnimationType.Human)
            { importer.animationType = ModelImporterAnimationType.Human; dirty = true; Log("animationType -> Human"); }
            if (importer.avatarSetup != ModelImporterAvatarSetup.CreateFromThisModel)
            { importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel; dirty = true; Log("avatarSetup -> CreateFromThisModel"); }
            if (dirty) importer.SaveAndReimport();

            var avatar = AssetDatabase.LoadAssetAtPath<Avatar>(FbxPath);
            if (avatar == null && !importer.importAnimation)
            {
                importer.importAnimation = true; importer.SaveAndReimport();
                Log("importAnimation -> true (avatar absent sans import d'animation)");
                avatar = AssetDatabase.LoadAssetAtPath<Avatar>(FbxPath);
            }
            Log("APRES import : avatar=" + (avatar == null ? "NULL" : avatar.name));
            if (avatar == null) { Log("avatar null : stop."); return; }
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(IdleFbxPath))
                if (o is AnimationClip c && !c.name.StartsWith("__preview")) Log("clip Idle : " + c.name + " loop=" + c.isLooping);

            // ---------- 2. Scene ----------
            var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            if (!scene.IsValid()) { Log("scene non ouverte"); return; }

            var model = AssetDatabase.LoadAssetAtPath<GameObject>(FbxPath);
            var controller = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(CtrlPath);
            Log("controller : " + (controller == null ? "NULL" : controller.name));
            if (model == null) { Log("modele null : stop."); return; }

            // Avatar.GetBoneTransform n'existe pas (la methode est sur Animator, et ne
            // repond pas hors Play Mode). Le mapping Humanoid est consigne dans le .meta :
            // on le lit, puis on resout les os par nom dans la hierarchie du modele.
            ReadHumanMapping(FbxPath + ".meta");
            int resolved = 0;
            foreach (var kv in HumanToBone) if (FindByName(model.transform, kv.Value) != null) resolved++;
            Log("os du mapping trouves dans la hierarchie : " + resolved + "/" + HumanToBone.Count);
            var kids = new List<string>();
            for (int i = 0; i < model.transform.childCount; i++) kids.Add(model.transform.GetChild(i).name);
            Log("racines du modele : " + string.Join(",", kids) + " ; transformations = " +
                model.GetComponentsInChildren<Transform>(true).Length);
            foreach (var k in new[] { "Hips", "LeftShoulder", "LeftUpperArm", "LeftLowerArm", "LeftHand",
                                      "RightShoulder", "RightUpperArm", "RightLowerArm", "RightHand" })
            {
                if (!HumanToBone.TryGetValue(k, out var bn)) { Log("  " + k + " -> ABSENT DU MAPPING"); continue; }
                Log("  " + k + " -> " + bn + (FindByName(model.transform, bn) != null ? "" : "  (ABSENT DE LA HIERARCHIE)"));
            }

            // idempotence : supprime ce que cette mission a deja cree
            foreach (var n in new[] { "PlayerAvatar", "Target_MainD", "Target_MainG", "Hint_CoudeD", "Hint_CoudeG" })
            {
                var old = FindDeep(scene, n);
                if (old != null) { Log("suppression existant : " + n); UnityEngine.Object.DestroyImmediate(old.gameObject); }
            }

            var xrRig = FindDeep(scene, "XRRig");
            var cam = FindDeep(scene, "Main Camera");
            var ctrL = FindDeep(scene, "Left Controller");
            var ctrR = FindDeep(scene, "Right Controller");
            Log(" reperes : XRRig=" + N(xrRig) + " Cam=" + N(cam) + " CtrL=" + N(ctrL) + " CtrR=" + N(ctrR));
            if (xrRig == null || cam == null || ctrL == null || ctrR == null) { Log("reperes manquants : stop."); return; }

            var playerAvatar = UnityEngine.Object.Instantiate(model);
            playerAvatar.name = "PlayerAvatar";
            playerAvatar.transform.SetParent(null, false);
            playerAvatar.transform.localPosition = Vector3.zero;
            playerAvatar.transform.localRotation = Quaternion.identity;
            playerAvatar.transform.localScale = Vector3.one;
            Log("PlayerAvatar a la racine de la scene ; enfants directs = " + playerAvatar.transform.childCount);

            var animator = playerAvatar.GetComponent<Animator>() ?? playerAvatar.AddComponent<Animator>();
            animator.avatar = avatar;
            animator.runtimeAnimatorController = controller;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            EditorUtility.SetDirty(animator);
            Log("Animator : ctrl=" + (animator.runtimeAnimatorController == null ? "NULL" : animator.runtimeAnimatorController.name) +
                " rootMotion=" + animator.applyRootMotion + " culling=" + animator.cullingMode);

            // ---------- 3. RigBuilder + Rig_Corps + BoneRenderer ----------
            var rigBuilder = playerAvatar.GetComponent<RigBuilder>() ?? playerAvatar.AddComponent<RigBuilder>();
            var rigGo = new GameObject("Rig_Corps");
            rigGo.transform.SetParent(playerAvatar.transform, false);
            var rig = rigGo.AddComponent<Rig>();
            rig.weight = 1f;

            var soRb = new SerializedObject(rigBuilder);
            var layers = soRb.FindProperty("m_RigLayers");
            if (layers == null) Log("!! m_RigLayers absent de RigBuilder");
            else
            {
                layers.arraySize = 1;
                var el = layers.GetArrayElementAtIndex(0);
                var pr = el.FindPropertyRelative("m_Rig");
                if (pr != null) pr.objectReferenceValue = rig; else Log("!! m_Rig absent de RigLayer");
                bool active = false;
                foreach (var cand in new[] { "m_Active", "m_RigActive", "m_IsActive" })
                {
                    var pa = el.FindPropertyRelative(cand);
                    if (pa != null) { pa.boolValue = true; active = true; Log("RigLayer.actif <- " + cand); break; }
                }
                if (!active) Log("!! aucun champ actif dans RigLayer : " + PropNames(el));
                soRb.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(rigBuilder);
                Log("RigBuilder : 1 layer, rig=" + (pr != null && pr.objectReferenceValue != null));
            }

            var boneRenderer = playerAvatar.GetComponent<BoneRenderer>() ?? playerAvatar.AddComponent<BoneRenderer>();
            var bones = new List<Transform>();
            foreach (var kv in HumanToBone)
            {
                var t = FindByName(playerAvatar.transform, kv.Value);
                if (t != null && !bones.Contains(t)) bones.Add(t);
            }
            var soBr = new SerializedObject(boneRenderer);
            var tArr = soBr.FindProperty("m_Transforms");
            if (tArr == null) Log("!! m_Transforms absent de BoneRenderer : " + PropNames(soBr));
            else
            {
                tArr.arraySize = bones.Count;
                for (int i = 0; i < bones.Count; i++) tArr.GetArrayElementAtIndex(i).objectReferenceValue = bones[i];
                soBr.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(boneRenderer);
                Log("BoneRenderer : " + bones.Count + " os dans m_Transforms");
            }

            // ---------- 4. IK des bras ----------
            var ikR = BuildArmIK(rigGo.transform, playerAvatar.transform, ctrR.transform, true);
            var ikL = BuildArmIK(rigGo.transform, playerAvatar.transform, ctrL.transform, false);
            if (ikR == null || ikL == null) Log("!! IK incomplet");

            // ---------- 5. AvatarBodyDriver ----------
            var driver = playerAvatar.GetComponent<AvatarBodyDriver>() ?? playerAvatar.AddComponent<AvatarBodyDriver>();
            var soD = new SerializedObject(driver);
            Ref(soD, "head", cam.transform);
            Ref(soD, "leftController", ctrL.transform);
            Ref(soD, "rightController", ctrR.transform);
            Ref(soD, "floor", xrRig.transform);
            soD.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(driver);
            Log("AvatarBodyDriver : " + DumpFields(soD, new[] { "head", "leftController", "rightController", "floor", "calibrationDelay" }));

            // ---------- 6. AvatarAnimatorParameters ----------
            var aap = playerAvatar.GetComponent<AvatarAnimatorParameters>() ?? playerAvatar.AddComponent<AvatarAnimatorParameters>();
            var soA = new SerializedObject(aap);
            Num(soA, "minClosure", 0.5f);
            Num(soA, "dampTime", 0.04f);
            var xri = AssetDatabase.LoadAssetAtPath<InputActionAsset>(XriAssetPath);
            if (xri == null) Log("!! asset XRI introuvable : " + XriAssetPath);
            else
            {
                ActionRef(soA, "leftGrip", xri, LeftMap, SelectValue);
                ActionRef(soA, "rightGrip", xri, RightMap, SelectValue);
            }
            soA.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(aap);
            Log("AvatarAnimatorParameters : " + DumpFields(soA, new[] { "minClosure", "dampTime", "leftGrip", "rightGrip" }));

            // ---------- sauvegarde ----------
            EditorSceneManager.MarkSceneDirty(scene);
            Log("sauvegarde scene : " + EditorSceneManager.SaveScene(scene));

            Log("---- HIERARCHIE CREEE ----");
            Walk(playerAvatar.transform, 0);
            Log("---- XR RIG (cibles) ----");
            Walk(xrRig.transform, 0, "Target_");
        }

        // ------------------------------------------------------------------
        static TwoBoneIKConstraint BuildArmIK(Transform rigCorps, Transform avatarRoot,
                                              Transform controller, bool right)
        {
            string side = right ? "Right" : "Left";
            var rootBone = Bone(avatarRoot, side + "UpperArm");
            var midBone = Bone(avatarRoot, side + "LowerArm");
            var tipBone = Bone(avatarRoot, side + "Hand");
            if (rootBone == null || midBone == null || tipBone == null)
            { Log("!! os bras " + (right ? "droit" : "gauche") + " : root=" + N2(rootBone) + " mid=" + N2(midBone) + " tip=" + N2(tipBone)); return null; }

            var ikGo = new GameObject(right ? "IK_BrasDroit" : "IK_BrasGauche");
            ikGo.transform.SetParent(rigCorps, false);

            var target = new GameObject(right ? "Target_MainD" : "Target_MainG");
            target.transform.SetParent(controller, false);
            target.transform.localPosition = new Vector3(0f, 0f, -0.08f);
            float s = right ? -90f : 90f;
            target.transform.localRotation = Quaternion.Euler(0f, s, 0f) * Quaternion.Euler(0f, 0f, s);

            // Hint : sous l'os du coude, donc attache a l'avatar (repere du corps au repos).
            var hint = new GameObject(right ? "Hint_CoudeD" : "Hint_CoudeG");
            hint.transform.SetParent(avatarRoot, false);
            var elbowLocal = avatarRoot.InverseTransformPoint(midBone.position);
            hint.transform.localPosition = elbowLocal + new Vector3(0f, -0.20f, -0.30f);
            hint.transform.localRotation = Quaternion.identity;

            var ik = ikGo.AddComponent<TwoBoneIKConstraint>();
            ik.data.root = rootBone;
            ik.data.mid = midBone;
            ik.data.tip = tipBone;
            ik.data.target = target.transform;
            ik.data.hint = hint.transform;
            ik.data.targetPositionWeight = 1f;
            ik.data.targetRotationWeight = 1f;
            ik.data.hintWeight = 1f;
            ik.data.maintainTargetPositionOffset = false;
            ik.data.maintainTargetRotationOffset = false;
            ik.weight = 1f;
            EditorUtility.SetDirty(ik);

            Log(ikGo.name + " (" + ikGo.scene.name + ") sous " + rigCorps.name + " : root=" + rootBone.name +
                " mid=" + midBone.name + " tip=" + tipBone.name);
            Log("   " + target.name + " sous " + controller.name + " pos=" + V(target.transform.localPosition) +
                " rotEuler=" + V(target.transform.localEulerAngles) + " (monde " + V(target.transform.position) + ")");
            Log("   " + hint.name + " sous " + avatarRoot.name + " pos=" + V(hint.transform.localPosition) +
                " (coude " + V(elbowLocal) + ")");
            Log("   poids pos/rot/hint = " + ik.data.targetPositionWeight + "/" + ik.data.targetRotationWeight + "/" +
                ik.data.hintWeight + " ; maintainOffsets = " + ik.data.maintainTargetPositionOffset + "/" +
                ik.data.maintainTargetRotationOffset + " ; rig weight = " + ik.weight);
            return ik;
        }

        // ---------- mapping Humanoid ----------
        // humanName (tele que l'editeur l'enregistre) -> nom de l'os du modele.
        static readonly Dictionary<string, string> HumanToBone = new Dictionary<string, string>();

        // Le mapping est deja dans le .meta (section humanDescription/human). On le lit :
        // c'est la source de verite de ce que l'editeur a enregistre, sans passer par
        // Animator.GetBoneTransform (muet hors Play Mode).
        static void ReadHumanMapping(string metaPath)
        {
            HumanToBone.Clear();
            if (!File.Exists(metaPath)) { Log("!! .meta absent : " + metaPath); return; }
            string pending = null;
            foreach (var raw in File.ReadAllLines(metaPath))
            {
                // les entrees de la liste YAML sont prefixees de "- "
                var l = raw.Trim();
                if (l.StartsWith("- ")) l = l.Substring(2).Trim();
                if (l.StartsWith("boneName:")) { pending = l.Substring("boneName:".Length).Trim(); continue; }
                if (!l.StartsWith("humanName:")) continue;
                var h = l.Substring("humanName:".Length).Trim();
                if (h.Length == 0 || pending == null) continue;
                HumanToBone[h] = pending;
                pending = null;
            }
            Log("mapping Humanoid lu du .meta : " + HumanToBone.Count + " entrees");
        }

        static Transform Bone(Transform root, string humanName)
        {
            if (!HumanToBone.TryGetValue(humanName, out var boneName)) return null;
            return FindByName(root, boneName);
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

        // ---------- refs / proprietes ----------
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

        // InputActionReference est un ScriptableObject : c'est un sous-asset de l'asset
        // .inputactions. On le prend tel quel (reference durable), pas via Create() qui
        // produit un objet non persistant que le YAML ne saurait sauvegarder.
        static void ActionRef(SerializedObject so, string field, InputActionAsset asset, string map, string action)
        {
            var p = so.FindProperty(field);
            if (p == null) { Log("!! champ absent : " + field + " (" + so.targetObject.GetType().Name + ")"); return; }
            if (p.propertyType != SerializedPropertyType.ObjectReference)
            { Log("!! " + field + " n'est pas une ObjectReference mais " + p.propertyType + " : " + PropNames(p)); return; }

            string wanted = map + "/" + action;
            InputActionReference hit = null;
            var available = new List<string>();
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(XriAssetPath))
            {
                var iar = o as InputActionReference;
                if (iar == null) continue;
                available.Add(iar.name + "  [" + (iar.action == null ? "<sans action>" : iar.action.name) + "]");
                if (iar.name == wanted) hit = iar;
            }
            if (hit == null)
            {
                Log("!! InputActionReference \"" + wanted + "\" introuvable ; noms vus : " +
                    string.Join(" | ", available.ConvertAll(s => s.Replace(XriAssetPath, ""))));
                return;
            }
            p.objectReferenceValue = hit;
            Log(field + " <- " + hit.name);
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
                else if (p.propertyType == SerializedPropertyType.Generic)
                    sb.Append(f + "=" + (p.FindPropertyRelative("m_Path") != null ? p.FindPropertyRelative("m_Path").stringValue : "{obj}") + " ");
                else sb.Append(f + "=" + p.boxedValue + " ");
            }
            return sb.ToString().Trim();
        }

        static string PropNames(SerializedProperty p)
        {
            var names = new List<string>();
            var c = p.Copy();
            var enter = c.Next(true);
            for (int i = 0; i < 40 && enter; i++) { if (c.depth > 0) names.Add(c.name); enter = c.Next(false); }
            return string.Join(",", names);
        }

        static string PropNames(SerializedObject so)
        {
            var names = new List<string>();
            var p = so.GetIterator();
            var enter = true;
            for (int i = 0; i < 40 && p.NextVisible(enter); i++) { enter = true; names.Add(p.name); }
            return string.Join(",", names);
        }

        // ---------- recherche / dump ----------
        static GameObject FindDeep(Scene scene, string name)
        {
            foreach (var go in scene.GetRootGameObjects())
            {
                if (go.name == name) return go;
                var hit = FindInTree(go.transform, name);
                if (hit != null) return hit.gameObject;
            }
            return null;
        }

        static Transform FindInTree(Transform t, string name)
        {
            for (int i = 0; i < t.childCount; i++)
            {
                var c = t.GetChild(i);
                if (c.name == name) return c;
                var hit = FindInTree(c, name);
                if (hit != null) return hit;
            }
            return null;
        }

        static string N(GameObject go) { return go == null ? "NULL" : go.name; }
        static string N2(Transform t) { return t == null ? "NULL" : t.name; }
        static string V(Vector3 v) { return "(" + v.x.ToString("0.###") + ", " + v.y.ToString("0.###") + ", " + v.z.ToString("0.###") + ")"; }

        static void Walk(Transform t, int depth, string only = null)
        {
            if (only != null && !Contains(t, only)) return;
            var comps = new List<string>();
            foreach (var c in t.GetComponents<Component>())
            {
                if (c == null) { comps.Add("!!COMPOSANT_MANQUANT"); continue; }
                if (c.GetType().Name == "Transform") continue;
                comps.Add(c.GetType().Name);
            }
            Log(new string(' ', depth * 2) + t.name + " p" + V(t.localPosition) + " r" + V(t.localEulerAngles) +
                " s" + V(t.localScale) + (comps.Count > 0 ? " {" + string.Join(", ", comps) + "}" : ""));
            for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), depth + 1, only);
        }

        static bool Contains(Transform t, string s)
        {
            if (t.name.Contains(s)) return true;
            for (int i = 0; i < t.childCount; i++) if (Contains(t.GetChild(i), s)) return true;
            return false;
        }
    }
}
