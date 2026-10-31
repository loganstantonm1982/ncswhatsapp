import {PGlite} from '@electric-sql/pglite';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import path from 'node:path';
const root=path.resolve(process.argv[2]||path.join(import.meta.dirname,'../..'));
const withOrders=process.argv.includes('--with-orders');
const withKeys=process.argv.includes('--with-keys')||withOrders;
const db=new PGlite(),results=[];let passed=0,failed=0,next=1;
const A='11111111-1111-1111-1111-111111111111',B='22222222-2222-2222-2222-222222222222',C='33333333-3333-3333-3333-333333333333';
const id=()=>`70000000-0000-0000-0000-${String(next++).padStart(12,'0')}`;
const q=async(sql,args=[]) => (await db.query(sql,args)).rows;
const check=(ok,message='Assertion failed')=>{if(!ok)throw Error(message);};
async function test(name,fn){try{await fn();passed++;results.push({name,passed:true});console.log('PASS '+name);}catch(e){failed++;results.push({name,passed:false,error:e.message});console.log('FAIL '+name+': '+e.message);}}
async function denied(fn,code){try{await fn();}catch(e){if(code)check(e.message.includes(code),'Unexpected rejection: '+e.message);return;}throw Error('An unauthorized operation succeeded');}
async function role(name,user=''){await db.exec('reset role;set role '+name);await q("select set_config('request.jwt.claim.role',$1,false),set_config('request.jwt.claim.sub',$2,false)",[name,user]);}
const raw=()=>db.exec('reset role'),owner=x=>role('authenticated',x),service=()=>role('service_role');
async function rpc(name,args=[]){return (await q(`select public.${name}(${args.map((_,i)=>'$'+(i+1)).join(',')}) as value`,args))[0].value;}
const change=(request,kind='grant',days=30,plan='development',suspended=null,note='Admin fixture',who=B,cancel=false)=>
 rpc('ncs_platform_change_subscription',[who,request,kind,days,plan,suspended,note,cancel]);
const suspension=(value,request=id())=>change(request,'set_suspended',null,null,value,'Admin suspension');
await db.exec(`create role anon;create role authenticated;create role service_role bypassrls;
create schema auth;create table auth.users(id uuid primary key,email text,created_at timestamptz default now(),raw_user_meta_data jsonb default '{}');
create function auth.uid() returns uuid language sql stable as $$select nullif(current_setting('request.jwt.claim.sub',true),'')::uuid$$;
create function auth.role() returns text language sql stable as $$select nullif(current_setting('request.jwt.claim.role',true),'')$$;
grant usage on schema auth to anon,authenticated,service_role;grant execute on all functions in schema auth to anon,authenticated,service_role;
insert into auth.users(id,email) values('${A}','admin@example.invalid'),('${B}','buyer_one@example.invalid'),('${C}','buyer-two@example.invalid');`);
for(const name of ['202610270001_initial.sql','202610300002_subscriptions.sql'])await db.exec(await readFile(path.join(root,'supabase/migrations/'+name),'utf8'));
await service();const legacy=await rpc('ncs_admin_grant_subscription',[B,id(),1,'legacy','Existing SQL fixture']);const legacyExpiry=legacy.subscription.expires_at;
await raw();const migration=await readFile(path.join(root,'supabase/migrations/202610300003_platform_admin.sql'),'utf8');await db.exec(migration);if(withKeys)await db.exec(await readFile(path.join(root,'supabase/migrations/202610300004_activation_keys.sql'),'utf8'));
 if(withOrders)await db.exec(await readFile(path.join(root,'supabase/migrations/202610300005_manual_orders.sql'),'utf8'));
await test('Migration preserves existing expiry and does not automatically make anyone an administrator',async()=>{
 check((await q('select count(*)::int n from ncs_private.platform_admins'))[0].n===0);
 await owner(B);check((await rpc('ncs_my_subscription')).expires_at===legacyExpiry);check(!(await rpc('ncs_platform_access')).is_admin);
});
await test('Editable user metadata cannot grant platform administration',async()=>{
 await raw();await q("update auth.users set raw_user_meta_data='{"+'"role":"PlatformAdmin","is_admin":true'+"}' where id=$1",[B]);
 await owner(B);check(!(await rpc('ncs_platform_access')).is_admin);await denied(()=>rpc('ncs_platform_customers'),'ADMIN_REQUIRED');
});
await test('Anonymous callers cannot access any platform RPC',async()=>{
 await role('anon');for(const [name,args] of [['ncs_platform_access',[]],['ncs_platform_customers',[]],['ncs_platform_customer',[A]],
 ['ncs_platform_customer_history',[A]],['ncs_platform_change_status',[id()]]])await denied(()=>rpc(name,args));
 await denied(()=>change(id()));
});
await raw();await q('insert into ncs_private.platform_admins(user_id) values($1)',[A]);
await test('A trusted database assignment enables A without giving B any administrative rights',async()=>{
 await owner(A);check((await rpc('ncs_platform_access')).is_admin);await owner(B);check(!(await rpc('ncs_platform_access')).is_admin);
});
await test('Customer B cannot call read, write, history, cancel or pending-status RPCs',async()=>{
 await owner(B);await denied(()=>rpc('ncs_platform_customer',[A]),'ADMIN_REQUIRED');await denied(()=>rpc('ncs_platform_customers'),'ADMIN_REQUIRED');
 await denied(()=>rpc('ncs_platform_customer_history',[A]),'ADMIN_REQUIRED');await denied(()=>rpc('ncs_platform_change_status',[id()]),'ADMIN_REQUIRED');
 await denied(()=>change(id()),'ADMIN_REQUIRED');await denied(()=>change(id(),'grant',30,'development',null,'Admin fixture',B,true),'ADMIN_REQUIRED');
});
await test('Both administrators and customers are denied direct private tables and business helpers',async()=>{
 for(const who of [A,B]){await owner(who);for(const table of ['platform_admins','admin_commands','subscription_events'])await denied(()=>q('select * from ncs_private.'+table));
 await denied(()=>q('select ncs_private.grant_subscription($1,$2,30,$3,$4,$5)',[B,id(),'development','fixture',who]));}
 await owner(A);await denied(()=>rpc('ncs_get_app_secrets',['12345']));await denied(()=>rpc('ncs_claim_send'));
});
await test('An administrator can use the console without a paid customer subscription',async()=>{
 await owner(A);check((await rpc('ncs_my_subscription')).status==='not_started');check((await rpc('ncs_platform_customers')).items.length===3);
});
await test('Customer pages use stable cursor pagination and contain only declared safe fields',async()=>{
 await owner(A);const first=await rpc('ncs_platform_customers',['',null,2]);check(first.items.length===2&&first.next_cursor===B);
 const second=await rpc('ncs_platform_customers',['',first.next_cursor,2]);check(second.items.length===1&&second.items[0].id===C&&second.next_cursor===null);
 check(Object.keys(first.items[0]).sort().join(',')==='created_at,email,id,subscription');
 check(!JSON.stringify(first).includes('raw_user_meta_data'));
});
await test('Search is case-insensitive literal email matching, including underscore and percent',async()=>{
 await owner(A);check((await rpc('ncs_platform_customers',['BUYER_ONE',null,50])).items[0].id===B);
 check((await rpc('ncs_platform_customers',['%',null,50])).items.length===0);
 check((await rpc('ncs_platform_customers',['_',null,50])).items.length===1);
});
await test('Invalid page bounds and missing customers are rejected explicitly',async()=>{
 await owner(A);await denied(()=>rpc('ncs_platform_customers',['',null,0]),'CUSTOMER_INPUT_INVALID');
 await denied(()=>rpc('ncs_platform_customers',['x'.repeat(201),null,50]),'CUSTOMER_INPUT_INVALID');
 await denied(()=>rpc('ncs_platform_customer',[id()]),'CUSTOMER_NOT_FOUND');
});
const grantRequest=id();let grantedExpiry;
await test('An administrator grants days to B and the audit actor is derived from the JWT',async()=>{
 await owner(A);const r=await change(grantRequest);check(r.succeeded&&r.applied&&r.subscription.status==='active');grantedExpiry=r.subscription.expires_at;
 check(Math.abs((Date.parse(grantedExpiry)-Date.parse(legacyExpiry))/86400000-30)<0.00001);
 await raw();check((await q('select actor_id from ncs_private.subscription_events where request_id=$1',[grantRequest]))[0].actor_id===A);
});
await test('Same-UUID retries do not extend time or duplicate audit records',async()=>{
 await owner(A);const r=await change(grantRequest);check(r.succeeded&&!r.applied&&r.subscription.expires_at===grantedExpiry);
 await raw();check((await q('select count(*)::int n from ncs_private.admin_commands where request_id=$1',[grantRequest]))[0].n===1);
 check((await q('select count(*)::int n from ncs_private.subscription_events where request_id=$1',[grantRequest]))[0].n===1);
});
await test('An idempotency UUID cannot be reused with a changed target or payload',async()=>{
 await owner(A);await denied(()=>change(grantRequest,'grant',31),'IDEMPOTENCY_MISMATCH');
 await denied(()=>change(grantRequest,'grant',30,'development',null,'Changed note'),'IDEMPOTENCY_MISMATCH');
 await denied(()=>change(grantRequest,'grant',30,'development',null,'Admin fixture',C),'IDEMPOTENCY_MISMATCH');
});
await test('Command lookup resolves own completed requests without another mutation',async()=>{
 await owner(A);const r=await rpc('ncs_platform_change_status',[grantRequest]);check(r.found&&r.customer_id===B&&r.result.succeeded&&!r.result.applied);
 check(!(await rpc('ncs_platform_change_status',[id()])).found);
});
await test('History contains legacy and operator actions with one row per request',async()=>{
 await owner(A);const history=await rpc('ncs_platform_customer_history',[B]);check(history.length===2);
 check(history.filter(x=>x.request_id===grantRequest).length===1&&history.find(x=>x.request_id===grantRequest).actor_email==='admin@example.invalid');
 check(history.some(x=>x.actor_id===null&&x.plan_code==='legacy'));
});
await test('Suspension has an audited actor and leaves the expiry unchanged',async()=>{
 await owner(A);const r=await suspension(true);check(r.succeeded&&r.subscription.status==='suspended'&&r.subscription.expires_at===grantedExpiry);
});
const rejectedRequest=id();
await test('A rejected renewal is recorded as a terminal decision while B is suspended',async()=>{
 await owner(A);const r=await change(rejectedRequest);check(!r.succeeded&&!r.applied&&r.code==='SUBSCRIPTION_SUSPENDED');
 check((await rpc('ncs_platform_change_status',[rejectedRequest])).found);
});
await test('Resume preserves time; retrying an old rejected renewal cannot later add days',async()=>{
 await owner(A);check((await suspension(false)).subscription.status==='active');
 const r=await change(rejectedRequest);check(!r.succeeded&&r.code==='SUBSCRIPTION_SUSPENDED');
 check((await rpc('ncs_platform_customer',[B])).subscription.expires_at===grantedExpiry);
});
const cancelledRequest=id();
await test('Cancelling an unresolved request records a durable cancellation before a late retry',async()=>{
 await owner(A);let r=await change(cancelledRequest,'grant',30,'development',null,'Admin fixture',B,true);
 check(!r.succeeded&&r.code==='ADMIN_CHANGE_CANCELLED');r=await change(cancelledRequest);check(!r.succeeded&&r.code==='ADMIN_CHANGE_CANCELLED');
 check((await rpc('ncs_platform_customer',[B])).subscription.expires_at===grantedExpiry);
});
await test('Cancel after a completed update returns the completed result instead of claiming rollback',async()=>{
 await owner(A);const r=await change(grantRequest,'grant',30,'development',null,'Admin fixture',B,true);check(r.succeeded&&!r.applied);
});
await test('Invalid grant and missing target produce durable rejected decisions',async()=>{
 await owner(A);let r=await change(id(),'grant',0);check(!r.succeeded&&r.code==='SUBSCRIPTION_INPUT_INVALID');
 r=await change(id(),'grant',30,'development',null,'Admin fixture',id());check(!r.succeeded&&r.code==='CUSTOMER_NOT_FOUND');
});
await test('Another administrator cannot replay or resolve A command as its own',async()=>{
 await raw();await q('insert into ncs_private.platform_admins(user_id) values($1)',[C]);await owner(C);
 await denied(()=>change(grantRequest),'IDEMPOTENCY_MISMATCH');check(!(await rpc('ncs_platform_change_status',[grantRequest])).found);
});
await test('Service wrappers remain service-only and preserve legacy SQL idempotency',async()=>{
 await owner(A);await denied(()=>rpc('ncs_admin_grant_subscription',[B,id(),1,'development','service fixture']));
 await service();const request=id();const r=await rpc('ncs_admin_grant_subscription',[B,request,1,'development','service fixture']);
 check(r.applied);check(!(await rpc('ncs_admin_grant_subscription',[B,request,1,'development','service fixture'])).applied);
 grantedExpiry=r.subscription.expires_at;await denied(()=>rpc('ncs_platform_customers'));
});
await test('The service channel cannot reuse an administrator-cancelled UUID to bypass cancellation',async()=>{
 await service();await denied(()=>rpc('ncs_admin_grant_subscription',[B,cancelledRequest,30,'development','Admin fixture']),'IDEMPOTENCY_MISMATCH');
});
await test('Reapplying the migration preserves roles, periods and command history',async()=>{
 await raw();const count=(await q('select count(*)::int n from ncs_private.admin_commands'))[0].n;
 await db.exec(migration);if(withKeys)await db.exec(await readFile(path.join(root,'supabase/migrations/202610300004_activation_keys.sql'),'utf8'));
 if(withOrders)await db.exec(await readFile(path.join(root,'supabase/migrations/202610300005_manual_orders.sql'),'utf8'));check((await q('select count(*)::int n from ncs_private.admin_commands'))[0].n===count);
 await owner(A);check((await rpc('ncs_platform_access')).is_admin);check((await rpc('ncs_platform_customer',[B])).subscription.expires_at===grantedExpiry);
});
await test('Revocation immediately denies new requests even with the same authenticated JWT',async()=>{
 await raw();await q('update ncs_private.platform_admins set enabled=false where user_id=$1',[A]);await owner(A);
 check(!(await rpc('ncs_platform_access')).is_admin);await denied(()=>rpc('ncs_platform_customers'),'ADMIN_REQUIRED');
 await denied(()=>change(grantRequest),'ADMIN_REQUIRED');await denied(()=>rpc('ncs_platform_change_status',[grantRequest]),'ADMIN_REQUIRED');
});
await test('Customer RLS still hides B period from A after administrative role changes',async()=>{
 await owner(A);check((await q('select * from public.ncs_subscriptions')).length===0);await owner(B);
 const rows=await q('select * from public.ncs_subscriptions');check(rows.length===1&&rows[0].owner_id===B);
});
await mkdir(path.join(root,'validation/platform-admin-20261030'),{recursive:true});
await writeFile(path.join(root,withOrders?'validation/manual-orders-20261030/sql-admin-regression.json':withKeys?'validation/activation-keys-20261030/sql-admin-regression.json':'validation/platform-admin-20261030/sql-admin.json'),JSON.stringify({passed,failed,
 scope:'Real PostgreSQL/PGlite, fixture Auth schema, one session; not hosted Supabase or concurrent-session/load acceptance',results},null,2));
console.log(`TOTAL ${passed} passed; ${failed} failed`);await db.close();if(failed)process.exitCode=1;
