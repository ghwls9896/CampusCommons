-- Disposable PostgreSQL with all migrations installed. Every test user and event rolls back.
\set ON_ERROR_STOP on
BEGIN;
INSERT INTO auth.users(id,email_confirmed_at) VALUES
 ('1ee00000-0000-4000-8000-000000000001',now()),('1ee00000-0000-4000-8000-000000000002',now());
SET LOCAL ROLE service_role;
DO $$
DECLARE u uuid:='1ee00000-0000-4000-8000-000000000001'; sid uuid:=gen_random_uuid();
 baseline bigint; part jsonb; r jsonb; boundary int; lvl int:=1;
BEGIN
 FOREACH boundary IN ARRAY private.xp_thresholds() LOOP
  ASSERT private.level_for_xp(boundary)=lvl;
  IF lvl>1 THEN ASSERT private.level_for_xp(boundary-1)=lvl-1; END IF;
  lvl:=lvl+1;
 END LOOP;
 SELECT started_ms INTO baseline FROM private.progression_launch;
 part:=jsonb_build_array(jsonb_build_object('sequence',0,'start_ms',baseline-1000,'end_ms',baseline+16000,'state','studying'));
 PERFORM public.study_sync(u,sid,baseline-1000,part,baseline+16000);
 PERFORM public.study_sync(u,sid,baseline-1000,part,baseline+16000);
 sid:=gen_random_uuid();
 part:=jsonb_build_array(jsonb_build_object('sequence',0,'start_ms',baseline+18000,'end_ms',baseline+32000,'state','studying'),
 jsonb_build_object('sequence',1,'start_ms',baseline+32000,'end_ms',baseline+63000,'state','phone'));
 PERFORM public.study_sync(u,sid,baseline+18000,part,0);
 ASSERT (public.account_read(u)->>'total_xp')::int=1;
 r:=public.game_reward(u,'quiz','match1',61,'5',true); ASSERT r->>'awarded_xp'='8';
 r:=public.game_reward(u,'quiz','match1',61,'5',true); ASSERT r->>'already_awarded'='true' AND r->>'total_xp'='9';
 ASSERT public.game_reward(u,'liar','vote1',1,'',false)->>'awarded_xp'='3';
 ASSERT public.game_reward(u,'liar','vote2',1,'',true)->>'awarded_xp'='8';
 ASSERT public.game_reward(u,'escape','easy1',5,'easy',true)->>'awarded_xp'='15';
 ASSERT public.game_reward(u,'escape','normal1',7,'medium',true)->>'awarded_xp'='23';
 ASSERT public.game_reward(u,'escape','hard1',4,'hard',false)->>'awarded_xp'='12';
 ASSERT public.game_reward(u,'escape','bright1',10,'bright',false)->>'awarded_xp'='20';
 ASSERT public.game_reward(u,'escape','dark1',10,'dark',false)->>'awarded_xp'='30';
 ASSERT public.game_reward(u,'escape','dark2',0,'hard',true)->>'awarded_xp'='0';
 BEGIN PERFORM public.game_reward(u,'quiz','invalid',101,'1',true); RAISE EXCEPTION 'unbounded score'; EXCEPTION WHEN invalid_parameter_value THEN NULL; END;
 -- A confirmed duel updates level, balance and receipt together, including on retry.
 UPDATE public.player_progress SET total_xp=100,level=2,coins=10 WHERE user_id=u;
 FOR i IN 1..2 LOOP
  r:=public.game_reward(u,'quiz','hud-round',61,'7',true);
  ASSERT r->>'awarded_xp'='8' AND r->>'awarded_coins'='6';
  ASSERT (r->>'already_awarded')::boolean=(i=2);
  r:=public.account_read(u);
  ASSERT r->>'level'='3' AND r->>'total_xp'='108' AND r->>'coins'='16';
 END LOOP;
 UPDATE public.player_progress SET total_xp=4195,level=14 WHERE user_id=u;
 ASSERT public.game_reward(u,'liar','last',1,'',true)->>'awarded_xp'='5';
 ASSERT public.game_reward(u,'liar','next',1,'',true)->>'awarded_xp'='0';
 ASSERT public.account_read(u)->>'level'='15';
END $$;
SET LOCAL ROLE authenticated;
SELECT set_config('request.jwt.claim.sub','1ee00000-0000-4000-8000-000000000001',true);
DO $$ BEGIN
 BEGIN PERFORM public.game_reward(auth.uid(),'quiz','bad',100,'15',true); RAISE EXCEPTION 'client credit'; EXCEPTION WHEN insufficient_privilege THEN NULL; END;
 BEGIN PERFORM public.equip_reward(11,true,0); RAISE EXCEPTION 'orphan emblem'; EXCEPTION WHEN invalid_parameter_value THEN NULL; END;
 ASSERT public.equip_reward(10,true,0)->>'equipped_mask'='32';
 ASSERT public.equip_reward(11,true,1)->>'equipped_mask'='96';
 BEGIN PERFORM public.equip_reward(5,true,1); RAISE EXCEPTION 'accepted stale'; EXCEPTION WHEN serialization_failure THEN NULL; END;
 ASSERT public.equip_reward(10,false,2)->>'equipped_mask'='0';
 ASSERT public.equip_reward(14,true,3)->>'equipped_mask'='512';
 ASSERT public.equip_reward(15,true,4)->>'equipped_mask'='1024';
 ASSERT public.equip_reward(15,true,5)->>'equipment_version'='5';
END $$;
SELECT set_config('request.jwt.claim.sub','1ee00000-0000-4000-8000-000000000002',true);
DO $$ BEGIN
 ASSERT (SELECT count(*) FROM public.player_progress)=1;
 ASSERT (SELECT total_xp=0 AND equipped_mask=0 FROM public.player_progress);
 BEGIN PERFORM public.equip_reward(5,true,0); RAISE EXCEPTION 'locked item'; EXCEPTION WHEN invalid_parameter_value THEN NULL; END;
END $$;
ROLLBACK;
\echo GAME_PROGRESSION_PASS
