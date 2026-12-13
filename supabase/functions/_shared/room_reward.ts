import {readBody, type Dependencies} from './handler.ts';

// Only the game gateway holds this independent random token. User JWTs belong to the player APIs.
async function authorized(header: string | null, secret: string) {
  if (secret.length < 32 || header === null || header.length > 512) return false;
  const bytes = new TextEncoder();
  const [expected, received] = await Promise.all([secret, header.slice(7)].map(
    value => crypto.subtle.digest('SHA-256', bytes.encode(value))));
  const left = new Uint8Array(expected), right = new Uint8Array(received);
  let difference = 0;
  for (let i = 0; i < left.length; i++) difference |= left[i] ^ right[i];
  return header.startsWith('Bearer ') && difference === 0;
}

export function roomReward(secret: string, rpc: Dependencies['rpc']) {
  const reply = (payload: unknown, status: number) =>
    Response.json(payload, {status, headers:{'Cache-Control':'no-store'}});
  return async (request: Request) => {
    if (request.method !== 'POST' && request.method !== 'GET') return reply({error:'method_not_allowed'},405);
    if (!await authorized(request.headers.get('authorization'),secret)) return reply({error:'unauthorized'},401);
    if (request.method === 'GET') return reply({policy_version:2},200);
    let result: Record<string,unknown>;
    try { result = await readBody(request); } catch { return reply({error:'invalid_request'},400); }
    const fields = ['p_user_id','p_source','p_event_id','p_units','p_mode','p_success'];
    if (Object.keys(result).length !== fields.length || fields.some(key=>!Object.hasOwn(result,key)))
      return reply({error:'invalid_fields'},400);
    try {
      const receipt = await rpc('game_reward',result) as {awarded_xp:number};
      return reply({awarded_xp:receipt.awarded_xp},200);
    } catch (error) {
      const code = (error as {code?:string})?.code;
      if (code === '42501') return reply({error:'account_unavailable'},403);
      if (code?.startsWith('22')) return reply({error:'invalid_result'},400);
      return reply({error:'database_unavailable'},503);
    }
  };
}
