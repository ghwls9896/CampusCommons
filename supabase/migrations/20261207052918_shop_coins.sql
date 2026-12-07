-- Preserve all existing receipts. Their zero coin delta prevents retroactive credit on retry.
ALTER TABLE public.xp_events
 ADD COLUMN coin_delta integer NOT NULL DEFAULT 0 CHECK (coin_delta >= 0);
ALTER TABLE public.player_progress
 ADD COLUMN coins bigint NOT NULL DEFAULT 0 CHECK (coins >= 0),
 ADD COLUMN coin_study_remainder_ms integer NOT NULL DEFAULT 0
 CHECK (coin_study_remainder_ms BETWEEN 0 AND 59999);
ALTER TABLE private.progression_launch ADD COLUMN coin_started_ms bigint;
UPDATE private.progression_launch SET coin_started_ms=floor(extract(epoch FROM clock_timestamp())*1000)::bigint;
ALTER TABLE private.progression_launch ALTER COLUMN coin_started_ms SET NOT NULL;

CREATE OR REPLACE FUNCTION private.progress_json(p_user_id uuid) RETURNS jsonb
LANGUAGE sql STABLE SECURITY INVOKER SET search_path='' AS $$
 SELECT jsonb_build_object('user_id',p.user_id,'nickname',p.last_nickname,'level',g.level,
  'total_xp',g.total_xp,'next_level_total_xp',(private.xp_thresholds())[least(15,g.level+1)],
  'equipped_mask',g.equipped_mask,'equipment_version',g.equipment_version,'coins',g.coins)
 FROM public.profiles p JOIN public.player_progress g USING(user_id) WHERE p.user_id=p_user_id
$$;

CREATE FUNCTION private.credit_reward(p_user uuid,p_source text,p_event text,p_points integer,p_coins integer)
RETURNS jsonb LANGUAGE plpgsql SECURITY INVOKER SET search_path='' AS $$
DECLARE
 current_xp bigint;
 credited_xp integer;
 credited_coins integer;
 receipt uuid := md5('v2:'||p_event)::uuid;
 replay boolean;
BEGIN
 SELECT total_xp INTO STRICT current_xp FROM public.player_progress WHERE user_id=p_user FOR UPDATE;
 SELECT delta,coin_delta INTO credited_xp,credited_coins FROM public.xp_events
 WHERE user_id=p_user AND source=p_source AND source_event_id=receipt;
 replay := FOUND;
 IF NOT replay THEN
  credited_xp := least(4200-current_xp,p_points);
  credited_coins := p_coins;
  INSERT INTO public.xp_events(user_id,source,source_event_id,delta,coin_delta,policy_version)
  VALUES(p_user,p_source,receipt,credited_xp,credited_coins,3);
  IF credited_xp>0 OR credited_coins>0 THEN
   UPDATE public.player_progress SET total_xp=current_xp+credited_xp,
    level=private.level_for_xp(current_xp+credited_xp),coins=coins+credited_coins,updated_at=now()
   WHERE user_id=p_user;
  END IF;
 END IF;
 RETURN private.progress_json(p_user)||jsonb_build_object(
  'awarded_xp',credited_xp,'awarded_coins',credited_coins,'already_awarded',replay);
END $$;
REVOKE ALL ON FUNCTION private.credit_reward(uuid,text,text,integer,integer) FROM PUBLIC,anon,authenticated;
GRANT EXECUTE ON FUNCTION private.credit_reward(uuid,text,text,integer,integer) TO service_role;

CREATE OR REPLACE FUNCTION private.credit_xp(p_user uuid,p_source text,p_event text,p_points integer)
RETURNS jsonb LANGUAGE sql SECURITY INVOKER SET search_path='' AS $$
 SELECT private.credit_reward(p_user,p_source,p_event,p_points,0)
$$;

CREATE OR REPLACE FUNCTION public.game_reward(p_user_id uuid,p_source text,p_event_id text,p_units integer,p_mode text,p_success boolean)
RETURNS jsonb LANGUAGE plpgsql SECURITY INVOKER SET search_path='' AS $$
DECLARE points integer; coins integer;
BEGIN
 IF p_event_id IS NULL OR length(p_event_id) NOT BETWEEN 1 AND 200 OR p_units IS NULL OR p_success IS NULL THEN
  RAISE invalid_parameter_value USING MESSAGE='invalid reward result';
 END IF;
 CASE
 WHEN p_source='quiz' AND p_mode ~ '^([1-9]|1[0-5])$' AND p_units BETWEEN 0 AND 100 THEN
  points := round(p_units * 0.12 * (1 + 0.01*(p_mode::int-1)));
  coins := round(p_units / 10.0);
 WHEN p_source='liar' AND p_mode='' AND p_units=1 THEN
  points := CASE WHEN p_success THEN 8 ELSE 3 END;
  coins := CASE WHEN p_success THEN 5 ELSE 2 END;
 WHEN p_source='escape' AND p_mode IN ('easy','medium','hard','bright','dark') AND p_units BETWEEN 0 AND
   (CASE p_mode WHEN 'easy' THEN 5 WHEN 'medium' THEN 7 WHEN 'hard' THEN 7 ELSE 10 END) THEN
  points := p_units * CASE WHEN p_mode IN ('hard','dark') THEN 3 ELSE 2 END;
  coins := p_units * CASE WHEN p_mode IN ('easy','bright') THEN 1 ELSE 2 END;
  IF p_success AND p_units>0 THEN
   points := points + CASE p_mode WHEN 'easy' THEN 5 WHEN 'medium' THEN 9 WHEN 'hard' THEN 10 ELSE 0 END;
   coins := coins + CASE p_mode WHEN 'easy' THEN 3 WHEN 'medium' THEN 4 WHEN 'hard' THEN 6 ELSE 0 END;
  END IF;
 ELSE RAISE invalid_parameter_value USING MESSAGE='unsupported reward result';
 END CASE;
 PERFORM private.ensure_account(p_user_id);
 RETURN private.credit_reward(p_user_id,p_source,p_event_id,points,coins);
END $$;

-- Only a new confirmed studying segment reaches this existing AFTER INSERT trigger.
CREATE OR REPLACE FUNCTION private.credit_study_segment() RETURNS trigger
LANGUAGE plpgsql SECURITY INVOKER SET search_path='' AS $$
DECLARE xp_ms integer; coin_ms integer; xp_bank integer; coin_bank integer;
BEGIN
 SELECT greatest(0,NEW.end_ms-greatest(NEW.start_ms,started_ms)),
        greatest(0,NEW.end_ms-greatest(NEW.start_ms,coin_started_ms))
 INTO STRICT xp_ms,coin_ms FROM private.progression_launch;
 IF xp_ms=0 AND coin_ms=0 THEN RETURN NEW; END IF;
 SELECT study_remainder_ms+xp_ms,coin_study_remainder_ms+coin_ms INTO STRICT xp_bank,coin_bank
 FROM public.player_progress WHERE user_id=NEW.user_id FOR UPDATE;
 UPDATE public.player_progress SET study_remainder_ms=xp_bank%30000,coin_study_remainder_ms=coin_bank%60000
 WHERE user_id=NEW.user_id;
 IF xp_bank>=30000 OR coin_bank>=60000 THEN
  PERFORM private.credit_reward(NEW.user_id,'study',NEW.session_id::text||':'||NEW.sequence,xp_bank/30000,coin_bank/60000);
 END IF;
 RETURN NEW;
END $$;

CREATE FUNCTION public.my_round_coins(p_source text,p_event text) RETURNS jsonb
LANGUAGE plpgsql STABLE SECURITY INVOKER SET search_path='' AS $$
DECLARE owner_id uuid := auth.uid(); awarded integer;
BEGIN
 IF owner_id IS NULL OR NOT private.current_user_confirmed() THEN RAISE insufficient_privilege; END IF;
 IF p_source IS NULL OR p_source NOT IN ('quiz','escape','liar') OR p_event IS NULL OR length(p_event) NOT BETWEEN 1 AND 200 THEN
  RAISE invalid_parameter_value USING MESSAGE='invalid round';
 END IF;
 SELECT coin_delta INTO awarded FROM public.xp_events
 WHERE user_id=owner_id AND source=p_source AND source_event_id=md5('v2:'||p_event)::uuid;
 RETURN jsonb_build_object('user_id',owner_id,'coins_awarded',coalesce(awarded,0));
END $$;

CREATE TABLE private.shop_products (
 id text PRIMARY KEY,
 price integer NOT NULL CHECK (price>0)
);
INSERT INTO private.shop_products (id,price) VALUES
 ('clothing:Top:Blouse',30),
 ('clothing:Top:Dress Sleeveless',60),
 ('clothing:Top:Shirt',45),
 ('clothing:Bottom:Long Skirt',40),
 ('clothing:Bottom:Tracksuit Pants',40),
 ('clothing:Hat:Baseball cap',40),
 ('clothing:Hat:Beanie',40),
 ('clothing:Glasses:Classic Round Glasses Clear',50),
 ('clothing:Glasses:Classic Round Glasses Tinted',50),
 ('clothing:Glasses:Classic Square Glasses Clear',50),
 ('clothing:Glasses:Classic Square Glasses Tinted',50),
 ('clothing:Shoes:Flats',40),
 ('clothing:Shoes:Suit Shoes',40),
 ('fx:cyan_orbits',100),
 ('fx:violet_stars',100),
 ('fx:golden_halo',100),
 ('fx:silver_sparks',100);
CREATE TABLE private.shop_purchases (
 user_id uuid NOT NULL REFERENCES auth.users(id) ON DELETE CASCADE,
 item_id text NOT NULL REFERENCES private.shop_products(id),
 price_paid integer NOT NULL CHECK (price_paid>0),
 purchased_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(user_id,item_id)
);
ALTER TABLE private.shop_products ENABLE ROW LEVEL SECURITY;
ALTER TABLE private.shop_purchases ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON private.shop_products,private.shop_purchases FROM PUBLIC,anon,authenticated,service_role;
GRANT SELECT ON private.shop_products,private.shop_purchases TO authenticated;
CREATE POLICY shop_products_read ON private.shop_products FOR SELECT TO authenticated
 USING ((SELECT private.current_user_confirmed()));
CREATE POLICY shop_purchases_read ON private.shop_purchases FOR SELECT TO authenticated
 USING (user_id=(SELECT auth.uid()) AND (SELECT private.current_user_confirmed()));

CREATE FUNCTION public.shop_read() RETURNS jsonb
LANGUAGE plpgsql STABLE SECURITY INVOKER SET search_path='' AS $$
DECLARE owner_id uuid := auth.uid(); snapshot jsonb;
BEGIN
 IF owner_id IS NULL OR NOT private.current_user_confirmed() THEN RAISE insufficient_privilege; END IF;
 SELECT jsonb_build_object('user_id',owner_id,'coins',g.coins,
  'owned',coalesce((SELECT jsonb_agg(p.item_id ORDER BY p.item_id)
                    FROM private.shop_purchases p WHERE p.user_id=owner_id),'[]'::jsonb),
  'products',(SELECT jsonb_agg(to_jsonb(c) ORDER BY c.id) FROM private.shop_products c))
 INTO STRICT snapshot FROM public.player_progress g WHERE g.user_id=owner_id;
 RETURN snapshot;
END $$;

CREATE FUNCTION private.buy_own_shop_item(p_item_id text) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path='' AS $$
DECLARE owner_id uuid := auth.uid(); balance bigint; item_price integer;
BEGIN
 IF owner_id IS NULL OR NOT private.current_user_confirmed() THEN RAISE insufficient_privilege; END IF;
 SELECT coins INTO STRICT balance FROM public.player_progress WHERE user_id=owner_id FOR UPDATE;
 SELECT price INTO item_price FROM private.shop_products WHERE id=p_item_id;
 IF NOT FOUND THEN RAISE invalid_parameter_value USING MESSAGE='unknown_shop_item'; END IF;
 IF EXISTS(SELECT 1 FROM private.shop_purchases WHERE user_id=owner_id AND item_id=p_item_id) THEN
  RETURN public.shop_read();
 END IF;
 IF balance<item_price THEN RAISE EXCEPTION 'insufficient_coins' USING ERRCODE='P0001'; END IF;
 INSERT INTO private.shop_purchases(user_id,item_id,price_paid) VALUES(owner_id,p_item_id,item_price);
 UPDATE public.player_progress SET coins=coins-item_price,updated_at=now() WHERE user_id=owner_id;
 RETURN public.shop_read();
END $$;
CREATE FUNCTION public.shop_buy(p_item_id text) RETURNS jsonb
LANGUAGE sql SECURITY INVOKER SET search_path='' AS $$
 SELECT private.buy_own_shop_item(p_item_id)
$$;
REVOKE ALL ON FUNCTION public.my_round_coins(text,text),public.shop_read(),public.shop_buy(text),private.buy_own_shop_item(text)
 FROM PUBLIC,anon,service_role;
GRANT EXECUTE ON FUNCTION public.my_round_coins(text,text),public.shop_read(),public.shop_buy(text),private.buy_own_shop_item(text)
 TO authenticated;
