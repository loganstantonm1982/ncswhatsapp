-- Service-side template. Replace BOTH UUID placeholders before running.
-- true suspends; false explicitly resumes. Neither operation extends expiry.
begin;
select set_config('request.jwt.claim.role','service_role',true);
select public.ncs_admin_set_subscription_suspended(
 'REPLACE_USER_UID'::uuid,
 'REPLACE_REQUEST_UUID'::uuid,
 true,
 'Administrative review'
);
commit;
