-- Development/admin template. Replace BOTH UUID placeholders before running.
-- Generate and retain one request UUID per genuine grant. Reuse it on retries.
-- 30 days / development is an example, not an automatic customer trial.
begin;
select set_config('request.jwt.claim.role','service_role',true);
select public.ncs_admin_grant_subscription(
 'REPLACE_USER_UID'::uuid,
 'REPLACE_REQUEST_UUID'::uuid,
 30,
 'development',
 'Development verification'
);
commit;
