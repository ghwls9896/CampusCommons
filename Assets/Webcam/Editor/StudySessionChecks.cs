using System;
using CampusCommons.Webcam;
public static class StudySessionChecks
{
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static void Run()
    {
        var s=new StudySession();
        Check(!s.Begin(false,true),"Cannot start away from a seat");
        Check(!s.Begin(true,false),"Cannot start without focus");
        Check(s.Begin(true,true),"Seated start");int epoch=s.Epoch;
        Check(s.Apply(epoch,"drowsy"),"Accept current result");
        Check(s.Label=="자는중","Requested label");
        s.Observe(false,true);Check(!s.Running,"Standing ends capture");
        Check(!s.Apply(epoch,"studying"),"Reject late response");
        s.Observe(true,true);Check(!s.Running,"Reseating does not restart");
        Check(s.Begin(true,true),"Restart");s.Observe(true,false);
        Check(s.Running,"Focus loss preserves capture");
        Check(StudySession.LabelFor("away")=="자리비움","Away label");
        Check(StudySession.LabelFor("phone")=="휴대폰 사용중","Phone label");
        Check(StudySession.LabelFor("other")=="다른활동중","Other label");
        Check(StudySession.LabelFor("studying")=="공부중","Study label");
        s.FrameSeen(10);
        long submitted = s.FrameNumber;
        for(int i=11;i<=18;i++) s.FrameSeen(i);
        Check(s.HasFreshFrame(submitted,18.1),"Frames arriving during an eight-second model request are usable");
        submitted=s.FrameNumber;
        Check(!s.HasFreshFrame(submitted,18.2),"Never reuse a submitted camera image");
        s.FrameSeen(19);Check(!s.HasFreshFrame(submitted,24),"Stale buffered frames do not count");
        s.Apply(s.Epoch, "phone");
        s.DiscardFrame();Check(!s.HasFreshFrame(submitted,24),"Focus changes invalidate the old image");
        Check(s.Running && !s.HasDecision && s.Label != StudySession.LabelFor("phone"),
            "Focus changes must clear the stale phone HUD and avatar without stopping capture");
        s.FrameSeen(25);Check(s.HasFreshFrame(submitted,25),"Capture can recover after a gap");
        s.Apply(s.Epoch,"away");s.DiscardFrame();
        Check(!s.HasDecision,"A stale away result should clear on a gap or window change");
        s.Apply(s.Epoch, "other");s.WindowChanged();
        Check(!s.HasDecision && s.Label == "새 화면 분석 중", "A paper must not inherit the lobby's other label");
        Check(s.HasPresented, "A tab change is not a new seat or a second cold start");
        Check(s.Apply(s.Epoch, "studying") && s.Label == "공부중", "A fresh paper result replaces the pending label");
        s.Stop();Check(!s.HasFreshFrame(submitted,26),"Stopped session releases its sample");
        Check(!s.HasPresented && s.Begin(true,true) && !s.HasPresented, "A new seat resets first display timing");
        Check(s.Apply(s.Epoch,"studying") && s.HasPresented,"First result is logged once per seat");
        Console.WriteLine("STUDY_SESSION_PASS");
    }
}
