-- Paid effects share the account equipment revision with level rewards.
ALTER TABLE public.player_progress
 ADD COLUMN shop_fx_mask integer NOT NULL DEFAULT 0 CHECK (shop_fx_mask BETWEEN 0 AND 15),
 ADD COLUMN legacy_shop_fx_pending boolean NOT NULL DEFAULT false;
ALTER TABLE private.shop_products
 ADD COLUMN effect_bit integer UNIQUE CHECK (effect_bit IN (1,2,4,8));
UPDATE private.shop_products AS product SET effect_bit=bits.bit
 FROM (VALUES ('fx:cyan_orbits',1),('fx:violet_stars',2),
              ('fx:golden_halo',4),('fx:silver_sparks',8)) AS bits(id,bit)
 WHERE product.id=bits.id;
UPDATE public.player_progress g SET legacy_shop_fx_pending=true
 WHERE EXISTS (SELECT 1 FROM private.shop_purchases p JOIN private.shop_products c ON c.id=p.item_id
               WHERE p.user_id=g.user_id AND c.effect_bit IS NOT NULL);

CREATE OR REPLACE FUNCTION private.progress_json(p_user_id uuid) RETURNS jsonb
LANGUAGE sql STABLE SECURITY INVOKER SET search_path='' AS $$
 SELECT jsonb_build_object('user_id',p.user_id,'nickname',p.last_nickname,'level',g.level,
  'total_xp',g.total_xp,'next_level_total_xp',(private.xp_thresholds())[least(15,g.level+1)],
  'equipped_mask',g.equipped_mask,'equipment_version',g.equipment_version,
  'coins',g.coins,'shop_fx_mask',g.shop_fx_mask)
 FROM public.profiles p JOIN public.player_progress g USING(user_id) WHERE p.user_id=p_user_id
$$;

CREATE OR REPLACE FUNCTION public.shop_read() RETURNS jsonb
LANGUAGE plpgsql STABLE SECURITY INVOKER SET search_path='' AS $$
DECLARE owner_id uuid := auth.uid(); snapshot jsonb;
BEGIN
 IF owner_id IS NULL OR NOT private.current_user_confirmed() THEN RAISE insufficient_privilege; END IF;
 SELECT jsonb_build_object('user_id',owner_id,'coins',g.coins,'shop_fx_mask',g.shop_fx_mask,
  'equipment_version',g.equipment_version,'equipped_mask',g.equipped_mask,
  'legacy_shop_fx_pending',g.legacy_shop_fx_pending,
  'owned',coalesce((SELECT jsonb_agg(p.item_id ORDER BY p.item_id)
                    FROM private.shop_purchases p WHERE p.user_id=owner_id),'[]'::jsonb),
  'products',(SELECT jsonb_agg(jsonb_build_object('id',c.id,'price',c.price) ORDER BY c.id) FROM private.shop_products c))
 INTO STRICT snapshot FROM public.player_progress g WHERE g.user_id=owner_id;
 RETURN snapshot;
END $$;

CREATE FUNCTION private.set_own_shop_effect(p_item_id text,p_equipped boolean) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path='' AS $$
DECLARE owner_id uuid := auth.uid(); current_mask integer; bit integer; new_mask integer;
BEGIN
 IF owner_id IS NULL OR NOT private.current_user_confirmed() THEN RAISE insufficient_privilege; END IF;
 SELECT shop_fx_mask INTO STRICT current_mask FROM public.player_progress WHERE user_id=owner_id FOR UPDATE;
 SELECT effect_bit INTO bit FROM private.shop_products WHERE id=p_item_id;
 IF bit IS NULL OR p_equipped IS NULL THEN RAISE invalid_parameter_value USING MESSAGE='invalid_shop_effect'; END IF;
 IF NOT EXISTS (SELECT 1 FROM private.shop_purchases WHERE user_id=owner_id AND item_id=p_item_id)
 THEN RAISE insufficient_privilege USING MESSAGE='shop_effect_not_owned'; END IF;
 new_mask := CASE WHEN p_equipped THEN current_mask | bit ELSE current_mask & ~bit END;
 UPDATE public.player_progress SET shop_fx_mask=new_mask,legacy_shop_fx_pending=false,
  equipment_version=equipment_version+(new_mask<>current_mask)::integer,updated_at=now()
 WHERE user_id=owner_id AND (new_mask<>current_mask OR legacy_shop_fx_pending);
 RETURN public.shop_read();
END $$;

-- Old clients stored selected effects on the device. Only a previously paying account
-- can import, and the database consumes its one import opportunity across all devices.
CREATE FUNCTION private.import_own_shop_effects(p_item_ids text[]) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path='' AS $$
DECLARE owner_id uuid := auth.uid(); pending boolean; imported_mask integer;
BEGIN
 IF owner_id IS NULL OR NOT private.current_user_confirmed() THEN RAISE insufficient_privilege; END IF;
 IF p_item_ids IS NULL OR cardinality(p_item_ids)>4 THEN RAISE invalid_parameter_value; END IF;
 SELECT legacy_shop_fx_pending INTO STRICT pending FROM public.player_progress WHERE user_id=owner_id FOR UPDATE;
 IF pending THEN
  SELECT coalesce(bit_or(c.effect_bit),0) INTO imported_mask
  FROM private.shop_purchases p JOIN private.shop_products c ON p.item_id=c.id
  WHERE p.user_id=owner_id AND p.item_id=ANY(p_item_ids);
  UPDATE public.player_progress SET legacy_shop_fx_pending=false,
   equipment_version=equipment_version+(shop_fx_mask<>imported_mask)::integer,
   shop_fx_mask=imported_mask,updated_at=now() WHERE user_id=owner_id;
 END IF;
 RETURN public.shop_read();
END $$;
CREATE FUNCTION public.shop_set_effect(p_item_id text,p_equipped boolean) RETURNS jsonb
LANGUAGE sql SECURITY INVOKER SET search_path='' AS $$
 SELECT private.set_own_shop_effect(p_item_id,p_equipped)
$$;
CREATE FUNCTION public.shop_import_effects(p_item_ids text[]) RETURNS jsonb
LANGUAGE sql SECURITY INVOKER SET search_path='' AS $$
 SELECT private.import_own_shop_effects(p_item_ids)
$$;
REVOKE ALL ON FUNCTION private.set_own_shop_effect(text,boolean),public.shop_set_effect(text,boolean),
 private.import_own_shop_effects(text[]),public.shop_import_effects(text[]) FROM PUBLIC,anon,service_role;
GRANT EXECUTE ON FUNCTION private.set_own_shop_effect(text,boolean),public.shop_set_effect(text,boolean),
 private.import_own_shop_effects(text[]),public.shop_import_effects(text[]) TO authenticated;
