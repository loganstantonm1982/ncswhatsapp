import {PGlite} from '@electric-sql/pglite';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import path from 'node:path';
const root=path.resolve(process.argv[2]||path.join(import.meta.dirname,'../..'));
const db=new PGlite(),results=[];let passed=0,failed=0,next=1;
const A='11111111-1111-1111-1111-111111111111',B='22222222-2222-2222-2222-222222222222';
const id=()=>`80000000-0000-0000-0000-${String(next++).padStart(12,'0')}`;
const q=async(sql,args=[]) => (await db.query(sql,args)).rows;
const check=(ok,message='Assertion failed')=>{if(!ok)throw Error(message);};
async function test(name,fn){try{await fn();passed++;results.push({name,passed:true});console.log('PASS '+name);}catch(e){failed++;results.push({name,passed:false});console.log('FAIL '+name+': '+e.message);}}
async function denied(fn,code){try{await fn();}catch(e){if(code)check(e.message.includes(code),'Unexpected rejection');return;}throw Error('Unauthorized operation succeeded');}
async function role(name,user='',aal='aal1'){
 await db.exec('reset role;set role '+name);
 const claims={role:name,sub:user};if(aal!==null)claims.aal=aal;
 await q("select set_config('request.jwt.claim.role',$1,false),set_config('request.jwt.claim.sub',$2,false),set_config('request.jwt.claims',$3,false)",[name,user,JSON.stringify(claims)]);
}
const raw=()=>db.exec('reset role'),user=(who=A,aal='aal2')=>role('authenticated',who,aal);
async function rpc(name,args=[]){return (await q(`select public.${name}(${args.map((_,i)=>'$'+(i+1)).join(',')}) as value`,args))[0].value;}
const grant=request=>rpc('ncs_platform_change_subscription',[B,request,'grant',1,'development',null,'MFA fixture',false]);
const keyId=id(),keyCode='NCSC-'+Array(8).fill('A1B2C3D4').join('-'),order=id(),createRequest=id();
const keyArgs=[keyId,keyCode,1,'development',30,B,'MFA fixture',false];
const orderCommand=(request,kind,more=[])=>rpc('ncs_platform_order_command',[request,order,kind,...more]);
const privileged=[
 ['customer-list',()=>rpc('ncs_platform_customers')],['customer-detail',()=>rpc('ncs_platform_customer',[B])],
 ['customer-history',()=>rpc('ncs_platform_customer_history',[B])],['subscription-lookup',()=>rpc('ncs_platform_change_status',[id()])],
 ['subscription-change',()=>grant(id())],['key-issue',()=>rpc('ncs_platform_issue_activation_key',keyArgs)],
 ['key-list',()=>rpc('ncs_platform_activation_keys')],['key-revoke',()=>rpc('ncs_platform_revoke_activation_key',[keyId,'MFA fixture'])],
 ['order-list',()=>rpc('ncs_platform_orders')],['order-detail',()=>rpc('ncs_platform_order',[order])],
 ['order-history',()=>rpc('ncs_platform_order_history',[order])],['order-command-lookup',()=>rpc('ncs_platform_order_command_status',[id()])],
 ['order-command',()=>orderCommand(id(),'cancel',[null,null,null,null,null,'MFA fixture'])]
];
await db.exec(`create role anon;create role authenticated;create role service_role bypassrls;
create schema auth;create table auth.users(id uuid primary key,email text,created_at timestamptz default now(),raw_user_meta_data jsonb default '{}');
create function auth.uid() returns uuid language sql stable as $$select nullif(current_setting('request.jwt.claim.sub',true),'')::uuid$$;
create function auth.role() returns text language sql stable as $$select nullif(current_setting('request.jwt.claim.role',true),'')$$;
create function auth.jwt() returns jsonb language sql stable as $$select coalesce(nullif(current_setting('request.jwt.claims',true),''),'{}')::jsonb$$;
grant usage on schema auth to anon,authenticated,service_role;grant execute on all functions in schema auth to anon,authenticated,service_role;
insert into auth.users(id,email) values('${A}','admin@example.invalid'),('${B}','buyer@example.invalid');`);
for(const name of ['202610270001_initial.sql','202610300002_subscriptions.sql','202610300003_platform_admin.sql','202610300004_activation_keys.sql','202610300005_manual_orders.sql'])
 await db.exec(await readFile(path.join(root,'supabase/migrations/'+name),'utf8'));
await q('insert into ncs_private.platform_admins(user_id) values($1)',[A]);
await user();const oldGrant=id();const before=await grant(oldGrant);
await rpc('ncs_platform_issue_activation_key',keyArgs);
const draft=[B,1,'development',100,'USD','MFA fixture',null,null,true,false];
await orderCommand(createRequest,'create',draft);
await raw();const migration=await readFile(path.join(root,'supabase/migrations/202610310006_admin_mfa.sql'),'utf8');await db.exec(migration);
await test('Migration is repeatable and preserves existing subscription, key and order state',async()=>{
 await db.exec(migration);await user();check((await rpc('ncs_platform_customer',[B])).subscription.expires_at===before.subscription.expires_at);
 check((await rpc('ncs_platform_activation_keys')).items.length===1);check((await rpc('ncs_platform_order',[order])).status==='pending');
});
await test('Role discovery stays available at AAL1 so the admin can set up MFA',async()=>{
 await user(A,'aal1');check((await rpc('ncs_platform_access')).is_admin);
 await user(B,'aal1');check(!(await rpc('ncs_platform_access')).is_admin);
});
for(const [name,call] of privileged)await test('A password-only administrator is denied '+name,async()=>{
 await user(A,'aal1');await denied(call,'ADMIN_MFA_REQUIRED');
});
await test('Missing, invalid and elevated-looking AAL strings cannot satisfy the gate',async()=>{
 for(const aal of [null,'','AAL2','aal3','true']){await user(A,aal);await denied(()=>rpc('ncs_platform_customers'),'ADMIN_MFA_REQUIRED');}
});
await test('AAL2 never makes an ordinary customer a platform administrator',async()=>{
 await user(B);for(const [,call] of privileged)await denied(call,'ADMIN_REQUIRED');
});
await test('Editable metadata cannot replace the signed AAL claim',async()=>{
 await raw();await q("update auth.users set raw_user_meta_data=$1 where id=$2",[{aal:'aal2',is_admin:true},A]);
 await user(A,'aal1');await denied(()=>rpc('ncs_platform_customers'),'ADMIN_MFA_REQUIRED');
});
await test('AAL1 cannot replay a previously accepted subscription, key or order command',async()=>{
 await user(A,'aal1');await denied(()=>grant(oldGrant),'ADMIN_MFA_REQUIRED');
 await denied(()=>rpc('ncs_platform_issue_activation_key',keyArgs),'ADMIN_MFA_REQUIRED');
 await denied(()=>orderCommand(createRequest,'create',draft),'ADMIN_MFA_REQUIRED');
});
await test('AAL2 administrator reads existing data and replay remains idempotent',async()=>{
 await user();check((await rpc('ncs_platform_customers')).items.length===2);
 const replay=await grant(oldGrant);check(!replay.applied&&replay.subscription.expires_at===before.subscription.expires_at);
 check(!(await rpc('ncs_platform_issue_activation_key',keyArgs)).applied);
 check(!(await orderCommand(createRequest,'create',draft)).applied);
});
await test('Payment and fulfillment still grant exactly once under AAL2',async()=>{
 await user();const request=id();const fields=[null,null,null,100,'USD','MFA payment fixture','TEST_LEDGER','MFA-TEST-001',null,false];
 const r=await orderCommand(request,'confirm_payment',fields);check(r.succeeded&&r.applied);
 const expiry=(await rpc('ncs_platform_customer',[B])).subscription.expires_at;
 check(Math.abs((Date.parse(expiry)-Date.parse(before.subscription.expires_at))/86400000-1)<0.00001);
 const again=await orderCommand(request,'confirm_payment',fields);check(!again.applied);
 check((await rpc('ncs_platform_customer',[B])).subscription.expires_at===expiry);
});
await test('Customer reads remain owner-isolated without requiring admin MFA',async()=>{
 await user(B,'aal1');check((await rpc('ncs_my_orders')).items.length===1);check((await rpc('ncs_my_subscription')).status==='active');
 await user(A,'aal1');check((await rpc('ncs_my_orders')).items.length===0);
 await denied(()=>rpc('ncs_my_order',[order]),'ORDER_UNAVAILABLE');
});
await test('Direct private helpers and tables remain denied at AAL2',async()=>{
 await user();await denied(()=>q('select ncs_private.require_platform_admin()'));
 for(const table of ['platform_admins','admin_commands','activation_keys','orders','order_payments'])await denied(()=>q('select * from ncs_private.'+table));
 await denied(()=>q('select ncs_private.grant_subscription($1,$2,1,$3,$4,$5)',[B,id(),'development','fixture',A]));
});
await test('Anonymous and service-role callers cannot use user administration RPCs',async()=>{
 for(const name of ['anon','service_role']){await role(name,'','aal2');for(const [,call] of privileged)await denied(call);}
});
await test('Existing restricted service grants still work while customers cannot call them',async()=>{
 await role('service_role');const result=await rpc('ncs_admin_grant_subscription',[B,id(),1,'development','Service fixture']);check(result.succeeded??result.applied);
 await user(B);await denied(()=>rpc('ncs_admin_grant_subscription',[B,id(),1,'development','Service fixture']));
});
await test('Disabling an administrator revokes access even for an AAL2 session',async()=>{
 await raw();await q('update ncs_private.platform_admins set enabled=false where user_id=$1',[A]);await user();
 check(!(await rpc('ncs_platform_access')).is_admin);await denied(()=>rpc('ncs_platform_customers'),'ADMIN_REQUIRED');
});
await raw();await db.close();
const report={suite:'admin-mfa-database',engine:'PGlite PostgreSQL with fixture auth claims (not a live Supabase acceptance)',passed,failed,results};
await mkdir(path.join(root,'validation/account-security-20261031'),{recursive:true});
await writeFile(path.join(root,'validation/account-security-20261031/sql-tests.json'),JSON.stringify(report,null,2));
console.log(`TOTAL ${passed} passed; ${failed} failed`);if(failed)process.exitCode=1;
