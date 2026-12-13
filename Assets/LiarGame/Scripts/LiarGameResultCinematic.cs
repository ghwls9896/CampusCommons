using System;
using UnityEngine;

namespace CampusCommons.LiarGame
{
    [DisallowMultipleComponent]
    public sealed class LiarGameResultCinematic : MonoBehaviour
    {
        private enum Beat { Idle, LowAngle, Left, Right, Rear, Front }
        private const float Approach = 3f;
        private const float Hold = 1.5f;
        private const float Verdict = Approach + 3 * Hold;
        private const float CloseFov = 41;
        private LiarGame3DStage stage;
        private LiarGameScreen screen;
        private LiarGameBackend.VoteResponse vote;
        private LiarGame3DStage.RevealTarget target;
        private Camera shotCamera;
        private Pose opening, pose;
        private float originalFov;
        private Beat beat;
        private double start;
        private bool ready;
        private AudioSource effects;
        private AudioClip pulse, impact, success, failure;

        internal void Begin(LiarGame3DStage room, LiarGameScreen view, LiarGameBackend.VoteResponse result)
        {
            if (beat != Beat.Idle) return;
            stage = room;
            screen = view;
            vote = result;
            start = Time.unscaledTimeAsDouble;
            Physics.SyncTransforms();
            if (!stage.BeginReveal(vote.chosen, out shotCamera, out target))
            {
                FinishWithoutCamera();
                return;
            }
            originalFov = shotCamera.fieldOfView;
            LateUpdate();
        }

        private void LateUpdate()
        {
            if (!screen || vote == null) return;
            try
            {
                if (shotCamera && shotCamera.isActiveAndEnabled && stage)
                    Play((float)(Time.unscaledTimeAsDouble - start));
                else FinishWithoutCamera();
            }
            catch (Exception error)
            {
                Debug.LogWarning("[LiarGame] 검거 연출 중단 " + error.Message, this);
                FinishWithoutCamera();
            }
        }

        // Find a clear spot for each original cut separately. A blocked chair
        // should not skip the other views or reveal the answer early.
        private bool Place(Beat next, float yaw, float distance, float height)
        {
            float scale = stage.CinematicScale;
            float radius = shotCamera.nearClipPlane + .14f * scale;
            bool approach = next == Beat.LowAngle;
            for (int i = 0; i < 24; i++)
            {
                float offset = (i / 6) switch { 1 => -16f, 2 => 16f, 3 => -30f, _ => 0 };
                var direction = Quaternion.AngleAxis(yaw + offset, target.Up) * target.Front;
                float lift = height + (i % 6) * .42f;
                Vector3 size = target.Body.size;
                float span = Mathf.Max(size.y * 1.48f, Mathf.Max(size.x, size.z) * 1.36f / Mathf.Max(.5f, shotCamera.aspect));
                float framing = span / (2 * Mathf.Tan(CloseFov * .5f * Mathf.Deg2Rad));
                Vector3 position = target.Focus + direction * Mathf.Max(distance * scale, framing) + target.Up * (lift * scale);
                Vector3 from = approach ? position + direction * (3.4f * scale) : position;
                if (!stage.IsRevealPathClear(from, position, radius) ||
                    !stage.IsRevealViewClear(position, target.Focus, vote.chosen) ||
                    (approach && !stage.IsRevealViewClear(from, target.Focus, vote.chosen))) continue;
                opening = new Pose(from, Quaternion.LookRotation(target.Focus - from, target.Up));
                pose = new Pose(position, Quaternion.LookRotation(target.Focus - position, target.Up));
                return true;
            }
            return false;
        }

        private void Play(float elapsed)
        {
            Beat next = elapsed < Approach ? Beat.LowAngle : elapsed < Approach + Hold ? Beat.Left :
                elapsed < Approach + 2 * Hold ? Beat.Right : elapsed < Verdict ? Beat.Rear : Beat.Front;
            float age = next == Beat.LowAngle ? elapsed : elapsed - (Approach + ((int)next - (int)Beat.Left) * Hold);
            if (next != beat)
            {
                beat = next;
                bool clear = next switch
                {
                    Beat.LowAngle => Place(next, 0, 2.9f, -.48f),
                    Beat.Left => Place(next, 85, 3.35f, .5f),
                    Beat.Right => Place(next, -85, 3.35f, .5f),
                    Beat.Rear => Place(next, 170, 3.25f, 1.1f),
                    _ => Place(next, 0, 2.85f, .34f)
                };
                if (!clear && !Place(next, 0, 3.4f, .65f))
                    opening = pose = new Pose(shotCamera.transform.position, shotCamera.transform.rotation);
                screen.ShowVerdictBeat(next == Beat.Front ? (vote.correct ? "맞아!!!" : "아니야!!!")
                    : next == Beat.LowAngle ? "나는…" : "라이어가…", vote, next == Beat.Front);
                try { PlaySound(next); }
                catch (Exception error) { Debug.LogWarning("[LiarGame] 효과음 재생 실패 " + error.Message, this); }
            }
            float blend = next == Beat.LowAngle ? Mathf.SmoothStep(0, 1, elapsed / Approach) : 1;
            shotCamera.transform.SetPositionAndRotation(Vector3.Lerp(opening.position, pose.position, blend),
                Quaternion.Slerp(opening.rotation, pose.rotation, blend));
            shotCamera.fieldOfView = Mathf.Lerp(originalFov, CloseFov, blend);
            screen.SetVerdictEffects(elapsed, age, next == Beat.Front);
            if (ready || next != Beat.Front || age < .45f) return;
            ready = true;
            screen.WaitForResultClick();
        }

        private void FinishWithoutCamera()
        {
            screen.ShowVerdictBeat(vote.correct ? "맞아!!!" : "아니야!!!", vote, true);
            ResetShot();
            ready = true;
            screen.WaitForResultClick();
        }

        internal bool ConfirmResult()
        {
            if (!ready) return false;
            ResetShot();
            return true;
        }

        private void ResetShot()
        {
            if (stage) stage.EndPortrait();
            if (effects) effects.Stop();
            beat = Beat.Idle;
            vote = null;
            ready = false;
        }

        private void OnDisable() => ResetShot();

        // Short, local two-dimensional cues. No scene audio or system volume changes.
        private void PlaySound(Beat next)
        {
            if (!effects)
            {
                effects = gameObject.AddComponent<AudioSource>();
                effects.playOnAwake = false;
                effects.spatialBlend = 0;
                effects.volume = .40f;
                pulse = Cue("Heartbeat", .55f, 93, 79);
                impact = Cue("Spotlight", .42f, 167, 82, 52);
                success = Cue("Caught", 1.22f, 392, 523, 659, 784);
                failure = Cue("Escaped", 1.22f, 370, 330, 277, 220);
            }
            effects.PlayOneShot(next switch
            {
                Beat.Left or Beat.Right or Beat.Rear => pulse,
                Beat.Front => vote.correct ? success : failure,
                _ => impact
            });
        }

        private static AudioClip Cue(string name, float duration, params float[] notes)
        {
            const int rate = 24000;
            var samples = new float[(int)(rate * duration)];
            for (int n = 0; n < notes.Length; n++)
            {
                int first = (int)(n * rate * (notes.Length == 2 ? .19f : .098f));
                float decay = notes[n] < 200 ? 20 : 5;
                for (int i = first; i < samples.Length; i++)
                {
                    float t = (i - first) / (float)rate;
                    float wave = 2 * Mathf.PI * notes[n] * (t + (decay > 10 ? .014f * (1 - Mathf.Exp(-24 * t)) : 0));
                    float env = Mathf.Min(1, t * 250) * Mathf.Exp(-decay * t);
                    samples[i] += .35f * env * (Mathf.Sin(wave) + .32f * Mathf.Sin(2 * wave) + .14f * Mathf.Sin(3 * wave));
                }
            }
            var clip = AudioClip.Create(name, samples.Length, 1, rate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private void OnDestroy()
        {
            if (pulse) Destroy(pulse);
            if (impact) Destroy(impact);
            if (success) Destroy(success);
            if (failure) Destroy(failure);
        }
    }
}
