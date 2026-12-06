-- Open Food Facts catalogue import (PLAN.md step 1.3, "Open Food Facts import").
--
-- tools/importers (`off`) writes Open Food Facts products as catalogue foods (source open_food_facts), keyed by the
-- product's code, with the barcode in its 14-digit form. They serve barcode lookup only (docs/FEATURES.md, Nutrition:
-- Open Food Facts is used for barcodes): the API's GET /foods/barcode/{code}/off reads them by barcode
-- (foods_barcode_idx) before it asks Open Food Facts. Name search stays on USDA FoodData Central, so this replaces
-- search_catalogue_foods (20261108000002) with the same signature, matching and ranking, leaving Open Food Facts rows
-- out. That keeps crowd-sourced rows out of search results and keeps an unindexed scan over an import of up to millions
-- of products off the search path. Grants on the function are kept by create or replace.
--
-- Leaving the rows out of the results isn't enough once millions are imported: the filter alone would still scan
-- them. foods_catalogue_search_idx covers only the rows search can return (catalogue, not Open Food Facts), and its
-- predicate is the function's own, so the planner can read the USDA rows through it without visiting the imported
-- ones.
create index foods_catalogue_search_idx on public.foods (name)
  where household_id is null and source <> 'open_food_facts';

create or replace function public.search_catalogue_foods(query text, max_results integer default 20)
returns table (
  id uuid,
  source text,
  name text,
  brand text,
  basis text,
  energy_100 double precision,
  protein_100 double precision,
  carbohydrate_100 double precision,
  fat_100 double precision,
  nutrients_100 jsonb,
  portions jsonb
)
language sql stable security invoker set search_path = '' as $$
  with q as (
    select lower(btrim(coalesce(query, ''))) as whole,
           array(
             select replace(replace(replace(w, '\', '\\'), '%', '\%'), '_', '\_')
             from unnest(regexp_split_to_array(lower(btrim(coalesce(query, ''))), '\s+')) as w
             where w <> ''
           ) as words
  )
  select f.id, f.source, f.name, f.brand, f.basis, f.energy_100, f.protein_100, f.carbohydrate_100, f.fat_100,
         f.nutrients_100, f.portions
  from public.foods f, q
  where f.household_id is null
    and f.source <> 'open_food_facts'
    and char_length(q.whole) between 2 and 100
    and cardinality(q.words) >= 1
    and not exists (
      select 1 from unnest(q.words) as w
      where not (lower(f.name) like '%' || w || '%' escape '\'
                 or lower(coalesce(f.brand, '')) like '%' || w || '%' escape '\')
    )
  order by
    (lower(f.name) like replace(replace(replace(q.whole, '\', '\\'), '%', '\%'), '_', '\_') || '%' escape '\') desc,
    (lower(f.name) like q.words[1] || '%' escape '\') desc,
    char_length(f.name),
    f.name,
    f.id
  limit greatest(1, least(coalesce(max_results, 20), 50))
$$;
