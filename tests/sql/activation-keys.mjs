import {PGlite} from '@electric-sql/pglite';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import path from 'node:path';
import {randomBytes,createHash} from 'node:crypto';
const root=path.resolve(process.argv[2]||path.join(import.meta.dirname,'../..'));
const db=new PGlite(),results=[];let passed=0,failed=0,next=1;
const A='11111111-1111-1111-1111-111111111111',B='22222222-2222-2222-2222-222222222222',C='33333333-3333-3333-3333-333333333333';
const id=()=>`81000000-0000-0000-0000-${String(next++).padStart(12,'0')}`;
const code=()=> 'NCSC-'+randomBytes(32).toString('hex').toUpperCase().match(/.{8}/g).join('-');
const check=(yes,note='Assertion failed')=>{if(!yes)throw Error(note);};
const q=async(sql,args=[]) => (await db.query(sql,args)).rows;
async function test(name,fn){try{await fn();passed++;results.push({name,passed:true});console.log('PASS '+name);}catch(e){failed++;results.push({name,passed:false,error:e.message});console.log('FAIL '+name+': '+e.message);}}
async function denied(fn,code){try{await fn();}catch(e){if(code)check(e.message.includes(code),'Unexpected rejection: '+e.message);return;}throw Error('A forbidden operation succeeded');}
async function role(name,user=''){await db.exec('reset role;set role '+name);await q("select set_config('request.jwt.claim.role',$1,false),set_config('request.jwt.claim.sub',$2,false)",[name,user]);}
const raw=()=>db.exec('reset role'),user=x=>role('authenticated',x);
async function rpc(name,args=[]){return(await q(`select public.${name}(${args.map((_,i)=>'$'+(i+1)).join(',')}) value`,args))[0].value;}
const issue=(k,checkOnly=false)=>rpc('ncs_platform_issue_activation_key',[k.id,k.code,k.days,k.plan,k.claim,k.owner,k.note,checkOnly]);
const draft=(owner=B,days=3)=>({id:id(),code:code(),days,plan:'development',claim:30,owner,note:'Fixture prepaid order'});
const redeem=(k,request=id(),cancel=false)=>rpc('ncs_redeem_activation_key',[request,k.code,cancel]);
async function create(k){await user(A);await issue(k);return k;}
const snapshot=()=>rpc('ncs_my_subscription');
await db.exec(`create role anon;create role authenticated;create role service_role bypassrls;
create schema auth;create table auth.users(id uuid primary key,email text,created_at timestamptz default now());
create function auth.uid() returns uuid language sql stable as $$select nullif(current_setting('request.jwt.claim.sub',true),'')::uuid$$;
create function auth.role() returns text language sql stable as $$select nullif(current_setting('request.jwt.claim.role',true),'')$$;
grant usage on schema auth to anon,authenticated,service_role;grant execute on all functions in schema auth to anon,authenticated,service_role;
insert into auth.users(id,email) values('${A}','admin@example.invalid'),('${B}','buyer@example.invalid'),('${C}','other@example.invalid');`);
for(const name of ['202610270001_initial.sql','202610300002_subscriptions.sql','202610300003_platform_admin.sql','202610300004_activation_keys.sql'])await db.exec(await readFile(path.join(root,'supabase/migrations/'+name),'utf8'));
if(process.argv.includes('--with-orders'))await db.exec(await readFile(path.join(root,'supabase/migrations/202610300005_manual_orders.sql'),'utf8'));
await q('insert into ncs_private.platform_admins(user_id) values($1)',[A]);

await test('Migration is repeatable and grants neither subscriptions nor administrator roles',async()=>{
 await db.exec(await readFile(path.join(root,'supabase/migrations/202610300004_activation_keys.sql'),'utf8'));
 check((await q('select count(*)::int n from ncs_private.activation_keys'))[0].n===0);
 await user(B);check((await snapshot()).status==='not_started');
});
await test('Anonymous access to issuing, listing, revoking, redemption and lookup is denied',async()=>{
 await role('anon');const k=draft();for(const fn of [()=>issue(k),()=>rpc('ncs_platform_activation_keys'),()=>rpc('ncs_platform_revoke_activation_key',[k.id,'fixture']),()=>redeem(k),()=>rpc('ncs_activation_key_redemption_status',[id()])])await denied(fn);
});
await test('A customer cannot issue, check, list or revoke keys',async()=>{
 await user(B);const k=draft();for(const fn of [()=>issue(k),()=>issue(k,true),()=>rpc('ncs_platform_activation_keys'),()=>rpc('ncs_platform_revoke_activation_key',[k.id,'fixture'])])await denied(fn,'ADMIN_REQUIRED');
});
await test('Private key hashes, redemption receipts and helper functions are inaccessible to all client roles',async()=>{
 for(const [name,who] of [['authenticated',A],['authenticated',B],['service_role',''],['anon','']]){
  await role(name,who);for(const table of ['activation_keys','key_redemption_commands'])await denied(()=>q('select * from ncs_private.'+table));
  await denied(()=>q('select ncs_private.normalized_activation_key($1)',[code()]));await denied(()=>q('select ncs_private.activation_key_view($1)',[id()]));
 }
 await raw();const r=await q("select relrowsecurity from pg_class where oid in ('ncs_private.activation_keys'::regclass,'ncs_private.key_redemption_commands'::regclass)");check(r.every(x=>x.relrowsecurity));
});
const first=draft();let issued;
await test('Issuing records server time, a deadline and a bound customer without granting days',async()=>{
 await user(A);issued=await issue(first);check(issued.found&&issued.applied&&issued.key.status==='available'&&issued.key.restricted_customer_id===B);
 check(Math.abs((Date.parse(issued.key.claim_expires_at)-Date.parse(issued.key.created_at))/86400000-30)<0.00001);
 await user(B);check((await snapshot()).status==='not_started');
});
await test('Key records retain the SHA-256 hash and suffix only, never the full code',async()=>{
 await raw();const row=(await q('select * from ncs_private.activation_keys where id=$1',[first.id]))[0];
 const hash=createHash('sha256').update(first.code.replaceAll('-','')).digest('hex');check(Buffer.from(row.key_hash).toString('hex')===hash);
 check(row.suffix===first.code.slice(-8));check(!JSON.stringify(row).includes(first.code)&&!JSON.stringify(row).includes(first.code.replaceAll('-','')));
});
await test('Replaying issue or checking a saved draft preserves its deadline and creates one row',async()=>{
 await user(A);let r=await issue(first);check(r.found&&!r.applied&&r.key.claim_expires_at===issued.key.claim_expires_at);
 r=await issue(first,true);check(r.found&&!r.applied);await raw();check((await q('select count(*)::int n from ncs_private.activation_keys where id=$1',[first.id]))[0].n===1);
});
await test('Checking an unissued draft is read-only',async()=>{
 const k=draft();await user(A);const r=await issue(k,true);check(!r.found&&!r.applied&&r.key===null);
 await raw();check((await q('select count(*)::int n from ncs_private.activation_keys where id=$1',[k.id]))[0].n===0);
});
await test('Changing a saved issuance secret, terms, note or target is rejected',async()=>{
 await user(A);for(const changed of [{code:code()},{days:4},{claim:31},{plan:'other'},{owner:C},{note:'changed'}])await denied(()=>issue({...first,...changed},true),'IDEMPOTENCY_MISMATCH');
});
await test('The same random code cannot be issued under a different identifier',async()=>{
 await user(A);await denied(()=>issue({...first,id:id()}),'IDEMPOTENCY_MISMATCH');
});
await test('Invalid day counts, plans, owners and codes are rejected before insertion',async()=>{
 await user(A);for(const changed of [{days:0},{days:3651},{claim:0},{claim:3651},{plan:'Bad Plan'},{owner:'00000000-0000-0000-0000-000000000000'},{code:'NCSC-wrong'},{note:''}])await denied(()=>issue({...draft(),...changed}),'KEY_INPUT_INVALID');
 await denied(()=>issue({...draft(),owner:id()}),'CUSTOMER_NOT_FOUND');
});
await test('The issued-key list exposes only safe metadata with stable cursor pagination',async()=>{
 await create(draft());await user(A);const a=await rpc('ncs_platform_activation_keys',[null,1]),b=await rpc('ncs_platform_activation_keys',[a.next_cursor,1]);
 check(a.items.length===1&&b.items.length===1&&a.items[0].id!==b.items[0].id&&b.next_cursor===null);
 const json=JSON.stringify(a);check(!json.includes('key_hash')&&!json.includes(first.code)&&!json.includes('raw_user_meta_data'));
 await denied(()=>rpc('ncs_platform_activation_keys',[null,101]),'KEY_INPUT_INVALID');
});
await test('A different customer cannot redeem a customer-bound key',async()=>{
 await user(C);const r=await redeem(first);check(!r.succeeded&&r.code==='KEY_UNAVAILABLE');check((await snapshot()).status==='not_started');
});
const request=id();let afterFirst;
await test('First redemption creates a subscription and exactly one grant with the customer actor',async()=>{
 await user(B);const r=await redeem(first,request);check(r.succeeded&&r.applied&&r.subscription.status==='active');afterFirst=r.subscription.expires_at;
 check(Math.abs((Date.parse(afterFirst)-Date.parse(r.subscription.server_time))/86400000-3)<0.001);
 await raw();const e=(await q('select * from ncs_private.subscription_events where request_id=$1',[first.id]))[0];check(e.actor_id===B&&e.days===3&&e.note==='Activation key '+first.id);
});
await test('The same request after a lost response cannot add days twice',async()=>{
 await user(B);const r=await redeem(first,request);check(r.succeeded&&!r.applied&&r.subscription.expires_at===afterFirst);
 await raw();check((await q('select count(*)::int n from ncs_private.subscription_events where request_id=$1',[first.id]))[0].n===1);
});
await test('The same key under a new request ID still cannot add days twice',async()=>{
 await user(B);const r=await redeem(first);check(r.succeeded&&!r.applied&&r.subscription.expires_at===afterFirst);
});
await test('Redemption receipts are visible only to their authenticated customer',async()=>{
 await user(B);const r=await rpc('ncs_activation_key_redemption_status',[request]);check(r.found&&r.result.succeeded&&!r.result.applied);
 await user(C);check(!(await rpc('ncs_activation_key_redemption_status',[request])).found);await user(A);check(!(await rpc('ncs_activation_key_redemption_status',[request])).found);
});
await test('A request ID cannot be reused with a different code',async()=>{
 await user(B);await denied(()=>redeem(draft(),request),'IDEMPOTENCY_MISMATCH');
});
await test('A lower-case, spaced or hyphenated copy maps to the same code',async()=>{
 await user(B);const r=await redeem({...first,code:' \t'+first.code.toLowerCase()+'\r\n'});check(r.succeeded&&!r.applied&&r.subscription.expires_at===afterFirst);
});
const renewal=await create(draft(B,7));
await test('Renewing an active subscription adds exactly the key days to the existing expiry',async()=>{
 await user(B);const r=await redeem(renewal);check(r.succeeded&&r.applied&&Date.parse(r.subscription.expires_at)-Date.parse(afterFirst)===7*86400000);afterFirst=r.subscription.expires_at;
});
const expiredBuyerKey=await create(draft(C,2));
await test('An expired subscription restarts from server time instead of a past expiry',async()=>{
 await raw();await q("insert into public.ncs_subscriptions(owner_id,plan_code,expires_at) values($1,'old',clock_timestamp()-interval '10 days')",[C]);
 await user(C);const r=await redeem(expiredBuyerKey);check(r.applied&&r.succeeded&&r.subscription.plan_code==='development');
 check(Math.abs((Date.parse(r.subscription.expires_at)-Date.parse(r.subscription.server_time))/86400000-2)<0.001);
});
const suspendedKey=await create(draft(B,4)),suspendedRequest=id();
await test('Suspended customers cannot consume keys or bypass their suspension',async()=>{
 await user(A);await rpc('ncs_platform_change_subscription',[B,id(),'set_suspended',null,null,true,'Fixture suspend',false]);
 await user(B);const r=await redeem(suspendedKey,suspendedRequest);check(!r.succeeded&&r.code==='SUBSCRIPTION_SUSPENDED');
 await raw();check((await q('select redeemed_at from ncs_private.activation_keys where id=$1',[suspendedKey.id]))[0].redeemed_at===null);
});
await test('A rejected request remains rejected after resume; an explicit new attempt can use the untouched key',async()=>{
 await user(A);await rpc('ncs_platform_change_subscription',[B,id(),'set_suspended',null,null,false,'Fixture resume',false]);
 await user(B);check(!(await redeem(suspendedKey,suspendedRequest)).succeeded);
 const r=await redeem(suspendedKey);check(r.succeeded&&r.applied&&Date.parse(r.subscription.expires_at)-Date.parse(afterFirst)===4*86400000);afterFirst=r.subscription.expires_at;
});
const cancelled=await create(draft()),cancelRequest=id();
await test('Cancelling before redemption creates a terminal decision without consuming the code',async()=>{
 await user(B);let r=await redeem(cancelled,cancelRequest,true);check(!r.succeeded&&r.code==='KEY_REQUEST_CANCELLED');
 r=await redeem(cancelled,cancelRequest);check(!r.succeeded&&r.code==='KEY_REQUEST_CANCELLED');
 const next=await redeem(cancelled);check(next.applied&&next.succeeded);afterFirst=next.subscription.expires_at;
});
await test('Cancelling after a committed redemption returns success and does not claim a rollback',async()=>{
 await user(B);const r=await redeem(first,request,true);check(r.succeeded&&!r.applied);
 check((await snapshot()).expires_at===afterFirst);
});
const revoked=await create(draft());let revocationTime;
await test('Revocation is audited and idempotent without removing existing subscription time',async()=>{
 await user(A);const a=await rpc('ncs_platform_revoke_activation_key',[revoked.id,'Fixture revoked']);check(a.applied&&a.key.status==='revoked'&&a.key.revoked_by_email==='admin@example.invalid');revocationTime=a.key.revoked_at;
 const b=await rpc('ncs_platform_revoke_activation_key',[revoked.id,'Another click']);check(!b.applied&&b.key.revoked_at===revocationTime&&b.key.revoke_note==='Fixture revoked');
 await user(B);check((await snapshot()).expires_at===afterFirst);
});
await test('A revoked key cannot be redeemed',async()=>{await user(B);const r=await redeem(revoked);check(!r.succeeded&&r.code==='KEY_UNAVAILABLE');});
await test('A redeemed key cannot be revoked',async()=>{await user(A);await denied(()=>rpc('ncs_platform_revoke_activation_key',[first.id,'Fixture']),'KEY_ALREADY_USED');});
const expired=await create(draft());
await test('The activation deadline is enforced by the database clock',async()=>{
 await raw();await q("update ncs_private.activation_keys set created_at=clock_timestamp()-interval '2 days',claim_expires_at=clock_timestamp()-interval '1 second' where id=$1",[expired.id]);
 await user(B);const r=await redeem(expired);check(!r.succeeded&&r.code==='KEY_UNAVAILABLE');await user(A);check((await rpc('ncs_platform_activation_keys')).items.find(x=>x.id===expired.id).status==='expired');
});
const unbound=await create(draft(null));
await test('An unbound key can be consumed by one customer, and is then unavailable to another',async()=>{
 await user(C);check((await redeem(unbound)).applied);await user(B);const r=await redeem(unbound);check(!r.succeeded&&r.code==='KEY_UNAVAILABLE');
});
await test('Admin history includes key redemption with the customer actor and key reference',async()=>{
 await user(A);const history=await rpc('ncs_platform_customer_history',[B,100]);check(history.some(e=>e.request_id===first.id&&e.actor_email==='buyer@example.invalid'&&e.note==='Activation key '+first.id));
});
await test('Issuance cannot reuse a legacy subscription request identifier',async()=>{
 await user(A);const request=id();await rpc('ncs_platform_change_subscription',[B,request,'grant',1,'development',null,'Legacy namespace fixture',false]);
 await denied(()=>issue({...draft(),id:request}),'IDEMPOTENCY_MISMATCH');
});
await test('Disabling an administrator immediately blocks new issuing, listing and revocation',async()=>{
 await raw();await q('update ncs_private.platform_admins set enabled=false where user_id=$1',[A]);await user(A);
 await denied(()=>issue(draft()),'ADMIN_REQUIRED');await denied(()=>rpc('ncs_platform_activation_keys'),'ADMIN_REQUIRED');await denied(()=>rpc('ncs_platform_revoke_activation_key',[revoked.id,'Fixture']),'ADMIN_REQUIRED');
 await raw();await q('update ncs_private.platform_admins set enabled=true where user_id=$1',[A]);
});
await test('Direct RPC redemption has a per-customer bound even when bypassing the HTTP API',async()=>{
 await raw();await q("update ncs_private.key_redemption_commands set created_at=clock_timestamp()-interval '2 minutes' where owner_id=$1",[C]);await user(C);
 for(let i=0;i<20;i++)check(!(await redeem(draft(null))).succeeded);
 await denied(()=>redeem(draft(null)),'KEY_TRY_LATER');
});
await test('Known receipts remain readable and replayable after the new-request rate bound',async()=>{
 await user(C);check((await rpc('ncs_activation_key_redemption_status',[request])).found===false);
 await user(B);check((await rpc('ncs_activation_key_redemption_status',[request])).found);check((await redeem(first,request)).succeeded);
});
await test('No payment record, Meta credential or full activation code is returned by key metadata',async()=>{
 await user(A);const text=JSON.stringify(await rpc('ncs_platform_activation_keys'));for(const value of ['key_hash','access_token','app_secret','password',first.code])check(!text.includes(value));
});
const report={scope:'Actual PostgreSQL/PGlite single-session fixtures; not hosted Supabase or multi-process load',passed,failed,results};
const dir=path.join(root,'validation/activation-keys-20261030');await mkdir(dir,{recursive:true});await writeFile(path.join(dir,process.argv.includes('--with-orders')?'sql-keys-with-orders.json':'sql-keys.json'),JSON.stringify(report,null,2)+'\n');
console.log(`TOTAL ${passed} passed; ${failed} failed`);await db.close();process.exit(failed?1:0);
