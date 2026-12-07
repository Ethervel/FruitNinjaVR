// Harnais de relevé des fiches de mesures Part 3 / Part 4 (voie « éditeur fenêtré »).
//
// Problème résolu : en -batchmode, aucune GameView n'est rendue, donc Draw Calls, lots
// SRP et temps GPU lisent 0 ou -1. Ce harnais lance le bench dans un éditeur FENÊTRÉ
// (sans -batchmode), force l'ouverture et le focus de la GameView, puis :
//   1. RenderCounters (runtime) enregistre les compteurs pendant la partie 1 du bench ;
//   2. au milieu de la vague, un instantané Frame Debugger (API interne, par réflexion)
//      compte les lots « SRP Batch » et liste les draws hors lots avec leur raison ;
//   3. à la sortie du Play Mode : JSON + CSV dans Mesures/part34/raw, puis l'éditeur quitte.
//
// Commande (depuis la racine du projet, Unity fermé sur ce projet) :
//   "C:\Program Files\Unity\Hub\Editor\6000.0.56f1\Editor\Unity.exe" -projectPath . ^
//     -executeMethod FruitNinjaTools.Part34MeasureHarness.RunEditor ^
//     -benchParts 1 -benchDuration 90 -benchSeed 12345 -measureLabel P3-debut-seance ^
//     -measureExit -logFile Mesures/part34/raw/<label>-editor.log
// (sans -batchmode : c'est tout l'objet de cette voie).
//
// Les mêmes compteurs se relèvent dans un Player (voir Mesures/part34/README.md) :
// RenderCounters s'active avec -bench dans le Player PC de développement et l'APK Quest.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace FruitNinjaTools
{
    [InitializeOnLoad]
    public static partial class Part34MeasureHarness
    {
        public const string DefaultOut = "Mesures/part34/raw";
        const string KActive = "P34_active", KExit = "P34_exit", KStart = "P34_start";

        static Part34MeasureHarness()
        {
            // Le domain reload d'entrée en Play Mode efface les statiques : l'état vit dans
            // SessionState et on se réabonne ici.
            if (SessionState.GetBool(KActive, false))
            {
                EditorApplication.update -= Tick;
                EditorApplication.update += Tick;
            }
        }

        [MenuItem("Tools/Fruit Ninja/Mesures Part 3-4 (bench + compteurs de rendu)")]
        public static void RunMenu() => Start(false);

        public static void RunEditor() => Start(HasArg("-measureExit"));

        static void Start(bool exitAtEnd)
        {
            string label = ArgValue("-measureLabel") ?? "sans-label";
            string outDir = Path.GetFullPath(ArgValue("-measureOut") ?? DefaultOut);
            Directory.CreateDirectory(outDir);
            Environment.SetEnvironmentVariable("FN_BENCH", "1");
            Environment.SetEnvironmentVariable("FN_MEASURE_LABEL", label);
            Environment.SetEnvironmentVariable("FN_MEASURE_OUT", outDir);
            Environment.SetEnvironmentVariable("FN_MEASURE_BRANCH", Git("rev-parse --abbrev-ref HEAD"));
            Environment.SetEnvironmentVariable("FN_MEASURE_COMMIT", Git("rev-parse --short HEAD") + (Git("status --porcelain --untracked-files=no -- . :!.vscode").Length > 0 ? "+dirty" : ""));

            EditorSceneManager.OpenScene("Assets/Scenes/FruitNinjaVR_Main.unity");
            var gv = ForceGameView();
            Debug.Log($"[Part34] label={label} out={outDir} batchmode={Application.isBatchMode} gameView={(gv != null ? gv.position.ToString() : "AUCUNE")} gfx={SystemInfo.graphicsDeviceType}");

            SessionState.SetBool(KActive, true);
            SessionState.SetBool(KExit, exitAtEnd);
            SessionState.SetFloat(KStart, (float)EditorApplication.timeSinceStartup);
            SessionState.SetInt("P34_state", 0);
            SessionState.SetBool("P34_sawPlay", false);
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            EditorApplication.isPlaying = true;
        }

        // ------------------------------------------------------------------ GameView
        public static EditorWindow ForceGameView()
        {
            var t = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
            if (t == null) return null;
            var w = EditorWindow.GetWindow(t, false, "Game", true);
            if (w == null) return null;
            // fenêtre flottante de taille fixe : résolution de rendu reproductible
            if (w.position.width < 800 || w.position.height < 450) w.position = new Rect(80, 80, 1280, 760);
            w.Show();
            w.Focus();
            w.Repaint();
            return w;
        }

        // ------------------------------------------------------------------ boucle
        static int fdIndex, fdWait, fdCount;
        static List<string> fdRows;
        static object fdData;

        static void Tick()
        {
            int state = SessionState.GetInt("P34_state", 0);
            float elapsed = (float)EditorApplication.timeSinceStartup - SessionState.GetFloat(KStart, 0f);
            if (elapsed > 900f && state < 9) { Debug.LogError("[Part34] timeout global (15 min)"); state = 8; SessionState.SetInt("P34_state", 8); }

            switch (state)
            {
                case 0: // attente du Play Mode + RenderCounters en enregistrement
                    if (!EditorApplication.isPlaying)
                    {
                        // partie finie avant l'instantané Frame Debugger : on conclut quand même
                        if (SessionState.GetBool("P34_sawPlay", false)) SessionState.SetInt("P34_state", 8);
                        return;
                    }
                    SessionState.SetBool("P34_sawPlay", true);
                    if (EditorApplication.isPaused) { Debug.LogWarning("[Part34] Play Mode en pause (Error Pause ?) : reprise forcee"); EditorApplication.isPaused = false; }
                    ForceGameViewRepaintOnly();
                    var rc = RenderCounters.Instance;
                    if (rc == null) return;
                    // instantané Frame Debugger 3 s après la fin du warmup (la partie du bench
                    // finit par game over vers 16 s en éditeur, 32 s en Player PC)
                    if (PartElapsed() >= RenderCounters.WarmupSeconds + 3f)
                    {
                        if (Application.isBatchMode || HasArg("-measureNoFrameDebugger")) { SessionState.SetInt("P34_state", 5); return; }
                        if (FrameDebuggerBegin()) SessionState.SetInt("P34_state", 1);
                        else SessionState.SetInt("P34_state", 5);
                    }
                    return;
                case 1: // parcours des événements du Frame Debugger
                    if (FrameDebuggerStep()) { FrameDebuggerEnd(); SessionState.SetInt("P34_state", 5); }
                    return;
                case 5: // attente de la fin du bench (BenchMode sort du Play Mode)
                    if (EditorApplication.isPlaying) { ForceGameViewRepaintOnly(); return; }
                    SessionState.SetInt("P34_state", 8);
                    return;
                case 8:
                    if (EditorApplication.isPlaying) { EditorApplication.isPlaying = false; return; }
                    SessionState.SetInt("P34_state", 9);
                    SessionState.SetBool(KActive, false);
                    EditorApplication.update -= Tick;
                    Debug.Log($"[Part34] termine. Resume : {RenderCounters.LastSummaryPath ?? "(non ecrit)"}");
                    if (SessionState.GetBool(KExit, false)) EditorApplication.Exit(0);
                    return;
            }
        }

        static void ForceGameViewRepaintOnly()
        {
            var t = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
            foreach (var w in Resources.FindObjectsOfTypeAll(t)) ((EditorWindow)w).Repaint();
        }

        static float PartElapsed()
        {
            var f = typeof(RenderCounters).GetField("partStart", BindingFlags.Instance | BindingFlags.NonPublic);
            var inst = RenderCounters.Instance;
            if (f == null || inst == null) return 0f;
            float ps = (float)f.GetValue(inst);
            return ps < 0 ? 0f : Time.realtimeSinceStartup - ps;
        }

        // ------------------------------------------------------------------ Frame Debugger
        // API interne UnityEditorInternal.FrameDebuggerInternal.FrameDebuggerUtility (6000.0) :
        // SetEnabled(bool,int), count, limit, GetFrameEvents(), GetFrameEventData(int, data),
        // GetBatchBreakCauseStrings(). Tout est cherché par nom ; en cas d'écart de version
        // le harnais logue les signatures et continue sans cet instantané.
        static Type fdu;
        static int fdGuid;
        static bool wasPaused;

        static Type FindType(string name)
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!a.GetName().Name.StartsWith("UnityEditor", StringComparison.Ordinal)) continue;
                Type[] ts;
                try { ts = a.GetTypes(); } catch (ReflectionTypeLoadException e) { ts = e.Types.Where(x => x != null).ToArray(); }
                foreach (var t in ts) if (t.Name == name) return t;
            }
            return null;
        }

        const BindingFlags SF = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags IF = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        static bool FrameDebuggerBegin()
        {
            fdu = FindType("FrameDebuggerUtility");
            if (fdu == null) { Debug.LogWarning("[Part34] FrameDebuggerUtility introuvable"); return false; }
            var setEnabled = fdu.GetMethods(SF).FirstOrDefault(m => m.Name == "SetEnabled" && m.GetParameters().Length == 2);
            if (setEnabled == null) { DumpApi(); return false; }
            RenderCounters.SuspendRecording = true;
            wasPaused = EditorApplication.isPaused;
            DumpApi();
            // Comme FrameDebuggerWindow.EnableFrameDebugger : mise en pause du Play Mode puis
            // activation locale sur le profiler connecté (l'éditeur lui-même).
            if (EditorApplication.isPlaying && !EditorApplication.isPaused) EditorApplication.isPaused = true;
            int guid = UnityEditorInternal.ProfilerDriver.connectedProfiler;
            fdGuid = guid;
            setEnabled.Invoke(null, new object[] { true, guid });
            Debug.Log($"[Part34] SetEnabled(true, {guid}) locallySupported={Prop("locallySupported")} IsLocalEnabled={fdu.GetMethod("IsLocalEnabled", SF)?.Invoke(null, null)}");
            fdIndex = -1; fdWait = 0; fdCount = 0; fdRows = new List<string>();
            Debug.Log("[Part34] Frame Debugger active (enregistrement des compteurs suspendu).");
            return true;
        }

        static object Prop(string name)
        {
            var p = fdu.GetProperty(name, SF);
            return p?.GetValue(null);
        }

        // Retourne true quand le parcours est terminé.
        static bool FrameDebuggerStep()
        {
            ForceGameViewRepaintOnly();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            if (fdIndex < 0)
            {
                fdCount = Prop("count") is int c ? c : 0;
                if (fdWait % 30 == 0) Debug.Log($"[Part34] FD attente count={Prop("count")} limit={Prop("limit")} isPaused={EditorApplication.isPaused}");
                if (fdCount <= 0) { if (++fdWait > 120) { Debug.LogWarning("[Part34] Frame Debugger : 0 evenement"); return true; } return false; }
                fdIndex = 0; fdWait = 0;
                var dataType = FindType("FrameDebuggerEventData");
                fdData = dataType != null ? Activator.CreateInstance(dataType) : null;
                SetLimit(1);
                return false;
            }
            if (fdIndex >= fdCount || fdIndex >= 2000) return true;

            var getData = fdu.GetMethods(SF).FirstOrDefault(m => m.Name == "GetFrameEventData" && m.GetParameters().Length == 2);
            bool ok = false;
            object[] args = { fdIndex, fdData };
            if (getData != null && fdData != null)
            {
                try { ok = getData.Invoke(null, args) is bool b ? b : true; } catch (Exception e) { Debug.LogWarning("[Part34] GetFrameEventData : " + e.InnerException?.Message); }
            }
            if (!ok && ++fdWait < 20) return false; // la donnée arrive à la frame suivante
            RecordEvent(fdIndex, ok ? args[1] : null);
            fdIndex++; fdWait = 0;
            if (fdIndex < fdCount) SetLimit(fdIndex + 1);
            return fdIndex >= fdCount;
        }

        static void SetLimit(int l)
        {
            var p = fdu.GetProperty("limit", SF);
            if (p != null && p.CanWrite) p.SetValue(null, l);
        }

        static string[] breakCauses;
        static Array events;

        static void RecordEvent(int i, object data)
        {
            if (events == null) events = fdu.GetMethod("GetFrameEvents", SF)?.Invoke(null, null) as Array;
            if (breakCauses == null) breakCauses = fdu.GetMethod("GetBatchBreakCauseStrings", SF)?.Invoke(null, null) as string[] ?? new string[0];
            string type = "", obj = "";
            if (events != null && i < events.Length)
            {
                var ev = events.GetValue(i);
                foreach (var f in ev.GetType().GetFields(IF))
                {
                    var v = f.GetValue(ev);
                    if (f.FieldType.IsEnum) type = v?.ToString();
                    else if (v is UnityEngine.Object uo && uo != null) obj = uo.name;
                }
            }
            string name = fdu.GetMethod("GetFrameEventInfoName", SF)?.Invoke(null, new object[] { i }) as string ?? "";
            if (string.IsNullOrEmpty(obj) && fdu.GetMethod("GetFrameEventObject", SF)?.Invoke(null, new object[] { i }) is UnityEngine.Object o2 && o2 != null) obj = o2.name;
            int cause = -1, dcs = -1, inst = -1; string shader = "", pass = "";
            if (data != null)
            {
                cause = IntField(data, "m_BatchBreakCause");
                dcs = IntField(data, "m_DrawCallCount");
                inst = IntField(data, "m_InstanceCount");
                shader = StrField(data, "m_RealShaderName") ?? StrField(data, "m_OriginalShaderName") ?? "";
                pass = StrField(data, "m_PassName") ?? "";
            }
            string causeTxt = cause >= 0 && cause < breakCauses.Length ? breakCauses[cause] : (cause >= 0 ? cause.ToString() : "");
            fdRows.Add(string.Join(";", i, type, Clean(name), Clean(obj), dcs, inst, Clean(shader), Clean(pass), cause, Clean(causeTxt)));
        }

        static int IntField(object o, string n) { var f = o.GetType().GetField(n, IF); return f != null && f.GetValue(o) is int v ? v : -1; }
        static string StrField(object o, string n) { var f = o.GetType().GetField(n, IF); var s = f?.GetValue(o) as string; return string.IsNullOrEmpty(s) ? null : s; }
        static string Clean(string s) => (s ?? "").Replace(";", ",").Replace("\n", " ").Replace("\r", "");

        static void FrameDebuggerEnd()
        {
            try
            {
                fdu.GetMethods(SF).First(m => m.Name == "SetEnabled" && m.GetParameters().Length == 2).Invoke(null, new object[] { false, fdGuid });
            }
            catch (Exception e) { Debug.LogWarning("[Part34] SetEnabled(false) : " + e.Message); }
            EditorApplication.isPaused = wasPaused;
            RenderCounters.SuspendRecording = false;

            string outDir = Environment.GetEnvironmentVariable("FN_MEASURE_OUT") ?? DefaultOut;
            string label = Environment.GetEnvironmentVariable("FN_MEASURE_LABEL") ?? "sans-label";
            string stem = Path.Combine(outDir, $"{label}_FrameDebugger_{DateTime.Now:yyyyMMdd-HHmmss}");
            var sb = new StringBuilder("index;type;name;object;drawCalls;instances;shader;pass;breakCauseId;breakCause\n");
            foreach (var r in fdRows) sb.AppendLine(r);
            File.WriteAllText(stem + ".csv", sb.ToString(), new UTF8Encoding(false));

            // Synthèse : lots SRP, draws hors lots SRP groupés par (objet, raison)
            int srpBatches = 0, srpDraws = 0, otherDraws = 0;
            var excluded = new Dictionary<string, int>();
            foreach (var r in fdRows)
            {
                var c = r.Split(';');
                string type = c[1], name = c[2], obj = c[3], cause = c[9];
                bool isSrp = type.IndexOf("SRPBatch", StringComparison.OrdinalIgnoreCase) >= 0 || name.StartsWith("SRP Batch", StringComparison.OrdinalIgnoreCase);
                bool isDraw = isSrp || type.StartsWith("Mesh", StringComparison.Ordinal) || type.IndexOf("Batch", StringComparison.Ordinal) >= 0
                              || type.IndexOf("Draw", StringComparison.Ordinal) >= 0 || type.IndexOf("Instanc", StringComparison.Ordinal) >= 0
                              || type.IndexOf("Procedural", StringComparison.Ordinal) >= 0 || type.IndexOf("Skinning", StringComparison.Ordinal) >= 0;
                if (isSrp) { srpBatches++; srpDraws += Math.Max(1, int.Parse(c[4], CultureInfo.InvariantCulture)); continue; }
                if (!isDraw) continue;
                otherDraws++;
                string key = $"{(string.IsNullOrEmpty(obj) ? name : obj)} | {type} | {(string.IsNullOrEmpty(cause) ? "(raison non fournie)" : cause)}";
                excluded[key] = excluded.TryGetValue(key, out int n) ? n + 1 : 1;
            }
            var types = fdRows.Select(r => r.Split(';')[1]).GroupBy(x => x).Select(g => $"{g.Key}={g.Count()}");
            var txt = new StringBuilder();
            txt.AppendLine($"label={label} events={fdRows.Count} unity={Application.unityVersion} gfx={SystemInfo.graphicsDeviceType}");
            txt.AppendLine($"types: {string.Join(", ", types)}");
            txt.AppendLine($"SRP Batch (lots) = {srpBatches} ; draw calls dans ces lots = {srpDraws} ; draws hors lots SRP = {otherDraws}");
            txt.AppendLine("Objets/draws hors lots SRP (objet | type | raison de rupture) x nombre :");
            foreach (var kv in excluded.OrderByDescending(k => k.Value)) txt.AppendLine($"  {kv.Value} x {kv.Key}");
            File.WriteAllText(stem + "_synthese.txt", txt.ToString(), new UTF8Encoding(false));
            Debug.Log($"[Part34] Frame Debugger : {fdRows.Count} evenements, {srpBatches} SRP Batch, {otherDraws} draws hors lots -> {stem}.csv");
        }

        static void DumpApi()
        {
            var sb = new StringBuilder("[Part34] API FrameDebuggerUtility :\n");
            foreach (var m in fdu.GetMembers(SF)) sb.AppendLine("  " + m);
            Debug.LogWarning(sb.ToString());
        }

        // ------------------------------------------------------------------ utilitaires
        static bool HasArg(string a) => Environment.GetCommandLineArgs().Contains(a);
        static string ArgValue(string a)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == a) return args[i + 1];
            return null;
        }

        public static string Git(string args)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo("git", args)
                {
                    RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                    WorkingDirectory = Directory.GetCurrentDirectory(),
                });
                string o = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(5000);
                return o;
            }
            catch { return "?"; }
        }
    }
}
