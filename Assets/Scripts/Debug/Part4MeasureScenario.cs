using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Animations.Rigging;

// Pilote de scénarios pour la fiche Part 4 (voie éditeur fenêtré, seed figé).
// Passif si -p4Scenario n'est pas passé : aucun effet sur le jeu ni sur les builds.
// Ne modifie aucun asset : uniquement des états de scène au runtime.
public class Part4MeasureScenario : MonoBehaviour
{
    public static string Scenario = "";
    public static float ApplyAfter = 2f;      // s après le début du Play (laisse Start() s'exécuter)
    public static bool Reapply = true;        // re-applique : le bench ou un Start() pourrait remettre l'état

    GameObject playerAvatar, ghostAvatar, ghostRig;
    GesturePlayer ghostPlayer;
    GhostAppearanceControllerBase ghostCtl;
    float tApply;
    bool done;
    int reapplies;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Boot()
    {
        Parse();
        if (string.IsNullOrEmpty(Scenario)) return;
        var go = new GameObject("Part4MeasureScenario");
        DontDestroyOnLoad(go);
        go.AddComponent<Part4MeasureScenario>();
    }

    static void Parse()
    {
        Scenario = "";
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "-p4Scenario") Scenario = args[i + 1];
        string e = Environment.GetEnvironmentVariable("FN_P4_SCENARIO");
        if (!string.IsNullOrEmpty(e)) Scenario = e;
    }

    // Le re-appliqué doit etre gratuit : references cachees une fois, aucun FindObjectsByType
    // dans la boucle (sinon le pilote lui-meme fausse la comparaison entre lignes).
    void Update()
    {
        tApply += Time.unscaledDeltaTime;
        if (tApply < ApplyAfter) return;
        if (!resolved) { Resolve(); resolved = true; }
        ApplyOnce(first: !done);
        done = true;
        if (Time.frameCount % 300 == 0) Debug.Log("[P4Scn] " + Scenario + " maintenu (" + (++reapplies) + ")");
    }

    bool resolved;

    void ApplyOnce(bool first)
    {
        switch (Scenario.ToLowerInvariant())
        {
            case "sans-avatar":
                SetActive(playerAvatar, false);
                SetActive(ghostAvatar, false);
                break;
            case "rig-actif":
                SetActive(playerAvatar, true);
                SetActive(ghostAvatar, true);
                break;
            case "rigbuilder-off":
                SetActive(playerAvatar, true);
                SetActive(ghostAvatar, true);
                if (first) foreach (var rb in Find<RigBuilder>()) rb.enabled = false;
                break;
            case "calques-main-1":
                LayerWeight("Main", 1f, first);
                break;
            case "calques-main-0":
                LayerWeight("Main", 0f, first);
                break;
            case "ghost-visible":
                SetActive(playerAvatar, true);
                SetActive(ghostAvatar, true);
                Ghost(true, first);
                break;
            case "ghost-invisible":
                SetActive(playerAvatar, true);
                SetActive(ghostAvatar, true);
                Ghost(false, first);
                break;
            default:
                Debug.LogWarning("[P4Scn] scénario inconnu : " + Scenario);
                done = true;
                return;
        }
        if (first) Debug.Log("[P4Scn] scénario appliqué : " + Scenario + Describe());
    }

    void Resolve()
    {
        if (playerAvatar == null) playerAvatar = ByName("PlayerAvatar");
        if (ghostAvatar == null) ghostAvatar = ByName("GhostAvatar");
        if (ghostRig == null) ghostRig = ByName("GhostRig");
        if (ghostPlayer == null && ghostAvatar != null) ghostPlayer = ghostAvatar.GetComponent<GesturePlayer>();
        if (ghostCtl == null && ghostAvatar != null) ghostCtl = ghostAvatar.GetComponent<GhostAppearanceControllerBase>();
    }

    static GameObject ByName(string n)
    {
        for (int s = 0; s < SceneManager.sceneCount; s++)
        {
            var sce = SceneManager.GetSceneAt(s);
            if (!sce.IsValid()) continue;
            foreach (var root in sce.GetRootGameObjects())
            {
                if (root.name == n) return root;
                var t = Deep(root.transform, n);
                if (t != null) return t.gameObject;
            }
        }
        var any = GameObject.Find(n);
        return any;
    }

    static Transform Deep(Transform t, string n)
    {
        for (int i = 0; i < t.childCount; i++)
        {
            var c = t.GetChild(i);
            if (c.name == n) return c;
            var hit = Deep(c, n);
            if (hit != null) return hit;
        }
        return null;
    }

    static List<T> Find<T>() where T : Component => new List<T>(FindObjectsByType<T>(FindObjectsSortMode.None));

    static void SetActive(GameObject go, bool v)
    {
        if (go == null) { Debug.LogWarning("[P4Scn] objet absent"); return; }
        if (go.activeSelf != v) go.SetActive(v);
    }

    static void LayerWeight(string contains, float w, bool first)
    {
        // resolution une fois, re-application ensuite sans FindObjectsByType
        if (first)
        {
            layers = new List<(Animator a, int l)>();
            foreach (var a in Find<Animator>())
                for (int l = 0; l < a.layerCount; l++)
                    if (a.GetLayerName(l).IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0) layers.Add((a, l));
            Debug.Log("[P4Scn] calques contenant \"" + contains + "\" : " + layers.Count + " trouve(s) -> poids " + w);
        }
        if (layers == null) return;
        foreach (var (a, l) in layers) if (a != null && a.isActiveAndEnabled) a.SetLayerWeight(l, w);
    }

    static List<(Animator a, int l)> layers;

    // Le ghost : rejeu du geste dans les DEUX lignes (seule la visibilité change, sinon on
    // confondrait « masqué » et « non animé »). GestureGhost.Start() coupe la visibilité à 0,
    // et Finish() la remet à 0 en fin de geste : on la maintient, sans recherche d'objets.
    void Ghost(bool visible, bool first)
    {
        if (ghostPlayer == null || ghostCtl == null) { Debug.LogWarning("[P4Scn] ghost absent"); return; }
        if (ghostPlayer.Clip == null)
        {
#if UNITY_EDITOR
            var clip = UnityEditor.AssetDatabase.LoadAssetAtPath<GestureClip>("Assets/FruitNinja/Avatar/Gestures/Geste.asset");
            if (clip == null) Debug.LogWarning("[P4Scn] Geste.asset introuvable");
            ghostPlayer.Clip = clip;
#endif
        }
        if (first || !ghostPlayer.IsPlaying) ghostPlayer.Play();
        ghostCtl.SetGhostVisibility(visible ? 1f : 0f);
        if (first)
        {
            int rend = 0, on = 0;
            foreach (var r in ghostAvatar.GetComponentsInChildren<Renderer>(true)) { rend++; if (r.enabled) on++; }
            Debug.Log("[P4Scn] ghost visible=" + visible + " playing=" + ghostPlayer.IsPlaying +
                " clip=" + (ghostPlayer.Clip == null ? "null" : ghostPlayer.Clip.name) +
                " renderers=" + on + "/" + rend);
        }
    }

    string Describe()
    {
        return " | PlayerAvatar=" + State(playerAvatar) + " GhostAvatar=" + State(ghostAvatar) +
               " RigBuilder=" + Count<RigBuilder>(b => b.enabled) + "/" + Count<RigBuilder>(_ => true) +
               " ghostCulling=" + (ghostAvatar != null && ghostAvatar.GetComponent<Animator>() != null
                    ? ghostAvatar.GetComponent<Animator>().cullingMode.ToString() : "?");
    }

    static string State(GameObject go) { return go == null ? "ABSENT" : (go.activeSelf ? "actif" : "inactif"); }
    static string Count<T>(Func<T, bool> pred) where T : Component
    {
        int n = 0;
        foreach (var x in Find<T>()) if (pred(x)) n++;
        return "" + n;
    }
}
