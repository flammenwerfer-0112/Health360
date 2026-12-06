-- Saved meals (saved_meals, saved_meal_items): a profile's named groups of log-entry snapshots, the owner's alone to
-- change, read by others only through a 'nutrition' grant, items bound to a meal of their own profile, and entries
-- logged from one marked 'saved_meal'. Runs as `authenticated`.
begin;
create extension if not exists pgtap with schema extensions;
select plan(23);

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

set local role authenticated;
select pg_temp.login('a');

-------- The owner saves a meal
select lives_ok(
  format($$ insert into saved_meals (id, profile_id, name, item_count) values ('73000000-0000-7000-8000-000000000001', %L, 'Weekday breakfast', 3) $$,
    current_setting('t.a')),
  'A can save a meal');
-- The base amount sent is wrong on purpose: the server recomputes it from the amount as entered.
select lives_ok(
  format($$ insert into saved_meal_items (id, profile_id, saved_meal_id, position, food_id, name, quantity, quantity_unit, basis,
    base_amount, energy, protein, nutrients) values ('73000000-0000-7000-8000-000000000011', %L, '73000000-0000-7000-8000-000000000001',
    0, gen_random_uuid(), 'Oats', 2, 'oz', 'g', 1, 220, 7.5, '{"fiber": 6}') $$, current_setting('t.a')),
  'A can add a food item');
select is((select base_amount from saved_meal_items where id = '73000000-0000-7000-8000-000000000011'),
  2 * 28.349523125::double precision, 'the item''s base amount is recomputed as for a log entry');
select lives_ok(
  format($$ insert into saved_meal_items (profile_id, saved_meal_id, position, recipe_id, name, quantity, quantity_unit, energy,
    incomplete_nutrients) values (%L, '73000000-0000-7000-8000-000000000001', 1, gen_random_uuid(), 'Porridge', 1, 'serving', 300,
    '["fiber"]') $$, current_setting('t.a')),
  'A can add a recipe item in servings');
select lives_ok(
  format($$ insert into saved_meal_items (profile_id, saved_meal_id, position, name, energy, is_estimate)
    values (%L, '73000000-0000-7000-8000-000000000001', 2, 'Coffee', 5, true) $$, current_setting('t.a')),
  'A can add a quick-add item without an amount');

-------- Constraints
select throws_ok(
  format($$ insert into saved_meals (profile_id, name, item_count) values (%L, '  ', 1) $$, current_setting('t.a')),
  '23514', null, 'a saved meal needs a name');
select throws_ok(
  format($$ insert into saved_meals (profile_id, name, item_count) values (%L, 'Empty', 0) $$, current_setting('t.a')),
  '23514', null, 'a saved meal holds at least one item');
select throws_ok(
  format($$ insert into saved_meal_items (profile_id, saved_meal_id, position, food_id, name, quantity, quantity_unit, basis, base_amount)
    values (%L, '73000000-0000-7000-8000-000000000001', 3, gen_random_uuid(), 'Flour', 1, 'cup', 'g', 120) $$, current_setting('t.a')),
  '23514', null, 'a unit of the wrong dimension is refused');
select throws_ok(
  format($$ insert into saved_meal_items (profile_id, saved_meal_id, position, name, quantity, quantity_unit)
    values (%L, '73000000-0000-7000-8000-000000000001', 3, 'Soup', 1, 'serving') $$, current_setting('t.a')),
  '23514', null, 'servings need a recipe');
select throws_ok(
  format($$ insert into saved_meal_items (profile_id, saved_meal_id, position, name, energy)
    values (%L, '73000000-0000-7000-8000-000000000001', 3, 'Toast', -1) $$, current_setting('t.a')),
  '23514', null, 'nutrient amounts can''t be negative');
select throws_ok(
  format($$ insert into saved_meal_items (profile_id, saved_meal_id, position, name, nutrients)
    values (%L, '73000000-0000-7000-8000-000000000001', 3, 'Toast', '{"energy": 80}') $$, current_setting('t.a')),
  '23514', null, 'the macronutrients have their own columns');

-------- An entry logged from a saved meal
select lives_ok(
  format($$ insert into food_log_entries (profile_id, logged_at, local_date, meal, entry_method, name, energy)
    values (%L, now(), current_date, 'breakfast', 'saved_meal', 'Coffee', 5) $$, current_setting('t.a')),
  'an entry can be logged from a saved meal');

-------- Others
select pg_temp.login('b');
select is((select count(*) from saved_meals), 0::bigint, 'B cannot see A''s saved meals');
select is((select count(*) from saved_meal_items), 0::bigint, 'B cannot see A''s items');
select is(pg_temp.affected($$ update saved_meals set name = 'Mine' $$), 0::bigint, 'B cannot rename A''s saved meal');
select is(pg_temp.affected($$ delete from saved_meal_items $$), 0::bigint, 'B cannot delete A''s items');
select throws_ok(
  format($$ insert into saved_meal_items (profile_id, saved_meal_id, position, name, energy)
    values (%L, '73000000-0000-7000-8000-000000000001', 3, 'Cake', 400) $$, current_setting('t.b')),
  '23503', null, 'B cannot add an item to A''s saved meal under B''s own profile');
select throws_ok(
  format($$ insert into saved_meals (profile_id, name, item_count) values (%L, 'Theirs', 1) $$, current_setting('t.a')),
  '42501', null, 'B cannot save a meal for A');

select pg_temp.login('c');
select is((select count(*) from saved_meals), 0::bigint, 'a household member sees no saved meals without a grant');
select pg_temp.login('a');
insert into sharing_grants (profile_id, household_id, grantee_profile_id, category)
  values (current_setting('t.a')::uuid, current_setting('t.ha')::uuid, current_setting('t.c')::uuid, 'nutrition');
select pg_temp.login('c');
select is((select count(*) from saved_meal_items), 3::bigint, 'a nutrition grant lets a member read the items');
select is(pg_temp.affected($$ update saved_meals set name = 'x' $$), 0::bigint, 'a grant is read-only');

select pg_temp.login('a');
select is(pg_temp.affected($$ delete from saved_meals $$), 1::bigint, 'A can delete A''s saved meal');
select is((select count(*) from saved_meal_items), 0::bigint, 'deleting a saved meal deletes its items');

select * from finish();
rollback;
