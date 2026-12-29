-- Favorites and water (food_favorites, water_entries): the owner's alone to change, read by others only through a
-- 'nutrition' grant; one favorite per profile and food or recipe, with a derived id that can be added again after it is
-- removed; water in ml recomputed from the volume as entered. Runs as `authenticated`.
begin;
create extension if not exists pgtap with schema extensions;
select plan(24);

insert into auth.users (id, email) values
  ('00000000-0000-0000-0000-00000000000a', 'a@example.com'),
  ('00000000-0000-0000-0000-00000000000b', 'b@example.com'),
  ('00000000-0000-0000-0000-00000000000c', 'c@example.com');

select set_config('t.a', (select id::text from profiles where user_id = '00000000-0000-0000-0000-00000000000a'), true);
select set_config('t.b', (select id::text from profiles where user_id = '00000000-0000-0000-0000-00000000000b'), true);
select set_config('t.c', (select id::text from profiles where user_id = '00000000-0000-0000-0000-00000000000c'), true);
select set_config('t.ha', (select household_id::text from household_members where profile_id = current_setting('t.a')::uuid), true);
insert into household_members (household_id, profile_id, role)
  values (current_setting('t.ha')::uuid, current_setting('t.c')::uuid, 'adult');

create function pg_temp.login(who text) returns void language sql as $$
  select set_config('request.jwt.claims', json_build_object(
    'sub', '00000000-0000-0000-0000-00000000000' || who, 'role', 'authenticated')::text, true);
$$;
grant execute on function pg_temp.login(text) to authenticated;

create function pg_temp.affected(q text) returns bigint language plpgsql as $$
declare n bigint;
begin
  execute q;
  get diagnostics n = row_count;
  return n;
end $$;
grant execute on function pg_temp.affected(text) to authenticated;

-- A favorite of the profile's as the app uploads it: an upsert with the derived id.
create function pg_temp.favorite(profile text, food uuid, recipe uuid) returns bigint language sql as $$
  select pg_temp.affected(format(
    'insert into food_favorites (id, profile_id, food_id, recipe_id) values (%L, %L, %L, %L)
     on conflict (id) do update set profile_id = excluded.profile_id',
    private.food_favorite_id(profile::uuid, food, recipe), profile, food, recipe));
$$;
grant execute on function pg_temp.favorite(text, uuid, uuid) to authenticated;

set local role authenticated;
select pg_temp.login('a');

-------- Favorites
-- The golden values FoodFavoriteTests checks FoodFavorite against.
select is(private.food_favorite_id('0190a0b0-0000-7000-8000-000000000001', '0190a0b0-0000-7000-8000-0000000000f1', null),
  '1effd791-fc6b-81f2-a6d4-4c9edbd0725c'::uuid, 'a food''s favorite id is the one the app derives');
select is(private.food_favorite_id('0190a0b0-0000-7000-8000-000000000001', null, '0190a0b0-0000-7000-8000-0000000000f1'),
  '20280b68-fd1c-8160-9c3c-8714f81ce0d8'::uuid, 'a recipe''s favorite id is the one the app derives');
select is(pg_temp.favorite(current_setting('t.a'), '0190a0b0-0000-7000-8000-0000000000f1', null), 1::bigint, 'A can add a favorite food');
select is(pg_temp.favorite(current_setting('t.a'), null, '0190a0b0-0000-7000-8000-0000000000f1'), 1::bigint, 'A can add a favorite recipe');
select pg_temp.favorite(current_setting('t.a'), '0190a0b0-0000-7000-8000-0000000000f1', null);
select is((select count(*) from food_favorites), 2::bigint, 'a second device adding the same food upserts the same row');
select throws_ok(
  format($$ insert into food_favorites (id, profile_id, food_id) values (gen_random_uuid(), %L, '0190a0b0-0000-7000-8000-0000000000f1') $$, current_setting('t.a')),
  '23514', null, 'a favorite''s id must be the derived one');
select throws_ok(
  format($$ insert into food_favorites (id, profile_id, food_id, recipe_id) values (private.food_favorite_id(%1$L, '0190a0b0-0000-7000-8000-0000000000f1', '0190a0b0-0000-7000-8000-0000000000f1'), %1$L,
    '0190a0b0-0000-7000-8000-0000000000f1', '0190a0b0-0000-7000-8000-0000000000f1') $$, current_setting('t.a')),
  '23514', null, 'a favorite is a food or a recipe, not both');
select is(pg_temp.affected($$ delete from food_favorites where food_id is not null $$), 1::bigint, 'A can remove a favorite');
select pg_temp.favorite(current_setting('t.a'), '0190a0b0-0000-7000-8000-0000000000f1', null);
select is((select count(*) from food_favorites), 2::bigint, 'a removed favorite can be added again');

-------- Water
-- The ml sent is wrong on purpose: the server recomputes it from the volume as entered.
select lives_ok(
  format($$ insert into water_entries (id, profile_id, logged_at, local_date, volume, volume_unit, volume_ml)
    values ('74000000-0000-7000-8000-000000000001', %L, now(), current_date, 8, 'fl_oz', 1) $$, current_setting('t.a')),
  'A can log water');
select is((select volume_ml from water_entries), 8 * 29.5735295625::double precision, 'ml is recomputed from the volume as entered');
select throws_ok(
  format($$ insert into water_entries (profile_id, logged_at, local_date, volume, volume_unit, volume_ml)
    values (%L, now(), current_date, 0, 'ml', 0) $$, current_setting('t.a')),
  '23514', null, 'water needs a volume more than 0');
select throws_ok(
  format($$ insert into water_entries (profile_id, logged_at, local_date, volume, volume_unit, volume_ml)
    values (%L, now(), current_date, 250, 'g', 250) $$, current_setting('t.a')),
  '23502', null, 'water is measured by volume');

-------- Others
select pg_temp.login('b');
select is((select count(*) from food_favorites), 0::bigint, 'B cannot see A''s favorites');
select is((select count(*) from water_entries), 0::bigint, 'B cannot see A''s water');
select is(pg_temp.affected($$ delete from water_entries $$), 0::bigint, 'B cannot delete A''s water');
select throws_ok(
  format($$ select pg_temp.favorite(%L, '0190a0b0-0000-7000-8000-000000000001', null) $$, current_setting('t.a')),
  '42501', null, 'B cannot add a favorite for A');
select throws_ok(
  format($$ insert into water_entries (profile_id, logged_at, local_date, volume, volume_unit, volume_ml)
    values (%L, now(), current_date, 250, 'ml', 250) $$, current_setting('t.a')),
  '42501', null, 'B cannot log water for A');

select pg_temp.login('c');
select is((select count(*) from water_entries), 0::bigint, 'a household member sees no water without a grant');
select pg_temp.login('a');
insert into sharing_grants (profile_id, household_id, grantee_profile_id, category)
  values (current_setting('t.a')::uuid, current_setting('t.ha')::uuid, current_setting('t.c')::uuid, 'nutrition');
select pg_temp.login('c');
select is((select count(*) from water_entries), 1::bigint, 'a nutrition grant lets a member read the water');
select is((select count(*) from food_favorites), 2::bigint, 'and the favorites');
select is(pg_temp.affected($$ update water_entries set volume = 1 $$), 0::bigint, 'a grant is read-only');

-------- Deletes win over a replayed insert for water, whose ids are never reused
select pg_temp.login('a');
select is(pg_temp.affected($$ delete from water_entries $$), 1::bigint, 'A can delete A''s water');
insert into water_entries (id, profile_id, logged_at, local_date, volume, volume_unit, volume_ml)
  values ('74000000-0000-7000-8000-000000000001', current_setting('t.a')::uuid, now(), current_date, 8, 'fl_oz', 1);
select is((select count(*) from water_entries), 0::bigint, 'replaying its insert does not bring it back');

select * from finish();
rollback;
