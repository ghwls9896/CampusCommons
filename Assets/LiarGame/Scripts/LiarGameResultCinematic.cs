using System;
using UnityEngine;

namespace CampusCommons.LiarGame
{
    [DisallowMultipleComponent]
    public sealed class LiarGameResultCinematic : MonoBehaviour
    {
        private enum Beat { Idle, Accuse, Three, Two, One, Innocent, Caught, Escaped }
        private const float Intro = .80f;
        private const float Interval = .76f;
        private const float Decision = Intro + 3 * Interval;
        private const float Reversal = 1.12f;
        private static readonly Color GoldLight = new(.98f, .67f, .20f);
        private static readonly Color RedLight = new(.97f, .23f, .19f);
        private static readonly Color CoolLight = new(.15f, .65f, .78f);

        private LiarGame3DStage stage;
        private LiarGameScreen screen;
        private LiarGameBackend.VoteResponse vote;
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
            ready = false;
            start = Time.unscaledTimeAsDouble;
            LateUpdate();
        }

        private void LateUpdate()
        {
            if (!stage || !screen || vote == null) return;
            try
            {
                Play((float)(Time.unscaledTimeAsDouble - start));
            }
            catch (Exception error)
            {
                // A missing model or audio device must never trap players in the reveal.
                Debug.LogWarning("[LiarGame] 검거 연출을 마치고 결과를 표시합니다. " + error.Message, this);
                bool needsPrompt = !ready;
                screen.ShowVerdictBeat(vote.correct ? "검거 성공" : "검거 실패", $"라이어   ·   {vote.liar_name}",
                    vote.correct ? GoldLight : RedLight, true);
                ResetShot();
                ready = true;
                if (needsPrompt) screen.WaitForResultClick();
            }
        }

        private void Play(float elapsed)
        {
            if (elapsed < Intro)
            {
                if (beat != Beat.Accuse) Enter(Beat.Accuse, "최종 지목", $"{vote.chosen_name}   ·   내가 라이어라고?", GoldLight);
                float t = Mathf.SmoothStep(0, 1, elapsed / Intro);
                stage.ShootPortrait(new Vector3(11 - t * 15, 40 - 54 * t, -4 + 4 * t),
                    new Vector2(.5f, .76f), .31f + .25f * t, 44 - t * 11, GoldLight);
                return;
            }

            if (elapsed < Decision)
            {
                int cut = Mathf.Min(2, (int)((elapsed - Intro) / Interval));
                float t = Mathf.Clamp01((elapsed - Intro) / Interval - cut);
                var next = (Beat)((int)Beat.Three + cut);
                if (beat != next) Enter(next, (3 - cut).ToString(), $"{vote.chosen_name}   ·   과연 진실은…", GoldLight);
                float side = cut == 1 ? 1 : -1;
                float thump = Mathf.Exp(-t * 9);
                var angles = new Vector3(6 - cut * 4, side * (29 - 12 * cut - 7 * t), side * thump * 3);
                stage.ShootPortrait(angles, new Vector2(.5f, .75f), .56f + .044f * cut + .025f * t,
                    31 - cut * 2, Color.Lerp(GoldLight, RedLight, cut * .35f) * .52f, thump * .43f, focus: .24f * (1 + cut - thump));
                return;
            }

            if (!vote.correct && elapsed < Decision + Reversal)
            {
                if (beat != Beat.Innocent)
                    Enter(Beat.Innocent, "결백", $"{vote.chosen_name}   ·   난 라이어가 아니야!", CoolLight);
                float t = (elapsed - Decision) / Reversal;
                float pan = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.75f, 1, t));
                stage.ShootPortrait(new Vector3(0, -34 * pan, -6 * pan),
                    new Vector2(.5f - .56f * pan, .76f), .53f + .08f * Mathf.Exp(-12 * t),
                    30, CoolLight, .72f * Mathf.Exp(-9 * t));
                stage.React(0, new Vector3(0, Mathf.Sin(15 * t) * 18 * (1 - t), 0));
                return;
            }

            float age = elapsed - Decision - (vote.correct ? 0 : Reversal);
            if (beat is not (Beat.Caught or Beat.Escaped))
            {
                if (vote.correct)
                    Enter(Beat.Caught, "검거 성공", $"라이어   ·   {vote.liar_name}", GoldLight);
                else
                    Enter(Beat.Escaped, "검거 실패", $"진짜 라이어   ·   {vote.liar_name}", RedLight);
            }
            float arrival = Mathf.Exp(-age * 10);
            float shock = Mathf.Sin(age * 44) * Mathf.Exp(-age * 8);
            float swing = vote.correct ? 0 : arrival;
            var finale = new Vector3(4 + shock * 3, 20 * swing + 5 * Mathf.Sin(1.4f * age), 3 * shock + 7 * swing);
            stage.ShootPortrait(finale, new Vector2(.5f + swing * .46f, .76f), .54f + .09f * arrival,
                31, vote.correct ? new Color(.16f, .76f, .58f) : RedLight, arrival, 1, vote.correct ? 1 - .26f * arrival : 0);
            if (vote.correct)
            {
                // Flinch, then droop. An escaped liar does two small victory hops instead.
                float bow = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.16f, .60f, age));
                stage.React(.07f * Jump(age, .31f), new Vector3(-12 * bow, 0, 7 * bow + 5 * shock));
            }
            else
            {
                float hop = Jump(age - .12f, .43f) + .58f * Jump(age - .55f, .33f);
                stage.React(.13f * hop, new Vector3(4 * hop, 14 * Mathf.Sin(8 * age) * hop, -9 * hop));
            }
            if (ready || age < .84f) return;
            ready = true;
            screen.WaitForResultClick();
        }

        private static float Jump(float time, float duration)
        {
            float t = Mathf.Clamp01(time / duration);
            return 4 * t * (1 - t);
        }

        private void Enter(Beat next, string title, string line, Color color)
        {
            if (beat == next) return;
            beat = next;
            bool final = beat is Beat.Caught or Beat.Escaped;
            if (!stage.FocusNpc(final ? vote.liar : vote.chosen)) stage.EndPortrait();
            screen.ShowVerdictBeat(title, line, color, final);
            try { PlaySound(next); }
            catch (Exception error) { Debug.LogWarning("[LiarGame] 효과음 재생 실패 " + error.Message, this); }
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
                Beat.Three or Beat.Two or Beat.One => pulse,
                Beat.Caught => success,
                Beat.Escaped => failure,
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
