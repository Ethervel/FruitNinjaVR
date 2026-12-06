using System;
using UnityEngine;

// Part 3, Task 3 — pilote la dissolution d'un morceau de fruit réutilisé par un pool.
// Le morceau disparaît en 0,4 s (bord lumineux doux), puis revient au pool entier,
// sans trace de dissolution : ResetForReuse remet _Dissolve à 0 à chaque réutilisation.
//
// Deux stratégies de pilotage, comparées dans la fiche de mesures :
//   MaterialInstance : une instance de matériau par morceau (rend.material), détruite
//                      dans OnDestroy. Simple, mais un matériau de plus par instance.
//   PropertyBlock    : un MaterialPropertyBlock par morceau, matériau partagé inchangé
//                      (les morceaux restent regroupables en lots SRP Batch).
[RequireComponent(typeof(Renderer))]
public class DissolvablePiece : MonoBehaviour
{
    public enum Strategy { MaterialInstance, PropertyBlock }

    // Même nom que la Reference de la propriété dans le graphe (DissolveShader : _Dissolve).
    static readonly int DissolveId = Shader.PropertyToID("_Dissolve");

    [SerializeField] Strategy strategy = Strategy.MaterialInstance;
    [SerializeField] float duration = 0.4f;

    public event Action<DissolvablePiece> Finished;   // le pool s'abonne une seule fois

    Renderer rend;
    Material instance;             // stratégie MaterialInstance
    MaterialPropertyBlock block;   // stratégie PropertyBlock
    float elapsed;
    bool dissolving;

    void Awake()
    {
        rend = GetComponent<Renderer>();
        // TODO 1 : l'instance / le block sont créés ICI, une seule fois par morceau.
        if (strategy == Strategy.MaterialInstance)
            instance = rend.material;          // copie locale : jamais sharedMaterial
        else
            block = new MaterialPropertyBlock();
    }

    void OnDestroy()
    {
        if (instance != null) Destroy(instance);   // l'instance n'est pas libérée seule
    }

    // Remise à zéro à chaque sortie du pool (aucun état graphique résiduel).
    public void ResetForReuse()
    {
        dissolving = false;
        elapsed = 0f;
        SetDissolve(0f);
    }

    public void StartDissolve()
    {
        elapsed = 0f;
        dissolving = true;
    }

    void Update()
    {
        if (!dissolving) return;
        elapsed += Time.deltaTime;
        float t = Mathf.Clamp01(elapsed / duration);
        SetDissolve(t * 1.05f);   // au-delà de 1 : aucun pixel de bruit égal à 1 ne subsiste
        if (t >= 1f)
        {
            dissolving = false;
            Finished?.Invoke(this);   // le pool désactive le morceau
        }
    }

    void SetDissolve(float value)
    {
        // TODO 2 : écrire la valeur dans l'instance, ou dans le block puis SetPropertyBlock.
        if (strategy == Strategy.MaterialInstance)
        {
            if (instance != null) instance.SetFloat(DissolveId, value);
        }
        else
        {
            if (block == null) block = new MaterialPropertyBlock();
            rend.GetPropertyBlock(block);
            block.SetFloat(DissolveId, value);
            rend.SetPropertyBlock(block);
        }
    }
}