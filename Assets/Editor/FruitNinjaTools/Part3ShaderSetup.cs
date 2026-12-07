// Part 3 — génération des Shader Graphs, matériaux, layer Bomb et Render Objects BombXRay.
// Tout passe par l'API du paquet ShaderGraph (types internal -> réflexion, recette validée
// par ShaderGraphProbe.CreateTestGraph) ; aucune édition manuelle de JSON/YAML.
//
// Batchmode :
//   Unity.exe -batchmode -quit -projectPath . -executeMethod FruitNinjaTools.Part3ShaderSetup.Run
// Contrôle seul (assets + ShaderHasError) :
//   ... -executeMethod FruitNinjaTools.Part3ShaderSetup.Verify
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace FruitNinjaTools
{
    public static class Part3ShaderSetup
    {
        const string DirGraph = "Assets/FX/Shaders";
        const string DirMat = "Assets/Materials/Part3";
        const string NoiseSrc = ".aibox/scratch/hub-unity/T_Noise_Tileable_256.png";
        const string NoiseAsset = "Assets/Textures/T_Noise_Tileable_256.png";
        const string DissolveAsset = DirGraph + "/DissolveShader.shadergraph";
        const string BombLitPath = DirGraph + "/SG_Bomb_Readable.shadergraph";
        const string BombUnlitPath = DirGraph + "/SG_Bomb_Readable_Unlit.shadergraph";
        const string XRayPath = DirGraph + "/SG_XRay_Silhouette.shadergraph";
        const string PrefabBomb = "Assets/Prefabs/Bombs/Bomb.prefab";
        const string PrefabBonus = "Assets/Prefabs/Fruits/Fruit_Bonus.prefab";

        static Assembly sg, urpEd, urpRt;
        static readonly List<string> report = new List<string>();

        // ---------------------------------------------------------------- helpers SG
        static Type T(string n) => FindType(sg, "UnityEditor.ShaderGraph." + n)
            ?? throw new Exception("Type ShaderGraph introuvable : " + n);
        // Les enums/structs peuvent être imbriqués dans un node (ColorMode dans ColorNode…) :
        // on cherche aussi les types imbriqués publics, sans lire le paquet.
        static Type FindType(Assembly a, string full)
        {
            var t = a.GetType(full);
            if (t != null) return t;
            string simple = full.Substring(full.LastIndexOf('.') + 1);
            var all = a.GetTypes();
            foreach (var cand in all)
                if (cand.Name == simple) return cand;   // imbriqué ou non, public ou internal
            Debug.Log($"[Part3Setup] {full} absent ; candidats contenant '{simple}' : " +
                      string.Join(", ", all.Where(x => x.Name.Contains(simple)).Select(x => x.FullName).Take(12)));
            return null;
        }
        static Type TI(string n) => sg.GetType("UnityEditor.ShaderGraph.Internal." + n)
            ?? throw new Exception("Type ShaderGraph.Internal introuvable : " + n);
        static object New(Type t) => Activator.CreateInstance(t,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, null, null);
        static object New(string n) => New(T(n));

        // Invoke avec complétion des paramètres optionnels (non remplis par MethodInfo.Invoke).
        static object Call(object o, string m, params object[] a)
        {
            var ms = o.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Where(x => x.Name == m && !x.IsGenericMethod).OrderBy(x => x.GetParameters().Length).ToArray();
            foreach (var mi in ms)
            {
                var ps = mi.GetParameters();
                if (ps.Length < a.Length) continue;
                var full = new object[ps.Length];
                for (int i = 0; i < ps.Length; i++)
                    full[i] = i < a.Length ? a[i]
                        : ps[i].HasDefaultValue ? ps[i].DefaultValue
                        : ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null;
                try { return mi.Invoke(o, full); }
                catch (TargetParameterCountException) { }
            }
            throw new Exception($"{o.GetType().Name}.{m} : aucune surcharge pour {a.Length} argument(s)");
        }
        // Propriété ou champ sérialisé (les types internal mélangent les deux).
        static void SetProp(object o, string name, object val)
        {
            const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                var p = t.GetProperty(name, F | BindingFlags.DeclaredOnly);
                if (p != null && p.CanWrite) { p.SetValue(o, val); return; }
                var f = t.GetField(name, F | BindingFlags.DeclaredOnly);
                if (f != null) { f.SetValue(o, val); return; }
            }
            throw new Exception($"{o.GetType().Name}.{name} introuvable");
        }
        static object GetProp(object o, string name)
        {
            var p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p == null) throw new Exception($"{o.GetType().Name}.{name} introuvable");
            return p.GetValue(o);
        }
        static object SlotVal(object node, int slotId, object val)
        {
            // Valeur d'entrée en dur (ex. Step Edge = 0,001 ; Remap InMinMax = (-1,1)).
            // FindInputSlot<T> est générique : on prend la surcharge non générique à 1 argument.
            const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var cands = node.GetType().GetMethods(F).Where(m => m.Name == "FindInputSlot"
                            && m.GetParameters().Length == 1).ToArray();
            // Forme VÉRIFIÉE par la vidange (sg-dissolve-dump.txt) : GetSlots<T>(List<T>)
            // REMPLIT la liste (retour void). Pas de surcharge non générique.
            var slotBase = T("MaterialSlot");
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(slotBase));
            var getSlots = node.GetType().GetMethods(F).First(m => m.Name == "GetSlots"
                && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
            getSlots.MakeGenericMethod(slotBase).Invoke(node, new object[] { list });
            object slot = null;
            foreach (var s in list) if (s != null && (int)GetProp(s, "id") == slotId) { slot = s; break; }
            if (slot == null) throw new Exception($"{node.GetType().Name} : slot {slotId} introuvable");
            // Conversion explicite selon le type DÉCLARÉ du slot (cas général).
            var vp = slot.GetType().GetProperty("value", F);
            if (vp == null) throw new Exception($"{node.GetType().Name} slot {slotId} ({slot.GetType().Name}) : propriété value introuvable");
            var v = val is Vector4 vv ? vv : new Vector4(Convert.ToSingle(val), Convert.ToSingle(val), Convert.ToSingle(val), Convert.ToSingle(val));
            object converted;
            if (vp.PropertyType == typeof(float)) converted = v.x;
            else if (vp.PropertyType == typeof(Vector2)) converted = (Vector2)v;
            else if (vp.PropertyType == typeof(Vector3)) converted = (Vector3)v;
            else if (vp.PropertyType == typeof(Vector4)) converted = v;
            else if (vp.PropertyType == typeof(Color)) converted = (Color)v;
            else if (vp.PropertyType == typeof(Matrix4x4)) converted = new Matrix4x4(v, v, v, v);
            else throw new Exception($"SlotVal : type de slot non géré — nœud {node.GetType().Name}, slot {slotId} ({slot.GetType().Name}), type attendu {vp.PropertyType.FullName}");
            vp.SetValue(slot, converted);
            return node;
        }

        static object Node(object graph, string typeName)
        {
            var n = New(typeName);
            Call(graph, "AddNode", n);
            return n;
        }
        static object Edge(object graph, object from, int fromSlot, object to, int toSlot)
        {
            var sr = sg.GetType("UnityEditor.Graphing.SlotReference");
            var ctor = sr.GetConstructor(new[] { T("AbstractMaterialNode"), typeof(int) });
            var e = Call(graph, "Connect", ctor.Invoke(new[] { from, (object)fromSlot }),
                                           ctor.Invoke(new[] { to, (object)toSlot }));
            if (e == null) throw new Exception($"Connect refusé : {from.GetType().Name}[{fromSlot}] -> {to.GetType().Name}[{toSlot}]");
            return e;
        }
        static object Block(object graph, string name)
        {
            var bt = T("BlockNode");
            var nodes = (IEnumerable)graph.GetType().GetMethod("GetNodes").MakeGenericMethod(bt).Invoke(graph, null);
            foreach (var n in nodes)
            {
                var d = GetProp(n, "descriptor");
                if (d != null && (string)d.GetType().GetProperty("name").GetValue(d) == name) return n;
            }
            throw new Exception("BlockNode introuvable : " + name);
        }
        static object ToBlock(object graph, object from, int slot, string block)
            => Edge(graph, from, slot, Block(graph, block), 0);

        // ---------------------------------------------------------------- propriétés
        static object Prop(Type t, string display, string reference)
        {
            var p = New(t);
            SetProp(p, "displayName", display);
            SetProp(p, "generatePropertyBlock", true);
            SetProp(p, "overrideReferenceName", reference);
            return p;
        }
        static object PColor(object graph, string display, string reference, Color c, bool hdr)
        {
            var p = Prop(TI("ColorShaderProperty"), display, reference);
            SetProp(p, "value", c);
            if (hdr) SetProp(p, "colorMode", Enum.Parse(T("ColorMode"), "HDR"));
            Call(graph, "AddGraphInput", p, -1);
            return p;
        }
        static object PFloat(object graph, string display, string reference, float v, bool slider = false)
        {
            var p = Prop(TI("Vector1ShaderProperty"), display, reference);
            SetProp(p, "value", v);
            if (slider)
            {
                SetProp(p, "floatType", Enum.Parse(sg.GetType("UnityEditor.ShaderGraph.Internal.FloatType"), "Slider"));
                SetProp(p, "rangeValues", new Vector2(0f, 1f));
            }
            Call(graph, "AddGraphInput", p, -1);
            return p;
        }
        static object PTexture(object graph, string display, string reference, Texture tex, bool main = false)
        {
            var t = TI("Texture2DShaderProperty");
            var p = Prop(t, display, reference);
            var st = New(TI("SerializableTexture"));
            SetProp(st, "texture", tex);
            SetProp(p, "value", st);
            if (main) SetProp(p, "isMainTexture", true);
            Call(graph, "AddGraphInput", p, -1);
            return p;
        }
        static object PNode(object graph, object prop)
        {
            var n = New("PropertyNode");
            SetProp(n, "property", prop);
            Call(graph, "AddNode", n);
            return n;
        }

        // ---------------------------------------------------------------- graphe
        static object NewGraph(bool lit, bool transparent, bool alphaClip, bool bothFaces)
        {
            var graph = New("GraphData");
            var tt = urpEd.GetType("UnityEditor.Rendering.Universal.ShaderGraph.UniversalTarget");
            var target = Activator.CreateInstance(tt);
            var subName = lit ? "UniversalLitSubTarget" : "UniversalUnlitSubTarget";
            var subType = urpEd.GetType("UnityEditor.Rendering.Universal.ShaderGraph." + subName);
            var trySet = tt.GetMethods().First(m => m.Name == "TrySetActiveSubTarget");
            var args = new object[trySet.GetParameters().Length];
            args[0] = subType;
            for (int i = 1; i < args.Length; i++)
                args[i] = trySet.GetParameters()[i].HasDefaultValue ? trySet.GetParameters()[i].DefaultValue : null;
            trySet.Invoke(target, args);
            // Le SubTarget doit être ACTIVÉ : TrySetActiveSubTarget a un résultat (booléen de
            // retour et/ou paramètre out). Sans ce test, un échec silencieux laisserait le
            // graphe cibler le mauvais shader ; le matériau rendrait quand même, pas comme attendu.
            var ret = trySet.Invoke(target, args);
            object created = args.Length > 1 ? args[1] : null;
            var gp = urpEd.GetType("UnityEditor.Rendering.Universal.ShaderGraph.UniversalTarget")
                .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(p => p.Name.EndsWith("ubTarget") && p.PropertyType.Name.EndsWith("SubTarget"));
            object active = gp != null ? gp.GetValue(target) : null;
            string proof = (created ?? active)?.GetType().Name ?? "null";
            if ((ret is bool b && !b) || created == null && active == null)
                throw new Exception($"TrySetActiveSubTarget({subName}) échoue (ret={ret}, créé={proof}) : SubTarget non activé");
            if (proof != "null" && !proof.Contains(lit ? "Lit" : "Unlit"))
                throw new Exception($"SubTarget actif = {proof}, attendu {subName}");
            report.Add($"SubTarget activé et vérifié : {proof}");

            SetProp(target, "surfaceType", Enum.Parse(urpEd.GetType("UnityEditor.Rendering.Universal.ShaderGraph.SurfaceType"),
                transparent ? "Transparent" : "Opaque"));
            if (transparent)
            {
                SetProp(target, "alphaMode", Enum.Parse(urpEd.GetType("UnityEditor.Rendering.Universal.ShaderGraph.AlphaMode"), "Alpha"));
                SetProp(target, "zWriteControl", Enum.Parse(urpEd.GetType("UnityEditor.Rendering.Universal.ShaderGraph.ZWriteControl"), "ForceDisabled"));
            }
            SetProp(target, "renderFace", Enum.Parse(urpEd.GetType("UnityEditor.Rendering.Universal.ShaderGraph.RenderFace"),
                bothFaces ? "Both" : "Front"));
            SetProp(target, "alphaClip", alphaClip);

            var bf = T("BlockFields");
            var vd = bf.GetNestedType("VertexDescription");
            var sd = bf.GetNestedType("SurfaceDescription");
            var names = new List<string> { "Position", "Normal", "Tangent", "BaseColor" };
            if (lit) names.AddRange(new[] { "NormalTS", "Metallic", "Smoothness", "Occlusion" });
            names.Add("Emission");
            if (transparent || alphaClip) names.Add("Alpha");
            if (alphaClip) names.Add("AlphaClipThreshold");
            var descType = T("BlockFieldDescriptor");
            var blocks = Array.CreateInstance(descType, names.Count);
            for (int i = 0; i < names.Count; i++)
            {
                var f = vd.GetField(names[i]) ?? sd.GetField(names[i]);
                if (f == null) throw new Exception("BlockFieldDescriptor introuvable : " + names[i]);
                blocks.SetValue(f.GetValue(null), i);
            }
            var targets = Array.CreateInstance(T("Target"), 1);
            targets.SetValue(target, 0);
            Call(graph, "AddContexts");
            Call(graph, "InitializeOutputs", targets, blocks);
            var cat = T("CategoryData").GetMethod("DefaultCategory", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            var catArgs = new object[cat.GetParameters().Length];
            Call(graph, "AddCategory", cat.Invoke(null, catArgs));
            SetProp(graph, "path", "Shader Graphs");
            return graph;
        }

        static void SaveGraph(object graph, string path)
        {
            var mj = sg.GetType("UnityEditor.ShaderGraph.Serialization.MultiJson");
            string json = (string)mj.GetMethod("Serialize", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new[] { graph });
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, json);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            report.Add($"graphe écrit : {path} ({json.Length} car.)");
        }

        // Chaîne commune bombe/bonus : liseré Fresnel × proximité × pulsation -> Emission.
        // Base Color = Sample Texture 2D(_BaseMap) × _BaseColor.
        static void BuildBombGraph(object graph, Texture bombTex)
        {
            var baseMap = PTexture(graph, "BaseMap", "_BaseMap", bombTex, main: true);
            var baseColor = PColor(graph, "BaseColor", "_BaseColor", Color.white, hdr: false);
            var rimColor = PColor(graph, "RimColor", "_RimColor", new Color(1f, 0.35f, 0.1f, 1f), hdr: true);
            var rimPower = PFloat(graph, "RimPower", "_RimPower", 3f);
            var rimIntensity = PFloat(graph, "RimIntensity", "_RimIntensity", 2f);
            var rimFloor = PFloat(graph, "RimFloor", "_RimFloor", 0.3f, slider: true);
            var nearD = PFloat(graph, "NearDistance", "_NearDistance", 1.5f);
            var farD = PFloat(graph, "FarDistance", "_FarDistance", 4.5f);
            var pulseSpeed = PFloat(graph, "PulseSpeed", "_PulseSpeed", 0.8f, slider: true);
            var pulseMin = PFloat(graph, "PulseMin", "_PulseMin", 0.6f);
            var pulseMax = PFloat(graph, "PulseMax", "_PulseMax", 1f);

            // Base Color
            var sample = Node(graph, "SampleTexture2DNode");
            Edge(graph, PNode(graph, baseMap), 0, sample, 1);          // Texture
            var tint = Node(graph, "MultiplyNode");
            Edge(graph, sample, 0, tint, 0);
            Edge(graph, PNode(graph, baseColor), 0, tint, 1);
            ToBlock(graph, tint, 2, "BaseColor");

            // liseré = Fresnel Effect(Power = _RimPower)
            var fresnel = Node(graph, "FresnelNode");
            Edge(graph, PNode(graph, rimPower), 0, fresnel, 2);

            // distance = Distance(Object.Position, Camera.Position)
            var objPos = Node(graph, "ObjectNode");
            var camPos = Node(graph, "CameraNode");
            var dist = Node(graph, "DistanceNode");
            Edge(graph, objPos, 0, dist, 0);
            Edge(graph, camPos, 0, dist, 1);

            // proximité = One Minus(Smoothstep(_NearDistance, _FarDistance, distance))
            var smooth = Node(graph, "SmoothstepNode");
            Edge(graph, PNode(graph, nearD), 0, smooth, 0);
            Edge(graph, PNode(graph, farD), 0, smooth, 1);
            Edge(graph, dist, 2, smooth, 2);
            var oneMinus = Node(graph, "OneMinusNode");
            Edge(graph, smooth, 3, oneMinus, 0);

            // facteur = Lerp(A = _RimFloor, B = 1, T = proximité)
            var factor = Node(graph, "LerpNode");
            Edge(graph, PNode(graph, rimFloor), 0, factor, 0);
            SlotVal(factor, 1, new Vector4(1f, 1f, 1f, 1f));
            Edge(graph, oneMinus, 1, factor, 2);

            // pulsation = Remap(Sine(Time.Time × 6,2832 × _PulseSpeed), (-1;1), (_PulseMin;_PulseMax))
            var time = Node(graph, "TimeNode");
            var mulSpeed = Node(graph, "MultiplyNode");
            Edge(graph, time, 0, mulSpeed, 0);
            Edge(graph, PNode(graph, pulseSpeed), 0, mulSpeed, 1);
            var mulTau = Node(graph, "MultiplyNode");
            Edge(graph, mulSpeed, 2, mulTau, 0);
            SlotVal(mulTau, 1, new Vector4(6.2832f, 6.2832f, 6.2832f, 6.2832f));
            var sine = Node(graph, "SineNode");
            Edge(graph, mulTau, 2, sine, 0);
            var outRange = Node(graph, "Vector2Node");
            Edge(graph, PNode(graph, pulseMin), 0, outRange, 1);
            Edge(graph, PNode(graph, pulseMax), 0, outRange, 2);
            var remap = Node(graph, "RemapNode");
            Edge(graph, sine, 1, remap, 0);
            SlotVal(remap, 1, new Vector4(-1f, 1f, 0f, 0f));
            Edge(graph, outRange, 0, remap, 2);

            // Emission = _RimColor × liseré × _RimIntensity × facteur × pulsation
            var m1 = Node(graph, "MultiplyNode");
            Edge(graph, PNode(graph, rimColor), 0, m1, 0);
            Edge(graph, fresnel, 3, m1, 1);
            var m2 = Node(graph, "MultiplyNode");
            Edge(graph, m1, 2, m2, 0);
            Edge(graph, PNode(graph, rimIntensity), 0, m2, 1);
            var m3 = Node(graph, "MultiplyNode");
            Edge(graph, m2, 2, m3, 0);
            Edge(graph, factor, 3, m3, 1);
            var m4 = Node(graph, "MultiplyNode");
            Edge(graph, m3, 2, m4, 0);
            Edge(graph, remap, 3, m4, 1);
            ToBlock(graph, m4, 2, "Emission");
        }

        static void BuildXRayGraph(object graph)
        {
            var col = PColor(graph, "XRayColor", "_XRayColor", new Color(1f, 0.4f, 0.1f, 1f), hdr: false);
            var pow = PFloat(graph, "XRayPower", "_XRayPower", 2f);
            var center = PFloat(graph, "XRayCenterAlpha", "_XRayCenterAlpha", 0.1f);
            var opacity = PFloat(graph, "XRayOpacity", "_XRayOpacity", 0.8f);

            ToBlock(graph, PNode(graph, col), 0, "BaseColor");
            var fresnel = Node(graph, "FresnelNode");
            Edge(graph, PNode(graph, pow), 0, fresnel, 2);
            var mul = Node(graph, "MultiplyNode");
            Edge(graph, fresnel, 3, mul, 0);
            Edge(graph, PNode(graph, opacity), 0, mul, 1);
            var lerp = Node(graph, "LerpNode");
            Edge(graph, PNode(graph, center), 0, lerp, 0);
            SlotVal(lerp, 1, new Vector4(1f, 1f, 1f, 1f));
            Edge(graph, mul, 2, lerp, 2);
            ToBlock(graph, lerp, 3, "Alpha");
        }

        // DissolveShader corrigé (5 défauts) : références exactes, _NoiseMap échantillonné
        // au lieu de Simple Noise, NoiseScale 1..2, bord Smoothstep, émission coupée à 0.
        static void BuildDissolveGraph(object graph, Texture fruitTex, Texture noiseTex)
        {
            var baseMap = PTexture(graph, "Base Texture2D", "_BaseMap", fruitTex, main: true);
            var dissolve = PFloat(graph, "Dissolvance", "_Dissolve", 0f, slider: true);
            var edgeWidth = PFloat(graph, "Edge Width", "_EdgeWidth", 0.05f);
            var edgeColor = PColor(graph, "Edge Color", "_EdgeColor", new Color(1f, 0.55f, 0.1f, 1f), hdr: true);
            var noiseScale = PFloat(graph, "Noise Scale", "_NoiseScale", 1.5f);
            var noiseMap = PTexture(graph, "Noise Map", "_NoiseMap", noiseTex);

            var sample = Node(graph, "SampleTexture2DNode");
            Edge(graph, PNode(graph, baseMap), 0, sample, 1);
            ToBlock(graph, sample, 0, "BaseColor");

            // bruit = Sample Texture 2D(_NoiseMap, UV = Tiling And Offset(Tiling = _NoiseScale)).R
            var tiling = Node(graph, "TilingAndOffsetNode");
            Edge(graph, PNode(graph, noiseScale), 0, tiling, 1);
            var noiseSample = Node(graph, "SampleTexture2DNode");
            Edge(graph, PNode(graph, noiseMap), 0, noiseSample, 1);
            Edge(graph, tiling, 3, noiseSample, 2);

            ToBlock(graph, noiseSample, 4, "Alpha");
            ToBlock(graph, PNode(graph, dissolve), 0, "AlphaClipThreshold");

            // bord = One Minus(Smoothstep(Edge1 = _Dissolve, Edge2 = _Dissolve + _EdgeWidth, In = bruit))
            var add = Node(graph, "AddNode");
            Edge(graph, PNode(graph, dissolve), 0, add, 0);
            Edge(graph, PNode(graph, edgeWidth), 0, add, 1);
            var smooth = Node(graph, "SmoothstepNode");
            Edge(graph, PNode(graph, dissolve), 0, smooth, 0);
            Edge(graph, add, 2, smooth, 1);
            Edge(graph, noiseSample, 4, smooth, 2);
            var bord = Node(graph, "OneMinusNode");
            Edge(graph, smooth, 3, bord, 0);

            // actif = Step(Edge = 0,001, In = _Dissolve) ; Emission = _EdgeColor × bord × actif
            var actif = Node(graph, "StepNode");
            SlotVal(actif, 0, new Vector4(0.001f, 0.001f, 0.001f, 0.001f));
            Edge(graph, PNode(graph, dissolve), 0, actif, 1);
            var m1 = Node(graph, "MultiplyNode");
            Edge(graph, PNode(graph, edgeColor), 0, m1, 0);
            Edge(graph, bord, 1, m1, 1);
            var m2 = Node(graph, "MultiplyNode");
            Edge(graph, m1, 2, m2, 0);
            Edge(graph, actif, 2, m2, 1);
            ToBlock(graph, m2, 2, "Emission");
        }

        // ---------------------------------------------------------------- matériaux
        static Material MakeMaterial(string path, string shaderPath, Action<Material> setup)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(shaderPath);
            if (shader == null) throw new Exception("Shader non chargé : " + shaderPath);
            if (ShaderUtil.ShaderHasError(shader))
            {
                foreach (var m in ShaderUtil.GetShaderMessages(shader))
                    report.Add($"ERREUR shader {shaderPath} : {m.message} (ligne {m.line})");
                throw new Exception("Shader en erreur : " + shaderPath);
            }
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                AssetDatabase.CreateAsset(mat, path);
            }
            else mat.shader = shader;
            setup?.Invoke(mat);
            EditorUtility.SetDirty(mat);
            report.Add("matériau : " + path);
            return mat;
        }

        static void AssignMaterial(string prefabPath, Material mat)
        {
            var root = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                int n = 0;
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (r is ParticleSystemRenderer) continue;
                    var mats = r.sharedMaterials;
                    if (mats.Length == 0) mats = new Material[1];
                    for (int i = 0; i < mats.Length; i++) mats[i] = mat;
                    r.sharedMaterials = mats;
                    n++;
                }
                if (n == 0) throw new Exception("aucun Renderer dans " + prefabPath);
                PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
                report.Add($"{prefabPath} : matériau appliqué sur {n} renderer(s)");
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        static int EnsureBombLayer()
        {
            var tm = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0];
            var so = new SerializedObject(tm);
            var layers = so.FindProperty("layers");
            for (int i = 8; i < layers.arraySize; i++)
                if (layers.GetArrayElementAtIndex(i).stringValue == "Bomb") return i;
            for (int i = 8; i < layers.arraySize; i++)
            {
                var el = layers.GetArrayElementAtIndex(i);
                if (string.IsNullOrEmpty(el.stringValue))
                {
                    el.stringValue = "Bomb";
                    so.ApplyModifiedProperties();
                    AssetDatabase.SaveAssets();
                    report.Add("layer Bomb créé à l'index " + i);
                    return i;
                }
            }
            throw new Exception("aucun slot de layer libre");
        }

        static void SetLayerRecursive(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform c in go.transform) SetLayerRecursive(c.gameObject, layer);
        }

        static void AddBombXRay(string rendererPath, Material xray, int bombLayer)
        {
            var data = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>(rendererPath);
            if (data == null) throw new Exception("renderer introuvable : " + rendererPath);

            // Feature déjà présente ? (idempotence : on ne duplique pas)
            foreach (var f in data.rendererFeatures)
                if (f is RenderObjects ro && ro.settings != null && ro.settings.passTag == "BombXRay")
                {
                    ConfigureXRay(ro, xray, bombLayer);
                    EditorUtility.SetDirty(f);
                    report.Add($"{rendererPath} : BombXRay déjà présent, réglages réappliqués");
                    AssetDatabase.SaveAssets();
                    return;
                }

            var feature = ScriptableObject.CreateInstance<RenderObjects>();
            feature.name = "BombXRay";
            ConfigureXRay(feature, xray, bombLayer);
            AssetDatabase.AddObjectToAsset(feature, data);
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId);

            // Recette officielle URP (ScriptableRendererDataEditor.AddComponent) : sous-asset
            // + liste m_RendererFeatures + map des identifiants locaux, via SerializedObject.
            var so = new SerializedObject(data);
            var list = so.FindProperty("m_RendererFeatures");
            var map = so.FindProperty("m_RendererFeatureMap");
            list.arraySize++;
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = feature;
            map.arraySize++;
            map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
            so.ApplyModifiedProperties();
            data.SetDirty();
            EditorUtility.SetDirty(data);
            EditorUtility.SetDirty(feature);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(rendererPath, ImportAssetOptions.ForceUpdate);
            report.Add($"{rendererPath} : BombXRay ajouté (localId {localId})");
        }

        static void ConfigureXRay(RenderObjects f, Material xray, int bombLayer)
        {
            var s = f.settings;
            s.passTag = "BombXRay";
            s.Event = RenderPassEvent.AfterRenderingOpaques;
            s.filterSettings.RenderQueueType = RenderQueueType.Opaque;
            s.filterSettings.LayerMask = 1 << bombLayer;
            s.overrideMode = RenderObjects.RenderObjectsSettings.OverrideMaterialMode.Material;
            s.overrideMaterial = xray;
            s.overrideMaterialPassIndex = 0;
            s.overrideDepthState = true;
            s.enableWrite = false;
            s.depthCompareFunction = CompareFunction.Greater;
        }

        // ---------------------------------------------------------------- prefab morceaux + Slicer
        const string PiecePrefab = "Assets/Prefabs/Slicing/SlicedPieceTemplate.prefab";

        static void SetupPiecePrefabAndSlicer(Material dissolveMat)
        {
            // Prefab template des morceaux : MeshFilter + MeshRenderer + SlicedPiece
            // + DissolvablePiece ( Awake crée l'instance/le block au préremplissage du pool).
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(PiecePrefab);
            if (existing == null)
            {
                var go = new GameObject("SlicedPieceTemplate");
                go.AddComponent<MeshFilter>();
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = new[] { dissolveMat, dissolveMat };
                go.AddComponent<SlicedPiece>();
                go.AddComponent<DissolvablePiece>();
                Directory.CreateDirectory(Path.GetDirectoryName(PiecePrefab));
                PrefabUtility.SaveAsPrefabAsset(go, PiecePrefab);
                UnityEngine.Object.DestroyImmediate(go);
                report.Add("prefab morceaux créé : " + PiecePrefab);
            }
            else report.Add("prefab morceaux déjà présent : " + PiecePrefab);

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PiecePrefab);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(DissolveAsset);
            var scenePath = "Assets/Scenes/FruitNinjaVR_Main.unity";
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(
                scenePath, UnityEditor.SceneManagement.OpenSceneMode.Single);
            int n = 0;
            foreach (var s in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Slicer>(true)))
            {
                var so = new SerializedObject(s);
                so.FindProperty("piecePrefabOverride").objectReferenceValue = prefab;
                so.FindProperty("dissolveShader").objectReferenceValue = shader;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(s);
                n++;
            }
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
            report.Add($"scène {scenePath} : {n} Slicer(s) branché(s) sur le prefab de morceaux + DissolveShader");
            if (n == 0) throw new Exception("aucun Slicer dans la scène " + scenePath);
        }

        // ---------------------------------------------------------------- vidange du graphe fourni
        // Lancement de secours (décision maître) : lire sur un graphe QUI MARCHE la forme
        // exacte des slots (type, concreteValueType, valeur stockée) + les signatures des
        // méthodes de l'API. Sortie : .aibox/scratch/hub-unity/sg-dissolve-dump.txt.
        public static void DumpProvidedGraph()
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                sg = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "Unity.ShaderGraph.Editor");
                const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

                // 1. signatures des méthodes « slot » sur AbstractMaterialNode / MaterialSlot
                foreach (var tn in new[] { "AbstractMaterialNode", "MaterialSlot", "Vector1MaterialSlot", "DynamicValueMaterialSlot", "DynamicVectorMaterialSlot" })
                {
                    var t = sg.GetType("UnityEditor.ShaderGraph." + tn) ?? sg.GetType("UnityEditor.Graphing." + tn);
                    if (t == null) { sb.AppendLine($"== {tn} : TYPE INTROUVABLE"); continue; }
                    sb.AppendLine($"== {t.FullName} (base {t.BaseType?.Name})");
                    foreach (var m in t.GetMethods(F | BindingFlags.DeclaredOnly)
                                 .Where(m => m.Name.Contains("Slot") || m.Name == "value" || m.Name.StartsWith("get_") || m.Name.StartsWith("set_"))
                                 .OrderBy(m => m.Name).Take(60))
                        sb.AppendLine("  M " + m);
                    foreach (var p in t.GetProperties(F | BindingFlags.DeclaredOnly).Take(40))
                        sb.AppendLine("  P " + p.PropertyType.Name + " " + p.Name + (p.CanWrite ? " {get;set;}" : " {get;}"));
                    foreach (var f in t.GetFields(F | BindingFlags.DeclaredOnly).Where(f => f.Name.Contains("alue") || f.Name.Contains("slot")).Take(20))
                        sb.AppendLine("  F " + f.FieldType.Name + " " + f.Name);
                }

                // 2. le graphe fourni, désérialisé par l'API du paquet
                string json = File.ReadAllText(DissolveAsset);
                var mj = sg.GetType("UnityEditor.ShaderGraph.Serialization.MultiJson");
                var deser = mj.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .First(m => m.Name == "Deserialize" && m.IsGenericMethodDefinition && m.GetParameters().Length >= 1);
                var ps = deser.GetParameters();
                var args = new object[ps.Length];
                args[0] = json;
                for (int i = 1; i < ps.Length; i++)
                    args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : (ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null);
                var graph = deser.MakeGenericMethod(T("GraphData")).Invoke(null, args);
                sb.AppendLine("== graphe fourni désérialisé : " + (graph != null));

                var nodeType = T("AbstractMaterialNode");
                var getNodes = graph.GetType().GetMethods().First(m => m.Name == "GetNodes" && m.IsGenericMethodDefinition
                    && m.GetGenericArguments().Length == 1 && m.GetParameters().Length == 0);
                var nodes = ((IEnumerable)getNodes.MakeGenericMethod(nodeType).Invoke(graph, null)).Cast<object>().ToArray();
                sb.AppendLine($"== {nodes.Length} nœuds");
                foreach (var n in nodes)
                {
                    sb.AppendLine($"NODE {n.GetType().Name} name='{GetProp(n, "name")}'");
                    // énumération des slots : toutes les méthodes non génériques à 0 paramètre
                    foreach (var m in n.GetType().GetMethods(F).Where(m => !m.IsGenericMethod && m.GetParameters().Length == 0
                                 && (m.Name == "GetInputSlots" || m.Name == "GetOutputSlots" || m.Name == "GetSlots")))
                    {
                        object r = null;
                        try { r = m.Invoke(n, null); } catch (Exception e) { sb.AppendLine($"  {m.Name}() -> EX {e.InnerException?.GetType().Name}"); continue; }
                        if (r is IEnumerable en && !(r is string))
                        {
                            foreach (var s in en)
                            {
                                if (s == null) continue;
                                string line = $"  [{m.Name}] {s.GetType().Name}";
                                foreach (var pn in new[] { "id", "displayName", "slotValueType", "concreteValueType", "value", "concreteValue" })
                                {
                                    try
                                    {
                                        var pp = s.GetType().GetProperty(pn, F);
                                        if (pp != null) line += $" {pn}={pp.GetValue(s)}";
                                        else
                                        {
                                            var ff = s.GetType().GetField(pn, F);
                                            if (ff != null) line += $" {pn}(field)={ff.GetValue(s)}";
                                        }
                                    }
                                    catch (Exception e) { line += $" {pn}=EX:{e.InnerException?.GetType().Name ?? e.GetType().Name}"; }
                                }
                                sb.AppendLine(line);
                            }
                        }
                        else sb.AppendLine($"  {m.Name}() -> {r?.GetType().Name ?? "null"} (non énumérable)");
                        break; // une seule méthode suffit par node si elle a rendu des slots
                    }
                }
                File.WriteAllText(".aibox/scratch/hub-unity/sg-dissolve-dump.txt", sb.ToString());
                Debug.Log("[Part3Dump] OK : .aibox/scratch/hub-unity/sg-dissolve-dump.txt");
            }
            catch (Exception e)
            {
                File.WriteAllText(".aibox/scratch/hub-unity/sg-dissolve-dump.txt", sb.ToString() + "\nEXCEPTION " + e);
                Debug.LogError("[Part3Dump] ÉCHEC : " + e);
                EditorApplication.Exit(1);
            }
        }

        // ---------------------------------------------------------------- entrée
        public static void Run()
        {
            try
            {
                sg = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "Unity.ShaderGraph.Editor");
                urpEd = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "Unity.RenderPipelines.Universal.Editor");
                urpRt = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "Unity.RenderPipelines.Universal.Runtime");

                // 1. texture de bruit : sRGB off + Repeat (réglages d'import du sujet)
                Directory.CreateDirectory("Assets/Textures");
                if (!File.Exists(NoiseAsset))
                {
                    if (!File.Exists(NoiseSrc)) throw new Exception("texture de bruit fournie absente : " + NoiseSrc);
                    File.Copy(NoiseSrc, NoiseAsset);
                    AssetDatabase.ImportAsset(NoiseAsset, ImportAssetOptions.ForceUpdate);
                }
                var ti = (TextureImporter)AssetImporter.GetAtPath(NoiseAsset);
                ti.sRGBTexture = false;
                ti.wrapMode = TextureWrapMode.Repeat;
                ti.textureType = TextureImporterType.Default;
                ti.SaveAndReimport();
                var noiseTex = AssetDatabase.LoadAssetAtPath<Texture2D>(NoiseAsset);
                report.Add("texture bruit : " + NoiseAsset + " (sRGB off, Repeat)");

                // 2. DissolveShader fourni importé tel quel (copie, pas de déplacement d'asset)
                if (!File.Exists(DissolveAsset))
                {
                    Directory.CreateDirectory(DirGraph);
                    File.Copy(".aibox/scratch/hub-unity/DissolveShader-fourni.shadergraph", DissolveAsset);
                    AssetDatabase.ImportAsset(DissolveAsset, ImportAssetOptions.ForceUpdate);
                    report.Add("DissolveShader fourni importé : " + DissolveAsset);
                }

                var bombMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Bomb/Bomb_BaseColor.mat");
                Texture bombTex = bombMat != null && bombMat.HasProperty("_BaseMap") ? bombMat.GetTexture("_BaseMap") : null;
                var fruitMat = FindFruitMaterial();
                Texture fruitTex = fruitMat != null && fruitMat.HasProperty("_BaseMap") ? fruitMat.GetTexture("_BaseMap") : null;
                report.Add($"textures par défaut : bombe={(bombTex ? bombTex.name : "null")}, fruit={(fruitTex ? fruitTex.name : "null")}");

                // 3. les quatre graphes
                var bombLit = NewGraph(lit: true, transparent: false, alphaClip: false, bothFaces: false);
                BuildBombGraph(bombLit, bombTex);
                SaveGraph(bombLit, BombLitPath);

                var bombUnlit = NewGraph(lit: false, transparent: false, alphaClip: false, bothFaces: false);
                BuildBombGraph(bombUnlit, bombTex);
                SaveGraph(bombUnlit, BombUnlitPath);

                var xrayGraph = NewGraph(lit: false, transparent: true, alphaClip: false, bothFaces: false);
                BuildXRayGraph(xrayGraph);
                SaveGraph(xrayGraph, XRayPath);

                var dissolveGraph = NewGraph(lit: true, transparent: false, alphaClip: true, bothFaces: true);
                BuildDissolveGraph(dissolveGraph, fruitTex, noiseTex);
                SaveGraph(dissolveGraph, DissolveAsset);

                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();

                // 4. matériaux
                var mBomb = MakeMaterial(DirMat + "/M_Bomb_Readable.mat", BombLitPath, m =>
                {
                    if (bombTex != null) m.SetTexture("_BaseMap", bombTex);
                });
                var mBonus = MakeMaterial(DirMat + "/M_Bonus_Readable.mat", BombLitPath, m =>
                {
                    m.SetColor("_RimColor", new Color(1f, 0.8f, 0.25f, 1f));
                    m.SetFloat("_PulseSpeed", 0f);
                    m.SetFloat("_PulseMin", 1f);
                    m.SetFloat("_PulseMax", 1f);
                });
                var mXray = MakeMaterial(DirMat + "/M_XRay_Silhouette.mat", XRayPath, null);
                var mDissolve = MakeMaterial(DirMat + "/M_FruitPiece_Dissolve.mat", DissolveAsset, m =>
                {
                    if (fruitTex != null) m.SetTexture("_BaseMap", fruitTex);
                    m.SetTexture("_NoiseMap", noiseTex);
                    m.SetFloat("_Dissolve", 0f);
                    m.SetFloat("_EdgeWidth", 0.05f);
                    m.SetFloat("_NoiseScale", 1.5f);
                });
                AssetDatabase.SaveAssets();

                // 5. prefabs : bombe (matériau + layer Bomb avec enfants), fruits bonus
                int bombLayer = EnsureBombLayer();
                var root = PrefabUtility.LoadPrefabContents(PrefabBomb);
                try
                {
                    SetLayerRecursive(root, bombLayer);
                    PrefabUtility.SaveAsPrefabAsset(root, PrefabBomb);
                    report.Add($"{PrefabBomb} : layer Bomb ({bombLayer}) appliqué aux enfants");
                }
                finally { PrefabUtility.UnloadPrefabContents(root); }
                AssignMaterial(PrefabBomb, mBomb);
                AssignMaterial(PrefabBonus, mBonus);

                // 6. Render Objects BombXRay sur les DEUX renderers (PCVR + Android)
                AddBombXRay("Assets/Settings/PC_Renderer.asset", mXray, bombLayer);
                AddBombXRay("Assets/Settings/Mobile_Renderer.asset", mXray, bombLayer);

                // 7. prefab des morceaux + branchement du Slicer (TODO 3)
                SetupPiecePrefabAndSlicer(mDissolve);

                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
                Verify();
                Debug.Log("[Part3Setup] TERMINÉ");
            }
            catch (Exception e)
            {
                foreach (var l in report) Debug.Log("[Part3Setup] " + l);
                Debug.LogError("[Part3Setup] ÉCHEC : " + e);
                EditorApplication.Exit(1);
            }
        }

        static Material FindFruitMaterial()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { "Assets/Materials/Fruits" }))
            {
                var p = AssetDatabase.GUIDToAssetPath(guid);
                var m = AssetDatabase.LoadAssetAtPath<Material>(p);
                if (m != null && m.HasProperty("_BaseMap") && m.GetTexture("_BaseMap") != null
                    && !p.Contains("Bonus")) return m;
            }
            return null;
        }

        // Contrôle : assets présents, shaders sans erreur, layer, features, matériaux des prefabs.
        public static void Verify()
        {
            foreach (var l in report) Debug.Log("[Part3Setup] " + l);
            bool ok = true;
            foreach (var p in new[] { BombLitPath, BombUnlitPath, XRayPath, DissolveAsset })
            {
                var sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                if (sh == null) { Debug.LogError("[Part3Verify] shader absent : " + p); ok = false; continue; }
                bool err = ShaderUtil.ShaderHasError(sh);
                Debug.Log($"[Part3Verify] {p} : {sh.name}, ShaderHasError={err}");
                if (err)
                {
                    ok = false;
                    foreach (var m in ShaderUtil.GetShaderMessages(sh))
                        Debug.LogError($"[Part3Verify]   {m.message} (ligne {m.line})");
                }
            }
            foreach (var p in new[] { "M_Bomb_Readable", "M_Bonus_Readable", "M_XRay_Silhouette", "M_FruitPiece_Dissolve" })
            {
                var m = AssetDatabase.LoadAssetAtPath<Material>($"{DirMat}/{p}.mat");
                Debug.Log($"[Part3Verify] matériau {p} : {(m ? m.shader.name : "ABSENT")}");
                if (m == null) ok = false;
            }
            Debug.Log("[Part3Verify] layer Bomb = " + LayerMask.NameToLayer("Bomb"));
            foreach (var rp in new[] { "Assets/Settings/PC_Renderer.asset", "Assets/Settings/Mobile_Renderer.asset" })
            {
                var d = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>(rp);
                if (d == null) { Debug.LogError("[Part3Verify] renderer absent : " + rp); ok = false; continue; }
                var tags = string.Join(", ", d.rendererFeatures.Select(f => f == null ? "NULL" : f.name + "/" + f.GetType().Name));
                Debug.Log($"[Part3Verify] {rp} : features = [{tags}]");
                var xr = d.rendererFeatures.OfType<RenderObjects>().FirstOrDefault(f => f.settings.passTag == "BombXRay");
                if (xr == null) { Debug.LogError("[Part3Verify] BombXRay absent sur " + rp); ok = false; }
                else Debug.Log($"[Part3Verify]   BombXRay : event={xr.settings.Event}, queue={xr.settings.filterSettings.RenderQueueType}, " +
                               $"mask={xr.settings.filterSettings.LayerMask.value}, mat={(xr.settings.overrideMaterial ? xr.settings.overrideMaterial.name : "null")}, " +
                               $"depthState={xr.settings.overrideDepthState}, write={xr.settings.enableWrite}, test={xr.settings.depthCompareFunction}");
            }
            foreach (var pp in new[] { PrefabBomb, PrefabBonus })
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(pp);
                if (go == null) { Debug.LogError("[Part3Verify] prefab absent : " + pp); ok = false; continue; }
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                    Debug.Log($"[Part3Verify] {pp}/{r.name} : layer={LayerMask.LayerToName(r.gameObject.layer)}, " +
                              $"mat={(r.sharedMaterial ? r.sharedMaterial.name : "null")}");
            }
            var piece = AssetDatabase.LoadAssetAtPath<GameObject>(PiecePrefab);
            if (piece == null) { Debug.LogError("[Part3Verify] prefab morceaux absent"); ok = false; }
            else
            {
                var dp = piece.GetComponent<DissolvablePiece>();
                Debug.Log($"[Part3Verify] {PiecePrefab} : SlicedPiece={(piece.GetComponent<SlicedPiece>() != null)}, DissolvablePiece={(dp != null)}");
                if (dp == null) ok = false;
            }
            Debug.Log("[Part3Verify] résultat = " + (ok ? "OK" : "ERREURS"));
            if (!ok) EditorApplication.Exit(1);
        }
    }
}