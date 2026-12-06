-- Open Food Facts catalogue rows (tools/importers `off`): read by barcode for barcode lookup, never returned by name
-- search, and written only by the importer. Runs as `authenticated`.
begin;
create extension if not exists pgtap with schema extensions;
select plan(4);

insert into auth.users (id, email) values ('00000000-0000-0000-0000-00000000000a', 'a@example.com');
select set_config('t.ha', (select household_id::text from household_members m join profiles p on p.id = m.profile_id
  where p.user_id = '00000000-0000-0000-0000-00000000000a'), true);

-- As the importer writes them: the code as Open Food Facts stores it, the barcode in its 14-digit form.
insert into foods (id, source, external_id, barcode, name, brand, basis, energy_100, protein_100, portions) values
  ('51000000-0000-0000-0000-000000000001', 'open_food_facts', '3017620422003', '03017620422003', 'Hazelnut spread', 'Brand', 'g', 539, 6.3,
   '[{"name": "1 serving", "amount": 15}]'),
  ('51000000-0000-0000-0000-000000000002', 'usda_fdc', '9', null, 'Hazelnuts, raw', null, 'g', 628, 15, '[]');

set local role authenticated;
select set_config('request.jwt.claims', json_build_object(
  'sub', '00000000-0000-0000-0000-00000000000a', 'role', 'authenticated')::text, true);

select is(array(select name from search_catalogue_foods('hazelnut')), array['Hazelnuts, raw'],
  'name search leaves Open Food Facts rows out');
select is((select count(*) from search_catalogue_foods('brand')), 0::bigint,
  'an Open Food Facts brand is not searched either');
select is(
  (select external_id from foods where household_id is null and source = 'open_food_facts' and barcode = '03017620422003'),
  '3017620422003', 'a signed-in user reads an imported product by its barcode');
select throws_ok(
  $$ insert into foods (source, external_id, barcode, name, basis) values ('open_food_facts', '96385074', '00000096385074', 'Mine', 'g') $$,
  '42501', null, 'users cannot write catalogue rows');
select * from finish();
rollback;
