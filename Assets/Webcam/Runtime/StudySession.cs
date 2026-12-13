namespace CampusCommons.Webcam
{
    // No Unity dependency: stale asynchronous results cannot revive a stopped session.
    public sealed class StudySession
    {
        public double FrameTime { get; private set; } = double.NegativeInfinity;
        public long FrameNumber { get; private set; }
        public void FrameSeen(double now) { FrameTime = now; FrameNumber++; }
        public void DiscardFrame()
        {
            FrameTime = double.NegativeInfinity;
            ClearCameraActivity();
        }
        public void WindowChanged()
        {
            if (!Running) return;
            Activity = null;
            Label = "새 화면 분석 중";
        }
        internal void ClearCameraActivity()
        {
            if (Activity != "phone" && Activity != "away") return;
            Activity = null;
            Label = "분석 중";
        }
        public bool HasFreshFrame(long submitted, double now) =>
            FrameNumber != submitted && now - FrameTime <= 1.5;
        public bool Running { get; private set; }
        public string Activity { get; private set; }
        public bool HasDecision => Activity != null;
        public bool HasPresented { get; private set; }
        public int Epoch { get; private set; }
        public string Label { get; private set; } = "착석 대기 중";
        public bool Begin(bool seated, bool focused)
        {
            if (!seated || !focused || Running) return false;
            Epoch++; Running=true; Label="준비 중"; return true;
        }
        public void Observe(bool seated,bool focused) { if (!seated) Stop(); }
        public void Stop() { DiscardFrame(); if(Running) Epoch++; Running=false; Activity=null; HasPresented=false; Label="착석 대기 중"; }
        public bool Apply(int epoch,string state)
        {
            var label=LabelFor(state);
            if(!Running || Epoch!=epoch || label==null)return false;
            Label=label;Activity=state;HasPresented=true;return true;
        }
        public static string LabelFor(string state)
        {
            switch(state) {
                case "studying":return "공부중";
                case "drowsy":return "자는중";
                case "away":return "자리비움";
                case "phone":return "휴대폰 사용중";
                case "other":return "다른활동중";
                default:return null;
            }
        }
    }
}
