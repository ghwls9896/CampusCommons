-- Keep existing profiles, study history and event identities. Credit only post-launch study time.
CREATE FUNCTION private.xp_thresholds() RETURNS integer[]
LANGUAGE sql IMMUTABLE PARALLEL SAFE SET search_path='' AS $$
 SELECT ARRAY[0,45,105,190,300,450,650,900,1180,1500,1900,2350,2850,3450,4200]
$$;
CREATE OR REPLACE FUNCTION private.level_for_xp(xp bigint) RETURNS integer
LANGUAGE sql IMMUTABLE STRICT SET search_path='' AS $$
 SELECT count(*)::int FROM unnest(private.xp_thresholds()) AS t WHERE t <= xp
$$;
REVOKE ALL ON FUNCTION private.xp_thresholds() FROM PUBLIC,anon,authenticated;
GRANT EXECUTE ON FUNCTION private.xp_thresholds() TO service_role;

ALTER TABLE public.player_progress
 ADD COLUMN equipped_mask integer NOT NULL DEFAULT 0,
 ADD COLUMN equipment_version bigint NOT NULL DEFAULT 0 CHECK(equipment_version >= 0),
 ADD COLUMN study_remainder_ms integer NOT NULL DEFAULT 0 CHECK(study_remainder_ms BETWEEN 0 AND 29999);
UPDATE public.player_progress SET total_xp=least(4200,greatest(total_xp,(private.xp_thresholds())[level]));
UPDATE public.player_progress SET level=private.level_for_xp(total_xp);
ALTER TABLE public.player_progress ADD CONSTRAINT progress_xp_matches_level
 CHECK(total_xp BETWEEN 0 AND 4200 AND level=private.level_for_xp(total_xp)),
 ADD CONSTRAINT progress_equipment_valid CHECK (
 equipped_mask BETWEEN 0 AND ((1 << greatest(0,level-4))-1)
 AND ((equipped_mask & 64)=0 OR (equipped_mask & 32)<>0)
 AND (equipped_mask & 1536)<>1536);

CREATE OR REPLACE FUNCTION private.progress_json(p_user_id uuid) RETURNS jsonb
LANGUAGE sql STABLE SECURITY INVOKER SET search_path='' AS $$
 SELECT jsonb_build_object('user_id',p.user_id,'nickname',p.last_nickname,'level',g.level,
  'total_xp',g.total_xp,'next_level_total_xp',(private.xp_thresholds())[least(15,g.level+1)],
  'equipped_mask',g.equipped_mask,'equipment_version',g.equipment_version)
 FROM public.profiles p JOIN public.player_progress g USING(user_id) WHERE p.user_id=p_user_id
$$;

ALTER TABLE public.xp_events DROP CONSTRAINT xp_events_source_check,
 ADD CONSTRAINT xp_events_source_check CHECK(source IN ('quiz','liar','escape','study')),
 DROP CONSTRAINT xp_events_delta_check, ADD CONSTRAINT xp_events_delta_check CHECK(delta BETWEEN 0 AND 10000);

-- Only database/server callers reach this routine. Row lock covers receipt + saturation + level.
CREATE FUNCTION private.credit_xp(p_user uuid,p_source text,p_event text,p_points integer)
RETURNS jsonb LANGUAGE plpgsql SECURITY INVOKER SET search_path='' AS $$
DECLARE current_xp bigint; credited integer; receipt uuid := md5('v2:'||p_event)::uuid;
BEGIN
 SELECT total_xp INTO STRICT current_xp FROM public.player_progress WHERE user_id=p_user FOR UPDATE;
 SELECT delta INTO credited FROM public.xp_events WHERE user_id=p_user AND source=p_source AND source_event_id=receipt;
 IF FOUND THEN
  RETURN private.progress_json(p_user)||jsonb_build_object('awarded_xp',credited,'already_awarded',true);
 END IF;
 credited := least(4200-current_xp,p_points);
 INSERT INTO public.xp_events(user_id,source,source_event_id,delta,policy_version)
 VALUES(p_user,p_source,receipt,credited,2);
 IF credited>0 THEN
  UPDATE public.player_progress SET total_xp=current_xp+credited,level=private.level_for_xp(current_xp+credited),
   updated_at=now() WHERE user_id=p_user;
 END IF;
 RETURN private.progress_json(p_user)||jsonb_build_object('awarded_xp',credited,'already_awarded',false);
END $$;
REVOKE ALL ON FUNCTION private.credit_xp(uuid,text,text,integer) FROM PUBLIC,anon,authenticated;
GRANT EXECUTE ON FUNCTION private.credit_xp(uuid,text,text,integer) TO service_role;

CREATE FUNCTION public.game_reward(p_user_id uuid,p_source text,p_event_id text,p_units integer,p_mode text,p_success boolean)
RETURNS jsonb LANGUAGE plpgsql SECURITY INVOKER SET search_path='' AS $$
DECLARE points integer;
BEGIN
 IF p_event_id IS NULL OR length(p_event_id) NOT BETWEEN 1 AND 200 OR p_units IS NULL OR p_success IS NULL THEN
  RAISE invalid_parameter_value USING MESSAGE='invalid reward result';
 END IF;
 CASE
 WHEN p_source='quiz' AND p_mode ~ '^([1-9]|1[0-5])$' AND p_units BETWEEN 0 AND 100 THEN
  points := round(p_units * 0.12 * (1 + 0.01*(p_mode::int-1)));
 WHEN p_source='liar' AND p_mode='' AND p_units=1 THEN
  points := CASE WHEN p_success THEN 8 ELSE 3 END;
 WHEN p_source='escape' AND p_mode IN ('easy','medium','hard','bright','dark') AND p_units BETWEEN 0 AND
   (CASE p_mode WHEN 'easy' THEN 5 WHEN 'medium' THEN 7 WHEN 'hard' THEN 7 ELSE 10 END) THEN
  points := p_units * CASE WHEN p_mode IN ('hard','dark') THEN 3 ELSE 2 END;
  IF p_success AND p_units>0 THEN
   points := points + CASE p_mode WHEN 'easy' THEN 5 WHEN 'medium' THEN 9 WHEN 'hard' THEN 10 ELSE 0 END;
  END IF;
 ELSE RAISE invalid_parameter_value USING MESSAGE='unsupported reward result';
 END CASE;
 PERFORM private.ensure_account(p_user_id);
 RETURN private.credit_xp(p_user_id,p_source,p_event_id,points);
END $$;
REVOKE ALL ON FUNCTION public.game_reward(uuid,text,text,integer,text,boolean) FROM PUBLIC,anon,authenticated;
GRANT EXECUTE ON FUNCTION public.game_reward(uuid,text,text,integer,text,boolean) TO service_role;

CREATE TABLE private.progression_launch(singleton boolean PRIMARY KEY CHECK(singleton),started_ms bigint NOT NULL);
INSERT INTO private.progression_launch VALUES(true,floor(extract(epoch FROM clock_timestamp())*1000)::bigint);
REVOKE ALL ON private.progression_launch FROM PUBLIC,anon,authenticated;
GRANT SELECT ON private.progression_launch TO service_role;
CREATE FUNCTION private.credit_study_segment() RETURNS trigger
LANGUAGE plpgsql SECURITY INVOKER SET search_path='' AS $$
DECLARE duration_ms integer; carry integer; bank integer;
BEGIN
 SELECT greatest(0,NEW.end_ms-greatest(NEW.start_ms,started_ms))::integer INTO duration_ms FROM private.progression_launch;
 IF duration_ms=0 THEN RETURN NEW; END IF;
 SELECT study_remainder_ms INTO carry FROM public.player_progress WHERE user_id=NEW.user_id FOR UPDATE;
 bank := carry+duration_ms;
 UPDATE public.player_progress SET study_remainder_ms=bank%30000 WHERE user_id=NEW.user_id;
 IF bank>=30000 THEN
  PERFORM private.credit_xp(NEW.user_id,'study',NEW.session_id::text||':'||NEW.sequence,bank/30000);
 END IF;
 RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION private.credit_study_segment() FROM PUBLIC,anon,authenticated;
CREATE TRIGGER study_xp_on_new_segment AFTER INSERT ON public.study_segments
FOR EACH ROW WHEN (NEW.state='studying') EXECUTE FUNCTION private.credit_study_segment();

-- Only the signed-in confirmed subject can change one owned item. A stale client must refresh.
CREATE FUNCTION private.change_own_equipment(p_level integer,p_equipped boolean,p_version bigint) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path='' AS $$
DECLARE owner_id uuid := auth.uid(); progress public.player_progress; mask integer; slot integer;
BEGIN
 IF owner_id IS NULL OR NOT private.current_user_confirmed() THEN RAISE insufficient_privilege; END IF;
 SELECT * INTO STRICT progress FROM public.player_progress WHERE user_id=owner_id FOR UPDATE;
 IF p_level IS NULL OR p_equipped IS NULL OR p_level NOT BETWEEN 5 AND progress.level THEN
  RAISE invalid_parameter_value USING MESSAGE='reward is locked';
 END IF;
 IF p_version IS DISTINCT FROM progress.equipment_version THEN RAISE serialization_failure USING MESSAGE='equipment changed'; END IF;
 mask:=progress.equipped_mask;
 slot:=1 << (p_level-5);
 IF p_equipped THEN
  IF p_level=11 AND (mask & 32)=0 THEN RAISE invalid_parameter_value USING MESSAGE='equip cape first'; END IF;
  IF p_level=14 THEN mask:=mask & ~1024; ELSIF p_level=15 THEN mask:=mask & ~512; END IF;
  mask:=mask | slot;
 ELSE
  mask:=mask & ~slot;
  IF p_level=10 THEN mask:=mask & ~64; END IF;
 END IF;
 IF mask<>progress.equipped_mask THEN
  UPDATE public.player_progress SET equipped_mask=mask,equipment_version=equipment_version+1,updated_at=now()
   WHERE user_id=owner_id;
 END IF;
 RETURN private.progress_json(owner_id);
END $$;
CREATE FUNCTION public.equip_reward(p_level integer,p_equipped boolean,p_version bigint) RETURNS jsonb
LANGUAGE sql SECURITY INVOKER SET search_path='' AS $$
 SELECT private.change_own_equipment(p_level,p_equipped,p_version)
$$;
REVOKE ALL ON FUNCTION private.change_own_equipment(integer,boolean,bigint),public.equip_reward(integer,boolean,bigint)
 FROM PUBLIC,anon;
GRANT EXECUTE ON FUNCTION private.change_own_equipment(integer,boolean,bigint),public.equip_reward(integer,boolean,bigint)
 TO authenticated;
