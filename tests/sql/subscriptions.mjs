// Real PostgreSQL/PGlite execution. Fixtures never call Meta or hosted Supabase.
import {PGlite} from '@electric-sql/pglite';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import path from 'node:path';
const root=path.resolve(process.argv.slice(2).find(x=>!x.startsWith('--'))||path.join(import.meta.dirname,'../..'));
const withOrders=process.argv.includes('--with-orders');
const withKeys=process.argv.includes('--with-keys')||withOrders;
const withAdmin=process.argv.includes('--with-admin')||withKeys;
const db=new PGlite(),results=[];let passed=0,failed=0;
const A='11111111-1111-1111-1111-111111111111',B='22222222-2222-2222-2222-222222222222';
const CA='aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',CB='bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
let nextId=1;const id=()=>`30000000-0000-0000-0000-${String(nextId++).padStart(12,'0')}`;
const q=async(sql,args=[]) => (await db.query(sql,args)).rows;
const check=(value,message='Assertion failed')=>{if(!value)throw new Error(message);};
async function test(name,fn){try{await fn();passed++;results.push({name,passed:true});console.log('PASS '+name);}
 catch(e){failed++;results.push({name,passed:false,error:e.message});console.log('FAIL '+name+': '+e.message);}}
async function denied(fn,code){try{await fn();}catch(e){if(code)check(e.message.includes(code),'Unexpected rejection: '+e.message);return;}
 throw new Error('An operation that should be denied succeeded');}
async function role(name,user=''){await db.exec('reset role;set role '+name);await q("select set_config('request.jwt.claim.role',$1,false),set_config('request.jwt.claim.sub',$2,false)",[name,user]);}
const raw=()=>db.exec('reset role');const service=()=>role('service_role');const owner=who=>role('authenticated',who);
async function rpc(name,args=[]){return (await q(`select public.${name}(${args.map((_,i)=>'$'+(i+1)).join(',')}) as value`,args))[0].value;}
const grant=(who,days=30,request=id(),plan='development',note='Test fixture')=>rpc('ncs_admin_grant_subscription',[who,request,days,plan,note]);
const suspend=(who,value,request=id(),note='Test suspension')=>rpc('ncs_admin_set_subscription_suspended',[who,request,value,note]);
await db.exec(`create role anon;create role authenticated;create role service_role bypassrls;
create schema auth;create table auth.users(id uuid primary key);
create function auth.uid() returns uuid language sql stable as $$select nullif(current_setting('request.jwt.claim.sub',true),'')::uuid$$;
create function auth.role() returns text language sql stable as $$select nullif(current_setting('request.jwt.claim.role',true),'')$$;
grant usage on schema auth to anon,authenticated,service_role;
grant execute on all functions in schema auth to anon,authenticated,service_role;
insert into auth.users values('${A}'),('${B}');`);
await db.exec(await readFile(path.join(root,'supabase/migrations/202610270001_initial.sql'),'utf8'));
// Existing customers and their saved messages precede the new migration.
await service();
for(const [connection,who,phone,app] of [[CA,A,'33333','12345'],[CB,B,'44444','67890']])
 await rpc('ncs_register_connection',[connection,who,'Fixture','11111',phone,'+10000','Fixture',app,'unknown','fixture-cipher','fixture-cipher','fixture-cipher']);
await raw();
for(const [connection,who] of [[CA,A],[CB,B]])
 await q("insert into public.ncs_conversations(owner_id,connection_id,remote_id,remote_name,last_received_at) values($1,$2,'90001','Fixture',clock_timestamp())",[who,connection]);
const chatA=(await q('select id from public.ncs_conversations where connection_id=$1',[CA]))[0].id;
const chatB=(await q('select id from public.ncs_conversations where connection_id=$1',[CB]))[0].id;
const migration=await readFile(path.join(root,'supabase/migrations/202610300002_subscriptions.sql'),'utf8');
await db.exec(migration);
if(withAdmin){
 await db.exec("alter table auth.users add column email text;alter table auth.users add column created_at timestamptz default now();");
 await db.exec(await readFile(path.join(root,'supabase/migrations/202610300003_platform_admin.sql'),'utf8'));
 if(withKeys)await db.exec(await readFile(path.join(root,'supabase/migrations/202610300004_activation_keys.sql'),'utf8'));
 if(withOrders)await db.exec(await readFile(path.join(root,'supabase/migrations/202610300005_manual_orders.sql'),'utf8'));
}
await test('Migration preserves existing connections and creates no automatic paid periods',async()=>{
 check((await q('select count(*)::int n from public.ncs_connections'))[0].n===2);
 check((await q('select count(*)::int n from public.ncs_subscriptions'))[0].n===0);
});
await test('Unactivated customer receives a server-timed read-only status',async()=>{
 await owner(A);const s=await rpc('ncs_my_subscription');check(s.status==='not_started'&&!s.can_send&&!s.can_connect&&s.expires_at===null&&s.server_time);
 check((await q('select * from public.ncs_connections'))[0].id===CA);
});
await test('Anonymous callers cannot read subscriptions or call the status RPC',async()=>{
 await role('anon');await denied(()=>q('select * from public.ncs_subscriptions'));
 await denied(()=>rpc('ncs_my_subscription'));await denied(()=>grant(A));
});
await test('Customer cannot grant time, suspend an owner, dispatch, read audit or call private helpers',async()=>{
 await owner(A);await denied(()=>grant(A));await denied(()=>suspend(A,false));await denied(()=>rpc('ncs_authorize_dispatch',[id()]));
 await denied(()=>q('select * from ncs_private.subscription_events'));
 await denied(()=>q('select ncs_private.subscription_snapshot($1)',[B]));
});
await test('Customer cannot create or alter its subscription through direct SQL',async()=>{
 await owner(A);await denied(()=>q("insert into public.ncs_subscriptions(owner_id,plan_code,expires_at) values($1,'free',now()+interval '100 years')",[A]));
 await denied(()=>q("update public.ncs_subscriptions set suspended=false"));
});
await test('Direct queue RPC requires a subscription even with a valid owned conversation',async()=>{
 await owner(A);await denied(()=>rpc('ncs_queue_text',[chatA,'fixture',id()]),'SUBSCRIPTION_REQUIRED');
});
await test('Service-side connection registration also requires a subscription',async()=>{
 await service();await denied(()=>rpc('ncs_register_connection',[CA,A,'Fixture','11111','33333','','','12345','unknown','x','y','z']),'SUBSCRIPTION_REQUIRED');
});
const firstRequest=id();let originalExpiry;
await test('Authorized grant activates an exact 30-day period with a durable audit event',async()=>{
 await service();const result=await grant(A,30,firstRequest);check(result.applied&&result.subscription.status==='active');
 originalExpiry=result.subscription.expires_at;
 const days=(Date.parse(originalExpiry)-Date.parse(result.subscription.server_time))/86400000;check(Math.abs(days-30)<0.001);
 await raw();check((await q('select count(*)::int n from ncs_private.subscription_events where request_id=$1',[firstRequest]))[0].n===1);
});
await test('Repeating the same grant UUID does not add a second period',async()=>{
 await service();const r=await grant(A,30,firstRequest);check(!r.applied&&r.subscription.expires_at===originalExpiry);
});
await test('A reused grant UUID with changed owner, days, plan or note is rejected',async()=>{
 await service();for(const args of [[B,firstRequest,30,'development','Test fixture'],[A,firstRequest,31,'development','Test fixture'],
  [A,firstRequest,30,'different','Test fixture'],[A,firstRequest,30,'development','Changed note']])
  await denied(()=>rpc('ncs_admin_grant_subscription',args),'IDEMPOTENCY_MISMATCH');
});
await test('Invalid owner, zero days, oversized periods and malformed inputs are rejected',async()=>{
 await service();await denied(()=>grant('99999999-9999-9999-9999-999999999999'),'CUSTOMER_NOT_FOUND');
 for(const days of [null,0,-1,3651])await denied(()=>grant(A,days),'SUBSCRIPTION_INPUT_INVALID');
 await denied(()=>grant(A,1,id(),'INVALID PLAN'),'SUBSCRIPTION_INPUT_INVALID');
 await denied(()=>grant(A,1,id(),'development',' '),'SUBSCRIPTION_INPUT_INVALID');
});
await test('A customer sees only its own period; B cannot target A through a status parameter',async()=>{
 await owner(A);check((await q('select owner_id from public.ncs_subscriptions')).every(x=>x.owner_id===A));
 await owner(B);check((await q('select * from public.ncs_subscriptions')).length===0);
 check((await rpc('ncs_my_subscription')).status==='not_started');
 await denied(()=>rpc('ncs_my_subscription',[A]));
});
await test('Renewing an active period extends from the existing expiry',async()=>{
 await service();const r=await grant(A,7);check(Math.abs((Date.parse(r.subscription.expires_at)-Date.parse(originalExpiry))/86400000-7)<0.00001);
});
await test('Reapplying the migration preserves existing periods and audit events',async()=>{
 await raw();const before=(await q('select expires_at from public.ncs_subscriptions where owner_id=$1',[A]))[0].expires_at;
 const events=(await q('select count(*)::int n from ncs_private.subscription_events'))[0].n;
 // Reapply the current upgrade after the older migration when exercising both.
 await db.exec(migration);
 if(withAdmin)await db.exec(await readFile(path.join(root,'supabase/migrations/202610300003_platform_admin.sql'),'utf8'));
 if(withKeys)await db.exec(await readFile(path.join(root,'supabase/migrations/202610300004_activation_keys.sql'),'utf8'));
 if(withOrders)await db.exec(await readFile(path.join(root,'supabase/migrations/202610300005_manual_orders.sql'),'utf8'));
 check(String((await q('select expires_at from public.ncs_subscriptions where owner_id=$1',[A]))[0].expires_at)===String(before));
 check((await q('select count(*)::int n from ncs_private.subscription_events'))[0].n===events);
});
let queued;
await test('An active customer queues a message and gets the same result on duplicate submission',async()=>{
 await owner(A);const request=id();queued=await rpc('ncs_queue_text',[chatA,'permitted',request]);
 check((await rpc('ncs_queue_text',[chatA,'permitted',request])).message_id===queued.message_id);
});
await test('Dispatch checks entitlement again when the period expires after queueing',async()=>{
 await raw();await q("update public.ncs_subscriptions set expires_at=clock_timestamp()-interval '1 second' where owner_id=$1",[A]);
 await service();check((await rpc('ncs_claim_send')).length===0);
 await raw();const m=(await q('select state,error_code from public.ncs_messages where id=$1',[queued.message_id]))[0];
 check(m.state==='failed'&&m.error_code==='SUBSCRIPTION_EXPIRED');
});
await test('Expired status is read-only and expired customers retain their own history',async()=>{
 await owner(A);const s=await rpc('ncs_my_subscription');check(s.status==='expired'&&!s.can_connect&&!s.can_send);
 check((await q('select * from public.ncs_messages where id=$1',[queued.message_id])).length===1);
 await denied(()=>rpc('ncs_queue_text',[chatA,'expired',id()]),'SUBSCRIPTION_EXPIRED');
});
await test('An idempotent request can still resolve a previously queued result after expiry',async()=>{
 await raw();const m=(await q('select * from public.ncs_messages where id=$1',[queued.message_id]))[0];
 await owner(A);check((await rpc('ncs_queue_text',[chatA,m.content,m.client_request_id])).message_id===queued.message_id);
});
await test('Renewing an expired period starts from server time',async()=>{
 await service();const r=await grant(A,2);const days=(Date.parse(r.subscription.expires_at)-Date.parse(r.subscription.server_time))/86400000;
 check(r.subscription.status==='active'&&Math.abs(days-2)<0.001);
});
let suspendedExpiry;const suspensionRequest=id();
await test('Administrative suspension blocks sending and connection even before expiry',async()=>{
 await service();const r=await suspend(A,true,suspensionRequest);suspendedExpiry=r.subscription.expires_at;
 check(r.subscription.status==='suspended'&&!r.subscription.can_send);
 await owner(A);await denied(()=>rpc('ncs_queue_text',[chatA,'blocked',id()]),'SUBSCRIPTION_SUSPENDED');
 await service();await denied(()=>rpc('ncs_register_connection',[CA,A,'Fixture','11111','33333','','','12345','unknown','x','y','z']),'SUBSCRIPTION_SUSPENDED');
});
await test('Renewal cannot remove a suspension',async()=>{
 await service();await denied(()=>grant(A,30),'SUBSCRIPTION_SUSPENDED');
});
await test('Suspension replay is idempotent and conflicting reuse is rejected',async()=>{
 await service();check(!(await suspend(A,true,suspensionRequest)).applied);
 await denied(()=>suspend(A,false,suspensionRequest),'IDEMPOTENCY_MISMATCH');
});
await test('Explicit resume preserves the original expiry',async()=>{
 await service();const r=await suspend(A,false);check(r.subscription.status==='active'&&r.subscription.expires_at===suspendedExpiry);
});
let dispatching;
await test('Active jobs are claimed once and pass the last dispatch check',async()=>{
 await owner(A);dispatching=await rpc('ncs_queue_text',[chatA,'dispatch fixture',id()]);
 await service();check((await rpc('ncs_claim_send'))[0].message_id===dispatching.message_id);
 check((await rpc('ncs_claim_send')).length===0);check(await rpc('ncs_authorize_dispatch',[dispatching.message_id]));
});
await test('Suspension after claim but before external send fails the last dispatch check',async()=>{
 await service();await suspend(A,true);check(!await rpc('ncs_authorize_dispatch',[dispatching.message_id]));
 await raw();const m=(await q('select state,error_code from public.ncs_messages where id=$1',[dispatching.message_id]))[0];
 check(m.state==='failed'&&m.error_code==='SUBSCRIPTION_SUSPENDED');
});
await test('Resuming does not automatically resend messages rejected by entitlement checks',async()=>{
 await service();await suspend(A,false);check((await rpc('ncs_claim_send')).length===0);
 check(!await rpc('ncs_authorize_dispatch',[dispatching.message_id]));
});
await test('An active B cannot queue a reply in A conversation by guessing its ID',async()=>{
 await service();await grant(B,1);await owner(B);await denied(()=>rpc('ncs_queue_text',[chatA,'intrusion',id()]),'CONNECTION_UNAVAILABLE');
});
await test('A suspension cannot affect B subscription or B dispatch',async()=>{
 await service();await suspend(A,true);await owner(B);check((await rpc('ncs_my_subscription')).status==='active');
 const pending=await rpc('ncs_queue_text',[chatB,'B independent',id()]);
 await service();check((await rpc('ncs_claim_send'))[0].message_id===pending.message_id);check(await rpc('ncs_authorize_dispatch',[pending.message_id]));
 await rpc('ncs_complete_send',[pending.message_id,'accepted','fixture-platform-id',null]);
});
await test('A suspended customer can still disconnect its account and keep history',async()=>{
 await owner(A);check(await rpc('ncs_disconnect',[CA]));check((await q('select * from public.ncs_messages')).length>=1);
});
await test('The last dispatch check also enforces the 24-hour messaging window',async()=>{
 await owner(B);const pending=await rpc('ncs_queue_text',[chatB,'window fixture',id()]);
 await service();check((await rpc('ncs_claim_send'))[0].message_id===pending.message_id);
 await raw();await q("update public.ncs_conversations set last_received_at=clock_timestamp()-interval '25 hours' where id=$1",[chatB]);
 await service();check(!await rpc('ncs_authorize_dispatch',[pending.message_id]));
 await raw();check((await q('select error_code from public.ncs_messages where id=$1',[pending.message_id]))[0].error_code==='TEMPLATE_REQUIRED');
});
await test('Missing service-role claims fail closed for administration and dispatch',async()=>{
 await service();await q("select set_config('request.jwt.claim.role','',false)");await denied(()=>grant(A),'NOT_ALLOWED');
 await denied(()=>rpc('ncs_authorize_dispatch',[id()]),'NOT_ALLOWED');
});
await mkdir(path.join(root,'validation/subscriptions-20261030'),{recursive:true});
await writeFile(path.join(root,'validation/subscriptions-20261030',withOrders?'sql-subscriptions-with-orders.json':withKeys?'sql-subscriptions-with-keys.json':withAdmin?'sql-subscriptions-with-admin.json':'sql-subscriptions.json'),JSON.stringify({passed,failed,withAdmin,
 scope:'Real PostgreSQL/PGlite, one session, fixture auth; no hosted Supabase, concurrent sessions, real messages or Windows UI',results},null,2));
console.log(`TOTAL ${passed} passed; ${failed} failed`);await db.close();if(failed)process.exitCode=1;
