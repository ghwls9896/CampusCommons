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
        const double NonstudyConfirmation = 2;
        const double DrowsyConfirmation = 3;
        const double StrongActivityScore = .60;
        const double MaxActivitySampleGap = 8;
        const string Studying = "studying";
        const string Other = "other";

        static readonly string[] States = { Studying, "phone", Other, "away", "drowsy" };

        sealed class Sample
        {
            public double ResultAt;
            public double[] Scores;
        }

        readonly List<Sample> samples = new List<Sample>();
        readonly List<StudyInterval> intervals = new List<StudyInterval>();
        double lastResult = double.NaN;
        double committedUntil, labelCandidateSince;
        string labelCandidate;
        string strongActivity;
        int consecutiveStrongFrames;

        public double StudySeconds { get; private set; }
        public string Label { get; private set; }

        public bool Observe(double resultAt, double[] scores, string decision = null)
        {
            if (double.IsNaN(resultAt) || double.IsInfinity(resultAt) || !ValidScores(scores)) return false;
            if (resultAt <= lastResult || resultAt < committedUntil) return false;
            int winner = 0;
            for (int i = 1; i < scores.Length; i++)
                if (scores[i] > scores[winner]) winner = i;
            if (decision == null) decision = States[winner];
            int chosen = Array.IndexOf(States, decision);
            if (chosen < 0 || scores[chosen] < scores[winner]) return false;

            Advance(resultAt);
            double gap = resultAt - lastResult;
            if (gap > MaxActivitySampleGap) Break();
            else if (gap > EvidenceWindow) ResetTimeWindow();
            committedUntil = lastResult = resultAt;

            samples.RemoveAll(sample => resultAt - sample.ResultAt > EvidenceWindow);
            samples.Add(new Sample { ResultAt = resultAt, Scores = (double[])scores.Clone() });
            var weightedScores = new double[States.Length];
            foreach (var sample in samples)
            {
                double weight = Math.Exp((sample.ResultAt - resultAt) / RecentWeightSeconds);
                for (int i = 0; i < States.Length; i++) weightedScores[i] += weight * sample.Scores[i];
            }

            int best = 0;
            for (int i = 1; i < States.Length; i++)
                if (weightedScores[i] > weightedScores[best]) best = i;

            // The camera sends one result at a time. Use fresh, decisive frames for
            // these visible activities instead of waiting out the smoothing window.
            string activity = scores[1] >= StrongActivityScore ? "phone" :
                scores[3] >= StrongActivityScore ? "away" :
                scores[4] >= StrongActivityScore ? "drowsy" : null;
            if (activity == null || activity != strongActivity) consecutiveStrongFrames = 0;
            strongActivity = activity;
            if (activity != null && consecutiveStrongFrames < 3) consecutiveStrongFrames++;
            bool confirmedActivity = consecutiveStrongFrames >= (activity == "drowsy" ? 3 : 2);
            if (decision == Studying)
            {
                Label = Studying;
                labelCandidate = null;
                return true;
            }

            // Stop credit at the very first nonstudy result, even while its more
            // specific history category (phone, away or drowsy) is being confirmed.
            if (Label == null || Label == Studying) Label = Other;
            string candidate = best == 0 ? Other : States[best];
            if (candidate != labelCandidate)
            {
                labelCandidate = candidate;
                labelCandidateSince = resultAt;
            }
            double labelDelay = candidate == "drowsy" ? DrowsyConfirmation : NonstudyConfirmation;
            if (confirmedActivity) Label = activity;
            else if (resultAt - labelCandidateSince >= labelDelay) Label = candidate;
            return true;
        }

        public bool Advance(double now)
        {
            if (Label == null || double.IsNaN(now) || double.IsInfinity(now)) return false;
            double end = Math.Min(now, lastResult + EvidenceWindow);
            if (end <= committedUntil) return false;
            if (Label == Studying) StudySeconds += end - committedUntil;
            intervals.Add(new StudyInterval { Start = committedUntil, End = end, State = Label });
            committedUntil = end;
            return true;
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

        internal void DrainIntervals(Action<StudyInterval> consume)
        {
            foreach (var interval in intervals) consume(interval);
            intervals.Clear();
        }

        public void Break()
        {
            strongActivity = null;
            consecutiveStrongFrames = 0;
            ResetTimeWindow();
        }

        void ResetTimeWindow()
        {
            samples.Clear();
            lastResult = double.NaN;
            committedUntil = 0;
            Label = labelCandidate = null;
        }
    }
}
