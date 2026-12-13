using UnityEngine;

namespace CampusCommons.LiarGame
{
    public sealed partial class LiarGame3DStage
    {
        private float orbitYaw, orbitLift;
        private int speaker = -1;
        private bool revealing;
        private Pose approach;
        private float approachFov;
        private Vector2 speakerAngle;
        internal bool InPortrait => speaker >= 0 || revealing;

        // The click surface receives drags on the room only. Input fields, buttons
        // and scroll views keep their own pointer events.
        internal void Orbit(Vector2 delta)
        {
            if (revealing || !stageCamera || !InRoom) return;
            float yaw = delta.x * 180f / Mathf.Max(1, stageCamera.pixelWidth);
            float pitch = delta.y * 65f / Mathf.Max(1, stageCamera.pixelHeight);
            if (speaker >= 0)
            {
                speakerAngle.x = Mathf.Clamp(speakerAngle.x + yaw, -52, 52);
                speakerAngle.y = Mathf.Clamp(speakerAngle.y - pitch, -7, 24);
                return;
            }
            orbitYaw = (orbitYaw + yaw) % 360;
            orbitLift = Mathf.Clamp(orbitLift - pitch * .085f, -1.25f, 3.15f);
            previousCameraAspect = 0;
            FrameCamera();
        }

        internal void EndPortrait()
        {
            if (!InPortrait) return;
            speaker = -1;
            revealing = false;
            if (!stageCamera) return;
            stageCamera.fieldOfView = 55;
            previousCameraAspect = 0;
            FrameCamera();
        }

        private void OnDisable() => EndPortrait();

        internal void Speak(int index, int turn, float elapsed, float crown, float floor)
        {
            if (revealing || !stageCamera || index < 0 || index >= roots.Length || !roots[index]) return;
            var camera = stageCamera.transform;
            if (speaker != index)
            {
                speaker = index;
                speakerAngle = Vector2.zero;
                approach = new Pose(camera.position, camera.rotation);
                approachFov = stageCamera.fieldOfView;
            }

            // Dolly between the real chairs, rising over the table and the seated players.
            // Keep the top of the posed model between the speech bubble and the chat.
            var npc = roots[index];
            var head = headAnchors[index];
            float t = Mathf.Clamp01(elapsed / .76f);
            float blend = Mathf.SmoothStep(0, 1, t);
            float direction = (index + turn) % 2 == 0 ? 1 : -1;
            float drift = Mathf.Sin(elapsed * .84f);
            float yaw = resolvedPlacements[index].faceYaw + speakerAngle.x + direction * (8 + drift * 2.5f);
            float pitch = 14 + speakerAngle.y + (index % 3) * 2;
            if (head.y < 1.2f) pitch += 7;
            float fov = 35 + drift * .7f;
            float fill = Mathf.Clamp(crown - floor, .27f, .48f);
            float span = Mathf.Max(head.y / fill, 2.25f / stageCamera.aspect) * npc.lossyScale.y;
            float distance = span / (2 * Mathf.Tan(.5f * fov * Mathf.Deg2Rad));
            var rotation = Quaternion.LookRotation(npc.forward, stageRoot.up) * Quaternion.Euler(pitch, yaw, 0);
            Vector3 focus = npc.TransformPoint(head);
            var target = focus - rotation * new Vector3(0, (crown - .5f) * span, distance);
            float lift = Mathf.Min(1.2f, Vector3.Distance(target, approach.position) * .18f);
            var position = Vector3.Lerp(approach.position, target, blend) + stageRoot.up * (4 * blend * (1 - blend) * lift);
            stageCamera.fieldOfView = Mathf.Lerp(approachFov, fov, blend);
            // Track the face during the arc instead of dipping behind the chat panel.
            float tilt = Mathf.Atan((crown - .5f) * 2 * Mathf.Tan(stageCamera.fieldOfView * .5f * Mathf.Deg2Rad));
            var aim = Quaternion.LookRotation(focus - position, stageRoot.up) * Quaternion.Euler(tilt * Mathf.Rad2Deg, 0, 0);
            camera.SetPositionAndRotation(position, Quaternion.Slerp(approach.rotation, aim, 1 - (1 - t) * (1 - t) * (1 - t)));
        }

        internal readonly struct RevealTarget
        {
            internal readonly Vector3 Focus, Front, Up;
            internal readonly Bounds Body;

            internal RevealTarget(Vector3 focus, Vector3 front, Vector3 up, Bounds body)
            {
                Focus = focus;
                Front = front;
                Up = up;
                Body = body;
            }
        }

        internal bool BeginReveal(int index, out Camera camera, out RevealTarget target)
        {
            camera = stageCamera;
            target = default;
            if (!camera || !camera.isActiveAndEnabled || index < 0 || index >= roots.Length || !roots[index])
                return false;
            var npc = roots[index];
            var placement = resolvedPlacements[index];
            var model = npc.Find("Character Model") ?? npc;
            Transform face = !string.IsNullOrWhiteSpace(placement.faceTargetPath)
                ? model.Find(placement.faceTargetPath.Trim()) : null;
            if (!face)
                foreach (var child in model.GetComponentsInChildren<Transform>(true))
                    if (child.name == "FaceTarget") { face = child; break; }

            var head = headAnchors[index];
            head.y *= .68f;
            var focus = face ? face.position : npc.TransformPoint(head);
            var up = stageRoot.up;
            var front = Quaternion.AngleAxis(placement.faceYaw, up) * -npc.forward;
            target = new RevealTarget(focus + npc.TransformVector(placement.faceOffset), front, up,
                npc.GetComponent<Collider>().bounds);
            revealing = true;
            return true;
        }

        internal bool IsRevealPathClear(Vector3 from, Vector3 to, float radius)
        {
            Vector3 delta = to - from;
            float distance = delta.magnitude;
            var ray = new Ray(from, distance > .001f ? delta / distance : Vector3.forward);
            foreach (Transform npc in roots)
            {
                if (!npc || !npc.TryGetComponent<Collider>(out var collider)) continue;
                Bounds safetyBounds = collider.bounds;
                safetyBounds.Expand(radius * 2);
                if (safetyBounds.Contains(to) || (distance > .001f
                    && safetyBounds.IntersectRay(ray, out float hit) && hit <= distance))
                    return false;
            }

            return !Physics.CheckSphere(to, radius, ~0, QueryTriggerInteraction.Ignore)
                && (distance <= .001f || !Physics.SphereCast(ray, radius, distance, ~0, QueryTriggerInteraction.Ignore));
        }

        internal bool IsRevealViewClear(Vector3 position, Vector3 focus, int targetIndex)
        {
            Vector3 delta = focus - position;
            float length = delta.magnitude;
            var ray = new Ray(position, delta.normalized);
            for (int index = 0; index < roots.Length; index++)
            {
                if (index == targetIndex || !roots[index]
                    || !roots[index].TryGetComponent<Collider>(out var collider)) continue;
                if (collider.bounds.IntersectRay(ray, out float distance) && distance < length)
                    return false;
            }
            if (!InRoom) return !Physics.Linecast(position, focus, ~0, QueryTriggerInteraction.Ignore);

            // The existing chair's box surrounds the seat and can overlap its occupant's face.
            Transform chair = roomSeats[targetIndex] ? roomSeats[targetIndex].parent : null;
            foreach (var hit in Physics.RaycastAll(ray, length, ~0, QueryTriggerInteraction.Ignore))
            {
                if (!chair || !hit.collider.transform.IsChildOf(chair)) return false;
            }
            return true;
        }
    }
}
