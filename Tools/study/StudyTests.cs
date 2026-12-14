using System;
using System.Linq;
using CampusCommons.Webcam;
class StudyTests {
 static int n;static void Check(bool v,string m){n++;if(!v)throw new Exception(m);}
 static double[] P(int i){var p=new double[5];p[i]=1;return p;}
 static void Main(){
  var s=new StudyTracker();
  foreach(double strength in new[]{1.0,.7}) {
   s=new StudyTracker();
   var scores=new[]{strength,0,1-strength,0,0};
   double saved=0;
   for(int i=0;i<=8;i++){
    s.Observe(i*.25,scores);
    s.DrainIntervals(iv=>{if(iv.State=="studying")saved+=iv.End-iv.Start;});
    Check(s.Label=="studying" && s.StudySeconds==i*.25 && saved==s.StudySeconds,"book and publish every observed fraction from the first study decision");
   }
   s.Observe(2.25,P(2),true);
   s.Observe(2.50,P(0),true);
   s.Observe(2.75,P(0),true);
   Check(s.StudySeconds==2.25,"resume immediately without crediting other activity");
   s.Observe(2.75,P(0));s.Break();s.Observe(9,P(0));
   Check(s.StudySeconds==2.25,"no duplicate, interrupted or unobserved credit");
  }
  s=new StudyTracker();for(int i=0;i<=10;i++)s.Observe(i,P(0));Check(Math.Abs(s.StudySeconds-10)<.001,"continuous observation");
  s.Observe(11,P(1));s.Observe(12,P(0));s.Observe(13,P(0));Check(s.StudySeconds>=12,"single-frame error recovers held time");
  for(int i=14;i<=20;i++)s.Observe(i,P(i%2==0?1:2));Check(s.StudySeconds<18,"mixed nonstudy cannot keep study timer running");
  var before=s.StudySeconds;s.Observe(60,P(0));Check(s.StudySeconds==before,"gap must not become study");for(int i=61;i<=64;i++)s.Observe(i,P(0));Check(s.StudySeconds<=before+4.001,"only post-gap evidence accrues");
  s.Break();before=s.StudySeconds;s.Observe(100,P(0));s.Observe(101,P(0));s.Break();Check(s.StudySeconds==before+1,"first confirmed second survives stop");
  foreach(int activity in new[]{1,3,4}) {
   s=new StudyTracker();for(int i=0;i<5;i++)s.Observe(i,P(0));s.Observe(5,P(activity));
   string expected=activity==1?"phone":activity==3?"away":"drowsy";
   if(activity==4 || activity==1) {
    Check(s.Label!=expected,"one frame cannot confirm sleep or phone use");
    s.Observe(6,P(activity));
   }
   Check(s.Label==expected,"confirmed camera activity appears promptly");
   s.Observe(7,P(0));Check(s.Label!=expected,"return to the desk clears the activity immediately");
   s=new StudyTracker();var moderate=new[]{.15,.1,.15,.1,.1};moderate[activity]+=.4;
   s.Observe(0,moderate);Check(s.Label!=expected,"ambiguous first observation waits");
   s.Observe(1,moderate);s.Observe(2,moderate);
   Check(activity==1?s.Label!=expected:s.Label==expected,"ambiguous phone scores must stay unconfirmed");
  }
  s=new StudyTracker();for(int i=0;i<=10;i++)s.Observe(i,P(0));for(int i=11;i<=23;i++)s.Observe(i,P(4));
  Check(s.StudySeconds<15 && s.Label=="drowsy","sleep does not prolong study time");
  before=s.StudySeconds;s.Observe(22,P(0));Check(s.StudySeconds==before,"out of order ignored");
  s=new StudyTracker();for(int i=0;i<=10;i++)s.Observe(i,P(0));
  for(int i=11;i<=20;i++)s.Observe(i,new double[]{.4,.2,.2,.1,.1});
  Check(s.StudySeconds<13,"largest individual study score must not count when combined nonstudy wins");
  s=new StudyTracker();s.Observe(0,P(0));s.Observe(1,P(0));
  Check(s.Label=="studying" && s.StudySeconds==1,"first visible second is already booked");
  s.Observe(2,P(2));s.Observe(3,P(2));Check(s.Label=="other","show new external activity on second clear frame");
  s=new StudyTracker();s.Observe(0,P(0),true);
  Check(s.Label=="studying" && s.StudySeconds==0,"camera with matching screen displays before credit");
  s.Observe(1,P(2),true);Check(s.Label=="other","switch immediately on corroborated screen");
  s=new StudyTracker();for(int i=0;i<=5;i++)s.Observe(i,P(0));
  before=s.StudySeconds;s.WindowChanged();s.Break();
  s.Observe(12,P(0),false,12.5);
  Check(s.WaitingForWindowDecision && s.StudySeconds==before,"window wait survives an inconclusive frame");
  s.Observe(13,P(0),false,14.5);
  Check(!s.WaitingForWindowDecision && s.Label=="studying" && s.StudySeconds==before,"hold through first result delivery");
  for(int i=15;i<=18;i++)s.Observe(i,P(0));
  Check(Math.Abs(s.StudySeconds-before-3.5)<.001,"do not backfill the window analysis or its confirmation");
  s.WindowChanged();s.Observe(19,P(2),true,20);
  Check(s.Label=="other" && Math.Abs(s.StudySeconds-before-3.5)<.001,"switch directly to a nonstudy result without credit");
  s=new StudyTracker();
  double t=0;
  foreach(int action in new[]{0,2,3,0}){
   s.Observe(t,P(action));t+=.25;
   Check(s.Label==new[]{"studying","phone","other","away","drowsy"}[action],"strong new activity should display on its first frame");
  }
  s.Observe(t,P(4));Check(s.Label!="drowsy","single resting frame is insufficient");t+=.25;
  s.Observe(t,P(4));Check(s.Label=="drowsy" && s.StudySeconds==0,"two fresh frames confirm sleep without study credit");
  s.WindowChanged();s.Observe(10,P(1));s.WindowChanged();s.Observe(10.3,P(1));
  Check(s.Label!="phone" && s.WaitingForWindowDecision,"do not pair phone observations across windows");
  s.Observe(10.6,P(1));Check(s.Label=="phone","two fresh handset frames should still work");
  s.Observe(10.9,P(2),true);Check(s.Label=="other","switch away from phone immediately");
  foreach(int action in new[]{1,3}){
   s=new StudyTracker();
   for(int i=0;i<=20;i++)s.Observe(i*.25,P(0),true);
   before=s.StudySeconds;
   s.Observe(5.25,P(action),cameraConfirmed:true);
   Check(s.Label==(action==1?"phone":"away"),"confirmed camera activity appears on its first result");
   s.Observe(5.50,P(action),cameraConfirmed:true);
   Check(s.StudySeconds==before,"do not accrue through a confirmed phone or empty seat");
   s.Observe(5.75,P(2),true);
   Check(s.Label=="other","return from confirmed activity clears immediately");
  }
  var day=new DateTimeOffset(2026,11,12,0,0,0,TimeSpan.FromHours(9)).ToUnixTimeMilliseconds();
  Check(StudyTime.Overlap(day-1000,day+3000,day,day+86400000)==3000,"midnight split");
  Console.WriteLine("STUDY_CORE_PASS "+n);
 }
}
