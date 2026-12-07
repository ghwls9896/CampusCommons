\set ON_ERROR_STOP on
BEGIN;
INSERT INTO auth.users(id,email_confirmed_at) VALUES
 ('cc950000-0000-4000-8000-000000000001',now()),
 ('cc950000-0000-4000-8000-000000000002',now()),
 ('cc950000-0000-4000-8000-000000000003',NULL);
UPDATE public.player_progress SET coins=500,level=15,total_xp=4200
 WHERE user_id='cc950000-0000-4000-8000-000000000001';
SET LOCAL ROLE authenticated;
SELECT set_config('request.jwt.claim.sub','cc950000-0000-4000-8000-000000000001',true);
DO $$
DECLARE snapshot jsonb; item text; expected_bit integer:=1;
BEGIN
 ASSERT public.shop_read()->>'shop_fx_mask'='0';
 ASSERT public.shop_read()->>'legacy_shop_fx_pending'='false';
 BEGIN PERFORM public.shop_set_effect('fx:cyan_orbits',true); RAISE EXCEPTION 'accepted unpaid effect';
 EXCEPTION WHEN insufficient_privilege THEN NULL; END;
 BEGIN PERFORM public.shop_set_effect('clothing:Top:Shirt',true); RAISE EXCEPTION 'accepted garment';
 EXCEPTION WHEN invalid_parameter_value THEN NULL; END;
 BEGIN PERFORM public.shop_set_effect('fx:absent',true); RAISE EXCEPTION 'accepted unknown effect';
 EXCEPTION WHEN invalid_parameter_value THEN NULL; END;
 BEGIN PERFORM public.shop_set_effect('fx:cyan_orbits',NULL); RAISE EXCEPTION 'accepted null intent';
 EXCEPTION WHEN invalid_parameter_value THEN NULL; END;
 FOREACH item IN ARRAY ARRAY['fx:cyan_orbits','fx:violet_stars','fx:golden_halo','fx:silver_sparks'] LOOP
  snapshot:=public.shop_buy(item);
  ASSERT (snapshot->>'shop_fx_mask')::int=expected_bit-1;
  snapshot:=public.shop_set_effect(item,true);
  ASSERT (snapshot->>'shop_fx_mask')::int=2*expected_bit-1;
  ASSERT public.shop_set_effect(item,true)=snapshot;
  expected_bit:=2*expected_bit;
 END LOOP;
 ASSERT snapshot->>'equipment_version'='4' AND snapshot->>'coins'='100';
 ASSERT public.shop_set_effect('fx:violet_stars',false)->>'shop_fx_mask'='13';
 ASSERT public.shop_set_effect('fx:violet_stars',false)->>'equipment_version'='5';
 BEGIN PERFORM public.equip_reward(5,true,4); RAISE EXCEPTION 'stale reward write accepted';
 EXCEPTION WHEN serialization_failure THEN NULL; END;
 snapshot:=public.equip_reward(5,true,5);
 ASSERT snapshot->>'shop_fx_mask'='13' AND snapshot->>'equipment_version'='6';
 ASSERT public.shop_read()->>'equipped_mask'=snapshot->>'equipped_mask';
 ASSERT public.shop_import_effects(ARRAY['fx:violet_stars'])->>'shop_fx_mask'='13';
END $$;

-- Recreate a pre-upgrade buyer's pending import using only two paid effects.
RESET ROLE;
INSERT INTO private.shop_purchases(user_id,item_id,price_paid) VALUES
 ('cc950000-0000-4000-8000-000000000002','fx:cyan_orbits',100),
 ('cc950000-0000-4000-8000-000000000002','fx:golden_halo',100);
UPDATE public.player_progress SET legacy_shop_fx_pending=true
 WHERE user_id='cc950000-0000-4000-8000-000000000002';
SET LOCAL ROLE authenticated;
SELECT set_config('request.jwt.claim.sub','cc950000-0000-4000-8000-000000000002',true);
DO $$
DECLARE saved jsonb;
BEGIN
 ASSERT public.shop_read()->>'shop_fx_mask'='0';
 saved:=public.shop_import_effects(ARRAY['fx:cyan_orbits','fx:golden_halo','fx:violet_stars','bad']);
 ASSERT saved->>'shop_fx_mask'='5' AND saved->>'equipment_version'='1'
  AND saved->>'legacy_shop_fx_pending'='false' AND saved->>'coins'='0';
 ASSERT saved=public.shop_import_effects(ARRAY['fx:cyan_orbits']);
 BEGIN PERFORM public.shop_set_effect('fx:silver_sparks',true); RAISE EXCEPTION 'used another account purchase';
 EXCEPTION WHEN insufficient_privilege THEN NULL; END;
END $$;
SELECT set_config('request.jwt.claim.sub','cc950000-0000-4000-8000-000000000003',true);
DO $$ BEGIN
 BEGIN PERFORM public.shop_set_effect('fx:cyan_orbits',true); RAISE EXCEPTION 'unconfirmed equip';
 EXCEPTION WHEN insufficient_privilege THEN NULL; END;
 BEGIN PERFORM public.shop_import_effects(ARRAY[]::text[]); RAISE EXCEPTION 'unconfirmed import';
 EXCEPTION WHEN insufficient_privilege THEN NULL; END;
END $$;
SET LOCAL ROLE anon;
DO $$ BEGIN
 ASSERT NOT has_function_privilege(current_user,'public.shop_set_effect(text,boolean)','EXECUTE')
  AND NOT has_function_privilege(current_user,'public.shop_import_effects(text[])','EXECUTE');
END $$;
ROLLBACK;
\echo SHOP_EFFECTS_PASS
