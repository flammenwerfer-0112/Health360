-- Delete wins over a stale insert (20261206000004_delete_wins.sql, ADR 0006): a deleted row stays deleted when a
-- device replays its insert, while rows with a derived (UUIDv8) id can still be created again. Runs as `authenticated`.
begin;
create extension if not exists pgtap with schema extensions;
select plan(31);

-------- Every synced user table is covered, now and in every later migration
-- G tables: reference data only the server writes. Every other table in the publication holds users' rows.
create temp table reference_tables(relname text);
insert into reference_tables values ('reference_datasets'), ('metric_definitions'), ('nutrients');

select is_empty(
  $$ select p.tablename::text from pg_publication_tables p
     where p.pubname = 'powersync' and p.tablename not in (select relname from reference_tables)
       and not exists (select 1 from pg_trigger t where t.tgrelid = format('%I.%I', p.schemaname, p.tablename)::regclass
                       and t.tgfoid = 'private.record_deleted_row'::regproc)
     order by 1 $$,
  'every synced user table records its deletes (call private.track_deletes in the migration that adds it)');
select is_empty(
  $$ select p.tablename::text from pg_publication_tables p
     where p.pubname = 'powersync' and p.tablename not in (select relname from reference_tables)
       and not exists (select 1 from pg_trigger t where t.tgrelid = format('%I.%I', p.schemaname, p.tablename)::regclass
                       and t.tgfoid = 'private.skip_deleted_row'::regproc)
     order by 1 $$,
  'every synced user table skips inserts of deleted rows');
select is_empty(
  $$ select p.tablename::text from pg_publication_tables p
     where p.pubname = 'powersync' and p.tablename not in (select relname from reference_tables)
       and not exists (select 1 from pg_trigger t where t.tgrelid = format('%I.%I', p.schemaname, p.tablename)::regclass
                       and t.tgfoid = 'private.undo_deleted_insert'::regproc)
     order by 1 $$,
  'every synced user table undoes an insert that raced a delete');
select is_empty(
  $$ select t.tgrelid::regclass::text from pg_trigger t
     where t.tgfoid = 'private.skip_deleted_row'::regproc
       and exists (select 1 from pg_trigger o
                   where o.tgrelid = t.tgrelid and o.oid <> t.oid and not o.tgisinternal
                     and o.tgtype & 2 = 2 and o.tgtype & 4 = 4 and o.tgname::text collate "C" < t.tgname::text collate "C") $$,
  'the skip trigger is the first BEFORE INSERT trigger, so no canonicalizing trigger can reject a replay first');
select is(
  (select array_agg(column_name::text order by ordinal_position) from information_schema.columns
   where table_schema = 'private' and table_name = 'deleted_rows'),
  array['table_name', 'row_id', 'profile_id', 'household_id', 'deleted_at', 'owner_id'],
  'a tombstone holds ids and a time, nothing from the row');

insert into auth.users (id, email) values
  ('00000000-0000-0000-0000-00000000000a', 'a@example.com'),
  ('00000000-0000-0000-0000-00000000000b', 'b@example.com');
select set_config('t.a', (select id::text from profiles where user_id = '00000000-0000-0000-0000-00000000000a'), true);
select set_config('t.ha', (select household_id::text from household_members where profile_id = current_setting('t.a')::uuid), true);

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

-- Whether a tombstone exists, read as the table owner: authenticated can't read private.deleted_rows.
create function pg_temp.tombstoned(tbl text, row_id uuid) returns boolean language sql security definer as $$
  select exists (select 1 from private.deleted_rows d where d.table_name = tbl and d.row_id = tombstoned.row_id);
$$;
grant execute on function pg_temp.tombstoned(text, uuid) to authenticated;

-- A weigh-in uploaded the way PostgrestWriter.PutAsync sends it: an upsert on the id.
create function pg_temp.put_weight(id uuid, profile uuid, kg double precision, grp uuid default null) returns void language sql as $$
  insert into measurements (id, profile_id, metric_code, category, value, unit, value_canonical, measured_at, local_date,
                            source, group_id)
  values (id, profile, 'weight', 'body', kg, 'kg', kg, '2026-12-01T07:00:00Z', '2026-12-01', 'manual', grp)
  on conflict (id) do update set value = excluded.value, unit = excluded.unit, value_canonical = excluded.value_canonical;
$$;
grant execute on function pg_temp.put_weight(uuid, uuid, double precision, uuid) to authenticated;

set local role authenticated;
select pg_temp.login('a');

-------- A replayed insert of a deleted row is skipped, without an error
select lives_ok(
  format($$ select pg_temp.put_weight('0190a0b0-0000-7000-8000-000000000001', %L, 80) $$, current_setting('t.a')),
  'A uploads a weigh-in');
select is(pg_temp.affected($$ delete from measurements where id = '0190a0b0-0000-7000-8000-000000000001' $$), 1::bigint,
  'another of A''s devices deletes it');
select lives_ok(
  format($$ select pg_temp.put_weight('0190a0b0-0000-7000-8000-000000000001', %L, 80) $$, current_setting('t.a')),
  'the first device''s retried upload succeeds, so it is neither retried again nor quarantined');
select is((select count(*) from measurements where id = '0190a0b0-0000-7000-8000-000000000001'), 0::bigint,
  'and the deleted weigh-in does not come back');
select is(
  pg_temp.affected(format($$ insert into measurements (id, profile_id, metric_code, category, value, unit, value_canonical,
                                                       measured_at, local_date, source)
                             values ('0190a0b0-0000-7000-8000-000000000001', %L, 'weight', 'body', 81, 'kg', 81,
                                     '2026-12-01T07:00:00Z', '2026-12-01', 'manual') $$, current_setting('t.a'))),
  0::bigint, 'a plain insert of the deleted id is skipped too');
select ok(pg_temp.tombstoned('measurements', '0190a0b0-0000-7000-8000-000000000001'),
  'the delete left a tombstone');
select ok(not pg_temp.tombstoned('measurements', '0190a0b0-0000-7000-8000-0000000000ff'),
  'a row that never existed was not deleted');
select ok(not pg_temp.tombstoned('workout_sessions', '0190a0b0-0000-7000-8000-000000000001'),
  'a tombstone answers only for its own table');

select is(
  pg_temp.affected(format($$ insert into measurements (id, profile_id, metric_code, category, value, unit, value_canonical,
                                                       measured_at, local_date, source)
                             values ('0190a0b0-0000-7000-8000-000000000001', %L, 'weight', 'body', 81, 'not-a-unit', 81,
                                     '2026-12-01T07:00:00Z', '2026-12-01', 'manual') $$, current_setting('t.a'))),
  0::bigint, 'a replay whose values would no longer pass the table''s checks is skipped, not quarantined');

-------- Updates of rows that still exist are unchanged
select pg_temp.put_weight('0190a0b0-0000-7000-8000-000000000002', current_setting('t.a')::uuid, 70);
select pg_temp.put_weight('0190a0b0-0000-7000-8000-000000000002', current_setting('t.a')::uuid, 71);
select is((select value from measurements where id = '0190a0b0-0000-7000-8000-000000000002'), 71::double precision,
  'an upsert of a row that was never deleted still updates it');

-------- Cascaded deletes leave tombstones for the children
insert into measurement_groups (id, profile_id, kind, measured_at, local_date)
values ('0190a0b0-0000-7000-8000-000000000010', current_setting('t.a')::uuid, 'dexa', '2026-12-01T07:00:00Z', '2026-12-01');
select pg_temp.put_weight('0190a0b0-0000-7000-8000-000000000011', current_setting('t.a')::uuid, 79,
  '0190a0b0-0000-7000-8000-000000000010');
delete from measurement_groups where id = '0190a0b0-0000-7000-8000-000000000010';
select ok(pg_temp.tombstoned('measurements', '0190a0b0-0000-7000-8000-000000000011'),
  'deleting a group tombstones the measurements it deleted');
insert into measurement_groups (id, profile_id, kind, measured_at, local_date)
values ('0190a0b0-0000-7000-8000-000000000010', current_setting('t.a')::uuid, 'dexa', '2026-12-01T07:00:00Z', '2026-12-01');
select pg_temp.put_weight('0190a0b0-0000-7000-8000-000000000011', current_setting('t.a')::uuid, 79,
  '0190a0b0-0000-7000-8000-000000000010');
select is((select count(*) from measurement_groups where id = '0190a0b0-0000-7000-8000-000000000010')
        + (select count(*) from measurements where id = '0190a0b0-0000-7000-8000-000000000011'),
  0::bigint, 'replaying the group and its measurement brings neither back');

-------- Household rows
insert into exercises (id, household_id, name, tracking_type)
values ('0190a0b0-0000-7000-8000-000000000020', current_setting('t.ha')::uuid, 'Delete-wins squat', 'weight_reps');
delete from exercises where id = '0190a0b0-0000-7000-8000-000000000020';
select is(
  pg_temp.affected(format($$ insert into exercises (id, household_id, name, tracking_type)
                             values ('0190a0b0-0000-7000-8000-000000000020', %L, 'Delete-wins squat', 'weight_reps')
                             on conflict (id) do update set name = excluded.name $$, current_setting('t.ha'))),
  0::bigint, 'a deleted custom exercise is not recreated by a replayed upsert');
select ok(pg_temp.tombstoned('exercises', '0190a0b0-0000-7000-8000-000000000020'),
  'deleting a household row leaves a tombstone too');

-------- Derived (UUIDv8) ids may be deleted and created again
insert into measurements (id, profile_id, metric_code, category, value, unit, value_canonical, measured_at, local_date, source)
values ('0190a0b0-0000-7000-8000-000000000030', current_setting('t.a')::uuid, 'max_hr', 'physiology', 190, 'bpm', 190,
        '2026-10-01T07:00:00Z', '2026-10-01', 'lab');
insert into metric_pins (id, profile_id, metric_code, category, target, measurement_id)
values (private.metric_pin_id(current_setting('t.a')::uuid, 'max_hr'), current_setting('t.a')::uuid, 'max_hr', 'body',
        'measurement', '0190a0b0-0000-7000-8000-000000000030');
delete from metric_pins where metric_code = 'max_hr';
select ok(not pg_temp.tombstoned('metric_pins', private.metric_pin_id(current_setting('t.a')::uuid, 'max_hr')),
  'unpinning leaves no tombstone');
select is(
  pg_temp.affected(format($$ insert into metric_pins (id, profile_id, metric_code, category, target)
                             values (%L, %L, 'max_hr', 'body', 'estimate')
                             on conflict (id) do update set target = excluded.target $$,
                          private.metric_pin_id(current_setting('t.a')::uuid, 'max_hr'), current_setting('t.a'))),
  1::bigint, 'pinning the metric again creates the pin again (same derived id)');

-------- RLS still refuses other users' writes, and tombstones stay private
select pg_temp.login('b');
select throws_ok(
  format($$ select pg_temp.put_weight('0190a0b0-0000-7000-8000-000000000001', %L, 80) $$, current_setting('t.a')),
  '42501', null, 'B''s forged insert of A''s deleted row is still refused, not silently skipped');
select is(
  pg_temp.affected(format($$ insert into measurements (id, profile_id, metric_code, category, value, unit, value_canonical,
                                                       measured_at, local_date, source)
                             values ('0190a0b0-0000-7000-8000-000000000001', %L, 'weight', 'body', 80, 'kg', 80,
                                     '2026-12-01T07:00:00Z', '2026-12-01', 'manual') $$,
                          (select id from profiles where user_id = '00000000-0000-0000-0000-00000000000b'))),
  1::bigint, 'B inserting A''s deleted id under B''s own profile is treated as any unused id, so it reveals nothing');
select ok(not private.is_tombstoned('measurements', '0190a0b0-0000-7000-8000-000000000001', 'profile',
                                    current_setting('t.a')::uuid),
  'is_tombstoned does not answer B about A''s rows');
select is(pg_temp.affected($$ delete from measurements where id = '0190a0b0-0000-7000-8000-000000000001' $$), 1::bigint,
  'B deletes the row B made with that id');
select is(
  pg_temp.affected(format($$ insert into measurements (id, profile_id, metric_code, category, value, unit, value_canonical,
                                                       measured_at, local_date, source)
                             values ('0190a0b0-0000-7000-8000-000000000001', %L, 'weight', 'body', 80, 'kg', 80,
                                     '2026-12-01T07:00:00Z', '2026-12-01', 'manual') $$,
                          (select id from profiles where user_id = '00000000-0000-0000-0000-00000000000b'))),
  0::bigint, 'and B''s replay of it is skipped: each owner keeps its own tombstone for a reused id');
select throws_ok($$ select count(*) from private.deleted_rows $$, '42501', null, 'authenticated cannot read tombstones');
select throws_ok(
  $$ select private.track_deletes('public.measurements', 'profile_id', 'profile') $$,
  '42501', null, 'authenticated cannot attach triggers with track_deletes');

-------- System rows belong to the importers and keep no tombstones
reset role;
insert into exercises (id, name, tracking_type, external_id)
values ('0190a0b0-0000-7000-8000-000000000040', 'Imported press', 'weight_reps', 'delete-wins-test');
delete from exercises where id = '0190a0b0-0000-7000-8000-000000000040';
insert into exercises (id, name, tracking_type, external_id)
values ('0190a0b0-0000-7000-8000-000000000040', 'Imported press', 'weight_reps', 'delete-wins-test');
select is((select count(*) from exercises where id = '0190a0b0-0000-7000-8000-000000000040'), 1::bigint,
  'an importer can delete and re-import a system exercise');
select is((select count(*) from private.deleted_rows where row_id = '0190a0b0-0000-7000-8000-000000000040'), 0::bigint,
  'and no tombstone is kept for it');

-- A maintenance role with no signed-in user is bound by tombstones too.
select set_config('request.jwt.claims', '', true);
select is(
  pg_temp.affected(format($$ insert into measurements (id, profile_id, metric_code, category, value, unit, value_canonical,
                                                       measured_at, local_date, source)
                             values ('0190a0b0-0000-7000-8000-000000000001', %L, 'weight', 'body', 80, 'kg', 80,
                                     '2026-12-01T07:00:00Z', '2026-12-01', 'manual') $$, current_setting('t.a'))),
  0::bigint, 'the server''s own role cannot recreate a deleted row either');

select * from finish();
rollback;
