using System;
using System.Linq;
using CampusCommons.Webcam;
class StudyTests {
 static int n;static void Check(bool v,string m){n++;if(!v)throw new Exception(m);}
 static double[] P(int i){var p=new double[5];p[i]=1;return p;}
 static void Main(){
  var s=new StudyTracker();for(int i=0;i<=10;i++)s.Observe(i,P(0));Check(Math.Abs(s.StudySeconds-10)<.001,"ten seconds of continuous study");
  s.Observe(11,P(1));s.Observe(12,P(0));s.Observe(13,P(0));Check(s.StudySeconds>=12,"elapsed study outside the phone interval");
  for(int i=14;i<=20;i++)s.Observe(i,P(i%2==0?1:2));Check(s.StudySeconds<18,"mixed nonstudy cannot keep study timer running");
  var before=s.StudySeconds;s.Observe(60,P(0));Check(s.StudySeconds==before,"gap must not become study");for(int i=61;i<=64;i++)s.Observe(i,P(0));Check(s.StudySeconds<=before+4.001,"only post-gap evidence accrues");
  s.Break();before=s.StudySeconds;s.Observe(100,P(0));s.Observe(101,P(0));s.Break();Check(s.StudySeconds==before+1,"a short study session counts immediately");
  foreach(int activity in new[]{1,3,4}){
   s=new StudyTracker();
   for(int i=0;i<=10;i++)s.Observe(i*.5,P(0));
   var label=new[]{"studying","phone","other","away","drowsy"}[activity];
   var scores=P(activity);scores[activity]=.65;scores[0]=.35;
   s.Observe(5.5,scores);Check(s.Label!="studying","first nonstudy frame must stop credit for "+label);
   s.Observe(6,scores);
   if(activity==4){
    Check(s.Label!="drowsy","two short frames must not show sleep");
    s.Observe(6.5,scores);
   }
   Check(s.Label==label,"consecutive webcam evidence should promptly show "+label);
   Check(Math.Abs(s.StudySeconds-5.5)<.001,"confirmed nonstudy must stop credit at first evidence");
   before=s.StudySeconds;s.Observe(5,P(0));Check(s.StudySeconds==before && s.Label==label,"out of order ignored");
  }
  s=new StudyTracker();s.Observe(0,P(1));s.Observe(.5,P(3));s.Observe(1,P(1));
  Check(s.Label=="other","alternating confident frames must not fast-confirm");
  s.Observe(1.5,new double[]{.2,.55,.1,.1,.05});s.Observe(2,P(1));
  Check(s.Label!="phone","weak frame must interrupt fast confirmation");
  s.Break();s.Observe(3,P(1));Check(s.Label=="other","manual break resets consecutive evidence");
  s.Observe(7,P(1));Check(s.Label=="phone" && s.StudySeconds==0,"slow inference can show activity without crediting a capture gap");
  s.Observe(30,P(1));Check(s.Label=="other","unrelated frames across a long interruption cannot confirm activity");
  s=new StudyTracker();for(int i=0;i<=10;i++)s.Observe(i*.5,P(0));
  s.Observe(5.5,P(4));s.Observe(6,P(0));s.Observe(6.5,P(0));
  Check(s.Label=="studying" && Math.Abs(s.StudySeconds-6)<.001,"resume immediately without counting the nonstudy interval");
  s=new StudyTracker();for(int i=0;i<=10;i++)s.Observe(i,P(0));
  for(int i=11;i<=20;i++)s.Observe(i,new double[]{.4,.2,.2,.1,.1});
  Check(s.StudySeconds==20,"timer follows displayed study even below fifty percent");
  s=new StudyTracker();
  s.Observe(5,P(0));Check(s.Label=="studying" && s.StudySeconds==0,"start at response, never during model warmup");
  s.Advance(6);Check(s.StudySeconds==1,"tick without a second response");
  s.Observe(6.25,P(3));s.Advance(7.25);Check(s.StudySeconds==1.25,"stop at away response");
  s.Observe(7.5,P(0));s.Advance(8);Check(s.StudySeconds==1.75,"resume without a confirmation window");
  s.Advance(8);Check(s.StudySeconds==1.75,"repeated ticks cannot duplicate credit");
  s.Observe(7.75,P(1));Check(s.Label=="studying","late response cannot rewrite committed time");
  s.Advance(30);Check(s.StudySeconds==4.25,"stalled inference caps the last observation at three seconds");
  s.Observe(31,P(0));s.Advance(31.25);Check(s.StudySeconds==4.5,"resume after a gap without backfill");
  s.Break();s.Advance(35);Check(s.StudySeconds==4.5,"standing freezes time");
  double dur=0,last=0;
  s.DrainIntervals(x=>{Check(x.Start>=last && x.End>x.Start,"ordered non-overlapping intervals");last=x.End;if(x.State=="studying")dur+=x.End-x.Start;});
  Check(dur==s.StudySeconds,"stored segments and session clock agree");
  s=new StudyTracker();s.Observe(10,new double[]{.5,.5,0,0,0},"phone");s.Advance(11);
  Check(s.StudySeconds==0,"use model tie decision shared with the HUD");
  var day=new DateTimeOffset(2026,11,12,0,0,0,TimeSpan.FromHours(9)).ToUnixTimeMilliseconds();
  Check(StudyTime.Overlap(day-1000,day+3000,day,day+86400000)==3000,"midnight split");
  Console.WriteLine("STUDY_CORE_PASS "+n);
 }
}
