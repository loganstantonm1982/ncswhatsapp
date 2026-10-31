-- Apply only AFTER the updated Windows client can enroll and verify A's TOTP.
-- Requires 001 through 005. Does not change subscriptions, orders or key ledgers.
begin;

create or replace function ncs_private.require_platform_admin() returns uuid
language plpgsql security definer set search_path='' as $$
begin
 if auth.role() is distinct from 'authenticated' or auth.uid() is null then
  raise exception 'ADMIN_REQUIRED' using errcode='42501';
 end if;
 perform 1 from ncs_private.platform_admins
  where user_id=auth.uid() and enabled for share;
 if not found then raise exception 'ADMIN_REQUIRED' using errcode='42501'; end if;
 -- Auth supplies verified JWT claims. Missing AAL is treated as AAL1.
 if (auth.jwt()->>'aal') is distinct from 'aal2' then
  raise exception 'ADMIN_MFA_REQUIRED' using errcode='42501';
 end if;
 return auth.uid();
end $$;

revoke all on function ncs_private.require_platform_admin() from public,anon,authenticated,service_role;

-- ncs_platform_access remains available at AAL1 so the client can discover
-- the role and offer setup. All privileged admin/key/order RPCs call the gate
-- above BEFORE reading their ledgers or applying a change. Worker/service-only
-- RPCs retain their existing ACLs; no customer receives service-role access.
commit;
