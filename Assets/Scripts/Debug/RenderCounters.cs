// Relevé des compteurs de rendu pour les fiches de mesures Part 3 / Part 4.
//
// Composant runtime (éditeur en Play Mode, Player PC, APK Quest). Il se greffe sur le
// mode bench existant (BenchMode : seed fixe, difficulté Normal, coupes simulées) et
// n'enregistre QUE pendant la partie 1 du bench (phase "part1") : même vague de fruits,
// même durée, même graine pour toutes les lignes des fiches.
//
// Compteurs (API publique Unity.Profiling.ProfilerRecorder, lus en LastValue) :
//   Render : Draw Calls Count, Batches Count, SetPass Calls Count, SRP Batcher Draw Calls
//            Count (si exposé), Triangles/Vertices, Shadow Casters ;
//   Timing : CPU Main Thread / Render Thread / Total Frame Time, GPU Frame Time
//            (FrameTimingManager, doublé par FrameTimingManager.GetLatestTimings) ;
//   Mémoire : GC Allocated In Frame, GC Used Memory, Total Used Memory ;
//   Animation (Part 4) : PreLateUpdate.DirectorUpdateAnimationBegin + ...End (marqueurs,
//            Players de développement et éditeur seulement).
// Plus un recensement des matériaux (objets Material chargés, matériaux instanciés,
// renderers à MaterialPropertyBlock) et des renderers actifs par type.
//
// IMPORTANT : ces compteurs ne valent quelque chose que si une image est réellement
// rendue. En -batchmode (pas de GameView, device graphique "null" ou fenêtre non rendue)
// Draw Calls = 0 et GPU = 0/-1 : le JSON le signale dans "validity".
//
// Activation : comme BenchMode (-bench, FN_BENCH=1, extra d'intent "bench", bench.flag),
// ou -renderCounters seul. Options (ligne de commande, extras d'intent sans tiret, ou
// variables d'env FN_MEASURE_*) :
//   -measureLabel <txt>   nom de la ligne de fiche (défaut "sans-label")
//   -measureOut <dossier> dossier de sortie (défaut <persistentDataPath>/measures)
//   -measureBranch <txt>  branche git (le Player ne peut pas la lire lui-même)
//   -measureCommit <sha>  commit git
//   -measureWarmup <s>    secondes ignorées au début de la partie 1 (défaut 5)
// Variantes de ligne SANS toucher la scène (appliquées au runtime au début de la partie 1,
// puis toutes les 30 frames pour les objets qui apparaissent) :
//   -measureDisable <Type>[,<Type>]        désactive les Behaviours de ce type (ex. RigBuilder)
//   -measureHide <nom>[,<nom>]             désactive les Renderers des objets dont le nom contient <nom>
//   -measureLayerWeight <calque>=<poids>   Animator.SetLayerWeight sur les calques dont le nom contient <calque>
//   -measureHideFeature <nom>              désactive un RendererFeature URP (ex. BombXRay) -> bombe masquée
//   -measureStrategy <MaterialInstance|PropertyBlock>  champ strategy de DissolvablePiece (prefab + instances)
//   -measureSpawnBombs <n>                 n bombes supplémentaires placées à 1, 2, 3... m devant la caméra (layer 8)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;

public class RenderCounters : MonoBehaviour
{
    public const string Version = "render-counters-1";

    // --- options ---
    static bool activated;
    public static string Label = "sans-label";
    public static string OutDir;
    public static string Branch = "";
    public static string Commit = "";
    public static float WarmupSeconds = 5f;
    public static string DisableTypes = "", HideNames = "", LayerWeight = "", HideFeature = "", PieceStrategy = "";
    public static int SpawnBombs;

    /// <summary>Mis à true par le harnais éditeur pendant un instantané Frame Debugger
    /// (les frames concernées ne sont pas comptées).</summary>
    public static bool SuspendRecording;
    /// <summary>Dernière instance active (pour le harnais éditeur).</summary>
    public static RenderCounters Instance { get; private set; }
    /// <summary>Chemin du JSON résumé écrit (null tant que non écrit).</summary>
    public static string LastSummaryPath { get; private set; }

    // --- état ---
    MonoBehaviour bench;
    FieldInfo phaseField;
    string phase = "loading";
    float partStart = -1f;
    bool recording, written;
    int framesSeen;
    float lastProgressLog;

    class Rec
    {
        public string key, name, category, unit;
        public bool countSamples; // marqueur : nombre d'occurrences dans la frame au lieu du temps
        public ProfilerRecorder r;
        public bool valid;
        public readonly List<double> values = new List<double>();
    }
    readonly List<Rec> recs = new List<Rec>();
    int spawned;
    readonly List<double> ftmGpu = new List<double>();
    readonly List<double> ftmCpu = new List<double>();
    readonly FrameTiming[] ft = new FrameTiming[1];
    readonly List<string> availableRender = new List<string>();
    readonly List<int> materialCounts = new List<int>();
    readonly StringBuilder frameCsv = new StringBuilder();
    Census censusMid;
    int censusFrame = -1;

    [Serializable] public class Stat { public string key; public string counter; public string unit; public bool valid; public int samples; public int nonZero; public double mean; public double median; public double p95; public double min; public double max; }
    [Serializable] public class Census
    {
        public float atSeconds;
        public int renderersActive, renderersVisible, meshRenderers, skinnedMeshRenderers, particleRenderers, lineTrailRenderers, otherRenderers;
        public int withPropertyBlock, materialSlots, distinctMaterials, instancedMaterials, distinctShaders;
        public int materialObjectsLoaded;
        public List<string> shaders = new List<string>();
        public List<string> propertyBlockObjects = new List<string>();
        public List<string> instancedMaterialObjects = new List<string>();
        public List<string> nonMeshRendererObjects = new List<string>();
    }
    [Serializable] public class Summary
    {
        public string version = Version;
        public string label;
        public string dateLocal, dateUtc;
        public string branch, commit;
        public string unityVersion, platform, buildType, deviceModel, graphicsDevice, graphicsApi, xrDevice;
        public bool batchMode;
        public int screenWidth, screenHeight;
        public int seed; public float partDuration; public int partsPlanned; public string difficulty = "Normal";
        public float warmupSeconds; public float recordedSeconds; public int recordedFrames;
        public string validity;
        public string toggles;
        public int toggledObjects;
        public List<Stat> stats = new List<Stat>();
        public double animationMsMean;   // Begin + End (sujet Part 4)
        public int materialObjectsMin, materialObjectsMax;
        public Census censusMidWave;
        public List<string> availableRenderCounters = new List<string>();
        public List<string> markersSeen = new List<string>();
        public string framesCsv;
    }

    // ------------------------------------------------------------------ bootstrap
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        ParseArgs();
        if (!activated) return;
        var go = new GameObject("RenderCounters");
        DontDestroyOnLoad(go);
        go.AddComponent<RenderCounters>();
    }

    static void ParseArgs()
    {
        activated = false; SuspendRecording = false; LastSummaryPath = null;
        string[] args = Environment.GetCommandLineArgs();
#if UNITY_ANDROID && !UNITY_EDITOR
        args = ReadAndroidIntentArgs();
#endif
        for (int i = 0; i < args.Length; i++)
        {
            string next = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "-bench": case "-renderCounters": activated = true; break;
                case "-measureLabel": if (next != null) { Label = next; i++; } break;
                case "-measureOut": if (next != null) { OutDir = next; i++; } break;
                case "-measureBranch": if (next != null) { Branch = next; i++; } break;
                case "-measureCommit": if (next != null) { Commit = next; i++; } break;
                case "-measureDisable": if (next != null) { DisableTypes = next; i++; } break;
                case "-measureHide": if (next != null) { HideNames = next; i++; } break;
                case "-measureLayerWeight": if (next != null) { LayerWeight = next; i++; } break;
                case "-measureHideFeature": if (next != null) { HideFeature = next; i++; } break;
                case "-measureStrategy": if (next != null) { PieceStrategy = next; i++; } break;
                case "-measureSpawnBombs": if (next != null) { int.TryParse(next, out SpawnBombs); i++; } break;
                case "-measureWarmup": if (next != null) { float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out WarmupSeconds); i++; } break;
            }
        }
        if (Environment.GetEnvironmentVariable("FN_BENCH") == "1") activated = true;
        string e;
        if (!string.IsNullOrEmpty(e = Environment.GetEnvironmentVariable("FN_MEASURE_LABEL"))) Label = e;
        if (!string.IsNullOrEmpty(e = Environment.GetEnvironmentVariable("FN_MEASURE_OUT"))) OutDir = e;
        if (!string.IsNullOrEmpty(e = Environment.GetEnvironmentVariable("FN_MEASURE_BRANCH"))) Branch = e;
        if (!string.IsNullOrEmpty(e = Environment.GetEnvironmentVariable("FN_MEASURE_COMMIT"))) Commit = e;
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!activated && File.Exists(Path.Combine(Application.persistentDataPath, "bench.flag"))) activated = true;
#endif
        if (string.IsNullOrEmpty(OutDir)) OutDir = Path.Combine(Application.persistentDataPath, "measures");
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    static string[] ReadAndroidIntentArgs()
    {
        var result = new List<string>();
        try
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
            {
                if (intent == null) return result.ToArray();
                foreach (var key in new[] { "bench", "renderCounters", "measureLabel", "measureOut", "measureBranch", "measureCommit", "measureWarmup", "measureDisable", "measureHide", "measureLayerWeight", "measureHideFeature", "measureStrategy", "measureSpawnBombs" })
                {
                    string v = intent.Call<string>("getStringExtra", key);
                    if (string.IsNullOrEmpty(v)) continue;
                    result.Add("-" + key);
                    if (key != "bench" && key != "renderCounters") result.Add(v);
                }
            }
        }
        catch (Exception ex) { Debug.LogWarning($"[RenderCounters] extras d'intent illisibles : {ex.Message}"); }
        return result.ToArray();
    }
#endif

    // ------------------------------------------------------------------ recorders
    void Awake()
    {
        Instance = this;
        var handles = new List<ProfilerRecorderHandle>();
        ProfilerRecorderHandle.GetAvailable(handles);
        var byName = new Dictionary<string, ProfilerRecorderHandle>();
        foreach (var h in handles)
        {
            var d = ProfilerRecorderHandle.GetDescription(h);
            if (!byName.ContainsKey(d.Name)) byName[d.Name] = h;
            if (d.Category == ProfilerCategory.Render) availableRender.Add(d.Name);
        }
        availableRender.Sort(StringComparer.Ordinal);

        Add(byName, "drawCalls", "Draw Calls Count", "count");
        Add(byName, "batches", "Batches Count", "count");
        Add(byName, "setPass", "SetPass Calls Count", "count");
        Add(byName, "srpBatcherDrawCalls", "SRP Batcher Draw Calls Count", "count");
        Add(byName, "srpBatches", "SRP Batcher Batches Count", "count");
        Add(byName, "dynamicBatchedDrawCalls", "Dynamic Batched Draw Calls Count", "count");
        Add(byName, "staticBatchedDrawCalls", "Static Batched Draw Calls Count", "count");
        Add(byName, "instancedBatchedDrawCalls", "Instanced Batched Draw Calls Count", "count");
        Add(byName, "triangles", "Triangles Count", "count");
        Add(byName, "vertices", "Vertices Count", "count");
        Add(byName, "shadowCasters", "Shadow Casters Count", "count");
        Add(byName, "cpuMainMs", "CPU Main Thread Frame Time", "ns");
        Add(byName, "cpuRenderMs", "CPU Render Thread Frame Time", "ns");
        Add(byName, "cpuTotalMs", "CPU Total Frame Time", "ns");
        Add(byName, "gpuMs", "GPU Frame Time", "ns");
        Add(byName, "mainThreadMs", "Main Thread", "ns");
        Add(byName, "gcAllocKB", "GC Allocated In Frame", "bytes");
        Add(byName, "gcUsedMB", "GC Used Memory", "bytes");
        Add(byName, "totalUsedMB", "Total Used Memory", "bytes");
        Add(byName, "materialCount", "Material Count", "count");
        // Lots SRP Batcher : pas de compteur dédié en 6000.0 ; on compte les occurrences des
        // marqueurs SRPBatcher.Flush (un par lot émis) et RenderLoop.DrawSRPBatcher (un par
        // passe dessinée via le SRP Batcher). La référence reste le Frame Debugger (harnais).
        Add(byName, "srpFlushCount", "SRPBatcher.Flush", "count", true);
        Add(byName, "drawSrpBatcherCount", "RenderLoop.DrawSRPBatcher", "count", true);
        Add(byName, "animBeginMs", "PreLateUpdate.DirectorUpdateAnimationBegin", "ns");
        Add(byName, "animEndMs", "PreLateUpdate.DirectorUpdateAnimationEnd", "ns");
        foreach (var kv in byName) if (kv.Key.IndexOf("DirectorUpdateAnimation", StringComparison.Ordinal) >= 0 || kv.Key.StartsWith("SRPBatcher", StringComparison.Ordinal)) markersSeen.Add(kv.Key);

        Debug.Log($"[RenderCounters] label={Label} out={OutDir} batchmode={Application.isBatchMode} " +
                  $"gfx={SystemInfo.graphicsDeviceType} valid=" +
                  string.Join(",", recs.Select(x => x.key + (x.valid ? "" : "(X)"))));
    }

    readonly List<string> markersSeen = new List<string>();

    void Add(Dictionary<string, ProfilerRecorderHandle> byName, string key, string name, string unit, bool countSamples = false)
    {
        var rec = new Rec { key = key, name = name, unit = unit, countSamples = countSamples };
        if (byName.TryGetValue(name, out var h))
        {
            rec.category = ProfilerRecorderHandle.GetDescription(h).Category.Name;
            rec.r = new ProfilerRecorder(h, 1, ProfilerRecorderOptions.Default);
            rec.r.Start();
            rec.valid = rec.r.Valid;
        }
        else if (unit == "ns" && name.Contains("."))
        {
            // marqueur pas encore enregistré (ex. aucun Animator au démarrage) : liaison par nom
            rec.category = "Internal(par nom)";
            rec.r = ProfilerRecorder.StartNew(ProfilerCategory.Internal, name, 1, ProfilerRecorderOptions.Default);
            rec.valid = true; // validité réelle constatée sur les échantillons (nonZero)
        }
        recs.Add(rec);
    }

    void OnDestroy()
    {
        if (!written && recording) WriteOutputs("ondestroy");
        foreach (var r in recs) if (r.valid) r.r.Dispose();
        if (Instance == this) Instance = null;
    }

    void OnApplicationQuit()
    {
        if (!written && recording) WriteOutputs("quit");
    }

    // ------------------------------------------------------------------ boucle
    void LateUpdate()
    {
        if (written) return;
        if (bench == null)
        {
            var t = Type.GetType("BenchMode");
            if (t != null)
            {
                bench = FindFirstObjectByType(t) as MonoBehaviour;
                if (bench != null) phaseField = t.GetField("phase", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            }
            if (bench == null) return;
        }
        phase = phaseField != null ? phaseField.GetValue(bench) as string : "?";

        if (phase == "part1")
        {
            if (partStart < 0f)
            {
                partStart = Time.realtimeSinceStartup;
                frameCsv.Append("frame,t_s,").Append(string.Join(",", recs.Select(r => r.key))).Append(",ftm_cpu_ms,ftm_gpu_ms,materials\n");
            }
            float t = Time.realtimeSinceStartup - partStart;
            if (Time.frameCount % 30 == 0 || t < 0.1f) ApplyToggles();
            FrameTimingManager.CaptureFrameTimings();
            if (t < WarmupSeconds || SuspendRecording) return;
            recording = true;
            Sample(t);
            if (t - lastProgressLog >= 15f) { lastProgressLog = t; Debug.Log($"[RenderCounters] progression t={t:F0}s frames={framesSeen} drawCalls={recs[0].r.LastValue}"); }
            return;
        }
        if (recording && phase != "part1") WriteOutputs("phase=" + phase);
    }

    int toggled;
    void ApplyToggles()
    {
        // RendererFeatures URP : par réflexion (le type est dans l'assembly URP Runtime)
        var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        if (!string.IsNullOrEmpty(HideFeature) && rp != null) {
            // Les features sont des ScriptableObject : on les trouve tous en mémoire, y compris
            // ceux du renderer actif (la liste du pipeline est privée et version-dépendante).
            var featType = Type.GetType("UnityEngine.Rendering.Universal.ScriptableRendererFeature, Unity.RenderPipelines.Universal.Runtime");
            if (featType != null)
                foreach (var feat in Resources.FindObjectsOfTypeAll(featType))
                {
                    if (feat == null || feat.name != HideFeature) continue;
                    var ft = feat.GetType();
                    if (ft.GetProperty("isActive")?.GetValue(feat) is bool active && active)
                    { ft.GetMethod("SetActive")?.Invoke(feat, new object[] { false }); toggled++; Debug.Log($"[RenderCounters] feature {HideFeature} desactivee ({feat.name})"); }
                }
            else Debug.LogWarning("[RenderCounters] type ScriptableRendererFeature introuvable");
        }
        if (!string.IsNullOrEmpty(PieceStrategy))
        {
            var t = typeof(DissolvablePiece);
            var sf = t?.GetField("strategy", BindingFlags.Instance | BindingFlags.NonPublic);
            if (sf != null && Enum.TryParse<DissolvablePiece.Strategy>(PieceStrategy, out var strat))
            {
                foreach (var dp in Resources.FindObjectsOfTypeAll<DissolvablePiece>())
                    if (!sf.GetValue(dp).Equals(strat)) { sf.SetValue(dp, strat); toggled++; }
                // instances de matériau déjà créées par Awake : on remet le matériau partagé
                if (PieceStrategy == "PropertyBlock")
                    foreach (var dp in FindObjectsByType<DissolvablePiece>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    { var r = dp.GetComponent<Renderer>(); if (r != null && r.sharedMaterial != null && r.sharedMaterial.name.EndsWith("(Instance)")) r.sharedMaterial = Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(m => m.name == r.sharedMaterial.name.Replace(" (Instance)", "")); }
            }
        }
        if (SpawnBombs > 0 && spawned == 0 && Camera.main != null)
        {
            var spawner = FindFirstObjectByType<FruitSpawner>();
            GameObject bomb = spawner != null && spawner.fruitPrefabs != null && spawner.bombPrefabIndex >= 0 && spawner.bombPrefabIndex < spawner.fruitPrefabs.Length ? spawner.fruitPrefabs[spawner.bombPrefabIndex] : null;
            if (bomb == null) bomb = Resources.FindObjectsOfTypeAll<GameObject>().FirstOrDefault(g => g.name == "Bomb" && g.GetComponent<Renderer>() != null);
            if (bomb != null)
            {
                var cam = Camera.main.transform;
                for (int i = 0; i < SpawnBombs; i++)
                {
                    var go = Instantiate(bomb);
                    go.name = $"MeasureBomb_{i + 1}";
                    go.transform.position = cam.position + cam.forward * (1.0f + i * 0.7f) + cam.right * ((i % 2 == 0 ? -1 : 1) * 0.35f * ((i / 2) + 1));
                    go.transform.rotation = Quaternion.identity;
                    go.SetActive(true);
                    foreach (var rb in go.GetComponentsInChildren<Rigidbody>()) rb.isKinematic = true;
                    spawned++; toggled++;
                }
                Debug.Log($"[RenderCounters] {spawned} bombes placees devant la camera (layer {bomb.layer})");
            }
            else Debug.LogWarning("[RenderCounters] prefab Bomb introuvable pour -measureSpawnBombs");
        }
        foreach (var tn in DisableTypes.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            foreach (var b in FindObjectsByType<Behaviour>(FindObjectsSortMode.None))
                if (b.enabled && b.GetType().Name == tn.Trim()) { b.enabled = false; toggled++; }
        foreach (var hn in HideNames.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                if (r.enabled && r.gameObject.name.IndexOf(hn.Trim(), StringComparison.OrdinalIgnoreCase) >= 0) { r.enabled = false; toggled++; }
        if (!string.IsNullOrEmpty(LayerWeight) && LayerWeight.Contains("="))
        {
            var kv = LayerWeight.Split('=');
            if (float.TryParse(kv[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float w))
                foreach (var a in FindObjectsByType<Animator>(FindObjectsSortMode.None))
                    for (int l = 0; l < a.layerCount; l++)
                        if (a.GetLayerName(l).IndexOf(kv[0], StringComparison.OrdinalIgnoreCase) >= 0 && Math.Abs(a.GetLayerWeight(l) - w) > 1e-4f)
                        { a.SetLayerWeight(l, w); toggled++; }
        }
    }

    void Sample(float t)
    {
        framesSeen++;
        var ci = CultureInfo.InvariantCulture;
        frameCsv.Append(Time.frameCount).Append(',').Append(t.ToString("F3", ci));
        foreach (var r in recs)
        {
            double v = double.NaN;
            if (r.valid)
            {
                long raw = r.countSamples ? (r.r.Count > 0 ? r.r.GetSample(r.r.Count - 1).Count : 0) : r.r.LastValue;
                v = r.unit == "ns" ? raw / 1e6 : r.key.EndsWith("KB") ? raw / 1024.0 : r.key.EndsWith("MB") ? raw / 1048576.0 : raw;
                r.values.Add(v);
            }
            frameCsv.Append(',').Append(double.IsNaN(v) ? "" : v.ToString("G6", ci));
        }
        double fc = double.NaN, fg = double.NaN;
        if (FrameTimingManager.GetLatestTimings(1, ft) > 0)
        {
            fc = ft[0].cpuFrameTime; fg = ft[0].gpuFrameTime;
            ftmCpu.Add(fc); ftmGpu.Add(fg);
        }
        int mats = -1;
        if (framesSeen % 60 == 1) { mats = Resources.FindObjectsOfTypeAll<Material>().Length; materialCounts.Add(mats); }
        if (censusFrame < 0 && t >= WarmupSeconds + 3f) { censusMid = TakeCensus(t); censusFrame = Time.frameCount; }
        frameCsv.Append(',').Append(double.IsNaN(fc) ? "" : fc.ToString("G6", ci))
                .Append(',').Append(double.IsNaN(fg) ? "" : fg.ToString("G6", ci))
                .Append(',').Append(mats >= 0 ? mats.ToString(ci) : "").Append('\n');
    }

    // Recensement des renderers actifs et des matériaux (sert la colonne « Matériaux en
    // mémoire » et le repérage des objets hors lots SRP : MaterialPropertyBlock,
    // particules / lignes, matériaux instanciés).
    public static Census TakeCensus(float t)
    {
        var c = new Census { atSeconds = t };
        var mats = new HashSet<Material>();
        var shaders = new HashSet<string>();
        foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
        {
            if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
            c.renderersActive++;
            if (r.isVisible) c.renderersVisible++;
            string path = r.gameObject.name;
            if (r is SkinnedMeshRenderer) c.skinnedMeshRenderers++;
            else if (r is MeshRenderer) c.meshRenderers++;
            else if (r is ParticleSystemRenderer) { c.particleRenderers++; AddCapped(c.nonMeshRendererObjects, path + " [ParticleSystem]"); }
            else if (r is LineRenderer || r is TrailRenderer) { c.lineTrailRenderers++; AddCapped(c.nonMeshRendererObjects, path + " [" + r.GetType().Name + "]"); }
            else { c.otherRenderers++; AddCapped(c.nonMeshRendererObjects, path + " [" + r.GetType().Name + "]"); }
            if (r.HasPropertyBlock()) { c.withPropertyBlock++; AddCapped(c.propertyBlockObjects, path); }
            foreach (var m in r.sharedMaterials)
            {
                if (m == null) continue;
                c.materialSlots++;
                mats.Add(m);
                if (m.shader != null) shaders.Add(m.shader.name);
                if (m.name.EndsWith("(Instance)", StringComparison.Ordinal)) AddCapped(c.instancedMaterialObjects, path + " -> " + m.name);
            }
        }
        c.distinctMaterials = mats.Count;
        c.instancedMaterials = mats.Count(m => m.name.EndsWith("(Instance)", StringComparison.Ordinal));
        c.distinctShaders = shaders.Count;
        c.shaders = shaders.OrderBy(s => s, StringComparer.Ordinal).ToList();
        c.materialObjectsLoaded = Resources.FindObjectsOfTypeAll<Material>().Length;
        return c;
    }

    static void AddCapped(List<string> l, string s) { if (l.Count < 40 && !l.Contains(s)) l.Add(s); }

    // ------------------------------------------------------------------ sortie
    public static string BuildType()
    {
#if UNITY_EDITOR
        return "Editor PlayMode";
#else
        return Debug.isDebugBuild ? "Development Player" : "Release Player";
#endif
    }

    void WriteOutputs(string reason)
    {
        written = true;
        var ci = CultureInfo.InvariantCulture;
        var now = DateTime.Now;
        var s = new Summary
        {
            label = Label,
            dateLocal = now.ToString("yyyy-MM-dd HH:mm:ss", ci),
            dateUtc = now.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", ci),
            branch = Branch, commit = Commit,
            unityVersion = Application.unityVersion,
            platform = Application.platform.ToString(),
            buildType = BuildType(),
            deviceModel = SystemInfo.deviceModel,
            graphicsDevice = SystemInfo.graphicsDeviceName,
            graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
            xrDevice = XrDeviceName(),
            batchMode = Application.isBatchMode,
            screenWidth = Screen.width, screenHeight = Screen.height,
            warmupSeconds = WarmupSeconds,
            recordedFrames = framesSeen,
            recordedSeconds = partStart >= 0 ? Time.realtimeSinceStartup - partStart - WarmupSeconds : 0f,
            censusMidWave = censusMid,
            toggles = $"disable=[{DisableTypes}] hide=[{HideNames}] layerWeight=[{LayerWeight}] hideFeature=[{HideFeature}] strategy=[{PieceStrategy}] spawnBombs={SpawnBombs}",
            toggledObjects = toggled,
            availableRenderCounters = availableRender,
            markersSeen = markersSeen,
        };
        var bt = bench != null ? bench.GetType() : Type.GetType("BenchMode");
        if (bt != null)
        {
            var sf = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            if (bt.GetField("seed", sf)?.GetValue(null) is int sd) s.seed = sd;
            if (bt.GetField("partDuration", sf)?.GetValue(null) is float pd) s.partDuration = pd;
            if (bt.GetField("partsPlanned", sf)?.GetValue(null) is int pp) s.partsPlanned = pp;
        }
        foreach (var r in recs) s.stats.Add(MakeStat(r.key, r.name, r.unit, r.valid, r.values));
        s.stats.Add(MakeStat("ftmCpuMs", "FrameTimingManager.cpuFrameTime", "ms", ftmCpu.Count > 0, ftmCpu));
        s.stats.Add(MakeStat("ftmGpuMs", "FrameTimingManager.gpuFrameTime", "ms", ftmGpu.Count > 0, ftmGpu));
        var ab = s.stats.Find(x => x.key == "animBeginMs"); var ae = s.stats.Find(x => x.key == "animEndMs");
        s.animationMsMean = (ab != null && ab.valid ? ab.mean : 0) + (ae != null && ae.valid ? ae.mean : 0);
        if (materialCounts.Count > 0) { s.materialObjectsMin = materialCounts.Min(); s.materialObjectsMax = materialCounts.Max(); }

        var dc = s.stats.Find(x => x.key == "drawCalls");
        var gpu = s.stats.Find(x => x.key == "gpuMs");
        var fg = s.stats.Find(x => x.key == "ftmGpuMs");
        bool dcOk = dc != null && dc.valid && dc.nonZero > dc.samples / 2;
        bool gpuOk = (gpu != null && gpu.valid && gpu.nonZero > gpu.samples / 2) || (fg != null && fg.valid && fg.nonZero > fg.samples / 2);
        s.validity = (dcOk ? "drawCalls=OK" : "drawCalls=INVALIDE(0)") + ";" + (gpuOk ? "gpu=OK" : "gpu=INVALIDE(0/absent)") +
                     (Application.isBatchMode ? ";batchmode=OUI(pas de rendu fenetre)" : "") + ";fin=" + reason;

        try
        {
            Directory.CreateDirectory(OutDir);
            string stem = $"{Sanitize(Label)}_{Sanitize(s.buildType)}_{Application.platform}_{now:yyyyMMdd-HHmmss}";
            string csv = Path.Combine(OutDir, stem + "_frames.csv");
            File.WriteAllText(csv, frameCsv.ToString(), new UTF8Encoding(false));
            s.framesCsv = Path.GetFileName(csv);
            string json = Path.Combine(OutDir, stem + ".json");
            File.WriteAllText(json, JsonUtility.ToJson(s, true), new UTF8Encoding(false));
            LastSummaryPath = json;
            Debug.Log($"[RenderCounters] ecrit {json} ({framesSeen} frames) {s.validity} " +
                      $"drawCalls~{dc?.median} batches~{s.stats.Find(x => x.key == "batches")?.median} " +
                      $"srpDC~{s.stats.Find(x => x.key == "srpBatcherDrawCalls")?.median} gpu~{gpu?.median}/{fg?.median} ms");
        }
        catch (Exception ex) { Debug.LogError($"[RenderCounters] ecriture impossible : {ex}"); }
    }

    static Stat MakeStat(string key, string counter, string unit, bool valid, List<double> v)
    {
        var st = new Stat { key = key, counter = counter, unit = unit == "ns" ? "ms" : unit == "bytes" ? (key.EndsWith("KB") ? "KB" : "MB") : unit, valid = valid, samples = v.Count };
        if (v.Count == 0) return st;
        // GPU : FrameTimingManager rend 0 quand la mesure n'est pas encore disponible -> exclu
        bool dropZero = key == "gpuMs" || key == "ftmGpuMs";
        var sorted = v.Where(x => !double.IsNaN(x) && !(dropZero && x <= 0)).OrderBy(x => x).ToList();
        if (sorted.Count == 0) return st;
        st.nonZero = sorted.Count(x => x > 0);
        st.mean = sorted.Average();
        st.median = sorted[sorted.Count / 2];
        st.p95 = sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * 0.95))];
        st.min = sorted[0]; st.max = sorted[sorted.Count - 1];
        return st;
    }

    static string XrDeviceName()
    {
        try
        {
            var list = new List<UnityEngine.XR.XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(list);
            foreach (var d in list) if (d.running) return "xr-display-running";
            if (list.Count > 0) return "xr-display-stopped";
        }
        catch { }
        return "none";
    }

    static string Sanitize(string s)
    {
        var sb = new StringBuilder();
        foreach (char ch in s) sb.Append(char.IsLetterOrDigit(ch) || ch == '-' ? ch : '_');
        return sb.ToString();
    }
}
