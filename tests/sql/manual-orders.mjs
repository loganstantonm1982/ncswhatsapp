import {PGlite} from '@electric-sql/pglite';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import path from 'node:path';
const root=path.resolve(process.argv[2]||path.join(import.meta.dirname,'../..'));
const db=new PGlite(),results=[];let passed=0,failed=0,next=1;
const A='11111111-1111-1111-1111-111111111111',B='22222222-2222-2222-2222-222222222222',C='33333333-3333-3333-3333-333333333333';
const id=()=>`92000000-0000-0000-0000-${String(next++).padStart(12,'0')}`;
const check=(v,n='Assertion failed')=>{if(!v)throw Error(n);};
const q=async(sql,args=[])=>(await db.query(sql,args)).rows;
async function test(name,fn){try{await fn();passed++;results.push({name,passed:true});console.log('PASS '+name);}catch(e){failed++;results.push({name,passed:false,error:e.message});console.log('FAIL '+name+': '+e.message);}}
async function denied(fn,code){try{await fn();}catch(e){if(code)check(e.message.includes(code),'Wrong error: '+e.message);return;}throw Error('Expected denial was absent');}
async function role(name,user=''){await db.exec('reset role;set role '+name);await q("select set_config('request.jwt.claim.role',$1,false),set_config('request.jwt.claim.sub',$2,false)",[name,user]);}
const raw=()=>db.exec('reset role'),user=x=>role('authenticated',x);
async function rpc(name,args=[]){return(await q(`select public.${name}(${args.map((_,i)=>'$'+(i+1)).join(',')}) value`,args))[0].value;}
const draft=(owner=B,days=1,test=true)=>({request:id(),id:id(),kind:'create',owner,days,plan:'development',amount:100,currency:'USD',note:'Fixture customer-visible quote',source:null,reference:null,test});
const command=(v,cancel=false)=>rpc('ncs_platform_order_command',[v.request,v.id,v.kind,v.owner??null,v.days??null,v.plan??null,v.amount??null,v.currency??null,v.note,v.source??null,v.reference??null,v.test??null,cancel]);
const action=(order,kind)=>({request:id(),id:order.id,kind,note:'Fixture internal action'});
const payment=(order,ref='TX-'+id())=>({...action(order,'confirm_payment'),amount:order.amount,currency:order.currency,source:'BANK_MAIN',reference:ref});
const get=order=>rpc('ncs_platform_order',[order.id]);
async function create(order){await user(A);const r=await command(order);check(r.succeeded);return order;}
await db.exec(`create role anon;create role authenticated;create role service_role bypassrls;
create schema auth;create table auth.users(id uuid primary key,email text,created_at timestamptz default now());
create function auth.uid() returns uuid language sql stable as $$select nullif(current_setting('request.jwt.claim.sub',true),'')::uuid$$;
create function auth.role() returns text language sql stable as $$select nullif(current_setting('request.jwt.claim.role',true),'')$$;
grant usage on schema auth to anon,authenticated,service_role;grant execute on all functions in schema auth to anon,authenticated,service_role;
insert into auth.users(id,email) values('${A}','admin@example.invalid'),('${B}','buyer@example.invalid'),('${C}','other@example.invalid');`);
const names=['202610270001_initial.sql','202610300002_subscriptions.sql','202610300003_platform_admin.sql','202610300004_activation_keys.sql','202610300005_manual_orders.sql'];
for(const name of names)await db.exec(await readFile(path.join(root,'supabase/migrations/'+name),'utf8'));
await q('insert into ncs_private.platform_admins(user_id) values($1)',[A]);
await test('Migration can be reapplied without creating orders, money or paid periods',async()=>{
 await db.exec(await readFile(path.join(root,'supabase/migrations/'+names[4]),'utf8'));check((await q('select count(*)::int n from ncs_private.orders'))[0].n===0);await user(B);check((await rpc('ncs_my_subscription')).status==='not_started');
});
await test('Anonymous users cannot access any order or command endpoint',async()=>{
 await role('anon');const o=draft();for(const f of [()=>command(o),()=>rpc('ncs_platform_orders'),()=>get(o),()=>rpc('ncs_platform_order_command_status',[o.request]),()=>rpc('ncs_my_orders'),()=>rpc('ncs_my_order',[o.id]),()=>rpc('ncs_platform_order_history',[o.id])])await denied(f);
});
await test('Ordinary customers cannot create, confirm payment, cancel, fulfil or read admin history',async()=>{
 await user(B);const o=draft();for(const f of [()=>command(o),()=>command(payment(o)),()=>command(action(o,'cancel')),()=>command(action(o,'fulfill')),()=>get(o),()=>rpc('ncs_platform_orders'),()=>rpc('ncs_platform_order_history',[o.id])])await denied(f,'ADMIN_REQUIRED');
});
await test('Private order, payment, command tables and helpers are denied even to admin clients',async()=>{
 for(const [r,u] of [['authenticated',A],['authenticated',B],['anon',''],['service_role','']]){
  await role(r,u);for(const table of ['orders','order_payments','order_commands'])await denied(()=>q('select * from ncs_private.'+table));
  await denied(()=>q('select ncs_private.order_view($1,true)',[id()]));await denied(()=>q('select ncs_private.fulfill_order($1,$2)',[id(),A]));
 }
 await raw();check((await q("select bool_and(relrowsecurity) yes from pg_class where oid in ('ncs_private.orders'::regclass,'ncs_private.order_payments'::regclass,'ncs_private.order_commands'::regclass)"))[0].yes);
});
const first=draft();
await test('A trusted admin can create a quoted test order without a paid personal subscription',async()=>{
 await user(A);check((await rpc('ncs_my_subscription')).status==='not_started');const r=await command(first);
 check(r.applied&&r.succeeded&&r.order.status==='pending'&&r.order.amount_minor===100&&r.order.currency==='USD'&&r.order.is_test&&r.order.paid_at===null);
 await user(B);check((await rpc('ncs_my_subscription')).status==='not_started');
});
await test('Creation replay preserves one order and the immutable quote',async()=>{
 await user(A);const before=await get(first),r=await command(first);check(!r.applied&&r.order.created_at===before.created_at);
 await raw();check((await q('select count(*)::int n from ncs_private.orders where id=$1',[first.id]))[0].n===1);
});
await test('Request IDs cannot change actor, customer, amount, terms or notes',async()=>{
 await user(A);for(const change of [{owner:C},{amount:101},{days:2},{note:'Different note'}])await denied(()=>command({...first,...change}),'IDEMPOTENCY_MISMATCH');
 await raw();await q('insert into ncs_private.platform_admins(user_id) values($1)',[C]);await user(C);await denied(()=>command(first),'IDEMPOTENCY_MISMATCH');
 await raw();await q('delete from ncs_private.platform_admins where user_id=$1',[C]);
});
await test('A second create command cannot overwrite an existing order identifier',async()=>{
 await user(A);const r=await command({...first,request:id(),days:20});check(!r.succeeded&&r.code==='ORDER_ALREADY_EXISTS');check((await get(first)).days===1);
});
await test('Invalid quotes, currencies and command shapes are rejected',async()=>{
 await user(A);for(const change of [{amount:0},{amount:1000000000001},{days:0},{currency:'XYZ'},{plan:'Bad Plan'},{test:null},{source:'SHOULD_NOT_EXIST'}])await denied(()=>command({...draft(),...change}),'ORDER_INPUT_INVALID');
});
await test('Customer lists and known-ID reads expose only the owner, even when the reader is an NCS admin',async()=>{
 await user(B);const rows=await rpc('ncs_my_orders');check(rows.items.length===1&&rows.items[0].id===first.id);
 check((await rpc('ncs_my_order',[first.id])).customer_id===B);for(const who of [A,C]){await user(who);check((await rpc('ncs_my_orders')).items.length===0);await denied(()=>rpc('ncs_my_order',[first.id]),'ORDER_UNAVAILABLE');}
});
await test('Admin pages support customer filtering and stable cursor pagination',async()=>{
 await create(draft(C));await user(A);const a=await rpc('ncs_platform_orders',[null,null,1]),b=await rpc('ncs_platform_orders',[null,a.next_cursor,1]);
 check(a.items.length===1&&b.items.length===1&&a.items[0].id!==b.items[0].id&&b.next_cursor===null);check((await rpc('ncs_platform_orders',[B,null,50])).items.length===1);
});
const mismatch=payment(first,'AMOUNT-CHECK');
await test('Partial payments and wrong currencies do not mark an order paid or add days',async()=>{
 await user(A);for(const change of [{amount:99},{currency:'CNY'}]){const r=await command({...mismatch,request:id(),...change});check(!r.succeeded&&r.code==='PAYMENT_AMOUNT_MISMATCH');}
 check((await get(first)).status==='pending');await raw();check((await q('select count(*)::int n from ncs_private.order_payments'))[0].n===0);
});
const payFirst=payment(first,'TX-ONE');let expiry;
await test('Verified exact payment records money, actor and subscription grant atomically',async()=>{
 await user(A);const r=await command(payFirst);check(r.succeeded&&r.applied&&r.order.status==='paid'&&r.order.fulfilled_at!==null&&r.order.fulfillment_code===null);
 check(r.order.payment_reference==='TX-ONE'&&r.order.paid_by_email==='admin@example.invalid');await user(B);const s=await rpc('ncs_my_subscription');check(s.status==='active');expiry=s.expires_at;
});
await test('Lost-response retries do not duplicate payment or subscription days',async()=>{
 await user(A);const r=await command(payFirst);check(r.succeeded&&!r.applied);await user(B);check((await rpc('ncs_my_subscription')).expires_at===expiry);
 await raw();check((await q('select count(*)::int n from ncs_private.order_payments where order_id=$1',[first.id]))[0].n===1);
});
await test('The same verified transaction under a new request is a no-op for the same paid order',async()=>{
 await user(A);const r=await command({...payFirst,request:id()});check(r.succeeded&&!r.applied);await user(B);check((await rpc('ncs_my_subscription')).expires_at===expiry);
});
const second=await create(draft(B,2));
await test('A bank/source transaction reference cannot fund two orders',async()=>{
 await user(A);const r=await command(payment(second,'tx - one'));check(!r.succeeded&&r.code==='PAYMENT_REFERENCE_USED');check((await get(second)).status==='pending');
});
await test('Changing a paid order to another transaction is rejected',async()=>{
 await user(A);const r=await command(payment(first,'TX-DIFFERENT'));check(!r.succeeded&&r.code==='ORDER_ALREADY_PAID');
});
await test('Customer order data hides operator/source/reference/internal-note information',async()=>{
 await user(B);const row=await rpc('ncs_my_order',[first.id]);for(const k of ['created_by_email','paid_by_email','payment_source','payment_reference','payment_note','cancelled_by_email','cancel_note'])check(row[k]===null,k);
 check(row.note===first.note&&row.status==='paid'&&row.fulfilled_at!==null);
});
await test('Commands are resolved only by the operator who submitted them',async()=>{
 await user(A);check((await rpc('ncs_platform_order_command_status',[payFirst.request])).found);
 await raw();await q('insert into ncs_private.platform_admins(user_id) values($1)',[C]);await user(C);check(!(await rpc('ncs_platform_order_command_status',[payFirst.request])).found);
 await raw();await q('delete from ncs_private.platform_admins where user_id=$1',[C]);await user(B);await denied(()=>rpc('ncs_platform_order_command_status',[payFirst.request]),'ADMIN_REQUIRED');
});
const pending=await create(draft()),cancel=action(pending,'cancel');
await test('Cancelling an unpaid order records the actor/reason without changing subscription time',async()=>{
 await user(A);const r=await command(cancel);check(r.succeeded&&r.applied&&r.order.status==='cancelled'&&r.order.cancelled_by_email==='admin@example.invalid');
 check(!(await command({...cancel,request:id()})).applied);await user(B);check((await rpc('ncs_my_subscription')).expires_at===expiry);
});
await test('A cancelled order cannot accept a payment',async()=>{await user(A);const r=await command(payment(pending));check(!r.succeeded&&r.code==='ORDER_CANCELLED');});
await test('A paid order cannot be cancelled as a pretend refund',async()=>{await user(A);const r=await command(action(first,'cancel'));check(!r.succeeded&&r.code==='ORDER_ALREADY_PAID');});
await test('An unpaid order cannot be fulfilled',async()=>{await user(A);const r=await command(action(second,'fulfill'));check(!r.succeeded&&r.code==='ORDER_NOT_PAID');});
let suspendedPay=payment(second,'TX-SUSPENDED');
await test('A payment received for a suspended customer remains recorded while activation is held',async()=>{
 await user(A);await rpc('ncs_platform_change_subscription',[B,id(),'set_suspended',null,null,true,'Fixture suspension',false]);
 const r=await command(suspendedPay);check(r.succeeded&&r.applied&&r.order.status==='paid'&&r.order.paid_at!==null&&r.order.fulfilled_at===null&&r.order.fulfillment_code==='SUBSCRIPTION_SUSPENDED');
 await user(B);const s=await rpc('ncs_my_subscription');check(s.status==='suspended'&&s.expires_at===expiry);
});
await test('Repeated fulfilment while suspended does not remove the suspension or lose payment',async()=>{
 await user(A);const r=await command(action(second,'fulfill'));check(r.succeeded&&!r.applied&&r.order.status==='paid'&&r.order.fulfilled_at===null);
});
await test('Resuming does not silently fulfil a held paid order or reinterpret its old receipt',async()=>{
 await user(A);await rpc('ncs_platform_change_subscription',[B,id(),'set_suspended',null,null,false,'Fixture resume',false]);
 const r=await command(suspendedPay);check(!r.applied&&r.order.fulfilled_at===null);await user(B);check((await rpc('ncs_my_subscription')).expires_at===expiry);
});
const fulfill=action(second,'fulfill');
await test('An explicit fulfilment after resume grants exactly the purchased days once',async()=>{
 await user(A);const r=await command(fulfill);check(r.succeeded&&r.applied&&r.order.fulfilled_at!==null);
 await user(B);const s=await rpc('ncs_my_subscription');check(Date.parse(s.expires_at)-Date.parse(expiry)===2*86400000);expiry=s.expires_at;
 await user(A);check(!(await command(fulfill)).applied&&!(await command(action(second,'fulfill'))).applied);await user(B);check((await rpc('ncs_my_subscription')).expires_at===expiry);
});
const cancelledDraft=draft();
await test('Cancelling an unconfirmed create request prevents a late retry from creating an order',async()=>{
 await user(A);const r=await command(cancelledDraft,true);check(!r.succeeded&&r.code==='ORDER_COMMAND_CANCELLED');check(!(await command(cancelledDraft)).succeeded);await denied(()=>get(cancelledDraft),'ORDER_UNAVAILABLE');
});
await test('Cancel after completed payment returns the receipt instead of rolling back money',async()=>{
 await user(A);const r=await command(payFirst,true);check(r.succeeded&&!r.applied&&r.order.status==='paid');
});
await test('Business rejection stays terminal even if conditions later change',async()=>{
 await user(A);const o=await create(draft());const rejected=action(o,'fulfill');check(!(await command(rejected)).succeeded);await command(payment(o));
 const r=await command(rejected);check(!r.succeeded&&r.code==='ORDER_NOT_PAID');
});
await test('Test payments are identifiable and separate from non-test financial records',async()=>{
 const real=await create(draft(C,1,false));await user(A);const r=await command(payment(real,'TX-ONE'));check(r.succeeded&&!r.order.is_test);
 await raw();check((await q('select count(*)::int n from ncs_private.order_payments where not is_test'))[0].n===1);
});
await test('A different receiving source may have the same external reference without collision',async()=>{
 const o=await create(draft());await user(A);const r=await command({...payment(o,'TX-ONE'),source:'BANK_OTHER'});check(r.succeeded);
});
await test('Payment references are normalized and reject invisible/control characters',async()=>{
 await user(A);await denied(()=>command({...payment(draft()),reference:'bad\nref'}),'ORDER_INPUT_INVALID');await denied(()=>command({...payment(draft()),source:'bank with spaces'}),'ORDER_INPUT_INVALID');
});
await test('History includes operator actions, rejected decisions and private reasons in server time',async()=>{
 await user(A);const rows=await rpc('ncs_platform_order_history',[second.id,100]);check(rows.some(r=>r.kind==='confirm_payment'&&r.actor_email==='admin@example.invalid')&&rows.some(r=>r.request_id===fulfill.request&&r.applied));
});
await test('Admin revocation immediately blocks reads and writes with an existing JWT identity',async()=>{
 await raw();await q('update ncs_private.platform_admins set enabled=false where user_id=$1',[A]);await user(A);await denied(()=>rpc('ncs_platform_orders'),'ADMIN_REQUIRED');await denied(()=>command(draft()),'ADMIN_REQUIRED');
 await raw();await q('update ncs_private.platform_admins set enabled=true where user_id=$1',[A]);
});
await test('An unexpected grant failure rolls back the unconfirmed payment and keeps the order pending',async()=>{
 const o=await create(draft());await raw();await db.exec(`create or replace function ncs_private.grant_subscription(p_owner uuid,p_request_id uuid,p_days integer,p_plan text,p_note text,p_actor uuid) returns jsonb language plpgsql security definer set search_path='' as $$begin raise exception 'UNEXPECTED_FIXTURE';end$$;`);
 await user(A);await denied(()=>command(payment(o)),'UNEXPECTED_FIXTURE');await raw();check((await q('select count(*)::int n from ncs_private.order_payments where order_id=$1',[o.id]))[0].n===0);check((await q('select status from ncs_private.orders where id=$1',[o.id]))[0].status==='pending');
 await db.exec(await readFile(path.join(root,'supabase/migrations/'+names[2]),'utf8'));
});
await test('Reapplying the order migration preserves financial records and command history',async()=>{
 await raw();const n=(await q('select count(*)::int n from ncs_private.order_payments'))[0].n;await db.exec(await readFile(path.join(root,'supabase/migrations/'+names[4]),'utf8'));check((await q('select count(*)::int n from ncs_private.order_payments'))[0].n===n);
});
const out=path.join(root,'validation/manual-orders-20261030');await mkdir(out,{recursive:true});await writeFile(path.join(out,'sql-orders.json'),JSON.stringify({passed,failed,scope:'Actual PostgreSQL/PGlite, one session and fixture Auth; not hosted Supabase, actual banking, concurrency or tax-invoice acceptance',results},null,2)+'\n');
console.log(`TOTAL ${passed} passed; ${failed} failed`);await db.close();process.exit(failed?1:0);
