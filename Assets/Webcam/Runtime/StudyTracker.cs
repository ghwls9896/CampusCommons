using System;
using System.Collections.Generic;

namespace CampusCommons.Webcam
{
    public struct StudyInterval
    {
        public double Start, End;
        public string State;
    }

    public static class StudyTime
    {
        public const long DayMilliseconds = 86400000;
        const long KoreaOffsetMilliseconds = 32400000;

        public static long Overlap(long start, long end, long from, long to) =>
            Math.Max(0, Math.Min(end, to) - Math.Max(start, from));

        public static long DayStart(long utcMs) =>
            ((utcMs + KoreaOffsetMilliseconds) / DayMilliseconds) * DayMilliseconds - KoreaOffsetMilliseconds;

        public static string Clock(long ms)
        {
            long seconds = Math.Max(0, ms) / 1000;
            return (seconds / 3600).ToString("00") + ":" +
                (seconds / 60 % 60).ToString("00") + ":" + (seconds % 60).ToString("00");
        }
    }

    public sealed class StudyTracker
    {
        const double EvidenceWindow = 3;
        const double RecentWeightSeconds = .8;
        const double StudyConfirmation = 3;
        const double NonstudyConfirmation = 2;
        int previousCameraActivity = -1;
        const string Studying = "studying";
        const string Other = "other";

        static readonly string[] States = { Studying, "phone", Other, "away", "drowsy" };

        sealed class Sample
        {
            public double CapturedAt;
            public double[] Scores;
        }

        readonly List<Sample> samples = new List<Sample>();
        readonly List<StudyInterval> intervals = new List<StudyInterval>();
        double lastCapture = double.NaN;
        double committedUntil, uncertainSince = double.NaN, labelCandidateSince;
        bool studying;
        string labelCandidate;

        public double StudySeconds { get; private set; }
        public bool WaitingForWindowDecision { get; private set; }
        public string Label { get; private set; }

        public void Observe(double capturedAt, double[] scores, bool screenAgrees = false, double? receivedAt = null,
            bool cameraConfirmed = false)
        {
            if (double.IsNaN(capturedAt) || double.IsInfinity(capturedAt) || !ValidScores(scores)) return;
            if (capturedAt <= lastCapture) return;
            if (capturedAt - lastCapture > EvidenceWindow) Break();
            if (double.IsNaN(lastCapture)) committedUntil = capturedAt;
            // Explicitly verified handset / vacant seat events must stop credit immediately.
            // Keep ordinary single-frame pose guesses on the existing debounce path.
            bool verified = cameraConfirmed && (scores[1] >= .75 || scores[3] >= .75);
            if (verified)
            {
                samples.Clear();
                Label = scores[1] >= .75 ? "phone" : "away";
            }
            lastCapture = capturedAt;

            samples.RemoveAll(sample => capturedAt - sample.CapturedAt > EvidenceWindow);
            samples.Add(new Sample { CapturedAt = capturedAt, Scores = (double[])scores.Clone() });
            var weightedScores = new double[States.Length];
            double totalWeight = 0;
            foreach (var sample in samples)
            {
                double weight = Math.Exp((sample.CapturedAt - capturedAt) / RecentWeightSeconds);
                totalWeight += weight;
                for (int i = 0; i < States.Length; i++) weightedScores[i] += weight * sample.Scores[i];
            }

            int best = 0;
            for (int i = 1; i < States.Length; i++)
                if (weightedScores[i] > weightedScores[best]) best = i;

            // Group nonstudy evidence so alternating activities cannot keep a study interval open.
            bool studyEvidence = weightedScores[0] > totalWeight * .5;
            string candidate = studyEvidence ? Studying : best == 0 ? Other : States[best];
            if (candidate != labelCandidate)
            {
                labelCandidate = candidate;
                labelCandidateSince = capturedAt;
            }
            // Smooth uncertain labels once. The clock uses the same accepted decision as the HUD.
            double labelDelay = (candidate == Studying || candidate == Other) &&
                weightedScores[best] / totalWeight >= .75 ? 1 :
                candidate == Studying ? StudyConfirmation : NonstudyConfirmation;
            if (candidate != "drowsy" && candidate != "phone" && capturedAt - labelCandidateSince >= labelDelay
                && (candidate == Studying) == (scores[0] > .5))
                Label = candidate;

            int raw = 0;
            for (int i = 1; i < scores.Length; i++)
                if (scores[i] > scores[raw]) raw = i;
            // Unverified handset candidates need two consecutive observations in the same window.
            // Do not let a single pose, or a weighted average, set or retain the phone label.
            bool handset = raw == 1 && scores[1] >= .75;
            if (Label == "phone" && !handset) Label = null;
            if (handset && previousCameraActivity == 1) Label = "phone";
            if ((Label == "drowsy" && raw != 4) || (Label == "away" && raw != 3))
                Label = null;
            bool bodyPose = raw == 3 || raw == 4;
            if (bodyPose && ((raw == 3 && scores[raw] >= .75) ||
                (raw == previousCameraActivity && scores[raw] >= .35)))
                Label = States[raw];
            previousCameraActivity = handset || (bodyPose && scores[raw] >= .35) ? raw : -1;

            bool firstDecision = Label == null && !WaitingForWindowDecision;
            if ((screenAgrees || !WaitingForWindowDecision) && (raw == 0 || raw == 2)
                && scores[raw] >= (firstDecision ? .65f : .85))
                Label = States[raw];

            // A single uncertain frame can recover, but a confirmed activity always stops credit.
            if (Label == Studying && scores[0] <= .5)
            {
                if (double.IsNaN(uncertainSince)) uncertainSince = capturedAt;
                if (capturedAt - uncertainSince < NonstudyConfirmation) return;
                Label = Other;
            }
            uncertainSince = double.NaN;
            // Only credit the interval between two study decisions. No speculative clock
            // or backfill over the first sample, a nonstudy decision or an observation gap.
            bool nowStudying = Label == Studying;
            Commit(capturedAt, nowStudying ? (studying ? Studying : Other) : Label ?? Other);
            studying = nowStudying;

            if (WaitingForWindowDecision && Label != null)
            {
                // Exclude both inference time and all provisional samples from later backfill.
                committedUntil = Math.Max(capturedAt, receivedAt ?? capturedAt);
                WaitingForWindowDecision = false;
            }
        }

        static bool ValidScores(double[] scores)
        {
            if (scores == null || scores.Length != States.Length) return false;
            double sum = 0;
            foreach (double score in scores)
            {
                if (double.IsNaN(score) || double.IsInfinity(score) || score < 0 || score > 1) return false;
                sum += score;
            }
            return Math.Abs(sum - 1) <= .001;
        }

        void Commit(double end, string state)
        {
            if (WaitingForWindowDecision || end <= committedUntil) return;
            if (state == Studying) StudySeconds += end - committedUntil;
            intervals.Add(new StudyInterval { Start = committedUntil, End = end, State = state });
            committedUntil = end;
        }

        internal void DrainIntervals(Action<StudyInterval> consume)
        {
            foreach (var interval in intervals) consume(interval);
            intervals.Clear();
        }

        public void WindowChanged()
        {
            Break();
            WaitingForWindowDecision = true;
        }

        public void Break()
        {
            // An unresolved transition or a gap provides no additional observed time.
            samples.Clear();
            previousCameraActivity = -1;
            studying = false;
            uncertainSince = double.NaN;
            lastCapture = double.NaN;
            Label = labelCandidate = null;
        }
    }
}
