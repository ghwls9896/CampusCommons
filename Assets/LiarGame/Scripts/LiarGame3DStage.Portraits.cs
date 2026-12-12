using System.Collections.Generic;
using UnityEngine;

namespace CampusCommons.LiarGame
{
    public sealed partial class LiarGame3DStage
    {
        // Only the room camera uses this mask. The seated avatars and their effects keep running.
        private const int PortraitLayer = 30;
        private readonly List<(GameObject part, int layer)> portraitParts = new();
        private int portraitIndex = -1;
        private int tableMask;
        private float tableFov;
        private GameObject backdrop;
        private Material spotlight;
        private float subjectWidth;
        private bool upwardFacing;
        internal bool InPortrait => portraitIndex >= 0;

        private void CreateBackdrop()
        {
            var shader = Resources.Load<Shader>("LiarGame/WitnessLight");
            if (!shader || !shader.isSupported) return;
            spotlight = new Material(shader);
            generatedMaterials.Add(spotlight);
            backdrop = GameObject.CreatePrimitive(PrimitiveType.Quad);
            backdrop.name = "Liar room spotlight";
            backdrop.layer = PortraitLayer;
            var collider = backdrop.GetComponent<Collider>();
            collider.enabled = false;
            Destroy(collider);
            backdrop.transform.SetParent(stageCamera.transform, false);
            backdrop.transform.localPosition = Vector3.forward * 10;
            var renderer = backdrop.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = spotlight;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        internal bool FocusNpc(int index)
        {
            if (!stageCamera || !stageCamera.isActiveAndEnabled || index < 0 || index >= roots.Length || !roots[index])
                return false;
            if (portraitIndex == index) return true;
            if (!InPortrait)
            {
                tableFov = stageCamera.fieldOfView;
                tableMask = stageCamera.cullingMask;
                if (!backdrop) CreateBackdrop();
                if (backdrop) backdrop.SetActive(true);
                stageCamera.cullingMask = 1 << PortraitLayer;
            }
            else ReleaseNpc();

            portraitIndex = index;
            var npc = roots[index];
            upwardFacing = false;
            var model = npc.Find("Character Model");
            foreach (var renderer in (model ? model : npc).GetComponentsInChildren<Renderer>(true))
            {
                var part = renderer.gameObject;
                if (part.layer == PortraitLayer || renderer is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                // Some seated prefabs include a second floor shadow. The portrait supplies its own.
                if (part.name.StartsWith("shadow", System.StringComparison.OrdinalIgnoreCase)) continue;
                if (part.name == "mouth") upwardFacing = true; // Flower monster opens upwards.
                portraitParts.Add((part, part.layer));
                part.layer = PortraitLayer;
            }
            var bounds = npc.GetComponent<BoxCollider>();
            subjectWidth = bounds ? Mathf.Max(bounds.size.x, bounds.size.z) : 1.2f;
            return true;
        }

        private void ReleaseNpc()
        {
            foreach (var (part, layer) in portraitParts)
                if (part) part.layer = layer;
            portraitParts.Clear();
            if (roots[portraitIndex]) ApplyPlacement(portraitIndex);
            portraitIndex = -1;
        }

        internal void EndPortrait()
        {
            if (!InPortrait) return;
            ReleaseNpc();
            if (backdrop) backdrop.SetActive(false);
            if (!stageCamera) return;
            stageCamera.cullingMask = tableMask;
            stageCamera.fieldOfView = tableFov;
            previousCameraAspect = 0;
            FrameCamera();
        }

        private void OnDisable() => EndPortrait();

        // The pivot is the top of the posed mesh. Orbit and dolly around it without
        // moving the speaker's head away from its bubble or the verdict title.
        internal void ShootPortrait(Vector3 angles, Vector2 crown, float height, float fov,
            Color light, float impact = 0, float energy = 0, float focus = 0)
        {
            if (!InPortrait || !stageCamera) return;
            ApplyPlacement(portraitIndex);
            var npc = roots[portraitIndex];
            var head = headAnchors[portraitIndex];
            float aspect = Mathf.Max(.1f, stageCamera.aspect);
            float span = Mathf.Max(head.y / height, subjectWidth / (.82f * aspect)) * npc.lossyScale.y;
            float distance = span / (2 * Mathf.Tan(.5f * fov * Mathf.Deg2Rad));
            var offset = new Vector3((crown.x - .5f) * span * aspect, (crown.y - .5f) * span, distance);
            angles.y += resolvedPlacements[portraitIndex].faceYaw;
            if (upwardFacing) angles.x += 22;
            var rotation = Quaternion.LookRotation(npc.forward, stageRoot.up) * Quaternion.Euler(angles);
            stageCamera.transform.SetPositionAndRotation(npc.TransformPoint(head) - rotation * offset, rotation);
            stageCamera.fieldOfView = fov;
            if (!spotlight) return;
            float h = 20 * Mathf.Tan(fov * Mathf.Deg2Rad * .5f);
            backdrop.transform.localScale = new Vector3(h * aspect, h, 1);
            spotlight.SetColor("_Tint", light);
            spotlight.SetVector("_Shot", new Vector4(aspect, (float)(Time.unscaledTimeAsDouble % 600), impact, energy));
            Vector3 feet = stageCamera.WorldToViewportPoint(npc.position);
            spotlight.SetVector("_Floor", new Vector4(feet.x, feet.y, height, focus));
            spotlight.SetFloat("_Pan", angles.y * .003f);
        }

        internal void React(float lift, Vector3 tilt)
        {
            if (!InPortrait) return;
            var actor = roots[portraitIndex];
            actor.position += stageRoot.up * (headAnchors[portraitIndex].y * actor.lossyScale.y * lift);
            actor.localRotation *= Quaternion.Euler(tilt);
        }

        internal void Speak(int index, int turn, float elapsed, float crown, float floor)
        {
            if (!FocusNpc(index)) return;
            int shot = (index + turn - 1) % 3;
            float side = (index + turn) % 2 == 0 ? 1 : -1;
            float t = Mathf.Clamp01(elapsed / .58f);
            float move = 1 - (1 - t) * (1 - t) * (1 - t);
            float ease = Mathf.SmoothStep(0, 1, t);
            float drift = Mathf.Sin(elapsed * 1.1f) * ease;
            float entry = shot == 0 ? 34 : shot == 1 ? -17 : 24;
            float pitch = shot == 0 ? -7 : shot == 1 ? 17 : 2;
            var angles = new Vector3(Mathf.Lerp(pitch, 3, move), side * (Mathf.Lerp(entry, -5, move) + drift * 2.5f),
                side * Mathf.Lerp(shot == 2 ? -5 : 3, 0, move));
            float x = .5f + side * (.103f * (1 - move) + .014f * drift) / Mathf.Max(1, stageCamera.aspect);
            float fit = Mathf.Clamp(crown - floor, .29f, .53f);
            float size = fit * (Mathf.Lerp(.62f, shot == 1 ? .92f : .96f, move) + .04f * Mathf.Sin(t * Mathf.PI) + .011f * drift);
            ShootPortrait(angles, new Vector2(x, crown), size, Mathf.Lerp(43, 30, ease),
                Color.Lerp(new Color(.18f, .52f, .57f), Palette[index], .28f));
        }
    }
}
