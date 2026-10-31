-- NCS Connect: manual subscription administration and server-side enforcement.
-- Run AFTER 202610270001_initial.sql. Does not drop customer data or grant a trial.
-- Re-applying this migration preserves subscription periods and audit events.
begin;

create table if not exists public.ncs_subscriptions (
 owner_id uuid primary key references auth.users(id),
 plan_code text not null check(plan_code ~ '^[a-z][a-z0-9_-]{0,39}$'),
 expires_at timestamptz not null,
 suspended boolean not null default false,
 created_at timestamptz not null default clock_timestamp(),
 updated_at timestamptz not null default clock_timestamp()
);
alter table public.ncs_subscriptions enable row level security;
drop policy if exists ncs_subscription_owner on public.ncs_subscriptions;
create policy ncs_subscription_owner on public.ncs_subscriptions for select to authenticated
 using(owner_id=(select auth.uid()));
revoke all on public.ncs_subscriptions from public,anon,authenticated;
grant select on public.ncs_subscriptions to authenticated;

create table if not exists ncs_private.subscription_events (
 request_id uuid primary key,
 owner_id uuid not null references auth.users(id),
 action text not null check(action in ('grant','suspend','resume')),
 days integer, plan_code text, note text not null,
 expires_before timestamptz, expires_after timestamptz,
 created_at timestamptz not null default clock_timestamp()
);
revoke all on ncs_private.subscription_events from public,anon,authenticated;

create or replace function ncs_private.subscription_snapshot(p_owner uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
declare s public.ncs_subscriptions; t timestamptz:=clock_timestamp(); v_status text;
begin
 select * into s from public.ncs_subscriptions where owner_id=p_owner;
 v_status:=case when not found then 'not_started' when s.suspended then 'suspended'
  when s.expires_at>t then 'active' else 'expired' end;
 return jsonb_build_object('status',v_status,'plan_code',s.plan_code,'expires_at',s.expires_at,
  'server_time',t,'can_connect',v_status='active','can_send',v_status='active');
end $$;

-- Called inside a transaction that queues/connects/claims; administrative
-- changes to this owner's row serialize with that transaction.
create or replace function ncs_private.require_subscription(p_owner uuid) returns void
language plpgsql security definer set search_path='' as $$
declare s public.ncs_subscriptions;
begin
 select * into s from public.ncs_subscriptions where owner_id=p_owner for share;
 if not found then raise exception 'SUBSCRIPTION_REQUIRED'; end if;
 if s.suspended then raise exception 'SUBSCRIPTION_SUSPENDED'; end if;
 if s.expires_at<=clock_timestamp() then raise exception 'SUBSCRIPTION_EXPIRED'; end if;
end $$;
revoke all on function ncs_private.subscription_snapshot(uuid),ncs_private.require_subscription(uuid)
 from public,anon,authenticated,service_role;

create or replace function public.ncs_my_subscription() returns jsonb
language plpgsql security definer set search_path='' as $$
begin
 if auth.role() is distinct from 'authenticated' or auth.uid() is null then
  raise exception 'NOT_ALLOWED' using errcode='42501';
 end if;
 return ncs_private.subscription_snapshot(auth.uid());
end $$;

-- Service-only operations. A request UUID is an idempotency key, not a license
-- key. No customer-callable operation can grant time or remove a suspension.
create or replace function public.ncs_admin_grant_subscription(
 p_owner uuid,p_request_id uuid,p_days integer,p_plan text,p_note text) returns jsonb
language plpgsql security definer set search_path='' as $$
declare s public.ncs_subscriptions; e ncs_private.subscription_events; t timestamptz; next_expiry timestamptz;
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 if p_owner is null or p_request_id is null or p_request_id='00000000-0000-0000-0000-000000000000'::uuid
  or p_days is null or p_days not between 1 and 3650 or p_plan is null or p_plan !~ '^[a-z][a-z0-9_-]{0,39}$'
  or p_note is null or length(btrim(p_note)) not between 1 and 500 then raise exception 'SUBSCRIPTION_INPUT_INVALID'; end if;
 perform pg_advisory_xact_lock(hashtextextended('ncs.subscription.request.'||p_request_id::text,0));
 perform pg_advisory_xact_lock(hashtextextended('ncs.subscription.owner.'||p_owner::text,0));
 select * into e from ncs_private.subscription_events where request_id=p_request_id;
 if found then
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
 insert into ncs_private.subscription_events(request_id,owner_id,action,days,plan_code,note,expires_before,expires_after)
 values(p_request_id,p_owner,'grant',p_days,p_plan,btrim(p_note),s.expires_at,next_expiry);
 return jsonb_build_object('applied',true,'subscription',ncs_private.subscription_snapshot(p_owner));
end $$;

create or replace function public.ncs_admin_set_subscription_suspended(
 p_owner uuid,p_request_id uuid,p_suspended boolean,p_note text) returns jsonb
language plpgsql security definer set search_path='' as $$
declare s public.ncs_subscriptions; e ncs_private.subscription_events; v_action text;
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 if p_owner is null or p_request_id is null or p_request_id='00000000-0000-0000-0000-000000000000'::uuid
  or p_suspended is null or p_note is null or length(btrim(p_note)) not between 1 and 500 then raise exception 'SUBSCRIPTION_INPUT_INVALID'; end if;
 v_action:=case when p_suspended then 'suspend' else 'resume' end;
 perform pg_advisory_xact_lock(hashtextextended('ncs.subscription.request.'||p_request_id::text,0));
 perform pg_advisory_xact_lock(hashtextextended('ncs.subscription.owner.'||p_owner::text,0));
 select * into e from ncs_private.subscription_events where request_id=p_request_id;
 if found then
  if e.owner_id<>p_owner or e.action<>v_action or e.note<>btrim(p_note) then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
  return jsonb_build_object('applied',false,'subscription',ncs_private.subscription_snapshot(p_owner));
 end if;
 select * into s from public.ncs_subscriptions where owner_id=p_owner for update;
 if not found then raise exception 'SUBSCRIPTION_REQUIRED'; end if;
 update public.ncs_subscriptions set suspended=p_suspended,updated_at=clock_timestamp() where owner_id=p_owner;
 insert into ncs_private.subscription_events(request_id,owner_id,action,note,expires_before,expires_after)
 values(p_request_id,p_owner,v_action,btrim(p_note),s.expires_at,s.expires_at);
 return jsonb_build_object('applied',true,'subscription',ncs_private.subscription_snapshot(p_owner));
end $$;

create or replace function public.ncs_register_connection(p_id uuid,p_owner uuid,p_name text,p_waba text,p_phone text,
 p_display text,p_verified text,p_app text,p_webhook text,p_cipher text,p_app_cipher text,p_verify_cipher text) returns jsonb
language plpgsql security definer set search_path='' as $$
declare existing public.ncs_connections; result public.ncs_connections;
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 perform ncs_private.require_subscription(p_owner);
 select * into existing from public.ncs_connections where phone_number_id=p_phone for update;
 if found then
  if existing.owner_id<>p_owner then raise exception 'ACCOUNT_ALREADY_CONNECTED'; end if;
  if existing.id<>p_id then raise exception 'CONNECTION_CHANGED_RETRY'; end if;
 end if;
 insert into ncs_private.apps(app_id,owner_id,secret_cipher,verify_cipher) values(p_app,p_owner,p_app_cipher,p_verify_cipher)
 on conflict(app_id) do update set secret_cipher=excluded.secret_cipher where ncs_private.apps.owner_id=excluded.owner_id;
 if not found then raise exception 'APP_ALREADY_OWNED'; end if;
 insert into public.ncs_connections(id,owner_id,display_name,waba_id,phone_number_id,display_phone_number,verified_name,app_id,webhook_status)
 values(p_id,p_owner,p_name,p_waba,p_phone,p_display,p_verified,p_app,p_webhook)
 on conflict(id) do update set display_name=excluded.display_name,webhook_status=excluded.webhook_status,
  display_phone_number=excluded.display_phone_number,verified_name=excluded.verified_name,app_id=excluded.app_id,enabled=true
 returning * into result;
 insert into ncs_private.credentials values(p_id,p_cipher)
 on conflict(connection_id) do update set token_cipher=excluded.token_cipher;
 return to_jsonb(result)-'owner_id'-'app_id'-'created_at';
end $$;

create or replace function public.ncs_queue_text(p_conversation uuid,p_content text,p_request_id uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
declare convo public.ncs_conversations; existing public.ncs_messages; message_id uuid;
begin
 if auth.uid() is null then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 if p_request_id is null or p_request_id='00000000-0000-0000-0000-000000000000'::uuid or p_content is null
  or length(btrim(p_content))=0 or length(p_content)>4096 then raise exception 'TEXT_INVALID'; end if;
 select * into convo from public.ncs_conversations where id=p_conversation and owner_id=auth.uid() for update;
 if not found then raise exception 'CONNECTION_UNAVAILABLE'; end if;
 select * into existing from public.ncs_messages where owner_id=auth.uid() and client_request_id=p_request_id;
 if found then
  if existing.conversation_id<>p_conversation or existing.content<>p_content then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
  return jsonb_build_object('message_id',existing.id,'state',existing.state);
 end if;
 perform ncs_private.require_subscription(auth.uid());
 if not exists(select 1 from public.ncs_connections where id=convo.connection_id and enabled) then raise exception 'CONNECTION_UNAVAILABLE'; end if;
 if convo.last_received_at is null or convo.last_received_at<=clock_timestamp()-interval '24 hours' then raise exception 'TEMPLATE_REQUIRED'; end if;
 insert into public.ncs_messages(owner_id,connection_id,conversation_id,direction,kind,content,state,client_request_id)
 values(auth.uid(),convo.connection_id,convo.id,'out','text',p_content,'queued',p_request_id) returning id into message_id;
 update public.ncs_conversations set last_preview=left(p_content,200),updated_at=clock_timestamp() where id=convo.id;
 return jsonb_build_object('message_id',message_id,'state','queued');
end $$;

create or replace function public.ncs_claim_send() returns jsonb
language plpgsql security definer set search_path='' as $$
declare message public.ncs_messages; result jsonb; reason text;
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 select m.* into message from public.ncs_messages m join public.ncs_connections c on c.id=m.connection_id
 where m.state='queued' and c.enabled order by m.created_at,m.seq for update of m skip locked limit 1;
 if not found then return '[]'::jsonb; end if;
 begin
  perform ncs_private.require_subscription(message.owner_id);
 exception when sqlstate 'P0001' then
  get stacked diagnostics reason=message_text;
  if reason not in ('SUBSCRIPTION_REQUIRED','SUBSCRIPTION_EXPIRED','SUBSCRIPTION_SUSPENDED') then raise; end if;
  update public.ncs_messages set state='failed',error_code=reason where id=message.id;
  return '[]'::jsonb;
 end;
 if not exists(select 1 from public.ncs_conversations where id=message.conversation_id
  and last_received_at>clock_timestamp()-interval '24 hours') then
  update public.ncs_messages set state='failed',error_code='TEMPLATE_REQUIRED' where id=message.id;
  return '[]'::jsonb;
 end if;
 update public.ncs_messages set state='sending',sending_started_at=clock_timestamp() where id=message.id;
 select jsonb_build_array(jsonb_build_object('message_id',message.id,'owner_id',message.owner_id,'connection_id',message.connection_id,
  'phone_number_id',c.phone_number_id,'remote_id',v.remote_id,'content',message.content,'token_cipher',k.token_cipher)) into result
 from public.ncs_connections c join ncs_private.credentials k on k.connection_id=c.id
 join public.ncs_conversations v on v.id=message.conversation_id where c.id=message.connection_id;
 return result;
end $$;

-- Last database check immediately before the worker makes the external send.
-- A network request already in flight cannot be recalled by later suspension.
create or replace function public.ncs_authorize_dispatch(p_message_id uuid) returns boolean
language plpgsql security definer set search_path='' as $$
declare m public.ncs_messages; reason text;
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 select * into m from public.ncs_messages where id=p_message_id for update;
 if not found or m.state<>'sending' then return false; end if;
 begin
  perform ncs_private.require_subscription(m.owner_id);
 exception when sqlstate 'P0001' then
  get stacked diagnostics reason=message_text;
  if reason not in ('SUBSCRIPTION_REQUIRED','SUBSCRIPTION_EXPIRED','SUBSCRIPTION_SUSPENDED') then raise; end if;
 end;
 if reason is null and not exists(select 1 from public.ncs_connections where id=m.connection_id and enabled)
  then reason:='CONNECTION_UNAVAILABLE'; end if;
 if reason is null and not exists(select 1 from public.ncs_conversations where id=m.conversation_id
  and last_received_at>clock_timestamp()-interval '24 hours') then reason:='TEMPLATE_REQUIRED'; end if;
 if reason is not null then
  update public.ncs_messages set state='failed',error_code=reason where id=m.id;
  return false;
 end if;
 return true;
end $$;

revoke all on function public.ncs_my_subscription() from public,anon,authenticated,service_role;
grant execute on function public.ncs_my_subscription() to authenticated;
revoke all on function public.ncs_admin_grant_subscription(uuid,uuid,integer,text,text),
 public.ncs_admin_set_subscription_suspended(uuid,uuid,boolean,text),public.ncs_authorize_dispatch(uuid)
 from public,anon,authenticated,service_role;
grant execute on function public.ncs_admin_grant_subscription(uuid,uuid,integer,text,text),
 public.ncs_admin_set_subscription_suspended(uuid,uuid,boolean,text),public.ncs_authorize_dispatch(uuid) to service_role;
-- Explicitly preserve the original RPC boundary after CREATE OR REPLACE.
revoke all on function public.ncs_register_connection(uuid,uuid,text,text,text,text,text,text,text,text,text,text),
 public.ncs_claim_send(),public.ncs_queue_text(uuid,text,uuid) from public,anon,authenticated;
grant execute on function public.ncs_register_connection(uuid,uuid,text,text,text,text,text,text,text,text,text,text),
 public.ncs_claim_send() to service_role;
grant execute on function public.ncs_queue_text(uuid,text,uuid) to authenticated;

notify pgrst,'reload schema';
commit;

-- Installation confirmation; no credentials or customer message contents.
select 'subscriptions-v1' as component,
 (select relrowsecurity from pg_class where oid='public.ncs_subscriptions'::regclass) as rls_enabled,
 to_regprocedure('public.ncs_my_subscription()') is not null as customer_status_ready,
 to_regprocedure('public.ncs_authorize_dispatch(uuid)') is not null as dispatch_check_ready;
