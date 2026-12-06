-- Delete wins over a stale insert (ADR 0006; PLAN.md §2.3, "RLS and sync").
--
-- Uploads are upserts by id (LocalDb PostgrestWriter.PutAsync): PowerSync replays a locally inserted row as a PUT
-- until the device has finished its queue transaction. If the first attempt reached the database but the device never
-- heard back, another device can sync the row and delete it before the retry arrives, and the retry then inserted the
-- deleted row again, under the same id, for every device that syncs it. The same happens when a quarantined insert is
-- retried after the row was deleted elsewhere.
--
-- Each delete of a user's row now leaves a tombstone in private.deleted_rows (table, id, owner). A later insert of a
-- tombstoned id is skipped: the BEFORE INSERT trigger returns null, so the upsert succeeds with no row, and the
-- device that sent it drops its local copy when sync applies the server's state. Nothing is quarantined and nothing
-- comes back.
--
-- Ids are UUIDv7 made on the client and never reused, so a tombstoned id can only be a replay of the deleted row.
-- Rows whose id is a UUIDv8 derived from a natural key (metric_pins, personal_records, nutrition_targets, a
-- household's copy of a catalogue food) are the exception: deleting and creating one again is how the app unpins a
-- metric and pins it again, or recomputes a record. For those, the last write wins, as before, and no tombstone is
-- kept. System rows (household_id null: catalogue foods and system exercises) belong to the importers and keep none.
--
-- Updates need nothing new: an update of a deleted row matches nothing, and LocalDb already quarantines it (PostgREST
-- answers with no rows) so the user can see the edit that was lost, while the row stays deleted.
--
-- Tombstones hold only ids and a time, never health data. They are kept indefinitely for now: a device can be offline
-- for any length of time. Pruning, if their number ever matters, must keep them longer than any client stays offline.
--
-- Every later migration that adds a synced user table must call private.track_deletes for it;
-- supabase/tests/database/15_delete_wins.test.sql fails CI otherwise.

create table private.deleted_rows (
  table_name text not null,
  row_id uuid not null,
  profile_id uuid,
  household_id uuid,
  deleted_at timestamptz not null default now(),
  -- One tombstone per owner: if an id was deleted under one owner and later used and deleted under another, each
  -- owner's replay is still recognised.
  owner_id uuid not null generated always as (coalesce(profile_id, household_id)) stored,
  primary key (table_name, row_id, owner_id),
  constraint deleted_rows_one_owner check ((profile_id is null) <> (household_id is null))
);
revoke all on private.deleted_rows from public, anon, authenticated;

-- True for a UUIDv8 (RFC 9562 §5.8): an id derived from a name, which may be deleted and created again.
create function private.is_derived_id(id uuid) returns boolean
language sql immutable set search_path = '' as $$
  select substr(id::text, 15, 1) = '8'
$$;

-- Whether the caller may write rows owned by this profile or household: the owner's own profiles and households,
-- as the U and H write policies allow. A caller with no signed-in user (the server's own maintenance role) may.
create function private.can_write_owner(profile_id uuid, household_id uuid) returns boolean
language sql stable security definer set search_path = '' as $$
  select coalesce((select auth.uid()) is null
                  or profile_id in (select private.my_profile_ids())
                  or household_id in (select private.my_household_ids()), false)
$$;

-- AFTER DELETE, for each row, on every synced user table. TG_ARGV[0] names the owner column and TG_ARGV[1] its kind,
-- 'profile' or 'household'. Cascaded deletes fire it too, so deleting a parent tombstones its children.
create function private.record_deleted_row() returns trigger
language plpgsql security definer set search_path = '' as $$
declare
  owner uuid := (to_jsonb(old) ->> tg_argv[0])::uuid;
begin
  if owner is null or private.is_derived_id(old.id) then
    return old;
  end if;
  insert into private.deleted_rows (table_name, row_id, profile_id, household_id)
  values (tg_table_name, old.id,
          case when tg_argv[1] = 'profile' then owner end,
          case when tg_argv[1] = 'household' then owner end)
  on conflict (table_name, row_id, owner_id) do update set deleted_at = excluded.deleted_at;
  return old;
end $$;

-- Whether this row's id was deleted from this table while it had this owner. A replay carries the owner the row had,
-- so matching it means a caller probing another owner's deleted id under their own owner learns nothing: the insert
-- goes ahead as for any unused id. It answers only for an owner the caller may write, so it reveals nobody else's.
create function private.is_tombstoned(table_name text, row_id uuid, owner_kind text, owner uuid) returns boolean
language sql stable security definer set search_path = '' as $$
  select private.can_write_owner(case when owner_kind = 'profile' then owner end,
                                 case when owner_kind = 'household' then owner end)
     and exists (select 1 from private.deleted_rows d
                 where d.table_name = is_tombstoned.table_name and d.row_id = is_tombstoned.row_id
                   and d.owner_id = owner
                   and (case when owner_kind = 'profile' then d.profile_id else d.household_id end) = owner)
$$;

-- BEFORE INSERT, for each row: skips the insert of a row that was deleted. The tombstone is honoured only for a caller
-- who may write the new row's owner, so a write that RLS refuses (another user's profile) is still refused, rather
-- than reported as done, and the tombstone's existence isn't revealed to anyone else.
create function private.skip_deleted_row() returns trigger
language plpgsql security definer set search_path = '' as $$
declare
  owner uuid := (to_jsonb(new) ->> tg_argv[0])::uuid;
begin
  -- Rows with no owner (system rows) and derived ids never have tombstones. A caller who may not write the owner
  -- gets no skip and takes no lock here; RLS refuses the insert.
  if new.id is null or owner is null or private.is_derived_id(new.id)
     or not private.can_write_owner(case when tg_argv[1] = 'profile' then owner end,
                                    case when tg_argv[1] = 'household' then owner end) then
    return new;
  end if;
  -- Waits for a delete of this id that hasn't committed yet, so the check below, which reads afresh, sees its
  -- tombstone. Without it, an upsert could find no tombstone, then wait on the row the delete holds and insert once the
  -- delete commits. FOR UPDATE is the lock the upsert takes anyway (PostgREST's merge-duplicates sets the id too, a key
  -- update), so concurrent upserts of one row queue here instead of each holding a weaker lock and deadlocking on the
  -- upgrade. Only a row with this owner is locked, so nobody can hold up another owner's row. A row lock rather than
  -- an advisory lock, so a delete takes no extra lock; a row that doesn't exist yet is covered by undo_deleted_insert.
  execute format('select 1 from %s where id = $1 and %I = $2 for update', tg_relid::regclass, tg_argv[0])
    using new.id, owner;
  if private.is_tombstoned(tg_table_name, new.id, tg_argv[1], owner) then
    return null;
  end if;
  return new;
end $$;

-- AFTER INSERT, for each row: removes a row whose insert got past skip_deleted_row while the row didn't exist yet, and
-- whose id was deleted before the insert finished: the insert waited on an uncommitted insert of the same id, which was
-- then deleted, so the insert found no conflict. Statements in this function read afresh, so they see that delete's
-- tombstone. Almost always a single tombstone lookup that finds nothing.
create function private.undo_deleted_insert() returns trigger
language plpgsql security definer set search_path = '' as $$
declare
  owner uuid := (to_jsonb(new) ->> tg_argv[0])::uuid;
begin
  if owner is null or private.is_derived_id(new.id)
     or not private.is_tombstoned(tg_table_name, new.id, tg_argv[1], owner) then
    return null;
  end if;
  execute format('delete from %s where id = $1', tg_relid::regclass) using new.id;
  return null;
end $$;

-- Attaches the three triggers to a synced user table. owner_column holds the row's profile or household id (the row's own
-- id for profiles and households themselves); owner_kind says which. BEFORE triggers fire in name order, and the skip
-- trigger's leading underscore sorts it before the table's own (lower-case) triggers, so a replay of a deleted row is
-- skipped before a canonicalizing trigger can reject its stale values, which would quarantine it.
create function private.track_deletes(target regclass, owner_column text, owner_kind text) returns void
language plpgsql set search_path = '' as $$
declare
  name text := (select c.relname from pg_catalog.pg_class c where c.oid = target);
begin
  if owner_kind not in ('profile', 'household') then
    raise exception 'owner_kind must be profile or household, not %', owner_kind;
  end if;
  execute format('create trigger %I after delete on %s for each row execute function private.record_deleted_row(%L, %L)',
                 name || '_record_deleted', target, owner_column, owner_kind);
  execute format('create trigger %I before insert on %s for each row execute function private.skip_deleted_row(%L, %L)',
                 '_' || name || '_skip_deleted', target, owner_column, owner_kind);
  execute format('create trigger %I after insert on %s for each row execute function private.undo_deleted_insert(%L, %L)',
                 name || '_undo_deleted_insert', target, owner_column, owner_kind);
end $$;
-- Only migrations call it. It runs with the caller's rights, so authenticated, who owns no table, can't attach
-- anything with it; the EXECUTE grant below is only there because 00_rls_coverage.test.sql expects one on every helper.

select private.track_deletes('public.profiles', 'id', 'profile');
select private.track_deletes('public.households', 'id', 'household');
select private.track_deletes('public.household_members', 'household_id', 'household');
select private.track_deletes('public.sharing_grants', 'profile_id', 'profile');
select private.track_deletes('public.consents', 'profile_id', 'profile');
select private.track_deletes('public.measurement_groups', 'profile_id', 'profile');
select private.track_deletes('public.measurements', 'profile_id', 'profile');
select private.track_deletes('public.zone_sets', 'profile_id', 'profile');
select private.track_deletes('public.metric_pins', 'profile_id', 'profile');
select private.track_deletes('public.progress_photos', 'profile_id', 'profile');
select private.track_deletes('public.exercises', 'household_id', 'household');
select private.track_deletes('public.training_locations', 'household_id', 'household');
select private.track_deletes('public.workout_templates', 'profile_id', 'profile');
select private.track_deletes('public.template_exercises', 'profile_id', 'profile');
select private.track_deletes('public.workout_sessions', 'profile_id', 'profile');
select private.track_deletes('public.cardio_estimates', 'profile_id', 'profile');
select private.track_deletes('public.session_exercises', 'profile_id', 'profile');
select private.track_deletes('public.set_logs', 'profile_id', 'profile');
select private.track_deletes('public.programs', 'profile_id', 'profile');
select private.track_deletes('public.scheduled_workouts', 'profile_id', 'profile');
select private.track_deletes('public.personal_records', 'profile_id', 'profile');
select private.track_deletes('public.foods', 'household_id', 'household');
select private.track_deletes('public.recipes', 'household_id', 'household');
select private.track_deletes('public.recipe_ingredients', 'household_id', 'household');
select private.track_deletes('public.food_log_entries', 'profile_id', 'profile');
select private.track_deletes('public.nutrition_targets', 'profile_id', 'profile');
select private.track_deletes('public.saved_meals', 'profile_id', 'profile');
select private.track_deletes('public.saved_meal_items', 'profile_id', 'profile');

revoke all on function private.is_derived_id(uuid), private.can_write_owner(uuid, uuid),
  private.is_tombstoned(text, uuid, text, uuid), private.record_deleted_row(), private.skip_deleted_row(),
  private.undo_deleted_insert(), private.track_deletes(regclass, text, text) from public, anon;
-- Trigger helpers run with the caller's EXECUTE rights (00_rls_coverage.test.sql checks every private helper).
grant execute on function private.is_derived_id(uuid), private.can_write_owner(uuid, uuid),
  private.is_tombstoned(text, uuid, text, uuid), private.track_deletes(regclass, text, text) to authenticated;
