-- NCS Connect manual orders. Requires 001 -> 002 -> 003 -> 004.
-- No prices, orders, payments or grants are seeded by this migration.
begin;
create table if not exists ncs_private.orders (
 id uuid primary key,
 owner_id uuid not null references auth.users(id),
 created_by uuid not null references auth.users(id),
 created_at timestamptz not null default clock_timestamp(),
 plan_code text not null check(plan_code ~ '^[a-z][a-z0-9_-]{0,39}$'),
 days integer not null check(days between 1 and 3650),
 amount_minor bigint not null check(amount_minor between 1 and 1000000000000),
 currency text not null check(currency in ('USD','CNY','VND','EUR','GBP','JPY')),
 is_test boolean not null,
 note text not null check(length(btrim(note)) between 1 and 500),
 status text not null default 'pending' check(status in ('pending','paid','cancelled')),
 fulfillment_request_id uuid not null unique default gen_random_uuid(),
 fulfilled_at timestamptz,
 fulfillment_code text,
 cancelled_by uuid references auth.users(id),
 cancelled_at timestamptz,
 cancel_note text,
 check(fulfilled_at is null or status='paid'),
 check((status='cancelled')=(cancelled_at is not null))
);
create index if not exists ncs_order_customer on ncs_private.orders(owner_id,id);
create table if not exists ncs_private.order_payments (
 order_id uuid primary key references ncs_private.orders(id),
 actor_id uuid not null references auth.users(id),
 recorded_at timestamptz not null default clock_timestamp(),
 amount_minor bigint not null check(amount_minor between 1 and 1000000000000),
 currency text not null check(currency in ('USD','CNY','VND','EUR','GBP','JPY')),
 is_test boolean not null,
 source text not null,
 reference text not null,
 note text not null check(length(btrim(note)) between 1 and 500),
 unique(is_test,source,reference)
);
create table if not exists ncs_private.order_commands (
 request_id uuid primary key,
 actor_id uuid not null references auth.users(id),
 order_id uuid not null,
 operation jsonb not null,
 result jsonb not null,
 created_at timestamptz not null default clock_timestamp()
);
create index if not exists ncs_order_history on ncs_private.order_commands(order_id,created_at desc);
alter table ncs_private.orders enable row level security;
alter table ncs_private.order_payments enable row level security;
alter table ncs_private.order_commands enable row level security;
revoke all on ncs_private.orders,ncs_private.order_payments,ncs_private.order_commands from public,anon,authenticated,service_role;

create or replace function ncs_private.order_view(p_id uuid,p_admin boolean) returns jsonb
language sql security definer set search_path='' as $$
 select jsonb_build_object('id',o.id,'customer_id',o.owner_id,'customer_email',coalesce(buyer.email,''),
 'order_number','NCS-'||upper(replace(o.id::text,'-','')),'created_at',o.created_at,
 'created_by_email',case when p_admin then issuer.email else null end,
 'plan_code',o.plan_code,'days',o.days,'amount_minor',o.amount_minor,'currency',o.currency,'is_test',o.is_test,
 'note',o.note,'status',o.status,'paid_at',p.recorded_at,'fulfilled_at',o.fulfilled_at,'fulfillment_code',o.fulfillment_code,
 'payment_source',case when p_admin then p.source else null end,
 'payment_reference',case when p_admin then p.reference else null end,
 'payment_note',case when p_admin then p.note else null end,
 'paid_by_email',case when p_admin then cashier.email else null end,
 'cancelled_at',o.cancelled_at,'cancelled_by_email',case when p_admin then canceller.email else null end,
 'cancel_note',case when p_admin then o.cancel_note else null end,'server_time',clock_timestamp())
 from ncs_private.orders o join auth.users buyer on buyer.id=o.owner_id join auth.users issuer on issuer.id=o.created_by
 left join ncs_private.order_payments p on p.order_id=o.id left join auth.users cashier on cashier.id=p.actor_id
 left join auth.users canceller on canceller.id=o.cancelled_by where o.id=p_id
$$;

create or replace function ncs_private.fulfill_order(p_id uuid,p_actor uuid) returns boolean
language plpgsql security definer set search_path='' as $$
declare o ncs_private.orders; value jsonb; reason text;
begin
 select * into o from ncs_private.orders where id=p_id for update;
 if not found then raise exception 'ORDER_UNAVAILABLE'; end if;
 if o.status<>'paid' then raise exception 'ORDER_NOT_PAID'; end if;
 if o.fulfilled_at is not null then return false; end if;
 begin
  value:=ncs_private.grant_subscription(o.owner_id,o.fulfillment_request_id,o.days,o.plan_code,
   case when o.is_test then 'TEST order ' else 'Order ' end||o.id::text,p_actor);
  update ncs_private.orders set fulfilled_at=clock_timestamp(),fulfillment_code=null where id=p_id;
  return (value->>'applied')::boolean;
 exception when sqlstate 'P0001' then
  get stacked diagnostics reason=message_text;
  if reason not in ('SUBSCRIPTION_SUSPENDED','IDEMPOTENCY_MISMATCH','CUSTOMER_NOT_FOUND') then raise; end if;
  -- Financial receipt survives a business-level activation block. No auto-resume.
  update ncs_private.orders set fulfillment_code=reason where id=p_id;
  return false;
 end;
end $$;

create or replace function public.ncs_platform_order_command(p_request_id uuid,p_order_id uuid,p_kind text,
 p_customer uuid default null,p_days integer default null,p_plan text default null,p_amount_minor bigint default null,
 p_currency text default null,p_note text default null,p_source text default null,p_reference text default null,
 p_test boolean default null,p_cancel boolean default false) returns jsonb
language plpgsql security definer set search_path='' as $$
declare actor uuid; command ncs_private.order_commands; o ncs_private.orders; payment ncs_private.order_payments;
 operation jsonb; outcome jsonb; reason text; changed boolean:=false; source_id text; reference_id text;
begin
 actor:=ncs_private.require_platform_admin();
 if p_request_id is null or p_order_id is null or p_request_id='00000000-0000-0000-0000-000000000000'::uuid
  or p_order_id='00000000-0000-0000-0000-000000000000'::uuid or p_kind is null or p_kind not in ('create','confirm_payment','cancel','fulfill')
  or p_note is null or length(btrim(p_note)) not between 1 and 500 or p_cancel is null then raise exception 'ORDER_INPUT_INVALID'; end if;
 if p_kind='create' then
  if p_customer is null or p_customer='00000000-0000-0000-0000-000000000000'::uuid or p_days is null or p_days not between 1 and 3650
   or p_plan is null or p_plan !~ '^[a-z][a-z0-9_-]{0,39}$' or p_amount_minor is null or p_amount_minor not between 1 and 1000000000000
   or p_currency is null or p_currency not in ('USD','CNY','VND','EUR','GBP','JPY') or p_test is null
   or p_source is not null or p_reference is not null then raise exception 'ORDER_INPUT_INVALID'; end if;
 elsif p_kind='confirm_payment' then
  if p_customer is not null or p_days is not null or p_plan is not null or p_test is not null
   or p_amount_minor is null or p_amount_minor not between 1 and 1000000000000
   or p_currency is null or p_currency not in ('USD','CNY','VND','EUR','GBP','JPY')
   or p_source is null or p_reference is null or length(p_source)>80 or length(p_reference)>120 then raise exception 'ORDER_INPUT_INVALID'; end if;
  source_id:=upper(btrim(p_source));reference_id:=upper(replace(btrim(p_reference),' ',''));
  if source_id !~ '^[A-Z0-9][A-Z0-9_.:/-]{0,79}$' or length(reference_id) not between 1 and 120
   or reference_id !~ '^[!-~]+$' then raise exception 'ORDER_INPUT_INVALID'; end if;
 else
  if p_customer is not null or p_days is not null or p_plan is not null or p_amount_minor is not null
   or p_currency is not null or p_test is not null or p_source is not null or p_reference is not null then raise exception 'ORDER_INPUT_INVALID'; end if;
 end if;
 operation:=jsonb_build_object('kind',p_kind,'customer_id',p_customer,'days',p_days,'plan_code',p_plan,'amount_minor',p_amount_minor,
  'currency',p_currency,'note',btrim(p_note),'source',source_id,'reference',reference_id,'is_test',p_test);
 perform pg_advisory_xact_lock(hashtextextended('ncs.order.command.'||p_request_id::text,0));
 select * into command from ncs_private.order_commands where request_id=p_request_id;
 if found then
  if command.actor_id<>actor or command.order_id<>p_order_id or command.operation<>operation then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
  return command.result||jsonb_build_object('applied',false);
 end if;
 if p_cancel then
  outcome:=jsonb_build_object('applied',false,'succeeded',false,'code','ORDER_COMMAND_CANCELLED','order',null);
 else
  begin
   -- Also serializes an absent order row during creation.
   perform pg_advisory_xact_lock(hashtextextended('ncs.order.id.'||p_order_id::text,0));
   select * into o from ncs_private.orders where id=p_order_id for update;
   if p_kind='create' then
    if found then raise exception 'ORDER_ALREADY_EXISTS'; end if;
    if not exists(select 1 from auth.users where id=p_customer) then raise exception 'CUSTOMER_NOT_FOUND'; end if;
    insert into ncs_private.orders(id,owner_id,created_by,plan_code,days,amount_minor,currency,is_test,note)
    values(p_order_id,p_customer,actor,p_plan,p_days,p_amount_minor,p_currency,p_test,btrim(p_note));changed:=true;
   else
    if not found then raise exception 'ORDER_UNAVAILABLE'; end if;
    if p_kind='confirm_payment' then
     if o.status='cancelled' then raise exception 'ORDER_CANCELLED'; end if;
     if o.amount_minor<>p_amount_minor or o.currency<>p_currency then raise exception 'PAYMENT_AMOUNT_MISMATCH'; end if;
     select * into payment from ncs_private.order_payments where order_id=p_order_id;
     if found then
      if payment.source<>source_id or payment.reference<>reference_id then raise exception 'ORDER_ALREADY_PAID'; end if;
     else
      perform pg_advisory_xact_lock(hashtextextended('ncs.order.payment.'||o.is_test::text||'.'||source_id||'.'||reference_id,0));
      if exists(select 1 from ncs_private.order_payments where is_test=o.is_test and source=source_id and reference=reference_id) then raise exception 'PAYMENT_REFERENCE_USED'; end if;
      insert into ncs_private.order_payments(order_id,actor_id,amount_minor,currency,is_test,source,reference,note)
      values(p_order_id,actor,p_amount_minor,p_currency,o.is_test,source_id,reference_id,btrim(p_note));
      update ncs_private.orders set status='paid' where id=p_order_id;
      perform ncs_private.fulfill_order(p_order_id,actor);changed:=true;
     end if;
    elsif p_kind='cancel' then
     if o.status='paid' then raise exception 'ORDER_ALREADY_PAID'; end if;
     if o.status<>'cancelled' then
      update ncs_private.orders set status='cancelled',cancelled_by=actor,cancelled_at=clock_timestamp(),cancel_note=btrim(p_note) where id=p_order_id;changed:=true;
     end if;
    else
     changed:=ncs_private.fulfill_order(p_order_id,actor);
    end if;
   end if;
   outcome:=jsonb_build_object('applied',changed,'succeeded',true,'code',null,'order',ncs_private.order_view(p_order_id,true));
  exception when sqlstate 'P0001' then
   get stacked diagnostics reason=message_text;
   if reason not in ('ORDER_ALREADY_EXISTS','ORDER_UNAVAILABLE','CUSTOMER_NOT_FOUND','ORDER_CANCELLED','ORDER_ALREADY_PAID','ORDER_NOT_PAID','PAYMENT_AMOUNT_MISMATCH','PAYMENT_REFERENCE_USED') then raise; end if;
   outcome:=jsonb_build_object('applied',false,'succeeded',false,'code',reason,'order',null);
  end;
 end if;
 insert into ncs_private.order_commands(request_id,actor_id,order_id,operation,result) values(p_request_id,actor,p_order_id,operation,outcome);
 return outcome;
end $$;

create or replace function public.ncs_platform_order_command_status(p_request_id uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
declare actor uuid; value jsonb;
begin
 actor:=ncs_private.require_platform_admin();
 select result||jsonb_build_object('applied',false) into value from ncs_private.order_commands where request_id=p_request_id and actor_id=actor;
 return jsonb_build_object('found',value is not null,'result',value);
end $$;

create or replace function public.ncs_platform_orders(p_customer uuid default null,p_after uuid default null,p_limit integer default 50) returns jsonb
language plpgsql security definer set search_path='' as $$
declare items jsonb; more boolean; cursor_id uuid;
begin
 perform ncs_private.require_platform_admin();
 if p_limit is null or p_limit not between 1 and 100 then raise exception 'ORDER_INPUT_INVALID'; end if;
 with picked as materialized(select id from ncs_private.orders where (p_customer is null or owner_id=p_customer) and (p_after is null or id>p_after) order by id limit p_limit+1),
 visible as materialized(select id from picked order by id limit p_limit)
 select coalesce((select jsonb_agg(ncs_private.order_view(id,true) order by id) from visible),'[]'::jsonb),
 (select count(*)>p_limit from picked),(select id from visible order by id desc limit 1) into items,more,cursor_id;
 return jsonb_build_object('items',items,'next_cursor',case when more then cursor_id else null end);
end $$;

create or replace function public.ncs_platform_order(p_id uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
declare result jsonb;
begin
 perform ncs_private.require_platform_admin();result:=ncs_private.order_view(p_id,true);
 if result is null then raise exception 'ORDER_UNAVAILABLE'; end if;return result;
end $$;

create or replace function public.ncs_my_orders(p_after uuid default null,p_limit integer default 50) returns jsonb
language plpgsql security definer set search_path='' as $$
declare items jsonb; more boolean; cursor_id uuid;
begin
 if auth.role() is distinct from 'authenticated' or auth.uid() is null then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 if p_limit is null or p_limit not between 1 and 100 then raise exception 'ORDER_INPUT_INVALID'; end if;
 with picked as materialized(select id from ncs_private.orders where owner_id=auth.uid() and (p_after is null or id>p_after) order by id limit p_limit+1),
 visible as materialized(select id from picked order by id limit p_limit)
 select coalesce((select jsonb_agg(ncs_private.order_view(id,false) order by id) from visible),'[]'::jsonb),
 (select count(*)>p_limit from picked),(select id from visible order by id desc limit 1) into items,more,cursor_id;
 return jsonb_build_object('items',items,'next_cursor',case when more then cursor_id else null end);
end $$;

create or replace function public.ncs_my_order(p_id uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
begin
 if auth.role() is distinct from 'authenticated' or auth.uid() is null then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 if not exists(select 1 from ncs_private.orders where id=p_id and owner_id=auth.uid()) then raise exception 'ORDER_UNAVAILABLE'; end if;
 return ncs_private.order_view(p_id,false);
end $$;

create or replace function public.ncs_platform_order_history(p_id uuid,p_limit integer default 50) returns jsonb
language plpgsql security definer set search_path='' as $$
declare value jsonb;
begin
 perform ncs_private.require_platform_admin();
 if p_limit is null or p_limit not between 1 and 100 then raise exception 'ORDER_INPUT_INVALID'; end if;
 if not exists(select 1 from ncs_private.orders where id=p_id) then raise exception 'ORDER_UNAVAILABLE'; end if;
 select coalesce(jsonb_agg(jsonb_build_object('request_id',c.request_id,'actor_email',u.email,'created_at',c.created_at,
  'kind',c.operation->>'kind','note',c.operation->>'note','succeeded',(c.result->>'succeeded')::boolean,
  'applied',(c.result->>'applied')::boolean,'code',c.result->>'code') order by c.created_at desc,c.request_id),'[]'::jsonb)
 into value from (select * from ncs_private.order_commands where order_id=p_id order by created_at desc,request_id limit p_limit)c
 left join auth.users u on u.id=c.actor_id;
 return value;
end $$;

revoke all on function ncs_private.order_view(uuid,boolean),ncs_private.fulfill_order(uuid,uuid) from public,anon,authenticated,service_role;
revoke all on function public.ncs_platform_order_command(uuid,uuid,text,uuid,integer,text,bigint,text,text,text,text,boolean,boolean),
 public.ncs_platform_order_command_status(uuid),public.ncs_platform_orders(uuid,uuid,integer),public.ncs_platform_order(uuid),
 public.ncs_my_orders(uuid,integer),public.ncs_my_order(uuid),public.ncs_platform_order_history(uuid,integer) from public,anon,authenticated,service_role;
grant execute on function public.ncs_platform_order_command(uuid,uuid,text,uuid,integer,text,bigint,text,text,text,text,boolean,boolean),
 public.ncs_platform_order_command_status(uuid),public.ncs_platform_orders(uuid,uuid,integer),public.ncs_platform_order(uuid),
 public.ncs_my_orders(uuid,integer),public.ncs_my_order(uuid),public.ncs_platform_order_history(uuid,integer) to authenticated;
notify pgrst,'reload schema';
commit;
select 'manual-orders-v1' as component,
 (select bool_and(relrowsecurity) from pg_class where oid in ('ncs_private.orders'::regclass,'ncs_private.order_payments'::regclass,'ncs_private.order_commands'::regclass)) as rls_enabled,
 to_regprocedure('public.ncs_platform_orders(uuid,uuid,integer)') is not null as admin_orders_ready,
 to_regprocedure('public.ncs_my_orders(uuid,integer)') is not null as customer_orders_ready;
