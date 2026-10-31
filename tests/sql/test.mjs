import {PGlite} from '@electric-sql/pglite';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import path from 'node:path';
const root=path.resolve(process.argv.slice(2).find(x=>!x.startsWith('--'))||path.join(import.meta.dirname,'../..'));
const withOrders=process.argv.includes('--with-orders');
const withKeys=process.argv.includes('--with-keys')||withOrders;
const withAdmin=process.argv.includes('--with-admin')||withKeys;
const withSubscriptions=process.argv.includes('--with-subscriptions')||withAdmin;
const db=new PGlite();const results=[];let passed=0,failed=0;
function check(ok,message='Assertion failed'){if(!ok)throw new Error(message);}
async function test(name,fn){try{await fn();passed++;results.push({name,passed:true});console.log('PASS '+name);}catch(e){failed++;results.push({name,passed:false,error:e.message});console.log('FAIL '+name+': '+e.message);}}
async function denied(fn){try{await fn();}catch{return;}throw new Error('Unauthorized operation succeeded');}
async function q(sql,params=[]){return (await db.query(sql,params)).rows;}
const A='11111111-1111-1111-1111-111111111111',B='22222222-2222-2222-2222-222222222222';
const CA='aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',CB='bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
await db.exec(`create role anon;create role authenticated;create role service_role bypassrls;
create schema auth;create table auth.users(id uuid primary key);
create function auth.uid() returns uuid language sql stable as $$select nullif(current_setting('request.jwt.claim.sub',true),'')::uuid$$;
create function auth.role() returns text language sql stable as $$select nullif(current_setting('request.jwt.claim.role',true),'')$$;
grant usage on schema auth to anon,authenticated,service_role;grant execute on all functions in schema auth to anon,authenticated,service_role;
insert into auth.users values('${A}'),('${B}');`);
await db.exec(await readFile(path.join(root,'supabase/migrations/202610270001_initial.sql'),'utf8'));
if(withSubscriptions){
 await db.exec(await readFile(path.join(root,'supabase/migrations/202610300002_subscriptions.sql'),'utf8'));
 await role('service_role');
 await rpc('ncs_admin_grant_subscription',[A,'50000000-0000-0000-0000-000000000001',30,'fixture','Regression fixture']);
 await rpc('ncs_admin_grant_subscription',[B,'50000000-0000-0000-0000-000000000002',30,'fixture','Regression fixture']);
}
if(withAdmin){
 await raw();await db.exec("alter table auth.users add column email text;alter table auth.users add column created_at timestamptz default now();");
 await db.exec(await readFile(path.join(root,'supabase/migrations/202610300003_platform_admin.sql'),'utf8'));
 if(withKeys)await db.exec(await readFile(path.join(root,'supabase/migrations/202610300004_activation_keys.sql'),'utf8'));
 if(withOrders)await db.exec(await readFile(path.join(root,'supabase/migrations/202610300005_manual_orders.sql'),'utf8'));
}
async function role(role,user=''){await db.exec('reset role;set role '+role);await q("select set_config('request.jwt.claim.role',$1,false),set_config('request.jwt.claim.sub',$2,false)",[role,user]);}
async function admin(){await role('service_role');}
async function owner(id){await role('authenticated',id);}
async function raw(){await db.exec('reset role');}
async function rpc(name,args=[]){const placeholders=args.map((_,i)=>'$'+(i+1)).join(',');return (await q(`select public.${name}(${placeholders}) as value`,args))[0].value;}
async function connect(id,ownerId,phone,app){return rpc('ncs_register_connection',[id,ownerId,'Test','11111',phone,'+100000','Test',app,'unknown','encrypted-token-test','encrypted-app-test','encrypted-verify-test']);}
await admin();await connect(CA,A,'33333','12345');await connect(CB,B,'44444','67890');
let eventIndex=0;
async function inbound(app,messages=[],statuses=[]){await admin();await rpc('ncs_save_webhook',[app,'event-'+(++eventIndex),{}]);let jobs=await rpc('ncs_claim_webhook');check(jobs.length===1);return rpc('ncs_apply_webhook',[jobs[0].id,messages,statuses]);}
const now=()=>new Date().toISOString();
function message(phone,id,remote='90001',time=now()){return {waba_id:'11111',phone_number_id:phone,platform_id:id,remote_id:remote,remote_name:'Customer',kind:'text',content:'hello '+id,occurred_at:time};}
await test('Each owner can read only their own connections',async()=>{await owner(A);let rows=await q('select * from public.ncs_connections');check(rows.length===1&&rows[0].id===CA);await owner(B);rows=await q('select * from public.ncs_connections');check(rows.length===1&&rows[0].id===CB);});
await test('Customers cannot read encrypted credentials or write channel rows directly',async()=>{await owner(A);await denied(()=>q('select * from ncs_private.credentials'));await denied(()=>q("update public.ncs_connections set owner_id=$1 where id=$2",[B,CA]));});
await test('Anonymous callers cannot read customer data or run worker RPCs',async()=>{await role('anon');await denied(()=>q('select * from public.ncs_connections'));await denied(()=>rpc('ncs_claim_send'));});
await test('Customers cannot obtain app secrets using service RPC',async()=>{await owner(A);await denied(()=>rpc('ncs_get_app_secrets',['12345']));await denied(()=>rpc('ncs_register_connection',[CA,A,'Name','11111','33333','','','12345','unknown','x','y','z']));});
await test('A customer-controlled Meta App cannot become the signing authority for another customer',async()=>{await admin();await denied(()=>connect('cccccccc-cccc-cccc-cccc-cccccccccccc',B,'55555','12345'));await raw();check((await q("select owner_id from ncs_private.apps where app_id='12345'"))[0].owner_id===A);});
await test('An absent service-role claim fails closed',async()=>{await admin();await q("select set_config('request.jwt.claim.role','',false)");await denied(()=>rpc('ncs_claim_send'));});
await test('Webhook signatures are scoped to their registered App when routing',async()=>{await inbound('67890',[message('33333','wrong-app')]);await raw();check((await q("select count(*)::int n from public.ncs_messages where platform_id='wrong-app'"))[0].n===0);});
await test('Inbound processing creates history and a visible preview',async()=>{await inbound('12345',[message('33333','incoming-a')]);await owner(A);const c=(await q('select * from public.ncs_conversations'))[0];check(c.last_preview==='hello incoming-a');check(c.last_received_at!==null);const m=await q('select * from public.ncs_messages');check(m.length===1&&m[0].content==='hello incoming-a');});
await test('A replay with a different receipt hash cannot duplicate a message or extend its window',async()=>{await raw();const first=(await q('select last_received_at from public.ncs_conversations where connection_id=$1',[CA]))[0].last_received_at;await inbound('12345',[message('33333','incoming-a','90001',new Date(Date.now()+3600000).toISOString())]);await raw();const row=(await q('select last_received_at from public.ncs_conversations where connection_id=$1',[CA]))[0];check(String(row.last_received_at)===String(first));check((await q('select count(*)::int n from public.ncs_messages where connection_id=$1',[CA]))[0].n===1);});
await test('Identical raw receipt hashes can be stored independently for different Meta Apps',async()=>{await admin();await rpc('ncs_save_webhook',['12345','same-body',{}]);await rpc('ncs_save_webhook',['67890','same-body',{}]);await raw();check((await q("select count(*)::int n from ncs_private.webhooks where body_hash='same-body'"))[0].n===2);await q("update ncs_private.webhooks set state='done' where body_hash='same-body'");});
await inbound('67890',[message('44444','incoming-b')]);
await raw();const chatA=(await q('select id from public.ncs_conversations where connection_id=$1',[CA]))[0].id;
const chatB=(await q('select id from public.ncs_conversations where connection_id=$1',[CB]))[0].id;
await test('Knowing another customer conversation ID does not grant history or send access',async()=>{await owner(B);check((await q('select * from public.ncs_messages where conversation_id=$1',[chatA])).length===0);await denied(()=>rpc('ncs_queue_text',[chatA,'intrusion','10000000-0000-0000-0000-000000000001']));});
const req1='10000000-0000-0000-0000-000000000002';let receipt;
await test('Repeating an accepted queue request returns the same message without duplication',async()=>{await owner(A);receipt=await rpc('ncs_queue_text',[chatA,'reply',req1]);const again=await rpc('ncs_queue_text',[chatA,'reply',req1]);check(receipt.message_id===again.message_id);check((await q('select * from public.ncs_messages where direction=\'out\'')).length===1);});
await test('Reusing an idempotency key with different content is rejected',async()=>{await owner(A);await denied(()=>rpc('ncs_queue_text',[chatA,'different',req1]));});
await test('Outbox claims persist sending before an external request; the same message is not claimed twice',async()=>{await admin();const claimed=await rpc('ncs_claim_send');check(claimed.length===1&&claimed[0].message_id===receipt.message_id);check((await rpc('ncs_claim_send')).length===0);await raw();check((await q('select state from public.ncs_messages where id=$1',[receipt.message_id]))[0].state==='sending');});
await test('A crash during sending becomes uncertain and is never automatically resent',async()=>{await raw();await q("update public.ncs_messages set sending_started_at=now()-interval '3 minutes' where id=$1",[receipt.message_id]);await admin();const owners=await rpc('ncs_recover_sends');check(owners.includes(A));check((await rpc('ncs_claim_send')).length===0);await raw();check((await q('select state from public.ncs_messages where id=$1',[receipt.message_id]))[0].state==='uncertain');});
let second;
await test('Delivery status arriving before the send response is reconciled after the message ID is saved',async()=>{await owner(A);second=await rpc('ncs_queue_text',[chatA,'second','10000000-0000-0000-0000-000000000003']);await admin();const c=await rpc('ncs_claim_send');check(c[0].message_id===second.message_id);await inbound('12345',[],[{waba_id:'11111',phone_number_id:'33333',platform_id:'wamid.sent-test',state:'delivered',occurred_at:now()}]);await admin();await rpc('ncs_complete_send',[second.message_id,'accepted','wamid.sent-test',null]);await raw();check((await q('select state from public.ncs_messages where id=$1',[second.message_id]))[0].state==='delivered');});
await test('An older sent event and a later failure cannot downgrade delivery/read evidence',async()=>{await inbound('12345',[],[{waba_id:'11111',phone_number_id:'33333',platform_id:'wamid.sent-test',state:'sent',occurred_at:new Date(Date.now()-10000).toISOString()},{waba_id:'11111',phone_number_id:'33333',platform_id:'wamid.sent-test',state:'read',occurred_at:now()},{waba_id:'11111',phone_number_id:'33333',platform_id:'wamid.sent-test',state:'failed',occurred_at:now()}]);await raw();check((await q('select state from public.ncs_messages where id=$1',[second.message_id]))[0].state==='read');});
await test('Failure and sent timestamps resolve correctly before any delivery evidence',async()=>{await raw();check((await q("select public.ncs_merge_state('failed',now(),'sent',now()-interval '1 minute') as s"))[0].s==='failed');check((await q("select public.ncs_merge_state('sent',now(),'failed',now()-interval '1 minute') as s"))[0].s==='sent');});
await test('The server rejects new free-form replies after the 24-hour window',async()=>{await raw();await q("update public.ncs_conversations set last_received_at=now()-interval '25 hours' where id=$1",[chatA]);await owner(A);await denied(()=>rpc('ncs_queue_text',[chatA,'late','10000000-0000-0000-0000-000000000004']));});
await test('The dispatch worker rechecks the window instead of sending a previously queued reply late',async()=>{await owner(B);const pending=await rpc('ncs_queue_text',[chatB,'queued earlier','20000000-0000-0000-0000-000000000001']);await raw();await q("update public.ncs_conversations set last_received_at=now()-interval '25 hours' where id=$1",[chatB]);await admin();check((await rpc('ncs_claim_send')).length===0);await raw();const m=(await q('select state,error_code from public.ncs_messages where id=$1',[pending.message_id]))[0];check(m.state==='failed'&&m.error_code==='TEMPLATE_REQUIRED');});
await test('Disconnecting a customer account does not disconnect another customer or delete saved history',async()=>{await owner(A);await rpc('ncs_disconnect',[CA]);check((await q('select * from public.ncs_messages')).length>=3);await owner(B);check((await q('select enabled from public.ncs_connections'))[0].enabled===true);});
await test('Poison webhook jobs stop retrying after the attempt threshold',async()=>{await admin();await rpc('ncs_save_webhook',['12345','poison',{}]);await raw();await q("update ncs_private.webhooks set state='processing',attempts=5,lease_until=now()-interval '1 minute' where body_hash='poison'");await admin();check((await rpc('ncs_claim_webhook')).length===0);await raw();check((await q("select state from ncs_private.webhooks where body_hash='poison'"))[0].state==='failed');});
await mkdir(path.join(root,'validation'),{recursive:true});await writeFile(path.join(root,'validation',withOrders?'sql-tests-with-orders.json':withKeys?'sql-tests-with-keys.json':withAdmin?'sql-tests-with-admin.json':withSubscriptions?'sql-tests-with-subscriptions.json':'sql-tests.json'),JSON.stringify({passed,failed,withSubscriptions,withAdmin,engine:'PGlite 0.3.14 / real PostgreSQL WASM, single session; Supabase auth helpers supplied by test fixture',limitations:'Not live hosted Supabase, multi-worker stress or 5000-user load verification',results},null,2));
console.log(`TOTAL ${passed} passed; ${failed} failed`);await db.close();if(failed)process.exitCode=1;
