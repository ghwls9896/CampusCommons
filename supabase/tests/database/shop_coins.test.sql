-- Disposable database with every migration applied.
\set ON_ERROR_STOP on
BEGIN;
INSERT INTO auth.users(id,email_confirmed_at) VALUES
 ('cc750000-0000-4000-8000-000000000001',now()),
 ('cc750000-0000-4000-8000-000000000002',now()),
 ('cc750000-0000-4000-8000-000000000003',NULL);

SET LOCAL ROLE service_role;
DO $$
DECLARE
 u uuid := 'cc750000-0000-4000-8000-000000000001';
 session uuid := gen_random_uuid();
 launch bigint;
 segments jsonb;
 r jsonb;
BEGIN
 ASSERT public.account_read(u)->>'coins'='0';
 UPDATE public.player_progress SET total_xp=4200,level=15 WHERE user_id=u;
 INSERT INTO public.xp_events(user_id,source,source_event_id,delta,policy_version)
 VALUES(u,'quiz',md5('v2:legacy')::uuid,9,2);
 r:=public.game_reward(u,'quiz','legacy',100,'15',true);
 ASSERT r->>'awarded_coins'='0' AND r->>'already_awarded'='true';
 FOREACH r IN ARRAY ARRAY[
  public.game_reward(u,'quiz','result',65,'5',true),
  public.game_reward(u,'quiz','result',100,'5',true)
 ] LOOP
  ASSERT r->>'awarded_xp'='0' AND r->>'awarded_coins'='7' AND r->>'coins'='7';
 END LOOP;
 ASSERT public.game_reward(u,'quiz','zero',4,'15',true)->>'awarded_coins'='0';
 ASSERT public.game_reward(u,'quiz','full',100,'1',true)->>'awarded_coins'='10';
 ASSERT public.game_reward(u,'liar','wrong',1,'',false)->>'awarded_coins'='2';
 ASSERT public.game_reward(u,'liar','right',1,'',true)->>'awarded_coins'='5';
 ASSERT public.game_reward(u,'escape','easy',5,'easy',true)->>'awarded_coins'='8';
 ASSERT public.game_reward(u,'escape','med',7,'medium',true)->>'awarded_coins'='18';
 ASSERT public.game_reward(u,'escape','hard',7,'hard',true)->>'awarded_coins'='20';
 ASSERT public.game_reward(u,'escape','partial',3,'hard',false)->>'awarded_coins'='6';
 ASSERT public.game_reward(u,'escape','no-progress',0,'hard',true)->>'awarded_coins'='0';
 ASSERT public.game_reward(u,'escape','bright',10,'bright',true)->>'awarded_coins'='10';
 ASSERT public.game_reward(u,'escape','dark',10,'dark',false)->>'awarded_coins'='20';
 ASSERT public.account_read(u)->>'coins'='106';
 BEGIN
  PERFORM public.game_reward(u,'escape','bad',11,'dark',true);
  RAISE EXCEPTION 'accepted more than ten dark-room units';
 EXCEPTION WHEN invalid_parameter_value THEN NULL; END;
 SELECT coin_started_ms INTO launch FROM private.progression_launch;
 segments:=jsonb_build_array(
  jsonb_build_object('sequence',0,'start_ms',launch-60000,'end_ms',launch-20000,'state','studying'),
  jsonb_build_object('sequence',1,'start_ms',launch-20000,'end_ms',launch+20000,'state','studying'),
  jsonb_build_object('sequence',2,'start_ms',launch+20000,'end_ms',launch+80000,'state','phone'));
 PERFORM public.study_sync(u,session,launch-60000,segments,launch+80000);
 PERFORM public.study_sync(u,session,launch-60000,segments,launch+80000);
 ASSERT public.account_read(u)->>'coins'='106';
 session:=gen_random_uuid();
 segments:=jsonb_build_array(jsonb_build_object(
  'sequence',0,'start_ms',launch+80000,'end_ms',launch+185001,'state','studying'));
 PERFORM public.study_sync(u,session,launch+80000,segments,0);
 PERFORM public.study_sync(u,session,launch+80000,segments,0);
 ASSERT public.account_read(u)->>'coins'='108';
 ASSERT (SELECT coin_study_remainder_ms=5001 FROM public.player_progress WHERE user_id=u);
 ASSERT (SELECT sum(coin_delta)=108 FROM public.xp_events WHERE user_id=u);
END $$;

SET LOCAL ROLE authenticated;
SELECT set_config('request.jwt.claim.sub','cc750000-0000-4000-8000-000000000001',true);
DO $$
DECLARE snapshot jsonb;
BEGIN
 snapshot:=public.shop_read();
 ASSERT jsonb_array_length(snapshot->'products')=17 AND snapshot->'owned'='[]'::jsonb;
 ASSERT snapshot->'products' @> '[{"id":"clothing:Top:Blouse","price":30},{"id":"fx:golden_halo","price":100}]';
 ASSERT public.my_round_coins('quiz','result')->>'coins_awarded'='7';
 ASSERT public.my_round_coins('quiz','legacy')->>'coins_awarded'='0';
 ASSERT public.my_round_coins('quiz','missing')->>'coins_awarded'='0';
 BEGIN PERFORM public.my_round_coins('study','missing'); RAISE EXCEPTION 'invalid source accepted';
 EXCEPTION WHEN invalid_parameter_value THEN NULL; END;
 snapshot:=public.shop_buy('fx:golden_halo');
 ASSERT snapshot->'owned'='["fx:golden_halo"]'::jsonb AND snapshot->>'coins'='8';
 ASSERT public.shop_buy('fx:golden_halo')=snapshot;
 BEGIN PERFORM public.shop_buy('clothing:Top:Blouse'); RAISE EXCEPTION 'insufficient funds accepted';
 EXCEPTION WHEN raise_exception THEN ASSERT SQLERRM='insufficient_coins'; END;
 BEGIN PERFORM public.shop_buy('starter:Top'); RAISE EXCEPTION 'unknown product accepted';
 EXCEPTION WHEN invalid_parameter_value THEN NULL; END;
 ASSERT public.shop_read()=snapshot;
 ASSERT NOT has_table_privilege(current_user,'private.shop_purchases','INSERT')
    AND NOT has_table_privilege(current_user,'private.shop_purchases','UPDATE')
    AND NOT has_table_privilege(current_user,'private.shop_purchases','DELETE');
 ASSERT NOT has_table_privilege(current_user,'private.shop_products','UPDATE')
    AND NOT has_table_privilege(current_user,'public.xp_events','INSERT')
    AND NOT has_table_privilege(current_user,'public.player_progress','UPDATE');
 ASSERT NOT has_function_privilege(current_user,'private.credit_reward(uuid,text,text,integer,integer)','EXECUTE');
END $$;

SELECT set_config('request.jwt.claim.sub','cc750000-0000-4000-8000-000000000002',true);
DO $$ BEGIN
 ASSERT public.shop_read()->'owned'='[]'::jsonb AND public.shop_read()->>'coins'='0';
 ASSERT public.my_round_coins('quiz','result')->>'coins_awarded'='0';
 ASSERT (SELECT count(*)=0 FROM private.shop_purchases);
END $$;
SELECT set_config('request.jwt.claim.sub','cc750000-0000-4000-8000-000000000003',true);
DO $$ BEGIN
 BEGIN PERFORM public.shop_read(); RAISE EXCEPTION 'unconfirmed read';
 EXCEPTION WHEN insufficient_privilege THEN NULL; END;
 BEGIN PERFORM public.shop_buy('fx:golden_halo'); RAISE EXCEPTION 'unconfirmed purchase';
 EXCEPTION WHEN insufficient_privilege THEN NULL; END;
END $$;
SET LOCAL ROLE anon;
DO $$ BEGIN
 ASSERT NOT has_function_privilege(current_user,'public.shop_read()','EXECUTE')
    AND NOT has_function_privilege(current_user,'public.shop_buy(text)','EXECUTE')
    AND NOT has_function_privilege(current_user,'public.my_round_coins(text,text)','EXECUTE');
END $$;

ROLLBACK;
\echo SHOP_COINS_PASS
