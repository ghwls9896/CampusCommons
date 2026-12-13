import {roomReward} from '../_shared/room_reward.ts';
import {environmentConfiguration, supabaseDependencies} from '../_shared/supabase.ts';
const db = supabaseDependencies(environmentConfiguration());
Deno.serve(roomReward(Deno.env.get('ROOM_REWARD_TOKEN') ?? '', db.rpc));
