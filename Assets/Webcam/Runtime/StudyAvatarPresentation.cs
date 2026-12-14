using System;
using System.Collections.Generic;
using CampusCommons.GrandLibrary;
using UnityEngine;
#if CAMPUS_SUNBOX_AVATAR
using Sunbox.Avatars;
#endif

namespace CampusCommons.Webcam
{
    // Presents the confirmed webcam state at the occupied study seat.
    [DefaultExecutionOrder(310)]
    public sealed class StudyAvatarPresentation : MonoBehaviour
    {
        static readonly string[] States = { "studying", "drowsy", "phone", "away", "other" };
        bool remote;
        Transform actor;
        Seat seat;
        string selected;
        internal string Activity => seat && seat.isActiveAndEnabled ? selected : null;
        GameObject props, notebook, pen, laptop, phone, screen;
        Material screenMaterial;
        Transform simpleHead, simpleBody, simpleLeft, simpleRight;
        Quaternion headRest, bodyRest, leftRest, rightRest;
        readonly List<Material> materials = new List<Material>();
#if CAMPUS_SUNBOX_AVATAR
        AvatarCustomization avatar;
        Transform currentBase;
        Transform[] bones;
        Quaternion[] originalRotations;
        Transform[] fingerBones;
        Quaternion[] originalFingerRotations;
        static readonly HumanBodyBones[] FingerBones = {
            HumanBodyBones.LeftThumbProximal, HumanBodyBones.LeftThumbIntermediate, HumanBodyBones.LeftThumbDistal,
            HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal,
            HumanBodyBones.LeftMiddleProximal, HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal,
            HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal,
            HumanBodyBones.LeftLittleProximal, HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal,
            HumanBodyBones.RightThumbProximal, HumanBodyBones.RightThumbIntermediate, HumanBodyBones.RightThumbDistal,
            HumanBodyBones.RightIndexProximal, HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal,
            HumanBodyBones.RightMiddleProximal, HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal,
            HumanBodyBones.RightRingProximal, HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightRingDistal,
            HumanBodyBones.RightLittleProximal, HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal
        };
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (!FindAnyObjectByType<StudyAvatarPresentation>())
            {
                var presentation = new GameObject("Study avatar presentation");
                DontDestroyOnLoad(presentation);
                presentation.AddComponent<StudyAvatarPresentation>();
            }
        }

        internal void BindRemote(Transform remoteActor)
        {
            remote = true;
            actor = remoteActor;
        }

        void Update()
        {
            if (remote) return;
            var webcam = LobbyStudyWebcam.Instance;
            var occupied = webcam ? webcam.MeasuredSeat : null;
            actor = occupied ? occupied.occupant.transform : null;
            Present(occupied, webcam ? webcam.StudyActivity : null);
        }

        internal void Present(Seat occupied, string activity)
        {
            if (!occupied || Array.IndexOf(States, activity) < 0)
            {
                if (seat || props) Clear();
                return;
            }
            if (seat != occupied)
            {
                Clear();
                seat = occupied;
            }
            if (selected != activity) Select(activity);
        }

        void Select(string state)
        {
            if (!seat || Array.IndexOf(States, state) < 0) return;
            if (!props) CreateProps();
            selected = state;
            notebook.SetActive(state == "studying");
            pen.SetActive(state == "studying");
            laptop.SetActive(state == "studying" || state == "other");
            laptop.transform.localPosition = new Vector3(state == "other" ? 0 : -.18f, .28f, .46f);
            phone.SetActive(state == "phone");
            screen.SetActive(state == "studying" || state == "other");
            screenMaterial.mainTexture = Resources.Load<Texture2D>("StudyAvatarProps/" + (state == "other" ? "OtherScreen" : "StudyScreen"));
        }

        void CreateProps()
        {
            props = new GameObject("Study activity props");
            props.transform.SetPositionAndRotation(seat.transform.position, seat.transform.rotation);
            notebook = MakeModel("Notebook/source/note", "Notebook/textures/wire_176026026_albedo", new Vector3(.20f, .28f, .43f), .27f);
            pen = MakeModel("Pen/source/pen_texture", "Pen/textures/pen_Base_color", new Vector3(.15f, .30f, .40f), .15f);
            pen.transform.localRotation = Quaternion.Euler(40, 0, -20);
            phone = MakeModel("Phone/source/shouji1", "Phone/textures/shouji1_DefaultMaterial_Diffuse1", new Vector3(.13f, .48f, .25f), .15f);
            phone.transform.localRotation = Quaternion.Euler(12, 180, 0);
            laptop = new GameObject("Laptop");
            laptop.transform.SetParent(props.transform, false);
            laptop.transform.localPosition = new Vector3(-.18f, .28f, .46f);
            Primitive("Laptop base", laptop.transform, new Vector3(0, .009f, 0), new Vector3(.34f, .018f, .23f), new Color(.42f, .44f, .47f));
            Primitive("Laptop lid", laptop.transform, new Vector3(0, .12f, .108f), new Vector3(.34f, .215f, .014f), new Color(.28f, .30f, .33f));
            Primitive("Keyboard", laptop.transform, new Vector3(0, .019f, .005f), new Vector3(.30f, .003f, .12f), new Color(.08f, .09f, .10f));
            Primitive("Trackpad", laptop.transform, new Vector3(0, .019f, -.080f), new Vector3(.11f, .002f, .045f), new Color(.31f, .33f, .36f));
            for (int row = 0; row < 4; row++)
                for (int column = 0; column < 12; column++)
                    Primitive("Key", laptop.transform, new Vector3(-.132f + column * .024f, .022f, -.035f + row * .026f), new Vector3(.020f, .003f, .020f), new Color(.20f, .21f, .22f));
            screen = Primitive("Laptop screen", laptop.transform, new Vector3(0, .12f, .100f), new Vector3(.305f, .17f, .002f), Color.white);
            screenMaterial = new Material(Shader.Find("Unlit/Texture"));
            materials.Add(screenMaterial);
            screen.GetComponent<Renderer>().sharedMaterial = screenMaterial;
        }

        GameObject MakeModel(string modelPath, string texturePath, Vector3 position, float size)
        {
            var holder = new GameObject(modelPath);
            holder.transform.SetParent(props.transform, false);
            holder.transform.localPosition = position;
            var prefab = Resources.Load<GameObject>("StudyAvatarProps/" + modelPath);
            if (!prefab) return holder;
            var instance = Instantiate(prefab, holder.transform, false);
            var renderers = instance.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) return holder;
            Bounds bounds = renderers[0].bounds;
            foreach (var renderer in renderers) bounds.Encapsulate(renderer.bounds);
            float longest = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z);
            if (longest > .00001f)
            {
                Vector3 bottom = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
                instance.transform.position -= bottom - holder.transform.position;
                instance.transform.localScale *= size / longest;
                instance.transform.localPosition *= size / longest;
            }
            var texture = Resources.Load<Texture2D>("StudyAvatarProps/" + texturePath);
            if (texture)
                foreach (var renderer in renderers)
                {
                    var original = renderer.sharedMaterials;
                    var replacements = new Material[original.Length];
                    for (int i = 0; i < replacements.Length; i++)
                    {
                        var material = new Material(Shader.Find("Standard"));
                        material.mainTexture = texture;
                        materials.Add(material);
                        replacements[i] = material;
                    }
                    renderer.sharedMaterials = replacements;
                }
            foreach (var collider in instance.GetComponentsInChildren<Collider>()) Destroy(collider);
            return holder;
        }

        GameObject Primitive(string name, Transform parent, Vector3 position, Vector3 scale, Color color)
        {
            var item = GameObject.CreatePrimitive(PrimitiveType.Cube);
            item.name = name;
            item.transform.SetParent(parent, false);
            item.transform.localPosition = position;
            item.transform.localScale = scale;
            Destroy(item.GetComponent<Collider>());
            var material = new Material(Shader.Find("Standard")) { color = color };
            materials.Add(material);
            item.GetComponent<Renderer>().sharedMaterial = material;
            return item;
        }

        void LateUpdate()
        {
            if (!seat || string.IsNullOrEmpty(selected) || !actor) return;
#if CAMPUS_SUNBOX_AVATAR
            if (!avatar) avatar = actor.GetComponentInChildren<AvatarCustomization>(true);
            if (!avatar || !avatar.CurrentBase) { PoseSimpleAvatar(); return; }
            if (currentBase != avatar.CurrentBase.transform)
            {
                RestorePose();
                currentBase = avatar.CurrentBase.transform;
                string[] names = { "Spine_01", "Spine_02", "Neck", "Head", "UpperArm_L", "LowerArm_L", "UpperArm_R", "LowerArm_R", "Hand_L", "Hand_R" };
                bones = new Transform[names.Length];
                originalRotations = new Quaternion[names.Length];
                var animator = avatar.Animator;
                HumanBodyBones[] human = { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.LeftHand, HumanBodyBones.RightHand };
                for (int i = 0; i < names.Length; i++)
                {
                    if (animator && animator.isHuman) bones[i] = animator.GetBoneTransform(human[i]);
                    if (!bones[i]) foreach (var bone in currentBase.GetComponentsInChildren<Transform>(true)) if (bone.name == names[i]) { bones[i] = bone; break; }
                    if (bones[i]) originalRotations[i] = bones[i].localRotation;
                }
                fingerBones = new Transform[FingerBones.Length];
                originalFingerRotations = new Quaternion[FingerBones.Length];
                if (animator && animator.isHuman && animator.avatar && animator.avatar.isValid)
                    for (int i = 0; i < FingerBones.Length; i++)
                    {
                        fingerBones[i] = animator.GetBoneTransform(FingerBones[i]);
                        if (fingerBones[i]) originalFingerRotations[i] = fingerBones[i].localRotation;
                    }
            }
            float sway = Mathf.Sin(Time.time * 1.8f);
            float lean = (selected == "drowsy" ? 42 : selected == "studying" ? 12 : selected == "phone" ? 10 : 2) + sway * .6f;
            Rotate(0, new Vector3(lean * .55f, 0, 0));
            Rotate(1, new Vector3(lean * .45f, 0, 0));
            Rotate(2, new Vector3(selected == "drowsy" ? 20 : selected == "away" ? 0 : 9, 0, 0));
            Rotate(3, new Vector3(selected == "drowsy" ? 14 + sway : 0, 0, 0));
            for (int i = 4; i < bones.Length; i++)
                if (bones[i]) bones[i].localRotation = originalRotations[i];
            for (int i = 0; i < fingerBones.Length; i++)
                if (fingerBones[i]) fingerBones[i].localRotation = originalFingerRotations[i];
            float height = selected == "phone" ? .38f : selected == "away" ? .20f : .30f;
            float reach = selected == "phone" ? .24f : selected == "away" ? .12f : .42f;
            Vector3 center = seat.transform.position + seat.transform.forward * reach + Vector3.up * height;
            float handSpacing = selected == "phone" ? .065f : .14f;
            Vector3 leftTarget = center - seat.transform.right * handSpacing;
            Vector3 rightTarget = center + seat.transform.right * handSpacing;
            if (selected == "studying") rightTarget += seat.transform.right * (sway * .012f);
            AimArm(4, 5, 8, leftTarget, -1);
            AimArm(6, 7, 9, rightTarget, 1);
            if (selected == "studying" && pen && bones[9])
                pen.transform.position = bones[9].position + seat.transform.forward * .02f + Vector3.down * .035f;
            if (selected == "phone" && phone && bones[8] && bones[9])
            {
                phone.transform.position = (bones[8].position + bones[9].position) * .5f + seat.transform.forward * .025f;
                if (bones[3])
                {
                    Vector3 towardFace = bones[3].position - phone.transform.position;
                    if (towardFace.sqrMagnitude > .0001f)
                        phone.transform.rotation = Quaternion.LookRotation(towardFace, seat.transform.up);
                }
                CurlFingers(phone.transform.position + Vector3.up * .07f);
            }
            else if (selected == "studying" && pen && bones[9])
                CurlFingers(pen.transform.position, true);
#else
            PoseSimpleAvatar();
#endif
        }

        void PoseSimpleAvatar()
        {
            if (!simpleHead)
            {
                var model = remote ? actor : actor.Find("Student character");
                if (!model) return;
                simpleBody = model.Find("Body");
                simpleLeft = model.Find("Left arm");
                simpleRight = model.Find("Right arm");
                var head = model.Find("Head");
                if (!head || !simpleBody || !simpleLeft || !simpleRight) return;
                simpleHead = head;
                headRest = head.localRotation;
                bodyRest = simpleBody.localRotation;
                leftRest = simpleLeft.localRotation;
                rightRest = simpleRight.localRotation;
            }
            float lean = selected == "drowsy" ? 42 : selected == "studying" ? 12 : selected == "phone" ? 10 : 2;
            float reach = selected == "away" ? 6 : selected == "phone" ? 60 : 40;
            float inward = selected == "phone" ? 26 : 8;
            simpleBody.localRotation = bodyRest * Quaternion.Euler(lean, 0, 0);
            simpleHead.localRotation = headRest * Quaternion.Euler(lean, 0, 0);
            simpleLeft.localRotation = leftRest * Quaternion.Euler(-reach, 0, inward);
            float writing = selected == "studying" ? 3 * Mathf.Sin(Time.time * 1.8f) : 0;
            simpleRight.localRotation = rightRest * Quaternion.Euler(-reach + writing, 0, -inward);
        }

#if CAMPUS_SUNBOX_AVATAR

        void Rotate(int index, Vector3 angle)
        {
            if (bones != null && bones[index]) bones[index].localRotation = originalRotations[index] * Quaternion.Euler(angle);
        }

        void AimArm(int upperIndex, int lowerIndex, int handIndex, Vector3 target, float side)
        {
            Transform upper = bones[upperIndex], lower = bones[lowerIndex], hand = bones[handIndex];
            if (!upper || !lower || !hand) return;
            Vector3 shoulder = upper.position;
            float upperLength = Vector3.Distance(shoulder, lower.position);
            float lowerLength = Vector3.Distance(lower.position, hand.position);
            Vector3 delta = target - shoulder;
            float distance = Mathf.Clamp(delta.magnitude, .001f, upperLength + lowerLength - .001f);
            Vector3 direction = delta.normalized;
            float along = (upperLength * upperLength - lowerLength * lowerLength + distance * distance) / (2 * distance);
            float bend = Mathf.Sqrt(Mathf.Max(0, upperLength * upperLength - along * along));
            Vector3 elbowDirection = Vector3.ProjectOnPlane(Vector3.down + seat.transform.right * side * .5f, direction).normalized;
            Vector3 elbow = shoulder + direction * along + elbowDirection * bend;
            upper.rotation = Quaternion.FromToRotation(lower.position - shoulder, elbow - shoulder) * upper.rotation;
            lower.rotation = Quaternion.FromToRotation(hand.position - lower.position, target - lower.position) * lower.rotation;
        }

        void CurlFingers(Vector3 target, bool rightHandOnly = false)
        {
            for (int i = rightHandOnly ? 15 : 0; i < fingerBones.Length; i++)
            {
                Transform finger = fingerBones[i];
                if (!finger || finger.childCount == 0) continue;
                Vector3 direction = finger.GetChild(0).position - finger.position;
                Vector3 towardObject = target - finger.position;
                if (direction.sqrMagnitude < .000001f || towardObject.sqrMagnitude < .000001f) continue;
                Quaternion bend = Quaternion.FromToRotation(direction, towardObject);
                finger.rotation = Quaternion.RotateTowards(Quaternion.identity, bend, 20f) * finger.rotation;
            }
        }

        void RestorePose()
        {
            if (bones != null) for (int i = 0; i < bones.Length; i++) if (bones[i]) bones[i].localRotation = originalRotations[i];
            if (fingerBones != null) for (int i = 0; i < fingerBones.Length; i++) if (fingerBones[i]) fingerBones[i].localRotation = originalFingerRotations[i];
            bones = null;
            originalRotations = null;
            fingerBones = null;
            originalFingerRotations = null;
            currentBase = null;
        }
#endif

        void Clear()
        {
#if CAMPUS_SUNBOX_AVATAR
            RestorePose();
            avatar = null;
#endif
            if (simpleHead)
            {
                simpleHead.localRotation = headRest;
                if (simpleBody) simpleBody.localRotation = bodyRest;
                if (simpleLeft) simpleLeft.localRotation = leftRest;
                if (simpleRight) simpleRight.localRotation = rightRest;
                simpleHead = null;
            }
            if (props) { props.SetActive(false); Destroy(props); }
            foreach (var material in materials) if (material) Destroy(material);
            materials.Clear();
            props = null; screenMaterial = null; seat = null; selected = null;
        }

        void OnDisable() { Clear(); }
        void OnDestroy() { Clear(); }
    }
}
