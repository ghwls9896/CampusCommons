import {roomReward} from '../_shared/room_reward.ts';
const testToken = 'x'.repeat(40);
const data = {p_user_id:'user',p_source:'quiz',p_event_id:'match',p_units:55,p_mode:'5',p_success:true};
Deno.test('room result endpoint authorizes before parsing, narrows RPC, and returns only confirmed XP',async()=>{
  let calls=0;
  const handler=roomReward(testToken,async(name,body)=>{
    if(name!=='game_reward' || body.p_units!==55)throw Error('wrong call');
    calls++; return {awarded_xp:7,user_id:'private',equipped_mask:3};
  });
  const request=(token:string,body:unknown)=>new Request('https://example.test',{method:'POST',
    headers:{authorization:'Bearer '+token},body:JSON.stringify(body)});
  if((await handler(request('',data))).status!==401 || calls!==0)throw Error('anonymous');
  if((await handler(request(testToken,{...data,delta:500}))).status!==400)throw Error('extra key');
  const peek=await handler(new Request('https://example.test',{headers:{authorization:'Bearer '+testToken}}));
  if((await peek.json()).policy_version!==2 || calls!==0)throw Error('health read');
  const confirmed=await handler(request(testToken,data));
  if(JSON.stringify(await confirmed.json())!=='{"awarded_xp":7}' || Number(calls)!==1)throw Error('receipt');
});
