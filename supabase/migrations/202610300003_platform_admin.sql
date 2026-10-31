-- NCS Connect: platform administrator console. Requires migrations 001 and 002.
-- No administrator is assigned automatically; bootstrap is a separate SQL action.
begin;
create table if not exists ncs_private.platform_admins (
 user_id uuid primary key references auth.users(id),
 enabled boolean not null default true,
 created_at timestamptz not null default clock_timestamp()
);
create table if not exists ncs_private.admin_commands (
 request_id uuid primary key,
 actor_id uuid not null references auth.users(id),
 owner_id uuid not null,
 operation jsonb not null,
 result jsonb not null,
 created_at timestamptz not null default clock_timestamp()
);
create index if not exists ncs_admin_commands_customer on ncs_private.admin_commands(owner_id,created_at desc);
alter table ncs_private.platform_admins enable row level security;
alter table ncs_private.admin_commands enable row level security;
alter table ncs_private.subscription_events add column if not exists actor_id uuid references auth.users(id);
revoke all on ncs_private.platform_admins,ncs_private.admin_commands from public,anon,authenticated,service_role;

create or replace function ncs_private.require_platform_admin() returns uuid
language plpgsql security definer set search_path='' as $$
begin
 if auth.role() is distinct from 'authenticated' or auth.uid() is null then
  raise exception 'ADMIN_REQUIRED' using errcode='42501';
 end if;
 perform 1 from ncs_private.platform_admins where user_id=auth.uid() and enabled for share;
 if not found then raise exception 'ADMIN_REQUIRED' using errcode='42501'; end if;
 return auth.uid();
end $$;

create or replace function public.ncs_platform_access() returns jsonb
language plpgsql security definer set search_path='' as $$
begin
 if auth.role() is distinct from 'authenticated' or auth.uid() is null then
  raise exception 'NOT_ALLOWED' using errcode='42501';
 end if;
 return jsonb_build_object('is_admin',exists(select 1 from ncs_private.platform_admins where user_id=auth.uid() and enabled));
end $$;

create or replace function ncs_private.admin_customer(p_owner uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
begin
 return (select jsonb_build_object('id',u.id,'email',coalesce(u.email,''),'created_at',u.created_at,
  'subscription',ncs_private.subscription_snapshot(u.id)) from auth.users u where u.id=p_owner);
end $$;

create or replace function public.ncs_platform_customers(p_search text default '',p_after uuid default null,p_limit integer default 50) returns jsonb
language plpgsql security definer set search_path='' as $$
declare items jsonb; has_more boolean; next_id uuid;
begin
 perform ncs_private.require_platform_admin();
 if p_search is null or length(p_search)>200 or p_limit is null or p_limit not between 1 and 100 then
  raise exception 'CUSTOMER_INPUT_INVALID';
 end if;
 with picked as materialized (
  select u.id from auth.users u where (p_after is null or u.id>p_after)
   and (btrim(p_search)='' or strpos(lower(coalesce(u.email,'')),lower(btrim(p_search)))>0)
  order by u.id limit p_limit+1
 ), visible as materialized (select id from picked order by id limit p_limit)
 select coalesce((select jsonb_agg(ncs_private.admin_customer(v.id) order by v.id) from visible v),'[]'::jsonb),
  (select count(*)>p_limit from picked), (select id from visible order by id desc limit 1)
 into items,has_more,next_id;
 return jsonb_build_object('items',items,'next_cursor',case when has_more then next_id else null end);
end $$;

create or replace function public.ncs_platform_customer(p_owner uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
declare result jsonb;
begin
 perform ncs_private.require_platform_admin();
 result:=ncs_private.admin_customer(p_owner);
 if result is null then raise exception 'CUSTOMER_NOT_FOUND'; end if;
 return result;
end $$;

-- Internal shared business functions follow. Public service RPCs retain their
-- original signatures, permissions, behavior and idempotency keys.
create or replace function ncs_private.grant_subscription(p_owner uuid,p_request_id uuid,p_days integer,p_plan text,p_note text,p_actor uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
declare s public.ncs_subscriptions; e ncs_private.subscription_events; t timestamptz; next_expiry timestamptz;
begin
 if p_owner is null or p_request_id is null or p_request_id='00000000-0000-0000-0000-000000000000'::uuid
  or p_days is null or p_days not between 1 and 3650 or p_plan is null or p_plan !~ '^[a-z][a-z0-9_-]{0,39}$'
  or p_note is null or length(btrim(p_note)) not between 1 and 500 then raise exception 'SUBSCRIPTION_INPUT_INVALID'; end if;
 perform pg_advisory_xact_lock(hashtextextended('ncs.subscription.request.'||p_request_id::text,0));
 perform pg_advisory_xact_lock(hashtextextended('ncs.subscription.owner.'||p_owner::text,0));
 if exists(select 1 from ncs_private.admin_commands where request_id=p_request_id and actor_id is distinct from p_actor) then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
 select * into e from ncs_private.subscription_events where request_id=p_request_id;
 if found then
  if e.actor_id is distinct from p_actor then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
  if e.owner_id<>p_owner or e.action<>'grant' or e.days is distinct from p_days
   or e.plan_code is distinct from p_plan or e.note<>btrim(p_note) then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
  return jsonb_build_object('applied',false,'subscription',ncs_private.subscription_snapshot(p_owner));
 end if;
 if not exists(select 1 from auth.users where id=p_owner) then raise exception 'CUSTOMER_NOT_FOUND'; end if;
 select * into s from public.ncs_subscriptions where owner_id=p_owner for update;
 if found and s.suspended then raise exception 'SUBSCRIPTION_SUSPENDED'; end if;
 t:=clock_timestamp();
 -- Exact periods of 24 hours in UTC; not calendar months, not the PC clock.
 next_expiry:=greatest(coalesce(s.expires_at,t),t)+p_days*interval '24 hours';
 insert into public.ncs_subscriptions(owner_id,plan_code,expires_at) values(p_owner,p_plan,next_expiry)
 on conflict(owner_id) do update set plan_code=excluded.plan_code,expires_at=excluded.expires_at,updated_at=t;
 insert into ncs_private.subscription_events(request_id,owner_id,action,days,plan_code,note,expires_before,expires_after,actor_id)
 values(p_request_id,p_owner,'grant',p_days,p_plan,btrim(p_note),s.expires_at,next_expiry,p_actor);
 return jsonb_build_object('applied',true,'subscription',ncs_private.subscription_snapshot(p_owner));
end $$;

create or replace function public.ncs_admin_grant_subscription(
 p_owner uuid,p_request_id uuid,p_days integer,p_plan text,p_note text) returns jsonb
language plpgsql security definer set search_path='' as $$
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 return ncs_private.grant_subscription(p_owner,p_request_id,p_days,p_plan,p_note,null);
end $$;

create or replace function ncs_private.set_subscription_suspended(p_owner uuid,p_request_id uuid,p_suspended boolean,p_note text,p_actor uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
declare s public.ncs_subscriptions; e ncs_private.subscription_events; v_action text;
begin
 if p_owner is null or p_request_id is null or p_request_id='00000000-0000-0000-0000-000000000000'::uuid
  or p_suspended is null or p_note is null or length(btrim(p_note)) not between 1 and 500 then raise exception 'SUBSCRIPTION_INPUT_INVALID'; end if;
 v_action:=case when p_suspended then 'suspend' else 'resume' end;
 perform pg_advisory_xact_lock(hashtextextended('ncs.subscription.request.'||p_request_id::text,0));
 perform pg_advisory_xact_lock(hashtextextended('ncs.subscription.owner.'||p_owner::text,0));
 if exists(select 1 from ncs_private.admin_commands where request_id=p_request_id and actor_id is distinct from p_actor) then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
 select * into e from ncs_private.subscription_events where request_id=p_request_id;
 if found then
  if e.actor_id is distinct from p_actor then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
  if e.owner_id<>p_owner or e.action<>v_action or e.note<>btrim(p_note) then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
  return jsonb_build_object('applied',false,'subscription',ncs_private.subscription_snapshot(p_owner));
 end if;
 select * into s from public.ncs_subscriptions where owner_id=p_owner for update;
 if not found then raise exception 'SUBSCRIPTION_REQUIRED'; end if;
 update public.ncs_subscriptions set suspended=p_suspended,updated_at=clock_timestamp() where owner_id=p_owner;
 insert into ncs_private.subscription_events(request_id,owner_id,action,note,expires_before,expires_after,actor_id)
 values(p_request_id,p_owner,v_action,btrim(p_note),s.expires_at,s.expires_at,p_actor);
 return jsonb_build_object('applied',true,'subscription',ncs_private.subscription_snapshot(p_owner));
end $$;

create or replace function public.ncs_admin_set_subscription_suspended(
 p_owner uuid,p_request_id uuid,p_suspended boolean,p_note text) returns jsonb
language plpgsql security definer set search_path='' as $$
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 return ncs_private.set_subscription_suspended(p_owner,p_request_id,p_suspended,p_note,null);
end $$;

create or replace function public.ncs_platform_change_subscription(p_owner uuid,p_request_id uuid,p_kind text,
 p_days integer,p_plan text,p_suspended boolean,p_note text,p_cancel boolean default false) returns jsonb
language plpgsql security definer set search_path='' as $$
declare actor uuid; command ncs_private.admin_commands; operation jsonb; outcome jsonb; value jsonb; reason text;
begin
 actor:=ncs_private.require_platform_admin();
 if p_owner is null or p_request_id is null or p_request_id='00000000-0000-0000-0000-000000000000'::uuid
  or p_kind is null or p_kind not in ('grant','set_suspended') or p_note is null
  or length(btrim(p_note)) not between 1 and 500 or p_cancel is null then raise exception 'CUSTOMER_INPUT_INVALID'; end if;
 operation:=jsonb_build_object('kind',p_kind,'days',p_days,'plan_code',p_plan,'suspended',p_suspended,'note',btrim(p_note));
 perform pg_advisory_xact_lock(hashtextextended('ncs.subscription.request.'||p_request_id::text,0));
 select * into command from ncs_private.admin_commands where request_id=p_request_id;
 if found then
  if command.actor_id<>actor or command.owner_id<>p_owner or command.operation<>operation then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
  return command.result||jsonb_build_object('applied',false);
 end if;
 if p_cancel then
  outcome:=jsonb_build_object('applied',false,'succeeded',false,'code','ADMIN_CHANGE_CANCELLED','subscription',null);
 else
  begin
   if p_kind='grant' then
    if p_suspended is not null then raise exception 'SUBSCRIPTION_INPUT_INVALID'; end if;
    value:=ncs_private.grant_subscription(p_owner,p_request_id,p_days,p_plan,btrim(p_note),actor);
   else
    if p_days is not null or p_plan is not null then raise exception 'SUBSCRIPTION_INPUT_INVALID'; end if;
    value:=ncs_private.set_subscription_suspended(p_owner,p_request_id,p_suspended,btrim(p_note),actor);
   end if;
   outcome:=jsonb_build_object('applied',(value->>'applied')::boolean,'succeeded',true,'code',null,'subscription',value->'subscription');
  exception when sqlstate 'P0001' then
   get stacked diagnostics reason=message_text;
   if reason not in ('SUBSCRIPTION_REQUIRED','SUBSCRIPTION_SUSPENDED','SUBSCRIPTION_INPUT_INVALID','CUSTOMER_NOT_FOUND','IDEMPOTENCY_MISMATCH') then raise; end if;
   outcome:=jsonb_build_object('applied',false,'succeeded',false,'code',reason,'subscription',null);
  end;
 end if;
 insert into ncs_private.admin_commands(request_id,actor_id,owner_id,operation,result)
 values(p_request_id,actor,p_owner,operation,outcome);
 return outcome;
end $$;

create or replace function public.ncs_platform_change_status(p_request_id uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
declare actor uuid; command ncs_private.admin_commands;
begin
 actor:=ncs_private.require_platform_admin();
 select * into command from ncs_private.admin_commands where request_id=p_request_id and actor_id=actor;
 if not found then return jsonb_build_object('found',false,'customer_id',null,'result',null); end if;
 return jsonb_build_object('found',true,'customer_id',command.owner_id,'result',command.result||jsonb_build_object('applied',false));
end $$;

create or replace function public.ncs_platform_customer_history(p_owner uuid,p_limit integer default 50) returns jsonb
language plpgsql security definer set search_path='' as $$
declare result jsonb;
begin
 perform ncs_private.require_platform_admin();
 if p_limit is null or p_limit not between 1 and 100 then raise exception 'CUSTOMER_INPUT_INVALID'; end if;
 if not exists(select 1 from auth.users where id=p_owner) then raise exception 'CUSTOMER_NOT_FOUND'; end if;
 with events as (
  select c.request_id,c.actor_id,c.created_at,
   case when c.result->>'code'='ADMIN_CHANGE_CANCELLED' then 'cancel'
    when c.operation->>'kind'='grant' then 'grant'
    when (c.operation->>'suspended')::boolean then 'suspend' else 'resume' end as action,
   (c.operation->>'days')::integer as days,c.operation->>'plan_code' as plan_code,c.operation->>'note' as note,
   (c.result->>'succeeded')::boolean as succeeded,c.result->>'code' as code,e.expires_before,e.expires_after
  from ncs_private.admin_commands c left join ncs_private.subscription_events e using(request_id) where c.owner_id=p_owner
  union all
  select e.request_id,e.actor_id,e.created_at,e.action,e.days,e.plan_code,e.note,true,null,e.expires_before,e.expires_after
  from ncs_private.subscription_events e where e.owner_id=p_owner
   and not exists(select 1 from ncs_private.admin_commands c where c.request_id=e.request_id)
 ), recent as (select * from events order by created_at desc,request_id limit p_limit)
 select coalesce(jsonb_agg(jsonb_build_object('request_id',e.request_id,'actor_id',e.actor_id,'actor_email',u.email,
  'created_at',e.created_at,'action',e.action,'days',e.days,'plan_code',e.plan_code,'note',e.note,'succeeded',e.succeeded,
  'code',e.code,'expires_before',e.expires_before,'expires_after',e.expires_after) order by e.created_at desc,e.request_id),'[]'::jsonb)
 into result from recent e left join auth.users u on u.id=e.actor_id;
 return result;
end $$;

revoke all on function ncs_private.require_platform_admin(),ncs_private.admin_customer(uuid),
 ncs_private.grant_subscription(uuid,uuid,integer,text,text,uuid),
 ncs_private.set_subscription_suspended(uuid,uuid,boolean,text,uuid) from public,anon,authenticated,service_role;
revoke all on function public.ncs_platform_access(),public.ncs_platform_customers(text,uuid,integer),public.ncs_platform_customer(uuid),
 public.ncs_platform_change_subscription(uuid,uuid,text,integer,text,boolean,text,boolean),public.ncs_platform_change_status(uuid),
 public.ncs_platform_customer_history(uuid,integer) from public,anon,authenticated,service_role;
grant execute on function public.ncs_platform_access(),public.ncs_platform_customers(text,uuid,integer),public.ncs_platform_customer(uuid),
 public.ncs_platform_change_subscription(uuid,uuid,text,integer,text,boolean,text,boolean),public.ncs_platform_change_status(uuid),
 public.ncs_platform_customer_history(uuid,integer) to authenticated;
notify pgrst,'reload schema';
commit;
select 'platform-admin-v1' as component,
 to_regprocedure('public.ncs_platform_access()') is not null as admin_access_ready,
 to_regprocedure('public.ncs_platform_customers(text,uuid,integer)') is not null as customer_list_ready,
 to_regprocedure('public.ncs_platform_change_subscription(uuid,uuid,text,integer,text,boolean,text,boolean)') is not null as subscription_actions_ready;
