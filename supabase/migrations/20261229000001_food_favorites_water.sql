-- Favorites and water (PLAN.md step 1.3; docs/FEATURES.md, Nutrition).
--
--   food_favorites (U)  a household food or recipe, or a saved meal, a profile keeps at hand on the Food tab.
--   water_entries  (U)  one drink of water, as entered and in ml.
--   water_targets  (U)  one row per profile: how much water it means to drink a day.
--
-- Copying a meal or a day needs no schema: food_log_entries.entry_method already allows 'copy'.
--
-- Access follows the food log: the owner reads and writes, a household member reads only with a 'nutrition' grant.

-------------------------------------------------------------------------------
-- food_favorites (U)
-------------------------------------------------------------------------------

-- The id of a profile's favorite: a UUIDv8 (RFC 9562 §5.8) from the first 128 bits of
-- SHA-256('health360/food_favorites/<profile id>/<food, recipe or saved_meal>/<its id>'), as private.food_copy_id builds copies'
-- ids. Every device computes the same id (Health360.Domain FoodFavorite), so marking the same food on two offline
-- devices upserts one row. A derived id leaves no tombstone (ADR 0006): a favorite can be removed and added again.
create function private.food_favorite_id(profile_id uuid, food_id uuid, recipe_id uuid, saved_meal_id uuid) returns uuid
language plpgsql immutable set search_path = '' as $$
declare
  h bytea := substring(
    pg_catalog.sha256(convert_to('health360/food_favorites/' || profile_id::text || '/'
      || case when food_id is not null then 'food/' || food_id::text
              when recipe_id is not null then 'recipe/' || recipe_id::text
              else 'saved_meal/' || saved_meal_id::text end, 'UTF8')) from 1 for 16);
begin
  h := set_byte(h, 6, (get_byte(h, 6) & 15) | 128); -- version 8
  h := set_byte(h, 8, (get_byte(h, 8) & 63) | 128); -- RFC 9562 variant
  return encode(h, 'hex')::uuid;
end $$;

-- The target ids are not foreign keys, like the log's: a food another member deleted meanwhile must not turn a favorite
-- made offline into a failed upload. They prove nothing about access: the app shows a favorite only by joining it to a
-- food, recipe or saved meal on the device, so one whose target is gone is simply not listed.
create table public.food_favorites (
  id uuid primary key,
  profile_id uuid not null references public.profiles (id) on delete cascade,
  food_id uuid,
  recipe_id uuid,
  saved_meal_id uuid,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  constraint food_favorites_one_target check (num_nonnulls(food_id, recipe_id, saved_meal_id) = 1),
  -- The primary key then allows one row per profile and target (see 20261031000007 for why there is no
  -- separate unique constraint).
  constraint food_favorites_id check (id = private.food_favorite_id(profile_id, food_id, recipe_id, saved_meal_id))
);
create index food_favorites_profile_idx on public.food_favorites (profile_id);
create trigger food_favorites_updated_at before update on public.food_favorites
  for each row execute function private.set_updated_at();

-------------------------------------------------------------------------------
-- water_entries (U)
-------------------------------------------------------------------------------

create table public.water_entries (
  id uuid primary key default gen_random_uuid(),
  profile_id uuid not null references public.profiles (id) on delete cascade,
  logged_at timestamptz not null,
  local_date date not null,
  -- The volume as entered; volume_ml is recomputed by trigger.
  volume double precision not null check (volume > 0 and volume < 'Infinity'),
  volume_unit text not null check (volume_unit in ('ml', 'l', 'fl_oz', 'cup')),
  volume_ml double precision not null check (volume_ml > 0 and volume_ml < 'Infinity'),
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now()
);
create index water_entries_profile_idx on public.water_entries (profile_id, local_date);
create trigger water_entries_updated_at before update on public.water_entries
  for each row execute function private.set_updated_at();

-- Shared by water_entries and water_targets, whose volume columns are the same.
create function private.water_volume_canonical() returns trigger
language plpgsql set search_path = '' as $$
begin
  new.volume_ml := private.convert_unit(new.volume, new.volume_unit, 'ml');
  return new;
end $$;

create trigger water_entries_canonical before insert or update on public.water_entries
  for each row execute function private.water_volume_canonical();

-------------------------------------------------------------------------------
-- water_targets (U)
-------------------------------------------------------------------------------

-- Apart from nutrition_targets: a row there can't exist without energy and macronutrient settings, so a water target
-- kept in it would store targets the member never chose. No row means no target. The id is derived from the profile
-- (Health360.LocalDb WaterTargetStore.IdFor), so targets set offline on two devices end as one row.
create function private.water_target_id(profile_id uuid) returns uuid
language plpgsql immutable set search_path = '' as $$
declare
  h bytea := substring(
    pg_catalog.sha256(convert_to('health360/water_targets/' || profile_id::text, 'UTF8')) from 1 for 16);
begin
  h := set_byte(h, 6, (get_byte(h, 6) & 15) | 128); -- version 8
  h := set_byte(h, 8, (get_byte(h, 8) & 63) | 128); -- RFC 9562 variant
  return encode(h, 'hex')::uuid;
end $$;

create table public.water_targets (
  id uuid primary key,
  profile_id uuid not null references public.profiles (id) on delete cascade,
  -- The daily volume as entered; volume_ml is recomputed by trigger.
  volume double precision not null check (volume > 0 and volume < 'Infinity'),
  volume_unit text not null check (volume_unit in ('ml', 'l', 'fl_oz', 'cup')),
  volume_ml double precision not null check (volume_ml > 0 and volume_ml < 'Infinity'),
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  constraint water_targets_id check (id = private.water_target_id(profile_id))
);
create index water_targets_profile_idx on public.water_targets (profile_id);
create trigger water_targets_updated_at before update on public.water_targets
  for each row execute function private.set_updated_at();
create trigger water_targets_canonical before insert or update on public.water_targets
  for each row execute function private.water_volume_canonical();

-------------------------------------------------------------------------------
-- Grants and row level security
-------------------------------------------------------------------------------

-- The id checks run with the caller's rights (00_rls_coverage checks the grants).
revoke all on function private.food_favorite_id(uuid, uuid, uuid, uuid) from public, anon;
grant execute on function private.food_favorite_id(uuid, uuid, uuid, uuid) to authenticated;
revoke all on function private.water_target_id(uuid) from public, anon;
grant execute on function private.water_target_id(uuid) to authenticated;
revoke all on function private.water_volume_canonical() from public, anon;

alter table public.food_favorites enable row level security;
alter table public.water_entries enable row level security;
alter table public.water_targets enable row level security;
revoke all on public.food_favorites, public.water_entries, public.water_targets from anon;

create policy food_favorites_select on public.food_favorites for select to authenticated
  using (profile_id in (select private.readable_profile_ids('nutrition')));
create policy food_favorites_insert on public.food_favorites for insert to authenticated
  with check (profile_id in (select private.my_profile_ids()));
create policy food_favorites_update on public.food_favorites for update to authenticated
  using (profile_id in (select private.my_profile_ids()))
  with check (profile_id in (select private.my_profile_ids()));
create policy food_favorites_delete on public.food_favorites for delete to authenticated
  using (profile_id in (select private.my_profile_ids()));

create policy water_entries_select on public.water_entries for select to authenticated
  using (profile_id in (select private.readable_profile_ids('nutrition')));
create policy water_entries_insert on public.water_entries for insert to authenticated
  with check (profile_id in (select private.my_profile_ids()));
create policy water_entries_update on public.water_entries for update to authenticated
  using (profile_id in (select private.my_profile_ids()))
  with check (profile_id in (select private.my_profile_ids()));
create policy water_entries_delete on public.water_entries for delete to authenticated
  using (profile_id in (select private.my_profile_ids()));

create policy water_targets_select on public.water_targets for select to authenticated
  using (profile_id in (select private.readable_profile_ids('nutrition')));
create policy water_targets_insert on public.water_targets for insert to authenticated
  with check (profile_id in (select private.my_profile_ids()));
create policy water_targets_update on public.water_targets for update to authenticated
  using (profile_id in (select private.my_profile_ids()))
  with check (profile_id in (select private.my_profile_ids()));
create policy water_targets_delete on public.water_targets for delete to authenticated
  using (profile_id in (select private.my_profile_ids()));

-- Deletes win over replayed inserts (ADR 0006).
select private.track_deletes('public.food_favorites', 'profile_id', 'profile');
select private.track_deletes('public.water_entries', 'profile_id', 'profile');
select private.track_deletes('public.water_targets', 'profile_id', 'profile');

-- PowerSync: to the owner (the me stream).
alter publication powersync add table public.food_favorites, public.water_entries, public.water_targets;
