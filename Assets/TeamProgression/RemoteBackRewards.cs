using UnityEngine;

namespace CampusCommons.TeamProgression
{
    // One host per visible participant. Its geometry is independent of the viewer's inventory and camera.
    internal sealed class RemoteBackRewards : MonoBehaviour
    {
        LevelCosmeticVisuals main;
        CharacterCosmeticEvolution details;
        LevelReward equipped;
        Transform capeAnchor;
        Vector3 standingPosition, standingScale;
        float seatBlend;
        bool seated;

        internal void Apply(int mask, bool sitting, Transform rig = null)
        {
            seated = sitting;
            var next = (LevelReward)mask;
            if (next == equipped) return;
            equipped = next;
            if (!main) main = gameObject.AddComponent<LevelCosmeticVisuals>();
            if (!details) details = gameObject.AddComponent<CharacterCosmeticEvolution>();

            main.ShowRemote(next);
            details.ShowRemote(next, rig);
            if (!capeAnchor && main.CapeAnchor)
            {
                capeAnchor = main.CapeAnchor;
                standingPosition = capeAnchor.localPosition;
                standingScale = capeAnchor.localScale;
            }
            enabled = next != 0;
        }

        void LateUpdate()
        {
            main.AnimateEffects();
            details.AnimateEffects(transform.position, true);
            if (capeAnchor && (equipped & LevelReward.Cape) != 0)
                CapeSeatClearance.ApplyRemotePose(capeAnchor, standingPosition, standingScale, ref seatBlend, seated);
        }
    }
}
