-- Saved meals (PLAN.md §2.3 and step 1.3; docs/FEATURES.md, Nutrition).
--
--   saved_meals      (U)  a named group of things a profile eats together ("weekday breakfast").
--   saved_meal_items (U)  one thing in a saved meal, in order: the same snapshot a food log entry keeps.
--
-- A saved meal is made from entries already logged, and logging it writes one food_log_entries row per item, with
-- entry_method 'saved_meal'. Each item keeps its own name and nutrient snapshot for its amount, as a log entry does,
-- so a saved meal can be logged offline and never changes when a food or recipe is corrected or deleted later. The
-- item's food_id and recipe_id record where it came from and are copied onto the entries; like the log's, they are
-- not foreign keys.
--
-- Access follows the food log: the owner reads and writes, a household member reads only with a 'nutrition' grant.
-- Items carry profile_id with a composite foreign key to their meal, so an item can't join another profile's meal.

-------------------------------------------------------------------------------
-- saved_meals, saved_meal_items (U)
-------------------------------------------------------------------------------

create table public.saved_meals (
  id uuid primary key default gen_random_uuid(),
  profile_id uuid not null references public.profiles (id) on delete cascade,
  name text not null check (char_length(btrim(name)) between 1 and 120),
  -- How many items the meal was saved with. Its items upload and sync one row at a time, so a device that has only
  -- some of them knows the meal isn't complete there yet and doesn't log part of it.
  item_count integer not null check (item_count between 1 and 50),
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  -- Lets items reference a meal of the same profile only.
  unique (id, profile_id)
);
create index saved_meals_profile_idx on public.saved_meals (profile_id);
create trigger saved_meals_updated_at before update on public.saved_meals
  for each row execute function private.set_updated_at();

-- The columns and checks of food_log_entries that describe what was eaten, without the date and meal.
create table public.saved_meal_items (
  id uuid primary key default gen_random_uuid(),
  profile_id uuid not null references public.profiles (id) on delete cascade,
  saved_meal_id uuid not null,
  position integer not null check (position >= 0),
  food_id uuid,
  recipe_id uuid,
  name text not null check (char_length(btrim(name)) between 1 and 200),
  brand text check (char_length(btrim(brand)) between 1 and 120),
  quantity double precision check (quantity >= 0 and quantity < 'Infinity'),
  quantity_unit text check (quantity_unit in ('g', 'kg', 'oz', 'lb', 'ml', 'l', 'fl_oz', 'cup', 'tbsp', 'tsp', 'portion', 'serving')),
  portion_name text check (char_length(btrim(portion_name)) between 1 and 80),
  basis text check (basis in ('g', 'ml')),
  base_amount double precision check (base_amount >= 0 and base_amount < 'Infinity'),
  energy double precision check (energy >= 0 and energy < 'Infinity'),
  protein double precision check (protein >= 0 and protein < 'Infinity'),
  carbohydrate double precision check (carbohydrate >= 0 and carbohydrate < 'Infinity'),
  fat double precision check (fat >= 0 and fat < 'Infinity'),
  nutrients jsonb not null default '{}'::jsonb check (private.is_nutrient_map(nutrients)),
  incomplete_nutrients jsonb not null default '[]'::jsonb check (private.is_nutrient_codes(incomplete_nutrients)),
  is_estimate boolean not null default false,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  constraint saved_meal_items_quantity_pair check ((quantity is null) = (quantity_unit is null)),
  constraint saved_meal_items_portion check ((quantity_unit is not distinct from 'portion') = (portion_name is not null)),
  constraint saved_meal_items_serving check (quantity_unit is distinct from 'serving' or recipe_id is not null),
  constraint saved_meal_items_base_pair check ((basis is null) = (base_amount is null)),
  constraint saved_meal_items_unit_basis check (quantity_unit is null or quantity_unit = 'serving' or basis is not null),
  foreign key (saved_meal_id, profile_id) references public.saved_meals (id, profile_id) on delete cascade
);
create index saved_meal_items_meal_idx on public.saved_meal_items (saved_meal_id, position);
create index saved_meal_items_profile_idx on public.saved_meal_items (profile_id);
create trigger saved_meal_items_updated_at before update on public.saved_meal_items
  for each row execute function private.set_updated_at();

-- The amount as entered is converted as for a log entry (private.food_amount_base): a unit of the wrong dimension is
-- refused with a class 23 SQLSTATE, so the upload quarantines.
create function private.saved_meal_items_canonical() returns trigger
language plpgsql set search_path = '' as $$
begin
  new.base_amount := private.food_amount_base(new.quantity, new.quantity_unit, new.basis, new.base_amount);
  return new;
end $$;

create trigger saved_meal_items_canonical before insert or update on public.saved_meal_items
  for each row execute function private.saved_meal_items_canonical();

-------------------------------------------------------------------------------
-- Entries logged from a saved meal
-------------------------------------------------------------------------------

alter table public.food_log_entries drop constraint food_log_entries_entry_method_check;
alter table public.food_log_entries add constraint food_log_entries_entry_method_check
  check (entry_method in ('search', 'barcode', 'label_scan', 'recipe', 'quick_add', 'copy', 'manual', 'saved_meal'));

-------------------------------------------------------------------------------
-- Grants and row level security
-------------------------------------------------------------------------------

revoke all on function private.saved_meal_items_canonical() from public, anon;

alter table public.saved_meals enable row level security;
alter table public.saved_meal_items enable row level security;
revoke all on public.saved_meals, public.saved_meal_items from anon;

create policy saved_meals_select on public.saved_meals for select to authenticated
  using (profile_id in (select private.readable_profile_ids('nutrition')));
create policy saved_meals_insert on public.saved_meals for insert to authenticated
  with check (profile_id in (select private.my_profile_ids()));
create policy saved_meals_update on public.saved_meals for update to authenticated
  using (profile_id in (select private.my_profile_ids()))
  with check (profile_id in (select private.my_profile_ids()));
create policy saved_meals_delete on public.saved_meals for delete to authenticated
  using (profile_id in (select private.my_profile_ids()));

create policy saved_meal_items_select on public.saved_meal_items for select to authenticated
  using (profile_id in (select private.readable_profile_ids('nutrition')));
create policy saved_meal_items_insert on public.saved_meal_items for insert to authenticated
  with check (profile_id in (select private.my_profile_ids()));
create policy saved_meal_items_update on public.saved_meal_items for update to authenticated
  using (profile_id in (select private.my_profile_ids()))
  with check (profile_id in (select private.my_profile_ids()));
create policy saved_meal_items_delete on public.saved_meal_items for delete to authenticated
  using (profile_id in (select private.my_profile_ids()));

-- PowerSync: to the owner (the me stream).
alter publication powersync add table public.saved_meals, public.saved_meal_items;
