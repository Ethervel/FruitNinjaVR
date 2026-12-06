// Part 3 — contrôle des quatre graphes par l'API ShaderGraph (aucune lecture du JSON).
// Ouvre chaque .shadergraph, relit le GraphData désérialisé et affiche :
//   SubTarget actif, Surface Type, Blend Mode (AlphaMode), Render Face, Depth Write,
//   ZTest, AlphaClip, les références + valeurs par défaut du blackboard,
//   et pour chaque nœud porteur d'une valeur en dur : le type réel du slot et sa valeur.
// Liste aussi les features des deux renderers et l'état ShaderHasError des shaders.
//
// Batchmode : -executeMethod FruitNinjaTools.Part3Verify.Run
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace FruitNinjaTools
{
    public static class Part3Verify
    {
        const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        static Assembly sg, urpEd;
        static Type graphDataType;

        static readonly string[] Graphs =
        {
            "Assets/FX/Shaders/SG_Bomb_Readable.shadergraph",
            "Assets/FX/Shaders/SG_Bomb_Readable_Unlit.shadergraph",
            "Assets/FX/Shaders/SG_XRay_Silhouette.shadergraph",
            "Assets/FX/Shaders/DissolveShader.shadergraph",
        };

        public static void Run()
        {
            sg = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "Unity.ShaderGraph.Editor");
            urpEd = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "Unity.RenderPipelines.Universal.Editor");
            graphDataType = sg.GetType("UnityEditor.ShaderGraph.GraphData");

            FixDissolveBaseMap();
            foreach (var path in Graphs) VerifyGraph(path);
            VerifyRenderers();
            VerifySceneAndPrefabs();
            Debug.Log("[P3V] TERMINÉ");
        }

        // ---------------------------------------------------------------- ③ _BaseMap du Dissolve
        // Les textures de fruits ne sont pas dans Assets/Materials/Fruits : elles vivent en
        // sous-assets des FBX (Assets/Models/Fruits/Source/Fruits.fbx). On détermine le fruit
        // le plus courant à partir de la liste du spawner dans la scène, on lit sa texture de
        // surface, et on la pose comme défaut sur la propriété _BaseMap DU GRAPHE (par l'API,
        // re-sérialisation MultiJson) puis sur le matériau M_FruitPiece_Dissolve.
        static void FixDissolveBaseMap()
        {
            try
            {
                var tex = MostCommonFruitBaseMap(out string fruitName);
                if (tex == null)
                {
                    Debug.LogWarning("[P3V] FIX _BaseMap : AUCUNE texture de fruit résolue -> " +
                        "on assume le repli runtime (Slicer.DissolveMaterialFor). Rien n'est posé.");
                    return;
                }
                Debug.Log($"[P3V] fruit le plus courant = {fruitName}, texture de surface = {tex.name}");

                var graph = LoadGraph(DissolvePath);
                var propType = sg.GetType("UnityEditor.ShaderGraph.Internal.Texture2DShaderProperty");
                object target = null;
                foreach (var p in EnumerateLists(graph, o => propType.IsInstanceOfType(o)))
                    if ((string)TryGet(p, "referenceName") == "_BaseMap") { target = p; break; }
                if (target == null) throw new Exception("propriété _BaseMap introuvable dans le graphe");

                var stType = sg.GetType("UnityEditor.ShaderGraph.Internal.SerializableTexture");
                var st = New(stType);
                stType.GetProperty("texture", F).SetValue(st, tex);
                propType.GetProperty("value", F).SetValue(target, st);

                var mj = sg.GetType("UnityEditor.ShaderGraph.Serialization.MultiJson");
                string json = (string)mj.GetMethod("Serialize", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { graph });
                System.IO.File.WriteAllText(DissolvePath, json);
                AssetDatabase.ImportAsset(DissolvePath, ImportAssetOptions.ForceUpdate);
                Debug.Log("[P3V] FIX : défaut _BaseMap posé dans le graphe " + DissolvePath);

                var mat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Part3/M_FruitPiece_Dissolve.mat");
                if (mat != null)
                {
                    mat.SetTexture("_BaseMap", tex);
                    EditorUtility.SetDirty(mat);
                    AssetDatabase.SaveAssets();
                    Debug.Log("[P3V] FIX : _BaseMap = " + tex.name + " posé sur M_FruitPiece_Dissolve");
                }
            }
            catch (Exception e) { Debug.LogError("[P3V] FIX _BaseMap ÉCHEC : " + e); }
        }

        const string DissolvePath = "Assets/FX/Shaders/DissolveShader.shadergraph";
        static object New(Type t) => Activator.CreateInstance(t,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, null, null);

        static Texture2D MostCommonFruitBaseMap(out string fruitName)
        {
            fruitName = null;
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(
                "Assets/Scenes/FruitNinjaVR_Main.unity", UnityEditor.SceneManagement.OpenSceneMode.Single);
            var spawner = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<FruitSpawner>(true))
                .FirstOrDefault(s => s.fruitPrefabs != null && s.fruitPrefabs.Length > 0);
            if (spawner == null) { Debug.LogWarning("[P3V] aucun FruitSpawner avec fruitPrefabs rempli"); return FirstFruitPrefabTexture(); }

            var counts = new Dictionary<GameObject, int>();
            foreach (var pf in spawner.fruitPrefabs.Where(p => p != null))
                counts[pf] = counts.TryGetValue(pf, out int c) ? c + 1 : 1;
            var best = counts.OrderByDescending(kv => kv.Value).First().Key;
            var tex = SurfaceTexture(best, out string tname);
            fruitName = best.name + " (texture " + (tname ?? "?") + ", " + counts[best] + " entrée(s)/" + counts.Sum(kv => kv.Value) + ")";
            return tex ?? FirstFruitPrefabTexture();
        }

        static Texture2D FirstFruitPrefabTexture()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs/Fruits" }))
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (go == null || go.name.Contains("Bonus")) continue;
                var t = SurfaceTexture(go, out string n);
                if (t != null) { Debug.Log("[P3V] repli premier fruit : " + go.name + " -> " + n); return t; }
            }
            return null;
        }

        static Texture2D SurfaceTexture(GameObject prefab, out string texName)
        {
            texName = null;
            foreach (var r in prefab.GetComponentsInChildren<Renderer>(true))
            {
                var m = r.sharedMaterial;
                if (m == null) continue;
                Texture t = m.HasProperty("_BaseMap") ? m.GetTexture("_BaseMap") : m.mainTexture;
                if (t != null) { texName = t.name; return t as Texture2D ?? (Texture2D)null; }
            }
            return null;
        }

        // ---------------------------------------------------------------- ouverture
        static object LoadGraph(string path)
        {
            // Voie 1 : n'importe quel sous-asset du .shadergraph portant un membre GraphData.
            var types = new List<string>();
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (o == null) continue;
                var t = o.GetType();
                types.Add(t.FullName);
                if (graphDataType.IsInstanceOfType(o)) return o;
                foreach (var p in t.GetProperties(F))
                    if (graphDataType.IsAssignableFrom(p.PropertyType))
                    {
                        object g = null;
                        try { g = p.GetValue(o); } catch { }
                        if (g != null) return g;
                    }
                foreach (var fl in t.GetFields(F))
                    if (graphDataType.IsAssignableFrom(fl.FieldType))
                    {
                        object g = null;
                        try { g = fl.GetValue(o); } catch { }
                        if (g != null) return g;
                    }
            }
            Debug.Log("[P3V] sous-assets : " + string.Join(", ", types));
            // Voie 1b : GraphEditing.FindGraphData (API interne du paquet).
            var ge = sg.GetType("UnityEditor.ShaderGraph.GraphEditing");
            if (ge != null)
                foreach (var m in ge.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                             .Where(m => m.Name.StartsWith("FindGraphData") && m.ReturnType == graphDataType))
                {
                    var ps = m.GetParameters();
                    object arg = null;
                    if (ps.Length == 1 && ps[0].ParameterType == typeof(string)) arg = path;
                    else if (ps.Length == 1 && typeof(UnityEngine.Object).IsAssignableFrom(ps[0].ParameterType))
                        arg = AssetDatabase.LoadAllAssetsAtPath(path).FirstOrDefault(o => o != null && graphDataType.IsInstanceOfType(o));
                    else continue;
                    if (arg == null) continue;
                    object g = null;
                    try { g = m.Invoke(null, new[] { arg }); } catch { }
                    if (g != null) { Debug.Log("[P3V] graphe obtenu via " + m); return g; }
                }
            // Voie 2 : toute méthode statique nommée Deserialize/FromJson/PopulateFromJson
            // du paquet ShaderGraph, en résolvant d'ABORD les paramètres génériques.
            var json = System.IO.File.ReadAllText(path);
            var candidates = sg.GetTypes().SelectMany(t =>
            {
                MethodInfo[] ms;
                try { ms = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static); }
                catch { return Enumerable.Empty<MethodInfo>(); }
                return ms.Where(m => m.Name == "Deserialize" || m.Name == "FromJson" || m.Name == "PopulateFromJson");
            });
            foreach (var m0 in candidates)
            {
                var graph = Activator.CreateInstance(graphDataType);
                object result = TryInvokeDeserializer(m0, json, graph);
                if (result == null && HasNodes(graph)) result = graph;
                if (result != null) { Debug.Log("[P3V] graphe obtenu via " + m0.DeclaringType.Name + "." + m0.Name); return result; }
            }
            Debug.Log("[P3V] tentative désérialisation : " + string.Join(" | ",
                candidates.Select(m => (m.DeclaringType?.Name ?? "?") + "." + m.Name +
                        "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + ")").Distinct()));
            throw new Exception("GraphData inaccessible (sous-assets, désérialisation et importer ont échoué)");
        }

        static object TryInvokeDeserializer(MethodInfo m0, string json, object graph)
        {
            try
            {
                var m = m0;
                if (m.IsGenericMethodDefinition)
                {
                    var ga = m.GetGenericArguments();
                    if (ga.Length != 1) return null;
                    try { m = m.MakeGenericMethod(graphDataType); } catch { return null; }
                }
                var ps = m.GetParameters();
                var args = new object[ps.Length];
                for (int i = 0; i < ps.Length; i++)
                {
                    var pt = ps[i].ParameterType;
                    if (pt == typeof(string)) args[i] = json;
                    else if (pt.IsArray && ps[i].IsDefined(typeof(ParamArrayAttribute), false))
                        args[i] = Array.CreateInstance(pt.GetElementType(), 0);
                    else if (pt.IsInstanceOfType(graph)) args[i] = graph;
                    else if (ps[i].HasDefaultValue) args[i] = ps[i].DefaultValue;
                    else if (pt.IsValueType) args[i] = Activator.CreateInstance(pt);
                    else return null;
                }
                var r = m.Invoke(null, args);
                return graphDataType.IsInstanceOfType(r) ? r : null;
            }
            catch { return null; }
        }

        static bool HasNodes(object graph)
        {
            try { return Nodes(graph).Any(); } catch { return false; }
        }

        static IEnumerable<object> Nodes(object graph)
        {
            var nodeType = sg.GetType("UnityEditor.ShaderGraph.AbstractMaterialNode");
            var m = graph.GetType().GetMethods().First(x => x.Name == "GetNodes" && x.IsGenericMethodDefinition
                && x.GetGenericArguments().Length == 1 && x.GetParameters().Length == 0);
            return ((IEnumerable)m.MakeGenericMethod(nodeType).Invoke(graph, null)).Cast<object>();
        }

        static IEnumerable<object> SlotsOf(object node)
        {
            var slotBase = sg.GetType("UnityEditor.ShaderGraph.MaterialSlot");
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(slotBase));
            var m = node.GetType().GetMethods(F).First(x => x.Name == "GetSlots" && x.IsGenericMethodDefinition
                && x.GetParameters().Length == 1);
            m.MakeGenericMethod(slotBase).Invoke(node, new object[] { list });
            return list.Cast<object>().Where(s => s != null);
        }

        // ---------------------------------------------------------------- rapport
        static void VerifyGraph(string path)
        {
            Debug.Log($"[P3V] ===== {path}");
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (shader != null)
            {
                bool err = ShaderUtil.ShaderHasError(shader);
                Debug.Log($"[P3V] shader « {shader.name} » ShaderHasError={err}" +
                    (err ? " : " + string.Join(" | ", ShaderUtil.GetShaderMessages(shader).Select(m => m.message)) : ""));
            }
            else Debug.LogError("[P3V] PAS DE SHADER chargé pour " + path);

            object graph;
            try { graph = LoadGraph(path); }
            catch (Exception e)
            {
                Debug.LogError("[P3V] graphe non ouvert : " + e.Message);
                graph = null;
            }
            if (graph != null) ReportGraph(graph);
            VerifyInternalMaterial(path);
        }

        // Matériau interne du graphe (sous-asset) = valeurs par défaut du blackboard,
        // relu par API publique sur les propriétés déclarées par le shader exporté.
        static void VerifyInternalMaterial(string path)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            var mat = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Material>().FirstOrDefault();
            if (shader == null || mat == null) { Debug.LogWarning("[P3V] matériau interne absent pour " + path); return; }
            int n = ShaderUtil.GetPropertyCount(shader);
            var sb = new List<string>();
            for (int i = 0; i < n; i++)
            {
                var name = ShaderUtil.GetPropertyName(shader, i);
                var desc = ShaderUtil.GetPropertyDescription(shader, i);
                var type = ShaderUtil.GetPropertyType(shader, i);
                string val = type switch
                {
                    ShaderUtil.ShaderPropertyType.Float or ShaderUtil.ShaderPropertyType.Range => mat.GetFloat(name).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                    ShaderUtil.ShaderPropertyType.Color => Fmt(mat.GetColor(name)),
                    ShaderUtil.ShaderPropertyType.Vector => Fmt(mat.GetVector(name)),
                    ShaderUtil.ShaderPropertyType.TexEnv => mat.GetTexture(name) ? mat.GetTexture(name).name : "NULL",
                    _ => "?"
                };
                sb.Add($"{name} [{type}] \"{desc}\" = {val}");
            }
            Debug.Log("[P3V] PROPRIÉTÉS EXPORTÉES (" + n + ") : " + string.Join(" ;; ", sb));
            Debug.Log($"[P3V] matériau interne : renderQueue={mat.renderQueue}, shader={mat.shader.name}");
        }

        static void ReportGraph(object graph)
        {
            // --- Target URP
            foreach (var t in EnumerateLists(graph, o => o.GetType().Name == "UniversalTarget"))
            {
                Debug.Log($"[P3V] SubTarget actif : {SubTargetName(t)}");
                foreach (var p in new[] { "surfaceType", "alphaMode", "renderFace", "zWriteControl", "zTestMode", "alphaClip", "allowMaterialOverride" })
                    Debug.Log($"[P3V]   {p} = {TryGet(t, p)}");
            }

            // --- Blackboard
            foreach (var p in EnumerateLists(graph, o => TryGet(o, "referenceName") != null))
            {
                var val = TryGet(p, "value");
                Debug.Log($"[P3V] PROP ref={TryGet(p, "referenceName")} display={TryGet(p, "displayName")} " +
                          $"type={p.GetType().Name} value={Fmt(val)} " +
                          $"colorMode={TryGet(p, "colorMode") ?? "-"} floatType={TryGet(p, "floatType") ?? "-"} " +
                          $"range={Fmt(TryGet(p, "rangeValues"))} exposed={TryGet(p, "generatePropertyBlock") ?? "-"}");
            }

            // --- Nœuds porteurs d'une valeur en dur
            foreach (var n in Nodes(graph))
            {
                var tn = n.GetType().Name;
                if (tn == "BlockNode" || tn == "PropertyNode") continue;
                var lines = new List<string>();
                foreach (var s in SlotsOf(n))
                {
                    var vt = TryGet(s, "valueType");
                    var vp = s.GetType().GetProperty("value", F);
                    if (vp == null) continue;                       // slot de sortie sans valeur
                    lines.Add($"slot {TryGet(s, "id")}:{TryGet(s, "displayName")} [{s.GetType().Name}, {vp.PropertyType.Name}] = {Fmt(vp.GetValue(s))}");
                }
                if (lines.Count > 0) Debug.Log($"[P3V] NODE {tn} :: " + string.Join(" ;; ", lines));
            }
        }

        static string SubTargetName(object target)
        {
            // Cherche un membre dont la VALEUR est un SubTarget (type dérivé de
            // UnityEditor.ShaderGraph.SubTarget / MainAssetSubShaderTarget), pas un compteur.
            var subBase = sg.GetType("UnityEditor.ShaderGraph.SubTarget")
                       ?? sg.GetType("UnityEditor.ShaderGraph.IMainTarget");
            foreach (var name in new[] { "activeSubTarget", "m_ActiveSubTarget", "subTarget" })
            {
                var v = TryGet(target, name);
                if (v == null || v is int || v is string) continue;
                var t = v.GetType();
                if (subBase != null && !subBase.IsInstanceOfType(v) && !t.Name.EndsWith("SubTarget")) continue;
                return t.FullName;
            }
            // Dernier recours : toute propriété dont le type de retour finit par "SubTarget".
            foreach (var p in target.GetType().GetProperties(F))
                if (p.PropertyType.Name.EndsWith("SubTarget"))
                {
                    object v = null;
                    try { v = p.GetValue(target); } catch { }
                    if (v != null) return v.GetType().FullName + " (via " + p.Name + ")";
                }
            return "INCONNU";
        }

        static object TryGet(object o, string name)
        {
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                var p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (p != null && p.CanRead) { try { return p.GetValue(o); } catch { return "<EX>"; } }
                var f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (f != null) { try { return f.GetValue(o); } catch { return "<EX>"; } }
            }
            return null;
        }
        static string Fmt(object v) => v == null ? "null" :
            v is Vector2 a ? $"({a.x:0.####};{a.y:0.####})" :
            v is Vector4 b ? $"({b.x:0.####};{b.y:0.####};{b.z:0.####};{b.w:0.####})" :
            v is Color c ? $"({c.r:0.####};{c.g:0.####};{c.b:0.####};{c.a:0.####})" :
            v is Matrix4x4 m ? $"[{m.m00:0.####};{m.m11:0.####};{m.m22:0.####};{m.m33:0.####}]" :
            v is string s ? "\"" + s + "\"" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);

        static bool SafeMatch(Func<object, bool> match, object e)
        {
            try { return match(e); } catch { return false; }
        }

        // Parcourt toutes les propriétés/champs de type liste de o, et garde les éléments
        // dont le type ou le contenu correspond au prédicat (sans connaître le nom du membre).
        static IEnumerable<object> EnumerateLists(object o, Func<object, bool> match)
        {
            var seen = new HashSet<object>();
            foreach (var m in o.GetType().GetMembers(F).OfType<PropertyInfo>().Where(p => typeof(IEnumerable).IsAssignableFrom(p.PropertyType) && p.PropertyType != typeof(string)))
            {
                object r = null;
                try { r = m.GetValue(o); } catch { continue; }
                if (r == null || r is string) continue;
                foreach (var e in ((IEnumerable)r).Cast<object>())
                    if (e != null && seen.Add(e) && SafeMatch(match, e)) yield return e;
            }
        }

        // ---------------------------------------------------------------- renderers
        static void VerifyRenderers()
        {
            foreach (var rp in new[] { "Assets/Settings/PC_Renderer.asset", "Assets/Settings/Mobile_Renderer.asset" })
            {
                var d = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>(rp);
                if (d == null) { Debug.LogError("[P3V] renderer absent : " + rp); continue; }
                Debug.Log($"[P3V] {rp} : {d.rendererFeatures.Count} feature(s)");
                foreach (var f in d.rendererFeatures)
                {
                    if (f == null) { Debug.LogError("[P3V]   feature NULL (référence cassée)"); continue; }
                    Debug.Log($"[P3V]   {f.name} ({f.GetType().Name})");
                    if (f is RenderObjects ro)
                    {
                        var s = ro.settings;
                        Debug.Log($"[P3V]     passTag={s.passTag}, event={s.Event}, queue={s.filterSettings.RenderQueueType}, " +
                                  $"layerMask={s.filterSettings.LayerMask.value} (Bomb={1 << LayerMask.NameToLayer("Bomb")}), " +
                                  $"overrideMode={s.overrideMode}, material={(s.overrideMaterial ? s.overrideMaterial.name : "NULL")}, " +
                                  $"overrideDepthState={s.overrideDepthState}, enableWrite={s.enableWrite}, test={s.depthCompareFunction}");
                    }
                }
            }
        }

        static void VerifySceneAndPrefabs()
        {
            Debug.Log($"[P3V] layer Bomb = {LayerMask.NameToLayer("Bomb")}");
            foreach (var pp in new[] { "Assets/Prefabs/Bombs/Bomb.prefab", "Assets/Prefabs/Fruits/Fruit_Bonus.prefab", "Assets/Prefabs/Slicing/SlicedPieceTemplate.prefab" })
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(pp);
                if (go == null) { Debug.LogError("[P3V] prefab absent : " + pp); continue; }
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                    Debug.Log($"[P3V] {pp} :: {r.name} layer={LayerMask.LayerToName(r.gameObject.layer)} mats=[" +
                              string.Join(",", r.sharedMaterials.Select(m => m ? m.name : "null")) + "]");
                var dp = go.GetComponent<DissolvablePiece>();
                if (dp != null)
                {
                    var so = new SerializedObject(dp);
                    var sp = so.FindProperty("strategy");
                    Debug.Log($"[P3V]   DissolvablePiece strategy={sp.enumDisplayNames[sp.enumValueIndex]} duration={so.FindProperty("duration").floatValue}");
                }
            }
            Debug.Log("[P3V] PropertyToID(\"_Dissolve\") = " + Shader.PropertyToID("_Dissolve") +
                      " ; référence lue dans le graphe ci-dessus (doit être _Dissolve)");
        }
    }
}
