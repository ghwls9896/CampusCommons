using System;
using System.Linq;
using CampusCommons.Webcam;
class StudyTests {
 static int n;static void Check(bool v,string m){n++;if(!v)throw new Exception(m);}
 static double[] P(int i){var p=new double[5];p[i]=1;return p;}
 static void Main(){
  var s=new StudyTracker();for(int i=0;i<=10;i++)s.Observe(i,P(0));Check(Math.Abs(s.StudySeconds-10)<.001,"study backcredits first three seconds");
  s.Observe(11,P(1));s.Observe(12,P(0));s.Observe(13,P(0));Check(s.StudySeconds>=12,"single-frame error recovers held time");
  for(int i=14;i<=20;i++)s.Observe(i,P(i%2==0?1:2));Check(s.StudySeconds<18,"mixed nonstudy cannot keep study timer running");
  var before=s.StudySeconds;s.Observe(60,P(0));Check(s.StudySeconds==before,"gap must not become study");for(int i=61;i<=64;i++)s.Observe(i,P(0));Check(s.StudySeconds<=before+4.001,"only post-gap evidence accrues");
  s.Break();before=s.StudySeconds;s.Observe(100,P(0));s.Observe(101,P(0));s.Break();Check(s.StudySeconds==before,"unconfirmed restart excluded");
  foreach(int activity in new[]{1,3,4}){
   s=new StudyTracker();
   for(int i=0;i<=10;i++)s.Observe(i*.5,P(0));
   var label=new[]{"studying","phone","other","away","drowsy"}[activity];
   var scores=P(activity);scores[activity]=.65;scores[0]=.35;
   s.Observe(5.5,scores);Check(s.Label=="studying","one frame must not switch to "+label);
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
  Check(s.Label==null,"alternating confident frames must not fast-confirm");
  s.Observe(1.5,new double[]{.2,.55,.1,.1,.05});s.Observe(2,P(1));
  Check(s.Label!="phone","weak frame must interrupt fast confirmation");
  s.Break();s.Observe(3,P(1));Check(s.Label==null,"manual break resets consecutive evidence");
  s.Observe(7,P(1));Check(s.Label=="phone" && s.StudySeconds==0,"slow inference can show activity without crediting a capture gap");
  s.Observe(30,P(1));Check(s.Label==null,"unrelated frames across a long interruption cannot confirm activity");
  s=new StudyTracker();for(int i=0;i<=10;i++)s.Observe(i*.5,P(0));
  s.Observe(5.5,P(4));s.Observe(6,P(0));s.Observe(6.5,P(0));
  Check(s.Label=="studying" && Math.Abs(s.StudySeconds-6.5)<.001,"blink must not interrupt study");
  s=new StudyTracker();for(int i=0;i<=10;i++)s.Observe(i,P(0));
  for(int i=11;i<=20;i++)s.Observe(i,new double[]{.4,.2,.2,.1,.1});
  Check(s.StudySeconds<13,"largest individual study score must not count when combined nonstudy wins");
  var day=new DateTimeOffset(2026,11,12,0,0,0,TimeSpan.FromHours(9)).ToUnixTimeMilliseconds();
  Check(StudyTime.Overlap(day-1000,day+3000,day,day+86400000)==3000,"midnight split");
  Console.WriteLine("STUDY_CORE_PASS "+n);
 }
}
