-- Apply to a NEW development Supabase project first. No existing tables are dropped.
begin;
create schema if not exists ncs_private;
revoke all on schema ncs_private from public, anon, authenticated;

create table if not exists ncs_private.apps (
 app_id text primary key, owner_id uuid not null references auth.users(id), secret_cipher text not null, verify_cipher text not null, unique(app_id,owner_id)
);
create table if not exists public.ncs_connections (
 id uuid primary key, owner_id uuid not null references auth.users(id),
 display_name text not null check(length(display_name) between 1 and 100),
 waba_id text not null, phone_number_id text not null unique, app_id text not null,
 display_phone_number text not null, verified_name text not null,
 webhook_status text not null check(webhook_status in ('confirmed','not_confirmed','unknown')),
 enabled boolean not null default true, created_at timestamptz not null default now(),
 unique(id,owner_id), foreign key(app_id,owner_id) references ncs_private.apps(app_id,owner_id)
);
create table if not exists ncs_private.credentials (
 connection_id uuid primary key references public.ncs_connections(id), token_cipher text not null
);
create table if not exists public.ncs_conversations (
 id uuid primary key default gen_random_uuid(), owner_id uuid not null,
 connection_id uuid not null, remote_id text not null, remote_name text not null,
 last_preview text not null default '', last_received_at timestamptz,
 updated_at timestamptz not null default now(),
 foreign key(connection_id,owner_id) references public.ncs_connections(id,owner_id),
 unique(connection_id,remote_id), unique(id,connection_id,owner_id)
);
create table if not exists public.ncs_messages (
 id uuid primary key default gen_random_uuid(), seq bigint generated always as identity unique,
 owner_id uuid not null, connection_id uuid not null, conversation_id uuid not null,
 direction text not null check(direction in ('in','out')),
 kind text not null, content text not null,
 state text not null check(state in ('received','queued','sending','accepted','sent','delivered','read','failed','uncertain','cancelled')),
 platform_id text, client_request_id uuid, error_code text, created_at timestamptz not null default now(),
 status_at timestamptz, sending_started_at timestamptz,
 foreign key(conversation_id,connection_id,owner_id) references public.ncs_conversations(id,connection_id,owner_id),
 unique(connection_id,platform_id), unique(owner_id,client_request_id)
);
create table if not exists ncs_private.webhooks (
 id uuid primary key default gen_random_uuid(), app_id text not null references ncs_private.apps(app_id), body_hash text not null, payload jsonb not null,
 state text not null default 'queued', attempts int not null default 0,
 lease_until timestamptz, error_code text, received_at timestamptz not null default now(), unique(app_id,body_hash)
);
create table if not exists ncs_private.status_events (
 connection_id uuid not null references public.ncs_connections(id), platform_id text not null,
 state text not null, occurred_at timestamptz not null,
 unique(connection_id,platform_id,state,occurred_at)
);
create index if not exists ncs_connections_owner on public.ncs_connections(owner_id,id);
create index if not exists ncs_conversations_recent on public.ncs_conversations(owner_id,connection_id,updated_at desc,id desc);
create index if not exists ncs_messages_history on public.ncs_messages(owner_id,conversation_id,seq desc);
create index if not exists ncs_messages_outbox on public.ncs_messages(created_at) where state in ('queued','sending');
create index if not exists ncs_webhooks_pending on ncs_private.webhooks(state,lease_until,received_at);

alter table public.ncs_connections enable row level security;
alter table public.ncs_conversations enable row level security;
alter table public.ncs_messages enable row level security;
drop policy if exists ncs_connection_owner on public.ncs_connections;
drop policy if exists ncs_conversation_owner on public.ncs_conversations;
drop policy if exists ncs_message_owner on public.ncs_messages;
create policy ncs_connection_owner on public.ncs_connections for select to authenticated using(owner_id=(select auth.uid()));
create policy ncs_conversation_owner on public.ncs_conversations for select to authenticated using(owner_id=(select auth.uid()));
create policy ncs_message_owner on public.ncs_messages for select to authenticated using(owner_id=(select auth.uid()));
revoke all on public.ncs_connections, public.ncs_conversations, public.ncs_messages from anon,authenticated;
grant select on public.ncs_connections, public.ncs_conversations, public.ncs_messages to authenticated;

create or replace function public.ncs_register_connection(p_id uuid,p_owner uuid,p_name text,p_waba text,p_phone text,
 p_display text,p_verified text,p_app text,p_webhook text,p_cipher text,p_app_cipher text,p_verify_cipher text) returns jsonb
language plpgsql security definer set search_path='' as $$
declare existing public.ncs_connections; result public.ncs_connections;
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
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
 on conflict(id) do update set display_name=excluded.display_name, webhook_status=excluded.webhook_status,
  display_phone_number=excluded.display_phone_number,verified_name=excluded.verified_name,app_id=excluded.app_id,enabled=true
 returning * into result;
 insert into ncs_private.credentials values(p_id,p_cipher)
 on conflict(connection_id) do update set token_cipher=excluded.token_cipher;
 return to_jsonb(result)-'owner_id'-'app_id'-'created_at';
end $$;

create or replace function public.ncs_disconnect(p_connection_id uuid) returns boolean
language plpgsql security definer set search_path='' as $$
begin
 if auth.uid() is null then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 update public.ncs_connections set enabled=false where id=p_connection_id and owner_id=auth.uid();
 if not found then raise exception 'CONNECTION_UNAVAILABLE'; end if;
 update public.ncs_messages set state='cancelled',error_code='CONNECTION_UNAVAILABLE'
 where connection_id=p_connection_id and owner_id=auth.uid() and state='queued';
 return true;
end $$;

create or replace function public.ncs_queue_text(p_conversation uuid,p_content text,p_request_id uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
declare convo public.ncs_conversations; existing public.ncs_messages; message_id uuid;
begin
 if auth.uid() is null then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 if p_request_id is null or p_request_id='00000000-0000-0000-0000-000000000000'::uuid or p_content is null or length(btrim(p_content))=0 or length(p_content)>4096 then raise exception 'TEXT_INVALID'; end if;
 select * into convo from public.ncs_conversations where id=p_conversation and owner_id=auth.uid() for update;
 if not found then raise exception 'CONNECTION_UNAVAILABLE'; end if;
 select * into existing from public.ncs_messages where owner_id=auth.uid() and client_request_id=p_request_id;
 if found then
  if existing.conversation_id<>p_conversation or existing.content<>p_content then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
  return jsonb_build_object('message_id',existing.id,'state',existing.state);
 end if;
 if not exists(select 1 from public.ncs_connections where id=convo.connection_id and enabled) then raise exception 'CONNECTION_UNAVAILABLE'; end if;
 if convo.last_received_at is null or convo.last_received_at<=clock_timestamp()-interval '24 hours' then raise exception 'TEMPLATE_REQUIRED'; end if;
 insert into public.ncs_messages(owner_id,connection_id,conversation_id,direction,kind,content,state,client_request_id)
 values(auth.uid(),convo.connection_id,convo.id,'out','text',p_content,'queued',p_request_id) returning id into message_id;
 update public.ncs_conversations set last_preview=left(p_content,200),updated_at=clock_timestamp() where id=convo.id;
 return jsonb_build_object('message_id',message_id,'state','queued');
end $$;

create or replace function public.ncs_save_webhook(p_app text,p_hash text,p_payload jsonb) returns boolean
language plpgsql security definer set search_path='' as $$
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 insert into ncs_private.webhooks(app_id,body_hash,payload) values(p_app,p_hash,p_payload) on conflict(app_id,body_hash) do nothing;
 return true;
end $$;

create or replace function public.ncs_claim_webhook() returns jsonb
language plpgsql security definer set search_path='' as $$
declare job ncs_private.webhooks;
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 update ncs_private.webhooks set state='failed',error_code='RETRY_EXHAUSTED'
 where state='processing' and lease_until<clock_timestamp() and attempts>=5;
 select * into job from ncs_private.webhooks where (state='queued' or (state='processing' and lease_until<clock_timestamp()))
 and attempts<5 order by received_at for update skip locked limit 1;
 if not found then return '[]'::jsonb; end if;
 update ncs_private.webhooks set state='processing',attempts=attempts+1,lease_until=clock_timestamp()+interval '60 seconds' where id=job.id;
 return jsonb_build_array(jsonb_build_object('id',job.id,'payload',job.payload));
end $$;

create or replace function public.ncs_merge_state(cur text,cur_at timestamptz,incoming text,incoming_at timestamptz) returns text
language sql immutable set search_path='' as $$
 select case
 when cur in ('received','cancelled') then cur
 when cur='read' or incoming='read' then 'read'
 when cur='delivered' or incoming='delivered' then 'delivered'
 when incoming='failed' and cur='sent' and incoming_at<cur_at then cur
 when incoming='sent' and cur='failed' and incoming_at<=cur_at then cur
 when incoming in ('sent','failed') then incoming else cur end
$$;

create or replace function ncs_private.apply_status(p_connection uuid,p_platform text,p_state text,p_at timestamptz) returns void
language plpgsql security definer set search_path='' as $$
declare m public.ncs_messages; merged text;
begin
 insert into ncs_private.status_events values(p_connection,p_platform,p_state,p_at) on conflict do nothing;
 select * into m from public.ncs_messages where connection_id=p_connection and platform_id=p_platform and direction='out' for update;
 if not found then return; end if;
 merged:=public.ncs_merge_state(m.state,m.status_at,p_state,p_at);
 update public.ncs_messages set state=merged,
  status_at=case when merged<>m.state then p_at when merged=p_state then greatest(m.status_at,p_at) else m.status_at end,
  error_code=case when merged='failed' then 'META_DELIVERY_FAILED' else error_code end where id=m.id;
end $$;
revoke all on function ncs_private.apply_status(uuid,text,text,timestamptz) from public,anon,authenticated;

create or replace function public.ncs_apply_webhook(p_event_id uuid,p_messages jsonb,p_statuses jsonb) returns jsonb
language plpgsql security definer set search_path='' as $$
declare receipt ncs_private.webhooks; item jsonb; channel public.ncs_connections; convo_id uuid; inserted_id uuid;
 owners uuid[]:='{}'; event_time timestamptz;
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 select * into receipt from ncs_private.webhooks where id=p_event_id for update;
 if not found or receipt.state='done' then return '[]'::jsonb; end if;
 for item in select value from jsonb_array_elements(p_messages) loop
  select * into channel from public.ncs_connections where phone_number_id=item->>'phone_number_id' and waba_id=item->>'waba_id' and app_id=receipt.app_id and enabled for no key update;
  if not found then continue; end if;
  if exists(select 1 from public.ncs_messages where connection_id=channel.id and platform_id=item->>'platform_id') then continue; end if;
  event_time:=least((item->>'occurred_at')::timestamptz,clock_timestamp());
  insert into public.ncs_conversations(owner_id,connection_id,remote_id,remote_name,last_preview,last_received_at,updated_at)
  values(channel.owner_id,channel.id,item->>'remote_id',item->>'remote_name',left(item->>'content',200),event_time,event_time)
  on conflict(connection_id,remote_id) do nothing;
  select id into convo_id from public.ncs_conversations where connection_id=channel.id and remote_id=item->>'remote_id';
  inserted_id:=null;
  insert into public.ncs_messages(owner_id,connection_id,conversation_id,direction,kind,content,state,platform_id,created_at)
  values(channel.owner_id,channel.id,convo_id,'in',item->>'kind',item->>'content','received',item->>'platform_id',event_time)
  on conflict(connection_id,platform_id) do nothing returning id into inserted_id;
  if inserted_id is not null then
   update public.ncs_conversations set last_preview=case when event_time>=updated_at then left(item->>'content',200) else last_preview end,
    remote_name=item->>'remote_name',last_received_at=greatest(last_received_at,event_time),updated_at=greatest(updated_at,event_time) where id=convo_id;
   owners:=array_append(owners,channel.owner_id);
  end if;
 end loop;
 for item in select value from jsonb_array_elements(p_statuses) loop
  select * into channel from public.ncs_connections where phone_number_id=item->>'phone_number_id' and waba_id=item->>'waba_id' and app_id=receipt.app_id;
  if not found then continue; end if;
  perform ncs_private.apply_status(channel.id,item->>'platform_id',item->>'state',(item->>'occurred_at')::timestamptz);
  owners:=array_append(owners,channel.owner_id);
 end loop;
 update ncs_private.webhooks set state='done',lease_until=null where id=p_event_id;
 return (select coalesce(jsonb_agg(distinct x),'[]'::jsonb) from unnest(owners) x);
end $$;

create or replace function public.ncs_reject_webhook(p_event_id uuid,p_code text) returns boolean
language plpgsql security definer set search_path='' as $$
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 update ncs_private.webhooks set state='failed',lease_until=null,error_code=left(p_code,100) where id=p_event_id;
 return true;
end $$;

create or replace function public.ncs_recover_sends() returns jsonb
language plpgsql security definer set search_path='' as $$
declare owners jsonb;
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 with changed as (
  update public.ncs_messages set state='uncertain',error_code='META_RESULT_UNKNOWN'
  where state='sending' and sending_started_at<clock_timestamp()-interval '2 minutes' returning owner_id
 ) select coalesce(jsonb_agg(distinct owner_id),'[]'::jsonb) into owners from changed;
 return owners;
end $$;

create or replace function public.ncs_claim_send() returns jsonb
language plpgsql security definer set search_path='' as $$
declare message public.ncs_messages; result jsonb;
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 update public.ncs_messages m set state='failed',error_code='TEMPLATE_REQUIRED'
 from public.ncs_conversations v where m.conversation_id=v.id and m.state='queued'
 and (v.last_received_at is null or v.last_received_at<=clock_timestamp()-interval '24 hours');
 select m.* into message from public.ncs_messages m join public.ncs_connections c on c.id=m.connection_id
 where m.state='queued' and c.enabled order by m.created_at for update of m skip locked limit 1;
 if not found then return '[]'::jsonb; end if;
 -- Commit 'sending' before the external HTTP call. A crash after this point becomes uncertain, never an automatic resend.
 update public.ncs_messages set state='sending',sending_started_at=clock_timestamp() where id=message.id;
 select jsonb_build_array(jsonb_build_object('message_id',message.id,'owner_id',message.owner_id,'connection_id',message.connection_id,
  'phone_number_id',c.phone_number_id,'remote_id',v.remote_id,'content',message.content,'token_cipher',k.token_cipher)) into result
 from public.ncs_connections c join ncs_private.credentials k on k.connection_id=c.id
 join public.ncs_conversations v on v.id=message.conversation_id where c.id=message.connection_id;
 return result;
end $$;

create or replace function public.ncs_complete_send(p_message_id uuid,p_state text,p_platform_id text,p_error_code text) returns boolean
language plpgsql security definer set search_path='' as $$
declare message public.ncs_messages; event ncs_private.status_events;
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 if p_state not in ('accepted','failed','uncertain') or (p_state='accepted' and nullif(p_platform_id,'') is null) then raise exception 'SEND_RESULT_INVALID'; end if;
 select * into message from public.ncs_messages where id=p_message_id for update;
 if not found then return false; end if;
 if message.platform_id is not null then return message.platform_id=p_platform_id; end if;
 if message.state not in ('sending','uncertain') then return false; end if;
 update public.ncs_messages set state=p_state,platform_id=p_platform_id,error_code=p_error_code where id=p_message_id;
 for event in select * from ncs_private.status_events where connection_id=message.connection_id and platform_id=p_platform_id order by occurred_at loop
  perform ncs_private.apply_status(event.connection_id,event.platform_id,event.state,event.occurred_at);
 end loop;
 return true;
end $$;


create or replace function public.ncs_get_app_secrets(p_app text) returns jsonb
language plpgsql security definer set search_path='' as $$
begin
 if auth.role() is distinct from 'service_role' then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 return (select coalesce(jsonb_agg(to_jsonb(a)),'[]'::jsonb) from ncs_private.apps a where a.app_id=p_app);
end $$;
revoke all on function public.ncs_get_app_secrets(text) from public,anon,authenticated;
grant execute on function public.ncs_get_app_secrets(text) to service_role;

-- PostgreSQL grants EXECUTE to PUBLIC by default: explicitly close every new RPC.
revoke all on function public.ncs_register_connection(uuid,uuid,text,text,text,text,text,text,text,text,text,text) from public,anon,authenticated;
revoke all on function public.ncs_save_webhook(text,text,jsonb) from public,anon,authenticated;
revoke all on function public.ncs_claim_webhook() from public,anon,authenticated;
revoke all on function public.ncs_apply_webhook(uuid,jsonb,jsonb) from public,anon,authenticated;
revoke all on function public.ncs_reject_webhook(uuid,text) from public,anon,authenticated;
revoke all on function public.ncs_recover_sends() from public,anon,authenticated;
revoke all on function public.ncs_claim_send() from public,anon,authenticated;
revoke all on function public.ncs_complete_send(uuid,text,text,text) from public,anon,authenticated;
revoke all on function public.ncs_queue_text(uuid,text,uuid) from public,anon,authenticated;
revoke all on function public.ncs_disconnect(uuid) from public,anon,authenticated;
grant execute on function public.ncs_register_connection(uuid,uuid,text,text,text,text,text,text,text,text,text,text),
 public.ncs_save_webhook(text,text,jsonb),public.ncs_claim_webhook(),public.ncs_apply_webhook(uuid,jsonb,jsonb),
 public.ncs_reject_webhook(uuid,text),public.ncs_recover_sends(),public.ncs_claim_send(),public.ncs_complete_send(uuid,text,text,text) to service_role;
grant execute on function public.ncs_queue_text(uuid,text,uuid),public.ncs_disconnect(uuid) to authenticated;
commit;
