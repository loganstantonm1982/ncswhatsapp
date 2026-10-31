-- Run deliberately from the project owner's Supabase SQL Editor.
-- This grants NCS administration, not Meta App rights or a paid subscription.
-- Replace REPLACE_ADMIN_EMAIL with the selected existing NCS login email.
do $$
declare selected_user uuid;
begin
 select id into selected_user from auth.users where lower(email)=lower('REPLACE_ADMIN_EMAIL');
 if selected_user is null then raise exception 'ADMIN_USER_NOT_FOUND'; end if;
 insert into ncs_private.platform_admins(user_id,enabled) values(selected_user,true)
 on conflict(user_id) do update set enabled=true;
end $$;
select u.email,a.enabled as platform_admin_enabled
from ncs_private.platform_admins a join auth.users u on u.id=a.user_id
where lower(u.email)=lower('REPLACE_ADMIN_EMAIL');
