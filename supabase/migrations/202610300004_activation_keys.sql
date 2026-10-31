-- NCS Connect prepaid activation keys. Apply after 001, 002 and 003.
-- No automatic grants, prices, payments, users or admin assignments.
begin;
create table if not exists ncs_private.activation_keys (
 id uuid primary key,
 key_hash bytea not null unique check(octet_length(key_hash)=32),
 suffix text not null check(suffix ~ '^[0-9A-F]{8}$'),
 plan_code text not null check(plan_code ~ '^[a-z][a-z0-9_-]{0,39}$'),
 days integer not null check(days between 1 and 3650),
 claim_days integer not null check(claim_days between 1 and 3650),
 restricted_owner_id uuid references auth.users(id),
 note text not null check(length(btrim(note)) between 1 and 500),
 created_by uuid not null references auth.users(id),
 created_at timestamptz not null,
 claim_expires_at timestamptz not null,
 redeemed_by uuid references auth.users(id),
 redeemed_at timestamptz,
 revoked_by uuid references auth.users(id),
 revoked_at timestamptz,
 revoke_note text,
 check((redeemed_by is null)=(redeemed_at is null)),
 check((revoked_by is null)=(revoked_at is null)),
 check(revoked_at is null or (redeemed_at is null and length(btrim(revoke_note)) between 1 and 500))
);
create table if not exists ncs_private.key_redemption_commands (
 owner_id uuid not null references auth.users(id),
 request_id uuid not null,
 key_hash bytea not null check(octet_length(key_hash)=32),
 result jsonb not null,
 created_at timestamptz not null default clock_timestamp(),
 primary key(owner_id,request_id)
);
create index if not exists ncs_key_command_rate on ncs_private.key_redemption_commands(owner_id,created_at);
alter table ncs_private.activation_keys enable row level security;
alter table ncs_private.key_redemption_commands enable row level security;
revoke all on ncs_private.activation_keys,ncs_private.key_redemption_commands from public,anon,authenticated,service_role;

create or replace function ncs_private.normalized_activation_key(p_key text) returns text
language plpgsql immutable set search_path='' as $$
declare value text;
begin
 if p_key is null or length(p_key)>200 then raise exception 'KEY_INPUT_INVALID'; end if;
 value:=upper(translate(p_key,E'- \t\r\n',''));
 if value !~ '^NCSC[0-9A-F]{64}$' then raise exception 'KEY_INPUT_INVALID'; end if;
 return value;
end $$;

create or replace function ncs_private.activation_key_view(p_id uuid) returns jsonb
language sql security definer set search_path='' as $$
 select jsonb_build_object('id',k.id,'suffix',k.suffix,'plan_code',k.plan_code,'days',k.days,'claim_days',k.claim_days,
 'restricted_customer_id',k.restricted_owner_id,'restricted_email',target.email,'note',k.note,
 'created_by',k.created_by,'created_by_email',issuer.email,'created_at',k.created_at,'claim_expires_at',k.claim_expires_at,
 'status',case when k.redeemed_at is not null then 'redeemed' when k.revoked_at is not null then 'revoked'
  when k.claim_expires_at<=clock_timestamp() then 'expired' else 'available' end,
 'redeemed_by',k.redeemed_by,'redeemed_by_email',buyer.email,'redeemed_at',k.redeemed_at,
 'revoked_by_email',revoker.email,'revoked_at',k.revoked_at,'revoke_note',k.revoke_note,'server_time',clock_timestamp())
 from ncs_private.activation_keys k left join auth.users target on target.id=k.restricted_owner_id
 left join auth.users issuer on issuer.id=k.created_by left join auth.users buyer on buyer.id=k.redeemed_by
 left join auth.users revoker on revoker.id=k.revoked_by where k.id=p_id
$$;

-- A cryptographically random code is generated on the operator's desktop and
-- durably DPAPI-protected BEFORE this request. SQL retains only its SHA-256 hash.
-- p_check=true verifies the exact immutable draft without issuing any new key.
create or replace function public.ncs_platform_issue_activation_key(p_id uuid,p_key text,p_days integer,p_plan text,
 p_claim_days integer,p_restricted_owner uuid,p_note text,p_check boolean default false) returns jsonb
language plpgsql security definer set search_path='' as $$
declare actor uuid; canonical text; hashed bytea; existing ncs_private.activation_keys; t timestamptz;
begin
 actor:=ncs_private.require_platform_admin();
 canonical:=ncs_private.normalized_activation_key(p_key);hashed:=sha256(convert_to(canonical,'UTF8'));
 if p_id is null or p_id='00000000-0000-0000-0000-000000000000'::uuid or p_days is null or p_days not between 1 and 3650
  or p_claim_days is null or p_claim_days not between 1 and 3650 or p_plan is null or p_plan !~ '^[a-z][a-z0-9_-]{0,39}$'
  or p_note is null or length(btrim(p_note)) not between 1 and 500 or p_check is null
  or p_restricted_owner='00000000-0000-0000-0000-000000000000'::uuid then raise exception 'KEY_INPUT_INVALID'; end if;
 perform pg_advisory_xact_lock(hashtextextended('ncs.activation.issue.'||p_id::text,0));
 select * into existing from ncs_private.activation_keys where id=p_id;
 if found then
  if existing.created_by<>actor or existing.key_hash<>hashed or existing.days<>p_days or existing.plan_code<>p_plan
   or existing.claim_days<>p_claim_days or existing.restricted_owner_id is distinct from p_restricted_owner
   or existing.note<>btrim(p_note) then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
  return jsonb_build_object('found',true,'applied',false,'key',ncs_private.activation_key_view(p_id));
 end if;
 if p_check then return jsonb_build_object('found',false,'applied',false,'key',null); end if;
 if p_restricted_owner is not null and not exists(select 1 from auth.users where id=p_restricted_owner) then raise exception 'CUSTOMER_NOT_FOUND'; end if;
 perform pg_advisory_xact_lock(hashtextextended('ncs.subscription.request.'||p_id::text,0));
 if exists(select 1 from ncs_private.subscription_events where request_id=p_id)
  or exists(select 1 from ncs_private.admin_commands where request_id=p_id)
  or exists(select 1 from ncs_private.activation_keys where key_hash=hashed) then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
 t:=clock_timestamp();
 insert into ncs_private.activation_keys(id,key_hash,suffix,plan_code,days,claim_days,restricted_owner_id,note,created_by,created_at,claim_expires_at)
 values(p_id,hashed,right(canonical,8),p_plan,p_days,p_claim_days,p_restricted_owner,btrim(p_note),actor,t,t+p_claim_days*interval '24 hours');
 return jsonb_build_object('found',true,'applied',true,'key',ncs_private.activation_key_view(p_id));
end $$;

create or replace function public.ncs_platform_activation_keys(p_after uuid default null,p_limit integer default 50) returns jsonb
language plpgsql security definer set search_path='' as $$
declare items jsonb; more boolean; cursor_id uuid;
begin
 perform ncs_private.require_platform_admin();
 if p_limit is null or p_limit not between 1 and 100 then raise exception 'KEY_INPUT_INVALID'; end if;
 with picked as materialized(select id from ncs_private.activation_keys where p_after is null or id>p_after order by id limit p_limit+1),
 visible as materialized(select id from picked order by id limit p_limit)
 select coalesce((select jsonb_agg(ncs_private.activation_key_view(id) order by id) from visible),'[]'::jsonb),
 (select count(*)>p_limit from picked),(select id from visible order by id desc limit 1) into items,more,cursor_id;
 return jsonb_build_object('items',items,'next_cursor',case when more then cursor_id else null end);
end $$;

create or replace function public.ncs_platform_revoke_activation_key(p_id uuid,p_note text) returns jsonb
language plpgsql security definer set search_path='' as $$
declare actor uuid; k ncs_private.activation_keys;
begin
 actor:=ncs_private.require_platform_admin();
 if p_note is null or length(btrim(p_note)) not between 1 and 500 then raise exception 'KEY_INPUT_INVALID'; end if;
 select * into k from ncs_private.activation_keys where id=p_id for update;
 if not found then raise exception 'KEY_NOT_FOUND'; end if;
 if k.redeemed_at is not null then raise exception 'KEY_ALREADY_USED'; end if;
 if k.revoked_at is not null then return jsonb_build_object('applied',false,'key',ncs_private.activation_key_view(p_id)); end if;
 update ncs_private.activation_keys set revoked_at=clock_timestamp(),revoked_by=actor,revoke_note=btrim(p_note) where id=p_id;
 return jsonb_build_object('applied',true,'key',ncs_private.activation_key_view(p_id));
end $$;

-- Serializes a customer's commands, then locks the key row. Concurrent users
-- cannot consume a code twice. All effects and the receipt commit atomically.
create or replace function public.ncs_redeem_activation_key(p_request_id uuid,p_key text,p_cancel boolean default false) returns jsonb
language plpgsql security definer set search_path='' as $$
declare owner uuid; canonical text; hashed bytea; receipt ncs_private.key_redemption_commands;
 k ncs_private.activation_keys; outcome jsonb; value jsonb; reason text;
begin
 if auth.role() is distinct from 'authenticated' or auth.uid() is null then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 owner:=auth.uid();canonical:=ncs_private.normalized_activation_key(p_key);hashed:=sha256(convert_to(canonical,'UTF8'));
 if p_request_id is null or p_request_id='00000000-0000-0000-0000-000000000000'::uuid or p_cancel is null then raise exception 'KEY_INPUT_INVALID'; end if;
 perform pg_advisory_xact_lock(hashtextextended('ncs.activation.customer.'||owner::text,0));
 select * into receipt from ncs_private.key_redemption_commands where owner_id=owner and request_id=p_request_id;
 if found then
  if receipt.key_hash<>hashed then raise exception 'IDEMPOTENCY_MISMATCH'; end if;
  return receipt.result||jsonb_build_object('applied',false);
 end if;
 if (select count(*) from ncs_private.key_redemption_commands where owner_id=owner and created_at>clock_timestamp()-interval '1 minute')>=20 then
  raise exception 'KEY_TRY_LATER';
 end if;
 if p_cancel then
  outcome:=jsonb_build_object('applied',false,'succeeded',false,'code','KEY_REQUEST_CANCELLED','subscription',null);
 else
  select * into k from ncs_private.activation_keys where key_hash=hashed for update;
  if not found or (k.restricted_owner_id is not null and k.restricted_owner_id<>owner) then
   outcome:=jsonb_build_object('applied',false,'succeeded',false,'code','KEY_UNAVAILABLE','subscription',null);
  elsif k.redeemed_by=owner then
   outcome:=jsonb_build_object('applied',false,'succeeded',true,'code',null,'subscription',ncs_private.subscription_snapshot(owner));
  elsif k.redeemed_by is not null or k.revoked_at is not null or k.claim_expires_at<=clock_timestamp() then
   outcome:=jsonb_build_object('applied',false,'succeeded',false,'code','KEY_UNAVAILABLE','subscription',null);
  else
   begin
    value:=ncs_private.grant_subscription(owner,k.id,k.days,k.plan_code,'Activation key '||k.id::text,owner);
    update ncs_private.activation_keys set redeemed_by=owner,redeemed_at=clock_timestamp() where id=k.id;
    outcome:=jsonb_build_object('applied',(value->>'applied')::boolean,'succeeded',true,'code',null,'subscription',value->'subscription');
   exception when sqlstate 'P0001' then
    get stacked diagnostics reason=message_text;
    if reason not in ('SUBSCRIPTION_SUSPENDED','IDEMPOTENCY_MISMATCH','CUSTOMER_NOT_FOUND') then raise; end if;
    outcome:=jsonb_build_object('applied',false,'succeeded',false,'code',reason,'subscription',null);
   end;
  end if;
 end if;
 insert into ncs_private.key_redemption_commands(owner_id,request_id,key_hash,result) values(owner,p_request_id,hashed,outcome);
 return outcome;
end $$;

create or replace function public.ncs_activation_key_redemption_status(p_request_id uuid) returns jsonb
language plpgsql security definer set search_path='' as $$
declare value jsonb;
begin
 if auth.role() is distinct from 'authenticated' or auth.uid() is null then raise exception 'NOT_ALLOWED' using errcode='42501'; end if;
 select result||jsonb_build_object('applied',false) into value from ncs_private.key_redemption_commands where owner_id=auth.uid() and request_id=p_request_id;
 return jsonb_build_object('found',value is not null,'result',value);
end $$;

revoke all on function ncs_private.normalized_activation_key(text),ncs_private.activation_key_view(uuid) from public,anon,authenticated,service_role;
revoke all on function public.ncs_platform_issue_activation_key(uuid,text,integer,text,integer,uuid,text,boolean),
 public.ncs_platform_activation_keys(uuid,integer),public.ncs_platform_revoke_activation_key(uuid,text),
 public.ncs_redeem_activation_key(uuid,text,boolean),public.ncs_activation_key_redemption_status(uuid) from public,anon,authenticated,service_role;
grant execute on function public.ncs_platform_issue_activation_key(uuid,text,integer,text,integer,uuid,text,boolean),
 public.ncs_platform_activation_keys(uuid,integer),public.ncs_platform_revoke_activation_key(uuid,text),
 public.ncs_redeem_activation_key(uuid,text,boolean),public.ncs_activation_key_redemption_status(uuid) to authenticated;
notify pgrst,'reload schema';
commit;
select 'activation-keys-v1' as component,
 (select relrowsecurity from pg_class where oid='ncs_private.activation_keys'::regclass) as rls_enabled,
 to_regprocedure('public.ncs_platform_issue_activation_key(uuid,text,integer,text,integer,uuid,text,boolean)') is not null as issue_key_ready,
 to_regprocedure('public.ncs_redeem_activation_key(uuid,text,boolean)') is not null as redeem_key_ready;
