using System.Collections.Generic;
using UnityEngine;

namespace CampusCommons.Quiz
{
    // Copy the rendered outfit and its skeleton, without copying gameplay or account components.
    internal sealed class QuizFinaleActor
    {
        readonly Dictionary<Transform, Transform> copies = new Dictionary<Transform, Transform>();
        readonly Transform root;
        readonly Transform head, spine, hips;
        Quaternion restHead, restSpine;
        public Vector3 SeatPoint => hips ? hips.position - Vector3.up * .09f : root.position + Vector3.up * .67f;
        readonly Transform[] arms = new Transform[2], elbows = new Transform[2], hands = new Transform[2];
        readonly Transform[] thighs = new Transform[2], knees = new Transform[2], feet = new Transform[2];
        readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        readonly HashSet<Transform> attachedCuffs = new HashSet<Transform>();
        readonly bool humanoid;
        readonly CampusCommons.TeamShop.StyleShopEffects shop;
        readonly bool baseBodyOnly;
        public void Dispose() => shop?.Destroy();
        public readonly string Name;
        public readonly int Level;
        public Vector3 NameAnchor => (head ? head.position : root.position + Vector3.up * 1.62f) + Vector3.up * .29f;

        public QuizFinaleActor(Transform source, Transform stage, QuizDuelPlayer player, bool useLook = false)
        {
            Name = player.nickname;
            Level = player.level;
            var prefab = useLook ? Resources.Load<GameObject>("TeamAvatar/LibraryAvatar") : null;
            Animator rig = null;
            if (prefab)
            {
                // Build the same dressed rig for both viewers, independently of lobby interpolation.
                root = new GameObject("Quiz participant " + player.slot).transform;
                var visual = Object.Instantiate(prefab, root, false);
                new CampusCommons.Multiplayer.LobbyAvatarStyle(visual.transform).Apply(player.look.outfit);
                foreach (var candidate in visual.GetComponentsInChildren<Animator>())
                {
                    if (!candidate.avatar || !candidate.avatar.isValid || !candidate.isHuman) continue;
                    candidate.Rebind();
                    candidate.Update(0);
                    rig = candidate;
                    break;
                }
            }
            else
            {
                baseBodyOnly = useLook;
                root = CopyBranch(source, stage);
                root.localScale = source.lossyScale;
                foreach (var pair in copies) CopyRenderers(pair.Key, pair.Value);
                foreach (var candidate in source.GetComponentsInChildren<Animator>(true))
                    if (candidate.avatar && candidate.avatar.isValid && candidate.isHuman &&
                        candidate.enabled && candidate.isInitialized && copies.ContainsKey(candidate.transform))
                    { rig = candidate; break; }
            }
            humanoid = rig;
            Transform Bone(HumanBodyBones id, string fallback = null)
            {
                Transform original = rig ? rig.GetBoneTransform(id) : null;
                if (original && prefab) return original;
                if (original && copies.TryGetValue(original, out var copy)) return copy;
                return fallback == null ? null : root.Find(fallback);
            }
            head = Bone(HumanBodyBones.Head, "Head");
            spine = Bone(HumanBodyBones.Spine);
            hips = Bone(HumanBodyBones.Hips);
            if (head) restHead = head.localRotation;
            if (spine) restSpine = spine.localRotation;
            for (int i = 0; i < 2; i++)
            {
                bool left = i == 0;
                arms[i] = Bone(left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm, left ? "Left arm" : "Right arm");
                elbows[i] = Bone(left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
                hands[i] = Bone(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
                thighs[i] = Bone(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg, left ? "Left leg" : "Right leg");
                knees[i] = Bone(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
                feet[i] = Bone(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
                if (hands[i])
                {
                    string follower = left ? "Left wrist bone follower" : "Right wrist bone follower";
                    foreach (var part in copies.Values)
                        if (part.name == follower)
                        {
                            part.SetParent(hands[i], true);
                            attachedCuffs.Add(part);
                        }
                }
            }
            if (useLook) root.name = "Quiz participant " + player.slot;
            if (prefab)
            {
                if (rig) rig.enabled = false;
                root.SetParent(stage, false);
            }
            if (useLook && player.look.rewards != 0)
            {
                var host = new GameObject("Equipped level effects");
                host.transform.SetParent(root, false);
                // Remote reward components construct their visuals on demand.
                host.AddComponent<CampusCommons.TeamProgression.RemoteBackRewards>()
                    .Apply(player.look.rewards, false, prefab && rig ? rig.transform : root);
            }
            if (useLook && player.look.shop_effects != 0)
            {
                shop = new CampusCommons.TeamShop.StyleShopEffects(root);
                int fx = player.look.shop_effects;
                shop.Apply((fx & 1) != 0, (fx & 2) != 0, (fx & 4) != 0, (fx & 8) != 0);
            }
        }

        Transform CopyBranch(Transform original, Transform parent)
        {
            var copy = new GameObject(original.name).transform;
            copy.SetParent(parent, false);
            copy.SetLocalPositionAndRotation(original.localPosition, original.localRotation);
            copy.localScale = original.localScale;
            copies.Add(original, copy);
            foreach (Transform child in original)
                if (child.gameObject.activeSelf && (!baseBodyOnly || IsBodyPart(child.name)))
                    CopyBranch(child, copy);
            return copy;
        }

        static bool IsBodyPart(string name) => name == "Body" || name == "Head" || name == "Hair" ||
            name == "Eye" || name == "Left leg" || name == "Right leg" || name == "Left arm" ||
            name == "Right arm" || name == "Trouser leg" || name == "Shoe" || name == "Sleeve" || name == "Hand";

        Transform Map(Transform bone) => bone && copies.TryGetValue(bone, out var copy) ? copy : null;

        void CopyRenderers(Transform source, Transform copy)
        {
            foreach (var original in source.GetComponents<Renderer>())
            {
                if (!original.enabled) continue;
                Renderer renderer;
                if (original is SkinnedMeshRenderer skin && skin.sharedMesh)
                {
                    var mesh = copy.gameObject.AddComponent<SkinnedMeshRenderer>();
                    mesh.sharedMesh = skin.sharedMesh;
                    mesh.rootBone = Map(skin.rootBone);
                    mesh.bones = System.Array.ConvertAll(skin.bones, Map);
                    mesh.updateWhenOffscreen = true;
                    for (int i = 0; i < skin.sharedMesh.blendShapeCount; i++)
                        mesh.SetBlendShapeWeight(i, skin.GetBlendShapeWeight(i));
                    renderer = mesh;
                }
                else if (original is MeshRenderer && source.TryGetComponent<MeshFilter>(out var filter))
                {
                    copy.gameObject.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
                    renderer = copy.gameObject.AddComponent<MeshRenderer>();
                }
                else if (original is SpriteRenderer sprite)
                {
                    var clone = copy.gameObject.AddComponent<SpriteRenderer>();
                    clone.sprite = sprite.sprite;
                    clone.color = sprite.color;
                    clone.flipX = sprite.flipX;
                    clone.flipY = sprite.flipY;
                    clone.sortingLayerID = sprite.sortingLayerID;
                    clone.sortingOrder = sprite.sortingOrder;
                    renderer = clone;
                }
                else if (original is LineRenderer line)
                {
                    var ribbon = copy.gameObject.AddComponent<LineRenderer>();
                    var points = new Vector3[line.positionCount];
                    line.GetPositions(points);
                    if (line.useWorldSpace)
                        for (int i = 0; i < points.Length; i++) points[i] = source.InverseTransformPoint(points[i]);
                    ribbon.useWorldSpace = false;
                    ribbon.loop = line.loop;
                    ribbon.positionCount = points.Length;
                    ribbon.SetPositions(points);
                    ribbon.widthCurve = line.widthCurve;
                    ribbon.widthMultiplier = line.widthMultiplier;
                    ribbon.colorGradient = line.colorGradient;
                    ribbon.alignment = line.alignment;
                    ribbon.numCornerVertices = line.numCornerVertices;
                    ribbon.numCapVertices = line.numCapVertices;
                    renderer = ribbon;
                }
                else if (original is TrailRenderer trail)
                {
                    var streak = copy.gameObject.AddComponent<TrailRenderer>();
                    streak.time = trail.time;
                    streak.widthCurve = trail.widthCurve;
                    streak.widthMultiplier = trail.widthMultiplier;
                    streak.colorGradient = trail.colorGradient;
                    streak.emitting = trail.emitting;
                    renderer = streak;
                }
                else continue;
                renderer.sharedMaterials = original.sharedMaterials;
                original.GetPropertyBlock(properties);
                renderer.SetPropertyBlock(properties);
                renderer.shadowCastingMode = original.shadowCastingMode;
                renderer.receiveShadows = original.receiveShadows;
            }
        }

        static void Aim(Transform joint, Transform tip, Vector3 direction)
        {
            if (!joint || !tip) return;
            var axis = tip.position - joint.position;
            if (axis.sqrMagnitude > .000001f)
                joint.rotation = Quaternion.FromToRotation(axis, direction) * joint.rotation;
        }

        public void Pose(Vector3 mark, int outcome, float time)
        {
            // Follow orbiting accessories and attached effects even during the cutaway.
            // If the peer leaves after grading, retain their last appearance.
            foreach (var pair in copies)
                if (pair.Key && pair.Value != root && !attachedCuffs.Contains(pair.Value))
                {
                    pair.Value.SetLocalPositionAndRotation(pair.Key.localPosition, pair.Key.localRotation);
                    pair.Value.localScale = pair.Key.localScale;
                    if (pair.Value == head) restHead = pair.Key.localRotation;
                    if (pair.Value == spine) restSpine = pair.Key.localRotation;
                }
            float beat = Mathf.Sin(time * 6.5f);
            float enter = Mathf.SmoothStep(0, 1, time / .45f);
            float lift = outcome > 0 ? Mathf.Abs(beat) * .22f : outcome < 0 ? -.53f : 0f;
            root.SetPositionAndRotation(mark + Vector3.up * lift * enter, Quaternion.Euler(0, 180, 0));
            if (head) head.localRotation = restHead * Quaternion.Euler(outcome < 0 ? 34 * enter : outcome == 0 ? 12 * Mathf.Abs(beat) : -8, 0, 0);
            if (spine && outcome < 0) spine.localRotation = restSpine * Quaternion.Euler(26 * enter, 0, 0);
            for (int i = 0; i < 2; i++)
            {
                float side = i == 0 ? -1 : 1;
                if (!humanoid)
                {
                    if (arms[i]) arms[i].localRotation = Quaternion.Euler(outcome < 0 ? -40 : 0, 0,
                        -side * (outcome > 0 ? 143 + beat * 15 : outcome == 0 ? 20 : 8));
                    if (thighs[i]) thighs[i].localRotation = Quaternion.Euler(outcome < 0 ? -78 : 0, 0, 0);
                    continue;
                }
                Vector3 Direction(float x, float y, float z) => root.TransformDirection(x * side, y, z);
                Aim(thighs[i], knees[i], outcome < 0 ? Direction(.12f, -.15f, 1) : Direction(.1f, -1, 0));
                Aim(knees[i], feet[i], Vector3.down);
                Aim(arms[i], elbows[i], outcome > 0 ? Direction(.7f, .8f, .1f) :
                    outcome < 0 ? Direction(.2f, -.6f, .65f) : Direction(.3f, -.8f, .15f));
                Aim(elbows[i], hands[i], outcome > 0 ? Direction(.16f + beat * .18f, 1, .22f) :
                    outcome < 0 ? Direction(-.25f, -.15f, .65f) : Direction(-.22f, -.65f, .32f));
            }
            if (feet[0] && feet[1])
            {
                float ankle = Mathf.Min(feet[0].position.y, feet[1].position.y);
                float bounce = outcome > 0 ? Mathf.Abs(beat) * .22f * enter : 0;
                root.position += Vector3.up * (mark.y + .09f + bounce - ankle);
            }
            shop?.Animate(time);
        }
    }
}
